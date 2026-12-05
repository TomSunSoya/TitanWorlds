using System;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    public enum PlanetSizeCategory { Unknown, Rocky, GasGiant, IceGiant }

    /// <summary>Shared UI/model units: one step is half the original effective radius.</summary>
    public static class SizeChoices
    {
        public const int MinimumHalfSteps = 2;
        public const int MaximumHalfSteps = 10;
        public const int RockyBaselineRadius = 200;
        public const int GasGiantBaselineRadius = 800;
        public const int IceGiantBaselineRadius = 800;
        public static int[] SupportedHalfSteps => new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10 };

        public static double Multiplier(int halfSteps)
        {
            Validate(halfSteps);
            return halfSteps / 2.0;
        }

        public static double EffectiveRadius(PlanetSizeCategory category, int halfSteps)
        {
            double baseline;
            switch (category)
            {
                case PlanetSizeCategory.Rocky: baseline = RockyBaselineRadius; break;
                case PlanetSizeCategory.GasGiant: baseline = GasGiantBaselineRadius; break;
                case PlanetSizeCategory.IceGiant: baseline = IceGiantBaselineRadius; break;
                default: throw Invalid("sizeCategory", "the final native planet category has not been resolved.");
            }
            return baseline * Multiplier(halfSteps);
        }

        public static void Validate(int halfSteps)
        {
            if (halfSteps < MinimumHalfSteps || halfSteps > MaximumHalfSteps)
                throw Invalid("sizeMultiplier", "choose 1× to 5× in half-step increments.");
        }

        public static bool TryGetHalfSteps(PlanetSizeCategory category, double radius, out int halfSteps)
        {
            halfSteps = 0;
            if (category == PlanetSizeCategory.Unknown || !Enum.IsDefined(typeof(PlanetSizeCategory), category) ||
                double.IsNaN(radius) || double.IsInfinity(radius)) return false;
            double baseline = EffectiveRadius(category, MinimumHalfSteps);
            for (int candidate = MinimumHalfSteps; candidate <= MaximumHalfSteps; candidate++)
                if (Math.Abs(baseline * (candidate / 2.0) - radius) <= 1e-6)
                { halfSteps = candidate; return true; }
            return false;
        }

        public static PlanetSizeCategory Classify(string type, int[] gasItems) => Classify(type == "Gas", gasItems);

        public static PlanetSizeCategory Classify(bool isGas, int[] gasItems)
        {
            if (!isGas) return PlanetSizeCategory.Rocky;
            if (gasItems == null || gasItems.Length != 2)
                throw Invalid("gasItems", "the native giant resource category requires its supported resource pair.");
            // Exact native themes use hydrogen/deuterium for gas giants and
            // fire ice/hydrogen for ice giants. Do not infer subtype from Gas alone.
            bool hydrogen = false, deuterium = false, fireIce = false;
            foreach (int item in gasItems)
            {
                if (item == 1120) hydrogen = true;
                else if (item == 1121) deuterium = true;
                else if (item == 1011) fireIce = true;
                else throw Invalid("gasItems", "the native giant resource category is unsupported.");
            }
            if (hydrogen && fireIce && !deuterium) return PlanetSizeCategory.IceGiant;
            if (hydrogen && deuterium && !fireIce) return PlanetSizeCategory.GasGiant;
            throw Invalid("gasItems", "the native giant resource category could not be resolved.");
        }

        private static TitanWorldsGenerationException Invalid(string path, string reason) =>
            new TitanWorldsGenerationException("Size", path, reason);
    }
}
