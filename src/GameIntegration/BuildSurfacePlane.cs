using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Project DSP's build layers onto the scaled rocky foundation surface.</summary>
    internal static class BuildSurfacePlane
    {
        private const float GroundClearance = 0.2f;
        private static readonly MethodInfo RealRadius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
        private static readonly FieldInfo RawRadius = PatchHelpers.DeclaredField(typeof(PlanetData), nameof(PlanetData.radius));
        private static readonly MethodInfo AuxRadius = PatchHelpers.DeclaredMethod(typeof(GeometryCompatibilityPatches), nameof(GeometryCompatibilityPatches.SurfaceRadius));
        private static readonly FieldInfo ToolPlanet = PatchHelpers.DeclaredField(typeof(BuildTool), nameof(BuildTool.planet));
        private static readonly FieldInfo PreviewStart = PatchHelpers.DeclaredField(typeof(BuildPreview), nameof(BuildPreview.lpos));
        private static readonly FieldInfo PreviewEnd = PatchHelpers.DeclaredField(typeof(BuildPreview), nameof(BuildPreview.lpos2));
        private static readonly Dictionary<MethodBase, int> PlacementSites = new Dictionary<MethodBase, int>
        {
            { PatchHelpers.DeclaredMethod(typeof(BuildTool_Path), nameof(BuildTool_Path.DeterminePreviews)), 2 },
            { PatchHelpers.DeclaredMethod(typeof(BuildTool_Path), nameof(BuildTool_Path.CheckBuildConditions)), 7 },
            { PatchHelpers.DeclaredMethod(typeof(BlueprintUtils), nameof(BlueprintUtils.GenerateBlueprintData)), 2 },
            { PatchHelpers.DeclaredMethod(typeof(BlueprintUtils), nameof(BlueprintUtils.RefreshBuildPreview)), 2 },
            { PatchHelpers.DeclaredMethod(typeof(BuildTool_BlueprintCopy), nameof(BuildTool_BlueprintCopy.UpdateRaycast)), 2 },
            { PatchHelpers.DeclaredMethod(typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CheckBuildConditions)), 6 },
            { PatchHelpers.DeclaredMethod(typeof(BuildTool_Click), nameof(BuildTool_Click.UpdateRaycast)), 1 },
            { PatchHelpers.DeclaredMethod(typeof(BuildTool_Click), nameof(BuildTool_Click.CheckBuildConditions)), 4 },
            { PatchHelpers.DeclaredMethod(typeof(UIBuildingGrid), "Update"), 1 }
        };

        // Raw terrain level zero is (radius + 0.2) * scale. Native construction
        // adds 0.2 in world units. Only the missing clearance is added: storeys,
        // slopes, conveyor thickness and building sockets stay in world units.
        private static bool UsesScaledPlane(PlanetData planet) =>
            P2Runtime.CurrentContract != null && planet != null && planet.type != EPlanetType.Gas &&
            planet.radius == SizeChoices.RockyBaselineRadius && planet.scale > 1f;

        internal static float Offset(PlanetData planet) =>
            UsesScaledPlane(planet) ? GroundClearance * (planet.scale - 1f) : 0f;

        internal static float Radius(PlanetData planet) => UsesScaledPlane(planet)
            ? (planet.radius + GroundClearance) * planet.scale : planet.realRadius + GroundClearance;
        internal static float LayerOrigin(PlanetData planet) => planet.realRadius + Offset(planet);
        private static float AuxLayerOrigin(PlanetData planet) => GeometryCompatibilityPatches.SurfaceRadius(planet) + Offset(planet);

        internal static void Install(Harmony harmony)
        {
            var hook = PatchHelpers.Hook(typeof(BuildSurfacePlane), nameof(AlignSnap));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetAuxData), nameof(PlanetAuxData.Snap),
                typeof(Vector3), typeof(bool)), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetAuxData), nameof(PlanetAuxData.Snap),
                typeof(Vector3), typeof(bool), typeof(int)), transpiler: hook);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(PlanetAuxData), nameof(PlanetAuxData.SnapLineNonAlloc)), transpiler: hook);

            HarmonyMethod placementHook = PatchHelpers.Hook(typeof(BuildSurfacePlane), nameof(AlignPlacement));
            foreach (MethodBase target in PlacementSites.Keys)
                harmony.Patch(target, transpiler: placementHook);
            BuildSurfaceAttachmentPatches.Install(harmony);
        }

        private static IEnumerable<CodeInstruction> AlignSnap(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo gridOrigin = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(AuxLayerOrigin));
            MethodInfo worldOrigin = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(LayerOrigin));
            int gridSites = 0, worldSites = 0;
            foreach (CodeInstruction instruction in code)
            {
                // Accept either the native field or our previously installed aux
                // compatibility helper. Gas giants use a different native grid radius.
                if (instruction.LoadsField(RawRadius) || instruction.Calls(AuxRadius))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = gridOrigin;
                    gridSites++;
                }
                else if (instruction.Calls(RealRadius))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = worldOrigin;
                    worldSites++;
                }
            }
            bool line = __originalMethod.Name == nameof(PlanetAuxData.SnapLineNonAlloc);
            if (gridSites != (line ? 2 : 3) || worldSites != (line ? 0 : 1))
                throw new InvalidOperationException($"Unexpected build-plane reads in {__originalMethod}: grid={gridSites}, surface={worldSites}.");
            return code;
        }

        private static IEnumerable<CodeInstruction> AlignPlacement(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo origin = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(LayerOrigin));
            bool pastePositions = __originalMethod.Name == nameof(BlueprintUtils.RefreshBuildPreview);
            bool clickChecks = __originalMethod.Name == nameof(BuildTool_Click.CheckBuildConditions) &&
                __originalMethod.DeclaringType != typeof(BuildTool_Path);
            int matches = 0;
            for (int i = 1; i + 3 < code.Count; i++)
            {
                if (!code[i].Calls(RealRadius)) continue;
                // The other radius in RefreshBuildPreview projects the reform grid's
                // angular coordinates. Only the two actual object poses use layer zero.
                if (pastePositions && !code[i + 3].StoresField(PreviewStart) && !code[i + 3].StoresField(PreviewEnd)) continue;
                if (clickChecks)
                {
                    // Limit, silo clearance, near-player overlap and belt collision
                    // checks measure from the datum. Keep ray lengths, water/terrain
                    // ray hits and the dedicated inserter burial comparison native here.
                    if (!code[i - 1].LoadsField(ToolPlanet) || code[i + 1].opcode == OpCodes.Call ||
                        PatchHelpers.IsFloat(code[i + 1], 0.1f)) continue;
                }
                code[i].opcode = OpCodes.Call;
                code[i].operand = origin;
                matches++;
            }
            int expected = PlacementSites[__originalMethod];
            if (matches != expected)
                throw new InvalidOperationException($"Unexpected build-plane reads in {__originalMethod}: expected {expected}, found {matches}.");
            return code;
        }
    }
}
