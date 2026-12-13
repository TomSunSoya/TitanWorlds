using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using TitanWorlds.Compatibility;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.UI;

namespace TitanWorlds.ValidationTests
{
    internal static partial class Program
    {
        private static void RegisterReviewFixes()
        {
            RadiusConstantPatchTests.Register(Run);
            CheatEnablerCompatTests.Register(Run);
            MoonOrbitRowTests.Register(Run);
            Run("validation rejects unknown and cross-paired DSP identities", ReviewAuditedBuilds);
            Run("build identity supports preloader fallback, allows same-major updates with warning, and blocks major mismatches",
                P5DysonUiTests.WithReferences(ReviewPreloaderBuildIdentity));
            Run("runtime game version checks allow same-major builds with notice and gate major mismatches",
                P5DysonUiTests.WithReferences(ReviewMajorVersionCompatibility));
            Run("generation scopes reject stale, out-of-order and cross-thread tokens", ReviewContextOwnership);
            Run("generation scope cleanup preserves the original exception", ReviewContextException);
            Run("expanded diagnostics escape JSON and keep legal snapshot hashes", ReviewExpandedSnapshot);
            Run("Master start messages distinguish the legacy and active contract gates",
                P5DysonUiTests.WithReferences(ReviewMasterStartReasons));
        }

        private static void ReviewContextOwnership()
        {
            int outer = GenerationContext.Push(GenerationContext.NewGame);
            int inner = GenerationContext.Push(GenerationContext.Preview);
            try
            {
                GenerationContext.Pop(outer);
                GenerationContext.Pop(0);
                Assert(GenerationContext.Current == GenerationContext.Preview, "unowned pop changed the current scope");
                string otherContext = null;
                var thread = new Thread(() =>
                {
                    int local = GenerationContext.Push(GenerationContext.Load);
                    try
                    {
                        GenerationContext.Pop(inner);
                        otherContext = GenerationContext.Current;
                    }
                    finally { GenerationContext.Pop(local); }
                });
                thread.Start();
                thread.Join();
                Assert(otherContext == GenerationContext.Load, "a different thread's scope was closed");
                GenerationContext.Pop(inner);
                int next = GenerationContext.Push(GenerationContext.Load);
                try
                {
                    GenerationContext.Pop(inner);
                    Assert(GenerationContext.Current == GenerationContext.Load, "stale scope token was reused");
                }
                finally { GenerationContext.Pop(next); }
                Assert(GenerationContext.Current == GenerationContext.NewGame, "nesting did not restore the outer context");
            }
            finally
            {
                GenerationContext.Pop(inner);
                GenerationContext.Pop(outer);
            }
            Assert(GenerationContext.Current == GenerationContext.Vanilla, "scope remained active after cleanup");
        }

        private static void ReviewContextException()
        {
            var original = new InvalidOperationException("fixture generation error");
            int outer = GenerationContext.Push(GenerationContext.Load);
            int inner = GenerationContext.Push(GenerationContext.Preview);
            try
            {
                try { throw original; }
                finally
                {
                    GenerationContext.Pop(outer);
                    PreviewContextPatch.Finalizer(inner);
                }
            }
            catch (Exception error)
            {
                Assert(ReferenceEquals(error, original), "the generation exception changed");
                Assert(GenerationContext.Current == GenerationContext.Load, "the failed scope closed its parent");
            }
            finally { GenerationContext.Pop(outer); }
            Assert(GenerationContext.Current == GenerationContext.Vanilla, "failed generation leaked a scope");
        }

