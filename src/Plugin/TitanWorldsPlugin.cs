using System;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Validation;
using UnityEngine;

[assembly: System.Reflection.AssemblyFileVersion(TitanWorlds.Plugin.TitanWorldsPlugin.PluginVersion)]

namespace TitanWorlds.Plugin
{
    /// <summary>
    /// BepInEx entry point for Titan Worlds. Installs the generation and new-game
    /// patches only on the verified original assembly and Unity runtime.
    /// </summary>
    [BepInPlugin(Guid, DisplayName, PluginVersion)]
    public sealed class TitanWorldsPlugin : BaseUnityPlugin
    {
        public const string Guid = "net.titanworlds.plugin";
        public const string DisplayName = "Titan Worlds";
        public const string PluginVersion = "1.1.1";

        internal static TitanWorldsPlugin Instance;
        internal static ManualLogSource Log;
        internal static BuildIdentity Identity;

        private static readonly object CounterLock = new object();

        public static bool IsActive { get; private set; }
        public static string InstallationError { get; private set; }
        public static int InstalledPatchCount { get; private set; }

        public static bool StaticBuildVerified => Identity != null && Identity.StaticVerified;
        public static bool GameVersionVerified => Identity != null && Identity.GameVersionVerified;
        public static bool ExactBuildMatched => Identity != null && Identity.ExactBuildMatched;
        public static string AssemblySha256 => Identity?.AssemblySha256 ?? "";
        public static string AssemblyMvid => Identity?.AssemblyMvid ?? "";
        public static string UnityVersion => Identity?.UnityVersion ?? "";
        public static string GameVersion => Identity?.GameVersion ?? "";
        public static int GameBuild => Identity?.GameBuild ?? -1;
        public static string BepInExVersion => Identity?.BepInExVersion ?? "";

        public static int SuccessfulGenerations { get; private set; }
        public static int FailedGenerations { get; private set; }
        public static int SuccessfulNewGame { get; private set; }
        public static int SuccessfulLoad { get; private set; }
        public static int SuccessfulPreview { get; private set; }
        public static int SuccessfulVanilla { get; private set; }

        public static string LastContext { get; private set; }
        public static string LastDiagnosticPath { get; private set; }
        public static string LastFailureDiagnosticPath { get; private set; }
        public static string LastFailure { get; private set; }
        public static string LastSnapshotHash { get; private set; }
        public static int LastStarCount { get; private set; }
        public static int LastPlanetCount { get; private set; }
        public static bool LastGenerationExpanded { get; private set; }
        public static string LastContractSha256 { get; private set; }
        public static string LastInputFingerprint { get; private set; }
        public static string LastProfileName { get; private set; }
        public static string ConsumerPatchSummary { get; private set; }
        public static double LastGenerationDurationMs { get; private set; }
        public static string GeometryPatchSummary { get; private set; }

        private static bool _versionPendingLogged;
        private static bool _unverifiedBuildNotified;
        private ConfigEntry<bool> _previewTiming;
        private ConfigEntry<bool> _movingStarSystems;
        private ConfigEntry<bool> _collectorsOffEquator;
        private GameObject _runtime;

