using System;
using System.Globalization;

namespace TitanWorlds.Preview
{
    /// <summary>Elapsed monotonic-clock phases of one preview that reached computation.</summary>
    public sealed class PreviewTimings
    {
        private PreviewTimings(double debounceMilliseconds, double frameWaitMilliseconds, double topologyMilliseconds,
            double validationMilliseconds, double displayModelMilliseconds, double controlsRefreshMilliseconds,
            double synchronousWorkMilliseconds, double totalMilliseconds, double? unityFrameMilliseconds)
        {
            DebounceMilliseconds = debounceMilliseconds;
            FrameWaitMilliseconds = frameWaitMilliseconds;
            TopologyMilliseconds = topologyMilliseconds;
            ValidationMilliseconds = validationMilliseconds;
            DisplayModelMilliseconds = displayModelMilliseconds;
            ControlsRefreshMilliseconds = controlsRefreshMilliseconds;
            SynchronousWorkMilliseconds = synchronousWorkMilliseconds;
            TotalMilliseconds = totalMilliseconds;
            UnityFrameMilliseconds = unityFrameMilliseconds;
        }

        /// <summary>Time from the most recent edit to the request being taken, including polling delay.</summary>
        public double DebounceMilliseconds { get; }
        public double FrameWaitMilliseconds { get; }
        public double TopologyMilliseconds { get; }
        public double ValidationMilliseconds { get; }
        public double DisplayModelMilliseconds { get; }
        public double ValidationAndDisplayMilliseconds => ValidationMilliseconds + DisplayModelMilliseconds;
        public double ControlsRefreshMilliseconds { get; }
        public double SynchronousWorkMilliseconds { get; }
        public double TotalMilliseconds { get; }

        /// <summary>Optional Unity frame measurement, which also includes work outside the preview.</summary>
        public double? UnityFrameMilliseconds { get; }

        public static PreviewTimings Measure(long scheduledAt, long dequeuedAt, long startedAt,
            long topologyTicks, long validationTicks, long displayModelTicks, long controlsTicks,
            long finishedAt, long frequency, double? unityFrameMilliseconds = null) =>
            MeasurePhases(scheduledAt, dequeuedAt, startedAt, topologyTicks, validationTicks, displayModelTicks,
                controlsTicks, finishedAt, frequency, 0, unityFrameMilliseconds);

        internal static PreviewTimings MeasurePhases(long scheduledAt, long dequeuedAt, long startedAt,
            long topologyTicks, long validationTicks, long displayModelTicks, long controlsTicks,
            long finishedAt, long frequency, long suspendedTicks, double? unityFrameMilliseconds = null)
        {
            if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
            if (scheduledAt > dequeuedAt || dequeuedAt > startedAt || startedAt > finishedAt)
                throw new ArgumentException("Preview timestamps must be in chronological order.");
            if (topologyTicks < 0) throw new ArgumentOutOfRangeException(nameof(topologyTicks));
            if (validationTicks < 0) throw new ArgumentOutOfRangeException(nameof(validationTicks));
            if (displayModelTicks < 0) throw new ArgumentOutOfRangeException(nameof(displayModelTicks));
            if (controlsTicks < 0) throw new ArgumentOutOfRangeException(nameof(controlsTicks));
            if (suspendedTicks < 0 || suspendedTicks > Elapsed(startedAt, finishedAt))
                throw new ArgumentOutOfRangeException(nameof(suspendedTicks));
            ValidateFrame(unityFrameMilliseconds);

            double scale = 1000.0 / frequency;
            return new PreviewTimings(
                Elapsed(scheduledAt, dequeuedAt) * scale,
                Elapsed(dequeuedAt, startedAt) * scale,
                topologyTicks * scale,
                validationTicks * scale,
                displayModelTicks * scale,
                controlsTicks * scale,
                (Elapsed(startedAt, finishedAt) - suspendedTicks) * scale,
                Elapsed(scheduledAt, finishedAt) * scale,
                unityFrameMilliseconds);
        }

        public PreviewTimings WithUnityFrame(double? unityFrameMilliseconds)
        {
            ValidateFrame(unityFrameMilliseconds);
            return new PreviewTimings(DebounceMilliseconds, FrameWaitMilliseconds, TopologyMilliseconds,
                ValidationMilliseconds, DisplayModelMilliseconds, ControlsRefreshMilliseconds,
                SynchronousWorkMilliseconds, TotalMilliseconds, unityFrameMilliseconds);
        }

        internal string ToLogFields()
        {
            string frame = UnityFrameMilliseconds?.ToString("F3", CultureInfo.InvariantCulture) ?? "unavailable";
            return FormattableString.Invariant(
                $"debounceMs={DebounceMilliseconds:F3} frameWaitMs={FrameWaitMilliseconds:F3} topologyMs={TopologyMilliseconds:F3} validationMs={ValidationMilliseconds:F3} displayModelMs={DisplayModelMilliseconds:F3} controlsMs={ControlsRefreshMilliseconds:F3} syncMs={SynchronousWorkMilliseconds:F3} totalMs={TotalMilliseconds:F3} frameMs={frame}");
        }

        private static double Elapsed(long start, long end)
        {
            // Subtract integer timestamps first to retain sub-millisecond precision
            // after long uptimes. Unsigned arithmetic also handles crossing zero.
            return unchecked((ulong)end - (ulong)start);
        }

        private static void ValidateFrame(double? milliseconds)
        {
            if (milliseconds.HasValue &&
                (milliseconds.Value < 0 || double.IsNaN(milliseconds.Value) || double.IsInfinity(milliseconds.Value)))
                throw new ArgumentOutOfRangeException(nameof(milliseconds));
        }
    }
}
