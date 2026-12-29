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

        // The native host is already in the galaxy array. Keep its identity, position, seed,
        // resource gradient and opening combat settings. Only apply a validated physical record.
        internal static CentralStarMember? ApplyPrimary(GalaxyData galaxy, StarData host, GameDesc desc, HostEdit edit)
        {
            if (edit == null) return null;
            P2Contract.Require(host.id == edit.HostId && host.seed == edit.NativeSeed &&
                host.index == host.id - 1 && ReferenceEquals(galaxy.stars[host.index], host),
                "designer.host", "The selected host no longer corresponds to the preview. Restore the original seed.");
            if (!edit.HasPrimary) return null;
            var spec = new MasterStar { Id = 1 };
            HostEdit.ApplyChoice(spec, edit.Members[0]);
            int sourceSeed = ContractFactory.MixSeed(host.seed, edit.Rolls[0], 1500);
            StarData candidate = SampleMember(galaxy, host, desc, spec, sourceSeed);
            var source = new CentralStarMember(candidate);
            CentralMultiStarContract.ValidateDesignedStar(spec, source, "star " + host.id);
            host.type = source.Type;
            host.spectr = source.Spectr;
            host.mass = source.Mass;
            host.radius = source.Radius;
            host.luminosity = source.Luminosity;
            host.temperature = source.Temperature;
            host.color = source.Color;
            host.age = source.Age;
            host.lifetime = source.Lifetime;
            host.classFactor = source.ClassFactor;
            host.acdiskRadius = source.DiskRadius;
            host.lightBalanceRadius = source.LightBalanceRadius;
            host.habitableRadius = source.HabitableRadius;
            host.orbitScaler = source.OrbitScaler;
            host.dysonRadius = source.DysonRadius;
            return source;
        }

        internal static StarData GenerateCompanion(GalaxyData galaxy, StarData host, GameDesc desc,
            MasterStar spec, int generationSeed)
        {
            StarData result = SampleMember(galaxy, host, desc, spec, generationSeed);
            result.name = host.displayName + " " + (char)('A' + spec.Id - 1);
            result.galaxy = null;
            result.index = -1;
            result.id = 0;
            return result;
        }

        private static StarData SampleMember(GalaxyData galaxy, StarData host, GameDesc desc,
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
