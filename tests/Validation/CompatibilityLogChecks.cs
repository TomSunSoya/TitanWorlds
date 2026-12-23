using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Plugin;

namespace TitanWorlds.ValidationTests
{
    internal static class CompatibilityLogChecks
    {
        private const string SensitiveOwner = "DemoUser.MyFactory.dsv.seed-24681357";
        private static readonly string[] Canaries =
        {
            @"C:\Users\AuditFake\MyTest.dsv" + "\r\nseed-24681357",
            @"C:\Users\AuditFake\MyTest.dsv" + "\nseed-24681357",
            @"C:\Users\DemoUser\Documents\Dyson Sphere Program\Save\Fixture.dsv",
            SensitiveOwner, "DemoUser", "Fixture.dsv", "seed-24681357"
        };

        internal sealed class IlOperands
        {
            internal readonly List<KeyValuePair<string, string>> Calls = new List<KeyValuePair<string, string>>();
            internal readonly List<string> Strings = new List<string>();
        }

        internal static void Run(Func<MethodBase, IlOperands> readOperands, bool patchMethods)
        {
            var oldLog = TitanWorldsPlugin.Log;
            var oldIdentity = TitanWorldsPlugin.Identity;
            var oldEvaluation = FeatureCompatibility.Current;
            const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
            FieldInfo notified = typeof(TitanWorldsPlugin).GetField("_unverifiedBuildNotified", privateStatic);
            MethodInfo notify = typeof(TitanWorldsPlugin).GetMethod("NotifyUnverifiedBuildIfNeeded", privateStatic);
            bool wasNotified = (bool)notified.GetValue(null);
            var lines = new List<string>();
            using var source = new ManualLogSource("Compatibility log regression");
            EventHandler<LogEventArgs> capture = (_, args) => lines.Add((string)args.Data);
            source.LogEvent += capture;
            try
            {
                TitanWorldsPlugin.Log = source;
                FeatureCompatibility.Publish(null);
                OptionalPatchGroups.ResetForTests();
                foreach (string canary in Canaries)
                {
                    var validation = new PatchGroupPlan
                    {
                        Feature = FeatureId.MinimapUpload,
                        ExtraValidation = () => throw new InvalidOperationException(canary),
                        Apply = (_, audit) => { }
                    };
                    OptionalPatchGroups.InstallPlan(validation, retry: true);
                    Expect(lines, "TW_FEATURE_UNAVAILABLE feature=MinimapUpload stage=validate reason=validation-exception exception=InvalidOperationException");
                    validation.ExtraValidation = () => canary;
                    OptionalPatchGroups.InstallPlan(validation, retry: true);
                    Expect(lines, "TW_FEATURE_UNAVAILABLE feature=MinimapUpload stage=validate reason=validation-failed");

                    CheckWarning(lines, notify, notified, canary, validFields: false);
                    CheckWarning(lines, notify, notified, canary, validFields: true);
                    CheckError(lines, "TW_FEATURE_REVALIDATE_FAILED", "create-galaxy", "revalidation-exception", canary);
                    CheckError(lines, "TW_FEATURE_REVALIDATE_FAILED", "save-load", "revalidation-exception", canary);
                    CheckError(lines, "TW_VERSION_CHECK_ERROR", "runtime-version", "version-check-exception", canary);
                    if (patchMethods)
                    {
                        CheckFailedApply(lines, canary, cleanupFails: false);
                        CheckFailedApply(lines, canary, cleanupFails: true);
                    }
                }
                if (patchMethods) CheckLateConflict(lines);
                CheckHandler(readOperands, typeof(CreateGalaxyPatch).GetMethod("Prefix"),
                    "TW_FEATURE_REVALIDATE_FAILED", "create-galaxy", "revalidation-exception");
                CheckHandler(readOperands, typeof(SaveLoadScopePatch).GetMethod("Prefix"),
                    "TW_FEATURE_REVALIDATE_FAILED", "save-load", "revalidation-exception");
                CheckHandler(readOperands, typeof(TitanWorldsRuntime).GetMethod("Update",
                    BindingFlags.Instance | BindingFlags.NonPublic),
                    "TW_VERSION_CHECK_ERROR", "runtime-version", "version-check-exception");
            }
            finally
            {
                source.LogEvent -= capture;
                TitanWorldsPlugin.Log = oldLog;
                TitanWorldsPlugin.Identity = oldIdentity;
                notified.SetValue(null, wasNotified);
                FeatureCompatibility.Publish(oldEvaluation);
                OptionalPatchGroups.ResetForTests();
            }
        }

