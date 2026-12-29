using System;
using System.Collections.Generic;
using TitanWorlds.Api;
using TitanWorlds.Generation;
using TitanWorlds.Models;

namespace TitanWorlds.Validation
{
    /// <summary>
    /// Pure structural validation of one captured vanilla generation result. This is
    /// deliberately independent of Unity so it can be unit tested with synthetic
    /// descriptors. It does not repair anything: every failure names the exact data
    /// path so the caller can block the generation with a useful diagnostic.
    /// </summary>
    public static class GalaxyValidator
    {
        public const int MinimumAlgorithmVersion = 20200101;
        public const int MaximumAlgorithmVersion = 20591231;
        // Star ids start at one and id*100 must remain strictly below this bound (vanilla: SectorModel's 25600).
        public static int MaximumAstroIdExclusive => (StarCapacity.MaxStars + 1) * 100;
        public static int MaximumSupportedStars => (MaximumAstroIdExclusive - 1) / 100;
        public const int MaximumPlanetsPerStar = 99;  // planet ids encode the star in the hundreds
        public static int MaximumPlanets => MaximumSupportedStars * MaximumPlanetsPerStar;

        public static void Validate(GalaxySnapshot galaxy)
        {
            Validate(galaxy, null);
        }

        public static void Validate(GalaxySnapshot galaxy, P2Contract contract)
        {
            ValidateCore(galaxy);
            if (contract == null) return;
            contract.ValidateStructure();
            ValidateExpanded(galaxy, contract);
        }

        // Only for a detached snapshot from P2Runtime.FinishGeneration, which
        // has already validated this exact contract before releasing the galaxy.
        internal static void ValidatePreparedPreview(GalaxySnapshot galaxy, P2Contract contract)
        {
            ValidateCore(galaxy);
            ValidateExpanded(galaxy, contract);
        }

