using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using TitanWorlds.Diagnostics;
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
            Contract = contract;
            return CommitCore(null, pluginVersion, out error);
        }

        /// <summary>Shares the same pair backup/rollback protocol across versioned save formats.</summary>
        public bool CommitMetadata(Func<string, long, string> serializeMetadata, out string error) =>
            CommitCore(serializeMetadata ?? ((_, __) => throw new InvalidOperationException("no metadata serializer")),
                null, out error);

        private bool CommitCore(Func<string, long, string> serializeMetadata, string pluginVersion, out string error)
        {
            error = null;
            try
            {
                string success = null;
                if (IsCustom)
                {
                    // Hold one read handle against replacement through verification. Hash
                    // large main saves once, and release the handle before any rollback.
                    long bytes;
                    using (var main = File.OpenRead(MainPath))
                    {
                        bytes = main.Length;
                        string hash, content;
                        SaveMetadataStore.PreparedContract prepared = null;
                        if (serializeMetadata != null)
                        {
                            hash = SnapshotJson.ToHex(SaveFileHash.Compute(main));
                            content = serializeMetadata(hash, bytes);
                        }
                        else
                        {
                            if (Contract == null) throw new InvalidOperationException("no frozen contract");
                            content = SerializeWorld(main, bytes, pluginVersion, out hash, out prepared);
                        }
                        VerifyMetadata(content, hash, bytes, prepared);
                        byte[] contentBytes = SnapshotJson.Utf8NoBom.GetBytes(content);
                        SaveMetadataStore.WriteAtomicBytes(SidecarPath, contentBytes);
                        VerifyWrittenBytes(SidecarPath, contentBytes);
                    }
                    success = "TW_SAVE_METADATA_OK save=" + Path.GetFileName(MainPath) + " bytes=" + bytes;
                }
                else if (File.Exists(SidecarPath))
                {
                    File.Delete(SidecarPath);
                    success = "TW_SAVE_SIDECAR_REMOVED save=" + Path.GetFileName(MainPath);
                }
                // A previous rotation may have moved the temporary main but failed
                // to move its only metadata. Keep that file under a recovery name,
                // even when the next autosave is vanilla. Never re-pair by name.
                if (!HadMain && HadSidecar && string.Equals(Path.GetFileName(MainPath),
                    "_autosave_tmp.dsv", StringComparison.OrdinalIgnoreCase))
                {
                    string retained = SaveMetadataStore.RetainPath(SidecarPath);
                    File.Copy(SidecarBackup, retained, false);
                    Messages.Add("TW_AUTOSAVE_METADATA_RETAINED file=" + Path.GetFileName(retained));
                }
                if (success != null) Messages.Add(success);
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

        // Only the read-only stream crosses threads. All game and contract access,
        // verification, publication and rollback remain on the save thread.
        private string SerializeWorld(Stream main, long bytes, string pluginVersion, out string hash,
            out SaveMetadataStore.PreparedContract prepared)
        {
            string ReadHash() => SnapshotJson.ToHex(SaveFileHash.Compute(main));
            if (bytes < SaveFileHash.BlockSize)
            {
                prepared = null;
                hash = ReadHash();
                return SaveMetadataStore.SerializeForCommit(Contract, hash, bytes, pluginVersion, HasScaledFactory);
            }

            var digest = Task.Run(ReadHash);
            try
            {
                prepared = new SaveMetadataStore.PreparedContract(Contract);
            }
            finally
            {
                // Also join on serialization failure before closing the handle or
                // restoring the previous save. Never publish an incomplete hash.
                hash = digest.GetAwaiter().GetResult();
            }
            return prepared.Finish(hash, bytes, pluginVersion, HasScaledFactory);
        }

        private void VerifyMetadata(string content, string hash, long bytes, SaveMetadataStore.PreparedContract prepared)
        {
            if (VirtualAnchorContract != null)
            {
                var restored = VirtualAnchorMetadataStore.Parse(content, hash, bytes);
                if (Contract != null || restored.ContractSha256 != VirtualAnchorContract.ContractSha256)
                    throw new InvalidDataException("The virtual-anchor contract changed during save.");
                return;
            }
            var result = SaveMetadataStore.ParseForCommit(content, hash, bytes, prepared);
            if (result.Error != null || result.Contract == null)
                throw new InvalidDataException(result.Error ?? "Missing saved contract.");
            bool expectedLegacyPlane = !HasScaledFactory;
            if (Contract == null || result.Contract.InputFingerprint != Contract.InputFingerprint ||
                result.Contract.ContractSha256 != Contract.ContractSha256 ||
                result.LegacyBuildPlane != expectedLegacyPlane)
                throw new InvalidDataException("The saved contract or build plane differs from the current world.");
            if (!SameSunMapping(result.Contract.Suns, Contract.Suns))
                throw new InvalidDataException("The saved sun mapping differs from the current world.");
        }

        private static bool SameSunMapping(SunMapping left, SunMapping right)
        {
            if (left == null && right == null) return true;
            if (left == null || right == null) return false;
            return left.ToJson().ToJson() == right.ToJson().ToJson();
        }

        // Read back the exact bytes we just passed through the real loader. A
        // different file, even another internally valid sidecar, must not commit.
        internal static void VerifyWrittenBytes(string path, string content) =>
            VerifyWrittenBytes(path, SnapshotJson.Utf8NoBom.GetBytes(content));

        internal static void VerifyWrittenBytes(string path, byte[] expected)
        {
            using (var file = File.OpenRead(path))
            {
                if (file.Length != expected.Length) throw new InvalidDataException("Written metadata length changed.");
                var buffer = new byte[16384];
                int offset = 0;
                while (offset < expected.Length)
                {
                    int read = file.Read(buffer, 0, Math.Min(buffer.Length, expected.Length - offset));
                    if (read == 0) throw new EndOfStreamException("Written metadata was truncated.");
                    for (int i = 0; i < read; i++)
                        if (buffer[i] != expected[offset + i])
                            throw new InvalidDataException("Written metadata differs from the verified save.");
                    offset += read;
                }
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
