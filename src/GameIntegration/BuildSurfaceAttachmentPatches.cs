using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class BuildSurfaceAttachmentPatches
    {
        private static readonly MethodInfo RealRadius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
        private static readonly FieldInfo ToolPlanet = PatchHelpers.DeclaredField(typeof(BuildTool), nameof(BuildTool.planet));
        private static readonly MethodInfo FactoryPlanet = PatchHelpers.DeclaredGetter(typeof(PlanetFactory), nameof(PlanetFactory.planet));

        internal static void Install(Harmony harmony)
        {
            PatchHelpers.Postfix(harmony, typeof(BlueprintUtils), nameof(BlueprintUtils.GenerateBlueprintData),
                typeof(LegacyFactoryBlueprintHeights), nameof(LegacyFactoryBlueprintHeights.AfterCopy));
            PatchHelpers.Transpiler(harmony, typeof(BuildTool_Addon), nameof(BuildTool_Addon.UpdateRaycast),
                typeof(BuildSurfaceAttachmentPatches), nameof(AlignAttachmentRaycast));
            PatchHelpers.Transpiler(harmony, typeof(BuildTool_Addon), nameof(BuildTool_Addon.CheckBuildConditions),
                typeof(BuildSurfaceAttachmentPatches), nameof(AlignAttachmentLimits));
            PatchHelpers.Transpiler(harmony, typeof(PlanetFactory), nameof(PlanetFactory.KillEntityFinally),
                typeof(BuildSurfaceAttachmentPatches), nameof(AlignWreckGroundLimit));
            foreach (Type tool in new[] { typeof(BuildTool_Inserter), typeof(BuildTool_BlueprintPaste) })
                PatchHelpers.Transpiler(harmony, tool, "CheckBuildConditions",
                    typeof(BuildSurfaceAttachmentPatches), nameof(AlignInserterBurialLimit));
            PatchHelpers.Transpiler(harmony, typeof(CargoTraffic), nameof(CargoTraffic.AlterBeltRenderer),
                typeof(BuildSurfaceAttachmentPatches), nameof(AlignBeltCollider));
            PatchHelpers.Transpiler(harmony, typeof(PlanetFactory), nameof(PlanetFactory.PostRefreshPrebuildDisplay),
                typeof(BuildSurfaceAttachmentPatches), nameof(AlignPrebuildCollider));
        }

        // Apply only to height relative to the building surface. SnapToBelt already
        // reads the selected cargo path, including its native 0.15 m clearance.
        private static IEnumerable<CodeInstruction> AlignAttachmentRaycast(IEnumerable<CodeInstruction> instructions) =>
            ReplaceDatum(instructions, (code, i) => PatchHelpers.IsFloat(code[i + 1], 0.2f)
                && code[i + 2].opcode == OpCodes.Add, 1);

        private static IEnumerable<CodeInstruction> AlignAttachmentLimits(IEnumerable<CodeInstruction> instructions) =>
            ReplaceDatum(instructions, (code, i) =>
                PatchHelpers.IsFloat(code[i + 1], 0.2f) && code[i + 2].opcode == OpCodes.Add // turret ground level
                || code[i + 1].opcode == OpCodes.Sub // attachment height near an ejector
                || code[i + 1].opcode == OpCodes.Add && PatchHelpers.IsFloat(code[i - 4], 0.5f), 3); // research ceiling

        private static IEnumerable<CodeInstruction> AlignInserterBurialLimit(IEnumerable<CodeInstruction> instructions) =>
            ReplaceDatum(instructions, (code, i) => PatchHelpers.IsFloat(code[i + 1], 0.1f)
                && code[i + 2].opcode == OpCodes.Sub, 1);

        private static IEnumerable<CodeInstruction> AlignWreckGroundLimit(IEnumerable<CodeInstruction> instructions) =>
            ReplaceDatum(instructions, (code, i) => i + 4 < code.Count && PatchHelpers.IsFloat(code[i + 1], 0.2f) &&
                code[i + 2].opcode == OpCodes.Add && PatchHelpers.IsFloat(code[i + 3], 0.1f) &&
                code[i + 4].opcode == OpCodes.Add, 1, fromFactory: true);

        private static IEnumerable<CodeInstruction> ReplaceDatum(IEnumerable<CodeInstruction> instructions,
            Func<List<CodeInstruction>, int, bool> matches, int expected, bool fromFactory = false)
        {
            var code = new List<CodeInstruction>(instructions);
            var datum = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.LayerOrigin));
            int sites = 0;
            for (int i = 4; i + 2 < code.Count; i++)
            {
                // The raycast against actual terrain uses factory.planet.realRadius,
                // independently of the build plane. Leave that reference in place.
                bool ownsPlanet = fromFactory ? code[i - 1].Calls(FactoryPlanet) : code[i - 1].LoadsField(ToolPlanet);
                if (!ownsPlanet || !code[i].Calls(RealRadius) || !matches(code, i)) continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = datum;
                sites++;
            }
            if (sites != expected)
                throw new InvalidOperationException($"Expected {expected} attachment build-plane site(s), found {sites}.");
            return code;
        }

        // DSP offsets the belt collider from its centerline by multiplying a
        // planet-relative position. Keep the radial clearance of a 1x belt.
        private const float NativeColliderFactor = 1.00032f;
        internal static float ColliderFactor(PlanetData planet) => BuildSurfacePlane.Offset(planet) > 0f
            ? 1f + (NativeColliderFactor - 1f) / planet.scale : NativeColliderFactor;
        private static float BuiltColliderHalfFactor(CargoTraffic traffic) => 0.5f * ColliderFactor(traffic.planet);
        private static float PrebuildColliderFactor(PlanetFactory factory) => ColliderFactor(factory.planet);

        private static IEnumerable<CodeInstruction> AlignBeltCollider(IEnumerable<CodeInstruction> instructions) =>
            ReplaceColliderFactor(instructions, 0.50016f, nameof(BuiltColliderHalfFactor), 3);

        private static IEnumerable<CodeInstruction> AlignPrebuildCollider(IEnumerable<CodeInstruction> instructions) =>
            ReplaceColliderFactor(instructions, NativeColliderFactor, nameof(PrebuildColliderFactor), 1);

        private static IEnumerable<CodeInstruction> ReplaceColliderFactor(IEnumerable<CodeInstruction> instructions,
            float factor, string helper, int expected)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo measure = PatchHelpers.DeclaredMethod(typeof(BuildSurfaceAttachmentPatches), helper);
            MethodInfo multiply = PatchHelpers.DeclaredMethod(typeof(Vector3), "op_Multiply", typeof(Vector3), typeof(float));
            int sites = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (!PatchHelpers.IsFloat(code[i], factor) || !(code[i + 1].opcode == OpCodes.Mul ||
                    code[i + 1].Calls(multiply))) continue;
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(++i, new CodeInstruction(OpCodes.Call, measure));
                sites++;
            }
            if (sites != expected)
                throw new InvalidOperationException($"Expected {expected} belt collider factor(s), found {sites}.");
            return code;
        }
    }
}
