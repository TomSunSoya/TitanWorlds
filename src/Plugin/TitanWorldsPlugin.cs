using System;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TitanWorlds.Api;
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
        public const string PluginVersion = "1.3.1";

        internal static TitanWorldsPlugin Instance;
        internal static ManualLogSource Log;
        internal static BuildIdentity Identity;
        internal static bool CentralPhysicsAvailable { get; private set; }
        internal static bool CentralPhysicsBranchInstalled { get; private set; }
        internal static string CentralPhysicsVariant { get; private set; } = "";
        internal static string CentralUnavailableReason { get; private set; } = "";
        private static bool _compatibilityEvaluatedForVersion;
        private static bool _optionalInstallCompleted;
        private static bool _compatibilityInstallDeferredLogged;
        private static int _mainThreadId = -1;

        private static readonly object CounterLock = new object();

        public static bool IsActive { get; private set; }
        public static string InstallationError { get; private set; }
        public static int InstalledPatchCount { get; private set; }

        public static bool StaticBuildVerified => Identity != null && Identity.StaticVerified;
        public static bool GameVersionVerified => Identity != null && Identity.GameVersionVerified;
        public static bool ExactBuildMatched => Identity != null && Identity.ExactBuildMatched;
        public static IdentityClassification IdentityClassification =>
            Identity?.Classification ?? Compatibility.IdentityClassification.Unknown;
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
        private static bool _starCapacityLogged;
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
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _versionPendingLogged = false;
            _unverifiedBuildNotified = false;
            _compatibilityEvaluatedForVersion = false;
            _optionalInstallCompleted = false;
            _compatibilityInstallDeferredLogged = false;
            CentralPhysicsAvailable = false;
            CentralPhysicsBranchInstalled = false;
            CentralPhysicsVariant = "";
            CentralUnavailableReason = "";
            try
            {
                Identity = GameBuildIdentity.CheckStatic();
                SafeLogInfo("TW_PLUGIN_START version=" + CompatibilityReport.SafeVersion(PluginVersion, 3) +
                    " assemblySha256=" + CompatibilityReport.SafeSha256(Identity.AssemblySha256) +
                    " assemblyMvid=" + CompatibilityReport.SafeGuid(Identity.AssemblyMvid) +
                    " unity=" + CompatibilityReport.SafeUnityVersion(Identity.UnityVersion) +
                    " gameVersion=" + (string.IsNullOrEmpty(Identity.GameVersion) ? "(pending)" :
                        CompatibilityReport.SafeVersion(Identity.GameVersion, 4)) +
                    " classification=" + Identity.Classification);
                SafeLogInfo("TW_IDENTITY_CLASSIFICATION class=" + Identity.Classification +
                    " reason=" + CompatibilityReport.SafeClassificationReasonCode(Identity.Classification));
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
                    SafeLogError("TW_PLUGIN_DISABLED stage=identity reason=" +
                        CompatibilityReport.SafeClassificationReasonCode(Identity.Classification));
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
                    SafeLogError("TW_PLUGIN_DISABLED stage=install reason=install-failed");
                    TitanWorldsRuntime.Enqueue(
                        "Titan Worlds could not install its galaxy generation checks. " +
                        "The original game keeps its normal generation path. See the BepInEx log.");
                    return;
                }
                InstalledPatchCount = patches;
                IsActive = true;
                TitanWorlds.Native.NativeAccel.EnsureInitialized();
                SafeLogInfo("TW_NATIVE_ACCEL backend=" + TitanWorlds.Native.NativeAccel.BackendLabel +
                    " vein=" + (TitanWorlds.Native.NativeAccel.VeinEnabled ? "on" : "off") +
                    " terrain=" + (TitanWorlds.Native.NativeAccel.TerrainEnabled ? "on" : "off") +
                    " reason=" + TitanWorlds.Native.NativeAccel.FallbackReason +
                    " widenRadMul=" + TitanWorlds.Native.NativeAccel.WidenBeforeRadiusMul);
                EvaluateCompatibility(Identity.GameVersionVerified);
                SafeLogInfo("TW_PLUGIN_ENABLED patches=" + patches);
            }
            catch (Exception e)
            {
                InstallationError = e.GetType().Name + ": " + e.Message;
                IsActive = false;
                try
                {
                    SafeLogError(CompatibilityReport.FormatCompatibilityErrorLog(
                        "TW_PLUGIN_DISABLED", "startup", "startup-exception", e));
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
            TitanWorlds.Native.NativeAccel.Shutdown();
            IsActive = false;
            CentralPhysicsAvailable = false;
            CentralPhysicsBranchInstalled = false;
            CentralUnavailableReason = "plugin unloaded";
            _versionPendingLogged = false;
            _unverifiedBuildNotified = false;
            _compatibilityEvaluatedForVersion = false;
            _optionalInstallCompleted = false;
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
                SafeLogWarning(CompatibilityReport.FormatCompatibilityErrorLog(
                    "TW_PLUGIN_UNPATCH_WARNING", "uninstall", "uninstall-exception", e));
            }
        }

        internal static void SetCentralCompatibility(bool available, string variant, string reason)
        {
            if (available)
            {
                CentralPhysicsBranchInstalled = true;
                CentralPhysicsAvailable = true;
                if (!string.IsNullOrEmpty(variant)) CentralPhysicsVariant = variant;
                CentralUnavailableReason = "";
                return;
            }
            CentralPhysicsAvailable = false;
            if (!string.IsNullOrEmpty(variant)) CentralPhysicsVariant = variant;
            CentralUnavailableReason = reason ?? "";
        }

        internal static void EvaluateCompatibility(bool versionReady)
        {
            if (Identity == null) return;
            CompatibilityEvaluation evaluation = FeatureCompatibility.Evaluate(Identity, versionReady);
            FeatureCompatibility.Publish(evaluation);
            _optionalInstallCompleted = false;
            FeatureDecision central = evaluation.Get(FeatureId.CentralMultiStarPhysics);
            if (versionReady && Identity.GameVersionVerified)
            {
                _compatibilityEvaluatedForVersion = true;
                if (CentralPhysicsBranchInstalled)
                {
                    if (central.Allowed)
                    {
                        CentralPhysicsAvailable = true;
                        if (!string.IsNullOrEmpty(central.Variant)) CentralPhysicsVariant = central.Variant;
                        CentralUnavailableReason = "";
                    }
                    else
                    {
                        CentralPhysicsAvailable = false;
                        CentralUnavailableReason = string.IsNullOrEmpty(central.Reason)
                            ? "central multi-star dependency verification failed." : central.Reason;
                    }
                }
                else if (string.IsNullOrEmpty(CentralUnavailableReason))
                {
                    CentralUnavailableReason = central.Reason;
                }
            }
            CompatibilityReport.LogSummary(evaluation);
        }

        internal static void TickCompatibility()
        {
            try
            {
                if (!IsActive || Identity == null || !Identity.StaticVerified) return;
                if (_mainThreadId >= 0 && Thread.CurrentThread.ManagedThreadId != _mainThreadId) return;
                if (!Identity.GameVersionVerified) return;
                if (!_compatibilityEvaluatedForVersion || FeatureCompatibility.Current == null)
                    EvaluateCompatibility(true);
                WorldFeatureState.SynchronizeCurrentWorld();
                if (OptionalPatchGroups.ResidualPatchesBlockWorlds) return;
                CompatibilityEvaluation evaluation = FeatureCompatibility.Current;
                if (evaluation == null) return;
                if (CanInstallOptionalPatchesOnMainThread())
                {
                    if (!_optionalInstallCompleted)
                    {
                        OptionalPatchGroups.EnsureInstalled(evaluation);
                        _optionalInstallCompleted = !HasDeferredInstall(evaluation);
                    }
                    _compatibilityInstallDeferredLogged = false;
                }
                else if (HasDeferredInstall(evaluation))
                {
                    if (!_compatibilityInstallDeferredLogged)
                    {
                        _compatibilityInstallDeferredLogged = true;
                        SafeLogInfo("TW_FEATURE_INSTALL_DEFERRED version ready during load or active gameplay; " +
                            "missed stages stay native and optional groups install at the next safe entry.");
                    }
                }
            }
            catch (Exception e)
            {
                SafeLogWarning(CompatibilityReport.FormatCompatibilityErrorLog(
                    "TW_COMPATIBILITY_TICK_ERROR", "tick", "tick-exception", e));
            }
        }

        private static bool HasDeferredInstall(CompatibilityEvaluation evaluation)
        {
            foreach (FeatureDecision decision in evaluation.Features)
            {
                if (decision.Feature == FeatureId.CentralMultiStarPhysics || !decision.Allowed) continue;
                PatchGroupState state = OptionalPatchGroups.State(decision.Feature);
                if (state == null || (!state.Installed && !state.Attempted)) return true;
            }
            return false;
        }

        private static bool CanInstallOptionalPatchesOnMainThread()
        {
            try
            {
                if (GameMain.isLoading || GameMain.isRunning) return false;
            }
            catch
            {
                return false;
            }
            return true;
        }

        /// <summary>Fixes the star capacity at the first generation or load and logs it once.</summary>
        internal static void FreezeStarCapacity()
        {
            StarCapacity.Freeze();
            if (_starCapacityLogged) return;
            _starCapacityLogged = true;
            SafeLogInfo("TW_STAR_CAPACITY maxStars=" + StarCapacity.MaxStars + " raisedBy=" + (StarCapacity.RaisedBy ?? "none"));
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
                if (!_compatibilityEvaluatedForVersion) EvaluateCompatibility(true);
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
            EvaluateCompatibility(true);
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
                    SafeLogInfo("TW_GAME_VERSION_VERIFIED gameVersion=" + CompatibilityReport.SafeVersion(Identity.GameVersion, 4) +
                        " build=" + (Identity.GameBuild > 0 ? Identity.GameBuild.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown"));
                }
                EvaluateCompatibility(true);
                NotifyUnverifiedBuildIfNeeded();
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
            SafeLogWarning(CompatibilityReport.BuildUnverifiedBuildLogLine(Identity));
            bool zh = false;
            try
            {
                zh = Localization.CurrentLanguageLCID == 2052;
            }
            catch
            {
                // Keep English fallback when Localization is not initialized yet.
            }
            string notice = CompatibilityReport.NoticeText(Identity, FeatureCompatibility.Current, zh);
            if (!string.IsNullOrEmpty(notice)) TitanWorldsRuntime.Enqueue(notice);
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
            CentralPhysicsAvailable = false;
            CentralUnavailableReason = reason;
            InstalledPatchCount = 0;
            SafeLogError("TW_PLUGIN_DISABLED stage=runtime-version reason=" +
                CompatibilityReport.SafeClassificationReasonCode(IdentityClassification));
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
            bool chinese = false;
            try { chinese = Localization.CurrentLanguageLCID == 2052; }
            catch { /* Failures before localization is ready still need an English dialog. */ }
            TitanWorldsRuntime.Enqueue(BuildFailureMessage(attempt, path, chinese));
        }

        private static string BuildFailureMessage(GenerationAttempt attempt, string diagnosticPath, bool chinese)
        {
            // Keep file names, paths and exception details in the local diagnostic.
            if (attempt.Context == GenerationContext.Load && attempt.FailureStage == "Persistence" &&
                attempt.FailurePath == "save")
                return chinese
                    ? "无法核验存档和副档，已停止加载。请从同一次备份中恢复配套的 .dsv 和 .dsv.twmeta 文件，然后重试。"
                    : "Titan Worlds could not verify this save and its metadata. Restore the .dsv and .dsv.twmeta files from the same backup, then try again.";
            // A player may share the dialog. Keep the installation root in the local log.
            string details = diagnosticPath == null
                ? "BepInEx/LogOutput.log"
                : "BepInEx/TitanWorlds/diagnostics/latest-failure.json";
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

