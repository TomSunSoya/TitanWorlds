using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void RegisterBodyOverrideTests(Action<string, Action> run)
        {
            run("designer body overrides preserve legacy JSON and round-trip strictly",
                P5DysonUiTests.WithReferences(BodyOverridesSerializationAndValidation));
            run("designer theme overrides validate roles and preserve birth planet ID",
                P5DysonUiTests.WithReferences(ThemeOverrideAndBirthIds));
            run("designer automatic theme follows only the current preview across role changes",
                P5DysonUiTests.WithReferences(AutomaticThemeFollowsPreview));
            run("designer rotation overrides match native traits, preserve MultipleSatellites and validate",
                P5DysonUiTests.WithReferences(RotationOverrideAndValidation));
            run("designer vein overrides transpile all five algorithms and respect exclusions and Oil rescue",
                P5DysonUiTests.WithReferences(VeinOverridesAndTranspiler));
            run("white dwarf reserves respect all subsets of the three allowed ores",
                P5DysonUiTests.WithReferences(DwarfOreSubsets));
            run("designer diff reports rotation and vein override edits",
                P5DysonUiTests.WithReferences(DesignerChangesRotationsAndVeins));
        }

        private static void DwarfOreSubsets()
        {
            var ores = new[] { EVeinType.Diamond, EVeinType.Fractal, EVeinType.Grat };
            for (int mask = 0; mask < 8; mask++)
            {
                // Exclude Iron too, so even the three-ore case uses the filtered branch.
                uint excluded = 1u << (int)EVeinType.Iron;
                for (int i = 0; i < ores.Length; i++)
                    if ((mask & (1 << i)) != 0) excluded |= 1u << (int)ores[i];
                var allowed = ores.Where(t => (excluded & (1u << (int)t)) == 0).ToArray();
                bool sawPair = false;
                for (int seed = 0; seed < 32; seed++)
                {
                    var planet = new PlanetData { id = 201, galaxy = new GalaxyData(), waterItemId = 0 };
                    planet.star = new StarData { id = 2, planets = new[] { planet } };
                    var body = new BodyContract { ExcludeVeins = excluded };
                    var host = new StarContract { Bodies = new[] { body } };
                    var world = new P2Contract { Input = new GenerationInput { Seed = seed, ResourceMultiplier = 1 } };
                    CompanionRareVeinEnricher.PrepareHost(planet.star, host, world,
                        StellarEvolution.WhiteDwarfCompanion, restoring: false);
                    var goals = body.EvolutionVeins ?? Array.Empty<EvolutionVeinGoal>();
                    Require(allowed.Length == 0 ? goals.Length == 0 : goals.Length >= 1 && goals.Length <= 2);
                    Require(goals.All(g => allowed.Contains(g.Type) && g.Guaranteed));
                    Require(goals.Select(g => g.Type).Distinct().Count() == goals.Length);
                    sawPair |= goals.Length == 2;
                }
                Require(sawPair == (allowed.Length > 1));
            }
        }

        private static void AutomaticThemeFollowsPreview()
        {
            var tree = Home();
            var selected = tree.Children(0)[2];
            var queue = new PreviewRequests();
            var settings = NewGameSettings.CreateNaturalGeneration();
            int Displayed(int key) => UI.GalaxySetupPanel.AutoThemeId(queue, tree, 1, key);
            GalaxyPreview Snapshot(int theme)
            {
                var bodies = tree.EmissionOrder(true).Select((n, i) => new PlanetSnapshot
                {
                    Id = 101 + i, Type = n.Giant ? "Gas" : "Desert",
                    Theme = n == selected ? theme : 10 + i
                }).ToArray();
                return GalaxyPreview.FromSnapshot(new GalaxySnapshot
                {
                    StarCount = 1, BirthPlanetId = 103,
                    Stars = new[] { new StarSnapshot { Id = 1, Planets = bodies } }
                });
            }

            var first = queue.BeginImmediate(settings.Freeze());
            Require(queue.Complete(first, Snapshot(6)) && Displayed(selected.Key) == 6);
            Require(Displayed(tree.BirthKey) == 12 && Displayed(-1) == 0);
            selected.Giant = true;
            Require(Displayed(selected.Key) == 0);
            queue.Schedule(settings, 0);
            Require(Displayed(selected.Key) == 0);
            Require(queue.TryTake(1, out var giant) && Displayed(selected.Key) == 0);
            var previous = Snapshot(2);
            Require(queue.Complete(giant, previous) && Displayed(selected.Key) == 2);
            selected.Giant = false;
            var stale = queue.BeginImmediate(settings.Freeze());
            var rocky = queue.BeginImmediate(settings.Freeze());
            Require(!queue.Complete(stale, previous) && Displayed(selected.Key) == 0);
            Require(queue.Complete(rocky, Snapshot(9)) && Displayed(selected.Key) == 9);
            selected.ThemeId = 6;
            Require(Displayed(selected.Key) == 0);
            selected.ThemeId = 0;
            var failed = queue.BeginImmediate(settings.Freeze());
            Require(queue.Fail(failed, "test") && Displayed(selected.Key) == 0);
            queue.Cancel();
            Require(Displayed(selected.Key) == 0);
        }

        private static void WithMockThemes(Action action)
        {
            FieldInfo themesField = typeof(LDB).GetField("_themes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            object prevThemes = themesField.GetValue(null);
            int[] prevIds = ThemeProto.themeIds;
            try
            {
                var arr = new[]
                {
                    MakeTheme(1, "Mediterranean", EPlanetType.Ocean, 1000, new[] { 1 }),
                    MakeTheme(2, "Gas Giant", EPlanetType.Gas, 0, new[] { 0 }, new[] { 1120, 1121 }),
                    MakeTheme(3, "Ice Giant", EPlanetType.Gas, 0, new[] { 0 }, new[] { 1011, 1120 }),
                    MakeTheme(6, "Arid Desert", EPlanetType.Desert, 0, new[] { 2 }),
                    MakeTheme(9, "Volcanic Ash", EPlanetType.Vocano, -1, new[] { 4 }),
                    MakeTheme(16, "Waterworld", EPlanetType.Ocean, 1000, new[] { 7 })
                };
                var dict = new Dictionary<int, int>();
                for (int i = 0; i < arr.Length; i++) dict[arr[i].ID] = i;
                var set = (ThemeProtoSet)RuntimeHelpers.GetUninitializedObject(typeof(ThemeProtoSet));
                typeof(ProtoSet<ThemeProto>).GetField("dataArray", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(set, arr);
                typeof(ProtoSet<ThemeProto>).GetField("dataIndices", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(set, dict);
                typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(set, new IntPtr(1));
                themesField.SetValue(null, set);
                ThemeProto.themeIds = arr.Select(t => t.ID).ToArray();
                action();
            }
            finally
            {
                if (themesField.GetValue(null) is ThemeProtoSet mock)
                    typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(mock, IntPtr.Zero);
                themesField.SetValue(null, prevThemes);
                ThemeProto.themeIds = prevIds;
            }
        }

        private static ThemeProto MakeTheme(int id, string name, EPlanetType type, int water, int[] algos, int[] gasItems = null) =>
            new ThemeProto
            {
                ID = id,
                Name = name,
                PlanetType = type,
                WaterItemId = water,
                Algos = algos,
                GasItems = gasItems,
                RareVeins = Array.Empty<int>(),
                RareSettings = Array.Empty<float>()
            };

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BodyOverridesSerializationAndValidation()
        {
            var s = Draft();
            var galaxy = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var edit = Edit(galaxy.stars[0]);
            edit.Planets = Home();
            s.Edits.Hosts.Add(1, edit);

            // Default/unedited bodies must omit all four optional JSON fields.
            string legacyTreeJson = edit.Planets.ToJson().ToJson();
            Require(!legacyTreeJson.Contains("\"theme\"") && !legacyTreeJson.Contains("\"rotation\"") &&
                    !legacyTreeJson.Contains("\"includeVeins\"") && !legacyTreeJson.Contains("\"excludeVeins\""));
            string legacyProfile = UserProfileJson.Serialize(s);
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(legacyProfile)) == legacyProfile);

            // Apply valid overrides across rocky primary, giant, birth moon and outer moon.
            var first = edit.Planets.Find(1);
            first.ThemeId = 9;
            first.Rotation = BodyRotationChoice.TidalLocked;
            first.IncludeVeins = (1u << (int)EVeinType.Mag) | (1u << (int)EVeinType.Oil);
            first.ExcludeVeins = 1u << (int)EVeinType.Coal;

            var giant = edit.Planets.Find(2);
            giant.ThemeId = 3;
            giant.Rotation = BodyRotationChoice.LaySide;

            var birth = edit.Planets.Find(edit.Planets.BirthKey);
            birth.ThemeId = 6;
            birth.Rotation = BodyRotationChoice.ClockwiseRotate;
            birth.IncludeVeins = 1u << (int)EVeinType.Fractal;

            string profileJson = UserProfileJson.Serialize(s);
            Require(JsonValue.Parse(profileJson).Get("schemaVersion").AsInt() == 14);
            var reparsed = UserProfileJson.Parse(profileJson);
            Require(UserProfileJson.Serialize(reparsed) == profileJson);

            // Nebula HostWorldSync Settings round-trip preserves body overrides.
            var frozen = s.Freeze();
            var hw = HostWorldSync.FromSettings(frozen, Desc(s));
            Require(hw.Kind == HostWorldSync.Kind.Settings);
            var restoredHw = HostWorldSync.Parse(EncodeHostWorld(hw));
            var hwBirth = restoredHw.Frozen.CopyEdits().For(1).Planets.Find(birth.Key);
            Require(hwBirth.ThemeId == 6 && hwBirth.Rotation == BodyRotationChoice.ClockwiseRotate &&
                    hwBirth.IncludeVeins == (1u << (int)EVeinType.Fractal));

            // Contract v10 round-trip preserves identical hashes and hydrates in-memory overrides.
            var world = RoundTrip(s);
            ContractFactory.HydrateDesignOverrides(world, world.Stars[0]);
            Require(world.Stars[0].Bodies[0].ThemeOverride == 9 &&
                    world.Stars[0].Bodies[0].Rotation == BodyRotationChoice.TidalLocked &&
                    world.Stars[0].Bodies[0].IncludeVeins == first.IncludeVeins &&
                    world.Stars[0].Bodies[0].ExcludeVeins == first.ExcludeVeins);

            // Role-switch cleanup resets theme, giant veins and tidal/resonance.
            var roleTest = giant.Clone();
            roleTest.Giant = true;
            roleTest.ThemeId = 3;
            roleTest.Rotation = BodyRotationChoice.TidalLocked2;
            roleTest.IncludeVeins = 1u << (int)EVeinType.Iron;
            roleTest.ClearIncompatibleForRole();
            Require(roleTest.ThemeId == 0 && roleTest.Rotation == BodyRotationChoice.Auto &&
                    roleTest.IncludeVeins == 0 && roleTest.ExcludeVeins == 0);
            var toRocky = first.Clone();
            toRocky.Giant = false;
            toRocky.ClearIncompatibleForRole();
            Require(toRocky.ThemeId == 0 && toRocky.Rotation == BodyRotationChoice.TidalLocked && toRocky.IncludeVeins == first.IncludeVeins);

            // Validation rejects invalid birth theme, giant tidal lock, giant veins, conflicting/out-of-range masks.
            void ExpectTreeInvalid(Action<PlanetTree> mutate)
            {
                var bad = edit.Planets.Clone();
                mutate(bad);
                Reject(() => bad.Validate(true));
            }
            ExpectTreeInvalid(t => t.Find(t.BirthKey).ThemeId = PlanetTree.WaterworldThemeId);
            ExpectTreeInvalid(t => t.Find(2).Rotation = BodyRotationChoice.TidalLocked);
            ExpectTreeInvalid(t => t.Find(2).Rotation = BodyRotationChoice.TidalLocked2);
            ExpectTreeInvalid(t => t.Find(2).Rotation = BodyRotationChoice.TidalLocked4);
            ExpectTreeInvalid(t => t.Find(2).IncludeVeins = 1u << (int)EVeinType.Iron);
            ExpectTreeInvalid(t => t.Find(2).ExcludeVeins = 1u << (int)EVeinType.Copper);
            ExpectTreeInvalid(t => { t.Find(1).IncludeVeins = 1u << 1; t.Find(1).ExcludeVeins = 1u << 1; });
            ExpectTreeInvalid(t => t.Find(1).IncludeVeins = 1u);
            ExpectTreeInvalid(t => t.Find(1).ExcludeVeins = 1u << 15);
            ExpectTreeInvalid(t => t.Find(1).ThemeId = -1);

            // Strict JSON reader rejects explicit defaults, unknown fields, duplicate keys and conflicting masks.
            string sample = edit.Planets.ToJson().ToJson();
            Reject(() => PlanetTree.Read(JsonValue.Parse(sample.Replace("\"theme\":9", "\"theme\":0"))));
            Reject(() => PlanetTree.Read(JsonValue.Parse(sample.Replace("\"rotation\":\"TidalLocked\"", "\"rotation\":\"Auto\""))));
            Reject(() => PlanetTree.Read(JsonValue.Parse(sample.Replace("\"rotation\":\"TidalLocked\"", "\"rotation\":\"Unknown\""))));
            Reject(() => PlanetTree.Read(JsonValue.Parse(sample.Replace("\"theme\":9", "\"theme\":9,\"extra\":1"))));
            Reject(() => PlanetTree.Read(JsonValue.Parse(sample.Replace("\"theme\":9", "\"theme\":9,\"theme\":6"))));
            Reject(() => PlanetTree.Read(JsonValue.Parse(sample.Replace("\"excludeVeins\":64", "\"excludeVeins\":16384"))));

            // Worst-case 80 systems × 32 bodies (2,560 bodies) all carrying overrides must stay under 512 KiB.
            var max = Draft(4);
            max.StarCount = 80;
            max.Edits = new GalaxyEdits(max.Seed, 80);
            for (int id = 1; id <= 80; id++)
            {
                var tree = Home();
                for (int i = 0; i < 13; i++) tree.Add(0, false, 10);
                for (int i = 0; i < 13; i++) tree.Add(7 + i, false, 10);
                if (id != 1) tree.BirthKey = 0;
                foreach (DesignBody body in tree.Nodes)
                {
                    body.ThemeId = body.Giant ? 3 : 6;
                    body.Rotation = body.Giant ? BodyRotationChoice.ClockwiseRotate : BodyRotationChoice.TidalLocked4;
                    if (!body.Giant)
                    {
                        body.IncludeVeins = 0x5554u;
                        body.ExcludeVeins = 0x2AAAu;
                    }
                }
                var h = new HostEdit { HostId = id, NativeSeed = id * 39, Planets = tree };
                h.Resize(4);
                max.Edits.Hosts.Add(id, h);
            }
            string maxJson = UserProfileJson.Serialize(max);
            Require(maxJson.Length < UserProfileJson.DesignLengthFor(80));
            Require(UserProfileJson.Serialize(UserProfileJson.Parse(maxJson)) == maxJson);
        }

        private static byte[] EncodeHostWorld(HostWorldSync.HostWorld hw)
        {
            using (var ms = new System.IO.MemoryStream())
            {
                using (var bw = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8, true))
                    HostWorldSync.Write(bw, hw);
                return ms.ToArray();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThemeOverrideAndBirthIds()
        {
            WithMockThemes(() =>
            {
                var rocky = ThemeCatalog.EligibleThemes(false, false);
                var birthRocky = ThemeCatalog.EligibleThemes(false, true);
                var giants = ThemeCatalog.EligibleThemes(true, false);
                Require(rocky.Any(t => t.Id == 16) && !birthRocky.Any(t => t.Id == 16));
                Require(giants.Count == 2 && giants.Any(t => !t.IsIceGiant) && giants.Any(t => t.IsIceGiant));

                int[] pool = ThemeProto.themeIds;
                Require(ThemeCatalog.ValidateOverride(9, false, false, pool, "test") == 9);
                Require(ThemeCatalog.ValidateOverride(6, false, true, pool, "test") == 6);
                Require(ThemeCatalog.ValidateOverride(3, true, false, pool, "test") == 3);
                Reject(() => ThemeCatalog.ValidateOverride(2, false, false, pool, "test"));
                Reject(() => ThemeCatalog.ValidateOverride(6, true, false, pool, "test"));
                Reject(() => ThemeCatalog.ValidateOverride(16, false, true, pool, "test"));
                Reject(() => ThemeCatalog.ValidateOverride(999, false, false, pool, "test"));
                Reject(() => ThemeCatalog.ValidateOverride(9, false, false, new[] { 1, 2 }, "test"));

                // Verify SelectTheme forces the designed override for rocky, giant (gas->ice) and birth worlds.
                var star = new StarData { id = 1, index = 0, planets = new PlanetData[4] };
                var planet = new PlanetData { id = 101, index = 0, star = star, type = EPlanetType.Ocean };
                star.planets[0] = planet;
                var selectMethod = typeof(AstrophysicalThemePatches).GetMethod("SelectTheme", BindingFlags.Static | BindingFlags.NonPublic);
                var bodyField = typeof(AstrophysicalThemePatches).GetField("_body", BindingFlags.Static | BindingFlags.NonPublic);
                var restoreField = typeof(AstrophysicalThemePatches).GetField("_restoring", BindingFlags.Static | BindingFlags.NonPublic);
                try
                {
                    restoreField.SetValue(null, false);
                    bodyField.SetValue(null, new BodyContract { ThemeOverride = 6, Gas = false, Birth = true });
                    int picked = (int)selectMethod.Invoke(null, new object[] { new List<int> { 1 }, 0, planet, pool, 0.5 });
                    Require(picked == 6);
                    bodyField.SetValue(null, new BodyContract { ThemeOverride = 3, Gas = true });
                    picked = (int)selectMethod.Invoke(null, new object[] { new List<int> { 2 }, 0, planet, pool, 0.5 });
                    Require(picked == 3);
                    // Duplicate theme on same host is allowed.
                    planet.theme = 6;
                    var p2 = new PlanetData { id = 102, index = 1, star = star, type = EPlanetType.Desert };
                    star.planets[1] = p2;
                    bodyField.SetValue(null, new BodyContract { ThemeOverride = 6, Gas = false });
                    picked = (int)selectMethod.Invoke(null, new object[] { new List<int> { 9 }, 0, p2, pool, 0.1 });
                    Require(picked == 6);
                }
                finally
                {
                    bodyField.SetValue(null, null);
                    restoreField.SetValue(null, false);
                }

                // Verify UniverseGen.CreateGalaxy transpiler patches exactly one birthPlanetId assertion.
                MethodInfo createGalaxy = typeof(UniverseGen).GetMethod("CreateGalaxy",
                    BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(GameDesc) }, null);
                var cgSource = P5DysonUiTests.OriginalInstructions(createGalaxy);
                var cgTranspiler = typeof(CreateGalaxyPatch).GetMethod("PreserveDesignedBirthIds", BindingFlags.Static | BindingFlags.NonPublic);
                var cgPatched = ((System.Collections.IEnumerable)cgTranspiler.Invoke(null, new object[] { cgSource })).Cast<object>().ToArray();
                FieldInfo opField = cgSource[0].GetType().GetField("operand");
                int applyCount = cgPatched.Count(op => opField.GetValue(op) is MethodInfo m &&
                    m.DeclaringType == typeof(P2Runtime) && m.Name == nameof(P2Runtime.ApplyContractBirthIds));
                Require(applyCount == 1 && cgPatched.Length == cgSource.Count + 2);
                int applyIdx = Array.FindIndex(cgPatched, op => opField.GetValue(op) is MethodInfo m &&
                    m.DeclaringType == typeof(P2Runtime) && m.Name == nameof(P2Runtime.ApplyContractBirthIds));
                Require(opField.GetValue(cgPatched[applyIdx + 2]) is FieldInfo bf && bf.Name == nameof(GalaxyData.birthPlanetId) &&
                        opField.GetValue(cgPatched[applyIdx + 3]) is MethodInfo pf && pf.Name == nameof(Assert.Positive));

                // Verify ApplyContractBirthIds keeps 103 even when 101 took Mediterranean or 103 took Desert.
                string prevMode = P2Runtime.Mode;
                P2Contract prevLoaded = P2Runtime.LoadedContract;
                try
                {
                    var s = Draft();
                    s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
                    var tree = Home();
                    tree.Find(1).ThemeId = 1;
                    tree.Find(tree.BirthKey).ThemeId = 6;
                    s.Edits.Hosts.Add(1, new HostEdit { HostId = 1, NativeSeed = 1, Planets = tree });
                    var contract = P2Runtime.PrepareNewSurfaceContract(s.Layout, s.Master, false);
                    contract.AttachEdits(s.Freeze().CopyEdits());
                    contract.Stars = new[] { new StarContract { Index = 0, Seed = 1, Bodies = new[] {
                        new BodyContract { Index = 0 },
                        new BodyContract { Index = 1, Gas = true },
                        new BodyContract { Index = 2, IsMoon = true, Birth = true }
                    } } };
                    var fakeGalaxy = new GalaxyData { birthStarId = 1, birthPlanetId = 101 };
                    P2Runtime.Mode = P2Runtime.ModeExpandedLoad;
                    P2Runtime.LoadedContract = contract;
                    P2Runtime.ApplyContractBirthIds(fakeGalaxy);
                    Require(fakeGalaxy.birthStarId == 1 && fakeGalaxy.birthPlanetId == 103);
                }
                finally
                {
                    P2Runtime.Mode = prevMode;
                    P2Runtime.LoadedContract = prevLoaded;
                }

                // Guard GenerationHooks.Patch parameter order so finalizer is never routed into transpiler.
                MethodInfo patchOverload = typeof(GenerationHooks).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                    .Single(m => m.Name == "Patch" && m.GetParameters().Length == 8 &&
                                 m.GetParameters()[4].ParameterType == typeof(HarmonyMethod));
                ParameterInfo[] hookParams = patchOverload.GetParameters().Skip(4).ToArray();
                Require(hookParams.Select(p => p.Name).SequenceEqual(new[] { "prefix", "postfix", "finalizer", "transpiler" }) &&
                        hookParams.All(p => p.IsOptional && p.ParameterType == typeof(HarmonyMethod)));
            });
        }

        private static Quaternion AxisAngle(float deg, Vector3 axis)
        {
            float half = deg * (Mathf.Deg2Rad * 0.5f);
            float s = Mathf.Sin(half);
            Vector3 n = axis.normalized;
            return new Quaternion(n.x * s, n.y * s, n.z * s, Mathf.Cos(half));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RotationOverrideAndValidation()
        {
            var star = new StarData { id = 1, index = 0 };
            var orbitRot = AxisAngle(25f, Vector3.up) * AxisAngle(10f, Vector3.forward);
            var primary = new PlanetData
            {
                id = 101, star = star, orbitAround = 0, orbitRadius = 1.2f, orbitalPeriod = 1000.0,
                singularity = EPlanetSingularity.MultipleSatellites | EPlanetSingularity.TidalLocked | EPlanetSingularity.ClockwiseRotate,
                runtimeOrbitRotation = orbitRot
            };
            var moon = new PlanetData
            {
                id = 102, star = star, orbitAround = 1, orbitAroundPlanet = primary, orbitRadius = 0.05f, orbitalPeriod = 120.0,
                singularity = EPlanetSingularity.None, runtimeOrbitRotation = orbitRot
            };
            var giant = new PlanetData
            {
                id = 103, star = star, orbitAround = 0, orbitRadius = 2.5f, orbitalPeriod = 2400.0,
                singularity = EPlanetSingularity.MultipleSatellites, runtimeOrbitRotation = orbitRot
            };

            foreach (BodyRotationChoice choice in Enum.GetValues(typeof(BodyRotationChoice)))
            {
                if (choice == BodyRotationChoice.Auto) continue;
                var body = new BodyContract { InfoSeed = 11, GenSeed = 22, Rotation = choice };
                primary.singularity = EPlanetSingularity.MultipleSatellites | EPlanetSingularity.LaySide;
                PlanetRotationRules.Apply(primary, primary, body);
                Require((primary.singularity & EPlanetSingularity.MultipleSatellites) != 0);
                var expectedRot = orbitRot * AxisAngle(primary.obliquity, Vector3.forward);
                float dot = Math.Abs(Quaternion.Dot(primary.runtimeSystemRotation, expectedRot));
                Require(dot > 0.9999f);

                double p1 = primary.rotationPeriod;
                float o1 = primary.obliquity;
                PlanetRotationRules.Apply(primary, primary, body);
                Require(primary.rotationPeriod == p1 && primary.obliquity == o1);

                switch (choice)
                {
                    case BodyRotationChoice.Normal:
                        Require((primary.singularity & PlanetRotationRules.ManagedRotationBits) == EPlanetSingularity.None && p1 > 0);
                        break;
                    case BodyRotationChoice.TidalLocked:
                        Require((primary.singularity & PlanetRotationRules.ManagedRotationBits) == EPlanetSingularity.TidalLocked && p1 == 1000.0);
                        break;
                    case BodyRotationChoice.TidalLocked2:
                        Require((primary.singularity & PlanetRotationRules.ManagedRotationBits) == EPlanetSingularity.TidalLocked2 && p1 == 500.0);
                        break;
                    case BodyRotationChoice.TidalLocked4:
                        Require((primary.singularity & PlanetRotationRules.ManagedRotationBits) == EPlanetSingularity.TidalLocked4 && p1 == 250.0);
                        break;
                    case BodyRotationChoice.LaySide:
                        Require((primary.singularity & PlanetRotationRules.ManagedRotationBits) == EPlanetSingularity.LaySide && Math.Abs(o1) >= 70f && p1 > 0);
                        break;
                    case BodyRotationChoice.ClockwiseRotate:
                        Require((primary.singularity & PlanetRotationRules.ManagedRotationBits) == EPlanetSingularity.ClockwiseRotate && p1 < 0);
                        break;
                }
            }

            // Moon tidal lock synchronizes to parent's solar year (1000s), not moon orbital period (120s).
            PlanetRotationRules.Apply(moon, primary, new BodyContract { InfoSeed = 33, GenSeed = 44, Rotation = BodyRotationChoice.TidalLocked });
            Require(moon.rotationPeriod == 1000.0 && moon.singularity == EPlanetSingularity.TidalLocked);

            // Giants accept Normal/LaySide/ClockwiseRotate and reject TidalLocked*.
            PlanetRotationRules.Apply(giant, giant, new BodyContract { InfoSeed = 55, GenSeed = 66, Gas = true, Rotation = BodyRotationChoice.ClockwiseRotate });
            Require(giant.rotationPeriod < 0 && giant.singularity == (EPlanetSingularity.MultipleSatellites | EPlanetSingularity.ClockwiseRotate));
            Reject(() => PlanetRotationRules.Apply(giant, giant, new BodyContract { InfoSeed = 55, GenSeed = 66, Gas = true, Rotation = BodyRotationChoice.TidalLocked }));

            // SettleOrbits's ResizeRotation preserves tidal locks and retrograde signs.
            var resizeMethod = typeof(ExpandedSystemGenerator).GetMethod("ResizeRotation", BindingFlags.Static | BindingFlags.NonPublic);
            primary.singularity = EPlanetSingularity.TidalLocked;
            Require((double)resizeMethod.Invoke(null, new object[] { primary, 1000.0, 1500.0, 1.2f }) == 1500.0);
            primary.singularity = EPlanetSingularity.TidalLocked2;
            Require((double)resizeMethod.Invoke(null, new object[] { primary, 1000.0, 1500.0, 1.2f }) == 750.0);
            primary.singularity = EPlanetSingularity.TidalLocked4;
            Require((double)resizeMethod.Invoke(null, new object[] { primary, 1000.0, 1500.0, 1.2f }) == 375.0);
            primary.singularity = EPlanetSingularity.ClockwiseRotate;
            primary.rotationPeriod = -400.0;
            Require((double)resizeMethod.Invoke(null, new object[] { primary, 1000.0, 1500.0, 1.2f }) < 0);

            // GalaxyValidator validates matching rotation traits and rejects mismatches.
            var s = Draft();
            var host = GalacticCentralContractTests.NativeHosts(Desc(s)).stars[0];
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var edit = Edit(host);
            edit.Planets = Home();
            edit.Planets.Find(1).Rotation = BodyRotationChoice.TidalLocked;
            edit.Planets.Find(edit.Planets.BirthKey).Rotation = BodyRotationChoice.TidalLocked2;
            s.Edits.Hosts.Add(1, edit);
            var world = Generate(s, null);
            var snap = SnapshotFor(world, host);
            snap.Stars[0].Planets[0].Singularity = "TidalLocked, MultipleSatellites";
            snap.Stars[0].Planets[0].RotationPeriod = snap.Stars[0].Planets[0].OrbitalPeriod;
            snap.Stars[0].Planets[2].Singularity = "TidalLocked2";
            snap.Stars[0].Planets[2].RotationPeriod = snap.Stars[0].Planets[1].OrbitalPeriod * 0.5;
            GalaxyValidator.Validate(snap, world);
            snap.Stars[0].Planets[0].RotationPeriod += 5.0;
            Reject(() => GalaxyValidator.Validate(snap, world));
            snap.Stars[0].Planets[0].RotationPeriod = snap.Stars[0].Planets[0].OrbitalPeriod;
            snap.Stars[0].Planets[2].Singularity = "LaySide";
            Reject(() => GalaxyValidator.Validate(snap, world));
        }

        private static GalaxySnapshot SnapshotFor(P2Contract world, StarData birthStar)
        {
            var stars = new StarSnapshot[world.Stars.Length];
            for (int i = 0; i < stars.Length; i++)
            {
                var sc = world.Stars[i];
                var planets = new PlanetSnapshot[sc.Bodies.Length];
                for (int j = 0; j < sc.Bodies.Length; j++)
                {
                    var b = sc.Bodies[j];
                    planets[j] = new PlanetSnapshot
                    {
                        Id = (i + 1) * 100 + j + 1, Index = j, HostStarId = i + 1,
                        HostStarBackReferenceValid = true, GalaxyBackReferenceValid = true,
                        Seed = b.GenSeed, InfoSeed = b.InfoSeed, Number = b.IsMoon ? b.MoonSlot : b.PrimaryOrdinal,
                        OrbitAround = b.IsMoon ? b.ParentOrdinal : 0, OrbitIndex = b.OrbitIndex,
                        ParentPlanetId = b.IsMoon ? (i + 1) * 100 + b.ParentIndex + 1 : 0,
                        ParentPlanetReferenceNull = !b.IsMoon, ParentPlanetBackReferenceValid = b.IsMoon,
                        Theme = b.ThemeId, ThemeResolvable = true,
                        Type = b.Gas ? "Gas" : "Desert",
                        Singularity = "None",
                        Radius = b.Gas ? 80 : 200, Scale = b.Gas ? b.GasScale : b.Radius / 200.0, RealRadius = b.ActualRadius,
                        Precision = b.Gas ? 64 : 200, Segment = b.Gas ? 2 : 5,
                        SunDistance = b.IsMoon ? planets[b.ParentIndex].SunDistance : b.OrbitRadiusAu,
                        OrbitRadius = b.OrbitRadiusAu, OrbitalPeriod = b.OrbitalPeriodSeconds,
                        RotationPeriod = 500.0, Obliquity = 10.0,
                        GasItems = b.Gas ? new[] { 1120, 1121 } : null,
                        GasSpeeds = b.Gas ? new[] { 1.0, 0.2 } : null,
                        GasHeatValues = b.Gas ? new[] { 1.0, 1.0 } : null,
                        AstroPresent = true, AstroRecordId = (i + 1) * 100 + j + 1, AstroType = "Planet",
                        AstroParentId = (i + 1) * 100, AstroRadius = b.ActualRadius
                    };
                }
                stars[i] = new StarSnapshot
                {
                    Id = i + 1, Index = i, Seed = sc.Seed, GalaxyBackReferenceValid = true,
                    Type = "MainSeqStar", SpectralType = "G", Mass = 1, Radius = 1, OrbitScaler = 1,
                    PlanetCount = planets.Length, Planets = planets,
                    AstroPresent = true, AstroId = (i + 1) * 100, AstroRecordId = (i + 1) * 100,
                    AstroType = "Star", AstroRadius = 1, GraphNodePresent = true, GraphNodeIndex = i
                };
            }
            var input = new GenerationInput
            {
                AlgorithmVersion = world.Input.AlgorithmVersion,
                Seed = world.Input.Seed,
                RequestedStarCount = world.Input.RequestedStarCount,
                ResourceMultiplier = world.Input.ResourceMultiplier,
                IsPeaceMode = world.Input.IsPeaceMode,
                Combat = world.Input.Combat,
                CreationVersion = "0.10.35.29659",
                EffectiveThemeIds = world.EffectiveThemeIds
            };
            return new GalaxySnapshot
            {
                Input = input, StarCount = stars.Length, BirthStarId = 1, BirthPlanetId = world.BirthPlanetId, Stars = stars
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VeinOverridesAndTranspiler()
        {
            // Verify all five PlanetAlgorithm*.GenerateVeins transpile cleanly.
            MethodInfo veinTranspiler = typeof(DesignedVeinRules).GetMethod("InjectSpotOverrides",
                BindingFlags.Static | BindingFlags.NonPublic);
            Type[] algos = { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm7), typeof(PlanetAlgorithm11),
                typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) };
            foreach (Type algo in algos)
            {
                MethodInfo native = algo.GetMethod(nameof(PlanetAlgorithm.GenerateVeins), Type.EmptyTypes);
                var source = P5DysonUiTests.OriginalInstructions(native);
                var patched = ((System.Collections.IEnumerable)veinTranspiler.Invoke(null, new object[] { source, native })).Cast<object>().ToArray();
                FieldInfo operand = source[0].GetType().GetField("operand");
                int hookIdx = Array.FindIndex(patched, op => operand.GetValue(op) is MethodInfo m &&
                    m.DeclaringType == typeof(DesignedVeinRules) && m.Name == nameof(DesignedVeinRules.ApplySpotOverrides));
                Require(hookIdx >= 5 && patched.Length == source.Count + 6);
                Require(operand.GetValue(patched[hookIdx + 4]) is FieldInfo bf && bf.Name == nameof(GalaxyData.birthPlanetId));
            }

            var galaxy = new GalaxyData { birthPlanetId = 101 };
            var star = new StarData { id = 1, seed = 42, resourceCoef = 1.5f };
            var planet = new PlanetData
            {
                id = 101, index = 0, galaxy = galaxy, star = star, seed = 77,
                type = EPlanetType.Desert, radius = 200f, scale = 1f, waterItemId = 0
            };
            star.planets = new[] { planet };
            var world = new P2Contract { Input = new GenerationInput { Seed = 1234, ResourceMultiplier = 100.0 } };
            var body = new BodyContract
            {
                IncludeVeins = (1u << (int)EVeinType.Mag) | (1u << (int)EVeinType.Oil),
                ExcludeVeins = 1u << (int)EVeinType.Coal
            };
            DesignedVeinRules.Register(planet, body, world);

            int[] spots = new int[(int)EVeinType.Max];
            float[] counts = new float[(int)EVeinType.Max];
            float[] opacities = new float[(int)EVeinType.Max];
            spots[(int)EVeinType.Iron] = 5; counts[(int)EVeinType.Iron] = 0.8f; opacities[(int)EVeinType.Iron] = 0.9f;
            spots[(int)EVeinType.Coal] = 4; counts[(int)EVeinType.Coal] = 0.6f; opacities[(int)EVeinType.Coal] = 0.7f;
            DesignedVeinRules.ApplySpotOverrides(planet, spots, counts, opacities);
            Require(spots[(int)EVeinType.Iron] == 5 && counts[(int)EVeinType.Iron] == 0.8f);
            Require(spots[(int)EVeinType.Coal] == 0 && counts[(int)EVeinType.Coal] == 0f && opacities[(int)EVeinType.Coal] == 0f);
            Require(spots[(int)EVeinType.Mag] >= 2 && counts[(int)EVeinType.Mag] > 0f && opacities[(int)EVeinType.Mag] > 0f);
            Require(spots[(int)EVeinType.Oil] >= 3 && counts[(int)EVeinType.Oil] > 0f && opacities[(int)EVeinType.Oil] > 0f);

            // Rescue stage places missing Mag solid cluster and Oil seep (without setting Oil to 1,000,000,000).
            var raw = new PlanetRawData(16);
            CompatInstructionStream.Compile<Action<PlanetRawData>>(
                typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.CalcVerts)),
                substitute: BirthPointTests.BindUnityCall)(raw);
            Array.Fill(raw.heightData, (ushort)20000);
            raw.veinPool = new VeinData[64];
            raw.veinCursor = 1;
            typeof(PlanetRawData).GetField("veinCapacity", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.SetValue(raw, 64);
            raw.vegePool = new VegeData[4];
            raw.vegeCursor = 1;
            planet.data = raw;
            planet.aux = null;
            var centers = new Vector3[AreaVeinClusters.CenterCapacity];
            int afterRescue = DesignedVeinRules.EnsureIncluded(planet, centers, 0);
            Require(afterRescue == 2);
            bool hasMag = false, hasOil = false;
            for (int i = 1; i < raw.veinCursor; i++)
            {
                var v = raw.veinPool[i];
                if (v.type == EVeinType.Mag) { hasMag = true; Require(v.amount == 1000000000); }
                if (v.type == EVeinType.Oil) { hasOil = true; Require(v.amount > 0 && v.amount < 1000000000); }
            }
            Require(hasMag && hasOil);

            // AreaVeinClusters.Build excludes starter Iron/Copper when excludedVeins suppresses them.
            var areaPlanet = new PlanetData
            {
                id = 103, galaxy = new GalaxyData { birthPlanetId = 103 }, radius = 200f, scale = 2f,
                birthPoint = Vector3.forward * 400f
            };
            var nativePool = new VeinData[6];
            nativePool[1] = new VeinData { id = 1, groupIndex = 1, type = EVeinType.Iron, pos = Vector3.up * 400f, amount = 50000 };
            nativePool[2] = new VeinData { id = 2, groupIndex = 2, type = EVeinType.Copper, pos = Vector3.right * 400f, amount = 50000 };
            nativePool[3] = new VeinData { id = 3, groupIndex = 3, type = EVeinType.Stone, pos = Vector3.left * 400f, amount = 50000 };
            var areaCenters = new Vector3[AreaVeinClusters.CenterCapacity];
            areaCenters[0] = Vector3.up; areaCenters[1] = Vector3.right; areaCenters[2] = Vector3.left;
            uint excludeIron = 1u << (int)EVeinType.Iron;
            var plan = AreaVeinClusters.Build(areaPlanet, nativePool, nativePool, areaCenters, 3,
                d => 202f, null, true, excludeIron);
            Require(plan.NativeSolid == 2 && plan.Deposits.All(v => v.type != EVeinType.Iron));

            // CompanionRareVeinEnricher.SelectReserve skips bodies whose ExcludeVeins blocks Mag.
            var selectReserve = typeof(CompanionRareVeinEnricher).GetMethod("SelectReserve", BindingFlags.Static | BindingFlags.NonPublic);
            var evoStar = new StarData { id = 2, planets = new[] {
                new PlanetData { id = 201, waterItemId = 0 },
                new PlanetData { id = 202, waterItemId = 0 }
            } };
            var evoBodies = new[]
            {
                new BodyContract { Index = 0, ExcludeVeins = 1u << (int)EVeinType.Mag },
                new BodyContract { Index = 1 }
            };
            int picked = (int)selectReserve.Invoke(null, new object[] { evoStar, evoBodies, 99, StellarEvolution.Remnant });
            Require(picked == 1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DesignerChangesRotationsAndVeins()
        {
            var before = new GalaxyEdits(1, 20);
            before.Hosts.Add(1, new HostEdit { HostId = 1, Planets = Home() });
            var after = before.Clone();
            after.For(1).Planets.Find(1).IncludeVeins = 1u << (int)EVeinType.Mag;

            GalaxyPreview MakePreview(GalaxyEdits edits, string singularity)
            {
                var planets = edits.For(1).Planets.Compile(true).Select(p => new PlanetSnapshot
                {
                    Id = 101 + p.Index, Seed = 123 + p.Index, OrbitIndex = p.OrbitIndex,
                    OrbitAround = p.ParentOrdinal, ParentPlanetId = p.IsMoon ? 101 + p.ParentIndex : 0,
                    Theme = 1, RealRadius = p.TerrestrialRadius, Singularity = singularity
                }).ToArray();
                return GalaxyPreview.FromSnapshot(new GalaxySnapshot
                {
                    StarCount = 1, BirthPlanetId = 103,
                    Stars = new[] { new StarSnapshot { Id = 1, Planets = planets } }
                });
            }

            var diff = DesignerChanges.Compare(MakePreview(before, "None"), before, MakePreview(after, "TidalLocked"), after);
            Require(diff.Hosts.SequenceEqual(new[] { 1 }) && diff.Rotations == 6 && diff.Veins == 1);
        }
    }
}
