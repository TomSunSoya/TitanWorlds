using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Generation;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class GalacticMultiplicityTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("galactic multiplicity preserves frozen source weights and primary classifications",
                P5DysonUiTests.WithReferences(FrozenWeights));
            run("galactic multiplicity matches independent count, type and seed goldens",
                P5DysonUiTests.WithReferences(GoldenVectors));
            run("galactic multiplicity streams are independent of host traversal and other draws",
                P5DysonUiTests.WithReferences(Traversal));
            run("galactic multiplicity matches conditioned frequencies across all bins and caps",
                P5DysonUiTests.WithReferences(CountFrequencies));
            run("galactic companion draws use nonuniform special-type frequencies",
                P5DysonUiTests.WithReferences(CompanionFrequencies));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FrozenWeights()
        {
            foreach (var sample in Samples())
            {
                Check(GalacticMultiplicity.PrimaryBin(EStarType.MainSeqStar, sample.Spectr, sample.Mass) == sample.Bin,
                    "wrong sample bin " + sample.Bin);
                Check(GalacticMultiplicity.RawWeights(sample.Bin).SequenceEqual(sample.Weights),
                    "changed raw integer weights for " + sample.Bin);
            }

            foreach (EStarType type in new[] { EStarType.GiantStar, EStarType.WhiteDwarf, EStarType.NeutronStar, EStarType.BlackHole })
                Check(GalacticMultiplicity.PrimaryBin(type, ESpectrType.O, 30f) == PrimaryMultiplicityBin.SolarType,
                    "current remnant mass cannot stand in for an initial mass estimate " + type);
            Check(GalacticMultiplicity.PrimaryBin(EStarType.MainSeqStar, ESpectrType.F, 1.599f) == PrimaryMultiplicityBin.SolarType,
                "unmeasured mass gap uses the closest observed interval");
            Check(GalacticMultiplicity.PrimaryBin(EStarType.MainSeqStar, ESpectrType.A, 1.6f) == PrimaryMultiplicityBin.ALateB,
                "mass gap threshold changes to the A / late B bin");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GoldenVectors()
        {
            // Frozen by a separately evaluated 64-bit integer implementation of the rule.
            foreach (var sample in new[]
            {
                (Seed: 12345678, Host: 2, Counts: new[] { 1, 2, 3, 1 }, Phase: 1065970984, Stellar: 1005693824),
                (Seed: -77, Host: 64, Counts: new[] { 1, 2, 2, 1 }, Phase: 1393102368, Stellar: 1973680501),
                (Seed: 0, Host: 20, Counts: new[] { 1, 2, 2, 3 }, Phase: 28957270, Stellar: 1136002957),
                (Seed: int.MaxValue, Host: 80, Counts: new[] { 1, 2, 1, 1 }, Phase: 725704520, Stellar: 12382189),
                (Seed: int.MinValue, Host: 1, Counts: new[] { 1, 1, 1, 3 }, Phase: 1651715823, Stellar: 22274974)
            })
            {
                for (int maximum = 1; maximum <= 4; maximum++)
                    Check(GalacticMultiplicity.SampleCount(sample.Seed, sample.Host, EStarType.MainSeqStar, ESpectrType.G, 1f,
                        maximum) == sample.Counts[maximum - 1], "count golden at seed " + sample.Seed);
                Check(GalacticMultiplicity.DeriveSeed(sample.Seed, sample.Host, GalacticMultiplicity.PhaseStream, 1) == sample.Phase,
                    "phase golden at seed " + sample.Seed);
                Check(GalacticMultiplicity.DeriveSeed(sample.Seed, sample.Host, GalacticMultiplicity.StellarStream, 1) == sample.Stellar,
                    "native stellar golden at seed " + sample.Seed);
            }

            foreach (var sample in new[]
            {
                (Seed: 95, Count: 3, Type: MasterStellarType.WhiteDwarf, Spectrum: MasterSpectrum.Vanilla),
                (Seed: 102, Count: 2, Type: MasterStellarType.NeutronStar, Spectrum: MasterSpectrum.Vanilla),
                (Seed: 262, Count: 3, Type: MasterStellarType.RedGiant, Spectrum: MasterSpectrum.Vanilla),
                (Seed: 6429, Count: 2, Type: MasterStellarType.BlackHole, Spectrum: MasterSpectrum.Vanilla),
                (Seed: 7031, Count: 4, Type: MasterStellarType.Giant, Spectrum: MasterSpectrum.Vanilla),
                (Seed: 17298, Count: 2, Type: MasterStellarType.Vanilla, Spectrum: MasterSpectrum.O)
            })
            {
                Check(GalacticMultiplicity.SampleCount(sample.Seed, 3, EStarType.MainSeqStar, ESpectrType.G, 1f, 4)
                    == sample.Count, "the rare companion ordinal must be used");
                Check(GalacticMultiplicity.SampleCompanion(sample.Seed, 3, 1) == (sample.Type, sample.Spectrum),
                    "rare type golden at seed " + sample.Seed);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Traversal()
        {
            const int Seed = 12345678;
            int[] counts = new int[81];
            (MasterStellarType Type, MasterSpectrum Spectrum)[] types = new (MasterStellarType, MasterSpectrum)[81];
            for (int host = 1; host <= 80; host++)
            {
                counts[host] = GalacticMultiplicity.SampleCount(Seed, host, EStarType.MainSeqStar, ESpectrType.K, 0.85f, 4);
                types[host] = GalacticMultiplicity.SampleCompanion(Seed, host, 1);
            }
            for (int host = 80; host >= 1; host--)
            {
                GalacticMultiplicity.DeriveSeed(Seed, host, GalacticMultiplicity.GeometryStream, 99);
                GalacticMultiplicity.DeriveSeed(Seed, host, GalacticMultiplicity.PhaseStream, 2);
                GalacticMultiplicity.SampleCompanion(Seed, host, 3);
                Check(GalacticMultiplicity.SampleCompanion(Seed, host, 1) == types[host] &&
                    GalacticMultiplicity.SampleCount(Seed, host, EStarType.MainSeqStar, ESpectrType.K, 0.85f, 4) == counts[host],
                    "enumeration order or another stream changed host " + host);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CountFrequencies()
        {
            const int Trials = 100000;
            foreach (var sample in Samples())
            {
                for (int maximum = 1; maximum <= 4; maximum++)
                {
                    var observed = new int[maximum];
                    for (int i = 0; i < Trials; i++)
                    {
                        int count = GalacticMultiplicity.SampleCount(i - Trials / 2, 7, EStarType.MainSeqStar,
                            sample.Spectr, sample.Mass, maximum);
                        Check(count >= 1 && count <= maximum, "multiplicity outside the cap");
                        observed[count - 1]++;
                    }
                    int denominator = sample.Weights.Take(maximum).Sum();
                    for (int i = 0; i < maximum; i++)
                        CheckFrequency(observed[i], Trials, (double)sample.Weights[i] / denominator,
                            "count " + (i + 1) + " of " + maximum + " in " + sample.Bin);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CompanionFrequencies()
        {
            const int Trials = 500000;
            var categories = new[]
            {
                (MasterStellarType.Vanilla, MasterSpectrum.M, 0.6000),
                (MasterStellarType.Vanilla, MasterSpectrum.K, 0.2050),
                (MasterStellarType.Vanilla, MasterSpectrum.G, 0.1050),
                (MasterStellarType.Vanilla, MasterSpectrum.F, 0.0520),
                (MasterStellarType.Vanilla, MasterSpectrum.A, 0.0160),
                (MasterStellarType.Vanilla, MasterSpectrum.B, 0.0045),
                (MasterStellarType.Vanilla, MasterSpectrum.O, 0.0005),
                (MasterStellarType.WhiteDwarf, MasterSpectrum.Vanilla, 0.0150),
                (MasterStellarType.RedGiant, MasterSpectrum.Vanilla, 0.0013),
                (MasterStellarType.Giant, MasterSpectrum.Vanilla, 0.0005),
                (MasterStellarType.NeutronStar, MasterSpectrum.Vanilla, 0.0001),
                (MasterStellarType.BlackHole, MasterSpectrum.Vanilla, 0.0001)
            };
            var observed = new int[categories.Length];
            for (int seed = 0; seed < Trials; seed++)
            {
                var companion = GalacticMultiplicity.SampleCompanion(seed, 7, 1);
                int index = Array.FindIndex(categories, c => companion == (c.Item1, c.Item2));
                Check(index >= 0, "unrecognized type result");
                observed[index]++;
            }
            for (int i = 0; i < categories.Length; i++)
                CheckFrequency(observed[i], Trials, categories[i].Item3, categories[i].ToString());
        }

        private static void CheckFrequency(int observed, int trials, double probability, string label)
        {
            double expected = trials * probability;
            double tolerance = 6 * Math.Sqrt(expected * (1 - probability)) + 2;
            Check(Math.Abs(observed - expected) <= tolerance, label + " observed " + observed +
                " expected " + expected + " tolerance " + tolerance);
        }

        private static (ESpectrType Spectr, float Mass, PrimaryMultiplicityBin Bin, int[] Weights)[] Samples() => new[]
        {
            (ESpectrType.M, 0.4f, PrimaryMultiplicityBin.NearbyMDwarf, new[] { 402, 95, 22, 1 }),
            (ESpectrType.G, 1f, PrimaryMultiplicityBin.SolarType, new[] { 56, 33, 8, 3 }),
            (ESpectrType.A, 3f, PrimaryMultiplicityBin.ALateB, new[] { 4100, 3700, 1700, 500 }),
            (ESpectrType.B, 7f, PrimaryMultiplicityBin.MidB, new[] { 2400, 3600, 2665, 1335 }),
            (ESpectrType.B, 12f, PrimaryMultiplicityBin.EarlyB, new[] { 1600, 3200, 3093, 2107 }),
            (ESpectrType.O, 20f, PrimaryMultiplicityBin.OType, new[] { 6, 21, 35, 38 })
        };

        private static void Check(bool valid, string failure)
        {
            if (!valid) throw new InvalidOperationException(failure);
        }
    }
}
