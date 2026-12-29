using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.UI;
using Session = TitanWorlds.Migration.MigrationSession;

namespace TitanWorlds.UI
{
    internal static partial class GalaxyUpgradePanel
    {
        private enum Page { Source, Scope, Design, Review, Jobs, Batch }
        private static Page page;
        private static RectTransform root, window;
        private static SetupControls ui;
        private static bool zh, compact, readOnly;
        private static GalaxyData pausedWorld;
        private static long pausedTick;
        private static GalaxyDependencyIndex pausedReport;
        private static Text progress;
        private static string error, selectedSlot, askTitle, askDetail;
        private static Action confirmed;
        private static UpgradeEditor editor;
        private static UpgradeStarMap.View view;
        private static int mineral, lastFrame;
        private static Vector2 bounds;
        private static MigrationPlan Plan => Session.Plan;
        private static string L(string en, string cn) => zh ? cn : en;
        internal static bool AtSaveList => UIRoot.instance?.loadGameWindow?.active == true &&
            UIRoot.instance.loadGameWindow.gameObject.activeInHierarchy;
        internal static bool IsOpen => root != null;

        internal static void Open(bool atTitle)
        {
            if (Session.Reading || atTitle && (Session.ReturnPending || !Session.TitleReady)) return;
            Close();
            readOnly = !atTitle;
            zh = Localization.CurrentLanguageLCID == 2052;
            if (editor?.Plan != Plan)
            {
                editor = Plan == null ? null : new UpgradeEditor(Plan);
                view = new UpgradeStarMap.View();
                search = "";
                filter = -1;
                mineral = (int)EVeinType.Titanium;
            }
            view ??= new UpgradeStarMap.View();
            selectedSlot = AtSaveList ? UIRoot.instance.loadGameWindow.selected?.saveName : null;
            page = Session.Candidate != null || Session.Verified != null ? Page.Jobs :
                Plan != null && selectedSlot == null ? Page.Scope : Page.Source;
            try
            {
                root = SetupControls.Node(UIRoot.instance.overlayCanvas.transform, "Titan Worlds galaxy upgrade");
                SetupControls.Fill(root);
                SetupControls.Background(root, DspTheme.ModalScrim);
                var canvas = root.gameObject.AddComponent<Canvas>();
                canvas.overrideSorting = true;
                canvas.sortingLayerID = UIRoot.instance.overlayCanvas.sortingLayerID;
                canvas.sortingOrder = 30004;
                root.gameObject.AddComponent<GraphicRaycaster>();
                Text style = UIRoot.instance.uiMainMenu?.newGameButton?.text ?? UIRoot.instance.galaxySelect?.startButtonText;
                ui = new SetupControls(style);
                if (readOnly)
                {
                    try
                    {
                        Session.CheckEnvironment();
                        var data = GameMain.data;
                        if (data?.galaxy == null || !(GameMain.isPaused || GameMain.isFullscreenPaused) ||
                            P2Runtime.ContractFor(data.galaxy) is not P2Contract world ||
                            !SystemUpgrades.Supports(world))
                            throw new InvalidDataException(L("Pause a supported single-player expanded world to inspect it.",
                                "请在支持的单机扩展存档中暂停后查看。"));
                        pausedWorld = data.galaxy;
                        pausedTick = GameMain.gameTick;
                        pausedReport = SavedGalaxyAnalyzer.Capture(data, world);
                        MigrationPlan.ApplyLayoutLimits(world, pausedReport);
                    }
                    catch (Exception problem) { error = Friendly(problem); }
                }
                else if (page is Page.Source or Page.Jobs)
                    try { Session.RefreshJobs(); }
                    catch (Exception problem) { error = Friendly(problem); }
                Render();
            }
            catch (Exception ex)
            {
                Close();
                TitanWorlds.Plugin.TitanWorldsPlugin.SafeLogWarning("TW_UPGRADE_UI " + ex.GetType().Name);
            }
        }

        internal static void Close()
        {
            if (Session.Busy) Session.Cancel();
            Session.ForgetPreview();
            if (root != null) UnityEngine.Object.Destroy(root.gameObject);
            root = window = null;
            ui?.Dispose();
            ui = null;
            confirmed = null;
            progress = null;
            readOnly = false;
            pausedWorld = null;
            pausedReport = null;
            error = null;
            batch = null;
            picker = Picker.None;
            if (Plan == null) editor = null;
        }

        private static void Back()
        {
            if (confirmed != null) { confirmed = null; return; }
            if (Session.Busy) { Session.Cancel(); Session.ForgetPreview(); page = Page.Scope; return; }
            if (picker != Picker.None) { picker = Picker.None; return; }
            if (page is Page.Design or Page.Batch or Page.Review)
            {
                Session.ForgetPreview();
                page = Page.Scope;
                return;
            }
            Close();
        }

