using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using BepInEx;
using TitanWorlds.Diagnostics;
using UnityEngine;

namespace TitanWorlds.Compatibility
{
    public enum IdentityClassification
    {
        Unknown,
        Unreadable,
        UnsupportedSeries,
        AwaitingRuntimeVersion,
        VersionPending,
        ExactTested,
        SameSeriesUnknown,
        Contradictory
    }

    public sealed class BuildIdentity
    {
        public bool StaticVerified;
        public string Reason;
        public string AssemblySha256 = "";
        public string AssemblyMvid = "";
        public string UnityVersion = "";
        public string GameVersion;
        public int GameBuild = -1;
        public string BepInExVersion = "";
        public bool GameVersionVerified;
        public bool AssemblyLoadedFromMemory;
        public bool ExactAssemblyMatched;
        internal int AssemblyBuild;
        public bool ExactGameVersionMatched;
        public string CompatibilityWarning;
        public IdentityClassification Classification = IdentityClassification.Unknown;
        public string ClassificationReason = "";
        public bool ExactBuildMatched => ExactAssemblyMatched && ExactGameVersionMatched;
        internal bool VerifiedPreloaderAssembly => AssemblyLoadedFromMemory && StaticVerified;
        internal bool KnownSha;
        internal bool KnownMvid;
    }

    /// <summary>
    /// Major-version-gated build identity checks. The assembly digest and MVID are
    /// read from the loaded original assembly file (falling back to BepInEx
    /// ManagedPath when a preloader loads Assembly-CSharp from memory). Minor/patch
    /// updates within the same DSP major series (0.10.*) and Unity major version
    /// (2022.*) continue running with a one-time compatibility notice; only major
    /// DSP/Unity mismatches or unreadable assemblies disable the plugin.
    /// </summary>
    public static class GameBuildIdentity
    {
        internal const string PreviousAssemblySha256 =
            "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c";
        internal const string PreviousAssemblyMvid =
            "4da04a9a-1afb-4478-934f-c1a2256c5347";
        public const string ExpectedAssemblySha256 =
            "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c";
        public const string ExpectedAssemblyMvid =
            "a3d02def-bb21-4a0a-8d49-f164919b9105";
        public const string ExpectedUnityVersion = "2022.3.62f3c1";
        public const string ExpectedGameVersion = "0.10.35.29659";
        public const int ExpectedGameBuild = 29659;
        internal const int PreviousGameBuild = 29151;
        internal const string PreviousGameVersion = "0.10.35.29151";
        public const int ExpectedUnityMajor = 2022;
        public const int ExpectedGameMajor = 0;
        public const int ExpectedGameMinor = 10;

        public static BuildIdentity CheckStatic()
        {
            string unityVersion;
            try
            {
                unityVersion = Application.unityVersion ?? "";
            }
            catch (Exception e)
            {
                return new BuildIdentity
                {
                    Reason = "could not read the Unity version: " + e.GetType().Name
                };
            }

            string assemblyMvid = "";
            string loadedLocation = "";
            string managedPath = "";
            try
            {
                System.Reflection.Assembly assembly = typeof(GameData).Assembly;
                assemblyMvid = assembly.ManifestModule.ModuleVersionId.ToString();
                loadedLocation = assembly.Location ?? "";
                if (string.IsNullOrEmpty(loadedLocation))
                {
                    managedPath = TryGetManagedPath();
                }
            }
            catch (Exception e)
            {
                return new BuildIdentity
                {
                    UnityVersion = unityVersion,
                    AssemblyMvid = assemblyMvid,
                    Reason = "could not read the original assembly identity: " + e.GetType().Name
                };
            }

            return CheckStatic(unityVersion, assemblyMvid, loadedLocation, managedPath, TryGetBepInExVersion());
        }

