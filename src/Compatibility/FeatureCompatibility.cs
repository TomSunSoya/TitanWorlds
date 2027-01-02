using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace TitanWorlds.Compatibility
{
    public enum FeatureState
    {
        Pending,
        ExactVerified,
        AutoDetected,
        Restricted,
        Mismatch,
        IdentityBlocked
    }

    public sealed class FeatureDecision
    {
        public FeatureId Feature;
        public FeatureState State;
        public bool Matched;
        public bool Allowed;
        public string Baseline = "";
        public string Variant = "";
        public string Reason = "";
        public string Checkpoint = "";

        public bool IsCentral => Feature == FeatureId.CentralMultiStarPhysics;
    }

    public sealed class CompatibilityEvaluation
    {
        public BuildIdentity Identity;
        public IdentityClassification Classification;
        public bool VersionReady;
        public string Summary = "";
        public FeatureDecision[] Features = Array.Empty<FeatureDecision>();

        public FeatureDecision Get(FeatureId feature)
        {
            foreach (FeatureDecision item in Features)
                if (item.Feature == feature) return item;
            return new FeatureDecision
            {
                Feature = feature, State = FeatureState.IdentityBlocked, Reason = "feature decision missing"
            };
        }

        public bool CentralAvailable => Get(FeatureId.CentralMultiStarPhysics).Allowed;
        public string CentralVariant => Get(FeatureId.CentralMultiStarPhysics).Variant;
    }

    internal interface ICompatibilitySource
    {
        MethodBase FindMethod(string key);
        Type FindType(string typeName);
    }

    internal sealed class LoadedAssemblyCompatibilitySource : ICompatibilitySource
    {
        private readonly Assembly _assembly;
        private readonly Dictionary<string, MethodBase> _methods = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _searched = new Dictionary<string, bool>(StringComparer.Ordinal);

        internal LoadedAssemblyCompatibilitySource(Assembly assembly)
        {
            _assembly = assembly ?? typeof(GameData).Assembly;
        }

        public MethodBase FindMethod(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (_methods.TryGetValue(key, out MethodBase found)) return found;
            if (_searched.ContainsKey(key)) return null;
            _searched[key] = true;
            try
            {
                int split = key.IndexOf("::", StringComparison.Ordinal);
                if (split <= 0) return null;
                string typeName = key.Substring(0, split);
                int open = key.IndexOf('(', split + 2);
                if (open < 0) return null;
                string methodName = key.Substring(split + 2, open - split - 2);
                Type type = _assembly.GetType(typeName, throwOnError: false);
                if (type == null) return null;
                foreach (MethodBase candidate in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic |
                        BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                {
                    string candidateName = candidate.IsConstructor
                        ? (candidate.IsStatic ? ".cctor" : ".ctor")
                        : candidate.Name;
                    if (candidateName != methodName) continue;
                    if (!string.Equals(MethodFingerprint.MethodKey(candidate), key, StringComparison.Ordinal)) continue;
                    _methods[key] = candidate;
                    return candidate;
                }
            }
            catch
            {
                // The caller reports this dependency as unreadable for its group.
            }
            return null;
        }

        public Type FindType(string typeName) =>
            string.IsNullOrEmpty(typeName) ? null : _assembly.GetType(typeName, throwOnError: false);
    }

    /// <summary>
    /// Read-only feature detection. Each feature is matched atomically against a
    /// single audited baseline profile; callers, callees and field shapes are
    /// never mixed between baselines. No network or external rule loading occurs.
    /// </summary>
    public static class FeatureCompatibility
    {
        private sealed class CachedSource : ICompatibilitySource
        {
            private readonly ICompatibilitySource _inner;
            private readonly Dictionary<string, MethodFingerprint.Result> _methods =
                new Dictionary<string, MethodFingerprint.Result>(StringComparer.Ordinal);
            private readonly Dictionary<string, MethodFingerprint.ShapeResult> _shapes =
                new Dictionary<string, MethodFingerprint.ShapeResult>(StringComparer.Ordinal);

            internal CachedSource(ICompatibilitySource inner) { _inner = inner; }

            public MethodBase FindMethod(string key) => _inner.FindMethod(key);
            public Type FindType(string typeName) => _inner.FindType(typeName);

            internal MethodFingerprint.Result Method(string key)
            {
                if (_methods.TryGetValue(key, out MethodFingerprint.Result result)) return result;
                try
                {
                    MethodBase method = _inner.FindMethod(key);
                    result = method == null
                        ? new MethodFingerprint.Result { Key = key, Error = "method not found" }
                        : MethodFingerprint.Compute(method);
                }
                catch (Exception e)
                {
                    result = new MethodFingerprint.Result
                    {
                        Key = key,
                        Error = "dependency query failed: " + e.GetType().Name
                    };
                }
                _methods[key] = result;
                return result;
            }

            internal MethodFingerprint.ShapeResult Shape(string typeName, string[] fields)
            {
                string key = typeName + "{" + string.Join(",", fields) + "}";
                if (_shapes.TryGetValue(key, out MethodFingerprint.ShapeResult result)) return result;
                try
                {
                    Type type = _inner.FindType(typeName);
                    result = type == null
                        ? new MethodFingerprint.ShapeResult { Key = key, Error = "type not found" }
                        : MethodFingerprint.ComputeFieldShape(type, fields);
                }
                catch (Exception e)
                {
                    result = new MethodFingerprint.ShapeResult
                    {
                        Key = key,
                        Error = "layout query failed: " + e.GetType().Name
                    };
                }
                _shapes[key] = result;
                return result;
            }
        }

        private static CompatibilityEvaluation _current;

        /// <summary>Latest evaluation published for the report and hot-path state.</summary>
        internal static CompatibilityEvaluation Current => Volatile.Read(ref _current);

        internal static void Publish(CompatibilityEvaluation evaluation) =>
            Volatile.Write(ref _current, evaluation);

        internal static void Clear() => Volatile.Write(ref _current, null);

        internal static CompatibilityEvaluation Evaluate(BuildIdentity identity, bool versionReady,
            IEnumerable<FeatureBaselineProfile> profiles = null, ICompatibilitySource source = null,
            bool forceAutoDetect = false)
        {
            FeatureBaselineProfile[] catalog = (profiles ?? VerifiedFeatureProfiles.Baselines).ToArray();
            var cached = new CachedSource(source ?? new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly));
            var evaluation = new CompatibilityEvaluation
            {
                Identity = identity,
                VersionReady = versionReady,
                Classification = identity?.Classification ?? IdentityClassification.Unreadable
            };
            IdentityClassification classification = evaluation.Classification;
            if (forceAutoDetect && identity != null && identity.GameVersionVerified &&
                classification == IdentityClassification.ExactTested)
                classification = IdentityClassification.SameSeriesUnknown;

            bool blocked = classification == IdentityClassification.Unreadable ||
                classification == IdentityClassification.UnsupportedSeries ||
                classification == IdentityClassification.Contradictory ||
                !identityStatic(identity);
            bool pending = !blocked && (!versionReady || identity == null || !identity.GameVersionVerified ||
                identity.GameBuild <= 0 || classification == IdentityClassification.VersionPending ||
                classification == IdentityClassification.AwaitingRuntimeVersion ||
                classification == IdentityClassification.Unknown);
            bool exact = !blocked && !pending && classification == IdentityClassification.ExactTested;
            bool auto = !blocked && !pending && classification == IdentityClassification.SameSeriesUnknown;

            var decisions = new List<FeatureDecision>();
            foreach (FeatureId feature in Enum.GetValues(typeof(FeatureId)).Cast<FeatureId>())
            {
                FeatureDecision decision = new FeatureDecision { Feature = feature };
                try
                {
                if (blocked)
                {
                    decision.State = FeatureState.IdentityBlocked;
                    decision.Reason = identity == null
                        ? "assembly identity is unavailable."
                        : (!string.IsNullOrEmpty(identity.ClassificationReason)
                            ? identity.ClassificationReason
                            : identity.Reason ?? "unsupported or contradictory assembly identity.");
                }
                else if (pending)
                {
                    decision.State = FeatureState.Pending;
                    decision.Reason = "runtime game version is pending or the identity is not yet verified.";
                }
                else if (exact)
                {
                    string build = identity.AssemblyBuild == GameBuildIdentity.PreviousGameBuild
                        ? VerifiedFeatureProfiles.Build29151 : VerifiedFeatureProfiles.Build29659;
                    FeatureBaselineProfile[] candidates = catalog
                        .Where(p => p.Feature == feature && p.Build == build).ToArray();
                    FeatureDecision match = MatchAny(candidates, cached, out string checkpoint);
                    if (match != null)
                    {
                        decision.State = FeatureState.ExactVerified;
                        decision.Matched = true;
                        decision.Allowed = true;
                        decision.Baseline = match.Baseline;
                        decision.Variant = match.Variant;
                        decision.Reason = "runtime method bodies and field shapes match the tested build " +
                            build + " profile.";
                    }
                    else
                    {
                        decision.State = FeatureState.Mismatch;
                        decision.Checkpoint = checkpoint;
                        decision.Reason = "loaded method bodies differ from the tested build " + build +
                            " profile (" + checkpoint + ").";
                    }
                }
                else if (auto)
                {
                    FeatureBaselineProfile[] candidates = catalog.Where(p => p.Feature == feature).ToArray();
                    FeatureDecision match = MatchAny(candidates, cached, out string checkpoint);
                    if (match != null)
                    {
                        decision.Matched = true;
                        decision.Baseline = match.Baseline;
                        decision.Variant = match.Variant;
                        if (feature == FeatureId.ProliferatorGoalRead)
                        {
                            decision.State = FeatureState.Restricted;
                            decision.Allowed = false;
                            decision.Reason = "automatic detection matched verified build " + match.Baseline +
                                ", but the read-in-place goal evaluation remains disabled on non-tested builds " +
                                "until isolation to expanded worlds is proven.";
                        }
                        else if (feature == FeatureId.NativeTerrainNoise)
                        {
                            decision.State = FeatureState.Restricted;
                            decision.Allowed = false;
                            decision.Reason = "automatic detection matched verified build " + match.Baseline +
                                ", but native terrain replacement remains restricted to fully verified builds " +
                                "until static table values and runtime precision are independently proven.";
                        }
                        else if (feature == FeatureId.NativeQueryHeight)
                        {
                            decision.State = FeatureState.Restricted;
                            decision.Allowed = false;
                            decision.Reason = "automatic detection matched verified build " + match.Baseline +
                                ", but native height query replacement remains restricted to fully verified builds " +
                                "until runtime precision is independently proven.";
                        }
                        else
                        {
                            decision.State = FeatureState.AutoDetected;
                            decision.Allowed = true;
                            decision.Reason = "method and layout digest checklist matched verified build " +
                                match.Baseline + ".";
                        }
                    }
                    else
                    {
                        decision.State = FeatureState.Mismatch;
                        decision.Checkpoint = checkpoint;
                        decision.Reason = "no audited baseline matched as a complete group (" + checkpoint + ").";
                    }
                }
                else
                {
                    decision.State = FeatureState.IdentityBlocked;
                    decision.Reason = "identity classification does not permit feature evaluation.";
                }
                }
                catch (Exception e)
                {
                    // One unreadable dependency must never abort the other groups.
                    decision.State = FeatureState.Mismatch;
                    decision.Matched = false;
                    decision.Allowed = false;
                    decision.Checkpoint = "feature evaluation failed: " + e.GetType().Name;
                    decision.Reason = "this feature could not be evaluated independently (" +
                        e.GetType().Name + "); native path kept.";
                }
                decisions.Add(decision);
            }
            evaluation.Features = decisions.ToArray();
            evaluation.Classification = classification;
            evaluation.Summary = BuildSummary(identity, classification, evaluation);
            return evaluation;
        }

        private static bool identityStatic(BuildIdentity identity) => identity != null && identity.StaticVerified;

        private static FeatureDecision MatchAny(FeatureBaselineProfile[] candidates, CachedSource source,
            out string checkpoint)
        {
            checkpoint = candidates.Length == 0 ? "no audited profile for this feature" : "";
            foreach (FeatureBaselineProfile profile in candidates)
            {
                try
                {
                    if (Matches(profile, source, out string detail)) return new FeatureDecision
                    {
                        Feature = profile.Feature, Matched = true, Baseline = profile.Build, Variant = profile.Variant
                    };
                    if (string.IsNullOrEmpty(checkpoint)) checkpoint = detail;
                }
                catch (Exception e)
                {
                    if (string.IsNullOrEmpty(checkpoint))
                        checkpoint = "profile evaluation failed: " + e.GetType().Name;
                }
            }
            return null;
        }

        private static bool Matches(FeatureBaselineProfile profile, CachedSource source, out string checkpoint)
        {
            foreach (MethodDependency method in profile.Methods)
            {
                MethodFingerprint.Result result = source.Method(method.Key);
                if (!result.Valid)
                {
                    checkpoint = (result.Error == "method not found" ? "missing method " : "unreadable method ") +
                        method.Key + (result.Error == "method not found" ? "" : " (" + result.Error + ")");
                    return false;
                }
                if (!string.Equals(result.Digest, method.Digest, StringComparison.Ordinal))
                {
                    checkpoint = "method " + method.Key + " changed";
                    return false;
                }
            }
            foreach (ShapeDependency shape in profile.Shapes)
            {
                MethodFingerprint.ShapeResult result = source.Shape(shape.TypeName, shape.Fields);
                if (!result.Valid)
                {
                    checkpoint = "missing or unreadable layout " + shape.TypeName +
                        (string.IsNullOrEmpty(result.Error) ? "" : " (" + result.Error + ")");
                    return false;
                }
                if (!string.Equals(result.Digest, shape.Digest, StringComparison.Ordinal))
                {
                    checkpoint = "field layout " + shape.TypeName + " changed";
                    return false;
                }
            }
            checkpoint = "";
            return true;
        }

        /// <summary>
        /// Chooses the central multi-star physical branch before core patches are
        /// installed. This deliberately ignores the runtime version gate (which is
        /// applied later) but never accepts contradictory or unreadable identities.
        /// </summary>
        internal static FeatureDecision ResolveCentralBranch(BuildIdentity identity,
            ICompatibilitySource source = null)
        {
            var decision = new FeatureDecision { Feature = FeatureId.CentralMultiStarPhysics };
            if (identity == null || !identity.StaticVerified ||
                identity.Classification == IdentityClassification.Contradictory ||
                identity.Classification == IdentityClassification.Unreadable ||
                identity.Classification == IdentityClassification.UnsupportedSeries)
            {
                decision.State = FeatureState.IdentityBlocked;
                decision.Reason = identity?.ClassificationReason ?? "assembly identity is not verified.";
                return decision;
            }
            var cached = new CachedSource(source ?? new LoadedAssemblyCompatibilitySource(typeof(GameData).Assembly));
            FeatureBaselineProfile[] candidates = VerifiedFeatureProfiles.Baselines
                .Where(p => p.Feature == FeatureId.CentralMultiStarPhysics).ToArray();
            if (identity.ExactAssemblyMatched)
            {
                string build = identity.AssemblyBuild == GameBuildIdentity.PreviousGameBuild
                    ? VerifiedFeatureProfiles.Build29151 : VerifiedFeatureProfiles.Build29659;
                candidates = candidates.Where(p => p.Build == build).ToArray();
            }
            foreach (FeatureBaselineProfile profile in candidates)
            {
                try
                {
                    if (!Matches(profile, cached, out _)) continue;
                }
                catch
                {
                    continue;
                }
                decision.Matched = true;
                decision.Baseline = profile.Build;
                decision.Variant = profile.Variant;
                decision.State = FeatureState.ExactVerified;
                decision.Allowed = true;
                decision.Reason = "central physical dependency group matched the " + profile.Build +
                    " " + profile.Variant + " profile.";
                return decision;
            }
            decision.State = FeatureState.Mismatch;
            string checkpoint;
            FeatureDecision unused = MatchAny(candidates, cached, out checkpoint);
            decision.Checkpoint = checkpoint;
            decision.Reason = "central multi-star physical dependency group matched no audited profile" +
                (string.IsNullOrEmpty(checkpoint) ? "." : " (" + checkpoint + ").");
            return decision;
        }

        private static string BuildSummary(BuildIdentity identity, IdentityClassification classification,
            CompatibilityEvaluation evaluation)
        {
            if (identity == null) return "identity unavailable";
            switch (classification)
            {
                case IdentityClassification.ExactTested:
                    return "exact tested build " + (identity.AssemblyBuild == GameBuildIdentity.PreviousGameBuild
                        ? GameBuildIdentity.PreviousGameVersion : GameBuildIdentity.ExpectedGameVersion);
                case IdentityClassification.SameSeriesUnknown:
                    int allowed = evaluation.Features.Count(f => f.Allowed);
                    int matched = evaluation.Features.Count(f => f.Matched);
                    return "same series, independently auto-detected (" + allowed + " groups enabled, " +
                        matched + " groups matched)";
                case IdentityClassification.Contradictory:
                    return "identity fields contradict the tested build; automatic detection refused";
                case IdentityClassification.UnsupportedSeries:
                    return "unsupported DSP/Unity major series";
                case IdentityClassification.Unreadable:
                    return "assembly identity is unreadable";
                case IdentityClassification.AwaitingRuntimeVersion:
                case IdentityClassification.VersionPending:
                    return "same series, waiting for runtime game version";
                default:
                    return classification.ToString();
            }
        }

        internal static bool SameSeriesRuntimeReady(BuildIdentity identity) =>
            identity != null && identity.StaticVerified && identity.GameVersionVerified &&
            identity.GameBuild > 0 && GameBuildIdentity.IsSupportedMajorGameVersion(
                GameBuildIdentity.ExpectedGameMajor, GameBuildIdentity.ExpectedGameMinor) &&
            (identity.Classification == IdentityClassification.ExactTested ||
             identity.Classification == IdentityClassification.SameSeriesUnknown);
    }
}