        internal static void Tick(bool main, bool pause)
        {
            if (!IsOpen) return;
            if (readOnly)
            {
                if (!pause || pausedWorld != null && (GameMain.data?.galaxy != pausedWorld || GameMain.gameTick != pausedTick) ||
                    Input.GetKeyDown(KeyCode.Escape))
                {
                    if (Input.GetKeyDown(KeyCode.Escape)) VFInput.UseEscape();
                    Close();
                }
                return;
            }
            if ((!main && !AtSaveList) || pause || Session.Reading) { Close(); return; }
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                VFInput.UseEscape();
                Act(Back);
                return;
            }
            if (!Session.Busy)
            {
                if ((((RectTransform)root.parent).rect.size - bounds).sqrMagnitude > 1) Render();
                return;
            }
            Session.Step();
            if (!Session.Busy)
            {
                Session.ForgetPreview();
                page = Session.Candidate == null ? Page.Scope : Page.Jobs;
                Render();
            }
            else if (progress != null)
                progress.text = Session.Total == 0 ? L("Checking the original save…", "正在核对原始存档…") :
                    L("Rebuilding scans  ", "重新生成扫描数据  ") + Session.Done + " / " + Session.Total;
        }

        private static string Friendly(Exception ex)
        {
            if (ex is UnauthorizedAccessException || ex is IOException && !(ex is InvalidDataException))
                return L("Check disk space, file access and the source pair. Retry from the original.",
                    "请核对空间、文件访问及源档配对，再从原档重试。");
            string reason = ex is InvalidDataException || ex is FormatException ||
                ex is Validation.TitanWorldsGenerationException ? ex.Message : ex.GetType().Name;
            return ReasonText(reason);
        }

        private static string ReasonText(string message)
        {
            if (!zh || string.IsNullOrEmpty(message)) return message;
            if (message.Contains("Source") || message.Contains("Source slot")) return "源档已变动。请重新选择并分析同一份手动存档。";
            if (message.Contains("companion")) return "伴随档格式未验证、内容改变或槽位冲突。仅支持单条 UXAssist v2 数据。请保留原文件，不要删除伴随档。";
            if (message.Contains("standalone profile")) return "迁移时请使用只加载 Titan Worlds 的独立测试环境，保留全部配套文件。";
            if (message.Contains("Save pair verification")) return "主副档配对校验失败。请恢复相互匹配的 .dsv 和 .twmeta 文件。";
            if (message.Contains("new manual copy")) return "请先在支持的 DSP 29659 环境中将原档另存为新的手动存档，再选择新副本。";
            if (message.Contains("Fixed layouts")) return "固定倍率布局只支持修改矿物和自转。";
            if (message.Contains("Layout 1 keeps")) return "自然布局 1 的卫星尺寸固定为 1×。";
            if (message.Contains("Restart DSP")) return "需要先重启游戏，再从主菜单继续验证。";
            if (message.Contains("main menu to finish loading")) return "请等待主菜单加载完成。";
            if (message.Contains("save and load guards")) return "读写存档的保护补丁缺失或存在冲突。请使用独立测试环境重新启动游戏。";
            if (message.Contains("unselected scan") || message.Contains("missing its scan") ||
                message.Contains("vegetation progress") || message.Contains("Vegetation progress"))
                return "扫描记录或植被进度与升级范围不符。已停止写入，请重新分析原档。";
            if (message.Contains("No effective")) return "有星系没有实际变更。请检查修改或移出计划。";
            if (message.Contains("legacy mineral")) return "该档使用历史矿物筛选规则，暂不能仅升级一个星系。";
            if (message.Contains("expanded multiplier") || message.Contains("manual")) return "需要根目录下配对完好的手动存档，支持简单、专家和大师模式的扩展倍率布局，暂不支持宽距多星。";
            if (message.Contains("29659") || message.Contains("patched")) return "当前游戏版本或补丁冲突，无法安全分析存档。";
            if (message.Contains("Verification") || message.Contains("verification")) return "验证未通过，副本继续隔离。请保留原档。";
            return message;
        }

        private static void Act(Action action)
        {
            error = null;
            Session.ClearNotice();
            try { action(); }
            catch (Exception e) { error = Friendly(e); }
            if (IsOpen) Render();
        }

        private static Button Button(Transform parent, string caption, float width, Action action,
            bool primary = false, bool enabled = true, Color? color = null)
        {
            RectTransform owner = window;
            var button = ui.StyledButton(parent, caption, () =>
            {
                if (owner == null || window != owner || lastFrame == Time.frameCount) return;
                lastFrame = Time.frameCount;
                Act(action);
            }, width, 34, primary: primary, active: color.HasValue, accentOverride: color);
            button.interactable = enabled;
            return button;
        }

        private static Text Line(Transform parent, string value, float height = 28, Color? color = null, int font = 16)
        {
            Text t = ui.Label(parent, value, font, color ?? DspTheme.Ink);
            SetupControls.Size(t.rectTransform, height);
            return t;
        }

