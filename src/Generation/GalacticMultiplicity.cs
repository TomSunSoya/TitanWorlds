using System;
using TitanWorlds.Models;

namespace TitanWorlds.Generation
{
    internal enum PrimaryMultiplicityBin
    {
        NearbyMDwarf,
        SolarType,
        ALateB,
        MidB,
        EarlyB,
        OType
    }

    /// <summary>Per-host, versioned draws for new Master galaxies.</summary>
    internal static class GalacticMultiplicity
    {
        internal const string Version = "titanworlds-multiplicity-1";
        internal const string CoevalVersion = "titanworlds-multiplicity-2";
        // A census the spread lowered: its counts differ from the draws, so 1.1.6 must not read it as one of the plain rules.
        internal const string SpreadVersion = "titanworlds-multiplicity-1-spread";
        internal const string CoevalSpreadVersion = "titanworlds-multiplicity-2-spread";

        /// <summary>The census version of a world's rules, with the spread variant when the spread lowered its counts.</summary>
        internal static string VersionFor(bool coeval, bool spread) => coeval ?
            (spread ? CoevalSpreadVersion : CoevalVersion) : (spread ? SpreadVersion : Version);

        internal const int CountStream = 1;
        internal const int TypeStream = 2;
        internal const int PhaseStream = 3;
        internal const int StellarStream = 4;
        internal const int GeometryStream = 5;
        internal const int SpreadStream = 6;
        private const ulong VersionSalt = 0x54574d554c544931UL;
        private const ulong CoevalTypeSalt = 0x54574d554c544932UL;
        private const ulong DrawIncrement = 0x9e3779b97f4a7c15UL;

        // Single, double, triple and 4+ representative. See galactic-multiplicity.md.
        private static readonly int[][] CountsByBin =
        {
            new[] { 402, 95, 22, 1 },
            new[] { 56, 33, 8, 3 },
            new[] { 4100, 3700, 1700, 500 },
            new[] { 2400, 3600, 2665, 1335 },
            new[] { 1600, 3200, 3093, 2107 },
            new[] { 6, 21, 35, 38 }
        };

        private static readonly (MasterStellarType Type, MasterSpectrum Spectrum, int Weight)[] CompanionTypes =
        {
            (MasterStellarType.Vanilla, MasterSpectrum.M, 6000),
            (MasterStellarType.Vanilla, MasterSpectrum.K, 2050),
            (MasterStellarType.Vanilla, MasterSpectrum.G, 1050),
            (MasterStellarType.Vanilla, MasterSpectrum.F, 520),
            (MasterStellarType.Vanilla, MasterSpectrum.A, 160),
            (MasterStellarType.Vanilla, MasterSpectrum.B, 45),
            (MasterStellarType.Vanilla, MasterSpectrum.O, 5),
            (MasterStellarType.WhiteDwarf, MasterSpectrum.Vanilla, 150),
            (MasterStellarType.RedGiant, MasterSpectrum.Vanilla, 13),
            (MasterStellarType.Giant, MasterSpectrum.Vanilla, 5),
            (MasterStellarType.NeutronStar, MasterSpectrum.Vanilla, 1),
            (MasterStellarType.BlackHole, MasterSpectrum.Vanilla, 1)
        };

        // Same type/spectrum order as the original pool (M, K, G, F, A, B, O,
        // white dwarf, red giant, giant, neutron star, black hole). These are
        // gameplay priors conditioned on A, separate from the observed counts.
        private static readonly int[] SolarAndLate = { 5000, 2350, 1400, 650, 160, 25, 5, 350, 48, 10, 1, 1 };
        private static readonly int[] Early = { 1200, 800, 1000, 2200, 2850, 1300, 100, 10, 260, 240, 30, 10 };
        private static readonly int[] MassiveEarly = { 800, 400, 600, 1000, 2250, 3000, 1000, 0, 350, 500, 65, 35 };
        private static readonly int[] Exposed = { 3400, 1800, 1300, 700, 300, 90, 10, 1650, 400, 200, 100, 50 };
        private static readonly int[] Remnant = { 2700, 1350, 1050, 650, 350, 180, 20, 2200, 550, 350, 400, 200 };

        internal static PrimaryMultiplicityBin PrimaryBin(EStarType type, ESpectrType spectr, float mass)
        {
            if (type != EStarType.MainSeqStar) return PrimaryMultiplicityBin.SolarType;
            if (spectr == ESpectrType.M) return PrimaryMultiplicityBin.NearbyMDwarf;
            if (mass < 1.6f) return PrimaryMultiplicityBin.SolarType;
            if (mass < 5f) return PrimaryMultiplicityBin.ALateB;
            if (mass < 9f) return PrimaryMultiplicityBin.MidB;
            if (mass < 16f) return PrimaryMultiplicityBin.EarlyB;
            return PrimaryMultiplicityBin.OType;
        }

