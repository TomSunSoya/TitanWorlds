using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Plugin;

namespace TitanWorlds.Diagnostics
{
    public sealed class CompatibilityRow
    {
        public FeatureId Feature;
        public string LabelEn = "";
        public string LabelZh = "";
        public string StateEn = "";
        public string StateZh = "";
        public string ReasonEn = "";
        public string ReasonZh = "";
        public string StateKey = "";
    }

    public sealed class CompatibilityReportSnapshot
    {
        public string PluginVersion = "";
        public string DspVersion = "";
        public string UnityVersion = "";
        public string IdentityKey = "";
        public string IdentityEn = "";
        public string IdentityZh = "";
        public string WorldKey = "";
        public string WorldEn = "";
        public string WorldZh = "";
        public CompatibilityRow[] Rows = Array.Empty<CompatibilityRow>();
        public string[] ConflictPlugins = Array.Empty<string>();
        public bool ResidualBlocked;
        public bool CentralCapabilityUnavailable;
        public string CentralCapabilityEn = "";
        public string CentralCapabilityZh = "";
    }

    /// <summary>
    /// Shared read-only report for logs, the menu compatibility panel and local
    /// diagnostic summary copy. Never contains user names, save names, seeds,
    /// full paths or configuration content.
    /// </summary>
    public static class CompatibilityReport
    {
        private static readonly (FeatureId Id, string En, string Zh)[] FeatureLabels =
        {
            (FeatureId.LoadingWaitDraw, "Loading wait draw", "读档等待绘制"),
            (FeatureId.ModelingAdvance, "Cross-system modeling", "跨星系建模"),
            (FeatureId.MinimapUpload, "Minimap repeat upload", "小地图重复上传"),
            (FeatureId.FirstLandingUpload, "First landing model upload", "首次落地模型上传"),
            (FeatureId.FlattenLocalization, "Flattened surface localization", "已铺平地表定位"),
            (FeatureId.SingleInputSmelt, "Single-input smelting", "单原料冶炼"),
            (FeatureId.ProliferatorGoalRead, "Proliferator goal read", "增产目标判断"),
            (FeatureId.GalaxySaveLock, "Planet scan data save", "行星扫描数据保存"),
            (FeatureId.NativeTerrainNoise, "Native terrain noise", "原生地形噪声加速"),
            (FeatureId.NativeQueryHeight, "Native height query", "原生高度查询加速"),
            (FeatureId.CentralMultiStarPhysics, "Central multi-star physics", "中心多星环境行为")
        };

        public static CompatibilityReportSnapshot BuildSnapshot()
        {
            BuildIdentity identity = TitanWorldsPlugin.Identity;
            CompatibilityEvaluation evaluation = FeatureCompatibility.Current;
            CompatibilityReportSnapshot snapshot = new CompatibilityReportSnapshot
            {
                PluginVersion = SafeVersion(TitanWorldsPlugin.PluginVersion, 3),
                DspVersion = SafeVersion(identity?.GameVersion, 4),
                UnityVersion = SafeUnityVersion(identity?.UnityVersion),
                ResidualBlocked = OptionalPatchGroups.ResidualPatchesBlockWorlds
            };
            FillIdentity(snapshot, identity, evaluation);
            FillWorld(snapshot);
            if (TitanWorldsPlugin.IsActive && CentralGloballyUnavailable(evaluation, null))
            {
                snapshot.CentralCapabilityUnavailable = true;
                snapshot.CentralCapabilityEn = "Worlds that require central multi-star are currently unavailable.";
                snapshot.CentralCapabilityZh = "需要中心多星的世界当前不可用。";
            }
            try { snapshot.ConflictPlugins = SafePluginIds(OptionalPatchGroups.ConflictPlugins()); }
            catch { snapshot.ConflictPlugins = new[] { UnverifiedPluginId }; }
            var rows = new List<CompatibilityRow>();
            RuntimeWorldKind kind = TitanWorldsPlugin.IsActive
                ? WorldFeatureState.CurrentWorldKind : RuntimeWorldKind.None;
            foreach (var label in FeatureLabels)
            {
                CompatibilityRow row = BuildRow(label.Id, label.En, label.Zh, identity, evaluation, kind);
                rows.Add(row);
            }
            snapshot.Rows = rows.ToArray();
            return snapshot;
        }

        private static void FillIdentity(CompatibilityReportSnapshot snapshot, BuildIdentity identity,
            CompatibilityEvaluation evaluation)
        {
            IdentityClassification classification = evaluation?.Classification ?? identity?.Classification ??
                IdentityClassification.Unknown;
            snapshot.IdentityKey = classification.ToString();
            string version = snapshot.DspVersion;
            switch (classification)
            {
                case IdentityClassification.ExactTested:
                    snapshot.IdentityEn = "same series, tested build " + version;
                    snapshot.IdentityZh = "同系列，已验收构建 " + version;
                    break;
                case IdentityClassification.SameSeriesUnknown:
                    snapshot.IdentityEn = "same series, auto-detected";
                    snapshot.IdentityZh = "同系列，已自动检测";
                    break;
                case IdentityClassification.Contradictory:
                    snapshot.IdentityEn = "identity fields contradict the tested build; auto-detection refused";
                    snapshot.IdentityZh = "身份字段与已验收构建矛盾，已拒绝自动检测";
                    break;
                case IdentityClassification.UnsupportedSeries:
                    snapshot.IdentityEn = "unsupported DSP/Unity major series";
                    snapshot.IdentityZh = "不支持的 DSP/Unity 大版本系列";
                    break;
                case IdentityClassification.Unreadable:
                    snapshot.IdentityEn = "assembly identity is unreadable";
                    snapshot.IdentityZh = "无法读取原始程序集身份";
                    break;
                case IdentityClassification.AwaitingRuntimeVersion:
                case IdentityClassification.VersionPending:
                case IdentityClassification.Unknown:
                    snapshot.IdentityEn = "same series, waiting for runtime version";
                    snapshot.IdentityZh = "同系列，等待运行时版本就绪";
                    break;
                default:
                    snapshot.IdentityEn = classification.ToString();
                    snapshot.IdentityZh = classification.ToString();
                    break;
            }
        }

