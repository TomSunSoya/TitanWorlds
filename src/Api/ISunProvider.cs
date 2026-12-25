using System.Collections.Generic;

namespace TitanWorlds.Api
{
    /// <summary>A mod that turns the members of wide hosts into galaxy stars and owns their Dyson spheres.</summary>
    public interface ISunProvider
    {
        /// <summary>
        /// Called once at the end of a generation or load that has wide hosts, never otherwise. Appends the suns of these
        /// hosts (ascending ids): one span per host, same order, sun k = member k of the host's system. Throw to fail the generation.
        /// A wide host's sphere stays native, with the host's own luminosity; Titan Worlds applies no shared sphere to it and the provider owns it.
        /// Sun k must be in this galaxy with id FirstSunStarId + k and index id - 1, and carry member k's stellar fields exactly
        /// (seed, type, spectrum, mass, radius, luminosity, temperature and the rest of the frozen record). Reusing Titan Worlds'
        /// member StarData objects passes; a new StarData must copy every field. The same check runs again before each save.
        /// The galaxy must end with at most StarCapacity.MaxStars stars, or the generation or load fails. A new galaxy whose suns
        /// would not fit has its system sizes lowered evenly (one ceiling for every system, the room left over shared in a seeded
        /// order; the birth system keeps its design), so the call never sees more suns than fit; a load keeps the saved sizes.
        /// </summary>
        IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds);

        /// <summary>Drops what CreateSuns made; called when the generation or load fails after it ran. Must not throw.</summary>
        void Discard(GalaxyData galaxy);
    }
}
