using System.Collections.Generic;
using HarmonyLib;

namespace TitanWorlds.GameIntegration
{
    internal static class BlueprintReformStagePatches
    {
        internal static int Install(Harmony harmony)
        {
            PatchHelpers.Postfix(harmony, typeof(BuildTool_BlueprintPaste), "CalculateReformData",
                typeof(BlueprintReformStagePatches), nameof(SkipRedundantStage));
            return 1;
        }

        private static void SkipRedundantStage(BuildTool_BlueprintPaste __instance,
            HashSet<int> ___reformGridIds, Dictionary<int, byte> ___tmpRemovedDFGBaseRuinIds)
        {
            var planet = __instance.planet;
            if (planet == null || planet.type == EPlanetType.Gas || planet.realRadius <= 200f ||
                __instance.blueprint?.buildings?.Length is not > 0)
                return;

            var reform = __instance.blueprint.reformData;
            bool mergingPalette = __instance.usePalette && reform?.customReformColors != null &&
                reform.customReformColorMask != 0u;
            __instance.result = ResolveStage(__instance.result, __instance.estReformCount,
                __instance.estNeedSandCount, ___reformGridIds?.Count > 0,
                ___tmpRemovedDFGBaseRuinIds?.Count > 0, mergingPalette,
                __instance.previewReform, __instance.factory?.platformSystem?.reformData);
        }

        internal static EBlueprintPasteResult ResolveStage(EBlueprintPasteResult result,
            int foundations, int soil, bool automaticReform, bool removingRuin, bool mergingPalette,
            byte[] preview, byte[] current)
        {
            const EBlueprintPasteResult relevant = EBlueprintPasteResult.HasReform |
                EBlueprintPasteResult.BuildingNeedReform | EBlueprintPasteResult.HasError;
            if ((result & relevant) != EBlueprintPasteResult.HasReform || foundations != 0 || soil != 0 ||
                automaticReform || removingRuin || mergingPalette || preview == null || current == null ||
                preview.Length == 0 || preview.Length != current.Length)
                return result;

            // DetermineReforms writes these exact packed type/colour bytes when not merging a palette.
            // Zero cost alone does not make an intentional repaint or foundation type change redundant.
            for (int i = 0; i < preview.Length; i++)
            {
                byte tile = preview[i];
                if (tile > 0 && tile < 254 && tile != current[i]) return result;
            }

            // Leave the normal placement path in charge of its final native build checks.
            return result & ~EBlueprintPasteResult.HasReform;
        }
    }
}
