using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class CombatHiveOrbitTests
    {
        private static readonly float[] StockHints = { 0.4f, 0.55f, 0.7f, 0.83f, 1f, 1.2f, 1.4f, 1.58f,
            1.72f, 1.9f, 2.11f, 2.29f, 2.5f, 2.78f, 3.02f, 3.3f, 3.6f, 3.9f };

        internal static void Register(Action<string, Action> run)
        {
            run("combat reserves eight separated hive rings beyond exhausted stock slots", DenseAndWidened);
            run("combat can recover capacity by discarding preferred stock radii", BacktrackStockPreferences);
            run("combat hive draw depends on host and frozen input, not traversal order", IndependentHosts);
            run("combat hive candidate exhaustion reports the first unsupported slot and bounds", Exhausted);
            run("combat frozen hive plans reject missing or duplicate slots and nonfinite records", FrozenShape);
            run("combat envelopes include real giant, moon and compact disk clearance",
                P5DysonUiTests.WithReferences(NativeEnvelopes));
            run("combat neighbor verification catches a foreign primary outside its midpoint",
                P5DysonUiTests.WithReferences(NeighborClearance));
        }

        private static void DenseAndWidened()
        {
            // An enlarged central group and packed planet envelopes exhaust all
            // vanilla candidates, but the still-local exterior has room for all eight.
            var occupied = new[] { new CombatRadialBand(100, 0, 3.9),
                new CombatRadialBand(112, 4.18, 4.55), new CombatRadialBand(118, 5.1, 5.45) };
            CombatHiveOrbit[] plan = Plan(1, 10, 45, occupied);
            Check(plan.Length == 8 && plan[0].RadiusAu >= 3.9 + CombatHiveOrbitPlanner.BodyClearanceAu,
                "first legal hive lies outside the occupied native hint range");
            AssertClearance(plan, occupied);
            foreach (CombatHiveOrbit slot in plan)
            {
                double radius = slot.RadiusAu;
                double expected = Math.Sqrt(39.47841760435743 * radius * radius * radius / (5.415420796208153e-06 * 4.5));
                Check(expected == slot.PeriodSeconds, "native combat orbital period");
            }
        }

        private static void BacktrackStockPreferences()
        {
            // A stock hint at 0.55 AU would force the remaining seven rings past
            // this tight outer bound. Earliest-first can fit the exact slot count.
            var occupied = new[] { new CombatRadialBand(100, 0, 0.03) };
            CombatHiveOrbit[] plan = CombatHiveOrbitPlanner.Plan(1, 12345678, 10, 4.5, 1, 4.28, occupied,
                new[] { 0.55f });
            Check(plan[0].RadiusAu < 0.31 && plan[7].RadiusAu < 4, "earliest-fit fallback restores feasible capacity");
            AssertClearance(plan, occupied);
        }

        private static void IndependentHosts()
        {
            var occupied = new[] { new CombatRadialBand(100, 0, 0.12), new CombatRadialBand(104, 1.0, 1.33) };
            CombatHiveOrbit[] first = Plan(1, 10, 45, occupied);
            CombatHiveOrbit[] second = Plan(2, 10, 45, occupied);
            Check(first.Zip(Plan(1, 10, 45, occupied), (left, right) => left.Matches(right)).All(equal => equal),
                "no shared RNG state");
            Check(first.Zip(second, (left, right) => left.RadiusAu == right.RadiusAu &&
                left.PhaseDegrees != right.PhaseDegrees).All(valid => valid), "host-specific native pose seed");
            Check(Fingerprint(first) == Fingerprint(Plan(1, 10, 45, occupied)), "frozen exact float values");
        }

        private static void Exhausted()
        {
            try { Plan(19, 10, 3, new[] { new CombatRadialBand(1900, 0, 2.35) }); }
            catch (TitanWorldsGenerationException e) when (e.DataPath == "host 19, hive slot 2" &&
                e.Reason.Contains("AU") && e.Reason.Contains("Available")) { return; }
            throw new InvalidOperationException("No-space candidate search should fail with useful bounds.");
        }

        private static void FrozenShape()
        {
            CombatHiveOrbit[] plan = Plan(1, 10, 45, new[] { new CombatRadialBand(100, 0, 0.12) });
            Reject(() => CombatHiveOrbitPlanner.ValidateFrozen(1, plan.Take(7).ToArray()), "host 1, hive slot 1");
            CombatHiveOrbit second = plan[1];
            plan[1] = plan[0];
            Reject(() => CombatHiveOrbitPlanner.ValidateFrozen(1, plan), "host 1, hive slot 2");
            plan[1] = new CombatHiveOrbit(second.RadiusAu, second.InclinationDegrees, second.LongitudeDegrees,
                float.NaN, second.PeriodSeconds);
            Reject(() => CombatHiveOrbitPlanner.ValidateFrozen(1, plan), "host 1, hive slot 2");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeEnvelopes()
        {
            var host = new StarData { id = 7, index = 6, type = EStarType.BlackHole, radius = 3, acdiskRadius = 15 };
            var rock = new PlanetData { id = 701, index = 0, radius = 200, scale = 5, orbitRadius = 0.35f };
            var gas = new PlanetData { id = 702, index = 1, radius = 80, scale = 50, orbitRadius = 1.3f, type = EPlanetType.Gas };
            var moon = new PlanetData { id = 703, index = 2, radius = 200, scale = 1, orbitRadius = 0.28f,
                orbitAround = 2, orbitAroundPlanet = gas };
            host.planets = new[] { rock, gas, moon };
            host.planetCount = host.planets.Length;
            CombatRadialBand[] occupied = ExpandedSystemGenerator.CombatBands(host, null);

            Check(occupied.Length == 3, "star and two independently orbiting systems");
            Near(0.3, occupied[0].OuterAu);
            Near(rock.orbitRadius + 0.025, occupied[1].OuterAu);
            Near(gas.orbitRadius - moon.orbitRadius - 0.005, occupied[2].InnerAu);
            Near((double)gas.orbitRadius + moon.orbitRadius + 0.005, occupied[2].OuterAu);
            Check(occupied[2].AstroId == 703, "limiting moon remains a real native astro target");
            AssertClearance(Plan(7, 10, 45, occupied), occupied);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NeighborClearance()
        {
            const double distanceAu = 10;
            var galaxy = new GalaxyData
            {
                starCount = 2,
                stars = new[] { Neighbor(1, 0), Neighbor(2, distanceAu) }
            };
            var world = new P2Contract { UsesCombatLayout = true };
            ExpandedSystemGenerator.ValidateCombatNeighbors(galaxy, world);
            galaxy.stars[1].planets[0].orbitRadius = (float)(distanceAu - galaxy.stars[0].hiveAstroOrbits[7].orbitRadius);
            Reject(() => ExpandedSystemGenerator.ValidateCombatNeighbors(galaxy, world), "host 1, hive slot 8");
        }

        private static StarData Neighbor(int id, double distanceAu)
        {
            var host = new StarData
            {
                id = id, index = id - 1, type = EStarType.MainSeqStar, radius = 1,
                uPosition = new VectorLF3(distanceAu * SizeOrbitPlanner.UnitsPerAu, 0, 0),
                planets = new[] { new PlanetData { id = id * 100 + 1, index = 0, radius = 200, scale = 1, orbitRadius = 1.0f } },
                planetCount = 1
            };
            CombatRadialBand[] bands = ExpandedSystemGenerator.CombatBands(host, null);
            host.hiveAstroOrbits = Array.ConvertAll(Plan(id, 10, 5, bands),
                orbit => new AstroOrbitData { orbitRadius = orbit.RadiusAu });
            return host;
        }

        private static CombatHiveOrbit[] Plan(int host, int seed, double bound, CombatRadialBand[] occupied) =>
            CombatHiveOrbitPlanner.Plan(host, 12345678, seed, 4.5, 1, bound, occupied, StockHints);

        private static void AssertClearance(CombatHiveOrbit[] plan, CombatRadialBand[] occupied)
        {
            for (int slot = 0; slot < plan.Length; slot++)
            {
                foreach (CombatRadialBand band in occupied)
                    Check(band.AvailableAt(plan[slot].RadiusAu) >= 0.275, "every phase clears stellar and planetary bands");
                if (slot > 0)
                    Check((double)plan[slot].RadiusAu - plan[slot - 1].RadiusAu >= 0.525, "separate hive reserves");
            }
        }

        private static string Fingerprint(CombatHiveOrbit[] orbits) => string.Join(",", orbits.Select(orbit =>
            BitConverter.SingleToInt32Bits(orbit.RadiusAu) + ":" + BitConverter.SingleToInt32Bits(orbit.PhaseDegrees) + ":" +
            BitConverter.DoubleToInt64Bits(orbit.PeriodSeconds)));

        private static void Near(double expected, double found) => Check(Math.Abs(expected - found) < 1e-7,
            FormattableString.Invariant($"expected {expected:R}, found {found:R}"));

        private static void Reject(Action action, string path)
        {
            try { action(); }
            catch (TitanWorldsGenerationException e) when (e.DataPath == path) { return; }
            throw new InvalidOperationException("Expected rejection at " + path);
        }

        private static void Check(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }
    }
}