        private static void ValidateCore(GalaxySnapshot galaxy)
        {
            Require(galaxy != null, "galaxy", "generation returned no galaxy.");
            Require(galaxy.SchemaVersion == 1, "schemaVersion", "unsupported snapshot schema.");
            ValidateInput(galaxy.Input);
            GenerationInput input = galaxy.Input;

            Require(galaxy.StarCount > 0, "starCount", "generation returned no stars.");
            Require(galaxy.StarCount <= input.RequestedStarCount,
                "starCount", "actual star count exceeds the requested count.");
            Require(galaxy.StarCount <= MaximumSupportedStars,
                "starCount", "star count exceeds the vanilla astro-id capacity.");
            Require(galaxy.Stars != null && galaxy.Stars.Length == galaxy.StarCount,
                "stars", "star array length differs from the actual star count.");

            var planetIds = new HashSet<int>();
            var requestedThemes = input.RequestedThemeIds == null ? null : Set(input.RequestedThemeIds);
            var effectiveThemes = Set(input.EffectiveThemeIds);
            PlanetSnapshot birthPlanet = null;
            int totalPlanets = 0;

            for (int i = 0; i < galaxy.Stars.Length; i++)
            {
                StarSnapshot star = galaxy.Stars[i];
                string sp = "stars[" + i + "]";
                Require(star != null, sp, "null star slot.");
                Require(star.Id == i + 1 && star.Index == i, sp + ".id/index",
                    "star IDs and array indices must be contiguous.");
                Require(star.GalaxyBackReferenceValid, sp + ".galaxy",
                    "star.galaxy does not point at the generated galaxy.");
                Require(!string.IsNullOrEmpty(star.Type) && !string.IsNullOrEmpty(star.SpectralType),
                    sp + ".type", "star classification is missing.");
                Finite(star.X, sp + ".position.x");
                Finite(star.Y, sp + ".position.y");
                Finite(star.Z, sp + ".position.z");
                Positive(star.Mass, sp + ".mass");
                Finite(star.Lifetime, sp + ".lifetime");
                Finite(star.Age, sp + ".age");
                Finite(star.Temperature, sp + ".temperature");
                Finite(star.Luminosity, sp + ".luminosity");
                Positive(star.Radius, sp + ".radius");
                Finite(star.HabitableRadius, sp + ".habitableRadius");
                Finite(star.LightBalanceRadius, sp + ".lightBalanceRadius");
                Finite(star.DysonRadius, sp + ".dysonRadius");
                Positive(star.OrbitScaler, sp + ".orbitScaler");
                Finite(star.ResourceCoefficient, sp + ".resourceCoefficient");
                Finite(star.SafetyFactor, sp + ".safetyFactor");
                Require(star.InitialHiveCount >= 0 && star.MaxHiveCount >= 0, sp + ".hiveCounts",
                    "dark fog hive counts cannot be negative.");
                Require(star.Planets != null && star.Planets.Length == star.PlanetCount, sp + ".planets",
                    "planet array length differs from the recorded planet count.");
                Require(star.Planets.Length > 0, sp + ".planets", "a vanilla star must own at least one planet.");
                Require(star.Planets.Length <= MaximumPlanetsPerStar, sp + ".planets",
                    "planet count overlaps the next star's encoded id block.");

                Require(star.AstroPresent, sp + ".astro", "the star has no record in the galaxy astro buffer.");
                Require(star.AstroId > 0 && star.AstroId < MaximumAstroIdExclusive &&
                    star.AstroRecordId > 0 && star.AstroRecordId < MaximumAstroIdExclusive,
                    sp + ".astro.id", "star astro address exceeds a vanilla CPU/GPU buffer.");
                Require(star.AstroId == star.Id * 100, sp + ".astroId",
                    "the star astro address does not match its encoded id.");
                Require(star.AstroRecordId == star.Id * 100, sp + ".astro.id",
                    "the star astro record id does not match the encoded star id.");
                Require(star.AstroType == "Star", sp + ".astro.type", "the star astro record is not a star.");
                Require(star.AstroParentId == 0, sp + ".astro.parentId", "the star astro record must not have a parent.");
                Positive(star.AstroRadius, sp + ".astro.radius");

                Require(star.GraphNodePresent, sp + ".graphNode", "the star has no entry in the galaxy graph node array.");
                Require(star.GraphNodeIndex == i, sp + ".graphNode.index",
                    "the graph node index does not match the star index.");
                Finite(star.GraphNodeX, sp + ".graphNode.position.x");
                Finite(star.GraphNodeY, sp + ".graphNode.position.y");
                Finite(star.GraphNodeZ, sp + ".graphNode.position.z");
                Require(star.GraphNodeX == star.X && star.GraphNodeY == star.Y && star.GraphNodeZ == star.Z,
                    sp + ".graphNode.position", "the graph node position differs from the star position.");

                var mainNumbers = new HashSet<int>();
                var childNumbers = new HashSet<(int, int)>();
                for (int j = 0; j < star.Planets.Length; j++)
                {
                    PlanetSnapshot p = star.Planets[j];
                    totalPlanets++;
                    string pp = sp + ".planets[" + j + "]";
                    Require(p != null, pp, "null planet slot.");
                    long expectedId = (long)star.Id * 100L + j + 1L;
                    Require(p.Id > 0 && p.Id < MaximumAstroIdExclusive, pp, ".id",
                        "planet astro address exceeds a vanilla CPU/GPU buffer.");
                    Require(expectedId < MaximumAstroIdExclusive && p.Id == expectedId, pp, ".id",
                        "planet id must encode the host star and the contiguous array index.");
                    Require(p.Index == j, pp, ".index", "planet index must match its host array index.");
                    Require(planetIds.Add(p.Id), pp, ".id", "duplicate planet id.");
                    Require(p.HostStarId == star.Id, pp, ".hostStarId", "planet host differs from its containing star.");
                    Require(p.HostStarBackReferenceValid, pp, ".hostStar", "planet.star does not point at the containing star.");
                    Require(p.GalaxyBackReferenceValid, pp, ".galaxy", "planet.galaxy does not point at the generated galaxy.");
                    Require(p.Number > 0 && p.OrbitIndex > 0 && p.OrbitAround >= 0, pp, ".orbit",
                        "planet number/orbit index/orbit-around values are not usable.");

                    if (p.OrbitAround == 0)
                    {
                        Require(p.ParentPlanetId == 0, pp, ".parentPlanetId", "a primary planet must not have a moon parent.");
                        Require(p.ParentPlanetReferenceNull, pp, ".orbitAroundPlanet",
                            "a primary planet has a live moon-parent reference.");
                        Require(mainNumbers.Add(p.Number), pp, ".number", "duplicate primary planet number.");
                    }
                    else
                    {
                        int parentIndex = p.ParentPlanetId - star.Id * 100 - 1;
                        Require(parentIndex >= 0 && parentIndex < j, pp, ".parentPlanetId",
                            "moon parent must exist earlier in the same star's planet array.");
                        PlanetSnapshot parent = star.Planets[parentIndex];
                        Require(parent.OrbitAround == 0, pp, ".orbitAround",
                            "moon parent must itself be a primary planet.");
                        Require(parent.Number == p.OrbitAround, pp, ".orbitAround",
                            "moon orbitAround must equal the parent planet number.");
                        Require(parent.Id < p.Id, pp, ".parentPlanetId", "moon parent must precede the moon.");
                        Require(childNumbers.Add((p.ParentPlanetId, p.Number)), pp, ".number",
                            "duplicate moon number for the same parent planet.");
                        Require(!p.ParentPlanetReferenceNull, pp, ".orbitAroundPlanet",
                            "a moon has no live parent-planet reference.");
                        Require(p.ParentPlanetBackReferenceValid, pp, ".orbitAroundPlanet",
                            "moon parent is not the earlier primary-planet instance in its host star array.");
                    }

                    Require(p.ThemeResolvable, pp, ".theme", "planet theme is not present in the theme database.");
                    Require(p.Theme > 0, pp, ".theme", "planet theme id is not positive.");
                    if (requestedThemes != null)
                    {
                        Require(requestedThemes.Contains(p.Theme), pp, ".theme",
                            "planet theme is outside the saved generation theme set.");
                    }
                    else
                    {
                        Require(effectiveThemes.Contains(p.Theme), pp, ".theme",
                            "planet theme is outside the current LDB theme order used by the vanilla fallback.");
                    }
                    Require(!string.IsNullOrEmpty(p.Type), pp, ".type", "planet classification is missing.");
                    Positive(p.Radius, pp, ".radius");
                    Positive(p.Scale, pp, ".scale");
                    Positive(p.RealRadius, pp, ".realRadius");
                    Require(p.Precision > 0 && p.Segment > 0, pp, ".precision/segment",
                        "planet raw/grid dimensions must be positive.");
                    Positive(p.OrbitRadius, pp, ".orbitRadius");
                    Positive(p.OrbitalPeriod, pp, ".orbitalPeriod");
                    Finite(p.RotationPeriod, pp, ".rotationPeriod");
                    Require(p.RotationPeriod != 0, pp, ".rotationPeriod",
                        "rotation period cannot be zero; negative retrograde periods are valid.");
                    Finite(p.OrbitInclination, pp, ".orbitInclination");
                    Finite(p.OrbitLongitude, pp, ".orbitLongitude");
                    Finite(p.OrbitPhase, pp, ".orbitPhase");
                    Finite(p.Obliquity, pp, ".obliquity");
                    Finite(p.RotationPhase, pp, ".rotationPhase");
                    Positive(p.SunDistance, pp, ".sunDistance");
                    Finite(p.ModX, pp, ".modX");
                    Finite(p.ModY, pp, ".modY");
                    Finite(p.WindStrength, pp, ".windStrength");
                    Finite(p.Luminosity, pp, ".luminosity");
                    Finite(p.WaterHeight, pp, ".waterHeight");
                    Finite(p.GasTotalHeat, pp, ".gasTotalHeat");
                    ValidateGas(p, pp);

                    Require(p.AstroPresent, pp, ".astro", "the planet has no record in the galaxy astro buffer.");
                    Require(p.AstroRecordId > 0 && p.AstroRecordId < MaximumAstroIdExclusive,
                        pp, ".astro.id", "planet astro record exceeds a vanilla CPU/GPU buffer.");
                    Require(p.AstroRecordId == p.Id, pp, ".astro.id",
                        "the planet astro record id does not match the planet id.");
                    Require(p.AstroType == "Planet", pp, ".astro.type", "the planet astro record is not a planet.");
                    Require(p.AstroParentId == star.Id * 100, pp, ".astro.parentId",
                        "the planet astro parent must be its host star astro record.");
                    Positive(p.AstroRadius, pp, ".astro.radius");
                    Require(Math.Abs(p.AstroRadius - p.RealRadius) <= 1e-5 * Math.Max(1.0, Math.Abs(p.RealRadius)),
                        pp, ".astro.radius", "the planet astro radius differs from the planet real radius.");

                    if (p.Id == galaxy.BirthPlanetId)
                    {
                        birthPlanet = p;
                    }
                }
            }

            Require(totalPlanets <= MaximumPlanets, "planetCount", "total planet count exceeds the vanilla astro capacity.");
            Require(galaxy.BirthStarId >= 1 && galaxy.BirthStarId <= galaxy.StarCount,
                "birthStarId", "birth star is outside the generated star array.");
            StarSnapshot birthStar = galaxy.Stars[galaxy.BirthStarId - 1];
            Require(birthStar.Index == 0, "birthStarId", "vanilla chooses the birth star from stars[0].");
            Require(birthPlanet != null, "birthPlanetId", "the recorded birth planet is absent from the generated galaxy.");
            Require(birthPlanet.HostStarId == galaxy.BirthStarId, "birthPlanetId",
                "the birth planet does not belong to the birth star.");
        }

