using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class FoundationSurfacePatches
    {
        private static readonly MethodInfo WorldRadius = PatchHelpers.DeclaredGetter(typeof(PlanetData), nameof(PlanetData.realRadius));
        private static readonly MethodInfo FactoryPlanet = PatchHelpers.DeclaredGetter(typeof(PlanetFactory), nameof(PlanetFactory.planet));
        private static readonly FieldInfo ToolPlanet = PatchHelpers.DeclaredField(typeof(BuildTool), nameof(BuildTool.planet));
        private static readonly MethodInfo RoundToInt = PatchHelpers.DeclaredMethod(typeof(Mathf), nameof(Mathf.RoundToInt), typeof(float));
        private static readonly FieldInfo RawRadius = PatchHelpers.DeclaredField(typeof(PlanetData), nameof(PlanetData.radius));

        internal static void Install(Harmony harmony)
        {
            Patch(harmony, typeof(PlanetModelingManager), "ModelingPlanetMain", nameof(AlignOverlay));
            foreach (string name in new[]
            {
                "EndFlattenTerrain", "FlattenTerrain", "FlattenTerrainOffline", "ComputeFlattenTerrainReform",
                "FlattenTerrainReform", "ComputeRestoreTerrainReform"
            })
                Patch(harmony, typeof(PlanetFactory), name, nameof(UseRawHeightUnits));

            FoundationBrushPatches.Install(harmony);
            PavedVeinPatches.Install(harmony);

            foreach (string name in new[]
            {
                "DetermineReforms", "TryComputeFlattenTerrainReformOnOrigin",
                "TryComputeFlattenTerrainReform", "ComputeFlattenTerrainReform"
            })
                Patch(harmony, typeof(BuildTool_BlueprintPaste), name, nameof(UseRawHeightUnits));

            Patch(harmony, typeof(BuildTool_BlueprintPaste), "CheckBuildConditions", nameof(BlueprintStackHeight));
        }

        private static void Patch(Harmony harmony, Type type, string name, string transpiler) =>
            PatchHelpers.Transpiler(harmony, type, name, typeof(FoundationSurfacePatches), transpiler);

        private static float OverlayRadius(PlanetData planet) => ReformOverlayRadius(planet.radius, planet.scale);

        // Scale the vanilla clearance together with the raw plane. A fixed
        // world-space offset leaves the chords of GeoSphereT50 inside the
        // flattened terrain as the overlay sphere grows.
        internal static float ReformOverlayRadius(float radius, float scale) => (radius + 0.2f + 0.025f) * scale;

        private static int ReformPlaneLevel(float worldHeight, PlanetData planet) =>
            Mathf.RoundToInt((worldHeight / planet.scale - 0.2f - planet.radius) / 1.3333333f);

        private static IEnumerable<CodeInstruction> AlignOverlay(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo overlayRadius = PatchHelpers.DeclaredMethod(typeof(FoundationSurfacePatches), nameof(OverlayRadius));
            int matches = 0;
            for (int i = 0; i + 6 < code.Count; i++)
            {
                if (!code[i].Calls(WorldRadius) || !PatchHelpers.IsFloat(code[i + 1], 0.2f) ||
                    code[i + 2].opcode != OpCodes.Add || !PatchHelpers.IsFloat(code[i + 3], 0.025f) ||
                    code[i + 4].opcode != OpCodes.Add || !PatchHelpers.IsFloat(code[i + 5], 2f) ||
                    code[i + 6].opcode != OpCodes.Mul) continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = overlayRadius;
                for (int j = 1; j <= 4; j++) Nop(code[i + j]);
                matches++;
            }
            RequireMatches(matches, 1, "Terrain Reform sphere");
            return code;
        }

        private static IEnumerable<CodeInstruction> UseRawHeightUnits(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            bool factory = __originalMethod.DeclaringType == typeof(PlanetFactory);
            int expected = __originalMethod.Name switch
            {
                "EndFlattenTerrain" or "FlattenTerrain" or "FlattenTerrainOffline" or "DetermineReforms" => 1,
                "ComputeRestoreTerrainReform" => 3,
                _ => 2
            };
            int matches = 0;
            int levelMatches = 0;
            for (int i = 0; i + 2 < code.Count; i++)
            {
                // Direct radius-to-centimetres arithmetic. This is paired with
                // raw heightData, unlike other realRadius reads in these methods.
                if (code[i].Calls(WorldRadius) && PatchHelpers.IsFloat(code[i + 1], 100f) && code[i + 2].opcode == OpCodes.Mul)
                {
                    code[i].opcode = OpCodes.Ldfld;
                    code[i].operand = RawRadius;
                    matches++;
                    continue;
                }

                // A local holding realRadius supplies (radius + .2) * 100.
                // Replace only this use, leaving world positions and brush
                // geometry on the effective radius.
                if (!PatchHelpers.LoadsLocal(code[i])) continue;
                bool plane = i + 5 < code.Count && PatchHelpers.IsFloat(code[i + 1], 0.2f) &&
                    code[i + 2].opcode == OpCodes.Add && PatchHelpers.IsFloat(code[i + 3], 100f) &&
                    code[i + 4].opcode == OpCodes.Mul && code[i + 5].Calls(RoundToInt);
                bool rawHeightDelta = i >= 2 && i + 5 < code.Count &&
                    code[i - 2].opcode == OpCodes.Ldelem_U2 && code[i - 1].opcode == OpCodes.Conv_R4 &&
                    PatchHelpers.IsFloat(code[i + 1], 100f) && code[i + 2].opcode == OpCodes.Mul &&
                    code[i + 3].opcode == OpCodes.Sub && PatchHelpers.IsFloat(code[i + 4], 20f) && code[i + 5].opcode == OpCodes.Add;
                if (!plane && !rawHeightDelta) continue;
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.InsertRange(i + 1, new[]
                {
                    factory ? new CodeInstruction(OpCodes.Call, FactoryPlanet) : new CodeInstruction(OpCodes.Ldfld, ToolPlanet),
                    new CodeInstruction(OpCodes.Ldfld, RawRadius)
                });
                matches++;
                i += 2;
            }
            RequireMatches(matches, expected, __originalMethod.Name);
            if (__originalMethod.Name == "FlattenTerrain" || __originalMethod.Name == "FlattenTerrainOffline" ||
                __originalMethod.Name == "FlattenTerrainReform")
            {
                MethodInfo reformPlane = PatchHelpers.DeclaredMethod(typeof(FoundationSurfacePatches), nameof(ReformPlaneLevel));
                for (int i = 0; i + 8 < code.Count; i++)
                {
                    if (!PatchHelpers.IsFloat(code[i], 0.2f) || code[i + 1].opcode != OpCodes.Sub ||
                        code[i + 2].opcode != OpCodes.Ldarg_0 || !code[i + 3].Calls(FactoryPlanet) ||
                        !code[i + 4].Calls(WorldRadius) || code[i + 5].opcode != OpCodes.Sub ||
                        !PatchHelpers.IsFloat(code[i + 6], 1.3333333f) || code[i + 7].opcode != OpCodes.Div ||
                        !code[i + 8].Calls(RoundToInt)) continue;
                    Nop(code[i]);
                    Nop(code[i + 1]);
                    for (int j = 4; j <= 7; j++) Nop(code[i + j]);
                    code[i + 8].opcode = OpCodes.Call;
                    code[i + 8].operand = reformPlane;
                    levelMatches++;
                }
                RequireMatches(levelMatches, 1, __originalMethod.Name + " raw plane level");
            }
            return code;
        }

        private static IEnumerable<CodeInstruction> BlueprintStackHeight(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo surfaceRadius = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.Radius));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!PatchHelpers.IsFloat(code[i], 200.2f)) continue;
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.InsertRange(i + 1, new[]
                {
                    new CodeInstruction(OpCodes.Ldfld, ToolPlanet),
                    new CodeInstruction(OpCodes.Call, surfaceRadius)
                });
                matches++;
                i += 2;
            }
            RequireMatches(matches, 1, "blueprint stack height");
            return code;
        }

        private static void Nop(CodeInstruction instruction)
        {
            instruction.opcode = OpCodes.Nop;
            instruction.operand = null;
        }

        private static void RequireMatches(int actual, int expected, string target)
        {
            if (actual != expected)
                throw new InvalidOperationException(target + " expected " + expected + " foundation IL sites, found " + actual + ".");
        }
    }
}