        private static void CheckWarning(List<string> lines, MethodInfo notify, FieldInfo notified,
            string canary, bool validFields)
        {
            string sha = new string('a', 64);
            TitanWorldsPlugin.Identity = new BuildIdentity
            {
                StaticVerified = true, GameVersionVerified = true,
                Classification = IdentityClassification.SameSeriesUnknown,
                GameBuild = validFields ? 29999 : -1,
                GameVersion = validFields ? "0.10.35.29999" : canary,
                UnityVersion = validFields ? "2022.3.62f3c1" : canary,
                AssemblySha256 = validFields ? sha.ToUpperInvariant() : canary,
                ClassificationReason = canary, CompatibilityWarning = canary
            };
            notified.SetValue(null, false);
            notify.Invoke(null, null);
            Expect(lines, "TW_UNVERIFIED_GAME_BUILD gameVersion=" + (validFields ? "0.10.35.29999" : "unverified") +
                " build=" + (validFields ? "29999" : "unknown") + " classification=SameSeriesUnknown expected=" +
                GameBuildIdentity.ExpectedGameVersion + " unity=" + (validFields ? "2022.3.62f3c1" : "unverified") +
                " assemblySha256=" + (validFields ? sha : "unverified") + " reason=assembly-sha-mismatch");
        }

        private static void CheckError(List<string> lines, string eventName, string stage, string reason, string canary)
        {
            MethodInfo safeLogWarning = typeof(TitanWorldsPlugin).GetMethod("SafeLogWarning",
                BindingFlags.NonPublic | BindingFlags.Static);
            Require(safeLogWarning != null, "TitanWorldsPlugin.SafeLogWarning missing");
            safeLogWarning.Invoke(null, new object[]
            {
                CompatibilityReport.FormatCompatibilityErrorLog(eventName, stage, reason, new InvalidOperationException(canary))
            });
            Expect(lines, eventName + " stage=" + stage + " reason=" + reason + " exception=InvalidOperationException");
        }

        private static void CheckHandler(Func<MethodBase, IlOperands> readOperands,
            MethodInfo method, string eventName, string stage, string reason)
        {
            IlOperands ops = readOperands(method);
            Require(!ops.Calls.Any(c => c.Value == "get_Message"),
                method + " reads the raw exception message");
            Require(ops.Calls.Any(c => c.Key == typeof(CompatibilityReport).FullName &&
                    c.Value == nameof(CompatibilityReport.FormatCompatibilityErrorLog)) &&
                ops.Calls.Any(c => c.Key == typeof(TitanWorldsPlugin).FullName && c.Value == "SafeLogWarning") &&
                ops.Strings.Contains(eventName) && ops.Strings.Contains(stage) && ops.Strings.Contains(reason),
                method + " must send the fixed event, stage and reason through the compatibility formatter");
        }

