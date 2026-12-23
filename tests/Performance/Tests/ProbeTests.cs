using System;
using System.IO;
using TitanWorlds.Performance;

internal static class ProbeTests
{
    private static int passed;
    private static int failed;

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; return; }
        failed++;
        Console.Error.WriteLine("FAIL " + name);
    }

    private static void Near(double a, double b, string name, double eps = 1e-9)
    {
        Check(Math.Abs(a - b) <= eps, name + " (" + a + " vs " + b + ")");
    }

    public static int Main()
    {
        // Median: usual definition, even count averages middle two.
        Near(PerfMath.Median(new[] { 4.0, 1.0, 3.0 }), 3.0, "median odd");
        Near(PerfMath.Median(new[] { 4.0, 1.0, 3.0, 2.0 }), 2.5, "median even");
        Near(PerfMath.PercentileNearestRank(new[] { 1.0, 2.0, 3.0, 4.0, 5.0 }, 0.95), 5.0, "p95 nearest rank N=5");
        Near(PerfMath.PercentileNearestRank(new[] { 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0 }, 0.95), 10.0, "p95 nearest rank N=10");
        Near(PerfMath.PercentileNearestRank(new[] { 1.0, 2.0, 3.0, 4.0, 5.0 }, 1.0), 5.0, "p100");
        Near(PerfMath.Rate(20, 0.5), 40.0, "FPS rate uses wall clock");
        Near(PerfMath.FractionAbove(new[] { 10.0, 40.0, 60.0, 120.0 }, PerfMath.Threshold33), 0.75, "over33 fraction");
        Near(PerfMath.FractionAbove(new[] { 10.0, 40.0, 60.0, 120.0 }, PerfMath.Threshold50), 0.5, "over50 fraction");
        Near(PerfMath.FractionAbove(new[] { 10.0, 40.0, 60.0, 120.0 }, PerfMath.Threshold100), 0.25, "over100 fraction");

        // Frame and tick validation (overflow/failure detection helpers).
        int bad; string why;
        Check(PerfMath.ValidateFrameIntervals(new[] { 10.0, 0.0, 20.0 }, out bad, out why), "zero interval allowed");
        Check(!PerfMath.ValidateFrameIntervals(new[] { 10.0, -0.1 }, out bad, out why) && bad == 1, "negative interval rejected");
        Check(!PerfMath.ValidateFrameIntervals(new[] { 10.0, double.NaN }, out bad, out why) && bad == 1, "NaN interval rejected");
        Check(PerfMath.ValidateTicks(new[] { 1L, 2L, 5L }, out bad, out why), "increasing ticks accepted");
        Check(!PerfMath.ValidateTicks(new[] { 1L, 2L, 2L }, out bad, out why) && bad == 2, "duplicate tick rejected");
        Check(!PerfMath.ValidateTicks(new[] { 1L, 3L, 2L }, out bad, out why) && bad == 2, "regressing tick rejected");

        // Deterministic feed schedule: absolute phase, interval and stop/resume phases.
        FeedSchedulePlan abs = new FeedSchedulePlan { Mode = "interval", IntervalTicks = 160, AbsoluteModulo = 0, Remainder = 0 };
        Check(abs.FeedEnabled(10400) && abs.FeedEnabled(10560), "absolute interval feed ticks");
        Check(!abs.FeedEnabled(10401), "absolute interval no feed off-phase");
        FeedSchedulePlan rel = new FeedSchedulePlan { Mode = "interval", IntervalTicks = 160, AbsoluteModulo = -1, ReadyTick = 100 };
        Check(!rel.FeedEnabled(99) && rel.FeedEnabled(100) && rel.FeedEnabled(260) && !rel.FeedEnabled(261), "relative interval feed ticks");
        FeedSchedulePlan phases = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, AbsoluteModulo = -1, Remainder = 100, ReadyTick = 100,
            StopAfterReadyTicks = 300, ResumeAfterReadyTicks = 700
        };
        Check(phases.FeedEnabled(100), "phases feed before stop");
        Check(!phases.FeedEnabled(420), "phases feed disabled during stop");
        Check(phases.FeedEnabled(900), "phases feed after resume");
        FeedSchedulePlan none = new FeedSchedulePlan { Mode = "none" };
        Check(!none.FeedEnabled(10400), "none never feeds");
        // Revision-6 absolute stop/resume with clear-only cadence during the pause.
        FeedSchedulePlan absPhase = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, AbsoluteModulo = -1, Remainder = 0, ReadyTick = 10243,
            StopTick = 11520, ResumeTick = 12800, ClearDuringPause = true
        };
        Check(absPhase.FeedEnabled(11360) && absPhase.ClearEnabled(11360), "abs phases supply before stop");
        Check(!absPhase.FeedEnabled(11440) && !absPhase.ClearEnabled(11440), "abs phases off-cadence untouched");
        Check(!absPhase.FeedEnabled(11520) && absPhase.ClearEnabled(11520), "abs phases clear-only at stop tick");
        Check(!absPhase.FeedEnabled(12640) && absPhase.ClearEnabled(12640), "abs phases clear-only before resume");
        Check(absPhase.FeedEnabled(12800) && absPhase.ClearEnabled(12800), "abs phases supply resumes at resume tick");
        Check(!absPhase.FeedEnabled(12961) && !absPhase.ClearEnabled(12961), "abs phases off-cadence after resume");
        FeedSchedulePlan absPauseNoClear = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, Remainder = 0, ReadyTick = 10243,
            StopTick = 11520, ResumeTick = 12800, ClearDuringPause = false
        };
        Check(!absPauseNoClear.FeedEnabled(11520) && !absPauseNoClear.ClearEnabled(11520), "no-clear pause suppresses both");
        Check(!absPauseNoClear.FeedEnabled(12000) && !absPauseNoClear.ClearEnabled(12000), "no-clear pause stays suppressed");
        Check(absPauseNoClear.FeedEnabled(12800) && absPauseNoClear.ClearEnabled(12800), "no-clear resume restores both");
        FeedSchedulePlan absPauseOpenEnd = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, Remainder = 0, ReadyTick = 10243,
            StopTick = 11520, ResumeTick = -1, ClearDuringPause = true
        };
        Check(!absPauseOpenEnd.FeedEnabled(12800) && absPauseOpenEnd.ClearEnabled(12800), "resume=-1 keeps supply paused");
        Check(!absPhase.FeedEnabled(10239) && !absPhase.ClearEnabled(10239), "before ready tick disabled");
        FeedSchedulePlan clearInterval = new FeedSchedulePlan
        {
            Mode = "interval", IntervalTicks = 160, AbsoluteModulo = 0, Remainder = 0, ReadyTick = 100,
            ClearDuringPause = true
        };
        Check(clearInterval.FeedEnabled(160) && clearInterval.ClearEnabled(160), "interval clear flag preserves feed");
        Check(!clearInterval.FeedEnabled(161) && !clearInterval.ClearEnabled(161), "interval clear flag preserves off-phase");

        // Revision-7 split-resume traversal event and config boundaries.
        FeedSchedulePlan splitS = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, AbsoluteModulo = -1, Remainder = 0, ReadyTick = 10243,
            StopTick = 11520, ResumeTick = 12800, ClearDuringPause = true, SplitTick = 12830, DelayedResume = false
        };
        Check(splitS.FeedEnabled(12800) && splitS.ClearEnabled(12800), "r7 S resume tick supply+clear");
        Check(!splitS.FeedEnabled(12830) && !splitS.ClearEnabled(12830), "r7 split tick not a cadence tick");
        Check(splitS.SplitDue(12830), "r7 S split due at 12830");
        Check(!splitS.SplitDue(12800) && !splitS.SplitDue(12829) && !splitS.SplitDue(12831), "r7 split only exact tick");
        Check(splitS.FeedEnabled(12960) && splitS.ClearEnabled(12960) && !splitS.SplitDue(12960), "r7 post-resume cadence normal");
        FeedSchedulePlan splitD = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, AbsoluteModulo = -1, Remainder = 0, ReadyTick = 10243,
            StopTick = 11520, ResumeTick = 12800, ClearDuringPause = true, SplitTick = 12830, DelayedResume = true
        };
        Check(splitD.FeedEnabled(12800) && splitD.ClearEnabled(12800), "r7 D resume tick cadence enabled for early split");
        Check(splitD.SplitDue(12830), "r7 D split due at 12830");
        Check(splitD.FeedEnabled(13120) && splitD.ClearEnabled(13120), "r7 D cadence continues");
        FeedSchedulePlan splitBeforeReady = new FeedSchedulePlan
        {
            Mode = "phases", IntervalTicks = 160, Remainder = 0, ReadyTick = 20000,
            StopTick = 11520, ResumeTick = 12800, SplitTick = 12830, DelayedResume = true
        };
        Check(!splitBeforeReady.SplitDue(12830), "r7 split requires ready tick");
        // Config parsing/validation of split-resume fields, parsed from temp ini files.
        string tempIni = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tw-r7-probe-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            string BaseIni(string extra)
            {
                return "runId=x\nbuild=29659\nscenario=S2\nmode=M2\nslot=stress-midflight\n" +
                    "feedMode=phases\nfeedIntervalTicks=160\nfeedRemainder=0\nfeedStopTick=11520\n" +
                    "feedResumeTick=12800\nfeedClearDuringPause=1\n" + extra;
            }
            System.IO.File.WriteAllText(tempIni, BaseIni("feedSplitTick=12830\nfeedDelayedResume=1\n"));
            ProbeConfig cD = ProbeConfig.Load(tempIni);
            Check(cD.FeedSplitTick == 12830 && cD.FeedDelayedResume, "r7 config parses split/delayed");
            System.IO.File.WriteAllText(tempIni, BaseIni("feedSplitTick=12830\nfeedDelayedResume=0\n"));
            ProbeConfig cS = ProbeConfig.Load(tempIni);
            Check(cS.FeedSplitTick == 12830 && !cS.FeedDelayedResume, "r7 config parses S split");
            bool Rejects(string extra)
            {
                System.IO.File.WriteAllText(tempIni, BaseIni(extra));
                try { ProbeConfig.Load(tempIni); return false; }
                catch (InvalidDataException) { return true; }
            }
            Check(Rejects("feedSplitTick=12960\n"), "r7 config rejects split tick coinciding cadence");
            Check(Rejects("feedSplitTick=12800\n"), "r7 config rejects split tick not after resume");
            Check(Rejects("feedSplitTick=12830\nfeedDelayedResume=1\n".Replace("feedSplitTick=12830\n", "")), "r7 config rejects delayed without split");
            Check(Rejects("feedSplitTick=-2\n"), "r7 config rejects negative split");
        }
        finally { try { System.IO.File.Delete(tempIni); } catch { } }

        // State isolation / failure classification.
        Check(PerfStateRules.IsFeatureFallback("native"), "native is fallback");
        Check(PerfStateRules.IsFeatureFallback("blocked"), "blocked is fallback");
        Check(!PerfStateRules.IsFeatureFallback("active"), "active is not fallback");
        Check(PerfStateRules.IsHardFailureState("blocked"), "blocked hard failure");
        Check(!PerfStateRules.IsHardFailureState("enabled"), "enabled not hard failure");
        Check(PerfStateRules.ColdLoadMatches("abc", "abc", 10, 10), "cold load matching");
        Check(!PerfStateRules.ColdLoadMatches("abc", "abd", 10, 10), "cold load hash mismatch");
        Check(!PerfStateRules.ColdLoadMatches("abc", "abc", 10, 11), "cold load entity mismatch");
        Check(PerfStateRules.SameTickQualified(100, 100, 100, true, true, true), "same-tick qualification");
        Check(PerfStateRules.IsFirstNativeTick(100, 101), "first post-ready logic tick");
        foreach (int gap in new[] { -1, 0, 2, 4, 60 })
            Check(!PerfStateRules.IsFirstNativeTick(100, 100 + gap), "reject native tick gap " + gap);
        Check(!PerfStateRules.IsFirstNativeTick(-1, 0), "reject uninitialized native tick");
        Check(!PerfStateRules.SameTickQualified(100, 100, 101, true, false, false), "+1 frame ordinary observation not same-tick");
        Check(!PerfStateRules.SameTickQualified(100, 100, 100, false, true, true), "empty rows not same-tick");
        Check(!PerfStateRules.SameTickQualified(100, 100, 100, true, true, false), "state mismatch not same-tick");
        Check(PerfStateRules.FreezeCompensationValid(true, 1, 1, 100, 101, 100, 101, 100), "freeze compensation valid");
        Check(!PerfStateRules.FreezeCompensationValid(false, 1, 1, 100, 101, 100, 101, 100), "freeze not engaged rejected");
        Check(!PerfStateRules.FreezeCompensationValid(true, 2, 1, 100, 101, 100, 101, 100), "compensation count mismatch rejected");
        Check(!PerfStateRules.FreezeCompensationValid(true, 1, 1, 100, 101, 100, 102, 100), "raw/comp mismatch rejected");
        Check(!PerfStateRules.FreezeCompensationValid(true, 1, 1, 100, 101, 99, 101, 99), "saved tick mismatch rejected");
        string[] protectedMethods = { "DrawInstancedBatches", "ModelingPlanetCoroutine", "MiniBlockContainer::Draw" };
        Check(PerfStateRules.ProbeIsOnConflictMethod("ModelingPlanetCoroutine", protectedMethods), "protected method detected");
        Check(!PerfStateRules.ProbeIsOnConflictMethod("LogicFrame", protectedMethods), "LogicFrame safe");

        string ExactRow(long n) => "{\"PlanetId\":103,\"TickCheckFingerprint\":" +
            n.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        foreach (long n in new[] { -2718351750742815792L, 9007199254740993L, long.MinValue, long.MaxValue })
        {
            var checks = ExactColdChecks.Read("{\"rows\":[" + ExactRow(n) + "]}");
            Check(checks[103] == n, "cold fingerprint retains signed integer " + n);
        }
        foreach (string rows in new[] { "[]", "[{\"PlanetId\":103}]", "[null]",
            "[" + ExactRow(23) + "," + ExactRow(24) + "]" })
        {
            bool rejected = false;
            try { ExactColdChecks.Read("{\"rows\":" + rows + "}"); }
            catch (InvalidDataException) { rejected = true; }
            catch (System.Runtime.Serialization.SerializationException) { rejected = true; }
            Check(rejected, "missing or duplicate cold fingerprint");
        }

        Console.WriteLine($"ProbeTests passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }
}
