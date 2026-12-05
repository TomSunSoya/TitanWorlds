using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class CentralMultiStarTests
    {
        internal static void Register(Action<string, Action> run)
        {
            CentralStarValueTests.Register(run);
            run("central two, three and four star designs keep mass-weighted offsets and native periods",
                P5DysonUiTests.WithReferences(Motion));
            run("central hierarchy rejects short intervals, overlapping stars and insufficient Dyson space",
                P5DysonUiTests.WithReferences(Boundaries));
            run("central v5 freezes members, axes, stellar quantities and host-only layout",
                P5DysonUiTests.WithReferences(RoundTrip));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Motion()
        {
            for (int memberCount = 2; memberCount <= 4; memberCount++)
            {
                MasterDesign design = MasterDesign.CreateCentralTemplate(memberCount);
                design.Orbits[0].PeriodMultiplier = 2;
                var members = Members(design);
                var central = new CentralMultiStarContract(design, 12345678, members);
                double a = design.Orbits[0].SeparationAu;
                double innerMass = (double)members[0].Mass + members[1].Mass;
                double period = 2 * Math.Sqrt(39.47841760435743 * a * a * a / (MasterDesign.DspGravityConstant * innerMass));
                Near(period, central.Orbits[0].PeriodSeconds, 1e-10, "native Kepler period and slowdown");
                for (long tick = 0; tick <= 722353; tick += 6869)
                {
                    MasterVector[] positions = central.PositionsAt(tick);
                    MasterVector weighted = default;
                    for (int i = 0; i < positions.Length; i++) weighted += positions[i] * members[i].Mass;
                    Near(0, weighted.Length, 1e-14, "center of mass remains fixed");
                    Near(a, (positions[1] - positions[0]).Length, 1e-14, "primary pair keeps its authored separation");
                }
                Check(central.PositionsAt(120)[0].Length > 0 && (central.PositionsAt(120)[0] - central.PositionsAt(240)[0]).Length > 0,
                    "A is visually offset and its motion advances with ticks");
                Near(members.Sum(member => (double)member.Mass), central.TotalMass, 2e-7, "total native host mass");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Boundaries()
        {
            MasterDesign quad = MasterDesign.CreateCentralTemplate(4);
            double saved = quad.Orbits[2].SeparationAu;
            quad.Orbits[2].SeparationAu = 0.25;
            Reject(quad.Validate, "master.orbits[2].separationAu");
            quad.Orbits[2].SeparationAu = saved;
            quad.Orbits[0].SeparationAu = 0.01;
            Reject(quad.Validate, "master.orbits[0].separationAu");

            MasterDesign binary = MasterDesign.CreateCentralTemplate(2);
            binary.Orbits[0].SeparationAu = 0.02;
            Reject(() => new CentralMultiStarContract(binary, 4, Members(binary)), "master.orbits[0].separationAu");
            binary.Orbits[0].SeparationAu = 0.1;
            var central = new CentralMultiStarContract(binary, 4, Members(binary));
            Reject(() => central.SetPlanetLimits(0.15, 0.13), "central.innermostOrbitAu");
            // The planet clears the empirical limit while its envelope leaves
            // no safe layer outside the stars.
            Reject(() => central.SetPlanetLimits(0.27, central.StellarEdgeAu + 0.001), "central.dyson");
            central.SetPlanetLimits(0.55, 0.41);
            Check(central.MinimumDysonAu >= central.StellarEdgeAu && central.MaximumDysonAu <= 0.41,
                "legal shells encompass every star and clear the nearest planet");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RoundTrip()
        {
            P2Profile layout = P2Profile.CreateNewGeneration();
            P2Contract world = SizeMultiplierTests.CreateContract(layout, false, true);
            world.Master = MasterDesign.CreateCentralTemplate(4);
            world.Master.Stars[1].Layout.TerrestrialSizeSteps = 10;
            CentralStarMember[] members = Members(world.Master);
            world.Central = new CentralMultiStarContract(world.Master, world.Input.Seed, members);
            world.Central.SetPlanetLimits(world.Stars[0]);
            world.InputFingerprint = P2ContractJson.ComputeInputFingerprint(world);
            world.ContractSha256 = P2ContractJson.ComputeContractSha256(world);
            JsonValue encoded = P2ContractJson.FromRoundTrip(world);
            P2Contract restored = P2ContractJson.FromJson(encoded);
            Check(encoded.Get("schemaVersion").AsInt() == 5 && restored.HasCentralMultiStar && !restored.HasMovingHierarchy,
                "v5 central has no wide motion record");
            Check(ReferenceEquals(restored.LayoutFor(1), restored.Profile), "only real birth host gets the central planet layout");
            Check(P2ContractJson.ComputeInputFingerprint(restored) == world.InputFingerprint &&
                P2ContractJson.ComputeContractSha256(restored) == world.ContractSha256, "same frozen preview/save fingerprints");
            var before = world.Central.PositionsAt(360123);
            var after = restored.Central.PositionsAt(360123);
            for (int i = 0; i < before.Length; i++) Near(0, (before[i] - after[i]).Length, 0, "cold tick position is exact");
            string xml = encoded.ToJson();
            Reject(() => P2ContractJson.FromJson(JsonValue.Parse(xml.Replace("\"version\":\"titanworlds-central-1\"",
                "\"version\":\"invalid\""))), "central.version");
            Reject(() => P2ContractJson.FromJson(JsonValue.Parse(xml.Replace("\"totalMass\":" + JsonValue.Number(restored.Central.TotalMass).ToJson(),
                "\"totalMass\":99"))), "central");
        }

        private static CentralStarMember[] Members(MasterDesign design)
        {
            var result = new CentralStarMember[design.Stars.Length];
            for (int i = 0; i < result.Length; i++)
            {
                bool m = design.Stars[i].Spectrum == MasterSpectrum.M;
                result[i] = new CentralStarMember(new StarData
                {
                    seed = 73 + i, type = EStarType.MainSeqStar, spectr = m ? ESpectrType.M : i == 0 ? ESpectrType.G : ESpectrType.K,
                    radius = m ? 0.65f : 1f, mass = m ? 0.45f : 1f, luminosity = m ? 0.25f : 1f,
                    lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.28f
                });
            }
            return result;
        }

        private static void Reject(Action action, string path)
        {
            try { action(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected validation error at " + path);
        }

        private static void Near(double expected, double actual, double tolerance, string detail) =>
            Check(Math.Abs(expected - actual) <= tolerance, detail + " expected=" + expected + " actual=" + actual);
        private static void Check(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException(detail);
        }
    }
}