        /// <summary>
        /// Expanded-world checks are additional, never a relaxation of the vanilla rules
        /// above. Every generated body is compared to the frozen contract, so a
        /// reproducible-looking but different world (seed drift, layout drift, wrong
        /// size) is rejected before the save/runtime readers bind to it.
        /// </summary>
        private static void ValidateExpanded(GalaxySnapshot galaxy, P2Contract contract)
        {
            bool useSizeMultipliers = contract.UsesSizeMultipliers;
            bool usesBirthSize = P2Profile.IsBirthSizeGenerator(contract.GeneratorVersion);
            Require(galaxy.StarCount == contract.Stars.Length, "p2.starCount",
                "the regenerated star count does not match the frozen contract.");
            int total = 0;
            for (int i = 0; i < galaxy.Stars.Length; i++)
            {
                StarSnapshot star = galaxy.Stars[i];
                StarContract sc = contract.Stars[i];
                string sp = "p2.stars[" + i + "]";
                if (useSizeMultipliers && contract.Edits?.For(star.Id)?.Planets != null)
                    ContractFactory.HydrateDesignOverrides(contract, sc);
                Require(star.Seed == sc.Seed, sp + ".seed", "regenerated star seed differs from the contract.");
                Require(star.Planets.Length == sc.Bodies.Length, sp + ".bodies",
                    "regenerated body count differs from the contract.");
                bool defersInnerMoons = i == 0 && contract.LayoutFor(i).DefersInnerMoons;
                double previousSunDistance = -1;
                for (int j = 0; j < sc.Bodies.Length; j++)
                {
                    PlanetSnapshot p = star.Planets[j];
                    BodyContract body = sc.Bodies[j];
                    string pp = sp + ".bodies[" + j + "]";
                    total++;
                    Require(p.InfoSeed == body.InfoSeed && p.Seed == body.GenSeed, pp, ".seeds",
                        "regenerated body seeds differ from the contract.");
                    Require(p.Index == body.Index && p.Id == star.Id * 100 + j + 1, pp, ".id",
                        "regenerated body identity differs from the contract.");
                    Require(p.OrbitIndex == body.OrbitIndex, pp, ".orbitIndex",
                        "regenerated main/moon orbit index differs from the contract.");
                    if (body.IsMoon)
                    {
                        Require(p.OrbitAround == body.ParentOrdinal && p.Number == body.MoonSlot, pp, ".parent",
                            "regenerated moon parent/slot differs from the contract.");
                        Require(p.ParentPlanetId == star.Id * 100 + body.ParentIndex + 1, pp, ".parentPlanetId",
                            "regenerated moon parent identity differs from the contract.");
                    }
                    else
                    {
                        Require(p.OrbitAround == 0 && p.Number == body.PrimaryOrdinal, pp, ".number",
                            "regenerated primary ordinal differs from the contract.");
                    }
                    if (useSizeMultipliers)
                    {
                        Require(p.Theme == body.ThemeId, pp, ".theme", "the regenerated theme differs from the frozen theme.");
                        if (contract.UsesAstrophysicalRules)
                            Require(p.WindStrength == body.Surface.WindStrength, pp, ".windStrength",
                                "the regenerated wind strength differs from the frozen surface contract.");
                        Require(SizeChoices.Classify(p.Type, p.GasItems) == body.SizeCategory, pp, ".sizeCategory",
                            "the regenerated size category differs from the frozen category.");
                        Require(p.RealRadius == body.ActualRadius, pp, ".realRadius",
                            "the regenerated effective radius differs from the frozen radius.");
                        Require(p.OrbitRadius == body.OrbitRadiusAu && p.OrbitalPeriod == body.OrbitalPeriodSeconds,
                            pp, ".orbit", "the regenerated orbit differs from the frozen radius or period.");
                        if (body.Rotation != BodyRotationChoice.Auto)
                        {
                            StarmapSingularityFlags rotFlags = StarmapFinderEngine.TryParseSingularityFlags(p.Singularity) &
                                ~StarmapSingularityFlags.MultipleSatellites;
                            double year = body.IsMoon ? star.Planets[body.ParentIndex].OrbitalPeriod : p.OrbitalPeriod;
                            switch (body.Rotation)
                            {
                                case BodyRotationChoice.Normal:
                                    Require(rotFlags == StarmapSingularityFlags.None && p.RotationPeriod > 0, pp, ".rotation",
                                        "normal rotation must have no rotation singularity flags and a positive period.");
                                    break;
                                case BodyRotationChoice.TidalLocked:
                                    Require(rotFlags == StarmapSingularityFlags.TidalLocked1To1 &&
                                        Math.Abs(p.RotationPeriod - year) <= 1e-6 * Math.Max(1.0, year), pp, ".rotation",
                                        "1:1 tidal lock must match the host solar year.");
                                    break;
                                case BodyRotationChoice.TidalLocked2:
                                    Require(rotFlags == StarmapSingularityFlags.TidalLocked2 &&
                                        Math.Abs(p.RotationPeriod - year * 0.5) <= 1e-6 * Math.Max(1.0, year * 0.5), pp, ".rotation",
                                        "1:2 orbital resonance must match half the host solar year.");
                                    break;
                                case BodyRotationChoice.TidalLocked4:
                                    Require(rotFlags == StarmapSingularityFlags.TidalLocked4 &&
                                        Math.Abs(p.RotationPeriod - year * 0.25) <= 1e-6 * Math.Max(1.0, year * 0.25), pp, ".rotation",
                                        "1:4 orbital resonance must match a quarter of the host solar year.");
                                    break;
                                case BodyRotationChoice.LaySide:
                                    Require(rotFlags == StarmapSingularityFlags.LaySide &&
                                        Math.Abs(p.Obliquity) >= 70.0 && p.RotationPeriod > 0, pp, ".rotation",
                                        "horizontal rotation must set LaySide with at least 70° obliquity and a positive period.");
                                    break;
                                case BodyRotationChoice.ClockwiseRotate:
                                    Require(rotFlags == StarmapSingularityFlags.ClockwiseRotate && p.RotationPeriod < 0, pp, ".rotation",
                                        "retrograde rotation must set ClockwiseRotate and a negative period.");
                                    break;
                            }
                        }
                    }
                    if (body.Gas)
                    {
                        Require(p.Type == "Gas", pp, ".type", "a contracted gas giant is not a gas planet.");
                        Require(Math.Abs(p.Radius - 80.0) < 1e-4, pp, ".radius",
                            "gas-giant base radius differs from the audited 80.");
                        Require(Math.Abs(p.Scale - body.GasScale) < 1e-6, pp, ".scale",
                            "gas-giant effective scale differs from the contract.");
                        Require(p.Precision == 64 && p.Segment == 2, pp, ".precision/segment",
                            "gas-giant sampling differs from the audited combination.");
                    }
                    else
                    {
                        Require(p.Type != "Gas", pp, ".type", "a contracted terrestrial body is a gas planet.");
                        Require(Math.Abs(p.RealRadius - body.Radius) <= 1e-3 * Math.Max(1.0, body.Radius),
                            pp, ".realRadius", "terrestrial effective radius differs from the contract.");
                        int samplingRadius = contract.UsesGenOneTerrain ? body.Radius : 200;
                        Require(Math.Abs(p.Radius - samplingRadius) < 1e-4 &&
                            Math.Abs(p.Scale - body.Radius / (double)samplingRadius) < 1e-6,
                            pp, ".radius/scale", "the terrestrial radius/scale differs from the contracted base grid.");
                        Require(p.Precision == samplingRadius && p.Segment == 5, pp, ".precision/segment",
                            "the terrestrial precision and segment differ from the contracted sampling.");
                    }
                    if (defersInnerMoons && body.IsMoon && body.ParentOrdinal == 1)
                    {
                        // The varied layout emits these moons after the giant's
                        // birth-moon block so the first slot-one moon is the birth.
                        Require(p.SunDistance == star.Planets[body.ParentIndex].SunDistance, pp, ".sunDistance",
                            "the deferred inner moon must keep its parent's heliocentric distance.");
                    }
                    else
                    {
                        Require(p.SunDistance >= previousSunDistance - 1e-6, pp, ".sunDistance",
                            "planet order breaks the StarData.systemRadius last-body assumption.");
                        previousSunDistance = p.SunDistance;
                    }
                    if (body.Birth)
                    {
                        Require(p.Id == contract.BirthPlanetId, pp, ".birth",
                            "the regenerated birth planet id differs from the contract.");
                        double birthRadius = usesBirthSize ? body.ActualRadius : SizeChoices.RockyBaselineRadius;
                        Require(Math.Abs(p.RealRadius - birthRadius) < 1e-4, pp, ".birth.radius",
                            "the birth world's effective radius differs from the contracted birth size.");
                    }
                }
                if (defersInnerMoons)
                    Require(star.Planets[star.Planets.Length - 1].SunDistance >= previousSunDistance - 1e-6,
                        sp + ".bodies[" + (star.Planets.Length - 1) + "].sunDistance",
                        "the last body must still represent the outer StarData.systemRadius.");
            }
            Require(total == contract.TotalBodies, "p2.bodies",
                "the total regenerated body count differs from the frozen contract.");
            Require(galaxy.BirthPlanetId == contract.BirthPlanetId, "p2.birthPlanetId",
                "the vanilla birth-planet selection differs from the frozen contract.");
        }

