using System;
using System.Globalization;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Formatting and header-local geometry shared with the offline validation suite.</summary>
    internal static class PlanetSizeBadgeLayout
    {
        internal const float Gap = 6f;
        internal const float EdgePadding = 4f;

        internal static bool TryFormat(double realRadius, bool isGas, int[] gasItems,
            out string shortLabel, out string tooltipEn, out string tooltipZh, out int tier)
        {
            shortLabel = tooltipEn = tooltipZh = null;
            tier = 0;
            if (!OrbitPreview.HasValidRadius(realRadius)) return false;

            PlanetSizeCategory category = isGas ? PlanetSizeCategory.Unknown : PlanetSizeCategory.Rocky;
            if (isGas && gasItems != null && gasItems.Length == 2)
            {
                try { category = SizeChoices.Classify(true, gasItems); }
                catch (TitanWorldsGenerationException)
                {
                    // Non-native resource pairs still have a usable giant radius.
                }
            }

            int baseline;
            string categoryEn, categoryZh;
            switch (category)
            {
                case PlanetSizeCategory.Rocky:
                    baseline = SizeChoices.RockyBaselineRadius;
                    categoryEn = "Rocky world";
                    categoryZh = "岩质星球";
                    break;
                case PlanetSizeCategory.GasGiant:
                    baseline = SizeChoices.GasGiantBaselineRadius;
                    categoryEn = "Gas giant";
                    categoryZh = "气态巨星";
                    break;
                case PlanetSizeCategory.IceGiant:
                    baseline = SizeChoices.IceGiantBaselineRadius;
                    categoryEn = "Ice giant";
                    categoryZh = "冰巨星";
                    break;
                default:
                    baseline = SizeChoices.GasGiantBaselineRadius;
                    categoryEn = "Gas / ice giant";
                    categoryZh = "气态／冰巨星";
                    break;
            }

            double multiplier = Math.Round(realRadius / baseline, 3);
            shortLabel = PreviewHighlights.FormatMultiplier(multiplier, realRadius);
            tier = multiplier >= 4d ? 2 : multiplier > 1d ? 1 : 0;
            string radiusText = Math.Round(realRadius, 2).ToString("0.##", CultureInfo.InvariantCulture);
            tooltipEn = $"{categoryEn} · {shortLabel} (effective radius {radiusText} m)";
            tooltipZh = $"{categoryZh} · {shortLabel}（有效半径 {radiusText} m）";
            return true;
        }

        internal static bool MenuLimitsRow(float rowBottom, float rowTop, float menuBottom, float menuTop) =>
            Math.Max(rowBottom, menuBottom) < Math.Min(rowTop, menuTop);

        internal static void ComputePosition(float headerLeft, float headerRight, float nameLeft,
            float namePreferredWidth, float menuLeft, bool menuActive, float badgeWidth,
            out float badgeX, out float maxNameRight, out bool fitsInline)
        {
            float rightLimit = (menuActive ? Math.Min(headerRight, menuLeft) : headerRight) - Gap;
            float desiredX = Math.Max(nameLeft, nameLeft + namePreferredWidth + Gap);
            float lastX = rightLimit - badgeWidth;
            fitsInline = desiredX >= headerLeft && desiredX <= lastX + 0.01f;
            // Even when the entire slot is narrower than the badge, keep its origin inside the header.
            badgeX = Math.Max(headerLeft, Math.Min(desiredX, lastX));
            maxNameRight = Math.Max(nameLeft, badgeX - Gap);
        }
    }
}
