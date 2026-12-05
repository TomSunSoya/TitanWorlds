using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ScaledInserterClearancePatches
    {
        internal static void Install(Harmony harmony)
        {
            HarmonyMethod transpiler = PatchHelpers.Hook(typeof(ScaledInserterClearancePatches), nameof(NormalizeMinimumClearance));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_Inserter), nameof(BuildTool_Inserter.CheckBuildConditions)), transpiler: transpiler);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CheckBuildConditions)), transpiler: transpiler);
        }

        private static float WorldClearanceSquared(float nativeSquared, float angularCells, float nativeMinimum, BuildTool tool)
        {
            if (nativeMinimum != 0.88f) return nativeSquared;
            PlanetData planet = tool.planet;
            if (planet == null || planet.radius != 200f) return nativeSquared;
            return MixedClearanceSquared(nativeSquared, angularCells, nativeMinimum, RockyBuildGridPatches.CellSpacingScale(planet));
        }

        internal static float MixedClearanceSquared(float nativeSquared, float angularCells, float nativeMinimum, float scale)
        {
            // Keep the native horizontal-plus-rise clearance test in reference
            // units. Only the angular horizontal term shrinks as radius grows.
            // Belt and facility endpoints themselves do not scale with the grid.
            // 0.88 is the native mixed minimum (the two homogeneous cases use
            // 0.8 and 1.451). The native fixed-metre and angular maximum gates,
            // slope, orientation and collider validation still run untouched.
            if (nativeMinimum != 0.88f || !(scale > 1f) || !(scale <= 5f)) return nativeSquared;
            return nativeSquared + angularCells * angularCells * (scale * scale - 1f);
        }

        private static IEnumerable<CodeInstruction> NormalizeMinimumClearance(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo sqrt = PatchHelpers.DeclaredMethod(typeof(Mathf), nameof(Mathf.Sqrt), typeof(float));
            MethodInfo adjust = PatchHelpers.DeclaredMethod(typeof(ScaledInserterClearancePatches), nameof(WorldClearanceSquared));
            var meaningful = new List<int>(code.Count);
            for (int i = 0; i < code.Count; i++)
                if (code[i].opcode != OpCodes.Nop) meaningful.Add(i);
            int matches = 0;
            for (int i = meaningful.Count - 3; i >= 7; i--)
            {
                int callIndex = meaningful[i];
                if (!code[callIndex].Calls(sqrt) || code[meaningful[i - 1]].opcode != OpCodes.Add ||
                    code[meaningful[i - 2]].opcode != OpCodes.Mul || code[meaningful[i - 5]].opcode != OpCodes.Mul ||
                    !SameLocalLoad(code[meaningful[i - 7]], code[meaningful[i - 6]]) ||
                    !SameLocalLoad(code[meaningful[i - 4]], code[meaningful[i - 3]])) continue;
                CodeInstruction minimum = code[meaningful[i + 1]];
                OpCode comparison = code[meaningful[i + 2]].opcode;
                if (!PatchHelpers.LoadsLocal(minimum) || (comparison != OpCodes.Bge_Un && comparison != OpCodes.Bge_Un_S)) continue;

                CodeInstruction horizontal = code[meaningful[i - 7]];
                // Keep native labels/exception metadata on the first new load.
                code[callIndex].opcode = horizontal.opcode;
                code[callIndex].operand = horizontal.operand;
                code.InsertRange(callIndex + 1, new[]
                {
                    new CodeInstruction(minimum.opcode, minimum.operand),
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, adjust),
                    new CodeInstruction(OpCodes.Call, sqrt)
                });
                matches++;
            }
            if (matches != 1) throw new InvalidOperationException("Expected one native inserter minimum-clearance expression.");
            return code;
        }

        private static bool SameLocalLoad(CodeInstruction a, CodeInstruction b) =>
            PatchHelpers.LoadsLocal(a) && a.opcode == b.opcode && Equals(a.operand, b.operand);
    }
}
