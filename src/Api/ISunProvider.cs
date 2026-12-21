using System.Collections.Generic;

namespace TitanWorlds.Api
{
    /// <summary>A mod that turns the members of wide hosts into galaxy stars.</summary>
    public interface ISunProvider
    {
        /// <summary>Appends the suns of these hosts (ascending ids); one span per host, same order. Throw to fail the generation.</summary>
        IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds);

        /// <summary>Drops what CreateSuns made; called when the generation fails after it ran.</summary>
        void Discard(GalaxyData galaxy);
    }
}
