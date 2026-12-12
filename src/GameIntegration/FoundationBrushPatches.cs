using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class FoundationBrushPatches
    {
        private const float RadiusPerCell = 0.990946f;
        private static readonly MethodInfo ClampRelief = PatchHelpers.DeclaredMethod(typeof(Mathf), nameof(Mathf.Min), typeof(float), typeof(float));
        private static readonly MethodInfo Abs = PatchHelpers.DeclaredMethod(typeof(Mathf), nameof(Mathf.Abs), typeof(float));
        private static readonly MethodInfo BrushScaleMethod = PatchHelpers.DeclaredMethod(typeof(FoundationBrushPatches), nameof(BrushScale));
        private static readonly MethodInfo MeshScaleMethod = PatchHelpers.DeclaredMethod(typeof(FoundationBrushPatches), nameof(MeshScale));
        private static readonly FieldInfo RawRadius = PatchHelpers.DeclaredField(typeof(PlanetData), nameof(PlanetData.radius));
        private static readonly MethodInfo LayerOrigin = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin));

        internal static void Install(Harmony harmony)
        {
            HarmonyMethod hook = PatchHelpers.Hook(typeof(FoundationBrushPatches), nameof(UseWorldBrushDistances));
            foreach (string name in new[] { "ComputeFlattenTerrainReform", "FlattenTerrainReform",
                "ComputeRestoreTerrainReform", "RestoreTerrainReform" })
            {
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetFactory), name), transpiler: hook);
            }
        }

        private static float BrushScale(PlanetFactory factory, float radius)
        {
            PlanetData planet = factory.planet;
            return SquareBrushScale(radius, RockyBuildGridPatches.CellSpacingScale(planet), planet.type != EPlanetType.Gas);
        }

        internal static float MeshScale(PlanetFactory factory)
        {
            PlanetData planet = factory.planet;
            // Mesh precision is independent of the foundation grid. Square and
            // fixed-radius pit strokes both need the enclosing triangle vertices.
            return planet.type == EPlanetType.Gas ? 1f :
                Math.Max(1f, Math.Max(planet.scale, RockyBuildGridPatches.CellSpacingScale(planet)));
        }

        internal static float SquareBrushScale(float radius, float scale, bool solid)
        {
            // DSP 29151 uses these ten radii for the reform tool's grid strokes.
            // The separate 11.25 m Dark Fog/ruin circle is measured in world units.
            if (!solid || !(scale > 1f) || !(radius >= RadiusPerCell && radius <= RadiusPerCell * 10f)) return 1f;
            float cells = radius / RadiusPerCell;
            return Math.Abs(cells - Math.Round(cells)) < 0.0001 ? scale : 1f;
        }

        private static IEnumerable<CodeInstruction> UseWorldBrushDistances(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod, ILGenerator generator)
        {
            var source = new List<CodeInstruction>(instructions);
            ParameterInfo[] parameters = __originalMethod.GetParameters();
            int radius = 1 + Array.FindIndex(parameters, parameter => parameter.Name == "radius");
            int fade = 1 + Array.FindIndex(parameters, parameter => parameter.Name == "fade0");
            if (radius == 0 || fade == 0) throw new InvalidOperationException("Native terrain brush signature changed.");
            bool restore = __originalMethod.Name == "ComputeRestoreTerrainReform";
            bool quote = restore || __originalMethod.Name == "ComputeFlattenTerrainReform";
            int expectedRelief = __originalMethod.Name == "RestoreTerrainReform" ? 0 : restore ? 2 : 1;

            LocalBuilder gridScale = generator.DeclareLocal(typeof(float));
            LocalBuilder meshScale = expectedRelief > 0 ? generator.DeclareLocal(typeof(float)) : null;
            var code = new List<CodeInstruction>(source.Count + 20)
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                LoadArg(radius),
                new CodeInstruction(OpCodes.Call, BrushScaleMethod),
                new CodeInstruction(OpCodes.Stloc, gridScale)
            };
            if (meshScale != null)
            {
                code.Add(new CodeInstruction(OpCodes.Ldarg_0));
                code.Add(new CodeInstruction(OpCodes.Call, MeshScaleMethod));
                code.Add(new CodeInstruction(OpCodes.Stloc, meshScale));
                code.Add(LoadArg(fade));
                ScaleValue(code, meshScale);
                code.Add(StoreArg(fade));
            }
            code.Add(LoadArg(radius));
            ScaleValue(code, gridScale);
            code.Add(StoreArg(radius));
            int relief = 0, fullPlate = 0, shrink = 0, restoreExtent = 0, restoreFade = 0, vegetationPlane = 0;
            for (int i = 0; i < source.Count; i++)
            {
                CodeInstruction instruction = source[i];
                code.Add(instruction);
                if (i >= 3 && instruction.Calls(ClampRelief) && source[i - 1].Calls(Abs) && PatchHelpers.IsFloat(source[i - 3], 9f))
                {
                    // Relief comes from raw heightData. Convert after the native
                    // magnitude clamp, before it contributes to a world distance.
                    if (meshScale != null) ScaleValue(code, meshScale);
                    relief++;
                }
                if (quote && PatchHelpers.IsFloat(instruction, 8f))
                {
                    // The native full-height footprint near a painted cell is
                    // a squared distance; the 1/9 and 4/9 falloffs stay fractions.
                    ScaleValue(code, meshScale);
                    ScaleValue(code, meshScale);
                    fullPlate++;
                }
                if (!quote && i >= 1 && PatchHelpers.IsFloat(instruction, 0.15f) && source[i - 1].opcode == OpCodes.Conv_R4)
                {
                    ScaleValue(code, gridScale);
                    shrink++;
                }
                if (restore && PatchHelpers.IsFloat(instruction, 9f) && i + 1 < source.Count && source[i + 1].opcode == OpCodes.Add)
                {
                    // Extra reach for neighbouring support before removal.
                    ScaleValue(code, meshScale);
                    restoreExtent++;
                }
                if (restore && PatchHelpers.IsFloat(instruction, 1.5f) && i >= 3 && PatchHelpers.IsFloat(source[i - 3], 0.05f))
                {
                    // Removal blend width, distinct from the native index search's
                    // dimensionless 1.5 multiplier later in the same method.
                    ScaleValue(code, meshScale);
                    restoreFade++;
                }
                if (__originalMethod.Name == "RestoreTerrainReform" && instruction.LoadsField(RawRadius) &&
                    i + 2 < source.Count && PatchHelpers.IsFloat(source[i + 1], 0.15f) && source[i + 2].opcode == OpCodes.Add)
                {
                    // Vegetation retained next to a protected tile sits 0.05 m
                    // below the foundation plane. Its pose is in world units.
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = LayerOrigin;
                    vegetationPlane++;
                }
            }
            if (relief != expectedRelief || fullPlate != (quote ? 1 : 0) || shrink != (quote ? 0 : 1) ||
                restoreExtent != (restore ? 1 : 0) || restoreFade != (restore ? 1 : 0) ||
                vegetationPlane != (__originalMethod.Name == "RestoreTerrainReform" ? 1 : 0))
                throw new InvalidOperationException($"{__originalMethod.Name} terrain distances differ from DSP 29151 " +
                    $"(relief={relief}, centre={fullPlate}, inset={shrink}, restoreReach={restoreExtent}, " +
                    $"restoreFade={restoreFade}, vegetationPlane={vegetationPlane}).");
            return code;
        }

        private static CodeInstruction LoadArg(int index) => new CodeInstruction(OpCodes.Ldarg_S, (byte)index);
        private static CodeInstruction StoreArg(int index) => new CodeInstruction(OpCodes.Starg_S, (byte)index);

        private static void ScaleValue(List<CodeInstruction> code, LocalBuilder scale)
        {
            code.Add(new CodeInstruction(OpCodes.Ldloc, scale));
            code.Add(new CodeInstruction(OpCodes.Mul));
        }
    }
}
