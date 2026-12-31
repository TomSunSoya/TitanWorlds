using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class AstrophysicalTerrainTests
    {
        internal static void Register(Action<string, Action> run)
        {
            VeinScreeningTests.Register(run);
            run("pooled relief matches scalar centimetres across ranges, shorelines and concurrent workers",
                P5DysonUiTests.WithReferences(HeightMapParity));
            run("astrophysical relief preserves the side of fractional lava and swamp shorelines",
                P5DysonUiTests.WithReferences(ShorelineDamping));
            run("astrophysical terrain binds only native noise samples across all fifteen algorithms",
                P5DysonUiTests.WithReferences(NativeSamplingSites));
            run("geothermal depth uses three native probes and preserves legacy and scan height units",
                P5DysonUiTests.WithReferences(GeothermalProbes));
            run("evolved rare vein placement accepts exact 1000 m plateaus on enlarged liquid worlds",
                P5DysonUiTests.WithReferences(DryHeightPlateauBoundary));
        }

        private static void HeightMapParity()
        {
            // The short reference chunks always use the original scalar path.
            // Concurrent, disjoint parameter sets catch accidental table sharing.
            System.Threading.Tasks.Parallel.For(0, 32, new System.Threading.Tasks.ParallelOptions
                { MaxDegreeOfParallelism = 4 }, index =>
            {
                int length = new[] { 16383, 16384, 16385, 65536, 161604, 412164, 65536, 16384 }[index % 8];
                int first = new[] { 19000, 20000, 19000, 0, 18888, 64000, 0, 19000 }[index % 8];
                int width = new[] { 211, 1, 4096, 65536, 2345, 1536, 16384, 4097 }[index % 8];
                var raw = new ushort[length];
                for (int i = 0; i < raw.Length; i++) raw[i] = (ushort)(first + (i * 1999 % width));
                double scale = 1.5 + (index % 8) * .5;
                double land = (float)Math.Pow(scale, -1.15), bed = (float)(1 / scale);
                void Transform(ushort[] a)
                {
                    if (index < 16)
                        ScaledTerrainReliefPatches.DampHeights(a, index < 8 ? 20000.5 : 20019.65, land, bed);
                    else
                        ScaledTerrainReliefPatches.DampRecessedLiquidHeights(a, 200, index < 24 ? -.7f : -2.5f, scale, land, bed);
                }
                var result = (ushort[])raw.Clone();
                Transform(result);
                const int size = 2048;
                for (int offset = 0; offset < length; offset += size)
                {
                    var reference = new ushort[Math.Min(size, length - offset)];
                    Array.Copy(raw, offset, reference, 0, reference.Length);
                    Transform(reference);
                    if (!result.AsSpan(offset, reference.Length).SequenceEqual(reference.AsSpan()))
                        throw new InvalidOperationException($"Relief mismatch in case {index} at block {offset}.");
                }
            });
        }

        private static void ShorelineDamping()
        {
            foreach (float radius in new[] { 400f, 800f, 1000f })
            {
                double scale = radius / 200;
                double land = Math.Pow(scale, -1.15);
                {
                    double anchor = 20000;
                    var heights = Enumerable.Range(0, ushort.MaxValue + 1).Select(i => (ushort)i).ToArray();
                    ScaledTerrainReliefPatches.DampHeights(heights, anchor, land, 1.0 / scale);
                    for (int i = 1; i < heights.Length; i++)
                    {
                        Check(heights[i] >= heights[i - 1], "damping preserves ordering and the ushort range");
                        Check((i >= anchor) == (heights[i] >= anchor), "damping preserves shorelines");
                    }
                    int deep = (int)Math.Floor(anchor) - 200;
                    Near(scale * (anchor - heights[deep]) / 100, (anchor - deep) / 100, 0.03, "physical seabed depth");
                    int peak = (int)Math.Ceiling(anchor) + 350;
                    Near(scale * (heights[peak] - anchor) / 100, Math.Pow(scale, -0.15) * (peak - anchor) / 100,
                        0.03, "world land height");
                }
                foreach (float offset in new[] { -2.5f, -0.7f })
                {
                    double nativeShore = 20000 + 100.0 * offset;
                    double scaledShore = 20000 + 100.0 * (offset / scale);
                    var heights = Enumerable.Range(0, ushort.MaxValue + 1).Select(i => (ushort)i).ToArray();
                    ScaledTerrainReliefPatches.DampRecessedLiquidHeights(heights, 200.0, offset, scale, land, 1.0 / scale);
                    for (int i = 1; i < heights.Length; i++)
                    {
                        Check(heights[i] >= heights[i - 1], "recessed damping preserves ordering and the ushort range");
                        Check((i >= nativeShore) == (heights[i] >= scaledShore), "recessed damping preserves liquid shorelines");
                        Check((i >= 20000) == (heights[i] >= 20000), "recessed damping preserves the buildable land datum");
                    }
                    Check(heights[20010] >= 20000, "thin lava plateau stays at or above realRadius");
                    int deep = (int)Math.Floor(nativeShore) - 200;
                    Near(scale * (scaledShore - heights[deep]) / 100, (nativeShore - deep) / 100, 0.03, "physical recessed depth");
                    int peak = 20000 + 350;
                    Near(scale * (heights[peak] - 20000) / 100, Math.Pow(scale, -0.15) * 3.50,
                        0.03, "world plateau height");
                }
            }
        }

        private static void NativeSamplingSites()
        {
            int[] expected = { 0, 3, 2, 4, 2, 8, 6, 3, 1, 6, 12, 3, 3, 1, 11 };
            MethodInfo scale = typeof(ScaledTerrainReliefPatches).GetMethod("ScaleSampling", BindingFlags.NonPublic | BindingFlags.Static);
            int replacements = 0;
            for (int algorithm = 0; algorithm < expected.Length; algorithm++)
            {
                Type type = typeof(PlanetAlgorithm).Assembly.GetType("PlanetAlgorithm" + algorithm, true);
                MethodInfo generate = type.GetMethod(nameof(PlanetAlgorithm.GenerateTerrain));
                IList native = P5DysonUiTests.OriginalInstructions(generate);
                FieldInfo operand = native[0].GetType().GetField("operand");
                var generator = new DynamicMethod("TerrainTestSlots", typeof(void), Type.EmptyTypes).GetILGenerator();
                var changed = ((IEnumerable)scale.Invoke(null, new object[] { native, generator, generate })).Cast<object>().ToArray();
                int adapters = changed.Select(i => operand.GetValue(i)).OfType<MethodInfo>()
                    .Count(m => m.DeclaringType == typeof(ScaledTerrainReliefPatches) && m.Name.StartsWith("Sample", StringComparison.Ordinal));
                Check(adapters == expected[algorithm], "native Simplex sites for algorithm " + algorithm);
                Check(!changed.Any(instruction => operand.GetValue(instruction) is MethodInfo m &&
                    m.DeclaringType == typeof(SimplexNoise) && m.Name.StartsWith("Noise", StringComparison.Ordinal)),
                    "no original noise call survives outside the transformed sampling adapters");
                replacements += adapters;
            }
            Check(replacements == expected.Sum(), "all algorithms verified");
        }

        private static void GeothermalProbes()
        {
            MethodInfo target = typeof(PowerSystem).GetMethod(nameof(PowerSystem.CalculateGeothermalStrength));
            MethodInfo transform = typeof(GeothermalPatches).GetMethod("UseMagmaDepth", BindingFlags.NonPublic | BindingFlags.Static);
            IList native = P5DysonUiTests.OriginalInstructions(target);
            FieldInfo operand = native[0].GetType().GetField("operand");
            var changed = ((IEnumerable)transform.Invoke(null, new object[] { native })).Cast<object>();
            Check(changed.Select(i => operand.GetValue(i)).OfType<MethodInfo>().Count(m =>
                m.DeclaringType == typeof(GeothermalPatches) && m.Name == nameof(GeothermalPatches.QueryMagmaHeight)) == 3,
                "only native magma samples are replaced");

            foreach (float scale in new[] { 2f, 5f })
            {
                var planet = new PlanetData { id = 102, galaxy = new GalaxyData(), radius = 200f, scale = scale,
                    type = EPlanetType.Vocano, waterItemId = -1, waterHeight = -2.5f };
                PlanetRawData legacy = FlatSample(195.6f);
                Near(GeothermalPatches.QueryMagmaHeight(legacy, Vector3.forward, planet), 195.6, 0.001,
                    "legacy geothermal evaluates base height");

                var surface = new AstrophysicalSurface(0.7f, 1f + 0.25f * (scale - 1f), (float)Math.Pow(scale, 0.4),
                    (float)Math.Pow(scale, -1.15), 1f / scale);
                ScaledTerrainReliefPatches.Register(planet, surface);
                PlanetData unloaded = PlanetData.GetUnloadedCopy(planet);
                Check(ScaledTerrainReliefPatches.TryGet(unloaded, out var frozen) && ReferenceEquals(surface, frozen),
                    "a scan copy loads the same frozen body parameters");

                PlanetRawData newDeep = FlatSample((planet.realRadius - 2.5f - 1.9f) / scale);
                PlanetRawData newShallow = FlatSample((planet.realRadius - 2.5f + 0.01f) / scale);
                Near(GeothermalPatches.QueryMagmaHeight(newDeep, Vector3.forward, planet), 195.6, 0.05,
                    "new geothermal evaluates actual magma depth");
                Near(GeothermalPatches.QueryMagmaHeight(newShallow, Vector3.forward, planet), 197.5, 0.05,
                    "the new shallow probe follows the visual liquid surface");
                Check(GeothermalPatches.QueryMagmaHeight(newDeep, Vector3.forward, planet) ==
                    GeothermalPatches.QueryMagmaHeight(newDeep, Vector3.forward, unloaded), "identical copy query");
            }
        }

        private static void DryHeightPlateauBoundary()
        {
            var lava5x = new PlanetData
            {
                id = 107, radius = 200f, scale = 5f, type = EPlanetType.Vocano,
                waterItemId = -1, waterHeight = -2.5f
            };
            Check(CompanionRareVeinEnricher.IsDryHeight(lava5x, 1000f),
                "5x Lava 1 plateau at exact 1000 m lies above magma and is dry");
            Check(!CompanionRareVeinEnricher.IsDryHeight(lava5x, 999.95f),
                "recessed lava shoreline cliff below 1000 m stays excluded");

            var ocean5x = new PlanetData
            {
                id = 108, radius = 200f, scale = 5f, type = EPlanetType.Ocean,
                waterItemId = 1000, waterHeight = 0f
            };
            Check(CompanionRareVeinEnricher.IsDryHeight(ocean5x, 1000f),
                "5x ocean coast at exact 1000 m is valid dry ground");
            Check(!CompanionRareVeinEnricher.IsDryHeight(ocean5x, 999.95f),
                "submerged seabed below 1000 m stays excluded");

            var dry5x = new PlanetData { id = 109, radius = 200f, scale = 5f, type = EPlanetType.Desert, waterItemId = 0 };
            var frozen5x = new PlanetData { id = 110, radius = 200f, scale = 5f, type = EPlanetType.Desert, waterItemId = -2 };
            Check(CompanionRareVeinEnricher.IsDryHeight(dry5x, 999.5f) &&
                !CompanionRareVeinEnricher.IsDryHeight(dry5x, 0f) &&
                !CompanionRareVeinEnricher.IsDryHeight(dry5x, float.PositiveInfinity) &&
                CompanionRareVeinEnricher.IsDryHeight(frozen5x, 999.5f),
                "waterless and frozen planets keep positive finite terrain valid");
        }

        private static PlanetRawData FlatSample(float rawHeight)
        {
            var data = new PlanetRawData(16);
            data.InitModData(null);
            Array.Fill(data.vertices, Vector3.forward);
            Array.Fill(data.heightData, (ushort)Math.Round(rawHeight * 100));
            return data;
        }

        private static void Near(double actual, double expected, double tolerance, string message) =>
            Check(Math.Abs(actual - expected) <= tolerance, $"{message}: {actual} vs {expected}");

        private static void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }
    }
}
