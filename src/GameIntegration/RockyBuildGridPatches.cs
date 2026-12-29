using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Keeps terrain sampling in raw coordinates and constructs one common
    /// building and foundation lattice per versioned rocky planet.
    /// </summary>
    internal static class RockyBuildGridPatches
    {
        private const int MinimumRadius = 200;
        private const int MaximumRadius = 1000;
        // The shipped Building Grid DXBC looks up longitude counts using
        // (count + 0.5) / 512, and the largest supported table band is 500.
        private const int MaximumNativeGridRadius = 500;
        private const int RadiusStep = 100;
        private const int ColorCount = 16;
        private const float NativeAngularSpanMinimum = 0.0031415927f;

        private sealed class GridDimensions
        {
            internal readonly float EffectiveRadius;
            internal readonly float GridRadius;

            internal GridDimensions(float effectiveRadius)
            {
                EffectiveRadius = effectiveRadius;
                GridRadius = Math.Min(effectiveRadius, MaximumNativeGridRadius);
            }
        }

        private static readonly ConditionalWeakTable<PlanetData, GridDimensions> Refined =
            new ConditionalWeakTable<PlanetData, GridDimensions>();

        internal static void Register(PlanetData planet) => Register(planet, allowMoon: false);

        internal static void Register(PlanetData planet, bool allowMoon, bool validateOnly = false)
        {
            if (planet == null || planet.type == EPlanetType.Gas || planet.orbitAround != 0 && !allowMoon ||
                planet.radius != MinimumRadius || planet.realRadius == MinimumRadius)
                return;

            float radius = planet.realRadius;
            if (!(radius > MinimumRadius && radius <= MaximumRadius) || radius % RadiusStep != 0f)
                throw Failure(planet, "An expanded rocky build grid requires an exact supported effective radius.");
            if (validateOnly) return;
            GridDimensions dimensions = Refined.GetValue(planet, p => new GridDimensions(p.realRadius));
            if (dimensions.EffectiveRadius != radius)
                throw Failure(planet, "The planet's settled building grid radius changed.");
        }

        internal static bool UsesRefinedGrid(PlanetData planet) =>
            planet != null && Refined.TryGetValue(planet, out _);

        internal static float SegmentRadius(PlanetData planet) =>
            TryGetSegmentRadius(planet, out float radius) ? radius : planet.radius;

        private static bool TryGetSegmentRadius(PlanetData planet, out float gridRadius)
        {
            if (planet != null)
            {
                if (!Refined.TryGetValue(planet, out var dimensions) && ScaledVeinClusters.UsesAreaVeins(planet))
                {
                    // Native scans create an unloaded copy before constructing its grid.
                    // These new worlds need the same oil snap and ore exclusion zones
                    // in the copy and in the original planet's eventual factory.
                    Register(planet, allowMoon: true);
                    Refined.TryGetValue(planet, out dimensions);
                }
                if (dimensions != null)
                {
                    gridRadius = dimensions.GridRadius;
                    return true;
                }
            }
            gridRadius = 0f;
            return false;
        }

        // Retain the exact legacy scale and account for the 500-segment visual
        // cap on new worlds when comparing to the vanilla cell size.
        internal static float CellSpacingScale(PlanetData planet) =>
            planet == null || planet.type == EPlanetType.Gas ? 1f :
            Refined.TryGetValue(planet, out var dimensions) ? dimensions.EffectiveRadius / dimensions.GridRadius :
            planet.scale;

        internal static void Install(Harmony harmony)
        {
            var patch = typeof(RockyBuildGridPatches);
            HarmonyMethod radiusHook = PatchHelpers.Hook(patch, nameof(UseVersionedGridRadius));
            foreach (ConstructorInfo constructor in new[]
            {
                typeof(PlanetAuxData).GetConstructor(new[] { typeof(PlanetData) }),
                typeof(PlatformSystem).GetConstructor(new[] { typeof(PlanetData) }),
                typeof(PlatformSystem).GetConstructor(new[] { typeof(PlanetData), typeof(bool) })
            })
            {
                if (constructor == null) throw new MissingMethodException("A native planetary grid constructor was not found.");
                harmony.Patch(constructor, transpiler: radiusHook);
            }

            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlatformSystem), nameof(PlatformSystem.Import), typeof(BinaryReader)),
                prefix: PatchHelpers.Hook(patch, nameof(BeforePlatformImport)));

            PatchBlueprintLongitude(typeof(float), nameof(BeforeBlueprintLatitude));
            PatchBlueprintLongitude(typeof(Vector3), nameof(BeforeBlueprintDirection));

            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_Path), nameof(BuildTool_Path.GetGridWidth), typeof(Vector3), typeof(Vector3)),
                prefix: PatchHelpers.Hook(patch, nameof(BeforePathWidth)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetGrid), nameof(PlanetGrid.CalcLocalGridSize), typeof(Vector3), typeof(Vector3)),
                transpiler: PatchHelpers.Hook(patch, nameof(UseVersionedAngularMinimum)));

            void PatchBlueprintLongitude(Type latitude, string prefix) =>
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BlueprintUtils), nameof(BlueprintUtils.GetLongitudeSegmentCount), latitude, typeof(int)),
                    prefix: PatchHelpers.Hook(patch, prefix));
        }

        private static IEnumerable<CodeInstruction> UseVersionedGridRadius(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo radius = PatchHelpers.DeclaredField(typeof(PlanetData), nameof(PlanetData.radius));
            MethodInfo substitute = PatchHelpers.DeclaredMethod(typeof(RockyBuildGridPatches), nameof(SegmentRadius));
            int matches = 0;
            for (int i = 0; i + 7 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Ldfld || !Equals(code[i].operand, radius) ||
                    !PatchHelpers.IsFloat(code[i + 1], 4f) || code[i + 2].opcode != OpCodes.Div ||
                    !PatchHelpers.IsFloat(code[i + 3], 0.1f) || code[i + 4].opcode != OpCodes.Add ||
                    code[i + 5].opcode != OpCodes.Conv_I4 || code[i + 6].opcode != OpCodes.Ldc_I4_4 ||
                    code[i + 7].opcode != OpCodes.Mul)
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = substitute;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Expected one native floor-to-four planetary grid radius.");
            return code;
        }

        private static bool BeforeBlueprintLatitude(float __0, int __1, ref int __result)
        {
            if (!HasRefinedSegment(GameMain.localPlanet, __1)) return true;
            __result = PlanetGrid.DetermineLngSegmentCountFromRad(__0, __1);
            return false;
        }

        private static bool BeforeBlueprintDirection(Vector3 __0, int __1, ref int __result)
        {
            if (!HasRefinedSegment(GameMain.localPlanet, __1)) return true;
            __result = PlanetGrid.DetermineLngSegmentCountFromRad(BlueprintUtils.GetLatitudeRad(__0), __1);
            return false;
        }

        private static bool HasRefinedSegment(PlanetData planet, int segment) =>
            TryGetSegmentRadius(planet, out float radius) && segment == (int)radius;

        private static bool BeforePathWidth(BuildTool_Path __instance, Vector3 __0, Vector3 __1, ref float __result)
        {
            PlanetData planet = __instance.planet;
            PlanetGrid grid = planet?.aux?.activeGrid;
            if (grid == null || !HasRefinedSegment(planet, grid.segment)) return true;
            __result = RefinedPathWidth(planet.realRadius, grid.segment, __0, __1);
            return false;
        }

        internal static float RefinedPathWidth(float radius, int segment, Vector3 position, Vector3 forward)
        {
            const float Circle = MathF.PI * 2f;
            float meridianSpacing = radius * Circle / (segment * 5);
            Vector3 normal = position.normalized;
            Vector3 east = Vector3.Cross(normal, Vector3.up);
            float horizontal = east.magnitude;
            if (horizontal <= 0.001f) return meridianSpacing;
            float fraction = Mathf.Clamp01(Mathf.Abs(Vector3.Dot(east / horizontal, forward)));
            int longitude = PlanetGrid.DetermineLngSegmentCountFromRad(Mathf.Asin(normal.y), segment);
            float longitudeSpacing = radius * horizontal * Circle / (longitude * 5);
            return meridianSpacing + fraction * (longitudeSpacing - meridianSpacing);
        }

        private static float LocalAngularMinimum(PlanetGrid grid)
        {
            PlanetData planet = GameMain.localPlanet;
            return HasRefinedSegment(planet, grid.segment) && ReferenceEquals(planet.aux?.activeGrid, grid)
                ? NativeAngularSpanMinimum * MinimumRadius / grid.segment
                : NativeAngularSpanMinimum;
        }

        private static IEnumerable<CodeInstruction> UseVersionedAngularMinimum(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo substitute = PatchHelpers.DeclaredMethod(typeof(RockyBuildGridPatches), nameof(LocalAngularMinimum));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!PatchHelpers.IsFloat(code[i], NativeAngularSpanMinimum)) continue;
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(++i, new CodeInstruction(OpCodes.Call, substitute));
                matches++;
            }
            if (matches != 1) throw new InvalidOperationException("Expected one native grid angular width floor.");
            return code;
        }

        private static void BeforePlatformImport(PlatformSystem __instance, BinaryReader r)
        {
            PlanetData planet = __instance.planet;
            if (!UsesRefinedGrid(planet)) return;
            try
            {
                VerifyPlatformPayload(r, __instance.maxReformCount, __instance.reformOffsets);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException)
            {
                throw Failure(planet, "The saved foundation lattice differs from the generated refined grid.", e);
            }
        }

        // Native import tolerates mismatches by truncating tiles and copying
        // partial offsets. A versioned grid cannot safely reinterpret them.
        internal static void VerifyPlatformPayload(BinaryReader reader, int cellCount, int[] offsets)
        {
            Stream stream = reader.BaseStream;
            if (cellCount <= 0 || offsets == null || offsets.Length < 2 || offsets[offsets.Length - 1] != cellCount)
                throw new InvalidDataException("Expected a complete generated foundation lattice.");
            if (!stream.CanSeek) throw new InvalidDataException("Expected a seekable foundation payload.");
            long start = stream.Position;
            try
            {
                if (reader.ReadInt32() != 1)
                    throw new InvalidDataException("Unsupported native foundation payload version.");
                int tileBytes = reader.ReadInt32();
                if (tileBytes < 0 || (tileBytes != 0 && tileBytes != cellCount))
                    throw new InvalidDataException("Unexpected foundation tile count.");
                stream.Seek(tileBytes, SeekOrigin.Current);
                if (reader.ReadInt32() != offsets.Length)
                    throw new InvalidDataException("Unexpected number of latitude offsets.");
                foreach (int offset in offsets)
                    if (reader.ReadInt32() != offset)
                        throw new InvalidDataException("Unexpected foundation latitude offset.");
                if (reader.ReadInt32() != ColorCount || stream.Length - stream.Position < ColorCount * 4 * sizeof(float))
                    throw new InvalidDataException("Incomplete native foundation palette.");
            }
            finally { stream.Position = start; }
        }

        private static TitanWorldsGenerationException Failure(PlanetData planet, string reason, Exception inner = null) =>
            new TitanWorldsGenerationException("Grid", $"planet[{planet.id}].buildGrid", reason, inner);
    }
}
