using System;
using System.Collections.Generic;

namespace TitanWorlds.Models
{
    public enum StarmapBodyKindFilter { All, Rocky, RockyPrimary, RockyMoon, GasGiant, IceGiant, MultiStarHost }
    public enum StarmapWaterFilter { Any, Water, SulfuricAcid, Lava, Ice, Dry }
    public enum StarmapSortMode { SizeDesc, DistanceAsc, MoonsDesc, LuminosityDesc, NameAsc }

    [Flags]
    public enum StarmapSingularityFlags : uint
    {
        None = 0, TidalLocked1To1 = 1, TidalLocked2 = 2, TidalLocked4 = 4,
        LaySide = 8, ClockwiseRotate = 16, MultipleSatellites = 32
    }

    [Flags]
    public enum StarmapStarFeatureFlags : uint
    {
        None = 0, BlackHole = 1, NeutronStar = 2, WhiteDwarf = 4,
        BlueGiant = 8, RedGiant = 16, OType = 32
    }

    /// <summary>A captured body and its host. Resource masks expose only what the player can observe.</summary>
    public sealed class StarmapFinderEntry
    {
        public int StarId { get; init; }
        public int StarIndex { get; init; }
        public string StarName { get; init; }
        public string StarTypeName { get; init; }
        public string StarSpectrum { get; init; }
        public double StarLuminosity { get; init; }
        public double StarDysonLumino { get; init; }
        public double StarDistanceLy { get; init; }
        public int StarMemberCount { get; init; } = 1;
        public StarmapStarFeatureFlags StarFeatures { get; init; }
        public bool IsVirtualAnchor { get; init; }

        public int PlanetId { get; init; }
        public string PlanetName { get; init; }
        public bool IsGas { get; init; }
        public bool IsIceGiant { get; init; }
        public bool IsMoon { get; init; }
        public bool IsBirth { get; init; }
        public int ParentPlanetId { get; init; }
        public string ParentPlanetName { get; init; }
        public int OrbitIndex { get; init; }
        public int DirectMoonCount { get; init; }

        public double RealRadius { get; init; }
        public double? SizeMultiplier => RealRadius > 0 && !double.IsInfinity(RealRadius)
            ? RealRadius / (IsGas ? SizeChoices.GasGiantBaselineRadius : SizeChoices.RockyBaselineRadius)
            : (double?)null;
        public int? SizeHalfSteps => SizeChoices.TryGetHalfSteps(
            IsGas ? PlanetSizeCategory.GasGiant : PlanetSizeCategory.Rocky, RealRadius, out int steps)
            ? steps : (int?)null;
        public int SizeTier => SizeMultiplier >= 4 ? 2 : SizeMultiplier > 1 ? 1 : 0;
        public int ThemeId { get; init; }
        public string ThemeName { get; init; }
        public int WaterItemId { get; init; }
        public StarmapSingularityFlags Singularities { get; init; }
        public double WindStrength { get; init; }
        public double SolarLuminosity { get; init; }

        public bool Observed { get; init; }
        public bool Scanned { get; init; }
        private readonly uint _veinTypeMask, _gasItemMask;
        public uint VeinTypeMask
        {
            get => Observed && Scanned ? _veinTypeMask : 0;
            init => _veinTypeMask = value & 0x7ffeu; // Vein type IDs 1 through 14.
        }
        public uint GasItemMask
        {
            get => Observed ? _gasItemMask : 0;
            init => _gasItemMask = value & 7u;
        }
    }

    public sealed class StarmapFinderQuery
    {
        public string SearchText;
        public StarmapBodyKindFilter Kind = StarmapBodyKindFilter.All;
        public int? MinSizeHalfSteps;
        public int? MinDirectMoons;
        public StarmapWaterFilter Water = StarmapWaterFilter.Any;
        public StarmapSingularityFlags RequiredSingularity;
        public bool AnyTidalLocked;
        public StarmapStarFeatureFlags RequiredStarFeature;
        public int? MinStarMembers;
        public int? RequiredVeinType;
        public uint RequiredGasMask;
        public bool OnlyObserved;
        public StarmapSortMode Sort = StarmapSortMode.SizeDesc;
    }

