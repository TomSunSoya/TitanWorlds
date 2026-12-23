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
    /// A provider must append after Titan Worlds' CreateGalaxy postfix (HarmonyAfter "net.titanworlds.plugin"),
    /// or its stars fail the hive clearance check. Titan Worlds' physics for a system (member gravity,
    /// environment damage, sail assist) runs only while the local star is the host: the provider's nearest-star
    /// lookup must keep returning the host while the player is in the system.
    /// Titan Worlds neither saves nor checks stars appended through this API: a save that has them loads
    /// correctly only while the same mod appends the same stars again.
    /// </summary>
    public static class CentralSystems
    {
        /// <summary>Ids of the hosts of central multi-star systems, ascending.</summary>
        public static IReadOnlyList<int> HostStarIds(GalaxyData galaxy) =>
            Array.AsReadOnly(CentralMultiStarRuntime.Enumerate(galaxy).Select(system => system.Host.id)
                .OrderBy(id => id).ToArray());

        /// <summary>
        /// The live member records, visual primary first; empty when the host has no system.
        /// A provider may rewrite galaxy, index, id, position, uPosition, planetCount, planets and hiveAstroOrbits
        /// on a member. Every other field and the whole host record are read-only: Titan Worlds reads them live.
        /// Titan Worlds writes uPosition of every member but the host at each game tick; keep the member's
        /// astrosData entry in step with that tick.
        /// </summary>
        public static IReadOnlyList<StarData> Members(GalaxyData galaxy, int hostStarId) =>
            Find(galaxy, hostStarId)?.Members ?? Array.Empty<StarData>();

        /// <summary>
        /// Universe positions of the members at a tick, in member order: the host position plus the contract
        /// offset in AU, using the host position captured at registration. Same values as TitanWorlds' own
        /// kinematics. Safe from any thread after CreateGalaxy returned; main thread only during generation.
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
        /// Stops TitanWorlds' member presentation, starmap members, badge, system card, finder entry and centered
        /// sphere for this system. Kinematics, physics, environment damage, panels, Dark Fog obstacles, fleets
        /// and vessels stay. Per galaxy, not saved: call it after every generation and load, on the main thread
        /// in the CreateGalaxy postfix. Idempotent. Throws InvalidOperationException once a Dyson sphere of this
        /// host exists in the live game, because Titan Worlds checks the flag when it initialises a sphere.
        /// </summary>
        public static void TakeOver(GalaxyData galaxy, int hostStarId) => SetTakenOver(galaxy, hostStarId, true);

        /// <summary>
        /// Undoes TakeOver: Titan Worlds draws the system again. Call it when a provider fails after taking
        /// over some hosts. Idempotent, same guard and exceptions as TakeOver.
        /// </summary>
        public static void Release(GalaxyData galaxy, int hostStarId) => SetTakenOver(galaxy, hostStarId, false);

        private static void SetTakenOver(GalaxyData galaxy, int hostStarId, bool value)
        {
            CentralMultiStarSystem system = Find(galaxy, hostStarId) ??
                throw new ArgumentException("No central system at host " + hostStarId + ".", nameof(hostStarId));
            if (CentralMultiStarRuntime.HasDysonSphere(galaxy, system.Host))
                throw new InvalidOperationException("A Dyson sphere of host " + hostStarId + " already exists.");
            system.TakenOver = value;
        }

        public static bool IsTakenOver(GalaxyData galaxy, int hostStarId) => Find(galaxy, hostStarId)?.TakenOver == true;

        /// <summary>Stars TitanWorlds generated, before any mod appended to the galaxy; recorded for every Titan Worlds galaxy.</summary>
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
