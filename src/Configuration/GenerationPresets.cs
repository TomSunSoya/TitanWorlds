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
        private static readonly GenerationPreset[] MatchOrder =
        {
            GenerationPreset.Vanilla, GenerationPreset.MorePlanets, GenerationPreset.LargeWorlds,
            GenerationPreset.MoonRich, GenerationPreset.Mixed
        };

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

            if (settings.Layout?.PlanetaryLayout is PlanetaryLayout planetary)
            {
                layout.PlanetaryLayout = NaturalPreset(preset, planetary);
                if (preset == GenerationPreset.Vanilla && settings.Master?.Stars?.Length > 0 &&
                    settings.Master.Stars[0]?.Layout?.PlanetaryLayout is PlanetaryLayout birth && birth.UsesBirthSize)
                    birth.BirthSizeSteps = SizeChoices.MinimumHalfSteps;
            }

            settings.Expanded = preset != GenerationPreset.Vanilla;
            settings.Layout = layout;
        }

        /// <summary>Identify an unchanged preset layout without modifying the editable settings.</summary>
        public static GenerationPreset? Match(NewGameSettings settings)
        {
            if (settings == null || settings.VirtualAnchor || settings.Mode == GenerationMode.Master ||
                settings.Layout == null) return null;

            var candidate = NewGameSettings.CreateNewGeneration();
            candidate.Layout.PlanetaryLayout = settings.Layout.PlanetaryLayout;

            // Apply always replaces the layout and retains only the same layout family and size rules.
            // Keep its canonical generator stamp so old or custom generator semantics do not match.
            foreach (GenerationPreset preset in MatchOrder)
            {
                Apply(candidate, preset);
                if (settings.Expanded == candidate.Expanded && SameProfile(settings.Layout, candidate.Layout))
                    return preset;
            }
            return null;
        }

        private static bool SameProfile(P2Profile a, P2Profile b)
        {
            if (a.GeneratorVersionStamp != b.GeneratorVersionStamp) return false;
            if (a.PlanetaryLayout != null || b.PlanetaryLayout != null)
                return SamePlanetaryLayout(a.PlanetaryLayout, b.PlanetaryLayout);
            return a.BodiesPerSystem == b.BodiesPerSystem && a.GasGiantsPerSystem == b.GasGiantsPerSystem &&
                a.GasGiantScale == b.GasGiantScale && a.MoonsPerSystem == b.MoonsPerSystem &&
                a.MaxMoonsPerParent == b.MaxMoonsPerParent && a.TerrestrialRadius == b.TerrestrialRadius &&
                a.MoonRadius == b.MoonRadius && a.BirthPlanetRadius == b.BirthPlanetRadius &&
                a.TerrestrialSizeSteps == b.TerrestrialSizeSteps && a.GiantSizeSteps == b.GiantSizeSteps;
        }

        private static bool SamePlanetaryLayout(PlanetaryLayout a, PlanetaryLayout b)
        {
            if (a == null || b == null) return a == b;
            // Birth size is a separate player choice in layout-4, independent of the preset card.
            return a.VersionStamp == b.VersionStamp &&
                (a.UsesBirthSize || a.BirthSizeSteps == b.BirthSizeSteps) &&
                SameWeights(a.Primaries, b.Primaries) && SameWeights(a.Giants, b.Giants) &&
                SameWeights(a.Moons, b.Moons) && SameWeights(a.RockySizes, b.RockySizes) &&
                SameWeights(a.GiantSizes, b.GiantSizes) && SameMoonPreference(a.RockyMoons, b.RockyMoons) &&
                SameMoonPreference(a.GiantMoons, b.GiantMoons);
        }

        internal static bool SameWeights(WeightedCount a, WeightedCount b)
        {
            if (a == null || b == null) return a == b;
            if (a.Minimum != b.Minimum || a.Maximum != b.Maximum) return false;
            int length = b.Maximum - b.Minimum + 1;
            if ((a.Weights != null && a.Weights.Length != length) ||
                (b.Weights != null && b.Weights.Length != length)) return false;
            for (int i = a.Minimum; i <= a.Maximum; i++)
                if (a.Weight(i) != b.Weight(i)) return false;
            return true;
        }

        private static bool SameMoonPreference(MoonPreference a, MoonPreference b)
        {
            if (a == null || b == null) return a == b;
            return a.Capacity == b.Capacity && a.Affinity == b.Affinity;
        }

        private static PlanetaryLayout NaturalPreset(GenerationPreset preset, PlanetaryLayout source)
        {
            PlanetaryLayout layout = PlanetaryLayout.CreatePeripheral(source.RandomizeAllSizes, source.OrderParentSizes,
                source.UsesBirthSize);
            if (source.UsesBirthSize && preset != GenerationPreset.Vanilla) layout.BirthSizeSteps = source.BirthSizeSteps;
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
