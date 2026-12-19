using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Read-only adapter between the live vanilla objects and the pure snapshot DTO.
    /// It never mutates generation data and never asks the game to regenerate.
    /// </summary>
    public static class VanillaSnapshotAdapter
    {
        private sealed class EnumNameCaches
        {
            internal readonly Dictionary<EStarType, string> StarType = new Dictionary<EStarType, string>();
            internal readonly Dictionary<ESpectrType, string> Spectr = new Dictionary<ESpectrType, string>();
            internal readonly Dictionary<EAstroType, string> Astro = new Dictionary<EAstroType, string>();
            internal readonly Dictionary<EPlanetType, string> PlanetType = new Dictionary<EPlanetType, string>();
            internal readonly Dictionary<EPlanetSingularity, string> Singularity = new Dictionary<EPlanetSingularity, string>();
        }

        [ThreadStatic]
        private static EnumNameCaches _enumNames;

        private static EnumNameCaches Names => _enumNames ??= new EnumNameCaches();

        private static string NameOf<TEnum>(Dictionary<TEnum, string> cache, TEnum value) where TEnum : struct, Enum
        {
            if (!cache.TryGetValue(value, out string name))
            {
                name = value.ToString();
                cache[value] = name;
            }
            return name;
        }

        public static GenerationInput CaptureInput(GameDesc gameDesc)
        {
            if (gameDesc == null)
            {
                throw new TitanWorldsGenerationException("Input", "gameDesc",
                    "generation descriptor is missing.");
            }
            var input = new GenerationInput();
            input.AlgorithmVersion = gameDesc.galaxyAlgo;
            input.Seed = gameDesc.galaxySeed;
            input.RequestedStarCount = gameDesc.starCount;
            input.ResourceMultiplier = gameDesc.resourceMultiplier;
            input.RequestedThemeIds = gameDesc.savedThemeIds == null
                ? null
                : (int[])gameDesc.savedThemeIds.Clone();
            input.CreationVersion = gameDesc.creationVersion.ToFullString();
            input.StarNameLcid = gameDesc.starNameLCID;
            input.PlayerProto = gameDesc.playerProto;
            input.IsPeaceMode = gameDesc.isPeaceMode;
            input.IsSandboxMode = gameDesc.isSandboxMode;
            input.Combat = CaptureCombat(gameDesc.combatSettings);
            return input;
        }

        public static GalaxySnapshot CaptureResult(GalaxyData galaxy, GenerationInput input)
        {
            if (input == null)
            {
                throw new TitanWorldsGenerationException("Capture", "input",
                    "generation input snapshot is missing.");
            }
            if (galaxy == null)
            {
                throw new TitanWorldsGenerationException("Capture", "galaxy",
                    "generation returned no galaxy.");
            }
            try
            {
                EnumNameCaches names = Names;
                StarData[] stars = galaxy.stars;
                // Stars a mod appended after generation are not part of the snapshot.
                int generated = CentralMultiStarRuntime.GeneratedStarCount(galaxy);
                var rows = new StarSnapshot[stars == null ? 0 : Math.Min(stars.Length, generated)];
                AstroData[] astros = galaxy.astrosData;
                StarGraphNode[] nodes = galaxy.graphNodes;
                for (int i = 0; i < rows.Length; i++)
                {
                    StarData star = stars[i];
                    if (star != null) rows[i] = CaptureStar(galaxy, star, i, astros, nodes, names);
                }
                return new GalaxySnapshot
                {
                    Input = input,
                    StarCount = generated,
                    BirthStarId = galaxy.birthStarId,
                    BirthPlanetId = galaxy.birthPlanetId,
                    Stars = rows
                };
            }
            catch (TitanWorldsGenerationException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new TitanWorldsGenerationException("Capture", "galaxy",
                    "could not read the generated vanilla objects (" + e.GetType().Name + ").", e);
            }
        }

        private static StarSnapshot CaptureStar(GalaxyData galaxy, StarData star, int index, AstroData[] astros,
            StarGraphNode[] nodes, EnumNameCaches names)
        {
            var row = new StarSnapshot
            {
                Id = star.id,
                Index = star.index,
                Seed = star.seed,
                DisplayName = star.displayName,
                GalaxyBackReferenceValid = ReferenceEquals(star.galaxy, galaxy),
                AstroId = star.astroId,
                Type = NameOf(names.StarType, star.type),
                SpectralType = NameOf(names.Spectr, star.spectr),
                X = star.position.x,
                Y = star.position.y,
                Z = star.position.z,
                Mass = star.mass,
                Lifetime = star.lifetime,
                Age = star.age,
                Temperature = star.temperature,
                Luminosity = star.luminosity,
                Radius = star.radius,
                HabitableRadius = star.habitableRadius,
                LightBalanceRadius = star.lightBalanceRadius,
                DysonRadius = star.dysonRadius,
                OrbitScaler = star.orbitScaler,
                ResourceCoefficient = star.resourceCoef,
                SafetyFactor = star.safetyFactor,
                InitialHiveCount = star.initialHiveCount,
                MaxHiveCount = star.maxHiveCount,
                PlanetCount = star.planetCount
            };

            if (TryAstro(astros, star.astroId, out AstroData astro))
            {
                row.AstroPresent = true;
                row.AstroRecordId = astro.id;
                row.AstroType = NameOf(names.Astro, astro.type);
                row.AstroParentId = astro.parentId;
                row.AstroRadius = astro.uRadius;
            }
            if (nodes != null && index < nodes.Length && nodes[index] != null)
            {
                row.GraphNodePresent = true;
                row.GraphNodeIndex = nodes[index].index;
                row.GraphNodeX = nodes[index].pos.x;
                row.GraphNodeY = nodes[index].pos.y;
                row.GraphNodeZ = nodes[index].pos.z;
            }

            PlanetData[] planets = star.planets;
            var planetRows = new PlanetSnapshot[planets == null ? 0 : planets.Length];
            for (int j = 0; j < planetRows.Length; j++)
            {
                PlanetData planet = planets[j];
                if (planet != null) planetRows[j] = CapturePlanet(galaxy, star, planet, planets, j, astros, names);
            }
            row.Planets = planetRows;
            return row;
        }

        private static PlanetSnapshot CapturePlanet(GalaxyData galaxy, StarData star, PlanetData planet,
            PlanetData[] planets, int index, AstroData[] astros, EnumNameCaches names)
        {
            var p = new PlanetSnapshot
            {
                Id = planet.id,
                Index = planet.index,
                Seed = planet.seed,
                InfoSeed = planet.infoSeed,
                HostStarId = planet.star == null ? -1 : planet.star.id,
                ParentPlanetId = planet.orbitAroundPlanet == null ? 0 : planet.orbitAroundPlanet.id,
                Number = planet.number,
                OrbitAround = planet.orbitAround,
                OrbitIndex = planet.orbitIndex,
                Type = NameOf(names.PlanetType, planet.type),
                Singularity = NameOf(names.Singularity, planet.singularity),
                Theme = planet.theme,
                ThemeResolvable = ThemeResolvable(planet.theme),
                AlgorithmId = planet.algoId,
                Style = planet.style,
                Precision = planet.precision,
                Segment = planet.segment,
                Radius = planet.radius,
                Scale = planet.scale,
                RealRadius = planet.realRadius,
                SunDistance = planet.sunDistance,
                OrbitRadius = planet.orbitRadius,
                OrbitInclination = planet.orbitInclination,
                OrbitLongitude = planet.orbitLongitude,
                OrbitalPeriod = planet.orbitalPeriod,
                OrbitPhase = planet.orbitPhase,
                Obliquity = planet.obliquity,
                RotationPeriod = planet.rotationPeriod,
                RotationPhase = planet.rotationPhase,
                ModX = planet.mod_x,
                ModY = planet.mod_y,
                WindStrength = planet.windStrength,
                Luminosity = planet.luminosity,
                WaterHeight = planet.waterHeight,
                WaterItemId = planet.waterItemId,
                GasTotalHeat = planet.gasTotalHeat,
                GasItems = planet.gasItems == null ? null : (int[])planet.gasItems.Clone(),
                GasSpeeds = ToDoubleArray(planet.gasSpeeds),
                GasHeatValues = ToDoubleArray(planet.gasHeatValues),
                HostStarBackReferenceValid = ReferenceEquals(planet.star, star),
                GalaxyBackReferenceValid = ReferenceEquals(planet.galaxy, galaxy),
                ParentPlanetReferenceNull = planet.orbitAroundPlanet == null,
                ParentPlanetBackReferenceValid = HasExpectedParentReference(planet, planets, index)
            };

            if (TryAstro(astros, planet.id, out AstroData planetAstro))
            {
                p.AstroPresent = true;
                p.AstroRecordId = planetAstro.id;
                p.AstroType = NameOf(names.Astro, planetAstro.type);
                p.AstroParentId = planetAstro.parentId;
                p.AstroRadius = planetAstro.uRadius;
            }
            return p;
        }

        private static bool HasExpectedParentReference(PlanetData planet, PlanetData[] planets, int index)
        {
            if (planet.orbitAround == 0)
            {
                return planet.orbitAroundPlanet == null;
            }
            if (planet.orbitAroundPlanet == null)
            {
                return false;
            }
            // Matching ids alone would admit a detached or cross-galaxy object.
            // Only the actual, earlier primary-planet instance can drive moon poses.
            for (int i = 0; i < index; i++)
            {
                PlanetData candidate = planets[i];
                if (candidate != null && candidate.orbitAround == 0 &&
                    candidate.number == planet.orbitAround &&
                    ReferenceEquals(candidate, planet.orbitAroundPlanet))
                {
                    return true;
                }
            }
            return false;
        }

        private static CombatSnapshot CaptureCombat(CombatSettings settings)
        {
            var combat = new CombatSnapshot();
            combat.Aggressiveness = settings.aggressiveness;
            combat.InitialLevel = settings.initialLevel;
            combat.InitialGrowth = settings.initialGrowth;
            combat.InitialColonize = settings.initialColonize;
            combat.MaxDensity = settings.maxDensity;
            combat.GrowthSpeedFactor = settings.growthSpeedFactor;
            combat.PowerThreatFactor = settings.powerThreatFactor;
            combat.BattleThreatFactor = settings.battleThreatFactor;
            combat.BattleExpFactor = settings.battleExpFactor;
            return combat;
        }

        private static bool ThemeResolvable(int themeId)
        {
            try
            {
                return themeId > 0 && LDB.themes != null && LDB.themes.Select(themeId) != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryAstro(AstroData[] astros, int id, out AstroData astro)
        {
            astro = default(AstroData);
            if (astros == null || id < 0 || id >= astros.Length)
            {
                return false;
            }
            astro = astros[id];
            return true;
        }

        private static double[] ToDoubleArray(float[] values)
        {
            if (values == null)
            {
                return null;
            }
            var result = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                result[i] = values[i];
            }
            return result;
        }
    }
}
