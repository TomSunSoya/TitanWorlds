using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class AreaVeinClusterTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("vein postprocessing tolerates a missing raw planet or pool in both placement paths",
                P5DysonUiTests.WithReferences(MissingRawData));
            run("Master area veins add distinct compact solids at 2x and 5x and preserve the native pool",
                P5DysonUiTests.WithReferences(AreaAndSpacing));
            run("Master area veins respect native center capacity, solid type eligibility and legal terrain",
                P5DysonUiTests.WithReferences(CapacityAndTerrain));
            run("occupied site buffer has room for snapped oil, landing clearance and the last solid",
                P5DysonUiTests.WithReferences(ExtraSites));
            run("area veins protect the landing site and use full-sized birth-world templates by type",
                P5DysonUiTests.WithReferences(BirthWorld));
            run("Master area vein registration follows unloaded planets and excludes legacy and existing factories",
                P5DysonUiTests.WithReferences(Registration));
            run("the five original vein algorithms append only after their last native pool write",
                P5DysonUiTests.WithReferences(VerifiedAppendPoint));
            run("native vein serialization keeps the amount, identity and position at cluster slot 512",
                P5DysonUiTests.WithReferences(NativeVeinDataRoundTrip));
            run("base vein height scope restores on normal exit and exception and non-uniform spacing matches",
                P5DysonUiTests.WithReferences(ScopeAndNonUniformSpacing));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MissingRawData()
        {
            var planet = Planet(2f);
            planet.star = new StarData { planets = new[] { planet } };
            var body = new BodyContract { EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Mag, 1) } };
            var host = new StarContract { Bodies = new[] { body } };
            var world = new P2Contract { Input = new GenerationInput { ResourceMultiplier = 1 } };
            CompanionRareVeinEnricher.PrepareHost(planet.star, host, world, StellarEvolution.None, restoring: true);
            var centers = new Vector3[AreaVeinClusters.CenterCapacity];
            var types = new EVeinType[centers.Length];
            centers[0] = Vector3.up;
            foreach (bool area in new[] { false, true })
            {
                if (area) ScaledVeinClusters.Register(planet, true);
                Check(ScaledVeinClusters.UsesAreaVeins(planet) == area, "unexpected placement path");
                foreach (var raw in new[] { null, new PlanetRawData(16) { veinPool = null, veinCursor = 2 } })
                {
                    planet.data = raw;
                    AreaVeinClusters.AfterNative(planet, centers, types, 1);
                    Check(centers[0].y == 1f && centers[1].sqrMagnitude == 0f, "changed native centers");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AreaAndSpacing()
        {
            foreach (float scale in new[] { 1f, 2f, 5f })
            {
                PlanetData planet = Planet(scale);
                VeinData[] native = NativeFixture(planet.realRadius, out Vector3[] centers);
                VeinData[] original = (VeinData[])native.Clone();
                float Terrain(Vector3 direction) => planet.radius + (3f + direction.y) / scale;
                AreaVeinClusters.Plan area = AreaVeinClusters.Build(planet, native, native, centers, 3, Terrain);
                AreaVeinClusters.Plan repeated = AreaVeinClusters.Build(planet, native, native, centers, 3, Terrain);
                Check(area.ReferenceSolid == 2 && area.TargetSolid == 2 * scale * scale &&
                    area.AddedClusters + 2 == area.TargetSolid && area.Limit == "none", "area-correct target reached");
                Check(area.Deposits.Select(item => item.pos).SequenceEqual(repeated.Deposits.Select(item => item.pos)),
                    "equivalent entry into the native worker produces identical extra positions");
                Check(native.SequenceEqual(original), "the append planner retains native pool positions, types and amounts");
                var groups = area.Deposits.GroupBy(item => item.groupIndex).ToArray();
                Check(groups.Select(group => (int)group.Key).SequenceEqual(Enumerable.Range(4, groups.Length)),
                    "each added cluster receives a distinct contiguous ID after reserved native centers");
                foreach (var group in groups)
                {
                    VeinData[] points = group.ToArray();
                    Check(points.Length == 2 && (points[0].pos - points[1].pos).magnitude < 4.1f,
                        "keeps compact node spacing in world units");
                    foreach (VeinData point in points)
                    {
                        Check(Math.Abs(point.pos.magnitude - Terrain(point.pos.normalized) * scale) < 0.001f,
                            "nodes are sampled at the true surface height");
                        Check(point.type != EVeinType.Oil && point.id == 0 && native.Any(source =>
                            source.type == point.type && source.amount == point.amount &&
                            source.productId == point.productId && source.modelIndex == point.modelIndex),
                            "solid node metadata uses its own native resource-scaled seed results");
                    }
                }
                Vector3[] all = centers.Take(3).Concat(groups.Select(group =>
                    (group.First().pos.normalized + group.Last().pos.normalized).normalized)).ToArray();
                for (int i = 3; i < all.Length; i++)
                    for (int j = 0; j < i; j++)
                        Check((all[i] - all[j]).magnitude * planet.realRadius >= 29.2f,
                            "new deposits are separated from the native centers and each other");
                if (groups.Length == 0) continue;
                planet.seed++;
                AreaVeinClusters.Plan changed = AreaVeinClusters.Build(planet, native, native, centers, 3, Terrain);
                Check(changed.Deposits[0].pos != area.Deposits[0].pos, "seed changes placement");
            }
        }

        private static void ExtraSites()
        {
            var planet = Planet(5);
            planet.galaxy.birthPlanetId = planet.id;
            planet.birthPoint = Vector3.down * planet.realRadius;
            var native = NativeFixture(planet.realRadius, out var centers);
            Array.Resize(ref native, 24);
            for (int i = 6; i < native.Length; i++)
                native[i] = new VeinData { id = i, type = EVeinType.Oil, groupIndex = 3,
                    pos = new Vector3(i, 1, i - 5).normalized * planet.realRadius };
            native[13].id = 0;
            for (int i = 3; i < centers.Length; i++) centers[i] = Vector3.up;
            var result = AreaVeinClusters.Build(planet, native, native, centers,
                AreaVeinClusters.CenterCapacity - 1, _ => 201f);
            Check(result.AddedClusters == 1 && result.Deposits.Count == 2 &&
                result.Deposits.All(v => v.groupIndex == AreaVeinClusters.CenterCapacity),
                "auxiliary occupied sites must not reduce native capacity or overflow on the last insert");
        }

        private static void BirthWorld()
        {
            PlanetData planet = Planet(5f);
            VeinData[] native = NativeFixture(planet.realRadius, out Vector3[] centers);
            native[3].type = native[4].type = EVeinType.Copper;
            AreaVeinClusters.Plan Generate(int count) =>
                AreaVeinClusters.Build(planet, native, native, centers, count, _ => 201f);

            AreaVeinClusters.Plan control = Generate(3);
            planet.birthPoint = control.Deposits[0].pos;
            Check(Generate(3).Deposits.SequenceEqual(control.Deposits), "non-birth planets ignore birthPoint");
            planet.galaxy.birthPlanetId = planet.id;
            var protectedPlan = Generate(3);
            Check(protectedPlan.AddedClusters == control.AddedClusters && protectedPlan.Deposits.All(vein =>
                (vein.pos.normalized - planet.birthPoint.normalized).magnitude * planet.realRadius >= 24f),
                "a landing site coinciding with a previous deposit excludes every nearby cloned node");

            Array.Resize(ref native, 8);
            void AddNormal(int group, EVeinType type, Vector3 direction)
            {
                int slot = group + 2;
                centers[group - 1] = direction;
                native[slot] = new VeinData
                {
                    id = slot, groupIndex = (short)group, amount = 90000, type = type,
                    pos = direction * planet.realRadius
                };
            }
            AddNormal(4, EVeinType.Iron, Vector3.down);
            var oneNormal = Generate(4);
            Check(oneNormal.Deposits.Any(v => v.type == EVeinType.Iron && v.amount == 90000) &&
                oneNormal.Deposits.Any(v => v.type == EVeinType.Copper && v.amount < 90000) &&
                oneNormal.Deposits.All(v => v.type != EVeinType.Iron || v.amount == 90000),
                "a normal iron template replaces starter iron while starter-only copper stays eligible");
            AddNormal(5, EVeinType.Copper, Vector3.left);
            var bothNormal = Generate(5);
            Check(bothNormal.AddedClusters > 0 && bothNormal.Deposits.All(v => v.amount == 90000) &&
                bothNormal.Deposits.Select(v => v.type).Distinct().Count() == 2,
                "neither starter template is cloned when both normal alternatives exist");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CapacityAndTerrain()
        {
            PlanetData planet = Planet(5f);
            VeinData[] native = NativeFixture(planet.realRadius, out Vector3[] centers);
            for (int i = 3; i < AreaVeinClusters.CenterCapacity - 1; i++) centers[i] = Vector3.up;
            AreaVeinClusters.Plan capped = AreaVeinClusters.Build(planet, native, native, centers,
                AreaVeinClusters.CenterCapacity - 1, _ => 201f);
            Check(capped.TargetSolid == 50 && capped.AddedClusters == 1 && capped.Limit == "center-capacity" &&
                capped.Deposits.All(vein => vein.groupIndex == AreaVeinClusters.CenterCapacity),
                "truncates only extra clusters and honors reserved oil and rejected native centers");
            AreaVeinClusters.Plan wet = AreaVeinClusters.Build(planet, native, native, centers, 3, _ => 199f);
            Check(wet.AddedClusters == 0 && wet.Limit == "legal-terrain-or-spacing", "no new solid clusters in an invalid ocean");

            var baseline = new AreaVeinClusters.ReferenceCounts(1, 1 << (int)EVeinType.Iron);
            AreaVeinClusters.Plan rare = AreaVeinClusters.Build(planet, native, native, centers, 3, _ => 201f, baseline);
            Check(rare.TargetSolid == 25 && rare.AddedClusters == 23 &&
                rare.Deposits.All(vein => vein.type == EVeinType.Iron), "uses the 1x count and restricts added types to the reference");
            bool Allows(int algorithm, EVeinType type, float rawHeight) =>
                AreaVeinClusters.LegalCenter(algorithm, type, algorithm == 7 ? rawHeight * 5f : rawHeight, 200f, 5f);
            Check(Allows(7, EVeinType.Bamboo, 199f) && !Allows(7, EVeinType.Bamboo, 199.5f),
                "algorithm 7 Bamboo predicate uses world units");
            Check(Allows(11, EVeinType.Iron, 200.6f) && !Allows(11, EVeinType.Iron, 200.8f) &&
                !Allows(11, EVeinType.Titanium, 200.6f) && Allows(11, EVeinType.Titanium, 200.8f),
                "algorithm 11 uses separate elevation bands");
            Check(!Allows(12, EVeinType.Fireice, 201.1f) && Allows(12, EVeinType.Fireice, 201.3f),
                "algorithm 12 Fireice excludes its lower band");
            const float fireiceFloor = 201.2f;
            const float scale = 1.5f;
            float belowFireiceFloor = MathF.BitDecrement(fireiceFloor);
            float roundedWorldHeight = belowFireiceFloor * scale;
            Check(roundedWorldHeight / scale == fireiceFloor &&
                !AreaVeinClusters.LegalCenter(12, EVeinType.Fireice, belowFireiceFloor, 200f, scale) &&
                AreaVeinClusters.LegalCenter(12, EVeinType.Fireice, fireiceFloor, 200f, scale),
                "algorithm 12 checks the original Fireice floor at 1.5x without a rounding round trip");
            Check(Allows(13, EVeinType.Titanium, 200.6f) && !Allows(13, EVeinType.Titanium, 200.8f),
                "algorithm 13 Titanium shares the low ore band");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Registration()
        {
            PlanetData planet = Planet(5f);
            ScaledVeinClusters.Register(planet);
            Check(ScaledVeinClusters.UsesCompactClusters(planet) && !ScaledVeinClusters.UsesAreaVeins(planet),
                "gen-5 unvisited planets still use compaction only");
            PlanetData legacyScan = PlanetData.GetUnloadedCopy(planet);
            Check(RockyBuildGridPatches.SegmentRadius(legacyScan) == 200f, "gen-5 scan copy retains its native grid");
            PlanetData current = Planet(5f);
            ScaledVeinClusters.Register(current, true);
            Check(ScaledVeinClusters.UsesAreaVeins(current), "new unvisited planets use the new area rule");
            PlanetData scan = PlanetData.GetUnloadedCopy(current);
            Check(ScaledVeinClusters.UsesAreaVeins(scan), "scan uses the same frozen generation rule and ID");
            Check(RockyBuildGridPatches.SegmentRadius(scan) == 500f, "area scan oil snaps to the eventual live grid");
            current.factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            Check(!ScaledVeinClusters.UsesAreaVeins(current), "visited factory is never refilled from generation");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VerifiedAppendPoint()
        {
            MethodInfo transpiler = typeof(ScaledVeinClusters).GetMethod("AppendAreaAfterNative",
                BindingFlags.Static | BindingFlags.NonPublic);
            Type[] algorithms = { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm7), typeof(PlanetAlgorithm11),
                typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) };
            foreach (Type algorithm in algorithms)
            {
                MethodInfo native = algorithm.GetMethod(nameof(PlanetAlgorithm.GenerateVeins));
                IList source = P5DysonUiTests.OriginalInstructions(native);
                FieldInfo operand = source[0].GetType().GetField("operand");
                FieldInfo opcode = source[0].GetType().GetField("opcode");
                object[] patched = ((IEnumerable)transpiler.Invoke(null, new object[] { source, native })).Cast<object>().ToArray();
                int attach = Array.FindIndex(patched, op => operand.GetValue(op) is MethodInfo method &&
                    method.DeclaringType == typeof(AreaVeinClusters) && method.Name == nameof(AreaVeinClusters.AfterNative));
                int addVein = Array.FindLastIndex(patched, op =>
                    operand.GetValue(op) is MethodInfo add && add.Name == nameof(PlanetRawData.AddVeinData));
                Check(attach > 8 && patched.Length == source.Count + 9 &&
                    operand.GetValue(patched[attach - 9]) is MethodInfo clear && clear.Name == "Clear" &&
                    operand.GetValue(patched[attach - 1]) is FieldInfo field && field.DeclaringType == algorithm &&
                    field.Name == "veinVectorCount" && addVein > 0 && addVein < attach,
                    algorithm.Name + " appends after its RNG, oil placement, and native pool writes");

                ConstructorInfo constructor = algorithm.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance, null, Type.EmptyTypes, null);
                IList constructorCode = P5DysonUiTests.OriginalInstructions(constructor);
                foreach (Type element in new[] { typeof(Vector3), typeof(EVeinType) })
                {
                    int array = Enumerable.Range(1, constructorCode.Count - 1).Single(i =>
                        Equals(opcode.GetValue(constructorCode[i]), OpCodes.Newarr) &&
                        Equals(operand.GetValue(constructorCode[i]), element));
                    Check(Equals(opcode.GetValue(constructorCode[array - 1]), OpCodes.Ldc_I4) &&
                        Equals(operand.GetValue(constructorCode[array - 1]), AreaVeinClusters.CenterCapacity),
                        algorithm.Name + " initializes its original center and type arrays with 512 slots");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeVeinDataRoundTrip()
        {
            VeinData changed = NativeFixture(1000f, out _)[1];
            changed.id = 12000;
            changed.groupIndex = AreaVeinClusters.CenterCapacity;
            changed.amount -= 153;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            changed.Export(writer);
            stream.Position = 0;
            using var reader = new BinaryReader(stream);
            VeinData recovered = default;
            recovered.Import(reader);
            Check(changed.Equals(recovered), "the original binary reader preserves a mined node's fields");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ScopeAndNonUniformSpacing()
        {
            var outer = new PlanetRawData(16);
            var inner = new PlanetRawData(16);
            PlanetRawData prevOuter = GeometryCompatibilityPatches.EnterBaseVeinHeightScope(outer);
            try
            {
                PlanetRawData prevInner = GeometryCompatibilityPatches.EnterBaseVeinHeightScope(inner);
                Check(ReferenceEquals(prevInner, outer), "nested scope must return previous raw data");
                try { throw new InvalidOperationException("boom"); }
                catch (InvalidOperationException) { GeometryCompatibilityPatches.ExitBaseVeinHeightScope(prevInner); }
                Check(ReferenceEquals(GeometryCompatibilityPatches.EnterBaseVeinHeightScope(null), outer),
                    "scope must restore outer raw data after exception");
                GeometryCompatibilityPatches.ExitBaseVeinHeightScope(outer);
            }
            finally { GeometryCompatibilityPatches.ExitBaseVeinHeightScope(prevOuter); }

            // Exercise the non-uniform limitSq path (extent > NativeSolidCenterSpacing).
            PlanetData planet = Planet(5f);
            planet.galaxy.birthPlanetId = planet.id;
            planet.birthPoint = Vector3.down * planet.realRadius;
            VeinData[] native = NativeFixture(planet.realRadius, out Vector3[] centers);
            // Spread group 1 nodes far enough that template.Extent + BirthClearanceMeters + 2.1 > 29.4.
            native[1].pos = (centers[0] + Vector3.right * 0.015f).normalized * (planet.realRadius + 3f);
            native[2].pos = (centers[0] - Vector3.right * 0.015f).normalized * (planet.realRadius + 3f);
            float Terrain(Vector3 d) => 201f;
            AreaVeinClusters.Plan plan = AreaVeinClusters.Build(planet, native, native, centers, 3, Terrain);
            Check(plan.AddedClusters > 0, "non-uniform spacing should place clusters");
            foreach (var group in plan.Deposits.GroupBy(v => v.groupIndex))
            {
                var pts = group.ToArray();
                Vector3 c = (pts[0].pos.normalized + pts[1].pos.normalized).normalized;
                float minBirth = (c - planet.birthPoint.normalized).magnitude * planet.realRadius;
                Check(minBirth >= 24f, "non-uniform spacing must honor birth clearance");
            }
        }

        private static PlanetData Planet(float scale)
        {
            var planet = (PlanetData)RuntimeHelpers.GetUninitializedObject(typeof(PlanetData));
            planet.id = 206;
            planet.seed = 432100;
            planet.type = EPlanetType.Ocean;
            planet.radius = 200f;
            planet.scale = scale;
            planet.waterItemId = 1000;
            planet.galaxy = new GalaxyData();
            return planet;
        }

        private static VeinData[] NativeFixture(float radius, out Vector3[] centers)
        {
            centers = new Vector3[AreaVeinClusters.CenterCapacity];
            centers[0] = Vector3.up;
            centers[1] = Vector3.right;
            centers[2] = Vector3.forward;
            var pool = new VeinData[6];
            for (int i = 1; i <= 5; i++)
            {
                int group = (i + 1) / 2;
                Vector3 direction = centers[group - 1] + (i == 5 ? 0f : i % 2 == 1 ? -0.009f : 0.009f) * Vector3.forward;
                pool[i] = new VeinData
                {
                    id = i,
                    amount = 20000 + i * 100,
                    modelIndex = (short)(95 + i),
                    productId = 900 + group,
                    groupIndex = (short)group,
                    type = group == 1 ? EVeinType.Iron : group == 2 ? EVeinType.Bamboo : EVeinType.Oil,
                    pos = direction.normalized * (radius + 3f)
                };
            }
            return pool;
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
