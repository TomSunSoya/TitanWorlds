using System;

namespace TitanWorlds.Models
{
    [Flags]
    internal enum StellarEvolution : byte
    {
        None = 0,
        Remnant = 1,
        Exposed = 2,
        WhiteDwarfCompanion = 4,
        GiantCompanion = 8
    }

    internal readonly struct EvolutionVeinGoal
    {
        internal readonly EVeinType Type;
        internal readonly int Clusters;
        internal readonly bool Guaranteed;

        internal EvolutionVeinGoal(EVeinType type, int clusters, bool guaranteed = false)
        {
            Type = type;
            Clusters = clusters;
            Guaranteed = guaranteed;
        }
    }
}
