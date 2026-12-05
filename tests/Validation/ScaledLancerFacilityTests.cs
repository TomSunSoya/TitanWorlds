using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledLancerFacilityTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("Lancer radius search rejects same-bucket misses and includes the missing native bucket",
                P5DysonUiTests.WithReferences(ExactFacilities));
            run("Lancer radius search samples eligible local entities independently of distant factory size",
                P5DysonUiTests.WithReferences(LocalSampling));
            run("Lancer index follows removal, recycling, moves, growth and replacement of a factory pool",
                P5DysonUiTests.WithReferences(IndexLifecycle));
            run("Lancer facility and player turret patches match the verified native instructions",
                P5DysonUiTests.WithReferences(VerifiedNativeBranches));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactFacilities()
        {
            int seed = 1;
            var index = new LancerFacilityIndex();
            var center = new Vector3(800.4f, 480.24f, 360.18f);
            var sameBucketFar = new Vector3(360, 480, 800);
            var pool = new[] { default, Entity(1, sameBucketFar), Entity(2, center + new Vector3(0, 0, 49.9f)) };
            Check(Math.Abs((sameBucketFar - center).magnitude - 622.410f) < 0.001f, "actual bucket 17 distance");
            Check(index.Select(pool, 2, center, 50f, true, ref seed) == 0,
                "far same-bucket entity cannot be attacked");
            Check(index.Select(pool, 3, center, 50f, true, ref seed) == 2,
                "only local entity may be attacked");

            center = new Vector3(-70.674f, -993.115f, -93.422f).normalized * 1000.5f;
            var missedBucket = new Vector3(0.352f, -999.556f, 29.808f);
            pool = new[] { default, Entity(1, missedBucket) };
            Check(Math.Abs((missedBucket - center).magnitude - 142.416f) < 0.001f, "actual omitted bucket 237 distance");
            Check(index.Select(pool, 2, center, 150f, false, ref seed) == 1,
                "the only entity in the search radius remains reachable");

            foreach (float range in new[] { 50f, 150f })
            {
                var boundary = new Vector3(0, 1000.5f, range);
                center = new Vector3(0, 1000.5f, 0);
                pool = new[] { Entity(0, center), Entity(2, center), Entity(2, boundary, 2024),
                    Entity(3, boundary + new Vector3(0, 0, 0.01f)), Entity(4, center) };
                Check(index.Select(pool, 4, center, range, false, ref seed) == 2,
                    "the approach can choose a lower prototype at the radius boundary");
                Check(index.Select(pool, 4, center, range, true, ref seed) == 0,
                    "the two projectile searches keep their prototype guard and ignore recycled and unused slots");
                pool[2].protoId = 2025;
                Check(index.Select(pool, 4, center, range, true, ref seed) == 2,
                    "a qualified building at the radius boundary is included");
            }
            center = new Vector3(50f, 1000f, 0);
            pool = new[] { default, Entity(1, new Vector3(-0.000001f, 1000f, 0)) };
            Check((pool[1].pos - center).sqrMagnitude == 2500f && index.Select(pool, 2, center, 50f, true, ref seed) == 1,
                "the float distance boundary includes an adjacent negative cell");
            Check(index.Select(Array.Empty<EntityData>(), 1, center, 50f,
                true, ref seed) == 0 && seed == 1, "empty or zero/one qualifying entity preserves the seed");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LocalSampling()
        {
            RandomTable.GenerateIntegers();
            var center = new Vector3(0, 1000.5f, 0);
            // Enumeration by spatial cell visits these IDs out of order.
            var sortedFixture = new[] { default, Entity(1, center + new Vector3(25, 0, 0)),
                Entity(2, center + new Vector3(-25, 0, 0)), Entity(3, center + new Vector3(0, 0, -25)) };
            var sortedIndex = new LancerFacilityIndex();
            for (int trial = 0; trial < 64; trial++)
            {
                int expectedSeed = trial, actualSeed = trial, expectedId = 1;
                for (int id = 2; id <= 3; id++)
                    if (RandomTable.Integer(ref expectedSeed, id) == 0) expectedId = id;
                Check(sortedIndex.Select(sortedFixture, sortedFixture.Length, center, 50, true, ref actualSeed) == expectedId &&
                    actualSeed == expectedSeed, "cell traversal preserves the ascending-ID reservoir and final hive seed");
            }
            var small = new[] { default, Entity(1, center), Entity(2, center + new Vector3(0, 0, 20)) };
            var mature = new EntityData[100001];
            Array.Copy(small, mature, small.Length);
            for (int id = small.Length; id < mature.Length; id++)
                mature[id] = Entity(id, new Vector3(id % 300, -1000, 0));
            var sparseIndex = new LancerFacilityIndex();
            var matureIndex = new LancerFacilityIndex();
            int warmSeed = 1;
            matureIndex.Select(mature, mature.Length, center, 50, true, ref warmSeed);
            int seen = 0;
            var elapsed = new double[64];
            for (int trial = 0; trial < elapsed.Length; trial++)
            {
                int sparseSeed = trial, matureSeed = trial;
                int a = sparseIndex.Select(small, small.Length, center, 50, true, ref sparseSeed);
                long start = Stopwatch.GetTimestamp();
                int b = matureIndex.Select(mature, mature.Length, center, 50, true, ref matureSeed);
                elapsed[trial] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                Check(a == b && sparseSeed == matureSeed && (a == 1 || a == 2), "only nearby candidates affect sampling");
                seen |= 1 << a;
            }
            Check(seen == 6, "both eligible nearby targets can be selected");
            Array.Sort(elapsed);
            Console.WriteLine(FormattableString.Invariant($"TW_LANCER_OFFLINE entities=100000 eligible=2 queries={elapsed.Length} meanMs={elapsed.Average():R} p95Ms={elapsed[60]:R}"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void IndexLifecycle()
        {
            var index = new LancerFacilityIndex();
            var pool = new EntityData[8];
            var center = new Vector3(-64, 1024, 0);
            var far = new Vector3(600, -1024, 0);
            int cursor = 3, seed = 7;
            int Query() => index.Select(pool, cursor, center, 50, true, ref seed);

            int emptySeed = seed;
            pool[0] = Entity(0, center);
            Check(index.Select(pool, 0, center, 50, true, ref seed) == 0, "an uninitialized factory has no candidates");
            pool[1] = Entity(1, far);
            pool[2] = Entity(2, center);
            Check(Query() == 2 && seed == emptySeed, "first populated query indexes existing facilities and skips slot zero");
            pool[2] = default;
            index.Refresh(pool, 2);
            Check(Query() == 0, "demolished facility disappears");
            pool[2] = Entity(2, far);
            index.Refresh(pool, 2);
            Check(Query() == 0, "recycled far slot does not reappear in its old cell");
            pool[2].pos = center;
            index.Refresh(pool, 2);
            Check(Query() == 2, "moved entity enters the query across cell boundaries");
            pool[2].pos = far;
            index.Refresh(pool, 2);
            pool[3] = Entity(3, center);
            index.Refresh(pool, 3);
            cursor++;
            Check(Query() == 3, "a new tail slot is included after the cursor grows");
            pool = new[] { default, Entity(1, center), Entity(2, far), Entity(3, far) };
            Check(Query() == 1, "a replacement pool with the same cursor is rebuilt");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VerifiedNativeBranches()
        {
            Type patch = typeof(ScaledLancerFacilityPatches);
            MethodInfo facility = patch.GetMethod("UseExactFacilitySearch", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (string name in new[] { nameof(EnemyUnitComponent.ApproachToTargetPoint_SLancer),
                nameof(EnemyUnitComponent.Attack_SLancer), nameof(EnemyUnitComponent.RunBehavior_OrbitTarget_SLancer) })
            {
                var native = typeof(EnemyUnitComponent).GetMethod(name);
                IList original = P5DysonUiTests.OriginalInstructions(native);
                var il = new DynamicMethod("lancer_fixture", typeof(void), Type.EmptyTypes).GetILGenerator();
                var changed = Instructions(facility.Invoke(null, new object[] { original, native, il }));
                Check(changed.Length == original.Count + 14 &&
                    Calls(changed, patch, "SelectFacility") == 1 &&
                    Calls(changed, typeof(HashSystem), nameof(HashSystem.GetBucketIdxesInArea)) == 0 &&
                    Calls(changed, typeof(HashSystem), nameof(HashSystem.ClearActiveBuckets)) == 1,
                    name + " replaces only one selector entry and leaves the native continuation in place");
            }

            var lockNative = typeof(TurretComponent).GetMethod(nameof(TurretComponent.CheckEnemyIsInAttackRange));
            var lockPatch = patch.GetMethod("UseFactoryRadiusForLock", BindingFlags.NonPublic | BindingFlags.Static);
            var lockOriginal = P5DysonUiTests.OriginalInstructions(lockNative);
            var transformed = Instructions(lockPatch.Invoke(null, new object[] { lockOriginal, lockNative }));
            Check(transformed.Length == lockOriginal.Count + 2 && Calls(transformed, typeof(PlanetFactory), "get_planet") ==
                Calls(Instructions(lockOriginal), typeof(PlanetFactory), "get_planet") + 1,
                "lock replaces one constant with a factory planet radius");
            Check(Calls(transformed, typeof(PlanetData), "get_realRadius") == 1 &&
                transformed.Count(c => c.Op == OpCodes.Ldc_R4 && Equals(c.Operand, 800f)) == 1,
                "the 800-unit pitch threshold remains stock");

            MethodInfo lift = typeof(PlanetTransport).GetMethod(
                nameof(PlanetTransport.RefreshDispenserOnStoragePrebuildBuild), new[] { typeof(int) });
            Check(lift != null, "native dispenser lift hook exists");
            var liftIl = Instructions(P5DysonUiTests.OriginalInstructions(lift));
            Check(liftIl.Any(c => c.Op == OpCodes.Stfld && c.Operand is FieldInfo field &&
                    field.DeclaringType == typeof(EntityData) && field.Name == nameof(EntityData.pos)) &&
                Calls(liftIl, typeof(PlanetFactory), nameof(PlanetFactory.WriteObjectConn)) == 1,
                "native dispenser lift updates EntityData.pos and reattaches slot 13 on the prebuild");
        }

        private static EntityData Entity(int id, Vector3 pos, short proto = 2103) => new EntityData
        {
            id = id, pos = pos, protoId = proto
        };

        private static int Calls((OpCode Op, object Operand)[] code, Type owner, string method) =>
            code.Count(c => c.Operand is MethodInfo called && called.DeclaringType == owner && called.Name == method);

        private static (OpCode Op, object Operand)[] Instructions(object source) => ((IEnumerable)source).Cast<object>()
            .Select(instruction => ((OpCode)instruction.GetType().GetField("opcode").GetValue(instruction),
                instruction.GetType().GetField("operand").GetValue(instruction))).ToArray();

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