        private static void ValidateInput(GenerationInput input)
        {
            Require(input != null, "input", "generation input snapshot is missing.");
            Require(input.AlgorithmVersion >= MinimumAlgorithmVersion && input.AlgorithmVersion <= MaximumAlgorithmVersion,
                "input.algorithmVersion", "generation algorithm version is outside the vanilla accepted range.");
            Require(input.Seed != int.MinValue, "input.seed",
                "int.MinValue cannot be negated by the vanilla random generator.");
            Require(input.RequestedStarCount > 0 && input.RequestedStarCount <= MaximumSupportedStars,
                "input.requestedStarCount", "requested star count is outside the vanilla astro-id capacity.");
            Finite(input.ResourceMultiplier, "input.resourceMultiplier");
            Require(input.ResourceMultiplier > 0, "input.resourceMultiplier", "resource multiplier must be positive.");
            Require(input.CreationVersion != null, "input.creationVersion", "creation version is missing.");
            Require(input.EffectiveThemeIds != null && input.EffectiveThemeIds.Length > 0,
                "input.effectiveThemeIds", "the current LDB theme order is empty.");
            var effective = Set(input.EffectiveThemeIds);
            Require(effective.Count == input.EffectiveThemeIds.Length, "input.effectiveThemeIds",
                "the current LDB theme order contains duplicate ids.");
            foreach (int id in input.EffectiveThemeIds)
            {
                Require(id > 0, "input.effectiveThemeIds", "theme ids must be positive.");
            }
            if (input.RequestedThemeIds != null)
            {
                Require(input.RequestedThemeIds.Length > 0, "input.requestedThemeIds",
                    "a saved theme set cannot be empty; vanilla would generate no theme candidates.");
                foreach (int id in input.RequestedThemeIds)
                {
                    Require(id > 0, "input.requestedThemeIds", "saved theme ids must be positive.");
                    Require(effective.Contains(id), "input.requestedThemeIds",
                        "saved theme id is not present in the current theme database.");
                }
            }
            ValidateCombat(input.Combat, "Validation", "value must be finite.");
        }

