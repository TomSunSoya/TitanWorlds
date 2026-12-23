using System;
using System.Runtime.CompilerServices;
using System.Threading;
using TitanWorlds.Compatibility;
using TitanWorlds.Models;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    internal enum RuntimeWorldKind
    {
        None,
        MenuDemo,
        Vanilla,
        Expanded
    }

    /// <summary>
    /// Publishes an immutable per-world eligibility snapshot. Installation
    /// eligibility, world eligibility and actual scene triggers stay separate.
    /// Hot paths only read volatile fields and never reflect, hash or log.
    /// </summary>
    internal static class WorldFeatureState
    {
        // Trigger observations belong to one world, never to a reusable global slot.
        // A same-world eligibility refresh shares them; a new world starts clean.
        internal sealed class Observations
        {
            internal readonly string[] Detail = new string[FeatureCount];
            internal readonly string[] NotApplicable = new string[FeatureCount];
        }

        private static readonly int FeatureCount = Enum.GetValues(typeof(FeatureId)).Length;

        internal sealed class Snapshot
        {
            internal readonly GalaxyData Galaxy;
            internal readonly P2Contract Contract;
            internal readonly bool Expanded;
            internal readonly int ActiveMask;

            internal readonly Observations Triggers;

            internal Snapshot(GalaxyData galaxy, P2Contract contract, int activeMask, Observations triggers)
            {
                Galaxy = galaxy;
                Contract = contract;
                Expanded = true;
                Triggers = triggers;
                ActiveMask = activeMask;
            }

            internal bool Active(FeatureId feature) =>
                (ActiveMask & (1 << (int)feature)) != 0;
        }

        private static Snapshot _published;
        internal static Snapshot Published => Volatile.Read(ref _published);

        internal static void Publish(GalaxyData galaxy, P2Contract contract)
        {
            Snapshot previous = Published;
            if (galaxy == null || contract == null)
            {
                Volatile.Write(ref _published, null);
                return;
            }
            bool same = previous != null && ReferenceEquals(previous.Galaxy, galaxy) &&
                ReferenceEquals(previous.Contract, contract);
            Volatile.Write(ref _published, new Snapshot(galaxy, contract, AvailabilityMask(),
                same ? previous.Triggers : new Observations()));
        }

        private static int AvailabilityMask()
        {
            if (OptionalPatchGroups.ResidualPatchesBlockWorlds) return 0;
            int mask = 0;
            foreach (FeatureId feature in Enum.GetValues(typeof(FeatureId)))
            {
                if (feature == FeatureId.CentralMultiStarPhysics) continue;
                if (OptionalPatchGroups.IsAvailable(feature)) mask |= 1 << (int)feature;
            }
            return mask;
        }

        internal static void Refresh()
        {
            // An installation change must never republish a world that just unloaded.
            Snapshot current = Published;
            if (current == null) return;
            var next = new Snapshot(current.Galaxy, current.Contract, AvailabilityMask(), current.Triggers);
            Interlocked.CompareExchange(ref _published, next, current);
        }

        internal static void SynchronizeCurrentWorld()
        {
            Snapshot current = Published;
            GalaxyData galaxy = null;
            bool menuDemo = false;
            try
            {
                menuDemo = DSPGame.IsMenuDemo;
                if (!menuDemo && GameMain.data != null) galaxy = GameMain.data.galaxy;
            }
            catch
            {
                galaxy = null;
            }
            if (current != null && (galaxy == null || !ReferenceEquals(current.Galaxy, galaxy)))
            {
                Publish(null, null);
                current = null;
            }
            if (menuDemo || galaxy == null || current != null) return;
            P2Contract contract = P2Runtime.ContractFor(galaxy);
            if (contract != null && ReferenceEquals(contract, P2Runtime.CurrentContract))
                Publish(galaxy, contract);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsActive(FeatureId feature, PlanetData planet = null)
        {
            // Device-thread hot path: one published immutable snapshot and one
            // bit test. No monitor, dictionary, reflection, Unity query or alloc.
            Snapshot snapshot = Published;
            return snapshot != null && snapshot.Active(feature) &&
                (planet == null || ReferenceEquals(planet.galaxy, snapshot.Galaxy));
        }

        internal static bool IsExpandedWorldActive
        {
            get
            {
                Snapshot snapshot = Published;
                return snapshot != null && snapshot.Expanded;
            }
        }

        internal static RuntimeWorldKind CurrentWorldKind
        {
            get
            {
                try
                {
                    if (DSPGame.IsMenuDemo) return RuntimeWorldKind.MenuDemo;
                }
                catch
                {
                    return RuntimeWorldKind.None;
                }
                Snapshot snapshot = Published;
                if (snapshot != null && snapshot.Expanded) return RuntimeWorldKind.Expanded;
                try
                {
                    if (GameMain.data != null && GameMain.data.galaxy != null) return RuntimeWorldKind.Vanilla;
                }
                catch
                {
                    return RuntimeWorldKind.None;
                }
                return RuntimeWorldKind.None;
            }
        }

        internal static bool IsCentralWorld
        {
            get
            {
                Snapshot snapshot = Published;
                return snapshot != null && snapshot.Contract != null && snapshot.Contract.NeedsCentralMultiStar;
            }
        }

        internal static int StateQueryCount => OptionalPatchGroups.StateQueryCount;

        internal static void MarkTriggered(FeatureId feature, string detail = null)
        {
            Snapshot world = Published;
            if (world != null) MarkTriggered(world, feature, detail);
        }

        internal static void MarkTriggered(Snapshot world, FeatureId feature, string detail)
        {
            ref string slot = ref world.Triggers.Detail[(int)feature];
            if (Volatile.Read(ref slot) == null)
                Interlocked.CompareExchange(ref slot, detail ?? string.Empty, null);
        }

        internal static void NoteNotApplicable(FeatureId feature, string reason)
        {
            var state = Published?.Triggers;
            if (state == null || Volatile.Read(ref state.Detail[(int)feature]) != null) return;
            Interlocked.CompareExchange(ref state.NotApplicable[(int)feature], reason, null);
        }

        internal static bool Triggered(FeatureId feature) => TriggerDetail(feature) != null;

        internal static string TriggerDetail(FeatureId feature)
        {
            var state = Published?.Triggers;
            return state == null ? null : Volatile.Read(ref state.Detail[(int)feature]);
        }

        internal static string NotApplicableReason(FeatureId feature)
        {
            var state = Published?.Triggers;
            return state == null ? null : Volatile.Read(ref state.NotApplicable[(int)feature]);
        }
    }
}