        private static void FillWorld(CompatibilityReportSnapshot snapshot)
        {
            if (!TitanWorldsPlugin.IsActive)
            {
                snapshot.WorldKey = "disabled";
                snapshot.WorldEn = "plugin disabled";
                snapshot.WorldZh = "插件未启用";
                return;
            }
            switch (WorldFeatureState.CurrentWorldKind)
            {
                case RuntimeWorldKind.MenuDemo:
                    snapshot.WorldKey = "menu-demo";
                    snapshot.WorldEn = "menu demo (waiting for a world)";
                    snapshot.WorldZh = "菜单演示（等待进入世界）";
                    return;
                case RuntimeWorldKind.Expanded:
                    snapshot.WorldKey = "expanded";
                    snapshot.WorldEn = "expanded world";
                    snapshot.WorldZh = "扩展世界";
                    return;
                case RuntimeWorldKind.Vanilla:
                    snapshot.WorldKey = "vanilla";
                    snapshot.WorldEn = "ordinary world (native path)";
                    snapshot.WorldZh = "普通档（保持原版路径）";
                    return;
                default:
                    snapshot.WorldKey = "waiting-world";
                    snapshot.WorldEn = "waiting for a world to load";
                    snapshot.WorldZh = "等待进入世界";
                    return;
            }
        }

        private static CompatibilityRow BuildRow(FeatureId feature, string en, string zh,
            BuildIdentity identity, CompatibilityEvaluation evaluation, RuntimeWorldKind worldKind)
        {
            var row = new CompatibilityRow { Feature = feature, LabelEn = en, LabelZh = zh };
            bool flybyOnly = false;
            if (feature == FeatureId.CentralMultiStarPhysics && worldKind == RuntimeWorldKind.Expanded)
            {
                var world = WorldFeatureState.Published?.Contract;
                if (world?.RequiresCentralPhysics != true)
                {
                    Set(row, "not-applicable", "Not applicable here", "本次不适用",
                        "the current world is not a central multi-star world.",
                        "当前世界不是中心多星世界。");
                    return row;
                }
                flybyOnly = !world.NeedsCentralMultiStar;
            }
            row = ApplyFeatureState(row, identity, evaluation, worldKind);
            if (flybyOnly)
            {
                row.LabelEn = "Starting star flyby protection";
                row.LabelZh = "出生主星飞越保护";
                if (row.StateKey == "enabled")
                    Set(row, "enabled", "Enabled", "已启用",
                        "Central physics protects the guide flyby at the chosen starting star.",
                        "中心恒星物理已为手工指定的出生主星启用开场飞越保护。");
                else if (row.StateKey == "blocked" || identity == null)
                    Set(row, "blocked", "Blocked", "已拦截",
                        "The chosen starting star requires guide flyby protection from the unavailable central physics group.",
                        "手工指定的出生主星需要开场飞越保护，当前中心恒星物理不可用。");
            }
            return row;
        }

