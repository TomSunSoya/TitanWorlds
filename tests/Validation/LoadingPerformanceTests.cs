#if RELEASE_COMPAT_HOST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using HarmonyLib;
using Mono.Cecil;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Plugin;

namespace TitanWorlds.ValidationTests
{
    internal static class LoadingPerformanceTests
    {
        internal static void CheckInstallation()
        {
            var previous = TitanWorldsPlugin.Identity;
            try
            {
                // 1. No verified runtime version -> zero optional patches.
                TitanWorldsPlugin.Identity = new BuildIdentity { StaticVerified = true };
                var pending = FeatureCompatibility.Evaluate(TitanWorldsPlugin.Identity, false);
                OptionalPatchGroups.ResetForTests();
                OptionalPatchGroups.EnsureInstalled(pending, requirePluginActive: false);
                if (AnyFeaturePatch())
                    throw new InvalidOperationException("An unverified game assembly acquired optional patches.");

                // 2. Audited game assembly identity and shipped CIL shapes.
                var game = typeof(PlanetModelingManager).Assembly;
                if (game.ManifestModule.ModuleVersionId != Guid.Parse(GameBuildIdentity.ExpectedAssemblyMvid) &&
                    game.ManifestModule.ModuleVersionId != Guid.Parse(GameBuildIdentity.PreviousAssemblyMvid))
                    throw new InvalidOperationException("Unaudited loading hooks.");

                // The desktop CLR cannot import the netstandard2.1 Queue<T> local in
                // ModelingPlanetCoroutine. Read the shipped CIL without resolving it.
                using var module = ModuleDefinition.ReadModule(game.Location);
                var manager = module.GetType("PlanetModelingManager");
                var step = manager.Methods.Single(m => m.Name == "ModelingPlanetCoroutine");
                if (!step.IsStatic || step.HasParameters || step.ReturnType.MetadataType != MetadataType.Void ||
                    Calls(step, "ModelingPlanetMain") != 1 ||
                    !manager.Fields.Any(f => f.IsStatic && f.Name == "currentModelingPlanet" && f.FieldType.Name == "PlanetData") ||
                    !manager.Fields.Any(f => f.IsStatic && f.Name == "currentModelingStage" && f.FieldType.MetadataType == MetadataType.Int32))
                    throw new InvalidOperationException("Unexpected native mesh step or modeling state.");

                var model = module.GetType("FactoryModel");
                var main = model.Methods.Single(m => m.Name == "DrawInstancedBatches");
                var minimap = model.Methods.Single(m => m.Name == "DrawMinimapBatches");
                var update = model.Methods.Single(m => m.Name == "LateUpdate");
                if (Calls(update, main.Name) != 1 || Calls(update, minimap.Name) != 1 ||
                    main.IsStatic || minimap.IsStatic || main.Parameters.Count != 2 ||
                    main.Parameters[1].Name != "forceRender" || main.Parameters[1].ParameterType.MetadataType != MetadataType.Boolean ||
                    minimap.Parameters.Count != 1 || Calls(minimap, "Draw") != 1)
                    throw new InvalidOperationException("Unexpected factory or minimap render path.");

                Transforms();

                // Explicit camera captures must pass through even without a live game.
                var draw = AccessTools.DeclaredMethod(typeof(LoadingPerformance), "DrawFactory");
                if (!(bool)draw.Invoke(null, new object[] { null, true }))
                    throw new InvalidOperationException("Forced factory draw suppressed.");

                // 3. Exact audited identity: per-feature profiles match, the available optional
                // groups install, counts match and a second installation is idempotent.
                BuildIdentity identity = CurrentAuditedIdentity(game);
                TitanWorldsPlugin.Identity = identity;
                CompatibilityEvaluation evaluation = FeatureCompatibility.Evaluate(identity, true);
                var expectedGroups = new List<FeatureId>();
                foreach (FeatureId feature in new[]
                {
                    FeatureId.LoadingWaitDraw, FeatureId.ModelingAdvance, FeatureId.MinimapUpload,
                    FeatureId.FirstLandingUpload, FeatureId.FlattenLocalization, FeatureId.SingleInputSmelt,
                    FeatureId.ProliferatorGoalRead, FeatureId.GalaxySaveLock
                })
                {
                    FeatureDecision decision = evaluation.Get(feature);
                    if (feature == FeatureId.GalaxySaveLock && identity.AssemblyBuild == GameBuildIdentity.PreviousGameBuild)
                    {
                        if (decision.Allowed) throw new InvalidOperationException("Unaudited galaxy save patch.");
                        continue;
                    }
                    if (decision.Allowed && decision.State == FeatureState.ExactVerified)
                    {
                        expectedGroups.Add(feature);
                        continue;
                    }
                    // This standalone host runs on the desktop CLR, which cannot load
                    // netstandard 2.1 local types such as Queue<PlanetData> referenced
                    // by ModelingPlanetCoroutine. The Unity Mono/IL2CPP runtime can; the
                    // main .NET validation host covers that group's real installation.
                    if ((feature == FeatureId.ModelingAdvance ||
                         (feature == FeatureId.GalaxySaveLock &&
                          decision.Checkpoint.Contains("PlanetModelingManager::PlanetScanThreadMain"))) &&
                        decision.State == FeatureState.Mismatch &&
                        (decision.Reason.Contains("netstandard") || decision.Reason.Contains("TypeLoadException")))
                    {
                        Console.WriteLine("SKIP desktop CLR netstandard2.1 " + feature + " fingerprint: " + decision.Checkpoint);
                        continue;
                    }
                    throw new InvalidOperationException("Exact audited profile did not verify " + feature +
                        ": " + decision.State + " / " + decision.Reason);
                }
                if (expectedGroups.Count < 6)
                    throw new InvalidOperationException("Too few exact audited profile groups verified: " + expectedGroups.Count);
                FeatureDecision central = evaluation.Get(FeatureId.CentralMultiStarPhysics);
                if (!central.Allowed)
                    throw new InvalidOperationException("Exact audited central profile did not verify: " + central.Reason);

                if (expectedGroups.Contains(FeatureId.GalaxySaveLock)) CheckGalaxySaveLock();
                OptionalPatchGroups.ResetForTests();
                OptionalPatchGroups.EnsureInstalled(evaluation, requirePluginActive: false);
                if (!expectedGroups.Contains(FeatureId.GalaxySaveLock) && OptionalPatchGroups.IsAvailable(FeatureId.GalaxySaveLock))
                    throw new InvalidOperationException("Unreadable scan profile must stay native.");
                foreach (FeatureId feature in expectedGroups)
                {
                    PatchGroupState state = OptionalPatchGroups.State(feature);
                    if (state == null || !state.Installed || !state.Available || !string.IsNullOrEmpty(state.FailureReason))
                        throw new InvalidOperationException("Optional group did not install cleanly: " + feature +
                            " / " + state?.FailureReason);
                    Console.WriteLine("TW_RELEASE_GROUP feature=" + feature + " patches=" + state.PatchedMethods +
                        " matches=" + state.Matches + " rewrites=" + state.Rewrites);
                }
                int patchesBefore = FeatureOwnerPatchCount();
                OptionalPatchGroups.EnsureInstalled(evaluation, requirePluginActive: false);
                if (FeatureOwnerPatchCount() != patchesBefore)
                    throw new InvalidOperationException("Second EnsureInstalled duplicated optional patches.");
                OptionalPatchGroups.RevalidateBeforeLoad();
                foreach (FeatureId feature in expectedGroups)
                {
                    PatchGroupState revalidated = OptionalPatchGroups.State(feature);
                    if (revalidated == null || !revalidated.Installed)
                        throw new InvalidOperationException("Own production patch disabled by load revalidation: " +
                            feature + " / " + revalidated?.FailureReason);
                }

                // An external owner added after installation is caught by the same
                // world-entry revalidation used by new game and load.
                var late = new Harmony("foreign.review.updateNeeds");
                late.Patch(AccessTools.DeclaredMethod(typeof(AssemblerComponent), "UpdateNeeds", Type.EmptyTypes),
                    postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(LoadingPerformanceTests),
                        nameof(NoOpPostfix))));
                OptionalPatchGroups.RevalidateBeforeLoad();
                PatchGroupState smelt = OptionalPatchGroups.State(FeatureId.SingleInputSmelt);
                if (smelt == null || smelt.Installed || smelt.FailureReason == null ||
                    !smelt.FailureReason.Contains("patch"))
                    throw new InvalidOperationException("Late UpdateNeeds owner did not disable only smelting: " +
                        smelt?.FailureReason);
                foreach (FeatureId feature in expectedGroups.Where(f => f != FeatureId.SingleInputSmelt))
                {
                    PatchGroupState other = OptionalPatchGroups.State(feature);
                    if (other == null || !other.Installed)
                        throw new InvalidOperationException("Unrelated group disabled by smelting conflict: " + feature);
                }
                late.UnpatchSelf();

