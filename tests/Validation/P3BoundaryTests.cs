using System;
using System.Collections;
using System.IO;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;

namespace TitanWorlds.ValidationTests
{
    internal static class P3BoundaryTests
    {
        internal static void Register(Action<string, Action> run)
        {
            FastProbeTests.Register(run);
            run("p3 goal handoff guards repeat dispatch and restores the original reference", GoalHandoff);
            run("world contracts follow the published galaxy across previews, failed foreign games and vanilla starts", P5DysonUiTests.WithReferences(PreviewContract));
            run("the save prefix refuses new and existing slots when the active expanded marker is removed", P5DysonUiTests.WithReferences(RefuseMismatchedSave));
            run("nested load scopes restore the outer path and legacy import state", P5DysonUiTests.WithReferences(NestedLoadScopes));
            run("only native assignments to GameData.galaxy receive generation ownership", P5DysonUiTests.WithReferences(GenerationCallSites));
            run("p3 timing records are invariant and distinguish missing frame samples", PreviewTimingRecord);
            run("p3 exact DSP GameDesc copy freezes native generation fields", () =>
            {
                string managed = AppContext.GetData("TitanWorlds.Validation.ManagedDirectory") as string;
                if (string.IsNullOrEmpty(managed) || !Directory.Exists(managed))
                    throw new InvalidOperationException("Pass -p:GameCopy=<path-to-dsp-copy> when building ValidationTests.");
                string path = Path.Combine(managed, "Assembly-CSharp.dll");
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
                var build = AuditedDspBuild.Require(assembly.ManifestModule);
                Assert(SaveMetadataStore.HashFile(path).Equals(build.Sha256, StringComparison.OrdinalIgnoreCase),
                    "configured and loaded DSP reference assemblies must match");
                DescriptorCopy();
            });
            foreach (bool peace in new[] { false, true })
            foreach (bool damageEnv in new[] { false, true })
            foreach (bool envDamage in new[] { false, true })
                run($"environment preview and save round-trip: peace={peace}, damageEnv={damageEnv}, envDamage={envDamage}",
                    P5DysonUiTests.WithReferences(() => EnvironmentOptions(peace, damageEnv, envDamage)));
        }

        private static void GoalHandoff()
        {
            var original = new object();
            var frozen = new object();
            var unrelated = new object();
            var canceled = new GoalDescriptorHandoff<object>(original, frozen);
            Assert(!canceled.Dispatched && ReferenceEquals(canceled.Restore(frozen), original), "cancel restores exact original");
            Assert(ReferenceEquals(canceled.Restore(unrelated), unrelated), "restore preserves an independently changed descriptor");
            Assert(!canceled.TryDispatch(unrelated), "unrelated descriptor cannot dispatch");
            var accepted = new GoalDescriptorHandoff<object>(original, frozen);
            Assert(accepted.TryDispatch(frozen) && !accepted.TryDispatch(frozen), "only one callback is allowed");
            accepted.DispatchFailed();
            Assert(accepted.TryDispatch(frozen), "a failed dispatch can be retried");
            Assert(ReferenceEquals(accepted.Restore(frozen), original) && ReferenceEquals(accepted.Descriptor, frozen) &&
                accepted.Dispatched, "a delayed accepted dispatch retains the same frozen descriptor after goal close");
        }

