using System;
using System.Globalization;
using System.IO;
using BepInEx;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Diagnostics
{
    /// <summary>Diagnostics never replace a generation failure or invalidate a successful result.</summary>
    public static class GenerationDiagnostics
    {
        public const string GenerationSchema = "titanworlds-p1-generation-v1";
        public const string FailureSchema = "titanworlds-p1-failure-v1";
        public const string InputCompleteness =
            "algorithmVersion,seed,requestedStarCount,resourceMultiplier,requestedThemeIds,effectiveThemeIds," +
            "creationVersion,starNameLcid,playerProto,isPeaceMode,isSandboxMode,combatSettings and call context; " +
            "these are the GameDesc fields that reach UniverseGen.CreateGalaxy and the saved theme set.";
        private static readonly object WriteLock = new object();

        public static string DirectoryPath => Path.Combine(Paths.BepInExRootPath, "TitanWorlds", "diagnostics");
        public static string LatestGenerationPath => Path.Combine(DirectoryPath, "latest-generation.json");
        public static string LatestFailurePath => Path.Combine(DirectoryPath, "latest-failure.json");
        public static string LogFilePath => Path.Combine(Paths.BepInExRootPath, "LogOutput.log");

        public static bool TryWriteSuccess(GenerationAttempt attempt, GalaxySnapshot snapshot,
            string snapshotJson, string snapshotHash, string pluginVersion, BuildIdentity identity,
            out string warning)
        {
            warning = null;
            if (attempt == null || snapshot == null)
            {
                warning = "success diagnostic requested without an attempt/snapshot.";
                return false;
            }
            try
            {
                var writer = new DeterministicJsonWriter();
                writer.BeginObject();
                writer.Property("schema", GenerationSchema);
                writer.Property("marker", "TW_GENERATION_OK");
                writer.Property("attemptId", attempt.AttemptId);
                writer.Property("pluginVersion", pluginVersion);
                writer.Property("timestampUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                writer.Property("durationMs", attempt.DurationMs);
                writer.Property("context", attempt.Context);
                writer.Name("identity");
                WriteIdentity(writer, identity);
                writer.Property("inputCompleteness", InputCompleteness);
                writer.Name("result");
                writer.BeginObject();
                writer.Property("starCount", snapshot.StarCount);
                writer.Property("planetCount", TotalPlanets(snapshot));
                writer.Property("birthStarId", snapshot.BirthStarId);
                writer.Property("birthPlanetId", snapshot.BirthPlanetId);
                writer.EndObject();
                writer.Property("snapshotHash", snapshotHash);
                writer.Name("snapshot");
                writer.RawValue(snapshotJson);
                writer.EndObject();
                return TryWriteAtomic(LatestGenerationPath, writer.ToJson(), out warning);
            }
            catch (Exception e)
            {
                warning = "success diagnostic could not be built: " + e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        /// <summary>
        /// Pure failure projection, deliberately separate from strict canonical topology JSON.
        /// Invalid numeric inputs remain explicit strings rather than destroying the original error.
        /// </summary>
        public static string BuildFailureJson(GenerationAttempt attempt, string pluginVersion,
            BuildIdentity identity, Exception failure, out string warning)
        {
            warning = null;
            attempt ??= new GenerationAttempt();
            var descriptive = failure as TitanWorldsGenerationException;
            string stage = attempt.FailureStage ?? descriptive?.Stage ?? "Generation";
            string dataPath = attempt.FailurePath ?? descriptive?.DataPath ?? "?";
            string reason = attempt.FailureReason ?? descriptive?.Reason ?? failure?.Message ?? "unknown failure";
            string inputJson = "null";
            if (attempt.Input != null)
            {
                try { inputJson = SnapshotJson.WriteDiagnosticInputFragment(attempt.Input); }
                catch (Exception e)
                {
                    // Even if a future input shape cannot be projected, preserve the original
                    // stage/path/reason/identity; expose the omission instead of inventing a new cause.
                    warning = "input diagnostic serialization failed: " + e.GetType().Name + ": " + e.Message;
                }
            }
            var writer = new DeterministicJsonWriter(true);
            writer.BeginObject();
            writer.Property("schema", FailureSchema);
            writer.Property("marker", "TW_GENERATION_FAILED");
            writer.Property("attemptId", attempt.AttemptId);
            writer.Property("pluginVersion", pluginVersion);
            writer.Property("timestampUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            writer.Property("durationMs", attempt.DurationMs);
            writer.Property("context", attempt.Context ?? "Unknown");
            writer.Name("identity");
            WriteIdentity(writer, identity);
            writer.Property("stage", stage);
            writer.Property("dataPath", dataPath);
            writer.Property("reason", reason);
            writer.Property("errorType", failure == null ? "Unknown" : failure.GetType().Name);
            writer.Property("errorMessage", failure == null ? "unknown failure" : failure.Message);
            writer.PropertyOrNull("inputSerializationWarning", warning);
            writer.Name("input");
            writer.RawValue(inputJson);
            writer.Name("partialResult");
            if (attempt.Snapshot == null) writer.Null();
            else
            {
                writer.BeginObject();
                writer.Property("starCount", attempt.Snapshot.StarCount);
                writer.Property("planetCount", TotalPlanets(attempt.Snapshot));
                writer.EndObject();
            }
            writer.EndObject();
            return writer.ToJson();
        }

        public static bool TryWriteFailure(GenerationAttempt attempt, string pluginVersion,
            BuildIdentity identity, Exception failure, out string path, out string warning)
        {
            path = null;
            warning = null;
            try
            {
                string payloadWarning;
                string json = BuildFailureJson(attempt, pluginVersion, identity, failure, out payloadWarning);
                string ioWarning;
                bool written = TryWriteAtomic(LatestFailurePath, json, out ioWarning);
                warning = string.IsNullOrEmpty(payloadWarning) ? ioWarning :
                    (string.IsNullOrEmpty(ioWarning) ? payloadWarning : payloadWarning + "; " + ioWarning);
                if (written) path = LatestFailurePath;
                return written;
            }
            catch (Exception e)
            {
                warning = "failure diagnostic could not be written: " + e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        private static void WriteIdentity(DeterministicJsonWriter writer, BuildIdentity identity)
        {
            writer.BeginObject();
            if (identity != null)
            {
                writer.PropertyOrNull("assemblySha256", identity.AssemblySha256);
                writer.PropertyOrNull("assemblyMvid", identity.AssemblyMvid);
                writer.PropertyOrNull("unityVersion", identity.UnityVersion);
                writer.PropertyOrNull("gameVersion", identity.GameVersion);
                writer.Property("gameBuild", identity.GameBuild);
                writer.PropertyOrNull("bepInExVersion", identity.BepInExVersion);
                writer.Property("staticVerified", identity.StaticVerified);
                writer.Property("gameVersionVerified", identity.GameVersionVerified);
                writer.Property("exactBuildMatched", identity.ExactBuildMatched);
            }
            writer.EndObject();
        }

        private static bool TryWriteAtomic(string path, string json, out string warning)
        {
            lock (WriteLock)
            {
                warning = null;
                string temp = path + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(temp, json, SnapshotJson.Utf8NoBom);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    return true;
                }
                catch (Exception e)
                {
                    warning = "diagnostic write failed for " + path + ": " + e.GetType().Name + ": " + e.Message;
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    return false;
                }
            }
        }

        private static int TotalPlanets(GalaxySnapshot snapshot)
        {
            if (snapshot == null || snapshot.Stars == null) return 0;
            int total = 0;
            foreach (StarSnapshot star in snapshot.Stars)
                if (star != null && star.Planets != null) total += star.Planets.Length;
            return total;
        }
    }
}
