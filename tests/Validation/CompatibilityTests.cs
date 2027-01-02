using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static class CompatibilityTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("compatibility identity classification separates exact, same-series, pending, contradictory and unreadable builds",
                P5DysonUiTests.WithReferences(IdentityClassificationCases));
            run("method fingerprints ignore metadata renumbering and capture constants, call order and field layout",
                FingerprintInvariants);
            run("feature evaluation auto-detects whole-assembly changes and isolates smelt, order, layout and loader rewrites",
                FeatureFaultInjection);
            run("feature evaluation never merges partial matches from different audited baselines",
                NoBaselineMixing);
            run("audited profiles match the loaded real DSP assembly and can be cross-checked without the exact identity",
                P5DysonUiTests.WithReferences(RealProfileCrossCheck));
            run("first-landing profile queries the real LoadingPlanetFactoryMain scheduler and isolates missing or shifted stages",
                P5DysonUiTests.WithReferences(FirstLandingSchedulerDependency));
            run("unreadable dependency exceptions are contained to their own feature group",
                P5DysonUiTests.WithReferences(ExceptionIsolation));
            run("production patch plans resolve the exact FlattenTerrain overload without name-only ambiguity",
                P5DysonUiTests.WithReferences(ProductionPlanSignatures));
            run("error-path profile matching is restricted to exact tested builds",
                P5DysonUiTests.WithReferences(RealProfilePolicy));
            run("optional patch groups reject zero or multiple transformer matches",
                P5DysonUiTests.WithReferences(TransformerRejections));
            run("compatibility summary is local-only and excludes sensitive context",
                P5DysonUiTests.WithReferences(SummarySanitization));
            run("compatibility UI hook targets exist on UIMainMenu and UIEscMenu in the loaded DSP UI",
                P5DysonUiTests.WithReferences(UiHookTargets));
            run("the shared launcher refreshes its caption after DSP resolves the language",
                P5DysonUiTests.WithReferences(LauncherLanguageRefresh));
            run("save verification failures give localized recovery instructions without paths",
                P5DysonUiTests.WithReferences(SaveVerificationMessage));
            run("feature hot path reads one published mask and never enters the installer lock or dictionary",
                HotPathMask);
            run("smelting hot-path IL has no installer-state, Harmony or Unity-state calls",
                P5DysonUiTests.WithReferences(SmeltingHotPathIl));
            run("enabled smelting tick matches native local/remote, power, starvation and full-output accounting",
                SmeltingTickEquivalence);
            run("a full iron or copper outlet retains one paid batch until a product slot opens",
                SmeltBatchWaitingForOutput);
            run("one-item unsprayed completion matches native settlement and restart", UnsprayedCompletion);
            run("smelting threshold cache, recipe switches and parallel ticks preserve native fields",
                SmeltingCacheLifecycle);
            run("smelting depends on both power methods and consumer shape", PowerDependencies);
            run("smelting eligibility and triggers cannot leak across world changes", WorldSnapshotLifetime);
            run("new game and save load share the safe world-entry revalidation call",
                P5DysonUiTests.WithReferences(WorldEntryRevalidation));
            run("unverified central multi-star worlds are blocked before instantiation while single-star worlds remain",
                CentralWorldBlocking);
            run("galaxy-wide single star new-game design, save and cold restore avoid the central dependency",
                P5DysonUiTests.WithReferences(GalacticSingleStarRoundTrip));
            run("compatibility first notice is suppressed for exact builds and explains automatic fallbacks",
                P5DysonUiTests.WithReferences(CompatibilityNoticeText));
            CompatibilityReview3Tests.Register(run);
            NativeAccelTests.Register(run);
        }

        // ---- Identity classification ------------------------------------------

        private static void IdentityClassificationCases()
        {
            string realPath = typeof(GameData).Assembly.Location;
            string realManaged = Path.GetDirectoryName(realPath);
            var build = AuditedDspBuild.Require(typeof(GameData).Module);
            bool isBaseline = build == AuditedDspBuild.Baseline;
            int current = isBaseline ? 29151 : 29659;
            int other = isBaseline ? 29659 : 29151;
            string sha = BitConverter.ToString(SHA256.HashData(File.ReadAllBytes(realPath))).Replace("-", "");
            string unity = GameBuildIdentity.ExpectedUnityVersion;

            BuildIdentity exact = GameBuildIdentity.CheckStatic(unity, build.Mvid.ToString(), realPath, realManaged, "5.4.17.0");
            Assert(exact.Classification == IdentityClassification.AwaitingRuntimeVersion,
                "static exact build waits for runtime version before claiming exact status");
            Assert(GameBuildIdentity.EvaluateRuntimeVersion(exact, 0, 10, 35, current, "0.10.35." + current),
                "exact runtime version accepted");
            Assert(exact.Classification == IdentityClassification.ExactTested && exact.ExactBuildMatched,
                "exact identity classified as tested");

            string unknownDir = Path.Combine(Path.GetTempPath(), "tw-unknown-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(unknownDir);
            File.WriteAllBytes(Path.Combine(unknownDir, "Assembly-CSharp.dll"), new byte[] { 1, 2, 3, 4, 5 });
            BuildIdentity unknown = GameBuildIdentity.CheckStatic("2022.3.62f3c1", Guid.NewGuid().ToString(),
                "", unknownDir, "5.4.17.0");
            try
            {
                Assert(unknown.StaticVerified, "same-major unknown assembly is admitted for method detection");
                Assert(GameBuildIdentity.EvaluateRuntimeVersion(unknown, 0, 10, 35, 29200, "0.10.35.29200"),
                    "same-series unknown runtime is admitted for detection");
                Assert(unknown.Classification == IdentityClassification.SameSeriesUnknown && !unknown.ExactBuildMatched,
                    "unknown same-series build must not claim exact identity");
            }
            finally
            {
                try { Directory.Delete(unknownDir, recursive: true); } catch { }
            }

            BuildIdentity wrongMvid = GameBuildIdentity.CheckStatic(unity, Guid.NewGuid().ToString(), realPath, realManaged, "5.4.17.0");
            Assert(wrongMvid.StaticVerified && wrongMvid.Classification == IdentityClassification.Contradictory,
                "known hash with an unknown MVID is contradictory");
            BuildIdentity wrongUnity = GameBuildIdentity.CheckStatic("2022.3.99f1", build.Mvid.ToString(), realPath, realManaged, "5.4.17.0");
            Assert(wrongUnity.Classification == IdentityClassification.Contradictory,
                "known hash with a different Unity patch is contradictory");
            BuildIdentity wrongRuntime = GameBuildIdentity.CheckStatic(unity, build.Mvid.ToString(), realPath, realManaged, "5.4.17.0");
            Assert(GameBuildIdentity.EvaluateRuntimeVersion(wrongRuntime, 0, 10, 35, other, "0.10.35." + other),
                "known hash with a different same-series runtime still runs core with warning");
            Assert(wrongRuntime.Classification == IdentityClassification.Contradictory && !wrongRuntime.ExactBuildMatched,
                "known hash with the other tested runtime version is contradictory and must not auto-detect");

            BuildIdentity unreadable = GameBuildIdentity.CheckStatic(unity, build.Mvid.ToString(),
                Path.Combine(realManaged, "missing.dll"), realManaged, "5.4.17.0");
            Assert(!unreadable.StaticVerified && unreadable.Classification == IdentityClassification.Unreadable,
                "unreadable assembly classified separately");
            BuildIdentity crossSeries = GameBuildIdentity.CheckStatic("6000.0.1f1", build.Mvid.ToString(), "", realManaged, "5.4.17.0");
            Assert(!crossSeries.StaticVerified && crossSeries.Classification == IdentityClassification.UnsupportedSeries,
                "cross-series Unity rejected as unsupported");

            // Contradictory and pending identities never enable any feature, even
            // if every method body happens to match an audited profile.
            Fixture identityFixture = BuildFixture("CompatIdentityBaseline");
            FeatureBaselineProfile[] catalog = BuildCatalog(identityFixture, "29659");
            CompatibilityEvaluation contradictory = FeatureCompatibility.Evaluate(wrongRuntime, true, catalog, Source(identityFixture));
            Assert(contradictory.Features.All(f => !f.Allowed && f.State == FeatureState.IdentityBlocked),
                "contradictory identity must block every feature");
            CompatibilityEvaluation pending = FeatureCompatibility.Evaluate(unknown, false, catalog, Source(identityFixture));
            Assert(pending.Features.All(f => !f.Allowed && f.State == FeatureState.Pending),
                "pending runtime version keeps every feature pending");
        }

        // ---- Fingerprint invariants -------------------------------------------

        private static void FingerprintInvariants()
        {
            Fixture baseline = BuildFixture("FpBase");
            Fixture renumbered = BuildFixture("FpRenumbered", renumber: true);
            MethodFingerprint.Result baseSmelt = MethodFingerprint.Compute(baseline.Smelt);
            MethodFingerprint.Result reSmelt = MethodFingerprint.Compute(renumbered.Smelt);
            Assert(baseSmelt.Valid && reSmelt.Valid && baseSmelt.Key == reSmelt.Key && baseSmelt.Digest == reSmelt.Digest,
                "metadata renumbering must not change the smelt fingerprint");
            Assert(MethodFingerprint.Compute(baseline.StageB).Digest == MethodFingerprint.Compute(renumbered.StageB).Digest,
                "metadata renumbering must not change the call-order fingerprint");
            string baseShape = MethodFingerprint.ComputeFieldShape(baseline.State, new[] { "A", "B" }).Digest;
            string reShape = MethodFingerprint.ComputeFieldShape(renumbered.State, new[] { "A", "B" }).Digest;
            Assert(baseShape == reShape, "metadata renumbering must not change the field shape digest");

            Fixture changedConst = BuildFixture("FpConst", smeltConst: 8);
            Assert(MethodFingerprint.Compute(changedConst.Smelt).Digest != baseSmelt.Digest,
                "a single changed constant must change the fingerprint");
            Assert(MethodFingerprint.Compute(changedConst.StageB).Digest == MethodFingerprint.Compute(baseline.StageB).Digest,
                "unrelated method digest unchanged");

            Fixture swapped = BuildFixture("FpSwap", swapOrder: true);
            Assert(MethodFingerprint.Compute(swapped.StageB).Digest != MethodFingerprint.Compute(baseline.StageB).Digest,
                "same signature with swapped call stage order must change the fingerprint");
            Assert(MethodFingerprint.Compute(swapped.Smelt).Digest == baseSmelt.Digest,
                "swapping another method leaves smelt unchanged");

            Fixture changedLayout = BuildFixture("FpLayout", changedLayout: true);
            string layoutDigest = MethodFingerprint.ComputeFieldShape(changedLayout.State, new[] { "A", "B" }).Digest;
            Assert(layoutDigest != baseShape, "field layout change must change the shape digest");
            Assert(MethodFingerprint.ComputeFieldShape(changedLayout.State, new[] { "A", "B" }).Valid,
                "changed layout remains readable");

            Assert(MethodFingerprint.Compute(typeof(MethodFingerprintTestTargets).GetMethod(
                nameof(MethodFingerprintTestTargets.StaticReadWrite))).Valid, "read/write method decodes");
            Assert(MethodFingerprint.Compute(typeof(MethodFingerprintTestTargets).GetMethod(
                nameof(MethodFingerprintTestTargets.ExceptionMethod))).Valid, "exception region and locals decode");
            var noBody = MethodFingerprint.Compute(typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose)));
            Assert(!noBody.Valid && !string.IsNullOrEmpty(noBody.Error), "method without IL body reports invalid");

            FeatureBaselineProfile[] catalog = BuildCatalog(baseline, "29659");
            CompatibilityEvaluation evaluation = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(renumbered));
            foreach (FeatureId feature in TestedFeatures.Where(f => f != FeatureId.ProliferatorGoalRead))
                Assert(evaluation.Get(feature).Allowed, "renumbered fixture should match feature " + feature);
            Assert(evaluation.Get(FeatureId.ProliferatorGoalRead).Matched &&
                evaluation.Get(FeatureId.ProliferatorGoalRead).State == FeatureState.Restricted,
                "renumbered fixture detects the policy-restricted goal feature");
        }

        private static class MethodFingerprintTestTargets
        {
            public static int StaticReadWrite(int[] values)
            {
                values[0] = values[1] + 3;
                return values[0] * 2;
            }

            public static int ExceptionMethod(int value)
            {
                int result = 0;
                try
                {
                    if (value > 0) result = Math.Abs(value);
                    else throw new InvalidOperationException("negative");
                }
                catch (InvalidOperationException)
                {
                    result = -1;
                }
                finally
                {
                    result += 1;
                }
                return result;
            }

            public static int InterfaceMethod(int value) => value + 1;
        }

        // ---- Fault injection evaluation ---------------------------------------

        private static readonly FeatureId[] TestedFeatures =
        {
            FeatureId.LoadingWaitDraw, FeatureId.MinimapUpload, FeatureId.FlattenLocalization,
            FeatureId.SingleInputSmelt, FeatureId.ProliferatorGoalRead
        };

        private static void FeatureFaultInjection()
        {
            Fixture baseline = BuildFixture("EvalBaseline");
            FeatureBaselineProfile[] catalog = BuildCatalog(baseline, "29659");
            CompatibilityEvaluation exact = FeatureCompatibility.Evaluate(ExactIdentity(), true, catalog, Source(baseline));
            foreach (FeatureId feature in TestedFeatures)
            {
                FeatureDecision decision = exact.Get(feature);
                Assert(decision.State == FeatureState.ExactVerified && decision.Allowed && decision.Matched,
                    "baseline exact profile for " + feature);
            }

            // Whole assembly identity changed while dependencies stayed identical:
            // each feature passes independently; the goal read stays restricted.
            CompatibilityEvaluation autoSame = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(baseline));
            Assert(autoSame.Get(FeatureId.LoadingWaitDraw).State == FeatureState.AutoDetected && autoSame.Get(FeatureId.LoadingWaitDraw).Allowed,
                "unchanged feature auto-detects when only package identity changed");
            Assert(autoSame.Get(FeatureId.SingleInputSmelt).State == FeatureState.AutoDetected && autoSame.Get(FeatureId.SingleInputSmelt).Allowed,
                "smelt auto-detects when dependencies match");
            FeatureDecision goal = autoSame.Get(FeatureId.ProliferatorGoalRead);
            Assert(goal.Matched && goal.State == FeatureState.Restricted && !goal.Allowed,
                "goal read-in-place is detected but restricted on automatic builds");

            // Only the smelting constant changed: smelt falls back, others stay.
            Fixture smeltChanged = BuildFixture("EvalSmelt", smeltConst: 8);
            CompatibilityEvaluation smeltEval = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(smeltChanged));
            Assert(smeltEval.Get(FeatureId.SingleInputSmelt).State == FeatureState.Mismatch &&
                !smeltEval.Get(FeatureId.SingleInputSmelt).Allowed, "changed smelting constant must fall back");
            Assert(smeltEval.Get(FeatureId.SingleInputSmelt).Checkpoint.Contains("SmeltStep"),
                "smelt mismatch checkpoint names the changed method");
            Assert(smeltEval.Get(FeatureId.LoadingWaitDraw).Allowed && smeltEval.Get(FeatureId.MinimapUpload).Allowed &&
                smeltEval.Get(FeatureId.FlattenLocalization).Allowed,
                "independent features keep working when only smelting changed");

            // Same signature but stage order changed: minimap falls back, smelt stays.
            Fixture swapped = BuildFixture("EvalSwap", swapOrder: true);
            CompatibilityEvaluation swapEval = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(swapped));
            Assert(swapEval.Get(FeatureId.MinimapUpload).State == FeatureState.Mismatch &&
                swapEval.Get(FeatureId.MinimapUpload).Checkpoint.Contains("StageB"),
                "swapped call order must fail the minimap group");
            Assert(swapEval.Get(FeatureId.SingleInputSmelt).Allowed && swapEval.Get(FeatureId.LoadingWaitDraw).Allowed,
                "swapped stage order in one group does not block other groups");

            // Field layout changed: flattened localization falls back, methods stay.
            Fixture layout = BuildFixture("EvalLayout", changedLayout: true);
            CompatibilityEvaluation layoutEval = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(layout));
            Assert(layoutEval.Get(FeatureId.FlattenLocalization).State == FeatureState.Mismatch &&
                layoutEval.Get(FeatureId.FlattenLocalization).Checkpoint.Contains("Fixture.State"),
                "field layout change must fail the layout-dependent group");
            Assert(layoutEval.Get(FeatureId.SingleInputSmelt).Allowed && layoutEval.Get(FeatureId.LoadingWaitDraw).Allowed,
                "layout change in another type does not block independent groups");

            // Metadata renumbering passes.
            Fixture renumbered = BuildFixture("EvalRenumber", renumber: true);
            CompatibilityEvaluation reEval = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(renumbered));
            Assert(reEval.Get(FeatureId.SingleInputSmelt).Allowed && reEval.Get(FeatureId.MinimapUpload).Allowed,
                "metadata renumbering keeps features available");

            // Memory loader rewrite: exact disk identity still must verify the
            // actual loaded method bodies. Replacing one loaded method fails only
            // that group.
            Fixture rewritten = BuildFixture("EvalLoaderRewrite", smeltConst: 9);
            var rewrittenSource = new MapSource(Source(rewritten), baseline, "SmeltStep", rewritten.Smelt);
            CompatibilityEvaluation loaderEval = FeatureCompatibility.Evaluate(ExactIdentity(), true, catalog, rewrittenSource);
            Assert(loaderEval.Get(FeatureId.SingleInputSmelt).State == FeatureState.Mismatch,
                "preloader memory rewrite of one method must fail that exact profile");
            Assert(loaderEval.Get(FeatureId.LoadingWaitDraw).State == FeatureState.ExactVerified &&
                loaderEval.Get(FeatureId.MinimapUpload).State == FeatureState.ExactVerified,
                "unmodified exact groups stay verified");

            // Missing method is reported as a missing checkpoint.
            var missingSource = new MapSource(Source(baseline), baseline, "SmeltStep", null);
            CompatibilityEvaluation missingEval = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, missingSource);
            Assert(missingEval.Get(FeatureId.SingleInputSmelt).State == FeatureState.Mismatch &&
                missingEval.Get(FeatureId.SingleInputSmelt).Checkpoint.Contains("missing method"),
                "missing dependency fails explicitly");
        }

        private static void NoBaselineMixing()
        {
            Fixture baseline1 = BuildFixture("MixBase1", stageAConst: 1, swapOrder: false);
            Fixture baseline2 = BuildFixture("MixBase2", stageAConst: 2, swapOrder: true);
            Fixture hybrid = BuildFixture("MixHybrid", stageAConst: 1, swapOrder: true);
            FeatureBaselineProfile[] catalog =
            {
                MapProfile(FeatureId.MinimapUpload, "29151", "v1", baseline1, new[] { baseline1.StageA, baseline1.StageB }),
                MapProfile(FeatureId.MinimapUpload, "29659", "v2", baseline2, new[] { baseline2.StageA, baseline2.StageB })
            };
            CompatibilityEvaluation eval = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, Source(hybrid));
            Assert(eval.Get(FeatureId.MinimapUpload).State == FeatureState.Mismatch &&
                !eval.Get(FeatureId.MinimapUpload).Allowed,
                "a hybrid matching one method from each baseline must not pass");
        }

        // ---- Real audited assembly cross-checks -------------------------------

        private static void RealProfileCrossCheck()
        {
            var identity = CurrentRealIdentity();
            for (int round = 1; round <= 3; round++)
            {
                var benchmarkSource = new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                long allocationStart = GC.GetAllocatedBytesForCurrentThread();
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                FeatureCompatibility.Evaluate(identity, true, VerifiedFeatureProfiles.Baselines, benchmarkSource);
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 /
                    System.Diagnostics.Stopwatch.Frequency;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
                Console.WriteLine("TW_COMPAT_DETECT round=" + round + " build=" + identity.AssemblyBuild +
                    " ms=" + ms.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                    " allocatedBytes=" + allocated);
            }
            var source = new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly);
            CompatibilityEvaluation exact = FeatureCompatibility.Evaluate(identity, true,
                VerifiedFeatureProfiles.Baselines, source);
            foreach (FeatureId feature in Enum.GetValues(typeof(FeatureId)).Cast<FeatureId>())
            {
                FeatureDecision decision = exact.Get(feature);
                if (feature == FeatureId.GalaxySaveLock && identity.AssemblyBuild == GameBuildIdentity.PreviousGameBuild)
                {
                    Assert(!decision.Allowed && !decision.Matched, "archived builds keep the native scan lock");
                    continue;
                }
                Assert(decision.Allowed && decision.State == FeatureState.ExactVerified,
                    "real exact profile failed for " + feature + ": " + decision.State + " " + decision.Reason);
            }
            Assert(exact.Get(FeatureId.ProliferatorGoalRead).Allowed,
                "exact tested build may enable the goal read rewrite");
            Assert(exact.Get(FeatureId.CentralMultiStarPhysics).Variant ==
                (identity.AssemblyBuild == 29151 ? "legacy-flight" : "environment-damage"),
                "real central variant matches the audited build");

            CompatibilityEvaluation forced = FeatureCompatibility.Evaluate(identity, true,
                VerifiedFeatureProfiles.Baselines, source, forceAutoDetect: true);
            foreach (FeatureId feature in TestedFeatures.Where(f => f != FeatureId.ProliferatorGoalRead))
            {
                FeatureDecision decision = forced.Get(feature);
                Assert(decision.State == FeatureState.AutoDetected && decision.Allowed,
                    "real forced auto-detect failed for " + feature + ": " + decision.Reason);
            }
            Assert(forced.Get(FeatureId.ProliferatorGoalRead).State == FeatureState.Restricted &&
                !forced.Get(FeatureId.ProliferatorGoalRead).Allowed,
                "real forced auto-detect restricts the goal read rewrite");
            if (identity.AssemblyBuild == GameBuildIdentity.ExpectedGameBuild)
            {
                Assert(forced.Get(FeatureId.GalaxySaveLock).Allowed &&
                    forced.Get(FeatureId.GalaxySaveLock).State == FeatureState.AutoDetected,
                    "same-series detection must use the complete save profile");
                var profile = VerifiedFeatureProfiles.Baselines.Single(p => p.Feature == FeatureId.GalaxySaveLock);
                foreach (MethodDependency dep in profile.Methods)
                {
                    var altered = new FeatureBaselineProfile(profile.Build, profile.Feature, profile.Variant,
                        profile.Methods.Select(item => item == dep ? new MethodDependency(item.Key, new string('0', 64)) : item)
                            .ToArray(), profile.Shapes);
                    var result = FeatureCompatibility.Evaluate(identity, true, new[] { altered }, source, forceAutoDetect: true);
                    Assert(!result.Get(FeatureId.GalaxySaveLock).Allowed, "changed save dependency was allowed: " + dep.Key);
                }
            }
            FeatureDecision centralAuto = forced.Get(FeatureId.CentralMultiStarPhysics);
            Assert(centralAuto.Allowed && centralAuto.State == FeatureState.AutoDetected &&
                centralAuto.Variant == (identity.AssemblyBuild == 29151 ? "legacy-flight" : "environment-damage"),
                "real forced auto-detect selects the matching central variant");
            Assert(forced.Get(FeatureId.ModelingAdvance).Allowed, "real forced auto-detect verifies modeling");

            // Control: only the other audited build's digests may be used. Record
            // exactly which independent groups still match on the current build.
            string otherBuild = identity.AssemblyBuild == 29151 ? "29659" : "29151";
            FeatureBaselineProfile[] otherOnly = VerifiedFeatureProfiles.Baselines
                .Where(p => p.Build == otherBuild).ToArray();
            CompatibilityEvaluation control = FeatureCompatibility.Evaluate(identity, true, otherOnly, source,
                forceAutoDetect: true);
            var matched = new List<string>();
            var mismatched = new List<string>();
            foreach (FeatureId feature in Enum.GetValues(typeof(FeatureId)).Cast<FeatureId>())
            {
                FeatureDecision decision = control.Get(feature);
                if (decision.Matched) matched.Add(feature.ToString());
                else mismatched.Add(feature.ToString());
            }
            Console.WriteLine("TW_CROSS_BUILD_CONTROL current=" + identity.AssemblyBuild + " profiles=" + otherBuild +
                " matched=" + string.Join("|", matched) + " mismatched=" + string.Join("|", mismatched));
            foreach (string shared in new[]
            {
                "LoadingWaitDraw", "ModelingAdvance", "MinimapUpload", "SingleInputSmelt"
            })
                Assert(matched.Contains(shared), "shared methods should match across audited builds: " + shared);
            Assert(mismatched.Contains("FlattenLocalization"), "29659 FlattenTerrain difference must not be hidden");
            Assert(mismatched.Contains("CentralMultiStarPhysics"),
                "central physical variants must not mix across audited builds");
            Assert(control.Get(FeatureId.ProliferatorGoalRead).State == FeatureState.Restricted &&
                !control.Get(FeatureId.ProliferatorGoalRead).Allowed,
                "cross-version goal match stays restricted on automatic path");
        }

        private sealed class OverrideMethodSource : ICompatibilitySource
        {
            private readonly ICompatibilitySource _inner;
            private readonly string _key;
            private readonly MethodBase _replacement;
            internal int Queries;
            internal OverrideMethodSource(ICompatibilitySource inner, string key, MethodBase replacement)
            {
                _inner = inner; _key = key; _replacement = replacement;
            }
            public MethodBase FindMethod(string key)
            {
                if (key == _key) { Queries++; return _replacement; }
                return _inner.FindMethod(key);
            }
            public Type FindType(string typeName) => _inner.FindType(typeName);
        }

        private static void FirstLandingSchedulerDependency()
        {
            var identity = CurrentRealIdentity();
            string key = "PlanetModelingManager::LoadingPlanetFactoryMain(PlanetData)";
            Assert(VerifiedFeatureProfiles.Baselines.Where(p => p.Feature == FeatureId.FirstLandingUpload)
                .All(p => p.Methods.Any(m => m.Key == key)),
                "both FirstLandingUpload baselines must depend on LoadingPlanetFactoryMain");
            var source = new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly);
            var missing = new OverrideMethodSource(source, key, null);
            CompatibilityEvaluation missingEval = FeatureCompatibility.Evaluate(identity, true,
                VerifiedFeatureProfiles.Baselines, missing);
            FeatureDecision missingDecision = missingEval.Get(FeatureId.FirstLandingUpload);
            Assert(missing.Queries > 0 && missingDecision.State == FeatureState.Mismatch &&
                missingDecision.Checkpoint.Contains("missing method") &&
                missingDecision.Checkpoint.Contains("LoadingPlanetFactoryMain"),
                "missing loading scheduler must be queried and fail only FirstLandingUpload: " +
                missingDecision.Checkpoint);
            Assert(missingEval.Get(FeatureId.MinimapUpload).State == FeatureState.ExactVerified &&
                missingEval.Get(FeatureId.LoadingWaitDraw).State == FeatureState.ExactVerified,
                "missing loading scheduler leaves unrelated groups exact");

            MethodBase shifted = BuildShiftedLoadingScheduler();
            var changed = new OverrideMethodSource(source, key, shifted);
            CompatibilityEvaluation changedEval = FeatureCompatibility.Evaluate(identity, true,
                VerifiedFeatureProfiles.Baselines, changed);
            FeatureDecision changedDecision = changedEval.Get(FeatureId.FirstLandingUpload);
            Assert(changed.Queries > 0 && changedDecision.State == FeatureState.Mismatch &&
                changedDecision.Checkpoint.Contains("LoadingPlanetFactoryMain"),
                "changed loading stage order/sync must fail only FirstLandingUpload: " +
                changedDecision.Checkpoint);
            Assert(changedEval.Get(FeatureId.MinimapUpload).State == FeatureState.ExactVerified &&
                changedEval.Get(FeatureId.SingleInputSmelt).State == FeatureState.ExactVerified,
                "changed loading scheduler leaves unrelated groups exact");
        }

        private static MethodBase BuildShiftedLoadingScheduler()
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ShiftedLoadingScheduler"),
                AssemblyBuilderAccess.Run);
            ModuleBuilder module = assembly.DefineDynamicModule("ShiftedLoadingScheduler.dll");
            TypeBuilder type = module.DefineType("PlanetModelingManager", TypeAttributes.Public | TypeAttributes.Class);
            MethodBuilder method = type.DefineMethod("LoadingPlanetFactoryMain",
                MethodAttributes.Public | MethodAttributes.Static, typeof(void), new[] { typeof(PlanetData) });
            ILGenerator il = method.GetILGenerator();
            // A valid same-signature scheduler with a different stage/sync body.
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ret);
            return type.CreateType().GetMethod("LoadingPlanetFactoryMain",
                BindingFlags.Public | BindingFlags.Static);
        }

        private sealed class ThrowingSource : ICompatibilitySource
        {
            private readonly ICompatibilitySource _inner;
            private readonly string _methodKey;
            private readonly string _typeName;
            internal ThrowingSource(ICompatibilitySource inner, string methodKey, string typeName)
            {
                _inner = inner; _methodKey = methodKey; _typeName = typeName;
            }
            public MethodBase FindMethod(string key)
            {
                if (key == _methodKey) throw new TypeLoadException("synthetic unreadable method");
                return _inner.FindMethod(key);
            }
            public Type FindType(string typeName)
            {
                if (typeName == _typeName) throw new TypeLoadException("synthetic unreadable layout");
                return _inner.FindType(typeName);
            }
        }

        private static void ExceptionIsolation()
        {
            Fixture baseline = BuildFixture("ExceptionIsolation");
            FeatureBaselineProfile[] catalog = BuildCatalog(baseline, "29659");
            string smeltKey = MethodFingerprint.MethodKey(baseline.Smelt);
            var methodThrowing = new ThrowingSource(Source(baseline), smeltKey, null);
            CompatibilityEvaluation methodEval = FeatureCompatibility.Evaluate(AutoIdentity(), true,
                catalog, methodThrowing);
            Assert(methodEval.Get(FeatureId.SingleInputSmelt).State == FeatureState.Mismatch &&
                methodEval.Get(FeatureId.SingleInputSmelt).Checkpoint.Contains("dependency query failed") &&
                methodEval.Get(FeatureId.LoadingWaitDraw).Allowed &&
                methodEval.Get(FeatureId.MinimapUpload).Allowed,
                "method read exception must remain local and other groups usable");
            var layoutThrowing = new ThrowingSource(Source(baseline), null, baseline.State.FullName);
            CompatibilityEvaluation layoutEval = FeatureCompatibility.Evaluate(AutoIdentity(), true,
                catalog, layoutThrowing);
            Assert(layoutEval.Get(FeatureId.FlattenLocalization).State == FeatureState.Mismatch &&
                layoutEval.Get(FeatureId.FlattenLocalization).Checkpoint.Contains("layout query failed") &&
                layoutEval.Get(FeatureId.SingleInputSmelt).Allowed &&
                layoutEval.Get(FeatureId.LoadingWaitDraw).Allowed,
                "layout read exception must remain local and other groups usable: " +
                string.Join(" | ", layoutEval.Features.Select(f => f.Feature + "=" + f.State + "/" +
                    f.Checkpoint + "/" + f.Reason)));
        }

        private static void ProductionPlanSignatures()
        {
            MethodInfo build = typeof(OptionalPatchGroups).GetMethod("BuildProductionPlanCore",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert(build != null, "production plan builder exists");
            var plan = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.FlattenLocalization });
            Assert(plan != null && plan.ConflictMethods.Any(m => m != null && m.Name == "FlattenTerrain" &&
                m.GetParameters().Length == 11),
                "FlattenLocalization resolves the eleven-parameter native overload");
            Assert(DenseFactoryPerformance.FlattenTerrainMethod().GetParameters().Length == 11 &&
                DenseFactoryPerformance.FlattenTerrainMethod() == plan.ConflictMethods.First(m => m.Name == "FlattenTerrain"),
                "runtime localization conflict check shares the exact eleven-parameter signature");
            var landing = (PatchGroupPlan)build.Invoke(null, new object[] { FeatureId.FirstLandingUpload });
            Assert(landing != null && landing.ConflictMethods.Any(m => m != null && m.DeclaringType == typeof(PlanetModelingManager) &&
                m.Name == "LoadingPlanetFactoryMain" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(PlanetData)),
                "FirstLandingUpload conflicts include the verified planet factory loading scheduler");
            foreach (FeatureId feature in new[]
            {
                FeatureId.LoadingWaitDraw, FeatureId.ModelingAdvance, FeatureId.MinimapUpload,
                FeatureId.FirstLandingUpload, FeatureId.SingleInputSmelt, FeatureId.ProliferatorGoalRead
            })
            {
                object result = build.Invoke(null, new object[] { feature });
                Assert(result != null, "production plan exists for " + feature);
            }
        }

        private static void RealProfilePolicy()
        {
            var identity = CurrentRealIdentity();
            var source = new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly);
            CompatibilityEvaluation exact = FeatureCompatibility.Evaluate(identity, true,
                VerifiedFeatureProfiles.Baselines, source);
            FeatureDecision goal = exact.Get(FeatureId.ProliferatorGoalRead);
            Assert(goal.Allowed && goal.State == FeatureState.ExactVerified, "exact goal policy");
            Assert(VerifiedFeatureProfiles.Baselines.Where(p => p.Feature == FeatureId.CentralMultiStarPhysics)
                .All(p => (p.Build == "29151" && p.Variant == "legacy-flight") ||
                    (p.Build == "29659" && p.Variant == "environment-damage")),
                "central variant profiles are restricted to their audited baseline");
            Assert(VerifiedFeatureProfiles.Baselines.Count(p => p.Feature == FeatureId.ProliferatorGoalRead) == 2,
                "goal profile retains both audited baselines");
        }

        private static BuildIdentity CurrentRealIdentity()
        {
            var game = typeof(GameData).Assembly;
            string sha;
            using (var stream = File.OpenRead(game.Location))
            using (var hash = SHA256.Create())
                sha = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
            bool baseline = string.Equals(sha, GameBuildIdentity.PreviousAssemblySha256, StringComparison.OrdinalIgnoreCase);
            bool expected = string.Equals(sha, GameBuildIdentity.ExpectedAssemblySha256, StringComparison.OrdinalIgnoreCase);
            int build = baseline ? 29151 : 29659;
            Assert(baseline || expected, "tests require an audited DSP assembly copy: " + sha);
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

        // ---- Optional patch transaction tests ---------------------------------

        private static readonly BindingFlags AllStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        private static MethodInfo FindMethod(Type type, string name) =>
            type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null)
            ?? type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

        private static void OptionalGroupsTransactions()
        {
            MethodBase targetA = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetA));
            MethodBase targetB = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetB));
            var previousIdentity = TitanWorldsPlugin.Identity;
            OptionalPatchGroups.ResetForTests();
            try
            {
                Assert(TransactionFixture.TargetA(3) == 4 && TransactionFixture.TargetB(3) == 5, "fixture baseline");
                PatchGroupPlan groupB = SimplePlan("tw.test.groupB", FeatureId.ModelingAdvance, targetB, "B");
                PatchGroupState stateB = OptionalPatchGroups.InstallPlan(groupB);
                Assert(stateB.Installed && stateB.Available && TransactionFixture.TargetB(3) != 5,
                    "first group changes its target: " + stateB.FailureReason);

                // Last install point fails after the second patch was applied:
                // only this group rolls back; the other group stays active.
                PatchGroupPlan failing = SimplePlan("tw.test.groupFailLast", FeatureId.LoadingWaitDraw, targetA, "A", failAfterLast: true);
                PatchGroupState failed = OptionalPatchGroups.InstallPlan(failing);
                Assert(!failed.Installed && !failed.Available && failed.FailureReason != null &&
                    failed.FailureReason.Contains("failed at last install point"), "failure reason preserved");
                Assert(TransactionFixture.TargetA(3) == 4, "failed group restored its target behavior");
                Assert(!HasOwner(targetA, "tw.test.groupFailLast"), "no residu e on failed group target");
                Assert(HasOwner(targetB, "tw.test.groupB") && TransactionFixture.TargetB(3) != 5,
                    "independent installed group remains active after another fails");
                Assert(OptionalPatchGroups.UninstallAll(), "cleanup after last-point failure");
                Assert(TransactionFixture.TargetB(3) == 5 && !HasOwner(targetA, "tw.test.groupFailLast"),
                    "reverse cleanup restored all groups");

                OptionalPatchGroups.ResetForTests();
                // First install point fails before patching anything.
                PatchGroupPlan failFirst = SimplePlan("tw.test.groupFailFirst", FeatureId.LoadingWaitDraw, targetA, "A", failBeforePatch: true);
                PatchGroupState first = OptionalPatchGroups.InstallPlan(failFirst);
                Assert(!first.Installed && !HasOwner(targetA, "tw.test.groupFailFirst"), "first-point failure leaves no patch");

                // Uninstall failure cannot be verified: block expanded worlds until restart.
                PatchGroupPlan stuck = SimplePlan("tw.test.groupStuck", FeatureId.LoadingWaitDraw, targetA, "A", cleanupFails: true);
                PatchGroupState stuckState = OptionalPatchGroups.InstallPlan(stuck, retry: true);
                Assert(stuckState.Installed && HasOwner(targetA, "tw.test.groupStuck"), "stuck plan installed");
                Assert(!OptionalPatchGroups.UninstallAll(), "uninstall failure reported");
                Assert(OptionalPatchGroups.ResidualPatchesBlockWorlds && stuckState.Residual,
                    "unverified residue blocks worlds");
                Assert(HasOwner(targetA, "tw.test.groupStuck"), "residue remains visible");
                new Harmony("tw.test.groupStuck").UnpatchSelf();
                OptionalPatchGroups.ForgetResidualForTests();
                Assert(!OptionalPatchGroups.ResidualPatchesBlockWorlds && !HasOwner(targetA, "tw.test.groupStuck"),
                    "test cleanup restored patch state");

                // Third-party conflict fails only the conflicting group and keeps
                // the foreign patch untouched; retry after removal succeeds.
                var foreign = new Harmony("foreign.plugin.fixture");
                foreign.Patch(targetA, prefix: new HarmonyMethod(FindMethod(
                    typeof(TransactionFixture), nameof(TransactionFixture.ResultPrefix))));
                PatchGroupPlan conflicted = SimplePlan("tw.test.groupConflict", FeatureId.LoadingWaitDraw, targetA, "A");
                PatchGroupState conflictState = OptionalPatchGroups.InstallPlan(conflicted);
                Assert(!conflictState.Installed && conflictState.FailureReason.Contains("third-party patch conflict") &&
                    conflictState.FailureReason.Contains("foreign.plugin.fixture"),
                    "conflict reason names the foreign owner: " + conflictState.FailureReason);
                Assert(HasOwner(targetA, "foreign.plugin.fixture") && !HasOwner(targetA, "tw.test.groupConflict"),
                    "foreign patch kept and own group not applied");
                foreign.UnpatchSelf();
                PatchGroupState retried = OptionalPatchGroups.InstallPlan(conflicted, retry: true);
                Assert(retried.Installed && HasOwner(targetA, "tw.test.groupConflict"), "retry after conflict removal succeeds");

                // Second installation is idempotent: no duplicate patch entries.
                int before = OwnerEntryCount(targetA, "tw.test.groupConflict");
                OptionalPatchGroups.InstallPlan(conflicted);
                Assert(OwnerEntryCount(targetA, "tw.test.groupConflict") == before,
                    "second install must not duplicate patch entries");
                Assert(OptionalPatchGroups.UninstallAll(), "final cleanup");
                Assert(TransactionFixture.TargetA(3) == 4, "final cleanup restores target behavior");
            }
            finally
            {
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
                TitanWorldsPlugin.Identity = previousIdentity;
            }
        }

        private static PatchGroupPlan SimplePlan(string owner, FeatureId feature, MethodBase target, string tag,
            bool failBeforePatch = false, bool failAfterLast = false, bool cleanupFails = false)
        {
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
                    harmony.Patch(target, prefix: new HarmonyMethod(FindMethod(
                        typeof(TransactionFixture), nameof(TransactionFixture.ResultPrefix))));
                    if (failAfterLast) throw new InvalidOperationException("failed at last install point");
                },
                CleanupOverride = cleanupFails ? (Func<Harmony, bool>)(h => false) : null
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

        private static void TransformerRejections()
        {
            MethodInfo combine = typeof(ProductionSteps).GetMethod("Combine", AllStatic);
            MethodInfo map = typeof(FactoryUploads).GetMethod("Map", AllStatic);
            MethodInfo display = typeof(DenseFactoryPerformance).GetMethod("BatchDisplay", AllStatic);
            MethodInfo readInPlace = typeof(ProductionSteps).GetMethod("ReadInPlace", AllStatic);
            var needs = FindMethod(typeof(AssemblerComponent), "UpdateNeeds");
            var update = FindMethod(typeof(AssemblerComponent), "InternalUpdate");
            foreach (MethodInfo transform in new[] { combine, map, display })
            {
                Throws<InvalidOperationException>(() => InvokeTransform(transform, new List<CodeInstruction>(), null),
                    transform.Name + " must reject zero match sites");
            }
            var many = new List<CodeInstruction>();
            for (int s = 0; s < 3; s++)
            {
                many.Add(new CodeInstruction(OpCodes.Nop));
                many.Add(new CodeInstruction(OpCodes.Ldloc_0));
                many.Add(new CodeInstruction(OpCodes.Call, needs));
                many.Add(new CodeInstruction(OpCodes.Ldloc_0));
                many.Add(new CodeInstruction(OpCodes.Ldloc_1));
                many.Add(new CodeInstruction(OpCodes.Ldloc_2));
                many.Add(new CodeInstruction(OpCodes.Ldloc_3));
                many.Add(new CodeInstruction(OpCodes.Call, update));
                many.Add(new CodeInstruction(OpCodes.Nop));
            }
            Throws<InvalidOperationException>(() => InvokeTransform(combine, many, null),
                "Combine must reject more than two match sites");
            var generator = new DynamicMethod("read-test", typeof(void), Type.EmptyTypes).GetILGenerator();
            Throws<InvalidOperationException>(() => InvokeTransform(readInPlace, new List<CodeInstruction>(), generator),
                "ReadInPlace must reject zero match sites");
        }

        private static object InvokeTransform(MethodInfo transform, IEnumerable<CodeInstruction> code, ILGenerator generator)
        {
            object[] args = transform.GetParameters().Length == 1
                ? new object[] { code } : new object[] { code, generator };
            try { return transform.Invoke(null, args); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                throw new InvalidOperationException(e.InnerException.Message, e.InnerException);
            }
        }

        // ---- World guard and report -------------------------------------------

        private static void WorldGuardAndReport()
        {
            MethodBase target = FindMethod(typeof(TransactionFixture), nameof(TransactionFixture.TargetA));
            OptionalPatchGroups.ResetForTests();
            P2Runtime.PublishWorld(null);
            TitanWorldsPlugin.Identity = AutoIdentity();
            try
            {
                PatchGroupPlan plan = SimplePlan("tw.test.worldGuard", FeatureId.LoadingWaitDraw, target, "A");
                PatchGroupState state = OptionalPatchGroups.InstallPlan(plan);
                Assert(state.Installed && OptionalPatchGroups.IsAvailable(FeatureId.LoadingWaitDraw),
                    "world guard fixture group installed: " + state.FailureReason);

                var galaxy = new GalaxyData();
                var otherGalaxy = new GalaxyData();
                var contract = new P2Contract();
                var planet = new PlanetData { galaxy = galaxy };
                var foreignPlanet = new PlanetData { galaxy = otherGalaxy };
                P2Runtime.RegisterWorld(galaxy, contract);
                P2Runtime.PublishWorld(galaxy);
                Assert(WorldFeatureState.IsExpandedWorldActive && WorldFeatureState.IsActive(FeatureId.LoadingWaitDraw),
                    "expanded registered world is eligible");
                Assert(WorldFeatureState.IsActive(FeatureId.LoadingWaitDraw, planet),
                    "planet in the active expanded galaxy is eligible");
                Assert(!WorldFeatureState.IsActive(FeatureId.LoadingWaitDraw, foreignPlanet),
                    "planet from another galaxy is not eligible");
                Assert(!OptionalPatchGroups.IsAvailable(FeatureId.MinimapUpload),
                    "uninstalled group is not available");

                WorldFeatureState.MarkTriggered(FeatureId.LoadingWaitDraw, "fixture trigger detail");
                Assert(WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw), "trigger recorded");
                P2Runtime.PublishWorld(galaxy);
                Assert(WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw),
                    "same-world refresh keeps its trigger record");
                var scope = P2Runtime.PushLoadScope(null);
                P2Runtime.PublishWorld(null);
                Assert(!WorldFeatureState.IsExpandedWorldActive && !WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw),
                    "leaving the world clears eligibility and triggers");
                P2Runtime.PopLoadScope(scope);
                Assert(WorldFeatureState.IsExpandedWorldActive, "nested load restore republishes the outer world");
                Assert(!WorldFeatureState.Triggered(FeatureId.LoadingWaitDraw),
                    "restored outer world begins with a fresh trigger record");

                // Report rows expose installed/triggered state separately and keep
                // waiting/native/not-applicable distinctions.
                WorldFeatureState.MarkTriggered(FeatureId.LoadingWaitDraw, "fixture trigger detail");
                Assert(SetPluginActiveForTest(true), "test can enable plugin active state");
                try
                {
                    CompatibilityReportSnapshot snapshot = CompatibilityReport.BuildSnapshot();
                    CompatibilityRow loading = snapshot.Rows.Single(r => r.Feature == FeatureId.LoadingWaitDraw);
                    Assert(snapshot.WorldKey == "expanded" && loading.StateKey == "active",
                        "report shows expanded world and active trigger");
                    CompatibilityRow minimap = snapshot.Rows.Single(r => r.Feature == FeatureId.MinimapUpload);
                    Assert(minimap.StateKey == "native", "report shows uninstalled group as native fallback");
                    string summary = CompatibilityReport.BuildDiagnosticSummary(false);
                    Assert(summary.Contains("Titan Worlds compatibility summary") &&
                        summary.Contains("Plugin: " + TitanWorldsPlugin.PluginVersion) &&
                        summary.Contains("Build identity:") && summary.Contains("LoadingWaitDraw"),
                        "diagnostic summary contains required sections");
                }
                finally
                {
                    SetPluginActiveForTest(false);
                }
                P2Runtime.UnregisterWorld(galaxy);
                P2Runtime.PublishWorld(null);
                Assert(OptionalPatchGroups.UninstallAll(), "world guard fixture cleanup");
            }
            finally
            {
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
                P2Runtime.Clear();
                SetPluginActiveForTest(false);
            }
        }

        private static bool SetPluginActiveForTest(bool value)
        {
            FieldInfo field = typeof(TitanWorldsPlugin).GetField("<IsActive>k__BackingField",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null) return false;
            field.SetValue(null, value);
            return true;
        }

        private static void WorldEntryRevalidation()
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (MethodInfo method in new[]
            {
                typeof(CreateGalaxyPatch).GetMethod("Prefix", flags),
                typeof(SaveLoadScopePatch).GetMethod("Prefix", flags)
            })
            {
                Assert(method != null, "world entry prefix exists");
                bool found = P5DysonUiTests.OriginalInstructions(method).Cast<CodeInstruction>().Any(c =>
                    c.operand is MethodInfo call && call.DeclaringType == typeof(OptionalPatchGroups) &&
                    call.Name == nameof(OptionalPatchGroups.RevalidateBeforeLoad));
                Assert(found, method.DeclaringType.Name + "." + method.Name +
                    " must call OptionalPatchGroups.RevalidateBeforeLoad");
            }
        }

        private static void SummarySanitization()
        {
            string summary = CompatibilityReport.BuildDiagnosticSummary(true);
            Assert(summary.Contains("Titan Worlds 兼容性诊断摘要"), "Chinese summary title present");
            foreach (string forbidden in new[]
            {
                "C:\\Users", "AppData", "saveName", "Seed", "Assembly-CSharp.dll"
            })
                Assert(!summary.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                    "summary must not leak path/save/seed details: " + forbidden);
            string en = CompatibilityReport.BuildDiagnosticSummary(false);
            Assert(en.Contains("Build identity:") && en.Contains("World kind:") &&
                en.Contains("reason=") && en.Contains("Conflicting plugin ids:"),
                "English summary sections present with fixed reason codes");
            string[] safe = CompatibilityReport.SanitizePluginIdsForTests(new[]
            {
                "valid.plugin_1", "C:\\Users\\alice\\AppData\\secret", "net.titanworlds.plugin",
                "bad name", "../escape", "x".PadRight(129, 'x'), "DemoUser", "Fixture.dsv", "seed-24681357"
            });
            Assert(safe.Contains("unverified-plugin") && safe.Length == 1 &&
                !safe.Any(id => id.Contains("Users") || id.Contains("AppData") || id.Contains("\\")) &&
                !safe.Contains("valid.plugin_1") && !safe.Contains("DemoUser"),
                "unregistered owners collapse to one fixed marker");

            var previousIdentity = TitanWorldsPlugin.Identity;
            CompatibilityEvaluation previousEvaluation = FeatureCompatibility.Current;
            try
            {
                var injected = new BuildIdentity
                {
                    StaticVerified = true,
                    GameVersion = "0.10.35.1\r\nC:\\Users\\alice\\AppData\\save-seed-1234",
                    UnityVersion = "2022.3.62f3c1",
                    Classification = IdentityClassification.SameSeriesUnknown,
                    GameVersionVerified = true
                };
                TitanWorldsPlugin.Identity = injected;
                FeatureCompatibility.Publish(FeatureCompatibility.Evaluate(injected, true));
                foreach (bool zh in new[] { false, true })
                {
                    string text = CompatibilityReport.BuildDiagnosticSummary(zh);
                    Assert(!text.Contains("C:\\Users") && !text.Contains("AppData") && !text.Contains("alice") &&
                        !text.Contains("save-seed-1234") && text.Split('\n').Length <= 20,
                        "injected version text cannot add paths, names or newlines to the summary");
                }
            }
            finally
            {
                TitanWorldsPlugin.Identity = previousIdentity;
                FeatureCompatibility.Publish(previousEvaluation);
            }
        }

        internal static PatchGroupPlan NoOpPlan(FeatureId feature, string owner)
        {
            return new PatchGroupPlan
            {
                Feature = feature,
                Owner = owner,
                Apply = (harmony, audit) => { },
                TargetMethods = Array.Empty<MethodBase>(),
                ConflictMethods = Array.Empty<MethodBase>(),
                ExpectedPatchedMethods = 0
            };
        }

        private static void HotPathMask()
        {
            OptionalPatchGroups.ResetForTests();
            var plan = NoOpPlan(FeatureId.SingleInputSmelt, "tw.test.hotmask");
            PatchGroupState state;
            try
            {
                state = OptionalPatchGroups.InstallPlan(plan);
                Assert(state.Installed && state.Available, "hot-path fixture installed: " + state.FailureReason);
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                Assert(WorldFeatureState.IsActive(FeatureId.SingleInputSmelt), "published mask is active");
                OptionalPatchGroups.ResetStateQueryCountForTests();
                for (int i = 0; i < 100000; i++)
                    if (!WorldFeatureState.IsActive(FeatureId.SingleInputSmelt)) throw new InvalidOperationException("mask lost");
                Assert(OptionalPatchGroups.StateQueryCount == 0,
                    "hot path queried the installer state " + OptionalPatchGroups.StateQueryCount + " times");
                var errors = new List<Exception>();
                var threads = new List<System.Threading.Thread>();
                for (int n = 0; n < 15; n++)
                {
                    var thread = new System.Threading.Thread(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 100000; i++)
                                if (!WorldFeatureState.IsActive(FeatureId.SingleInputSmelt))
                                    throw new InvalidOperationException("parallel mask lost");
                        }
                        catch (Exception e) { lock (errors) errors.Add(e); }
                    });
                    threads.Add(thread);
                    thread.Start();
                }
                foreach (var thread in threads) thread.Join();
                Assert(errors.Count == 0, "parallel hot-path errors: " + errors.Count);
                Assert(OptionalPatchGroups.StateQueryCount == 0,
                    "parallel hot path queried the installer state " + OptionalPatchGroups.StateQueryCount + " times");
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                long alloc0 = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000000; i++)
                    WorldFeatureState.IsActive(FeatureId.SingleInputSmelt);
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 /
                    System.Diagnostics.Stopwatch.Frequency;
                long alloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
                Console.WriteLine("TW_HOTPATH_BENCH calls=1000000 threads=1 ms=" +
                    ms.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) +
                    " allocatedBytes=" + alloc +
                    " stateQueries=" + OptionalPatchGroups.StateQueryCount);
            }
            finally
            {
                WorldFeatureState.Publish(null, null);
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
            }
        }

        private static void PowerDependencies()
        {
            var profiles = VerifiedFeatureProfiles.Baselines.Where(p => p.Feature == FeatureId.SingleInputSmelt).ToArray();
            Assert(profiles.Length == 2 && profiles.All(p => p.Shapes.Any(s => s.TypeName == "PowerConsumerComponent" &&
                new[] { "workEnergyPerTick", "idleEnergyPerTick", "requiredEnergy" }.All(s.Fields.Contains))),
                "consumer field dependencies required on both builds");
            var source = new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly);
            var changed = profiles.Select(p => new FeatureBaselineProfile(p.Build, p.Feature, p.Variant,
                p.Methods, p.Shapes.Select(s => s.TypeName == "PowerConsumerComponent"
                    ? new ShapeDependency(s.TypeName, s.Fields, new string('0', 64)) : s).ToArray())).ToArray();
            foreach (bool auto in new[] { false, true })
            {
                var state = FeatureCompatibility.Evaluate(CurrentRealIdentity(), true, changed, source, forceAutoDetect: auto);
                Assert(!state.Get(FeatureId.SingleInputSmelt).Allowed, "power layout mismatch must block smelting");
            }
            foreach (string key in new[] { "AssemblerComponent::SetPCState(PowerConsumerComponent[])",
                "PowerConsumerComponent::SetRequiredEnergy(System.Boolean,System.Int32)" })
            foreach (bool auto in new[] { false, true })
            {
                var missing = new OverrideMethodSource(source, key, null);
                var result = FeatureCompatibility.Evaluate(CurrentRealIdentity(), true, VerifiedFeatureProfiles.Baselines,
                    missing, forceAutoDetect: auto);
                Assert(missing.Queries > 0 && !result.Get(FeatureId.SingleInputSmelt).Allowed &&
                    result.Get(FeatureId.LoadingWaitDraw).Allowed, "unverified power method " + key + " auto=" + auto);
            }
        }

        private static void WorldSnapshotLifetime()
        {
            OptionalPatchGroups.ResetForTests();
            var feature = FeatureId.SingleInputSmelt;
            var a = new AssemblerComponent { recipeType = ERecipeType.Smelt,
                recipeExecuteData = new RecipeExecuteData(new[] { 1 }, new[] { 1 }, new[] { 2 }, new[] { 1 }, 600000, 6000000, false) };
            try
            {
                Assert(OptionalPatchGroups.InstallPlan(NoOpPlan(feature, "tw.test.world.snapshot")).Installed, "installed");
                WorldFeatureState.Publish(null, null);
                Assert(!ProductionSteps.Eligible(WorldFeatureState.Published, ref a), "vanilla must be native");
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                var old = WorldFeatureState.Published;
                Assert(ProductionSteps.Eligible(old, ref a), "expanded single smelt eligible");
                var slots = new int[1][];
                a.needs = new int[6];
                ProductionSteps.StoreNeeds(slots, 0, ref a);
                ProductionSteps.StoreNeeds(slots, 0, ref a);
                Assert(ReferenceEquals(slots[0], a.needs), "eligible needs store must preserve identity");
                a.needs = null;
                ProductionSteps.StoreNeeds(slots, 0, ref a);
                Assert(slots[0] == null, "eligible store must clear stale references");
                a.recipeType = default;
                Assert(!ProductionSteps.Eligible(old, ref a), "non-smelt must be native");
                a.recipeType = ERecipeType.Smelt;
                a.recipeExecuteData = new RecipeExecuteData(new[] { 1, 2 }, new[] { 1, 1 }, new[] { 3 }, new[] { 1 }, 600000, 6000000, false);
                Assert(!ProductionSteps.Eligible(old, ref a), "multi-input must be native");
                WorldFeatureState.MarkTriggered(old, feature, "old");
                WorldFeatureState.Refresh();
                Assert(WorldFeatureState.TriggerDetail(feature) == "old", "same world keeps observations");
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                WorldFeatureState.MarkTriggered(old, FeatureId.MinimapUpload, "late worker");
                Assert(!WorldFeatureState.Triggered(feature) && !WorldFeatureState.Triggered(FeatureId.MinimapUpload),
                    "late marks cannot land in the new world");
                OptionalPatchGroups.UninstallAll();
                Assert(!WorldFeatureState.IsActive(feature), "uninstall refresh disables eligibility");
            }
            finally { WorldFeatureState.Publish(null, null); OptionalPatchGroups.ResetForTests(); }
        }

        private static void SmeltingHotPathIl()
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            MethodInfo tick = typeof(ProductionSteps).GetMethod("Tick", flags);
            MethodInfo active = typeof(WorldFeatureState).GetMethod("IsActive", flags);
            Assert(tick != null && active != null, "hot-path methods exist");
            var tickCode = P5DysonUiTests.OriginalInstructions(tick).Cast<CodeInstruction>().ToArray();
            Assert(tickCode.Count(c => c.operand is MethodInfo m && m.DeclaringType == typeof(WorldFeatureState) &&
                m.Name == "get_Published") == 1, "Tick takes a single snapshot");
            Assert(tickCode.Any(c => c.operand is FieldInfo f && f.Name == "Triggers"), "Tick uses world-local triggers");
            foreach (string name in new[] { "Tick", "StoreNeeds", "SetPCState" })
            {
                var body = P5DysonUiTests.OriginalInstructions(typeof(ProductionSteps).GetMethod(name, flags))
                    .Cast<CodeInstruction>().ToArray();
                Assert(body.Any(c => c.operand is MethodInfo m && m.DeclaringType == typeof(ProductionSteps)
                    && m.Name == "Eligible"), name + " must guard the fast path");
                if (name == "SetPCState")
                    Assert(body.Any(c => c.operand is MethodInfo m && m.DeclaringType == typeof(AssemblerComponent)
                        && m.Name == "SetPCState"), "ineligible consumer must retain native call");
            }
            Assert(!tickCode.Any(c => c.operand is MethodInfo m && m.DeclaringType == typeof(OptionalPatchGroups)),
                "Tick cannot query installer state");
            Assert(!tickCode.Any(c => c.operand is MethodInfo m &&
                (m.DeclaringType == typeof(GameMain) || m.DeclaringType == typeof(DSPGame))),
                "Tick cannot query Unity world state");
            var activeCode = P5DysonUiTests.OriginalInstructions(active).Cast<CodeInstruction>().ToArray();
            Assert(!activeCode.Any(c => c.operand is MethodInfo m && m.DeclaringType == typeof(OptionalPatchGroups)),
                "WorldFeatureState.IsActive cannot query installer state");
            Assert(!activeCode.Any(c => c.operand is MethodInfo m &&
                (m.DeclaringType == typeof(GameMain) || m.DeclaringType == typeof(DSPGame))),
                "WorldFeatureState.IsActive cannot query Unity world state");
        }

        private static void SmeltingTickEquivalence()
        {
            OptionalPatchGroups.ResetForTests();
            var plan = NoOpPlan(FeatureId.SingleInputSmelt, "tw.test.smelttick");
            try
            {
                Assert(OptionalPatchGroups.InstallPlan(plan).Installed, "smelting tick fixture installed");
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                var random = new Random(24681357);
                float[] powers = { 0f, 0.099f, 0.09999999f, 0.1f, 0.10000001f, 0.65f, 0.99999994f, 1f, 2.5f };
                for (int i = 0; i < 2000; i++)
                {
                    var recipe = new RecipeExecuteData(new[] { 1 }, new[] { 1 + i % 3 },
                        new[] { 2 }, new[] { 1 + i % 2 }, 600000, 6000000, i % 2 == 0);
                    int speed = 10000 * (1 + i % 3);
                    var native = new AssemblerComponent
                    {
                        recipeType = ERecipeType.Smelt, recipeId = 1, recipeExecuteData = recipe,
                        speed = speed, speedOverride = speed + i % 67, time = random.Next(650000),
                        replicating = i % 3 != 0, extraTime = random.Next(6500000), extraSpeed = random.Next(1000),
                        forceAccMode = i % 5 == 0, served = new[] { random.Next(11) },
                        produced = new[] { i % 102 }, needs = new[] { 8, 9, 0, 3, 0, 1 }
                    };
                    native.incServed = new[] { native.served[0] * (i % 5) - 1 };
                    var fast = native;
                    fast.served = native.served.ToArray();
                    fast.produced = native.produced.ToArray();
                    fast.incServed = native.incServed.ToArray();
                    fast.needs = native.needs.ToArray();
                    for (int j = 0; j < 20; j++)
                    {
                        float power = powers[random.Next(powers.Length)];
                        native.UpdateNeeds();
                        int[] nativeProducts = new int[4], nativeConsumed = new int[4];
                        uint expected = native.InternalUpdate(power, nativeProducts, nativeConsumed);
                        int[] fastProducts = new int[4], fastConsumed = new int[4];
                        uint actual = ProductionSteps.Tick(ref fast, power, fastProducts, fastConsumed);
                        Assert(expected == actual && native.time == fast.time && native.extraTime == fast.extraTime &&
                            native.replicating == fast.replicating && native.speedOverride == fast.speedOverride &&
                            native.extraSpeed == fast.extraSpeed && native.extraPowerRatio == fast.extraPowerRatio &&
                            native.cycleCount == fast.cycleCount && native.extraCycleCount == fast.extraCycleCount &&
                            native.incUsed == fast.incUsed && native.served[0] == fast.served[0] &&
                            native.incServed[0] == fast.incServed[0] && native.produced[0] == fast.produced[0] &&
                            native.needs.AsSpan().SequenceEqual(fast.needs) &&
                            nativeProducts.AsSpan().SequenceEqual(fastProducts) &&
                            nativeConsumed.AsSpan().SequenceEqual(fastConsumed),
                            "enabled Tick diverged at random step " + i + "/" + j);
                    }
                }
            }
            finally
            {
                WorldFeatureState.Publish(null, null);
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
            }
        }

        private static void UnsprayedCompletion()
        {
            OptionalPatchGroups.ResetForTests();
            try
            {
                var test = NoOpPlan(FeatureId.SingleInputSmelt, "tw.test.plain");
                Assert(OptionalPatchGroups.InstallPlan(test).Installed, "smelt support");
                ProductionSteps.RefreshCompletion();
                Assert(ProductionSteps.PlainCompletionEnabled, "missing split or level-zero profile");
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                foreach (float power in new[] { 0f, .099999f, .1f, .75f, 1f, 1.2f })
                foreach (int count in new[] { 0, 1, 9 })
                foreach (int output in new[] { 0, 99, 100, 101 })
                foreach (int inc in new[] { -1, 0, 4 })
                foreach (int elapsed in new[] { 599999, 600000, 600001 })
                foreach (bool force in new[] { false, true })
                {
                    var a = new AssemblerComponent
                    {
                        recipeType = ERecipeType.Smelt, recipeId = 1, replicating = true,
                        recipeExecuteData = new RecipeExecuteData(new[] { 1 }, new[] { 1 },
                            new[] { 2 }, new[] { 1 }, 600000, 6000000, true),
                        speed = 10000, speedOverride = 12500, extraSpeed = 3000, extraPowerRatio = 20,
                        time = elapsed, extraTime = 80, forceAccMode = force, cycleCount = int.MaxValue,
                        served = new[] { count }, incServed = new[] { inc },
                        produced = new[] { output }, needs = new int[6]
                    };
                    var b = a;
                    b.served = a.served.ToArray();
                    b.incServed = a.incServed.ToArray();
                    b.produced = a.produced.ToArray();
                    b.needs = new int[6];
                    var p = new[] { 0, 0, int.MaxValue };
                    var c = new[] { 0, int.MaxValue, 0 };
                    var fp = p.ToArray();
                    var fc = c.ToArray();
                    for (int step = 0; step < 3; step++)
                    {
                        a.UpdateNeeds();
                        uint expected = a.InternalUpdate(power, p, c);
                        uint got = ProductionSteps.Tick(ref b, power, fp, fc);
                        Assert(got == expected && a.time == b.time && a.extraTime == b.extraTime &&
                            a.extraSpeed == b.extraSpeed && a.speedOverride == b.speedOverride &&
                            a.incUsed == b.incUsed && a.extraPowerRatio == b.extraPowerRatio &&
                            a.replicating == b.replicating && a.cycleCount == b.cycleCount &&
                            a.extraCycleCount == b.extraCycleCount && a.served[0] == b.served[0] &&
                            a.incServed[0] == b.incServed[0] && a.produced[0] == b.produced[0] &&
                            a.needs.SequenceEqual(b.needs) && p.SequenceEqual(fp) && c.SequenceEqual(fc),
                            "changed output, register or restart");
                    }
                }
            }
            finally
            {
                WorldFeatureState.Publish(null, null);
                OptionalPatchGroups.UninstallAll();
                OptionalPatchGroups.ResetForTests();
            }
            Assert(!ProductionSteps.PlainCompletionEnabled, "completion leaked after unload");
        }

        private static void SmeltBatchWaitingForOutput()
        {
            // Recipes 1 and 3 from both Player prototype dumps. Start with enough
            // ore for two batches, but room for only the first ingot.
            foreach (int recipe in new[] { 1, 3 })
            foreach (bool optimized in new[] { false, true })
            {
                const int duration = 600000;
                int ore = recipe == 3 ? 1002 : 1001;
                int ingot = recipe == 3 ? 1104 : 1101;
                var a = new AssemblerComponent
                {
                    recipeType = ERecipeType.Smelt, recipeId = recipe,
                    recipeExecuteData = new RecipeExecuteData(new[] { ore }, new[] { 1 },
                        new[] { ingot }, new[] { 1 }, duration, 6000000, true),
                    speed = 10000, speedOverride = 10000, served = new[] { 2 },
                    incServed = new int[1], produced = new[] { 99 }, needs = new int[6]
                };
                var products = new int[ingot + 1];
                var consumes = new int[ore + 1];
                void Step()
                {
                    if (optimized) ProductionSteps.Smelt(ref a, 1f, products, consumes);
                    else
                    {
                        a.UpdateNeeds();
                        a.InternalUpdate(1f, products, consumes);
                    }
                }
                for (int i = 0; i < 120; i++) Step();
                Assert(a.replicating && a.time == duration && a.cycleCount == 1 &&
                    a.served[0] == 0 && consumes[ore] == 2 && a.produced[0] == 100 && products[ingot] == 1,
                    "a second batch must already be paid for when the first fills the outlet");
                for (int i = 0; i < 150; i++)
                {
                    Step();
                    Assert(!a.replicating && a.time == duration && a.cycleCount == 1 &&
                        a.served[0] == 0 && consumes[ore] == 2 && a.produced[0] == 100 && products[ingot] == 1,
                        "blocked output must preserve the uncredited batch without taking another ore");
                }
                a.produced[0]--; // One item leaves the output slot. Supply no new ore.
                Step();
                Assert(!a.replicating && a.time == 0 && a.cycleCount == 2 &&
                    a.served[0] == 0 && consumes[ore] == 2 && a.produced[0] == 100 && products[ingot] == 2,
                    "the paid batch must settle exactly once without a new input");
                Step();
                Assert(a.cycleCount == 2 && products[ingot] == 2 && consumes[ore] == 2,
                    "the next tick must not book the same ingot twice");
            }
        }

        private static void SmeltingCacheLifecycle()
        {
            OptionalPatchGroups.ResetForTests();
            var plan = NoOpPlan(FeatureId.SingleInputSmelt, "tw.test.smeltcache");
            try
            {
                Assert(OptionalPatchGroups.InstallPlan(plan).Installed, "smelting cache fixture installed");
                WorldFeatureState.Publish(new GalaxyData(), new P2Contract());
                var recipes = new[]
                {
                    new RecipeExecuteData(new[] { 1 }, new[] { 1 }, new[] { 2 }, new[] { 1 }, 600000, 6000000, false),
                    new RecipeExecuteData(new[] { 1 }, new[] { 2 }, new[] { 2 }, new[] { 1 }, 600016, 6000000, true),
                    new RecipeExecuteData(new[] { 1 }, new[] { 3 }, new[] { 3 }, new[] { 2 }, 655360, 6000000, true),
                    new RecipeExecuteData(new[] { 3 }, new[] { 1 }, new[] { 1 }, new[] { 1 }, 655360, 6000000, false),
                };
                int[] speeds = { 0, 1, 99, 10000, 10001, 19999, 30000 };
                float[] powers = { 0f, 0.09999999f, 0.1f, 0.10000001f, 0.4f, 0.99999994f, 1f, 2.5f, 4f };
                var random = new Random(97531);
                for (int i = 0; i < 600; i++)
                {
                    var recipe = recipes[(i * 3) % recipes.Length];
                    int speed = speeds[(i * 5) % speeds.Length];
                    var native = new AssemblerComponent
                    {
                        recipeType = ERecipeType.Smelt, recipeId = 1 + i % 4, recipeExecuteData = recipe,
                        speed = speed, speedOverride = speed, time = random.Next(700000),
                        replicating = i % 4 != 0, extraTime = random.Next(6500000), extraSpeed = i % 7 == 0 ? random.Next(100) : 0,
                        forceAccMode = i % 5 == 0, produced = new[] { random.Next(105), 0, 0, 0 },
                        served = new[] { random.Next(-1, 12), random.Next(30), 0, 0, 0, 0 },
                        needs = new[] { 8, random.Next(-2, 5), 0, 3, 0, i % 2 }
                    };
                    native.incServed = new[] { random.Next(-5, 20), 0, 0, 0, 0, 0 };
                    var fast = native;
                    fast.produced = native.produced.ToArray();
                    fast.served = native.served.ToArray();
                    fast.needs = native.needs.ToArray();
                    fast.incServed = native.incServed.ToArray();
                    for (int j = 0; j < 30; j++)
                    {
                        float power = powers[random.Next(powers.Length)];
                        native.UpdateNeeds();
                        int[] nativeProducts = new int[4], nativeConsumed = new int[4];
                        uint expected = native.InternalUpdate(power, nativeProducts, nativeConsumed);
                        int[] fastProducts = new int[4], fastConsumed = new int[4];
                        uint actual = ProductionSteps.Tick(ref fast, power, fastProducts, fastConsumed);
                        Assert(expected == actual && native.time == fast.time && native.extraTime == fast.extraTime &&
                            native.replicating == fast.replicating && native.speedOverride == fast.speedOverride &&
                            native.extraSpeed == fast.extraSpeed && native.extraPowerRatio == fast.extraPowerRatio &&
                            native.cycleCount == fast.cycleCount && native.extraCycleCount == fast.extraCycleCount &&
                            native.incUsed == fast.incUsed && native.served.AsSpan().SequenceEqual(fast.served) &&
                            native.incServed.AsSpan().SequenceEqual(fast.incServed) &&
                            native.produced.AsSpan().SequenceEqual(fast.produced) &&
                            native.needs.AsSpan().SequenceEqual(fast.needs) &&
                            nativeProducts.AsSpan().SequenceEqual(fastProducts) &&
                            nativeConsumed.AsSpan().SequenceEqual(fastConsumed),
                            "cache lifecycle diverged at " + i + "/" + j);
                    }
                }
                var errors = new List<Exception>();
                var threads = new List<System.Threading.Thread>();
                for (int t = 0; t < 8; t++)
                {
                    int seed = 1000 + t;
                    var thread = new System.Threading.Thread(() =>
                    {
                        try
                        {
                            var local = new Random(seed);
                            for (int i = 0; i < 150; i++)
                            {
                                int duration = 600000 + (int)(local.Next(4) * 65536);
                                int speed = 10000 + local.Next(4);
                                var recipe = new RecipeExecuteData(new[] { 1 }, new[] { 1 + local.Next(3) },
                                    new[] { 2 }, new[] { 1 }, duration, 6000000, local.Next(2) == 0);
                                var native = new AssemblerComponent
                                {
                                    recipeType = ERecipeType.Smelt, recipeId = 1, recipeExecuteData = recipe,
                                    speed = speed, speedOverride = speed, time = local.Next(duration + 1),
                                    replicating = local.Next(3) != 0, extraTime = local.Next(6000001),
                                    extraSpeed = local.Next(2) == 0 ? 0 : local.Next(50), produced = new[] { 0 },
                                    served = new[] { local.Next(6) }, needs = new[] { 1, 2, 0, 0, 0, 0 },
                                    incServed = new[] { local.Next(4) }
                                };
                                var fast = native;
                                fast.produced = native.produced.ToArray(); fast.served = native.served.ToArray();
                                fast.needs = native.needs.ToArray(); fast.incServed = native.incServed.ToArray();
                                for (int j = 0; j < 20; j++)
                                {
                                    float power = powers[local.Next(powers.Length)];
                                    native.UpdateNeeds();
                                    int[] np = new int[4], nc = new int[4];
                                    uint expected = native.InternalUpdate(power, np, nc);
                                    int[] fp = new int[4], fc = new int[4];
                                    uint actual = ProductionSteps.Tick(ref fast, power, fp, fc);
                                    if (expected != actual || native.time != fast.time ||
                                        native.extraTime != fast.extraTime || native.replicating != fast.replicating ||
                                        !native.served.AsSpan().SequenceEqual(fast.served) ||
                                        !native.incServed.AsSpan().SequenceEqual(fast.incServed) ||
                                        !native.produced.AsSpan().SequenceEqual(fast.produced) ||
                                        !native.needs.AsSpan().SequenceEqual(fast.needs) ||
                                        !np.AsSpan().SequenceEqual(fp) || !nc.AsSpan().SequenceEqual(fc))
                                        throw new InvalidOperationException("parallel cache diverged");
                                }
                            }
                        }
                        catch (Exception e) { lock (errors) errors.Add(e); }
                    });
                    threads.Add(thread);
                    thread.Start();
                }
                foreach (var thread in threads) thread.Join();
                Assert(errors.Count == 0, "parallel smelting cache errors: " + errors.Count + " " + (errors.Count > 0 ? errors[0].Message : ""));
            }
            finally
            {
                WorldFeatureState.Publish(null, null);
                try { OptionalPatchGroups.UninstallAll(); } catch { }
                OptionalPatchGroups.ResetForTests();
            }
        }

        private static void CentralWorldBlocking()
        {
            var previousIdentity = TitanWorldsPlugin.Identity;
            TitanWorldsPlugin.SetCentralCompatibility(false, "", "central profile mismatch fixture");
            try
            {
                // Ordinary, legacy-wide and galaxy-wide single-star worlds do not
                // actually depend on central multi-star behaviour.
                P2Runtime.RequireCompatibilityForWorld(new P2Contract());
                var wide = new P2Contract { Master = MasterDesign.CreateTemplate(2) };
                P2Runtime.RequireCompatibilityForWorld(wide);
                MasterDesign galaxySingle = MasterDesign.CreateGalacticTemplate(1);
                var singleGalactic = new P2Contract { Master = galaxySingle };
                Assert(!P2Contract.DesignNeedsCentralMultiStar(galaxySingle) &&
                    !singleGalactic.NeedsCentralMultiStar,
                    "galaxy-wide maximum one is not a central multi-star dependency");
                P2Runtime.RequireCompatibilityForWorld(singleGalactic);
                var singleCensus = new P2Contract
                {
                    Master = MasterDesign.CreateGalacticTemplate(4),
                    Galactic = new GalacticCentralContract(4, 1)
                };
                Assert(!singleCensus.NeedsCentralMultiStar,
                    "frozen all-single-star census is not a central multi-star dependency");
                P2Runtime.RequireCompatibilityForWorld(singleCensus);
                MasterDesign galaxyMulti = MasterDesign.CreateGalacticTemplate(2);
                var multiGalactic = new P2Contract { Master = galaxyMulti };
                Assert(P2Contract.DesignNeedsCentralMultiStar(galaxyMulti) &&
                    multiGalactic.NeedsCentralMultiStar,
                    "galaxy-wide maximum two is a central multi-star dependency");
                Throws<TitanWorldsGenerationException>(() => P2Runtime.RequireCompatibilityForWorld(multiGalactic),
                    "galaxy-wide double contract blocked when central capability is missing");

                var central = new P2Contract { Master = MasterDesign.CreateCentralTemplate(2) };
                try
                {
                    P2Runtime.RequireCompatibilityForWorld(central);
                    throw new InvalidOperationException("central multi-star world was not blocked");
                }
                catch (TitanWorldsGenerationException e)
                {
                    Assert(e.Stage == "Compatibility" && e.DataPath == "master.central" &&
                        e.Reason.Contains("blocked") && e.Reason.Contains("central profile mismatch fixture"),
                        "central block reason: " + e.Message);
                }
                var galactic = new P2Contract { Master = MasterDesign.CreateCentralTemplate(2) };
                galactic.Master.UsesGalaxyMultiplicity = true;
                Throws<TitanWorldsGenerationException>(() => P2Runtime.RequireCompatibilityForWorld(galactic),
                    "galaxy-wide central multiplicity worlds also blocked");

                TitanWorldsPlugin.SetCentralCompatibility(true, "legacy-flight", "");
                P2Runtime.RequireCompatibilityForWorld(central);
                P2Runtime.RequireCompatibilityForWorld(galactic);
            }
            finally
            {
                TitanWorldsPlugin.SetCentralCompatibility(false, "", "");
                TitanWorldsPlugin.Identity = previousIdentity;
            }
        }

        private static void GalacticSingleStarRoundTrip()
        {
            var previousIdentity = TitanWorldsPlugin.Identity;
            TitanWorldsPlugin.SetCentralCompatibility(false, "", "central profile mismatch fixture");
            string path = Path.Combine(Path.GetTempPath(), "tw-single-" + Guid.NewGuid().ToString("N") + ".dsv");
            try
            {
                MasterDesign single = MasterDesign.CreateGalacticTemplate(1);
                Assert(!single.IsCentral && single.Stars.Length == 1 && !P2Contract.DesignNeedsCentralMultiStar(single),
                    "galaxy-wide maximum one is a single-star design");
                var draft = NewGameSettings.CreateNewGeneration();
                draft.Expanded = true;
                draft.Mode = GenerationMode.Master;
                draft.Seed = 24681357;
                draft.StarCount = 20;
                draft.Master = single;
                FrozenNewGameSettings frozen = draft.Freeze();
                var native = new GameDesc
                {
                    galaxySeed = 1, starCount = 20, isPeaceMode = true, savedThemeIds = new[] { 1, 2 }
                };
                bool resolved = false;
                GalaxySetupHooks.GeneratePreview(native, frozen, null, null, working =>
                {
                    P2Runtime.ResolveDescriptor(working, GenerationContext.Current);
                    resolved = working.galaxyAlgo == P2Contract.CustomGalaxyAlgorithm;
                    var selection = GalaxySetupHooks.PanelPreviewFor(working, GenerationContext.Current);
                    selection.Preview = new GalaxySnapshot();
                    return new GalaxyData { stars = Array.Empty<StarData>() };
                });
                Assert(resolved, "single-star design resolves for preview/new game without central physics");

                var (galaxy, world) = GalacticCentralContractTests.Generate(12345678, 20, 1);
                try
                {
                    Assert(world.Master.Stars.Length == 1 && world.Galactic != null &&
                        world.Galactic.Systems.All(row => row != null && row.Count == 1) &&
                        !world.NeedsCentralMultiStar,
                        "frozen single-star galaxy contract has no central dependency");
                    P2Runtime.RequireCompatibilityForWorld(world);
                    File.WriteAllText(path, "synthetic main-save bytes");
                    string hash = SaveMetadataStore.HashFile(path);
                    SaveMetadataStore.WriteAtomic(SaveMetadataStore.SidecarPath(path),
                        SaveMetadataStore.Serialize(world, hash, new FileInfo(path).Length, "0.10.35.29659"));
                    SidecarLoadResult loaded = SaveMetadataStore.Load(path, hash);
                    Assert(loaded.Error == null && loaded.Contract != null &&
                        !loaded.Contract.NeedsCentralMultiStar && loaded.Contract.Master.Stars.Length == 1,
                        "single-star galactic sidecar restores without a central dependency: " + loaded.Error);
                    P2Runtime.RequireCompatibilityForWorld(loaded.Contract);
                    var project = P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(loaded.Contract));
                    Assert(!project.NeedsCentralMultiStar && project.Master.Stars.Length == 1,
                        "cold JSON restore preserves the single-star contract");
                }
                finally
                {
                    CentralMultiStarRuntime.Unregister(galaxy);
                }

                var multi = new P2Contract { Master = MasterDesign.CreateGalacticTemplate(2) };
                Assert(P2Contract.DesignNeedsCentralMultiStar(multi.Master) && multi.NeedsCentralMultiStar,
                    "galaxy-wide maximum two still depends on central physics");
                Throws<TitanWorldsGenerationException>(() => P2Runtime.RequireCompatibilityForWorld(multi),
                    "multi-star contract is refused before instantiation");
            }
            finally
            {
                TitanWorldsPlugin.SetCentralCompatibility(false, "", "");
                TitanWorldsPlugin.Identity = previousIdentity;
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                try { if (File.Exists(SaveMetadataStore.SidecarPath(path))) File.Delete(SaveMetadataStore.SidecarPath(path)); } catch { }
            }
        }

        private static void CompatibilityNoticeText()
        {
            var previousIdentity = TitanWorldsPlugin.Identity;
            try
            {
                Fixture baseline = BuildFixture("NoticeBaseline");
                FeatureBaselineProfile[] catalog = BuildCatalog(baseline, "29659");
                var source = Source(baseline);
                CompatibilityEvaluation exact = FeatureCompatibility.Evaluate(ExactIdentity(), true, catalog, source);
                Assert(CompatibilityReport.NoticeText(ExactIdentity(), exact, false) == null &&
                    CompatibilityReport.NoticeText(ExactIdentity(), exact, true) == null,
                    "exact tested build shows no compatibility popup");
                CompatibilityEvaluation auto = FeatureCompatibility.Evaluate(AutoIdentity(), true, catalog, source);
                string zh = CompatibilityReport.NoticeText(AutoIdentity(), auto, true);
                string en = CompatibilityReport.NoticeText(AutoIdentity(), auto, false);
                Assert(zh != null && zh.Contains("同系列自动检测") && zh.Contains("中心多星") && zh.Contains("兼容性"),
                    "Chinese compatibility notice explains automatic detection and report location");
                Assert(en != null && en.Contains("automatic detection") && en.Contains("Central multi-star") &&
                    en.Contains("Compatibility"), "English compatibility notice explains detection and report location");
            }
            finally { TitanWorldsPlugin.Identity = previousIdentity; }
        }

        private static void UiHookTargets()
        {
            int expected = 0;
            foreach (Type type in new[] { typeof(UIMainMenu), typeof(UIEscMenu) })
            {
                foreach (string name in new[] { "_OnOpen", "_OnClose" })
                {
                    MethodInfo method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic |
                        BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                    Assert(method != null, type.Name + "." + name + " mount point exists in the loaded DSP build");
                    expected++;
                }
                if (type.GetMethod("_OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic |
                        BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null) != null)
                    expected++;
            }
            Assert(expected >= 4, "main menu and pause menu expose at least _OnOpen/_OnClose mount points");
            Assert(typeof(TitanWorlds.UI.GalaxySetupPanel).GetMethod("RenderHeader",
                BindingFlags.Instance | BindingFlags.NonPublic) != null,
                "GalaxySetupPanel header compatibility entry remains part of the provider panel");
        }

        private static void LauncherLanguageRefresh()
        {
            var type = typeof(TitanWorlds.UI.CompatibilityUi);
            MethodInfo caption = type.GetMethod("LauncherCaption", AllStatic);
            Assert(caption != null, "cached launcher needs a language-dependent caption");
            foreach (int language in new[] { 2052, 1033, 1041, 2052 })
            {
                string text = (string)caption.Invoke(null, new object[] { language });
                Assert(text == (language == 2052 ? "兼容性" : "Compatibility"), "wrong menu language");
            }
            var calls = P5DysonUiTests.OriginalInstructions(type.GetMethod("RefreshLauncher", AllStatic))
                .Cast<CodeInstruction>().Select(c => c.operand).OfType<MethodInfo>().ToList();
            Assert(calls.Contains(caption) && calls.Any(m => m.Name == "get_CurrentLanguageLCID") &&
                calls.Any(m => m.Name == "set_text"), "visible launcher must follow the loaded language");
        }

        private static void SaveVerificationMessage()
        {
            var attempt = new GenerationAttempt
            {
                Context = GenerationContext.Load,
                FailureStage = "Persistence",
                FailurePath = "save",
                FailureReason = "private test path\nDemoUser.dsv (SHA-256 mismatch)."
            };
            MethodInfo build = typeof(TitanWorldsPlugin).GetMethod("BuildFailureMessage", AllStatic);
            Assert(build != null && build.GetParameters().Length == 3, "save error needs the chosen locale");
            foreach (bool chinese in new[] { false, true })
            {
                string message = (string)build.Invoke(null, new object[] { attempt, @"C:\DemoUser\slot", chinese });
                Assert(message.Contains(chinese ? "同一次备份" : "same backup") &&
                    message.Contains(".dsv") && message.Contains(".dsv.twmeta"), "paired recovery advice");
                Assert(!message.Contains("DemoUser") && !message.Contains("private test path") &&
                    !message.Contains("Details:"), "no diagnostic or save path in the dialog");
            }

            attempt.FailureStage = "Compatibility";
            attempt.FailurePath = "master.central";
            attempt.FailureReason = "Central multi-star worlds are blocked.";
            string report = (string)build.Invoke(null, new object[]
                { attempt, @"C:\Users\DemoUser\BepInEx\TitanWorlds\diagnostics\latest-failure.json", false });
            Assert(report.Contains(attempt.FailureReason) &&
                report.Contains("BepInEx/TitanWorlds/diagnostics/latest-failure.json") &&
                !report.Contains("DemoUser") && !report.Contains(@":\"), "compatibility refusal shows a relative report path");
            string fallback = (string)build.Invoke(null, new object[] { attempt, null, true });
            Assert(fallback.Contains("BepInEx/LogOutput.log") && !fallback.Contains(@":\"),
                "no installation path when writing the diagnostic fails");
        }

        private static string PatchProbe()
        {
            try
            {
                var h = new Harmony("tw.test.probe");
                h.Patch(typeof(TransactionFixture).GetMethod(nameof(TransactionFixture.TargetA)),
                    prefix: new HarmonyMethod(typeof(TransactionFixture).GetMethod(nameof(TransactionFixture.ResultPrefix))));
                int patched = h.GetPatchedMethods().Count();
                h.UnpatchSelf();
                return "patched=" + patched;
            }
            catch (Exception e) { return e.GetType().Name + ": " + e; }
        }

        // ---- Fixture builders -------------------------------------------------

        private sealed class Fixture
        {
            internal Type Native;
            internal Type State;
            internal MethodInfo Smelt;
            internal MethodInfo StageA;
            internal MethodInfo StageB;
            internal MethodInfo Stable;
            internal MethodInfo Goal;
            internal IEnumerable<MethodInfo> AllMethods => new[] { Smelt, StageA, StageB, Stable, Goal };
        }

        private sealed class MapSource : ICompatibilitySource
        {
            private readonly Dictionary<string, MethodBase> _methods = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
            private readonly Dictionary<string, Type> _types = new Dictionary<string, Type>(StringComparer.Ordinal);

            internal MapSource(ICompatibilitySource source, Fixture fixture, string replaceMethodName, MethodBase replacement)
            {
                foreach (MethodInfo method in fixture.AllMethods)
                {
                    string key = MethodFingerprint.MethodKey(method);
                    MethodBase value = method.Name == replaceMethodName ? replacement : method;
                    if (value != null) _methods[key] = value;
                    else _methods.Remove(key);
                }
                _types[MethodFingerprint.TypeName(fixture.State)] = fixture.State;
                // Keep fixture type lookups consistent even if a replacement changed names.
                if (source != null)
                {
                    foreach (string key in fixture.AllMethods.Select(MethodFingerprint.MethodKey))
                    {
                        if (!_methods.ContainsKey(key) || replacement == null)
                        {
                            MethodBase original = source.FindMethod(key);
                            if (original != null && replacement == null && key.Contains(replaceMethodName)) continue;
                        }
                    }
                }
            }

            public MethodBase FindMethod(string key) => _methods.TryGetValue(key, out MethodBase m) ? m : null;
            public Type FindType(string typeName) => _types.TryGetValue(typeName, out Type t) ? t : null;
        }

        private static ICompatibilitySource Source(Fixture fixture) => new MapSource(null, fixture, "", null);

        private static Fixture BuildFixture(string assemblyName, int smeltConst = 7, int stageAConst = 1,
            bool swapOrder = false, bool changedLayout = false, bool renumber = false)
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assemblyName), AssemblyBuilderAccess.Run);
            ModuleBuilder module = assembly.DefineDynamicModule(assemblyName + ".dll");
            if (renumber)
            {
                var dummy = module.DefineType("Fixture.Dummy" + assemblyName, TypeAttributes.Public | TypeAttributes.Class);
                MethodBuilder dm = dummy.DefineMethod("Dummy" + assemblyName, MethodAttributes.Public | MethodAttributes.Static,
                    typeof(int), new[] { typeof(int) });
                ILGenerator dil = dm.GetILGenerator();
                dil.Emit(OpCodes.Ldarg_0);
                dil.Emit(OpCodes.Ret);
                dummy.CreateType();
            }
            TypeBuilder native = module.DefineType("Fixture.Native", TypeAttributes.Public | TypeAttributes.Class);
            MethodInfo helper1 = DefineSimple(native, "H1", 1, OpCodes.Add);
            MethodInfo helper2 = DefineSimple(native, "H2", 2, OpCodes.Xor);
            MethodInfo smelt = DefineSmelt(native, smeltConst);
            MethodInfo stageA = DefineSimple(native, "StageA", stageAConst, OpCodes.Add);
            MethodInfo stageB = DefineStageB(native, helper1, helper2, swapOrder);
            MethodInfo stable = DefineSimple(native, "StableStep", 9, OpCodes.Add);
            MethodInfo goal = DefineSimple(native, "GoalStep", 5, OpCodes.Add);
            Type nativeType = native.CreateType();

            TypeBuilder state = module.DefineType("Fixture.State", TypeAttributes.Public | TypeAttributes.Class);
            if (changedLayout)
                state.DefineField("C", typeof(long), FieldAttributes.Public);
            state.DefineField("A", typeof(int), FieldAttributes.Public);
            state.DefineField("B", typeof(int), FieldAttributes.Public);
            Type stateType = state.CreateType();

            return new Fixture
            {
                Native = nativeType,
                State = stateType,
                Smelt = nativeType.GetMethod("SmeltStep", BindingFlags.Public | BindingFlags.Static),
                StageA = nativeType.GetMethod("StageA", BindingFlags.Public | BindingFlags.Static),
                StageB = nativeType.GetMethod("StageB", BindingFlags.Public | BindingFlags.Static),
                Stable = nativeType.GetMethod("StableStep", BindingFlags.Public | BindingFlags.Static),
                Goal = nativeType.GetMethod("GoalStep", BindingFlags.Public | BindingFlags.Static)
            };
        }

        private static MethodInfo DefineSimple(TypeBuilder type, string name, int constant, OpCode op)
        {
            MethodBuilder method = type.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static,
                typeof(int), new[] { typeof(int) });
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, constant);
            il.Emit(op);
            il.Emit(OpCodes.Ret);
            return method;
        }

        private static MethodInfo DefineSmelt(TypeBuilder type, int constant)
        {
            MethodBuilder method = type.DefineMethod("SmeltStep", MethodAttributes.Public | MethodAttributes.Static,
                typeof(int), new[] { typeof(int) });
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, constant);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldc_I4_3);
            il.Emit(OpCodes.Mul);
            il.Emit(OpCodes.Ret);
            return method;
        }

        private static MethodInfo DefineStageB(TypeBuilder type, MethodInfo helper1, MethodInfo helper2, bool swapOrder)
        {
            MethodBuilder method = type.DefineMethod("StageB", MethodAttributes.Public | MethodAttributes.Static,
                typeof(int), new[] { typeof(int) });
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            if (!swapOrder)
            {
                il.Emit(OpCodes.Call, helper1);
                il.Emit(OpCodes.Call, helper2);
            }
            else
            {
                il.Emit(OpCodes.Call, helper2);
                il.Emit(OpCodes.Call, helper1);
            }
            il.Emit(OpCodes.Ret);
            return method;
        }

        private static FeatureBaselineProfile[] BuildCatalog(Fixture baseline, string build)
        {
            return new[]
            {
                MapProfile(FeatureId.LoadingWaitDraw, build, "", baseline, new[] { baseline.Stable }),
                MapProfile(FeatureId.MinimapUpload, build, "", baseline, new[] { baseline.StageA, baseline.StageB }),
                MapProfile(FeatureId.FlattenLocalization, build, "", baseline, new[] { baseline.Stable },
                    new ShapeDependency(baseline.State.FullName, new[] { "A", "B" },
                        MethodFingerprint.ComputeFieldShape(baseline.State, new[] { "A", "B" }).Digest)),
                MapProfile(FeatureId.SingleInputSmelt, build, "", baseline, new[] { baseline.Smelt }),
                MapProfile(FeatureId.ProliferatorGoalRead, build, "", baseline, new[] { baseline.Goal })
            };
        }

        private static FeatureBaselineProfile MapProfile(FeatureId feature, string build, string variant,
            Fixture baseline, MethodInfo[] methods, params ShapeDependency[] shapes)
        {
            var dependencies = new List<MethodDependency>();
            foreach (MethodInfo method in methods)
            {
                MethodFingerprint.Result result = MethodFingerprint.Compute(method);
                Assert(result.Valid, "fixture method fingerprint: " + method.Name + " " + result.Error);
                dependencies.Add(new MethodDependency(result.Key, result.Digest));
            }
            return new FeatureBaselineProfile(build, feature, variant, dependencies.ToArray(), shapes);
        }

        private static BuildIdentity ExactIdentity()
        {
            return new BuildIdentity
            {
                StaticVerified = true,
                AssemblySha256 = new string('a', 64),
                AssemblyMvid = Guid.NewGuid().ToString(),
                UnityVersion = GameBuildIdentity.ExpectedUnityVersion,
                GameVersion = "0.10.35.29659",
                GameBuild = 29659,
                ExactAssemblyMatched = true,
                ExactGameVersionMatched = true,
                AssemblyBuild = 29659,
                GameVersionVerified = true,
                KnownSha = true,
                KnownMvid = true,
                Classification = IdentityClassification.ExactTested
            };
        }

        private static BuildIdentity AutoIdentity()
        {
            return new BuildIdentity
            {
                StaticVerified = true,
                AssemblySha256 = new string('f', 64),
                AssemblyMvid = Guid.NewGuid().ToString(),
                UnityVersion = GameBuildIdentity.ExpectedUnityVersion,
                GameVersion = "0.10.35.99999",
                GameBuild = 99999,
                ExactAssemblyMatched = false,
                ExactGameVersionMatched = false,
                AssemblyBuild = 0,
                GameVersionVerified = true,
                KnownSha = false,
                KnownMvid = false,
                Classification = IdentityClassification.SameSeriesUnknown
            };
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

        internal static class TransactionFixture
        {
            public static int TargetA(int x) => x + 1;
            public static int TargetB(int x) => x + 2;

            public static bool ResultPrefix(int x, ref int __result)
            {
                __result = x * 10;
                return false;
            }

            public static void VoidPrefix() { }
        }
    }

    internal sealed class CompatibilityTestMapSource : ICompatibilitySource
    {
        private readonly Dictionary<string, MethodBase> _methods = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
        private readonly Dictionary<string, Type> _types = new Dictionary<string, Type>(StringComparer.Ordinal);

        public CompatibilityTestMapSource(ICompatibilitySource source, Type replacedType, string replacedName, MethodBase replacement)
        {
            if (source is CompatibilityTestMapSource map)
            {
                _methods = new Dictionary<string, MethodBase>(map._methods, StringComparer.Ordinal);
                _types = new Dictionary<string, Type>(map._types, StringComparer.Ordinal);
            }
            else
            {
                foreach (MethodInfo method in replacedType.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    _methods[MethodFingerprint.MethodKey(method)] = method;
                _types[MethodFingerprint.TypeName(replacedType)] = replacedType;
            }
            foreach (string key in _methods.Keys.ToArray())
            {
                if (key.EndsWith("::" + replacedName + "(System.Int32)", StringComparison.Ordinal))
                    _methods[key] = replacement;
            }
        }

        public MethodBase FindMethod(string key) => _methods.TryGetValue(key, out MethodBase method) ? method : null;
        public Type FindType(string typeName) => _types.TryGetValue(typeName, out Type type) ? type : null;
    }
}