        internal static void ValidateCombat(CombatSnapshot combat, string stage, string reason)
        {
            if (combat == null) return;
            CheckFinite(combat.Aggressiveness, stage, "input.combat.aggressiveness", reason);
            CheckFinite(combat.InitialLevel, stage, "input.combat.initialLevel", reason);
            CheckFinite(combat.InitialGrowth, stage, "input.combat.initialGrowth", reason);
            CheckFinite(combat.InitialColonize, stage, "input.combat.initialColonize", reason);
            CheckFinite(combat.MaxDensity, stage, "input.combat.maxDensity", reason);
            CheckFinite(combat.GrowthSpeedFactor, stage, "input.combat.growthSpeedFactor", reason);
            CheckFinite(combat.PowerThreatFactor, stage, "input.combat.powerThreatFactor", reason);
            CheckFinite(combat.BattleThreatFactor, stage, "input.combat.battleThreatFactor", reason);
            CheckFinite(combat.BattleExpFactor, stage, "input.combat.battleExpFactor", reason);
        }

        private static void CheckFinite(double value, string stage, string path, string reason)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new TitanWorldsGenerationException(stage, path, reason);
        }

        private static void ValidateGas(PlanetSnapshot p, string path)
        {
            if (p.GasItems == null && p.GasSpeeds == null && p.GasHeatValues == null)
            {
                return;
            }
            Require(p.GasItems != null && p.GasSpeeds != null && p.GasHeatValues != null,
                path + ".gas", "gas item/speed/heat arrays must either all exist or all be absent.");
            Require(p.GasItems.Length == p.GasSpeeds.Length && p.GasItems.Length == p.GasHeatValues.Length,
                path + ".gas", "gas item/speed/heat arrays differ in length.");
            var items = new HashSet<int>();
            for (int i = 0; i < p.GasItems.Length; i++)
            {
                Require(p.GasItems[i] > 0 && items.Add(p.GasItems[i]), path + ".gasItems",
                    "gas item ids must be positive and unique.");
                Finite(p.GasSpeeds[i], path + ".gasSpeeds[" + i + "]");
                Finite(p.GasHeatValues[i], path + ".gasHeatValues[" + i + "]");
                Require(p.GasSpeeds[i] >= 0 && p.GasHeatValues[i] >= 0, path + ".gas",
                    "gas speed and heat values cannot be negative.");
            }
        }

        private static HashSet<int> Set(int[] values)
        {
            var set = new HashSet<int>();
            if (values != null)
            {
                foreach (int value in values)
                {
                    set.Add(value);
                }
            }
            return set;
        }

        // A dense preview checks over 100,000 body fields. Construct a full
        // diagnostic path only on failure, including for finite/positive checks.
        private static void Require(bool condition, string path, string field, string reason)
        {
            if (!condition) throw new TitanWorldsGenerationException("Validation", path + field, reason);
        }

        private static void Require(bool condition, string path, string reason)
        {
            if (!condition)
            {
                throw new TitanWorldsGenerationException("Validation", path, reason);
            }
        }

        private static void Positive(double value, string path, string field = null)
        {
            Finite(value, path, field);
            Require(value > 0, path, field, "value must be positive.");
        }

        private static void Finite(double value, string path, string field = null)
        {
            Require(!double.IsNaN(value) && !double.IsInfinity(value), path, field, "value must be finite.");
        }
    }
}