        internal static bool PreviewTimingEnabled => Instance != null && Instance._previewTiming?.Value == true;
        internal static bool MovingStarSystemsEnabled => Instance != null && Instance._movingStarSystems?.Value == true;
        internal static bool CollectorsOffEquatorAllowed => Instance != null && (Instance._collectorsOffEquator?.Value ?? true);

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            _versionPendingLogged = false;
            _unverifiedBuildNotified = false;
            try
            {
                Identity = GameBuildIdentity.CheckStatic();
                SafeLogInfo("TW_PLUGIN_START version=" + PluginVersion +
                    " assemblySha256=" + Identity.AssemblySha256 +
                    " assemblyMvid=" + Identity.AssemblyMvid +
                    " unity=" + Identity.UnityVersion +
                    " gameVersion=" + (Identity.GameVersion ?? "(pending)"));
                if (Identity.VerifiedPreloaderAssembly)
                {
                    SafeLogWarning("TW_PRELOADER_ASSEMBLY Assembly-CSharp was loaded from memory " +
                        "(e.g., by a BepInEx preloader such as CommonAPI); " +
                        "checked on-disk Managed/Assembly-CSharp.dll SHA-256 and in-memory MVID.");
                }
                _runtime = new GameObject("TitanWorldsRuntime");
                UnityEngine.Object.DontDestroyOnLoad(_runtime);
                _runtime.hideFlags = HideFlags.HideAndDontSave;
                _runtime.AddComponent<TitanWorldsRuntime>();

                if (!Identity.StaticVerified)
                {
                    InstallationError = Identity.Reason;
                    IsActive = false;
                    SafeLogError("TW_PLUGIN_DISABLED " + InstallationError);
                    TitanWorldsRuntime.Enqueue(
                        "Titan Worlds is disabled because this Unity runtime or assembly is not supported (" +
                        InstallationError + "). The original game keeps its normal generation path.");
                    return;
                }

                _previewTiming = BindOption("Diagnostics", "PreviewTiming", false,
                    "Log phase and frame timings for Titan Worlds galaxy previews.");
                _movingStarSystems = BindOption("Experimental", "EnableMovingStarSystems", false,
                    "Allow unvalidated moving-star worlds in Peace mode. Read the Master restrictions before starting.");
                _collectorsOffEquator = BindOption("Gameplay", "AllowCollectorsOffEquator", true,
                    "Allow orbital collectors at any latitude of a gas or ice giant. False restores the native equator-only rule.");
                string error;
                int patches;
                if (!GenerationHooks.Install(out error, out patches))
                {
                    InstallationError = error;
                    IsActive = false;
                    InstalledPatchCount = 0;
                    SafeLogError("TW_PLUGIN_DISABLED patch installation failed: " + error);
                    TitanWorldsRuntime.Enqueue(
                        "Titan Worlds could not install its galaxy generation checks. " +
                        "The original game keeps its normal generation path. See the BepInEx log.");
                    return;
                }
                InstalledPatchCount = patches;
                IsActive = true;
                SafeLogInfo("TW_PLUGIN_ENABLED patches=" + patches);
            }
            catch (Exception e)
            {
                InstallationError = e.GetType().Name + ": " + e.Message;
                IsActive = false;
                try
                {
                    SafeLogError("TW_PLUGIN_DISABLED startup failed: " + e);
                }
                catch
                {
                    // logging must never hide the disabled state
                }
            }
        }

        private ConfigEntry<bool> BindOption(string section, string key, bool defaultValue, string description)
        {
            try
            {
                return Config.Bind(section, key, defaultValue, description);
            }
            catch (Exception error)
            {
                SafeLogWarning($"TW_CONFIG_BIND_FAILED [{section}] {key}: {error.GetType().Name}: {error.Message}");
                // BepInEx can create the entry before a write-back fails. Keep a binding
                // that exists so a successfully read value still takes precedence.
                return Config.TryGetEntry(section, key, out ConfigEntry<bool> entry) ? entry : null;
            }
        }

