using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TitanWorlds.GameIntegration;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // A user-initiated, single-use native import. Only this token may select the
    // bound file. Even success returns false to GameMain.Start, before it dispatches
    // auto-scanning, creates the simulator or allows GameMain.Begin.
    internal static partial class MigrationSession
    {
        internal const string Owner = TitanWorldsPlugin.Guid + ".upgrade.read";
        private static PrivateImport reader;
        private static string expectedMain, expectedMeta, expectedCompanion;
        private static VanillaHeader nativeHeader;
        private static Models.P2Contract nativeWorld;
        private static GalaxyData nativeGalaxy;
        private static bool menuReturned, drained;
        private static bool reopen;
        private static FileStream heldMain, heldMeta, heldCompanion, heldReceipt;
        internal static string Vault => Path.Combine(BepInEx.Paths.ConfigPath, "TitanWorlds", "UpgradeJobs");
        internal static MigrationFiles.Inventory Jobs { get; private set; } = new MigrationFiles.Inventory();
        // The callback can run before our next UI update. Retain the veto until
        // FinishReturn has checked the private result and released the reader.
        internal static bool Reading => reader != null;
        internal static bool ReturnPending => menuReturned || reopen;
        private static MethodInfo LoadMethod => PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.LoadCurrentGame), typeof(string));
        private static MethodInfo FailedMethod => PatchHelpers.DeclaredMethod(typeof(GameLoader), "LoadFailed", Type.EmptyTypes);
        private static MethodInfo BeginMethod => PatchHelpers.DeclaredMethod(typeof(GameMain), nameof(GameMain.Begin), Type.EmptyTypes);

        internal static void RefreshJobs()
        {
            RequireTitle();
            Jobs = MigrationFiles.Discover(Vault, GameConfig.gameSaveFolder);
        }


        internal static void Analyze(string slot)
        {
            Require(!string.IsNullOrWhiteSpace(slot) && !slot.StartsWith("_", StringComparison.Ordinal) &&
                Path.GetFileName(slot) == slot && !MigrationFiles.Reserved(slot), "Select a root-level manual slot.");
            string file = GameSave.SavePath(slot);
            Require(string.Equals(Path.GetFullPath(file), Path.GetFullPath(Path.Combine(GameConfig.gameSaveFolder,
                slot + ".dsv")), StringComparison.OrdinalIgnoreCase) && !MigrationFiles.Pending(file),
                "Select a regular manual save.");
            StartReader(file, null);
        }

        internal static void Resume(string name)
        {
            string file = MigrationFiles.JobPath(Vault, name);
            var job = MigrationFiles.Inspect(file);
            Require(job.FreshProcess, "Restart DSP before resuming verification.");
            StartReader(file, job);
        }

        private static void StartReader(string file, MigrationFiles.Job job)
        {
            RequireTitle();
            Require(!Reading && !Busy && !Armed, "A read is already in progress.");
            CheckEnvironment();
            MigrationFiles.RequireSeparate(Vault, GameConfig.gameSaveFolder);
            try
            {
                heldMain = File.OpenRead(file);
                try { heldMeta = File.OpenRead(SaveMetadataStore.SidecarPath(file)); }
                catch (FileNotFoundException) when (job == null)
                {
                    VanillaHeader.RequireClean(file);
                    nativeHeader = new VanillaHeader(heldMain);
                }
                heldCompanion = UpgradeCompanion.Open(file);
                if (job != null)
                {
                    heldReceipt = File.OpenRead(file + MigrationFiles.Receipt);
                    Require(SourcePair.Digest(heldReceipt) == job.ReceiptHash, "Verification record changed.");
                }
                expectedCompanion = UpgradeCompanion.Hash(UpgradeCompanion.Read(heldCompanion));
                expectedMain = SourcePair.Digest(heldMain);
                long tick;
                if (nativeHeader != null)
                {
                    Require(job == null && heldMeta == null && heldCompanion == null, "Vanilla input changed.");
                    tick = nativeHeader.Tick;
                }
                else
                {
                    expectedMeta = SourcePair.Digest(heldMeta);
                    if (job != null) Require(job.Main == expectedMain && job.Side == expectedMeta,
                        "The verification copy changed.");
                    var side = MigrationFiles.LoadPair(file, expectedMain);
                    Require(side.Error == null && side.Contract != null,
                        "Save pair verification failed. Restore the matching .dsv and .twmeta files.");
                    Require(Models.SystemUpgrades.Supports(side.Contract),
                        "Requires a stationary expanded multiplier layout. Wide systems and virtual anchors are unsupported.");
                    P2Runtime.RequireAdoptable(side.Contract);
                    tick = SourcePair.CheckHeader(heldMain, side.Contract.Input.IsPeaceMode);
                }
                string token = "TW-Read-" + Guid.NewGuid().ToString("N");
                reader = new PrivateImport(token, GameSave.SavePath(token), Path.GetFullPath(file));
                Require(!File.Exists(GameSave.SavePath(token)), "The temporary loader name is occupied.");
                InstallReader();
                CheckEnvironment();
                // A rejected source must not discard the user's existing draft.
                ClearPlan();
                SavedTick = tick;
                // Called only from the user's explicit menu action. No external
                // processes or desktop input are used.
                DSPGame.StartGame(token);
            }
            catch { Disarm(); throw; }
        }

        internal static void CaptureVanilla(GalaxyData galaxy, GameDesc desc)
        {
            if (nativeHeader == null || owner == null) return;
            Require(nativeGalaxy == null && !rejected && Observing(P2Runtime.LoadSavePath) &&
                ReferenceEquals(desc, GameMain.data?.gameDesc), "Unexpected vanilla generation.");
            VanillaHeader.RequireClean(owner.Path);
            nativeHeader.Verify(desc, heldMain);
            var input = VanillaSnapshotAdapter.CaptureInput(desc);
            InputValidation.Validate(input);
            nativeWorld = VanillaWorld.Capture(galaxy, input, TitanWorldsPlugin.Identity.AssemblySha256,
                TitanWorldsPlugin.Identity.GameVersion);
            nativeGalaxy = galaxy;
            Bind(owner.Path, SourcePair.Digest(heldMain));
        }

        internal static string BindPath(string name)
        {
            if (!Reading) return name == null ? null : GameSave.SavePath(name);
            // The loader may run several frames after StartGame. Check the
            // native dependencies again before it can consume the private path.
            MigrationCompatibility.Verify(true);
            return reader.Claim(name, Armed && !Blocked && !DSPGame.IsMenuDemo &&
                !GameMain.isRunning && P2Runtime.LoadSavePath == null && IsInstalled());
        }

        internal static void FinishRead(P2Runtime.LoadScope scope, ref bool playable, Exception error)
        {
            if (!Reading) return;
            bool success = reader.Finish(ref playable, scope != null && owner == scope, error);
            if (owner != null && owner == scope) End(scope, success);
            else
            {
                rejected = true;
                Notice = "This request is stale, nested or belongs to another save.";
            }
        }

        internal static void Begin(P2Runtime.LoadScope scope)
        {
            if (!Reading)
            {
                if (scope?.Previous == null && !DSPGame.IsMenuDemo && (Plan != null || Verified != null || Candidate != null))
                    Reset();
                return;
            }
            if (owner != null || scope?.Path != reader.Path || scope.Previous != null)
            {
                rejected = true;
                return;
            }
            owner = scope;
            start = end = -1;
            rejected = false;
            verifiedHash = null;
        }

        private static string ResolveNativePath(string normal)
        {
            if (!Reading) return normal;
            try { return reader.Resolve(normal, owner != null && owner.Path == reader.Path && !rejected); }
            catch (InvalidDataException)
            {
                rejected = true;
                return null; // native File.Exists fails before it can consume another slot
            }
        }

        // Exactly one native save path built by GameSave.LoadCurrentGame.
        internal static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var root = PatchHelpers.DeclaredGetter(typeof(GameConfig), "gameSaveFolder");
            var concat = PatchHelpers.DeclaredMethod(typeof(string), nameof(string.Concat), typeof(string), typeof(string), typeof(string));
            var extension = PatchHelpers.DeclaredField(typeof(GameSave), nameof(GameSave.saveExt));
            int match = -1;
            for (int i = 3; i < code.Count; i++)
            {
                if (!code[i].Calls(concat) || !code[i - 1].LoadsField(extension) || !code[i - 2].IsLdarg(0) ||
                    !code[i - 3].Calls(root)) continue;
                Require(match == -1, "Ambiguous native save path.");
                match = i;
            }
            Require(match >= 0, "Unrecognized native save path.");
            code.Insert(match + 1, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(MigrationSession), nameof(ResolveNativePath))));
            return code;
        }

        private static bool BlockBegin()
        {
            if (!Reading) return true;
            rejected = true;
            reader.Reject();
            return false;
        }

        private static bool ReturnToMenu(GameLoader __instance)
        {
            if (!Reading) return true;
            if (menuReturned) return false;
            if (!reader.Returning) { reader.Reject(); rejected = true; }
            try
            {
                __instance.enabled = false;
                Require(GameMain.isNull && !GameMain.isRunning, "Import did not leave the world.");
                PatchHelpers.DeclaredMethod(typeof(GameLoader), "LoadFailedMBCallback", Type.EmptyTypes)
                    .Invoke(__instance, null);
                menuReturned = true;
                drained = !rejected && reader.Succeeded;
            }
            catch (Exception problem)
            {
                rejected = true;
                menuReturned = true;
                Error(problem);
                return true;
            }
            return false;
        }

        // Do not remove a patch from inside its own execution. Never authorize
        // writing until the observed load has been destroyed and the menu returned.
        internal static bool FinishReturn(bool mainMenuVisible)
        {
            if (menuReturned)
            {
                try
                {
                    if (drained && !rejected && reader?.Succeeded == true)
                    {
                        MigrationCompatibility.Verify(true);
                        Require(IsInstalled(), "Missing or conflicting save and load guards.");
                    }
                    else drained = false;
                }
                catch (Exception error) { drained = false; Error(error); }
                Disarm();
                if (!drained || Blocked)
                {
                    Verified = null;
                    CheckedCopy = null;
                    Survey = null;
                    Systems = null;
                    Plan = null;
                    source = null;
                    descriptor = null;
                }
                reopen = true;
            }
            if (!mainMenuVisible || !reopen) return false;
            reopen = false;
            return true;
        }

        private static bool Matches(MethodInfo target, string ownerId, Type type, string prefix,
            string postfix = null, string finalizer = null, string transpiler = null, bool route = false)
        {
            var patches = Harmony.GetPatchInfo(target);
            bool Match(IList<Patch> set, string hook, bool privateRoute = false) =>
                hook == null ? set.Count == 0 :
                set.Count == 1 && set[0].owner == (privateRoute ? Owner : ownerId) &&
                set[0].PatchMethod == PatchHelpers.DeclaredMethod(privateRoute ? typeof(MigrationSession) : type, hook);
            return patches != null && patches.ILManipulators.Count == 0 &&
                Match(patches.Prefixes, prefix) && Match(patches.Postfixes, postfix) &&
                Match(patches.Finalizers, finalizer) && Match(patches.Transpilers, route ? nameof(Route) : transpiler, route);
        }

        private static bool CoreGuards(bool routed) =>
            Matches(LoadMethod, TitanWorldsPlugin.Guid, typeof(SaveLoadScopePatch), nameof(SaveLoadScopePatch.Prefix),
                finalizer: nameof(SaveLoadScopePatch.Finalizer), route: routed) &&
            Matches(MigrationCompatibility.SaveMethod, TitanWorldsPlugin.Guid, typeof(SaveMetadataPatch),
                nameof(SaveMetadataPatch.Prefix), finalizer: nameof(SaveMetadataPatch.Finalizer)) &&
            Matches(MigrationCompatibility.AutoMethod, TitanWorldsPlugin.Guid, typeof(AutoSaveSidecarPatch),
                nameof(AutoSaveSidecarPatch.Prefix), finalizer: nameof(AutoSaveSidecarPatch.Finalizer),
                transpiler: nameof(AutoSaveSidecarPatch.ObserveRotation));

        private static bool IsInstalled() => CoreGuards(true) &&
            Matches(ScanMethod, Owner, typeof(MigrationSession), nameof(Before), nameof(After)) &&
            Matches(FailedMethod, Owner, typeof(MigrationSession), nameof(ReturnToMenu)) &&
            Matches(BeginMethod, Owner, typeof(MigrationSession), nameof(BlockBegin));

        private static void InstallReader()
        {
            observer = new Harmony(Owner);
            HarmonyMethod Hook(string name) => PatchHelpers.Hook(typeof(MigrationSession), name);
            observer.Patch(BeginMethod, prefix: Hook(nameof(BlockBegin)));
            observer.Patch(FailedMethod, prefix: Hook(nameof(ReturnToMenu)));
            observer.Patch(ScanMethod, prefix: Hook(nameof(Before)), postfix: Hook(nameof(After)));
            observer.Patch(LoadMethod, transpiler: Hook(nameof(Route)));
            Require(IsInstalled(), "Could not verify the private reader.");
        }

        private static void Disarm()
        {
            owner = null;
            imported = null;
            try
            {
                if (observer == null) return;
                var methods = new[] { LoadMethod, ScanMethod, FailedMethod, BeginMethod };
                bool cleanupFailed = false;
                foreach (var method in methods)
                {
                    try
                    {
                        if (Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) == true)
                            observer.Unpatch(method, HarmonyPatchType.All, Owner);
                    }
                    catch { cleanupFailed = true; }
                }
                Blocked = methods.Any(method => Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) == true) || cleanupFailed;
                if (!Blocked) observer = null;
            }
            catch { Blocked = true; }
            finally
            {
                try { heldMain?.Dispose(); }
                catch { Blocked = true; }
                try { heldMeta?.Dispose(); }
                catch { Blocked = true; }
                try { heldCompanion?.Dispose(); }
                catch { Blocked = true; }
                try { heldReceipt?.Dispose(); }
                catch { Blocked = true; }
                heldMain = heldMeta = heldCompanion = heldReceipt = null;
                expectedMain = expectedMeta = expectedCompanion = null;
                nativeHeader = null;
                nativeWorld = null;
                nativeGalaxy = null;
                menuReturned = false;
                reader = null;
                if (Blocked) TitanWorldsPlugin.SafeLogError("TW_UPGRADE_OBSERVER_CLEANUP_FAILED");
            }
        }
    }
}
