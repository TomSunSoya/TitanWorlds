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
        private static readonly MethodInfo ReliefScaleMethod = PatchHelpers.DeclaredMethod(typeof(FoundationBrushPatches), nameof(ReliefScale));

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

        private static float ReliefScale(PlanetFactory factory, float radius)
        {
            PlanetData planet = factory.planet;
            return SquareBrushScale(radius, planet.scale, planet.type != EPlanetType.Gas);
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

            LocalBuilder scale = generator.DeclareLocal(typeof(float));
            LocalBuilder reliefScale = expectedRelief > 0 ? generator.DeclareLocal(typeof(float)) : null;
            var code = new List<CodeInstruction>(source.Count + 20)
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                LoadArg(radius),
                new CodeInstruction(OpCodes.Call, BrushScaleMethod),
                new CodeInstruction(OpCodes.Stloc, scale)
            };
            if (reliefScale != null)
            {
                code.Add(new CodeInstruction(OpCodes.Ldarg_0));
                code.Add(LoadArg(radius));
                code.Add(new CodeInstruction(OpCodes.Call, ReliefScaleMethod));
                code.Add(new CodeInstruction(OpCodes.Stloc, reliefScale));
            }
            code.Add(LoadArg(radius));
            code.Add(new CodeInstruction(OpCodes.Ldloc, scale));
            code.Add(new CodeInstruction(OpCodes.Mul));
            code.Add(StoreArg(radius));
            code.Add(LoadArg(fade));
            code.Add(new CodeInstruction(OpCodes.Ldloc, scale));
            code.Add(new CodeInstruction(OpCodes.Mul));
            code.Add(StoreArg(fade));
            int relief = 0, fullPlate = 0, shrink = 0, restoreExtent = 0, restoreFade = 0;
            for (int i = 0; i < source.Count; i++)
            {
                CodeInstruction instruction = source[i];
                code.Add(instruction);
                if (i >= 3 && instruction.Calls(ClampRelief) && source[i - 1].Calls(Abs) && PatchHelpers.IsFloat(source[i - 3], 9f))
                {
                    // Relief comes from raw heightData. Convert after the native
                    // magnitude clamp, before it contributes to a world distance.
                    if (reliefScale != null) ScaleValue(code, reliefScale);
                    relief++;
                }
                if (quote && PatchHelpers.IsFloat(instruction, 8f))
                {
                    // The native full-height footprint near a painted cell is
                    // a squared distance; the 1/9 and 4/9 falloffs stay fractions.
                    ScaleValue(code, scale);
                    ScaleValue(code, scale);
                    fullPlate++;
                }
                if (!quote && i >= 1 && PatchHelpers.IsFloat(instruction, 0.15f) && source[i - 1].opcode == OpCodes.Conv_R4)
                {
                    ScaleValue(code, scale);
                    shrink++;
                }
                if (restore && PatchHelpers.IsFloat(instruction, 9f) && i + 1 < source.Count && source[i + 1].opcode == OpCodes.Add)
                {
                    // Extra reach for neighbouring support before removal.
                    ScaleValue(code, scale);
                    restoreExtent++;
                }
                if (restore && PatchHelpers.IsFloat(instruction, 1.5f) && i >= 3 && PatchHelpers.IsFloat(source[i - 3], 0.05f))
                {
                    // Removal blend width, distinct from the native index search's
                    // dimensionless 1.5 multiplier later in the same method.
                    ScaleValue(code, scale);
                    restoreFade++;
                }
            }
            if (relief != expectedRelief || fullPlate != (quote ? 1 : 0) || shrink != (quote ? 0 : 1) ||
                restoreExtent != (restore ? 1 : 0) || restoreFade != (restore ? 1 : 0))
                throw new InvalidOperationException($"{__originalMethod.Name} terrain distances differ from DSP 29151 " +
                    $"(relief={relief}, centre={fullPlate}, inset={shrink}, restoreReach={restoreExtent}, restoreFade={restoreFade}).");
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
