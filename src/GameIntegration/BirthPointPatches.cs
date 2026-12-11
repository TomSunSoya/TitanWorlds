using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class BirthPointPatches
    {
        internal static int Install(Harmony harmony)
        {
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetData), nameof(PlanetData.GenBirthPoints),
                typeof(PlanetRawData), typeof(int)), transpiler: PatchHelpers.Hook(typeof(BirthPointPatches), nameof(ScaleBirthSites)));
            return 1;
        }

        // The scan thread generates birth points for every planet. Only a layout-4
        // birth world can be enlarged. GetUnloadedCopy retains its galaxy and ID.
        private static bool EnlargedBirth(PlanetData planet) => planet.scale > 1f &&
            planet.type != EPlanetType.Gas && planet.galaxy?.birthPlanetId == planet.id;

        internal static float SurfaceDatumRadius(PlanetData planet) =>
            planet.realRadius + (planet.type != EPlanetType.Gas && planet.scale > 1f ? 0.2f * planet.scale : 0.2f);

        internal static float BirthDatumRadius(PlanetData planet) =>
            EnlargedBirth(planet) ? SurfaceDatumRadius(planet) : planet.realRadius + 0.2f;

        internal static float DryThreshold(PlanetData planet)
        {
            if (!EnlargedBirth(planet)) return planet.realRadius + 0.2f;
            float relief = ScaledTerrainReliefPatches.TryGet(planet, out var surface) ? surface.TerrainLandRelief : 1f;
            // AfterTerrain rounds to integer base centimetres. Allow one such step
            // beneath the desired level, while keeping all water below the strict test.
            return planet.realRadius + Math.Max(0.05f, 0.2f * planet.scale * relief - 0.01f * planet.scale);
        }

        internal static float AngularOffset(float offset, PlanetData planet)
        {
            if (!EnlargedBirth(planet)) return offset;
            // QueryHeight distance-weights vertices within 1.2 * pi / (2 * 200).
            // Keep the four probes around each ore site about a vertex apart at 5x.
            return offset == 0.03f ? Math.Max(0.008f, offset / planet.scale) : offset / planet.scale;
        }

        internal static void BoundCopperOffset(ref Vector2 offset, PlanetData planet)
        {
            if (!EnlargedBirth(planet)) return;
            // The two independent jitter draws can place copper 3–37 m away.
            // Preserve its direction while leaving room for the capsule and ore nodes.
            float distance = offset.magnitude * planet.realRadius;
            if (distance <= 1e-5f)
                offset = new Vector2(16f / planet.realRadius, 0f);
            else if (distance < 16f || distance > 34f)
                offset *= Mathf.Clamp(distance, 16f, 34f) / distance;
        }

        private static IEnumerable<CodeInstruction> ScaleBirthSites(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Type patch = typeof(BirthPointPatches);
            MethodInfo radius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
            MethodInfo angular = PatchHelpers.DeclaredMethod(patch, nameof(AngularOffset));
            MethodInfo scaleVector2 = PatchHelpers.DeclaredMethod(typeof(Vector2), "op_Multiply", typeof(Vector2), typeof(float));
            MethodInfo scaleVector3 = PatchHelpers.DeclaredMethod(typeof(Vector3), "op_Multiply", typeof(Vector3), typeof(float));
            FieldInfo y = PatchHelpers.DeclaredField(typeof(Vector2), nameof(Vector2.y));
            int landing = 0, dry = 0, center = 0, jitter = 0, probe = 0, copper = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (i + 3 < code.Count && code[i].Calls(radius) && PatchHelpers.IsFloat(code[i + 1], 0.2f) &&
                    code[i + 2].opcode == OpCodes.Add)
                {
                    string replacement;
                    if (PatchHelpers.IsFloat(code[i + 3], 1.45f))
                    {
                        replacement = nameof(BirthDatumRadius);
                        landing++;
                    }
                    else if (PatchHelpers.StoresLocal(code[i + 3]))
                    {
                        replacement = nameof(DryThreshold);
                        dry++;
                    }
                    else continue;
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = PatchHelpers.DeclaredMethod(patch, replacement);
                    for (int n = 1; n <= 2; n++)
                    {
                        code[i + n].opcode = OpCodes.Nop;
                        code[i + n].operand = null;
                    }
                }
                else if (code[i].opcode == OpCodes.Ldc_R4 && i + 1 < code.Count)
                {
                    if (PatchHelpers.IsFloat(code[i], 0.1f) && code[i + 1].Calls(scaleVector2)) center++;
                    else if (PatchHelpers.IsFloat(code[i], 0.06f) && code[i + 1].opcode == OpCodes.Mul) jitter++;
                    else if (PatchHelpers.IsFloat(code[i], 0.03f) && code[i + 1].Calls(scaleVector3)) probe++;
                    else continue;
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldarg_0));
                    code.Insert(++i, new CodeInstruction(OpCodes.Call, angular));
                }
                else if (i >= 6 && code[i].opcode == OpCodes.Stind_R4 && code[i - 1].opcode == OpCodes.Add &&
                    code[i - 5].opcode == OpCodes.Ldflda && Equals(code[i - 5].operand, y) &&
                    code[i - 6].opcode == OpCodes.Ldloca_S)
                {
                    // vector4.y += jitterY is the final write before the game
                    // projects and samples the jittered copper candidate.
                    object slot = code[i - 6].operand;
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldloca_S, slot));
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldarg_0));
                    code.Insert(++i, new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(patch, nameof(BoundCopperOffset))));
                    copper++;
                }
            }
            if (landing != 1 || dry != 1 || center != 1 || jitter != 2 || probe != 8 || copper != 1)
                throw new InvalidOperationException($"Unexpected GenBirthPoints sites: datum={landing}, dry={dry}, center={center}, jitter={jitter}, probes={probe}, copper={copper}.");
            return code;
        }
    }
}