        internal static BuildIdentity CheckStatic(
            string unityVersion,
            string assemblyMvid,
            string loadedLocation,
            string managedPath,
            string bepInExVersion)
        {
            var identity = new BuildIdentity
            {
                UnityVersion = unityVersion ?? "",
                AssemblyMvid = assemblyMvid ?? ""
            };

            string resolvedPath;
            bool loadedFromMemory;
            if (!TryResolveAssemblyPath(loadedLocation, managedPath, out resolvedPath, out loadedFromMemory))
            {
                identity.AssemblyLoadedFromMemory = loadedFromMemory;
                identity.Classification = IdentityClassification.Unreadable;
                identity.ClassificationReason = "the loaded Assembly-CSharp.dll path is not readable.";
                identity.Reason = "the loaded Assembly-CSharp.dll path is not readable.";
                return identity;
            }

            identity.AssemblyLoadedFromMemory = loadedFromMemory;
            try
            {
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(resolvedPath))
                {
                    identity.AssemblySha256 = Hex(sha.ComputeHash(stream));
                }
            }
            catch (Exception e)
            {
                identity.Classification = IdentityClassification.Unreadable;
                identity.ClassificationReason = "could not read the original assembly identity: " + e.GetType().Name;
                identity.Reason = "could not read the original assembly identity: " + e.GetType().Name;
                return identity;
            }

            int unityMajor;
            if (!TryParseUnityMajor(identity.UnityVersion, out unityMajor) || unityMajor != ExpectedUnityMajor)
            {
                identity.Classification = IdentityClassification.UnsupportedSeries;
                identity.ClassificationReason = "unsupported major Unity runtime version " + identity.UnityVersion +
                    " (expected Unity " + ExpectedUnityMajor + ".x).";
                identity.Reason = identity.ClassificationReason;
                return identity;
            }

            // Each disk hash admits exactly one loaded MVID and runtime build.
            bool previous = string.Equals(identity.AssemblySha256, PreviousAssemblySha256, StringComparison.OrdinalIgnoreCase);
            bool expected = string.Equals(identity.AssemblySha256, ExpectedAssemblySha256, StringComparison.OrdinalIgnoreCase);
            bool shaMatch = previous || expected;
            bool mvidMatch = string.Equals(identity.AssemblyMvid, previous ? PreviousAssemblyMvid : ExpectedAssemblyMvid,
                StringComparison.OrdinalIgnoreCase);
            bool unityExact = string.Equals(identity.UnityVersion, ExpectedUnityVersion, StringComparison.Ordinal);
            identity.KnownSha = shaMatch;
            identity.KnownMvid = string.Equals(identity.AssemblyMvid, PreviousAssemblyMvid, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(identity.AssemblyMvid, ExpectedAssemblyMvid, StringComparison.OrdinalIgnoreCase);
            identity.ExactAssemblyMatched = shaMatch && mvidMatch && unityExact;
            if (identity.ExactAssemblyMatched) identity.AssemblyBuild = previous ? PreviousGameBuild : ExpectedGameBuild;
            if (!identity.ExactAssemblyMatched)
            {
                string mismatch = "";
                if (!shaMatch) mismatch = AppendWarningPart(mismatch, "Assembly-CSharp.dll SHA-256");
                if (!mvidMatch) mismatch = AppendWarningPart(mismatch, "Assembly-CSharp.dll MVID");
                if (!unityExact) mismatch = AppendWarningPart(mismatch, "Unity runtime (" + identity.UnityVersion + ")");
                identity.CompatibilityWarning = AppendWarningPart(identity.CompatibilityWarning, mismatch + " differs from tested build");
            }
            if (shaMatch && !identity.ExactAssemblyMatched)
            {
                // A known disk identity paired with another known MVID, another Unity
                // runtime or any field of the other tested build is a contradiction.
                // Auto-detection must never re-admit such a mixed identity.
                identity.Classification = IdentityClassification.Contradictory;
                identity.ClassificationReason = "the known Assembly-CSharp.dll SHA-256 is paired with a mismatched " +
                    (mvidMatch ? "" : "loaded MVID; ") + (unityExact ? "" : "Unity runtime " + identity.UnityVersion + "; ") +
                    "these identity fields contradict the tested build.";
                identity.ClassificationReason = identity.ClassificationReason.Trim();
            }
            else
            {
                identity.Classification = IdentityClassification.AwaitingRuntimeVersion;
                identity.ClassificationReason = "runtime game version has not been read yet.";
            }
            identity.BepInExVersion = string.IsNullOrEmpty(bepInExVersion) ? "unknown" : bepInExVersion;
            identity.StaticVerified = true;
            return identity;
        }

