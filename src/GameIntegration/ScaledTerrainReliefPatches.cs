using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledTerrainReliefPatches
    {
        private static readonly ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, (AstrophysicalSurface Surface, bool ScreenVeins)>> Surfaces =
            new ConditionalWeakTable<GalaxyData, ConcurrentDictionary<int, (AstrophysicalSurface, bool)>>();

        internal static void Register(PlanetData planet, AstrophysicalSurface surface, bool screenVeins = false)
        {
            if (surface != null && planet.galaxy != null)
                Surfaces.GetOrCreateValue(planet.galaxy).TryAdd(planet.id, (surface, screenVeins));
        }

        internal static bool TryGet(PlanetData planet, out AstrophysicalSurface surface, bool forVeinScreening = false)
        {
            // GetUnloadedCopy preserves the galaxy and astro ID even though it
            // deliberately drops all terrain, scale registrations and factory state.
            surface = null;
            if (planet?.galaxy == null || planet.type == EPlanetType.Gas || !(planet.scale > 1f) ||
                !Surfaces.TryGetValue(planet.galaxy, out var bodies) || !bodies.TryGetValue(planet.id, out var body) ||
                forVeinScreening && !body.ScreenVeins) return false;
            surface = body.Surface;
            return true;
        }

        private static readonly Type[] TerrainAlgorithms =
        {
            typeof(PlanetAlgorithm0), typeof(PlanetAlgorithm1), typeof(PlanetAlgorithm2), typeof(PlanetAlgorithm3),
            typeof(PlanetAlgorithm4), typeof(PlanetAlgorithm5), typeof(PlanetAlgorithm6), typeof(PlanetAlgorithm7),
            typeof(PlanetAlgorithm8), typeof(PlanetAlgorithm9), typeof(PlanetAlgorithm10), typeof(PlanetAlgorithm11),
            typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13), typeof(PlanetAlgorithm14)
        };

        private static readonly int[] ExpectedSamples = { 0, 3, 2, 4, 2, 8, 6, 3, 1, 6, 12, 3, 3, 1, 11 };

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(ScaledTerrainReliefPatches);
            HarmonyMethod horizontal = PatchHelpers.Hook(patch, nameof(ScaleSampling));
            HarmonyMethod vertical = PatchHelpers.Hook(patch, nameof(AfterTerrain));
            foreach (Type algorithm in TerrainAlgorithms)
            {
                MethodInfo generate = PatchHelpers.DeclaredMethod(algorithm, nameof(PlanetAlgorithm.GenerateTerrain),
                    typeof(double), typeof(double));
                harmony.Patch(generate, transpiler: horizontal, postfix: vertical);
            }
            return TerrainAlgorithms.Length;
        }

        private static IEnumerable<CodeInstruction> ScaleSampling(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator, MethodBase __originalMethod)
        {
            Type patch = typeof(ScaledTerrainReliefPatches);
            int algorithm = Array.IndexOf(TerrainAlgorithms, __originalMethod.DeclaringType);
            if (algorithm < 0) throw new InvalidOperationException("Unknown native terrain algorithm.");
            int expected = ExpectedSamples[algorithm];
            if (expected == 0) return instructions;

            // Resolve the frozen value once per GenerateTerrain call. Rewriting
            // only Simplex call sites preserves latitude masks, explicit crater
            // positions and the unit-normal vertex arrays shared by raw planets.
            LocalBuilder frequency = generator.DeclareLocal(typeof(double));
            var code = new List<CodeInstruction>
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, PatchHelpers.DeclaredField(typeof(PlanetAlgorithm), "planet")),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(patch, nameof(SamplingFrequency))),
                new CodeInstruction(OpCodes.Stloc, frequency)
            };
            int matches = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(SimplexNoise) &&
                    (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt))
                {
                    string adapter = method.Name switch
                    {
                        nameof(SimplexNoise.Noise) when method.GetParameters().Length == 3 => nameof(SampleNoise),
                        nameof(SimplexNoise.Noise3DFBM) => nameof(SampleFractal),
                        nameof(SimplexNoise.Noise3DFBMInitialAmp) => nameof(SampleFractalInitialAmplitude),
                        nameof(SimplexNoise.RidgedNoise) => nameof(SampleRidges),
                        _ => throw new InvalidOperationException("Unexpected native terrain noise method " + method.Name)
                    };
                    code.Add(new CodeInstruction(instruction) { opcode = OpCodes.Ldloc, operand = frequency });
                    code.Add(new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(patch, adapter)));
                    matches++;
                    continue;
                }
                code.Add(instruction);
            }
            if (matches != expected)
                throw new InvalidOperationException($"Expected {expected} native terrain samples for algorithm {algorithm}, found {matches}.");
            return code;
        }

        private static double SamplingFrequency(PlanetData planet) =>
            TryGet(planet, out var surface) ? surface.TerrainFrequency : 1.0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SampleNoise(SimplexNoise noise, double x, double y, double z, double frequency) =>
            noise.Noise(x * frequency, y * frequency, z * frequency);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SampleFractal(SimplexNoise noise, double x, double y, double z, int octaves,
            double amplitude, double wavelength, double frequency) =>
            noise.Noise3DFBM(x * frequency, y * frequency, z * frequency, octaves, amplitude, wavelength);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SampleFractalInitialAmplitude(SimplexNoise noise, double x, double y, double z,
            int octaves, double amplitude, double wavelength, double initialAmplitude, double frequency) =>
            noise.Noise3DFBMInitialAmp(x * frequency, y * frequency, z * frequency, octaves, amplitude, wavelength, initialAmplitude);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SampleRidges(SimplexNoise noise, double x, double y, double z,
            int octaves, double amplitude, double wavelength, double initialAmplitude, double frequency) =>
            noise.RidgedNoise(x * frequency, y * frequency, z * frequency, octaves, amplitude, wavelength, initialAmplitude);

        internal static void AfterTerrain(PlanetData ___planet)
        {
            if (!TryGet(___planet, out var surface) || ___planet.data?.heightData == null) return;
            if (HasRecessedLiquid(___planet))
            {
                DampRecessedLiquidHeights(___planet.data.heightData, ___planet.radius, ___planet.waterHeight,
                    ___planet.scale, surface.TerrainLandRelief, surface.TerrainSeabedRelief);
                return;
            }
            double anchor = ReliefAnchor(___planet) * 100.0;
            DampHeights(___planet.data.heightData, anchor, surface.TerrainLandRelief, surface.TerrainSeabedRelief);
        }

        private static bool HasRecessedLiquid(PlanetData planet) =>
            planet.waterItemId != 0 && planet.waterItemId != -2 && planet.waterHeight < 0f;

        private static double ReliefAnchor(PlanetData planet) =>
            planet.waterItemId == 0 ? 200.20 : planet.radius + planet.waterHeight / (double)planet.scale;

        internal static float UndampScreeningHeight(float damped, PlanetData planet, AstrophysicalSurface surface)
        {
            double radius = planet.radius;
            double anchor = ReliefAnchor(planet);
            if (HasRecessedLiquid(planet))
            {
                if (damped >= radius) return (float)(radius + (damped - radius) / surface.TerrainLandRelief);
                if (damped >= anchor) return (float)(radius + (damped - radius) * planet.scale);
                return (float)(radius + planet.waterHeight + (damped - anchor) / surface.TerrainSeabedRelief);
            }

            // DampHeights uses one anchor on both sides, including for nonzero
            // liquid offsets. The forward transform stores rounded centimetres.
            double delta = damped - anchor;
            return (float)(anchor + delta / (delta >= 0 ? surface.TerrainLandRelief : surface.TerrainSeabedRelief));
        }

        internal static void DampRecessedLiquidHeights(ushort[] heights, double radius, double waterHeight,
            double scale, double landRelief, double bedRelief)
        {
            ushort[] map = PrepareHeightMap(heights, out int first, out int count);
            if (map == null)
            {
                TransformRecessed(heights, heights.Length, radius, waterHeight, scale, landRelief, bedRelief);
                return;
            }
            try
            {
                TransformRecessed(map, count, radius, waterHeight, scale, landRelief, bedRelief);
                ApplyHeightMap(heights, map, first);
            }
            finally { ArrayPool<ushort>.Shared.Return(map); }
        }

        private static void TransformRecessed(ushort[] heights, int count, double radius, double waterHeight,
            double scale, double landRelief, double bedRelief)
        {
            double landCm = radius * 100.0;
            int lowestPlateau = (int)Math.Ceiling(landCm);
            double nativeShoreCm = (radius + waterHeight) * 100.0;
            double scaledShoreCm = (radius + waterHeight / scale) * 100.0;
            int lowestShore = (int)Math.Ceiling(scaledShoreCm);
            int highestWall = Math.Max(lowestShore, lowestPlateau - 1);

            for (int i = 0; i < count; i++)
            {
                ushort raw = heights[i];
                int clamped;
                if (raw >= landCm)
                {
                    int rounded = (int)Math.Round(landCm + (raw - landCm) * landRelief, MidpointRounding.AwayFromZero);
                    clamped = Math.Max(rounded, lowestPlateau);
                }
                else if (raw >= nativeShoreCm)
                {
                    int rounded = (int)Math.Round(landCm + (raw - landCm) / scale, MidpointRounding.AwayFromZero);
                    clamped = Math.Min(highestWall, Math.Max(rounded, lowestShore));
                }
                else
                {
                    int rounded = (int)Math.Round(scaledShoreCm + (raw - nativeShoreCm) * bedRelief, MidpointRounding.AwayFromZero);
                    clamped = Math.Min(rounded, lowestShore - 1);
                }
                heights[i] = (ushort)Math.Min(ushort.MaxValue, Math.Max(0, clamped));
            }
        }

        internal static void DampHeights(ushort[] heights, double anchorCm, double landRelief, double bedRelief)
        {
            ushort[] map = PrepareHeightMap(heights, out int first, out int count);
            if (map == null)
            {
                TransformHeights(heights, heights.Length, anchorCm, landRelief, bedRelief);
                return;
            }
            try
            {
                TransformHeights(map, count, anchorCm, landRelief, bedRelief);
                ApplyHeightMap(heights, map, first);
            }
            finally { ArrayPool<ushort>.Shared.Return(map); }
        }

        // The original scalar transform is a function of one raw centimetre value
        // and this planet's parameters. Evaluate it once per distinct possible
        // input in the observed range. Never share results across planets.
        private static ushort[] PrepareHeightMap(ushort[] heights, out int first, out int count)
        {
            first = count = 0;
            if (heights.Length < 16384) return null;
            int min = ushort.MaxValue, max = 0;
            for (int i = 0; i < heights.Length; i++)
            {
                int raw = heights[i];
                if (raw < min) min = raw;
                if (raw > max) max = raw;
            }
            int range = max - min + 1;
            if (range > 16384 || range > heights.Length / 4) return null;
            first = min;
            count = range;
            ushort[] map = ArrayPool<ushort>.Shared.Rent(range);
            for (int i = 0; i < range; i++) map[i] = (ushort)(min + i);
            return map;
        }

        private static void ApplyHeightMap(ushort[] heights, ushort[] map, int first)
        {
            for (int i = 0; i < heights.Length; i++) heights[i] = map[heights[i] - first];
        }

        private static void TransformHeights(ushort[] heights, int count, double anchorCm, double landRelief, double bedRelief)
        {
            int lowestLand = (int)Math.Ceiling(anchorCm);
            for (int i = 0; i < count; i++)
            {
                double delta = heights[i] - anchorCm;
                double adjusted = anchorCm + delta * (delta >= 0 ? landRelief : bedRelief);
                int rounded = (int)Math.Round(adjusted, MidpointRounding.AwayFromZero);
                // With fractional centimetres at the shoreline, nearest rounding
                // can cross it. Keep the adjacent representable value on each side.
                int sameSide = delta >= 0 ? Math.Max(rounded, lowestLand) : Math.Min(rounded, lowestLand - 1);
                heights[i] = (ushort)Math.Min(ushort.MaxValue, Math.Max(0, sameSide));
            }
        }
    }
}
