using System;
using TitanWorlds.Models;

namespace TitanWorlds.Configuration
{
    public enum GenerationPreset
    {
        Vanilla,
        MorePlanets,
        LargeWorlds,
        MoonRich,
        Mixed
    }

    public static class GenerationPresets
    {
        /// <summary>Replace the layout while keeping the editor mode, seed and star count.</summary>
        public static void Apply(NewGameSettings settings, GenerationPreset preset)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var layout = P2Profile.CreateNewGeneration();
            switch (preset)
            {
                case GenerationPreset.Vanilla:
                case GenerationPreset.MorePlanets:
                    break;
                case GenerationPreset.LargeWorlds:
                    layout.TerrestrialSizeSteps = 4;
                    break;
                case GenerationPreset.MoonRich:
                    layout.BodiesPerSystem = 18;
                    layout.MoonsPerSystem = 13;
                    break;
                case GenerationPreset.Mixed:
                    layout.BodiesPerSystem = 16;
                    layout.MoonsPerSystem = 8;
                    layout.GasGiantsPerSystem = 2;
                    layout.GiantSizeSteps = 3;
                    layout.TerrestrialSizeSteps = 3;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(preset));
            }

            if (settings.Layout?.PlanetaryLayout != null)
                layout.PlanetaryLayout = NaturalPreset(preset, settings.Layout.PlanetaryLayout.RandomizeAllSizes);

            settings.Expanded = preset != GenerationPreset.Vanilla;
            settings.Layout = layout;
        }

        private static PlanetaryLayout NaturalPreset(GenerationPreset preset, bool randomSizes)
        {
            PlanetaryLayout layout = PlanetaryLayout.CreatePeripheral(randomSizes);
            switch (preset)
            {
                case GenerationPreset.MorePlanets:
                    layout.Primaries = new WeightedCount(8, 13, new[] { 2, 4, 5, 5, 3, 1 });
                    break;
                case GenerationPreset.LargeWorlds:
                    layout.RockySizes = new WeightedCount(2, 10, new[] { 1, 2, 4, 5, 6, 5, 4, 2, 1 });
                    layout.GiantSizes = new WeightedCount(3, 10, new[] { 2, 4, 6, 5, 4, 3, 2, 1 });
                    break;
                case GenerationPreset.MoonRich:
                    layout.Moons = new WeightedCount(8, 16, new[] { 1, 2, 3, 4, 5, 4, 3, 2, 1 });
                    layout.RockyMoons = new MoonPreference(4, 2);
                    layout.GiantMoons = new MoonPreference(8, 6);
                    break;
                case GenerationPreset.Mixed:
                    layout.Giants = new WeightedCount(0, 3, new[] { 2, 6, 3, 1 });
                    layout.RockySizes = new WeightedCount(2, 10, new[] { 6, 5, 5, 4, 3, 2, 2, 1, 1 });
                    layout.GiantSizes = new WeightedCount(2, 10, new[] { 5, 5, 5, 4, 3, 2, 2, 1, 1 });
                    break;
            }
            return layout;
        }
    }
}
