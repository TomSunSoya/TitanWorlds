using System.Diagnostics;

namespace TitanWorlds.Preview
{
    // Used only by opt-in diagnostics. All timestamps use the same monotonic clock.
    internal sealed class PreviewWork
    {
        private long? _topologyStarted;
        internal long ScheduledAt, StartedAt, SuspendedAt, SuspendedTicks, BackgroundVerificationTicks;
        internal long TopologyTicks { get; private set; }
        internal long ValidationTicks { get; set; }

        internal void BeginTopology() { _topologyStarted = Stopwatch.GetTimestamp(); }

        internal void EndTopology()
        {
            if (!_topologyStarted.HasValue) return;
            TopologyTicks = Stopwatch.GetTimestamp() - _topologyStarted.Value;
            _topologyStarted = null;
        }
    }
}
