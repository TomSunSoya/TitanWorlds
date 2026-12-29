using System;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // A second view of the same setup panel. The original window remains the
    // only owner of settings, profiles, preview requests and start authorization.
    internal sealed class DesignerWindow
    {
        internal readonly RectTransform Root, Header, TreeTools, MapTools, MapActions, InspectorTitle;
        internal readonly ScrollRect Tree, Inspector, Detail;
        internal readonly DesignerStarMap Chart;
        internal readonly Text Readout, Legend, Status, Summary, Message;
        internal readonly Button Start, Retry, Save, Locate, Changes;
        private readonly RectTransform _left, _right, _center, _chartBox, _mapMessage, _modal;
        private readonly CanvasGroup _content, _plot;
        private readonly Text _prompt, _plotMessage;
        internal bool Compact { get; private set; }
        private bool _drawer;
        internal bool InspectorVisible => _right.gameObject.activeSelf;

        internal DesignerWindow(Transform parent, SetupControls controls, DesignerControls ui, bool zh,
            Action<DesignerHit, bool> pick, Func<DesignerTarget, string> describe,
            Action changes, Action confirm, Action cancel, Action start, Action retry, Action save, Action locate)
        {
            string L(string en, string cn) => zh ? cn : en;
            Root = SetupControls.Node(parent, "Titan Worlds galaxy designer");
            Root.gameObject.SetActive(false);
            Root.anchorMin = Root.anchorMax = new Vector2(0.5f, 0.5f);
            controls.Frame(Root, DesignerInk.Frame, DesignerInk.Line, true);
            var content = SetupControls.Node(Root, "Designer content");
            SetupControls.Fill(content);
            _content = content.gameObject.AddComponent<CanvasGroup>();

            Header = ui.Row(content, 42);
            Pin(Header, 16, 12, 16, 42);
            _left = Pane(content, controls, "Body tree");
            TreeTools = SetupControls.Column(_left, "Tree controls", 4);
            Tree = ui.Scroll(_left, "Systems and bodies");
            _right = Pane(content, controls, "Object inspector");
            InspectorTitle = SetupControls.Column(_right, "Selection", 4);
            Inspector = ui.Scroll(_right, "Properties");
            _center = Pane(content, controls, "Designer viewport");
            MapTools = ui.Row(_center, 34, 5);

            _chartBox = SetupControls.Node(_center, "Chart");
            var space = _chartBox.gameObject.AddComponent<LayoutElement>();
            space.flexibleHeight = 1;
            space.minHeight = 130;
            _chartBox.gameObject.AddComponent<RectMask2D>();
            var graphic = SetupControls.Node(_chartBox, "Orbit projection");
            SetupControls.Fill(graphic);
            Chart = graphic.gameObject.AddComponent<DesignerStarMap>();
            _plot = graphic.gameObject.AddComponent<CanvasGroup>();

            _mapMessage = SetupControls.Node(_chartBox, "Preview state");
            SetupControls.Fill(_mapMessage);
            SetupControls.Background(_mapMessage, DesignerArt.Alpha(DesignerInk.Sky, 0.78f));
            _plotMessage = ui.Label(_mapMessage, "", 17, DesignerInk.Warning, TextAnchor.MiddleCenter);
            SetupControls.Fill(_plotMessage.rectTransform, 15, 12, 15, 12);

            Legend = ui.Line(_center, "", 14, DesignerInk.Dim, 24);
            Readout = ui.Line(_center, "", 16, DesignerInk.Text, 42);
            MapActions = ui.Row(_center, 36, 4);
            Chart.Initialize(ui, Readout, Legend, zh, pick, describe);
            var diff = ui.Row(_center);
            Summary = ui.Line(diff, "", 15, DesignerInk.Secondary, 32);
            Changes = ui.Button(diff, L("Changes", "预览差异"), changes, 98);
            Detail = ui.Scroll(_center, "Resolved readings and changes");
            var height = Detail.GetComponent<LayoutElement>();
            height.minHeight = 90;
            height.preferredHeight = 158;
            height.flexibleHeight = 0;
            Detail.gameObject.SetActive(false);

            var message = ui.Row(content, 38);
            Pin(message, 16, 64, 16, 38, false);
            Message = ui.Line(message, "", 15, DesignerInk.Secondary, 38);
            Locate = ui.Button(message, L("Details", "查看原因"), locate, 116);
            var footer = ui.Row(content, 42);
            Pin(footer, 16, 12, 16, 42, false);
            Status = ui.Line(footer, "", 16, DesignerInk.Good, 42);
            Retry = ui.Button(footer, L("Retry", "重试"), retry, 86, 38);
            Save = ui.Button(footer, L("Save profile…", "保存配置…"), save, 136, 38);
            Start = ui.Button(footer, L("Start new game", "开始新游戏"), start, 168, 40, primary: true);

            _modal = SetupControls.Node(Root, "Designer confirmation");
            SetupControls.Fill(_modal);
            SetupControls.Background(_modal, new Color(0.04f, 0.04f, 0.03f, 0.8f));
            var card = SetupControls.Column(_modal, "Confirm edit", 14);
            card.anchorMin = card.anchorMax = new Vector2(0.5f, 0.5f);
            card.sizeDelta = new Vector2(620, 232);
            card.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(22, 22, 18, 18);
            controls.Frame(card, DesignerInk.Panel, DesignerInk.Edge, true);
            ui.Line(card, L("Confirm change", "确认修改"), 20, DesignerInk.Warning, 30);
            _prompt = ui.Line(card, "", 17, DesignerInk.Text, 92);
            var actions = ui.Row(card, 40);
            ui.Button(actions, L("Cancel", "取消"), cancel, height: 40);
            ui.Button(actions, L("Confirm", "确认"), confirm, height: 40, primary: true);
            Confirm(null);
        }

        internal static RectTransform Pane(Transform parent, SetupControls controls, string name)
        {
            var node = SetupControls.Column(parent, name, 5);
            node.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(7, 7, 7, 7);
            controls.Frame(node, DesignerInk.Panel, DesignerInk.Line, true);
            return node;
        }

        internal static void Pin(RectTransform node, float left, float inset, float right, float height, bool top = true)
        {
            node.anchorMin = new Vector2(0, top ? 1 : 0);
            node.anchorMax = new Vector2(1, top ? 1 : 0);
            node.offsetMin = new Vector2(left, top ? -inset - height : inset);
            node.offsetMax = new Vector2(-right, top ? -inset : inset + height);
        }

        internal bool Resize(Vector2 overlay, bool drawer)
        {
            float w = Mathf.Max(1, overlay.x - 24), h = Mathf.Max(1, overlay.y - 24);
            float scale = Mathf.Clamp(Mathf.Min(w / 1024f, h / 720f), 0.52f, 1);
            var size = new Vector2(Mathf.Min(1480, w / scale), Mathf.Min(920, h / scale));
            if (Root.sizeDelta == size && _drawer == drawer && Mathf.Approximately(Root.localScale.x, scale)) return false;
            Root.localScale = new Vector3(scale, scale, 1);
            Root.sizeDelta = size;
            var panes = new DesignerPanes(size.x, drawer);
            bool changed = Compact != panes.Compact || _drawer != drawer;
            Compact = panes.Compact;
            _drawer = drawer;
            float left = (float)panes.Tree, right = (float)panes.Inspector;
            SetupControls.Fill(_left, 16, 108, size.x - 16 - left, 65);
            SetupControls.Fill(_center, 28 + left, 108, right > 0 ? right + 28 : 16, 65);
            _right.gameObject.SetActive(right > 0);
            if (right > 0) SetupControls.Fill(_right, size.x - 16 - right, 108, 16, 65);
            return changed;
        }

        internal void SetPreview(string message)
        {
            if (message != null) Chart.Suspend();
            _plot.interactable = _plot.blocksRaycasts = message == null;
            _mapMessage.gameObject.SetActive(message != null);
            _plotMessage.text = message ?? "";
        }

        internal void Confirm(string prompt)
        {
            _prompt.text = prompt ?? "";
            _content.interactable = _content.blocksRaycasts = prompt == null;
            _modal.gameObject.SetActive(prompt != null);
        }

        internal void Hide()
        {
            Chart.Suspend();
            Root.gameObject.SetActive(false);
        }
    }
}
