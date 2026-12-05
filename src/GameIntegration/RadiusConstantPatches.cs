using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class RadiusConstantPatches
    {
        private const float VanillaRadius = 200f;
        private const int VanillaSegment = 200;
        private const float VanillaMeridianWidth = 1.254f;

        private static readonly MethodInfo LatitudePerGrid = PatchHelpers.DeclaredMethod(typeof(BlueprintUtils),
            nameof(BlueprintUtils.GetLatitudeRadPerGrid), typeof(int));
        private static readonly MethodInfo LongitudeSegments = PatchHelpers.DeclaredMethod(typeof(BlueprintUtils),
            nameof(BlueprintUtils.GetLongitudeSegmentCount), typeof(Vector3), typeof(int));
        private static readonly MethodInfo Pow = PatchHelpers.DeclaredMethod(typeof(Mathf), nameof(Mathf.Pow),
            typeof(float), typeof(float));
        private static readonly MethodInfo Magnitude = PatchHelpers.DeclaredGetter(typeof(Vector3), nameof(Vector3.magnitude));
        private static readonly FieldInfo CapsuleTarget = PatchHelpers.DeclaredField(typeof(SpaceCapsule), nameof(SpaceCapsule.targetPlanet));

        internal static int Install(Harmony harmony)
        {
            var blueprintParameters = new[] { typeof(Vector3), typeof(int) };
            Install(harmony, typeof(BlueprintUtils), nameof(BlueprintUtils.GetNormalizedDir), blueprintParameters, nameof(UseBlueprintSegment));
            Install(harmony, typeof(BlueprintUtils), nameof(BlueprintUtils.GetNormalizedPos), blueprintParameters, nameof(UseBlueprintSegment));
            Install(harmony, typeof(BuildTool_Path), nameof(BuildTool_Path.GetGridWidth),
                new[] { typeof(Vector3), typeof(Vector3) }, nameof(UsePathGridDimensions));
            Install(harmony, typeof(SpaceCapsule), "LateUpdate", Type.EmptyTypes, nameof(UseCapsuleTargetRadius));
            return 4;
        }

        private static void Install(Harmony harmony, Type type, string name, Type[] parameters, string patch)
        {
            string signature = type.FullName + "." + name + "(" + string.Join(", ", Array.ConvertAll(parameters, p => p.Name)) + ")";
            MethodInfo method;
            try
            {
                method = type.GetMethod(name, PatchHelpers.DeclaredFlags | BindingFlags.ExactBinding, null, parameters, null);
            }
            catch (AmbiguousMatchException error)
            {
                throw new InvalidOperationException("Ambiguous radius patch target " + signature + ".", error);
            }
            if (method == null)
                throw new MissingMethodException("Missing radius patch target " + signature + ".");
            try
            {
                harmony.Patch(method, transpiler: PatchHelpers.Hook(typeof(RadiusConstantPatches), patch));
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("Radius patch failed for " + signature + ": " + error.GetBaseException().Message, error);
            }
        }

        private static IEnumerable<CodeInstruction> UseBlueprintSegment(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            int segment = FindSingle(code, __originalMethod, "vanilla segment in the half-cell latitude tolerance", 0, 3, i =>
                PatchHelpers.IsInt(code[i], VanillaSegment) && code[i + 1].Calls(LatitudePerGrid) &&
                PatchHelpers.IsFloat(code[i + 2], 0.5f) && code[i + 3].opcode == OpCodes.Mul);
            // The preceding longitude and latitude snaps already use this argument.
            code[segment].opcode = OpCodes.Ldarg_1;
            code[segment].operand = null;
            return code;
        }

        private static IEnumerable<CodeInstruction> UsePathGridDimensions(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            int pole = FindSingle(code, __originalMethod, "polar meridian width", 0, 1, i =>
                PatchHelpers.IsFloat(code[i], VanillaMeridianWidth) && code[i + 1].opcode == OpCodes.Ret);
            int segment = FindSingle(code, __originalMethod, "longitude segment count", 0, 3, i =>
                PatchHelpers.IsInt(code[i], VanillaSegment) && code[i + 1].Calls(LongitudeSegments) &&
                code[i + 2].opcode == OpCodes.Ldc_I4_5 && code[i + 3].opcode == OpCodes.Mul);
            int radius = FindSingle(code, __originalMethod, "physical radius in the latitude circle width", 2, 2, i =>
                PatchHelpers.IsFloat(code[i - 2], 0.5f) && code[i - 1].Calls(Pow) &&
                PatchHelpers.IsFloat(code[i], VanillaRadius) && code[i + 1].opcode == OpCodes.Mul &&
                PatchHelpers.IsFloat(code[i + 2], 1256.6371f));
            int blended = FindSingle(code, __originalMethod, "blended meridian width", 1, 3, i =>
                code[i - 1].opcode == OpCodes.Sub && PatchHelpers.IsFloat(code[i], VanillaMeridianWidth) &&
                code[i + 1].opcode == OpCodes.Mul && code[i + 2].opcode == OpCodes.Add && code[i + 3].opcode == OpCodes.Ret);

            // The earlier +/-200 vectors produce a normalized direction, so keep that construction intact.
            // The refined grid's existing Harmony prefix returns its own width before running this fallback.
            ReplaceWithInstanceCall(code, blended, nameof(PathMeridianWidth));
            ReplaceWithInstanceCall(code, radius, nameof(PathSurfaceRadius));
            ReplaceWithInstanceCall(code, segment, nameof(PathGridSegment));
            ReplaceWithInstanceCall(code, pole, nameof(PathMeridianWidth));
            return code;
        }

        private static IEnumerable<CodeInstruction> UseCapsuleTargetRadius(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            int index = FindSingle(code, __originalMethod, "magnitude minus the capsule's surface reference", 1, 2, i =>
                code[i - 1].Calls(Magnitude) && PatchHelpers.IsFloat(code[i], 201f) &&
                code[i + 1].opcode == OpCodes.Sub && PatchHelpers.StoresLocal(code[i + 2]));
            ReplaceWithInstanceCall(code, index, nameof(CapsuleSurfaceReference));
            code.Insert(index + 1, new CodeInstruction(OpCodes.Ldfld, CapsuleTarget));
            return code;
        }

        private static int FindSingle(List<CodeInstruction> code, MethodBase method, string site,
            int preceding, int following, Func<int, bool> matches)
        {
            int index = -1;
            for (int i = preceding; i < code.Count - following; i++)
            {
                if (!matches(i)) continue;
                if (index >= 0)
                    throw new InvalidOperationException(method.DeclaringType.FullName + "." + method.Name +
                        ": ambiguous IL shape for " + site + ".");
                index = i;
            }
            if (index < 0)
                throw new InvalidOperationException(method.DeclaringType.FullName + "." + method.Name +
                    ": missing IL shape for " + site + ".");
            return index;
        }

        private static void ReplaceWithInstanceCall(List<CodeInstruction> code, int index, string helper)
        {
            // Keep the original instruction's branch labels and exception markers.
            code[index].opcode = OpCodes.Ldarg_0;
            code[index].operand = null;
            code.Insert(index + 1, new CodeInstruction(OpCodes.Call, PatchHelpers.DeclaredMethod(typeof(RadiusConstantPatches), helper)));
        }

        internal static float CapsuleSurfaceReference(PlanetData target) => SurfaceRadius(target) + 1f;

        private static float PathSurfaceRadius(BuildTool_Path tool) => SurfaceRadius(tool.planet);

        private static int PathGridSegment(BuildTool_Path tool)
        {
            PlanetAuxData auxiliary = tool.planet?.aux;
            int segment = auxiliary?.customGrids == null ? VanillaSegment : auxiliary.activeGrid?.segment ?? VanillaSegment;
            return segment > 0 ? segment : VanillaSegment;
        }

        private static float PathMeridianWidth(BuildTool_Path tool) =>
            VanillaMeridianWidth * (PathSurfaceRadius(tool) / PathGridSegment(tool));

        private static float SurfaceRadius(PlanetData planet)
        {
            float radius = planet?.realRadius ?? VanillaRadius;
            return radius > 0f && !float.IsInfinity(radius) ? radius : VanillaRadius;
        }
    }
}
