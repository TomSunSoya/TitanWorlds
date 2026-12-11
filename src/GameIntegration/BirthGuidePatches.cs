using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class BirthGuidePatches
    {
        internal static int Install(Harmony harmony)
        {
            Type patch = typeof(BirthGuidePatches);
            var guide = PatchHelpers.Hook(patch, nameof(AlignGuide));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(GuideMissionStandardMode),
                nameof(GuideMissionStandardMode.CreateSpaceCapsuleVegetable)), transpiler: guide);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(GuideMissionStandardMode),
                nameof(GuideMissionStandardMode.GameTick)), transpiler: guide);
            PatchHelpers.Transpiler(harmony, typeof(PlanetAlgorithm1), nameof(PlanetAlgorithm1.GenerateVegetables),
                patch, nameof(ScaleShoreline));
            var relay = PatchHelpers.Hook(patch, nameof(ProjectRelay));
            const string check = nameof(EnemyDFHiveSystem.CheckRelayCoLandingCondition);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EnemyDFHiveSystem), check,
                typeof(int), typeof(double), typeof(double), typeof(double)), transpiler: relay);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(EnemyDFHiveSystem), check,
                typeof(int), typeof(DFRelayComponent), typeof(bool)), transpiler: relay);
            return 5;
        }

        internal static float CloseupFraction(PlanetData planet, float cameraRadius)
        {
            const float vanilla = 0.62f;
            if (planet.scale <= 1f || planet.type == EPlanetType.Gas) return vanilla;
            // Both Slerps start at the base normal and end at a perpendicular tangent.
            // Keep the camera above the tangent plane of the target, at the native R+8.
            double targetRadius = planet.realRadius + 8.0;
            if (cameraRadius <= targetRadius) return 0f;
            double horizon = Math.Acos(targetRadius / cameraRadius);
            return Math.Min(vanilla, (float)(horizon * (2.0 / Math.PI) * 0.9));
        }

        internal static Vector3 ClearCloseupSightline(Vector3 camera, GuideMissionStandardMode guide)
        {
            PlanetData planet = guide.localPlanet;
            if (planet.scale <= 1f || planet.type == EPlanetType.Gas) return camera;
            Vector3 target = guide.closeupLPos;
            Vector3 chord = target - camera;
            if (chord.sqrMagnitude == 0f) return camera;
            float t = Mathf.Clamp01(-Vector3.Dot(camera, chord) / chord.sqrMagnitude);
            float penetration = planet.realRadius - (camera + t * chord).magnitude;
            if (penetration < 0f) return camera;

            // The two apparent horizon angles add when the sightline touches the sphere.
            // Slide along the camera's original meridian at the original altitude.
            float cameraRadius = camera.magnitude, targetRadius = target.magnitude;
            Vector3 normal = target.normalized;
            float available = Math.Min(cameraRadius, targetRadius) - planet.realRadius;
            if (available <= 0f) return normal * cameraRadius;
            double margin = Math.Min(available * 0.5, Math.Min(2.0, penetration + 0.02));
            double sphere = planet.realRadius + margin;
            double angle = Math.Acos(sphere / cameraRadius) + Math.Acos(sphere / targetRadius);
            Vector3 tangent = Vector3.Cross(normal, Vector3.Cross(camera, normal));
            if (tangent.sqrMagnitude < 1e-8f)
                tangent = Vector3.Cross(normal, Math.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right);
            return ((float)Math.Cos(angle) * normal + (float)Math.Sin(angle) * tangent.normalized).normalized * cameraRadius;
        }

        internal static float ShoreOffset(PlanetData planet) =>
            planet.scale > 1f && planet.galaxy?.birthPlanetId == planet.id &&
            P2Profile.IsBirthSizeGenerator(P2Runtime.ContractFor(planet.galaxy)?.GeneratorVersion) &&
            ScaledTerrainReliefPatches.TryGet(planet, out var surface) && surface.TerrainLandRelief < 1f
                ? 0.15f * surface.TerrainLandRelief : 0.15f;

        internal static double RelayRadius(EnemyDFHiveSystem hive, int astroId)
        {
            GalaxyData galaxy = hive.sector.galaxy;
            if (!P2Profile.IsBirthSizeGenerator(P2Runtime.ContractFor(galaxy)?.GeneratorVersion)) return 200.2;
            PlanetData planet = galaxy.PlanetById(astroId);
            return planet != null && planet.scale > 1f && planet.type != EPlanetType.Gas
                ? planet.realRadius + 0.2 : 200.2;
        }

        private static IEnumerable<CodeInstruction> AlignGuide(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            var radius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
            var datum = PatchHelpers.DeclaredMethod(typeof(BirthPointPatches), nameof(BirthPointPatches.SurfaceDatumRadius));
            var planet = PatchHelpers.DeclaredField(typeof(CustomMission), nameof(CustomMission.localPlanet));
            var slerp = PatchHelpers.DeclaredMethod(typeof(Vector3), nameof(Vector3.Slerp));
            var fraction = PatchHelpers.DeclaredMethod(typeof(BirthGuidePatches), nameof(CloseupFraction));
            var setPosition = PatchHelpers.DeclaredMethod(typeof(CameraPose), "set_position");
            var target = PatchHelpers.DeclaredField(typeof(GuideMissionStandardMode), nameof(GuideMissionStandardMode.closeupLPos));
            var clearSightline = PatchHelpers.DeclaredMethod(typeof(BirthGuidePatches), nameof(ClearCloseupSightline));
            int datums = 0, angles = 0, blendedViews = 0;
            for (int i = code.Count - 3; i >= 1; i--)
            {
                if (code[i - 1].LoadsField(planet) && code[i].Calls(radius) &&
                    PatchHelpers.IsFloat(code[i + 1], 0.2f) && code[i + 2].opcode == OpCodes.Add)
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = datum;
                    code.RemoveRange(i + 1, 2);
                    datums++;
                }
                else if (PatchHelpers.IsFloat(code[i], 0.62f) && code[i + 1].Calls(slerp) &&
                    PatchHelpers.LoadsLocal(code[i + 2], 37))
                {
                    // The next native load supplies closeupCamStayPos.magnitude to the multiply.
                    var magnitude = new CodeInstruction(code[i + 2].opcode, code[i + 2].operand);
                    code[i].opcode = OpCodes.Ldarg_0;
                    code[i].operand = null;
                    code.InsertRange(i + 1, new[] { new CodeInstruction(OpCodes.Ldfld, planet), magnitude,
                        new CodeInstruction(OpCodes.Call, fraction) });
                    angles++;
                }
                else if (i >= 2 && i + 3 < code.Count && PatchHelpers.LoadsLocal(code[i - 2], 42) &&
                    PatchHelpers.LoadsLocal(code[i - 1], 28) && code[i].Calls(slerp) && code[i + 1].Calls(setPosition) &&
                    code[i + 2].IsLdarg(0) && code[i + 3].LoadsField(target))
                {
                    code.InsertRange(i + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                        new CodeInstruction(OpCodes.Call, clearSightline) });
                    blendedViews++;
                }
            }
            bool tick = __originalMethod.Name == nameof(GuideMissionStandardMode.GameTick);
            RequireCount(__originalMethod, "landing datums", tick ? 3 : 1, datums);
            RequireCount(__originalMethod, "closeup angles", tick ? 2 : 0, angles);
            RequireCount(__originalMethod, "blended closeup camera positions", tick ? 1 : 0, blendedViews);
            return code;
        }

        private static IEnumerable<CodeInstruction> ScaleShoreline(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            var planet = PatchHelpers.DeclaredField(typeof(PlanetAlgorithm), "planet");
            var radius = PatchHelpers.DeclaredField(typeof(PlanetData), nameof(PlanetData.radius));
            var offset = generator.DeclareLocal(typeof(float));
            int replacements = 0;
            for (int i = 2; i + 1 < code.Count; i++)
            {
                if (!code[i - 2].LoadsField(planet) || !code[i - 1].LoadsField(radius) ||
                    !PatchHelpers.IsFloat(code[i], 0.15f) || code[i + 1].opcode != OpCodes.Add) continue;
                code[i].opcode = OpCodes.Ldloc;
                code[i].operand = offset;
                replacements++;
            }
            RequireCount(__originalMethod, "coastal vegetation cutoffs", 1, replacements);
            // The native threshold is inside the vertex loop. Look up the frozen relief only once.
            code.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, planet),
                new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(BirthGuidePatches), nameof(ShoreOffset))),
                new CodeInstruction(OpCodes.Stloc, offset) });
            return code;
        }

        private static IEnumerable<CodeInstruction> ProjectRelay(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            var radius = PatchHelpers.DeclaredMethod(typeof(BirthGuidePatches), nameof(RelayRadius));
            int replacements = 0;
            for (int i = 1; i + 2 < code.Count; i++)
            {
                if (!PatchHelpers.IsDouble(code[i], 200.2) || !PatchHelpers.StoresLocal(code[i - 1]) ||
                    !PatchHelpers.LoadsLocal(code[i + 1], PatchHelpers.LocalIndex(code[i - 1])) ||
                    code[i + 2].opcode != OpCodes.Div) continue;
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.InsertRange(i + 1, new[] { new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Call, radius) });
                replacements++;
            }
            RequireCount(__originalMethod, "relay projection radii", 1, replacements);
            return code;
        }

        private static void RequireCount(MethodBase method, string sites, int expected, int found)
        {
            if (found != expected)
                throw new InvalidOperationException($"{method.DeclaringType.Name}.{method}: expected {expected} {sites}, found {found}.");
        }
    }
}