        private static void Ask(string heading, string detail, Action action)
        {
            askTitle = heading;
            askDetail = detail;
            confirmed = action;
        }

        private static void Render()
        {
            if (window != null)
            {
                window.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(window.gameObject);
            }
            bounds = ((RectTransform)root.parent).rect.size;
            bool large = page is Page.Scope or Page.Design or Page.Batch or Page.Review;
            float width = Mathf.Min(bounds.x - 32, large ? 1480 : 920);
            compact = width < 1180;
            window = SetupControls.Column(root, "Upgrade", 9);
            window.anchorMin = window.anchorMax = window.pivot = new Vector2(.5f, .5f);
            window.anchoredPosition = Vector2.zero;
            window.sizeDelta = new Vector2(width, Mathf.Min(bounds.y - 30, large ? 920 : 630));
            ui.Frame(window, DspTheme.WindowFill, DspTheme.WindowBorder, chamfered: true);
            window.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(16, 16, 16, 16);
            var header = SetupControls.Row(window);
            Line(header, L("TITAN WORLDS   /   Galaxy upgrade", "TITAN WORLDS   /   银河升级"), 36, DspTheme.Cyan, 21);
            Button(header, L("Close", "关闭"), 92, Close);
            if (readOnly)
            {
                Line(window, L("Current pause · read-only. To edit, save a manual slot and analyze it from the main menu.",
                    "当前暂停帧 · 仅供查看。要编辑请先手动存档，回主菜单分析该槽。"), 56, DspTheme.Amber);
                if (pausedReport == null) { Line(window, error, 80, DspTheme.Danger); return; }
                var rows = SetupControls.Scroll(window).content;
                foreach (var item in pausedReport.Hosts)
                {
                    var row = SetupControls.Row(rows);
                    SetupControls.Size(row, 58);
                    Line(row, "#" + item.Id + "   " + StateLabel(item.Classify()), 48, DspTheme.Cyan);
                    Line(row, L("Scans ", "扫描 ") + item.Scanned + "/" + item.Bodies + "   ·   " + Reason(item),
                        52, DspTheme.Ink, 15);
                }
                return;
            }
            var steps = SetupControls.Row(window);
            int stage = Session.Busy || page == Page.Jobs ? 5 : page == Page.Source ? 1 :
                page == Page.Scope ? 2 : page == Page.Review ? 4 : 3;
            string[] labels = zh ? new[] { "选档", "范围", "设计", "对比", "验证" } :
                new[] { "Save", "Scope", "Design", "Review", "Verify" };
            for (int i = 0; i < labels.Length; i++)
            {
                int n = i + 1;
                Line(steps, (n < stage ? "✓ " : "0" + n + "  ") + labels[i], 28,
                    n == stage ? DspTheme.Cyan : n < stage ? DspTheme.Success : DspTheme.Muted, 15);
            }
            string notice = error ?? ReasonText(Session.Notice);
            if (!string.IsNullOrEmpty(notice)) Line(window, notice, 52, DspTheme.Danger);
            if (confirmed != null)
            {
                Line(window, askTitle, 50, DspTheme.Amber, 21);
                var scroll = SetupControls.Scroll(window);
                var copy = Line(scroll.content, askDetail, 94);
                copy.GetComponent<LayoutElement>().preferredHeight = Math.Max(94, askDetail.Split('\n').Length * 32);
                var row = SetupControls.Row(window);
                Button(row, L("Cancel", "取消"), 132, Back);
                Button(row, L("Confirm", "确认"), 162, () => { var run = confirmed; confirmed = null; run(); }, true);
                return;
            }
            if (Session.Busy)
            {
                progress = Line(window, L("Preparing a separate copy…", "正在准备独立副本…"), 70, DspTheme.Cyan, 20);
                Line(window, L("Cancel before sealing to keep the draft. The original is never the destination.",
                    "封存前可以取消，草稿会保留。原始存档不会被覆盖。"), 52);
                Button(window, L("Cancel creation", "取消创建"), 200, Back);
                return;
            }
            if (page == Page.Source || page == Page.Jobs) { Instructions(); return; }
            if (Plan == null || editor?.Plan != Plan) { Close(); return; }
            Line(window, L("Original  ", "原档  ") + Session.Slot + L("   ·   Saved tick ", "   ·   保存帧 ") +
                Session.SavedTick + "   ·   " + (Plan.Source.UsesCombatLayout ? L("Dark Fog", "黑雾") : L("Peace", "和平")) +
                L("   ·   Original retained", "   ·   保留原档"), 30, DspTheme.Muted);
            switch (page)
            {
                case Page.Review: Confirm(); break;
                case Page.Batch: BatchPage(); break;
                case Page.Design: Design(); break;
                default: Scope(); break;
            }
        }
    }
}
