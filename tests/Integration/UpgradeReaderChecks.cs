#if RELEASE_COMPAT_HOST
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Migration;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;

namespace TitanWorlds.ValidationTests
{
    // Standalone game Mono + HarmonyX. No Player launch or native world import.
    internal static class UpgradeReaderChecks
    {
        private static void Require(bool value, string detail)
        {
            if (!value) throw new InvalidOperationException("Upgrade reader: " + detail);
        }

        private static object Invoke(string name) =>
            PatchHelpers.DeclaredMethod(typeof(MigrationSession), name).Invoke(null, null);

        private static bool Installed() => (bool)Invoke("IsInstalled");
        private static void NoOp() { }

        internal static void CheckInputs(string[] args)
        {
            var loaded = new[] { typeof(GameSave).Assembly, typeof(Harmony).Assembly,
                typeof(SaveMetadataStore).Assembly, typeof(UpgradeReaderChecks).Assembly };
            for (int i = 0; i < loaded.Length; i++)
                Require(string.Equals(Path.GetFullPath(loaded[i].Location), args[i + 1], StringComparison.OrdinalIgnoreCase),
                    "unexpected assembly path for " + loaded[i].GetName().Name);
        }

        internal static void ComparePairs(string folder, string version, bool plans)
        {
            var stamp = typeof(SaveMetadataStore).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
            Require(Type.GetType("Mono.Runtime") != null && stamp != null &&
                new System.Version(stamp.Version).ToString(3) == version &&
                (version == "1.2.0" || version == "1.3.0" || version == "1.3.1"),
                "unexpected reader mode or product version");
            bool legacy = version == "1.2.0";
            Require(!plans || !legacy, "unexpected legacy planner");
            int originals = 0, upgraded = 0, prepared = 0, selected = 0;
            foreach (string main in Directory.GetFiles(folder, "*.dsv").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (Path.GetFileName(main).StartsWith("_", StringComparison.Ordinal)) continue;
                string side = SaveMetadataStore.SidecarPath(main);
                Require(File.Exists(side) && (File.GetAttributes(main) & FileAttributes.ReparsePoint) == 0 &&
                    (File.GetAttributes(side) & FileAttributes.ReparsePoint) == 0, "missing pair or linked fixture");
                using var holdMain = File.OpenRead(main);
                using var holdSide = File.OpenRead(side);
                string mainHash = SaveMetadataStore.HashFile(main), sideHash = SaveMetadataStore.HashFile(side);
                var doc = Diagnostics.JsonValue.Parse(File.ReadAllText(side)).Get("contract");
                bool copy = doc.Has("upgrades");
                var result = SaveMetadataStore.Load(main, mainHash);
                if (copy && legacy)
                    Require(result.Contract == null && result.Error?.Contains("designer") == true,
                        "expected an explicit old-reader rejection");
                else Require(result.Error == null && result.Contract != null, "unexpected valid-pair rejection");
                if (plans)
                {
                    CheckHostSync(result.Contract, copy, result.LegacyBuildPlane);
                    CheckProposals(result.Contract, ref prepared, ref selected);
                }
                Require(mainHash == SaveMetadataStore.HashFile(main) && sideHash == SaveMetadataStore.HashFile(side),
                    "reading changed a file");
                if (copy) upgraded++; else originals++;
            }
            Require(originals > 0 && upgraded > 0, "need both original and upgraded fixtures");
            Console.WriteLine($"PASS reader={version} originals={originals} copies={upgraded} acceptedCopies={!legacy}");
            if (plans)
            {
                Require(prepared > 0 && selected >= prepared, "empty template matrix");
                Console.WriteLine($"PASS sync v{HostWorldSync.FormatVersion} ordinary={originals} singlePlayerOnly={upgraded}");
                Console.WriteLine($"PASS synthetic protection on real contracts drafts={prepared} hostSelections={selected}");
            }
        }

