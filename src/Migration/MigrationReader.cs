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
        private static string expectedMain, expectedMeta;
        private static bool menuReturned, drained;
        private static bool reopen;
        private static FileStream heldMain, heldMeta;
        internal static string Vault => Path.Combine(BepInEx.Paths.ConfigPath, "TitanWorlds", "UpgradeJobs");
        internal static MigrationFiles.Inventory Jobs { get; private set; } = new MigrationFiles.Inventory();
        internal static bool Reading => reader != null && !menuReturned;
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
            Require(!File.Exists(Path.ChangeExtension(file, ".moddsv")), "Unverified mod companion.");
            Reset();
            try
            {
                heldMain = File.OpenRead(file);
                heldMeta = File.OpenRead(SaveMetadataStore.SidecarPath(file));
                expectedMain = SourcePair.Digest(heldMain);
                expectedMeta = SourcePair.Digest(heldMeta);
                if (job != null) Require(job.Main == expectedMain && job.Side == expectedMeta,
                    "The verification copy changed.");
                var side = MigrationFiles.LoadPair(file, expectedMain);
                Require(side.Error == null && side.Contract?.Master?.UsesGalaxyMultiplicity == true &&
                    side.Contract.Profile?.PlanetaryLayout?.UsesBirthSize == true &&
                    !side.Contract.HasMovingHierarchy && !side.Contract.UsesWideSystems &&
                    side.Contract.Suns == null, "Requires a paired stationary Master layout 4 save.");
                P2Runtime.RequireAdoptable(side.Contract);
                SavedTick = SourcePair.CheckHeader(heldMain, side.Contract.Input.IsPeaceMode);
                string token = "TW-Read-" + Guid.NewGuid().ToString("N");
                reader = new PrivateImport(token, GameSave.SavePath(token), Path.GetFullPath(file));
                Require(!File.Exists(GameSave.SavePath(token)), "The temporary loader name is occupied.");
                InstallReader();
                CheckEnvironment();
                // Called only from the user's explicit menu action. No external
                // processes or desktop input are used.
                DSPGame.StartGame(token);
            }
            catch { Disarm(); throw; }
        }

        internal static string BindPath(string name)
        {
            if (!Reading) return name == null ? null : GameSave.SavePath(name);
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
            if (!reader.Returning) { reader.Reject(); rejected = true; }
            __instance.enabled = false;
            try
            {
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
                Disarm();
                if (!drained || Blocked) { Verified = null; Plan = null; source = null; }
                reopen = true;
            }
            if (!mainMenuVisible || !reopen) return false;
            reopen = false;
            return true;
        }

        private static bool Single(MethodInfo target, string hook, HarmonyPatchType kind)
        {
            var patches = Harmony.GetPatchInfo(target);
            if (patches == null || patches.Owners.Any(id => id != Owner && !(target == LoadMethod && id == TitanWorldsPlugin.Guid)))
                return false;
            var set = kind == HarmonyPatchType.Transpiler ? patches.Transpilers :
                kind == HarmonyPatchType.Postfix ? patches.Postfixes : patches.Prefixes;
            return set.Count == 1 && set[0].owner == Owner &&
                set[0].PatchMethod == PatchHelpers.DeclaredMethod(typeof(MigrationSession), hook);
        }

        private static bool IsInstalled()
        {
            var load = Harmony.GetPatchInfo(LoadMethod);
            return load != null && load.Prefixes.Count == 1 && load.Finalizers.Count == 1 &&
                load.Prefixes[0].PatchMethod == PatchHelpers.DeclaredMethod(typeof(SaveLoadScopePatch), "Prefix") &&
                load.Finalizers[0].PatchMethod == PatchHelpers.DeclaredMethod(typeof(SaveLoadScopePatch), "Finalizer") &&
                Single(LoadMethod, nameof(Route), HarmonyPatchType.Transpiler) &&
                Single(ScanMethod, nameof(Before), HarmonyPatchType.Prefix) &&
                Single(ScanMethod, nameof(After), HarmonyPatchType.Postfix) &&
                Single(FailedMethod, nameof(ReturnToMenu), HarmonyPatchType.Prefix) &&
                Single(BeginMethod, nameof(BlockBegin), HarmonyPatchType.Prefix);
        }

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
            reader = null;
            expectedMain = expectedMeta = null;
            menuReturned = false;
            heldMain?.Dispose();
            heldMain = null;
            heldMeta?.Dispose();
            heldMeta = null;
            if (observer == null) return;
            try
            {
                var methods = new[] { LoadMethod, ScanMethod, FailedMethod, BeginMethod };
                foreach (var method in methods)
                    if (Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) == true)
                        observer.Unpatch(method, HarmonyPatchType.All, Owner);
                Blocked = methods.Any(method => Harmony.GetPatchInfo(method)?.Owners.Contains(Owner) == true);
                if (!Blocked) observer = null;
            }
            catch { Blocked = true; }
            if (Blocked) TitanWorldsPlugin.SafeLogError("TW_UPGRADE_OBSERVER_CLEANUP_FAILED");
        }
    }
}
