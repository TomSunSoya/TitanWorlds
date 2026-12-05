using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class BlueprintCameraPatches
    {
        private const float VanillaRadius = 200f;
        private static readonly MethodInfo GroundCast = typeof(Physics).GetMethod(nameof(Physics.Raycast),
            new[] { typeof(Ray), typeof(RaycastHit).MakeByRefType(), typeof(float), typeof(int), typeof(QueryTriggerInteraction) });

        internal static int Install(Harmony harmony)
        {
            Type patch = typeof(BlueprintCameraPatches);
            Type camera = typeof(GameCamera);
            PatchHelpers.Postfix(harmony, camera, nameof(GameCamera.Logic), patch, nameof(RefreshRadius));
            PatchHelpers.Postfix(harmony, camera, nameof(GameCamera.ResetBlueprintPoser), patch, nameof(AfterReset));
            PatchHelpers.Postfix(harmony, camera, nameof(GameCamera.SyncBlueprintModeByPlanetMode), patch, nameof(AfterGlobeSync));

            HarmonyMethod extendPick = PatchHelpers.Hook(patch, nameof(ExtendPickDistance));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_BlueprintCopy), nameof(BuildTool_BlueprintCopy.UpdateRaycast)),
                transpiler: extendPick);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.UpdateRaycast)),
                transpiler: extendPick);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(RaycastLogic), nameof(RaycastLogic.GameTick)),
                transpiler: extendPick);
            return 6;
        }

        internal static float CameraRadius(PlanetData planet) =>
            planet != null && planet.type != EPlanetType.Gas && planet.realRadius > VanillaRadius
                ? planet.realRadius : VanillaRadius;

        private static void RefreshRadius(GameCamera __instance)
        {
            PlanetData local = GameMain.localPlanet;
            if (local?.type != EPlanetType.Gas && __instance.blueprintPoser != null)
                SyncRadius(__instance.blueprintPoser, CameraRadius(local));
        }

        internal static void SyncRadius(GraticulePoser poser, float radius)
        {
            if (poser.planetRadius == radius) return;
            float scale = radius / poser.planetRadius;
            poser.altitude *= scale;
            poser.altitudeWanted *= scale;
            poser.planetRadius = radius;
        }

        private static void AfterReset(GameCamera __instance)
        {
            PlanetData local = GameMain.localPlanet;
            if (local?.type != EPlanetType.Gas && VFInput.readyToBuild && __instance.blueprintPoser != null)
                SetEntryAltitude(__instance.blueprintPoser, CameraRadius(local), fromGlobe: false);
        }

        private static void AfterGlobeSync(GameCamera __instance)
        {
            PlanetData local = GameMain.localPlanet;
            if (local?.type != EPlanetType.Gas && __instance.blueprintPoser != null)
                SetEntryAltitude(__instance.blueprintPoser, CameraRadius(local), fromGlobe: true);
        }

        internal static void SetEntryAltitude(GraticulePoser poser, float radius, bool fromGlobe)
        {
            poser.planetRadius = radius;
            if (radius == VanillaRadius) return;

            float scale = radius / VanillaRadius;
            poser.altitude *= scale;
            // PlanetPoser.dist already uses the local radius and is passed in world units.
            poser.altitudeWanted = fromGlobe
                ? Mathf.Clamp(poser.altitudeWanted, poser.altitudeMin, poser.altitudeMax)
                : poser.altitudeWanted * scale;
        }

        internal static float ScalePickDistance(float nativeDistance, float radius) =>
            nativeDistance * (radius / VanillaRadius);

        internal static float EffectiveGroundPickDistance(float currentDistance, float radius) =>
            Math.Max(currentDistance, ScalePickDistance(800f, radius));

        internal static float EffectiveObjectPickDistance(float currentDistance, float radius) =>
            Math.Max(currentDistance, ScalePickDistance(480f, radius));

        private static bool GroundRaycast(Ray ray, out RaycastHit hitInfo, float maxDistance, int layerMask,
            QueryTriggerInteraction queryTriggerInteraction, BuildTool tool) =>
            Physics.Raycast(ray, out hitInfo, EffectiveGroundPickDistance(maxDistance, CameraRadius(tool.planet)),
                layerMask, queryTriggerInteraction);

        private static float CopyObjectPickDistance(float currentDistance, RaycastLogic raycast)
        {
            PlayerAction_Build build = GameMain.mainPlayer?.controller?.actionBuild;
            if (build == null || build.blueprintMode != EBlueprintMode.Copy) return currentDistance;
            PlanetData planet = raycast.planet;
            if (planet?.type != EPlanetType.Gas) return EffectiveObjectPickDistance(currentDistance, CameraRadius(planet));
            return GasCopyObjectPickDistance(currentDistance, planet, GameMain.localPlanet,
                GameCamera.instance?.blueprintPoser?.planetRadius ?? VanillaRadius);
        }

        // Vanilla blocks gas-giant blueprints. A mod that enables copy and sets the
        // active poser to this giant's real radius also needs object picks at that zoom.
        internal static float GasCopyObjectPickDistance(float currentDistance, PlanetData target,
            PlanetData local, float poserRadius) =>
            target == local && target != null && poserRadius == target.realRadius && poserRadius > VanillaRadius
                ? EffectiveObjectPickDistance(currentDistance, poserRadius) : currentDistance;

        private static IEnumerable<CodeInstruction> ExtendPickDistance(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            bool objectPick = __originalMethod.DeclaringType == typeof(RaycastLogic);
            var code = new List<CodeInstruction>(instructions);
            int index = -1;
            if (objectPick)
            {
                for (int i = 0; i + 3 < code.Count; i++)
                {
                    if (!PatchHelpers.IsFloat(code[i], 480f)) continue;
                    if (index >= 0) throw new InvalidOperationException("Multiple blueprint pick distance literals in " + __originalMethod);
                    index = i;
                }
                if (index < 0) throw new InvalidOperationException("Missing blueprint pick distance literal in " + __originalMethod);

                code.Insert(index + 1, new CodeInstruction(OpCodes.Ldarg_0));
                code.Insert(index + 2, new CodeInstruction(OpCodes.Call,
                    PatchHelpers.DeclaredMethod(typeof(BlueprintCameraPatches), nameof(CopyObjectPickDistance))));
                return code;
            }

            // Patch at the raycast call instead of the 800f literal so BlueprintTweaks's
            // gas-giant cast distance patch composes safely in either load order.
            FieldInfo castGround = PatchHelpers.DeclaredField(__originalMethod.DeclaringType, nameof(BuildTool_BlueprintCopy.castGround));
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (!code[i].Calls(GroundCast) || !code[i + 1].StoresField(castGround)) continue;
                if (index >= 0) throw new InvalidOperationException("Multiple blueprint ground raycasts in " + __originalMethod);
                index = i;
            }
            if (index < 0) throw new InvalidOperationException("Missing blueprint ground raycast in " + __originalMethod);

            code[index].opcode = OpCodes.Ldarg_0;
            code[index].operand = null;
            code.Insert(index + 1, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(BlueprintCameraPatches), nameof(GroundRaycast))));
            return code;
        }
    }
}
