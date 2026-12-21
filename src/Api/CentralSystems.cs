using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.Api
{
    /// <summary>
    /// Central multi-star systems for a mod that turns their members into real galaxy stars.
    /// A host is the galaxy star at the barycenter; its members are visual copies outside the galaxy.
    /// </summary>
    public static class CentralSystems
    {
        /// <summary>Ids of the hosts of central multi-star systems, ascending.</summary>
        public static IReadOnlyList<int> HostStarIds(GalaxyData galaxy) =>
            Array.AsReadOnly(CentralMultiStarRuntime.Enumerate(galaxy).Select(system => system.Host.id)
                .OrderBy(id => id).ToArray());

        /// <summary>
        /// The live member records, visual primary first; empty when the host has no system.
        /// A provider may rewrite galaxy, index, id, position, uPosition, planets and hiveAstroOrbits on them;
        /// TitanWorlds keeps writing uPosition of every member but the host, and reads the stellar fields.
        /// </summary>
        public static IReadOnlyList<StarData> Members(GalaxyData galaxy, int hostStarId) =>
            Find(galaxy, hostStarId)?.Members ?? Array.Empty<StarData>();

        /// <summary>
        /// Universe positions of the members at a tick, in member order: the host position plus the contract
        /// offset in AU, using the host position captured at registration. Same values as TitanWorlds' own
        /// kinematics. Safe from any thread once the galaxy is published; main thread only during generation.
        /// </summary>
        public static void Positions(GalaxyData galaxy, int hostStarId, long tick, VectorLF3[] into)
        {
            CentralMultiStarSystem system = Find(galaxy, hostStarId) ??
                throw new ArgumentException("No central system at host " + hostStarId + ".", nameof(hostStarId));
            if (into == null || into.Length < system.VisualMembers.Length)
                throw new ArgumentException("The array is shorter than the member count.", nameof(into));
            Write(system, tick, into);
        }

        /// <summary>
        /// Stops TitanWorlds' member presentation, starmap members and centered sphere for this system.
        /// Kinematics, physics, environment damage, panels, Dark Fog obstacles, fleets and vessels stay.
        /// Per galaxy, not saved; call it after every generation and load, on the main thread in the CreateGalaxy
        /// postfix, before any Dyson sphere of that host is initialised (TitanWorlds checks the flag when it
        /// initialises a sphere). It cannot be undone: a provider that aborts simply does not call it.
        /// </summary>
        public static void TakeOver(GalaxyData galaxy, int hostStarId)
        {
            CentralMultiStarSystem system = Find(galaxy, hostStarId) ??
                throw new ArgumentException("No central system at host " + hostStarId + ".", nameof(hostStarId));
            system.TakenOver = true;
        }

        public static bool IsTakenOver(GalaxyData galaxy, int hostStarId) => Find(galaxy, hostStarId)?.TakenOver == true;

        /// <summary>Stars TitanWorlds generated, before any mod appended to the galaxy.</summary>
        public static int GeneratedStarCount(GalaxyData galaxy) => CentralMultiStarRuntime.GeneratedStarCount(galaxy);

        // The published snapshot has no lock; the table behind TryGet takes a monitor.
        private static CentralMultiStarSystem Find(GalaxyData galaxy, int hostId)
        {
            CentralMultiStarSystem[] published = CentralMultiStarRuntime.SimulationSystems(galaxy);
            if (published != null && (uint)(hostId - 1) < (uint)published.Length && published[hostId - 1] != null)
                return published[hostId - 1];
            return CentralMultiStarRuntime.TryGet(galaxy, hostId, out CentralMultiStarSystem system) ? system : null;
        }

        internal static void Write(CentralMultiStarSystem system, long tick, VectorLF3[] into)
        {
            Span<MasterVector> offsets = stackalloc MasterVector[system.VisualMembers.Length];
            system.Contract.WritePositions(Math.Max(tick, 0), offsets);
            VectorLF3 center = system.HostPosition;
            for (int i = 0; i < offsets.Length; i++)
                into[i] = center + new VectorLF3(offsets[i].X, offsets[i].Y, offsets[i].Z) * CentralStarKinematics.UnitsPerAu;
        }
    }
}
