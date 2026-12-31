using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Plugin;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    /// <summary>
    /// One read-only compatibility report shared by the new-game setup panel,
    /// the main menu and the in-game pause menu. Only local clipboard copy is
    /// offered; nothing is uploaded or submitted.
    /// </summary>
    internal static class CompatibilityUi
    {
        private static RectTransform _launcherRoot;
        private static SetupControls _launcherControls;
        private static Text _launcherCaption;
        private static RectTransform _upgradeEntry;
        private static Text _upgradeCaption;
        private static RectTransform _overlay;
        private static SetupControls _modalControls;
        private static Text _copyStatus;
        private static bool _open;
        private static bool _mainMenuVisible;
        private static bool _escMenuVisible;
        private static bool _zh;
        private static float _launcherDelayUntil;

        internal static bool IsOpen => _open;

        internal static void InstallHooks(Harmony harmony)
        {
            // UIMainMenu and UIEscMenu both expose protected override _OnOpen/_OnClose
            // and were verified in the 29151/29659 UI classes. Missing methods only
            // disable the floating entry point; the panel entry stays available.
            HookOpenClose(harmony, typeof(UIMainMenu), nameof(MainMenuOpened), nameof(MainMenuHidden));
            HookOpenClose(harmony, typeof(UIEscMenu), nameof(EscMenuOpened), nameof(EscMenuHidden));
        }

        private static void HookOpenClose(Harmony harmony, Type uiType, string opened, string hidden)
        {
            try { harmony.Patch(PatchHelpers.DeclaredMethod(uiType, "_OnOpen", Type.EmptyTypes),
                postfix: PatchHelpers.Hook(typeof(CompatibilityUi), opened)); }
            catch (Exception e) { LogHookFailure(uiType, "_OnOpen", e); }
            try { harmony.Patch(PatchHelpers.DeclaredMethod(uiType, "_OnClose", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(typeof(CompatibilityUi), hidden)); }
            catch (Exception e) { LogHookFailure(uiType, "_OnClose", e); }
            try { harmony.Patch(PatchHelpers.DeclaredMethod(uiType, "_OnDestroy", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(typeof(CompatibilityUi), hidden)); }
            catch (MissingMethodException) { /* UIEscMenu relies on its verified _OnClose path. */ }
            catch (Exception e) { LogHookFailure(uiType, "_OnDestroy", e); }
        }

        private static void LogHookFailure(Type uiType, string method, Exception e)
        {
            TitanWorldsPlugin.SafeLogWarning("TW_COMPATIBILITY_UI_HOOK_UNAVAILABLE " + uiType.Name + "." + method +
                ": " + CompatibilityReport.SafeExceptionType(e));
        }

        private static void MainMenuOpened()
        {
            _mainMenuVisible = true;
            _launcherDelayUntil = Time.unscaledTime + 0.75f;
            ShowLauncher();
        }

        private static void MainMenuHidden()
        {
            _mainMenuVisible = false;
            GalaxyUpgradePanel.Close();
            Close();
            RefreshLauncher();
        }

        private static void EscMenuOpened()
        {
            _escMenuVisible = true;
            _launcherDelayUntil = 0f;
            ShowLauncher();
        }

        private static void EscMenuHidden()
        {
            _escMenuVisible = false;
            GalaxyUpgradePanel.Close();
            Close();
            RefreshLauncher();
        }

        private static bool Chinese => Localization.CurrentLanguageLCID == 2052;

        private static string L(string en, string zh) => Chinese ? zh : en;

        private static string LauncherCaption(int language) => language == 2052 ? "兼容性" : "Compatibility";

        private static void ShowLauncher()
        {
            if (!TitanWorldsPlugin.IsActive) return;
            if (UIRoot.instance == null || UIRoot.instance.overlayCanvas == null) return;
            try
            {
                if (_launcherRoot == null)
                {
                    Text style = UIRoot.instance.uiMainMenu?.newGameButton?.text;
                    if (style == null && UIRoot.instance.galaxySelect != null)
                        style = UIRoot.instance.galaxySelect.startButtonText;
                    _launcherControls = new SetupControls(style);
                    _launcherRoot = SetupControls.Node(UIRoot.instance.overlayCanvas.transform,
                        "Titan Worlds compatibility launcher");
                    _launcherRoot.anchorMin = _launcherRoot.anchorMax = new Vector2(1f, 1f);
                    _launcherRoot.pivot = new Vector2(1f, 1f);
                    _launcherRoot.anchoredPosition = new Vector2(-24f, -24f);
                    _launcherRoot.sizeDelta = new Vector2(142f, 38f);
                    Button button = _launcherControls.StyledButton(_launcherRoot,
                        LauncherCaption(Localization.CurrentLanguageLCID), Open, 142f, 36f, active: true,
                        accentOverride: DspTheme.Cyan);
                    _launcherCaption = button.GetComponentInChildren<Text>(true);
                    RectTransform rect = (RectTransform)button.transform;
                    SetupControls.Fill(rect);
                    var canvas = _launcherRoot.gameObject.AddComponent<Canvas>();
                    canvas.overrideSorting = true;
                    canvas.sortingOrder = 29900;
                    _launcherRoot.gameObject.AddComponent<GraphicRaycaster>();
                    _upgradeEntry = SetupControls.Node(UIRoot.instance.overlayCanvas.transform, "Titan Worlds · Upgrade copy");
                    _upgradeEntry.anchorMin = _upgradeEntry.anchorMax = _upgradeEntry.pivot = Vector2.one;
                    _upgradeEntry.anchoredPosition = new Vector2(-178, -24);
                    _upgradeEntry.sizeDelta = new Vector2(205, 38);
                    var enter = _launcherControls.StyledButton(_upgradeEntry, L("Galaxy upgrade", "银河升级"),
                        () => GalaxyUpgradePanel.Open(true), 205, 36, true);
                    _upgradeCaption = enter.GetComponentInChildren<Text>(true);
                    SetupControls.Fill((RectTransform)enter.transform);
                    var overlay = _upgradeEntry.gameObject.AddComponent<Canvas>();
                    overlay.overrideSorting = true;
                    overlay.sortingOrder = 29901;
                    _upgradeEntry.gameObject.AddComponent<GraphicRaycaster>();
                }
                RefreshLauncher();
            }
            catch (Exception e)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_COMPATIBILITY_UI_LAUNCHER_FAILED " + CompatibilityReport.SafeExceptionType(e));
            }
        }

        internal static void Tick()
        {
            // Release the reader before the demo begins. Wait for the end of
            // preloading before restoring any interactive migration controls.
            if (Migration.MigrationSession.ReturnPending &&
                Migration.MigrationSession.FinishReturn(_mainMenuVisible && Migration.MigrationSession.TitleReady))
                GalaxyUpgradePanel.Open(true);
            GalaxyUpgradePanel.Tick(_mainMenuVisible, _escMenuVisible);
            if ((_mainMenuVisible || _escMenuVisible) && _launcherRoot == null) ShowLauncher();
            RefreshLauncher();
        }

        private static void RefreshLauncher()
        {
            if (_launcherRoot == null) return;
            bool splash = false;
            bool mainMenuReady = false;
            try
            {
                var root = UIRoot.instance;
                splash = root != null &&
                    ((root.gameLoadingSplash != null && root.gameLoadingSplash.gameObject.activeInHierarchy) ||
                     (root.launchSplash != null && root.launchSplash.gameObject.activeInHierarchy));
                mainMenuReady = root?.uiMainMenu != null && root.uiMainMenu.active &&
                    root.uiMainMenu.gameObject.activeInHierarchy;
            }
            catch { }
            bool show = TitanWorldsPlugin.IsActive && !splash && Time.unscaledTime >= _launcherDelayUntil &&
                (_escMenuVisible || (_mainMenuVisible && mainMenuReady));
            // The menu can open before DSP applies the user's language. The same
            // button is retained across both menus and later language changes.
            if (show && _launcherCaption != null)
            {
                string caption = LauncherCaption(Localization.CurrentLanguageLCID);
                if (_launcherCaption.text != caption) _launcherCaption.text = caption;
            }
            if (_launcherRoot.gameObject.activeSelf != show) _launcherRoot.gameObject.SetActive(show);
            if (_upgradeEntry != null)
            {
                bool loading = GalaxyUpgradePanel.AtSaveList;
                bool available = (loading || show && _mainMenuVisible && mainMenuReady) && !splash &&
                    !_escMenuVisible && !Migration.MigrationSession.Reading && !Migration.MigrationSession.ReturnPending &&
                    !GalaxyUpgradePanel.IsOpen &&
                    !IsOpen && (!GameMain.isRunning || DSPGame.IsMenuDemo);
                if (available && _upgradeCaption != null)
                {
                    string caption = loading ? L("Upgrade a copy", "升级副本") :
                        Migration.MigrationSession.Verified != null ? L("Finish upgrade", "完成升级") :
                        L("Galaxy upgrade", "银河升级");
                    if (_upgradeCaption.text != caption) _upgradeCaption.text = caption;
                }
                if (_upgradeEntry.gameObject.activeSelf != available) _upgradeEntry.gameObject.SetActive(available);
            }
        }

        internal static void Open()
        {
            if (_open) return;
            if (UIRoot.instance == null || UIRoot.instance.overlayCanvas == null) return;
            try
            {
                _zh = Chinese;
                CompatibilityReportSnapshot report = CompatibilityReport.BuildSnapshot();
                var parent = UIRoot.instance.overlayCanvas.transform;
                _overlay = SetupControls.Node(parent, "Titan Worlds compatibility report");
                SetupControls.Fill(_overlay);
                SetupControls.Background(_overlay, DspTheme.ModalScrim);
                var canvas = _overlay.gameObject.AddComponent<Canvas>();
                canvas.overrideSorting = true;
                canvas.sortingLayerID = UIRoot.instance.overlayCanvas.sortingLayerID;
                canvas.sortingOrder = 30001;
                _overlay.gameObject.AddComponent<GraphicRaycaster>();
                _overlay.gameObject.AddComponent<CompatibilityUiEscape>();

                Text style = UIRoot.instance.uiMainMenu?.newGameButton?.text;
                if (style == null && UIRoot.instance.galaxySelect != null)
                    style = UIRoot.instance.galaxySelect.startButtonText;
                _modalControls = new SetupControls(style);
                RectTransform window = SetupControls.Column(_overlay, "Compatibility window", 10);
                window.anchorMin = window.anchorMax = new Vector2(0.5f, 0.5f);
                window.pivot = new Vector2(0.5f, 0.5f);
                window.anchoredPosition = Vector2.zero;
                float maxWidth = Mathf.Max(1f, _overlay.rect.width - 48f);
                float maxHeight = Mathf.Max(1f, _overlay.rect.height - 48f);
                window.sizeDelta = new Vector2(Mathf.Min(1120f, maxWidth), Mathf.Min(760f, maxHeight));
                _modalControls.Frame(window, DspTheme.WindowFill, DspTheme.WindowBorder, chamfered: true);
                window.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(18, 18, 14, 14);

                RectTransform header = SetupControls.Row(window);
                SetupControls.Size(header, 38);
                Text title = _modalControls.Label(header,
                    "TITAN WORLDS " + report.PluginVersion + " · " +
                    L("Compatibility", "兼容性"), 20);
                title.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
                if (_mainMenuVisible || _escMenuVisible)
                    _modalControls.StyledButton(header, _escMenuVisible ? L("System report", "星系报告") : L("Galaxy upgrade", "银河升级"), () =>
                    {
                        Close();
                        GalaxyUpgradePanel.Open(_mainMenuVisible && !_escMenuVisible);
                    }, 170);
                _modalControls.StyledButton(header, L("Close", "关闭"), Close, 86);

                RectTransform summary = _modalControls.Card(window, "Compatibility summary",
                    L("DSP " + report.DspVersion + " · " + report.IdentityEn,
                      "DSP " + report.DspVersion + " · " + report.IdentityZh), DspTheme.ActiveBorder);
                AddLine(summary, L("Unity " + report.UnityVersion, "Unity " + report.UnityVersion), 14, DspTheme.Muted);
                AddLine(summary, L("Current world: " + report.WorldEn, "当前世界：" + report.WorldZh),
                    15, DspTheme.Ink);
                if (report.CentralCapabilityUnavailable)
                    AddLine(summary, L(report.CentralCapabilityEn, report.CentralCapabilityZh), 14, DspTheme.Amber);

                RectTransform list = _modalControls.Card(window, "Compatibility rows",
                    L("Independent feature checks", "独立功能检查"));
                foreach (CompatibilityRow item in report.Rows)
                {
                    RectTransform row = SetupControls.Row(list);
                    row.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                    Text label = _modalControls.Label(row, Chinese ? item.LabelZh : item.LabelEn, 15);
                    SetupControls.Size(label.rectTransform, 30, 228);
                    string state = Chinese ? item.StateZh : item.StateEn;
                    Text stateLabel = _modalControls.Label(row, state, 15,
                        StateColor(item.StateKey));
                    SetupControls.Size(stateLabel.rectTransform, 30, 150);
                    Text reason = _modalControls.Label(row, Chinese ? item.ReasonZh : item.ReasonEn, 13,
                        DspTheme.Muted);
                    reason.verticalOverflow = VerticalWrapMode.Overflow;
                    reason.alignment = TextAnchor.UpperLeft;
                    reason.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
                    SetupControls.Size(reason.rectTransform, 30);
                }

                RectTransform footer = SetupControls.Row(window);
                SetupControls.Size(footer, 42);
                _copyStatus = _modalControls.Label(footer, "", 14, DspTheme.Success);
                _copyStatus.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
                if (report.ConflictPlugins.Length > 0)
                {
                    var conflict = new List<string>(report.ConflictPlugins);
                    AddLine(list, L("Conflicting plugin ids: " + string.Join(", ", conflict),
                        "冲突插件标识：" + string.Join(", ", conflict)), 13, DspTheme.Amber);
                }
                AddLine(list, L("Only local copy is available; nothing is uploaded automatically.",
                    "仅提供本地复制，不会自动上传或提交。"), 13, DspTheme.Muted);
                _modalControls.StyledButton(footer, L("Copy diagnostic summary", "复制诊断摘要"),
                    CopySummary, 196, 36, accentOverride: DspTheme.Cyan);
                _modalControls.StyledButton(footer, L("Close", "关闭"), Close, 86, 36);

                _open = true;
            }
            catch (Exception e)
            {
                TitanWorldsPlugin.SafeLogWarning("TW_COMPATIBILITY_UI_OPEN_FAILED " + CompatibilityReport.SafeExceptionType(e));
                Close();
            }
        }

        private static Color StateColor(string key)
        {
            switch (key)
            {
                case "active":
                case "enabled":
                case "available":
                    return DspTheme.Success;
                case "blocked":
                case "native":
                    return DspTheme.Amber;
                case "pending":
                case "waiting-world":
                case "not-applicable":
                    return DspTheme.Muted;
                default:
                    return DspTheme.Cyan;
            }
        }

        private static void AddLine(Transform parent, string text, int size, Color color)
        {
            Text label = _modalControls.Label(parent, text, size, color);
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.alignment = TextAnchor.UpperLeft;
            label.gameObject.AddComponent<LayoutElement>().preferredHeight = Mathf.Max(22f, size * 1.6f);
        }

        private static void CopySummary()
        {
            string summary = CompatibilityReport.BuildDiagnosticSummary(Chinese);
            try
            {
                GUIUtility.systemCopyBuffer = summary;
                if (_copyStatus != null)
                    _copyStatus.text = L("Diagnostic summary copied to the local clipboard.",
                        "诊断摘要已复制到本地剪贴板。");
                TitanWorldsPlugin.SafeLogInfo("TW_COMPATIBILITY_COPY chars=" + summary.Length);
            }
            catch (Exception e)
            {
                if (_copyStatus != null)
                    _copyStatus.text = L("Could not access the local clipboard: " + CompatibilityReport.SafeExceptionType(e),
                        "无法访问本地剪贴板：" + CompatibilityReport.SafeExceptionType(e));
            }
        }

        internal static void Close()
        {
            _open = false;
            if (_overlay != null)
            {
                UnityEngine.Object.Destroy(_overlay.gameObject);
                _overlay = null;
            }
            _modalControls?.Dispose();
            _modalControls = null;
            _copyStatus = null;
        }

        internal static void DisposeAll()
        {
            GalaxyUpgradePanel.Close();
            Close();
            if (_launcherRoot != null)
            {
                UnityEngine.Object.Destroy(_launcherRoot.gameObject);
                _launcherRoot = null;
            }
            if (_upgradeEntry != null) UnityEngine.Object.Destroy(_upgradeEntry.gameObject);
            _upgradeEntry = null;
            _upgradeCaption = null;
            _launcherControls?.Dispose();
            _launcherControls = null;
            _launcherCaption = null;
            _mainMenuVisible = false;
            _escMenuVisible = false;
        }
    }

    internal sealed class CompatibilityUiEscape : MonoBehaviour
    {
        private void Update()
        {
            if (!CompatibilityUi.IsOpen) return;
            if (UnityEngine.Input.GetKeyDown(KeyCode.Escape))
            {
                VFInput.UseEscape();
                CompatibilityUi.Close();
            }
        }
    }
}