        private static CompatibilityRow ApplyFeatureState(CompatibilityRow row, BuildIdentity identity,
            CompatibilityEvaluation evaluation, RuntimeWorldKind worldKind)
        {
            FeatureId feature = row.Feature;
            FeatureDecision decision = evaluation?.Get(feature) ??
                new FeatureDecision { Feature = feature, State = FeatureState.Pending, Reason = "compatibility evaluation is pending." };
            if (identity == null)
            {
                Native(row, "Titan Worlds could not read the original assembly identity.",
                    "Titan Worlds 无法读取原始程序集身份。");
                return row;
            }

            // Ordinary worlds always keep the native path, including central physics.
            if (feature == FeatureId.CentralMultiStarPhysics && worldKind == RuntimeWorldKind.Vanilla)
            {
                Native(row, "an ordinary (non-expanded) world keeps the native path.",
                    "普通档（非扩展世界）保持原版路径。");
                return row;
            }

            switch (decision.State)
            {
                case FeatureState.IdentityBlocked:
                    if (feature == FeatureId.CentralMultiStarPhysics)
                        Set(row, "blocked", "Blocked", "已拦截",
                            "Central multi-star worlds are unavailable because the build identity is blocked.",
                            "由于构建身份被拦截，需要中心多星的世界当前不可用。");
                    else
                        Native(row, "build identity is blocked; native path kept.",
                            "构建身份被拦截，保持原版。");
                    return row;
                case FeatureState.Pending:
                    if (feature == FeatureId.CentralMultiStarPhysics)
                        Set(row, "pending", "Waiting for runtime version", "等待版本就绪",
                            "central multi-star capability is waiting for runtime version verification.",
                            "中心多星能力正在等待运行时版本核验。");
                    else
                        Set(row, "pending", "Waiting for runtime version", "等待版本就绪",
                            "runtime game version is pending; optional patches are not enabled.",
                            "运行时游戏版本待定，可选优化尚未启用。");
                    return row;
                case FeatureState.Mismatch:
                case FeatureState.Restricted:
                    if (feature == FeatureId.CentralMultiStarPhysics)
                    {
                        Set(row, "blocked", "Blocked", "已拦截",
                            "Worlds that require central multi-star are currently unavailable because their physical behaviour could not be verified for this build.",
                            "中心多星物理行为未通过本构建核验，需要中心多星的世界当前不可用。");
                    }
                    else if (decision.State == FeatureState.Restricted)
                    {
                        Native(row,
                            "automatic detection matched a verified build, but this feature remains disabled on non-tested builds; native path kept.",
                            "自动检测匹配已验证构建，但此功能在未验收构建上保持关闭；保持原版。");
                    }
                    else
                    {
                        Native(row,
                            "loaded method bodies or field layout differ from the verified build; native path kept.",
                            "实际加载的方法体或字段布局与已验收构建不一致；保持原版。");
                    }
                    return row;
                default:
                    break;
            }

            if (feature == FeatureId.CentralMultiStarPhysics)
            {
                if (CentralGloballyUnavailable(evaluation, decision))
                {
                    Set(row, "blocked", "Blocked", "已拦截",
                        "Worlds that require central multi-star are currently unavailable.",
                        "需要中心多星的世界当前不可用。");
                    return row;
                }
                string variant = SafeVariant(string.IsNullOrEmpty(TitanWorldsPlugin.CentralPhysicsVariant)
                    ? decision.Variant : TitanWorldsPlugin.CentralPhysicsVariant);
                if (worldKind == RuntimeWorldKind.Expanded)
                    Set(row, "enabled", "Enabled", "已启用",
                        "Central member physics active (" + variant + ").",
                        "中心成员物理已启用（" + variant + "）。");
                else if (worldKind == RuntimeWorldKind.Vanilla)
                    Native(row, "an ordinary (non-expanded) world keeps the native path.",
                        "普通档（非扩展世界）保持原版路径。");
                else
                    Set(row, "available", "Available", "可用",
                        "Central member physics verified (" + variant + "); ordinary single-star worlds keep native behaviour.",
                        "中心成员物理已核验（" + variant + "）；普通单星世界保持原版行为。");
                return row;
            }

            // Installation eligibility, current world type and actual scene trigger
            // all come from the same published runtime state.
            if (worldKind == RuntimeWorldKind.Vanilla)
            {
                Native(row, "an ordinary (non-expanded) world keeps the native path.",
                    "普通档（非扩展世界）保持原版路径。");
                return row;
            }
            if (worldKind != RuntimeWorldKind.Expanded)
            {
                Set(row, "waiting-world", "Waiting for a world", "等待进入世界",
                    "installed detection is pending until an expanded world is active.",
                    "进入扩展世界后再按当前场景记录实际生效情况。");
                return row;
            }
            if (OptionalPatchGroups.ResidualPatchesBlockWorlds)
            {
                Set(row, "blocked", "Blocked", "已拦截",
                    "unverified optional patch residue blocks expanded worlds.",
                    "存在无法确认已清理的可选补丁，扩展世界已拦截。");
                return row;
            }
            if (feature == FeatureId.NativeQueryHeight)
            {
                if (worldKind != RuntimeWorldKind.Expanded)
                {
                    Set(row, "waiting-world", "Waiting for a world", "等待进入世界",
                        "native height query verification is pending until an expanded world is active.",
                        "进入扩展世界后再按当前场景记录实际生效情况。");
                }
                else if (!TitanWorlds.Native.NativeAccel.HeightEnabled)
                {
                    Native(row, "native height query acceleration is unavailable or disabled; native path kept.",
                        "原生高度查询加速不可用或已禁用，保持原版。");
                }
                else if (System.Threading.Interlocked.Read(ref TitanWorlds.Native.NativeAccel.HeightNativeCalls) > 0)
                {
                    Set(row, "active", "Active this session", "本次已生效",
                        "native height query accelerated vein placement.",
                        "原生高度查询已加速矿脉生成。");
                }
                else
                {
                    Set(row, "enabled", "Enabled", "已启用",
                        "verified and eligible for expanded worlds with no foreign QueryHeight hooks.",
                        "已核验且无外部 QueryHeight 钩子冲突，可用于扩展世界。");
                }
                return row;
            }
            PatchGroupState state = OptionalPatchGroups.State(feature);
            if (state == null || !state.Installed)
            {
                string reason = state?.FailureReason;
                if (string.IsNullOrEmpty(reason)) reason = decision.Reason;
                ClassifyNativeReason(reason, out string nativeEn, out string nativeZh);
                Native(row, nativeEn, nativeZh);
                return row;
            }
            if (WorldFeatureState.Triggered(feature))
            {
                if (feature == FeatureId.GalaxySaveLock)
                {
                    Set(row, "active", "Active this session", "本次已生效",
                        "Saved planet data in one pass while scanning was active.",
                        "后台扫描期间，已连续保存行星数据。");
                    return row;
                }
                string detail = SafeTriggerDetail(WorldFeatureState.TriggerDetail(feature));
                Set(row, "active", "Active this session", "本次已生效", detail, detail);
                return row;
            }
            string notApplicable = WorldFeatureState.NotApplicableReason(feature);
            if (!string.IsNullOrEmpty(notApplicable))
            {
                bool surface = notApplicable ==
                    "surface has vegetation, exposed veins or is not fully flattened";
                Set(row, "not-applicable", "Not applicable here", "本次不适用",
                    surface ? notApplicable : "not applicable in the current scene.",
                    surface ? notApplicable : "当前场景不适用。");
                return row;
            }
            Set(row, "enabled", "Enabled", "已启用",
                "installed and eligible for this expanded world; the scene-specific path has not triggered yet.",
                "已安装且本世界可用；当前场景尚未实际触发。");
            return row;
        }

