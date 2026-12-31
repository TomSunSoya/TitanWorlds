using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class StarmapFinderDataTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("starmap observation checks every technology level, local body, factory and sandbox", Observation);
            run("starmap level three observation has a strict six light-year boundary", SixLightYears);
            run("finder observes only the inner planet when its star is at 5.99 LY",
                P5DysonUiTests.WithReferences(() => CaptureBoundary(5.99, 5.98, 6.01)));
            run("finder observes only the inner planet when its star is at 6.01 LY",
                P5DysonUiTests.WithReferences(() => CaptureBoundary(6.01, 5.99, 6.03)));
            run("finder detects an orbit crossing six LY with the player and host stationary",
                P5DysonUiTests.WithReferences(PlanetCrossing));
            run("finder captures combined central and individual single-star luminosities",
                P5DysonUiTests.WithReferences(HostLuminosity));
            run("starmap badges remeasure externally edited labels and reserve the reminder bubble", BadgeLayout);
            run("starmap badge cache resets on pool return and formats missing star glyphs", BadgeReuse);
        }

        private static void Observation()
        {
            foreach (bool sandbox in new[] { false, true })
            for (int level = 0; level <= 4; level++)
            foreach (bool localPlanet in new[] { false, true })
            foreach (bool factory in new[] { false, true })
            foreach (bool localStar in new[] { false, true })
            foreach (bool withinReach in new[] { false, true })
            {
                int required = localPlanet || factory ? 1 : localStar ? 2 : withinReach ? 3 : 4;
                double distance = withinReach ? 2400000 : 16800000;
                bool observed = StarmapFinderDataSource.IsPlanetObserved(level, sandbox, localPlanet, factory,
                    localStar, distance);
                Check(observed == (sandbox || level >= required),
                    $"Incorrect observation for level {level}, sandbox {sandbox}, local planet {localPlanet}, " +
                    $"factory {factory}, local system {localStar}, distance {distance}.");
            }
        }

        private static void SixLightYears()
        {
            foreach (double distance in new[] { 14399999.999, 14400000.0, 14400000.001 })
            {
                bool Observe(int level) => StarmapFinderDataSource.IsPlanetObserved(level, false, false, false,
                    false, distance);
                Check(!Observe(2) && Observe(3) == (distance < 14400000.0) && Observe(4),
                    $"Incorrect range boundary at {distance}.");
            }
        }

        internal static void WithGalaxy(GalaxyData galaxy, Action test)
        {
            var data = new GameData
            {
                galaxy = galaxy, gameDesc = new GameDesc(), history = new GameHistoryData { universeObserveLevel = 3 }
            };
            typeof(GameData).GetProperty(nameof(GameData.mainPlayer)).SetValue(data, new Player { uPosition = VectorLF3.zero });
            // An empty, live theme table lets the native planet typeString getter run without Unity's resource loader.
            var themes = (ThemeProtoSet)RuntimeHelpers.GetUninitializedObject(typeof(ThemeProtoSet));
            typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(themes, new IntPtr(1));
            themes.Init(0);
            themes.OnAfterDeserialize();
            var themeField = typeof(LDB).GetField("_themes", BindingFlags.Static | BindingFlags.NonPublic);
            object previousThemes = themeField.GetValue(null);
            GameData previousData = GameMain.data;
            try
            {
                themeField.SetValue(null, themes);
                GameMain.data = data;
                test();
            }
            finally
            {
                GameMain.data = previousData;
                themeField.SetValue(null, previousThemes);
            }
        }

        private static PlanetData GasPlanet(StarData star, int index, double distanceLy) => new PlanetData
        {
            id = star.id * 100 + index + 1, index = index, star = star, galaxy = star.galaxy,
            type = EPlanetType.Gas, gasItems = new[] { 1120 }, uPosition = new VectorLF3(distanceLy * GalaxyData.LY, 0, 0)
        };

        internal static GalaxyData BoundaryGalaxy(double starLy, double innerLy, double outerLy)
        {
            var galaxy = new GalaxyData { starCount = 1, birthStarId = 1 };
            var star = new StarData { id = 1, index = 0, galaxy = galaxy, planetCount = 2,
                uPosition = new VectorLF3(starLy * GalaxyData.LY, 0, 0) };
            galaxy.stars = new[] { star };
            star.planets = new[] { GasPlanet(star, 0, innerLy), GasPlanet(star, 1, outerLy) };
            return galaxy;
        }

        private static void CaptureBoundary(double starLy, double innerLy, double outerLy)
        {
            var galaxy = BoundaryGalaxy(starLy, innerLy, outerLy);
            WithGalaxy(galaxy, () =>
            {
                var source = new StarmapFinderDataSource();
                var entries = source.Capture();
                Check(entries.Count == 2 && entries[0].Observed && entries[0].GasItemMask == StarmapFinderEngine.GasItemBit(1120),
                    "The inner planet must expose its hydrogen.");
                Check(!entries[1].Observed && entries[1].GasItemMask == 0, "The outer planet must hide its resources.");
                // The native scan queue accepts whole stars, including when only one planet is in range.
                var previousQueue = PlanetModelingManager.scnPlanetReqList;
                bool previousBusy = PlanetModelingManager.scanBusy;
                try
                {
                    PlanetModelingManager.scnPlanetReqList = new Queue<PlanetData>();
                    source.RequestScanObserved();
                    Check(PlanetModelingManager.scnPlanetReqList.Contains(galaxy.stars[0].planets[0]),
                        "The observed unscanned planet must schedule its star for scanning.");
                }
                finally
                {
                    PlanetModelingManager.scnPlanetReqList = previousQueue;
                    PlanetModelingManager.scanBusy = previousBusy;
                }
            });
        }

        private static void PlanetCrossing()
        {
            var galaxy = BoundaryGalaxy(6.01, 5.99, 6.03);
            WithGalaxy(galaxy, () =>
            {
                var source = new StarmapFinderDataSource();
                source.Capture();
                Check(!source.ContextChanged(), "Stationary bodies must keep the captured context.");
                var inner = galaxy.stars[0].planets[0];
                inner.uPosition = new VectorLF3(6 * GalaxyData.LY, 0, 0);
                Check(source.ContextChanged(), "The inner planet reaching exactly 6 LY must invalidate the capture.");
                Check(!source.Capture()[0].Observed && !source.ContextChanged(), "Recapture must hide the planet.");
                inner.uPosition.x -= 1;
                Check(source.ContextChanged() && source.Capture()[0].Observed, "Returning inside must reveal the planet.");
            });
        }

        private static void HostLuminosity()
        {
            var galaxy = GalacticCentralContractTests.Generate(73, 20, 2).Galaxy;
            try
            {
                var single = galaxy.StarById(6);
                Check(CentralMultiStarRuntime.TryGet(galaxy.StarById(1), out var central) &&
                    !CentralMultiStarRuntime.TryGet(single, out _), "Seed 73 pairs the birth binary with single star 6.");
                foreach (var host in new[] { central.Host, single }) host.planets = new[] { GasPlanet(host, 0, 1) };
                WithGalaxy(galaxy, () =>
                {
                    var entries = new StarmapFinderDataSource().Capture();
                    var groupEntry = entries.Single(e => e.StarId == central.Host.id);
                    var singleEntry = entries.Single(e => e.StarId == single.id);
                    Check(central.Host.luminosity < single.luminosity && central.Contract.DysonLumino > single.dysonLumino,
                        "The single star must outshine A while the combined system outshines the single star.");
                    Check(groupEntry.StarLuminosity == central.Contract.TotalLuminosity &&
                        singleEntry.StarLuminosity == single.luminosity && groupEntry.StarLuminosity > singleEntry.StarLuminosity,
                        "Finder must record the combined raw light for the central host.");
                    Check(groupEntry.StarDysonLumino == central.Host.dysonLumino && singleEntry.StarDysonLumino == single.dysonLumino,
                        "Both Dyson values must come from the native getter used by star details.");
                });
            }
            finally { CentralMultiStarRuntime.Unregister(galaxy); }
        }

        private static void BadgeLayout()
        {
            var layout = new StarmapBadgeLayout();
            var font = new object();
            Check(layout.Changed(2, "Rigel", false, font, 1033) && StarmapBadgeLayout.Offset(31f, false) == 37f,
                "First measurement needs the six-pixel margin.");
            Check(!layout.Changed(2, "Rigel", false, font, 1033), "Unchanged labels must skip layout.");
            Check(layout.Changed(2, "Rigel [resources]", false, font, 1033) &&
                StarmapBadgeLayout.Offset(102.5f, false) == 108.5f,
                "Use the rewritten text's preferred width, including fractional advances.");
            Check(layout.Changed(2, "Rigel [resources]", true, font, 1033) &&
                StarmapBadgeLayout.Offset(102.5f, true) == 132.5f, "Reserve room for the active bubble.");
            Check(layout.Changed(2, "Rigel [resources]", true, new object(), 1033), "A font change affects glyphs.");
        }

        private static void BadgeReuse()
        {
            var layout = new StarmapBadgeLayout();
            var font = new object();
            Check(layout.Changed(102, "II", false, font, 2052), "First body needs layout.");
            Check(layout.Changed(203, "II", false, font, 2052), "Matching names may have different radius tiers.");
            layout.Reset();
            Check(layout.Changed(203, "II", false, font, 2052), "Reopening the same body must restore its badge.");
            Check(layout.Changed(203, "II", false, font, 1033), "A language change may require a new fallback.");
            Check(StarmapBadgeLayout.StarLabel(2, true, false) == "2★" &&
                StarmapBadgeLayout.StarLabel(3, true, true) == "3★" &&
                StarmapBadgeLayout.StarLabel(4, false, true) == "4星" &&
                StarmapBadgeLayout.StarLabel(2, false, false) == "2S", "Use the selected font and language.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
