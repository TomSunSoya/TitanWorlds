using System;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal static class CentralStarFactory
    {
        private const int NativeMemberAttempt = unchecked((int)0xBB67AE85);
        private const int MaximumSeedAttempts = 256;

        internal static StarData CopyPrimary(StarData star) => new StarData
        {
            seed = star.seed, type = star.type, spectr = star.spectr, mass = star.mass,
            radius = star.radius, luminosity = star.luminosity, temperature = star.temperature,
            color = star.color, age = star.age, level = star.level, classFactor = star.classFactor,
            lifetime = star.lifetime, resourceCoef = star.resourceCoef, acdiskRadius = star.acdiskRadius,
            lightBalanceRadius = star.lightBalanceRadius,
            habitableRadius = star.habitableRadius, orbitScaler = star.orbitScaler, dysonRadius = star.dysonRadius,
            uPosition = star.uPosition, position = star.position, name = star.displayName + " A"
        };

        internal static StarData GenerateCompanion(GalaxyData galaxy, StarData host, GameDesc desc,
            MasterStar spec, int generationSeed)
        {
            EStarType type = CentralStarMember.RequestedType(spec.StellarType);
            ESpectrType spectrum = spec.Spectrum == MasterSpectrum.Vanilla
                ? ESpectrType.X : (ESpectrType)((int)spec.Spectrum - 1);

            // CreateStar directly forces M or O. Its normal mass distribution
            // depends on the sampling index for the other requested spectra.
            double level = SamplingLevel(spectrum);
            int samplingId = 1 + (int)Math.Round((galaxy.starCount - 1) * level);
            ESpectrType forced = spectrum is ESpectrType.M or ESpectrType.O ? spectrum : ESpectrType.X;
            for (int attempt = 0; attempt < MaximumSeedAttempts; attempt++)
            {
                int seed = ContractFactory.MixSeed(generationSeed, spec.Id, unchecked(NativeMemberAttempt + attempt));
                StarData member = StarGen.CreateStar(galaxy, host.position, desc, samplingId, seed, type, forced);
                if (!new CentralStarMember(member).Matches(spec)) continue;
                member.name = host.displayName + " " + (char)('A' + spec.Id - 1);
                member.galaxy = null;
                member.index = -1;
                member.id = 0;
                return member;
            }

            throw new TitanWorldsGenerationException("Central multi-star",
                $"star {host.id}, member {(char)('A' + spec.Id - 1)}",
                $"The native generator exhausted its deterministic attempts for {spec.StellarType}, {spec.Spectrum}. " +
                    "Try a different galaxy seed or member choice.");
        }

        private static double SamplingLevel(ESpectrType spectrum) => spectrum switch
        {
            ESpectrType.K => 0.10,
            ESpectrType.G => 0.27,
            ESpectrType.F => 0.47,
            ESpectrType.A => 0.55,
            ESpectrType.B => 0.68,
            ESpectrType.O => 0.90,
            _ => 0.15
        };
    }
}