        private static void CheckFailedApply(List<string> lines, string canary, bool cleanupFails)
        {
            MethodInfo target = typeof(CompatibilityLogChecks).GetMethod(nameof(PatchTarget));
            const string owner = "tw.test.log-rollback";
            var plan = new PatchGroupPlan
            {
                Feature = FeatureId.FirstLandingUpload,
                Owner = owner,
                TargetMethods = new[] { target },
                ExpectedPatchedMethods = 1,
                Apply = (harmony, audit) =>
                {
                    harmony.Patch(target, postfix: new HarmonyMethod(typeof(CompatibilityLogChecks), nameof(FixturePostfix)));
                    throw new InvalidOperationException(canary);
                }
            };
            if (cleanupFails) plan.CleanupOverride = harmony => false;
            try
            {
                PatchGroupState state = OptionalPatchGroups.InstallPlan(plan, retry: true);
                Require(!state.Installed && state.FailureReason.Contains(canary), "internal install failure reason lost");
                Require((Harmony.GetPatchInfo(target)?.Owners.Contains(owner) == true) == cleanupFails,
                    "rollback patch metadata disagrees with cleanup result");
                if (cleanupFails)
                {
                    Expect(lines,
                        "TW_FEATURE_RESIDUE_BLOCK feature=FirstLandingUpload stage=install reason=patch-cleanup-unverified exception=InvalidOperationException",
                        "TW_FEATURE_INSTALL_FAILED feature=FirstLandingUpload stage=install reason=patch-cleanup-unverified cleaned=false exception=InvalidOperationException");
                    Require(OptionalPatchGroups.ResidualPatchesBlockWorlds && OptionalPatchGroups.ResidualReason ==
                        "patch cleanup could not be verified for FirstLandingUpload (install/install-exception).",
                        "residual world block must only contain fixed diagnostic tokens");
                }
                else
                    Expect(lines, "TW_FEATURE_INSTALL_FAILED feature=FirstLandingUpload stage=install reason=install-exception cleaned=true exception=InvalidOperationException");
            }
            finally
            {
                new Harmony(owner).UnpatchSelf();
                OptionalPatchGroups.ForgetResidualForTests();
            }
        }

        private static void CheckLateConflict(List<string> lines)
        {
            var game = typeof(GameData).Assembly;
            var identity = GameBuildIdentity.CheckStatic(GameBuildIdentity.ExpectedUnityVersion,
                game.ManifestModule.ModuleVersionId.ToString(), game.Location, Path.GetDirectoryName(game.Location), "5.4.17.0");
            Require(GameBuildIdentity.EvaluateRuntimeVersion(identity, 0, 10, 35, identity.AssemblyBuild,
                "0.10.35." + identity.AssemblyBuild) && identity.ExactBuildMatched, "expected an audited host build");
            TitanWorldsPlugin.Identity = identity;
            var target = typeof(CompatibilityLogChecks).GetMethod(nameof(PatchTarget));
            var postfix = new HarmonyMethod(typeof(CompatibilityLogChecks), nameof(FixturePostfix));
            const string owner = "Fixture.dsv";
            var late = new Harmony(SensitiveOwner);
            try
            {
                var state = OptionalPatchGroups.InstallPlan(new PatchGroupPlan
                {
                    Feature = FeatureId.SingleInputSmelt, Owner = owner, Baseline = SensitiveOwner, Variant = SensitiveOwner,
                    TargetMethods = new[] { target }, ExpectedPatchedMethods = 1,
                    Apply = (harmony, audit) => harmony.Patch(target, postfix: postfix)
                });
                Require(state.Installed, "late conflict fixture must start installed");
                Expect(lines, "TW_FEATURE_INSTALLED feature=SingleInputSmelt owner=custom-group patches=1 matches=0 rewrites=0 baseline=unknown");
                late.Patch(target, postfix: postfix);
                OptionalPatchGroups.RevalidateBeforeLoad();
                Require(!state.Installed && OptionalPatchGroups.ConflictPlugins().Contains(SensitiveOwner) &&
                    Harmony.GetPatchInfo(target).Owners.Contains(SensitiveOwner),
                    "late conflict must remove only the optional group and retain the foreign owner internally");
                Expect(lines, "TW_FEATURE_UNINSTALLED feature=SingleInputSmelt owner=custom-group",
                    "TW_FEATURE_DISABLED_BEFORE_LOAD feature=SingleInputSmelt stage=revalidate reason=plugin-conflict");
            }
            finally
            {
                late.UnpatchSelf();
                new Harmony(owner).UnpatchSelf();
            }
        }

        public static int PatchTarget(int n) => n + 1;
        public static void FixturePostfix() { }

        private static void Expect(List<string> lines, params string[] expected)
        {
            Require(lines.SequenceEqual(expected, StringComparer.Ordinal),
                "expected LogEvent: " + string.Join(" / ", expected) + ", got: " + string.Join(" / ", lines));
            lines.Clear();
        }

        private static void Require(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
        }
    }
}
