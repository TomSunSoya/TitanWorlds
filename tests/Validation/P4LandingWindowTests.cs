using System;

namespace TitanWorlds.ValidationTests
{
    internal static class P4LandingWindowTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("p4 stable landing requires a consecutive observed duration", ConsecutiveWindow);
            run("p4 airborne, missing and nonfinite landing samples revoke stability", ResetWindow);
        }

        static void ConsecutiveWindow()
        {
            var window = new P4LandingWindow(180);
            for (int tick = 100; tick < 280; tick++)
                Check(!window.Observe(tick, true, 0.12, 0.4, 0.001));
            Check(window.Observe(280, true, 0.2, 0.5, 0.002));
            Check(window.TickSpan == 180 && window.Samples == 181);
            Check(window.MinimumGap == 0.12 && window.MaximumGap == 0.2 &&
                window.MaximumSpeed == 0.5 && window.MaximumFrameError == 0.002);
            Check(!window.Observe(280, true, 999, 999, 999));
            Check(window.Samples == 181);
        }

        static void ResetWindow()
        {
            var window = new P4LandingWindow(180);
            window.Observe(0, true, 0, 0, 0);
            window.Observe(1, true, 0, 0, 0);
            window.Observe(2, false, 0, 0, 0);
            Check(window.TickSpan == 0 && window.Samples == 0);
            window.Observe(3, true, 0, 0, 0);
            window.Observe(10, true, 0, 0, 0);
            Check(window.TickSpan == 0 && window.Samples == 1);
            window.Observe(11, true, double.NaN, 0, 0);
            Check(window.TickSpan == 0 && window.Samples == 0);
            window.Observe(12, true, 0, double.PositiveInfinity, 0);
            Check(window.TickSpan == 0 && window.Samples == 0);
            window.Observe(13, true, 0, 0, double.NaN);
            Check(window.TickSpan == 0 && window.Samples == 0);
        }

        static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Consecutive landing observation failed.");
        }
    }
}