    public sealed class StarmapFinderResult
    {
        internal StarmapFinderResult(List<StarmapFinderEntry> matches, int total, int unobserved, int unscanned)
        {
            Matches = matches.AsReadOnly();
            TotalEntries = total;
            UnobservedCount = unobserved;
            ObservedUnscannedCount = unscanned;
        }

        public IReadOnlyList<StarmapFinderEntry> Matches { get; }
        // Survey coverage is counted across the input before applying the query.
        public int TotalEntries { get; }
        public int UnobservedCount { get; }
        public int ObservedUnscannedCount { get; }
    }

    public static class StarmapFinderEngine
    {
        public const StarmapSingularityFlags TidalLocks = StarmapSingularityFlags.TidalLocked1To1 |
            StarmapSingularityFlags.TidalLocked2 | StarmapSingularityFlags.TidalLocked4;

        public static StarmapSingularityFlags TryParseSingularityFlags(string singularityString)
        {
            var flags = StarmapSingularityFlags.None;
            if (string.IsNullOrEmpty(singularityString)) return flags;
            foreach (string token in singularityString.Split(','))
            {
                flags |= token.Trim() switch
                {
                    "TidalLocked" => StarmapSingularityFlags.TidalLocked1To1,
                    "TidalLocked2" => StarmapSingularityFlags.TidalLocked2,
                    "TidalLocked4" => StarmapSingularityFlags.TidalLocked4,
                    "LaySide" => StarmapSingularityFlags.LaySide,
                    "ClockwiseRotate" => StarmapSingularityFlags.ClockwiseRotate,
                    "MultipleSatellites" => StarmapSingularityFlags.MultipleSatellites,
                    _ => StarmapSingularityFlags.None
                };
            }
            return flags;
        }

        public static StarmapStarFeatureFlags ClassifyStar(string type, string spectrum) => type switch
        {
            "BlackHole" => StarmapStarFeatureFlags.BlackHole,
            "NeutronStar" => StarmapStarFeatureFlags.NeutronStar,
            "WhiteDwarf" => StarmapStarFeatureFlags.WhiteDwarf,
            "GiantStar" when spectrum == "B" || spectrum == "O" => StarmapStarFeatureFlags.BlueGiant,
            "GiantStar" when spectrum == "M" || spectrum == "K" => StarmapStarFeatureFlags.RedGiant,
            "MainSeqStar" when spectrum == "O" => StarmapStarFeatureFlags.OType,
            _ => StarmapStarFeatureFlags.None
        };

        public static uint GasItemBit(int itemId) => itemId switch
        {
            1120 => 1u, 1121 => 2u, 1011 => 4u, _ => 0u
        };

        public static StarmapFinderResult FilterAndSort(IReadOnlyList<StarmapFinderEntry> entries, StarmapFinderQuery query)
        {
            query ??= new StarmapFinderQuery();
            string search = query.SearchText?.Trim();
            var matches = new List<StarmapFinderEntry>();
            int total = 0, unobserved = 0, unscanned = 0;
            foreach (var entry in entries ?? Array.Empty<StarmapFinderEntry>())
            {
                if (entry == null) continue;
                total++;
                if (!entry.Observed) unobserved++;
                else if (!entry.Scanned) unscanned++;
                if (Matches(entry, query, search)) matches.Add(entry);
            }
            matches.Sort((a, b) => Compare(a, b, query.Sort));
            return new StarmapFinderResult(matches, total, unobserved, unscanned);
        }

