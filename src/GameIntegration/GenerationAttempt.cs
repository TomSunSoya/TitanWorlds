using System;
using System.Threading;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// State owned by one UniverseGen.CreateGalaxy call. A Harmony __state instance
    /// is created by the prefix and consumed by the postfix/finalizer, so concurrent
    /// or nested calls cannot overwrite each other's diagnostics, context or the
    /// PlanetGen.gasCoef value that vanilla restores only on its success path.
    /// </summary>
    public sealed class GenerationAttempt
    {
        private static long _nextAttemptId;
        public readonly long AttemptId = Interlocked.Increment(ref _nextAttemptId);
        public string Context;
        public DateTime StartedUtc;
        public float StartRealtime;
        public float OriginalGasCoef;
        public bool GuardOwned;
        public bool Completed;
        public bool FailureRestoreNeeded;
        public GenerationInput Input;   // raw input first, shared theme order added before generation
        public GalaxySnapshot Snapshot;
        public string SnapshotJson;
        public string SnapshotHash;
        public string FailureStage;
        public string FailurePath;
        public string FailureReason;
        public double DurationMs;
        public bool Expanded;
        internal bool SunsRequested;   // the sun provider made suns that a failure must discard
        public P2Contract Contract;
        public VirtualAnchorContract VirtualAnchorContract;
        internal GalaxySetupHooks.Selection PanelPreview;
        internal GameDesc Descriptor;
    }
}
