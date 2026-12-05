using System;
using TitanWorlds.Models;

namespace TitanWorlds.Generation
{
    internal static class AstrophysicalThemeRules
    {
        private const int VolcanismStream = 17;

        internal static double ThemeWeight(int themeId, float wind, double size)
        {
            if (size <= 1)
            {
                switch (themeId)
                {
                    case 11: return 2.5;
                    case 7: return 1.8;
                    case 10:
                    case 20: return 1.4;
                    default: return 1;
                }
            }
            if (size < 3) return themeId == 11 ? 0 : 1;
            if (wind == 0f) return 0;
            switch (themeId)
            {
                case 8:
                case 14:
                case 15:
                case 16:
                case 18:
                case 22: return 3;
                case 6:
                case 19:
                case 23:
                case 24: return 2.5;
                case 9:
                case 13: return 1.8;
                case 7:
                case 12: return 0.35;
                default: return 1;
            }
        }

        internal static bool SelectVolcanism(int seed, int planetId, double size, bool tidal)
        {
            double probability = tidal ? 0.22 : size >= 3 ? 0.18 : 0;
            return ContractFactory.MixSeed(seed, planetId, VolcanismStream) / 2147483648.0 < probability;
        }

        internal static AstrophysicalSurface FreezeSurface(BodyContract body, float wind)
        {
            if (body.Birth || body.Gas || body.ActualRadius <= SizeChoices.RockyBaselineRadius)
                return new AstrophysicalSurface(wind, 1f, 1f, 1f, 1f);
            float size = (float)(body.ActualRadius / SizeChoices.RockyBaselineRadius);
            return new AstrophysicalSurface((float)Math.Round(wind * (1f + 0.15f * (size - 1f)), 2),
                1f + 0.25f * (size - 1f), (float)Math.Pow(size, 0.40), (float)Math.Pow(size, -1.15), 1f / size);
        }
    }
}
