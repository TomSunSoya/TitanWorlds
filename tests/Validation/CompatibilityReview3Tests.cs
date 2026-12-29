using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class CompatibilityReview3Tests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("review 3: diagnostic summaries verify plugin ids from the loaded BepInEx registry and parse versions strictly",
                P5DysonUiTests.WithReferences(VerifiedDiagnosticSummary));
            run("review 3: compatibility logs sanitize exceptions, versions and warnings on real BepInEx LogEvent",
                P5DysonUiTests.WithReferences(() =>
                {
                    CompatibilityLogChecks.Run(method =>
                    {
                        var ops = new CompatibilityLogChecks.IlOperands();
                        foreach (HarmonyLib.CodeInstruction instr in P5DysonUiTests.OriginalInstructions(method))
                        {
                            if (instr.operand is MethodInfo call)
                                ops.Calls.Add(new KeyValuePair<string, string>(call.DeclaringType?.FullName ?? "", call.Name));
                            else if (instr.operand is string s)
                                ops.Strings.Add(s);
                        }
                        return ops;
                    }, patchMethods: false);
                    // Exercise real Harmony detours with the shipped loader on the desktop CLR.
                    CompatInstructionStream.RunReleaseHost();
                }));
            run("review 3: central report row is scene not-applicable for single-star expanded worlds and separates global availability",
                P5DysonUiTests.WithReferences(CentralApplicabilityReport));
        }

        private static void VerifiedDiagnosticSummary()
        {
            var previousIdentity = TitanWorldsPlugin.Identity;
            CompatibilityEvaluation previousEvaluation = FeatureCompatibility.Current;
            try
            {
                TitanWorldsPlugin.Identity = new BuildIdentity
                {
                    StaticVerified = true,
                    GameVersion = "0.10.35.29999",
                    UnityVersion = "2022.3.62f3c1",
                    Classification = IdentityClassification.SameSeriesUnknown,
                    GameVersionVerified = true
                };
                FeatureCompatibility.Publish(null);

                // Version fields: valid same-series unknown builds are retained;
                // malformed/injected values become a fixed placeholder everywhere.
                string validEn = CompatibilityReport.BuildDiagnosticSummary(false);
                string validZh = CompatibilityReport.BuildDiagnosticSummary(true);
                Assert(validEn.Contains("DSP: 0.10.35.29999") && validEn.Contains("Unity: 2022.3.62f3c1"),
                    "valid same-series DSP and Unity versions are preserved: " + validEn);
                Assert(validZh.Contains("DSP: 0.10.35.29999") && validZh.Contains("Unity: 2022.3.62f3c1"),
                    "valid versions are preserved in the Chinese summary");

                MethodInfo safeVersion = typeof(CompatibilityReport).GetMethod("SafeVersion",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Assert(safeVersion != null, "version parser available");
                Assert((string)safeVersion.Invoke(null, new object[] { "1.1.4", 3 }) == "1.1.4" &&
                    (string)safeVersion.Invoke(null, new object[] { "1.1.4.0", 3 }) == "unverified" &&
                    (string)safeVersion.Invoke(null, new object[] { null, 3 }) == "unknown" &&
                    (string)safeVersion.Invoke(null, new object[] { "seed-24681357", 3 }) == "unverified",
                    "plugin version format validated strictly with fixed placeholders");

                foreach (string bad in new[]
                {
                    "seed-24681357", "DemoUser", "Fixture.dsv", "0.10.35.29999\r\nDemoUser",
                    "C:\\Users\\DemoUser\\Fixture.dsv", "2022.3.62f3c1-DemoUser",
                    "2022.3.62x3", "2022.3.62f3c"
                })
                {
                    var injected = new BuildIdentity
                    {
                        StaticVerified = true,
                        GameVersion = bad,
                        UnityVersion = bad,
                        Classification = IdentityClassification.SameSeriesUnknown,
                        GameVersionVerified = true
                    };
                    TitanWorldsPlugin.Identity = injected;
                    foreach (bool zh in new[] { false, true })
                    {
                        string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                        string display = CompatibilityReport.BuildDisplayText(zh);
                        foreach (string forbidden in new[] { "seed-24681357", "DemoUser", "Fixture.dsv", "\r", "\n" })
                        {
                            if (forbidden == "\n" || forbidden == "\r") continue;
                            Assert(!summary.Contains(forbidden) && !display.Contains(forbidden),
                                "malformed version leaked into summary/display: " + forbidden);
                        }
                        Assert(summary.Contains("DSP: unverified") && summary.Contains("Unity: unverified"),
                            "malformed versions use the fixed placeholder: " + summary);
                    }
                }
                TitanWorldsPlugin.Identity = new BuildIdentity
                {
                    StaticVerified = true,
                    GameVersion = "seed-24681357",
                    UnityVersion = "C:\\Users\\DemoUser\\Fixture.dsv",
                    Classification = IdentityClassification.ExactTested,
                    GameVersionVerified = true
                };
                string exactBad = CompatibilityReport.BuildDiagnosticSummary(false);
                Assert(exactBad.Contains("tested build unverified") && !exactBad.Contains("seed-24681357") &&
                    !exactBad.Contains("DemoUser"),
                    "exact identity text only uses the validated placeholder: " + exactBad);
                string notice = CompatibilityReport.NoticeText(TitanWorldsPlugin.Identity,
                    new CompatibilityEvaluation { Classification = IdentityClassification.SameSeriesUnknown }, false);
                Assert(notice != null && notice.Contains("unverified") && !notice.Contains("seed-24681357") &&
                    !notice.Contains("DemoUser"), "compatibility notice uses only validated version text: " + notice);
                TitanWorldsPlugin.Identity = new BuildIdentity
                {
                    StaticVerified = true,
                    GameVersion = "0.10.35.29999",
                    UnityVersion = "2022.3.62f3c1",
                    Classification = IdentityClassification.SameSeriesUnknown,
                    GameVersionVerified = true
                };

                // Recorded Harmony conflict owners (the ReleaseCompat fixture drives
                // the same summary through real Harmony patches) stay available
                // internally; output only shows verified canonical GUIDs from the
                // loaded BepInEx registry.
                string[] badOwners =
                {
                    "DemoUser",
                    "DemoUser.MyFactory.dsv.seed-24681357",
                    "Fixture.dsv",
                    "seed-24681357",
                    "normal.unregistered.plugin",
                    "C:\\Users\\DemoUser\\config.json",
                    "C:\\Users\\DemoUser\\Fixture.dsv\r\nseed-24681357"
                };
                foreach (string owner in badOwners)
                {
                    WithConflictOwner(owner, () =>
                    {
                        Assert(OptionalPatchGroups.ConflictPlugins().Contains(owner),
                            "raw owner must remain available for internal conflict detection: " + owner);
                        foreach (bool zh in new[] { false, true })
                        {
                            string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                            string display = CompatibilityReport.BuildDisplayText(zh);
                            Assert(summary.Contains("unverified-plugin"),
                                "unregistered/unsafe owner must be redacted in summary: " + owner);
                            foreach (string forbidden in new[]
                            {
                                "DemoUser", "MyFactory", "Fixture.dsv", "seed-24681357",
                                "normal.unregistered.plugin", "C:\\Users", "config.json", "\r", "\n"
                            })
                            {
                                if (forbidden == "\n" || forbidden == "\r") continue;
                                Assert(!summary.Contains(forbidden) && !display.Contains(forbidden),
                                    "raw owner leaked into output: " + forbidden);
                            }
                        }
                    });
                }

                // A synthetic plugin registered in the real Chainloader registry
                // is accepted by its exact canonical GUID only.
                WithPluginRegistry(true, new[] { "valid.plugin_1" }, null, () =>
                {
                    WithConflictOwner("valid.plugin_1", () =>
                    {
                        string en = CompatibilityReport.BuildDiagnosticSummary(false);
                        string zh = CompatibilityReport.BuildDiagnosticSummary(true);
                        Assert(en.Contains("Conflicting plugin ids: valid.plugin_1") &&
                            zh.Contains("valid.plugin_1") && !en.Contains("unverified-plugin") &&
                            !zh.Contains("unverified-plugin"),
                            "registered canonical GUID remains diagnosable: " + en + zh);
                        Assert(RegexMatchesSummaryRows(en), "summary keeps fixed state/reason codes");
                    });
                });

                // Registry not ready -> fixed unverified marker.
                WithPluginRegistry(false, new[] { "valid.plugin_1" }, null, () =>
                {
                    WithConflictOwner("valid.plugin_1", () =>
                    {
                        string en = CompatibilityReport.BuildDiagnosticSummary(false);
                        Assert(en.Contains("unverified-plugin") && !en.Contains("valid.plugin_1"),
                            "registry-not-ready GUID is redacted: " + en);
                    });
                });

                // Ambiguous registry entries sharing one metadata GUID -> unverified.
                WithPluginRegistry(true, new[] { "valid.plugin_1" },
                    new Dictionary<string, string> { ["alias.plugin_1"] = "valid.plugin_1" }, () =>
                    {
                        WithConflictOwner("valid.plugin_1", () =>
                        {
                            string en = CompatibilityReport.BuildDiagnosticSummary(false);
                            Assert(en.Contains("unverified-plugin") && !en.Contains("valid.plugin_1"),
                                "ambiguous registry identity is redacted: " + en);
                        });
                    });

                // Malformed/null registry entry behaves as unavailable query.
                WithPluginRegistry(true, new[] { "valid.plugin_1" }, null, () =>
                {
                    Chainloader.PluginInfos["valid.plugin_1"] = null;
                    WithConflictOwner("valid.plugin_1", () =>
                    {
                        string en = CompatibilityReport.BuildDiagnosticSummary(false);
                        Assert(en.Contains("unverified-plugin") && !en.Contains("valid.plugin_1"),
                            "null/malformed registry entry is redacted: " + en);
                    });
                });

                // Log and display output never carry raw exception text from reasons or summaries.
                string[] leakedReasons =
                {
                    "synthetic failure DemoUser Fixture.dsv seed-24681357 config",
                    "C:\\Users\\DemoUser\\AppData\\config.json\r\nseed-24681357"
                };
                foreach (string leaked in leakedReasons)
                {
                    WithConflictOwner("normal.unregistered.plugin", () =>
                    {
                        var injectedEvaluation = new CompatibilityEvaluation
                        {
                            Classification = IdentityClassification.ExactTested,
                            Summary = leaked,
                            Features = new[]
                            {
                                new FeatureDecision
                                {
                                    Feature = FeatureId.SingleInputSmelt,
                                    State = FeatureState.Mismatch,
                                    Reason = leaked,
                                    Checkpoint = leaked
                                }
                            }
                        };
                        string log = CompatibilityReport.BuildLogSummaryLine(injectedEvaluation);
                        Assert(log.Contains("TW_COMPATIBILITY classification=ExactTested") &&
                            !log.Contains("DemoUser") && !log.Contains("Fixture.dsv") &&
                            !log.Contains("seed-24681357") && !log.Contains("config"),
                            "compatibility log drops raw summary/exception content: " + log);
                        FeatureCompatibility.Publish(injectedEvaluation);
                        try
                        {
                            foreach (bool zh in new[] { false, true })
                            {
                                string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                                string display = CompatibilityReport.BuildDisplayText(zh);
                                foreach (string forbidden in new[]
                                {
                                    "DemoUser", "Fixture.dsv", "seed-24681357", "config",
                                    "synthetic failure", "AppData"
                                })
                                    Assert(!summary.Contains(forbidden) && !display.Contains(forbidden),
                                        "raw reason/summary content leaked into report: " + forbidden);
                                Assert(summary.Contains("SingleInputSmelt | state=native | reason=dependency-mismatch"),
                                    "fixed reason code remains diagnosable");
                                Assert(zh
                                        ? display.Contains("实际加载的方法体或字段布局与已验收构建不一致")
                                        : display.Contains("loaded method bodies or field layout differ from the verified build"),
                                    "fixed display reason remains diagnosable");
                            }
                        }
                        finally { FeatureCompatibility.Publish(previousEvaluation); }
                    });
                }
            }
            finally
            {
                TitanWorldsPlugin.Identity = previousIdentity;
                FeatureCompatibility.Publish(previousEvaluation);
            }
        }

        private static bool RegexMatchesSummaryRows(string en)
        {
            string[] rows = en.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToArray();
            return rows.Length == Enum.GetNames(typeof(FeatureId)).Length &&
                rows.Count(l => l.StartsWith("- GalaxySaveLock |", StringComparison.Ordinal)) == 1 && rows.All(l =>
                System.Text.RegularExpressions.Regex.IsMatch(l.TrimEnd('\r'),
                    @"^- [A-Za-z]+ \| state=[a-z-]+ \| reason=[a-z-]+$"));
        }

        private static void CentralApplicabilityReport()
        {
            var previousIdentity = TitanWorldsPlugin.Identity;
            CompatibilityEvaluation previousEvaluation = FeatureCompatibility.Current;
            GameData previousGameData = null;
            try { previousGameData = GameMain.data; } catch { }
            bool previousMenuDemo = DSPGame.IsMenuDemo;
            bool previousActive = TitanWorldsPlugin.IsActive;
            bool previousCentral = TitanWorldsPlugin.CentralPhysicsAvailable;
            string previousVariant = TitanWorldsPlugin.CentralPhysicsVariant;
            string previousReason = TitanWorldsPlugin.CentralUnavailableReason;
            var galaxies = new List<GalaxyData>();
            try
            {
                BuildIdentity identity = RealIdentity();
                TitanWorldsPlugin.Identity = identity;
                var exact = FeatureCompatibility.Evaluate(identity, true);
                FeatureCompatibility.Publish(exact);
                SetPluginActive(true);
                DSPGame.IsMenuDemo = false;
                GameMain.data = null;

                var singleGalaxy = new GalaxyData();
                var single = new P2Contract { Master = MasterDesign.CreateGalacticTemplate(1) };
                Assert(!single.NeedsCentralMultiStar, "galaxy-wide maximum one is a single-star contract");
                P2Runtime.RegisterWorld(singleGalaxy, single);
                galaxies.Add(singleGalaxy);
                P2Runtime.PublishWorld(singleGalaxy);

                // Capability available: expanded single-star row is scene not-applicable.
                SetCentral(true, "environment-damage", "");
                CompatibilityReportSnapshot available = CompatibilityReport.BuildSnapshot();
                Assert(available.WorldKey == "expanded", "single-star world reports expanded kind");
                CompatibilityRow central = Row(available);
                Assert(central.StateKey == "not-applicable" && central.StateEn == "Not applicable here" &&
                    central.StateZh == "本次不适用" &&
                    central.ReasonEn == "the current world is not a central multi-star world." &&
                    central.ReasonZh == "当前世界不是中心多星世界。",
                    "single-star expanded world shows scene not-applicable: " + central.StateKey + " " +
                    central.ReasonEn + " / " + central.ReasonZh);
                foreach (bool zh in new[] { false, true })
                {
                    string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                    Assert(summary.Contains("CentralMultiStarPhysics | state=not-applicable | reason=scene-not-applicable"),
                        "summary row is scene-not-applicable");
                    Assert(!summary.Contains("currently unavailable") && !summary.Contains("需要中心多星的世界当前不可用"),
                        "available capability has no global unavailable note");
                }

                // Capability disabled: still scene not-applicable plus separate global note.
                SetCentral(false, "", "central profile mismatch fixture");
                AssertCentralSingleStarUnavailable("capability disabled");

                // Detection mismatch: same row behavior even though the central decision failed.
                var mismatchFeatures = exact.Features.Select(f => new FeatureDecision
                {
                    Feature = f.Feature, State = f.State, Matched = f.Matched, Allowed = f.Allowed,
                    Baseline = f.Baseline, Variant = f.Variant, Reason = f.Reason, Checkpoint = f.Checkpoint
                }).ToArray();
                FeatureDecision centralMismatch = mismatchFeatures.Single(f => f.Feature == FeatureId.CentralMultiStarPhysics);
                centralMismatch.State = FeatureState.Mismatch;
                centralMismatch.Allowed = false;
                centralMismatch.Matched = false;
                centralMismatch.Reason = "central profile mismatch fixture";
                centralMismatch.Checkpoint = "central profile mismatch fixture";
                FeatureCompatibility.Publish(new CompatibilityEvaluation
                {
                    Identity = identity, Classification = exact.Classification, VersionReady = true,
                    Summary = exact.Summary, Features = mismatchFeatures
                });
                SetCentral(false, "", "central profile mismatch fixture");
                AssertCentralSingleStarUnavailable("detection mismatch");

                // Restoring the capability removes only the global note; the row remains not-applicable.
                FeatureCompatibility.Publish(exact);
                SetCentral(true, "environment-damage", "");
                CompatibilityReportSnapshot restored = CompatibilityReport.BuildSnapshot();
                central = Row(restored);
                Assert(central.StateKey == "not-applicable" &&
                    central.ReasonEn == "the current world is not a central multi-star world." &&
                    central.ReasonZh == "当前世界不是中心多星世界。",
                    "capability recovery restores the clean scene-not-applicable text");
                string restoredEn = CompatibilityReport.BuildDiagnosticSummary(false);
                string restoredZh = CompatibilityReport.BuildDiagnosticSummary(true);
                Assert(!restoredEn.Contains("currently unavailable") && !restoredZh.Contains("需要中心多星的世界当前不可用"),
                    "capability recovery clears the global unavailable note");

                // Genuine multi-star world remains blocked while unavailable and enabled after recovery.
                var multiGalaxy = new GalaxyData();
                var multi = new P2Contract { Master = MasterDesign.CreateGalacticTemplate(2) };
                Assert(multi.NeedsCentralMultiStar, "double-star galaxy-wide contract needs central physics");
                P2Runtime.RegisterWorld(multiGalaxy, multi);
                galaxies.Add(multiGalaxy);
                P2Runtime.PublishWorld(multiGalaxy);
                SetCentral(false, "", "central profile mismatch fixture");
                CompatibilityReportSnapshot multiBlocked = CompatibilityReport.BuildSnapshot();
                CompatibilityRow multiRow = Row(multiBlocked);
                Assert(multiRow.StateKey == "blocked" && multiRow.ReasonEn.IndexOf("central",
                        StringComparison.OrdinalIgnoreCase) >= 0,
                    "genuine multi-star row is blocked when capability is unavailable: " + multiRow.StateKey +
                    " " + multiRow.ReasonEn);
                foreach (bool zh in new[] { false, true })
                    Assert(CompatibilityReport.BuildDiagnosticSummary(zh)
                            .Contains("CentralMultiStarPhysics | state=blocked | reason=central-unverified"),
                        "genuine multi-star summary reason is central-unverified");
                Throws<TitanWorldsGenerationException>(() => P2Runtime.RequireCompatibilityForWorld(multi),
                    "system guard still refuses a genuine multi-star contract while unavailable");
                SetCentral(true, "environment-damage", "");
                CompatibilityReportSnapshot multiEnabled = CompatibilityReport.BuildSnapshot();
                multiRow = Row(multiEnabled);
                Assert(multiRow.StateKey == "enabled" && multiRow.StateEn == "Enabled" &&
                    multiRow.StateZh == "已启用" && multiRow.ReasonEn.Contains("Central member physics active"),
                    "genuine multi-star row is enabled after recovery: " + multiRow.StateKey + " " + multiRow.ReasonEn);

                foreach (var variant in new[] { (1, StarChoice.BlackHole), (1, StarChoice.K),
                    (17, StarChoice.BlackHole), (1, StarChoice.Auto) })
                {
                    var edited = new P2Contract { Master = MasterDesign.CreateGalacticTemplate(1),
                        Edits = new GalaxyEdits(1, 20) };
                    edited.Edits.Hosts.Add(variant.Item1, new HostEdit { HostId = variant.Item1,
                        Members = new[] { variant.Item2 }, Rolls = new int[1] });
                    var galaxy = new GalaxyData();
                    galaxies.Add(galaxy);
                    P2Runtime.RegisterWorld(galaxy, edited);
                    P2Runtime.PublishWorld(galaxy);
                    bool flyby = variant.Item1 == 1 && variant.Item2 != StarChoice.Auto;
                    Assert(!edited.NeedsCentralMultiStar && edited.RequiresCentralPhysics == flyby, "flyby applicability");
                    SetCentral(false, "", "central profile mismatch fixture");
                    var off = Row(CompatibilityReport.BuildSnapshot());
                    Assert(off.StateKey == (flyby ? "blocked" : "not-applicable"), "flyby unavailable");
                    if (flyby)
                        Assert(off.ReasonEn.Contains("flyby") && off.ReasonZh.Contains("飞越保护") &&
                            CompatibilityReport.BuildDiagnosticSummary(false).Contains(
                                "CentralMultiStarPhysics | state=blocked | reason=central-unverified"), "flyby diagnostic");
                    SetCentral(true, "environment-damage", "");
                    var on = Row(CompatibilityReport.BuildSnapshot());
                    Assert(on.StateKey == (flyby ? "enabled" : "not-applicable") &&
                        (!flyby || on.ReasonZh.Contains("飞越保护")), "flyby protection recovery");
                }

                // Switching back to single-star with capability disabled refreshes the row.
                P2Runtime.PublishWorld(singleGalaxy);
                SetCentral(false, "", "central profile mismatch fixture");
                AssertCentralSingleStarUnavailable("world switch back");

                // A freshly generated and JSON-restored single-star contract also
                // stays single-star and never becomes a central dependency.
                var generated = GalacticCentralContractTests.Generate(12345678, 20, 1);
                try
                {
                    P2Contract coldSingle = P2ContractJson.FromJson(
                        P2ContractJson.FromRoundTrip(generated.World));
                    Assert(!coldSingle.NeedsCentralMultiStar && coldSingle.Master.Stars.Length == 1,
                        "cold-restored single-star contract needs no central physics");
                    var coldGalaxy = new GalaxyData();
                    P2Runtime.RegisterWorld(coldGalaxy, coldSingle);
                    galaxies.Add(coldGalaxy);
                    P2Runtime.PublishWorld(coldGalaxy);
                    AssertCentralSingleStarUnavailable("cold single-star contract");
                }
                finally { CentralMultiStarRuntime.Unregister(generated.Galaxy); }
                P2Runtime.PublishWorld(singleGalaxy);

                // Menu demo keeps waiting rows; it is not inferred as a vanilla/single-star world.
                DSPGame.IsMenuDemo = true;
                CompatibilityReportSnapshot menu = CompatibilityReport.BuildSnapshot();
                Assert(menu.WorldKey == "menu-demo", "menu demo world kind preserved");
                Assert(menu.Rows.Single(r => r.Feature == FeatureId.LoadingWaitDraw).StateKey == "waiting-world",
                    "menu demo performance row remains waiting-world");
                Assert(Row(menu).StateKey != "not-applicable",
                    "menu demo world must not be inferred as a single-star world");
                DSPGame.IsMenuDemo = false;

                // Ordinary world keeps the native path for every row, including central, even if unavailable.
                P2Runtime.PublishWorld(null);
                GameMain.data = new GameData { galaxy = new GalaxyData() };
                SetCentral(false, "", "central profile mismatch fixture");
                CompatibilityReportSnapshot vanilla = CompatibilityReport.BuildSnapshot();
                Assert(vanilla.WorldKey == "vanilla", "ordinary world reports vanilla");
                Assert(vanilla.Rows.Single(r => r.Feature == FeatureId.LoadingWaitDraw).StateKey == "native" &&
                    Row(vanilla).StateKey == "native" && Row(vanilla).ReasonEn.Contains("ordinary"),
                    "ordinary world keeps native path including central row: " + Row(vanilla).StateKey +
                    " " + Row(vanilla).ReasonEn);
                foreach (bool zh in new[] { false, true })
                    Assert(CompatibilityReport.BuildDiagnosticSummary(zh).Contains("CentralMultiStarPhysics | state=native | reason=native-world"),
                        "ordinary world central row reports fixed native-world reason");

                // Back to an expanded single-star world: not-applicable and global unavailable while disabled.
                GameMain.data = null;
                P2Runtime.PublishWorld(singleGalaxy);
                AssertCentralSingleStarUnavailable("ordinary to single-star switch");
                SetCentral(true, "environment-damage", "");
                Assert(Row(CompatibilityReport.BuildSnapshot()).StateKey == "not-applicable",
                    "single-star row remains not-applicable after capability recovery");
            }
            finally
            {
                foreach (GalaxyData galaxy in galaxies) P2Runtime.UnregisterWorld(galaxy);
                P2Runtime.PublishWorld(null);
                P2Runtime.Clear();
                GameMain.data = previousGameData;
                DSPGame.IsMenuDemo = previousMenuDemo;
                SetPluginActive(previousActive);
                SetCentral(previousCentral, previousVariant, previousReason);
                TitanWorldsPlugin.Identity = previousIdentity;
                FeatureCompatibility.Publish(previousEvaluation);
            }
        }

        private static void AssertCentralSingleStarUnavailable(string label)
        {
            const string enReason = "the current world is not a central multi-star world.";
            const string zhReason = "当前世界不是中心多星世界。";
            CompatibilityReportSnapshot snapshot = CompatibilityReport.BuildSnapshot();
            CompatibilityRow row = Row(snapshot);
            Assert(snapshot.WorldKey == "expanded" && row.StateKey == "not-applicable" &&
                row.StateEn == "Not applicable here" && row.StateZh == "本次不适用" &&
                row.ReasonEn == enReason && row.ReasonZh == zhReason,
                label + ": single-star row must be scene-not-applicable with separate global note: " +
                row.StateKey + " " + row.ReasonEn + " / " + row.ReasonZh);
            foreach (bool zh in new[] { false, true })
            {
                string summary = CompatibilityReport.BuildDiagnosticSummary(zh);
                string display = CompatibilityReport.BuildDisplayText(zh);
                Assert(summary.Contains("CentralMultiStarPhysics | state=not-applicable | reason=scene-not-applicable"),
                    label + ": summary row must remain scene-not-applicable");
                Assert(!summary.Contains("CentralMultiStarPhysics | state=blocked"),
                    label + ": summary must not claim the entered single-star world is blocked");
                Assert(zh
                        ? summary.Contains("需要中心多星的世界当前不可用") && display.Contains("需要中心多星的世界当前不可用")
                        : summary.Contains("Worlds that require central multi-star are currently unavailable") &&
                          display.Contains("Worlds that require central multi-star are currently unavailable"),
                    label + ": bilingual summary and panel must separately report global unavailability");
            }
        }

        private static CompatibilityRow Row(CompatibilityReportSnapshot snapshot) =>
            snapshot.Rows.Single(r => r.Feature == FeatureId.CentralMultiStarPhysics);

        private static void InitializeBepInExPaths()
        {
            if (!string.IsNullOrEmpty(Paths.ConfigPath)) return;
            string managed = AppContext.GetData("TitanWorlds.Validation.ManagedDirectory") as string ?? "";
            string root = Path.Combine(Path.GetTempPath(),
                "tw-validation-bepinex-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            MethodInfo setter = typeof(Paths).GetMethod("SetExecutablePath",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert(setter != null, "synthetic BepInEx path setup available");
            setter.Invoke(null, new object[] { "tw-validation.exe", root, managed, new[] { managed } });
        }

        private static void WithPluginRegistry(bool loaded, string[] addGuids,
            Dictionary<string, string> aliases, Action action)
        {
            InitializeBepInExPaths();
            Dictionary<string, PluginInfo> infos;
            try { infos = Chainloader.PluginInfos; }
            catch (Exception e)
            {
                throw new InvalidOperationException("Chainloader initialization failed with ConfigPath=" +
                    Paths.ConfigPath + " BepInExRoot=" + Paths.BepInExRootPath + ": " + e, e);
            }
            FieldInfo loadedField = typeof(Chainloader).GetField("_loaded",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert(infos != null && loadedField != null, "real Chainloader registry/readiness field available");
            bool previousLoaded = (bool)loadedField.GetValue(null);
            var added = new List<string>();
            try
            {
                foreach (string guid in addGuids ?? Array.Empty<string>())
                {
                    infos[guid] = SyntheticPlugin(guid, "Synthetic plugin");
                    added.Add(guid);
                }
                if (aliases != null)
                {
                    foreach (var pair in aliases)
                    {
                        infos[pair.Key] = SyntheticPlugin(pair.Value, "Synthetic alias");
                        added.Add(pair.Key);
                    }
                }
                loadedField.SetValue(null, loaded);
                action();
            }
            finally
            {
                foreach (string key in added) infos.Remove(key);
                loadedField.SetValue(null, previousLoaded);
            }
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

        private static void WithConflictOwner(string owner, Action action)
        {
            FieldInfo field = typeof(OptionalPatchGroups).GetField("ObservedConflictPlugins",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert(field != null, "internal conflict owner registry available");
            var owners = (HashSet<string>)field.GetValue(null);
            Assert(owners.Add(owner), "synthetic owner added to internal conflict registry");
            try { action(); }
            finally { owners.Remove(owner); }
        }

        private static BuildIdentity RealIdentity()
        {
            var game = typeof(GameData).Assembly;
            string sha;
            using (var stream = System.IO.File.OpenRead(game.Location))
            using (var hash = System.Security.Cryptography.SHA256.Create())
                sha = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            bool baseline = sha == GameBuildIdentity.PreviousAssemblySha256;
            Assert(baseline || sha == GameBuildIdentity.ExpectedAssemblySha256,
                "review 3 tests require an audited DSP assembly copy");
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

        private static void SetPluginActive(bool value)
        {
            FieldInfo field = typeof(TitanWorldsPlugin).GetField("<IsActive>k__BackingField",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (field != null) field.SetValue(null, value);
        }

        private static void SetCentral(bool available, string variant, string reason)
        {
            TitanWorldsPlugin.SetCentralCompatibility(available, variant, reason);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Throws<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException(message);
        }
    }
}
