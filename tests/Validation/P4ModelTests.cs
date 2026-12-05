using System;
using System.Linq;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class P4ModelTests
    {
        public static void Register(Action<string, Action> run)
        {
            run("p4 templates cover single, binary, hierarchical triple and quadruple", TemplatesCoverSupportedHierarchies);
            run("p4 hierarchy preserves weighted barycenter and explicit child separation", WeightedOrbits);
            run("p4 analytic orbit has deterministic seed phase and correct circular timing", CircularOrbitTiming);
            run("p4 cloning preserves independent layouts and relationships", CloneIsIndependent);
            run("p4 rejects missing links, duplicated parents and disconnected cycles", RejectsInvalidTrees);
            run("p4 rejects invalid parameters, unsafe orbital reach and birth spectrum changes", RejectsInvalidInputs);
            run("p4 clearance accounts for generated host extents across all hierarchy levels", GeneratedHostClearance);
        }

        private static void TemplatesCoverSupportedHierarchies()
        {
            string[] expected = { "1", "[1,2]", "[[1,2],3]", "[[1,2],[3,4]]" };
            for (int count = 1; count <= expected.Length; count++)
            {
                MasterDesign design = MasterDesign.CreateTemplate(count);
                design.Validate();
                int root = count == 1 ? 1 : design.Orbits.Last().Id;
                Assert(Describe(design, root) == expected[count - 1], "template " + count + " has the intended numbered hierarchy");
                Assert(design.Stars.All(star => star.Layout.TerrestrialRadius == 200), "templates keep radius 200");
                foreach (double time in new[] { 0d, 12000, 50000, 100000, 1000000 })
                {
                    MasterVector[] positions = design.Evaluate(18273, time);
                    Assert(positions.Length == count && positions.All(position => position.Length <= MasterDesign.MaxReachAu),
                        "every leaf has exactly one bounded position");
                    Near(0, WeightedCenter(positions, design, 0, count).Length, "template barycenter");
                }
            }
        }

        private static void WeightedOrbits()
        {
            MasterDesign design = MasterDesign.CreateTemplate(4);
            design.Stars[0].MassWeight = 1.7;
            design.Stars[1].MassWeight = 0.8;
            design.Stars[2].MassWeight = 1.1;
            design.Stars[3].MassWeight = 1.4;
            design.Orbits[0].InclinationDegrees = 30;
            design.Orbits[1].InclinationDegrees = -42;
            design.Orbits[2].PhaseDegrees = 240;
            MasterVector[] positions = design.Evaluate(24681357, 19010);
            Near(0, WeightedCenter(positions, design, 0, 4).Length, "unequal-mass barycenter");
            Near(24, (positions[1] - positions[0]).Length, "first inner binary separation");
            Near(24, (positions[3] - positions[2]).Length, "second inner binary separation");
            Near(60, (WeightedCenter(positions, design, 0, 2) - WeightedCenter(positions, design, 2, 2)).Length,
                "outer orbit separates the two child barycenters");
        }

        private static void CircularOrbitTiming()
        {
            MasterDesign design = MasterDesign.CreateTemplate(2);
            MasterVector start = Separation(design, 123, 0);
            MasterVector quarter = Separation(design, 123, 30000);
            MasterVector full = Separation(design, 123, 120000);
            Near(-start.Z, quarter.X, "quarter-turn X");
            Near(start.X, quarter.Z, "quarter-turn Z");
            Near(0, (start - full).Length, "one complete period repeats");
            Near(0, (start - Separation(design, 123, 0)).Length, "same seed and time repeat");
            Assert((start - Separation(design, 456, 0)).Length > 0.1, "another seed changes the phase");

            design.Orbits[0].PhaseDegrees = 90;
            Near(0, (quarter - Separation(design, 123, 0)).Length, "phase offsets match elapsed phase rotation");
            design.Orbits[0].InclinationDegrees = 90;
            MasterVector vertical = Separation(design, 123, 0);
            Near(0, vertical.Z, "polar orbit has no Z displacement");
            Near(quarter.Z, vertical.Y, "positive inclination tilts toward +Y");
        }

        private static void CloneIsIndependent()
        {
            MasterDesign source = MasterDesign.CreateTemplate(3);
            MasterDesign copy = source.Clone();
            copy.Stars[1].Spectrum = MasterSpectrum.M;
            copy.Stars[1].Layout.GasGiantScale = 11;
            copy.Orbits[0].PhaseDegrees = 31;
            copy.Orbits[1].LeftId = 3;
            copy.Orbits[1].RightId = 5;
            // Orbit row order is presentational. Edge IDs identify the structure.
            Array.Reverse(copy.Orbits);
            copy.Validate();
            Assert(source.Stars[1].Spectrum == MasterSpectrum.Vanilla && source.Stars[1].Layout.GasGiantScale == 10 &&
                source.Orbits[0].PhaseDegrees == 0 && source.Orbits[1].LeftId == 5,
                "editing nested clone objects does not change the source");
        }

        private static void RejectsInvalidTrees()
        {
            Reject(2, d => d.Orbits[0].LeftId = 4, "master.orbits[0].leftId");
            Reject(2, d => d.Orbits[0].RightId = 1, "master.orbits[0].rightId");
            Reject(4, d => d.Orbits[2].Id = 5, "master.orbits[2].id");
            Reject(3, d => d.Orbits[1].LeftId = 1, "master.orbits[1].leftId");
            Reject(2, d => d.Orbits = Array.Empty<MasterOrbit>(), "master.orbits");
            Reject(2, d => d.Stars[1].Id = 1, "master.stars[1].id");
            Reject(2, d => d.Orbits[0].LeftId = 5, "master.orbits");
            Reject(3, d =>
            {
                // 5↔6 is a closed component; 3 is a separate apparent root.
                d.Orbits[0].LeftId = 6;
                d.Orbits[0].RightId = 1;
                d.Orbits[1].LeftId = 5;
                d.Orbits[1].RightId = 2;
            }, "master.orbits");
        }

        private static void RejectsInvalidInputs()
        {
            Reject(2, d => d.Stars[0].MassWeight = double.NaN, "master.stars[0].massWeight");
            Reject(2, d => d.Stars[0].Spectrum = MasterSpectrum.M, "master.stars[0].spectrum");
            Reject(2, d => d.Stars[1].Spectrum = (MasterSpectrum)2, "master.stars[1].spectrum");
            Reject(2, d => d.Stars[1].Layout.TerrestrialRadius = 510, "master.stars[1].profile.terrestrialRadius");
            Reject(2, d => d.Orbits[0].SeparationAu = 0, "master.orbits[0].separationAu");
            Reject(2, d => d.Orbits[0].PeriodSeconds = double.PositiveInfinity, "master.orbits[0].periodSeconds");
            Reject(2, d => d.Orbits[0].InclinationDegrees = 91, "master.orbits[0].inclinationDegrees");
            Reject(2, d => d.Orbits[0].PhaseDegrees = 360, "master.orbits[0].phaseDegrees");
            Reject(3, d => d.Orbits[1].SeparationAu = 20, "master.orbits[1].separationAu");
            Reject(4, d => d.Orbits[2].SeparationAu = 80, "master.orbits");
            try { MasterDesign.CreateTemplate(2).Evaluate(0, -1); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == "master.time") { return; }
            throw new InvalidOperationException("Negative simulation time was not rejected.");
        }

        private static void GeneratedHostClearance()
        {
            MasterDesign design = MasterDesign.CreateTemplate(4);
            double occupied = design.ValidateClearance(new[] { 8d, 9, 10, 11 });
            Near(53, occupied, "outer occupied extent includes host planets and child barycenters");
            RejectClearance(design, new[] { 12d, 12, 1, 1 }, "master.orbits[0].separationAu");
            RejectClearance(design, new[] { 1d, 1, 1, double.NaN }, "master.stars[3].extentAu");
            RejectClearance(design, new[] { 1d, 1, 1 }, "master.hostExtentAu");

            // All inner leaf pairs still clear 24 AU, but the outer pair
            // must reserve enough space for both inner-system envelopes.
            design.Orbits[2].SeparationAu = 38;
            RejectClearance(design, new[] { 8d, 9, 10, 11 }, "master.orbits[2].separationAu");
        }

        private static void RejectClearance(MasterDesign design, double[] extent, string path)
        {
            try { design.ValidateClearance(extent); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected occupied clearance rejection at " + path + ".");
        }

        private static MasterVector WeightedCenter(MasterVector[] positions, MasterDesign design, int first, int count)
        {
            MasterVector sum = default;
            double mass = 0;
            for (int i = first; i < first + count; i++)
            {
                sum += positions[i] * design.Stars[i].MassWeight;
                mass += design.Stars[i].MassWeight;
            }
            return sum * (1 / mass);
        }

        private static MasterVector Separation(MasterDesign design, int seed, double time)
        {
            MasterVector[] positions = design.Evaluate(seed, time);
            return positions[1] - positions[0];
        }

        private static string Describe(MasterDesign design, int id)
        {
            if (id <= MasterDesign.MaxStars) return id.ToString();
            MasterOrbit orbit = design.Orbits.Single(row => row.Id == id);
            return "[" + Describe(design, orbit.LeftId) + "," + Describe(design, orbit.RightId) + "]";
        }

        private static void Reject(int count, Action<MasterDesign> change, string path)
        {
            MasterDesign design = MasterDesign.CreateTemplate(count);
            change(design);
            try { design.Validate(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected invalid design at " + path + ".");
        }

        private static void Near(double expected, double value, string description) =>
            Assert(Math.Abs(expected - value) < 0.00000001, description);

        private static void Assert(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }
    }
}
