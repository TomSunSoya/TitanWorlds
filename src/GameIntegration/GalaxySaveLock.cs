using System;
using System.IO;
using System.Threading;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Persistence;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// DSP serializes a planet under planetProcessingLock, then releases it and
    /// immediately competes with the scanner again. During an expanded save, keep
    /// one outer acquisition for the native galaxy block. Each original reentrant
    /// enter, validation, write and exit still runs. Nothing owns the monitor
    /// during screenshots, factory export, metadata hashing or rollback.
    /// </summary>
    internal static class GalaxySaveLock
    {
        private const FeatureId Id = FeatureId.GalaxySaveLock;

        [ThreadStatic] private static SaveTransaction activeSave;

        // Only a prepared transaction can open the window. A nested save cannot
        // clear or replace the outer transaction on its return.
        internal static void Begin(SaveTransaction transaction)
        {
            if (activeSave == null && transaction.Prepared && transaction.Contract != null)
                activeSave = transaction;
        }

        internal static void End(SaveTransaction transaction)
        {
            if (ReferenceEquals(activeSave, transaction)) activeSave = null;
        }

        internal struct Lease
        {
            internal object Gate;
            internal bool Taken;
        }

        internal static void Install(Harmony harmony, RewriteAudit audit)
        {
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(GalaxyData), "ExportRuntimeData",
                    new[] { typeof(BinaryWriter) }),
                prefix: PatchHelpers.Hook(typeof(GalaxySaveLock), nameof(Prefix)),
                finalizer: PatchHelpers.Hook(typeof(GalaxySaveLock), nameof(Finalizer)));
        }

        internal static bool Eligible(WorldFeatureState.Snapshot world, GalaxyData galaxy, BinaryWriter writer)
        {
            if (world == null || !world.Active(Id) || !ReferenceEquals(world.Galaxy, galaxy) ||
                activeSave == null || !ReferenceEquals(activeSave.Contract, world.Contract) ||
                writer == null || writer.GetType() != typeof(BinaryWriter))
                return false;

            // A later hook must not be called under a longer critical section.
            // This check happens once per save, before acquiring any game lock.
            PatchGroupState group = OptionalPatchGroups.State(Id);
            if (group == null || !group.Available || group.Plan == null) return false;
            foreach (var dependency in group.Plan.ConflictMethods)
                if (OptionalPatchGroups.Foreign(dependency)) return false;
            return true;
        }

        private static void Prefix(GalaxyData __instance, BinaryWriter __0, ref Lease __state)
        {
            __state = default;
            if (activeSave == null || !PlanetModelingManager.scanBusy) return;
            WorldFeatureState.Snapshot world = WorldFeatureState.Published;
            if (!Eligible(world, __instance, __0)) return;
            object gate = PlanetModelingManager.planetProcessingLock;
            if (gate == null) return;
            __state.Gate = gate;
            Monitor.Enter(gate, ref __state.Taken);
            WorldFeatureState.MarkTriggered(world, Id, "scan-busy");
        }

        // Harmony invokes the finalizer on both success and exceptions. Never
        // suppress an export error; the save transaction still has to roll back.
        private static void Finalizer(ref Lease __state)
        {
            if (!__state.Taken) return;
            __state.Taken = false;
            Monitor.Exit(__state.Gate);
        }
    }
}