                // The companion hot path (InternalUpdate) also disables only the
                // smelting group before production starts.
                if (!OptionalPatchGroups.UninstallAll())
                    throw new InvalidOperationException("Could not reset before the InternalUpdate conflict fixture.");
                OptionalPatchGroups.ResetForTests();
                OptionalPatchGroups.EnsureInstalled(evaluation, requirePluginActive: false);
                var lateUpdate = new Harmony("foreign.review.internalUpdate");
                lateUpdate.Patch(AccessTools.DeclaredMethod(typeof(AssemblerComponent), "InternalUpdate",
                    new[] { typeof(float), typeof(int[]), typeof(int[]) }),
                    postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(LoadingPerformanceTests),
                        nameof(NoOpPostfix))));
                OptionalPatchGroups.RevalidateBeforeLoad();
                PatchGroupState smeltUpdate = OptionalPatchGroups.State(FeatureId.SingleInputSmelt);
                if (smeltUpdate == null || smeltUpdate.Installed || smeltUpdate.FailureReason == null ||
                    !smeltUpdate.FailureReason.Contains("patch"))
                    throw new InvalidOperationException("Late InternalUpdate owner did not disable only smelting: " +
                        smeltUpdate?.FailureReason);
                foreach (FeatureId feature in expectedGroups.Where(f => f != FeatureId.SingleInputSmelt))
                {
                    PatchGroupState other = OptionalPatchGroups.State(feature);
                    if (other == null || !other.Installed)
                        throw new InvalidOperationException("Unrelated group disabled by InternalUpdate conflict: " + feature);
                }
                lateUpdate.UnpatchSelf();

                if (identity.AssemblyBuild == GameBuildIdentity.ExpectedGameBuild)
                {
                    if (!OptionalPatchGroups.UninstallAll()) throw new InvalidOperationException("Unable to reset for split test");
                    OptionalPatchGroups.ResetForTests();
                    OptionalPatchGroups.EnsureInstalled(evaluation, requirePluginActive: false);
                    if (!ProductionSteps.PlainCompletionEnabled) throw new InvalidOperationException("Split dependency missing");
                    var split = AccessTools.DeclaredMethod(typeof(AssemblerComponent), "split_inc_level");
                    var owner = new Harmony("foreign.test.split");
                    try
                    {
                        owner.Patch(split, postfix: new HarmonyMethod(typeof(LoadingPerformanceTests), nameof(NoOpPostfix)));
                        OptionalPatchGroups.RevalidateBeforeLoad();
                        if (ProductionSteps.PlainCompletionEnabled || !OptionalPatchGroups.IsAvailable(FeatureId.SingleInputSmelt))
                            throw new InvalidOperationException("Foreign split must revert only the completion path");
                        Console.WriteLine("PASS split owner retains native completion and the normal smelt path");
                    }
                    finally { owner.UnpatchSelf(); }
                }
                PowerConflicts(evaluation, expectedGroups);
                bool cleaned = OptionalPatchGroups.UninstallAll();
                if (!cleaned || AnyFeaturePatch())
                    throw new InvalidOperationException("Optional group cleanup could not be verified: cleaned=" +
                        cleaned + " residual=" + OptionalPatchGroups.ResidualPatchesBlockWorlds +
                        " reason=" + OptionalPatchGroups.ResidualReason +
                        " anyPatch=" + AnyFeaturePatch());

                Console.WriteLine("PASS release DLL optional groups install, verify counts, stay idempotent and uninstall cleanly");
                CompatibilityReleaseChecks.Run();
            }
            finally
            {
                try { OptionalPatchGroups.UninstallAll(); }
                catch { }
                OptionalPatchGroups.ResetForTests();
                TitanWorldsPlugin.Identity = previous;
            }
        }

        private sealed class SaveStream : MemoryStream
        {
            internal bool LockedAtStart;
            internal bool FailWrite;
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (Position == 0) LockedAtStart = System.Threading.Monitor.IsEntered(PlanetModelingManager.planetProcessingLock);
                if (FailWrite && Position >= 8) throw new IOException("fixture interrupted export");
                base.Write(buffer, offset, count);
            }
        }

        // The desktop CLR cannot decode every queue local in the two worker
        // methods. Exercise the actual Harmony patch separately from detection;
        // the runtime profile itself must still fail closed on this host.
        private static void CheckGalaxySaveLock()
        {
            const FeatureId feature = FeatureId.GalaxySaveLock;
            void Require(bool value, string message)
            {
                if (!value) throw new InvalidOperationException("GalaxySaveLock: " + message);
            }
            var galaxy = new GalaxyData();
            var star = new StarData { galaxy = galaxy, id = 1, planetCount = 3 };
            galaxy.starCount = 1;
            galaxy.stars = new[] { star };
            star.planets = Enumerable.Range(1, 3).Select(n => new PlanetData
            {
                id = 100 + n, galaxy = galaxy, star = star, scanned = n != 2, vegeCollectionActive = n == 1,
                birthPoint = new UnityEngine.Vector3(1, 2, 3), veinGroups = new VeinGroup[2]
            }).ToArray();
            var contract = new TitanWorlds.Models.P2Contract();
            var tx = new TitanWorlds.Persistence.SaveTransaction { Contract = contract, Prepared = true, IsCustom = true };
            var plan = (PatchGroupPlan)typeof(OptionalPatchGroups).GetMethod("BuildProductionPlanCore",
                BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { feature });
            bool busy = PlanetModelingManager.scanBusy;
            var outsider = new Harmony("test.scan.save.foreign");
            var export = AccessTools.DeclaredMethod(typeof(PlanetData), "ExportScannedData", new[] { typeof(BinaryWriter) });
            var target = AccessTools.DeclaredMethod(typeof(GalaxyData), "ExportRuntimeData", new[] { typeof(BinaryWriter) });
            Action<GalaxyData, BinaryWriter> invoke = null;
            byte[] Write(bool expected, bool fail = false)
            {
                using var stream = new SaveStream { FailWrite = fail };
                using var writer = new BinaryWriter(stream);
                try
                {
                    invoke(galaxy, writer);
                    Require(!fail, "lost exception");
                }
                catch (IOException ex) when (fail && ex.Message == "fixture interrupted export") { }
                Require(expected == stream.LockedAtStart, "wrong gate state on first write, expected=" + expected +
                    " active=" + WorldFeatureState.IsActive(feature) + " eligible=" +
                    GalaxySaveLock.Eligible(WorldFeatureState.Published, galaxy, writer) +
                    " triggered=" + WorldFeatureState.Triggered(feature) + " length=" + stream.Length +
                    " busy=" + PlanetModelingManager.scanBusy);
                Require(!System.Threading.Monitor.IsEntered(PlanetModelingManager.planetProcessingLock), "gate leaked");
                return stream.ToArray();
            }
            OptionalPatchGroups.ResetForTests();
            try
            {
                PlanetModelingManager.scanBusy = true;
                byte[] original;
                using (var unpatched = new MemoryStream())
                using (var writer = new BinaryWriter(unpatched))
                {
                    galaxy.ExportRuntimeData(writer);
                    original = unpatched.ToArray();
                }
                Require(original.Length > 40, "scanned data was not serialized");
                PatchGroupState group = OptionalPatchGroups.InstallPlan(plan);
                Require(group.Available && group.PatchedMethods == 1, "install " + group.FailureReason);
                Require(ReferenceEquals(group, OptionalPatchGroups.InstallPlan(plan)), "duplicate installation");
                // A pre-JITted caller can keep the original entry point in the
                // embedded host. Exercise Harmony's actual replacement here;
                // Player evidence must additionally show a native save trigger.
                MethodInfo body = group.Harmony.Patch(target);
                invoke = (Action<GalaxyData, BinaryWriter>)body.CreateDelegate(typeof(Action<GalaxyData, BinaryWriter>));
                WorldFeatureState.Publish(galaxy, contract);
                Write(false);
                GalaxySaveLock.Begin(tx);
                Require(original.SequenceEqual(Write(true)), "native bytes changed");
                Require(WorldFeatureState.Triggered(feature), "missing trigger");
                Write(true, true);
                bool acquired = false;
                var reader = new System.Threading.Thread(() =>
                {
                    object gate = PlanetModelingManager.planetProcessingLock;
                    acquired = System.Threading.Monitor.TryEnter(gate, 1000);
                    if (acquired) System.Threading.Monitor.Exit(gate);
                });
                reader.Start();
                Require(reader.Join(2000) && acquired, "scan thread blocked after writer exception");
                PlanetModelingManager.scanBusy = false;
                Write(false);
                PlanetModelingManager.scanBusy = true;
                WorldFeatureState.Publish(null, null);
                Write(false);
                WorldFeatureState.Publish(new GalaxyData(), contract);
                Write(false);
                WorldFeatureState.Publish(galaxy, new TitanWorlds.Models.P2Contract());
                Write(false);
                WorldFeatureState.Publish(galaxy, contract);
                Require(original.SequenceEqual(Write(true)), "retry changed native bytes");
                outsider.Patch(export, postfix: new HarmonyMethod(typeof(LoadingPerformanceTests), nameof(NoOpPostfix)));
                Write(false);
                Require(OptionalPatchGroups.UninstallAll(), "cleanup");
                OptionalPatchGroups.ResetForTests();
                Require(!OptionalPatchGroups.InstallPlan(plan).Available, "accepted pre-existing export hook");
                Console.WriteLine("PASS GalaxySaveLock native bytes, scope, release on exception, retry, early and late conflict");
            }
            finally
            {
                GalaxySaveLock.End(tx);
                WorldFeatureState.Publish(null, null);
                outsider.UnpatchSelf();
                OptionalPatchGroups.UninstallAll();
                OptionalPatchGroups.ResetForTests();
                PlanetModelingManager.scanBusy = busy;
            }
        }

        private static int powerCalls;
        private static void PowerPostfix() => powerCalls++;

        private static void PowerConflicts(CompatibilityEvaluation evaluation, List<FeatureId> expected)
        {
            void Require(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException(message);
            }
            foreach (MethodInfo target in new[]
            {
                AccessTools.DeclaredMethod(typeof(AssemblerComponent), "SetPCState", new[] { typeof(PowerConsumerComponent[]) }),
                AccessTools.DeclaredMethod(typeof(PowerConsumerComponent), "SetRequiredEnergy", new[] { typeof(bool), typeof(int) })
            })
            foreach (bool before in new[] { true, false })
            {
                Require(OptionalPatchGroups.UninstallAll(), "clean power fixture");
                OptionalPatchGroups.ResetForTests();
                var foreign = new Harmony("foreign.review.power");
                try
                {
                    if (!before)
                    {
                        OptionalPatchGroups.EnsureInstalled(evaluation, requirePluginActive: false);
                        Require(OptionalPatchGroups.IsAvailable(FeatureId.SingleInputSmelt), "control installed");
                    }
                    var body = foreign.Patch(target, postfix: new HarmonyMethod(
                        AccessTools.DeclaredMethod(typeof(LoadingPerformanceTests), nameof(PowerPostfix))));
                    if (before) OptionalPatchGroups.EnsureInstalled(evaluation, requirePluginActive: false);
                    OptionalPatchGroups.RevalidateBeforeLoad();
                    var state = OptionalPatchGroups.State(FeatureId.SingleInputSmelt);
                    Require(state != null && !state.Installed && !state.Available &&
                        state.FailureReason != null && state.FailureReason.Contains("patch"),
                        "power owner must block smelting: " + target + " before=" + before);
                    foreach (var feature in expected.Where(x => x != FeatureId.SingleInputSmelt))
                        Require(OptionalPatchGroups.IsAvailable(feature), "unrelated group lost: " + feature);
                    Require(Harmony.GetPatchInfo(target).Owners.Contains(foreign.Id), "external owner preserved");
                    // Explicitly invoke Harmony's body: desktop CLR can inline either native method.
                    var pool = new PowerConsumerComponent[1];
                    powerCalls = 0;
                    if (target.DeclaringType == typeof(AssemblerComponent))
                        body.Invoke(null, new object[] { new AssemblerComponent { pcId = 0 }, pool });
                    else
                        body.Invoke(null, new object[] { pool[0], true, 1000 });
                    Require(powerCalls == 1, "external power postfix is callable");
                    Console.WriteLine("PASS power fallback " + target.Name + " before=" + before);
                }
                finally { foreign.UnpatchSelf(); }
            }
        }

        private static void NoOpPostfix() { }

        private static BuildIdentity CurrentAuditedIdentity(Assembly game)
        {
            string sha;
            using (var stream = File.OpenRead(game.Location))
            using (var sha256 = SHA256.Create())
                sha = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "");
            string mvid = game.ManifestModule.ModuleVersionId.ToString();
            bool baseline = string.Equals(sha, GameBuildIdentity.PreviousAssemblySha256, StringComparison.OrdinalIgnoreCase) &&
                game.ManifestModule.ModuleVersionId == Guid.Parse(GameBuildIdentity.PreviousAssemblyMvid);
            if (!baseline && !(string.Equals(sha, GameBuildIdentity.ExpectedAssemblySha256, StringComparison.OrdinalIgnoreCase) &&
                game.ManifestModule.ModuleVersionId == Guid.Parse(GameBuildIdentity.ExpectedAssemblyMvid)))
                throw new InvalidOperationException("Unaudited DSP assembly " + sha + " / " + mvid);
            int build = baseline ? 29151 : 29659;
            return new BuildIdentity
            {
                StaticVerified = true,
                AssemblySha256 = sha,
                AssemblyMvid = mvid,
                UnityVersion = GameBuildIdentity.ExpectedUnityVersion,
                GameVersion = "0.10.35." + build,
                GameBuild = build,
                ExactAssemblyMatched = true,
                ExactGameVersionMatched = true,
                AssemblyBuild = build,
                GameVersionVerified = true,
                KnownSha = true,
                KnownMvid = true,
                Classification = IdentityClassification.ExactTested
            };
        }

        private static bool AnyFeaturePatch()
        {
            foreach (MethodBase method in Harmony.GetAllPatchedMethods())
            {
                Patches info = Harmony.GetPatchInfo(method);
                if (info == null) continue;
                foreach (string owner in info.Owners)
                    if (owner.StartsWith("net.titanworlds.plugin.feature.", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static int FeatureOwnerPatchCount()
        {
            int count = 0;
            foreach (MethodBase method in Harmony.GetAllPatchedMethods())
            {
                Patches info = Harmony.GetPatchInfo(method);
                if (info == null) continue;
                count += info.Prefixes.Count(p => p.owner.StartsWith("net.titanworlds.plugin.feature.", StringComparison.Ordinal));
                count += info.Postfixes.Count(p => p.owner.StartsWith("net.titanworlds.plugin.feature.", StringComparison.Ordinal));
                count += info.Transpilers.Count(p => p.owner.StartsWith("net.titanworlds.plugin.feature.", StringComparison.Ordinal));
                count += info.Finalizers.Count(p => p.owner.StartsWith("net.titanworlds.plugin.feature.", StringComparison.Ordinal));
            }
            return count;
        }

        private static void Transforms()
        {
            void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            CodeInstruction[] Apply(Type game, string original, Type patch, string name)
            {
                var body = PatchProcessor.GetOriginalInstructions(game.GetMethod(original, flags));
                var thunk = patch.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
                var generator = new DynamicMethod("test", typeof(void), Type.EmptyTypes).GetILGenerator();
                object[] args = thunk.GetParameters().Length == 1 ? new object[] { body } :
                    name == "Combine" ? new object[] { body, game.GetMethod(original, flags) } : new object[] { body, generator };
                try { return ((IEnumerable<CodeInstruction>)thunk.Invoke(null, args)).ToArray(); }
                catch (TargetInvocationException e) { throw new InvalidOperationException(name + ": " + e.InnerException); }
            }
            int Calls(CodeInstruction[] code, string name) =>
                code.Count(i => i.operand is MethodInfo method && method.Name == name);
            foreach (var target in new[] { (typeof(GameLogic), "_assembler_parallel"), (typeof(FactorySystem), "GameTick") })
            {
                var code = Apply(target.Item1, target.Item2, typeof(ProductionSteps), "Combine");
                Require(code.Count(i => i.operand is MethodInfo m && m.DeclaringType == typeof(ProductionSteps)
                    && m.Name == "Tick") == 2, "both simulation branches " + target.Item2);
                Require(code.Count(i => i.operand is MethodInfo m && m.DeclaringType == typeof(ProductionSteps)
                    && m.Name == "SetPCState") == (target.Item1 == typeof(GameLogic) ? 1 : 2),
                    "power update count " + target.Item2);
                Require(code.Count(i => i.operand is MethodInfo m && m.DeclaringType == typeof(ProductionSteps)
                    && m.Name == "StoreNeeds") == 2, "redundant needs reference stores guarded " + target.Item2);
            }
            var goal = Apply(typeof(GD_ProliferatorIncEffect), "Determine", typeof(ProductionSteps), "ReadInPlace");
            Require(goal.Any(i => Equals(i.operand, typeof(AssemblerComponent)) &&
                i.opcode == OpCodes.Ldelema), "goal reads by reference");
            var map = Apply(typeof(MiniBlockContainer), "Draw", typeof(FactoryUploads), "Map");
            Require(Calls(map, "UploadMap") == 1 && Calls(map, "SetData") == 1, "only the map payload is cached");
            var display = Apply(typeof(PlanetFactory), "CreateEntityDisplayComponents", typeof(DenseFactoryPerformance), "BatchDisplay");
            Require(Calls(display, "UploadImmediately") == 1 && Calls(display, "AddModel") == 1, "model creation preserved");
        }

        private static int Calls(MethodDefinition method, string name) =>
            method.Body.Instructions.Count(i => i.Operand is MethodReference call && call.Name == name);
    }
}
#endif
