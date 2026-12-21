using System;
using System.Reflection;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Builds one expanded star system from the frozen contract. It uses the original
    /// PlanetGen.CreatePlanet for every body, so identity, theme, orbit, rotation,
    /// luminosity and astro records keep their vanilla semantics. The surrounding
    /// system tables (asteroid belts and Dark Fog hive orbits) are rebuilt here with
    /// explicit, deterministic rules instead of being inherited from the vanilla
    /// planet-count branches.
    /// </summary>
    internal static class ExpandedSystemGenerator
    {
        internal static void Build(GalaxyData galaxy, StarData star, GameDesc gameDesc, StarContract contract,
            P2Contract world, bool restoring, CentralMultiStarContract central = null)
        {
            if (central?.IsWide != true)
            {
                if (central?.WideFallbackReason != null && !restoring) LogCompact(star, central.WideFallbackReason);
                BuildHost(galaxy, star, gameDesc, contract, world, restoring, central);
                return;
            }
            if (restoring)
            {
                bool frozenWide = world.Galactic?.ForHost(star.id).Central?.IsWide == true;
                if (!frozenWide) central.FallBackToCompact("frozen compact");
                BuildHost(galaxy, star, gameDesc, contract, world, restoring, central);
                return;
            }

            // A wide system whose planets do not fit stays compact: undo the attempt and build it again.
            HostState before = HostState.Capture(star, contract);
            try
            {
                BuildHost(galaxy, star, gameDesc, contract, world, restoring, central);
                return;
            }
            catch (WideDoesNotFit error)
            {
                before.Restore(star, contract);
                central.FallBackToCompact(error.Message);
                LogCompact(star, error.Message);
            }
            BuildHost(galaxy, star, gameDesc, contract, world, restoring, central);
        }

        private static void LogCompact(StarData star, string reason) =>
            TitanWorldsPlugin.SafeLogInfo("TW_WIDE_COMPACT host=" + star.id + " reason=" + reason);

        private sealed class WideDoesNotFit : Exception
        {
            internal WideDoesNotFit(string message) : base(message) { }
        }

        // What BuildHost writes outside the planets it creates, and the galaxy's ocean-world count: the native planet
        // factory raises it, and later systems' planets depend on it.
        internal sealed class HostState
        {
            private static readonly FieldInfo[] BodyFields =
                typeof(BodyContract).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            private BodyContract[] _bodies;
            private CombatHiveOrbit[] _hiveOrbits;
            private AstroOrbitData[] _hiveAstroOrbits;
            private PlanetData[] _planets;
            private int _planetCount, _initialHives, _maxHives, _habitableCount;

            internal static HostState Capture(StarData star, StarContract contract)
            {
                var state = new HostState
                {
                    _bodies = Array.ConvertAll(contract.Bodies, body => Copy(body, new BodyContract())),
                    _hiveOrbits = contract.HiveOrbits, _hiveAstroOrbits = star.hiveAstroOrbits,
                    _planets = star.planets, _planetCount = star.planetCount,
                    _initialHives = star.initialHiveCount, _maxHives = star.maxHiveCount,
                    _habitableCount = star.galaxy.habitableCount
                };
                return state;
            }

            internal void Restore(StarData star, StarContract contract)
            {
                for (int i = 0; i < _bodies.Length; i++) Copy(_bodies[i], contract.Bodies[i]);
                contract.HiveOrbits = _hiveOrbits;
                star.hiveAstroOrbits = _hiveAstroOrbits;
                star.planets = _planets;
                star.planetCount = _planetCount;
                star.initialHiveCount = _initialHives;
                star.maxHiveCount = _maxHives;
                star.galaxy.habitableCount = _habitableCount;
            }

            private static BodyContract Copy(BodyContract from, BodyContract to)
            {
                foreach (FieldInfo field in BodyFields) field.SetValue(to, field.GetValue(from));
                return to;
            }
        }

        private static void BuildHost(GalaxyData galaxy, StarData star, GameDesc gameDesc, StarContract contract,
            P2Contract world, bool restoring, CentralMultiStarContract central)
        {
            bool wide = central?.IsWide == true;
            if (contract == null) throw new TitanWorlds.Validation.TitanWorldsGenerationException(
                "Generation", "stars[" + star.index + "]", "expanded star contract is missing.");
            if (star.seed != contract.Seed)
                throw new TitanWorlds.Validation.TitanWorldsGenerationException("Generation",
                    "stars[" + star.index + "].seed", "regenerated star seed differs from the frozen contract.");
            int count = contract.Bodies.Length;
            int maximumBodies = world.UsesNaturalLayout ? PlanetaryLayout.MaximumBodies : P2Profile.MaximumBodies;
            if (count <= 0 || count > maximumBodies)
                throw new TitanWorlds.Validation.TitanWorldsGenerationException("Generation",
                    "stars[" + star.index + "].bodies", "body count is outside the contract range.");
            star.planetCount = count;
            star.planets = new PlanetData[count];
            int[] themeIds = gameDesc.savedThemeIds;
            bool useSizeMultipliers = world.UsesSizeMultipliers;
            bool preserveGenOneTerrain = restoring && world.UsesGenOneTerrain;
            P2Profile layout = world.LayoutFor(star.index);
            StellarEvolution evolution = world.UsesAstrophysicalRules
                ? StellarEvolutionRules.ForHost(star.type, central) : StellarEvolution.None;
            for (int i = 0; i < count; i++)
            {
                BodyContract body = contract.Bodies[i];
                if (body == null || body.Index != i)
                    throw new TitanWorlds.Validation.TitanWorldsGenerationException("Generation",
                        "stars[" + star.index + "].bodies[" + i + "]", "body contract is missing or out of order.");
                int orbitAround = body.IsMoon ? body.ParentOrdinal : 0;
                int number = body.IsMoon ? body.MoonSlot : body.PrimaryOrdinal;
                PlanetData planet = world.UsesAstrophysicalRules || world.UsesNaturalLayout
                    ? AstrophysicalThemePatches.CreatePlanet(galaxy, star, gameDesc, themeIds, body, restoring, evolution,
                        world.UsesNaturalLayout, world.UsesAstrophysicalRules)
                    : PlanetGen.CreatePlanet(galaxy, star, gameDesc, themeIds,
                        i, orbitAround, body.OrbitIndex, number, body.Gas, body.InfoSeed, body.GenSeed);
                if (planet == null)
                    throw new TitanWorlds.Validation.TitanWorldsGenerationException("Generation",
                        "stars[" + star.index + "].bodies[" + i + "]", "the vanilla planet factory returned no planet.");

                // CreatePlanet has already selected the theme and resources. Sizing
                // here consumes no additional random numbers. Set the parent's size
                // before native CreatePlanet constructs any of its moons.
                if (useSizeMultipliers) ResolveSize(star, planet, body, layout, restoring);
                SizePatches.ApplyExpandedPlanetSize(planet, body, useSizeMultipliers, preserveGenOneTerrain);
                if (world.UsesAstrophysicalRules)
                {
                    if (!restoring) body.Surface = AstrophysicalThemeRules.FreezeSurface(body, planet.windStrength);
                    planet.windStrength = body.Surface.WindStrength;
                    ScaledTerrainReliefPatches.Register(planet, body.Surface, screenVeins: world.UsesUndampedVeinScreening);
                }
                if (world.UsesRefinedSurface && body.SizeCategory == PlanetSizeCategory.Rocky &&
                    (!body.IsMoon || layout.PlanetaryLayout?.RandomizeAllSizes == true) &&
                    body.ActualRadius > SizeChoices.RockyBaselineRadius)
                {
                    RockyBuildGridPatches.Register(planet, allowMoon: body.IsMoon);
                    ScaledVeinClusters.Register(planet, world.UsesAreaVeins);
                }
                star.planets[i] = planet;
            }

            // A wide system settles first: PrepareHost registers its planets, so it waits for the fit check.
            if (world.UsesAstrophysicalRules && !wide)
                CompanionRareVeinEnricher.PrepareHost(star, contract, world, evolution, restoring);

            if (useSizeMultipliers)
            {
                double stellarBoundary = central == null ? star.physicsRadius :
                    central.PlanetaryBoundaryAu * SizeOrbitPlanner.UnitsPerAu;
                double outerLimit = world.UsesNaturalLayout
                    ? PlanetaryOuterLimit(galaxy, star, world.UsesCombatLayout && !wide) : double.PositiveInfinity;
                try
                {
                    SettleOrbits(star, stellarBoundary, contract.Bodies, restoring, outerLimit);
                }
                catch (TitanWorldsGenerationException error) when (wide && !restoring && error.Stage == "Orbit clearance")
                {
                    throw new WideDoesNotFit(error.Reason);
                }
            }
            if (wide)
            {
                double reach = EnvelopeAu(central.StellarEdgeAu, contract.Bodies);
                if (!restoring && !FitsEnvelope(reach))
                    throw new WideDoesNotFit(FormattableString.Invariant(
                        $"The planets reach {reach:F3} AU; the envelope allows {CombatHiveOrbitPlanner.NativeLocalReachAu:F3} AU."));
                if (world.UsesAstrophysicalRules)
                    CompanionRareVeinEnricher.PrepareHost(star, contract, world, evolution, restoring);
            }

            // P2 does not generate vanilla asteroid belts for expanded systems: the
            // vanilla belt indices are chosen from the pre-expansion main-orbit range
            // and would either overlap new planets or require another unvalidated table.
            star.asterBelt1OrbitIndex = 0f;
            star.asterBelt2OrbitIndex = 0f;
            star.asterBelt1Radius = 0f;
            star.asterBelt2Radius = 0f;

            if (world.UsesCombatLayout)
                BuildCombatHiveOrbits(galaxy, star, contract, central, world.Input.Seed, restoring);
            else BuildHiveOrbits(star, gameDesc);
            // Each sun gets its own hives from the sun provider; the host keeps the slots only for the contract.
            if (wide)
            {
                star.initialHiveCount = 0;
                star.maxHiveCount = 0;
            }
        }

        /// <summary>Largest distance from the barycentre that stars or bodies reach, as the 45 AU check measures it.</summary>
        internal static double EnvelopeAu(double stellarEdgeAu, BodyContract[] bodies)
        {
            double reach = stellarEdgeAu;
            foreach (BodyContract body in bodies)
            {
                double parent = body.IsMoon ? bodies[body.ParentIndex].OrbitRadiusAu : 0;
                reach = Math.Max(reach, parent + body.OrbitRadiusAu + body.ActualRadius / SizeOrbitPlanner.UnitsPerAu);
            }
            return reach;
        }

        internal static bool FitsEnvelope(double reachAu) =>
            reachAu + SizeOrbitPlanner.SurfaceGap / SizeOrbitPlanner.UnitsPerAu < CombatHiveOrbitPlanner.NativeLocalReachAu;

        private static void ResolveSize(StarData star, PlanetData planet, BodyContract body, P2Profile layout,
            bool restoring)
        {
            string path = $"star {star.id}, planet {planet.id}, theme {planet.theme}";
            bool gas = planet.type == EPlanetType.Gas;
            if (gas != body.Gas)
                throw new TitanWorldsGenerationException("Size", path,
                    "The native theme selection did not return the required planet type. Try another seed or theme set.");
            PlanetSizeCategory category = SizeChoices.Classify(gas, planet.gasItems);
            if (restoring)
            {
                if (body.SizeCategory != category || body.ThemeId != planet.theme)
                    throw new TitanWorldsGenerationException("Persistence", path,
                        "The native theme or its size category differs from the frozen contract.");
                return;
            }
            ContractFactory.ResolveSize(body, layout, category);
            body.ThemeId = planet.theme;
        }

        private static double PlanetaryOuterLimit(GalaxyData galaxy, StarData star, bool combat)
        {
            double maximum = CombatHiveOrbitPlanner.NativeLocalReachAu;
            foreach (StarData other in galaxy.stars)
                if (!ReferenceEquals(star, other))
                    maximum = Math.Min(maximum, CenterDistanceAu(star, other) * 0.5);

            // Keep enough room for eight rings beyond the latest possible
            // planet, even when none of the gaps between planets admit a hive.
            double reserve = combat ? CombatHiveOrbitPlanner.OuterPlanetReserveAu :
                CombatHiveOrbitPlanner.TransitGapAu + CombatHiveOrbitPlanner.RoundingAu;
            return (maximum - reserve) * SizeOrbitPlanner.UnitsPerAu;
        }

        private static void SettleOrbits(StarData star, double stellarBoundary, BodyContract[] contract, bool restoring,
            double outerLimit)
        {
            var inputs = new SizeOrbitBody[contract.Length];
            var originalPeriods = new double[contract.Length];
            for (int i = 0; i < contract.Length; i++)
            {
                BodyContract body = contract[i];
                PlanetData planet = star.planets[i];
                float orbitAu = restoring ? (float)body.OrbitRadiusAu : planet.orbitRadius;
                if (restoring && orbitAu != body.OrbitRadiusAu)
                    throw new TitanWorldsGenerationException("Persistence", $"star {star.id}, planet {planet.id}",
                        "The frozen orbit radius is not representable by the native planet record.");
                inputs[i] = new SizeOrbitBody(planet.id, body.IsMoon ? body.ParentIndex : -1, planet.realRadius, orbitAu);
                originalPeriods[i] = planet.orbitalPeriod;
            }

            float[] radiiAu = SizeOrbitPlanner.Settle(star.id, stellarBoundary, inputs, restoring, outerLimit);
            for (int i = 0; i < contract.Length; i++)
            {
                BodyContract body = contract[i];
                PlanetData planet = star.planets[i];
                int yearIndex = body.IsMoon ? body.ParentIndex : i;
                float sourceRadius = planet.orbitRadius;
                float newRadius = radiiAu[i];
                planet.orbitRadius = newRadius;
                if (restoring)
                {
                    planet.orbitalPeriod = body.OrbitalPeriodSeconds;
                }
                else
                {
                    if (newRadius != sourceRadius)
                        planet.orbitalPeriod *= Math.Pow((double)newRadius / sourceRadius, 1.5);
                    body.OrbitRadiusAu = newRadius;
                    body.OrbitalPeriodSeconds = planet.orbitalPeriod;
                }

                PlanetData yearPlanet = star.planets[yearIndex];
                double sourceYear = originalPeriods[yearIndex];
                if (sourceYear != yearPlanet.orbitalPeriod)
                    planet.rotationPeriod = ResizeRotation(planet, sourceYear, yearPlanet.orbitalPeriod, sourceRadius);
                if (planet.sunDistance != yearPlanet.orbitRadius)
                {
                    planet.sunDistance = yearPlanet.orbitRadius;
                    // Same insolation formula as PlanetGen.CreatePlanet.
                    float luminosity = Mathf.Pow(star.lightBalanceRadius / (planet.sunDistance + 0.01f), 0.6f);
                    if (luminosity > 1f)
                        for (int step = 0; step < 3; step++) luminosity = Mathf.Log(luminosity) + 1f;
                    planet.luminosity = Mathf.Round(luminosity * 100f) / 100f;
                }
            }
        }

        private static double ResizeRotation(PlanetData planet, double sourceYear, double newYear, float sourceRadius)
        {
            if ((planet.singularity & EPlanetSingularity.TidalLocked) != 0) return newYear;
            if ((planet.singularity & EPlanetSingularity.TidalLocked2) != 0) return newYear * 0.5;
            if ((planet.singularity & EPlanetSingularity.TidalLocked4) != 0) return newYear * 0.25;

            // Undo the native synodic term, adjust the intrinsic primary spin for
            // the new radius, then reapply the star-centred year. Retrograde signs
            // were applied after the original synodic term.
            double inverseSpin = 1.0 / Math.Abs(planet.rotationPeriod) - 1.0 / sourceYear;
            if (planet.orbitAround == 0) inverseSpin /= Math.Pow((double)planet.orbitRadius / sourceRadius, 0.25);
            return Math.Sign(planet.rotationPeriod) / (inverseSpin + 1.0 / newYear);
        }

        private static void BuildCombatHiveOrbits(GalaxyData galaxy, StarData star, StarContract contract,
            CentralMultiStarContract central, int galaxySeed, bool restoring)
        {
            double boundary = CombatHiveOrbitPlanner.NativeLocalReachAu;
            for (int i = 0; i < galaxy.starCount; i++)
            {
                StarData other = galaxy.stars[i];
                if (!ReferenceEquals(star, other))
                    boundary = Math.Min(boundary, CenterDistanceAu(star, other) * 0.5);
            }
            // A wide host has no hives of its own, so nothing occupies its slots.
            CombatRadialBand[] bands = central?.IsWide == true ? Array.Empty<CombatRadialBand>() : CombatBands(star, central);
            CombatHiveOrbit[] plan = CombatHiveOrbitPlanner.Plan(star.id, galaxySeed, star.seed,
                central?.TotalMass ?? star.mass, star.orbitScaler, boundary, bands, StarGen.hiveOrbitRadius);
            if (restoring)
            {
                CombatHiveOrbitPlanner.ValidateFrozen(star.id, contract.HiveOrbits);
                for (int i = 0; i < plan.Length; i++)
                    if (!plan[i].Matches(contract.HiveOrbits[i]))
                        throw CombatHiveOrbitPlanner.Invalid(star.id, i,
                            "The regenerated orbit differs from the frozen combat contract.");
                plan = contract.HiveOrbits;
            }
            else contract.HiveOrbits = plan;

            star.hiveAstroOrbits = new AstroOrbitData[CombatHiveOrbitPlanner.SlotCount];
            for (int i = 0; i < plan.Length; i++)
            {
                CombatHiveOrbit slot = plan[i];
                star.hiveAstroOrbits[i] = CreateHiveOrbit(slot.RadiusAu, slot.InclinationDegrees,
                    slot.LongitudeDegrees, slot.PhaseDegrees, slot.PeriodSeconds);
            }
        }

        /// <summary>Check actual finished foreign envelopes once every group and planet is available.</summary>
        internal static void ValidateCombatNeighbors(GalaxyData galaxy, P2Contract world)
        {
            if (!world.UsesCombatLayout) return;
            var outer = new CombatRadialBand[galaxy.starCount];
            var wide = new bool[galaxy.starCount];
            for (int i = 0; i < outer.Length; i++)
            {
                StarData host = galaxy.stars[i];
                CentralMultiStarRuntime.TryGet(host, out CentralMultiStarSystem group);
                wide[i] = group?.Contract.IsWide == true;
                CombatRadialBand[] occupied = CombatBands(host, group?.Contract);
                outer[i] = occupied[0];
                foreach (CombatRadialBand band in occupied)
                    if (band.OuterAu > outer[i].OuterAu) outer[i] = band;
            }
            for (int i = 0; i < outer.Length; i++)
            {
                StarData host = galaxy.stars[i];
                int last = CombatHiveOrbitPlanner.SlotCount - 1;
                double hiveRadius = wide[i] ? 0 : host.hiveAstroOrbits[last].orbitRadius;
                for (int j = 0; j < outer.Length; j++)
                {
                    if (i == j) continue;
                    StarData neighbor = galaxy.stars[j];
                    double distance = CenterDistanceAu(host, neighbor);
                    double foreignHive = wide[j] ? 0
                        : neighbor.hiveAstroOrbits[last].orbitRadius + CombatHiveOrbitPlanner.HiveReserveAu;
                    double occupied = Math.Max(outer[j].OuterAu, foreignHive);
                    double available = distance - hiveRadius - occupied;
                    if (available < CombatHiveOrbitPlanner.BodyClearanceAu)
                    {
                        string conflict = occupied == foreignHive ? $"host {neighbor.id}'s outer hive slot" : $"astro {outer[j].AstroId}";
                        throw CombatHiveOrbitPlanner.Invalid(host.id, last, FormattableString.Invariant(
                            $"The settled orbit and {conflict} need {CombatHiveOrbitPlanner.BodyClearanceAu:F4} AU, but have {available:F4} AU. Reduce the occupied extent or change the seed."));
                    }
                }
            }
        }

        private static double CenterDistanceAu(StarData first, StarData second) =>
            (first.uPosition - second.uPosition).magnitude / SizeOrbitPlanner.UnitsPerAu;

        internal static CombatRadialBand[] CombatBands(StarData host, CentralMultiStarContract central)
        {
            var extent = new double[host.planetCount];
            var owner = new int[host.planetCount];
            int primaryCount = 0;
            for (int i = 0; i < host.planetCount; i++)
            {
                PlanetData planet = host.planets[i];
                double surface = planet.realRadius / SizeOrbitPlanner.UnitsPerAu;
                PlanetData parent = planet.orbitAroundPlanet;
                if (parent == null)
                {
                    extent[i] = surface;
                    owner[i] = planet.astroId;
                    primaryCount++;
                }
                else if (planet.orbitRadius + surface > extent[parent.index])
                {
                    extent[parent.index] = planet.orbitRadius + surface;
                    owner[parent.index] = planet.astroId;
                }
            }
            double stellar = central?.StellarEdgeAu ??
                Math.Max(host.physicsRadius, (double)host.acdiskRadius * 800) / SizeOrbitPlanner.UnitsPerAu;
            var occupied = new CombatRadialBand[primaryCount + 1];
            occupied[0] = new CombatRadialBand(host.astroId, 0, stellar);
            int band = 1;
            for (int i = 0; i < host.planetCount; i++)
            {
                PlanetData planet = host.planets[i];
                if (planet.orbitAroundPlanet != null) continue;
                occupied[band++] = new CombatRadialBand(owner[i], Math.Max(0, planet.orbitRadius - extent[i]),
                    planet.orbitRadius + extent[i]);
            }
            return occupied;
        }

        private static void BuildHiveOrbits(StarData star, GameDesc gameDesc)
        {
            bool[] conditions = StarGen.hiveOrbitCondition;
            for (int i = 0; i < conditions.Length; i++) conditions[i] = true;

            // The vanilla exclusion table covers main-orbit indices 1..7 only. Expanded
            // systems keep the same table for those slots and use an explicit radial
            // separation rule for every remaining body, including moons and planet 8/9.
            for (int i = 0; i < star.planetCount; i++)
            {
                PlanetData planet = star.planets[i];
                if (planet == null) continue;
                int mainOrbit = planet.orbitAroundPlanet == null ? planet.orbitIndex : planet.orbitAroundPlanet.orbitIndex;
                if (mainOrbit >= 1 && mainOrbit < StarGen.planet2HiveOrbitTable.Length)
                {
                    int slot = StarGen.planet2HiveOrbitTable[mainOrbit];
                    if (slot >= 0 && slot < conditions.Length) conditions[slot] = false;
                }
                float sunDistance = planet.sunDistance / Mathf.Max(0.001f, star.orbitScaler);
                float margin = 0.16f;
                for (int k = 0; k < conditions.Length; k++)
                {
                    if (Mathf.Abs(StarGen.hiveOrbitRadius[k] - sunDistance) < margin) conditions[k] = false;
                }
            }

            DotNet35Random rng = new DotNet35Random(GlobalRandomSeed(star));
            star.hiveAstroOrbits = new AstroOrbitData[8];
            bool[] used = new bool[conditions.Length];
            int remaining = 0;
            for (int i = 0; i < conditions.Length; i++) if (conditions[i]) remaining++;
            for (int slot = 0; slot < star.hiveAstroOrbits.Length; slot++)
            {
                float radius = 0.3f;
                if (remaining > 0)
                {
                    int pick = rng.Next(remaining);
                    for (int k = 0; k < conditions.Length; k++)
                    {
                        if (!conditions[k]) continue;
                        if (pick == 0)
                        {
                            radius = StarGen.hiveOrbitRadius[k];
                            conditions[k] = false;
                            used[k] = true;
                            remaining--;
                            break;
                        }
                        pick--;
                    }
                }
                else
                {
                    radius = PickBestHiveOrbitRadius(star, used, slot);
                }
                double inclination = rng.NextDouble() * 2.0 - 1.0;
                double longitude = rng.NextDouble() * 360.0;
                double phase = rng.NextDouble() * 360.0;
                inclination = (double)Math.Sign(inclination) * Math.Pow(Math.Abs(inclination), 0.7) * 90.0;
                float orbitRadius = radius * star.orbitScaler;
                double period = gameDesc.creationVersion.Build < 20700
                    ? Math.Sqrt(39.47841760435743 * (double)radius * (double)radius * (double)radius /
                        (1.3538551990520382E-06 * (double)star.mass))
                    : Math.Sqrt(39.47841760435743 * (double)orbitRadius * (double)orbitRadius *
                        (double)orbitRadius / (5.415420796208153E-06 * (double)star.mass));
                star.hiveAstroOrbits[slot] = CreateHiveOrbit(orbitRadius, (float)inclination, (float)longitude, (float)phase, period);
            }
        }

        private static float PickBestHiveOrbitRadius(StarData star, bool[] used, int slot)
        {
            // No condition survives the exclusion pass (or all remaining slots must be filled).
            // Pick the unused vanilla radius with the largest deterministic clearance from every
            // planet in this system instead of reusing an obviously overlapping slot.
            int best = -1;
            float bestClearance = float.MinValue;
            float scale = Mathf.Max(0.001f, star.orbitScaler);
            for (int k = 0; k < StarGen.hiveOrbitRadius.Length; k++)
            {
                if (used[k]) continue;
                float candidate = StarGen.hiveOrbitRadius[k];
                float clearance = float.MaxValue;
                for (int p = 0; p < star.planetCount; p++)
                {
                    PlanetData planet = star.planets[p];
                    if (planet == null) continue;
                    float d = Mathf.Abs(candidate - planet.sunDistance / scale);
                    if (d < clearance) clearance = d;
                }
                if (clearance > bestClearance) { bestClearance = clearance; best = k; }
            }
            if (best < 0) best = slot % StarGen.hiveOrbitRadius.Length;
            else used[best] = true;
            return StarGen.hiveOrbitRadius[best];
        }

        private static AstroOrbitData CreateHiveOrbit(float radius, float inclination, float longitude, float phase, double period)
        {
            var orbit = new AstroOrbitData
            {
                orbitRadius = radius,
                orbitInclination = inclination,
                orbitLongitude = longitude,
                orbitPhase = phase,
                orbitalPeriod = period,
                orbitRotation = Quaternion.AngleAxis(longitude, Vector3.up) *
                    Quaternion.AngleAxis(inclination, Vector3.forward)
            };
            orbit.orbitNormal = Maths.QRotateLF(orbit.orbitRotation, new VectorLF3(0f, 1f, 0f)).normalized;
            return orbit;
        }

        private static int GlobalRandomSeed(StarData star)
        {
            unchecked
            {
                uint h = (uint)star.seed * 0x9E3779B1u + 0x7F4A7C15u;
                int seed = (int)(h & 0x7FFFFFFFu);
                return seed == 0 ? 1 : seed;
            }
        }
    }
}

