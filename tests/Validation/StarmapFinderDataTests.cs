using System;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class StarmapFinderDataTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("starmap observation checks every technology level, local body, factory and sandbox", Observation);
            run("starmap level three observation has a strict six light-year boundary", SixLightYears);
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
