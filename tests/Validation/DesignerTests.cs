using System;
using System.Linq;
using System.IO;
using TitanWorlds.Persistence;
using System.Runtime.CompilerServices;
using TitanWorlds.Configuration;
using TitanWorlds.Compatibility;
using TitanWorlds.Plugin;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("designer Dyson limits clear deferred moons, single giants and the native initial orbits",
                P5DysonUiTests.WithReferences(DesignerDysonGeometry));
            run("designer Dyson marker and combat fields are strict, unmarked worlds replay unchanged",
                P5DysonUiTests.WithReferences(DesignerDysonPersistence));
            run("designer integrates cleanly with 1.1.6 digests, Nebula sync, Dyson gating and preview reflection",
                P5DysonUiTests.WithReferences(IntegrationWith116));
            run("designer opens to auto-detected 0.10.x builds while gating central physics and birth flyby",
                P5DysonUiTests.WithReferences(AutoDetectedCompatibilityMatrix));
            run("designer edits coexist with wide multi-star sun spans, parallel saves and Dyson limits",
                P5DysonUiTests.WithReferences(MixedWideDesignerLifecycle));
            run("designer Nebula sync covers wide contracts, lobby pre-checks, deferred previews and LobbyStart",
                P5DysonUiTests.WithReferences(NebulaSyncWithDesignerAndWide));
            run("designer restores history only after visible rule errors are fixed",
                P5DysonUiTests.WithReferences(HistoryRules));
            run("designer astronomical layouts with hive slots reload under both save envelopes",
                P5DysonUiTests.WithReferences(Envelopes));
            run("designer birth star changes preserve explicit orbit and unedited companion", P5DysonUiTests.WithReferences(PreserveTemplate));
            run("designer single compact birth requires the guide flyby dependency", P5DysonUiTests.WithReferences(FlybyGuard));
            run("designer 22,620 ordered type combinations use bounded native samples", P5DysonUiTests.WithReferences(Matrix));
            run("designer planet tree enforces protected birth, stable keys, group locks and size boundaries", Trees);
            run("designer forced plan compilation matches 512 natural systems", NoChange);
            run("designer profile round-trips 80 systems with 32 bodies and four stellar slots", MaxProfile);
            run("designer custom birth and outer planet plans replay independently", P5DysonUiTests.WithReferences(PlanetReplay));
            run("designer reports collateral theme and seed changes after deletion by stable key",
                P5DysonUiTests.WithReferences(Differences));
            run("designer map rotation preserves every host and cycles overlapping projections", Map);
            run("designer v14 freezes host identity, rejects invalid targets and preserves v13", Profile);
            run("designer uses all 12 native types in A slots with identity retained", P5DysonUiTests.WithReferences(Primaries));
            run("designer single black hole and isolated outer quadruple round-trip with single-star defaults",
                P5DysonUiTests.WithReferences(Outer));
            run("designer birth F, giant and black hole survive contract replay and override the template count",
                P5DysonUiTests.WithReferences(Birth));
            RegisterBodyOverrideTests(run);
            RegisterWorkspaceTests(run);
            RegisterTrialTests(run);
        }

        internal static NewGameSettings Draft(int maximum = 1)
        {
            var s = NewGameSettings.CreateNaturalGeneration();
            s.Mode = GenerationMode.Master;
            s.AstrophysicalRules = false;
            s.StarCount = 20;
            s.Seed = 12345678;
            s.Master = MasterDesign.CreateGalacticTemplate(maximum);
            s.Master.Stars[0].Layout = P2Profile.CreateNewGeneration(PlanetaryLayout.CreateBirth());
            return s;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HistoryRules()
        {
            var draft = Draft();
            var edits = draft.Edits = new GalaxyEdits(draft.Seed, draft.StarCount);
            edits.Hosts.Add(17, new HostEdit { HostId = 17, Members = new[] { StarChoice.K }, Rolls = new int[1] });
            var redo = edits.Clone();
            redo.Hosts.Add(1, new HostEdit { HostId = 1, Planets = Home() });
            Require(GalaxySetupPanel.DesignRulesError(draft, redo, "invalid input") == "invalid input");
            var layout = draft.Master.Stars[0].Layout.PlanetaryLayout;
            var primaries = layout.Primaries;
            var giants = layout.Giants;
            layout.Primaries = new WeightedCount(2, 2);
            layout.Giants = new WeightedCount(2, 2);
            Require(GalaxySetupPanel.DesignRulesError(draft, edits, null) != null);
            Require(GalaxySetupPanel.DesignRulesError(draft, redo, null) != null);
            layout.Primaries = primaries;
            layout.Giants = giants;
            Require(GalaxySetupPanel.DesignRulesError(draft, redo, null) == null);
            Require(GalaxySetupPanel.DesignRulesError(draft, null, null) == null);
            Require(ReferenceEquals(edits, draft.Edits) && edits.For(1) == null && redo.For(1).Planets != null);
            redo.For(1).Planets.BirthKey = 0;
            Require(GalaxySetupPanel.DesignRulesError(draft, redo, null) != null);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Envelopes()
        {
            var s = Draft();
            s.AstrophysicalRules = true;
            var galaxy = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(1, Edit(galaxy.stars[0], StarChoice.F, StarChoice.M));
            s.Edits.Hosts.Add(5, Edit(galaxy.stars[4], StarChoice.BlackHole));
            s.Edits.For(1).Planets = Home();
            var world = Generate(s, null, true);
            Require(world.UsesAstrophysicalRules && world.UsesUndampedVeinScreening && world.UsesCombatLayout);
            Require(world.Galactic.ForHost(5).Evolution == StellarEvolution.Remnant);
            string path = Path.Combine(Path.GetTempPath(), "tw-designer-" + Guid.NewGuid().ToString("N") + ".dsv");
            string sidecar = SaveMetadataStore.SidecarPath(path);
            try
            {
                File.WriteAllText(path, "controlled fixture, not a game save");
                string hash = SaveMetadataStore.HashFile(path);
                long size = new FileInfo(path).Length;
                foreach (bool scaled in new[] { false, true })
                {
                    string json = scaled ? SaveMetadataStore.SerializeScaledFactory(world, hash, size, "1.2.0") :
                        SaveMetadataStore.Serialize(world, hash, size, "1.2.0");
                    SaveMetadataStore.WriteAtomic(sidecar, json);
                    var parsed = SaveMetadataStore.Load(path, hash);
                    if (parsed.Error != null) throw new Exception(parsed.Error);
                    Require(parsed.LegacyBuildPlane != scaled);
                    var restored = Generate(Draft(), parsed.Contract, true);
                    Require(world.ContractSha256 == restored.ContractSha256);
                    Require(SaveMetadataStore.Load(path, new string('0', 64)).Contract == null);
                    File.Delete(sidecar);
                }
            }
            finally
            {
                File.Delete(sidecar);
                File.Delete(path);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PreserveTemplate()
        {
            var s = Draft(2);
            s.Master.AutoFitCentralOrbits = false;
            var orbit = s.Master.Orbits[0];
            orbit.SeparationAu = 0.21;
            orbit.PhaseDegrees = 45;
            orbit.InclinationDegrees = 38;
            var baseline = Generate(s, null);
            var host = GalacticCentralContractTests.NativeHosts(Desc(s)).stars[0];
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(1, Edit(host, StarChoice.K, StarChoice.M));
            var result = RoundTrip(s);
            var revised = result.BirthCentral.Orbits[0];
            Require(revised.SeparationAu == orbit.SeparationAu && revised.InclinationDegrees == orbit.InclinationDegrees);
            Require(result.BirthCentral.Members[1].Seed == baseline.BirthCentral.Members[1].Seed);
            Require(result.BirthCentral.Members[0].Spectr == ESpectrType.K);
            result.Edits.For(1).Members[1] = StarChoice.RedGiant;
            Reject(() => result.ValidateStructure());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FlybyGuard()
        {
            var s = Draft();
            var host = GalacticCentralContractTests.NativeHosts(Desc(s)).stars[0];
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(1, Edit(host, StarChoice.BlackHole));
            Require(s.Freeze().RequiresDesignedPhysics);
            var world = RoundTrip(s);
            var previous = TitanWorldsPlugin.Identity;
            bool available = TitanWorldsPlugin.CentralPhysicsAvailable;
            string variant = TitanWorldsPlugin.CentralPhysicsVariant;
            string reason = TitanWorldsPlugin.CentralUnavailableReason;
            try
            {
                TitanWorldsPlugin.Identity = new BuildIdentity
                {
                    StaticVerified = true, ExactAssemblyMatched = true, ExactGameVersionMatched = true
                };
                TitanWorldsPlugin.SetCentralCompatibility(false, "", "test");
                Require(world.RequiresCentralPhysics && !world.NeedsCentralMultiStar);
                try
                {
                    P2Runtime.RequireCompatibilityForWorld(world);
                    throw new Exception("Missing flyby protection accepted.");
                }
                catch (TitanWorldsGenerationException e)
                {
                    Require(e.Stage == "Compatibility" && e.DataPath == "master.central" &&
                        e.Reason.Contains("flyby") && e.Reason.Contains("test"));
                }
                var normal = Generate(Draft(), null);
                P2Runtime.RequireCompatibilityForWorld(normal);
            }
            finally
            {
                TitanWorldsPlugin.Identity = previous;
                TitanWorldsPlugin.SetCentralCompatibility(available, variant, reason);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Matrix()
        {
            var desc = Desc(Draft());
            GalaxyData galaxy = GalacticCentralContractTests.NativeHosts(desc);
            var host = galaxy.stars[16];
            var sample = new CentralStarMember[4, 12];
            for (int slot = 0; slot < 4; slot++)
            for (int type = 0; type < 12; type++)
            {
                var spec = new MasterStar { Id = slot + 1 };
                var choice = (StarChoice)(type + 1);
                HostEdit.ApplyChoice(spec, choice);
                if (slot == 0)
                {
                    CentralStarFactory.ApplyPrimary(galaxy, host, desc, Edit(host, choice));
                    sample[slot, type] = new CentralStarMember(host);
                }
                else sample[slot, type] = new CentralStarMember(
                    CentralStarFactory.GenerateCompanion(galaxy, host, desc, spec, 435 + slot));
                Require(sample[slot, type].Matches(spec));
            }

            int total = 12, rejected = 0;
            for (int count = 2; count <= 4; count++)
            {
                var design = MasterDesign.CreateGalacticTemplate(count);
                int combinations = (int)Math.Pow(12, count);
                int accepted = 0;
                for (int code = 0; code < combinations; code++)
                {
                    int value = code;
                    var members = new CentralStarMember[count];
                    for (int slot = 0; slot < count; slot++, value /= 12)
                    {
                        int type = value % 12;
                        members[slot] = sample[slot, type];
                        if (slot > 0) HostEdit.ApplyChoice(design.Stars[slot], (StarChoice)(type + 1));
                    }
                    total++;
                    try
                    {
                        var group = new CentralMultiStarContract(design, 42, members, true, "sample", designedPrimary: true);
                        double orbit = group.PlanetaryBoundaryAu + 0.2;
                        group.SetPlanetLimits(orbit, orbit - 0.05);
                        Require(group.MaximumDysonAu - group.MinimumDysonAu >= 0.025);
                        var positions = group.PositionsAt(3271);
                        for (int i = 0; i < count; i++)
                        for (int j = i + 1; j < count; j++)
                            Require((positions[i] - positions[j]).Length > members[i].OccupiedRadiusAu + members[j].OccupiedRadiusAu);
                        accepted++;
                    }
                    catch (TitanWorldsGenerationException e) when (e.DataPath == "sample central.dyson" ||
                        e.DataPath.EndsWith(".separationAu", StringComparison.Ordinal)) { rejected++; }
                }
                Require(accepted > 0);
                Console.WriteLine($"DESIGN_MATRIX slots={count} checked={combinations} accepted={accepted} rejected={combinations - accepted}");
            }
            Require(total == 22620 && rejected > 0);
        }

        internal static PlanetTree Home()
        {
            var tree = new PlanetTree();
            var first = tree.Add(0, false, 5);
            var second = tree.Add(0, true, 2);
            tree.BirthKey = tree.Add(second.Key, false, 10).Key;
            tree.Add(second.Key, false, 4);
            tree.Add(first.Key, false, 3);
            tree.Add(0, false, 2);
            return tree;
        }

        private static void Trees()
        {
            PlanetTree home = Home();
            var before = home.Compile(true);
            Require(before.Length == 6 && before[2].Birth && before[4].ParentIndex == 0 && before[5].PrimaryOrdinal == 3);
            int key = home.EmissionOrder(true)[4].Key;
            home.Remove(home.EmissionOrder(true)[3].Key);
            Require(home.EmissionOrder(true)[3].Key == key);
            var copy = home.Clone();
            copy.Find(1).Steps = 2;
            Reject(() => copy.Validate(true));
            Reject(() => home.Remove(home.BirthKey));
            Reject(() => home.Reparent(home.BirthKey, 1));
            copy = home.Clone();
            copy.Remove(6);
            Reject(() => copy.Validate(true));
            home.Reparent(key, 2);
            home.Validate(true);
            Require(home.Find(key).Parent == 2);
            home.Find(2).GroupLocked = true;
            Reject(() => home.Remove(key));
            Require(!home.Reroll(home.Find(key), PlanetaryLayout.CreateBirth(), 4, 1));
            home.Find(2).GroupLocked = false;
            copy = PlanetTree.Read(JsonValue.Parse(home.ToJson().ToJson()));
            for (int i = 0; i < 12; i++)
            {
                Require(home.Reroll(home.Find(key), PlanetaryLayout.CreateBirth(), 4, 1));
                Require(copy.Reroll(copy.Find(key), PlanetaryLayout.CreateBirth(), 4, 1));
                Require(home.ToJson().ToJson() == copy.ToJson().ToJson() && home.Find(1).Roll == 0);
            }
            var full = new PlanetTree();
            for (int i = 0; i < 16; i++) full.Add(0, false, 10);
            for (int i = 0; i < 16; i++) full.Add(1 + i / 8, false, 10);
            full.Validate(false);
            Reject(() => full.Add(0, false, 2));
            full.Reparent(17, 2);
            Reject(() => full.Validate(false));
        }

        private static void NoChange()
        {
            for (int seed = 1; seed <= 256; seed++)
            foreach (int star in new[] { 0, 7 })
            {
                var layout = star == 0 ? PlanetaryLayout.CreateBirth() : PlanetaryLayout.CreatePeripheral();
                layout.BirthSizeSteps = seed % 9 + 2;
                var plan = NaturalLayoutPlanner.PlanStar(seed, star, seed + 42, layout);
                var snapshots = plan.Select(b => new PlanetSnapshot
                {
                    Id = (star + 1) * 100 + b.Index + 1, OrbitIndex = b.OrbitIndex, OrbitAround = b.ParentOrdinal,
                    ParentPlanetId = b.IsMoon ? (star + 1) * 100 + b.ParentIndex + 1 : 0,
                    RealRadius = b.Gas ? b.GasScale * 80 : b.TerrestrialRadius,
                    Type = b.Gas ? "Gas" : "Desert", GasItems = b.Gas ? new[] { 1120, 1121 } : null
                }).ToArray();
                var galaxy = new GalaxySnapshot { BirthPlanetId = 103, StarCount = 1,
                    Stars = new[] { new StarSnapshot { Id = star + 1, Planets = snapshots } } };
                var preview = GalaxyPreview.FromSnapshot(galaxy).Systems[0];
                PlanetTree tree = PlanetTree.Capture(preview);
                var inherited = new DesignerSystem(star + 1, null, preview);
                var captured = new DesignerSystem(star + 1,
                    new HostEdit { HostId = star + 1, NativeSeed = preview.NativeSeed, Planets = tree }, preview);
                Require(!captured.Mismatch && inherited.Rows.Count == captured.Rows.Count);
                foreach (var row in inherited.Rows)
                {
                    var target = inherited.CaptureSelection(tree, row.Target);
                    Require(captured.Find(target)?.Result?.Id == row.Result.Id &&
                        captured.Find(target).Address == row.Address);
                }
                BodySpec[] replay = tree.Compile(star == 0);
                Require(replay.Length == plan.Length);
                for (int i = 0; i < plan.Length; i++)
                {
                    var a = plan[i];
                    var b = replay[i];
                    Require(a.Index == b.Index && a.PrimaryOrdinal == b.PrimaryOrdinal && a.IsMoon == b.IsMoon &&
                        a.ParentOrdinal == b.ParentOrdinal && a.ParentIndex == b.ParentIndex && a.MoonSlot == b.MoonSlot &&
                        a.OrbitIndex == b.OrbitIndex && a.Birth == b.Birth && a.Gas == b.Gas && a.SizeSteps == b.SizeSteps);
                }
            }
        }

        private static void MaxProfile()
        {
            var s = Draft(4);
            s.StarCount = 80;
            s.Edits = new GalaxyEdits(s.Seed, 80);
            for (int id = 1; id <= 80; id++)
            {
                var tree = Home();
                for (int i = 0; i < 13; i++) tree.Add(0, false, 10);
                for (int i = 0; i < 13; i++) tree.Add(7 + i, false, 10);
                if (id != 1) tree.BirthKey = 0;
                var edit = new HostEdit { HostId = id, NativeSeed = id * 39, Planets = tree };
                edit.Resize(4);
                s.Edits.Hosts.Add(id, edit);
            }
            string json = UserProfileJson.Serialize(s);
            Require(json.Length > UserProfileJson.MaximumLength && json.Length < UserProfileJson.DesignLengthFor(80));
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(json)) == json);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlanetReplay()
        {
            var s = Draft();
            var galaxy = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var home = Edit(galaxy.stars[0]);
            home.Planets = Home();
            s.Edits.Hosts.Add(1, home);
            var outer = Edit(galaxy.stars[9], StarChoice.K, StarChoice.M);
            outer.Planets = new PlanetTree();
            outer.Planets.Add(0, false, 10);
            s.Edits.Hosts.Add(10, outer);
            var world = RoundTrip(s);
            Require(world.Stars[0].Bodies[2].Birth && world.Stars[0].Bodies[2].Radius == 1000);
            Require(world.Stars[9].Bodies.Length == 1 && world.Stars[9].Bodies[0].Radius == 1000);
            Require(world.LayoutFor(8).PlanetaryLayout.Primaries.Minimum == 2 && world.LayoutFor(9).PlanetaryLayout.Primaries.Minimum == 1);
            world.Master.Stars[0].Layout.PlanetaryLayout.BirthSizeSteps = 2;
            Reject(() => world.ValidateStructure());
            world.Master.Stars[0].Layout.PlanetaryLayout.BirthSizeSteps = 10;
            world.ValidateStructure();
            world.Stars[9].Bodies[0].GenSeed++;
            Reject(() => world.ValidateStructure());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Differences()
        {
            var before = new GalaxyEdits(1, 20);
            var host = new HostEdit { HostId = 1, Planets = Home() };
            before.Hosts.Add(1, host);
            var after = before.Clone();
            after.For(1).Planets.Remove(4);
            GalaxyPreview Preview(GalaxyEdits edits, int theme)
            {
                var planets = edits.For(1).Planets.Compile(true).Select(p => new PlanetSnapshot
                {
                    Id = 101 + p.Index, Seed = 123 + p.Index, OrbitIndex = p.OrbitIndex,
                    OrbitAround = p.ParentOrdinal, ParentPlanetId = p.IsMoon ? 101 + p.ParentIndex : 0,
                    Theme = 1, RealRadius = p.TerrestrialRadius
                }).ToArray();
                return GalaxyPreview.FromSnapshot(new GalaxySnapshot { StarCount = 2, BirthPlanetId = 103,
                    Stars = new[] { new StarSnapshot { Id = 1, Planets = planets },
                        new StarSnapshot { Id = 2, Planets = new[] { new PlanetSnapshot { Id = 201, Theme = theme } } } } });
            }
            var a = Preview(before, 3);
            var b = Preview(after, 5);
            var difference = DesignerChanges.Compare(a, before, b, after);
            Require(difference.Hosts.SequenceEqual(new[] { 1, 2 }) && difference.Themes == 1 &&
                difference.Seeds == 2 && difference.Removed == 1 && difference.Added == 0 && difference.Resized == 0);
            Require(difference.RemovedByHost[1] == 1 && !difference.Bodies.ContainsKey(DesignerTarget.Body(1, 4)));
            Require((difference.Bodies[DesignerTarget.Body(1, 5)] & BodyChange.Seed) != 0);
            Require(difference.Bodies[DesignerTarget.Inherited(2, 201)] == BodyChange.Theme);
            var reset = DesignerChanges.Compare(b, after, a, null);
            Require(reset.ResetHosts.Contains(1) && !reset.Bodies.Keys.Any(t => t.Host == 1));
            Require(DesignerChanges.Compare(a, before, a, before).Hosts.Count == 0);
        }

        private static void Map()
        {
            var snapshot = new GalaxySnapshot
            {
                StarCount = 3, BirthStarId = 1, Stars = new[] {
                    new StarSnapshot { Id = 1, Seed = 123 },
                    new StarSnapshot { Id = 2, Y = 3, X = 5, Seed = 234 },
                    new StarSnapshot { Id = 3, Y = -3, X = 5, Seed = 345 } }
            };
            var preview = GalaxyPreview.FromSnapshot(snapshot);
            var map = new DesignerMap(preview.Systems);
            Require(map.Pick(0, 0, 0.01, 0, 0, 1) == 1);
            Require(map.Pick(5 / map.Radius, 0, 0.01, 0, 0, 1) == 2);
            Require(map.Pick(5 / map.Radius, 0, 0.01, 0, 0, 2) == 3);
            Require(map.Pick(-3, 0, 0.02, 0, 0, 3) == 0);
            foreach (var star in preview.Systems)
            {
                var p = map.Project(star, 1.7, 0.42);
                Require(p.X * p.X + p.Y * p.Y <= 1.00001);
                Require(map.Pick(p.X, p.Y, 0.02, 1.7, 0.42, 1) == star.StarId);
            }
            Require(preview.Systems[2].NativeSeed == 345);
        }

        private static void Profile()
        {
            var s = Draft();
            string vanilla = UserProfileJson.Serialize(s);
            Require(JsonValue.Parse(vanilla).Get("schemaVersion").AsInt() == 13);
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var edit = new HostEdit { HostId = 17, NativeSeed = 596 };
            edit.Resize(4);
            edit.Members[0] = StarChoice.K;
            s.Edits.Hosts.Add(17, edit);
            var frozen = s.Freeze();
            string json = UserProfileJson.Serialize(s);
            Require(JsonValue.Parse(json).Get("schemaVersion").AsInt() == 14);
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(json)) == json);
            s.Clone().Edits.For(17).Members[0] = StarChoice.F;
            Require(s.Edits.For(17).Members[0] == StarChoice.K);
            edit.Members[0] = StarChoice.BlackHole;
            Require(frozen.CopyEdits().For(17).Members[0] == StarChoice.K);
            s.Seed++;
            Reject(s.Validate);
            Reject(() => UserProfileJson.Parse(json.Replace("\"host\":17", "\"host\":21")));
            Reject(() => UserProfileJson.Parse(json.Replace("\"choice\":\"K\"", "\"choice\":\"unknown\"")));
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(vanilla)) == vanilla);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Primaries()
        {
            var desc = Desc(Draft());
            GalaxyData galaxy = GalacticCentralContractTests.NativeHosts(desc);
            foreach (var i in new[] { 0, 16 })
            {
                StarData host = galaxy.stars[i];
                int seed = host.seed;
                double x = host.position.x;
                float coefficient = host.resourceCoef;
                int initial = host.initialHiveCount;
                foreach (StarChoice choice in Enum.GetValues(typeof(StarChoice)))
                {
                    if (choice == StarChoice.Auto || choice > StarChoice.BlackHole) continue;
                    var edit = Edit(host, choice);
                    var source = CentralStarFactory.ApplyPrimary(galaxy, host, desc, edit).Value;
                    Require(host.id == i + 1 && host.index == i && host.seed == seed && host.position.x == x &&
                        host.resourceCoef == coefficient && host.initialHiveCount == initial && host.galaxy == galaxy);
                    Require(source.Type == host.type && source.Spectr == host.spectr && source.Mass == host.mass);
                    if (choice <= StarChoice.O) Require(host.type == EStarType.MainSeqStar && host.spectr.ToString() == choice.ToString());
                    if (choice == StarChoice.BlackHole) Require(host.type == EStarType.BlackHole && host.temperature == 0);
                    edit.NativeSeed++;
                    Reject(() => CentralStarFactory.ApplyPrimary(galaxy, host, desc, edit));
                }
            }
        }

        private static GameDesc Desc(NewGameSettings s) => new GameDesc
            { galaxySeed = s.Seed, starCount = s.StarCount, isPeaceMode = true, starNameLCID = 2052 };

        private static HostEdit Edit(StarData host, params StarChoice[] stars) =>
            new HostEdit { HostId = host.id, NativeSeed = host.seed, Members = stars, Rolls = new int[stars.Length] };

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Outer()
        {
            var s = Draft();
            var galaxy = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(17, Edit(galaxy.stars[16], StarChoice.K, StarChoice.M, StarChoice.WhiteDwarf, StarChoice.M));
            s.Edits.Hosts.Add(5, Edit(galaxy.stars[4], StarChoice.BlackHole));
            var world = RoundTrip(s);
            Require(world.NeedsCentralMultiStar && world.BirthCentral == null);
            Require(world.Galactic.ForHost(5).PrimaryType == EStarType.BlackHole && world.Galactic.ForHost(5).Central == null);
            Require(world.Galactic.ForHost(17).Central.Members[2].Type == EStarType.WhiteDwarf);
            Require(world.Galactic.Systems.All(row => row.Count == (row.HostId == 17 ? 4 : 1)));
            var broken = P2ContractJson.FromRoundTrip(world);
            broken.Get("designer").Get("hosts").Items[0].Get("members").Items.Clear();
            Reject(() => P2ContractJson.FromJson(broken));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Birth()
        {
            foreach (var choice in new[] { StarChoice.F, StarChoice.RedGiant, StarChoice.BlackHole })
            foreach (int count in new[] { 1, 2 })
            {
                var s = Draft(2);
                var host = GalacticCentralContractTests.NativeHosts(Desc(s)).stars[0];
                s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
                s.Edits.Hosts.Add(1, count == 1 ? Edit(host, choice) : Edit(host, choice, StarChoice.M));
                var world = RoundTrip(s);
                Require(world.Galactic.ForHost(1).Count == count && world.BirthPlanetId == 103);
                Require(world.HasCentralMultiStar == (count > 1));
            }
        }

        /// <summary>A valid 20-system designed contract with one edited home host.</summary>
        internal static P2Contract SampleWorld()
        {
            var s = Draft();
            var galaxy = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var home = Edit(galaxy.stars[0]);
            home.Planets = Home();
            s.Edits.Hosts.Add(1, home);
            return RoundTrip(s);
        }

        private static P2Contract RoundTrip(NewGameSettings s)
        {
            var created = Generate(UserProfileJson.Parse(UserProfileJson.Serialize(s)), null);
            string json = P2ContractJson.ToCanonicalJson(created);
            Require(JsonValue.Parse(json).Get("schemaVersion").AsInt() == 10);
            var restored = P2ContractJson.FromJson(JsonValue.Parse(json));
            Require(P2ContractJson.ComputeInputFingerprint(restored) == created.InputFingerprint);
            Require(P2ContractJson.ComputeContractSha256(restored) == created.ContractSha256);
            Generate(Draft(), restored);
            Require(json == P2ContractJson.ToCanonicalJson(restored));
            return restored;
        }

        // Native stellar generation, controlled orbital fixtures. No Player or terrain is simulated here.
        private static P2Contract Generate(NewGameSettings s, P2Contract restored, bool combat = false,
            bool legacyDyson = false, Action<GalaxyData, P2Contract> inspect = null)
        {
            var desc = Desc(s);
            GalaxyData galaxy = GalacticCentralContractTests.NativeHosts(desc);
            desc.isPeaceMode = !combat;
            var world = restored ?? P2Runtime.PrepareNewSurfaceContract(s.Layout, s.Master, s.AstrophysicalRules == true);
            if (restored == null)
            {
                world.AttachEdits(s.Freeze().CopyEdits());
                if (legacyDyson) world.UsesDesignerDysonLimits = false;
                world.Input = new GenerationInput { AlgorithmVersion = P2Contract.CustomGalaxyAlgorithm,
                    Seed = s.Seed, RequestedStarCount = s.StarCount, ResourceMultiplier = 1, IsPeaceMode = !combat,
                    Combat = combat ? new CombatSnapshot() : null };
                world.UsesCombatLayout = combat;
                var themes = new System.Collections.Generic.List<int> { 1, 2 };
                if (world.Edits != null)
                {
                    foreach (HostEdit hostEdit in world.Edits.Hosts.Values)
                        if (hostEdit.Planets != null)
                            foreach (DesignBody body in hostEdit.Planets.Nodes)
                                if (body.ThemeId > 0 && !themes.Contains(body.ThemeId)) themes.Add(body.ThemeId);
                }
                world.EffectiveThemeIds = themes.ToArray();
                world.Input.EffectiveThemeIds = world.EffectiveThemeIds;
                world.Stars = new StarContract[galaxy.starCount];
                world.BirthStarId = 1;
                world.BirthPlanetId = 103;
            }
            try
            {
                foreach (var host in galaxy.stars)
                {
                    var group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, world, restored != null);
                    int i = host.index;
                    if (restored == null)
                    {
                        world.Stars[i] = GalacticCentralContractTests.SettlePlanetFixture(
                            world.LayoutFor(i), host, group?.Contract, ContractFactory.CreateForWorld(world, i, host.seed),
                            world.UsesDesignerDysonLimitsFor(host.id));
                        foreach (BodyContract b in world.Stars[i].Bodies)
                            if (b.ThemeOverride > 0) b.ThemeId = b.ThemeOverride;
                    }
                    StarContract row = world.Stars[i];
                    if (restored == null && world.UsesAstrophysicalRules)
                    {
                        // No terrain in the host. Model the documented no-suitable-land result.
                        row.Evolution = StellarEvolutionRules.ForHost(host.type, group?.Contract);
                        row.UnavailableReserves = row.Evolution & (StellarEvolution.Remnant | StellarEvolution.WhiteDwarfCompanion);
                        foreach (BodyContract body in row.Bodies)
                            body.Surface = AstrophysicalThemeRules.FreezeSurface(body, 1f);
                    }
                    if (restored == null && combat)
                        row.HiveOrbits = CombatHiveOrbitPlanner.Plan(host.id, s.Seed, host.seed,
                            group?.Contract.TotalMass ?? host.mass, host.orbitScaler, CombatHiveOrbitPlanner.NativeLocalReachAu,
                            Array.Empty<CombatRadialBand>(), StarGen.hiveOrbitRadius);
                    CentralMultiStarRuntime.Finish(galaxy, group, world.Stars[i], world, restored != null);
                }
                if (restored == null && !world.UsesNaturalLayout)
                    world.BirthPlanetId = ContractFactory.BirthPlanetId(world.Stars[0]);
                world.ValidateStructure();
                CentralMultiStarRuntime.ValidateGalaxy(galaxy, world);
                world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
                world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
                inspect?.Invoke(galaxy, world);
                return world;
            }
            finally { CentralMultiStarRuntime.Unregister(galaxy); }
        }

        private static void Require(bool value, [CallerLineNumber] int line = 0)
        {
            if (!value) throw new Exception("Designer assertion at " + line);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (TitanWorldsGenerationException) { return; }
            catch (FormatException) { return; }
            throw new Exception("Invalid design accepted");
        }
    }
}
