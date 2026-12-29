using System;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class PlanetRotationRules
    {
        private const int RotationSeedStream = 0x524F5431;
        internal const EPlanetSingularity ManagedRotationBits =
            EPlanetSingularity.TidalLocked |
            EPlanetSingularity.TidalLocked2 |
            EPlanetSingularity.TidalLocked4 |
            EPlanetSingularity.LaySide |
            EPlanetSingularity.ClockwiseRotate;

        internal static void Apply(PlanetData planet, PlanetData yearPlanet, BodyContract body)
        {
            if (planet == null || body == null || body.Rotation == BodyRotationChoice.Auto) return;
            if (body.Gas && (body.Rotation == BodyRotationChoice.TidalLocked ||
                             body.Rotation == BodyRotationChoice.TidalLocked2 ||
                             body.Rotation == BodyRotationChoice.TidalLocked4))
                throw new TitanWorldsGenerationException("Rotation", $"star {planet.star?.id}, planet {planet.id}",
                    "Giants cannot use tidal lock or orbital resonance.");

            double yearPeriod = (yearPlanet ?? planet).orbitalPeriod;
            var rng = new DotNet35Random(ContractFactory.MixSeed(body.InfoSeed, body.GenSeed, RotationSeedStream));
            double r0 = rng.NextDouble();
            double r1 = rng.NextDouble();
            double r2 = rng.NextDouble();
            double r3 = rng.NextDouble();

            float baseObliquity = (float)(r0 * (r1 - 0.5) * 60.0);
            float layObliquity = (float)(r0 * (r1 - 0.5) * 39.9);
            layObliquity = layObliquity < 0f ? layObliquity - 70f : layObliquity + 70f;
            double intrinsic = (r2 * r3 * 1000.0 + 400.0) *
                (planet.orbitAround == 0 ? Math.Pow(planet.orbitRadius, 0.25) : 1.0) *
                (body.Gas ? 0.2 : 1.0);
            double synodic = 1.0 / (1.0 / yearPeriod + 1.0 / intrinsic);

            EPlanetSingularity preserved = planet.singularity & ~ManagedRotationBits;
            switch (body.Rotation)
            {
                case BodyRotationChoice.Normal:
                    planet.obliquity = baseObliquity;
                    planet.rotationPeriod = synodic;
                    planet.singularity = preserved;
                    break;
                case BodyRotationChoice.ClockwiseRotate:
                    planet.obliquity = baseObliquity;
                    planet.rotationPeriod = -synodic;
                    planet.singularity = preserved | EPlanetSingularity.ClockwiseRotate;
                    break;
                case BodyRotationChoice.LaySide:
                    planet.obliquity = layObliquity;
                    planet.rotationPeriod = synodic;
                    planet.singularity = preserved | EPlanetSingularity.LaySide;
                    break;
                case BodyRotationChoice.TidalLocked:
                    planet.obliquity = baseObliquity * 0.01f;
                    planet.rotationPeriod = yearPeriod;
                    planet.singularity = preserved | EPlanetSingularity.TidalLocked;
                    break;
                case BodyRotationChoice.TidalLocked2:
                    planet.obliquity = baseObliquity * 0.1f;
                    planet.rotationPeriod = yearPeriod * 0.5;
                    planet.singularity = preserved | EPlanetSingularity.TidalLocked2;
                    break;
                case BodyRotationChoice.TidalLocked4:
                    planet.obliquity = baseObliquity * 0.2f;
                    planet.rotationPeriod = yearPeriod * 0.25;
                    planet.singularity = preserved | EPlanetSingularity.TidalLocked4;
                    break;
                default:
                    throw new TitanWorldsGenerationException("Rotation", $"star {planet.star?.id}, planet {planet.id}",
                        "Unsupported planet rotation trait.");
            }
            float halfAngle = planet.obliquity * (Mathf.Deg2Rad * 0.5f);
            planet.runtimeSystemRotation = planet.runtimeOrbitRotation *
                new Quaternion(0f, 0f, Mathf.Sin(halfAngle), Mathf.Cos(halfAngle));
        }
    }
}