        // Run the core protocol against real paired fixtures, independently of
        // Nebula's transport. An upgraded copy must never become the client world.
        private static void CheckHostSync(Models.P2Contract world, bool copy, bool legacyPlane)
        {
            var advertised = HostWorldSync.FromContract(world, !legacyPlane).WithFinal(true);
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                HostWorldSync.Write(writer, advertised);
                writer.Write(0x131);
            }
            stream.Position = 0;
            using var reader = new BinaryReader(stream);
            var parsed = HostWorldSync.Read(reader);
            Require(parsed.Final && reader.ReadInt32() == 0x131 && stream.Position == stream.Length,
                "sync packet boundary or final flag changed");
            if (!copy)
            {
                Require(parsed.Kind == HostWorldSync.Kind.Contract && parsed.Contract?.ContractSha256 == world.ContractSha256 &&
                    parsed.LegacyBuildPlane == legacyPlane, "ordinary world lost its sync identity");
                return;
            }
            Require(advertised.Kind == HostWorldSync.Kind.Unsupported && advertised.ContractJson == null &&
                parsed.Kind == HostWorldSync.Kind.Unsupported && parsed.Reason.Contains("single-player only"),
                "upgraded host must advertise its single-player restriction");
            try
            {
                // Exercise the second check even if the host did not reject it.
                HostWorldSync.Import(new HostWorldSync.HostWorld
                    { Kind = HostWorldSync.Kind.Contract, Final = true, Contract = world });
                var current = HostWorldSync.Current;
                Require(current.Kind == HostWorldSync.Kind.Unsupported && current.Final && HostWorldSync.HostContract == null &&
                    current.Reason.Contains("single-player only"), "client accepted an upgraded world");
            }
            finally { HostWorldSync.Clear(); }
        }

        // The dependency index below is synthetic. Never use it for a real
        // import or write. Test only reversible, detached layout proposals.
        private static void CheckProposals(Models.P2Contract world, ref int prepared, ref int selected)
        {
            Require(Models.SystemUpgrades.Supports(world), "out-of-scope planning fixture");
            string original = Models.P2ContractJson.ToCanonicalJson(world);
            var ids = Enumerable.Range(1, world.Stars.Length).ToArray();
            var plan = new MigrationPlan(world,
                new GalaxyDependencyIndex(world.Stars.Select(s => s.Bodies.Length).ToArray()));
            plan.Index.Get(2).Reasons |= Protection.Factory;
            plan.Index.Get(3).Reasons |= Protection.Transit;
            plan.Lock(4, true);
            var editor = new UpgradeEditor(plan);
            foreach (RecipeKind kind in Enum.GetValues(typeof(RecipeKind)))
            {
                if (kind == RecipeKind.Layout) continue;
                var request = new SystemRecipe { Kind = kind, ChangeStars = plan.AllowStellarEdits,
                    Primary = kind == RecipeKind.Dyson ? Models.StarChoice.O : Models.StarChoice.G };
                var proposal = plan.Propose(ids, request);
                Require(proposal.Skipped.Count + proposal.Edits.Count == ids.Length &&
                    proposal.Edits.All(e => e.HostId > 4 && world.Edits?.For(e.HostId) == null),
                    "invalid template scope");
                if (proposal.Edits.Count == 0) continue;
                editor.ApplyProposal(proposal);
                var target = plan.Prepare();
                Require(target.BirthPlanetId == world.BirthPlanetId && target.GeneratorVersion == world.GeneratorVersion &&
                    proposal.Edits.All(e => target.Upgrades.Hosts.ContainsKey(e.HostId) &&
                    target.Stars[e.HostId - 1].Bodies.Length == e.Planets.Nodes.Count), "missing prepared edit");
                selected += proposal.Edits.Count;
                prepared++;
                editor.Travel(false);
                Require(plan.Changes.Count == 0 && plan.Index.Get(4).Classify() == Eligibility.Protected, "undo leaked changes");
            }
            Require(Models.P2ContractJson.ToCanonicalJson(world) == original, "original contract mutated");
        }

        private static void Set(string name, object value) =>
            PatchHelpers.DeclaredField(typeof(MigrationSession), name).SetValue(null, value);

        private static T Get<T>(string name) =>
            (T)PatchHelpers.DeclaredField(typeof(MigrationSession), name).GetValue(null);

