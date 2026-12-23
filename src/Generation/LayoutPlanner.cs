using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Generation
{
    /// <summary>One generated planet body in a Titan Worlds system layout.</summary>
    public sealed class BodySpec
    {
        public int Index;
        public bool IsMoon;
        public bool Gas;
        public bool Birth;
        public int PrimaryOrdinal;   // number of the primary planet (1..primaryCount)
        public int MoonSlot;        // 1-based moon ordinal within its parent (0 for primaries)
        public int OrbitIndex;      // primary main-orbit index or local moon orbit index
        public int ParentOrdinal;   // 0 for primaries, parent primary ordinal for moons
        public int ParentIndex;     // array index of the parent primary (moons only)
        public int TerrestrialRadius; // effective radius for terrestrial bodies
        public int GasScale;          // effective gas radius scale
        public int SizeSteps;         // resolved natural-layout multiplier in half steps
        internal int ThemeOverride;
        internal BodyRotationChoice Rotation;
        internal uint IncludeVeins;
        internal uint ExcludeVeins;
    }

    /// <summary>
    /// Plans body order, sizes and moon parentage before native theme and orbit selection.
    /// Legacy layouts depend on the profile and star index. New Master multi-star
    /// layouts use separate seed streams for size selection and moon allocation.
    /// </summary>
    public static class LayoutPlanner
    {
        public const int BirthStarIndex = 0;
        internal const int BirthGiantOrdinal = 2;
        private const int LayoutSeedStream = 2;
        private const int MaximumPrimaryStream = 3;
        private const int SmallerPrimaryStream = 4;
        private const int PrimarySizeStream = 5;
        private const int MoonParentStream = 6;

        public static BodySpec[] PlanStar(int starIndex, P2Profile profile) => PlanStar(starIndex, 0, profile);

        public static BodySpec[] PlanStar(int starIndex, int starSeed, P2Profile profile) =>
            PlanStar(starIndex, starSeed, profile, 0);

        public static BodySpec[] PlanStar(int starIndex, int starSeed, P2Profile profile, int galaxySeed)
        {
            P2Profile.Validate(profile);
            if (profile.PlanetaryLayout != null)
                return NaturalLayoutPlanner.PlanStar(galaxySeed, starIndex, starSeed, profile.PlanetaryLayout);
            int primaries = profile.PrimaryPlanetCount;
            int gasGiants = profile.GasGiantsPerSystem;
            bool varied = profile.UsesVariedSurface;
            bool reserveBirth = varied && starIndex == BirthStarIndex;

            int primaryRadius = profile.UsesSizeMultipliers
                ? (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, profile.TerrestrialSizeSteps)
                : profile.TerrestrialRadius;
            // Giant subtype is unknown until native theme/resource selection.
            int gasScale = profile.UsesSizeMultipliers ? 10 : profile.GasGiantScale;
            int moonRadius = profile.UsesSizeMultipliers ? SizeChoices.RockyBaselineRadius : profile.MoonRadius;

            int layoutSeed = varied ? ContractFactory.MixSeed(starSeed, starIndex, LayoutSeedStream) : 0;
            int[] radii = varied ? PlanPrimaryRadii(profile, layoutSeed) : null;
            int[] moonCounts = varied ? AllocateWeightedMoons(profile, radii, layoutSeed, reserveBirth) :
                AllocateLegacyMoons(profile);

            var plan = new BodySpec[profile.BodiesPerSystem];
            int cursor = 0;
            BodySpec birth = null;
            for (int ordinal = 1; ordinal <= primaries; ordinal++)
            {
                bool gas = IsGiant(ordinal, gasGiants);
                int parentIndex = cursor++;
                plan[parentIndex] = new BodySpec
                {
                    Index = parentIndex,
                    IsMoon = false,
                    Gas = gas,
                    PrimaryOrdinal = ordinal,
                    OrbitIndex = ordinal, // monotonically increasing main orbits 1..9
                    TerrestrialRadius = varied && !gas ? radii[ordinal] : primaryRadius,
                    GasScale = gasScale
                };

                // The first slot-1 moon receives the native birth theme. Emit the
                // inner rocky parent's moons after the giant's reserved birth moon.
                if (!reserveBirth || ordinal != 1) AddMoons(ordinal, parentIndex);
                if (reserveBirth && ordinal == BirthGiantOrdinal) AddMoons(1, 0);
            }

            if (starIndex == BirthStarIndex && birth == null)
            {
                throw new TitanWorldsGenerationException("Layout", "profile.moons",
                    "the configured layout has no moon slot that can host the vanilla birth world.");
            }
            return plan;

            void AddMoons(int ordinal, int parentIndex)
            {
                int count = moonCounts[ordinal];
                for (int slot = 1; slot <= count; slot++)
                {
                    int moonIndex = cursor++;
                    var moon = new BodySpec
                    {
                        Index = moonIndex,
                        IsMoon = true,
                        Gas = false,
                        PrimaryOrdinal = ordinal,
                        ParentOrdinal = ordinal,
                        ParentIndex = parentIndex,
                        MoonSlot = slot,
                        OrbitIndex = slot,
                        TerrestrialRadius = moonRadius
                    };
                    if (starIndex == BirthStarIndex && birth == null && slot == 1)
                    {
                        moon.Birth = true;
                        moon.TerrestrialRadius = profile.BirthPlanetRadius;
                        birth = moon;
                    }
                    plan[moonIndex] = moon;
                }
            }
        }

        private static bool IsGiant(int ordinal, int gasGiants) => ordinal >= 2 && ordinal <= gasGiants + 1;

        private static int Sample(int seed, int index, int stream, int count) =>
            ContractFactory.MixSeed(seed, index, stream) % count;

        private static int[] PlanPrimaryRadii(P2Profile profile, int layoutSeed)
        {
            int primaryCount = profile.PrimaryPlanetCount;
            int rockyCount = primaryCount - profile.GasGiantsPerSystem;
            int maximum = profile.TerrestrialSizeSteps;
            int minimum = SizeChoices.MinimumHalfSteps;
            int maximumRock = Sample(layoutSeed, 0, MaximumPrimaryStream, rockyCount);
            int smallerRock = -1;
            if (rockyCount > 1 && maximum > minimum)
            {
                smallerRock = Sample(layoutSeed, 0, SmallerPrimaryStream, rockyCount - 1);
                if (smallerRock >= maximumRock) smallerRock++;
            }

            // Gas and ice giants share a baseline radius. Their native subtype is
            // resolved later and has no effect on the weights used here.
            int giantRadius = (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.GasGiant, profile.GiantSizeSteps);
            var radii = new int[primaryCount + 1];
            int rockyIndex = 0;
            for (int ordinal = 1; ordinal <= primaryCount; ordinal++)
            {
                if (IsGiant(ordinal, profile.GasGiantsPerSystem))
                {
                    radii[ordinal] = giantRadius;
                    continue;
                }
                int choices = rockyIndex == smallerRock ? maximum - minimum : maximum - minimum + 1;
                int steps = rockyIndex == maximumRock ? maximum : profile.UsesAstrophysicalRules
                    ? SampleAstrophysicalSize(layoutSeed, ordinal, choices)
                    : minimum + Sample(layoutSeed, ordinal, PrimarySizeStream, choices);
                radii[ordinal] = (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, steps);
                rockyIndex++;
            }
            return radii;
        }

        private static readonly int[] AstrophysicalSizeWeights = { 21, 21, 18, 15, 10, 6, 4, 3, 2 };

        private static int SampleAstrophysicalSize(int seed, int ordinal, int choices)
        {
            int total = 0;
            for (int i = 0; i < choices; i++) total += AstrophysicalSizeWeights[i];
            int pick = Sample(seed, ordinal, PrimarySizeStream, total);
            for (int i = 0; i < choices; i++)
            {
                pick -= AstrophysicalSizeWeights[i];
                if (pick < 0) return SizeChoices.MinimumHalfSteps + i;
            }
            throw new InvalidOperationException("The rocky radius draw must select a weighted half step.");
        }

        private static int[] AllocateWeightedMoons(P2Profile profile, int[] radii, int layoutSeed, bool reserveBirth)
        {
            var moonCounts = new int[radii.Length];
            var weights = new int[radii.Length];
            int firstDraw = 0;
            if (reserveBirth)
            {
                moonCounts[BirthGiantOrdinal] = 1;
                firstDraw = 1;
            }
            bool hasMultiple = false;
            for (int draw = firstDraw; draw < profile.MoonsPerSystem; draw++)
            {
                // If the final moon would leave all parents with one moon or less,
                // select among occupied parents. By then at least one is eligible.
                bool requireRepeat = profile.MaxMoonsPerParent > 1 && draw > 0 &&
                    draw == profile.MoonsPerSystem - 1 && !hasMultiple;
                int totalWeight = 0;
                for (int ordinal = 1; ordinal < radii.Length; ordinal++)
                {
                    int count = moonCounts[ordinal];
                    int weight = 0;
                    if (count < profile.MaxMoonsPerParent && (!requireRepeat || count > 0))
                        weight = radii[ordinal] * (count == 0 ? 1 : 2);
                    weights[ordinal] = weight;
                    totalWeight += weight;
                }
                int result = Sample(layoutSeed, draw, MoonParentStream, totalWeight);
                for (int ordinal = 1; ordinal < radii.Length; ordinal++)
                {
                    result -= weights[ordinal];
                    if (result >= 0) continue;
                    hasMultiple |= ++moonCounts[ordinal] > 1;
                    break;
                }
            }
            return moonCounts;
        }

        private static int[] AllocateLegacyMoons(P2Profile profile)
        {
            int primaries = profile.PrimaryPlanetCount;
            int gasGiants = profile.GasGiantsPerSystem;
            var moonCounts = new int[primaries + 1];
            int remaining = profile.MoonsPerSystem;
            // Gas giants first, then rocky primaries in ordinal order.
            for (int slot = 1; slot <= profile.MaxMoonsPerParent && remaining > 0; slot++)
            {
                for (int ordinal = 2; ordinal <= 1 + gasGiants && remaining > 0; ordinal++)
                {
                    moonCounts[ordinal]++;
                    remaining--;
                }
                if (remaining > 0 && primaries >= 1)
                {
                    moonCounts[1]++;
                    remaining--;
                }
                for (int ordinal = 2 + gasGiants; ordinal <= primaries && remaining > 0; ordinal++)
                {
                    moonCounts[ordinal]++;
                    remaining--;
                }
            }
            if (remaining != 0)
            {
                throw new TitanWorldsGenerationException("Layout", "profile.moons",
                    "moon count exceeds the per-parent slot capacity.");
            }
            return moonCounts;
        }

        public static void Validate(BodySpec[] plan, P2Profile profile, int starIndex)
        {
            if (plan == null) throw new TitanWorldsGenerationException("Layout", "plan", "layout plan is missing.");
            if (plan.Length != profile.BodiesPerSystem)
                throw new TitanWorldsGenerationException("Layout", "plan.length",
                    "layout body count differs from the contract.");
            int primaryCount = 0;
            int gasCount = 0;
            int moonCount = 0;
            int birthCount = 0;
            var orbitIndices = new HashSet<int>();
            var moonSlots = new HashSet<(int, int)>();
            for (int i = 0; i < plan.Length; i++)
            {
                BodySpec spec = plan[i];
                if (spec == null) throw new TitanWorldsGenerationException("Layout", "plan[" + i + "]", "null body spec.");
                if (spec.Index != i) throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].index",
                    "body index must match its order.");
                if (spec.OrbitIndex <= 0)
                    throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].orbitIndex", "orbit index must be positive.");
                if (!spec.IsMoon)
                {
                    primaryCount++;
                    gasCount += spec.Gas ? 1 : 0;
                    if (!orbitIndices.Add(spec.OrbitIndex))
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].orbitIndex", "duplicate main-orbit index.");
                    if (spec.PrimaryOrdinal != primaryCount)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].ordinal",
                            "primary ordinals must be consecutive and ordered.");
                }
                else
                {
                    moonCount++;
                    if (spec.ParentIndex < 0 || spec.ParentIndex >= i)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].parent",
                            "a moon parent must be an earlier body in the same system.");
                    BodySpec parent = plan[spec.ParentIndex];
                    if (parent == null || parent.IsMoon)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].parent",
                            "a moon parent must be a primary planet.");
                    if (parent.PrimaryOrdinal != spec.ParentOrdinal)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].parent",
                            "moon parent ordinal is inconsistent.");
                    if (!moonSlots.Add((spec.ParentOrdinal, spec.MoonSlot)))
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].moonSlot", "duplicate moon slot.");
                    if (spec.MoonSlot <= 0 || spec.MoonSlot > profile.MaxMoonsPerParent)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].moonSlot", "moon slot out of range.");
                }
                if (spec.TerrestrialRadius <= 0)
                    throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].radius", "radius must be positive.");
                if (spec.Birth)
                {
                    birthCount++;
                    if (starIndex != BirthStarIndex)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].birth", "only the birth star has a birth world.");
                    if (!spec.IsMoon || spec.OrbitIndex != 1 || spec.TerrestrialRadius != profile.BirthPlanetRadius)
                        throw new TitanWorldsGenerationException("Layout", "plan[" + i + "].birth",
                            "the birth world must be the vanilla-sized first ocean moon (local orbit 1).");
                }
            }
            if (primaryCount != profile.PrimaryPlanetCount)
                throw new TitanWorldsGenerationException("Layout", "plan.primaries", "primary count differs from the contract.");
            if (gasCount != profile.GasGiantsPerSystem)
                throw new TitanWorldsGenerationException("Layout", "plan.gasGiants", "gas-giant count differs from the contract.");
            if (moonCount != profile.MoonsPerSystem)
                throw new TitanWorldsGenerationException("Layout", "plan.moons", "moon count differs from the contract.");
            if (starIndex == BirthStarIndex && birthCount != 1)
                throw new TitanWorldsGenerationException("Layout", "plan.birth", "the birth star must contain exactly one birth world.");
            if (starIndex != BirthStarIndex && birthCount != 0)
                throw new TitanWorldsGenerationException("Layout", "plan.birth", "only the birth star may contain the birth world.");
        }
    }
}