        internal static ReadOnlySpan<int> RawWeights(PrimaryMultiplicityBin bin) => CountsByBin[(int)bin];

        internal static int SampleCount(int galaxySeed, int hostId, EStarType type, ESpectrType spectr, float mass,
            int maximum)
        {
            if (maximum < MasterDesign.MinStars || maximum > MasterDesign.MaxStars)
                throw new ArgumentOutOfRangeException(nameof(maximum));
            if (maximum == 1) return 1;

            ReadOnlySpan<int> weights = RawWeights(PrimaryBin(type, spectr, mass));
            int total = 0;
            for (int i = 0; i < maximum; i++)
                total += weights[i];

            int draw = DrawBelow(galaxySeed, hostId, CountStream, 0, total);
            for (int i = 0; i < maximum; i++)
            {
                draw -= weights[i];
                if (draw < 0) return i + 1;
            }
            throw new InvalidOperationException("Multiplicity weights did not cover the sampled value.");
        }

        internal static (MasterStellarType Type, MasterSpectrum Spectrum) SampleCompanion(int galaxySeed, int hostId,
            int ordinal)
        {
            int draw = DrawBelow(galaxySeed, hostId, TypeStream, ordinal, 10000);
            foreach (var companion in CompanionTypes)
            {
                draw -= companion.Weight;
                if (draw < 0) return (companion.Type, companion.Spectrum);
            }
            throw new InvalidOperationException("Companion type weights did not cover the sampled value.");
        }

        internal static (MasterStellarType Type, MasterSpectrum Spectrum) SampleCompanion(int galaxySeed, int hostId,
            int ordinal, EStarType type, ESpectrType spectrum, float mass)
        {
            int[] weights = type switch
            {
                EStarType.BlackHole or EStarType.NeutronStar => Remnant,
                EStarType.WhiteDwarf or EStarType.GiantStar => Exposed,
                _ when spectrum is ESpectrType.O or ESpectrType.B || mass >= 4f => MassiveEarly,
                _ when spectrum == ESpectrType.A => Early,
                _ => SolarAndLate
            };
            int draw = DrawBelow(galaxySeed, hostId, TypeStream, ordinal, 10000, CoevalTypeSalt);
            for (int i = 0; i < weights.Length; i++)
            {
                draw -= weights[i];
                if (draw < 0) return (CompanionTypes[i].Type, CompanionTypes[i].Spectrum);
            }
            throw new InvalidOperationException("Coeval companion weights did not cover the sampled value.");
        }

        /// <summary>Orders the systems that share the room left over after a census spread.</summary>
        internal static int SpreadKey(int galaxySeed, int hostId) => DeriveSeed(galaxySeed, hostId, SpreadStream);

        internal static int DeriveSeed(int galaxySeed, int hostId, int stream, int ordinal = 0) =>
            (int)(Mix(Address(galaxySeed, hostId, stream, ordinal)) & int.MaxValue);

        internal static int CoevalTypeSeed(int galaxySeed, int hostId, int ordinal) =>
            (int)(Mix(Address(galaxySeed, hostId, TypeStream, ordinal, CoevalTypeSalt)) & int.MaxValue);

        private static int DrawBelow(int galaxySeed, int hostId, int stream, int ordinal, int total, ulong salt = VersionSalt)
        {
            // Address-local retry removes modulo bias without advancing any other stream.
            ulong bound = (ulong)total;
            ulong threshold = unchecked(0UL - bound) % bound;
            ulong address = Address(galaxySeed, hostId, stream, ordinal, salt);
            ulong word = Mix(address);
            while (word < threshold)
            {
                address = unchecked(address + DrawIncrement);
                word = Mix(address);
            }
            return (int)(word % bound);
        }

        private static ulong Address(int galaxySeed, int hostId, int stream, int ordinal, ulong salt = VersionSalt)
        {
            ulong hostAddress = ((ulong)unchecked((uint)galaxySeed) << 32) | unchecked((uint)hostId);
            ulong streamAddress = ((ulong)unchecked((uint)stream) << 32) | unchecked((uint)ordinal);
            return Mix(unchecked(hostAddress + salt)) ^ streamAddress;
        }

        private static ulong Mix(ulong word)
        {
            word = unchecked((word ^ (word >> 30)) * 0xbf58476d1ce4e5b9UL);
            word = unchecked((word ^ (word >> 27)) * 0x94d049bb133111ebUL);
            return word ^ (word >> 31);
        }
    }
}
