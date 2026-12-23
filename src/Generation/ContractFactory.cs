using System;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Generation
{
    /// <summary>
    /// Pure construction of the immutable per-star contract from a profile and the
    /// actual star seed produced by the vanilla star generator. Seeds are derived with
    /// a documented integer mixer (not the game RNG), so the same star seed reproduces
    /// the same body seeds across processes without depending on Unity types.
    /// </summary>
    public static class ContractFactory
    {
        public const int InfoSeedStream = 0;
        public const int GenSeedStream = 1;

        public static StarContract CreateStar(int starIndex, int starSeed, P2Profile profile) =>
            CreateStar(starIndex, starSeed, profile, 0);

        public static StarContract CreateStar(int starIndex, int starSeed, P2Profile profile, int galaxySeed)
        {
            return FromPlan(starIndex, starSeed, profile, galaxySeed,
                LayoutPlanner.PlanStar(starIndex, starSeed, profile, galaxySeed));
        }

        internal static StarContract CreateForWorld(P2Contract world, int starIndex, int starSeed)
        {
            P2Profile profile = world.LayoutFor(starIndex);
            if (world.Edits?.For(starIndex + 1)?.Planets is PlanetTree tree)
                return FromPlan(starIndex, starSeed, profile, world.Input.Seed, tree.Compile(starIndex == 0));
            return CreateStar(starIndex, starSeed, profile, world.Input.Seed);
        }

        // Shape validation alone permits many layouts. A manual design must also match each selected slot.
        internal static void VerifyDesign(P2Contract world, StarContract star)
        {
            BodyContract[] plan = CreateForWorld(world, star.Index, star.Seed).Bodies;
            string path = "designer.host[" + (star.Index + 1) + "]";
            P2Contract.Require(star.Bodies != null && star.Bodies.Length == plan.Length, path,
                "The body count differs from the edited system.");
            for (int i = 0; i < plan.Length; i++)
            {
                BodyContract a = plan[i], b = star.Bodies[i];
                P2Contract.Require(b != null && a.Index == b.Index && a.IsMoon == b.IsMoon && a.Birth == b.Birth &&
                    a.Gas == b.Gas && a.PrimaryOrdinal == b.PrimaryOrdinal && a.ParentIndex == b.ParentIndex &&
                    a.ParentOrdinal == b.ParentOrdinal && a.MoonSlot == b.MoonSlot && a.OrbitIndex == b.OrbitIndex &&
                    a.Radius == b.Radius && a.GasScale == b.GasScale && a.InfoSeed == b.InfoSeed && a.GenSeed == b.GenSeed,
                    path + ".bodies[" + i + "]", "The frozen body differs from its design.");
                if (a.ThemeOverride > 0 && b.ThemeId != 0)
                    P2Contract.Require(b.ThemeId == a.ThemeOverride, path + ".bodies[" + i + "].themeId",
                        "The frozen theme differs from the designed theme.");
                b.ThemeOverride = a.ThemeOverride;
                b.Rotation = a.Rotation;
                b.IncludeVeins = a.IncludeVeins;
                b.ExcludeVeins = a.ExcludeVeins;
            }
        }

        internal static void HydrateDesignOverrides(P2Contract world, StarContract star)
        {
            if (world?.Edits?.For(star.Index + 1)?.Planets == null || star?.Bodies == null) return;
            VerifyDesign(world, star);
        }

        private static StarContract FromPlan(int starIndex, int starSeed, P2Profile profile, int galaxySeed, BodySpec[] plan)
        {
            bool natural = profile.PlanetaryLayout != null;
            int bodySeed = natural ? MixSeed(MixSeed(galaxySeed, starIndex, 913), starSeed, 914) : starSeed;
            var bodies = new BodyContract[plan.Length];
            for (int i = 0; i < plan.Length; i++)
            {
                BodySpec spec = plan[i];
                var body = new BodyContract
                {
                    Index = spec.Index,
                    IsMoon = spec.IsMoon,
                    Gas = spec.Gas,
                    Birth = spec.Birth,
                    PrimaryOrdinal = spec.PrimaryOrdinal,
                    MoonSlot = spec.MoonSlot,
                    OrbitIndex = spec.OrbitIndex,
                    ParentOrdinal = spec.ParentOrdinal,
                    ParentIndex = spec.ParentIndex,
                    Radius = spec.Gas ? 80 : natural ? (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.Rocky, spec.SizeSteps) : spec.TerrestrialRadius,
                    GasScale = natural && spec.Gas ? spec.SizeSteps * 5 : spec.GasScale,
                    InfoSeed = MixSeed(bodySeed, i, InfoSeedStream),
                    GenSeed = MixSeed(bodySeed, i, GenSeedStream),
                    ThemeOverride = spec.ThemeOverride,
                    Rotation = spec.Rotation,
                    IncludeVeins = spec.IncludeVeins,
                    ExcludeVeins = spec.ExcludeVeins
                };
                if (profile.UsesSizeMultipliers && !body.Gas)
                    ResolveSize(body, profile, PlanetSizeCategory.Rocky);
                bodies[i] = body;
            }
            return new StarContract { Index = starIndex, Seed = starSeed, Bodies = bodies };
        }

        /// <summary>Resolve final size only after native category selection; no theme or RNG is changed.</summary>
        public static void ResolveSize(BodyContract body, P2Profile profile, PlanetSizeCategory category)
        {
            if (body == null || profile == null || !profile.UsesSizeMultipliers)
                throw new TitanWorldsGenerationException("Size", "body", "the multiplier body/profile is missing.");
            bool giant = category == PlanetSizeCategory.GasGiant || category == PlanetSizeCategory.IceGiant;
            if (category == PlanetSizeCategory.Unknown || giant != body.Gas || (giant && (body.IsMoon || body.Birth)))
                throw new TitanWorldsGenerationException("Size", "body.sizeCategory", "the final native category differs from the body role.");
            int steps = giant ? profile.GiantSizeSteps : body.Birth || body.IsMoon ? 2 : profile.TerrestrialSizeSteps;
            if (body.Birth && profile.PlanetaryLayout?.UsesBirthSize == true)
            {
                // CreateStar encoded the planned BodySpec.SizeSteps in the rocky radius.
                if (!SizeChoices.TryGetHalfSteps(category, body.Radius, out steps) || steps != profile.PlanetaryLayout.BirthSizeSteps)
                    throw new TitanWorldsGenerationException("Size", "body.radius", "The planned birth radius differs from the selected size.");
            }
            else if (profile.PlanetaryLayout != null && !body.Birth && (!body.IsMoon || profile.PlanetaryLayout.RandomizeAllSizes))
            {
                double planned = giant ? body.GasScale * 80.0 : body.Radius;
                WeightedCount choices = giant ? profile.PlanetaryLayout.GiantSizes : profile.PlanetaryLayout.RockySizes;
                if (!SizeChoices.TryGetHalfSteps(category, planned, out steps) || !choices.Allows(steps))
                    throw new TitanWorldsGenerationException("Size", "body.radius", "The planned radius is outside the configured distribution.");
            }
            else if (profile.UsesVariedSurface && !giant && !body.Birth && !body.IsMoon)
            {
                if (!SizeChoices.TryGetHalfSteps(category, body.Radius, out int plannedSteps) || plannedSteps > steps)
                    throw new TitanWorldsGenerationException("Size", "body.radius", "The planned rocky radius is outside the selected size range.");
                steps = plannedSteps;
            }
            body.SizeCategory = category;
            body.ActualRadius = SizeChoices.EffectiveRadius(category, steps);
            body.Radius = giant ? 80 : (int)body.ActualRadius;
            body.GasScale = giant ? (int)(body.ActualRadius / 80.0) : 0;
        }

        /// <summary>
        /// Deterministic 32-bit integer mixer. It never returns int.MinValue and never
        /// returns zero, so it is always a usable vanilla random seed.
        /// </summary>
        public static int MixSeed(int starSeed, int index, int stream)
        {
            unchecked
            {
                uint h = (uint)starSeed * 0x9E3779B1u;
                h += (uint)index * 0x85EBCA77u;
                h += (uint)stream * 0xC2B2AE3Du;
                h ^= h >> 15;
                h *= 0x2C1B3C6Du;
                h ^= h >> 12;
                h *= 0x297A2D39u;
                h ^= h >> 15;
                int seed = (int)(h & 0x7FFFFFFFu);
                if (seed == 0) seed = 1;
                return seed;
            }
        }

        /// <summary>Expected planet id of the birth world for a layout contract.</summary>
        public static int BirthPlanetId(StarContract birthStar)
        {
            int index = P2Contract.BirthBodyIndex(birthStar);
            if (index < 0) throw new TitanWorldsGenerationException("Contract", "birth",
                "the birth star layout has no birth body.");
            return 101 + index;
        }    }
}


