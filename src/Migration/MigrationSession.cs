using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // Analysis is opt-in and tied to one native import. A later tick, a changed
    // source file or a new load cannot contribute objects to this analysis.
    internal static partial class MigrationSession
    {
        private static Harmony observer;
        private static P2Runtime.LoadScope owner;
        private static GalaxyData imported;
        private static long start, end;
        private static bool rejected;
        private static string verifiedHash;
        private static SourcePair source;
        private static GameDesc descriptor;
        private static IEnumerator<int> writing;

        internal static bool Armed => observer != null;
        internal static bool Observing(string path) => owner != null && owner.Path == path && !rejected && !Blocked;
        internal static int Recovered => Jobs.Recovered;
        private static string reviewed;
        private static bool readerBlocked;
        internal static bool Blocked { get => readerBlocked || UpgradeScanPatches.Blocked; private set => readerBlocked = value; }
        internal static bool Busy => writing != null;
        internal static MigrationPlan Plan { get; private set; }
        internal static GalaxySurvey Survey { get; private set; }
        internal static Preview.SystemPreview[] Systems { get; private set; }
        internal static P2Contract PreviewWorld { get; private set; }
        internal static long SavedTick { get; private set; }
        internal static string Notice { get; private set; }
        internal static int Done { get; private set; }
        internal static int Total { get; private set; }
        internal static string Candidate { get; private set; }
        internal static string Verified { get; private set; }
        internal static MigrationFiles.Job CheckedCopy { get; private set; }
        internal static string Slot => source == null ? null : Path.GetFileNameWithoutExtension(source.Path);
        internal static bool ImportingVanilla => source?.Vanilla != null;
        internal static bool HasCompanion => source?.CompanionHash != null;
        internal static string[] ActiveModBlockers() => UpgradeModReport.Blockers(Chainloader.PluginInfos.Keys);
        internal static UpgradePlanStore Plans(bool verifySource)
        {
            Require(source != null && Plan != null && !Busy && !Reading && Candidate == null && Verified == null,
                "No active draft.");
            if (verifySource) source.RequireOriginal();
            return new UpgradePlanStore(Path.Combine(BepInEx.Paths.ConfigPath, "TitanWorlds", "UpgradePlans"), source);
        }

        private static MethodInfo ScanMethod => MigrationCompatibility.ScanMethod;

        internal static void CheckEnvironment()
        {
            BuildIdentity build = TitanWorldsPlugin.Identity;
            Require(TitanWorldsPlugin.IsActive && !Blocked && build?.StaticVerified == true && build.ExactBuildMatched &&
                build.GameVersionVerified && build.GameBuild == GameBuildIdentity.ExpectedGameBuild &&
                string.Equals(build.AssemblySha256, GameBuildIdentity.ExpectedAssemblySha256, StringComparison.OrdinalIgnoreCase) &&
                !OptionalPatchGroups.ResidualPatchesBlockWorlds && !HostWorldSync.IsClient,
                "Galaxy upgrade requires verified standalone DSP 29659.");
            Require(ActiveModBlockers().Length == 0,
                "Use a standalone profile with Titan Worlds as the only loaded plugin.");
            MigrationCompatibility.Verify(Armed);
            Require(Armed ? IsInstalled() : CoreGuards(false), "Missing or conflicting save and load guards.");
        }

        internal static void Bind(string path, string digest)
        {
            if (owner != null && owner.Path == path) verifiedHash = digest;
        }

        // Neither callback changes the stream nor the native deserializer.
        private static void Before(GalaxyData __instance, BinaryReader __0)
        {
            if (owner == null) return;
            try
            {
                if (start != -1 || !(__0.BaseStream is FileStream stream) ||
                    !string.Equals(Path.GetFullPath(owner.Path), stream.Name, StringComparison.OrdinalIgnoreCase))
                { rejected = true; return; }
                imported = __instance;
                start = stream.Position;
            }
            catch { rejected = true; }
        }

        private static void After(GalaxyData __instance, BinaryReader __0)
        {
            if (owner == null) return;
            try
            {
                if (__instance != imported || end != -1) rejected = true;
                end = __0.BaseStream.Position;
            }
            catch { rejected = true; }
        }

        // Player.Create has already attached the effects component. The
        // private load deliberately returns false to GameMain.Start, which
        // bypasses CreateUniverseSimulator. Unity can still run PlayerEffect.Start
        // before deferred destruction, spawning sail/warp objects with no simulator.
        // Only the newly imported, non-playable player belongs to this reader.
        internal static bool OwnsEffects(GameData data, GalaxyData captured, PlayerEffect effect, bool running, bool demo) =>
            !running && !demo && captured != null && ReferenceEquals(data?.galaxy, captured) &&
            data.mainPlayer != null && !ReferenceEquals(effect, null) && ReferenceEquals(data.mainPlayer.effect, effect) &&
            ReferenceEquals(effect.player, data.mainPlayer);

        private static void StopPrivateEffects(GameData data, bool success)
        {
            var effect = data?.mainPlayer?.effect;
            if (!OwnsEffects(data, imported, effect, GameMain.isRunning, DSPGame.IsMenuDemo))
            {
                Require(!success, "Missing private player effect ownership.");
                return;
            }
            effect.enabled = false;
            Require(!effect.enabled && effect.sailEffect == null && effect.warpEffect == null,
                "Unexpected visual startup during private import.");
        }

        internal static void End(P2Runtime.LoadScope scope, bool success)
        {
            if (owner == null || owner != scope) return;
            try
            {
                GameData data = GameMain.data;
                StopPrivateEffects(data, success);
                CheckEnvironment();
                Require(success && !rejected && data?.galaxy != null && imported == data.galaxy &&
                    verifiedHash == expectedMain && start > 0 && end > start, "No supported save was captured.");
                string path = Path.GetFullPath(scope.Path);
                Require(path == reader.Path && !GameMain.isRunning && GameMain.gameTick == SavedTick,
                    "The read session advanced or selected another save.");
                var world = P2Runtime.ContractFor(data.galaxy);
                if (nativeHeader != null)
                {
                    Require(world == null && ReferenceEquals(data.galaxy, nativeGalaxy) && nativeWorld != null &&
                        nativeHeader.AlgorithmOffset + 4 < start, "Incomplete vanilla import.");
                    world = nativeWorld;
                }
                Require(SystemUpgrades.Supports(world), "Unsupported source world.");
                var index = SavedGalaxyAnalyzer.Capture(data, world);
                var pair = new SourcePair(path, verifiedHash, start, end, world, nativeHeader != null || scope.LegacyBuildPlane == world,
                    SavedProgress.Digest(data, world.IsVanillaOverlay), nativeHeader);
                Require(pair.SideHash == expectedMeta, "The source sidecar changed.");
                Require(pair.CompanionHash == expectedCompanion, "The mod companion changed during import.");
                if (MigrationFiles.Pending(path))
                {
                    CheckedCopy = MigrationFiles.VerifiedJob(pair);
                    Require(heldReceipt != null && CheckedCopy.ReceiptHash == SourcePair.Digest(heldReceipt),
                        "Verification record changed.");
                    Verified = CheckedCopy.Output;
                    CaptureSurvey(data, index);
                    source = pair;
                    return;
                }
                using (var input = File.OpenRead(path))
                    SavedTick = SourcePair.CheckHeader(input, world.Input.IsPeaceMode);
                Systems = Array.ConvertAll(data.galaxy.stars, star => new Preview.SystemPreview(new StarSnapshot
                {
                    Id = star.id, Seed = star.seed, DisplayName = star.displayName, Luminosity = star.luminosity,
                    X = star.position.x, Y = star.position.y, Z = star.position.z
                }, null, new List<Preview.OrbitPreview>(), null, 0, world.Galactic?.ForHost(star.id).Count ??
                    (star.id == 1 ? world.Central?.Members.Length ?? 1 : 1)));
                descriptor = MigrationGeneration.Copy(data.gameDesc);
                if (nativeHeader != null) descriptor.galaxyAlgo = P2Contract.CustomGalaxyAlgorithm;
                Plan = new MigrationPlan(pair.World, index, nativeHeader != null);
                // A read-only report is optional. It must never change the
                // verified import or open additional migration permissions.
                CaptureSurvey(data, index);
                source = pair;
            }
            catch (Exception e) { rejected = true; Error(e); }
            finally
            {
                if (rejected) reader.Reject();
                owner = null;
                imported = null;
            }
        }

        private static void CaptureSurvey(GameData data, GalaxyDependencyIndex index)
        {
            try { Survey = GalaxySurveySource.Capture(data, index, nativeWorld); }
            catch (Exception e) { TitanWorldsPlugin.SafeLogWarning("TW_SURVEY " + e.GetType().Name); }
        }

        internal static void ClearNotice() => Notice = null;
        internal static void Error(Exception error)
        {
            Notice = error is InvalidDataException ? error.Message : error.GetType().Name;
            TitanWorldsPlugin.SafeLogWarning("TW_UPGRADE_REJECTED " + error.GetType().Name);
        }

        internal static void ForgetPreview()
        {
            PreviewWorld = null;
            reviewed = null;
        }

        // OnGameLoadFailed opens the menu before VFPreload.Restart schedules
        // its demo. An immediate second load can be interrupted by that demo.
        internal static bool TitleReady
        {
            get
            {
                if (!VFPreload.done || !VFPreload.dbDone) return false;
                var root = UIRoot.instance;
                return root != null && (root.uiMainMenu?.active == true || root.loadGameWindow?.active == true) &&
                    (root.launchSplash == null || !root.launchSplash.gameObject.activeInHierarchy) &&
                    (root.gameLoadingSplash == null || !root.gameLoadingSplash.gameObject.activeInHierarchy) &&
                    !GameMain.isLoading && (!GameMain.isRunning || DSPGame.IsMenuDemo);
            }
        }

        private static void RequireTitle() =>
            Require(!ReturnPending && TitleReady, "Wait for the main menu to finish loading.");

        internal static void PreviewChanges()
        {
            RequireTitle();
            Require(Plan != null && !Busy && !Armed && Candidate == null && Verified == null, "Upgrade unavailable.");
            CheckEnvironment();
            Notice = null;
            source.RequireOriginal();
            ForgetPreview();
            Require(drained, "The original load did not return to the menu.");
            string intent = Plan.Intent();
            var replay = MigrationGeneration.BuildAndReplay(descriptor, Plan, out var result);
            replay.Free();
            Require(intent == Plan.Intent(), "The selection changed.");
            reviewed = intent;
            PreviewWorld = result;
        }

        internal static void Start() => StartNamed("");

        internal static void StartNamed(string label)
        {
            RequireTitle();
            Require(Plan != null && !Busy && !Armed && Candidate == null && Verified == null, "Upgrade unavailable.");
            CheckEnvironment();
            Notice = null;
            Require(drained && PreviewWorld != null && reviewed == Plan.Intent(), "Review the latest plan first.");
            Done = Total = 0;
            writing = Run(UpgradeDescription.CheckLabel(label)).GetEnumerator();
        }

        private static IEnumerable<int> Run(string label)
        {
            ScanSection scans = source.Read();
            yield return 0;
            Require(reviewed == Plan.Intent(), "Review the latest plan first.");
            P2Contract target = MigrationPlan.Clone(PreviewWorld);
            scans.BeginRebuild(source.World, target, new HashSet<int>(Plan.Changes.Keys));
            GalaxyData replay = MigrationGeneration.Generate(descriptor, target, Array.Empty<int>());
            try
            {
                P2ContractJson.ComputeStoredDigests(target, out string input, out string hash);
                Require(PreviewWorld != null && input == target.InputFingerprint && hash == target.ContractSha256 &&
                    PreviewWorld.InputFingerprint == target.InputFingerprint &&
                    PreviewWorld.ContractSha256 == target.ContractSha256, "Preview changed. Review again.");
                Total = Plan.Changes.Keys.Sum(id => target.Stars[id - 1].Bodies.Length);
                using (var hooks = UpgradeScanPatches.Install())
                {
                    foreach (int id in Plan.Changes.Keys)
                    {
                        foreach (PlanetData p in replay.stars[id - 1].planets)
                        {
                            scans.Scans.Add(p.id, ScanRebuilder.Rebuild(p, target.Stars[id - 1].Bodies[p.index], descriptor));
                            yield return ++Done;
                        }
                    }
                    hooks.Verify();
                }
                byte[] payload = scans.Encode(ScanSection.Ids(target).ToArray());
                ScanRebuilder.VerifyImport(replay, Plan, target, scans, payload);
                yield return Done;
                CheckEnvironment();
                Require(reviewed == Plan.Intent(), "The plan changed while rebuilding scans.");
                Candidate = MigrationFiles.Create(source, Plan, target, payload, Vault, label, Survey);
            }
            finally { replay.Free(); }
        }

        internal static void Step()
        {
            if (!Busy) return;
            try
            {
                RequireTitle();
                if (writing.MoveNext()) return;
            }
            catch (Exception e) { Error(e); }
            Cancel();
        }

        internal static void Cancel()
        {
            var active = writing;
            writing = null;
            try { active?.Dispose(); }
            catch (Exception e) { Error(e); }
        }

        internal static void Publish()
        {
            RequireTitle();
            CheckEnvironment();
            Require(drained && Verified != null && Verified == CheckedCopy?.Output && !Busy, "Cold verification required.");
            Candidate = MigrationFiles.PublishVerified(source, GameConfig.gameSaveFolder, CheckedCopy.ReceiptHash);
            Verified = null;
            source = null;
            Notice = null;
        }

        internal static void Reset()
        {
            Cancel();
            Disarm();
            ClearPlan();
        }

        private static void ClearPlan()
        {
            drained = reopen = false;
            reviewed = null;
            Plan = null;
            Survey = null;
            PreviewWorld = null;
            Systems = null;
            CheckedCopy = null;
            Candidate = Verified = Notice = null;
            source = null;
            descriptor = null;
        }
    }
}