        private static void CheckScanProfiles()
        {
            // Desktop CLR cannot resolve the Queue<T> locals in these two groups.
            var source = new LoadedAssemblyCompatibilitySource(typeof(GameSave).Assembly);
            foreach (var feature in new[] { FeatureId.ModelingAdvance, FeatureId.GalaxySaveLock })
            {
                var profile = VerifiedFeatureProfiles.Baselines.Single(p =>
                    p.Build == VerifiedFeatureProfiles.Build29659 && p.Feature == feature);
                foreach (var method in profile.Methods)
                {
                    var actual = MethodFingerprint.Compute(source.FindMethod(method.Key));
                    Require(actual.Valid && actual.Digest == method.Digest, method.Key + " " + actual.Error);
                }
                foreach (var shape in profile.Shapes)
                {
                    var actual = MethodFingerprint.ComputeFieldShape(source.FindType(shape.TypeName), shape.Fields);
                    Require(actual.Valid && actual.Digest == shape.Digest, shape.TypeName + " " + actual.Error);
                }
                Console.WriteLine($"PASS Mono {feature} profile ({profile.Methods.Length} methods, {profile.Shapes.Length} layouts)");
            }
        }

        private static void ReadSyntheticScans(string path)
        {
            var sample = new PlanetData { id = 101, scanned = true, landPercent = .25f,
                veinGroups = new[] { default, new VeinGroup { type = EVeinType.Oil, count = 1, amount = 100 } } };
            using var record = new MemoryStream();
            using var writer = new BinaryWriter(record);
            sample.ExportScannedData(writer);
            writer.Flush();
            var scans = new ScanSection();
            scans.Scans.Add(101, record.ToArray());
            scans.Vegetation.Add(102);
            var payload = scans.Encode(new[] { 101, 102 });
            const int offset = 137;
            var original = new byte[offset + payload.Length + 23];
            payload.CopyTo(original, offset);
            File.WriteAllBytes(path, original);
            var a = new PlanetData { id = 101 };
            var b = new PlanetData { id = 102 };
            var galaxy = new GalaxyData { stars = new[] { new StarData { planets = new[] { a, b } } } };
            using var input = File.OpenRead(path);
            using var reader = new BinaryReader(input);
            input.Position = offset;
            MigrationCompatibility.ScanMethod.Invoke(galaxy, new object[] { reader });
            Require(input.Position == offset + payload.Length && Get<long>("start") == offset &&
                Get<long>("end") == input.Position && Get<GalaxyData>("imported") == galaxy && !Get<bool>("rejected"),
                "wrong native scan boundaries");
            Require(a.scanned && a.landPercent == .25f && a.veinGroups[1].amount == 100 && !a.vegeCollectionActive &&
                !b.scanned && b.vegeCollectionActive && File.ReadAllBytes(path).SequenceEqual(original),
                "scan, vegetation or source bytes changed");
            Console.WriteLine("PASS upgrade reader native scan offsets, oil, unscanned vegetation and file bytes");
        }