        internal static bool TryParseUnityMajor(string unityVersion, out int major)
        {
            major = 0;
            if (string.IsNullOrEmpty(unityVersion)) return false;
            int dot = unityVersion.IndexOf('.');
            string head = dot >= 0 ? unityVersion.Substring(0, dot) : unityVersion;
            return int.TryParse(head, NumberStyles.None, CultureInfo.InvariantCulture, out major) && major > 0;
        }

        internal static bool TryParseGameMajorMinor(string gameVersion, out int major, out int minor)
        {
            major = 0;
            minor = 0;
            if (string.IsNullOrEmpty(gameVersion)) return false;
            string[] parts = gameVersion.Split('.');
            if (parts.Length < 2) return false;
            return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor);
        }

        public static bool IsSupportedMajorGameVersion(int major, int minor) =>
            major == ExpectedGameMajor && minor == ExpectedGameMinor;

        public static bool IsSameMajorGameVersion(string versionA, string versionB)
        {
            int majorA, minorA, majorB, minorB;
            return TryParseGameMajorMinor(versionA, out majorA, out minorA) &&
                TryParseGameMajorMinor(versionB, out majorB, out minorB) &&
                majorA == majorB && minorA == minorB;
        }

        internal static string BuildUnverifiedBuildNotice(BuildIdentity identity, bool zh)
        {
            string gameVer = string.IsNullOrEmpty(identity?.GameVersion) ? "unknown" : identity.GameVersion;
            string unityVer = string.IsNullOrEmpty(identity?.UnityVersion) ? "unknown" : identity.UnityVersion;
            if (zh)
            {
                return $"Titan Worlds 已在 DSP {ExpectedGameVersion}（Unity {ExpectedUnityVersion}）完成完整验证。" +
                    $"当前检测到 DSP {gameVer}（Unity {unityVer}），属于同一大版本系列，插件将继续运行而不设门禁。" +
                    "请备份存档；在未验证版本上遇到的任何错误或异常需由玩家自行承担。";
            }
            return $"Titan Worlds was fully verified on DSP {ExpectedGameVersion} (Unity {ExpectedUnityVersion}). " +
                $"Detected DSP {gameVer} (Unity {unityVer}) in the same major series; continuing without a version gate. " +
                "Please back up your saves. Any errors encountered on unverified builds are at your own risk.";
        }

        private static string AppendWarningPart(string existing, string part) =>
            string.IsNullOrEmpty(existing) ? part : existing + "; " + part;

