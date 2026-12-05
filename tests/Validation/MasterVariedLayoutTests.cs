using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class MasterVariedLayoutTests
    {
        private const int WitnessGalaxySeed = 12345678;

        internal static void Register(Action<string, Action> run)
        {
            run("Master varied sizes reach 1×, 2× and 5× ceilings and use stable seed streams", SizeCeilings);
            run("Master moon allocation preserves birth, totals and lunar capacities for every supported count", MoonCapacity);
            run("Master 5× giant with three moons settles and restores alongside eight combat hive slots", CombatClearance);
            run("Master layout statistics cover 128 fixed host seeds and show size-weighted moon clustering", Statistics);
            run("Master layout reports a map witness from a fixed vanilla galaxy seed",
                P5DysonUiTests.WithReferences(MapWitness));
        }

        private static P2Profile Profile(int steps = 10, int giants = 1, int bodies = 15, int moons = 6, int cap = 3)
        {
            P2Profile profile = P2Profile.CreateNewGeneration();
            profile.GeneratorVersionStamp = P2Profile.MasterVariedSurfaceGeneratorVersion;
            profile.TerrestrialSizeSteps = steps;
            profile.GiantSizeSteps = steps;
            profile.GasGiantsPerSystem = giants;
            profile.BodiesPerSystem = bodies;
            profile.MoonsPerSystem = moons;
            profile.MaxMoonsPerParent = cap;
            return profile;
        }

        private static void SizeCeilings()
        {
            foreach (int steps in new[] { 2, 4, 10 })
            {
                P2Profile profile = Profile(steps);
                int maximum = 100 * steps;
                var fingerprints = new HashSet<string>();
                var uniqueMaximumOrbits = new HashSet<int>();
                for (int seed = 1; seed <= 64; seed++)
                {
                    foreach (int star in new[] { 0, 5 })
                    {
                        BodySpec[] plan = LayoutPlanner.PlanStar(star, seed, profile);
                        BodySpec[] rocky = plan.Where(p => !p.Gas && !p.IsMoon).ToArray();
                        Check(rocky.All(p => p.TerrestrialRadius >= 200 && p.TerrestrialRadius <= maximum &&
                            p.TerrestrialRadius % 100 == 0), "every rocky primary occupies a legal radius step");
                        Check(rocky.Max(p => p.TerrestrialRadius) == maximum, "every host reaches its cap");
                        Check(steps == 2 || rocky.Any(p => p.TerrestrialRadius < maximum), "positive spread");
                        BodySpec[] largest = rocky.Where(p => p.TerrestrialRadius == maximum).ToArray();
                        if (largest.Length == 1) uniqueMaximumOrbits.Add(largest[0].OrbitIndex);
                        string first = Fingerprint(plan);
                        Check(first == Fingerprint(LayoutPlanner.PlanStar(star, seed, profile)), "repeatable seed");
                        fingerprints.Add(first);
                    }
                }
                Check(fingerprints.Count > 2, "different seeds vary topology or radius");
                if (steps > 2)
                    Check(uniqueMaximumOrbits.Any(orbit => orbit > 3 && orbit < 9), "a single largest planet can be interior");
            }

            P2Profile oneRock = Profile(10, giants: 2, bodies: 10, moons: 7);
            BodySpec onlyRock = LayoutPlanner.PlanStar(0, 7, oneRock).Single(p => !p.IsMoon && !p.Gas);
            Check(onlyRock.TerrestrialRadius == 1000, "a lone ordinary rock reaches the cap");

            P2Profile fixedProfile = Profile(8);
            fixedProfile.GeneratorVersionStamp = P2Profile.SurfaceGeneratorVersion;
            BodySpec[] fixedPlan = LayoutPlanner.PlanStar(0, 19, fixedProfile);
            Check(fixedPlan.Where(p => !p.Gas && !p.IsMoon).All(p => p.TerrestrialRadius == 800) &&
                fixedPlan.Where(p => p.IsMoon).Select(p => p.ParentOrdinal).SequenceEqual(new[] { 1, 2, 3, 4, 5, 6 }) &&
                fixedPlan.Single(p => p.Birth).Index == 1, "gen-5 keeps its fixed radii and historical parent order");
            Check(Fingerprint(fixedPlan) == Fingerprint(LayoutPlanner.PlanStar(0, 20, fixedProfile)),
                "gen-5 layout does not depend on the star seed");
        }

        private static void MoonCapacity()
        {
            for (int cap = 1; cap <= 3; cap++)
            for (int giants = 1; giants <= 2; giants++)
            for (int bodies = P2Profile.MinimumBodies; bodies <= P2Profile.MaximumBodies; bodies++)
            for (int primaries = giants + 1; primaries <= P2Profile.MaximumPrimaries; primaries++)
            {
                int moons = bodies - primaries;
                if (moons < 1 || moons > primaries * cap) continue;
                var profile = Profile(4, giants, bodies, moons, cap);
                foreach (int star in new[] { 0, 12 })
                {
                    BodySpec[] plan = LayoutPlanner.PlanStar(star, 77, profile);
                    LayoutPlanner.Validate(plan, profile, star);
                    var childGroups = plan.Where(p => p.IsMoon).GroupBy(p => p.ParentIndex).ToArray();
                    foreach (var children in childGroups)
                    {
                        Check(children.Select(p => p.MoonSlot).SequenceEqual(Enumerable.Range(1, children.Count())),
                            "parent's moon slots are contiguous in plan order");
                        Check(children.All(p => p.TerrestrialRadius == SizeChoices.RockyBaselineRadius), "1× moons");
                    }
                    Check(cap == 1 || moons < 2 || childGroups.Any(g => g.Count() > 1), "repeat allocation when allowed");
                    if (star == 0)
                    {
                        BodySpec firstMoon = plan.First(p => p.IsMoon);
                        Check(firstMoon.Index == 2 && firstMoon.Birth && firstMoon.MoonSlot == 1 &&
                            firstMoon.ParentIndex == 1 && plan[1].Gas, "native birth is astro 103 and orbits giant 102");
                    }
                }
            }
        }

        private static void CombatClearance()
        {
            P2Profile profile = Profile(10, giants: 2, bodies: 16, moons: 12);
            BodySpec[] plan = LayoutPlanner.PlanStar(0, 42, profile);
            var giant = plan[1];
            int giantRadius = (int)SizeChoices.EffectiveRadius(PlanetSizeCategory.GasGiant, profile.GiantSizeSteps);
            const double starRadius = 9000;
            const double au = SizeOrbitPlanner.UnitsPerAu;
            var bodies = plan.Select(p => new SizeOrbitBody(p.Index + 101, p.IsMoon ? p.ParentIndex : -1,
                p.Gas ? giantRadius : p.TerrestrialRadius,
                p.IsMoon ? (1600f * p.MoonSlot + 200 + (plan[p.ParentIndex].Gas ? giantRadius :
                    plan[p.ParentIndex].TerrestrialRadius)) / (float)au : 0.3f + p.OrbitIndex * 0.1f)).ToArray();
            float[] orbits = SizeOrbitPlanner.Settle(1, starRadius, bodies, restore: false);
            var giantMoons = plan.Where(p => p.IsMoon && p.ParentIndex == giant.Index).ToArray();
            Check(giantMoons.Length == 3 && giantRadius == 4000, "4000-unit giant with three local moon orbits");
            double previousEdge = giantRadius;
            foreach (BodySpec moon in giantMoons)
            {
                double orbitalDistance = orbits[moon.Index] * au;
                Check(orbitalDistance - moon.TerrestrialRadius - previousEdge >= SizeOrbitPlanner.SurfaceGap,
                    "giant and satellite surfaces clear adjacent tracks");
                previousEdge = orbitalDistance + moon.TerrestrialRadius;
            }
            var frozen = bodies.Select((body, j) =>
                new SizeOrbitBody(body.Id, body.ParentIndex, body.SurfaceRadius, orbits[j])).ToArray();
            Check(orbits.SequenceEqual(SizeOrbitPlanner.Settle(1, starRadius, frozen, restore: true)),
                "restoring the frozen moon envelope preserves the float orbits");

            var bands = new List<CombatRadialBand> { new CombatRadialBand(100, 0, starRadius / au) };
            foreach (BodySpec primary in plan.Where(p => !p.IsMoon))
            {
                double extent = bodies[primary.Index].SurfaceRadius / au;
                foreach (BodySpec moon in plan.Where(p => p.IsMoon && p.ParentIndex == primary.Index))
                    extent = Math.Max(extent, orbits[moon.Index] + bodies[moon.Index].SurfaceRadius / au);
                double orbit = orbits[primary.Index];
                bands.Add(new CombatRadialBand(bodies[primary.Index].Id, orbit - extent, orbit + extent));
            }
            CombatHiveOrbit[] hives = CombatHiveOrbitPlanner.Plan(1, 17, 42, 4.5, 1, 22, bands, Array.Empty<float>());
            Check(hives.Length == 8 && hives.All(ring => bands.All(band =>
                band.AvailableAt(ring.RadiusAu) >= CombatHiveOrbitPlanner.BodyClearanceAu)),
                "eight hive orbits clear every settled planet and moon envelope");
        }

        private static void Statistics()
        {
            foreach (int steps in new[] { 2, 4, 10 })
            {
                P2Profile profile = Profile(steps, giants: 2);
                profile.GiantSizeSteps = 2;
                var rockySizes = new SortedDictionary<int, int>();
                var counts = new SortedDictionary<(bool Gas, int Radius), int[]>();
                for (int seed = 37001; seed <= 37128; seed++)
                {
                    foreach (int host in new[] { 0, 7, 14, 19 })
                    {
                        BodySpec[] plan = LayoutPlanner.PlanStar(host, seed, profile);
                        foreach (BodySpec parent in plan.Where(p => !p.IsMoon))
                        {
                            int radius = parent.Gas ? 800 : parent.TerrestrialRadius;
                            if (!parent.Gas)
                            {
                                rockySizes.TryGetValue(radius, out int prior);
                                rockySizes[radius] = prior + 1;
                            }
                            var key = (parent.Gas, radius);
                            if (!counts.TryGetValue(key, out int[] bins))
                                counts.Add(key, bins = new int[4]);
                            bins[plan.Count(p => p.IsMoon && p.ParentIndex == parent.Index)]++;
                        }
                    }
                }
                double MultiFraction(int[] bins) => (double)(bins[2] + bins[3]) / bins.Sum();
                Check(MultiFraction(counts[(true, 800)]) > MultiFraction(counts[(false, 200)]),
                    "giant parents host multiple moons more often than 200-unit rocky parents");
                if (steps > 2)
                    Check(MultiFraction(counts[(false, steps * 100)]) > MultiFraction(counts[(false, 200)]),
                        "large rocky parents host multiple moons more often than 200-unit rocky parents");
                string radiusCounts = string.Join(",", rockySizes.Select(pair => $"{pair.Key}:{pair.Value}"));
                string parentCounts = string.Join(",", counts.Select(pair =>
                    $"{(pair.Key.Gas ? "giant" : "rock")}-{pair.Key.Radius}:{string.Join("/", pair.Value)}"));
                Console.WriteLine($"TW_MASTER_LAYOUT ceiling={steps / 2.0} seeds=37001..37128 hosts=1,8,15,20 " +
                    $"rockyRadiusCounts={radiusCounts} parentMoonCounts[0/1/2/3]={parentCounts}");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MapWitness()
        {
            var fixture = GalacticCentralContractTests.Generate(WitnessGalaxySeed, 20, 3);
            try
            {
                P2Profile profile = Profile(10);
                profile.GiantSizeSteps = 2;
                int starSeed = fixture.Galaxy.stars[0].seed;
                BodySpec[] plan = LayoutPlanner.PlanStar(0, starSeed, profile);
                string witness = string.Join(" ", plan.Where(p => !p.IsMoon).Select(p =>
                    $"{101 + p.Index}:{(p.Gas ? 800 : p.TerrestrialRadius)}:" +
                    $"[{string.Join(",", plan.Where(m => m.IsMoon && m.ParentIndex == p.Index).Select(m => 101 + m.Index))}]"));
                Console.WriteLine($"TW_MASTER_LAYOUT_MAP galaxySeed={WitnessGalaxySeed} host=100 starSeed={starSeed} " +
                    $"template=3 rockyCeiling=5 giantMultiplier=1 bodies=15 moons=6 cap=3 parent:radius:[moons] {witness}");
            }
            finally { CentralMultiStarRuntime.Unregister(fixture.Galaxy); }
        }

        private static string Fingerprint(BodySpec[] plan) => string.Join(";", plan.Select(p =>
            $"{p.Index},{p.OrbitIndex},{p.ParentIndex},{p.IsMoon},{p.Birth},{p.TerrestrialRadius}"));

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }
    }
}
