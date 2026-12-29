using System;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // A separate chart and pointer target keep the editor's camera, selection
    // and inspector intact while the player tries a replacement.
    internal sealed class DesignerTrialWindow
    {
        internal readonly RectTransform Root, Tools;
        internal readonly ScrollRect Options, Details;
        internal readonly Text Caption, Note, ActionLabel;
        internal readonly Button Apply;
        internal readonly DesignerStarMap Chart;
        private readonly RectTransform _panel, _choices, _chartBox, _details;
        private readonly Text _message;

        internal DesignerTrialWindow(Transform owner, SetupControls controls, DesignerControls ui, bool zh, int source,
            Action cancel, Action apply, Action<DesignerHit, bool> pick, Func<DesignerTarget, string> describe)
        {
            string L(string en, string cn) => zh ? cn : en;
            bool copy = source != 0;
            Root = SetupControls.Node(owner, "Design preview overlay");
            Root.gameObject.SetActive(false);
            SetupControls.Fill(Root);
            SetupControls.Background(Root, DesignerInk.Backdrop).raycastTarget = true;
            _panel = SetupControls.Node(Root, "Review system design");
            _panel.anchorMin = _panel.anchorMax = new Vector2(0.5f, 0.5f);
            controls.Frame(_panel, DesignerInk.Frame, DesignerInk.Line, true);
            var header = ui.Row(_panel, 40);
            DesignerWindow.Pin(header, 16, 12, 16, 40);
            ui.Line(header, copy ? L($"Copy design from #{source}", $"复制 #{source} 的星系设计") :
                L("Official system templates", "官方星系模板"), 21, DesignerInk.Text, 40);
            ui.Line(header, copy ? L("Within this galaxy only", "仅限当前银河") :
                L("Preview only · Confirm to replace the draft", "仅预览 · 确认后才替换草稿"),
                15, DesignerInk.Secondary, 40, TextAnchor.MiddleRight);

            _choices = DesignerWindow.Pane(_panel, controls, "Choose a design or destination");
            ui.Line(_choices, copy ? L("Destination", "选择目标星系") : L("Choose a template", "选择模板"),
                17, DesignerInk.Gold, 32);
            Options = ui.Scroll(_choices, "Design choices");

            _chartBox = DesignerWindow.Pane(_panel, controls, "Trial projection");
            Caption = ui.Line(_chartBox, "", 18, DesignerInk.Text, 32);
            Tools = ui.Row(_chartBox, 34, 4);
            var view = SetupControls.Node(_chartBox, "Chart space");
            var space = view.gameObject.AddComponent<LayoutElement>();
            space.flexibleHeight = 1;
            space.minHeight = 140;
            SetupControls.Background(view, DesignerInk.Sky);
            view.gameObject.AddComponent<RectMask2D>();
            var projection = SetupControls.Node(view, "Trial chart");
            SetupControls.Fill(projection);
            Chart = projection.gameObject.AddComponent<DesignerStarMap>();
            _message = ui.Label(view, "", 17, DesignerInk.Warning, TextAnchor.MiddleCenter);
            SetupControls.Fill(_message.rectTransform, 18, 12, 18, 12);
            var legend = ui.Line(_chartBox, "", 14, DesignerInk.Dim, 32);
            var readout = ui.Line(_chartBox, "", 16, DesignerInk.Text, 56);
            Chart.Initialize(ui, readout, legend, zh, pick, describe);

            _details = DesignerWindow.Pane(_panel, controls, "Scope of the change");
            ui.Line(_details, copy ? L("Review changes", "核对变化") : L("Template details", "模板详情"),
                17, DesignerInk.Gold, 32);
            Details = ui.Scroll(_details, "Preview details");
            var footer = ui.Row(_panel, 56, 10);
            DesignerWindow.Pin(footer, 16, 12, 16, 56, false);
            Note = ui.Line(footer, "", 16, DesignerInk.Secondary, 56);
            ui.Button(footer, L("Cancel", "取消"), cancel, 108, 42);
            Apply = ui.Button(footer, copy ? L("Confirm copy", "确认复制") :
                L("Replace entire draft", "确认替换整份草稿"), apply, 204, 42, primary: true);
            ActionLabel = Apply.GetComponentInChildren<Text>(true);
            Root.gameObject.SetActive(true);
        }

        internal void Resize(Vector2 overlay)
        {
            float w = Mathf.Max(1, overlay.x - 24), h = Mathf.Max(1, overlay.y - 24);
            float scale = Mathf.Clamp(Mathf.Min(w / 1024f, h / 720f), 0.52f, 1);
            var size = new Vector2(Mathf.Min(1480, w / scale), Mathf.Min(920, h / scale));
            if (_panel.sizeDelta == size && Mathf.Approximately(_panel.localScale.x, scale)) return;
            _panel.localScale = new Vector3(scale, scale, 1);
            _panel.sizeDelta = size;
            var panes = new DesignerPanes(size.x, true);
            float left = (float)panes.Tree, right = (float)panes.Inspector;
            SetupControls.Fill(_choices, 16, 78, size.x - 16 - left, 64);
            SetupControls.Fill(_chartBox, 28 + left, 78, right + 28, 64);
            SetupControls.Fill(_details, size.x - 16 - right, 78, 16, 64);
        }

        internal void Message(string message)
        {
            if (message != null)
            {
                Apply.interactable = false;
                Chart.Release();
            }
            Chart.gameObject.SetActive(message == null);
            _message.text = message ?? "";
            _message.gameObject.SetActive(message != null);
            Tools.gameObject.SetActive(message == null);
        }
    }
}
