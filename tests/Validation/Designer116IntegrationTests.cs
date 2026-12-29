using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using TitanWorlds.Api;
using TitanWorlds.Compatibility;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using Sync = TitanWorlds.Persistence.HostWorldSync;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static readonly SunProviderId TestSunId = new SunProviderId
        {
            Guid = "dsp.test.multisun", Name = "TestMultiSun", Version = "1.0.0", Revision = 2
        };

        private sealed class TestSunProvider : ISunProvider
        {
            internal Func<GalaxyData, SunSpan[]> Create;
            internal int Calls;
            internal int Discards;
            public IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds)
            {
                Calls++;
                return Create(galaxy);
            }
            public void Discard(GalaxyData galaxy) => Discards++;
        }

        private static void WithSunProvider(SunProviderId id, ISunProvider provider, Action action)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            FieldInfo instanceField = typeof(WideSystems).GetField("_instance", flags);
            FieldInfo idField = typeof(WideSystems).GetField("_provider", flags);
            object oldInstance = instanceField.GetValue(null);
            object oldId = idField.GetValue(null);
            instanceField.SetValue(null, provider);
            idField.SetValue(null, id);
            try { action(); }
            finally
            {
                instanceField.SetValue(null, oldInstance);
                idField.SetValue(null, oldId);
            }
        }

        private static void WithEnvironment(BuildIdentity identity, bool centralAvailable, Action action)
        {
            BuildIdentity oldIdentity = TitanWorldsPlugin.Identity;
            bool oldCentral = TitanWorldsPlugin.CentralPhysicsAvailable;
            string oldVariant = TitanWorldsPlugin.CentralPhysicsVariant;
            string oldReason = TitanWorldsPlugin.CentralUnavailableReason;
            try
            {
                TitanWorldsPlugin.Identity = identity;
                TitanWorldsPlugin.SetCentralCompatibility(centralAvailable, centralAvailable ? "environment-damage" : "",
                    centralAvailable ? "" : "no central profile");
                action();
            }
            finally
            {
                TitanWorldsPlugin.Identity = oldIdentity;
                TitanWorldsPlugin.SetCentralCompatibility(oldCentral, oldVariant, oldReason);
            }
        }

        private static BuildIdentity UnknownSeriesBuild() => new BuildIdentity
        {
            StaticVerified = true,
            Classification = IdentityClassification.SameSeriesUnknown,
            GameVersion = "0.10.35.29999",
            AssemblySha256 = new string('a', 64)
        };

        private static Sync.HostWorld WireRoundTrip(Sync.HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true))
                    Sync.Write(w, world);
                stream.Position = 0;
                using (var r = new BinaryReader(stream))
                    return Sync.Read(r);
            }
        }

        private static StarData CloneSun(StarData m, int id, int index, GalaxyData galaxy, bool combat)
        {
            var copy = new StarData
            {
                id = id, index = index, galaxy = galaxy, seed = m.seed, type = m.type, spectr = m.spectr,
                mass = m.mass, radius = m.radius, luminosity = m.luminosity, temperature = m.temperature,
                color = m.color, age = m.age, level = m.level, acdiskRadius = m.acdiskRadius,
                lightBalanceRadius = m.lightBalanceRadius, habitableRadius = m.habitableRadius,
                orbitScaler = m.orbitScaler, dysonRadius = m.dysonRadius, classFactor = m.classFactor,
                lifetime = m.lifetime, resourceCoef = m.resourceCoef
            };
            if (combat)
            {
                copy.maxHiveCount = 2;
                copy.initialHiveCount = 1;
                copy.hiveAstroOrbits = new AstroOrbitData[StarData.kMaxDFHiveOrbit];
                for (int o = 0; o < copy.hiveAstroOrbits.Length; o++)
                    copy.hiveAstroOrbits[o] = new AstroOrbitData { orbitRadius = 1f };
            }
            return copy;
        }

        private static SunSpan[] AppendWideSuns(GalaxyData galaxy, P2Contract world, bool combat)
        {
            var spans = new List<SunSpan>();
            var stars = new List<StarData>(galaxy.stars);
            foreach (var host in world.WideHosts())
            {
                Require(CentralMultiStarRuntime.TryGet(galaxy, host.Id, out CentralMultiStarSystem system));
                spans.Add(new SunSpan(host.Id, stars.Count + 1, system.VisualMembers.Length));
                foreach (StarData member in system.VisualMembers)
                    stars.Add(CloneSun(member, stars.Count + 1, stars.Count, galaxy, combat));
            }
            galaxy.stars = stars.ToArray();
            galaxy.starCount = stars.Count;
            return spans.ToArray();
        }

        private static void ExpectReason(Action action, string fragment)
        {
            try { action(); }
            catch (TitanWorldsGenerationException error)
            {
                Require(error.Reason.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0);
                return;
            }
            throw new Exception("Expected refusal containing '" + fragment + "'.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void AutoDetectedCompatibilityMatrix()
        {
            var hosts = GalacticCentralContractTests.NativeHosts(Desc(Draft(1))).stars;

            // Single-star / planet-tree only: no central physics or birth flyby needed.
            var singleDraft = Draft(1);
            singleDraft.Edits = new GalaxyEdits(singleDraft.Seed, singleDraft.StarCount);
            var singleHost = Edit(hosts[0], StarChoice.Auto);
            singleHost.Planets = Home();
            singleDraft.Edits.Hosts.Add(1, singleHost);
            var singleWorld = Generate(singleDraft, null);
            var singleFrozen = singleDraft.Freeze();
            Require(!singleWorld.RequiresCentralPhysics && !singleFrozen.RequiresDesignedPhysics);

            // Custom birth primary (Black Hole): requires flyby protection from central physics group.
            var birthDraft = Draft(1);
            birthDraft.Edits = new GalaxyEdits(birthDraft.Seed, birthDraft.StarCount);
            birthDraft.Edits.Hosts.Add(1, Edit(hosts[0], StarChoice.BlackHole));
            var birthWorld = Generate(birthDraft, null);
            var birthFrozen = birthDraft.Freeze();
            Require(birthWorld.RequiresCentralPhysics && !birthWorld.NeedsCentralMultiStar && birthFrozen.RequiresBirthFlyby);

            // Outer multi-star override on a single-star default template: requires central multi-star physics.
            var multiDraft = Draft(1);
            multiDraft.Edits = new GalaxyEdits(multiDraft.Seed, multiDraft.StarCount);
            multiDraft.Edits.Hosts.Add(17, Edit(hosts[16], StarChoice.K, StarChoice.M));
            var multiWorld = Generate(multiDraft, null);
            var multiFrozen = multiDraft.Freeze();
            Require(multiWorld.NeedsCentralMultiStar && multiWorld.RequiresCentralPhysics && multiFrozen.RequiresDesignedPhysics);

            // Unverified 0.10.x series with CentralPhysicsAvailable = false.
            WithEnvironment(UnknownSeriesBuild(), centralAvailable: false, () =>
            {
                P2Runtime.RequireCompatibilityForWorld(singleWorld);
                P2Runtime.RequireAdoptable(singleWorld);
                P2Runtime.RequireAdoptableSettings(singleFrozen);

                ExpectReason(() => P2Runtime.RequireCompatibilityForWorld(birthWorld), "flyby");
                ExpectReason(() => P2Runtime.RequireAdoptable(birthWorld), "flyby");
                ExpectReason(() => P2Runtime.RequireAdoptableSettings(birthFrozen), "flyby");

                ExpectReason(() => P2Runtime.RequireCompatibilityForWorld(multiWorld), "Central multi-star");
                ExpectReason(() => P2Runtime.RequireAdoptable(multiWorld), "Central multi-star");
                ExpectReason(() => P2Runtime.RequireAdoptableSettings(multiFrozen), "Central multi-star");
            });

            // Unverified 0.10.x series with CentralPhysicsAvailable = true.
            WithEnvironment(UnknownSeriesBuild(), centralAvailable: true, () =>
            {
                P2Runtime.RequireCompatibilityForWorld(birthWorld);
                P2Runtime.RequireAdoptable(birthWorld);
                P2Runtime.RequireAdoptableSettings(birthFrozen);

                P2Runtime.RequireCompatibilityForWorld(multiWorld);
                P2Runtime.RequireAdoptable(multiWorld);
                P2Runtime.RequireAdoptableSettings(multiFrozen);
            });

            // Null or StaticVerified == false must refuse designed worlds everywhere.
            foreach (var bad in new[] { null, new BuildIdentity { StaticVerified = false } })
            {
                WithEnvironment(bad, centralAvailable: true, () =>
                {
                    ExpectReason(() => P2Runtime.RequireCompatibilityForWorld(singleWorld), "identity");
                    ExpectReason(() => P2Runtime.RequireAdoptable(singleWorld), "identity");
                    ExpectReason(() => P2Runtime.RequireAdoptableSettings(singleFrozen), "identity");
                });
            }
        }

        private static NewGameSettings MixedWideDesignerDraft(StarData[] hosts)
        {
            var s = Draft(2);
            s.Master.UsesWideSystems = true;
            s.AstrophysicalRules = true;
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);

            // Host 1 (birth): reduced to 1 star + custom planet tree with deferred moons on orbit 1.
            var home = Edit(hosts[0], StarChoice.Auto);
            var homeTree = home.Planets = new PlanetTree();
            homeTree.Add(0, false, 2);
            homeTree.Add(0, true, 2);
            homeTree.BirthKey = homeTree.Add(2, false, 2).Key;
            homeTree.Add(0, false, 2);
            for (int i = 0; i < 2; i++) homeTree.Add(1, false, 2);
            s.Edits.Hosts.Add(1, home);

            // Host 5 (outer): expanded to 3 wide stars (G + M + WhiteDwarf) + custom planet tree.
            var outer = Edit(hosts[4], StarChoice.G, StarChoice.M, StarChoice.WhiteDwarf);
            var outerTree = outer.Planets = new PlanetTree();
            outerTree.Add(0, false, 2);
            outerTree.Add(0, false, 2);
            s.Edits.Hosts.Add(5, outer);

            // Host 17 (outer): reduced to a single Black Hole.
            s.Edits.Hosts.Add(17, Edit(hosts[16], StarChoice.BlackHole));
            return s;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void MixedWideDesignerLifecycle()
        {
            var desc = Desc(Draft(2));
            var hosts = GalacticCentralContractTests.NativeHosts(desc).stars;
            var draft = MixedWideDesignerDraft(hosts);
            desc.isPeaceMode = false;

            GalaxyData galaxy = null;
            P2Contract world = null;
            try
            {
                world = Generate(draft, null, combat: true, inspect: (g, w) =>
                {
                    galaxy = g;
                    var wideIds = w.WideHosts().Select(h => h.Id).ToArray();
                    Require(wideIds.Contains(5) && !wideIds.Contains(1) && !wideIds.Contains(17));
                    Require(w.WideHosts().First(h => h.Id == 5).Members.Length == 3);
                });

                // Re-populate runtime registrations for SunProviderRun + CentralDysonIntegration checks.
                galaxy = GalacticCentralContractTests.NativeHosts(desc);
                foreach (var host in galaxy.stars)
                {
                    var group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, world, restoring: true);
                    CentralMultiStarRuntime.Finish(galaxy, group, world.Stars[host.index], world, restoring: true);
                }
                P2Runtime.RegisterWorld(galaxy, world);

                // Canonical JSON & all 4 digest paths must match identically.
                string json = P2ContractJson.ToCanonicalJson(world);
                Require(json.Contains("\"schemaVersion\":10") && json.Contains("\"wideLayout\":\"titanworlds-wide-1\"") &&
                    json.Contains("\"dysonClearance\":\"titanworlds-designer-dyson-1\""));
                var restored = P2ContractJson.FromJson(JsonValue.Parse(json));
                Require(P2ContractJson.ToCanonicalJson(restored) == json);
                string input = world.InputFingerprint, digest = world.ContractSha256;
                P2ContractJson.ComputeStoredDigests(world, out string storedInput, out string storedDigest);
                Require(storedInput == input && storedDigest == digest);
                world.InputFingerprint = world.ContractSha256 = null;
                P2ContractJson.ComputePreviewDigests(world, CancellationToken.None);
                Require(world.InputFingerprint == input && world.ContractSha256 == digest);

                SunSpan[] firstSpans = null;
                var provider = new TestSunProvider { Create = g => firstSpans ??= AppendWideSuns(g, world, combat: true) };
                WithEnvironment(UnknownSeriesBuild(), centralAvailable: true, () =>
                    WithSunProvider(TestSunId, provider, () =>
                    {
                        SunProviderRun.Apply(galaxy, world, load: false);
                        Require(provider.Calls == 1 && world.Suns != null);
                        Require(world.Suns.Spans.Select(s => s.HostStarId).SequenceEqual(world.WideHosts().Select(h => h.Id)));

                        // SaveTransaction with >= BlockSize exercises PreparedContract parallel save + sunProvider sidecar.
                        string dir = Path.Combine(Path.GetTempPath(), "tw-wide-designer-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(dir);
                        try
                        {
                            string mainPath = Path.Combine(dir, "mixed.dsv");
                            var large = new byte[SaveFileHash.BlockSize + 128];
                            large[large.Length - 1] = 7;
                            File.WriteAllBytes(mainPath, large);
                            var tx = SaveTransaction.Begin(mainPath, true);
                            tx.HasScaledFactory = true;
                            File.WriteAllBytes(mainPath, large);
                            Require(tx.Commit(world, TitanWorldsPlugin.PluginVersion, out string err) && err == null);

                            string mainHash = SaveMetadataStore.HashFile(mainPath);
                            SidecarLoadResult loaded = SaveMetadataStore.Load(mainPath, mainHash);
                            Require(loaded.Error == null && loaded.Contract != null && loaded.Contract.Suns != null);
                            Require(loaded.Contract.ContractSha256 == digest && loaded.Contract.InputFingerprint == input);
                            P2Runtime.RequireAdoptable(loaded.Contract);

                            // Load replay against matching appended suns passes; tampering a sun member fails.
                            SunProviderRun.Apply(galaxy, loaded.Contract, load: true);
                            var fiveSpan = loaded.Contract.Suns.Spans.First(s => s.HostStarId == 5);
                            float originalMass = galaxy.stars[fiveSpan.FirstSunStarId - 1].mass;
                            galaxy.stars[fiveSpan.FirstSunStarId - 1].mass += 1f;
                            ExpectReason(() => SunProviderRun.Apply(galaxy, loaded.Contract, load: true), "differs from member");
                            galaxy.stars[fiveSpan.FirstSunStarId - 1].mass = originalMass;

                            // Missing provider or revision mismatch blocks RequireAdoptable.
                            WithSunProvider(null, null, () =>
                                ExpectReason(() => P2Runtime.RequireAdoptable(loaded.Contract), TestSunId.Name));
                            var otherRev = new SunProviderId { Guid = TestSunId.Guid, Name = TestSunId.Name, Version = "2.0.0", Revision = 3 };
                            WithSunProvider(otherRev, provider, () =>
                                ExpectReason(() => P2Runtime.RequireAdoptable(loaded.Contract), "numbers the suns differently"));
                        }
                        finally { Directory.Delete(dir, recursive: true); }
                    }));

                // CentralDysonIntegration: edited single-star hosts 1 and 17 get ApplyDesignedSingle limits;
                // wide 3-star host 5 skips both ApplySystem and ApplyDesignedSingle.
                var expected1 = CentralDysonIntegration.SingleOrbitLimits(galaxy.stars[0], world.Stars[0]);
                var sphere1 = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                sphere1.starData = galaxy.stars[0];
                CentralDysonIntegration.FinishInitialization(sphere1);
                Require(sphere1.minOrbitRadius == expected1.Minimum &&
                    sphere1.maxOrbitRadius == expected1.Maximum &&
                    sphere1.defOrbitRadius == expected1.Default);

                var expected17 = CentralDysonIntegration.SingleOrbitLimits(galaxy.stars[16], world.Stars[16]);
                var sphere17 = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                sphere17.starData = galaxy.stars[16];
                CentralDysonIntegration.FinishInitialization(sphere17);
                Require(sphere17.minOrbitRadius == expected17.Minimum &&
                    sphere17.maxOrbitRadius == expected17.Maximum &&
                    sphere17.defOrbitRadius == expected17.Default);

                var sphere5 = (DysonSphere)RuntimeHelpers.GetUninitializedObject(typeof(DysonSphere));
                sphere5.starData = galaxy.stars[4];
                CentralDysonIntegration.FinishInitialization(sphere5);
                Require(sphere5.minOrbitRadius == 0f && sphere5.maxOrbitRadius == 0f && sphere5.defOrbitRadius == 0f);
            }
            finally
            {
                if (galaxy != null)
                {
                    P2Runtime.UnregisterWorld(galaxy);
                    CentralMultiStarRuntime.Unregister(galaxy);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void NebulaSyncWithDesignerAndWide()
        {
            var hosts = GalacticCentralContractTests.NativeHosts(Desc(Draft(2))).stars;
            var hostDesc = new GameDesc
            {
                starNameLCID = 1033, playerProto = 1,
                creationVersion = new global::Version(0, 10, 35) { Build = 29659 }
            };

            // 1. Wide v10 designer contract sync: round-trip, Import with provider, refuse without provider / central physics.
            var wideDraft = MixedWideDesignerDraft(hosts);
            var wideWorld = Generate(wideDraft, null, combat: true);
            wideWorld.Suns = new SunMapping
            {
                Provider = TestSunId,
                // Each span starts where the previous one ends.
                Spans = wideWorld.WideHosts().Select((h, i) => new SunSpan(h.Id,
                    21 + wideWorld.WideHosts().Take(i).Sum(p => p.Members.Length), h.Members.Length)).ToArray()
            };
            var widePacket = WireRoundTrip(Sync.FromContract(wideWorld).WithFinal(true));
            Require(widePacket.Kind == Sync.Kind.Contract &&
                widePacket.Contract.ContractSha256 == wideWorld.ContractSha256 &&
                widePacket.Contract.InputFingerprint == wideWorld.InputFingerprint);

            try
            {
                WithEnvironment(UnknownSeriesBuild(), centralAvailable: true, () =>
                {
                    WithSunProvider(TestSunId, new TestSunProvider(), () =>
                    {
                        Sync.Import(widePacket);
                        Require(Sync.Current.Kind == Sync.Kind.Contract);
                    });
                    WithSunProvider(null, null, () =>
                    {
                        Sync.Import(widePacket);
                        Require(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains(TestSunId.Name));
                    });
                });
                WithEnvironment(UnknownSeriesBuild(), centralAvailable: false, () =>
                    WithSunProvider(TestSunId, new TestSunProvider(), () =>
                    {
                        Sync.Import(widePacket);
                        Require(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains("Central multi-star"));
                    }));

                // 2. Lobby Kind.Settings with designer Edits: Identity sensitivity + pre-checks.
                var baseDraft = Draft(1);
                baseDraft.Edits = new GalaxyEdits(baseDraft.Seed, baseDraft.StarCount);
                var baseHome = Edit(hosts[0], StarChoice.Auto);
                baseHome.Planets = Home();
                baseDraft.Edits.Hosts.Add(1, baseHome);
                var baseFrozen = baseDraft.Freeze();
                baseFrozen.CentralPreviewFingerprint = "fp-base";
                var baseExport = WireRoundTrip(Sync.FromSettings(baseFrozen, hostDesc));

                var tweakedDraft = baseDraft.Clone();
                tweakedDraft.Edits.For(1).Planets.Add(0, false, 2);
                var tweakedFrozen = tweakedDraft.Freeze();
                tweakedFrozen.CentralPreviewFingerprint = "fp-base";
                var tweakedExport = WireRoundTrip(Sync.FromSettings(tweakedFrozen, hostDesc));

                Require(Sync.Identity(baseExport) != Sync.Identity(tweakedExport));
                Require(Sync.Identity(baseExport) == Sync.Identity(Sync.FromSettings(baseFrozen, hostDesc)));

                // Single-star/planet-tree designer settings accepted on auto-detected 0.10.x build even without central physics.
                WithEnvironment(UnknownSeriesBuild(), centralAvailable: false, () =>
                {
                    Sync.Import(baseExport);
                    Require(Sync.Current.Kind == Sync.Kind.Settings && Sync.Current.Frozen.HasEdits);
                    var lobby = new GameDesc { galaxyAlgo = 20200403, galaxySeed = 99, starCount = 64 };
                    Require(Sync.TryClientSelection(lobby, out GalaxySetupHooks.Selection sel));
                    Require(sel.Settings.CopyEdits().ToJson().ToJson() == baseFrozen.CopyEdits().ToJson().ToJson() &&
                        sel.Settings.CentralPreviewFingerprint == "fp-base");

                    // Custom birth primary and multi-star settings refused before host pause.
                    var birthDraft = Draft(1);
                    birthDraft.Edits = new GalaxyEdits(birthDraft.Seed, birthDraft.StarCount);
                    birthDraft.Edits.Hosts.Add(1, Edit(hosts[0], StarChoice.BlackHole));
                    Sync.Import(WireRoundTrip(Sync.FromSettings(birthDraft.Freeze(), hostDesc)));
                    Require(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains("flyby"));

                    var multiDraft = Draft(1);
                    multiDraft.Edits = new GalaxyEdits(multiDraft.Seed, multiDraft.StarCount);
                    multiDraft.Edits.Hosts.Add(17, Edit(hosts[16], StarChoice.K, StarChoice.M));
                    Sync.Import(WireRoundTrip(Sync.FromSettings(multiDraft.Freeze(), hostDesc)));
                    Require(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains("Central multi-star"));
                });

                // Wide settings refused when no ISunProvider is registered.
                WithEnvironment(UnknownSeriesBuild(), centralAvailable: true, () =>
                    WithSunProvider(null, null, () =>
                    {
                        Sync.Import(WireRoundTrip(Sync.FromSettings(wideDraft.Freeze(), hostDesc)));
                        Require(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains("sun"));
                    }));

                // 3. Deferred dense preview (>= 512 bodies) waits for analysis before lobby export publishes Kind.Settings.
                var original = new GameDesc
                {
                    galaxySeed = baseDraft.Seed, starCount = baseDraft.StarCount,
                    isPeaceMode = true, savedThemeIds = new[] { 1, 2 },
                    starNameLCID = 1033, playerProto = 1,
                    creationVersion = new global::Version(0, 10, 35) { Build = 29659 }
                };
                var setup = new GalaxySetupHooks.Setup();
                var queue = new PreviewRequests();
                var request = queue.BeginImmediate(baseDraft.Freeze());
                setup.PanelStart = () => queue.TryGetStart(out FrozenNewGameSettings ready) ? ready : null;
                var dense = Program.DenseWorld();
                GalaxySetupHooks.GeneratePreviewForRequest(original, request.Settings, setup, null, _ =>
                {
                    var selected = GalaxySetupHooks.PanelPreviewFor(_, GenerationContext.Current);
                    selected.DeferredContract = dense;
                    selected.Preview = Program.BirthSizeSnapshot(dense);
                    return new GalaxyData { stars = Array.Empty<StarData>() };
                }, request);

                Require(!setup.PreviewIsCurrent &&
                    Sync.CaptureLobby(GalaxySetupHooks.PreviewedSetup(new[] { setup })).Kind == Sync.Kind.None);
                Program.WaitForAnalysis(request);
                Require(queue.CompleteAnalysis(request) && setup.PreviewIsCurrent);
                var exportedLobby = Sync.CaptureLobby(GalaxySetupHooks.PreviewedSetup(new[] { setup }));
                Require(exportedLobby.Kind == Sync.Kind.Settings);
                var parsedLobby = WireRoundTrip(exportedLobby);
                Require(parsedLobby.Frozen.HasEdits &&
                    parsedLobby.Frozen.CentralPreviewFingerprint == dense.InputFingerprint);

                // 4. LobbyStart.Reply transitions smoothly from imported designer Settings to host's final Contract.
                WithEnvironment(UnknownSeriesBuild(), centralAvailable: true, () =>
                {
                    var lobbyStart = new LobbyStart();
                    var clientSettings = WireRoundTrip(Sync.FromSettings(baseFrozen, hostDesc));
                    Sync.Import(clientSettings);
                    Require(lobbyStart.Press(10));
                    var galaxyObj = new object();
                    Sync.NoteStart(baseFrozen, hostDesc);
                    Sync.NoteWorld(hostDesc, galaxyObj, GenerationContext.NewGame);
                    var started = Sync.StartedFor(galaxyObj);
                    var finalContract = Sync.FromContract(Generate(baseDraft, null)).WithFinal(true);
                    Sync.Reply(finalContract, started, out string ids, out byte[] payload);
                    Require(lobbyStart.Reply(lobbyStart.PendingId, ids, payload, 11) == LobbyStart.Outcome.Start);
                    Require(Sync.Current.Kind == Sync.Kind.Contract && Sync.Current.Contract.Edits != null);
                });
            }
            finally { Sync.Clear(); }
        }
    }
}
