using System;

namespace TitanWorlds.Validation
{
    /// <summary>
    /// A generation failure that Titan Worlds can describe precisely: which stage
    /// rejected the request and which data path was wrong. The original exception is
    /// preserved through InnerException when there is one.
    /// </summary>
    public sealed class TitanWorldsGenerationException : InvalidOperationException
    {
        public string Stage { get; private set; }
        public string DataPath { get; private set; }
        public string Reason { get; private set; }

        public TitanWorldsGenerationException(string stage, string dataPath, string reason)
            : this(stage, dataPath, reason, null)
        {
        }

        public TitanWorldsGenerationException(string stage, string dataPath, string reason, Exception inner)
            : base("Titan Worlds " + stage + " failed at " + dataPath + ": " + reason, inner)
        {
            Stage = stage ?? "Unknown";
            DataPath = dataPath ?? "?";
            Reason = reason ?? "unknown error";
        }
    }
}