        private static bool Matches(StarmapFinderEntry entry, StarmapFinderQuery query, string search)
        {
            if (query.OnlyObserved && !entry.Observed) return false;
            if (query.RequiredVeinType is int vein && (vein < 1 || vein > 14 || !entry.Observed ||
                !entry.Scanned || (entry.VeinTypeMask & (1u << vein)) == 0)) return false;
            if (query.RequiredGasMask != 0 && (!entry.Observed ||
                (entry.GasItemMask & query.RequiredGasMask) != query.RequiredGasMask)) return false;
            if (query.MinSizeHalfSteps is int steps && (steps < SizeChoices.MinimumHalfSteps ||
                steps > SizeChoices.MaximumHalfSteps || !(entry.SizeMultiplier >= steps * 0.5 - 1e-6))) return false;
            if (query.MinStarMembers is int members && (members < 2 || members > 4 ||
                entry.StarMemberCount < members)) return false;
            if (entry.DirectMoonCount < query.MinDirectMoons ||
                (entry.Singularities & query.RequiredSingularity) != query.RequiredSingularity ||
                (entry.StarFeatures & query.RequiredStarFeature) != query.RequiredStarFeature ||
                (query.AnyTidalLocked && (entry.Singularities & TidalLocks) == 0)) return false;
            return MatchesKind(entry, query.Kind) && MatchesWater(entry, query.Water) &&
                (string.IsNullOrEmpty(search) || Contains(entry.PlanetName, search) || Contains(entry.StarName, search) ||
                    Contains(entry.ThemeName, search) || Contains(entry.StarTypeName, search));
        }

        private static bool Contains(string value, string search) =>
            value?.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool MatchesKind(StarmapFinderEntry entry, StarmapBodyKindFilter kind) => kind switch
        {
            StarmapBodyKindFilter.All => true,
            StarmapBodyKindFilter.Rocky => !entry.IsGas,
            StarmapBodyKindFilter.RockyPrimary => !entry.IsGas && !entry.IsMoon,
            StarmapBodyKindFilter.RockyMoon => !entry.IsGas && entry.IsMoon,
            StarmapBodyKindFilter.GasGiant => entry.IsGas && !entry.IsIceGiant,
            StarmapBodyKindFilter.IceGiant => entry.IsGas && entry.IsIceGiant,
            StarmapBodyKindFilter.MultiStarHost => entry.StarMemberCount >= 2,
            _ => false
        };

        private static bool MatchesWater(StarmapFinderEntry entry, StarmapWaterFilter water)
        {
            if (water == StarmapWaterFilter.Any) return true;
            if (entry.IsGas) return false;
            return water switch
            {
                StarmapWaterFilter.Water => entry.WaterItemId == 1000,
                StarmapWaterFilter.SulfuricAcid => entry.WaterItemId == 1116,
                StarmapWaterFilter.Lava => entry.WaterItemId == -1,
                StarmapWaterFilter.Ice => entry.WaterItemId == -2,
                StarmapWaterFilter.Dry => entry.WaterItemId == 0,
                _ => false
            };
        }

        private static int Compare(StarmapFinderEntry a, StarmapFinderEntry b, StarmapSortMode mode)
        {
            int order = mode switch
            {
                StarmapSortMode.SizeDesc => Nullable.Compare(b.SizeMultiplier, a.SizeMultiplier),
                StarmapSortMode.DistanceAsc => a.StarDistanceLy.CompareTo(b.StarDistanceLy),
                StarmapSortMode.MoonsDesc => b.DirectMoonCount.CompareTo(a.DirectMoonCount),
                StarmapSortMode.LuminosityDesc => EffectiveLuminosity(b).CompareTo(EffectiveLuminosity(a)),
                StarmapSortMode.NameAsc => StringComparer.OrdinalIgnoreCase.Compare(a.PlanetName, b.PlanetName),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            if (order == 0 && mode == StarmapSortMode.LuminosityDesc)
                order = b.StarLuminosity.CompareTo(a.StarLuminosity);
            if (order != 0) return order;
            int host = a.StarId.CompareTo(b.StarId);
            return host != 0 ? host : a.PlanetId.CompareTo(b.PlanetId);
        }

        private static double EffectiveLuminosity(StarmapFinderEntry entry) =>
            entry.StarDysonLumino > 0 ? entry.StarDysonLumino : entry.StarLuminosity;
    }
}

#if NETSTANDARD2_1
// C# 9's init-only setter marker is supplied by the runtime on the portable test target.
namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
#endif
