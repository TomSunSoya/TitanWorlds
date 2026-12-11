using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledVeinClusterTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("refined solid deposits retain native world spacing, heights and all resource fields",
                P5DysonUiTests.WithReferences(WorldSpacing));
            run("refined coastal deposits relax or preserve whole clusters before erasing vegetation",
                P5DysonUiTests.WithReferences(CoastalFallback));
            run("birth starter deposits compact around the authored iron and copper directions on land and coast",
                P5DysonUiTests.WithReferences(StarterAnchors));
            run("compact ore tags follow scan copies only in the opted-in galaxy and leave factory-backed planets alone",
                P5DysonUiTests.WithReferences(Registration));
            run("gen-5 oil deposits and oil extractor placement agree on the active build grid",
                P5DysonUiTests.WithReferences(OilAndExtractorSnap));
            run("all five native ore generators preserve the oil snap and redirect only vegetation erasure",
                P5DysonUiTests.WithReferences(NativeShape));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WorldSpacing()
        {
            foreach (float scale in new[] { 1f, 2f, 5f })
            {
                float radius = 200f * scale;
                float Terrain(Vector3 direction) => radius + 1f + 10f * direction.x;
                VeinData[] pool = Fixture(radius);
                float nativeSpan = (pool[3].pos - pool[1].pos).magnitude / scale;
                var erasures = new List<Vector3>();
                VeinData[] original = (VeinData[])pool.Clone();
                ScaledVeinClusters.CompactPool(pool, pool.Length, scale, radius, true, Terrain, erasures.Add);
                float span = (pool[3].pos - pool[1].pos).magnitude;

                Check(Math.Abs(span - nativeSpan) < 0.1f, "physical cluster span should be comparable to the native span");
                for (int i = 1; i < pool.Length; i++)
                {
                    VeinData vein = pool[i], old = original[i];
                    Check(vein.id == old.id && vein.groupIndex == old.groupIndex && vein.type == old.type &&
                        vein.amount == old.amount && vein.modelIndex == old.modelIndex && vein.productId == old.productId,
                        "compaction changes only placement");
                    if (scale == 1f || vein.type == EVeinType.Oil)
                        Check(vein.pos.Equals(old.pos), "native 1x and oil placements remain exact");
                    else
                        Check(Math.Abs(vein.pos.magnitude - Terrain(vein.pos.normalized)) < 0.002f,
                            "moved vein lies at the native height sampled at the new direction");
                }
                Check(erasures.Count == (scale == 1f ? 0 : 4), "new ore clears vegetation only at its final sites");
                for (int i = 0; i < erasures.Count; i++)
                    Check(erasures[i].Equals(pool[i + 1].pos), "clearing uses the final location");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CoastalFallback()
        {
            const float radius = 1000f;
            VeinData[] pool = Fixture(radius);
            // Build a symmetric two-point cluster straddling a narrow stretch of
            // ocean. Both original endpoints are on land.
            pool[2] = pool[3];
            pool[2].id = 2;
            pool[3] = default;
            Vector3 orig = pool[1].pos;
            Vector3 other = pool[2].pos;
            var erasures = new List<Vector3>();
            ScaledVeinClusters.CompactPool(pool, pool.Length, 5f, radius, true,
                dir => Math.Abs(dir.x) < 0.007f ? radius - 1f : radius + 1f, erasures.Add);
            Check(Math.Abs(pool[1].pos.normalized.x) > 0.007f &&
                (pool[1].pos - pool[2].pos).magnitude < (orig - other).magnitude,
                "try a looser but still compact complete placement when the first candidate hits ocean");

            pool[1].pos = orig;
            pool[2].pos = other;
            erasures.Clear();
            ScaledVeinClusters.CompactPool(pool, pool.Length, 5f, radius, true,
                _ => radius - 1f, erasures.Add);
            Check(pool[1].pos.Equals(orig) && pool[2].pos.Equals(other), "keep the original group atomically");
            Check(erasures.Count == 3 && erasures[0].Equals(orig) && erasures[1].Equals(other),
                "fallback vegetation follows the original solid and oil spots");
        }

        private static void StarterAnchors()
        {
            // Six connected native slots grown to one side of the ore direction.
            var offsets = new[] { Vector2.zero, new Vector2(-1, 0), new Vector2(-2, 0),
                new Vector2(-2, 1), new Vector2(-2, -1), new Vector2(-3, 0) };
            foreach (float scale in new[] { 1f, 2f, 5f })
            {
                float radius = 200f * scale;
                var birth = new PlanetData { radius = 200f, scale = scale, birthPoint = Vector3.up * radius };
                birth.birthResourcePoint0 = new Vector3(20f / radius, 1f, 0f).normalized;
                birth.birthResourcePoint1 = new Vector3(-24f / radius, 1f, 0f).normalized;
                var pool = new VeinData[13];
                for (short g = 1; g <= 2; g++)
                {
                    Vector3 anchor = g == 1 ? birth.birthResourcePoint0 : birth.birthResourcePoint1;
                    Vector3 east = Vector3.Cross(anchor, Vector3.forward).normalized;
                    for (int j = 0; j < offsets.Length; j++)
                    {
                        int slot = (g - 1) * offsets.Length + j + 1;
                        Vector3 delta = (offsets[j].x * east + offsets[j].y * Vector3.forward) * (2.1f / 200f);
                        pool[slot] = new VeinData { id = slot, groupIndex = g, amount = 1000 + slot,
                            type = g == 1 ? EVeinType.Iron : EVeinType.Copper, pos = (anchor + delta).normalized * (radius + 1f) };
                    }
                }
                var original = (VeinData[])pool.Clone();
                float shoreX = birth.birthResourcePoint0.x * radius + 3.15f;
                int wet = 0;
                float Terrain(Vector3 direction)
                {
                    if (direction.x * radius <= shoreX) return radius + 1f;
                    wet++;
                    return radius - 1f;
                }
                ScaledVeinClusters.CompactPool(pool, pool.Length, scale, radius, true, Terrain, _ => { }, birth);
                if (scale == 1f)
                {
                    Check(original.SequenceEqual(pool), "1x starter geometry must remain identical");
                    continue;
                }
                Check(wet > 0, "the first iron footprint encounters water");
                for (short g = 1; g <= 2; g++)
                {
                    var nodes = pool.Where(v => v.groupIndex == g).ToArray();
                    Vector3 anchor = g == 1 ? birth.birthResourcePoint0 : birth.birthResourcePoint1;
                    Vector3 center = nodes.Aggregate(Vector3.zero, (v, node) => v + node.pos).normalized;
                    Check((center - anchor).magnitude * radius < 0.05f, "starter centroid stays at the authored direction");
                    Check(nodes.All(v => Terrain(v.pos.normalized) > radius && original[v.id].amount == v.amount &&
                        (v.pos.normalized - Vector3.up).magnitude * radius >= 14f), "whole dry group clears the pad");
                    Check(Math.Abs((nodes[1].pos - nodes[0].pos).magnitude - 2.1f) < 0.03f,
                        "native physical node spacing at each radius");
                }
                var preserved = (VeinData[])original.Clone();
                ScaledVeinClusters.CompactPool(preserved, preserved.Length, scale, radius, true, _ => radius - 1f,
                    _ => { }, birth);
                Check(original.SequenceEqual(preserved), "unusable terrain never leaves a partially moved starter group");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Registration()
        {
            var galaxy = new GalaxyData();
            var planet = Uninitialized<PlanetData>();
            planet.id = 501;
            planet.galaxy = galaxy;
            planet.scale = 5f;
            planet.type = EPlanetType.Vocano;
            Check(!ScaledVeinClusters.UsesCompactClusters(planet), "legacy seed remains unmarked");
            ScaledVeinClusters.Register(planet);
            Check(ScaledVeinClusters.UsesCompactClusters(planet), "new 5x primary is eligible");

            PlanetData scan = PlanetData.GetUnloadedCopy(planet);
            Check(ScaledVeinClusters.UsesCompactClusters(scan), "stand-in preserves the frozen planet identity");
            scan.galaxy = new GalaxyData();
            Check(!ScaledVeinClusters.UsesCompactClusters(scan), "same numeric ID in another galaxy remains unchanged");
            planet.factory = Uninitialized<PlanetFactory>();
            Check(!ScaledVeinClusters.UsesCompactClusters(planet), "loaded factory is out of scope");
            planet.factory = null;
            planet.type = EPlanetType.Gas;
            Check(!ScaledVeinClusters.UsesCompactClusters(planet), "gas retains original behavior");
            planet.type = EPlanetType.Vocano;
            planet.orbitAround = 1;
            Check(!ScaledVeinClusters.UsesCompactClusters(planet), "moon retains original behavior");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OilAndExtractorSnap()
        {
            var positions = new[] { new Vector3(0.003f, 0f, -1f), new Vector3(0.427f, 0.811f, 0.4f),
                new Vector3(-0.82f, -0.32f, 0.41f), new Vector3(0.336f, -0.54f, -0.49f) };
            foreach ((float scale, int expectedSegments) in new[] { (1.5f, 300), (2f, 400), (2.5f, 500), (5f, 500) })
            {
                var planet = Uninitialized<PlanetData>();
                planet.id = 807;
                planet.galaxy = new GalaxyData();
                planet.type = EPlanetType.Ocean;
                planet.radius = 200f;
                planet.scale = scale;
                RockyBuildGridPatches.Register(planet);
                var aux = new PlanetAuxData(planet);
                // Supply the radius read used by the independently checked
                // constructor transpiler without installing Harmony in this test.
                aux.mainGrid.segment = (int)RockyBuildGridPatches.SegmentRadius(planet);
                Check(aux.activeGrid.segment == expectedSegments, "uses the gen-5 active grid");

                var coarse = new PlanetGrid(EGridType.LatitudeLongitude, 200, Quaternion.identity);
                bool detectsMixedLattices = false;
                foreach (Vector3 position in positions)
                {
                    // Original generation samples the oil position at the
                    // terrain radius. The extractor uses a fixed build radius.
                    Vector3 oilDirection = aux.RawSnap(position).normalized;
                    Vector3 oilPosition = oilDirection * (planet.realRadius + 1.3f);
                    var pool = new[] { default(VeinData), new VeinData { id = 1, groupIndex = 1,
                        type = EVeinType.Oil, amount = 2000, pos = oilPosition } };
                    ScaledVeinClusters.CompactPool(pool, pool.Length, scale, planet.realRadius, false,
                        _ => throw new InvalidOperationException("oil is not resampled by compaction"), _ => { });
                    Check(pool[1].pos.Equals(oilPosition), "compaction preserves the native oil position");

                    float buildRadius = planet.realRadius + 0.2f;
                    Vector3 extractor = aux.Snap(pool[1].pos, onTerrain: true);
                    Check((extractor - oilDirection * buildRadius).magnitude < 0.001f,
                        "oil and extractor overlap when projected to the same build radius");

                    Vector3 coarseDirection = coarse.SnapTo(position).normalized;
                    Vector3 mixedExtractor = aux.Snap(coarseDirection * (planet.realRadius + 1.3f), onTerrain: true);
                    detectsMixedLattices |= (mixedExtractor - coarseDirection * buildRadius).magnitude > 0.1f;
                }
                Check(detectsMixedLattices, "control detects the misalignment caused by forcing the 200-segment oil grid");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeShape()
        {
            MethodInfo transform = typeof(ScaledVeinClusters).GetMethod("DeferVegetationErasure",
                BindingFlags.Static | BindingFlags.NonPublic);
            Type[] algorithms = { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm7), typeof(PlanetAlgorithm11),
                typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) };
            foreach (Type algorithm in algorithms)
            {
                IList source = P5DysonUiTests.OriginalInstructions(algorithm.GetMethod(nameof(PlanetAlgorithm.GenerateVeins)));
                FieldInfo operand = source[0].GetType().GetField("operand");
                FieldInfo opcode = source[0].GetType().GetField("opcode");
                MethodInfo rawSnap = typeof(PlanetAuxData).GetMethod(nameof(PlanetAuxData.RawSnap), new[] { typeof(Vector3) });
                int nativeSnap = Enumerable.Range(0, source.Count).Single(i => rawSnap.Equals(operand.GetValue(source[i])));
                Check(nativeSnap >= 9 && operand.GetValue(source[nativeSnap - 9]) is FieldInfo veinType &&
                    veinType.DeclaringType == typeof(VeinData) && veinType.Name == nameof(VeinData.type) &&
                    (int)EVeinType.Oil == 7 && Equals(opcode.GetValue(source[nativeSnap - 8]), OpCodes.Ldc_I4_7) &&
                    Equals(opcode.GetValue(source[nativeSnap - 7]), OpCodes.Bne_Un_S),
                    algorithm.Name + " uses raw snap only inside the original oil-type branch");
                object[] rewritten = ((IEnumerable)transform.Invoke(null, new object[] { source })).Cast<object>().ToArray();
                int i = Array.FindIndex(rewritten, c => operand.GetValue(c) is MethodInfo m &&
                    m.DeclaringType == typeof(ScaledVeinClusters) && m.Name == "EraseNativeVegetation");
                Check(rewritten.Length == source.Count + 2 && i >= 2 &&
                    Equals(opcode.GetValue(rewritten[i - 2]), OpCodes.Ldarg_0) &&
                    operand.GetValue(rewritten[i - 1]) is FieldInfo field &&
                    field.DeclaringType == typeof(PlanetAlgorithm) && field.Name == "planet",
                    algorithm.Name + " injects the correct planet only into its erase call");
                object oilSnap = rewritten.Single(c => rawSnap.Equals(operand.GetValue(c)));
                Check(ReferenceEquals(source[nativeSnap], oilSnap) && Equals(opcode.GetValue(oilSnap), OpCodes.Callvirt),
                    algorithm.Name + " keeps the original active-grid oil snap intact");
            }
        }

        private static VeinData[] Fixture(float radius)
        {
            var pool = new VeinData[5];
            for (int i = 1; i < pool.Length; i++)
            {
                Vector3 position = new Vector3((i - 2) * 0.02f, 1f, 0f).normalized * (radius + 1f);
                pool[i] = new VeinData
                {
                    id = i, groupIndex = (short)(i == 4 ? 2 : 1), amount = 86000 + i,
                    modelIndex = (short)i, productId = i,
                    type = i == 4 ? EVeinType.Oil : EVeinType.Titanium, pos = position
                };
            }
            return pool;
        }

        private static T Uninitialized<T>() =>
            (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }
    }
}
