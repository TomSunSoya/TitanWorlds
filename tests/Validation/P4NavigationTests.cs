using System;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class P4NavigationTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("p4 navigation keeps native arrival and warp boundaries", NativeBoundaries);
            run("p4 navigation stages cross-host planet arrival across native ticks", CrossHostHandoff);
            run("p4 navigation preloads closer hosts with hysteresis", DeepSpaceHandoff);
            run("p4 navigation uses surface gaps and stable IDs to rank bodies", SurfaceGapRanking);
        }

        private static void NativeBoundaries()
        {
            Check(MasterNavigationSearch.ShouldSearch(true, false, false, false),
                "candidate host is in the registered group");
            Check(!MasterNavigationSearch.ShouldSearch(false, false, false, false),
                "an outside host selected by native rules keeps its unmodified transition");
            Check(!MasterNavigationSearch.ShouldSearch(true, true, false, false),
                "native planet exit completes before the group can select a different host");
            Check(!MasterNavigationSearch.ShouldSearch(true, false, true, false),
                "warp retains native star selection and never acquires a planet");
            Check(!MasterNavigationSearch.ShouldSearch(true, false, false, true),
                "the original tutorial keeps its local planet");
        }

        private static void CrossHostHandoff()
        {
            var search = new MasterNavigationSearch();
            search.ConsiderHost(1, 70000);
            search.ConsiderHost(2, 90000);
            search.ConsiderPlanet(2, 205, 300);
            Choice(search.Resolve(1, 1, 70000, 10000), 2, 0,
                "leave the old host while suppressing immediate arrival at the other host's planet");
            Choice(search.Resolve(0, 1, double.PositiveInfinity, 10000), 2, 0,
                "acquire the desired host even if the original nearest center was another group member");
            Choice(search.Resolve(2, 2, 90000, 10000), 2, 205,
                "after the desired host is local and loaded, acquire the intended planet");
            Choice(search.Resolve(8, 1, 2000000, 10000), 2, 0,
                "entering the group from an old outside host also stages the transition");
        }

        private static void DeepSpaceHandoff()
        {
            const double margin = 10000;
            var search = new MasterNavigationSearch();
            search.ConsiderHost(2, 90000);
            Choice(search.Resolve(1, 1, 97000, margin), 1, 0,
                "retain the current host inside the switch margin");
            Choice(search.Resolve(1, 1, 100000, margin), 1, 0,
                "retain the current host on the exact margin");
            Choice(search.Resolve(1, 1, 100001, margin), 2, 0,
                "switch in deep space soon enough for the new host to load");
            Choice(search.Resolve(1, 3, 1800001, margin), 3, 0,
                "respect the native star when it has explicitly cleared the old host");
            Choice(search.Resolve(0, 3, double.PositiveInfinity, margin), 3, 0,
                "respect native star entry with no current host or qualifying planet");
        }

        private static void SurfaceGapRanking()
        {
            var normal = new MasterNavigationSearch();
            normal.ConsiderPlanet(2, 205, 900);
            Choice(normal.Resolve(2, 2, 50000, 10000), 2, 0, "normal entry threshold is exclusive");
            normal.ConsiderPlanet(2, 204, 899);
            Choice(normal.Resolve(2, 2, 50000, 10000), 2, 204, "nearest eligible surface is recognized");
            normal.ConsiderPlanet(1, 103, 899);
            Choice(normal.Resolve(1, 1, 50000, 10000), 1, 103, "equal gaps use the lower ID");
            normal.ConsiderPlanet(2, 206, 100);
            Choice(normal.Resolve(2, 2, 50000, 10000), 2, 206, "smaller surface gap always wins");
        }

        private static void Choice(MasterNavigationChoice choice, int expectedStar, int expectedPlanet, string reason)
        {
            Check(choice.StarId == expectedStar && choice.PlanetId == expectedPlanet, reason);
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }
    }
}
