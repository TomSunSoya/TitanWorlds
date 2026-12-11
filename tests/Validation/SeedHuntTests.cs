using System;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Preview;

namespace TitanWorlds.ValidationTests
{
    internal static class SeedHuntTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("seed hunt preview freezes snapshot metadata and birth-relative distance", PreviewMetadata);
            run("seed hunt tolerates missing synthetic snapshot fields and empty scopes", MissingData);
            run("seed hunt distinguishes every vanilla rocky theme and liquid", Themes);
            run("seed hunt matches exact comma-delimited singularities and rotations", Singularities);
            run("seed hunt classifies native host types and spectra", HostFeatures);
            run("seed hunt recognizes real central companions and multiplicities", P5DysonUiTests.WithReferences(CompanionFeatures));
            run("seed hunt counts rocky bodies in scope and picks deterministic targets", RockyQuota);
            run("seed hunt combines star and body filters on the selected target", CombinedConditions);
            run("seed hunt selects the planet with a guaranteed reserve", P5DysonUiTests.WithReferences(GuaranteedReserve));
            run("seed hunt validates ranges, filter values and criteria copies", CriteriaValidation);
            run("seed hunt wraps, skips failures and freezes criteria at start", SessionMatch);
            run("seed hunt cancellation, exhaustion and restart preserve attempt limits", SessionEndStates);
        }

        private static void PreviewMetadata()
        {
            var planet = new PlanetSnapshot
            {
                Id = 201, Type = "Ocean", Theme = 6, Singularity = "LaySide, ClockwiseRotate",
                Luminosity = 1.125, WaterItemId = 1000, RealRadius = 200
            };
            StarSnapshot origin = Star(1);
            origin.X = 20; origin.Y = -15; origin.Z = 6;
            StarSnapshot target = Star(2, planet);
            target.X = 22; target.Y = -12; target.Z = 12;
            target.Type = "GiantStar"; target.SpectralType = "K"; target.Luminosity = 4.625;
            GalaxyPreview preview = Preview(origin, target);
            planet.Theme = 999; target.X = 10;
            SystemPreview system = preview.Systems[1];
            Check(preview.Systems[0].DistanceLy == 0 && system.DistanceLy == 7 && system.Luminosity == 4.625 &&
                system.Spectrum == "K" && system.StarType == "GiantStar", "three-dimensional, birth-relative stellar metadata");
            OrbitPreview body = system.Bodies[0];
            Check(body.ThemeId == 6 && body.PlanetType == "Ocean" && body.WaterItemId == 1000 &&
                body.SolarLuminosity == 1.125 && body.Singularity == "LaySide, ClockwiseRotate", "frozen native planet data");
        }

        private static void MissingData()
        {
            var empty = GalaxyPreview.FromSnapshot(new GalaxySnapshot());
            var criteria = new SeedHuntCriteria();
            Check(empty.Systems.Count == 0 && !Evaluate(empty, criteria).Matched &&
                !Evaluate(null, criteria).Matched && !Evaluate(empty, null).Matched, "null preview, criteria and arrays");
            var snapshot = new GalaxySnapshot
            {
                Stars = new[] { null, new StarSnapshot(), Star(4, null, new PlanetSnapshot()) },
                AstrophysicalSystems = Array.Empty<StarContract>()
            };
            GalaxyPreview partial = GalaxyPreview.FromSnapshot(snapshot);
            Check(partial.Systems.Count == 2 && partial.Systems[0].Bodies.Count == 0 && partial.Systems[1].DistanceLy == 0 &&
                partial.Systems[0].StarType == "" && partial.Systems[1].Bodies[0].PlanetType == "" &&
                partial.Systems[1].Bodies[0].SingularityFlags == StarmapSingularityFlags.None, "partial snapshot metadata");
            criteria.Scope = SeedHuntScope.BirthSystem;
            Check(!Evaluate(partial, criteria).Matched, "missing birth system");
        }

        private static void Themes()
        {
            foreach (var (filter, type, theme, water) in new[]
            {
                (SeedHuntThemeFilter.Ocean, "Ocean", 0, 0), (SeedHuntThemeFilter.Ocean, "Desert", 0, 1000),
                (SeedHuntThemeFilter.Lava, "Vocano", 9, 0), (SeedHuntThemeFilter.Lava, "Desert", 0, -1),
                (SeedHuntThemeFilter.SulfuricAcid, "Desert", 13, 0), (SeedHuntThemeFilter.SulfuricAcid, "Desert", 0, 1116),
                (SeedHuntThemeFilter.Ice, "Ice", 0, 0), (SeedHuntThemeFilter.Ice, "Desert", 0, -2),
                (SeedHuntThemeFilter.Desert, "Desert", 0, 0), (SeedHuntThemeFilter.Barren, "Desert", 11, 0)
            })
            {
                var source = new PlanetSnapshot { Id = 501, Type = type, Theme = theme, WaterItemId = water };
                var criteria = new SeedHuntCriteria { Theme = filter };
                Check(Evaluate(Preview(Star(5, source)), criteria).TargetBodyId == 501, "rocky match for " + filter);
                source.Type = "Gas";
                Check(!Evaluate(Preview(Star(5, source)), criteria).Matched, "giants excluded from " + filter);
            }
            Check(!Evaluate(Preview(Star(1, Body(1))), new SeedHuntCriteria { Theme = SeedHuntThemeFilter.Barren }).Matched,
                "zero wind on an unrelated theme does not identify Barren Desert");
        }

        private static void Singularities()
        {
            var body = Body(101);
            var criteria = new SeedHuntCriteria { Singularity = SeedHuntSingularityFilter.TidalLocked1To1 };
            foreach (string other in new[] { "TidalLocked2", "TidalLocked4", "TidalLockedExtra", "UntidalLocked" })
            {
                body.Singularity = other;
                Check(!Evaluate(Preview(Star(1, body)), criteria).Matched, other + " is not 1:1");
            }
            criteria.Singularity = SeedHuntSingularityFilter.AnyTidalLocked;
            foreach (string valid in new[] { "TidalLocked", "TidalLocked2", "TidalLocked4" })
            {
                body.Singularity = " LaySide , " + valid + ",ClockwiseRotate, MultipleSatellites  ";
                GalaxyPreview preview = Preview(Star(1, body));
                Check(Evaluate(preview, criteria).Matched, valid);
                Check(Evaluate(preview, new SeedHuntCriteria { Singularity = SeedHuntSingularityFilter.LaySide }).Matched &&
                    Evaluate(preview, new SeedHuntCriteria { Singularity = SeedHuntSingularityFilter.ReverseRotation }).Matched &&
                    (preview.Systems[0].Bodies[0].SingularityFlags & StarmapSingularityFlags.MultipleSatellites) != 0,
                    "other comma-delimited tokens");
            }
        }

        private static void HostFeatures()
        {
            foreach (var (type, spectrum, feature) in new[]
            {
                ("GiantStar", "B", SeedHuntStarFilter.BlueGiant), ("GiantStar", "O", SeedHuntStarFilter.BlueGiant),
                ("GiantStar", "M", SeedHuntStarFilter.RedGiant), ("GiantStar", "K", SeedHuntStarFilter.RedGiant),
                ("WhiteDwarf", "X", SeedHuntStarFilter.WhiteDwarf), ("NeutronStar", "X", SeedHuntStarFilter.NeutronStar),
                ("BlackHole", "X", SeedHuntStarFilter.BlackHole), ("MainSeqStar", "O", SeedHuntStarFilter.OType)
            })
            {
                StarSnapshot host = Star(6);
                host.Type = type; host.SpectralType = spectrum;
                GalaxyPreview preview = Preview(host);
                SeedHuntMatch result = Evaluate(preview, new SeedHuntCriteria { StarFeature = feature });
                Check(result.TargetStarId == 6 && result.TargetBodyId == null, "star-only feature " + feature);
                Check(!Evaluate(preview, new SeedHuntCriteria { StarFeature = SeedHuntStarFilter.MultiStar2Plus }).Matched,
                    "solitary host stays single");
                if (type == "GiantStar")
                    Check(!Evaluate(preview, new SeedHuntCriteria { StarFeature = SeedHuntStarFilter.OType }).Matched,
                        "giants cannot qualify as O-type main sequence");
            }
        }

        private static void CompanionFeatures()
        {
            const int seed = 12345678;
            var galaxy = new GalaxyData { starCount = 20, stars = new StarData[20] };
            var desc = new GameDesc { starNameLCID = 2052 };
            StarData primary = StarGen.CreateBirthStar(galaxy, desc, seed);
            galaxy.stars[0] = primary;
            foreach (var (kind, spectrum, feature) in new[]
            {
                (MasterStellarType.BlueGiant, MasterSpectrum.Vanilla, SeedHuntStarFilter.BlueGiant),
                (MasterStellarType.RedGiant, MasterSpectrum.Vanilla, SeedHuntStarFilter.RedGiant),
                (MasterStellarType.WhiteDwarf, MasterSpectrum.Vanilla, SeedHuntStarFilter.WhiteDwarf),
                (MasterStellarType.NeutronStar, MasterSpectrum.Vanilla, SeedHuntStarFilter.NeutronStar),
                (MasterStellarType.BlackHole, MasterSpectrum.Vanilla, SeedHuntStarFilter.BlackHole),
                (MasterStellarType.Vanilla, MasterSpectrum.O, SeedHuntStarFilter.OType)
            })
            {
                var design = MasterDesign.CreateGalacticTemplate(2);
                design.Stars[1].StellarType = kind; design.Stars[1].Spectrum = spectrum;
                var group = new CentralMultiStarContract(design, seed, new[] { new CentralStarMember(primary),
                    new CentralStarMember(CentralStarFactory.GenerateCompanion(galaxy, primary, desc, design.Stars[1], 2468)) },
                    adaptOrbits: true);
                var snapshot = new GalaxySnapshot { Stars = new[] { Star(1), Star(2) }, BirthStarId = 1, Central = group };
                var criteria = new SeedHuntCriteria { StarFeature = feature };
                Check(Evaluate(GalaxyPreview.FromSnapshot(snapshot), criteria).TargetStarId == 1, "birth companion " + kind);
                snapshot.Central = null;
                snapshot.Galactic = new GalacticCentralContract(2, 2);
                var world = new P2Contract { Input = new GenerationInput { Seed = seed }, Master = design };
                var row = GalacticSystemContract.Sample(new StarData
                    { id = 2, seed = 75, type = EStarType.MainSeqStar, spectr = ESpectrType.G, mass = 1 }, world);
                row.Central = group;
                snapshot.Galactic.Add(row);
                Check(Evaluate(GalaxyPreview.FromSnapshot(snapshot), criteria).TargetStarId == 2, "peripheral companion " + kind);
            }
            for (int members = 2; members <= 4; members++)
            {
                var snapshot = new GalaxySnapshot { Stars = new[] { Star(1) }, Galactic = new GalacticCentralContract(members, 1) };
                var world = new P2Contract { Input = new GenerationInput { Seed = seed }, Master = MasterDesign.CreateGalacticTemplate(members) };
                snapshot.Galactic.Add(GalacticSystemContract.Sample(primary, world));
                GalaxyPreview preview = GalaxyPreview.FromSnapshot(snapshot);
                Check(Evaluate(preview, new SeedHuntCriteria { StarFeature = SeedHuntStarFilter.MultiStar2Plus }).Matched &&
                    Evaluate(preview, new SeedHuntCriteria { StarFeature = SeedHuntStarFilter.MultiStar3Plus }).Matched == (members >= 3) &&
                    Evaluate(preview, new SeedHuntCriteria { StarFeature = SeedHuntStarFilter.MultiStar4 }).Matched == (members == 4),
                    "multiplicity thresholds for " + members + " members");
            }
        }

        private static void RockyQuota()
        {
            var snapshot = new GalaxySnapshot
            {
                BirthStarId = 7, BirthPlanetId = 705,
                Stars = new[] { Star(5, Body(501, 1000)), Star(2, Body(204, 1000), Body(202, 1000)),
                    Star(7, Body(708, 1000), Body(705, 1000), Body(701, 900)) }
            };
            GalaxyPreview preview = GalaxyPreview.FromSnapshot(snapshot);
            var criteria = new SeedHuntCriteria { MinRockyHalfSteps = 10, MinRockyCount = 5 };
            SeedHuntMatch result = Evaluate(preview, criteria);
            Check(result.TargetStarId == 7 && result.TargetBodyId == 705 && result.MatchingRockyCount == 5,
                "scope-wide count, birth priority, then lower body ID");
            criteria.ExcludeBirthBody = true;
            result = Evaluate(preview, criteria);
            Check(!result.Matched && !result.TargetBodyId.HasValue && result.MatchingRockyCount == 4,
                "excluding a large birth body can defeat the quota");
            criteria.MinRockyCount = 4;
            Check(Evaluate(preview, criteria).TargetBodyId == 708, "another birth-system body still wins");
            criteria.Scope = SeedHuntScope.BirthSystem;
            Check(Evaluate(preview, criteria).MatchingRockyCount == 1 && !Evaluate(preview, criteria).Matched,
                "peripheral large rocks cannot meet a birth quota");
            criteria.MinRockyCount = 1;
            Check(Evaluate(preview, criteria).TargetBodyId == 708, "birth-only target");
            criteria.Scope = SeedHuntScope.Galaxy;
            snapshot.Stars[2].Planets = new[] { Body(705, 1000) };
            Check(Evaluate(GalaxyPreview.FromSnapshot(snapshot), criteria).TargetBodyId == 202, "lowest outer star then body");
        }

        private static void CombinedConditions()
        {
            PlanetSnapshot parent = Body(101, 600);
            parent.Theme = 9; parent.Singularity = "TidalLocked2";
            var firstMoon = Body(102, 200);
            firstMoon.ParentPlanetId = 101; firstMoon.OrbitAround = 1;
            var secondMoon = Body(103, 200);
            secondMoon.ParentPlanetId = 101; secondMoon.OrbitAround = 1;
            StarSnapshot star = Star(1, parent, firstMoon, secondMoon);
            star.Type = "NeutronStar";
            var criteria = new SeedHuntCriteria
            {
                MinDirectMoons = 2, Theme = SeedHuntThemeFilter.Lava, Singularity = SeedHuntSingularityFilter.AnyTidalLocked,
                MinRockyHalfSteps = 6, MinRockyCount = 2, StarFeature = SeedHuntStarFilter.NeutronStar
            };
            StarSnapshot outer = Star(2, Body(201, 1000));
            Check(Evaluate(Preview(star, outer), criteria).TargetBodyId == 101, "target plus scope-wide rocky quota");
            firstMoon.Theme = 9; parent.Theme = 0;
            Check(!Evaluate(Preview(star, outer), criteria).Matched, "another moon cannot provide the parent's lava");
            firstMoon.Theme = 0; parent.Theme = 9;
            outer.Type = star.Type; star.Type = "MainSeqStar";
            Check(!Evaluate(Preview(star, outer), criteria).Matched, "different host cannot contribute the neutron star");
            parent.Type = "Gas";
            Check(Evaluate(Preview(star, outer), new SeedHuntCriteria { MinDirectMoons = 2 }).TargetBodyId == 101,
                "gas giant is eligible when hunting just a multiple-moon parent");
        }

        private static void GuaranteedReserve()
        {
            var snapshot = new GalaxySnapshot
            {
                BirthStarId = 1, Stars = new[] { Star(1, Body(101)), Star(2, Body(201), Body(202)) },
                AstrophysicalSystems = new[] { null, new StarContract { Bodies = new[]
                {
                    new BodyContract { EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Mag, 4) } },
                    new BodyContract { EvolutionVeins = new[] { new EvolutionVeinGoal(EVeinType.Diamond, 1, true) } }
                } } }
            };
            var criteria = new SeedHuntCriteria { RequireRareReserve = true };
            Check(Evaluate(GalaxyPreview.FromSnapshot(snapshot), criteria).TargetBodyId == 202, "exact guaranteed reserve target");
            snapshot.Stars[1].Planets[0].Theme = 13;
            criteria.Theme = SeedHuntThemeFilter.SulfuricAcid;
            Check(!Evaluate(GalaxyPreview.FromSnapshot(snapshot), criteria).Matched, "reserve and theme must coincide");
            criteria.Scope = SeedHuntScope.BirthSystem; criteria.Theme = SeedHuntThemeFilter.Any;
            Check(!Evaluate(GalaxyPreview.FromSnapshot(snapshot), criteria).Matched, "reserve outside the birth system");
        }

        private static void CriteriaValidation()
        {
            var empty = new SeedHuntCriteria();
            Check(!empty.HasAnyCondition && empty.MaxAttempts == 200 && empty.Scope == SeedHuntScope.Galaxy, "defaults");
            var excludeOnly = new SeedHuntCriteria { ExcludeBirthBody = true };
            Check(!excludeOnly.HasAnyCondition && !excludeOnly.SelectBody, "excluding birth only modifies a body filter");
            excludeOnly.StarFeature = SeedHuntStarFilter.BlackHole;
            var blackHole = Star(6, Body(601));
            blackHole.Type = "BlackHole";
            SeedHuntMatch starOnly = Evaluate(Preview(blackHole), excludeOnly);
            Check(starOnly.TargetStarId == 6 && starOnly.TargetBodyId == null, "a star-only query still targets the system");
            foreach (Action<SeedHuntCriteria> edit in new Action<SeedHuntCriteria>[] {
                c => c.MinRockyHalfSteps = 2, c => c.MinRockyHalfSteps = 11, c => c.MinDirectMoons = 1, c => c.MinDirectMoons = 9,
                c => c.MinRockyCount = 0, c => c.MaxAttempts = 9, c => c.MaxAttempts = 2001, c => c.Scope = (SeedHuntScope)2,
                c => c.Theme = (SeedHuntThemeFilter)7, c => c.StarFeature = (SeedHuntStarFilter)10,
                c => c.Singularity = (SeedHuntSingularityFilter)5 })
            {
                var copy = empty.Clone();
                edit(copy);
                try { copy.Validate(); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException("Accepted invalid hunt criteria");
            }
            var changed = empty.Clone();
            changed.MinRockyHalfSteps = 3; changed.MinDirectMoons = 8; changed.MaxAttempts = 2000;
            changed.Validate(); empty.Validate();
            Check(changed.HasAnyCondition && !empty.HasAnyCondition && empty.MaxAttempts == 200, "criteria snapshots");
        }

        private static void SessionMatch()
        {
            var session = new SeedHuntSession();
            var criteria = new SeedHuntCriteria { Theme = SeedHuntThemeFilter.Desert, MaxAttempts = 10 };
            session.Start(NewGameSettings.MaxSeed - 1, criteria);
            criteria.MaxAttempts = 2000; criteria.Theme = SeedHuntThemeFilter.Ocean;
            Check(session.MaxAttempts == 10 && session.TryDequeueNextSeed(out int first) && first == NewGameSettings.MaxSeed,
                "starts after the supplied seed");
            Check(!session.TryDequeueNextSeed(out _), "only one in flight");
            session.RecordOutcome(8, null, true);
            Check(session.Attempts == 0, "stale results do not consume the pending attempt");
            session.RecordOutcome(NewGameSettings.MaxSeed, null, true);
            Check(session.SkippedFailures == 1 && session.Attempts == 1 && session.IsRunning && session.TryDequeueNextSeed(out int next) &&
                next == 0, "failed seed wraps to zero");
            session.RecordOutcome(0, Preview(Star(1, Body(101))), false);
            Check(session.Matched && session.MatchedSeed == 0 && session.Match.TargetBodyId == 101 && !session.IsRunning &&
                !session.Exhausted && !session.Cancelled && session.Attempts == 2 && !session.TryDequeueNextSeed(out _),
                "frozen settings match on wrapped seed");
        }

        private static void SessionEndStates()
        {
            var session = new SeedHuntSession();
            var criteria = new SeedHuntCriteria { MinRockyHalfSteps = 10, MaxAttempts = 10 };
            var preview = Preview(Star(1, Body(101)));
            session.Start(17, criteria);
            Check(session.TryDequeueNextSeed(out int pending), "cancel a pending candidate");
            session.Cancel();
            session.RecordOutcome(pending, preview, false);
            Check(session.Cancelled && !session.IsRunning && !session.Exhausted && !session.Matched &&
                !session.TryDequeueNextSeed(out _) && session.Attempts == 0, "late completion after cancel");
            session.Start(42, criteria);
            for (int i = 1; i <= 10; i++)
            {
                Check(session.IsRunning && !session.Cancelled && session.TryDequeueNextSeed(out int seed) && seed == 42 + i,
                    "exact consecutive seed " + i);
                session.RecordOutcome(42 + i, i % 2 == 0 ? preview : null, false);
            }
            Check(session.Exhausted && !session.IsRunning && !session.Matched && session.Attempts == 10 &&
                session.SkippedFailures == 5 && !session.TryDequeueNextSeed(out _), "inclusive attempt limit counts failed generations");
        }

        private static GalaxyPreview Preview(params StarSnapshot[] stars) =>
            GalaxyPreview.FromSnapshot(new GalaxySnapshot { StarCount = stars.Length, Stars = stars });
        private static StarSnapshot Star(int id, params PlanetSnapshot[] planets) => new StarSnapshot { Id = id, Planets = planets };
        private static PlanetSnapshot Body(int id, double radius = 200) => new PlanetSnapshot { Id = id, RealRadius = radius, Type = "Desert" };
        private static SeedHuntMatch Evaluate(GalaxyPreview preview, SeedHuntCriteria criteria) => SeedHuntEvaluator.Evaluate(preview, criteria);
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
