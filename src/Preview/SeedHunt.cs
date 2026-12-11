using System;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    public enum SeedHuntScope { BirthSystem, Galaxy }
    public enum SeedHuntThemeFilter { Any, Ocean, Lava, SulfuricAcid, Ice, Desert, Barren }
    public enum SeedHuntSingularityFilter { Any, TidalLocked1To1, AnyTidalLocked, LaySide, ReverseRotation }
    public enum SeedHuntStarFilter
    {
        Any, MultiStar2Plus, MultiStar3Plus, MultiStar4, BlackHole, NeutronStar, WhiteDwarf, BlueGiant, RedGiant, OType
    }

    public sealed class SeedHuntCriteria
    {
        public SeedHuntScope Scope = SeedHuntScope.Galaxy;
        public int? MinRockyHalfSteps;
        public int MinRockyCount = 1;
        public bool ExcludeBirthBody;
        public int? MinDirectMoons;
        public SeedHuntThemeFilter Theme;
        public SeedHuntSingularityFilter Singularity;
        public SeedHuntStarFilter StarFeature;
        public bool RequireRareReserve;
        public int MaxAttempts = 200;

        internal bool SelectRocky => MinRockyHalfSteps.HasValue || MinRockyCount > 1;
        internal bool SelectBody => SelectRocky || ExcludeBirthBody || MinDirectMoons.HasValue ||
            Theme != SeedHuntThemeFilter.Any || Singularity != SeedHuntSingularityFilter.Any || RequireRareReserve;
        public bool HasAnyCondition => SelectBody || StarFeature != SeedHuntStarFilter.Any;

        public SeedHuntCriteria Clone() => (SeedHuntCriteria)MemberwiseClone();

        public void Validate()
        {
            if (!Enum.IsDefined(typeof(SeedHuntScope), Scope)) throw new ArgumentOutOfRangeException(nameof(Scope));
            if (!Enum.IsDefined(typeof(SeedHuntThemeFilter), Theme)) throw new ArgumentOutOfRangeException(nameof(Theme));
            if (!Enum.IsDefined(typeof(SeedHuntSingularityFilter), Singularity)) throw new ArgumentOutOfRangeException(nameof(Singularity));
            if (!Enum.IsDefined(typeof(SeedHuntStarFilter), StarFeature)) throw new ArgumentOutOfRangeException(nameof(StarFeature));
            if (MinRockyHalfSteps < 3 || MinRockyHalfSteps > SizeChoices.MaximumHalfSteps)
                throw new ArgumentOutOfRangeException(nameof(MinRockyHalfSteps));
            if (MinRockyCount < 1) throw new ArgumentOutOfRangeException(nameof(MinRockyCount));
            if (MinDirectMoons < 2 || MinDirectMoons > 8) throw new ArgumentOutOfRangeException(nameof(MinDirectMoons));
            if (MaxAttempts < 10 || MaxAttempts > 2000) throw new ArgumentOutOfRangeException(nameof(MaxAttempts));
        }
    }

    public sealed class SeedHuntMatch
    {
        internal SeedHuntMatch(int? star, int? body, int rockyCount)
        {
            TargetStarId = star;
            TargetBodyId = body;
            MatchingRockyCount = rockyCount;
        }

        public bool Matched => TargetStarId.HasValue;
        public int? TargetStarId { get; }
        public int? TargetBodyId { get; }
        public int MatchingRockyCount { get; }
    }

    public static class SeedHuntEvaluator
    {
        /// <summary>
        /// The rocky quota counts threshold-sized rocks across the selected scope. The navigation
        /// target satisfies the star and body filters together, including its own guaranteed reserve.
        /// A star-only query returns a system target even if the system has no planets.
        /// </summary>
        public static SeedHuntMatch Evaluate(GalaxyPreview preview, SeedHuntCriteria criteria)
        {
            if (preview?.Systems == null || preview.Highlights == null || criteria == null) return new SeedHuntMatch(null, null, 0);
            criteria.Validate();
            int? birthId = preview.Highlights.HasBirthSystem ? preview.Highlights.BirthStarId : (int?)null;
            int? targetStar = null, targetBody = null;
            int rockyCount = 0;
            foreach (SystemPreview system in preview.Systems)
            {
                bool isBirth = system.StarId == birthId;
                if (criteria.Scope == SeedHuntScope.BirthSystem && !isBirth) continue;
                bool eligibleStar = MatchesStar(system, criteria.StarFeature);
                int? lowestBody = null;
                foreach (OrbitPreview body in system.Bodies)
                {
                    if (criteria.ExcludeBirthBody && body.IsBirth) continue;
                    bool rocky = body.SizeCategory == PlanetSizeCategory.Rocky && (!criteria.MinRockyHalfSteps.HasValue ||
                        body.SizeMultiplier >= 0.5 * criteria.MinRockyHalfSteps.Value);
                    if (rocky) rockyCount++;
                    if (!eligibleStar || !criteria.SelectBody || (criteria.SelectRocky && !rocky) ||
                        (criteria.RequireRareReserve && !body.HasRareReserve) ||
                        system.MoonsOf(body.Id) < criteria.MinDirectMoons ||
                        !MatchesTheme(body, criteria.Theme) || !MatchesSingularity(body.SingularityFlags, criteria.Singularity))
                        continue;
                    if (!lowestBody.HasValue || body.Id < lowestBody.Value) lowestBody = body.Id;
                }
                if (!eligibleStar || (criteria.SelectBody && !lowestBody.HasValue)) continue;
                bool currentIsBirth = targetStar == birthId;
                if (!targetStar.HasValue || (isBirth != currentIsBirth ? isBirth : system.StarId < targetStar.Value))
                {
                    targetStar = system.StarId;
                    targetBody = lowestBody;
                }
            }
            return criteria.SelectRocky && rockyCount < criteria.MinRockyCount
                ? new SeedHuntMatch(null, null, rockyCount) : new SeedHuntMatch(targetStar, targetBody, rockyCount);
        }

        private static bool MatchesStar(SystemPreview system, SeedHuntStarFilter filter)
        {
            switch (filter)
            {
                case SeedHuntStarFilter.Any: return true;
                case SeedHuntStarFilter.MultiStar2Plus: return system.MemberCount >= 2;
                case SeedHuntStarFilter.MultiStar3Plus: return system.MemberCount >= 3;
                case SeedHuntStarFilter.MultiStar4: return system.MemberCount == 4;
            }
            StarmapStarFeatureFlags feature = filter switch
            {
                SeedHuntStarFilter.BlackHole => StarmapStarFeatureFlags.BlackHole,
                SeedHuntStarFilter.NeutronStar => StarmapStarFeatureFlags.NeutronStar,
                SeedHuntStarFilter.WhiteDwarf => StarmapStarFeatureFlags.WhiteDwarf,
                SeedHuntStarFilter.BlueGiant => StarmapStarFeatureFlags.BlueGiant,
                SeedHuntStarFilter.RedGiant => StarmapStarFeatureFlags.RedGiant,
                SeedHuntStarFilter.OType => StarmapStarFeatureFlags.OType,
                _ => StarmapStarFeatureFlags.None
            };
            return (system.StarFeatures & feature) != 0;
        }

        private static bool MatchesTheme(OrbitPreview body, SeedHuntThemeFilter filter) =>
            filter == SeedHuntThemeFilter.Any || (!body.IsGas && filter switch
            {
                SeedHuntThemeFilter.Ocean => body.PlanetType == "Ocean" || body.WaterItemId == 1000,
                SeedHuntThemeFilter.Lava => body.ThemeId == 9 || body.WaterItemId == -1,
                SeedHuntThemeFilter.SulfuricAcid => body.ThemeId == 13 || body.WaterItemId == 1116,
                SeedHuntThemeFilter.Ice => body.PlanetType == "Ice" || body.WaterItemId == -2,
                SeedHuntThemeFilter.Desert => body.PlanetType == "Desert",
                SeedHuntThemeFilter.Barren => body.ThemeId == 11,
                _ => false
            });

        private static bool MatchesSingularity(StarmapSingularityFlags flags, SeedHuntSingularityFilter filter)
        {
            if (filter == SeedHuntSingularityFilter.Any) return true;
            StarmapSingularityFlags accepted = filter switch
            {
                SeedHuntSingularityFilter.TidalLocked1To1 => StarmapSingularityFlags.TidalLocked1To1,
                SeedHuntSingularityFilter.AnyTidalLocked => StarmapFinderEngine.TidalLocks,
                SeedHuntSingularityFilter.LaySide => StarmapSingularityFlags.LaySide,
                SeedHuntSingularityFilter.ReverseRotation => StarmapSingularityFlags.ClockwiseRotate,
                _ => StarmapSingularityFlags.None
            };
            return (flags & accepted) != 0;
        }
    }

    /// <summary>Checks consecutive seeds starting at (startSeed + 1) modulo (MaxSeed + 1).
    /// Only one candidate may be in flight. Attempts counts completed generations, including failures.</summary>
    public sealed class SeedHuntSession
    {
        private SeedHuntCriteria _criteria;
        private int _nextSeed;
        private int? _pending;

        public bool IsRunning { get; private set; }
        public bool Matched => MatchedSeed.HasValue;
        public bool Exhausted { get; private set; }
        public bool Cancelled { get; private set; }
        public int Attempts { get; private set; }
        public int SkippedFailures { get; private set; }
        public int MaxAttempts => _criteria?.MaxAttempts ?? 0;
        public int? MatchedSeed { get; private set; }
        public SeedHuntMatch Match { get; private set; }

        public void Start(int startSeed, SeedHuntCriteria criteria)
        {
            if (startSeed < 0 || startSeed > NewGameSettings.MaxSeed) throw new ArgumentOutOfRangeException(nameof(startSeed));
            if (criteria == null) throw new ArgumentNullException(nameof(criteria));
            criteria.Validate();
            _criteria = criteria.Clone();
            _nextSeed = Successor(startSeed);
            _pending = null;
            Attempts = SkippedFailures = 0;
            Cancelled = Exhausted = false;
            MatchedSeed = null;
            Match = null;
            IsRunning = true;
        }

        public bool TryDequeueNextSeed(out int seed)
        {
            seed = 0;
            if (!IsRunning || _pending.HasValue) return false;
            seed = _nextSeed;
            _pending = seed;
            _nextSeed = Successor(seed);
            return true;
        }

        public void RecordOutcome(int seed, GalaxyPreview preview, bool failed)
        {
            if (!IsRunning || seed != _pending) return;
            _pending = null;
            Attempts++;
            if (failed || preview == null) SkippedFailures++;
            else
            {
                SeedHuntMatch outcome = SeedHuntEvaluator.Evaluate(preview, _criteria);
                if (outcome.Matched)
                {
                    Match = outcome;
                    MatchedSeed = seed;
                    IsRunning = false;
                    return;
                }
            }
            if (Attempts == MaxAttempts)
            {
                IsRunning = false;
                Exhausted = true;
            }
        }

        public void Cancel()
        {
            if (!IsRunning) return;
            IsRunning = false;
            Cancelled = true;
            _pending = null;
        }

        private static int Successor(int seed) => (seed + 1) % (NewGameSettings.MaxSeed + 1);
    }
}
