using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Lifts the native equator-only rule for orbital collectors. The native build
    /// checks read the snapped cursor's axial component and reject |y| > 0.1 with
    /// <see cref="EBuildCondition.BuildInEquator"/>. Collection, docking, logistics and
    /// saves do not read latitude, so only that one read is changed.
    /// </summary>
    internal static class CollectorLatitudePatches
    {
        internal static int Install(Harmony harmony)
        {
            HarmonyMethod hook = PatchHelpers.Hook(typeof(CollectorLatitudePatches), nameof(UseAnyLatitude));
            harmony.Patch(Find(typeof(BuildTool_Click)), transpiler: hook);
            harmony.Patch(Find(typeof(BuildTool_BlueprintPaste)), transpiler: hook);
            return 2;
        }

        private static MethodInfo Find(Type tool) =>
            PatchHelpers.DeclaredMethod(tool, nameof(BuildTool_Click.CheckBuildConditions), Type.EmptyTypes);

        /// <summary>The axial distance the native equator check sees.</summary>
        internal static float CollectorAxisOffset(float y) => TitanWorldsPlugin.CollectorsOffEquatorAllowed ? 0f : y;

        private static IEnumerable<CodeInstruction> UseAnyLatitude(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo condition = PatchHelpers.DeclaredField(typeof(BuildPreview), nameof(BuildPreview.condition));
            FieldInfo axial = PatchHelpers.DeclaredField(typeof(Vector3), nameof(Vector3.y));
            int equator = (int)EBuildCondition.BuildInEquator;

            int storeIndex = -1;
            int matches = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (PatchHelpers.IsInt(code[i], equator) && code[i + 1].StoresField(condition))
                {
                    storeIndex = i;
                    matches++;
                }
            }
            if (matches != 1) throw new InvalidOperationException("Expected one native collector equator condition.");

            // ldflda cursorTarget; ldfld Vector3.y; stloc; ldloc; ldc.r4 0.1 ... BuildInEquator
            int read = -1;
            for (int i = storeIndex - 1; i > 0 && i >= storeIndex - 12; i--)
            {
                if (!code[i].LoadsField(axial)) continue;
                if (code[i - 1].opcode == OpCodes.Ldflda && code[i - 1].operand is FieldInfo field &&
                    field.Name == "cursorTarget" && i + 3 < code.Count && PatchHelpers.IsFloat(code[i + 3], 0.1f))
                    read = i;
                break;
            }
            if (read < 0) throw new InvalidOperationException("Expected the native cursor latitude read before the equator condition.");
            code.Insert(read + 1, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(CollectorLatitudePatches), nameof(CollectorAxisOffset))));
            return code;
        }
    }
}
