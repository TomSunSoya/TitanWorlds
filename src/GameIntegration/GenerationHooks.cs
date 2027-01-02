using System;
using System.IO;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using TitanWorlds.Api;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Installs the verified DSP entry points using explicit method signatures.
    /// </summary>
    internal static class GenerationHooks
    {
        private static Harmony _harmony;

        internal static bool Install(out string error, out int installedPatchCount)
        {
            error = null;
            installedPatchCount = 0;
            if (_harmony != null)
            {
                error = "Titan Worlds integration is already installed.";
                return false;
            }
            var harmony = new Harmony(TitanWorldsPlugin.Guid);
            int count = 0;
            try
            {
                var galaxySelect = typeof(UIGalaxySelect);
                var hooks = typeof(GalaxySetupHooks);

                Patch(harmony, typeof(UniverseGen), "CreateGalaxy", new[] { typeof(GameDesc) },
                    prefix: PatchMethod(typeof(CreateGalaxyPatch), "Prefix"),
                    postfix: PatchMethod(typeof(CreateGalaxyPatch), "Postfix"),
                    transpiler: PatchMethod(typeof(CreateGalaxyPatch), nameof(CreateGalaxyPatch.PreserveDesignedBirthIds)),
                    finalizer: PatchMethod(typeof(CreateGalaxyPatch), "Finalizer"));
                ActiveGalaxyGeneration.Install(harmony);
                count += 3;

                count += GameMainTeardownPatch.Install(harmony);
                Patch(harmony, typeof(DSPGame), nameof(DSPGame.HandleMonoApplicationQuit), Type.EmptyTypes,
                    typeof(TitanWorldsPlugin), prefix: nameof(TitanWorldsPlugin.BeforeNativeQuit));
                count++;

                Patch(harmony, galaxySelect, "SetStarmapGalaxy", Type.EmptyTypes,
                    typeof(PreviewContextPatch), prefix: "Prefix", finalizer: "Finalizer");
                count++;

                Patch(harmony, galaxySelect, "_OnOpen", Type.EmptyTypes, hooks, postfix: "Open");
                Patch(harmony, galaxySelect, "_OnUpdate", Type.EmptyTypes, hooks, prefix: "Update");
                Patch(harmony, galaxySelect, "_OnLateUpdate", Type.EmptyTypes, hooks, prefix: "AllowStarmapUpdate");
                Patch(harmony, galaxySelect, "ApplySetting", Type.EmptyTypes,
                    typeof(LegacyGlobalProfileSelectionPatch), prefix: "AllowNativeStart");
                Patch(harmony, galaxySelect, nameof(UIGalaxySelect.OnDarkFogToggleValueChanged), new[] { typeof(bool) },
                    hooks, postfix: "DarkFogChanged");
                Patch(harmony, typeof(UICombatSettingsDF), nameof(UICombatSettingsDF.ApplySettings), Type.EmptyTypes,
                    hooks, postfix: "CombatParametersChanged");
                Patch(harmony, galaxySelect, "_OnClose", Type.EmptyTypes, hooks, prefix: "Close");
                Patch(harmony, galaxySelect, "_OnDestroy", Type.EmptyTypes, hooks, prefix: "Close");
                Patch(harmony, typeof(UIGoalSetting), "_OnClose", Type.EmptyTypes, hooks, postfix: "CloseGoal");
                Patch(harmony, typeof(UIGoalSetting), "OnGoalButtonClick", new[] { typeof(int) },
                    hooks, prefix: "BeginGoalDispatch", finalizer: "EndGoalDispatch");
                count += 10;

                Patch(harmony, typeof(StarGen), "CreateStarPlanets",
                    new[] { typeof(GalaxyData), typeof(StarData), typeof(GameDesc) },
                    typeof(ExpandedStarPatch), prefix: "Prefix", postfix: "Postfix");
                Patch(harmony, typeof(StarGen), "CreateStar", new[]
                {
                    typeof(GalaxyData), typeof(VectorLF3), typeof(GameDesc), typeof(int), typeof(int),
                    typeof(EStarType), typeof(ESpectrType)
                }, typeof(MasterGalaxyAdapter), prefix: "SelectSpectrum");
                Patch(harmony, typeof(GalaxyData), "UpdatePoses", new[] { typeof(double) },
                    typeof(MasterGalaxyAdapter), prefix: "BeforeUpdatePoses", postfix: "AfterUpdatePoses");
                Patch(harmony, typeof(PlanetData), "PredictUPose", new[]
                {
                    typeof(double), typeof(VectorLF3).MakeByRefType(), typeof(Quaternion).MakeByRefType()
                }, typeof(MasterGalaxyAdapter), postfix: "AfterPredictUPose");
                Patch(harmony, typeof(GameData), "GetNearestStarPlanet",
                    new[] { typeof(StarData).MakeByRefType(), typeof(PlanetData).MakeByRefType() },
                    typeof(MasterNavigation), postfix: "NearestPostfix");
                Patch(harmony, typeof(GalaxyData), "Free", Type.EmptyTypes,
                    prefix: PatchMethod(typeof(GenerationHooks), nameof(BeforeGalaxyFree)),
                    postfix: PatchMethod(typeof(CentralMultiStarRuntime), "Detach"));
                count += 6;
                count += MasterMechanics.Install(harmony);
                count += MasterStarmapRoster.Install(harmony);
                count += CentralStarPresentation.Install(harmony);
                count += CentralStarmapPresentation.Install(harmony);
                count += CentralStarmapMembers.Install(harmony);
                count += CentralStarPhysics.Install(harmony);
                count += CentralPhotovoltaicPatches.Install(harmony);
                count += CollectorLatitudePatches.Install(harmony);
                count += DispenserPowerPatches.Install(harmony);
                count += CourierNavigationPatches.Install(harmony);
                count += LocalDroneDockingPatches.Install(harmony);
                count += CentralDysonIntegration.Install(harmony);
                count += EjectorObstructionPatch.Install(harmony);
                count += VirtualAnchorMechanics.Install(harmony);
                count += VirtualAnchorPresentation.Install(harmony);
                count += StarmapBadgePatches.Install(harmony);
                count += StarmapFinderPatches.Install(harmony);
                count += ScaledDarkFogPatches.Install(harmony);
                count += SurfaceContactPatches.Install(harmony);
                count += ScaledGroundCombatPatches.Install(harmony);
                count += LocalWeaponGeometryPatches.Install(harmony);
                count += EnemyPitAnchorPatch.Install(harmony);
                count += CentralDarkFogObstacles.Install(harmony);
                count += PlayerFleetNavigationPatches.Install(harmony);
                count += AstrophysicalThemePatches.Install(harmony);

                Patch(harmony, typeof(PlanetRawData), "GetModPlane", new[] { typeof(int) },
                    typeof(FoundationPlanePatch), postfix: "Postfix");
                Patch(harmony, typeof(ProductionStatistics), "Init", new[] { typeof(GameData) },
                    typeof(FactoryCapacityInitPatch), prefix: "Prefix");
                Patch(harmony, typeof(GameData), "GetOrCreateFactory", new[] { typeof(PlanetData) },
                    typeof(FactoryIndexGuardPatch), prefix: "Prefix");
                Patch(harmony, typeof(GameSave), "LoadCurrentGame", new[] { typeof(string) },
                    typeof(SaveLoadScopePatch), prefix: "Prefix", finalizer: "Finalizer");
                InstallSaveWriteHooks(harmony);
                count += 6;

                var presentation = typeof(PlanetPresentationPatches);
                Patch(harmony, typeof(PlayerFootsteps), "PlayFootstepEffect",
                    new[] { typeof(bool), typeof(float), typeof(bool) }, presentation, prefix: "PlayFootstepEffect");
                Patch(harmony, typeof(PlanetSimulator), "SetPlanetData", new[] { typeof(PlanetData) },
                    presentation, postfix: "SetPlanetData");
                Patch(harmony, typeof(UIPlanetDetail), "OnPlanetDataSet", Type.EmptyTypes,
                    presentation, postfix: "UpdateMoonParent");
                Patch(harmony, typeof(UIPlanetDetail), "OnAstroNameChange", new[] { typeof(int) },
                    presentation, postfix: "RefreshMoonParent");
                count += 4;
                count += PlanetCloudPatches.Install(harmony);
                count += ScaledGasGridOverlay.Install(harmony);
                try { TitanWorlds.UI.CompatibilityUi.InstallHooks(harmony); }
                catch (Exception uiError)
                {
                    TitanWorldsPlugin.SafeLogWarning(CompatibilityReport.FormatCompatibilityErrorLog(
                        "TW_COMPATIBILITY_UI_UNAVAILABLE", "ui-hooks", "install-exception", uiError));
                }

                var consumerResults = CountConsumerPatches.Install();
                count += RemoteVesselPatches.Install(harmony);
                var geometryWarnings = new System.Collections.Generic.List<string>();
                GeometryCompatibilityPatches.Install(harmony, geometryWarnings);
                RockyBuildGridPatches.Install(harmony);
                count += ScaledTerrainReliefPatches.Install(harmony);
                count += BirthPointPatches.Install(harmony);
                count += BirthGuidePatches.Install(harmony);
                count += GeothermalPatches.Install(harmony);
                count += ScaledVeinClusters.Install(harmony);
                count += DesignedVeinRules.Install(harmony);
                count += ScaledMinerRangePatches.Install(harmony);
                FoundationPlanePatches.Install(harmony, geometryWarnings);
                FoundationSurfacePatches.Install(harmony);
                BuildSurfacePlane.Install(harmony);
                PatchHelpers.Postfix(harmony, typeof(PlanetFactory), nameof(PlanetFactory.Import),
                    typeof(LegacyBeltPlane), nameof(LegacyBeltPlane.AfterImport));
                count += BlueprintCameraPatches.Install(harmony);
                ScaledBlueprintBeltPatches.Install(harmony);
                count += BeltPreviewGizmoPatches.Install(harmony);
                count += BlueprintReformStagePatches.Install(harmony);
                ScaledInserterClearancePatches.Install(harmony);
                count += ReconstructionRangePatches.Install(harmony);
                count += ScaledSpraycoaterPatches.Install(harmony);
                ScaledPlanetHeightmap.Install(harmony, geometryWarnings);
                count += RadiusConstantPatches.Install(harmony);
                KeepLeaves.Apply(harmony);
                TitanWorldsPlugin.SetConsumerPatchResults(consumerResults);
                TitanWorldsPlugin.SetGeometryPatchResult(GeometryCompatibilityPatches.InstalledMethodCount,
                    GeometryCompatibilityPatches.RadiusReplacementCount, geometryWarnings);
                installedPatchCount = count;
                _harmony = harmony;
                return true;
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                Exception cause = e.GetBaseException();
                if (!ReferenceEquals(e, cause) && e.Message != cause.Message)
                    error += " (" + cause.GetType().Name + ": " + cause.Message + ")";
                Cleanup(harmony);
                return false;
            }
        }

        internal static void Uninstall()
        {
            Harmony harmony = _harmony;
            _harmony = null;
            Cleanup(harmony);
        }

        private static void BeforeGalaxyFree(GalaxyData __instance)
        {
            P2Runtime.UnregisterWorld(__instance);
            NativeTerrainNoisePatches.UnregisterExpandedGalaxy(__instance);
            MasterGalaxyAdapter.BeforeFree(__instance);
            VirtualAnchorRuntime.Detach(__instance);
        }

        private static void Cleanup(Harmony harmony)
        {
            // Optional groups were installed after the core and are removed first.
            TryCleanup(nameof(Migration.MigrationSession), Migration.MigrationSession.Reset);
            TryCleanup(nameof(OptionalPatchGroups), () =>
            {
                if (!OptionalPatchGroups.UninstallAll())
                    TitanWorldsPlugin.SafeLogWarning("TW_CLEANUP_WARNING optional patch cleanup could not be verified.");
            });
            WorldFeatureState.Publish(null, null);
            if (harmony != null) TryCleanup("core", harmony.UnpatchSelf);
            TryCleanup(nameof(CountConsumerPatches), CountConsumerPatches.Uninstall);
            TryCleanup(nameof(VirtualAnchorRuntime), VirtualAnchorRuntime.Clear);
            TryCleanup(nameof(MasterGalaxyAdapter), MasterGalaxyAdapter.Clear);
            TryCleanup(nameof(CentralMultiStarRuntime), CentralMultiStarRuntime.Clear);
            TryCleanup(nameof(P2Runtime), P2Runtime.Clear);
            TryCleanup(nameof(MasterStarmapRoster), MasterStarmapRoster.DisposeAll);
            TryCleanup(nameof(CentralStarPresentation), CentralStarPresentation.DisposeAll);
            TryCleanup(nameof(CentralStarmapPresentation), CentralStarmapPresentation.DisposeAll);
            TryCleanup(nameof(CentralStarmapMembers), CentralStarmapMembers.DisposeAll);
            TryCleanup(nameof(CentralDysonIntegration), CentralDysonIntegration.DisposeAll);
            TryCleanup(nameof(VirtualAnchorPresentation), VirtualAnchorPresentation.DisposeAll);
            TryCleanup(nameof(StarmapFinderPatches), StarmapFinderPatches.DisposeAll);
            TryCleanup(nameof(StarmapBadgePatches), StarmapBadgePatches.DisposeAll);
            TryCleanup(nameof(TitanWorlds.UI.CompatibilityUi), TitanWorlds.UI.CompatibilityUi.DisposeAll);
            TryCleanup(nameof(GalaxySetupHooks), GalaxySetupHooks.DisposeAll);
            TitanWorldsPlugin.ClearPatchSummary();
        }

        private static void TryCleanup(string component, Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception error)
            {
                TitanWorldsPlugin.SafeLogWarning(CompatibilityReport.FormatCompatibilityErrorLog(
                    "TW_CLEANUP_FAILED", component, "cleanup-exception", error));
            }
        }

        private static void InstallSaveWriteHooks(Harmony harmony)
        {
            Patch(harmony, typeof(GameSave), "SaveCurrentGame", new[] { typeof(string) },
                typeof(SaveMetadataPatch), prefix: nameof(SaveMetadataPatch.Prefix), finalizer: nameof(SaveMetadataPatch.Finalizer));
            var autosave = typeof(AutoSaveSidecarPatch);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(GameSave), nameof(GameSave.AutoSave), Type.EmptyTypes),
                prefix: PatchHelpers.Hook(autosave, nameof(AutoSaveSidecarPatch.Prefix)),
                transpiler: PatchHelpers.Hook(autosave, nameof(AutoSaveSidecarPatch.ObserveRotation)),
                finalizer: PatchHelpers.Hook(autosave, nameof(AutoSaveSidecarPatch.Finalizer)));
        }

        private static void Patch(Harmony harmony, Type targetType, string targetName, Type[] parameterTypes,
            Type patchType, string prefix = null, string postfix = null, string finalizer = null) =>
            Patch(harmony, targetType, targetName, parameterTypes,
                prefix: prefix == null ? null : PatchMethod(patchType, prefix),
                postfix: postfix == null ? null : PatchMethod(patchType, postfix),
                finalizer: finalizer == null ? null : PatchMethod(patchType, finalizer));

        private static void Patch(Harmony harmony, Type targetType, string targetName, Type[] parameterTypes,
            HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod finalizer = null, HarmonyMethod transpiler = null)
        {
            MethodInfo target = Resolve(targetType, targetName, parameterTypes);
            if (prefix != null || postfix != null || finalizer != null)
                harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
            if (transpiler != null)
                harmony.Patch(target, transpiler: transpiler);
        }

        private static MethodInfo Resolve(Type type, string name, Type[] parameterTypes)
        {
            MethodInfo method = type.GetMethod(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
                null, parameterTypes, null);
            if (method == null)
            {
                throw new MissingMethodException(type.FullName + "." + name +
                    "(" + string.Join(", ", Array.ConvertAll(parameterTypes, t => t.Name)) + ")");
            }
            return method;
        }

        private static HarmonyMethod PatchMethod(Type patchClass, string name)
        {
            MethodInfo method = patchClass.GetMethod(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null)
            {
                throw new MissingMethodException(patchClass.FullName + "." + name);
            }
            return new HarmonyMethod(method);
        }
    }

    internal static class CreateGalaxyPatch
    {
        private static int _guard;

        internal static System.Collections.Generic.IEnumerable<CodeInstruction> PreserveDesignedBirthIds(
            System.Collections.Generic.IEnumerable<CodeInstruction> instructions)
        {
            var code = new System.Collections.Generic.List<CodeInstruction>(instructions);
            MethodInfo positive = typeof(Assert).GetMethod(nameof(Assert.Positive), new[] { typeof(int) });
            FieldInfo birthPlanetId = typeof(GalaxyData).GetField(nameof(GalaxyData.birthPlanetId),
                BindingFlags.Public | BindingFlags.Instance);
            MethodInfo apply = PatchHelpers.DeclaredMethod(typeof(P2Runtime), nameof(P2Runtime.ApplyContractBirthIds), typeof(GalaxyData));
            if (positive == null || birthPlanetId == null)
                throw new InvalidOperationException("Missing UniverseGen.CreateGalaxy birth assertion members.");
            int match = -1;
            int matches = 0;
            for (int i = 2; i < code.Count; i++)
            {
                if (code[i].Calls(positive) && code[i - 1].LoadsField(birthPlanetId) && PatchHelpers.LoadsLocal(code[i - 2]))
                {
                    match = i;
                    matches++;
                }
            }
            if (matches != 1)
                throw new InvalidOperationException("UniverseGen.CreateGalaxy must contain one birthPlanetId Assert.Positive check (found " + matches + ").");
            CodeInstruction anchor = code[match - 2];
            var copiedAnchor = new CodeInstruction(anchor.opcode, anchor.operand);
            code.InsertRange(match - 1, new[]
            {
                new CodeInstruction(System.Reflection.Emit.OpCodes.Call, apply),
                copiedAnchor
            });
            return code;
        }

        public static bool Prefix(GameDesc gameDesc, out GenerationAttempt __state)
        {
            var attempt = new GenerationAttempt();
            __state = attempt;
            attempt.Descriptor = gameDesc;
            attempt.Context = GenerationContext.TakeForGeneration(gameDesc);
            attempt.PanelPreview = GalaxySetupHooks.PanelPreviewFor(gameDesc, attempt.Context);
            attempt.StartedUtc = DateTime.UtcNow;
            attempt.StartRealtime = Time.realtimeSinceStartup;


            TitanWorldsPlugin.EnsureReadyForGeneration();
            if (attempt.Context == GenerationContext.NewGame || attempt.Context == GenerationContext.Load)
            {
                try { OptionalPatchGroups.RevalidateBeforeLoad(); }
                catch (Exception e)
                {
                    TitanWorldsPlugin.SafeLogWarning(CompatibilityReport.FormatCompatibilityErrorLog(
                        "TW_FEATURE_REVALIDATE_FAILED", "create-galaxy", "revalidation-exception", e));
                }
            }
            TitanWorldsPlugin.FreezeStarCapacity();

            if (Interlocked.CompareExchange(ref _guard, 1, 0) != 0)
            {
                throw new TitanWorldsGenerationException("Concurrency", "generation",
                    "another vanilla galaxy generation is already running; concurrent generation is not supported.");
            }
            attempt.GuardOwned = true;
            // Only the guard owner may observe and later restore vanilla temporary state.
            attempt.OriginalGasCoef = PlanetGen.gasCoef;

            PreviewWork work = attempt.PanelPreview?.Work;
            long validationStart = work == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                VirtualAnchorRuntime.ResolveDescriptor(gameDesc, attempt.Context);
                P2Runtime.ResolveDescriptor(gameDesc, attempt.Context);
                attempt.Input = VanillaSnapshotAdapter.CaptureInput(gameDesc);
                InputValidation.Validate(attempt.Input);
                P2Runtime.BeginGeneration(gameDesc, attempt.Input, attempt.Context);
                VirtualAnchorRuntime.BeginGeneration(gameDesc, attempt.Input, attempt.Context);
                attempt.Expanded = P2Runtime.IsExpanded;
            }
            finally
            {
                if (work != null) work.ValidationTicks = System.Diagnostics.Stopwatch.GetTimestamp() - validationStart;
            }
            work?.BeginTopology();
            return true;
        }

        public static void Postfix(GalaxyData __result, GenerationAttempt __state)
        {
            if (__state == null)
            {
                throw new TitanWorldsGenerationException("Internal", "__state",
                    "generation attempt state was lost.");
            }
            CentralMultiStarRuntime.RecordGeneratedCount(__result);
            PreviewWork work = __state.PanelPreview?.Work;
            bool fastProbe = __state.PanelPreview?.FastProbe == true;
            work?.EndTopology();
            P2Contract contract;
            GalaxySnapshot snapshot;
            MasterGalaxyAdapter.MovingGroup group = null;
            long validationStart = work == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                contract = P2Runtime.FinishGeneration(__result, fastProbe, __state.PanelPreview);
                __state.Contract = contract;
                if (contract == null && __state.Context == GenerationContext.Load)
                    Migration.MigrationSession.CaptureVanilla(__result, __state.Descriptor);
                group = MasterGalaxyAdapter.CreateGroup(__result, contract);
                if (group != null) MasterGalaxyAdapter.Initialize(__result, group);
                snapshot = VanillaSnapshotAdapter.CaptureResult(__result, __state.Input);
                if (!fastProbe && __state.PanelPreview?.DeferredContract == null)
                    GalaxyValidator.Validate(snapshot, contract);
                snapshot.Master = contract?.Master;
                snapshot.Central = contract?.BirthCentral;
                snapshot.Galactic = contract?.Galactic;
                snapshot.Expanded = contract != null;
                snapshot.UsesNaturalLayout = contract?.UsesNaturalLayout == true;
                if (contract?.UsesAstrophysicalRules == true)
                    snapshot.AstrophysicalSystems = contract.Stars;
                snapshot.MasterStartBlockReason = WideSystems.NewGameBlockReason(contract?.UsesWideSystems == true) ??
                    (snapshot.Central != null || contract?.NeedsCentralMultiStar == true
                        ? CentralMultiStarRuntime.StartBlockReason(__state.Input.IsPeaceMode, contract.UsesCombatLayout)
                        : MasterRuntimePolicy.StartBlockReason(group != null, TitanWorldsPlugin.MovingStarSystemsEnabled, __state.Input.IsPeaceMode));
                __state.VirtualAnchorContract = VirtualAnchorRuntime.FinishGeneration(__result, snapshot);
            }
            finally
            {
                if (work != null) work.ValidationTicks += System.Diagnostics.Stopwatch.GetTimestamp() - validationStart;
            }
            if (__state.Context == Migration.MigrationGeneration.Context)
            {
                Migration.MigrationGeneration.Finish(contract);
                __state.Completed = true;
                return;
            }
            if (__state.PanelPreview != null)
            {
                if (!fastProbe && __state.PanelPreview.DeferredContract == null &&
                    (snapshot.Central != null || snapshot.Galactic != null || contract?.UsesNaturalLayout == true))
                    __state.PanelPreview.Settings.CentralPreviewFingerprint = contract.InputFingerprint;
                __state.PanelPreview.Preview = snapshot;
                __state.Completed = true;
                return;
            }

            if (group != null) MasterGalaxyAdapter.Attach(__result, group);
            if (GenerationContext.PublishesActiveWorld(__state.Context))
            {
                // Once per new world; previews make censuses too.
                if (P2Runtime.Mode != P2Runtime.ModeExpandedLoad && contract?.Galactic?.SpreadLog is string spreadLog)
                    TitanWorldsPlugin.SafeLogInfo(spreadLog);
                SunProviderRun.Apply(__result, contract, P2Runtime.Mode == P2Runtime.ModeExpandedLoad);
                __state.SunsRequested = contract?.Suns != null;
            }

            string p2Fragment = contract == null ? null :
                SnapshotJson.WriteExpandedFragment(contract.ContractSha256, contract.InputFingerprint, contract.Profile.Name);
            string json = SnapshotJson.WriteSnapshot(snapshot, p2Fragment);
            string hash = SnapshotJson.Hash(json);
            __state.DurationMs = (Time.realtimeSinceStartup - __state.StartRealtime) * 1000.0;
            __state.Snapshot = snapshot;
            __state.SnapshotJson = json;
            __state.SnapshotHash = hash;

            bool written = GenerationDiagnostics.TryWriteSuccess(__state, snapshot, json, hash,
                TitanWorldsPlugin.PluginVersion, TitanWorldsPlugin.Identity, out string warning);
            string diagnosticPath = written ? GenerationDiagnostics.LatestGenerationPath : null;
            TitanWorldsPlugin.NoteSuccess(__state, snapshot, hash, diagnosticPath);
            if (!written)
            {
                // A diagnostics write failure must not turn a valid vanilla generation into a failure.
                TitanWorldsPlugin.SafeLogWarning("TW_DIAGNOSTICS_WARNING " + warning);
            }
        }

        public static Exception Finalizer(Exception __exception, GenerationAttempt __state, GalaxyData __result)
        {
            if (__state == null)
            {
                return __exception;
            }
            bool failed = __exception != null || !__state.Completed;
            __state.PanelPreview?.Work?.EndTopology();
            try
            {
                if (failed)
                {
                    Exception failure = __exception ?? new TitanWorldsGenerationException(
                        "Internal", "generation", "generation returned without completing P1 diagnostics.");
                    if (__state.PanelPreview == null && __state.Context != Migration.MigrationGeneration.Context)
                        TitanWorldsPlugin.NoteFailure(__state, failure);
                }
            }
            catch (Exception diagnosticsError)
            {
                // Never overwrite the original exception with a diagnostics problem.
                TitanWorldsPlugin.SafeLogWarning("TW_DIAGNOSTICS_ERROR " + diagnosticsError.GetType().Name +
                    ": " + diagnosticsError.Message);
            }
            finally
            {
                if (__state.GuardOwned)
                {
                    try
                    {
                        if (failed || !GenerationContext.PublishesActiveWorld(__state.Context))
                            PlanetGen.gasCoef = __state.OriginalGasCoef;
                        if (failed && __state.SunsRequested) SunProviderRun.Discard(__result);
                        if (failed)
                        {
                            MasterGalaxyAdapter.Detach(__result);
                            VirtualAnchorRuntime.Detach(__result);
                        }
                        if (failed || !GenerationContext.PublishesActiveWorld(__state.Context))
                            CentralMultiStarRuntime.Unregister(__result ?? CentralMultiStarRuntime.GenerationGalaxy);
                        if (failed && (__state.PanelPreview != null || __state.Context == Migration.MigrationGeneration.Context) &&
                            __result != null)
                            __result.Free();
                    }
                    catch (Exception e)
                    {
                        TitanWorldsPlugin.SafeLogWarning("TW_GENERATION_CLEANUP_FAILED " + e.GetType().Name);
                    }
                    CentralMultiStarRuntime.GenerationGalaxy = null;
                    P2Runtime.ResetPerGeneration();
                    VirtualAnchorRuntime.EndGeneration();
                    Interlocked.Exchange(ref _guard, 0);
                }
            }
            if (!failed && GenerationContext.PublishesActiveWorld(__state.Context))
            {
                P2Runtime.RegisterWorld(__result, __state.Contract);
                HostWorldSync.NoteWorld(__state.Descriptor, __result, __state.Context);
            }
            return __exception;
        }
    }

    internal static class NewGameContextPatch
    {
        internal readonly struct Entry
        {
            internal readonly GameData Owner;
            internal readonly GalaxyData Previous;
            internal Entry(GameData owner) { Owner = owner; Previous = owner.galaxy; }
        }

        public static void Prefix(GameData __instance, out Entry __state) => __state = new Entry(__instance);

        public static void Finalizer(GameData __instance, GameDesc _gameDesc, bool __result, Exception __exception, Entry __state)
        {
            try
            {
                if (!__result || __exception != null)
                {
                    DetachFailedWorld(__state);
                    if (__state.Owner != null && ReferenceEquals(__instance, GameMain.data) && _gameDesc != null)
                        GalaxySetupHooks.DiscardFailedSelection(_gameDesc);
                }
            }
            catch (Exception cleanupError) when (__exception != null)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_NEW_GAME_CLEANUP_FAILED " + cleanupError);
            }
        }

        internal static void DetachFailedWorld(Entry entry)
        {
            GalaxyData galaxy = entry.Owner?.galaxy;
            if (galaxy == null || ReferenceEquals(galaxy, entry.Previous) || !ReferenceEquals(entry.Owner, GameMain.data)) return;
            if (P2Runtime.ContractFor(galaxy)?.Suns != null) SunProviderRun.Discard(galaxy);
            P2Runtime.UnregisterWorld(galaxy);
            MasterGalaxyAdapter.Detach(galaxy);
            CentralMultiStarRuntime.Unregister(galaxy);
            VirtualAnchorRuntime.Detach(galaxy);
        }
    }

    internal static class LoadContextPatch
    {
        public static void Prefix(GameData __instance, out NewGameContextPatch.Entry __state) =>
            __state = new NewGameContextPatch.Entry(__instance);

        public static void Finalizer(Exception __exception, NewGameContextPatch.Entry __state)
        {
            try
            {
                if (__exception != null) NewGameContextPatch.DetachFailedWorld(__state);
            }
            catch (Exception cleanupError) when (__exception != null)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_LOAD_CLEANUP_FAILED " + cleanupError);
            }
        }
    }

    internal static class PreviewContextPatch
    {
        public static void Prefix(out int __state)
        {
            __state = GenerationContext.Push(GenerationContext.Preview);
        }

        public static void Finalizer(int __state)
        {
            GenerationContext.Pop(__state);
        }
    }

    internal static class ExpandedStarPatch
    {
        public static bool Prefix(GalaxyData galaxy, StarData star, GameDesc gameDesc)
        {
            // Always consume the original native draw first for imported galaxies.
            if (P2Runtime.LoadedContract?.IsVanillaOverlay == true) return true;
            return Generate(galaxy, star, gameDesc);
        }

        public static void Postfix(GalaxyData galaxy, StarData star, GameDesc gameDesc)
        {
            var world = P2Runtime.LoadedContract;
            if (world?.IsVanillaOverlay != true || world.RetainsNativeHost(star.id)) return;
            // Future native hosts must see exactly the native habitable count.
            int count = galaxy.habitableCount;
            try
            {
                for (int i = 1; i <= star.planetCount; i++)
                {
                    ref AstroData astro = ref galaxy.astrosData[star.astroId + i];
                    astro = default;
                    astro.uRot.w = astro.uRotNext.w = 1;
                }
                Generate(galaxy, star, gameDesc);
            }
            finally { galaxy.habitableCount = count; }
        }

        private static bool Generate(GalaxyData galaxy, StarData star, GameDesc gameDesc)
        {
            StarContract contract = P2Runtime.StarContractFor(star.index, star.seed);
            if (contract == null) return true;
            P2Contract world = P2Runtime.LoadedContract ?? P2Runtime.BuildingContract;
            bool restoring = P2Runtime.LoadedContract != null && !Migration.MigrationGeneration.Redraw(world, star.id);
            CentralMultiStarRuntime.GenerationGalaxy = galaxy;
            CentralMultiStarSystem central = CentralMultiStarRuntime.Prepare(galaxy, star, gameDesc, world, restoring);
            float mass = star.mass;
            if (central?.Draw != null) star.mass = central.Contract.TotalMass;
            try
            {
                ExpandedSystemGenerator.Build(galaxy, star, gameDesc, contract, world, restoring, central?.Contract);
            }
            finally
            {
                star.mass = mass;
            }
            CentralMultiStarRuntime.Finish(galaxy, central, contract, world, restoring);
            return false;
        }
    }

    internal static class FoundationPlanePatch
    {
        public static void Postfix(PlanetRawData __instance, int index, ref short __result)
        {
            if (__instance == null || __instance.modData == null) return;
            // Only the explicitly supported expanded terrestrial precisions are
            // adapted. 200 is vanilla (and the radius-400 representation), 64 is gas;
            // both keep their exact vanilla plane values.
            if (__instance.precision != 100 && __instance.precision != 260 && __instance.precision != 320) return;
            __result = SizePatches.ExpandedModPlane(__instance, index);
        }
    }
}
