using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledBlueprintBeltPatches
    {
        internal static void Install(Harmony harmony) =>
            PatchHelpers.Transpiler(harmony, typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CheckBuildConditions),
                typeof(ScaledBlueprintBeltPatches), nameof(UseBaseGridDistance));

        private static IEnumerable<CodeInstruction> UseBaseGridDistance(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var squaredMagnitude = PatchHelpers.DeclaredGetter(typeof(Vector3), nameof(Vector3.sqrMagnitude));
            var output = PatchHelpers.DeclaredField(typeof(BuildPreview), nameof(BuildPreview.output));
            var position = PatchHelpers.DeclaredField(typeof(BuildPreview), nameof(BuildPreview.lpos));
            var metric = PatchHelpers.DeclaredMethod(typeof(ScaledBlueprintBeltPatches), nameof(LinkDistanceSquared));
            int matches = 0;
            for (int i = 9; i + 1 < code.Count; i++)
            {
                // DSP 29151, CheckBuildConditions's only 5.3f comparison:
                // source.output.lpos - source.lpos, then get_sqrMagnitude.
                if (!PatchHelpers.IsFloat(code[i], 5.3f) ||
                    !code[i - 1].Calls(squaredMagnitude) ||
                    !code[i - 5].LoadsField(position) ||
                    !code[i - 7].LoadsField(position) ||
                    !code[i - 8].LoadsField(output) ||
                    code[i - 9].opcode != OpCodes.Ldloc_S || code[i - 6].opcode != OpCodes.Ldloc_S ||
                    !Equals(code[i - 9].operand, code[i - 6].operand) ||
                    (code[i + 1].opcode != OpCodes.Ble_Un_S && code[i + 1].opcode != OpCodes.Ble_Un)) continue;

                // Replace the compared metric while retaining the original branch,
                // threshold, error message, slope and downstream collision tests.
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.InsertRange(i + 1, new[]
                {
                    new CodeInstruction(code[i - 6].opcode, code[i - 6].operand),
                    new CodeInstruction(OpCodes.Call, metric),
                    new CodeInstruction(OpCodes.Ldc_R4, 5.3f)
                });
                matches++;
                i += 3;
            }
            if (matches != 1)
                throw new InvalidOperationException($"Expected one blueprint belt length comparison, found {matches}.");
            return code;
        }

        private static float LinkDistanceSquared(float worldSquared, BuildTool_BlueprintPaste tool, BuildPreview source)
        {
            PlanetData planet = tool.planet;
            if (planet == null || planet.type == EPlanetType.Gas || planet.radius != 200f || planet.scale <= 1f)
                return worldSquared;
            float scale = RockyBuildGridPatches.CellSpacingScale(planet);
            if (scale <= 1f) return worldSquared;
            return SquaredInBaseGridUnits(worldSquared, source.output.lpos.magnitude - source.lpos.magnitude, scale);
        }

        internal static float SquaredInBaseGridUnits(float worldSquared, float radialDifference, float scale)
        {
            if (scale <= 1f) return worldSquared;
            if (float.IsNaN(worldSquared) || float.IsInfinity(worldSquared) ||
                float.IsNaN(radialDifference) || float.IsInfinity(radialDifference) ||
                float.IsNaN(scale) || float.IsInfinity(scale)) return float.PositiveInfinity;

            // |end - start|² = (|end| - |start|)² + 2|end||start|(1 - cos θ).
            // Only the angular tessellation was expanded. A physical lift between
            // belt layers still uses the vanilla radial separation in world meters.
            float radialSquared = radialDifference * radialDifference;
            float angularSquared = Math.Max(0f, worldSquared - radialSquared);
            return radialSquared + angularSquared / (scale * scale);
        }
    }
}