        // GlobalObject calls this DSP entry before GameMain.End dispatches UXAssist's
        // OnGameEnd. Independent MonoBehaviour.OnApplicationQuit callbacks can run later.
        internal static void BeforeNativeQuit()
        {
            try
            {
                if (!IsActive || !BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(UxAssistStationTips.PluginGuid, out var plugin)) return;
                string root = UxAssistStationTips.DetachForQuit(plugin.Instance?.GetType().Assembly, go => go.SetActive(false));
                if (root != null) SafeLogInfo("TW_UXASSIST_STATION_TIPS_QUIT root=" + root);
            }
            catch (Exception e)
            {
                SafeLogWarning("TW_UXASSIST_STATION_TIPS_QUIT_FAILED " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void OnDestroy()
        {
            TryUninstallHooks();
            IsActive = false;
            _versionPendingLogged = false;
            _unverifiedBuildNotified = false;
            SafeLogInfo("TW_PLUGIN_UNLOADED");
            if (_runtime != null) UnityEngine.Object.Destroy(_runtime);
            TitanWorldsRuntime.ClearNotifications();
            Instance = null;
            Log = null;
        }

        private static void TryUninstallHooks()
        {
            try
            {
                GenerationHooks.Uninstall();
            }
            catch (Exception e)
            {
                SafeLogWarning("TW_PLUGIN_UNPATCH_WARNING " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Called by the CreateGalaxy prefix. At the first real generation the runtime
        /// version is normally initialized; the menu-demo generation can precede it, in
        /// which case the assembly/Unity identity still gates execution and the runtime
        /// verifies (or disables) as soon as the version becomes available.
        /// </summary>
        internal static void EnsureReadyForGeneration()
        {
            if (!IsActive)
            {
                throw new TitanWorldsGenerationException("Compatibility", "plugin",
                    "Titan Worlds integration is not active.");
            }
            if (Identity == null || !Identity.StaticVerified)
            {
                throw new TitanWorldsGenerationException("Compatibility", "assembly",
                    "the original assembly identity has not been verified.");
            }
            if (Identity.GameVersionVerified)
            {
                NotifyUnverifiedBuildIfNeeded();
                return;
            }
            GameBuildIdentity.TryReadRuntimeVersion(Identity);
            if (Identity.GameBuild <= 0)
            {
                if (!_versionPendingLogged)
                {
                    _versionPendingLogged = true;
                    SafeLogWarning("TW_VERSION_PENDING runtime game version is not initialized yet; " +
                        "major Unity/assembly identity is verified, deferring the game version check.");
                }
                return;
            }
            if (!Identity.GameVersionVerified)
            {
                throw new TitanWorldsGenerationException("Compatibility", "gameVersion",
                    Identity.Reason ?? ("unsupported major game version " + Identity.GameVersion +
                    " (supported series: " + GameBuildIdentity.ExpectedGameMajor + "." +
                    GameBuildIdentity.ExpectedGameMinor + ".*)."));
            }
            NotifyUnverifiedBuildIfNeeded();
        }

        internal static void TryVerifyRuntimeVersion()
        {
            if (!IsActive || Identity == null || !Identity.StaticVerified || Identity.GameVersionVerified)
            {
                return;
            }
            if (GameBuildIdentity.TryReadRuntimeVersion(Identity))
            {
                if (Identity.ExactBuildMatched)
                {
                    SafeLogInfo("TW_GAME_VERSION_VERIFIED gameVersion=" + Identity.GameVersion +
                        " build=" + Identity.GameBuild);
                }
                else
                {
                    NotifyUnverifiedBuildIfNeeded();
                }
            }
            else if (Identity.GameBuild > 0)
            {
                DisableIntegration(Identity.Reason ?? ("unsupported major game version " + Identity.GameVersion +
                    " (supported series: " + GameBuildIdentity.ExpectedGameMajor + "." +
                    GameBuildIdentity.ExpectedGameMinor + ".*)."));
            }
        }

        private static void NotifyUnverifiedBuildIfNeeded()
        {
            if (Identity == null || !Identity.StaticVerified || !Identity.GameVersionVerified ||
                Identity.ExactBuildMatched || _unverifiedBuildNotified)
            {
                return;
            }
            _unverifiedBuildNotified = true;
            SafeLogWarning("TW_UNVERIFIED_GAME_BUILD gameVersion=" + Identity.GameVersion +
                " build=" + Identity.GameBuild +
                " expected=" + GameBuildIdentity.ExpectedGameVersion +
                " unity=" + Identity.UnityVersion +
                " assemblySha256=" + Identity.AssemblySha256 +
                (string.IsNullOrEmpty(Identity.CompatibilityWarning) ? "" : " detail=" + Identity.CompatibilityWarning));
            bool zh = false;
            try
            {
                zh = Localization.CurrentLanguageLCID == 2052;
            }
            catch
            {
                // Keep English fallback when Localization is not initialized yet.
            }
            TitanWorldsRuntime.Enqueue(GameBuildIdentity.BuildUnverifiedBuildNotice(Identity, zh));
        }

        internal static void DisableIntegration(string reason)
        {
            if (!IsActive)
            {
                InstallationError = reason;
                return;
            }
            IsActive = false;
            InstallationError = reason;
            TryUninstallHooks();
            InstalledPatchCount = 0;
            SafeLogError("TW_PLUGIN_DISABLED " + reason);
            TitanWorldsRuntime.Enqueue("Titan Worlds was disabled: " + reason +
                ". The original game keeps its normal generation path. See the BepInEx log.");
        }

        internal static void SetConsumerPatchResults(System.Collections.Generic.List<CountConsumerPatches.Result> results)        {
            var text = new System.Text.StringBuilder();
            foreach (CountConsumerPatches.Result result in results)
            {
                if (text.Length > 0) text.Append(';');
                text.Append(result.Name).Append('=').Append(result.Applied ? "widened" : "unpatched");
                if (!result.Applied && !string.IsNullOrEmpty(result.Detail))
                    text.Append('(').Append(result.Detail).Append(')');
            }
            ConsumerPatchSummary = text.ToString();
            SafeLogInfo("TW_CONSUMER_PATCHES " + ConsumerPatchSummary);
        }

        internal static void SetGeometryPatchResult(int methods, int replacements,
            System.Collections.Generic.List<string> warnings)
        {
            var text = new System.Text.StringBuilder();
            text.Append("auxMethods=").Append(methods).Append(";radiusReads=").Append(replacements).Append(";planeConsumers=").Append(FoundationPlanePatches.InstalledMethods).Append(";planeCalls=").Append(FoundationPlanePatches.ReplacedCalls);
            if (warnings != null)
            {
                foreach (string warning in warnings) text.Append(";warning=").Append(warning);
            }
            GeometryPatchSummary = text.ToString();
            SafeLogInfo("TW_GEOMETRY_PATCHES " + GeometryPatchSummary);
        }

        internal static void ClearPatchSummary()
        {
            ConsumerPatchSummary = null;
            GeometryPatchSummary = null;
        }

        internal static void NoteSuccess(GenerationAttempt attempt, GalaxySnapshot snapshot,
            string snapshotHash, string diagnosticPath)
        {
            int planets = CountPlanets(snapshot);
            lock (CounterLock)
            {
                SuccessfulGenerations++;
                switch (attempt.Context)
                {
                    case GenerationContext.NewGame: SuccessfulNewGame++; break;
                    case GenerationContext.Load: SuccessfulLoad++; break;
                    case GenerationContext.Preview: SuccessfulPreview++; break;
                    default: SuccessfulVanilla++; break;
                }
                LastContext = attempt.Context;
                LastSnapshotHash = snapshotHash;
                LastStarCount = snapshot == null ? 0 : snapshot.StarCount;
                LastPlanetCount = planets;
                LastDiagnosticPath = diagnosticPath;
                LastGenerationExpanded = attempt.Expanded;
                LastContractSha256 = attempt.Contract == null ? null : attempt.Contract.ContractSha256;
                LastInputFingerprint = attempt.Contract == null ? null : attempt.Contract.InputFingerprint;
                LastProfileName = attempt.Contract == null ? null : attempt.Contract.Profile.Name;
                LastGenerationDurationMs = attempt.DurationMs;
            }
            attempt.Completed = true;
            SafeLogInfo("TW_GENERATION_OK context=" + attempt.Context +
                " stars=" + (snapshot == null ? 0 : snapshot.StarCount) +
                " planets=" + planets +
                " snapshotHash=" + snapshotHash +
                " durationMs=" + attempt.DurationMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) +
                " diagnostic=" + (diagnosticPath ?? "(write failed)"));
        }

        internal static void NoteFailure(GenerationAttempt attempt, Exception exception)
        {
            var descriptive = exception as TitanWorldsGenerationException;
            attempt.FailureStage = descriptive != null ? descriptive.Stage : "Generation";
            attempt.FailurePath = descriptive != null ? descriptive.DataPath : "?";
            attempt.FailureReason = descriptive != null ? descriptive.Reason : exception.Message;
            attempt.FailureRestoreNeeded = true;

            string path = null;
            try
            {
                string warning;
                GenerationDiagnostics.TryWriteFailure(attempt, PluginVersion, Identity, exception, out path, out warning);
                if (!string.IsNullOrEmpty(warning)) SafeLogWarning("TW_DIAGNOSTICS_WARNING " + warning);
            }
            catch (Exception diagnosticsError)
            {
                SafeLogWarning("TW_DIAGNOSTICS_ERROR " + diagnosticsError.GetType().Name + ": " + diagnosticsError.Message);
            }

            lock (CounterLock)
            {
                FailedGenerations++;
                LastContext = attempt.Context;
                LastFailure = attempt.FailureStage + " at " + attempt.FailurePath + ": " + attempt.FailureReason;
                LastFailureDiagnosticPath = path;
            }

            SafeLogError("TW_GENERATION_FAILED context=" + attempt.Context +
                " stage=" + attempt.FailureStage +
                " path=" + attempt.FailurePath +
                " reason=" + attempt.FailureReason +
                " diagnostic=" + (path ?? "(write failed)") +
                Environment.NewLine + exception);
            TitanWorldsRuntime.Enqueue(BuildFailureMessage(attempt, path));
        }

        private static string BuildFailureMessage(GenerationAttempt attempt, string diagnosticPath)
        {
            string details = diagnosticPath ?? GenerationDiagnostics.LogFilePath;
            string reason = (attempt.FailureReason ?? "Unknown error").Replace('\r', ' ').Replace('\n', ' ');
            if (reason.Length > 400) reason = reason.Substring(0, 400) + "...";
            string summary = "[" + attempt.FailureStage + "] " + attempt.FailurePath + ": " + reason;
            return "Titan Worlds blocked this galaxy generation because the generated data " +
                "could not be verified. The game was not changed." + Environment.NewLine +
                summary + Environment.NewLine + "Details: " + details;
        }

        private static int CountPlanets(GalaxySnapshot snapshot)
        {
            if (snapshot == null || snapshot.Stars == null)
            {
                return 0;
            }
            int total = 0;
            foreach (StarSnapshot star in snapshot.Stars)
            {
                if (star != null && star.Planets != null)
                {
                    total += star.Planets.Length;
                }
            }
            return total;
        }

        internal static void SafeLogInfo(string message) => SafeLog(LogLevel.Info, message);
        internal static void SafeLogWarning(string message) => SafeLog(LogLevel.Warning, message);
        internal static void SafeLogError(string message) => SafeLog(LogLevel.Error, message);

        private static void SafeLog(LogLevel level, string message)
        {
            try
            {
                Log?.Log(level, message);
            }
            catch
            {
                // logging must not change generation behavior
            }
        }
    }
}

