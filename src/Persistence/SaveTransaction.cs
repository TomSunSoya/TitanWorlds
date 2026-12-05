using System;
using System.Collections.Generic;
using System.IO;
using TitanWorlds.Models;

namespace TitanWorlds.Persistence
{
    /// <summary>
    /// Coordinates one main-save write with its custom metadata. The vanilla writer
    /// overwrites the main file in place, so the previous main+sidecar pair is copied
    /// to unique temporary backups before the write. A metadata failure then rolls the
    /// pair back and reports the save as failed. Backups are deleted only after a
    /// successful restore; otherwise they are retained and their paths are reported.
    /// When DSPModSave participates, its companion is part of the same rollback.
    /// </summary>
    public sealed class SaveTransaction
    {
        public string MainPath;
        public string SidecarPath;
        public string MainBackup;
        public string SidecarBackup;
        internal string ModSaveBackup;
        private string _modSavePath;
        private bool _hadModSave;
        public bool HadMain;
        public bool HadSidecar;
        public bool IsCustom;
        internal bool HasScaledFactory;
        public bool Prepared;
        public string PrepareError;
        public P2Contract Contract;
        public VirtualAnchorContract VirtualAnchorContract;
        public bool LastRollbackSucceeded;
        public readonly List<string> Messages = new List<string>();

        public static SaveTransaction Begin(string savePath, bool isCustom) => Begin(savePath, isCustom, null);

        internal static SaveTransaction Begin(string savePath, bool isCustom, string modSavePath)
        {
            var transaction = new SaveTransaction();
            transaction.MainPath = savePath;
            transaction.SidecarPath = SaveMetadataStore.SidecarPath(savePath);
            transaction.IsCustom = isCustom;
            transaction.HadMain = File.Exists(savePath);
            transaction.HadSidecar = File.Exists(transaction.SidecarPath);
            if (!isCustom && !transaction.HadSidecar)
            {
                transaction.Prepared = true;
                return transaction;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(savePath));
                if (modSavePath != null)
                {
                    transaction._modSavePath = modSavePath;
                    transaction._hadModSave = File.Exists(modSavePath);
                }
                // Never overwrite a backup from an earlier interrupted transaction.
                // Unique names let a retry proceed without destroying recoverable data.
                string suffix = ".twsavebak." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "." +
                    Guid.NewGuid().ToString("N").Substring(0, 8);
                if (transaction.HadMain) transaction.MainBackup = CopyBackup(savePath, suffix + ".main");
                if (transaction.HadSidecar) transaction.SidecarBackup =
                    CopyBackup(transaction.SidecarPath, suffix + ".meta");
                if (transaction._hadModSave) transaction.ModSaveBackup =
                    CopyBackup(transaction._modSavePath, suffix + ".moddsv");
                transaction.Prepared = true;
            }
            catch (Exception e)
            {
                transaction.PrepareError = "pre-save backup failed: " + e.GetType().Name + ": " + e.Message;
                transaction.Prepared = false;
                // Remove only this transaction's partial backups. Older backups are
                // never touched.
                transaction.Cleanup();
            }
            return transaction;
        }

        private static string CopyBackup(string path, string suffix)
        {
            string backup = path + suffix;
            File.Copy(path, backup, false);
            return backup;
        }

        /// <summary>Called after the vanilla writer returned true.</summary>
        public bool Commit(P2Contract contract, string pluginVersion, out string error)
        {
            return CommitMetadata((hash, bytes) =>
            {
                if (contract == null) throw new InvalidOperationException("no frozen contract");
                return HasScaledFactory ? SaveMetadataStore.SerializeScaledFactory(contract, hash, bytes, pluginVersion)
                    : SaveMetadataStore.Serialize(contract, hash, bytes, pluginVersion);
            }, out error);
        }

        /// <summary>Shares the same pair backup/rollback protocol across versioned save formats.</summary>
        public bool CommitMetadata(Func<string, long, string> serializeMetadata, out string error)
        {
            error = null;
            try
            {
                if (IsCustom)
                {
                    long bytes = new FileInfo(MainPath).Length;
                    string hash = SaveMetadataStore.HashFile(MainPath);
                    if (serializeMetadata == null) throw new InvalidOperationException("no metadata serializer");
                    string content = serializeMetadata(hash, bytes);
                    SaveMetadataStore.WriteAtomic(SidecarPath, content);
                    Messages.Add("TW_SAVE_METADATA_OK save=" + Path.GetFileName(MainPath) + " bytes=" + bytes);
                }
                else if (File.Exists(SidecarPath))
                {
                    File.Delete(SidecarPath);
                    Messages.Add("TW_SAVE_SIDECAR_REMOVED save=" + Path.GetFileName(MainPath));
                }
                LastRollbackSucceeded = true;
                Cleanup();
                return true;
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                LastRollbackSucceeded = RollbackCore();
                return false;
            }
        }

        /// <summary>Called when the vanilla writer returned false.</summary>
        public bool Rollback()
        {
            LastRollbackSucceeded = RollbackCore();
            return LastRollbackSucceeded;
        }

        private bool RollbackCore()
        {
            bool ok = RestoreOrRemove(HadMain, MainBackup, MainPath, "main") &
                      RestoreOrRemove(HadSidecar, SidecarBackup, SidecarPath, "metadata");
            if (_modSavePath != null)
                ok &= RestoreOrRemove(_hadModSave, ModSaveBackup, _modSavePath, "DSPModSave");
            if (ok)
            {
                Cleanup();
            }
            else
            {
                Messages.Add("TW_SAVE_BACKUPS_RETAINED main=" + (MainBackup ?? "(none)") +
                    " meta=" + (SidecarBackup ?? "(none)") + " DSPModSave=" + (ModSaveBackup ?? "(none)"));
            }
            return ok;
        }

        private bool RestoreOrRemove(bool hadOriginal, string backupPath, string targetPath, string label)
        {
            if (hadOriginal)
            {
                if (backupPath == null || !File.Exists(backupPath))
                {
                    Messages.Add("TW_SAVE_ROLLBACK_FAILED previous " + label + " backup is missing");
                    return false;
                }
                try { File.Copy(backupPath, targetPath, true); return true; }
                catch (Exception e)
                {
                    Messages.Add("TW_SAVE_ROLLBACK_FAILED " + label + " " + e.GetType().Name + ": " + e.Message);
                    return false;
                }
            }
            try { if (File.Exists(targetPath)) File.Delete(targetPath); return true; }
            catch (Exception e)
            {
                Messages.Add("TW_SAVE_ROLLBACK_FAILED remove-new-" + label + " " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        public void Cleanup()
        {
            TryDelete(MainBackup);
            TryDelete(SidecarBackup);
            TryDelete(ModSaveBackup);
        }

        private void TryDelete(string path)
        {
            if (path == null) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
