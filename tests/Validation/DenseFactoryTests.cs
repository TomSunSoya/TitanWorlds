using System;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Compatibility;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class DenseFactoryTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("dense smelting matches native steps and accounting", P5DysonUiTests.WithReferences(Compare));
            run("entity needs store guard preserves changed, null and repeated references", P5DysonUiTests.WithReferences(NeedsStore));
            run("assembler power state helper matches native work, idle and overflow cases", P5DysonUiTests.WithReferences(PowerState));
            run("landing skips only fully saturated inert terrain", P5DysonUiTests.WithReferences(Terrain));
            run("upload mirror observes reuse and same-length changes", P5DysonUiTests.WithReferences(Mirror));
            run("managed minimap comparison ignores spare capacity", P5DysonUiTests.WithReferences(ManagedMirror));
            run("growing minimap cursor reuses mirror capacity", P5DysonUiTests.WithReferences(GrowingMap));
        }

        private static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException(error);
        }

        private static void Compare()
        {
            var random = new System.Random(24681357);
            float[] powers = { 0, 0.099f, 0.09999999f, 0.1f, 0.10000001f, 0.65f, 0.99999994f, 1f, 2.5f };
            for (int i = 0; i < 5000; i++)
            {
                var recipe = new RecipeExecuteData(new[] { 1 }, new[] { 1 + i % 3 },
                    new[] { 2 }, new[] { 1 + i % 2 }, 600000, 6000000, i % 2 == 0);
                int speed = 10000 * (1 + i % 3);
                var a = new AssemblerComponent
                {
                    recipeType = ERecipeType.Smelt, recipeId = 1, recipeExecuteData = recipe,
                    speed = speed, speedOverride = speed + i % 67, time = random.Next(650000),
                    replicating = i % 3 != 0, extraTime = random.Next(6500000), extraSpeed = random.Next(1000),
                    forceAccMode = i % 5 == 0, served = new[] { random.Next(11) },
                    produced = new[] { i % 102 }, needs = new[] { 8, 9, 0, 3, 0, 1 }
                };
                a.incServed = new[] { a.served[0] * (i % 5) - 1 };
                var b = a;
                b.served = a.served.ToArray();
                b.produced = a.produced.ToArray();
                b.incServed = a.incServed.ToArray();
                b.needs = a.needs.ToArray();
                var x = new int[4]; var y = new int[4];
                var u = new int[4]; var v = new int[4];
                for (int j = 0; j < 96; j++)
                {
                    float power = powers[random.Next(powers.Length)];
                    a.UpdateNeeds();
                    uint expected = a.InternalUpdate(power, x, y);
                    uint actual = ProductionSteps.Smelt(ref b, power, u, v);
                    Require(expected == actual && a.time == b.time && a.extraTime == b.extraTime &&
                        a.replicating == b.replicating && a.speedOverride == b.speedOverride &&
                        a.extraSpeed == b.extraSpeed && a.extraPowerRatio == b.extraPowerRatio &&
                        a.cycleCount == b.cycleCount && a.extraCycleCount == b.extraCycleCount &&
                        a.incUsed == b.incUsed && a.served[0] == b.served[0] && a.incServed[0] == b.incServed[0] &&
                        a.produced[0] == b.produced[0] && a.needs.AsSpan().SequenceEqual(b.needs) &&
                        x.AsSpan().SequenceEqual(u) && y.AsSpan().SequenceEqual(v), "smelting diverged");
                }
            }
        }

        private static void NeedsStore()
        {
            var slots = new int[4][];
            var first = new[] { 1, 2, 3, 4, 5, 6 };
            var second = first.ToArray();
            var assembler = new AssemblerComponent { needs = first };
            ProductionSteps.StoreNeeds(slots, 2, ref assembler);
            Require(ReferenceEquals(slots[2], first), "null target receives needs reference");
            ProductionSteps.StoreNeeds(slots, 2, ref assembler);
            Require(ReferenceEquals(slots[2], first), "repeated reference remains identical");
            assembler.needs = second;
            ProductionSteps.StoreNeeds(slots, 2, ref assembler);
            Require(ReferenceEquals(slots[2], second), "changed reference replaces old array");
            Require(slots[0] == null && slots[1] == null && slots[3] == null, "other slots untouched");
            bool threw = false;
            try { ProductionSteps.StoreNeeds(slots, 9, ref assembler); } catch (IndexOutOfRangeException) { threw = true; }
            Require(threw, "out-of-range entity id still throws");
        }

        private static void PowerState()
        {
            OptionalPatchGroups.ResetForTests();
            try
            {
                Require(OptionalPatchGroups.InstallPlan(CompatibilityTests.NoOpPlan(FeatureId.SingleInputSmelt,
                    "tw.test.factory.power")).Installed, "smelting fixture");
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                CheckPowerValues();
            }
            finally { WorldFeatureState.Publish(null, null); OptionalPatchGroups.ResetForTests(); }
        }

        private static void CheckPowerValues()
        {
            var recipe = new RecipeExecuteData(new[] { 1 }, new[] { 1 }, new[] { 2 }, new[] { 1 }, 600000, 6000000, false);
            long[] works = { 0, 1, -1, 100, 123456789012345L, 9223372036854775L, -9223372036854775L,
                long.MaxValue, long.MinValue };
            int[] idles = { 0, 1, 7, -3 };
            int[] ratios = { 0, 1, -1, 500, 1000, -1000, 100000, 1000000, int.MaxValue, int.MinValue, 250 };
            int n = 0;
            foreach (long work in works)
            foreach (int idle in idles)
            foreach (int ratio in ratios)
            foreach (bool replicating in new[] { false, true })
            {
                var nativeA = new AssemblerComponent { pcId = 0, replicating = replicating, extraPowerRatio = ratio,
                    recipeType = ERecipeType.Smelt, recipeExecuteData = recipe };
                Require(ProductionSteps.Eligible(WorldFeatureState.Published, ref nativeA), "power fast path is exercised");
                var fastA = nativeA;
                var nativePool = new[] { new PowerConsumerComponent {
                    workEnergyPerTick = work, idleEnergyPerTick = idle, requiredEnergy = (long)(n % 5) - 2 } };
                var fastPool = new[] { nativePool[0] };
                nativeA.SetPCState(nativePool);
                ProductionSteps.SetPCState(ref fastA, fastPool);
                Require(nativePool[0].requiredEnergy == fastPool[0].requiredEnergy,
                    "power state diverged work=" + work + " idle=" + idle + " ratio=" + ratio + " working=" + replicating);
                n++;
            }
        }

        private static void Mirror()
        {
            var cache = new FactoryUploads.Mirror();
            var input = new MiniBlock[6];
            Require(!cache.Matches(input, 4), "first upload");
            cache.Remember(input, 4);
            Require(cache.Matches(input, 4), "unchanged data");
            input[3].scale.w = 1;
            Require(!cache.Matches(input, 4), "changed bytes");
            cache.Remember(input, 4);
            input[4].type = 9;
            Require(cache.Matches(input, 4), "unused capacity changed");
            Require(!cache.Matches(input, 5), "grown cursor");
            Require(!cache.Matches(input, 3), "shorter cursor");
            cache.Invalidate();
            Require(!cache.Matches(input, 4), "retry after failure");
        }

        private static void ManagedMirror()
        {
            var native = typeof(FactoryUploads.Mirror).GetField("native",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            object previous = native.GetValue(null);
            try
            {
                native.SetValue(null, false);
                Mirror();
            }
            finally { native.SetValue(null, previous); }
        }

        private static void GrowingMap()
        {
            var cache = new FactoryUploads.Mirror();
            var pool = new MiniBlock[524288];
            cache.Remember(pool, 497200);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 497201; n <= 497212; n++)
            {
                Require(!cache.Matches(pool, n), "new slot must upload");
                cache.Remember(pool, n);
            }
            Require(GC.GetAllocatedBytesForCurrentThread() - before < 4096, "reallocated the large mirror");
            Require(cache.Matches(pool, 497212), "valid prefix must be reusable");
        }

        private static void Terrain()
        {
            var p = new PlanetData { radius = 200, scale = 5, data = new PlanetRawData(200) };
            p.modData = p.data.modData = Enumerable.Repeat((byte)0x33, p.data.dataLength / 2).ToArray();
            var f = new PlanetFactory { veinPool = new VeinData[2], vegePool = new VegeData[2],
                veinCursor = 2, vegeCursor = 2 };
            typeof(PlanetFactory).GetProperty("planet").SetValue(f, p);
            f.veinPool[1].id = 1;
            f.veinPool[1].pos = new Vector3(0, 999, 0);
            Require(DenseFactoryPerformance.InertSurface(f), "buried vein");
            f.veinPool[1].pos = new Vector3(0, 1000.1f, 0);
            Require(!DenseFactoryPerformance.InertSurface(f), "exposed vein");
            f.veinPool[1].id = 0;
            f.vegePool[1].id = 1;
            Require(!DenseFactoryPerformance.InertSurface(f), "vegetation");
            f.vegePool[1].id = 0;
            p.modData[p.modData.Length - 1] = 0x23;
            Require(!DenseFactoryPerformance.InertSurface(f), "partial terrain");
            p.modData[p.modData.Length - 1] = 0x73;
            Require(!DenseFactoryPerformance.InertSurface(f), "different plane");
            p.modData[p.modData.Length - 1] = 0x33;
            p.type = EPlanetType.Gas;
            Require(!DenseFactoryPerformance.InertSurface(f), "gas planet");
            p.type = EPlanetType.Desert;
            p.data.modData = (byte[])p.modData.Clone();
            Require(!DenseFactoryPerformance.InertSurface(f), "detached terrain");
        }
    }
}
