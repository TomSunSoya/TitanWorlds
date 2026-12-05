using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralStarValueTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("stock central save members pass ABN with A's value, and combined light reproduces the defect",
                P5DysonUiTests.WithReferences(ArchivedExamples));
            run("native birth and companion generation fits ABN for every allowed companion choice across templates and seeds",
                P5DysonUiTests.WithReferences(GenerateNativeExamples));
        }

        // DSP 29151, ABN_StarValue.OnGameTick (0x0600282D). These are reference
        // predicates for tests only. The running game keeps its own detector.
        private static bool IsAbnormal(EStarType type, float mass, float luminosity)
        {
            switch (type)
            {
                case EStarType.GiantStar:
                    return mass > 60f || luminosity > Mathf.Pow(mass, 0.7f) * 1.6f * 1.1f;
                case EStarType.MainSeqStar:
                    return mass > 60f || luminosity > Mathf.Pow(mass, 0.7f) * 1.1f;
                default:
                    return luminosity > 1f;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ArchivedExamples()
        {
            // Member values from the paired 0.7.0 G+M and G+M+K+M fixtures.
            var values = new (float Mass, float Luminosity)[]
            {
                (0.924958169460297f, 0.946859359741211f), (0.359337121248245f, 0.488485246896744f),
                (0.803697824478149f, 0.858153343200684f), (0.367943972349167f, 0.496646285057068f)
            };
            foreach (int count in new[] { 2, 4 })
            {
                float mass = (float)values.Take(count).Sum(member => (double)member.Mass);
                float light = (float)values.Take(count).Sum(member => (double)member.Luminosity);
                Check(!IsAbnormal(EStarType.MainSeqStar, values[0].Mass, values[0].Luminosity), "A passes the original individual threshold");
                Check(!IsAbnormal(EStarType.MainSeqStar, mass, values[0].Luminosity), "combined mass and A's light pass");
                Check(IsAbnormal(EStarType.MainSeqStar, mass, light), "0.7.0 combined raw light is detected");
            }
            float giants = Mathf.Pow(60f, 0.7f) * 1.6f * 1.1f;
            Check(!IsAbnormal(EStarType.GiantStar, 60f, giants), "stock giant threshold is inclusive");
            Check(IsAbnormal(EStarType.GiantStar, 60.01f, 0) && IsAbnormal(EStarType.MainSeqStar, 60.01f, 0),
                "stellar mass ceiling is independent of luminosity");
            Check(IsAbnormal(EStarType.WhiteDwarf, 1f, 1.01f), "other native types use the unit luminosity threshold");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GenerateNativeExamples()
        {
            var choices = new[] { MasterSpectrum.Vanilla, MasterSpectrum.M, MasterSpectrum.K, MasterSpectrum.G, MasterSpectrum.F };
            foreach (int seed in new[] { 73, 2468, 12345678, 87654321 })
            for (int count = 1; count <= 4; count++)
            {
                // choice -1 is the actual default template, followed by the five
                // main-sequence choices and the original white dwarf branch.
                int choicesCount = count == 1 ? 0 : choices.Length + 1;
                for (int choice = -1; choice < choicesCount; choice++)
                {
                    var galaxy = new GalaxyData { starCount = 20, stars = new StarData[20] };
                    var desc = new GameDesc { starNameLCID = 2052 };
                    StarData host = StarGen.CreateBirthStar(galaxy, desc, seed);
                    galaxy.stars[0] = host;
                    float nativeMass = host.mass, nativeLight = host.luminosity;
                    Check(host.type == EStarType.MainSeqStar && !IsAbnormal(host.type, nativeMass, nativeLight),
                        "native birth star satisfies its own ABN ceiling");
                    if (count == 1) continue;

                    MasterDesign design = MasterDesign.CreateCentralTemplate(count);
                    if (choice >= 0)
                    {
                        MasterStar companion = design.Stars[count - 1];
                        if (choice == choices.Length) companion.StellarType = MasterStellarType.WhiteDwarf;
                        companion.Spectrum = choice == choices.Length ? MasterSpectrum.Vanilla : choices[choice];
                    }
                    var world = new P2Contract { Master = design, Input = new GenerationInput { Seed = seed } };
                    CentralMultiStarSystem system = CentralMultiStarRuntime.Prepare(galaxy, host, desc, world);
                    Check(host.mass > nativeMass && host.luminosity == nativeLight &&
                        !IsAbnormal(host.type, host.mass, host.luminosity), "normal raw light is preserved on the real host");
                    Check(system.VisualLuminosity(true) == nativeLight &&
                        system.VisualLuminosity(false) == system.Contract.TotalLuminosity &&
                        system.Contract.TotalLuminosity > nativeLight, "local A and the distant combined renderer keep their own values");
                }
            }
        }

        private static void Check(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
        }
    }
}
