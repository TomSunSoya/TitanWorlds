using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx.Bootstrap;
using HarmonyLib;
using TitanWorlds.Compatibility;
using TitanWorlds.Diagnostics;
using TitanWorlds.Plugin;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Captures transformer match/rewrite counts for one installation attempt.
    /// Counts are only trusted when the whole group is installed and verified.
    /// </summary>
    internal sealed class RewriteAudit
    {
        [ThreadStatic] private static RewriteAudit _current;
        internal int Matches;
        internal int Rewrites;

        internal static void Begin(RewriteAudit audit) => _current = audit;
        internal static void End() => _current = null;

        internal static void Match(int count)
        {
            RewriteAudit audit = _current;
            if (audit != null) audit.Matches += count;
        }

        internal static void Rewrite(int count)
        {
            RewriteAudit audit = _current;
            if (audit != null) audit.Rewrites += count;
        }

        internal static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal sealed class PatchGroupPlan
    {
        internal FeatureId Feature;
        internal string Owner;
        internal Action<Harmony, RewriteAudit> Apply;
        internal MethodBase[] TargetMethods = Array.Empty<MethodBase>();
        internal MethodBase[] ConflictMethods = Array.Empty<MethodBase>();
        internal int ExpectedPatchedMethods;
        internal int ExpectedMatches;
        internal int ExpectedRewrites;
        internal string Baseline = "";
        internal string Variant = "";
        internal Func<string> ExtraValidation;
        internal Func<Harmony, bool> CleanupOverride;
    }

    internal sealed class PatchGroupState
    {
        internal FeatureId Feature;
        internal string Owner;
        internal PatchGroupPlan Plan;
        internal bool Attempted;
        internal volatile bool Installed;
        internal volatile bool Available;
        internal volatile bool Residual;
        internal string FailureReason;
        internal string Baseline = "";
        internal string Variant = "";
        internal Harmony Harmony;
        internal int PatchedMethods;
        internal int Matches;
        internal int Rewrites;
    }

    internal static class OptionalPatchGroups
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<FeatureId, PatchGroupState> ByFeature = new Dictionary<FeatureId, PatchGroupState>();
        private static readonly Dictionary<string, PatchGroupState> ByOwner = new Dictionary<string, PatchGroupState>(StringComparer.Ordinal);
        private static readonly List<PatchGroupState> InstallOrder = new List<PatchGroupState>();
        private static string[] _ownedOwners = { TitanWorldsPlugin.Guid };
        private static volatile bool _residualBlock;
        private static string _residualReason = "";
        private static readonly HashSet<string> ObservedConflictPlugins = new HashSet<string>(StringComparer.Ordinal);

        private static readonly FeatureId[] OrderedFeatures =
        {
            FeatureId.LoadingWaitDraw,
            FeatureId.ModelingAdvance,
            FeatureId.MinimapUpload,
            FeatureId.FirstLandingUpload,
            FeatureId.FlattenLocalization,
            FeatureId.SingleInputSmelt,
            FeatureId.ProliferatorGoalRead,
            FeatureId.GalaxySaveLock,
            FeatureId.NativeTerrainNoise
        };

        internal static bool ResidualPatchesBlockWorlds => _residualBlock;
        internal static string ResidualReason => _residualReason;

        internal static string OwnerFor(FeatureId feature) =>
            TitanWorldsPlugin.Guid + ".feature." + feature.ToString().ToLowerInvariant();

        private static bool Owned(string owner)
        {
            string[] owners = Volatile.Read(ref _ownedOwners);
            for (int i = 0; i < owners.Length; i++)
                if (string.Equals(owners[i], owner, StringComparison.Ordinal)) return true;
            return false;
        }

        private static void RegisterOwner(string owner)
        {
            lock (Sync)
            {
                if (Owned(owner)) return;
                var next = new List<string>(_ownedOwners) { owner };
                Volatile.Write(ref _ownedOwners, next.ToArray());
            }
        }

        private static void UnregisterOwner(string owner)
        {
            lock (Sync)
            {
                if (!Owned(owner) || owner == TitanWorldsPlugin.Guid) return;
                var next = _ownedOwners.Where(o => !string.Equals(o, owner, StringComparison.Ordinal)).ToArray();
                Volatile.Write(ref _ownedOwners, next);
            }
        }

        internal static bool Foreign(MethodBase method)
        {
            if (method == null) return false;
            try
            {
                Patches info = Harmony.GetPatchInfo(method);
                if (info == null) return false;
                foreach (string owner in info.Owners)
                    if (!Owned(owner)) return true;
                return false;
            }
            catch
            {
                // An unreadable patch table is treated as foreign/unsafe by the
                // owning group rather than silently permitting installation.
                return true;
            }
        }

        internal static string[] ForeignOwners(MethodBase method)
        {
            if (method == null) return Array.Empty<string>();
            try
            {
                Patches info = Harmony.GetPatchInfo(method);
                if (info == null) return Array.Empty<string>();
                return info.Owners.Where(o => !Owned(o)).Distinct(StringComparer.Ordinal)
                    .OrderBy(o => o, StringComparer.Ordinal).ToArray();
            }
            catch
            {
                return new[] { "unverified-plugin" };
            }
        }

        internal static string[] ConflictPlugins()
        {
            var result = new HashSet<string>(ObservedConflictPlugins, StringComparer.Ordinal);
            foreach (PatchGroupPlan plan in ProductionPlans())
            {
                foreach (MethodBase method in CombinedConflictMethods(plan))
                    foreach (string owner in ForeignOwners(method)) result.Add(owner);
            }
            foreach (MethodBase method in NativeTerrainNoisePatches.AllDeclaredConflictMethods())
                foreach (string owner in ForeignOwners(method)) result.Add(owner);
            try
            {
                if (Chainloader.PluginInfos.ContainsKey(UxAssistStationTips.PluginGuid))
                    result.Add(UxAssistStationTips.PluginGuid);
            }
            catch
            {
                // Plugin metadata may not be available during very early startup.
            }
            return result.OrderBy(o => o, StringComparer.Ordinal).ToArray();
        }

        private static int _stateQueries;
        internal static int StateQueryCount => Volatile.Read(ref _stateQueries);
        internal static void ResetStateQueryCountForTests() => Volatile.Write(ref _stateQueries, 0);

        internal static PatchGroupState State(FeatureId feature)
        {
            Interlocked.Increment(ref _stateQueries);
            lock (Sync)
                return ByFeature.TryGetValue(feature, out PatchGroupState state) ? state : null;
        }

        internal static bool IsAvailable(FeatureId feature)
        {
            PatchGroupState state = State(feature);
            return state != null && state.Installed && state.Available && !_residualBlock;
        }

        internal static bool IsInstalled(FeatureId feature)
        {
            PatchGroupState state = State(feature);
            return state != null && state.Installed;
        }

        internal static string FailureReason(FeatureId feature) => State(feature)?.FailureReason;

        internal static void EnsureInstalled(CompatibilityEvaluation evaluation, bool requirePluginActive = true)
        {
            if (evaluation == null) return;
            foreach (FeatureId feature in OrderedFeatures)
            {
                if (requirePluginActive && !TitanWorldsPlugin.IsActive) return;
                FeatureDecision decision = evaluation.Get(feature);
                PatchGroupState state = GetOrCreate(feature);
                if (!decision.Allowed)
                {
                    if (!state.Installed)
                    {
                        state.FailureReason = decision.Reason;
                        state.Available = false;
                    }
                    continue;
                }
                state.Baseline = decision.Baseline;
                state.Variant = decision.Variant;
                if (state.Installed || state.Attempted) continue;
                try
                {
                    PatchGroupPlan plan = BuildProductionPlan(feature, decision);
                    if (plan == null)
                    {
                        FailWithoutInstall(state, "this DSP build does not expose the native methods for this group.",
                            "plan", "plan-unavailable");
                        continue;
                    }
                    InstallPlan(plan);
                }
                catch (Exception e)
                {
                    // Plan construction is part of the group boundary. A missing
                    // overload or unreadable target must not affect other groups.
                    FailWithoutInstall(state, "group plan could not be built: " + e.GetType().Name,
                        "plan", "plan-build-failed", e);
                }
            }
            ProductionSteps.RefreshCompletion();
            if (requirePluginActive && ProductionSteps.PlainCompletionEnabled)
                Log("TW_SMELT_PLAIN_COMPLETION enabled=True");
            WorldFeatureState.Refresh();
        }

        private static PatchGroupState GetOrCreate(FeatureId feature)
        {
            lock (Sync)
            {
                if (ByFeature.TryGetValue(feature, out PatchGroupState existing)) return existing;
                var state = new PatchGroupState
                {
                    Feature = feature,
                    Owner = OwnerFor(feature)
                };
                ByFeature[feature] = state;
                ByOwner[state.Owner] = state;
                return state;
            }
        }

        internal static PatchGroupState InstallPlan(PatchGroupPlan plan, bool retry = false)
        {
            if (plan == null || plan.Apply == null) throw new ArgumentNullException(nameof(plan));
            lock (Sync)
            {
                if (string.IsNullOrEmpty(plan.Owner)) plan.Owner = OwnerFor(plan.Feature);
                if (!ByOwner.TryGetValue(plan.Owner, out PatchGroupState state))
                {
                    state = new PatchGroupState { Feature = plan.Feature, Owner = plan.Owner };
                    ByOwner[plan.Owner] = state;
                    if (!ByFeature.ContainsKey(plan.Feature)) ByFeature[plan.Feature] = state;
                }
                state.Plan = plan;
                state.Feature = plan.Feature;
                if (state.Installed && ReferenceEquals(state.Plan, plan)) return state;
                if (state.Installed) return state;
                if (state.Attempted && !retry) return state;

                state.Attempted = true;
                state.Installed = false;
                state.Available = false;
                state.Residual = false;
                state.FailureReason = null;
                state.PatchedMethods = state.Matches = state.Rewrites = 0;

                if (plan.ExtraValidation != null)
                {
                    string reason;
                    try { reason = plan.ExtraValidation(); }
                    catch (Exception e)
                    {
                        FailWithoutInstall(state, e.GetType().Name + ": " + e.Message,
                            "validate", "validation-exception", e);
                        return state;
                    }
                    if (!string.IsNullOrEmpty(reason))
                    {
                        FailWithoutInstall(state, reason, "validate",
                            CompatibilityReport.ClassifyFeatureLogReason(reason, "validation-failed"));
                        return state;
                    }
                }
                try
                {
                    foreach (MethodBase method in CombinedConflictMethods(plan))
                    {
                        string[] foreign = ForeignOwners(method);
                        if (foreign.Length == 0) continue;
                        foreach (string owner in foreign) ObservedConflictPlugins.Add(owner);
                        FailWithoutInstall(state, "third-party patch conflict on " + Describe(method),
                            "conflict", "plugin-conflict");
                        return state;
                    }
                }
                catch (Exception e)
                {
                    FailWithoutInstall(state, "patch conflict inspection failed: " + e.GetType().Name,
                        "conflict", "conflict-inspection-failed", e);
                    return state;
                }

                var harmony = new Harmony(plan.Owner);
                RegisterOwner(plan.Owner);
                var audit = new RewriteAudit();
                string failure = null;
                string reasonCode = null;
                Exception applyException = null;
                try
                {
                    RewriteAudit.Begin(audit);
                    try { plan.Apply(harmony, audit); }
                    finally { RewriteAudit.End(); }
                    if (audit.Matches != plan.ExpectedMatches || audit.Rewrites != plan.ExpectedRewrites)
                    {
                        reasonCode = "rewrite-count-mismatch";
                        failure = "rewrite count mismatch: expected matches=" + plan.ExpectedMatches +
                            " rewrites=" + plan.ExpectedRewrites + ", observed matches=" + audit.Matches +
                            " rewrites=" + audit.Rewrites;
                    }
                    else
                    {
                        int patched = 0;
                        foreach (MethodBase method in plan.TargetMethods)
                            if (HasOwner(method, plan.Owner)) patched++;
                        if (patched != plan.ExpectedPatchedMethods)
                        {
                            reasonCode = "patched-method-count-mismatch";
                            failure = "patched method count mismatch: expected " + plan.ExpectedPatchedMethods +
                                ", observed " + patched;
                        }
                    }
                }
                catch (Exception e)
                {
                    failure = e.GetType().Name + ": " + e.Message;
                    reasonCode = "install-exception";
                    applyException = e;
                }
                if (failure != null)
                {
                    bool cleaned = Rollback(plan, harmony, plan.Owner);
                    state.Installed = false;
                    state.Available = false;
                    state.FailureReason = failure + (cleaned ? "" : " (cleanup could not be verified)");
                    state.Residual = !cleaned;
                    if (cleaned) UnregisterOwner(plan.Owner);
                    else BlockResidue(plan.Feature, "install", reasonCode ?? "install-failed", applyException);
                    Log(CompatibilityReport.FormatFeatureEventLog("TW_FEATURE_INSTALL_FAILED", plan.Feature, "install",
                        cleaned ? (reasonCode ?? "install-failed") : "patch-cleanup-unverified", applyException, cleaned));
                    return state;
                }

                // After the audit; the group's rollback removes it with the group's own patches.
                KeepLeaves.Apply(harmony);
                state.Installed = true;
                state.Available = true;
                state.Harmony = harmony;
                state.FailureReason = null;
                state.PatchedMethods = plan.ExpectedPatchedMethods;
                state.Matches = audit.Matches;
                state.Rewrites = audit.Rewrites;
                if (!InstallOrder.Contains(state)) InstallOrder.Add(state);
                string variant = CompatibilityReport.SafeVariantToken(plan.Variant);
                Log("TW_FEATURE_INSTALLED feature=" + plan.Feature + " owner=" + LogOwner(plan) +
                    " patches=" + state.PatchedMethods + " matches=" + state.Matches +
                    " rewrites=" + state.Rewrites + " baseline=" + CompatibilityReport.SafeBaselineToken(plan.Baseline) +
                    (string.IsNullOrEmpty(variant) ? "" : " variant=" + variant));
                return state;
            }
        }

        private static string LogOwner(PatchGroupPlan plan) =>
            string.Equals(plan.Owner, OwnerFor(plan.Feature), StringComparison.Ordinal) ? plan.Owner : "custom-group";

        private static void FailWithoutInstall(PatchGroupState state, string internalReason, string stage,
            string reasonCode, Exception exception = null)
        {
            state.Attempted = true;
            state.Installed = false;
            state.Available = false;
            state.FailureReason = internalReason;
            if (state.Feature == FeatureId.NativeTerrainNoise) NativeTerrainNoisePatches.MarkUninstalled();
            WorldFeatureState.Refresh();
            Log(CompatibilityReport.FormatFeatureEventLog("TW_FEATURE_UNAVAILABLE", state.Feature, stage, reasonCode, exception));
        }

        private static bool Rollback(PatchGroupPlan plan, Harmony harmony, string owner)
        {
            try
            {
                if (plan.CleanupOverride != null)
                {
                    if (!plan.CleanupOverride(harmony)) return false;
                }
                else
                {
                    if (plan.TargetMethods != null && plan.TargetMethods.Length > 0)
                    {
                        foreach (MethodBase method in plan.TargetMethods)
                            if (method != null && HasOwner(method, owner))
                                harmony.Unpatch(method, HarmonyPatchType.All, owner);
                    }
                    else
                    {
                        harmony.UnpatchSelf();
                    }
                }
            }
            catch
            {
                // Fall through to actual patch metadata verification below.
            }
            return VerifyNoResidue(plan, owner);
        }

        private static bool VerifyNoResidue(PatchGroupPlan plan, string owner)
        {
            try
            {
                if (plan.TargetMethods != null)
                    foreach (MethodBase method in plan.TargetMethods)
                        if (HasOwner(method, owner)) return false;
                if (Harmony.GetAllPatchedMethods() != null)
                {
                    foreach (MethodBase method in Harmony.GetAllPatchedMethods())
                        if (HasOwner(method, owner)) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool HasOwner(MethodBase method, string owner)
        {
            if (method == null) return false;
            Patches info = Harmony.GetPatchInfo(method);
            if (info == null) return false;
            if (info.Owners != null && info.Owners.Contains(owner)) return true;
            return (info.Prefixes != null && info.Prefixes.Any(p => p.owner == owner)) ||
                (info.Postfixes != null && info.Postfixes.Any(p => p.owner == owner)) ||
                (info.Transpilers != null && info.Transpilers.Any(p => p.owner == owner)) ||
                (info.Finalizers != null && info.Finalizers.Any(p => p.owner == owner));
        }

        private static void BlockResidue(FeatureId feature, string stage, string reasonCode, Exception exception = null)
        {
            Block("patch cleanup could not be verified for " + feature + " (" + stage + "/" + reasonCode + ").", feature.ToString());
            Log(CompatibilityReport.FormatFeatureEventLog("TW_FEATURE_RESIDUE_BLOCK", feature, stage,
                "patch-cleanup-unverified", exception));
        }

        /// <summary>Blocks expanded worlds until restart after a cleanup outside any feature (e.g. the nop pass) cannot be proven.</summary>
        internal static void BlockResidue(string owner, string method)
        {
            Block("patch cleanup could not be verified for the nop pass on " + method + " (" + owner + ").", "nop pass on " + method);
            Log("TW_KEEP_LEAVES_RESIDUE_BLOCK owner=" + owner + " method=" + method);
        }

        private static void Block(string reason, string subject)
        {
            _residualBlock = true;
            _residualReason = reason;
            try
            {
                TitanWorldsRuntime.Enqueue("Titan Worlds could not verify removal of its patches (" +
                    subject + "). Entering expanded worlds is blocked until the game is restarted. " +
                    "See the BepInEx log.");
            }
            catch
            {
                // Notification failures must not hide the blocked state.
            }
        }

        internal static bool UninstallAll()
        {
            bool success = true;
            PatchGroupState[] order;
            lock (Sync)
            {
                order = InstallOrder.AsEnumerable().Reverse().ToArray();
                InstallOrder.Clear();
            }
            foreach (PatchGroupState state in order)
            {
                if (!UninstallState(state)) success = false;
            }
            lock (Sync)
            {
                foreach (PatchGroupState state in ByOwner.Values)
                {
                    if (state.Installed && !order.Contains(state))
                    {
                        if (!UninstallState(state)) success = false;
                    }
                }
            }
            lock (Sync)
            {
                ByFeature.Clear();
                ByOwner.Clear();
                InstallOrder.Clear();
                ObservedConflictPlugins.Clear();
                Volatile.Write(ref _ownedOwners, new[] { TitanWorldsPlugin.Guid });
            }
            ProductionSteps.PlainCompletionEnabled = false;
            WorldFeatureState.Refresh();
            return success;
        }

        private static bool UninstallState(PatchGroupState state)
        {
            if (!state.Installed || state.Plan == null)
            {
                state.Installed = false;
                state.Available = false;
                return true;
            }
            PatchGroupPlan plan = state.Plan;
            bool cleaned;
            try
            {
                Harmony harmony = state.Harmony ?? new Harmony(plan.Owner);
                cleaned = Rollback(plan, harmony, plan.Owner);
            }
            catch
            {
                cleaned = false;
            }
            if (!cleaned)
            {
                state.Residual = true;
                state.Available = false;
                state.Installed = false;
                state.FailureReason = "patch cleanup could not be verified";
                BlockResidue(plan.Feature, "uninstall", "patch-cleanup-unverified");
                return false;
            }
            state.Installed = false;
            state.Available = false;
            state.Residual = false;
            state.Harmony = null;
            if (plan.Feature == FeatureId.NativeTerrainNoise) NativeTerrainNoisePatches.MarkUninstalled();
            UnregisterOwner(plan.Owner);
            Log("TW_FEATURE_UNINSTALLED feature=" + plan.Feature + " owner=" + LogOwner(plan));
            return true;
        }

        /// <summary>Re-checks installed groups before a save load begins.</summary>
        internal static void RevalidateBeforeLoad()
        {
            if (_residualBlock) return;
            CompatibilityEvaluation evaluation = null;
            string evaluationFailure = null;
            Exception evaluationException = null;
            try
            {
                if (TitanWorldsPlugin.Identity != null && TitanWorldsPlugin.Identity.GameVersionVerified)
                    evaluation = FeatureCompatibility.Evaluate(TitanWorldsPlugin.Identity, true);
                else
                    evaluationFailure = "runtime identity is not ready for revalidation";
            }
            catch (Exception e)
            {
                evaluation = null;
                evaluationFailure = "revalidation evaluation failed: " + e.GetType().Name;
                evaluationException = e;
            }
            PatchGroupState[] installed;
            lock (Sync) installed = ByOwner.Values.Where(s => s.Installed && s.Plan != null).ToArray();
            foreach (PatchGroupState state in installed)
            {
                string conflict = null;
                string reasonCode = null;
                Exception logException = null;
                try
                {
                    MethodBase[] checkMethods = state.Feature == FeatureId.NativeTerrainNoise
                        ? (state.Plan.ConflictMethods ?? Array.Empty<MethodBase>())
                        : CombinedConflictMethods(state.Plan);
                    foreach (MethodBase method in checkMethods)
                    {
                        string[] foreign = ForeignOwners(method);
                        if (foreign.Length == 0) continue;
                        foreach (string owner in foreign) ObservedConflictPlugins.Add(owner);
                        conflict = "third-party patch conflict appeared on " + Describe(method);
                        reasonCode = "plugin-conflict";
                        break;
                    }
                    if (conflict == null && state.Feature == FeatureId.NativeTerrainNoise)
                    {
                        var remainingTargets = new List<MethodBase>();
                        var isolatedTargets = new List<MethodBase>();
                        foreach (MethodBase method in state.Plan.TargetMethods)
                        {
                            string[] foreign = ForeignOwners(method);
                            if (foreign.Length == 0)
                            {
                                remainingTargets.Add(method);
                                continue;
                            }
                            foreach (string owner in foreign) ObservedConflictPlugins.Add(owner);
                            isolatedTargets.Add(method);
                        }
                        if (isolatedTargets.Count > 0)
                        {
                            if (remainingTargets.Count == 0)
                            {
                                conflict = "third-party patch conflict appeared on all NativeTerrainNoise algorithms";
                                reasonCode = "plugin-conflict";
                            }
                            else
                            {
                                Harmony h = state.Harmony ?? new Harmony(state.Plan.Owner);
                                bool cleanedTargets = true;
                                foreach (MethodBase method in isolatedTargets)
                                {
                                    try
                                    {
                                        if (HasOwner(method, state.Plan.Owner))
                                            h.Unpatch(method, HarmonyPatchType.All, state.Plan.Owner);
                                        if (HasOwner(method, state.Plan.Owner)) cleanedTargets = false;
                                    }
                                    catch { cleanedTargets = false; }
                                }
                                if (!cleanedTargets)
                                {
                                    state.Residual = true;
                                    state.Available = false;
                                    state.Installed = false;
                                    BlockResidue(state.Feature, "revalidate", "patch-cleanup-unverified");
                                    continue;
                                }
                                state.Plan.TargetMethods = remainingTargets.ToArray();
                                state.Plan.ExpectedPatchedMethods = remainingTargets.Count;
                                state.PatchedMethods = remainingTargets.Count;
                                var activeIds = remainingTargets.Select(NativeTerrainNoisePatches.AlgoIdForTarget).Where(id => id >= 0);
                                var allIds = NativeTerrainNoisePatches.AllTargetMethods().Select(NativeTerrainNoisePatches.AlgoIdForTarget).Where(id => id >= 0).ToArray();
                                var activeSet = new HashSet<int>(activeIds);
                                NativeTerrainNoisePatches.UpdateInstalledMask(activeSet, allIds.Where(id => !activeSet.Contains(id)));
                                Log("TW_FEATURE_ALGO_ISOLATED feature=NativeTerrainNoise active=" + NativeTerrainNoisePatches.ActiveAlgosLabel());
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    conflict = "patch inspection failed: " + e.GetType().Name;
                    reasonCode = "conflict-inspection-failed";
                    logException = e;
                }
                bool stillPatched = true;
                try
                {
                    foreach (MethodBase method in state.Plan.TargetMethods)
                        if (!HasOwner(method, state.Plan.Owner)) { stillPatched = false; break; }
                }
                catch (Exception e)
                {
                    if (conflict == null)
                    {
                        conflict = "patch owner inspection failed: " + e.GetType().Name;
                        reasonCode = "patch-owner-inspection-failed";
                        logException = e;
                    }
                }
                if (conflict == null && stillPatched)
                {
                    if (evaluation == null)
                    {
                        conflict = evaluationFailure ?? "revalidation could not confirm the loaded profile";
                        logException = evaluationException;
                        reasonCode = evaluationException == null
                            ? CompatibilityReport.ClassifyFeatureLogReason(evaluationFailure, "revalidation-failed")
                            : "revalidation-exception";
                    }
                    else
                    {
                        try
                        {
                            FeatureDecision decision = evaluation.Get(state.Feature);
                            if (!decision.Allowed ||
                                (!string.IsNullOrEmpty(state.Baseline) && !string.IsNullOrEmpty(decision.Baseline) &&
                                 state.Baseline != decision.Baseline))
                            {
                                conflict = "loaded method bodies no longer match the verified profile (" +
                                    (string.IsNullOrEmpty(decision.Checkpoint) ? decision.Reason : decision.Checkpoint) + ")";
                                reasonCode = "dependency-mismatch";
                            }
                        }
                        catch (Exception e)
                        {
                            conflict = "feature revalidation failed: " + e.GetType().Name;
                            reasonCode = "revalidation-exception";
                            logException = e;
                        }
                    }
                }
                if (conflict == null && stillPatched) continue;
                lock (Sync)
                {
                    bool cleaned = UninstallState(state);
                    state.Attempted = true;
                    state.FailureReason = conflict ?? "a registered patch owner disappeared before load";
                    if (cleaned)
                    {
                        state.Installed = false;
                        state.Available = false;
                        Log(CompatibilityReport.FormatFeatureEventLog("TW_FEATURE_DISABLED_BEFORE_LOAD", state.Feature,
                            "revalidate", reasonCode ?? "patch-owner-disappeared", logException));
                    }
                }
            }
            ProductionSteps.RefreshCompletion();
            WorldFeatureState.Refresh();
        }

        internal static void ResetForTests()
        {
            lock (Sync)
            {
                _residualBlock = false;
                _residualReason = "";
                Volatile.Write(ref _ownedOwners, new[] { TitanWorldsPlugin.Guid });
                ByFeature.Clear();
                ByOwner.Clear();
                InstallOrder.Clear();
                ObservedConflictPlugins.Clear();
            }
            NativeTerrainNoisePatches.MarkUninstalled();
        }

        internal static void ForgetResidualForTests()
        {
            lock (Sync)
            {
                _residualBlock = false;
                _residualReason = "";
                ByFeature.Clear();
                ByOwner.Clear();
                InstallOrder.Clear();
            }
        }

        private static MethodBase[] CombinedConflictMethods(PatchGroupPlan plan)
        {
            if (plan.ConflictMethods == null || plan.ConflictMethods.Length == 0)
                return plan.TargetMethods ?? Array.Empty<MethodBase>();
            return (plan.TargetMethods ?? Array.Empty<MethodBase>()).Concat(plan.ConflictMethods)
                .Where(m => m != null).Distinct().ToArray();
        }

        private static string Describe(MethodBase method) =>
            method == null ? "(null)" : MethodFingerprint.MethodKey(method);

        private static void Log(string message) => TitanWorldsPlugin.SafeLogInfo(message);

        private static PatchGroupPlan[] ProductionPlans()
        {
            var plans = new List<PatchGroupPlan>();
            foreach (FeatureId feature in OrderedFeatures)
            {
                try
                {
                    PatchGroupPlan plan = BuildProductionPlan(feature);
                    if (plan != null) plans.Add(plan);
                }
                catch
                {
                    // Report/conflict scanning is best-effort; the owning group
                    // will fail closed during installation instead.
                }
            }
            return plans.ToArray();
        }

        private static PatchGroupPlan BuildProductionPlan(FeatureId feature, FeatureDecision decision = null)
        {
            PatchGroupPlan plan = BuildProductionPlanCore(feature);
            if (plan != null && decision != null)
            {
                plan.Baseline = decision.Baseline;
                plan.Variant = decision.Variant;
            }
            return plan;
        }

        private static MethodBase TryDeclaredMethod(Type type, string name, params Type[] parameters)
        {
            try { return PatchHelpers.DeclaredMethod(type, name, parameters); }
            catch { return null; }
        }

        private static PatchGroupPlan BuildProductionPlanCore(FeatureId feature)
        {
            switch (feature)
            {
                case FeatureId.LoadingWaitDraw:
                {
                    MethodBase draw = TryDeclaredMethod(typeof(FactoryModel), nameof(FactoryModel.DrawInstancedBatches),
                        typeof(UnityEngine.Camera), typeof(bool));
                    MethodBase map = TryDeclaredMethod(typeof(FactoryModel), "DrawMinimapBatches", typeof(UnityEngine.Camera));
                    if (draw == null || map == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = LoadingPerformance.InstallWaitDraw,
                        TargetMethods = new[] { draw, map },
                        ConflictMethods = new[] { draw, map },
                        ExpectedPatchedMethods = 2
                    };
                }
                case FeatureId.ModelingAdvance:
                {
                    MethodBase step = TryDeclaredMethod(typeof(PlanetModelingManager), "ModelingPlanetCoroutine", Type.EmptyTypes);
                    if (step == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = LoadingPerformance.InstallModelingAdvance,
                        TargetMethods = new[] { step },
                        ConflictMethods = new[] { step },
                        ExpectedPatchedMethods = 1
                    };
                }
                case FeatureId.MinimapUpload:
                {
                    MethodBase draw = TryDeclaredMethod(typeof(MiniBlockContainer), "Draw", typeof(UnityEngine.Camera));
                    if (draw == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = FactoryUploads.InstallMinimapUpload,
                        TargetMethods = new[] { draw },
                        ConflictMethods = new[] { draw },
                        ExpectedPatchedMethods = 1,
                        ExpectedMatches = 1,
                        ExpectedRewrites = 1
                    };
                }
                case FeatureId.FirstLandingUpload:
                {
                    MethodBase display = TryDeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.CreateEntityDisplayComponents), typeof(int));
                    MethodBase scheduler = TryDeclaredMethod(typeof(PlanetModelingManager), "LoadingPlanetFactoryMain", typeof(PlanetData));
                    if (display == null || scheduler == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = DenseFactoryPerformance.InstallBatchDisplay,
                        TargetMethods = new[] { display },
                        ConflictMethods = new[] { display, scheduler },
                        ExpectedPatchedMethods = 1,
                        ExpectedMatches = 1,
                        ExpectedRewrites = 1
                    };
                }
                case FeatureId.FlattenLocalization:
                {
                    MethodBase localize = TryDeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.LocalizeEntities), Type.EmptyTypes);
                    if (localize == null) return null;
                    // Resolve the exact production overload. Name-only reflection can
                    // throw AmbiguousMatchException or pick a test/injected overload.
                    MethodBase flatten = TryDeclaredMethod(typeof(PlanetFactory), nameof(PlanetFactory.FlattenTerrain),
                        typeof(UnityEngine.Vector3), typeof(UnityEngine.Quaternion), typeof(UnityEngine.Bounds),
                        typeof(float), typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool),
                        typeof(SkillTarget), typeof(UnityEngine.Bounds));
                    if (flatten == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = DenseFactoryPerformance.InstallLocalization,
                        TargetMethods = new[] { localize },
                        ConflictMethods = new[] { localize, flatten },
                        ExpectedPatchedMethods = 1
                    };
                }
                case FeatureId.SingleInputSmelt:
                {
                    MethodBase local = TryDeclaredMethod(typeof(GameLogic), "_assembler_parallel",
                        typeof(int), typeof(int), typeof(int), typeof(int));
                    MethodBase tick = TryDeclaredMethod(typeof(FactorySystem), nameof(FactorySystem.GameTick),
                        typeof(long), typeof(bool));
                    MethodBase needs = TryDeclaredMethod(typeof(AssemblerComponent), "UpdateNeeds", Type.EmptyTypes);
                    MethodBase update = TryDeclaredMethod(typeof(AssemblerComponent), "InternalUpdate",
                        typeof(float), typeof(int[]), typeof(int[]));
                    MethodBase power = TryDeclaredMethod(typeof(AssemblerComponent), "SetPCState",
                        typeof(PowerConsumerComponent[]));
                    MethodBase energy = TryDeclaredMethod(typeof(PowerConsumerComponent), "SetRequiredEnergy",
                        typeof(bool), typeof(int));
                    if (local == null || tick == null || needs == null || update == null ||
                        power == null || energy == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = ProductionSteps.InstallSmelt,
                        TargetMethods = new[] { local, tick },
                        ConflictMethods = new[] { local, tick, needs, update, power, energy },
                        ExpectedPatchedMethods = 2,
                        ExpectedMatches = 11,
                        ExpectedRewrites = 11,
                        ExtraValidation = () =>
                        {
                            bool uxAssist = false;
                            try { uxAssist = Chainloader.PluginInfos.ContainsKey(UxAssistStationTips.PluginGuid); }
                            catch { uxAssist = false; }
                            if (uxAssist)
                            {
                                ObservedConflictPlugins.Add(UxAssistStationTips.PluginGuid);
                                return "UXAssist is present; single-input smelting keeps the native updates.";
                            }
                            if (Foreign(needs) || Foreign(update))
                                return "another plugin patches AssemblerComponent.UpdateNeeds/InternalUpdate.";
                            return null;
                        }
                    };
                }
                case FeatureId.GalaxySaveLock:
                {
                    MethodBase export = TryDeclaredMethod(typeof(GalaxyData), "ExportRuntimeData", typeof(System.IO.BinaryWriter));
                    MethodBase[] dependencies =
                    {
                        export,
                        TryDeclaredMethod(typeof(PlanetData), "get_astroId"),
                        TryDeclaredMethod(typeof(PlanetData), "ValidateScanningStatus", typeof(bool).MakeByRefType()),
                        TryDeclaredMethod(typeof(PlanetData), "ExportScannedData", typeof(System.IO.BinaryWriter)),
                        TryDeclaredMethod(typeof(VeinGroup), "Export", typeof(System.IO.BinaryWriter)),
                        TryDeclaredMethod(typeof(PlanetModelingManager), "PlanetScanThreadMain"),
                        TryDeclaredMethod(typeof(PlanetModelingManager), "PlanetComputeThreadMain")
                    };
                    if (dependencies.Any(m => m == null)) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature, Apply = GalaxySaveLock.Install,
                        TargetMethods = new[] { export }, ConflictMethods = dependencies,
                        ExpectedPatchedMethods = 1
                    };
                }
                case FeatureId.ProliferatorGoalRead:
                {
                    MethodBase determine = TryDeclaredMethod(typeof(GD_ProliferatorIncEffect), "Determine", Type.EmptyTypes);
                    if (determine == null) return null;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = ProductionSteps.InstallGoalRead,
                        TargetMethods = new[] { determine },
                        ConflictMethods = new[] { determine },
                        ExpectedPatchedMethods = 1,
                        ExpectedMatches = 1,
                        ExpectedRewrites = 1
                    };
                }
                case FeatureId.NativeTerrainNoise:
                {
                    MethodBase[] shared = NativeTerrainNoisePatches.SharedConflictMethods();
                    MethodBase[] allTargets = NativeTerrainNoisePatches.AllTargetMethods();
                    if (shared.Any(m => m == null) || allTargets.Any(m => m == null)) return null;
                    var cleanTargets = new List<MethodBase>();
                    foreach (MethodBase target in allTargets)
                    {
                        string[] foreign = ForeignOwners(target);
                        if (foreign.Length > 0)
                        {
                            foreach (string owner in foreign) ObservedConflictPlugins.Add(owner);
                            continue;
                        }
                        cleanTargets.Add(target);
                    }
                    MethodBase[] selectedTargets = cleanTargets.Count > 0 ? cleanTargets.ToArray() : allTargets;
                    return new PatchGroupPlan
                    {
                        Feature = feature,
                        Apply = (harmony, audit) => NativeTerrainNoisePatches.Install(harmony, audit, selectedTargets),
                        TargetMethods = selectedTargets,
                        ConflictMethods = shared,
                        ExpectedPatchedMethods = selectedTargets.Length,
                        ExpectedMatches = selectedTargets.Length,
                        ExpectedRewrites = selectedTargets.Length,
                        ExtraValidation = NativeTerrainNoisePatches.ValidateRuntimePrerequisites
                    };
                }
                default:
                    return null;
            }
        }
    }
}
