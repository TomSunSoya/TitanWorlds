using System;
using System.IO;
using BepInEx.Bootstrap;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.GameIntegration
{
    internal static class SaveLoadScopePatch
    {
        public static bool Prefix(string saveName, out P2Runtime.LoadScope __state)
        {
            try { OptionalPatchGroups.RevalidateBeforeLoad(); }
            catch (Exception e)
            {
                TitanWorldsPlugin.SafeLogWarning(CompatibilityReport.FormatCompatibilityErrorLog(
                    "TW_FEATURE_REVALIDATE_FAILED", "save-load", "revalidation-exception", e));
            }
            __state = null;
            try
            {
                __state = P2Runtime.PushLoadScope(Migration.MigrationSession.BindPath(saveName));
                Migration.MigrationSession.Begin(__state);
                return true;
            }
            catch (Exception e)
            {
                if (!Migration.MigrationSession.Reading) throw;
                Migration.MigrationSession.Error(e);
                return false;
            }
        }

        public static void Finalizer(P2Runtime.LoadScope __state, ref bool __result, Exception __exception)
        {
            try { Migration.MigrationSession.FinishRead(__state, ref __result, __exception); }
            finally { P2Runtime.PopLoadScope(__state); }
        }
    }

    internal static class SaveMetadataPatch
    {
        public static bool Prefix(string saveName, out SaveTransaction __state)
        {
            __state = null;
            // The private reader also spans the frames before data creation and
            // after teardown. Never enter native saving during either window.
            if (Migration.MigrationSession.Reading) return false;
            GameData data = GameMain.data;
            if (data == null) return true;
            if (saveName != null &&
                Migration.MigrationFiles.Reserved(System.IO.Path.GetFileName(saveName)))
                return BlockSave("TW_SAVE_BLOCKED pending galaxy upgrade.",
                    "This verification slot is reserved. Save to a different slot.");
            // A Nebula client holds the host's contract, not a save pair; Nebula blocks its saves too.
            if (HostWorldSync.IsClient)
            {
                TitanWorldsPlugin.SafeLogInfo("TW_SAVE_SKIPPED a Nebula client does not save.");
                return false;
            }
            P2Contract contract = P2Runtime.ContractFor(data.galaxy);
            bool anchorWorld = VirtualAnchorRuntime.HasRegisteredWorld(data.galaxy);
            if (!MarkerMatchesRegisteredWorld(data.gameDesc, contract, anchorWorld))
                return BlockSave("TW_SAVE_BLOCKED the active world's identity marker changed.",
                    "Titan Worlds blocked this save because its galaxy marker changed. Reload the matching save and metadata pair.");
            if (data.gameDesc == null) return true;

            if (data.gameDesc.galaxyAlgo == VirtualAnchorContract.CustomGalaxyAlgorithm)
            {
                VirtualAnchorContract anchorContract;
                try
                {
                    if (!VirtualAnchorRuntime.MatchesContract(data, out anchorContract))
                        throw new InvalidOperationException("the active native topology or descriptor differs from the frozen virtual-anchor contract");
                }
                catch (Exception e)
                {
                    return BlockSave("TW_SAVE_BLOCKED virtual anchor: " + e.Message,
                        "Titan Worlds blocked this save because its virtual-anchor contract no longer " +
                        "matches the running world. The previous save was left untouched; reload the matching save and metadata pair.");
                }
                if (!TryBeginTransaction(saveName, true, out __state,
                    "Titan Worlds could not prepare a safe virtual-anchor save. The previous save " +
                    "is unchanged; check disk space and permissions."))
                    return false;
                __state.VirtualAnchorContract = anchorContract;
                return true;
            }

            if (P2Contract.DescriptorIsCustom(data.gameDesc))
            {
                if (contract == null || contract.Stars == null)
                {
                    return BlockSave("TW_SAVE_BLOCKED the expanded world has no frozen generation contract.",
                        "Titan Worlds blocked this save because the world's generation contract " +
                        "is no longer available in this session. Restarting the game and loading the world again " +
                        "restores it; the previous save was left untouched.");
                }
                if (!MasterGalaxyAdapter.MatchesContract(data.galaxy, contract) ||
                    !CentralMultiStarRuntime.MatchesContract(data.galaxy, contract))
                {
                    return BlockSave("TW_SAVE_BLOCKED the loaded world topology no longer matches the contract.",
                        "Titan Worlds blocked this save because the running world no longer matches the frozen contract; " +
                        "the previous save was left untouched.");
                }
                if (SunProviderRun.LiveReason(data.galaxy, contract) is string sunReason)
                {
                    return BlockSave("TW_SAVE_BLOCKED the loaded stars no longer match the sun mapping (" + sunReason + ").",
                        "Titan Worlds blocked this save because the suns no longer match the world's sun mapping; " +
                        "the previous save was left untouched.");
                }
                try
                {
                    P2Runtime.VerifySaveDescriptor(data.gameDesc, contract);
                }
                catch (TitanWorldsGenerationException e)
                {
                    return BlockSave("TW_SAVE_BLOCKED the loaded descriptor no longer matches the contract (" +
                        e.DataPath + ": " + e.Reason + ").",
                        "Titan Worlds blocked this save because the running world settings (" + e.DataPath +
                        ") no longer match the frozen contract; the previous save was left untouched.");
                }
                catch (Exception e)
                {
                    return BlockSave("TW_SAVE_BLOCKED descriptor verification failed (" + e.GetType().Name + ": " + e.Message + ").",
                        "Titan Worlds blocked this save because the running descriptor could not be verified against the " +
                        "frozen contract; the previous save was left untouched.");
                }
                if (!TryBeginTransaction(saveName, true, out __state,
                    "Titan Worlds could not prepare a safe save (the previous save is " +
                    "unchanged). Check disk space/permissions and the BepInEx log."))
                    return false;
                __state.Contract = contract;
                __state.HasScaledFactory = LegacyBeltPlane.HasScaledFactory(data);
                GalaxySaveLock.Begin(__state);
                return true;
            }

            // Vanilla save: coordinate only when an old custom sidecar would be
            // orphaned by overwriting its main file.
            string path = GameSave.SavePath(saveName);
            if (!File.Exists(SaveMetadataStore.SidecarPath(path))) return true;
            return TryBeginTransaction(saveName, false, out __state,
                "Titan Worlds could not safely overwrite a save that has custom metadata. " +
                "The previous save is unchanged; back it up and check the BepInEx log.");
        }

        internal static bool MarkerMatchesRegisteredWorld(GameDesc descriptor, P2Contract expanded, bool anchor) =>
            (expanded == null || P2Contract.DescriptorIsCustom(descriptor)) &&
            (!anchor || descriptor?.galaxyAlgo == VirtualAnchorContract.CustomGalaxyAlgorithm);

        private static bool BlockSave(string logMessage, string uiMessage)
        {
            TitanWorldsPlugin.SafeLogError(logMessage);
            TitanWorldsRuntime.Enqueue(uiMessage);
            return false;
        }

        // DSPModSave 1.2.2 OnSave flattens the original slot name even when DSP allows subdirectories.
        internal static string ModSavePath(string folder, string saveName) =>
            Path.Combine(folder, saveName.ValidFileName() + ".moddsv");

        private static bool TryBeginTransaction(string saveName, bool customWorld,
            out SaveTransaction transaction, string failUiMessage)
        {
            string companion = Chainloader.PluginInfos.ContainsKey("crecheng.DSPModSave")
                ? ModSavePath(GameConfig.gameSaveFolder, saveName) : null;
            transaction = SaveTransaction.Begin(GameSave.SavePath(saveName), customWorld, companion);
            if (transaction.Prepared) return true;
            TitanWorldsPlugin.SafeLogError("TW_SAVE_BLOCKED " + transaction.PrepareError);
            TitanWorldsRuntime.Enqueue(failUiMessage);
            transaction = null;
            return false;
        }

        // All save postfixes, including DSPModSave's optional companion writer, run
        // before this transaction commits or restores its files. Preserve exceptions.
        public static void Finalizer(Exception __exception, ref bool __result, ref SaveTransaction __state)
        {
            if (__state == null) return;
            var transaction = __state;
            __state = null;
            GalaxySaveLock.End(transaction);
            if (__exception != null) __result = false;
            Finish(transaction, ref __result);
        }

        private static void Finish(SaveTransaction transaction, ref bool __result)
        {
            if (!__result)
            {
                bool restored = transaction.Rollback();
                foreach (string message in transaction.Messages) TitanWorldsPlugin.SafeLogError(message);
                if (!restored)
                {
                    TitanWorldsRuntime.Enqueue("Titan Worlds could not restore the previous save after a failed write. " +
                        "Backups were retained next to the save; do not overwrite it and check the BepInEx log.");
                }
                return;
            }
            string error;
            bool committed = transaction.VirtualAnchorContract != null
                ? transaction.CommitMetadata((hash, bytes) => VirtualAnchorMetadataStore.Serialize(
                    transaction.VirtualAnchorContract, hash, bytes, TitanWorldsPlugin.PluginVersion), out error)
                : transaction.Commit(transaction.Contract, TitanWorldsPlugin.PluginVersion, out error);
            foreach (string message in transaction.Messages) TitanWorldsPlugin.SafeLogInfo(message);
            if (!committed)
            {
                __result = false;
                if (transaction.LastRollbackSucceeded)
                {
                    TitanWorldsPlugin.SafeLogError("TW_SAVE_FAILED metadata commit failed; previous save restored: " + error);
                    TitanWorldsRuntime.Enqueue("Titan Worlds could not write the save metadata, so this save was " +
                        "reported as failed and the previous save was restored. Check disk space/permissions.");
                }
                else
                {
                    TitanWorldsPlugin.SafeLogError("TW_SAVE_FAILED metadata commit failed and rollback FAILED: " + error +
                        " backups retained: " + (transaction.MainBackup ?? "(none)") + " / " +
                        (transaction.SidecarBackup ?? "(none)") + " / " + (transaction.ModSaveBackup ?? "(none)"));
                    TitanWorldsRuntime.Enqueue("Titan Worlds could not write the save metadata AND could not restore the " +
                        "previous save. Backups were retained next to the save; do not overwrite it and check the log.");
                }
            }
        }
    }

}
