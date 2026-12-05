using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class GeothermalPatches
    {
        private const float VanillaMagmaLevel = 197.5f;

        internal static int Install(Harmony harmony)
        {
            MethodInfo method = PatchHelpers.DeclaredMethod(typeof(PowerSystem),
                nameof(PowerSystem.CalculateGeothermalStrength), typeof(Vector3), typeof(Quaternion), typeof(int));
            harmony.Patch(method, transpiler: PatchHelpers.Hook(typeof(GeothermalPatches), nameof(UseMagmaDepth)),
                postfix: PatchHelpers.Hook(typeof(GeothermalPatches), nameof(ApplyInteriorHeat)));
            return 1;
        }

        private static IEnumerable<CodeInstruction> UseMagmaDepth(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo query = PatchHelpers.DeclaredMethod(typeof(PlanetRawData),
                nameof(PlanetRawData.QueryModifiedHeight), typeof(Vector3));
            MethodInfo replacement = PatchHelpers.DeclaredMethod(typeof(GeothermalPatches), nameof(QueryMagmaHeight));
            FieldInfo planet = PatchHelpers.DeclaredField(typeof(PowerSystem), nameof(PowerSystem.planet));
            var code = new List<CodeInstruction>();
            int matches = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(query))
                {
                    code.Add(new CodeInstruction(instruction) { opcode = OpCodes.Ldarg_0, operand = null });
                    code.Add(new CodeInstruction(OpCodes.Ldfld, planet));
                    code.Add(new CodeInstruction(OpCodes.Call, replacement));
                    matches++;
                    continue;
                }
                code.Add(instruction);
            }
            if (matches != 3)
                throw new InvalidOperationException("Expected three geothermal probes of native modified terrain.");
            return code;
        }

        internal static float QueryMagmaHeight(PlanetRawData data, Vector3 position, PlanetData planet)
        {
            if (planet.scale <= 1f || planet.type == EPlanetType.Gas)
                return data.QueryModifiedHeight(position);

            // Use the exact raw result for both loaded terrain and unloaded copies.
            // This also avoids losing precision by undoing a float multiplication.
            float rawHeight = GeometryCompatibilityPatches.QueryBaseModifiedHeight(data, position);
            if (!ScaledTerrainReliefPatches.TryGet(planet, out _)) return rawHeight;

            float depth = planet.realRadius + planet.waterHeight - rawHeight * planet.scale;
            return VanillaMagmaLevel - depth;
        }

        private static void ApplyInteriorHeat(PowerSystem __instance, ref float __result)
        {
            if (ScaledTerrainReliefPatches.TryGet(__instance.planet, out var surface))
                __result *= surface.GeothermalFactor;
        }
    }
}