        // Follow the actual load-result branch. A nearby brfalse for another
        // condition does not prove that our false result bypasses simulation.
        private static void CheckLoaderFlow()
        {
            using var module = ModuleDefinition.ReadModule(typeof(GameMain).Assembly.Location);
            Instruction Call(string type, string method, string owner, string name) =>
                module.GetType(type).Methods.Single(m => m.Name == method).Body.Instructions.Single(i =>
                    (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference target &&
                    target.DeclaringType.FullName == owner && target.Name == name);
            var load = Call("GameMain", "Start", "GameSave", "LoadCurrentGame");
            var store = load.Next;
            Require(store.OpCode == OpCodes.Stloc_0 && store.Next.OpCode == OpCodes.Br_S, "unexpected load result");
            var test = (Instruction)store.Next.Operand;
            Require(test.OpCode == OpCodes.Ldloc_0 && test.Next.OpCode == OpCodes.Brfalse_S, "unexpected load branch");
            var fail = (Instruction)test.Next.Operand;
            var scan = Call("GameMain", "Start", "GalaxyData", "StartAutoScanning");
            var simulator = Call("GameMain", "Start", "GameMain", "CreateUniverseSimulator");
            Require(Call("GameData", "Import", "Player", "Create").Next.Operand is MethodReference setter &&
                setter.Name == "set_mainPlayer", "player import changed");
            var effect = Call("Player", "Create", "Player", "set_effect");
            Require(effect.Next.Next.Operand is MethodReference getter && getter.Name == "get_effect" &&
                effect.Next.Next.Next.Next.Operand is FieldReference backref && backref.DeclaringType.Name == "PlayerEffect" &&
                backref.Name == "player", "private effect identity changed");
            var visual = module.GetType("PlayerEffect").Methods.Single(m => m.Name == "Start").Body.Instructions;
            var bindings = visual.Where(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference f && f.Name == "univsim").ToArray();
            Require(bindings.Select(i => ((FieldReference)i.Operand).DeclaringType.Name).SequenceEqual(new[] { "VFSailEffect", "VFWarpEffect" }) &&
                bindings.All(i => i.Previous.Operand is MethodReference m && m.Name == "get_universeSimulator"),
                "visual binding changed");
            Require(Call("GameData", "Destroy", "Player", "Free") != null, "missing player teardown");
            Console.WriteLine("PASS private player ownership, sail and warp simulator bindings and native teardown");
            var destroy = Call("GameMain", "Start", "UnityEngine.Object", "Destroy");
            var tail = module.GetType("GameMain").Methods.Single(m => m.Name == "Start")
                .Body.Instructions.SkipWhile(i => i != fail).ToArray();
            Require(test.Offset < scan.Offset && scan.Offset < simulator.Offset && simulator.Offset < fail.Offset &&
                tail.Select(i => i.OpCode).SequenceEqual(new[] { OpCodes.Ldc_I4_1, OpCodes.Stsfld, OpCodes.Ldarg_0,
                    OpCodes.Ldc_I4_1, OpCodes.Stfld, OpCodes.Ldarg_0, OpCodes.Call, OpCodes.Call, OpCodes.Ret }) &&
                ((FieldReference)tail[1].Operand).Name == "errored" &&
                ((FieldReference)tail[4].Operand).Name == "_loadErrored" &&
                tail[6] == Call("GameMain", "Start", "UnityEngine.Component", "get_gameObject") && tail[7] == destroy,
                "false result can escape the destroy-and-return path");
            var missing = Call("GameLoader", "FixedUpdate", "GameMain", "get_isNull");
            var failed = Call("GameLoader", "FixedUpdate", "GameLoader", "LoadFailed");
            Require(missing.Next.OpCode == OpCodes.Brfalse_S && missing.Next.Next.OpCode == OpCodes.Ldarg_0 &&
                missing.Next.Next.Next == failed && failed.Offset < Call("GameLoader", "FixedUpdate", "GameMain", "Begin").Offset,
                "missing world no longer routes through LoadFailed");
            var menu = Call("GameLoader", "LoadFailedMBCallback", "UIRoot", "OnGameLoadFailed");
            Require(menu.Offset < Call("GameLoader", "LoadFailedMBCallback", "GameLoader", "SelfDestroy").Offset &&
                Call("UIRoot", "OnGameLoadFailed", "UIRoot", "CloseLoadingUI").Offset <
                Call("UIRoot", "OnGameLoadFailed", "UIRoot", "OpenMainMenuUI").Offset, "menu callback changed");
            Require(Call("UIRoot", "OnGameLoadFailed", "UIRoot", "OpenMainMenuUI").Offset <
                Call("UIRoot", "OnGameLoadFailed", "VFPreload", "Restart").Offset,
                "preload no longer follows menu activation");
            Console.WriteLine("PASS 29659 CIL load-result branch, destroy path and menu callback order");
        }

        private static void InvokeGuards(MethodInfo load, MethodInfo save, MethodInfo auto, MethodInfo begin)
        {
            var folder = PatchHelpers.DeclaredField(typeof(GameConfig), "gameSavePath");
            var previous = folder.GetValue(null);
            var root = Path.Combine(Path.GetTempPath(), "tw-upgrade-guards-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                folder.SetValue(null, root + Path.DirectorySeparatorChar);
                Require(GameMain.data == null && GameConfig.gameSaveFolder == root + Path.DirectorySeparatorChar,
                    "test isolation");
                var wrong = new PrivateImport("T", "native/T.dsv", "vault/copy");
                Set("reader", wrong);
                Require(!(bool)load.Invoke(null, new object[] { "unrelated" }) && wrong.Returning &&
                    !wrong.Succeeded && P2Runtime.LoadSavePath == null, "unrelated native load was accepted");
                var ticket = new PrivateImport("T", "native/T.dsv", Path.Combine(root, "scans.bin"));
                Set("reader", ticket);
                Require(SaveLoadScopePatch.Prefix("T", out var scope) && scope?.Path == ticket.Path,
                    "matching load scope was not claimed");
                var route = PatchHelpers.DeclaredMethod(typeof(MigrationSession), "ResolveNativePath");
                Require((string)route.Invoke(null, new object[] { "native/T.dsv" }) == ticket.Path && ticket.Routed,
                    "native path was not bound");
                ReadSyntheticScans(ticket.Path);
                File.Delete(ticket.Path);
                Require(!SaveMetadataPatch.Prefix("guard", out var tx) && tx == null &&
                    !AutoSaveSidecarPatch.Prefix(out var rotation) && rotation == null, "write preconditions");
                Require(!(bool)save.Invoke(null, new object[] { "guard" }), "manual save allowed");
                Require(!(bool)auto.Invoke(null, null), "autosave allowed");
                Require(!(bool)PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.SaveAsLastExit))
                    .Invoke(null, null), "last-exit save allowed");
                Require(!ticket.Returning, "unexpected rejection before begin");
                begin.Invoke(null, null);
                Require(ticket.Returning && !ticket.Succeeded, "begin entered a private world");
                bool playable = true;
                SaveLoadScopePatch.Finalizer(scope, ref playable, null);
                Require(!playable && P2Runtime.LoadSavePath == null, "play veto or scope restoration failed");
                Require(Directory.GetFileSystemEntries(root).Length == 0, "native save directory changed");
                Console.WriteLine("PASS upgrade reader token, path, scope, save, autosave, last-exit and Begin vetoes");
            }
            finally
            {
                folder.SetValue(null, previous);
                Directory.Delete(root, true);
            }
        }

        internal static void Run()
        {
            Require(Type.GetType("Mono.Runtime") != null, "use the standalone Mono runner");
            Require(typeof(GameSave).Assembly.ManifestModule.ModuleVersionId ==
                Guid.Parse(GameBuildIdentity.ExpectedAssemblyMvid), "unexpected game module");
            CheckScanProfiles();
            CheckLoaderFlow();
            var core = new Harmony(TitanWorldsPlugin.Guid);
            var foreign = new Harmony(MigrationSession.Owner + ".fixture");
            var load = PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.LoadCurrentGame), typeof(string));
            var save = PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.SaveCurrentGame), typeof(string));
            var auto = PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.AutoSave), Type.EmptyTypes);
            var begin = PatchHelpers.DeclaredMethod(typeof(GameMain), nameof(GameMain.Begin), Type.EmptyTypes);
            var failed = PatchHelpers.DeclaredMethod(typeof(GameLoader), "LoadFailed", Type.EmptyTypes);
            var targets = new[] { load, save, auto, begin, failed, MigrationCompatibility.ScanMethod };
            void Clean()
            {
                MigrationSession.Reset();
                Require(!MigrationSession.Blocked && !MigrationSession.Armed &&
                    targets.All(m => Harmony.GetPatchInfo(m)?.Owners.Contains(MigrationSession.Owner) != true),
                    "private hooks leaked");
                foreach (var m in new[] { load, save, auto })
                    Require(Harmony.GetPatchInfo(m)?.Owners.Contains(core.Id) == true, "core hook removed");
            }
            try
            {
                core.Patch(load, prefix: PatchHelpers.Hook(typeof(SaveLoadScopePatch), "Prefix"),
                    finalizer: PatchHelpers.Hook(typeof(SaveLoadScopePatch), "Finalizer"));
                PatchHelpers.DeclaredMethod(typeof(GenerationHooks), "InstallSaveWriteHooks")
                    .Invoke(null, new object[] { core });
                Invoke("InstallReader");
                Require(Installed(), "initial installation");
                Console.WriteLine("Upgrade reader Mono digest " + MigrationCompatibility.Fingerprint());
                MigrationCompatibility.Verify(true);
                Console.WriteLine("PASS upgrade reader HarmonyX installation and native profile");
                InvokeGuards(load, save, auto, begin);
                Clean();
                for (int i = 0; i < 2; i++)
                {
                    using (var scan = UpgradeScanPatches.Install()) scan.Verify();
                    Require(!UpgradeScanPatches.Blocked && UpgradeScanPatches.Methods().All(m =>
                        Harmony.GetPatchInfo(m)?.Owners.Contains(UpgradeScanPatches.Owner) != true),
                        "private scan hooks leaked");
                }
                var generator = UpgradeScanPatches.Methods().First();
                using (var scan = UpgradeScanPatches.Install())
                {
                    foreign.Patch(generator, postfix: PatchHelpers.Hook(typeof(UpgradeReaderChecks), nameof(NoOp)));
                    try
                    {
                        scan.Verify();
                        throw new InvalidOperationException("Late generator conflict accepted.");
                    }
                    catch (InvalidDataException) { }
                }
                Require(Harmony.GetPatchInfo(generator).Owners.Contains(foreign.Id), "removed another scan owner");
                try
                {
                    using var unexpected = UpgradeScanPatches.Install();
                    throw new InvalidOperationException("Existing generator conflict accepted.");
                }
                catch (InvalidDataException) { }
                Require(UpgradeScanPatches.Methods().All(m =>
                    Harmony.GetPatchInfo(m)?.Owners.Contains(UpgradeScanPatches.Owner) != true), "conflicting scan leaked hooks");
                foreign.UnpatchSelf();
                Console.WriteLine("PASS private vein generators install, release twice and isolate early/late conflicts");
                foreach (bool conflict in new[] { false, true })
                {
                    Invoke("InstallReader");
                    Require(Installed(), "reinstallation");
                    var completed = new PrivateImport("T", "native/T.dsv", "vault/copy");
                    completed.Claim("T", true);
                    completed.Resolve("native/T.dsv", true);
                    bool playable = true;
                    Require(completed.Finish(ref playable, true, null) && !playable, "private completion");
                    Set("reader", completed);
                    Set("menuReturned", true);
                    Set("drained", true);
                    Set("rejected", false);
                    if (conflict) foreign.Patch(save, postfix: PatchHelpers.Hook(typeof(UpgradeReaderChecks), nameof(NoOp)));
                    Require(Installed() == !conflict, "unexpected guard state");
                    Require(!MigrationSession.FinishReturn(false) && !MigrationSession.Armed &&
                        Get<bool>("drained") == !conflict &&
                        MigrationSession.FinishReturn(true) && !MigrationSession.FinishReturn(true),
                        "wrong authorization or repeated menu handoff");
                    Clean();
                }
                Require(Harmony.GetPatchInfo(save).Owners.Contains(foreign.Id), "foreign patch removed");
                foreign.UnpatchSelf();
                core.Unpatch(auto, HarmonyPatchType.Prefix, core.Id);
                try
                {
                    Invoke("InstallReader");
                    throw new InvalidOperationException("Upgrade reader accepted missing autosave guard.");
                }
                catch (TargetInvocationException e) when (e.InnerException is InvalidDataException) { }
                Clean();
                Console.WriteLine("PASS upgrade reader conflicts, incomplete guards, cleanup and reinstallation");
            }
            finally
            {
                MigrationSession.Reset();
                foreign.UnpatchSelf();
                core.UnpatchSelf();
            }
        }
    }
}
#endif