        private static void Native(CompatibilityRow row, string en, string zh) =>
            Set(row, "native", "Using native", "使用原版",
                string.IsNullOrEmpty(en) ? "detection failed; native path kept." : en,
                string.IsNullOrEmpty(zh) ? "检测未通过，保持原版。" : zh);

        private static string SafeVariant(string variant) =>
            variant == "legacy-flight" || variant == "environment-damage" ? variant : "verified";

        private static void ClassifyNativeReason(string reason, out string en, out string zh)
        {
            if (HasToken(reason, "third-party") || HasToken(reason, "conflict") ||
                HasToken(reason, "UXAssist"))
            {
                en = "third-party patch conflict; native path kept.";
                zh = "检测到第三方补丁冲突，保持原版。";
                return;
            }
            if (HasToken(reason, "cleanup") || HasToken(reason, "residue"))
            {
                en = "patch cleanup could not be verified; native path kept.";
                zh = "无法确认补丁已清理，保持原版。";
                return;
            }
            if (HasToken(reason, "does not expose") || HasToken(reason, "method") ||
                HasToken(reason, "layout") || HasToken(reason, "missing") ||
                HasToken(reason, "unreadable") || HasToken(reason, "differ"))
            {
                en = "method or layout dependency mismatch; native path kept.";
                zh = "方法或字段布局依赖不匹配，保持原版。";
                return;
            }
            if (HasToken(reason, "could not be evaluated") || HasToken(reason, "failed") ||
                HasToken(reason, "identity"))
            {
                en = "feature verification failed independently; native path kept.";
                zh = "功能独立核验失败，保持原版。";
                return;
            }
            en = "feature is unavailable for this build; native path kept.";
            zh = "此构建未启用该功能，保持原版。";
        }

        private static string SafeTriggerDetail(string detail)
        {
            switch (detail)
            {
                case "factory draw deferred during load wait":
                case "minimap draw deferred during load wait":
                case "native modeling step advanced during load":
                case "first landing model upload deferred to stage 8":
                case "native localization skipped for inert flattened surface":
                case "single-input smelting took the native-equivalent fast path":
                case "unchanged minimap payload reused previous GPU upload":
                case "native SIMD terrain noise accelerated generation":
                    return detail;
                default:
                    return "the optimization path ran in this world.";
            }
        }

        private static void Set(CompatibilityRow row, string key, string en, string zh, string reasonEn, string reasonZh)
        {
            row.StateKey = key;
            row.StateEn = en;
            row.StateZh = zh;
            row.ReasonEn = SanitizeDisplayText(reasonEn);
            row.ReasonZh = string.IsNullOrEmpty(reasonZh) || reasonZh == reasonEn
                ? LocalizeReasonZh(row.ReasonEn) : SanitizeDisplayText(reasonZh);
        }

        private static string SanitizeDisplayText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            // Never expose a filesystem path, URI, line injection or an exception
            // message containing one through the shared report. Technical checkpoints
            // without separators remain visible.
            if (text.IndexOf('\\') >= 0 || text.IndexOf('/') >= 0 ||
                text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0 ||
                text.IndexOf("AppData", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("Users", StringComparison.OrdinalIgnoreCase) >= 0)
                return "sensitive detail removed";
            return text.Length > 500 ? text.Substring(0, 500) : text;
        }

        private const string UnverifiedPluginId = "unverified-plugin";

        internal static string SafeVersion(string value, int parts)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            return IsDottedNumeric(value, parts) ? value : "unverified";
        }

        private static bool IsDottedNumeric(string value, int parts)
        {
            int count = 0;
            int digits = 0;
            foreach (char c in value)
            {
                if (c >= '0' && c <= '9')
                {
                    digits++;
                    if (digits > 9) return false;
                }
                else if (c == '.')
                {
                    if (digits == 0) return false;
                    count++;
                    digits = 0;
                    if (count >= parts) return false;
                }
                else return false;
            }
            if (digits == 0) return false;
            count++;
            return count == parts;
        }

