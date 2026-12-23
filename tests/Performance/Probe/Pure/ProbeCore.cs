using System;
using System.Collections.Generic;
using System.Globalization;

namespace TitanWorlds.Performance
{
    /// <summary>
    /// Pure, dependency-free statistics and schedule helpers shared by the
    /// in-game probe and the offline synthetic regression tests.
    /// </summary>
    public static class PerfMath
    {
        public const string Schema = "titanworlds-perf115-run-v1";
        public const double Threshold33 = 33.3333333333333;
        public const double Threshold50 = 50.0;
        public const double Threshold100 = 100.0;

        public static double Median(double[] values)
        {
            if (values == null || values.Length == 0) throw new ArgumentException("empty sample");
            double[] copy = new double[values.Length];
            Array.Copy(values, copy, values.Length);
            Array.Sort(copy);
            int n = copy.Length;
            return (n & 1) == 1 ? copy[n / 2] : (copy[n / 2 - 1] + copy[n / 2]) * 0.5;
        }

        /// <summary>Nearest-rank percentile: ceil(p * N)-th sorted sample (1-based).</summary>
        public static double PercentileNearestRank(double[] values, double p)
        {
            if (values == null || values.Length == 0) throw new ArgumentException("empty sample");
            if (p <= 0 || p > 1) throw new ArgumentOutOfRangeException(nameof(p));
            double[] copy = new double[values.Length];
            Array.Copy(values, copy, values.Length);
            Array.Sort(copy);
            int rank = (int)Math.Ceiling(p * copy.Length);
            if (rank < 1) rank = 1;
            if (rank > copy.Length) rank = copy.Length;
            return copy[rank - 1];
        }

