using System;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class NaturalLayoutPlannerTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("natural layout draws only feasible combinations with their relative weights", WeightedCounts);
            run("natural layout supports one body and audited large counts, capacities and radii", ExpandedLimits);
            run("natural layout reserves the giant birth moon and defers inner moons", PreservesBirth);
            run("natural layout samples the configured size distribution without forcing the maximum", WeightedSizes);
            run("random-size layouts vary primary, giant and satellite radii and protect only the birth moon", RandomSizeWorlds);
            run("natural layout subdocuments are strict and their drafts clone independently", ProfileRoundTrip);
        }

        private static void WeightedCounts()
        {
            PlanetaryLayout layout = PlanetaryLayout.CreatePeripheral();
            layout.Primaries = new WeightedCount(2, 3, new[] { 1, 3 });
            layout.Giants = new WeightedCount(0, 1, new[] { 1, 7 });
            layout.Moons = new WeightedCount(0, 2);
            layout.RockyMoons = new MoonPreference(8, 0);
            layout.GiantMoons = new MoonPreference(1, 1);
            var choices = layout.FeasibleChoices(false).ToArray();
            Check(choices.Length == 6 && choices.Sum(choice => choice.Weight) == 60 &&
                !layout.Allows(2, 0, 1, false) && !layout.Allows(3, 1, 2, false),
                "zero-affinity rocky slots do not enter the six feasible combinations");

            const int samples = 8192;
            int three = 0, giants = 0, moons = 0;
            for (int seed = 1; seed <= samples; seed++)
            {
                BodySpec[] plan = NaturalLayoutPlanner.PlanStar(seed, 1, 412, layout);
                int primaryCount = plan.Count(body => !body.IsMoon);
                int giantCount = plan.Count(body => body.Gas);
                int moonCount = plan.Length - primaryCount;
                Check(layout.Allows(primaryCount, giantCount, moonCount, false), "draw stays in the feasible support");
                if (primaryCount == 3) three++;
                giants += giantCount;
                moons += moonCount;
            }
            Check(Math.Abs(three / (double)samples - .75) < .02 &&
                Math.Abs(giants / (double)samples - 14d / 15d) < .02 &&
                Math.Abs(moons / (double)samples - 7d / 15d) < .02,
                "positive count weights multiply and are normalized over feasible combinations");
        }

        private static void RandomSizeWorlds()
        {
            PlanetaryLayout birth = PlanetaryLayout.CreateBirth();
            birth.Giants = new WeightedCount(3, 3);
            birth.RockySizes = new WeightedCount(2, 10, new[] { 0, 0, 0, 0, 0, 0, 1, 0, 1 });
            birth.GiantSizes = new WeightedCount(3, 8);
            var moonSizes = new System.Collections.Generic.HashSet<int>();
            var rockySizes = new System.Collections.Generic.HashSet<int>();
            var giantSizes = new System.Collections.Generic.HashSet<int>();
            bool variedSiblings = false;
            for (int seed = 1; seed <= 64; seed++)
            {
                BodySpec[] plan = NaturalLayoutPlanner.PlanStar(seed, 0, 157, birth);
                BodySpec[] replay = NaturalLayoutPlanner.PlanStar(seed, 0, 157, birth.Clone());
                Check(replay.Select(b => b.SizeSteps).SequenceEqual(plan.Select(b => b.SizeSteps)), "deterministic replay");
                foreach (BodySpec b in plan)
                {
                    if (b.Birth) Check(b.Index == 2 && b.SizeSteps == 2 && b.TerrestrialRadius == 200, "protected birth radius");
                    else if (b.Gas)
                    {
                        Check(birth.GiantSizes.Allows(b.SizeSteps), "giant draw");
                        giantSizes.Add(b.SizeSteps);
                    }
                    else
                    {
                        Check(birth.RockySizes.Allows(b.SizeSteps), "rocky draw must obey its enabled weights");
                        (b.IsMoon ? moonSizes : rockySizes).Add(b.SizeSteps);
                    }
                }
                variedSiblings |= plan.Where(b => b.IsMoon && !b.Birth).GroupBy(b => b.ParentIndex)
                    .Any(group => group.Select(b => b.SizeSteps).Distinct().Count() > 1);
            }
            Check(variedSiblings && moonSizes.SetEquals(new[] { 8, 10 }) && rockySizes.SetEquals(moonSizes) &&
                giantSizes.Count == 6, "all requested sizes occur, including different moons on one parent");
            birth.RockySizes = new WeightedCount(8, 10, new[] { 0, 0, 1 });
            Reject(() => birth.Validate(true, requireExact: true), "planetaryLayout.rockySizes");
        }

        private static void ExpandedLimits()
        {
            PlanetaryLayout small = PlanetaryLayout.CreatePeripheral(randomizeAllSizes: false);
            small.Primaries = new WeightedCount(1, 1);
            small.Giants = new WeightedCount(0, 0);
            small.Moons = new WeightedCount(0, 0);
            BodySpec[] tiny = NaturalLayoutPlanner.PlanStar(8, 1, -1, small);
            Check(tiny.Length == 1 && !tiny[0].Gas && !tiny[0].IsMoon, "a lone rocky primary may have no moons");
            small.Giants = new WeightedCount(1, 1);
            small.GiantSizes = new WeightedCount(10, 10);
            BodySpec[] giantOnly = NaturalLayoutPlanner.PlanStar(8, 1, -1, small);
            Check(giantOnly.Length == 1 && giantOnly[0].Gas && giantOnly[0].SizeSteps == 10 && giantOnly[0].GasScale == 50,
                "an outer system may contain only a 5× gas or ice giant");

            PlanetaryLayout large = PlanetaryLayout.CreatePeripheral(randomizeAllSizes: false);
            large.Primaries = new WeightedCount(16, 16);
            large.Giants = new WeightedCount(3, 3);
            large.Moons = new WeightedCount(16, 16);
            large.RockySizes = new WeightedCount(10, 10);
            large.GiantSizes = new WeightedCount(10, 10);
            large.RockyMoons = new MoonPreference(8, 0);
            large.GiantMoons = new MoonPreference(8, 1000);
            BodySpec[] full = NaturalLayoutPlanner.PlanStar(8, 2, int.MinValue, large);
            Check(full.Length == 32 && full.Count(body => body.Gas) == 3 &&
                full.Where(body => !body.IsMoon).Select(body => body.OrbitIndex).SequenceEqual(Enumerable.Range(1, 16)),
                "larger counts are within the new audited settings limits");
            foreach (BodySpec moon in full.Where(body => body.IsMoon))
                Check(full[moon.ParentIndex].Gas && moon.ParentIndex < moon.Index && moon.SizeSteps == 2,
                    "zero affinity excludes rocky parents and moons stay at 1×");
            Check(full.Where(body => body.IsMoon).GroupBy(body => body.ParentIndex)
                .All(children => children.Count() <= 8 &&
                    children.Select(moon => moon.MoonSlot).SequenceEqual(Enumerable.Range(1, children.Count()))) &&
                full.Any(body => body.MoonSlot > 3), "moon slots are contiguous and enforce each configured parent's cap");
            large.Moons = new WeightedCount(17, 17);
            Reject(() => large.Validate(false), "planetaryLayout");
        }

        private static void PreservesBirth()
        {
            PlanetaryLayout home = PlanetaryLayout.CreateBirth(randomizeAllSizes: false);
            home.Primaries = new WeightedCount(4, 4);
            home.Moons = new WeightedCount(10, 10);
            home.RockyMoons = new MoonPreference(3, 1000);
            home.GiantMoons = new MoonPreference(1, 0);
            BodySpec[] plan = NaturalLayoutPlanner.PlanStar(8, 0, -11, home);
            Check(!plan[0].Gas && plan[1].Gas && plan[1].OrbitIndex == 2 && plan[2].Birth && plan[2].ParentIndex == 1 &&
                plan[2].SizeSteps == 2 && plan[2].TerrestrialRadius == 200 &&
                plan[2].MoonSlot == 1 && plan.Count(body => body.Birth) == 1,
                "the reserved Ocean 1 daughter is the first moon even with zero giant affinity");
            Check(plan[3].IsMoon && plan[3].ParentIndex == 0 && plan[3].MoonSlot == 1 &&
                plan.Last().PrimaryOrdinal == 4, "inner moons follow the birth giant and the final body retains the outermost rank");

            home.Primaries = new WeightedCount(2, 2);
            home.Moons = new WeightedCount(2, 2);
            Reject(() => home.Validate(true, requireExact: true), "planetaryLayout");
            home.Moons = new WeightedCount(1, 1);
            plan = NaturalLayoutPlanner.PlanStar(8, 0, -11, home);
            Check(plan.Length == 3 && plan[2].Birth, "two primary systems allow the outer giant's single moon");
            home.RockySizes = new WeightedCount(2, 3);
            Reject(() => home.Validate(true, requireExact: true), "planetaryLayout");
            home.RockySizes = new WeightedCount(2, 2);
            home.Giants = new WeightedCount(0, 1);
            Reject(() => home.Validate(true, requireExact: true), "planetaryLayout");
        }

        private static void WeightedSizes()
        {
            PlanetaryLayout layout = PlanetaryLayout.CreatePeripheral();
            layout.Primaries = new WeightedCount(1, 1);
            layout.Giants = new WeightedCount(0, 0);
            layout.Moons = new WeightedCount(0, 0);
            layout.RockySizes = new WeightedCount(2, 10, new[] { 40, 0, 0, 0, 0, 0, 0, 0, 1 });
            int high = 0;
            for (int seed = 1; seed <= 2048; seed++)
            {
                BodySpec first = NaturalLayoutPlanner.PlanStar(seed, 1, 122, layout).Single();
                BodySpec repeat = NaturalLayoutPlanner.PlanStar(seed, 1, 122, layout).Single();
                Check(first.SizeSteps == repeat.SizeSteps && (first.SizeSteps == 2 || first.SizeSteps == 10),
                    "frozen layout quantile is reproducible and respects zero weight exclusions");
                if (first.SizeSteps == 10) high++;
            }
            Check(high >= 20 && high <= 80, "the 5× endpoint is reachable at its own relative weight");
        }

        private static void ProfileRoundTrip()
        {
            PlanetaryLayout original = PlanetaryLayout.CreatePeripheral();
            PlanetaryLayout copy = original.Clone();
            copy.RockySizes.Weights[0]++;
            copy.GiantMoons.Capacity--;
            Check(original.RockySizes.Weights[0] != copy.RockySizes.Weights[0] &&
                original.GiantMoons.Capacity != copy.GiantMoons.Capacity, "editor copies own their settings");
            string canonical = original.ToJson().ToJson();
            Check(PlanetaryLayout.FromJson(JsonValue.Parse(canonical)).ToJson().ToJson() == canonical,
                "validated fields round-trip without drift");
            Reject(() => PlanetaryLayout.FromJson(JsonValue.Parse(canonical).Add("unrecognized", JsonValue.Null())),
                "planetaryLayout");
            copy.Moons.Weights = new[] { 0 };
            Reject(() => copy.Validate(false), "planetaryLayout.moons.weights");
        }

        private static void Reject(Action action, string path)
        {
            try { action(); }
            catch (TitanWorldsGenerationException error) when (error.DataPath == path) { return; }
            throw new InvalidOperationException("Expected a validation error at " + path);
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }
    }
}
