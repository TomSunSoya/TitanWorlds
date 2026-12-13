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

            Patch(harmony, typeof(BuildTool_Reform), "ProcessLineDrawingInterpolation", nameof(UseStrokeSurface));
            Patch(harmony, typeof(BuildTool_Reform), "PrepareFlattenPoints", nameof(IncludeBrushCorners));
            Patch(harmony, typeof(BuildTool_BlueprintPaste), "DetermineReforms", nameof(UseRawHeightUnits));
            foreach (string name in new[]
            {
                "TryComputeFlattenTerrainReformOnOrigin", "TryComputeFlattenTerrainReform", "ComputeFlattenTerrainReform"
            })
                Patch(harmony, typeof(BuildTool_BlueprintPaste), name, nameof(UseBlueprintMeshRadius));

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

        private static IEnumerable<CodeInstruction> UseStrokeSurface(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo radius = PatchHelpers.DeclaredMethod(typeof(BuildSurfacePlane), nameof(BuildSurfacePlane.Radius));
            int matches = 0;
            for (int i = 1; i + 2 < code.Count; i++)
            {
                if (!code[i - 1].LoadsField(ToolPlanet) || !code[i].LoadsField(RawRadius) ||
                    !PatchHelpers.IsFloat(code[i + 1], 0.2f) || code[i + 2].opcode != OpCodes.Add) continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = radius;
                Nop(code[i + 1]);
                Nop(code[i + 2]);
                matches++;
            }
            RequireMatches(matches, 2, "latitude/longitude foundation stroke");
            return code;
        }

        // The initial search is centred on the cursor, before snapping. On 29151
        // longitude spacing on a retained row is at most twice the meridian
        // spacing. Include a half cell for snapping and the radial gap to both
        // the native exclusion test (realRadius) and the pit test (+0.2).
        // The actual circle and all per-cell checks remain native.
        internal static float BaseSearchDistanceSquared(BuildTool_Reform tool, Vector3 cursor)
        {
            const float nativeSquared = 506.25f;
            PlanetData planet = tool.planet;
            if (BuildSurfacePlane.Offset(planet) <= 0f) return nativeSquared;
            float radius = planet.realRadius;
            float halfWidth = Math.Min(tool.brushSize, 10) * Mathf.PI * radius / (5f * planet.aux.mainGrid.segment);
            float heightGap = Mathf.Abs(cursor.magnitude - radius) + 0.2f;
            float reach = 11.25f + Mathf.Sqrt(5f) * halfWidth + heightGap;
            return Mathf.Max(nativeSquared, reach * reach);
        }

        private static IEnumerable<CodeInstruction> IncludeBrushCorners(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var distance = PatchHelpers.DeclaredMethod(typeof(FoundationSurfacePatches), nameof(BaseSearchDistanceSquared));
            int matches = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (!PatchHelpers.IsFloat(code[i], 506.25f) || !PatchHelpers.StoresLocal(code[i + 1])) continue;
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(++i, new CodeInstruction(OpCodes.Ldarg_1));
                code.Insert(++i, new CodeInstruction(OpCodes.Call, distance));
                matches++;
            }
            RequireMatches(matches, 1, "Dark Fog foundation candidate search");
            return code;
        }

        private static IEnumerable<CodeInstruction> UseBlueprintMeshRadius(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            // Each method uses one local for the seam search and angular stencil,
            // plus one direct read for heightData. Both use the native mesh radius.
            // reformPositions is scratch used only for direction-based QueryIndex.
            var code = new List<CodeInstruction>(instructions);
            int stencil = 0, height = 0;
            for (int i = 1; i + 2 < code.Count; i++)
            {
                if (!code[i - 1].LoadsField(ToolPlanet) || !code[i].Calls(WorldRadius)) continue;
                if (PatchHelpers.StoresLocal(code[i + 1])) stencil++;
                else if (PatchHelpers.IsFloat(code[i + 1], 100f) && code[i + 2].opcode == OpCodes.Mul) height++;
                else continue;
                code[i].opcode = OpCodes.Ldfld;
                code[i].operand = RawRadius;
            }
            RequireMatches(stencil, 1, __originalMethod.Name + " stencil");
            RequireMatches(height, 1, __originalMethod.Name + " raw height");
            return code;
        }

        // The larger terrain stencil may include a vertex shared by several
        // unpainted cells. Only the committed tiles can change burial or remove
        // vegetation. An exposed vein still follows the altered terrain via
        // DetermineReforms' unconditional QueryModifiedHeight after this test.
        internal static int BlueprintObjectIndex(PlanetRawData data, Vector3 position, BuildTool_BlueprintPaste tool,
            Dictionary<int, int> levels, HashSet<int> gridIds)
        {
            int vertex = data.QueryIndex(position);
            if (BuildSurfacePlane.Offset(tool.planet) <= 0f ||
                !levels.TryGetValue(vertex, out int level) || level < 3) return vertex;
            var platform = tool.factory.platformSystem;
            int index = platform.GetReformIndexForPosition(position);
            if (index < 0) return -1;
            if ((tool.result & EBlueprintPasteResult.HasReform) != 0)
            {
                byte tile = tool.previewReform[index];
                return tile > 0 && tile < 254 ? vertex : -1;
            }
            if ((tool.result & EBlueprintPasteResult.BuildingNeedReform) == 0 || gridIds == null) return -1;
            int row = Array.BinarySearch(platform.reformOffsets, index);
            if (row < 0) row = ~row - 1;
            int column = index - platform.reformOffsets[row];
            return gridIds.Contains((column << 16) | row) ? vertex : -1;
        }

        // With keepVeges, 29659 uses this query to move plants and their
        // planters onto the modified mesh, including support outside the tile.
        // Removal and vein burial still require a committed foundation tile.
        internal static int BlueprintVegetationIndex(PlanetRawData data, Vector3 position, BuildTool_BlueprintPaste tool,
            Dictionary<int, int> levels, HashSet<int> gridIds, bool keepVeges) =>
            keepVeges ? data.QueryIndex(position) : BlueprintObjectIndex(data, position, tool, levels, gridIds);

        internal static void ClearBlueprintPreview(Array preview, int start, int length, BuildTool_BlueprintPaste tool)
        {
            // ClearReformData already clears this array after the two object
            // loops. Retain the final partial-paste/palette mask until then.
            if (BuildSurfacePlane.Offset(tool.planet) <= 0f) Array.Clear(preview, start, length);
        }

        private static void LimitBlueprintObjects(List<CodeInstruction> code)
        {
            Type paste = typeof(BuildTool_BlueprintPaste);
            var preview = PatchHelpers.DeclaredField(paste, nameof(BuildTool_BlueprintPaste.previewReform));
            var levels = PatchHelpers.DeclaredField(paste, "tmpModLevel");
            var gridIds = PatchHelpers.DeclaredField(paste, "reformGridIds");
            var clear = PatchHelpers.DeclaredMethod(typeof(Array), nameof(Array.Clear), typeof(Array), typeof(int), typeof(int));
            var cleanup = PatchHelpers.DeclaredMethod(paste, "ClearReformData");
            var query = PatchHelpers.DeclaredMethod(typeof(PlanetRawData), nameof(PlanetRawData.QueryIndex), typeof(Vector3));
            var retain = PatchHelpers.DeclaredMethod(typeof(FoundationSurfacePatches), nameof(ClearBlueprintPreview));
            var lookup = PatchHelpers.DeclaredMethod(typeof(FoundationSurfacePatches), nameof(BlueprintObjectIndex));
            var vegetation = PatchHelpers.DeclaredMethod(typeof(FoundationSurfacePatches), nameof(BlueprintVegetationIndex));
            var plantPosition = PatchHelpers.DeclaredField(typeof(VegeData), nameof(VegeData.pos));
            // This field is absent on 29151. Use the same snapshot as the
            // native keep/remove branch, without reading live settings per plant.
            var keep = typeof(BuildTool_Reform).GetField("keepVeges", PatchHelpers.DeclaredFlags);
            int keepSlot = -1, keptQueries = 0, clears = 0, objects = 0, cleanups = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (keep != null && code[i].LoadsField(keep))
                {
                    if (keepSlot >= 0 || keep.FieldType != typeof(bool) || i + 1 >= code.Count ||
                        !PatchHelpers.StoresLocal(code[i + 1]))
                        throw new InvalidOperationException("Unexpected blueprint keepVeges snapshot.");
                    keepSlot = PatchHelpers.LocalIndex(code[i + 1]);
                }
                else if (i >= 6 && code[i].Calls(clear) && code[i - 6].LoadsField(preview) && code[i - 3].LoadsField(preview))
                {
                    code[i].opcode = OpCodes.Ldarg_0;
                    code[i].operand = null;
                    code.Insert(++i, new CodeInstruction(OpCodes.Call, retain));
                    clears++;
                }
                else if (i + 3 < code.Count && code[i].Calls(query) && PatchHelpers.StoresLocal(code[i + 1]) &&
                    code[i + 3].LoadsField(levels) && clears == 1)
                {
                    CodeInstruction keepFlag = null;
                    if (keep != null && code[i - 1].LoadsField(plantPosition))
                    {
                        // QueryIndex -> store index -> tmpModLevel.TryGetValue ->
                        // branch on missing vertex -> branch on keepVeges.
                        if (keepSlot < 0 || i + 9 >= code.Count || !PatchHelpers.IsBranch(code[i + 7], false) ||
                            !PatchHelpers.LoadsLocal(code[i + 8], keepSlot) || !PatchHelpers.IsBranch(code[i + 9], false))
                            throw new InvalidOperationException("Unexpected blueprint keepVeges branch.");
                        keepFlag = new CodeInstruction(code[i + 8].opcode, code[i + 8].operand);
                        keptQueries++;
                    }
                    code[i].opcode = OpCodes.Ldarg_0;
                    code[i].operand = null;
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldarg_0));
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldfld, levels));
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldarg_0));
                    code.Insert(++i, new CodeInstruction(OpCodes.Ldfld, gridIds));
                    if (keepFlag != null) code.Insert(++i, keepFlag);
                    code.Insert(++i, new CodeInstruction(OpCodes.Call, keepFlag == null ? lookup : vegetation));
                    objects++;
                }
                else if (code[i].Calls(cleanup) && objects == 2) cleanups++;
            }
            RequireMatches(clears, 1, "blueprint preview clear");
            RequireMatches(objects, 2, "blueprint vegetation and vein queries");
            RequireMatches(keptQueries, keep == null ? 0 : 1, "blueprint vegetation retention");
            RequireMatches(cleanups, 1, "blueprint cleanup");
        }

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
            if (__originalMethod.Name == "DetermineReforms") LimitBlueprintObjects(code);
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