        private static void ReviewExpandedSnapshot()
        {
            const string legalName = "frozen-layout_5x";
            const string legalLegacyFragment = "{\"mode\":\"expanded\",\"contractSha256\":\"hash\",\"inputFingerprint\":\"input\",\"profile\":\"frozen-layout_5x\"}";
            string legal = SnapshotJson.WriteExpandedFragment("hash", "input", legalName);
            var snapshot = MakeGalaxy(20, 20);
            Assert(legal == legalLegacyFragment, "existing fragment changed");
            Assert(SnapshotJson.Hash(SnapshotJson.WriteSnapshot(snapshot, legal)) ==
                SnapshotJson.Hash(SnapshotJson.WriteSnapshot(snapshot, legalLegacyFragment)), "existing snapshot hash changed");

            const string special = "test \"profile\"\\\n\t示例";
            string escaped = SnapshotJson.WriteExpandedFragment("hash", "input", special);
            using var document = JsonDocument.Parse(SnapshotJson.WriteSnapshot(snapshot, escaped));
            Assert(document.RootElement.GetProperty("p2").GetProperty("profile").GetString() == special,
                "profile name did not survive JSON round trip");

            const string displayName = "用户可见的配置";
            var draft = NewGameSettings.CreateNewGeneration();
            draft.Layout.Name = legalName;
            string directory = Path.Combine(Path.GetTempPath(), "tw-profile-names-" + Guid.NewGuid().ToString("N"));
            var profiles = new UserProfileStore(directory);
            try
            {
                profiles.Save(displayName, draft);
                Assert(profiles.Load(displayName).Freeze().CopyLayout().Name == legalName,
                    "saving a GUI profile changed the frozen P2 name");
            }
            finally
            {
                string path = Path.Combine(directory, displayName + ".json");
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
        }

        private static void ReviewMasterStartReasons()
        {
            Assert(GalaxySetupPanel.ChineseMasterStartReason(MasterRuntimePolicy.PeaceRequired).Contains("旧版宽距"),
                "legacy wide Peace restriction was presented as a central restriction");
            Assert(GalaxySetupPanel.ChineseMasterStartReason(MasterRuntimePolicy.ExperimentDisabled)
                .Contains("EnableMovingStarSystems"), "legacy wide experiment key was omitted");
            CentralMultiStarRuntime.RequireAvailable(isPeaceMode: true);
            CentralMultiStarRuntime.RequireAvailable(isPeaceMode: false, combatLayout: true);
            Assert(GalaxySetupPanel.ChineseMasterStartReason(CentralMultiStarRuntime.StartBlockReason(isPeaceMode: false))
                .Contains("旧版中心"), "legacy central Peace restriction was mislabeled");
        }

        private static void ReviewAuditedBuilds()
        {
            var baseline = AuditedDspBuild.Baseline;
            var update = AuditedDspBuild.Build29659;
            Assert(baseline.Sha256.Equals(GameBuildIdentity.PreviousAssemblySha256, StringComparison.OrdinalIgnoreCase) &&
                baseline.Mvid == new Guid(GameBuildIdentity.PreviousAssemblyMvid), "previous build 29151");
            Assert(update.Sha256.Equals(GameBuildIdentity.ExpectedAssemblySha256, StringComparison.OrdinalIgnoreCase) &&
                update.Mvid == new Guid(GameBuildIdentity.ExpectedAssemblyMvid), "current build 29659");
            Throws<InvalidOperationException>(() => AuditedDspBuild.Match(baseline.Sha256, update.Mvid));
            Throws<InvalidOperationException>(() => AuditedDspBuild.Match(update.Sha256, baseline.Mvid));
            Throws<InvalidOperationException>(() => AuditedDspBuild.Match(new string('0', 64), update.Mvid));
            Throws<InvalidOperationException>(() => AuditedDspBuild.Match(update.Sha256, Guid.Empty));
        }

        private static void ReviewPreloaderBuildIdentity()
        {
            string realPath = typeof(GameData).Assembly.Location;
            string realManaged = Path.GetDirectoryName(realPath);
            var build = AuditedDspBuild.Require(typeof(GameData).Module);
            string expectedSha = build.Sha256;
            string expectedMvid = build.Mvid.ToString();
            string expectedUnity = GameBuildIdentity.ExpectedUnityVersion;

            void CheckAssemblyStatus(BuildIdentity identity)
            {
                bool baseline = build == AuditedDspBuild.Baseline;
                Assert(identity.ExactAssemblyMatched && identity.AssemblyBuild == (baseline ? 29151 : 29659),
                    "disk hash and loaded MVID must identify the same supported build");
                Assert(string.IsNullOrEmpty(identity.CompatibilityWarning), "verified pairs need no notice");
            }

            // 1. Non-empty valid loadedLocation -> normal disk load.
            BuildIdentity normal = GameBuildIdentity.CheckStatic(
                expectedUnity, expectedMvid, realPath, realManaged, "5.4.17.0");
            Assert(normal.StaticVerified, "valid disk path must pass static verification");
            CheckAssemblyStatus(normal);
            Assert(!normal.AssemblyLoadedFromMemory, "valid disk path must not be marked loaded from memory");
            Assert(!normal.VerifiedPreloaderAssembly, "a normal disk load must not emit the preloader verification notice");
            Assert(string.Equals(normal.AssemblySha256, expectedSha, StringComparison.OrdinalIgnoreCase),
                "normal path SHA-256 mismatch");
            Assert(string.Equals(normal.AssemblyMvid, expectedMvid, StringComparison.OrdinalIgnoreCase),
                "normal path MVID mismatch");

            // 2. Non-empty missing loadedLocation must NOT fall back to managedPath.
            string missingPath = Path.Combine(realManaged, "DoesNotExist-Assembly-CSharp.dll");
            BuildIdentity nonEmptyMissing = GameBuildIdentity.CheckStatic(
                expectedUnity, expectedMvid, missingPath, realManaged, "5.4.17.0");
            Assert(!nonEmptyMissing.StaticVerified, "non-empty missing path must fail closed");
            Assert(!nonEmptyMissing.AssemblyLoadedFromMemory, "non-empty missing path must not fall back");
            Assert(nonEmptyMissing.Reason == "the loaded Assembly-CSharp.dll path is not readable.",
                "unexpected failure reason for non-empty missing path: " + nonEmptyMissing.Reason);

            // 3. Empty and null loadedLocation with valid managedPath -> preloader fallback succeeds.
            foreach (string emptyLoc in new[] { "", null })
            {
                BuildIdentity memoryOk = GameBuildIdentity.CheckStatic(
                    expectedUnity, expectedMvid, emptyLoc, realManaged, "5.4.17.0");
                Assert(memoryOk.StaticVerified, "empty Location with valid ManagedPath must verify");
                CheckAssemblyStatus(memoryOk);
                Assert(memoryOk.AssemblyLoadedFromMemory, "empty Location must mark AssemblyLoadedFromMemory");
                Assert(memoryOk.VerifiedPreloaderAssembly, "a verified preloader must emit its verification notice");
                Assert(string.Equals(memoryOk.AssemblySha256, expectedSha, StringComparison.OrdinalIgnoreCase),
                    "memory fallback SHA-256 mismatch");
                Assert(string.Equals(memoryOk.AssemblyMvid, expectedMvid, StringComparison.OrdinalIgnoreCase),
                    "memory fallback MVID mismatch");
            }

            // 4. Empty loadedLocation with different on-disk Assembly-CSharp.dll SHA-256 -> allowed with warning.
            string differentDir = Path.Combine(Path.GetTempPath(), "tw-buildid-diff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(differentDir);
            try
            {
                File.WriteAllBytes(Path.Combine(differentDir, "Assembly-CSharp.dll"), new byte[] { 1, 2, 3, 4 });
                BuildIdentity differentSha = GameBuildIdentity.CheckStatic(
                    expectedUnity, expectedMvid, "", differentDir, "5.4.17.0");
                Assert(differentSha.StaticVerified, "different on-disk assembly within same Unity major must be allowed");
                Assert(!differentSha.ExactAssemblyMatched, "different SHA-256 must clear ExactAssemblyMatched");
                Assert(differentSha.AssemblyLoadedFromMemory, "empty Location fallback must mark AssemblyLoadedFromMemory");
                Assert(!string.IsNullOrEmpty(differentSha.CompatibilityWarning),
                    "different on-disk assembly must record CompatibilityWarning");
            }
            finally
            {
                if (Directory.Exists(differentDir)) Directory.Delete(differentDir, recursive: true);
            }

            // 5. Empty loadedLocation with different in-memory MVID -> allowed with warning.
            BuildIdentity differentMvid = GameBuildIdentity.CheckStatic(
                expectedUnity, Guid.Empty.ToString(), "", realManaged, "5.4.17.0");
            Assert(differentMvid.StaticVerified, "different in-memory MVID within same Unity major must be allowed");
            Assert(!differentMvid.ExactAssemblyMatched, "different MVID must clear ExactAssemblyMatched");
            Assert(!string.IsNullOrEmpty(differentMvid.CompatibilityWarning),
                "different MVID must record CompatibilityWarning");

            // 6. Empty loadedLocation with empty or missing managedPath -> unreadable failure.
            foreach (string badManaged in new[] { "", null, Path.Combine(Path.GetTempPath(), "tw-missing-managed-" + Guid.NewGuid().ToString("N")) })
            {
                BuildIdentity unreadable = GameBuildIdentity.CheckStatic(
                    expectedUnity, expectedMvid, "", badManaged, "5.4.17.0");
                Assert(!unreadable.StaticVerified, "missing managedPath must fail closed");
                Assert(unreadable.Reason == "the loaded Assembly-CSharp.dll path is not readable.",
                    "unexpected failure reason for missing managedPath: " + unreadable.Reason);
            }

            // 7. Different Unity patch/minor within Unity 2022.* -> allowed with warning.
            BuildIdentity patchUnity = GameBuildIdentity.CheckStatic(
                "2022.3.99f1", expectedMvid, "", realManaged, "5.4.17.0");
            Assert(patchUnity.StaticVerified, "same Unity major (2022.*) must be allowed");
            Assert(!patchUnity.ExactAssemblyMatched, "different Unity patch must clear ExactAssemblyMatched");
            Assert(!string.IsNullOrEmpty(patchUnity.CompatibilityWarning),
                "different Unity patch must record CompatibilityWarning");

            // 8. Major Unity version mismatch or unparseable Unity version -> fails closed.
            foreach (string badUnity in new[] { "2023.1.0f1", "6000.0.1f1", "" })
            {
                BuildIdentity wrongMajorUnity = GameBuildIdentity.CheckStatic(
                    badUnity, expectedMvid, "", realManaged, "5.4.17.0");
                Assert(!wrongMajorUnity.StaticVerified, "wrong major Unity version must fail closed: " + badUnity);
                Assert(!wrongMajorUnity.VerifiedPreloaderAssembly, "rejected Unity version must suppress preloader notice");
                Assert(wrongMajorUnity.Reason != null && wrongMajorUnity.Reason.StartsWith("unsupported major Unity runtime version ", StringComparison.Ordinal),
                    "unexpected failure reason for major Unity mismatch: " + wrongMajorUnity.Reason);
            }
        }

        private static void ReviewMajorVersionCompatibility()
        {
            string realPath = typeof(GameData).Assembly.Location;
            string realManaged = Path.GetDirectoryName(realPath);
            var build = AuditedDspBuild.Require(typeof(GameData).Module);
            string expectedMvid = build.Mvid.ToString();
            string expectedUnity = GameBuildIdentity.ExpectedUnityVersion;

            int currentBuild = build == AuditedDspBuild.Baseline ? 29151 : 29659;
            int otherBuild = currentBuild == 29151 ? 29659 : 29151;
            var other = currentBuild == 29151 ? AuditedDspBuild.Build29659 : AuditedDspBuild.Baseline;
            var mixed = GameBuildIdentity.CheckStatic(expectedUnity, other.Mvid.ToString(), realPath, realManaged, "5.4.17.0");
            Assert(!mixed.ExactAssemblyMatched && mixed.AssemblyBuild == 0, "cross-paired hashes and MVIDs rejected");
            BuildIdentity exact = GameBuildIdentity.CheckStatic(
                expectedUnity, expectedMvid, realPath, realManaged, "5.4.17.0");
            Assert(GameBuildIdentity.EvaluateRuntimeVersion(exact, 0, 10, 35, currentBuild, "0.10.35." + currentBuild),
                "exact game version must pass");
            Assert(exact.GameVersionVerified && exact.ExactGameVersionMatched && exact.ExactBuildMatched &&
                string.IsNullOrEmpty(exact.CompatibilityWarning), "exact assembly/runtime pair accepted");

            // Build == 0 (pending initialization) -> returns false without disabling.
            BuildIdentity pending = GameBuildIdentity.CheckStatic(
                expectedUnity, expectedMvid, realPath, realManaged, "5.4.17.0");
            Assert(!GameBuildIdentity.EvaluateRuntimeVersion(pending, 0, 0, 0, 0, "0.0.0.0"),
                "uninitialized build=0 must return false");
            Assert(!pending.GameVersionVerified, "uninitialized build=0 must stay unverified");

            // Minor/patch updates within 0.10.* -> allowed with notice.
            foreach (var sample in new[]
            {
                (release: 35, build: 29200, text: "0.10.35.29200"),
                (release: 35, build: otherBuild, text: "0.10.35." + otherBuild),
                (release: 36, build: 30001, text: "0.10.36.30001")
            })
            {
                BuildIdentity minor = GameBuildIdentity.CheckStatic(
                    expectedUnity, expectedMvid, realPath, realManaged, "5.4.17.0");
                Assert(GameBuildIdentity.EvaluateRuntimeVersion(minor, 0, 10, sample.release, sample.build, sample.text),
                    "minor update " + sample.text + " within 0.10.* must pass");
                Assert(minor.GameVersionVerified, "minor update must verify GameVersionVerified");
                Assert(!minor.ExactGameVersionMatched && !minor.ExactBuildMatched,
                    "minor update must not claim ExactBuildMatched");
                Assert(!string.IsNullOrEmpty(minor.CompatibilityWarning),
                    "minor update must populate CompatibilityWarning");

                string zhNotice = GameBuildIdentity.BuildUnverifiedBuildNotice(minor, zh: true);
                string enNotice = GameBuildIdentity.BuildUnverifiedBuildNotice(minor, zh: false);
                Assert(zhNotice.Contains(sample.text) && zhNotice.Contains(GameBuildIdentity.ExpectedGameVersion) && zhNotice.Contains("自行承担"),
                    "Chinese unverified-build notice missing required details: " + zhNotice);
                Assert(enNotice.Contains(sample.text) && enNotice.Contains(GameBuildIdentity.ExpectedGameVersion) && enNotice.Contains("at your own risk"),
                    "English unverified-build notice missing required details: " + enNotice);
            }

            // Major version updates -> fail closed.
            foreach (var majorSample in new[]
            {
                (major: 0, minor: 11, release: 0, build: 31000, text: "0.11.0.31000"),
                (major: 1, minor: 0, release: 0, build: 40000, text: "1.0.0.40000"),
                (major: 0, minor: 9, release: 27, build: 15466, text: "0.9.27.15466")
            })
            {
                BuildIdentity majorMismatch = GameBuildIdentity.CheckStatic(
                    expectedUnity, expectedMvid, realPath, realManaged, "5.4.17.0");
                Assert(!GameBuildIdentity.EvaluateRuntimeVersion(
                        majorMismatch, majorSample.major, majorSample.minor, majorSample.release, majorSample.build, majorSample.text),
                    "major update " + majorSample.text + " must fail closed");
                Assert(!majorMismatch.GameVersionVerified, "major update must keep GameVersionVerified=false");
                Assert(majorMismatch.Reason != null && majorMismatch.Reason.Contains("unsupported major game version"),
                    "major update reason mismatch: " + majorMismatch.Reason);
            }

            // Save-load major-version helper checks.
            Assert(GameBuildIdentity.IsSameMajorGameVersion("0.10.35.29151", "0.10.35.29200"), "same patch series must match");
            Assert(GameBuildIdentity.IsSameMajorGameVersion("0.10.35.29151", "0.10.36.30001"), "same 0.10 minor series must match");
            Assert(!GameBuildIdentity.IsSameMajorGameVersion("0.10.35.29151", "0.11.0.31000"), "0.11 must not match 0.10");
            Assert(!GameBuildIdentity.IsSameMajorGameVersion("0.10.35.29151", "1.0.0.40000"), "1.0 must not match 0.10");
            Assert(!GameBuildIdentity.IsSameMajorGameVersion("0.10.35.29151", "0.9.27.15466"), "0.9 must not match 0.10");
            Assert(!GameBuildIdentity.IsSameMajorGameVersion("", "0.10.35.29151"), "empty version must not match");
        }
    }
}
