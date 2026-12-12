using System;
using System.Linq;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class StarmapFinderTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("finder searches planet, star, theme and star type names", Text);
            run("finder distinguishes rocky primaries, moons, giant types and multi-star hosts", Kinds);
            run("finder compares relative and historical sizes and counts direct moons", SizesAndMoons);
            run("finder distinguishes native rocky liquids, ice and dry surfaces", Water);
            run("finder combines exact rotation flags, star features and member counts", Features);
            run("finder respects observation and scanning for every resource query", Resources);
            run("finder sorts all five ways with stable host and planet tie breaks", Sorts);
            run("finder orders central and single hosts by displayed Dyson luminosity, then total luminosity", HostLuminosity);
        }

        private static void Text()
        {
            var bodies = new[]
            {
                new StarmapFinderEntry { PlanetId = 1, PlanetName = "Blue Haven" },
                new StarmapFinderEntry { PlanetId = 2, StarName = "Blue Host" },
                new StarmapFinderEntry { PlanetId = 3, ThemeName = "Blue Reef" },
                new StarmapFinderEntry { PlanetId = 4, StarTypeName = "Blue Giant" },
                new StarmapFinderEntry { PlanetId = 5, ParentPlanetName = "Blue Parent" }
            };
            Expect(bodies, new StarmapFinderQuery { SearchText = "  LuE " }, 1, 2, 3, 4);
            Expect(bodies, new StarmapFinderQuery { SearchText = "HAVen" }, 1);
            Expect(bodies, new StarmapFinderQuery { SearchText = "   " }, 1, 2, 3, 4, 5);
            Expect(Array.Empty<StarmapFinderEntry>(), new StarmapFinderQuery());
        }

        private static void Kinds()
        {
            var bodies = new[]
            {
                new StarmapFinderEntry { PlanetId = 1 },
                new StarmapFinderEntry { PlanetId = 2, IsMoon = true, StarMemberCount = 2 },
                new StarmapFinderEntry { PlanetId = 3, IsGas = true, StarMemberCount = 4 },
                new StarmapFinderEntry { PlanetId = 4, IsGas = true, IsIceGiant = true }
            };
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.All }, 1, 2, 3, 4);
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.Rocky }, 1, 2);
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.RockyPrimary }, 1);
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.RockyMoon }, 2);
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.GasGiant }, 3);
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.IceGiant }, 4);
            Expect(bodies, new StarmapFinderQuery { Kind = StarmapBodyKindFilter.MultiStarHost }, 2, 3);
        }

        private static void SizesAndMoons()
        {
            var bodies = new[]
            {
                new StarmapFinderEntry { PlanetId = 1, RealRadius = 800, IsGas = true, DirectMoonCount = 4 },
                new StarmapFinderEntry { PlanetId = 2, RealRadius = 320, DirectMoonCount = 3 },
                new StarmapFinderEntry { PlanetId = 3, RealRadius = 799.9999, DirectMoonCount = 2 },
                new StarmapFinderEntry { PlanetId = 4, RealRadius = 799.99 },
                new StarmapFinderEntry { PlanetId = 5, RealRadius = double.NaN },
                new StarmapFinderEntry { PlanetId = 6, RealRadius = 4000, IsGas = true, IsIceGiant = true }
            };
            Check(bodies[0].SizeHalfSteps == 2 && bodies[0].SizeTier == 0 &&
                !bodies[1].SizeHalfSteps.HasValue && bodies[1].SizeMultiplier == 1.6 && bodies[1].SizeTier == 1 &&
                !bodies[4].SizeMultiplier.HasValue && bodies[5].SizeHalfSteps == 10 && bodies[5].SizeTier == 2,
                "The category and real radius determine the multiplier and display tier.");
            Expect(bodies, new StarmapFinderQuery { MinSizeHalfSteps = 2 }, 6, 3, 4, 2, 1);
            Expect(bodies, new StarmapFinderQuery { MinSizeHalfSteps = 8 }, 6, 3);
            Expect(bodies, new StarmapFinderQuery { MinSizeHalfSteps = 10 }, 6);
            Expect(bodies, new StarmapFinderQuery { MinDirectMoons = 3, MinSizeHalfSteps = 3 }, 2);
            Expect(bodies, new StarmapFinderQuery { MinSizeHalfSteps = 1 });
            Expect(bodies, new StarmapFinderQuery { MinSizeHalfSteps = 11 });
        }

        private static void Water()
        {
            var bodies = new[]
            {
                new StarmapFinderEntry { PlanetId = 1, WaterItemId = 1000 },
                new StarmapFinderEntry { PlanetId = 2, WaterItemId = 1116 },
                new StarmapFinderEntry { PlanetId = 3, WaterItemId = -1 },
                new StarmapFinderEntry { PlanetId = 4, WaterItemId = -2 },
                new StarmapFinderEntry { PlanetId = 5, WaterItemId = 0 },
                new StarmapFinderEntry { PlanetId = 6, WaterItemId = 0, IsGas = true }
            };
            Expect(bodies, new StarmapFinderQuery { Water = StarmapWaterFilter.Any }, 1, 2, 3, 4, 5, 6);
            Expect(bodies, new StarmapFinderQuery { Water = StarmapWaterFilter.Water }, 1);
            Expect(bodies, new StarmapFinderQuery { Water = StarmapWaterFilter.SulfuricAcid }, 2);
            Expect(bodies, new StarmapFinderQuery { Water = StarmapWaterFilter.Lava }, 3);
            Expect(bodies, new StarmapFinderQuery { Water = StarmapWaterFilter.Ice }, 4);
            Expect(bodies, new StarmapFinderQuery { Water = StarmapWaterFilter.Dry }, 5);
        }

        private static void Features()
        {
            var rotate = StarmapSingularityFlags.ClockwiseRotate;
            var many = StarmapSingularityFlags.MultipleSatellites;
            var side = StarmapSingularityFlags.LaySide;
            var flags = StarmapFinderEngine.TryParseSingularityFlags("TidalLocked2, LaySide,  ClockwiseRotate, MultipleSatellites");
            Check(flags == (StarmapSingularityFlags.TidalLocked2 | side | rotate | many) &&
                StarmapFinderEngine.TryParseSingularityFlags("TidalLocked1, TidalLocked42, 1") == 0 &&
                StarmapFinderEngine.TryParseSingularityFlags(null) == 0, "Parse exact native tokens.");
            var red = StarmapStarFeatureFlags.RedGiant;
            var hole = StarmapStarFeatureFlags.BlackHole;
            var blue = StarmapStarFeatureFlags.BlueGiant;
            foreach (var (type, spectrum, expected) in new[]
            {
                ("BlackHole", "X", hole), ("NeutronStar", "X", StarmapStarFeatureFlags.NeutronStar),
                ("WhiteDwarf", "X", StarmapStarFeatureFlags.WhiteDwarf),
                ("GiantStar", "B", blue), ("GiantStar", "O", blue),
                ("GiantStar", "M", red), ("GiantStar", "K", red),
                ("MainSeqStar", "O", StarmapStarFeatureFlags.OType),
                ("MainSeqStar", "B", StarmapStarFeatureFlags.None), ("GiantStar", "G", StarmapStarFeatureFlags.None)
            })
                Check(StarmapFinderEngine.ClassifyStar(type, spectrum) == expected, $"Unexpected feature for {type}/{spectrum}.");
            var bodies = new[]
            {
                new StarmapFinderEntry { PlanetId = 1, Singularities = flags, StarMemberCount = 2, StarFeatures = red },
                new StarmapFinderEntry { PlanetId = 2, Singularities = StarmapFinderEngine.TryParseSingularityFlags("TidalLocked4"),
                    StarMemberCount = 4, StarFeatures = red | hole },
                new StarmapFinderEntry { PlanetId = 3, Singularities = StarmapFinderEngine.TryParseSingularityFlags("TidalLocked"),
                    StarMemberCount = 3, StarFeatures = hole },
                new StarmapFinderEntry { PlanetId = 4, Singularities = rotate }
            };
            Expect(bodies, new StarmapFinderQuery { RequiredSingularity = StarmapSingularityFlags.TidalLocked1To1 }, 3);
            Expect(bodies, new StarmapFinderQuery { AnyTidalLocked = true }, 1, 2, 3);
            Expect(bodies, new StarmapFinderQuery { RequiredSingularity = rotate | many | side }, 1);
            Expect(bodies, new StarmapFinderQuery { RequiredStarFeature = red | hole }, 2);
            Expect(bodies, new StarmapFinderQuery { MinStarMembers = 3, RequiredStarFeature = hole, AnyTidalLocked = true }, 2, 3);
            Expect(bodies, new StarmapFinderQuery { MinStarMembers = 4 }, 2);
            Expect(bodies, new StarmapFinderQuery { MinStarMembers = 1 });
        }

        private static void Resources()
        {
            uint hydrogen = StarmapFinderEngine.GasItemBit(1120), deuterium = StarmapFinderEngine.GasItemBit(1121);
            uint fireIce = StarmapFinderEngine.GasItemBit(1011);
            Check(hydrogen == 1 && deuterium == 2 && fireIce == 4 && StarmapFinderEngine.GasItemBit(0) == 0,
                "Gas item IDs map to independent bits.");
            var bodies = new[]
            {
                new StarmapFinderEntry { PlanetId = 1, Scanned = true, VeinTypeMask = uint.MaxValue, GasItemMask = uint.MaxValue },
                new StarmapFinderEntry { PlanetId = 2, Observed = true, VeinTypeMask = uint.MaxValue, GasItemMask = fireIce | hydrogen },
                new StarmapFinderEntry { PlanetId = 3, Observed = true, Scanned = true, VeinTypeMask = (1u << 14) | (1u << 1),
                    GasItemMask = hydrogen | deuterium },
                new StarmapFinderEntry { PlanetId = 4, Observed = true, Scanned = true }
            };
            Check(bodies[0].VeinTypeMask == 0 && bodies[0].GasItemMask == 0 && bodies[1].VeinTypeMask == 0,
                "Entry resource metadata respects observation and scan status.");
            Expect(bodies, new StarmapFinderQuery { RequiredVeinType = 1 }, 3);
            Expect(bodies, new StarmapFinderQuery { RequiredVeinType = 14 }, 3);
            Expect(bodies, new StarmapFinderQuery { RequiredVeinType = 2 });
            Expect(bodies, new StarmapFinderQuery { RequiredVeinType = 0 });
            Expect(bodies, new StarmapFinderQuery { RequiredVeinType = 33 }); // Shift by 33 aliases vein 1 in C#.
            Expect(bodies, new StarmapFinderQuery { RequiredGasMask = hydrogen | fireIce }, 2);
            Expect(bodies, new StarmapFinderQuery { RequiredGasMask = hydrogen | deuterium }, 3);
            Expect(bodies, new StarmapFinderQuery { RequiredGasMask = fireIce | deuterium });
            Expect(bodies, new StarmapFinderQuery { RequiredGasMask = fireIce, RequiredVeinType = 1 });
            var onlyObserved = new StarmapFinderQuery { OnlyObserved = true };
            Expect(bodies, onlyObserved, 2, 3, 4);
            StarmapFinderResult result = StarmapFinderEngine.FilterAndSort(bodies, onlyObserved);
            Check(result.TotalEntries == 4 && result.UnobservedCount == 1 && result.ObservedUnscannedCount == 1,
                "Survey coverage includes bodies hidden by the active filter.");
        }

        private static void Sorts()
        {
            StarmapFinderEntry Body(int star, int planet, string name, double radius, int moons, double distance, double light) =>
                new StarmapFinderEntry { StarId = star, PlanetId = planet, PlanetName = name, RealRadius = radius,
                    DirectMoonCount = moons, StarDistanceLy = distance, StarLuminosity = light, SolarLuminosity = 1 / light };
            var bodies = new[]
            {
                Body(2, 11, "Amber", 600, 2, 4, 1),
                Body(1, 22, "AMBER", 600, 2, 4, 1),
                Body(1, 21, "amber", 600, 2, 4, 1),
                Body(3, 30, "Birch", 200, 4, 3, 1.5),
                Body(4, 40, "Ash", 800, 4, 9, 2)
            };
            foreach (var input in new[] { bodies, bodies.Reverse().ToArray() })
            {
                Expect(input, new StarmapFinderQuery { Sort = StarmapSortMode.SizeDesc }, 40, 21, 22, 11, 30);
                Expect(input, new StarmapFinderQuery { Sort = StarmapSortMode.DistanceAsc }, 30, 21, 22, 11, 40);
                Expect(input, new StarmapFinderQuery { Sort = StarmapSortMode.MoonsDesc }, 30, 40, 21, 22, 11);
                Expect(input, new StarmapFinderQuery { Sort = StarmapSortMode.LuminosityDesc }, 40, 30, 21, 22, 11);
                Expect(input, new StarmapFinderQuery { Sort = StarmapSortMode.NameAsc }, 21, 22, 11, 40, 30);
            }
        }

        private static void HostLuminosity()
        {
            var central = new StarmapFinderEntry { StarId = 4, PlanetId = 401, StarMemberCount = 3,
                StarLuminosity = 0.6 + 0.5 + 0.4, StarDysonLumino = 2.4 };
            var single = new StarmapFinderEntry { StarId = 2, PlanetId = 201,
                StarLuminosity = 1.2, StarDysonLumino = 1.3 };
            var otherSingle = new StarmapFinderEntry { StarId = 1, PlanetId = 101,
                StarLuminosity = 1.19, StarDysonLumino = 1.3 };
            var brighterSingle = new StarmapFinderEntry { StarId = 3, PlanetId = 301,
                StarLuminosity = 2.5, StarDysonLumino = 1.5 };
            var entries = new[] { otherSingle, central, brighterSingle, single };
            var query = new StarmapFinderQuery { Sort = StarmapSortMode.LuminosityDesc };
            Expect(entries, query, 401, 301, 201, 101);
            Expect(entries.Reverse().ToArray(), query, 401, 301, 201, 101);
        }

        private static void Expect(StarmapFinderEntry[] entries, StarmapFinderQuery query, params int[] expected)
        {
            int[] actual = StarmapFinderEngine.FilterAndSort(entries, query).Matches.Select(e => e.PlanetId).ToArray();
            Check(actual.SequenceEqual(expected),
                $"Expected planets [{string.Join(", ", expected)}], found [{string.Join(", ", actual)}].");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