        internal static string SafeUnityVersion(string value)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            return IsUnityVersion(value) ? value : "unverified";
        }

        private static bool IsUnityVersion(string value)
        {
            if (value.Length > 64) return false;
            int index = 0;
            for (int part = 0; part < 3; part++)
            {
                int digits = 0;
                while (index < value.Length && value[index] >= '0' && value[index] <= '9')
                {
                    digits++;
                    index++;
                    if (digits > 9) return false;
                }
                if (digits == 0) return false;
                if (part < 2)
                {
                    if (index >= value.Length || value[index] != '.') return false;
                    index++;
                }
            }
            if (index >= value.Length) return false;
            char stage = value[index++];
            if (stage != 'a' && stage != 'b' && stage != 'f' && stage != 'p') return false;
            int build = 0;
            while (index < value.Length && value[index] >= '0' && value[index] <= '9')
            {
                build++;
                index++;
                if (build > 9) return false;
            }
            if (build == 0) return false;
            if (index < value.Length && value[index] == 'c')
            {
                index++;
                int changeset = 0;
                while (index < value.Length && value[index] >= '0' && value[index] <= '9')
                {
                    changeset++;
                    index++;
                    if (changeset > 9) return false;
                }
                if (changeset == 0) return false;
            }
            return index == value.Length;
        }

        internal static string SafeSha256(string value)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            return value.Length == 64 && value.All(Uri.IsHexDigit) ? value.ToLowerInvariant() : "unverified";
        }

        internal static string SafeGuid(string value)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            // TryParseExact accepts surrounding whitespace. Only emit the canonical D shape.
            return Guid.TryParseExact(value, "D", out var guid) &&
                string.Equals(value, guid.ToString("D"), StringComparison.OrdinalIgnoreCase) ? value : "unverified";
        }

        internal static string SafeExceptionType(Exception exception)
        {
            if (exception == null) return "none";
            string name = exception.GetType().Name;
            if (string.IsNullOrEmpty(name) || name.Length > 64) return "Exception";
            foreach (char c in name)
                if (!(c >= 'A' && c <= 'Z') && !(c >= 'a' && c <= 'z') &&
                    !(c >= '0' && c <= '9') && c != '_') return "Exception";
            return name;
        }

        internal static string ClassifyFeatureLogReason(string reason, string fallback)
        {
            if (HasToken(reason, "third-party") || HasToken(reason, "conflict") || HasToken(reason, "UXAssist"))
                return "plugin-conflict";
            if (HasToken(reason, "cleanup") || HasToken(reason, "residue")) return "patch-cleanup-unverified";
            if (HasToken(reason, "rewrite count")) return "rewrite-count-mismatch";
            if (HasToken(reason, "patched method count")) return "patched-method-count-mismatch";
            if (HasToken(reason, "disappeared")) return "patch-owner-disappeared";
            if (HasToken(reason, "identity is not ready")) return "identity-not-ready";
            if (HasToken(reason, "does not expose")) return "plan-unavailable";
            if (HasToken(reason, "plan could not be built")) return "plan-build-failed";
            if (HasToken(reason, "differ") || HasToken(reason, "layout") || HasToken(reason, "method") ||
                HasToken(reason, "missing") || HasToken(reason, "unreadable")) return "dependency-mismatch";
            if (HasToken(reason, "identity")) return "identity-blocked";
            switch (fallback)
            {
                case "validation-failed":
                case "install-failed":
                case "revalidation-failed": return fallback;
                default: return "feature-unavailable";
            }
        }

        // Event names, stages and reason codes come from fixed tokens at the call sites.
        internal static string FormatFeatureEventLog(string eventName, FeatureId feature, string stage,
            string reasonCode, Exception exception = null, bool? cleaned = null)
        {
            return eventName + " feature=" + feature + " stage=" + stage + " reason=" + reasonCode +
                (cleaned.HasValue ? " cleaned=" + (cleaned.Value ? "true" : "false") : "") +
                (exception == null ? "" : " exception=" + SafeExceptionType(exception));
        }

        internal static string FormatCompatibilityErrorLog(string eventName, string stage, string reasonCode, Exception exception)
        {
            return eventName + " stage=" + stage + " reason=" + reasonCode + " exception=" + SafeExceptionType(exception);
        }

        internal static string SafeClassificationReasonCode(IdentityClassification classification)
        {
            switch (classification)
            {
                case IdentityClassification.ExactTested: return "exact-tested";
                case IdentityClassification.SameSeriesUnknown: return "same-series-unknown";
                case IdentityClassification.Contradictory: return "contradictory";
                case IdentityClassification.UnsupportedSeries: return "unsupported-series";
                case IdentityClassification.Unreadable: return "unreadable";
                case IdentityClassification.AwaitingRuntimeVersion: return "awaiting-runtime-version";
                case IdentityClassification.VersionPending: return "version-pending";
                default: return "unknown";
            }
        }

        internal static string ClassifyCompatibilityWarning(BuildIdentity identity)
        {
            if (identity == null || identity.ExactBuildMatched) return "none";
            if (!identity.StaticVerified) return "unverified-build";
            if (!identity.ExactAssemblyMatched)
            {
                if (!identity.KnownSha) return "assembly-sha-mismatch";
                bool previous = string.Equals(identity.AssemblySha256, GameBuildIdentity.PreviousAssemblySha256,
                    StringComparison.OrdinalIgnoreCase);
                string expectedMvid = previous ? GameBuildIdentity.PreviousAssemblyMvid : GameBuildIdentity.ExpectedAssemblyMvid;
                if (!string.Equals(identity.AssemblyMvid, expectedMvid, StringComparison.OrdinalIgnoreCase))
                    return "assembly-mvid-mismatch";
                if (identity.UnityVersion != GameBuildIdentity.ExpectedUnityVersion) return "unity-version-mismatch";
            }
            if (identity.GameBuild > 0 && !identity.ExactGameVersionMatched) return "game-version-mismatch";
            return "unverified-build";
        }

        internal static string BuildUnverifiedBuildLogLine(BuildIdentity identity)
        {
            return "TW_UNVERIFIED_GAME_BUILD gameVersion=" + SafeVersion(identity?.GameVersion, 4) +
                " build=" + (identity?.GameBuild > 0 ? identity.GameBuild.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown") +
                " classification=" + (identity?.Classification ?? IdentityClassification.Unknown) +
                " expected=" + GameBuildIdentity.ExpectedGameVersion + " unity=" + SafeUnityVersion(identity?.UnityVersion) +
                " assemblySha256=" + SafeSha256(identity?.AssemblySha256) + " reason=" + ClassifyCompatibilityWarning(identity);
        }

        internal static string SafeBaselineToken(string baseline) =>
            baseline == "29151" || baseline == "29659" ? baseline : "unknown";

        internal static string SafeVariantToken(string variant) =>
            variant == "legacy-flight" || variant == "environment-damage" ? variant : "";

        private static bool PluginRegistryReady()
        {
            try
            {
                FieldInfo loaded = typeof(Chainloader).GetField("_loaded",
                    BindingFlags.Static | BindingFlags.NonPublic);
                return loaded != null && loaded.GetValue(null) is bool ready && ready;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryVerifyPluginId(string id)
        {
            if (!IsSafePluginId(id)) return false;
            try
            {
                if (!PluginRegistryReady()) return false;
                Dictionary<string, PluginInfo> infos = Chainloader.PluginInfos;
                if (infos == null) return false;
                int matches = 0;
                bool canonical = false;
                foreach (KeyValuePair<string, PluginInfo> pair in infos)
                {
                    PluginInfo info = pair.Value;
                    string key = pair.Key;
                    string guid = info?.Metadata?.GUID;
                    if (!string.Equals(key, id, StringComparison.Ordinal) &&
                        !string.Equals(guid, id, StringComparison.Ordinal)) continue;
                    matches++;
                    if (string.Equals(key, id, StringComparison.Ordinal) &&
                        string.Equals(guid, id, StringComparison.Ordinal)) canonical = true;
                }
                return matches == 1 && canonical;
            }
            catch
            {
                return false;
            }
        }

        private static bool CentralGloballyUnavailable(CompatibilityEvaluation evaluation, FeatureDecision decision)
        {
            FeatureDecision central = decision ?? evaluation?.Get(FeatureId.CentralMultiStarPhysics);
            if (!TitanWorldsPlugin.CentralPhysicsAvailable) return true;
            if (central == null || !central.Allowed) return true;
            return central.State != FeatureState.ExactVerified && central.State != FeatureState.AutoDetected;
        }

        internal static string[] SanitizePluginIdsForTests(string[] ids) => SafePluginIds(ids);

        private static string[] SafePluginIds(string[] ids)
        {
            if (ids == null || ids.Length == 0) return Array.Empty<string>();
            var safe = new List<string>();
            bool redacted = false;
            foreach (string id in ids)
            {
                if (TryVerifyPluginId(id))
                {
                    if (!safe.Contains(id)) safe.Add(id);
                }
                else
                {
                    redacted = true;
                }
            }
            if (redacted && !safe.Contains(UnverifiedPluginId)) safe.Add(UnverifiedPluginId);
            safe.Sort(StringComparer.Ordinal);
            return safe.ToArray();
        }

        private static bool IsSafePluginId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
            foreach (char c in id)
                if (!(c >= 'A' && c <= 'Z') && !(c >= 'a' && c <= 'z') &&
                    !(c >= '0' && c <= '9') && c != '.' && c != '_' && c != '-') return false;
            return !id.Contains("..");
        }

        private static bool HasToken(string text, string token) =>
            !string.IsNullOrEmpty(text) && text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string ReasonCode(CompatibilityRow row)
        {
            string reason = row.ReasonEn ?? "";
            switch (row.StateKey)
            {
                case "active": return "triggered";
                case "enabled": return "eligible-not-triggered";
                case "available": return "verified";
                case "pending": return "runtime-version-pending";
                case "waiting-world": return "waiting-world";
                case "not-applicable": return "scene-not-applicable";
                case "blocked":
                    if (HasToken(reason, "cleanup") || HasToken(reason, "residue")) return "patch-cleanup-unverified";
                    if (HasToken(reason, "central")) return "central-unverified";
                    return "blocked";
                case "native":
                    if (HasToken(reason, "third-party") || HasToken(reason, "conflict")) return "plugin-conflict";
                    if (HasToken(reason, "identity")) return "identity-blocked";
                    if (HasToken(reason, "ordinary")) return "native-world";
                    if (HasToken(reason, "method") || HasToken(reason, "layout") ||
                        HasToken(reason, "differ") || HasToken(reason, "unreadable") ||
                        HasToken(reason, "missing")) return "dependency-mismatch";
                    return "native-fallback";
                default: return "unknown";
            }
        }

        private static string LocalizeReasonZh(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return "";
            if (reason.Contains("runtime game version is pending") || reason.Contains("identity is not yet verified"))
                return "运行时游戏版本待定或身份尚未核验。";
            if (reason.Contains("an ordinary (non-expanded) world keeps the native path"))
                return "普通档（非扩展世界）保持原版路径。";
            if (reason.Contains("installed detection is pending until an expanded world is active"))
                return "进入扩展世界后按当前场景判定并记录实际生效情况。";
            if (reason.Contains("the current world is not a central multi-star world"))
                return "当前世界不是中心多星世界。";
            if (reason.Contains("surface has vegetation, exposed veins or is not fully flattened"))
                return "地表仍有植被、暴露矿脉或尚未完全铺平。";
            if (reason == "factory draw deferred during load wait") return "读档等待期间已跳过重复的工厂模型绘制。";
            if (reason == "minimap draw deferred during load wait") return "读档等待期间已跳过重复的小地图绘制。";
            if (reason == "native modeling step advanced during load") return "读档期间推进了原版建模步骤。";
            if (reason == "first landing model upload deferred to stage 8") return "首次落地模型上传已合并到原版阶段 8 同步。";
            if (reason == "native localization skipped for inert flattened surface") return "已铺平且无裸露矿脉/植被的地表已跳过原生重复定位。";
            if (reason == "single-input smelting took the native-equivalent fast path") return "单原料冶炼已走与原版逐帧等价的计算路径。";
            if (reason == "unchanged minimap payload reused previous GPU upload") return "小地图内容未变化，已复用既有 GPU 上传。";
            if (reason == "native SIMD terrain noise accelerated generation") return "原生 SIMD 地形噪声已加速生成。";
            if (reason.Contains("Central member physics active"))
                return "中心成员物理已启用。";
            if (reason.Contains("Central member physics verified"))
                return "中心成员物理已核验；普通单星世界保持原版行为。";
            if (reason.Contains("method and layout digest checklist matched verified build"))
                return "方法体与字段布局摘要清单已整组匹配已验证构建。";
            if (reason.Contains("runtime method bodies and field shapes match the tested build"))
                return "实际加载的方法体与关键字段布局匹配已验收构建。";
            if (reason.Contains("identity fields contradict"))
                return "身份字段与已验收构建相互矛盾，已拒绝自动检测。";
            if (reason.Contains("unsupported DSP/Unity major series"))
                return "不支持的 DSP/Unity 大版本系列。";
            if (reason.Contains("assembly identity is unreadable"))
                return "无法读取原始程序集身份。";
            if (reason.Contains("Central multi-star worlds are blocked"))
                return "中心多星物理分支未通过整组核验，依赖中心多星的新建与读档已在实例化前拦截。";
            if (reason.Contains("installed and eligible for this expanded world; the scene-specific path has not triggered yet"))
                return "已安装且本世界可用；当前场景尚未实际触发。";
            if (reason.Contains("the optimization path ran in this world"))
                return "本世界已实际走到优化路径。";
            if (reason.Contains("Keeping native"))
                return "检测未通过，保持原版。";
            if (reason.Contains("no audited baseline matched"))
                return "没有完整的已验收基线匹配；" + TechnicalDetailZh(reason);
            if (reason.Contains("differ from the tested build"))
                return "实际加载的方法体与已验收基线不一致；" + TechnicalDetailZh(reason);
            return reason;
        }

        private static string TechnicalDetailZh(string reason)
        {
            int open = reason.LastIndexOf('(');
            if (open < 0 || open + 1 >= reason.Length) return reason;
            return "检查点：" + reason.Substring(open + 1).TrimEnd(new[] { ')' });
        }

        public static string BuildDisplayText(bool zh)
        {
            CompatibilityReportSnapshot snapshot = BuildSnapshot();
            var text = new StringBuilder();
            text.Append("Titan Worlds ").Append(snapshot.PluginVersion)
                .Append("    DSP ").Append(snapshot.DspVersion)
                .Append("    ").Append(zh ? snapshot.IdentityZh : snapshot.IdentityEn).Append('\n');
            text.Append(zh ? "当前世界" : "Current world").Append("    ")
                .Append(zh ? snapshot.WorldZh : snapshot.WorldEn).Append('\n');
            text.Append(zh ? "原生加速" : "Native acceleration").Append("    ")
                .Append(SanitizeDisplayText(TitanWorlds.Native.NativeAccel.SafeBackendSummary())).Append('\n');
            if (snapshot.CentralCapabilityUnavailable)
                text.Append(zh ? "全局能力" : "Global capability").Append("    ")
                    .Append(zh ? snapshot.CentralCapabilityZh : snapshot.CentralCapabilityEn).Append('\n');
            foreach (CompatibilityRow row in snapshot.Rows)
            {
                text.Append(zh ? row.LabelZh : row.LabelEn).Append("    ")
                    .Append(zh ? row.StateZh : row.StateEn);
                string reason = zh ? row.ReasonZh : row.ReasonEn;
                if (!string.IsNullOrEmpty(reason)) text.Append("    ").Append(reason);
                text.Append('\n');
            }
            if (snapshot.ConflictPlugins.Length > 0)
            {
                text.Append(zh ? "冲突插件标识" : "Conflicting plugin ids").Append(": ")
                    .Append(string.Join(", ", snapshot.ConflictPlugins)).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>
        /// Local copy text. Deliberately contains no user name, save name, seed,
        /// full path or configuration content.
        /// </summary>
        public static string BuildDiagnosticSummary(bool zh = false)
        {
            CompatibilityReportSnapshot snapshot = BuildSnapshot();
            var text = new StringBuilder();
            text.AppendLine(zh ? "Titan Worlds 兼容性诊断摘要" : "Titan Worlds compatibility summary");
            text.AppendLine((zh ? "插件: " : "Plugin: ") + snapshot.PluginVersion);
            text.AppendLine((zh ? "DSP: " : "DSP: ") + snapshot.DspVersion);
            text.AppendLine((zh ? "Unity: " : "Unity: ") + snapshot.UnityVersion);
            text.AppendLine((zh ? "构建识别: " : "Build identity: ") +
                snapshot.IdentityKey + " | " + (zh ? snapshot.IdentityZh : snapshot.IdentityEn));
            text.AppendLine((zh ? "世界类型: " : "World kind: ") +
                snapshot.WorldKey + " | " + (zh ? snapshot.WorldZh : snapshot.WorldEn));
            text.AppendLine((zh ? "原生加速: " : "Native acceleration: ") +
                SanitizeDisplayText(TitanWorlds.Native.NativeAccel.SafeBackendSummary()));
            foreach (CompatibilityRow row in snapshot.Rows)
            {
                text.AppendLine("- " + row.Feature + " | state=" + row.StateKey +
                    " | reason=" + ReasonCode(row));
            }
            if (snapshot.CentralCapabilityUnavailable)
                text.AppendLine(zh
                    ? "全局能力: " + snapshot.CentralCapabilityZh
                    : "Global capability: " + snapshot.CentralCapabilityEn);
            text.AppendLine((zh ? "冲突插件标识: " : "Conflicting plugin ids: ") +
                (snapshot.ConflictPlugins.Length == 0 ? "(none)" : string.Join(", ", snapshot.ConflictPlugins)));
            if (snapshot.ResidualBlocked)
                text.AppendLine(zh ? "存在无法证实已清理的补丁，扩展世界已拦截。" :
                    "Unverified patch residue blocks expanded worlds.");
            return text.ToString();
        }

        public static string NoticeText(BuildIdentity identity, CompatibilityEvaluation evaluation, bool zh)
        {
            if (identity == null || evaluation == null) return null;
            if (evaluation.Classification == IdentityClassification.ExactTested) return null;
            if (evaluation.Classification == IdentityClassification.AwaitingRuntimeVersion ||
                evaluation.Classification == IdentityClassification.VersionPending)
                return null;
            var enabled = new List<string>();
            var native = new List<string>();
            foreach (CompatibilityRow row in BuildSnapshot().Rows)
            {
                if (row.Feature == FeatureId.CentralMultiStarPhysics) continue;
                if (row.StateKey == "blocked" || row.StateKey == "native" || row.StateKey == "pending")
                    native.Add(zh ? row.LabelZh : row.LabelEn);
                else enabled.Add(zh ? row.LabelZh : row.LabelEn);
            }
            bool centralOk = !CentralGloballyUnavailable(evaluation, null);
            string version = SafeVersion(identity.GameVersion, 4);
            if (zh)
            {
                return "Titan Worlds 检测到未验收的 DSP " + version +
                    "（同系列自动检测）。\n本次可启用的优化组: " +
                    (enabled.Count == 0 ? "无" : string.Join("、", enabled)) +
                    "\n保持原版的组: " + (native.Count == 0 ? "无" : string.Join("、", native)) +
                    "\n中心多星: " + (centralOk ? "已验证" : "未验证；需要中心多星的世界当前不可用，相关新建与读档会在实例化前拦截") +
                    "\n可在主菜单或暂停菜单的「兼容性」中查看原因并复制诊断摘要。";
            }
            return "Titan Worlds detected an unverified DSP " + version +
                " in the same series (automatic detection).\nEnabled groups: " +
                (enabled.Count == 0 ? "none" : string.Join(", ", enabled)) +
                "\nNative fallback groups: " + (native.Count == 0 ? "none" : string.Join(", ", native)) +
                "\nCentral multi-star: " + (centralOk ? "verified" :
                    "unverified; worlds that require central multi-star are currently unavailable (affected new games and saves are blocked)") +
                "\nOpen Compatibility in the main menu or pause menu for reasons and a local diagnostic copy.";
        }

        public static void LogSummary(CompatibilityEvaluation evaluation)
        {
            if (evaluation == null) return;
            try
            {
                TitanWorldsPlugin.SafeLogInfo(BuildLogSummaryLine(evaluation));
            }
            catch
            {
                // Diagnostics must never change compatibility decisions.
            }
        }

        internal static string BuildLogSummaryLine(CompatibilityEvaluation evaluation)
        {
            if (evaluation == null) return "";
            string features = evaluation.Features == null
                ? "" : string.Join(";", evaluation.Features.Where(f => f != null).Select(f =>
                    f.Feature + "=" + f.State +
                    (f.Baseline == GameBuildIdentity.PreviousGameBuild.ToString() ||
                     f.Baseline == GameBuildIdentity.ExpectedGameBuild.ToString()
                        ? "@" + f.Baseline : "") +
                    (f.Variant == "legacy-flight" || f.Variant == "environment-damage"
                        ? "/" + f.Variant : "")));
            return "TW_COMPATIBILITY classification=" + evaluation.Classification +
                " summary=\"" + SafeEvaluationSummary(evaluation) + "\" groups=" + features +
                " centralAvailable=" + evaluation.CentralAvailable +
                " conflicts=" + string.Join(",", SafePluginIds(OptionalPatchGroups.ConflictPlugins()));
        }

        private static string SafeEvaluationSummary(CompatibilityEvaluation evaluation)
        {
            switch (evaluation.Classification)
            {
                case IdentityClassification.ExactTested:
                    return "exact tested build";
                case IdentityClassification.SameSeriesUnknown:
                    int allowed = evaluation.Features == null ? 0 : evaluation.Features.Count(f => f != null && f.Allowed);
                    int matched = evaluation.Features == null ? 0 : evaluation.Features.Count(f => f != null && f.Matched);
                    return "same series, independently auto-detected (" + allowed +
                        " groups enabled, " + matched + " groups matched)";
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
                    return evaluation.Classification.ToString();
            }
        }
    }
}