        private static void PreviewContract()
        {
            var real = new GalaxyData();
            var scratch = new GalaxyData();
            var active = new P2Contract();
            P2Contract previous = P2Runtime.CurrentContract;
            GameData originalData = GameMain.data;
            try
            {
                P2Runtime.RegisterWorld(real, active);
                P2Runtime.PublishWorld(real);
                var ownedDescriptor = new object();
                int token = GenerationContext.Push(GenerationContext.NewGame, ownedDescriptor);
                try
                {
                    Assert(GenerationContext.TakeForGeneration(new object()) == GenerationContext.Vanilla &&
                        GenerationContext.TakeForGeneration(ownedDescriptor) == GenerationContext.NewGame &&
                        GenerationContext.TakeForGeneration(ownedDescriptor) == GenerationContext.Vanilla,
                        "an active generation token is consumed once and only by its own descriptor");
                }
                finally { GenerationContext.Pop(token); }
                GameMain.data = new GameData { galaxy = real };
                var temporary = new GameData { galaxy = scratch };
                NewGameContextPatch.Prefix(temporary, out var failed);
                Assert(GenerationContext.Current == GenerationContext.Vanilla, "an outer NewGame callback is unowned");
                NewGameContextPatch.Finalizer(temporary, null, false, null, failed);
                LoadContextPatch.Prefix(temporary, out var imported);
                LoadContextPatch.Finalizer(new InvalidOperationException(), imported);
                P2Runtime.BuildingContract = new P2Contract();
                P2Runtime.ResetPerGeneration();
                Assert(P2Runtime.BuildingContract == null && ReferenceEquals(P2Runtime.CurrentContract, active),
                    "preview cleanup and failed foreign operations retain the active world");
                Assert(ReferenceEquals(P2Runtime.ContractFor(real), active) && P2Runtime.ContractFor(scratch) == null,
                    "only the real galaxy owns this contract");
                var descriptor = new GameDesc { galaxyAlgo = 20200403 };
                Assert(!SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, P2Runtime.ContractFor(real), false) &&
                    !SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, null, true) &&
                    SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, P2Runtime.ContractFor(scratch), false),
                    "lost expanded and virtual-anchor markers block writes, while a real vanilla galaxy can overwrite an old slot");
                descriptor.galaxyAlgo = P2Contract.CustomGalaxyAlgorithm;
                Assert(SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, active, false) &&
                    !SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, null, true), "expanded marker ownership");
                descriptor.galaxyAlgo = VirtualAnchorContract.CustomGalaxyAlgorithm;
                Assert(SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, null, true) &&
                    !SaveMetadataPatch.MarkerMatchesRegisteredWorld(descriptor, active, false), "virtual anchor marker ownership");
                P2Runtime.PublishWorld(scratch);
                Assert(P2Runtime.CurrentContract == null && ReferenceEquals(P2Runtime.ContractFor(real), active),
                    "a vanilla game cannot inherit another galaxy's contract");
            }
            finally
            {
                P2Runtime.UnregisterWorld(real);
                P2Runtime.UnregisterWorld(scratch);
                GameMain.data = originalData;
                P2Runtime.CurrentContract = previous;
            }
        }

        private static void RefuseMismatchedSave()
        {
            var galaxy = new GalaxyData();
            var descriptor = new GameDesc { galaxyAlgo = P2Contract.CustomGalaxyAlgorithm };
            var data = new GameData { galaxy = galaxy, gameDesc = descriptor };
            var pathField = typeof(GameConfig).GetField("gameSavePath",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (pathField == null) throw new MissingFieldException(nameof(GameConfig), "gameSavePath");
            object previousPath = pathField.GetValue(null);
            GameData previousData = GameMain.data;
            string directory = Path.Combine(Path.GetTempPath(), "tw-marker-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                pathField.SetValue(null, directory + Path.DirectorySeparatorChar);
                GameMain.data = data;
                P2Runtime.RegisterWorld(galaxy, new P2Contract());
                descriptor.galaxyAlgo = 20200403;
                string existing = Path.Combine(directory, "existing.dsv");
                string sidecar = SaveMetadataStore.SidecarPath(existing);
                string fresh = Path.Combine(directory, "fresh.dsv");
                Assert(Path.GetFullPath(GameSave.SavePath("existing")) == existing &&
                    Path.GetFullPath(GameSave.SavePath("fresh")) == fresh, "native slot names resolve inside the scratch directory");
                File.WriteAllText(existing, "old main");
                File.WriteAllText(sidecar, "old sidecar");
                foreach (string name in new[] { "fresh", "existing" })
                    Assert(!SaveMetadataPatch.Prefix(name, out var transaction) && transaction == null,
                        "the changed marker must stop the native write before starting a transaction: " + name);
                Assert(!File.Exists(fresh) && !File.Exists(SaveMetadataStore.SidecarPath(fresh)) &&
                    File.ReadAllText(existing) == "old main" && File.ReadAllText(sidecar) == "old sidecar" &&
                    Directory.GetFileSystemEntries(directory).Length == 2, "both prior files and the unused slot are intact");
            }
            finally
            {
                P2Runtime.UnregisterWorld(galaxy);
                GameMain.data = previousData;
                pathField.SetValue(null, previousPath);
                Directory.Delete(directory, true);
            }
        }

        private static void NestedLoadScopes()
        {
            var fixture = GalacticCentralContractTests.Generate(12345678, 20, 3);
            GameData previous = GameMain.data;
            var owner = new GameData { galaxy = fixture.Galaxy };
            var innerGalaxy = new GalaxyData();
            var innerWorld = new P2Contract();
            var temporary = new GameData();
            P2Runtime.PublishWorld(null);
            var outer = P2Runtime.PushLoadScope("A.dsv");
            try
            {
                P2Runtime.RegisterWorld(fixture.Galaxy, fixture.World);
                P2Runtime.RegisterWorld(innerGalaxy, innerWorld);
                var inner = P2Runtime.PushLoadScope("B.dsv");
                P2Runtime.PublishWorld(innerGalaxy);
                P2Runtime.PopLoadScope(outer);
                Assert(P2Runtime.LoadSavePath == "B.dsv" && ReferenceEquals(P2Runtime.CurrentContract, innerWorld),
                    "an out-of-order finalizer leaves the inner load active");
                P2Runtime.PopLoadScope(inner);
                Assert(P2Runtime.CurrentContract == null && !P2Runtime.ImportingLegacyBuildPlane,
                    "an outer import that has not published a galaxy does not inherit the inner world");

                GameMain.data = owner;
                outer.LegacyBuildPlane = fixture.World;
                P2Runtime.PublishWorld(owner.galaxy);
                Assert(CentralMultiStarRuntime.TryGet(owner.galaxy.stars[0], out var host), "outer simulation host is registered");
                foreach (bool failAfterAssignment in new[] { false, true })
                {
                    GameMain.data = temporary;
                    temporary.galaxy = null;
                    inner = P2Runtime.PushLoadScope("B.dsv");
                    try
                    {
                        LoadContextPatch.Prefix(temporary, out var entry);
                        temporary.galaxy = innerGalaxy;
                        P2Runtime.PublishWorld(innerGalaxy);
                        Assert(!P2Runtime.ImportingLegacyBuildPlane && CentralMultiStarRuntime.SimulationSystems(owner.galaxy) == null,
                            "inner load has its own contract and simulation publication");
                        LoadContextPatch.Finalizer(failAfterAssignment ? new InvalidDataException() : null, entry);
                    }
                    finally { P2Runtime.PopLoadScope(inner); GameMain.data = owner; }
                    Assert(P2Runtime.LoadSavePath == "A.dsv" && P2Runtime.ImportingLegacyBuildPlane &&
                        ReferenceEquals(P2Runtime.CurrentContract, fixture.World) &&
                        ReferenceEquals(CentralMultiStarRuntime.SimulationSystems(owner.galaxy)?[0], host),
                        "outer factory migration and host publication survive a successful or failed nested import");
                }
                P2Runtime.PopLoadScope(outer);
                Assert(P2Runtime.LoadSavePath == null && !P2Runtime.ImportingLegacyBuildPlane &&
                    ReferenceEquals(P2Runtime.CurrentContract, fixture.World) &&
                    ReferenceEquals(CentralMultiStarRuntime.SimulationSystems(owner.galaxy)?[0], host),
                    "a successful top-level import retains its active world");

                var retiring = P2Runtime.PushLoadScope("retiring.dsv");
                try
                {
                    inner = P2Runtime.PushLoadScope("B.dsv");
                    try
                    {
                        P2Runtime.PublishWorld(null);
                        P2Runtime.UnregisterWorld(owner.galaxy);
                    }
                    finally { P2Runtime.PopLoadScope(inner); }
                    Assert(P2Runtime.CurrentContract == null && CentralMultiStarRuntime.SimulationSystems(owner.galaxy) == null,
                        "a freed outer galaxy cannot be republished when an inner load exits");
                }
                finally { P2Runtime.PopLoadScope(retiring); }
            }
            finally
            {
                P2Runtime.PopLoadScope(outer);
                P2Runtime.UnregisterWorld(innerGalaxy);
                P2Runtime.UnregisterWorld(fixture.Galaxy);
                CentralMultiStarRuntime.Unregister(fixture.Galaxy);
                GameMain.data = previous;
                P2Runtime.PublishWorld(previous?.galaxy);
            }
        }

        private static void GenerationCallSites()
        {
            foreach (var method in new[] { typeof(GameData).GetMethod(nameof(GameData.NewGame), new[] { typeof(GameDesc) }),
                typeof(GameData).GetMethod(nameof(GameData.Import), new[] { typeof(BinaryReader) }) })
            {
                var original = P5DysonUiTests.OriginalInstructions(method);
                var generator = new DynamicMethod("NativeOwnership", typeof(void), Type.EmptyTypes).GetILGenerator();
                IList patched = BindCreation(original, method, generator);
                int ownedCalls = 0, publications = 0;
                foreach (object code in patched)
                {
                    var target = code.GetType().GetField("operand").GetValue(code) as MethodInfo;
                    if (target?.DeclaringType != typeof(ActiveGalaxyGeneration)) continue;
                    if (target.Name == "AfterAssignment") publications++;
                    else ownedCalls++;
                }
                Assert(ownedCalls == 1 && publications == 1, "each audited entry has a creation and a committed field assignment");
                ExerciseAssignments(method);
            }
            var withoutOwnedStore = typeof(P3BoundaryTests).GetMethod(nameof(ScratchOnlyFixture), BindingFlags.NonPublic | BindingFlags.Static);
            try
            {
                BindCreation(P5DysonUiTests.OriginalInstructions(withoutOwnedStore),
                    typeof(GameData).GetMethod(nameof(GameData.NewGame), new[] { typeof(GameDesc) }),
                    new DynamicMethod("RefuseUnowned", typeof(void), Type.EmptyTypes).GetILGenerator());
                throw new InvalidOperationException("The unrelated scratch assignment was accepted as the native creation.");
            }
            catch (TargetInvocationException failure) when (failure.InnerException is InvalidOperationException invalid &&
                invalid.Message.Contains("no verified native galaxy creation")) { }
        }

        private static IList BindCreation(IList code, MethodInfo target, ILGenerator il) =>
            (IList)typeof(ActiveGalaxyGeneration).GetMethod("BindNativeCreation", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { code, target, il });

        // Exercise the rewritten DSP stack shape with offline galaxy factories. Keep an extra
        // direct assignment to another GameData and an observer between native creation and store.
        private static void ExerciseAssignments(MethodInfo target)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var type = typeof(P3BoundaryTests);
            bool newGame = target.Name == nameof(GameData.NewGame);
            var fixture = type.GetMethod(newGame ? nameof(NewAssignmentFixture) : nameof(ImportAssignmentFixture), flags);
            var method = new DynamicMethod("RunOwnershipFixture", typeof(void),
                new[] { typeof(GameData), typeof(GameDesc), typeof(GameData), typeof(Func<GalaxyData, GalaxyData>) }, type, true);
            var il = method.GetILGenerator();
            foreach (object code in BindCreation(P5DysonUiTests.OriginalInstructions(fixture), target, il))
            {
                OpCode op = (OpCode)code.GetType().GetField("opcode").GetValue(code);
                object operand = code.GetType().GetField("operand").GetValue(code);
                if (operand is MethodInfo call)
                {
                    if (call.DeclaringType == typeof(UniverseGen)) call = type.GetMethod(nameof(ScratchGalaxy), flags);
                    else if (call.DeclaringType == typeof(ActiveGalaxyGeneration) && call.Name != "AfterAssignment")
                        call = type.GetMethod(nameof(OwnedGalaxy), flags);
                    il.Emit(op, call);
                }
                else if (operand is FieldInfo field) il.Emit(op, field);
                else if (operand is LocalBuilder local) il.Emit(op, local);
                else if (operand == null) il.Emit(op);
                else throw new InvalidOperationException("Unexpected fixture instruction " + op);
            }
            var run = (Action<GameData, GameDesc, GameData, Func<GalaxyData, GalaxyData>>)method.CreateDelegate(
                typeof(Action<GameData, GameDesc, GameData, Func<GalaxyData, GalaxyData>>));
            GameData previous = GameMain.data;
            var original = new GalaxyData();
            var before = new P2Contract();
            var replacement = new GalaxyData();
            var after = new P2Contract();
            var owner = new GameData { galaxy = original, gameDesc = new GameDesc() };
            var scratch = new GameData();
            try
            {
                GameMain.data = owner;
                P2Runtime.RegisterWorld(original, before);
                P2Runtime.RegisterWorld(replacement, after);
                P2Runtime.PublishWorld(original);
                bool observerThrew = false;
                try { run(owner, owner.gameDesc, scratch, _ => throw new InvalidDataException()); }
                catch (InvalidDataException) { observerThrew = true; }
                Assert(observerThrew && ReferenceEquals(owner.galaxy, original) && ReferenceEquals(P2Runtime.CurrentContract, before),
                    "an observer exception cannot publish the unassigned result or scratch world");
                run(owner, owner.gameDesc, scratch, generated =>
                {
                    Assert(scratch.galaxy.birthStarId == 1 && generated.birthStarId == 2 &&
                        ReferenceEquals(P2Runtime.CurrentContract, before), "only the native receiver got the owned creation wrapper");
                    return replacement;
                });
                Assert(ReferenceEquals(owner.galaxy, replacement) && ReferenceEquals(P2Runtime.CurrentContract, after),
                    "publish the actual field value after the observing mod finishes");
                run(scratch, owner.gameDesc, new GameData(), _ => original);
                Assert(ReferenceEquals(P2Runtime.CurrentContract, after), "assigning a foreign entry's own field cannot replace the active galaxy");
            }
            finally
            {
                P2Runtime.UnregisterWorld(original);
                P2Runtime.UnregisterWorld(replacement);
                GameMain.data = previous;
                P2Runtime.PublishWorld(previous?.galaxy);
            }
        }

        private static void NewAssignmentFixture(GameData owner, GameDesc descriptor, GameData scratch, Func<GalaxyData, GalaxyData> observer)
        {
            scratch.galaxy = UniverseGen.CreateGalaxy(descriptor);
            ConsumeOtherQuery(owner, UniverseGen.CreateGalaxy(descriptor));
            owner.galaxy = Observe(UniverseGen.CreateGalaxy(descriptor), observer);
        }

        private static void ImportAssignmentFixture(GameData owner, GameDesc unused, GameData scratch, Func<GalaxyData, GalaxyData> observer)
        {
            scratch.galaxy = UniverseGen.CreateGalaxy(owner.gameDesc);
            ConsumeOtherQuery(owner, UniverseGen.CreateGalaxy(owner.gameDesc));
            owner.galaxy = Observe(UniverseGen.CreateGalaxy(owner.gameDesc), observer);
        }

        private static void ScratchOnlyFixture(GameData owner, GameDesc descriptor, GameData scratch)
        {
            ConsumeOtherQuery(owner, UniverseGen.CreateGalaxy(descriptor));
            scratch.galaxy = UniverseGen.CreateGalaxy(descriptor);
        }

        private static void ConsumeOtherQuery(GameData receiver, GalaxyData result) =>
            Assert(result.birthStarId == 1, "a query consumed by another method with the same receiver and descriptor is unowned");
        private static GalaxyData Observe(GalaxyData galaxy, Func<GalaxyData, GalaxyData> observer) => observer(galaxy);
        private static GalaxyData ScratchGalaxy(GameDesc descriptor) => new GalaxyData { birthStarId = 1 };
        private static GalaxyData OwnedGalaxy(GameDesc descriptor, GameData owner) => new GalaxyData { birthStarId = 2 };

        private static void PreviewTimingRecord()
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var sample = Preview.PreviewTimings.Measure(0, 2500, 2600, 21, 11, 6, 10, 2660, 10000);
                Assert(sample.ToLogFields() == "debounceMs=250.000 frameWaitMs=10.000 topologyMs=2.100 validationMs=1.100 " +
                    "displayModelMs=0.600 controlsMs=1.000 syncMs=6.000 totalMs=266.000 frameMs=unavailable",
                    "all timing fields use invariant decimal separators");
                Assert(sample.WithUnityFrame(18.25).ToLogFields().EndsWith("frameMs=18.250", StringComparison.Ordinal),
                    "frame samples are recorded separately from synchronous preview work");
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void DescriptorCopy()
        {
            var source = new GameDesc
            {
                galaxySeed = 13, starCount = 64, resourceMultiplier = 0.1f, starNameLCID = 2052,
                isPeaceMode = false, isSandboxMode = true, playerProto = 1, savedThemeIds = new[] { 1, 7 },
                goalLevel = EGoalLevel.Full
            };
            source.combatSettings.SetDefault();
            source.combatSettings.initialLevel = 3f;
            source.combatSettings.maxDensity = 2f;
            var settings = new NewGameSettings { Seed = 24681357, StarCount = 20 }.Freeze();
            GameDesc frozen = NewGameDescriptor.Freeze(source, settings, 20200403);
            source.savedThemeIds[0] = 9;
            source.combatSettings.initialLevel = 7f;
            source.starNameLCID = 0;
            source.resourceMultiplier = 1f;
            Assert(!ReferenceEquals(source, frozen) && frozen.galaxySeed == settings.Seed && frozen.starCount == settings.StarCount,
                "preview owns seed and star count independently of native settings");
            Assert(frozen.resourceMultiplier == 0.1f && frozen.starNameLCID == 2052 && frozen.isSandboxMode &&
                frozen.isCombatMode && frozen.playerProto == 1 && frozen.galaxyAlgo == 20200403,
                "native resources, naming, mode, player and algorithm retained");
            Assert(frozen.savedThemeIds[0] == 1 && frozen.combatSettings.initialLevel == 3f &&
                frozen.combatSettings.maxDensity == 2f && frozen.goalLevel != source.goalLevel,
                "native themes and combat settings are independent and goal remains for the picker");
            source.isPeaceMode = true;
            GameDesc peaceful = NewGameDescriptor.Freeze(source, settings, 20200403);
            Assert(peaceful.combatSettings.initialLevel == 0f && source.combatSettings.initialLevel == 7f,
                "peaceful normalization matches ApplySetting without mutating the source");
        }

        private static void EnvironmentOptions(bool peace, bool damageEnv, bool envDamage)
        {
            var module = typeof(GameDesc).Module;
            var build = AuditedDspBuild.Require(module);
            bool supported = build == AuditedDspBuild.Build29659;
            var outward = typeof(GameDesc).GetField("isDamageEnvMode");
            var inward = typeof(GameDesc).GetField("isEnvDamageMode");
            Assert((outward != null) == supported && (inward != null) == supported, "unexpected native environment flags");
            Assert(!NewGameDescriptor.EnvironmentDamage(null), "no environment damage without a descriptor");
            var original = new GameDesc
            {
                isPeaceMode = peace, savedThemeIds = new[] { 1, 2 }, resourceMultiplier = 1f,
                galaxySeed = 1234, starCount = 20
            };
            original.combatSettings.SetDefault();
            outward?.SetValue(original, damageEnv);
            inward?.SetValue(original, envDamage);

            void CheckFlags(GameDesc desc)
            {
                Assert(desc.isPeaceMode == peace && NewGameDescriptor.EnvironmentDamage(desc) == (supported && envDamage),
                    "the inbound damage switch must remain independent of combat and the outbound switch");
                if (supported)
                    Assert((bool)outward.GetValue(desc) == damageEnv && (bool)inward.GetValue(desc) == envDamage,
                        "native descriptor lost an environment option");
            }

            var setup = new GalaxySetupHooks.Setup();
            var settings = new NewGameSettings { Seed = 24681357, StarCount = 20 }.Freeze();
            void Preview()
            {
                GalaxySetupHooks.GeneratePreview(original, settings, setup, null, working =>
                {
                    CheckFlags(working);
                    var selection = GalaxySetupHooks.PanelPreviewFor(working, GenerationContext.Current);
                    selection.Preview = new GalaxySnapshot();
                    return new GalaxyData { stars = Array.Empty<StarData>() };
                });
                CheckFlags(setup.PreviewDescriptor);
                Assert(!setup.InvalidateEnvironmentPreview() && NewGameDescriptor.SameCombatSetup(setup.PreviewDescriptor, original),
                    "unchanged native settings must keep the preview authorized");
            }

            Preview();
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            setup.PreviewDescriptor.Export(writer);
            writer.Flush();
            stream.Position = 0;
            using var reader = new BinaryReader(stream);
            var restored = new GameDesc();
            restored.Import(reader);
            CheckFlags(restored);
            Assert(stream.Position == stream.Length, "native descriptor stream must be fully consumed");

            if (supported)
            {
                foreach (var field in new[] { outward, inward })
                {
                    bool value = (bool)field.GetValue(original);
                    field.SetValue(original, !value);
                    CheckFlags(setup.PreviewDescriptor);
                    Assert(!NewGameDescriptor.SameCombatSetup(setup.PreviewDescriptor, original),
                        "start must reject stale " + field.Name);
                    Assert(setup.InvalidateEnvironmentPreview() && setup.Previewed == null &&
                        setup.PreviewDescriptor == null && setup.PreviewSource == null && !setup.InvalidateEnvironmentPreview(),
                        "changing " + field.Name + " must invalidate exactly once");
                    field.SetValue(original, value);
                    Preview();
                }
            }
            setup.ForgetPreview();
            Assert(setup.PreviewSource == null, "clearing the preview released the native source");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
