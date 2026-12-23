using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal readonly struct ThemeOption
    {
        internal readonly int Id;
        internal readonly string DisplayName;
        internal readonly EPlanetType PlanetType;
        internal readonly int WaterItemId;
        internal readonly bool IsIceGiant;

        internal ThemeOption(int id, string displayName, EPlanetType planetType, int waterItemId, bool isIceGiant)
        {
            Id = id;
            DisplayName = displayName;
            PlanetType = planetType;
            WaterItemId = waterItemId;
            IsIceGiant = isIceGiant;
        }
    }

    internal static class ThemeCatalog
    {
        internal static bool UsesAlgorithm7(ThemeProto theme) =>
            theme?.Algos != null && Array.IndexOf(theme.Algos, 7) >= 0;

        internal static List<ThemeOption> EligibleThemes(bool giant, bool birth)
        {
            var result = new List<ThemeOption>();
            int[] ids = ThemeProto.themeIds;
            if (LDB.themes == null || ids == null) return result;
            var seen = new HashSet<int>();
            foreach (int id in ids)
            {
                if (id <= 0 || !seen.Add(id)) continue;
                ThemeProto theme = LDB.themes.Select(id);
                if (theme == null) continue;
                bool isGas = theme.PlanetType == EPlanetType.Gas;
                if (isGas != giant) continue;
                if (birth && (id == PlanetTree.WaterworldThemeId || UsesAlgorithm7(theme))) continue;
                bool isIceGiant = giant && theme.GasItems != null && Array.IndexOf(theme.GasItems, 1011) >= 0;
                result.Add(new ThemeOption(id, theme.displayName, theme.PlanetType, theme.WaterItemId, isIceGiant));
            }
            result.Sort((a, b) => a.Id.CompareTo(b.Id));
            return result;
        }

        internal static string DisplayName(int themeId, bool zh)
        {
            string name = null;
            try { name = LDB.themes?.Select(themeId)?.displayName; }
            catch { name = null; }
            if (!string.IsNullOrEmpty(name)) return name;
            return zh ? $"主题 {themeId}" : $"Theme {themeId}";
        }

        internal static string Tag(ThemeOption option, bool zh)
        {
            if (option.PlanetType == EPlanetType.Gas)
                return option.IsIceGiant ? (zh ? "冰巨" : "Ice") : (zh ? "气巨" : "Gas");
            return option.WaterItemId switch
            {
                1000 => zh ? "水" : "Water",
                1116 => zh ? "硫酸" : "Acid",
                -1 => zh ? "熔岩" : "Lava",
                -2 => zh ? "冰" : "Ice",
                _ => ""
            };
        }

        internal static int ValidateOverride(int themeId, bool giant, bool birth, int[] allowedThemeIds, string path)
        {
            int[] pool = allowedThemeIds ?? ThemeProto.themeIds;
            if (pool != null && Array.IndexOf(pool, themeId) < 0)
                throw new TitanWorldsGenerationException("Theme", path,
                    $"Theme {themeId} is not present in the selected theme set.");
            ThemeProto theme = LDB.themes?.Select(themeId);
            if (theme == null)
                throw new TitanWorldsGenerationException("Theme", path,
                    $"Theme {themeId} is missing from the theme database.");
            if ((theme.PlanetType == EPlanetType.Gas) != giant)
                throw new TitanWorldsGenerationException("Theme", path,
                    $"Theme {themeId} does not match the body role ({(giant ? "giant" : "rocky")}).");
            if (birth && (themeId == PlanetTree.WaterworldThemeId || UsesAlgorithm7(theme)))
                throw new TitanWorldsGenerationException("Theme", path,
                    "The birth world cannot use the Waterworld theme.");
            return themeId;
        }
    }
}
