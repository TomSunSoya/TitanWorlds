using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class SunProviderRunTests
    {
        private const string Update = " Update MultiSun or report this.";
        private static readonly SunProviderId Id = new SunProviderId { Guid = "dsp.multisun", Name = "MultiSun", Version = "0.1.0", Revision = 1 };

        public static void Register(Action<string, Action> run)
        {
            run("sun run turns a provider exception into a refusal and discards", ProviderThrows);
            run("sun run discards when validation fails after CreateSuns", ValidationFails);
            run("sun run refuses a missing or misnumbered sun and a changed generated slot", MisnumberedSun);
            run("sun run refuses a sun of another galaxy or with another member record, also swapped inside a span", MemberRecord);
            run("sun run with combat refuses suns without hive orbits; peace passes", HiveOrbits);
            run("sun run stores on a new game and refuses a changed span on load", StoreAndCompare);
            run("sun run without wide hosts never calls the provider and refuses a stray mapping on load", NoWideHosts);
            run("sun apply calls the registered provider once for wide hosts and stores the mapping", ApplyWide);
            run("sun discard runs once for a failed finalizer and a detached failed world", DiscardOnFailure);
            run("a wide host keeps a native sphere, dyson luminosity and finder row; a compact host shares the sum", WideHostSphere);
            run("a star that is no central host has no shared sphere", NoCentralHostSphere);
            run("sun check before a save: a cleared or renumbered slot blocks it and keeps the previous pair", SaveCheck);
            run("sidecar keeps the sun mapping outside the contract hashes", Sidecar);
            run("large save prepared contract preserves and verifies sun mapping", LargeSavePreparedContract);
            run("wide contract JSON has no wideProvider", NoWideProvider);
        }

        internal sealed class Fake : ISunProvider
        {
            public Func<GalaxyData, SunSpan[]> Make;
            public int Calls;
            public int Discards;
            public IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds)
            {
                Calls++;
                return Make(galaxy);
            }
            public void Discard(GalaxyData galaxy) => Discards++;
        }

        private static StarData Member(int k) => new StarData
        {
            seed = 100 + k, type = EStarType.MainSeqStar, spectr = ESpectrType.G, mass = 1 + k / 10f, radius = 1 + k / 20f,
            luminosity = 1 + k, temperature = 5700 + k, color = 0.5f, age = 0.25f, level = 0.5f, acdiskRadius = 0,
            lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.3f, classFactor = 0.1f,
            lifetime = 50, resourceCoef = 1
        };

        private static StarData Copy(StarData m) => new StarData
        {
            seed = m.seed, type = m.type, spectr = m.spectr, mass = m.mass, radius = m.radius, luminosity = m.luminosity,
            temperature = m.temperature, color = m.color, age = m.age, level = m.level, acdiskRadius = m.acdiskRadius,
            lightBalanceRadius = m.lightBalanceRadius, habitableRadius = m.habitableRadius, orbitScaler = m.orbitScaler,
            dysonRadius = m.dysonRadius, classFactor = m.classFactor, lifetime = m.lifetime, resourceCoef = m.resourceCoef
        };

        // Hosts 2 and 5 own the frozen members 0-2 and 3-4.
        private static (int Id, CentralStarMember[] Members)[] Hosts
        {
            get
            {
                CentralStarMember[] all = Enumerable.Range(0, 5).Select(k => new CentralStarMember(Member(k))).ToArray();
                return new[] { (2, all.Take(3).ToArray()), (5, all.Skip(3).ToArray()) };
            }
        }

        private static GalaxyData Galaxy()
        {
            var galaxy = new GalaxyData { starCount = 80, stars = new StarData[80] };
            for (int i = 0; i < 80; i++) galaxy.stars[i] = new StarData { id = i + 1, index = i, galaxy = galaxy };
            return galaxy;
        }

        // Appends 5 stars as the spans say, first = 81 + shift, each a copy of its member with hive orbits unless asked otherwise.
        private static SunSpan[] Append(GalaxyData galaxy, int shift = 0, bool orbits = true, int idOffset = 0)
        {
            Array.Resize(ref galaxy.stars, 85);
            for (int i = 0; i < 5; i++)
            {
                StarData star = Copy(Member(i));
                star.id = 81 + i + idOffset;
                star.index = 80 + i;
                star.galaxy = galaxy;
                star.maxHiveCount = 2;
                star.initialHiveCount = 1;
                star.hiveAstroOrbits = new AstroOrbitData[StarData.kMaxDFHiveOrbit];
                for (int o = 0; o < star.hiveAstroOrbits.Length; o++)
                    star.hiveAstroOrbits[o] = new AstroOrbitData { orbitRadius = orbits ? 1f : 0f };
                galaxy.stars[80 + i] = star;
            }
            galaxy.starCount = 85;
            return new[] { new SunSpan(2, 81 + shift, 3), new SunSpan(5, 84 + shift, 2) };
        }

        private static string Refusal(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e)
            {
                if (e.Stage != "Sun provider" || e.DataPath != "sunProvider") throw new InvalidOperationException(e.Message);
                return e.Reason;
            }
            throw new InvalidOperationException("expected a refusal");
        }

        private static string Run(ISunProvider provider, GalaxyData galaxy, bool combat = false) =>
            Refusal(() => SunProviderRun.Run(provider, Id, galaxy, Hosts, 80, combat));

        private static void Equal(string expected, string actual)
        {
            if (expected != actual) throw new InvalidOperationException("expected: " + expected + "\nactual:   " + actual);
        }

        private static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
        }

        private static void ProviderThrows()
        {
            var fake = new Fake { Make = g => throw new InvalidOperationException("no room.") };
            Equal("MultiSun could not create the suns: no room.", Run(fake, Galaxy()));
            Check(fake.Discards == 1, "the provider is discarded");
        }

        private static void ValidationFails()
        {
            var fake = new Fake { Make = g => { Append(g); return new[] { new SunSpan(2, 81, 3) }; } };
            Equal("MultiSun made no suns for the wide system at star 5." + Update, Run(fake, Galaxy()));
            Check(fake.Discards == 1, "the provider is discarded");
        }

        private static void MisnumberedSun()
        {
            var fake = new Fake { Make = g => Append(g, idOffset: 1) };
            Equal("Star 81, a sun of star 2, is missing or numbered 82." + Update, Run(fake, Galaxy()));
            var gap = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[82] = null; return spans; } };
            Equal("Star 83, a sun of star 2, is missing or numbered 0." + Update, Run(gap, Galaxy()));
            var moved = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[10].id = 12; return spans; } };
            Equal("Star 11 is missing or numbered 12." + Update, Run(moved, Galaxy()));
            var cleared = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[10] = null; return spans; } };
            Equal("Star 11 is missing or numbered 0." + Update, Run(cleared, Galaxy()));
            Check(fake.Discards == 1 && gap.Discards == 1 && moved.Discards == 1 && cleared.Discards == 1, "all are discarded");
        }

        private static void MemberRecord()
        {
            var other = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[81].galaxy = new GalaxyData(); return spans; } };
            Equal("Star 82, a sun of star 2, belongs to another galaxy." + Update, Run(other, Galaxy()));
            var luminosity = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[82].luminosity = 9; return spans; } };
            Equal("Star 83, a sun of star 2, differs from member 3 of its system." + Update, Run(luminosity, Galaxy()));
            var swapped = new Fake
            {
                Make = g =>
                {
                    SunSpan[] spans = Append(g);
                    (g.stars[80], g.stars[81]) = (g.stars[81], g.stars[80]);
                    (g.stars[80].id, g.stars[81].id) = (81, 82);
                    (g.stars[80].index, g.stars[81].index) = (80, 81);
                    return spans;
                }
            };
            Equal("Star 81, a sun of star 2, differs from member 1 of its system." + Update, Run(swapped, Galaxy()));
        }

        private static void HiveOrbits()
        {
            var bare = new Fake { Make = g => Append(g, orbits: false) };
            Equal("Sun 81 of star 2 has no valid Dark Fog hive orbits." + Update, Run(bare, Galaxy(), combat: true));
            Check(SunProviderRun.Run(bare, Id, Galaxy(), Hosts, 80, false) != null, "peace needs no hive orbits");
            var unset = new Fake { Make = g => { SunSpan[] spans = Append(g); g.stars[80].hiveAstroOrbits = null; return spans; } };
            Equal("Sun 81 of star 2 has no valid Dark Fog hive orbits." + Update, Run(unset, Galaxy(), combat: true));
            var good = new Fake { Make = g => Append(g) };
            Check(SunProviderRun.Run(good, Id, Galaxy(), Hosts, 80, true) != null && good.Discards == 0, "valid orbits pass");
            var noRoom = new Fake
            {
                Make = g =>
                {
                    SunSpan[] spans = Append(g);
                    foreach (StarData star in g.stars.Skip(80)) { star.maxHiveCount = 0; star.initialHiveCount = 0; }
                    return spans;
                }
            };
            Check(SunProviderRun.Run(noRoom, Id, Galaxy(), Hosts, 80, true) != null, "a sun with no hive room is legal");
        }

        private static void StoreAndCompare()
        {
            var fake = new Fake { Make = g => Append(g) };
            SunMapping stored = SunProviderRun.Resolve(fake, Id, Galaxy(), Hosts, 80, false, null, load: false);
            Equal("2:81+3,5:84+2", stored.ToString());
            Check(SunProviderRun.Resolve(fake, Id, Galaxy(), Hosts, 80, false, stored, load: true).ToString() == stored.ToString(), "same spans load");
            var other = new SunMapping { Provider = Id, Spans = new[] { new SunSpan(2, 83, 3), new SunSpan(5, 81, 2) } };
            string reason = Refusal(() => SunProviderRun.Resolve(fake, Id, Galaxy(), Hosts, 80, false, other, load: true));
            Equal("The suns of star 2 are stars 83-85 in this world, but MultiSun 0.1.0 made 81-83. Update MultiSun or report this.", reason);
            Check(fake.Discards == 1, "a changed span discards");
        }

        private static void NoWideHosts()
        {
            var fake = new Fake { Make = g => throw new InvalidOperationException("must not be called") };
            var none = new (int Id, CentralStarMember[] Members)[0];
            Check(SunProviderRun.Resolve(fake, Id, Galaxy(), none, 80, false, null, load: false) == null &&
                SunProviderRun.Resolve(fake, Id, Galaxy(), none, 80, true, null, load: true) == null, "vanilla and compact worlds");
            var stray = new SunMapping { Provider = Id, Spans = new[] { new SunSpan(2, 81, 3) } };
            Equal(SunMapping.MappingMismatch, Refusal(() => SunProviderRun.Resolve(fake, Id, Galaxy(), none, 80, false, stray, load: true)));
            Check(fake.Calls == 0 && fake.Discards == 0, "the provider is never touched");
        }

        // Runs with the provider registered the way a plugin does it, then restores the static slots.
        internal static void WithProvider(ISunProvider provider, Action action)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            FieldInfo instance = typeof(WideSystems).GetField("_instance", flags), id = typeof(WideSystems).GetField("_provider", flags);
            object oldInstance = instance.GetValue(null), oldId = id.GetValue(null);
            instance.SetValue(null, provider);
            id.SetValue(null, Id);
            try { action(); }
            finally
            {
                instance.SetValue(null, oldInstance);
                id.SetValue(null, oldId);
            }
        }

        private static void ApplyWide()
        {
            var world = WideWorld.Generate();
            var fake = new Fake { Make = g => WideWorld.Append(g, world) };
            WithProvider(fake, () => SunProviderRun.Apply(world.Galaxy, world.Contract, load: false));
            Check(fake.Calls == 1 && world.Contract.Suns != null && world.Contract.Suns.Provider == Id &&
                world.Contract.Suns.Spans.Length == world.Contract.WideHosts().Length, "one call, the mapping is stored");
            Check(SunProviderRun.LiveReason(world.Galaxy, world.Contract) == null, "the live galaxy passes the save check");
            WideWorld other = WideWorld.Generate();
            var wrong = new Fake { Make = g => { SunSpan[] spans = WideWorld.Append(g, other); g.stars[g.starCount - 1].mass += 1; return spans; } };
            string reason = Refusal(() => WithProvider(wrong, () => SunProviderRun.Apply(other.Galaxy, other.Contract, load: false)));
            Check(reason.Contains("differs from member") && wrong.Discards == 1 && other.Contract.Suns == null, reason);
        }

        private static void DiscardOnFailure()
        {
            var world = WideWorld.Generate();
            var fake = new Fake { Make = g => WideWorld.Append(g, world) };
            WithProvider(fake, () =>
            {
                SunProviderRun.Apply(world.Galaxy, world.Contract, load: false);
                var attempt = new GenerationAttempt { GuardOwned = true, SunsRequested = world.Contract.Suns != null, Contract = world.Contract };
                CreateGalaxyPatch.Finalizer(new InvalidOperationException("later failure"), attempt, world.Galaxy);
                Check(fake.Discards == 1, "the finalizer discards the suns once");

                GameData previous = GameMain.data;
                var owner = new GameData { galaxy = new GalaxyData() };
                var entry = new NewGameContextPatch.Entry(owner);
                owner.galaxy = world.Galaxy;
                try
                {
                    GameMain.data = owner;
                    P2Runtime.RegisterWorld(world.Galaxy, world.Contract);
                    NewGameContextPatch.DetachFailedWorld(entry);
                }
                finally { GameMain.data = previous; P2Runtime.UnregisterWorld(world.Galaxy); }
                Check(fake.Discards == 2, "a failed new game or load discards the suns once");
            });
        }

        private static void WideHostSphere()
        {
            foreach (bool wide in new[] { true, false })
            {
                WideWorld world = WideWorld.Generate(wide);
                var system = CentralMultiStarRuntime.Enumerate(world.Galaxy).First(group => group.Contract.IsWide == wide &&
                    group.Contract.Members.Length > 1);
                if (wide)
                {
                    // The compact path reads the game's mode config, which the tests do not load.
                    var sphere = new DysonSphere
                    {
                        starData = system.Host, avoidOrbitRadius = 1e6f, defOrbitRadius = 14000, minOrbitRadius = 4000,
                        maxOrbitRadius = 100000, gravity = 5, energyGenPerSail = 7, energyGenPerNode = 8, energyGenPerFrame = 9,
                        energyGenPerShell = 10
                    };
                    CentralDysonIntegration.FinishInitialization(sphere);
                    Check(sphere.gravity == 5 && sphere.energyGenPerSail == 7 && sphere.energyGenPerNode == 8 &&
                        sphere.energyGenPerFrame == 9 && sphere.energyGenPerShell == 10 && sphere.minOrbitRadius == 4000 &&
                        sphere.maxOrbitRadius == 100000 && sphere.defOrbitRadius == 14000, "the wide host's sphere stays native");
                }
                StarData host = system.Host;
                Check(StarmapFinderDataSource.ReportedLuminosity(host, system) ==
                    (wide ? host.luminosity : system.Contract.TotalLuminosity), "finder luminosity");
                Check(CentralDysonIntegration.TryGetSharedSphere(host, out var shared) == !wide &&
                    (wide || ReferenceEquals(shared, system)), "only a compact host has a shared sphere");
                float lumino = -1;
                CentralDysonIntegration.FinishLuminosity(host, ref lumino);
                Check((lumino == -1) == wide && (wide || lumino == (float)system.Contract.DysonLumino),
                    "a wide host keeps its own dyson luminosity, a compact one reads the sum");
            }
        }

        private static void NoCentralHostSphere()
        {
            WideWorld world = WideWorld.Generate(false);
            StarData other = world.Galaxy.stars.First(star => !CentralMultiStarRuntime.TryGet(star, out _));
            Check(!CentralDysonIntegration.TryGetSharedSphere(other, out _) &&
                !CentralDysonIntegration.TryGetSharedSphere(null, out _), "a star that is no central host has no shared sphere");
        }

        private static void SaveCheck()
        {
            var world = WideWorld.Generate();
            var fake = new Fake { Make = g => WideWorld.Append(g, world) };
            WithProvider(fake, () => SunProviderRun.Apply(world.Galaxy, world.Contract, load: false));
            Check(SunProviderRun.LiveReason(world.Galaxy, world.Contract) == null, "the made suns pass");
            int last = world.Galaxy.starCount - 1;
            StarData sun = world.Galaxy.stars[last];
            world.Galaxy.stars[last] = null;
            Check(SunProviderRun.LiveReason(world.Galaxy, world.Contract) == "Star " + (last + 1) + ", a sun of star " +
                world.Contract.Suns.Spans[world.Contract.Suns.Spans.Length - 1].HostStarId + ", is missing or numbered 0." + Update,
                "a cleared sun slot is found");
            world.Galaxy.stars[last] = sun;
            world.Galaxy.stars[0].id = 7;
            Equal("Star 1 is missing or numbered 7." + Update, SunProviderRun.LiveReason(world.Galaxy, world.Contract));
            world.Galaxy.stars[0].id = 1;

            const string blocked = "Titan Worlds blocked this save because the suns no longer match the world's sun mapping; " +
                "the previous save was left untouched.";
            var pathField = typeof(GameConfig).GetField("gameSavePath", BindingFlags.NonPublic | BindingFlags.Static);
            object previousPath = pathField.GetValue(null);
            GameData previousData = GameMain.data;
            string directory = Path.Combine(Path.GetTempPath(), "tw-suns-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                pathField.SetValue(null, directory + Path.DirectorySeparatorChar);
                GameMain.data = new GameData { galaxy = world.Galaxy, gameDesc = new GameDesc { galaxyAlgo = P2Contract.CustomGalaxyAlgorithm } };
                P2Runtime.RegisterWorld(world.Galaxy, world.Contract);
                string main = Path.Combine(directory, "slot.dsv");
                string sidecar = SaveMetadataStore.SidecarPath(main);
                File.WriteAllText(main, "old main");
                File.WriteAllText(sidecar, "old sidecar");

                TitanWorldsRuntime.ClearNotifications();
                SaveMetadataPatch.Prefix("slot", out _);
                Check(!Notifications().Contains(blocked), "intact suns are not what stops this save");

                world.Galaxy.stars[last] = null;
                TitanWorldsRuntime.ClearNotifications();
                Check(!SaveMetadataPatch.Prefix("slot", out SaveTransaction transaction) && transaction == null &&
                    Notifications().Contains(blocked), "a cleared sun blocks the save");
                Check(File.ReadAllText(main) == "old main" && File.ReadAllText(sidecar) == "old sidecar" &&
                    Directory.GetFileSystemEntries(directory).Length == 2, "the previous pair is intact");
            }
            finally
            {
                TitanWorldsRuntime.ClearNotifications();
                P2Runtime.UnregisterWorld(world.Galaxy);
                GameMain.data = previousData;
                pathField.SetValue(null, previousPath);
                Directory.Delete(directory, true);
            }
        }

        private static List<string> Notifications()
        {
            var queue = (System.Collections.IEnumerable)typeof(TitanWorldsRuntime)
                .GetField("Pending", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            var messages = new List<string>();
            foreach (object item in queue) messages.Add((string)item.GetType().GetField("Message").GetValue(item));
            return messages;
        }

        // A generated galaxy with wide hosts, and the suns a provider that reuses Titan Worlds' member stars would append.
        private sealed class WideWorld
        {
            internal GalaxyData Galaxy;
            internal P2Contract Contract;

            internal static WideWorld Generate(bool wide = true)
            {
                NewGameSettings draft = NewGameSettings.CreateNewGeneration(astrophysicalRules: null);
                draft.Mode = GenerationMode.Master;
                draft.Master = MasterDesign.CreateGalacticTemplate(3);
                draft.Master.UsesWideSystems = wide;
                var fixture = GalacticCentralContractTests.Generate(12345678, 20, 3, settings: draft);
                if (wide && fixture.World.WideHosts().Length == 0) throw new InvalidOperationException("the fixture has no wide host");
                return new WideWorld { Galaxy = fixture.Galaxy, Contract = fixture.World };
            }

            internal static SunSpan[] Append(GalaxyData galaxy, WideWorld world)
            {
                var spans = new List<SunSpan>();
                var stars = new List<StarData>(galaxy.stars);
                foreach (var host in world.Contract.WideHosts())
                {
                    CentralMultiStarRuntime.TryGet(galaxy, host.Id, out CentralMultiStarSystem system);
                    spans.Add(new SunSpan(host.Id, stars.Count + 1, system.VisualMembers.Length));
                    foreach (StarData member in system.VisualMembers)
                    {
                        member.id = stars.Count + 1;
                        member.index = stars.Count;
                        member.galaxy = galaxy;
                        stars.Add(member);
                    }
                }
                galaxy.stars = stars.ToArray();
                galaxy.starCount = stars.Count;
                return spans.ToArray();
            }
        }

        private static void Sidecar()
        {
            P4PersistenceTests.WithSave((path, hash, length) =>
            {
                P2Contract contract = P4PersistenceTests.Contract(P4PersistenceTests.Settings());
                string plain = SaveMetadataStore.Serialize(contract, hash, length, "1");
                contract.Suns = new SunMapping { Provider = Id, Spans = new[] { new SunSpan(2, 81, 3), new SunSpan(5, 84, 2) } };
                string withSuns = SaveMetadataStore.Serialize(contract, hash, length, "1");
                JsonValue doc = JsonValue.Parse(withSuns);
                Check(doc.Has("sunProvider") && !JsonValue.Parse(plain).Has("sunProvider"), "the block is written only with a mapping");
                Check(doc.Get("contractSha256").AsString() == JsonValue.Parse(plain).Get("contractSha256").AsString() &&
                    doc.Get("inputFingerprint").AsString() == JsonValue.Parse(plain).Get("inputFingerprint").AsString(), "hashes ignore the record");
                string sidecar = SaveMetadataStore.SidecarPath(path);
                File.WriteAllText(sidecar, withSuns);
                SidecarLoadResult loaded = SaveMetadataStore.Load(path, hash);
                Check(loaded.Error == null && loaded.Contract.Suns.ToString() == "2:81+3,5:84+2" && loaded.Contract.Suns.Provider.Revision == 1,
                    "the record round-trips");
                File.WriteAllText(sidecar, withSuns.Replace("\"first\": 84", "\"first\": 0"));
                Check(SaveMetadataStore.Load(path, hash).Error?.Contains("contract is invalid") == true, "a malformed record fails Load");
                File.WriteAllText(sidecar, plain);
                Check(SaveMetadataStore.Load(path, hash).Contract.Suns == null, "no record, no mapping");
            });
        }

        private static void LargeSavePreparedContract()
        {
            string folder = Path.Combine(Path.GetTempPath(), "tw-suns-large-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string savePath = Path.Combine(folder, "large.dsv");
                byte[] mainBytes = new byte[SaveFileHash.BlockSize + 4096];
                for (int i = 0; i < mainBytes.Length; i++) mainBytes[i] = (byte)(i * 31 + 7);
                File.WriteAllBytes(savePath, mainBytes);

                P2Contract contract = P4PersistenceTests.Contract(P4PersistenceTests.Settings());
                contract.Suns = new SunMapping { Provider = Id, Spans = new[] { new SunSpan(2, 81, 3), new SunSpan(5, 84, 2) } };
                SaveTransaction tx = SaveTransaction.Begin(savePath, true);
                Check(tx.Prepared, tx.PrepareError ?? "transaction preparation failed");
                Check(tx.Commit(contract, "1.1.5", out string error), error ?? "large save commit failed");

                string mainHash = SaveMetadataStore.HashFile(savePath);
                SidecarLoadResult loaded = SaveMetadataStore.Load(savePath, mainHash);
                Check(loaded.Error == null && loaded.Contract?.Suns != null &&
                    loaded.Contract.Suns.ToString() == "2:81+3,5:84+2" &&
                    loaded.Contract.Suns.Provider.Guid == Id.Guid &&
                    loaded.Contract.Suns.Provider.Revision == Id.Revision,
                    loaded.Error ?? "large save lost sunProvider");
                Check(loaded.Contract.InputFingerprint == contract.InputFingerprint &&
                    loaded.Contract.ContractSha256 == contract.ContractSha256,
                    "large save contract hashes changed");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static void NoWideProvider()
        {
            P2Contract contract = P4PersistenceTests.Contract(P4PersistenceTests.Settings(2));
            contract.Master.UsesWideSystems = true;
            JsonValue doc = JsonValue.Parse(P2ContractJson.ToCanonicalJson(contract));
            Check(doc.Has("wideLayout") && !doc.Has("wideProvider"), "wideLayout alone marks a wide contract");
        }
    }
}
