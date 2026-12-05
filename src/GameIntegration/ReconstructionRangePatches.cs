using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class ReconstructionRangePatches
    {
        internal static int Install(Harmony harmony)
        {
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(ConstructionModuleComponent),
                    nameof(ConstructionModuleComponent.AutoReconstructAllInstantly), typeof(PlanetFactory), typeof(Player)),
                transpiler: PatchHelpers.Hook(typeof(ReconstructionRangePatches), nameof(RequireServiceRange)));
            return 1;
        }

        private static IEnumerable<CodeInstruction> RequireServiceRange(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            var locals = __originalMethod.GetMethodBody().LocalVariables;
            MethodInfo search = PatchHelpers.DeclaredMethod(typeof(HashSystem), nameof(HashSystem.GetBucketIdxesInArea),
                typeof(Vector3), typeof(float));
            MethodInfo reconstruct = PatchHelpers.DeclaredMethod(typeof(PlanetFactory),
                nameof(PlanetFactory.ReconstructTargetFinally), typeof(int));
            int query = code.FindIndex(instruction => instruction.Calls(search));
            int change = code.FindIndex(instruction => instruction.Calls(reconstruct));
            if (locals.Count < 3 || locals[1].LocalType != typeof(Vector3) || locals[2].LocalType != typeof(float) ||
                query < 2 || query >= change || code.FindLastIndex(instruction => instruction.Calls(search)) != query ||
                code.FindLastIndex(instruction => instruction.Calls(reconstruct)) != change ||
                !PatchHelpers.LoadsLocal(code[query - 2], 1) || !PatchHelpers.LoadsLocal(code[query - 1], 2))
                throw new InvalidOperationException("Expected one native instant-reconstruction call and its service radius.");

            // Read the same center and range that the native bucket query used.
            // The original validity and stacking checks still run before this call.
            code[change].opcode = OpCodes.Ldloc_1;
            code[change].operand = null;
            code.Insert(change + 1, new CodeInstruction(OpCodes.Ldloc_2));
            code.Insert(change + 2, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(ReconstructionRangePatches), nameof(ReconstructWithinRange))));
            return code;
        }

        internal static bool WithinRange(Vector3 target, Vector3 center, float range) =>
            range >= 0f && (target - center).sqrMagnitude <= range * range;

        private static void ReconstructWithinRange(PlanetFactory factory, int prebuildId, Vector3 center, float range)
        {
            if (WithinRange(factory.prebuildPool[prebuildId].pos, center, range))
                factory.ReconstructTargetFinally(prebuildId);
        }
    }
}
