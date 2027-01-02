#if RELEASE_COMPAT_HOST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using Mono.Cecil;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Native;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;

namespace TitanWorlds.ValidationTests
{
    internal static class CompatibilityReleaseChecks
    {
        internal static void Run()
        {
            OptionalGroupsTransactions();
            WorldGuardAndReport();
            RunReview3();
            UiHooksInstall();
            NativeTerrainNoiseHarmonyChecks();
            Console.WriteLine("PASS release DLL compatibility transaction, world guard, report and UI hook checks");
        }

        private static void OptionalGroupsTransactions()
        {
            MethodBase targetA = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetA));
            MethodBase targetB = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetB));
            OptionalPatchGroups.ResetForTests();
            try
            {
                PatchGroupPlan groupB = SimplePlan("tw.test.groupB", FeatureId.ModelingAdvance, targetB, false, false, false);
                PatchGroupState stateB = OptionalPatchGroups.InstallPlan(groupB);
                Require(stateB.Installed && stateB.Available && TransactionFixture.StateB == 1 &&
                    HasOwner(targetB, "tw.test.groupB"),
                    "first group changes its target: installed=" + stateB.Installed + " available=" + stateB.Available +
                    " owner=" + HasOwner(targetB, "tw.test.groupB") + " state=" + TransactionFixture.StateB +
                    " reason=" + stateB.FailureReason);

                PatchGroupPlan failing = SimplePlan("tw.test.groupFailLast", FeatureId.LoadingWaitDraw, targetA, false, true, false);
                PatchGroupState failed = OptionalPatchGroups.InstallPlan(failing);
                Require(!failed.Installed && !failed.Available && failed.FailureReason != null &&
                    failed.FailureReason.Contains("failed at last install point"), "failure reason preserved");
                Require(TransactionFixture.StateA == 0, "failed group restored its target behavior");
                Require(!HasOwner(targetA, "tw.test.groupFailLast"), "no residue on failed group target");
                Require(HasOwner(targetB, "tw.test.groupB") && TransactionFixture.StateB == 1,
                    "independent installed group remains active after another fails");
                Require(OptionalPatchGroups.UninstallAll(), "cleanup after last-point failure");
                Require(TransactionFixture.StateB == 0 && !HasOwner(targetA, "tw.test.groupFailLast"),
                    "reverse cleanup restored all groups");

                OptionalPatchGroups.ResetForTests();
                PatchGroupPlan failFirst = SimplePlan("tw.test.groupFailFirst", FeatureId.LoadingWaitDraw, targetA, true, false, false);
                PatchGroupState first = OptionalPatchGroups.InstallPlan(failFirst);
                Require(!first.Installed && !HasOwner(targetA, "tw.test.groupFailFirst") &&
                    TransactionFixture.StateA == 0, "first-point failure leaves no patch");

                PatchGroupPlan stuck = SimplePlan("tw.test.groupStuck", FeatureId.LoadingWaitDraw, targetA, false, false, true);
                PatchGroupState stuckState = OptionalPatchGroups.InstallPlan(stuck, retry: true);
                Require(stuckState.Installed && HasOwner(targetA, "tw.test.groupStuck") &&
                    TransactionFixture.StateA == 1, "stuck plan installed");
                Require(!OptionalPatchGroups.UninstallAll(), "uninstall failure reported");
                Require(OptionalPatchGroups.ResidualPatchesBlockWorlds && stuckState.Residual &&
                    TransactionFixture.StateA == 1, "unverified residue blocks worlds");
                bool blocked = false;
                try { P2Runtime.RequireCompatibilityForWorld(new P2Contract()); }
                catch (TitanWorlds.Validation.TitanWorldsGenerationException e)
                {
                    blocked = e.Stage == "Compatibility" && e.DataPath == "optionalPatches";
                }
                Require(blocked, "residual patch block refuses expanded world entry");
                Require(HasOwner(targetA, "tw.test.groupStuck"), "residue remains visible");
                new Harmony("tw.test.groupStuck").UnpatchSelf();
                TransactionFixture.StateA = 0;
                OptionalPatchGroups.ForgetResidualForTests();
                Require(!OptionalPatchGroups.ResidualPatchesBlockWorlds && !HasOwner(targetA, "tw.test.groupStuck"),
                    "test cleanup restored patch state");

                var foreign = new Harmony("foreign.plugin.fixture");
                foreign.Patch(targetA, prefix: new HarmonyMethod(FindMethod(
                    typeof(TransactionFixture), nameof(TransactionFixture.ResultPrefix))));
                PatchGroupPlan conflicted = SimplePlan("tw.test.groupConflict", FeatureId.LoadingWaitDraw, targetA, false, false, false);
                PatchGroupState conflictState = OptionalPatchGroups.InstallPlan(conflicted);
                Require(!conflictState.Installed && conflictState.FailureReason.Contains("third-party patch conflict") &&
                    OptionalPatchGroups.ConflictPlugins().Contains("foreign.plugin.fixture") &&
                    TransactionFixture.StateA == 0,
                    "conflict reason/checkpoint is retained: " + conflictState.FailureReason);
                Require(HasOwner(targetA, "foreign.plugin.fixture") && !HasOwner(targetA, "tw.test.groupConflict"),
                    "foreign patch kept and own group not applied");
                foreign.UnpatchSelf();
                PatchGroupState retried = OptionalPatchGroups.InstallPlan(conflicted, retry: true);
                Require(retried.Installed && HasOwner(targetA, "tw.test.groupConflict") &&
                    TransactionFixture.StateA == 1, "retry after conflict removal succeeds");

                int before = OwnerEntryCount(targetA, "tw.test.groupConflict");
                OptionalPatchGroups.InstallPlan(conflicted);
                Require(OwnerEntryCount(targetA, "tw.test.groupConflict") == before,
                    "second install must not duplicate patch entries");
                Require(OptionalPatchGroups.UninstallAll(), "final cleanup");
                Require(TransactionFixture.StateA == 0, "final cleanup restores target behavior");

                // A third-party patch that appears after installation is caught
                // before the next load; only our group is removed.
                OptionalPatchGroups.ResetForTests();
                PatchGroupPlan revalidate = SimplePlan("tw.test.revalidate", FeatureId.LoadingWaitDraw, targetA, false, false, false);
                PatchGroupState loaded = OptionalPatchGroups.InstallPlan(revalidate);
                Require(loaded.Installed && TransactionFixture.StateA == 1, "revalidation fixture installed");
                var late = new Harmony("foreign.plugin.late");
                late.Patch(targetA, postfix: new HarmonyMethod(FindMethod(
                    typeof(TransactionFixture), nameof(TransactionFixture.ResultPostfix))));
                Require(HasOwner(targetA, "foreign.plugin.late"), "late foreign patch installed");
                OptionalPatchGroups.RevalidateBeforeLoad();
                Require(!loaded.Installed && loaded.FailureReason != null &&
                    loaded.FailureReason.Contains("third-party patch") &&
                    OptionalPatchGroups.ConflictPlugins().Contains("foreign.plugin.late") &&
                    HasOwner(targetA, "foreign.plugin.late") &&
                    !HasOwner(targetA, "tw.test.revalidate") && TransactionFixture.StateA == 0,
                    "load revalidation disables only the conflicted group and keeps the foreign patch: " +
                    loaded.FailureReason + " installed=" + loaded.Installed + " own=" + HasOwner(targetA, "tw.test.revalidate") +
                    " foreign=" + HasOwner(targetA, "foreign.plugin.late") + " state=" + TransactionFixture.StateA);
                late.UnpatchSelf();
                OptionalPatchGroups.ResetForTests();
            }
            finally
            {
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
            }
        }

        private static void WorldGuardAndReport()
        {
            MethodBase target = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetA));
            OptionalPatchGroups.ResetForTests();
            P2Runtime.PublishWorld(null);
            try
            {
                PatchGroupPlan plan = SimplePlan("tw.test.worldGuard", FeatureId.LoadingWaitDraw, target, false, false, false);
                PatchGroupState state = OptionalPatchGroups.InstallPlan(plan);
                Require(state.Installed && OptionalPatchGroups.IsAvailable(FeatureId.LoadingWaitDraw),
                    "world guard fixture group installed: " + state.FailureReason);

                var galaxy = new GalaxyData();
                var otherGalaxy = new GalaxyData();
                var contract = new P2Contract();
                var planet = new PlanetData { galaxy = galaxy };
                var foreignPlanet = new PlanetData { galaxy = otherGalaxy };
                P2Runtime.RegisterWorld(galaxy, contract);
                P2Runtime.PublishWorld(galaxy);
                Require(WorldFeatureState.IsExpandedWorldActive && WorldFeatureState.IsActive(FeatureId.LoadingWaitDraw),
                    "expanded registered world is eligible");
                Require(WorldFeatureState.IsActive(FeatureId.LoadingWaitDraw, planet),
                    "planet in the active expanded galaxy is eligible");
                Require(!WorldFeatureState.IsActive(FeatureId.LoadingWaitDraw, foreignPlanet),
                    "planet from another galaxy is not eligible");
                Require(!OptionalPatchGroups.IsAvailable(FeatureId.MinimapUpload),
                    "uninstalled group is not available");

                WorldFeatureState.MarkTriggered(FeatureId.LoadingWaitDraw, "fixture trigger detail");
                Require(WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw), "trigger recorded");
                P2Runtime.PublishWorld(galaxy);
                Require(WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw),
                    "same-world refresh keeps its trigger record");
                var outerScope = P2Runtime.PushLoadScope("outer");
                var scope = P2Runtime.PushLoadScope("inner");
                P2Runtime.PublishWorld(null);
                Require(!WorldFeatureState.IsExpandedWorldActive && !WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw),
                    "leaving the world clears eligibility and triggers");
                P2Runtime.PopLoadScope(scope);
                Require(WorldFeatureState.IsExpandedWorldActive, "nested load restore republishes the outer world");
                Require(!WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw),
                    "restored outer world begins with a fresh trigger record");
                P2Runtime.PopLoadScope(outerScope);

                WorldFeatureState.MarkTriggered(FeatureId.LoadingWaitDraw, "fixture trigger detail");
                Require(SetPluginActiveForTest(true), "test can enable plugin active state");
                var reportIdentity = new BuildIdentity
                {
                    StaticVerified = true,
                    AssemblySha256 = new string('f', 64),
                    AssemblyMvid = Guid.NewGuid().ToString(),
                    UnityVersion = GameBuildIdentity.ExpectedUnityVersion,
                    GameVersion = "0.10.35.99999",
                    GameBuild = 99999,
                    GameVersionVerified = true,
                    Classification = IdentityClassification.SameSeriesUnknown
                };
                TitanWorldsPlugin.Identity = reportIdentity;
                FeatureCompatibility.Publish(FeatureCompatibility.Evaluate(reportIdentity, true));
                try
                {
                    CompatibilityReportSnapshot snapshot = CompatibilityReport.BuildSnapshot();
                    CompatibilityRow loading = snapshot.Rows.Single(r => r.Feature == FeatureId.LoadingWaitDraw);
                    Require(snapshot.WorldKey == "expanded" && loading.StateKey == "active",
                        "report shows expanded world and active trigger");
                    CompatibilityRow minimap = snapshot.Rows.Single(r => r.Feature == FeatureId.MinimapUpload);
                    Require(minimap.StateKey == "native", "report shows uninstalled group as native fallback");
                    string summary = CompatibilityReport.BuildDiagnosticSummary(false);
                    Require(summary.Contains("Titan Worlds compatibility summary") &&
                        summary.Contains("Plugin: " + TitanWorldsPlugin.PluginVersion) &&
                        summary.Contains("Build identity:") && summary.Contains("LoadingWaitDraw"),
                        "diagnostic summary contains required sections");
                    Require(!summary.Contains("C:\\Users") && !summary.Contains("AppData"),
                        "diagnostic summary excludes paths");
                    bool previousMenuDemo = DSPGame.IsMenuDemo;
                    try
                    {
                        DSPGame.IsMenuDemo = true;
                        CompatibilityReportSnapshot menu = CompatibilityReport.BuildSnapshot();
                        Require(menu.WorldKey == "menu-demo", "menu demo has its own world kind");
                        CompatibilityRow menuRow = menu.Rows.Single(r => r.Feature == FeatureId.LoadingWaitDraw);
                        Require(menuRow.StateKey == "waiting-world",
                            "menu demo features wait for a world instead of reporting vanilla fallback");
                    }
                    finally { DSPGame.IsMenuDemo = previousMenuDemo; }
                }
                finally
                {
                    SetPluginActiveForTest(false);
                    FeatureCompatibility.Clear();
                    TitanWorldsPlugin.Identity = null;
                }
                P2Runtime.UnregisterWorld(galaxy);
                P2Runtime.PublishWorld(null);
                Require(OptionalPatchGroups.UninstallAll(), "world guard fixture cleanup");
            }
            finally
            {
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
                P2Runtime.PublishWorld(null);
                SetPluginActiveForTest(false);
            }
        }

        internal static void CheckMetadataObservers()
        {
            var observer = new Harmony("local.titanworlds.validation.savereader");
            MethodInfo load = FindMethod(typeof(SaveMetadataStore), nameof(SaveMetadataStore.Load));
            try
            {
                observer.Patch(load,
                    new HarmonyMethod(FindMethod(typeof(CompatibilityReleaseChecks), nameof(ReadPrefix))),
                    new HarmonyMethod(FindMethod(typeof(CompatibilityReleaseChecks), nameof(ReadPostfix))));
                _observedLoads = 0;
                var result = (SidecarLoadResult)load.Invoke(null, new object[] { null, null });
                Require(_observedLoads == 1 && result.Error != null && result.Contract == null,
                    "instrumented metadata reader did not preserve missing-file handling");
            }
            finally { observer.UnpatchSelf(); }
            Require(Harmony.GetPatchInfo(load)?.Owners.Contains(observer.Id) != true, "reader observer retained");
            Console.WriteLine("PASS release DLL read observer install, original call, state and removal");
        }

        private static int _observedLoads;
        private static void ReadPrefix(MethodBase __originalMethod, out long __state) =>
            __state = __originalMethod.Name == nameof(SaveMetadataStore.Load) ? 1 : 0;

        private static void ReadPostfix(MethodBase __originalMethod, long __state)
        {
            if (__state == 1 && __originalMethod.Name == nameof(SaveMetadataStore.Load)) _observedLoads++;
        }

        internal static void RunReview3()
        {
            Review3ReportChecks();
            Console.WriteLine("PASS release DLL review 3 diagnostic registry/version, LogEvent sanitization, handler IL and single-star central report checks");
        }

        internal static void EnsureSyntheticBepInExPaths()
        {
            if (!string.IsNullOrEmpty(Paths.ConfigPath)) return;
            string managed = Path.GetDirectoryName(typeof(GameData).Assembly.Location);
            string root = Path.Combine(Path.GetTempPath(),
                "tw-release-compat-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            MethodInfo setter = typeof(Paths).GetMethod("SetExecutablePath",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Require(setter != null, "synthetic BepInEx path setup available");
            setter.Invoke(null, new object[] { "tw-release-compat.exe", root, managed, new[] { managed } });
        }

        private static PluginInfo SyntheticPlugin(string guid, string name)
        {
            var info = new PluginInfo();
            typeof(PluginInfo).GetProperty("Metadata", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .GetSetMethod(true).Invoke(info, new object[] { new BepInPlugin(guid, name, "1.0.0") });
            typeof(PluginInfo).GetProperty("Location", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .GetSetMethod(true).Invoke(info, new object[] { "synthetic.dll" });
            return info;
        }

        private static CompatibilityLogChecks.IlOperands ReadCecilOperands(ModuleDefinition module, MethodBase method)
        {
            string cecilTypeName = method.DeclaringType.FullName.Replace('+', '/');
            TypeDefinition type = module.GetTypes().Single(t => t.FullName == cecilTypeName);
            int paramCount = method.GetParameters().Length;
            MethodDefinition def = type.Methods.Single(m => m.Name == method.Name && m.Parameters.Count == paramCount);
            Require(def.HasBody, "expected IL body on " + method);
            var ops = new CompatibilityLogChecks.IlOperands();
            foreach (var instr in def.Body.Instructions)
            {
                if (instr.Operand is MethodReference call)
                    ops.Calls.Add(new KeyValuePair<string, string>(call.DeclaringType?.FullName ?? "", call.Name));
                else if (instr.Operand is string s)
                    ops.Strings.Add(s);
            }
            return ops;
        }

        private static void Review3ReportChecks()
        {
            using (var module = ModuleDefinition.ReadModule(typeof(TitanWorldsPlugin).Assembly.Location))
            {
                CompatibilityLogChecks.Run(method => ReadCecilOperands(module, method), patchMethods: true);
            }
            BuildIdentity previousIdentity = TitanWorldsPlugin.Identity;
            CompatibilityEvaluation previousEvaluation = FeatureCompatibility.Current;
            bool previousActive = TitanWorldsPlugin.IsActive;
            bool previousCentralAvailable = TitanWorldsPlugin.CentralPhysicsAvailable;
            string previousCentralVariant = TitanWorldsPlugin.CentralPhysicsVariant;
            string previousCentralReason = TitanWorldsPlugin.CentralUnavailableReason;
            bool previousMenuDemo = DSPGame.IsMenuDemo;
            GameData previousData = null;
            try { previousData = GameMain.data; } catch { }
            var galaxies = new List<GalaxyData>();
            OptionalPatchGroups.ResetForTests();
            P2Runtime.PublishWorld(null);
            try
            {
                var validIdentity = new BuildIdentity
                {
                    StaticVerified = true,
                    GameVersion = "0.10.35.29999",
                    UnityVersion = GameBuildIdentity.ExpectedUnityVersion,
                    Classification = IdentityClassification.SameSeriesUnknown,
                    GameVersionVerified = true
                };
                TitanWorldsPlugin.Identity = validIdentity;
                FeatureCompatibility.Publish(null);
                string validEn = CompatibilityReport.BuildDiagnosticSummary(false);
                string validZh = CompatibilityReport.BuildDiagnosticSummary(true);
                Require(validEn.Contains("DSP: 0.10.35.29999") &&
                    validEn.Contains("Unity: " + GameBuildIdentity.ExpectedUnityVersion) &&
                    validZh.Contains("DSP: 0.10.35.29999"),
                    "same-series unknown DSP and valid Unity versions are preserved: " + validEn);

                foreach (string bad in new[]
                {
                    "seed-24681357", "DemoUser", "Fixture.dsv",
                    "C:\\Users\\DemoUser\\Fixture.dsv\r\nseed-24681357", "2022.3.62f3c1-DemoUser"
                })
                {
                    TitanWorldsPlugin.Identity = new BuildIdentity
                    {
                        StaticVerified = true,
                        GameVersion = bad,
                        UnityVersion = bad,
                        Classification = IdentityClassification.SameSeriesUnknown,
                        GameVersionVerified = true
                    };
                    foreach (bool zh in new[] { false, true })
                    {
                        string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                        string display = CompatibilityReport.BuildDisplayText(zh);
                        Require(summary.Contains("DSP: unverified") && summary.Contains("Unity: unverified"),
                            "malformed versions use fixed placeholders: " + summary);
                        foreach (string forbidden in new[]
                        {
                            "seed-24681357", "DemoUser", "Fixture.dsv", "C:\\Users", "DemoUser\\Fixture.dsv"
                        })
                            Require(!summary.Contains(forbidden) && !display.Contains(forbidden),
                                "malformed version leaked: " + forbidden);
                    }
                }
                TitanWorldsPlugin.Identity = validIdentity;

                // Real Harmony conflicts drive the final summary through the
                // loaded BepInEx registry, independent of the standalone host's
                // own synthetic registry entries.
                EnsureSyntheticBepInExPaths();
                Dictionary<string, PluginInfo> infos = Chainloader.PluginInfos;
                FieldInfo loadedField = typeof(Chainloader).GetField("_loaded",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Require(infos != null && loadedField != null, "real Chainloader registry/readiness field available");
                bool previousLoaded = (bool)loadedField.GetValue(null);
                bool added = false;
                MethodBase targetA = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetA));
                MethodBase targetB = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetB));
                try
                {
                    infos["valid.plugin.1"] = SyntheticPlugin("valid.plugin.1", "Synthetic plugin");
                    added = true;
                    loadedField.SetValue(null, true);

                    var badHarmony = new Harmony("DemoUser.MyFactory.dsv.seed-24681357");
                    try
                    {
                        badHarmony.Patch(targetA, prefix: new HarmonyMethod(FindMethod(
                            typeof(TransactionFixture), nameof(TransactionFixture.ResultPrefix))));
                        PatchGroupState badState = OptionalPatchGroups.InstallPlan(SimplePlan(
                            "tw.test.review3.bad", FeatureId.LoadingWaitDraw, targetA, false, false, false));
                        Require(!badState.Installed && badState.FailureReason != null &&
                            badState.FailureReason.Contains("third-party patch conflict"),
                            "real Harmony conflict recorded for compound owner: " + badState.FailureReason);
                        Require(OptionalPatchGroups.ConflictPlugins().Contains("DemoUser.MyFactory.dsv.seed-24681357"),
                            "raw conflict owner stays available internally");
                        foreach (bool zh in new[] { false, true })
                        {
                            string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                            string display = CompatibilityReport.BuildDisplayText(zh);
                            Require(summary.Contains("unverified-plugin") && display.Contains("unverified-plugin"),
                                "unregistered/unsafe owner collapses to fixed marker");
                            foreach (string forbidden in new[]
                            {
                                "DemoUser", "MyFactory", "Fixture.dsv", "seed-24681357", "C:\\Users"
                            })
                                Require(!summary.Contains(forbidden) && !display.Contains(forbidden),
                                    "raw Harmony owner leaked: " + forbidden);
                        }
                        string log = CompatibilityReport.BuildLogSummaryLine(new CompatibilityEvaluation
                        {
                            Classification = IdentityClassification.SameSeriesUnknown
                        });
                        Require(log.Contains("unverified-plugin") && !log.Contains("DemoUser") &&
                            !log.Contains("seed-24681357"), "compatibility log redacts raw conflicts: " + log);
                    }
                    finally
                    {
                        badHarmony.UnpatchSelf();
                        OptionalPatchGroups.ResetForTests();
                    }

                    var goodHarmony = new Harmony("valid.plugin.1");
                    try
                    {
                        goodHarmony.Patch(targetB, postfix: new HarmonyMethod(FindMethod(
                            typeof(TransactionFixture), nameof(TransactionFixture.ResultPostfix))));
                        PatchGroupState goodState = OptionalPatchGroups.InstallPlan(SimplePlan(
                            "tw.test.review3.good", FeatureId.ModelingAdvance, targetB, false, false, false));
                        Require(!goodState.Installed && OptionalPatchGroups.ConflictPlugins().Contains("valid.plugin.1"),
                            "registered canonical GUID conflict recorded");
                        string en = CompatibilityReport.BuildDiagnosticSummary(false);
                        string zh = CompatibilityReport.BuildDiagnosticSummary(true);
                        Require(en.Contains("Conflicting plugin ids: valid.plugin.1") &&
                            zh.Contains("valid.plugin.1") && !en.Contains("unverified-plugin") &&
                            !zh.Contains("unverified-plugin"),
                            "registered canonical GUID remains diagnosable: " + en + zh);
                        Require(en.Split(new[] { '\n' }).Count(line => line.StartsWith("- ", StringComparison.Ordinal)) ==
                            Enum.GetNames(typeof(FeatureId)).Length && en.Contains("- GalaxySaveLock |"),
                            "summary retains a row per feature including the planet scan save group");
                    }
                    finally
                    {
                        goodHarmony.UnpatchSelf();
                        OptionalPatchGroups.ResetForTests();
                    }

                    var normalHarmony = new Harmony("normal.unregistered.plugin");
                    try
                    {
                        normalHarmony.Patch(targetA, postfix: new HarmonyMethod(FindMethod(
                            typeof(TransactionFixture), nameof(TransactionFixture.ResultPostfix))));
                        PatchGroupState normalState = OptionalPatchGroups.InstallPlan(SimplePlan(
                            "tw.test.review3.normal", FeatureId.LoadingWaitDraw, targetA, false, false, false));
                        Require(!normalState.Installed && OptionalPatchGroups.ConflictPlugins().Contains("normal.unregistered.plugin"),
                            "unregistered normal-looking owner recorded internally");
                        string en = CompatibilityReport.BuildDiagnosticSummary(false);
                        Require(en.Contains("unverified-plugin") && !en.Contains("normal.unregistered.plugin"),
                            "unregistered normal-looking owner is redacted: " + en);
                    }
                    finally
                    {
                        normalHarmony.UnpatchSelf();
                        OptionalPatchGroups.ResetForTests();
                    }
                }
                finally
                {
                    if (added) infos.Remove("valid.plugin.1");
                    loadedField.SetValue(null, previousLoaded);
                    OptionalPatchGroups.ResetForTests();
                }

                // R7: a confirmed expanded single-star world is scene
                // not-applicable even when the global central capability is
                // unavailable, with a separate global notice.
                DSPGame.IsMenuDemo = false;
                GameMain.data = null;
                var singleGalaxy = new GalaxyData();
                var singleContract = new P2Contract { Master = MasterDesign.CreateGalacticTemplate(1) };
                Require(!singleContract.NeedsCentralMultiStar, "galaxy-wide maximum one needs no central physics");
                P2Runtime.RegisterWorld(singleGalaxy, singleContract);
                galaxies.Add(singleGalaxy);
                P2Runtime.PublishWorld(singleGalaxy);
                SetPluginActiveForTest(true);
                var exactDecisions = new List<FeatureDecision>();
                foreach (FeatureId feature in Enum.GetValues(typeof(FeatureId)))
                {
                    exactDecisions.Add(new FeatureDecision
                    {
                        Feature = feature,
                        State = FeatureState.ExactVerified,
                        Allowed = true,
                        Matched = true,
                        Variant = feature == FeatureId.CentralMultiStarPhysics ? "environment-damage" : "",
                        Reason = "verified fixture profile"
                    });
                }
                var exactEvaluation = new CompatibilityEvaluation
                {
                    Classification = IdentityClassification.ExactTested,
                    VersionReady = true,
                    Features = exactDecisions.ToArray()
                };
                TitanWorldsPlugin.Identity = validIdentity;
                FeatureCompatibility.Publish(exactEvaluation);
                SetCentralCompatibilityForTest(true, "environment-damage", "");
                CompatibilityReportSnapshot available = CompatibilityReport.BuildSnapshot();
                CompatibilityRow centralRow = available.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics);
                Require(available.WorldKey == "expanded" && centralRow.StateKey == "not-applicable" &&
                    centralRow.ReasonEn == "the current world is not a central multi-star world." &&
                    centralRow.ReasonZh == "当前世界不是中心多星世界。",
                    "single-star row is scene not-applicable when capability available: " +
                    centralRow.StateKey + " " + centralRow.ReasonEn + " / " + centralRow.ReasonZh);

                SetCentralCompatibilityForTest(false, "", "review3 fixture");
                P2Runtime.RequireCompatibilityForWorld(singleContract);
                AssertSingleStarUnavailable("ReleaseCompat capability disabled");

                SetCentralCompatibilityForTest(true, "environment-damage", "");
                var mismatchEvaluation = new CompatibilityEvaluation
                {
                    Classification = IdentityClassification.ExactTested,
                    VersionReady = true,
                    Features = new[]
                    {
                        new FeatureDecision
                        {
                            Feature = FeatureId.CentralMultiStarPhysics,
                            State = FeatureState.Mismatch,
                            Allowed = false,
                            Reason = "central mismatch fixture"
                        }
                    }
                };
                FeatureCompatibility.Publish(mismatchEvaluation);
                AssertSingleStarUnavailable("ReleaseCompat detection mismatch");
                FeatureCompatibility.Publish(exactEvaluation);
                SetCentralCompatibilityForTest(true, "environment-damage", "");
                string restoredEn = CompatibilityReport.BuildDiagnosticSummary(false);
                string restoredZh = CompatibilityReport.BuildDiagnosticSummary(true);
                Require(!restoredEn.Contains("currently unavailable") &&
                    !restoredZh.Contains("需要中心多星的世界当前不可用") &&
                    restoredEn.Contains("CentralMultiStarPhysics | state=not-applicable | reason=scene-not-applicable"),
                    "capability recovery clears the global note only");

                // Genuine multi-star remains guarded while unavailable.
                var multiGalaxy = new GalaxyData();
                var multiContract = new P2Contract { Master = MasterDesign.CreateGalacticTemplate(2) };
                Require(multiContract.NeedsCentralMultiStar, "double-star contract needs central physics");
                P2Runtime.RegisterWorld(multiGalaxy, multiContract);
                galaxies.Add(multiGalaxy);
                P2Runtime.PublishWorld(multiGalaxy);
                SetCentralCompatibilityForTest(false, "", "review3 fixture");
                CompatibilityReportSnapshot multiBlocked = CompatibilityReport.BuildSnapshot();
                CompatibilityRow multiRow = multiBlocked.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics);
                Require(multiRow.StateKey == "blocked" && multiRow.ReasonEn.IndexOf("central",
                        StringComparison.OrdinalIgnoreCase) >= 0,
                    "genuine multi-star row blocked when unavailable: " + multiRow.StateKey + " " + multiRow.ReasonEn);
                Require(CompatibilityReport.BuildDiagnosticSummary(false)
                        .Contains("CentralMultiStarPhysics | state=blocked | reason=central-unverified"),
                    "multi-star summary keeps central-unverified reason");
                bool blocked = false;
                try { P2Runtime.RequireCompatibilityForWorld(multiContract); }
                catch (TitanWorlds.Validation.TitanWorldsGenerationException e)
                {
                    blocked = e.Stage == "Compatibility";
                }
                Require(blocked, "system guard still refuses multi-star while unavailable");
                SetCentralCompatibilityForTest(true, "environment-damage", "");
                CompatibilityReportSnapshot multiEnabled = CompatibilityReport.BuildSnapshot();
                Require(multiEnabled.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics).StateKey == "enabled",
                    "genuine multi-star row enabled after capability recovery");

                // Menu demo is waiting; vanilla keeps the native path; neither is inferred single-star.
                DSPGame.IsMenuDemo = true;
                CompatibilityReportSnapshot menu = CompatibilityReport.BuildSnapshot();
                Require(menu.WorldKey == "menu-demo" &&
                    menu.Rows.Single(r => r.Feature == FeatureId.LoadingWaitDraw).StateKey == "waiting-world" &&
                    menu.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics).StateKey != "not-applicable",
                    "menu demo keeps waiting state and is not inferred single-star");
                DSPGame.IsMenuDemo = false;
                P2Runtime.PublishWorld(null);
                GameMain.data = new GameData { galaxy = new GalaxyData() };
                SetCentralCompatibilityForTest(false, "", "review3 fixture");
                CompatibilityReportSnapshot vanilla = CompatibilityReport.BuildSnapshot();
                Require(vanilla.WorldKey == "vanilla" &&
                    vanilla.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics).StateKey == "native" &&
                    CompatibilityReport.BuildDiagnosticSummary(false)
                        .Contains("CentralMultiStarPhysics | state=native | reason=native-world"),
                    "ordinary world keeps native central row");
                GameMain.data = null;
                P2Runtime.PublishWorld(singleGalaxy);
                AssertSingleStarUnavailable("ReleaseCompat world switch");
                SetCentralCompatibilityForTest(true, "environment-damage", "");
                Require(CompatibilityReport.BuildSnapshot().Rows.Single(r =>
                        r.Feature == FeatureId.CentralMultiStarPhysics).StateKey == "not-applicable",
                    "single-star row remains not-applicable after recovery");
            }
            finally
            {
                foreach (GalaxyData galaxy in galaxies) P2Runtime.UnregisterWorld(galaxy);
                P2Runtime.PublishWorld(null);
                GameMain.data = previousData;
                DSPGame.IsMenuDemo = previousMenuDemo;
                SetPluginActiveForTest(previousActive);
                SetCentralCompatibilityForTest(previousCentralAvailable,
                    previousCentralVariant, previousCentralReason);
                TitanWorldsPlugin.Identity = previousIdentity;
                FeatureCompatibility.Publish(previousEvaluation);
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
            }
        }

        private static void SetCentralCompatibilityForTest(bool available, string variant, string reason)
        {
            MethodInfo method = typeof(TitanWorldsPlugin).GetMethod("SetCentralCompatibility",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Require(method != null, "central compatibility setter available");
            method.Invoke(null, new object[] { available, variant, reason });
        }

        private static void AssertSingleStarUnavailable(string label)
        {
            const string reasonEn = "the current world is not a central multi-star world.";
            const string reasonZh = "当前世界不是中心多星世界。";
            CompatibilityReportSnapshot snapshot = CompatibilityReport.BuildSnapshot();
            CompatibilityRow row = snapshot.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics);
            Require(snapshot.WorldKey == "expanded" && row.StateKey == "not-applicable" &&
                row.ReasonEn == reasonEn && row.ReasonZh == reasonZh,
                label + ": expected scene not-applicable with separate global note, got " +
                row.StateKey + " " + row.ReasonEn + " / " + row.ReasonZh);
            foreach (bool zh in new[] { false, true })
            {
                string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                string display = CompatibilityReport.BuildDisplayText(zh);
                Require(summary.Contains("CentralMultiStarPhysics | state=not-applicable | reason=scene-not-applicable") &&
                    !summary.Contains("CentralMultiStarPhysics | state=blocked"),
                    label + ": summary row stays scene not-applicable");
                Require(zh
                        ? summary.Contains("需要中心多星的世界当前不可用") && display.Contains("需要中心多星的世界当前不可用")
                        : summary.Contains("Worlds that require central multi-star are currently unavailable") &&
                          display.Contains("Worlds that require central multi-star are currently unavailable"),
                    label + ": bilingual summary and display carry the separate global notice");
            }
        }

        private static void UiHooksInstall()
        {
            int expected = 0;
            foreach (Type type in new[] { typeof(UIMainMenu), typeof(UIEscMenu) })
            {
                foreach (string name in new[] { "_OnOpen", "_OnClose" })
                {
                    MethodInfo method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic |
                        BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                    Require(method != null, type.Name + "." + name + " mount point exists");
                    expected++;
                }
                if (type.GetMethod("_OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic |
                        BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null) != null)
                    expected++;
            }
            var harmony = new Harmony("tw.test.uiHooks");
            try
            {
                TitanWorlds.UI.CompatibilityUi.InstallHooks(harmony);
                Require(harmony.GetPatchedMethods().Count() == expected,
                    "UI hooks install on available _OnOpen/_OnClose/_OnDestroy methods: " +
                    harmony.GetPatchedMethods().Count() + " vs " + expected);
            }
            finally { harmony.UnpatchSelf(); }
        }

        private static PatchGroupPlan SimplePlan(string owner, FeatureId feature, MethodBase target,
            bool failBeforePatch, bool failAfterLast, bool cleanupFails)
        {
            bool isA = target.Name == nameof(TransactionFixture.TargetA);
            return new PatchGroupPlan
            {
                Feature = feature,
                Owner = owner,
                TargetMethods = new[] { target },
                ConflictMethods = new[] { target },
                ExpectedPatchedMethods = 1,
                Apply = (harmony, audit) =>
                {
                    if (failBeforePatch) throw new InvalidOperationException("failed at first install point");
                    harmony.Patch(target, postfix: new HarmonyMethod(FindMethod(
                        typeof(TransactionFixture), nameof(TransactionFixture.ResultPostfix))));
                    if (isA) TransactionFixture.StateA = 1;
                    else TransactionFixture.StateB = 1;
                    if (failAfterLast) throw new InvalidOperationException("failed at last install point");
                },
                CleanupOverride = cleanupFails
                    ? (Func<Harmony, bool>)(h => false)
                    : (Func<Harmony, bool>)(h =>
                    {
                        if (HasOwner(target, owner)) h.Unpatch(target, HarmonyPatchType.All, owner);
                        if (isA) TransactionFixture.StateA = 0;
                        else TransactionFixture.StateB = 0;
                        return true;
                    })
            };
        }

        private static bool HasOwner(MethodBase method, string owner)
        {
            Patches info = Harmony.GetPatchInfo(method);
            return info != null && info.Owners.Contains(owner);
        }

        private static int OwnerEntryCount(MethodBase method, string owner)
        {
            Patches info = Harmony.GetPatchInfo(method);
            if (info == null) return 0;
            return info.Prefixes.Count(p => p.owner == owner) + info.Postfixes.Count(p => p.owner == owner) +
                info.Transpilers.Count(p => p.owner == owner) + info.Finalizers.Count(p => p.owner == owner);
        }

        private static bool SetPluginActiveForTest(bool value)
        {
            FieldInfo field = typeof(TitanWorldsPlugin).GetField("<IsActive>k__BackingField",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null) return false;
            field.SetValue(null, value);
            return true;
        }

        private static MethodInfo FindMethod(Type type, string name) =>
            type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null)
            ?? type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void NativeTerrainNoiseHarmonyChecks()
        {
            string nativePath = FindNativeLibraryForCompat();
            var previousIdentity = TitanWorldsPlugin.Identity;
            var previousEval = FeatureCompatibility.Current;
            OptionalPatchGroups.ResetForTests();
            var foreign = new Harmony("foreign.terrain.conflict");
            var reliefHarmony = new Harmony(TitanWorldsPlugin.Guid);
            try
            {
                BuildIdentity id = RealBuildIdentity();
                TitanWorldsPlugin.Identity = id;
                FeatureCompatibility.Publish(FeatureCompatibility.Evaluate(id, true));

                MethodInfo build = typeof(OptionalPatchGroups).GetMethod("BuildProductionPlanCore",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Require(build != null, "BuildProductionPlanCore exists");
                var plan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.NativeTerrainNoise });
                int expectedTargets = NativeTerrainNoisePatches.AllTargetMethods().Length;
                Require(plan != null && expectedTargets >= 4 && plan.TargetMethods.Length == expectedTargets &&
                    plan.ExpectedPatchedMethods == expectedTargets && plan.ExpectedMatches == expectedTargets && plan.ExpectedRewrites == expectedTargets &&
                    plan.ExtraValidation != null,
                    "NativeTerrainNoise production plan shape mismatch");

                // Enforce full-signature set equality between VerifiedFeatureProfiles and declared conflict methods.
                FeatureBaselineProfile profile = VerifiedFeatureProfiles.Baselines.Single(
                    p => p.Feature == FeatureId.NativeTerrainNoise && p.Build == VerifiedFeatureProfiles.Build29659);
                var profileKeys = new HashSet<string>(profile.Methods.Select(m => m.Key), StringComparer.Ordinal);
                var coveredKeys = new HashSet<string>(
                    NativeTerrainNoisePatches.AllDeclaredConflictMethods().Select(MethodFingerprint.MethodKey),
                    StringComparer.Ordinal);
                Require(profileKeys.SetEquals(coveredKeys),
                    "NativeTerrainNoise conflict set mismatch: missing=[" + string.Join(",", profileKeys.Except(coveredKeys)) +
                    "] extra=[" + string.Join(",", coveredKeys.Except(profileKeys)) + "]");

                // Unavailable native library blocks installation cleanly.
                NativeAccel.ResetForTests("off", libraryPathOverride: nativePath);
                PatchGroupState disabledState = OptionalPatchGroups.InstallPlan(plan, retry: true);
                Require(!disabledState.Installed && !disabledState.Available &&
                    !OptionalPatchGroups.IsAvailable(FeatureId.NativeTerrainNoise),
                    "NativeTerrainNoise must not install when native terrain is disabled");

                // Loaded DLL with zero active terrain algorithms must NOT claim terrain acceleration.
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
                NativeTerrainNoisePatches.MarkUninstalled();
                string inactiveSummary = NativeAccel.SafeBackendSummary();
                Require(inactiveSummary.Contains("grp=off") && inactiveSummary.Contains("algos=none"),
                    "SafeBackendSummary must report grp=off, algos=none when uninstalled: " + inactiveSummary);

                // Foreign patch on each shared dependency (Noise, dot, Levelize2, Levelize3) rejects installation
                // and leaves foreign patch untouched + executing.
                MethodBase[] sharedTargets =
                {
                    typeof(SimplexNoise).GetMethod(nameof(SimplexNoise.Noise),
                        new[] { typeof(double), typeof(double), typeof(double) }),
                    typeof(SimplexNoise).GetMethod("dot", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new[] { typeof(SimplexNoise.Grad), typeof(double), typeof(double), typeof(double) }, null),
                    typeof(Maths).GetMethod(nameof(Maths.Levelize2), new[] { typeof(double), typeof(double), typeof(double) }),
                    typeof(Maths).GetMethod(nameof(Maths.Levelize3), new[] { typeof(double), typeof(double), typeof(double) })
                };
                string ownOwner = OptionalPatchGroups.OwnerFor(FeatureId.NativeTerrainNoise);
                foreach (MethodBase dep in sharedTargets)
                {
                    Require(dep != null, "Expected shared dependency method");
                    foreign.Patch(dep, prefix: new HarmonyMethod(FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.VoidPrefix))));
                    var freshPlan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.NativeTerrainNoise });
                    PatchGroupState conflictState = OptionalPatchGroups.InstallPlan(freshPlan, retry: true);
                    Require(!conflictState.Installed && conflictState.FailureReason != null &&
                        conflictState.FailureReason.Contains("third-party patch conflict") &&
                        OptionalPatchGroups.ConflictPlugins().Contains("foreign.terrain.conflict"),
                        "Shared conflict on " + dep.Name + " must reject NativeTerrainNoise: " + conflictState.FailureReason);
                    Require(HasOwner(dep, "foreign.terrain.conflict"), "foreign patch on " + dep.Name + " must remain untouched");
                    foreach (MethodBase target in freshPlan.TargetMethods)
                        Require(!HasOwner(target, ownOwner), "conflict must leave zero NativeTerrainNoise patches on " + target.DeclaringType.Name);
                    foreign.UnpatchSelf();
                }

                // Private per-algorithm conflict on PlanetAlgorithm1 isolates ONLY Algo1; 2, 4, 8 install and relief stays intact.
                MethodBase algo1Method = typeof(PlanetAlgorithm1).GetMethod(nameof(PlanetAlgorithm.GenerateTerrain),
                    new[] { typeof(double), typeof(double) });
                ScaledTerrainReliefPatches.Install(reliefHarmony);
                foreign.Patch(algo1Method, prefix: new HarmonyMethod(FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.VoidPrefix))));
                var partialPlan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.NativeTerrainNoise });
                PatchGroupState partialState = OptionalPatchGroups.InstallPlan(partialPlan, retry: true);
                Require(partialState.Installed && partialState.Available &&
                    partialPlan.TargetMethods.Length == expectedTargets - 1 &&
                    !HasOwner(algo1Method, ownOwner) && HasOwner(algo1Method, "foreign.terrain.conflict") &&
                    (NativeTerrainNoisePatches.ActiveAlgoMask & (1 << 1)) == 0 &&
                    (NativeTerrainNoisePatches.ActiveAlgoMask & (1 << 2)) != 0 &&
                    (NativeTerrainNoisePatches.ActiveAlgoMask & (1 << 4)) != 0 &&
                    (NativeTerrainNoisePatches.ActiveAlgoMask & (1 << 8)) != 0,
                    "Private Algo1 conflict must isolate only Algo1: " + partialState.FailureReason + " mask=" + NativeTerrainNoisePatches.ActiveAlgoMask);
                Require(OptionalPatchGroups.UninstallAll() && !OptionalPatchGroups.ResidualPatchesBlockWorlds, "cleanup after partial install");
                foreign.UnpatchSelf();

                // Removing foreign patch allows clean full install alongside ScaledTerrainReliefPatches.
                plan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.NativeTerrainNoise });
                PatchGroupState installed = OptionalPatchGroups.InstallPlan(plan, retry: true);
                Require(installed.Installed && installed.Available &&
                    OptionalPatchGroups.IsAvailable(FeatureId.NativeTerrainNoise),
                    "NativeTerrainNoise install alongside relief patches failed: " + installed.FailureReason);
                foreach (MethodBase target in plan.TargetMethods)
                {
                    Require(HasOwner(target, ownOwner) && HasOwner(target, TitanWorldsPlugin.Guid),
                        "expected both NativeTerrainNoise and relief patch owners on " + target.DeclaringType.Name);
                }

                // Late foreign patch on shared dependency (Maths.Levelize3) disables whole group during RevalidateBeforeLoad.
                MethodBase lev3 = typeof(Maths).GetMethod(nameof(Maths.Levelize3), new[] { typeof(double), typeof(double), typeof(double) });
                foreign.Patch(lev3, prefix: new HarmonyMethod(FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.VoidPrefix))));
                OptionalPatchGroups.RevalidateBeforeLoad();
                Require(!installed.Installed && !OptionalPatchGroups.IsAvailable(FeatureId.NativeTerrainNoise) &&
                    HasOwner(lev3, "foreign.terrain.conflict") &&
                    NativeTerrainNoisePatches.ActiveAlgoMask == 0,
                    "Late Levelize3 conflict must disable NativeTerrainNoise during RevalidateBeforeLoad");
                foreach (MethodBase target in plan.TargetMethods)
                {
                    Require(!HasOwner(target, ownOwner), "RevalidateBeforeLoad left residue on " + target.DeclaringType.Name);
                    Require(HasOwner(target, TitanWorldsPlugin.Guid), "RevalidateBeforeLoad must keep relief patch on " + target.DeclaringType.Name);
                }
                foreign.UnpatchSelf();

                // Reinstall and test late private conflict on Algo1 only isolates Algo1 while 2/4/8 stay active.
                plan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.NativeTerrainNoise });
                installed = OptionalPatchGroups.InstallPlan(plan, retry: true);
                Require(installed.Installed, "Reinstall after late conflict failed: " + installed.FailureReason);
                foreign.Patch(algo1Method, prefix: new HarmonyMethod(FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.VoidPrefix))));
                OptionalPatchGroups.RevalidateBeforeLoad();
                Require(installed.Installed && OptionalPatchGroups.IsAvailable(FeatureId.NativeTerrainNoise) &&
                    !HasOwner(algo1Method, ownOwner) && HasOwner(algo1Method, "foreign.terrain.conflict") &&
                    (NativeTerrainNoisePatches.ActiveAlgoMask & (1 << 1)) == 0 &&
                    (NativeTerrainNoisePatches.ActiveAlgoMask & (1 << 2)) != 0,
                    "Late private Algo1 conflict must isolate only Algo1");
                foreign.UnpatchSelf();

                // Uninstall removes only NativeTerrainNoise with zero residue while keeping relief patches intact.
                Require(OptionalPatchGroups.UninstallAll() && !OptionalPatchGroups.ResidualPatchesBlockWorlds &&
                    !OptionalPatchGroups.IsAvailable(FeatureId.NativeTerrainNoise),
                    "NativeTerrainNoise uninstall must leave zero residual patches");
                foreach (MethodBase target in plan.TargetMethods)
                {
                    Require(!HasOwner(target, ownOwner), "uninstall left residue on " + target.DeclaringType.Name);
                    Require(HasOwner(target, TitanWorldsPlugin.Guid), "uninstall must preserve relief patches on " + target.DeclaringType.Name);
                }

                Console.WriteLine("PASS release DLL NativeTerrainNoise Harmony lifecycle (full-sig set, dot/Levelize2/Levelize3 conflicts, Algo1 isolation, late revalidate, relief composition, clean uninstall)");

                // NativeQueryHeight purity check: any foreign owner on QueryHeight/PositionHash/trans disables native height bypass.
                var qhRaw = new PlanetRawData(20);
                Require(AreaVeinClusters.IsPureNativeQueryHeight(qhRaw), "Unpatched PlanetRawData must satisfy NativeQueryHeight purity");
                foreach (MethodBase m in new MethodBase[]
                {
                    typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.QueryHeight), new[] { typeof(UnityEngine.Vector3) }),
                    typeof(PlanetRawData).GetMethod("PositionHash", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(UnityEngine.Vector3), typeof(int) }, null),
                    typeof(PlanetRawData).GetMethod("trans", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(float), typeof(int) }, null),
                })
                {
                    Require(m != null, "Expected QueryHeight dependency method");
                    foreign.Patch(m, prefix: new HarmonyMethod(FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.VoidPrefix))));
                    Require(!AreaVeinClusters.IsPureNativeQueryHeight(qhRaw), "Foreign hook on " + m.Name + " must disable NativeQueryHeight purity");
                    foreign.UnpatchSelf();
                }
                Require(AreaVeinClusters.IsPureNativeQueryHeight(qhRaw), "Removing foreign QueryHeight hooks restores purity");
                Console.WriteLine("PASS release DLL NativeQueryHeight purity checks (live Mono AfterNative test runs in NativeB verify-zip)");
            }
            finally
            {
                foreign.UnpatchSelf();
                OptionalPatchGroups.UninstallAll();
                OptionalPatchGroups.ResetForTests();
                reliefHarmony.UnpatchSelf();
                TitanWorldsPlugin.Identity = previousIdentity;
                FeatureCompatibility.Publish(previousEval);
                NativeAccel.ResetForTests("auto", libraryPathOverride: nativePath);
            }
        }

        private static string FindNativeLibraryForCompat()
        {
            string besidePlugin = Path.Combine(
                Path.GetDirectoryName(typeof(TitanWorldsPlugin).Assembly.Location) ?? "",
                "TitanWorlds.Native.dll");
            if (File.Exists(besidePlugin)) return besidePlugin;
            DirectoryInfo dir = new DirectoryInfo(Path.GetDirectoryName(typeof(CompatibilityReleaseChecks).Assembly.Location) ?? ".");
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                string dist = Path.Combine(dir.FullName, "dist", "TitanWorlds", "TitanWorlds.Native.dll");
                if (File.Exists(dist)) return dist;
                string built = Path.Combine(dir.FullName, "native", "TitanWorlds.Native", "out", "TitanWorlds.Native.dll");
                if (File.Exists(built)) return built;
            }
            throw new FileNotFoundException("TitanWorlds.Native.dll was not found for ReleaseCompat.");
        }

        private static BuildIdentity RealBuildIdentity()
        {
            var game = typeof(GameData).Assembly;
            string sha;
            using (var stream = File.OpenRead(game.Location))
            using (var hash = System.Security.Cryptography.SHA256.Create())
                sha = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            bool baseline = sha == GameBuildIdentity.PreviousAssemblySha256;
            Require(baseline || sha == GameBuildIdentity.ExpectedAssemblySha256,
                "ReleaseCompat NativeTerrainNoise checks require an audited DSP copy");
            int build = baseline ? 29151 : 29659;
            return new BuildIdentity
            {
                StaticVerified = true,
                AssemblySha256 = sha,
                AssemblyMvid = game.ManifestModule.ModuleVersionId.ToString(),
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

        internal static class TransactionFixture
        {
            public static int StateA;
            public static int StateB;
            public static int TargetA(int x) => x + 1;
            public static int TargetB(int x) => x + 2;
            public static bool ResultPrefix(int x, ref int __result) { __result = x * 10; return false; }
            public static void ResultPostfix(ref int __result) { __result = -99; }
            public static void VoidPrefix() { }
        }
    }
}
#endif