        internal static bool TryResolveAssemblyPath(
            string loadedLocation,
            string managedPath,
            out string resolvedPath,
            out bool loadedFromMemory)
        {
            if (!string.IsNullOrEmpty(loadedLocation))
            {
                loadedFromMemory = false;
                if (!File.Exists(loadedLocation))
                {
                    resolvedPath = null;
                    return false;
                }
                resolvedPath = loadedLocation;
                return true;
            }

            if (!string.IsNullOrEmpty(managedPath))
            {
                string candidate = Path.Combine(managedPath, "Assembly-CSharp.dll");
                if (File.Exists(candidate))
                {
                    resolvedPath = candidate;
                    loadedFromMemory = true;
                    return true;
                }
            }

            resolvedPath = null;
            loadedFromMemory = false;
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string TryGetManagedPath()
        {
            try
            {
                return Paths.ManagedPath ?? "";
            }
            catch
            {
                return "";
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string TryGetBepInExVersion()
        {
            try
            {
                return typeof(BaseUnityPlugin).Assembly.GetName().Version.ToString();
            }
            catch
            {
                return "unknown";
            }
        }

        /// <summary>
        /// Reads the runtime version once GlobalObject has applied Updates/Versions.txt.
        /// Before that the DSP Version struct still has Build=0 and must not be treated
        /// as a supported-version verification.
        /// </summary>
        public static bool TryReadRuntimeVersion(BuildIdentity identity)
        {
            if (identity == null || !identity.StaticVerified)
            {
                return false;
            }
            int major;
            int minor;
            int release;
            int build;
            string fullString;
            try
            {
                Version version = GameConfig.gameVersion;
                major = version.Major;
                minor = version.Minor;
                release = version.Release;
                build = version.Build;
                fullString = version.ToFullString();
            }
            catch (Exception e)
            {
                identity.Reason = "could not read the runtime game version: " + e.GetType().Name;
                return false;
            }
            return EvaluateRuntimeVersion(identity, major, minor, release, build, fullString);
        }

        internal static bool EvaluateRuntimeVersion(
            BuildIdentity identity,
            int major,
            int minor,
            int release,
            int build,
            string fullString)
        {
            if (identity == null || !identity.StaticVerified)
            {
                return false;
            }
            identity.GameVersion = fullString;
            identity.GameBuild = build;
            if (build <= 0)
            {
                if (identity.StaticVerified && identity.Classification != IdentityClassification.Contradictory)
                    identity.Classification = IdentityClassification.VersionPending;
                return false; // not initialized yet
            }
            if (!IsSupportedMajorGameVersion(major, minor))
            {
                identity.GameVersionVerified = false;
                identity.ExactGameVersionMatched = false;
                identity.Classification = IdentityClassification.UnsupportedSeries;
                identity.ClassificationReason = "unsupported major game version " + fullString +
                    " (supported series: " + ExpectedGameMajor + "." + ExpectedGameMinor + ".*).";
                identity.Reason = "unsupported major game version " + fullString +
                    " (supported series: " + ExpectedGameMajor + "." + ExpectedGameMinor +
                    ".*, tested: " + ExpectedGameVersion + ").";
                return false;
            }
            identity.GameVersionVerified = true;
            bool previousHash = string.Equals(identity.AssemblySha256, PreviousAssemblySha256, StringComparison.OrdinalIgnoreCase);
            string expected = previousHash ? PreviousGameVersion : ExpectedGameVersion;
            int expectedBuild = previousHash ? PreviousGameBuild : ExpectedGameBuild;
            bool runtimeMatchesKnownBuild = release == 35 && build == expectedBuild &&
                string.Equals(fullString, expected, StringComparison.Ordinal);
            identity.ExactGameVersionMatched = identity.ExactAssemblyMatched && runtimeMatchesKnownBuild;
            if (identity.KnownSha)
            {
                if (!runtimeMatchesKnownBuild)
                {
                    identity.Classification = IdentityClassification.Contradictory;
                    identity.ClassificationReason = "the tested Assembly-CSharp.dll identity for build " + expectedBuild +
                        " is paired with runtime game version " + fullString +
                        "; known assembly fields and the runtime version contradict each other.";
                }
                else if (identity.ExactAssemblyMatched)
                {
                    identity.Classification = IdentityClassification.ExactTested;
                    identity.ClassificationReason = "all identity fields match the tested build " + expectedBuild + ".";
                }
                else
                {
                    identity.Classification = IdentityClassification.Contradictory;
                    if (string.IsNullOrEmpty(identity.ClassificationReason))
                        identity.ClassificationReason = "the tested assembly hash is paired with mismatched loaded fields.";
                }
            }
            else
            {
                identity.Classification = IdentityClassification.SameSeriesUnknown;
                identity.ClassificationReason = "same DSP/Unity series with an unknown assembly identity; " +
                    "features require independent method and layout verification.";
            }
            if (!identity.ExactGameVersionMatched)
            {
                identity.CompatibilityWarning = AppendWarningPart(
                    identity.CompatibilityWarning,
                    "game version " + fullString + " differs from tested " + expected);
            }
            return true;
        }

        private static string Hex(byte[] bytes) => TitanWorlds.Diagnostics.SnapshotJson.ToHex(bytes);
    }
}
