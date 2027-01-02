using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Persistence
{
    /// <summary>
    /// Sidecar metadata for a Titan Worlds custom save. The authoritative custom
    /// identity lives in the main save (GameDesc.galaxyAlgo marker); the sidecar holds
    /// the immutable generation contract and a SHA-256 binding to the exact main save
    /// bytes. The sidecar is written only after the vanilla save succeeded and is
    /// replaced atomically on the tested Windows filesystem.
    /// </summary>
    public static class SaveMetadataStore
    {
        public const string SchemaName = "titanworlds-p2-savemeta";
        public const int SchemaVersion = 1;
        internal const int ScaledBuildPlaneSchema = 2;

        /// <summary>The one list of sidecar schema versions this build reads.</summary>
        internal static bool IsSupportedSchema(int version) => version == SchemaVersion || version == ScaledBuildPlaneSchema;
        public const string SidecarSuffix = ".twmeta";

        public static string SidecarPath(string savePath) { return savePath + SidecarSuffix; }

        public static JsonValue ToJson(P2Contract contract, string mainSaveSha256, long mainSaveBytes,
            string pluginVersion) => ToJson(contract, mainSaveSha256, mainSaveBytes, pluginVersion, SchemaVersion, true);

        /// <summary>A running world's document without a save time: every export of one world is equal, as a Nebula client compares them.</summary>
        internal static string WorldJson(P2Contract contract, string pluginVersion, bool scaledFactory) =>
            ToJson(contract, "", 0, pluginVersion, scaledFactory ? ScaledBuildPlaneSchema : SchemaVersion, false).ToStorageJson();

        private static JsonValue ToJson(P2Contract contract, string mainSaveSha256, long mainSaveBytes,
            string pluginVersion, int schemaVersion, bool stamped)
        {
            JsonValue envelope = BuildEnvelope(contract, mainSaveSha256, mainSaveBytes, pluginVersion, schemaVersion, stamped);
            if (contract.HasMovingHierarchy || contract.UsesSizeMultipliers)
            {
                P2Contract.Require(P2ContractJson.ComputeInputFingerprint(contract) == contract.InputFingerprint &&
                    P2ContractJson.ComputeContractSha256(contract) == contract.ContractSha256, "contractSha256",
                    "the world contract changed after generation.");
            }
            return envelope;
        }

        // Only SaveTransaction consumes this provisional text. It always runs
        // the real parser and recomputes both fingerprints on the values that
        // load will see before publishing the file. Standalone serializers still
        // check the in-memory digests above.
        internal static string SerializeForCommit(P2Contract contract, string hash, long bytes,
            string version, bool scaled) =>
            BuildEnvelope(contract, hash, bytes, version, scaled ? ScaledBuildPlaneSchema : SchemaVersion, true)
                .ToStorageJson(true);

        private static JsonValue BuildEnvelope(P2Contract contract, string mainSaveSha256, long mainSaveBytes,
            string pluginVersion, int schemaVersion, bool stamped)
        {
            ValidateForSave(contract);
            JsonValue doc = BuildHeader(contract, mainSaveSha256, mainSaveBytes, pluginVersion, schemaVersion, stamped);
            doc.Add("contract", P2ContractJson.FromRoundTrip(contract));
            return doc;
        }

        // Prepare only the large final member while the main file is hashed.
        // No previous serialization or verification result is reused.
        internal sealed class PreparedContract
        {
            private readonly JsonValue _restored;
            private readonly Func<JsonValue, string> _wrap;
            private readonly P2Contract _world;
            private readonly SunMapping _suns;
            private readonly string _input, _hash;

            internal PreparedContract(P2Contract contract)
            {
                ValidateForSave(contract);
                _suns = contract.Suns;
                _wrap = P2ContractJson.FromRoundTrip(contract).PrepareStorageMember("contract", out _restored);
                _world = ParseContractBody(_restored, out _input, out _hash);
            }

            internal string Finish(string hash, long bytes, string version, bool scaled) =>
                _wrap(BuildHeader(_world, hash, bytes, version, scaled ? ScaledBuildPlaneSchema : SchemaVersion, true, _suns));

            internal P2Contract Match(JsonValue body, out string input, out string hash)
            {
                if (!_restored.SameValue(body)) throw new InvalidDataException("The encoded contract changed.");
                input = _input;
                hash = _hash;
                return _world;
            }
        }

        private static void ValidateForSave(P2Contract contract)
        {
            if (contract.Master != null || contract.UsesSizeMultipliers) contract.ValidateStructure();
            if (contract.HasMovingHierarchy) MasterRuntimePolicy.RequirePeace(contract.Input);
        }

        private static JsonValue BuildHeader(P2Contract contract, string mainSaveSha256, long mainSaveBytes,
            string pluginVersion, int schemaVersion, bool stamped, SunMapping suns = null)
        {
            var doc = JsonValue.Object(null);
            doc.Add("schema", JsonValue.String(SchemaName));
            doc.Add("schemaVersion", JsonValue.Number(schemaVersion));
            doc.Add("pluginVersion", JsonValue.String(pluginVersion ?? ""));
            if (stamped) doc.Add("savedUtc", JsonValue.String(DateTime.UtcNow.ToString("o")));
            doc.Add("mainSaveSha256", JsonValue.String(mainSaveSha256));
            doc.Add("mainSaveBytes", JsonValue.Number(mainSaveBytes));
            doc.Add("contractSha256", JsonValue.String(contract.ContractSha256));
            doc.Add("inputFingerprint", JsonValue.String(contract.InputFingerprint));
            SunMapping sunMapping = suns ?? contract.Suns;
            if (sunMapping != null) doc.Add("sunProvider", sunMapping.ToJson());
            return doc;
        }

        public static string Serialize(P2Contract contract, string mainSaveSha256, long mainSaveBytes, string pluginVersion)
        {
            return ToJson(contract, mainSaveSha256, mainSaveBytes, pluginVersion).ToStorageJson(true);
        }

        internal static string SerializeScaledFactory(P2Contract contract, string mainSaveSha256, long mainSaveBytes, string pluginVersion) =>
            ToJson(contract, mainSaveSha256, mainSaveBytes, pluginVersion, ScaledBuildPlaneSchema, true).ToStorageJson(true);

        public static void WriteAtomic(string sidecarPath, string content) =>
            WriteAtomicBytes(sidecarPath, SnapshotJson.Utf8NoBom.GetBytes(content));

        internal static void WriteAtomicBytes(string sidecarPath, byte[] bytes)
        {
            string temporary = sidecarPath + ".tmp";
            string backup = sidecarPath + ".bak";
            File.WriteAllBytes(temporary, bytes);
            if (File.Exists(sidecarPath))
            {
                // Keep the previous metadata as a last-resort recovery copy rather than
                // pretending two independent files update atomically.
                File.Replace(temporary, sidecarPath, backup, true);
            }
            else
            {
                File.Move(temporary, sidecarPath);
            }
        }

        public static SidecarLoadResult Load(string savePath, string expectedMainSha256)
        {
            var result = new SidecarLoadResult();
            string sidecar = SidecarPath(savePath);
            if (!File.Exists(savePath))
            {
                result.Error = "the main save file is missing.";
                return result;
            }
            if (!File.Exists(sidecar))
            {
                result.Error = "custom save metadata is missing; a custom world cannot be reconstructed from seed alone. " +
                    "Restore the matching " + Path.GetFileName(sidecar) + " file next to the save, or load a backup.";
                return result;
            }
            string raw;
            try
            {
                raw = File.ReadAllText(sidecar, Encoding.UTF8);
            }
            catch (Exception e)
            {
                result.Error = "custom save metadata could not be read (" + e.GetType().Name + ").";
                return result;
            }
            // HarmonyX 2.5.5 cannot re-emit a filtered handler on DSP's Mono.
            // Keep the two original I/O cases explicit for other callers' hooks.
            try { return Parse(raw, expectedMainSha256, new FileInfo(savePath).Length); }
            catch (IOException e) { return InspectionError(e); }
            catch (UnauthorizedAccessException e) { return InspectionError(e); }
        }

        private static SidecarLoadResult InspectionError(Exception error)
        {
            return new SidecarLoadResult
            {
                Error = "the main save file could not be inspected (" + error.GetType().Name + ")."
            };
        }

        // Both the transaction and the loader must accept exactly the same envelope.
        private static P2Contract ParseContractBody(JsonValue body, out string input, out string hash)
        {
            P2Contract contract = P2ContractJson.FromJson(body);
            if (!contract.UsesSizeMultipliers && !contract.UsesCombatLayout) contract.ValidateStructure();
            if (contract.HasMovingHierarchy) MasterRuntimePolicy.RequirePeace(contract.Input);
            P2ContractJson.ComputeStoredDigests(contract, out input, out hash);
            return contract;
        }

        internal static SidecarLoadResult Parse(string raw, string expectedMainSha256, long expectedMainBytes) =>
            ParseForCommit(raw, expectedMainSha256, expectedMainBytes, null);

        internal static SidecarLoadResult ParseForCommit(string raw, string expectedMainSha256, long expectedMainBytes,
            PreparedContract prepared)
        {
            var result = new SidecarLoadResult();
            JsonValue doc;
            try
            {
                doc = JsonValue.Parse(raw);
            }
            catch (Exception e)
            {
                result.Error = "custom save metadata is corrupt (" + e.GetType().Name + ": " + e.Message + ").";
                return result;
            }
            try
            {
                if (doc.Type != JsonValue.Kind.Object) throw new FormatException("a JSON object is required.");
                string schema = ReadHeaderField(doc, "schema", value => value.AsString());
                if (schema != SchemaName)
                {
                    result.Error = "unsupported save metadata schema '" + schema + "'.";
                    return result;
                }
                int version = ReadHeaderField(doc, "schemaVersion", value => value.AsInt());
                if (!IsSupportedSchema(version))
                {
                    result.Error = "unsupported save metadata schema version " + version + ".";
                    return result;
                }
                string storedMainHash = ReadHeaderField(doc, "mainSaveSha256", value => value.AsString());
                result.LegacyBuildPlane = IsLegacyBuildPlane(version);
                if (expectedMainSha256 != null && storedMainHash != expectedMainSha256)
                {
                    result.Error = "save metadata does not belong to this save file (SHA-256 mismatch).";
                    return result;
                }
            }
            catch (FormatException error)
            {
                result.Error = "save metadata header is invalid: " + error.Message;
                return result;
            }
            try
            {
                long storedBytes = doc.Get("mainSaveBytes").AsLong();
                if (storedBytes != expectedMainBytes)
                {
                    result.Error = "save metadata does not belong to this save file (length mismatch).";
                    return result;
                }
                JsonValue body = doc.Get("contract");
                string inputFingerprint, contractHash;
                P2Contract contract = prepared == null
                    ? ParseContractBody(body, out inputFingerprint, out contractHash)
                    : prepared.Match(body, out inputFingerprint, out contractHash);
                contract.Suns = doc.TryGet("sunProvider", out JsonValue sunBlock) ? SunMapping.FromJson(sunBlock) : null;
                if (inputFingerprint != contract.InputFingerprint || ((contract.Master != null || contract.UsesSizeMultipliers) &&
                    inputFingerprint != doc.Get("inputFingerprint").AsString()))
                {
                    result.Error = "save metadata input fingerprint does not match its contract.";
                    return result;
                }
                if (contractHash != contract.ContractSha256 || contractHash != doc.Get("contractSha256").AsString())
                {
                    result.Error = "save metadata contract hash does not match its contents.";
                    return result;
                }
                result.PluginVersion = doc.Get("pluginVersion").AsString();
                result.Contract = contract;
                result.MainSaveBytes = storedBytes;
                return result;
            }
            catch (TitanWorldsGenerationException e)
            {
                result.Error = "save metadata contract is invalid at " + e.DataPath + ": " + e.Reason;
                return result;
            }
            catch (Exception e)
            {
                result.Error = "save metadata contract is invalid (" + e.GetType().Name + ": " + e.Message + ").";
                return result;
            }
        }

        /// <summary>Parse and verify the contract of a metadata document; shared by the sidecar and the Nebula sync.</summary>
        internal static P2Contract ReadContract(JsonValue doc, out string error)
        {
            error = null;
            try
            {
                P2Contract contract = ParseContractBody(doc.Get("contract"), out string inputFingerprint, out string contractHash);
                contract.Suns = doc.TryGet("sunProvider", out JsonValue sunBlock) ? SunMapping.FromJson(sunBlock) : null;
                if (inputFingerprint != contract.InputFingerprint || ((contract.Master != null || contract.UsesSizeMultipliers) &&
                    inputFingerprint != doc.Get("inputFingerprint").AsString()))
                {
                    error = "save metadata input fingerprint does not match its contract.";
                    return null;
                }
                if (contractHash != contract.ContractSha256 || contractHash != doc.Get("contractSha256").AsString())
                {
                    error = "save metadata contract hash does not match its contents.";
                    return null;
                }
                return contract;
            }
            catch (TitanWorldsGenerationException e)
            {
                error = "save metadata contract is invalid at " + e.DataPath + ": " + e.Reason;
            }
            catch (Exception e)
            {
                error = "save metadata contract is invalid (" + e.GetType().Name + ": " + e.Message + ").";
            }
            return null;
        }

        internal static bool IsLegacyBuildPlane(int version) => version == SchemaVersion;

        private static T ReadHeaderField<T>(JsonValue doc, string field, Func<JsonValue, T> read)
        {
            if (!doc.TryGet(field, out JsonValue value))
                throw new FormatException("required field '" + field + "' is missing.");
            try { return read(value); }
            catch (FormatException error)
            {
                throw new FormatException("field '" + field + "' has the wrong format (" + error.Message + ").", error);
            }
        }

        public static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
                return SnapshotJson.ToHex(SaveFileHash.Compute(stream));
        }

        /// <summary>
        /// Mirror the vanilla four-slot autosave rotation for sidecar files and verify
        /// the pairing afterwards. Failures are returned and every source file that
        /// could not be moved is retained so recovery remains possible; a mismatched
        /// pair is reported and left on disk (load verifies the hash and refuses it).
        /// </summary>
        public static List<string> RotateAutosaves(string folder)
        {
            bool hasTemporaryMetadata = File.Exists(SidecarPath(Path.Combine(folder, "_autosave_tmp.dsv")));
            return RotateAutosaves(folder, hasTemporaryMetadata, out _);
        }

        internal static bool RequiresMetadata(GameDesc descriptor) =>
            P2Contract.DescriptorIsCustom(descriptor) || descriptor?.galaxyAlgo == VirtualAnchorContract.CustomGalaxyAlgorithm;

        internal static List<string> RotateAutosaves(string folder, bool requiresMetadata, out bool latestReady,
            Func<string, GameDesc> readHistoricalDescriptor = null, bool[] completedOperations = null)
        {
            var errors = new List<string>();
            bool latestMetadataMoved = false;
            string[] names = { "_autosave_tmp", "_autosave_0", "_autosave_1", "_autosave_2", "_autosave_3" };
            string lastMeta = SidecarPath(Path.Combine(folder, names[4] + ".dsv"));
            // After the final move the complete four-slot rotation applies. On an IO exception
            // mirror only operations that actually completed, preserving every unrotated pair.
            bool interrupted = completedOperations != null && !completedOperations[0];
            if ((!interrupted || completedOperations[4]) && File.Exists(lastMeta))
            {
                // This runs after vanilla AutoSave successfully moved the main files.
                // The metadata at the old final slot belongs to the slot-3 main that
                // vanilla just deleted, so discarding it is part of normal retirement.
                // If it cannot be deleted, retain it under a unique recovery name and
                // report a real IO failure (never a false full-slot alarm).
                try { File.Delete(lastMeta); }
                catch (Exception e)
                {
                    string retained = RetainPath(lastMeta);
                    try
                    {
                        File.Move(lastMeta, retained);
                        errors.Add("stale final-slot metadata retained as " + Path.GetFileName(retained) +
                            " after delete failed: " + e.GetType().Name);
                    }
                    catch (Exception moveError)
                    {
                        errors.Add("stale final-slot metadata could not be deleted or retained: " +
                            Path.GetFileName(lastMeta) + ": " + moveError.GetType().Name);
                    }
                }
            }
            for (int i = 3; i >= 0; i--)
            {
                if (interrupted && !completedOperations[i]) continue;
                string fromMeta = SidecarPath(Path.Combine(folder, names[i] + ".dsv"));
                string toMeta = SidecarPath(Path.Combine(folder, names[i + 1] + ".dsv"));
                // Vanilla AutoSave has already moved the main files, so the metadata
                // must be moved by its old name even though its main is gone from there.
                if (!File.Exists(fromMeta)) continue;
                bool destinationCleared = true;
                if (File.Exists(toMeta))
                {
                    // Never delete an occupied destination: it may be the only copy
                    // retained by a previous failed rotation. Move it to a unique
                    // recovery name and keep it.
                    try
                    {
                        string retained = RetainPath(toMeta);
                        File.Move(toMeta, retained);
                        errors.Add("occupied destination metadata retained as " + Path.GetFileName(retained));
                    }
                    catch (Exception e)
                    {
                        destinationCleared = false;
                        errors.Add("could not retain occupied destination metadata " +
                            Path.GetFileName(toMeta) + ": " + e.GetType().Name + "; source retained");
                    }
                }
                if (!destinationCleared) continue;
                try
                {
                    File.Move(fromMeta, toMeta);
                    if (i == 0) latestMetadataMoved = true;
                }
                catch (Exception e)
                {
                    // Keep fromMeta: the rotated main it belongs to may still be recoverable.
                    errors.Add("move " + Path.GetFileName(fromMeta) + " failed; source metadata retained: " +
                        e.GetType().Name);
                }
            }
            if (interrupted)
            {
                latestReady = false;
                return errors;
            }
            string latestMain = Path.Combine(folder, names[1] + ".dsv");
            latestReady = File.Exists(latestMain);
            if (!latestReady)
                errors.Add("latest autosave main file is missing: " + Path.GetFileName(latestMain));
            if (requiresMetadata && !latestMetadataMoved)
            {
                latestReady = false;
                errors.Add("the latest custom autosave is missing its newly written metadata");
            }
            if (!requiresMetadata && File.Exists(SidecarPath(latestMain)))
            {
                latestReady = false;
                errors.Add("unexpected custom metadata on the latest vanilla autosave");
            }
            for (int i = 0; i < names.Length; i++)
            {
                string main = Path.Combine(folder, names[i] + ".dsv");
                bool pairVerified = VerifyPair(main, errors, i >= 2 ? readHistoricalDescriptor : null);
                if (i == 1 && requiresMetadata) latestReady &= pairVerified;
            }
            return errors;
        }

        internal static string RetainPath(string path)
        {
            string suffix = ".retained." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "." +
                Guid.NewGuid().ToString("N").Substring(0, 8);
            return path + suffix;
        }

        private static bool VerifyPair(string mainPath, List<string> errors, Func<string, GameDesc> readHistoricalDescriptor)
        {
            string metaPath = SidecarPath(mainPath);
            if (!File.Exists(metaPath))
            {
                if (readHistoricalDescriptor != null && File.Exists(mainPath))
                    CheckHistoricalDescriptor(mainPath, errors, readHistoricalDescriptor);
                return false;
            }
            if (!File.Exists(mainPath))
            {
                // Retain orphan metadata for manual recovery rather than deleting it.
                errors.Add("autosave metadata without a main file retained: " + Path.GetFileName(metaPath));
                return false;
            }
            try
            {
                JsonValue metadata = JsonValue.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
                if (metadata.Get("mainSaveBytes").AsLong() == new FileInfo(mainPath).Length &&
                    metadata.Get("mainSaveSha256").AsString() == HashFile(mainPath)) return true;
                // Leave the pair in place so nothing recoverable is destroyed; the
                // loader's hash check will refuse this slot.
                errors.Add("autosave pair mismatch retained and will be refused: " + Path.GetFileName(mainPath));
            }
            catch (Exception e)
            {
                errors.Add("autosave pair verification failed and retained: " + Path.GetFileName(metaPath) +
                    ": " + e.GetType().Name);
            }
            return false;
        }

        private static void CheckHistoricalDescriptor(string mainPath, List<string> errors, Func<string, GameDesc> readDescriptor)
        {
            // The save directory can mix vanilla, expanded and virtual-anchor worlds.
            try
            {
                GameDesc descriptor = readDescriptor(Path.GetFileNameWithoutExtension(mainPath));
                if (descriptor == null)
                    errors.Add("could not read the historical autosave descriptor: " + Path.GetFileName(mainPath));
                else if (RequiresMetadata(descriptor))
                    errors.Add("historical custom autosave is missing its metadata: " + Path.GetFileName(SidecarPath(mainPath)));
            }
            catch (Exception e)
            {
                errors.Add("could not read the historical autosave descriptor: " + Path.GetFileName(mainPath) + ": " + e.Message);
            }
        }
    }

    public sealed class SidecarLoadResult
    {
        internal bool LegacyBuildPlane;
        public P2Contract Contract;
        public string Error;
        public long MainSaveBytes;
        public string PluginVersion;
    }
}