        public static double Rate(double count, double seconds)
        {
            if (seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
            return count / seconds;
        }

        public static double Ratio(double numerator, double denominator)
        {
            if (denominator <= 0) return double.NaN;
            return numerator / denominator;
        }

        public static double FractionAbove(double[] values, double threshold)
        {
            if (values == null || values.Length == 0) return double.NaN;
            int above = 0;
            for (int i = 0; i < values.Length; i++) if (values[i] > threshold) above++;
            return above / (double)values.Length;
        }

        public static double Mean(double[] values)
        {
            if (values == null || values.Length == 0) return double.NaN;
            double sum = 0;
            for (int i = 0; i < values.Length; i++) sum += values[i];
            return sum / values.Length;
        }

        public static bool ValidateTicks(long[] ticks, out int firstBadIndex, out string reason)
        {
            firstBadIndex = -1;
            reason = null;
            if (ticks == null) { reason = "null tick array"; return false; }
            for (int i = 1; i < ticks.Length; i++)
            {
                if (ticks[i] == ticks[i - 1]) { firstBadIndex = i; reason = "duplicate tick"; return false; }
                if (ticks[i] < ticks[i - 1]) { firstBadIndex = i; reason = "regressing tick"; return false; }
            }
            return true;
        }

        public static bool ValidateFrameIntervals(double[] intervalsMs, out int firstBadIndex, out string reason)
        {
            firstBadIndex = -1;
            reason = null;
            if (intervalsMs == null) { reason = "null frame array"; return false; }
            for (int i = 0; i < intervalsMs.Length; i++)
            {
                double v = intervalsMs[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) { firstBadIndex = i; reason = "non-finite interval"; return false; }
                if (v < 0) { firstBadIndex = i; reason = "negative interval"; return false; }
            }
            return true;
        }

        public static string F(double value) => value.ToString("F6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Deterministic logical-frame feed schedule. The schedule is evaluated in
    /// the LogicFrame postfix after native logic timing has been captured. It
    /// never reads wall time, so M0/M1/M2 with the same absolute tick plan feed
    /// at the same logical frames for a given save and ready tick.
    /// </summary>
    public sealed class FeedSchedulePlan
    {
        public string Mode = "none";        // none, interval, phases
        public int IntervalTicks = 160;
        public long AbsoluteModulo = 0;     // when >=0 feed iff tick % IntervalTicks == remainder
        public int Remainder = 0;
        public long StopAfterReadyTicks = -1;
        public long ResumeAfterReadyTicks = -1;
        public long StopTick = -1;
        public long ResumeTick = -1;
        public bool ClearDuringPause = false;
        public long SplitTick = -1;
        public bool DelayedResume = false;
        public long ReadyTick = -1;

        /// <summary>Extra low-frequency traversal/split-resume event tick (revision 7).</summary>
        public bool SplitDue(long tick)
        {
            return Mode == "phases" && ReadyTick >= 0 && tick >= ReadyTick && SplitTick >= 0 && tick == SplitTick;
        }

        private bool SupplyPaused(long tick)
        {
            if (Mode != "phases") return false;
            if (StopTick >= 0)
                return tick >= StopTick && (ResumeTick < 0 || tick < ResumeTick);
            long rel = tick - ReadyTick;
            return StopAfterReadyTicks >= 0 && rel >= StopAfterReadyTicks &&
                   (ResumeAfterReadyTicks < 0 || rel < ResumeAfterReadyTicks);
        }

        public bool FeedEnabled(long tick)
        {
            if (Mode == "none") return false;
            if (Mode == "interval")
            {
                if (IntervalTicks <= 0) return false;
                if (AbsoluteModulo >= 0)
                    return tick % IntervalTicks == Remainder;
                return ReadyTick >= 0 && tick >= ReadyTick && (tick - ReadyTick) % IntervalTicks == 0;
            }
            if (Mode == "phases")
            {
                if (ReadyTick < 0) return false;
                long rel = tick - ReadyTick;
                if (rel < 0) return false;
                if (SupplyPaused(tick)) return false;
                if (IntervalTicks <= 0) return false;
                return tick % IntervalTicks == Remainder;
            }
            return false;
        }

        /// <summary>Output clearing continues at the supplied cadence while supply is paused when requested.</summary>
        public bool ClearEnabled(long tick)
        {
            if (Mode == "none") return false;
            if (!ClearDuringPause) return FeedEnabled(tick);
            if (ReadyTick < 0 || tick < ReadyTick) return false;
            if (IntervalTicks <= 0) return false;
            if (Mode == "interval")
                return AbsoluteModulo >= 0 ? tick % IntervalTicks == Remainder :
                    (tick - ReadyTick) % IntervalTicks == 0;
            if (Mode == "phases")
                return tick % IntervalTicks == Remainder;
            return false;
        }
    }

    public static class PerfStateRules
    {
        public static bool IsFirstNativeTick(long ready, long observed)
        {
            return ready >= 0 && observed > ready && observed - ready == 1;
        }

        public static bool IsFeatureFallback(string stateKey)
        {
            return stateKey == "native" || stateKey == "blocked" || stateKey == "pending" || stateKey == "waiting-world";
        }

        public static bool IsHardFailureState(string stateKey)
        {
            return stateKey == "native" || stateKey == "blocked";
        }

        public static bool ColdLoadMatches(string savedSha, string loadedSha, long savedEntities, long loadedEntities)
        {
            return !string.IsNullOrEmpty(savedSha) && savedSha == loadedSha &&
                   savedEntities == loadedEntities;
        }

        public static bool SameTickQualified(long savedTick, long expectedTick, long readyTick, bool rowsPresent,
            bool sameTickCompared, bool sameTickStateMatches)
        {
            return rowsPresent && expectedTick >= 0 && savedTick == expectedTick && readyTick == expectedTick &&
                   sameTickCompared && sameTickStateMatches;
        }

        public static bool FreezeCompensationValid(bool engaged, int skippedFrames, int compensatedTicks,
            long savedTick, long firstRawTick, long firstCompTick, long lastRawTick, long lastCompTick)
        {
            return engaged && skippedFrames >= 1 && compensatedTicks == skippedFrames && savedTick >= 0 &&
                   firstCompTick == savedTick && firstRawTick == savedTick + 1 &&
                   lastCompTick == savedTick && lastRawTick == savedTick + 1;
        }

        public static bool ProbeIsOnConflictMethod(string methodKey, string[] protectedMethods)
        {
            if (protectedMethods == null) return false;
            for (int i = 0; i < protectedMethods.Length; i++)
                if (protectedMethods[i] == methodKey) return true;
            return false;
        }
    }
}
