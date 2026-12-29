using System;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // Local to the designer. Do not recolor the stock settings, profile or pause menus.
    internal static class DesignerInk
    {
        internal static readonly Color Backdrop = Rgb(0x0e0e0d);
        internal static readonly Color Frame = Rgb(0x161614);
        internal static readonly Color Panel = Rgb(0x20201e);
        internal static readonly Color Sky = Rgb(0x11110f);
        internal static readonly Color Recess = Rgb(0x191917);
        internal static readonly Color Line = Rgb(0x44433e);
        internal static readonly Color Edge = Rgb(0x746f65);
        internal static readonly Color Text = Rgb(0xf3eee3);
        internal static readonly Color Secondary = Rgb(0xccc6ba);
        internal static readonly Color Dim = Rgb(0xada89c);
        internal static readonly Color Control = Rgb(0x34332f);
        internal static readonly Color Amber = Rgb(0xffb261);
        internal static readonly Color Selection = Rgb(0x422f20);
        internal static readonly Color Gold = Rgb(0xf2d389);
        internal static readonly Color Good = Rgb(0xb7d39b);
        internal static readonly Color Available = Rgb(0x2b3729);
        internal static readonly Color Warning = Rgb(0xf2c77e);
        internal static readonly Color Danger = Rgb(0xffa093);
        internal static readonly Color Brick = Rgb(0x412927);
        internal static readonly Color Orbit = Rgb(0x757064);
        internal static readonly Color Track = Rgb(0xd09859);

        internal static Color Rgb(int value) => new Color32((byte)(value >> 16), (byte)(value >> 8), (byte)value, 255);
    }

    internal sealed class DesignerControls
    {
        private readonly SetupControls _ui;
        internal DesignerControls(SetupControls ui) => _ui = ui;

        internal Text Label(Transform parent, string value, int size = 16, Color? ink = null,
            TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var label = _ui.Label(parent, value, size, ink ?? DesignerInk.Secondary);
            label.alignment = alignment;
            return label;
        }

        internal Text Line(Transform parent, string text, int font, Color ink, float height = 26,
            TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var label = _ui.SizedLabel(parent, text, font, ink, height, alignment);
            var box = label.GetComponent<LayoutElement>();
            box.minWidth = box.preferredWidth = 0;
            label.resizeTextMinSize = Math.Min(13, font);
            return label;
        }

        internal RectTransform Card(Transform parent, string name, string title = null,
            int paddingV = 8, float spacing = 5)
        {
            var content = SetupControls.Column(parent, name, spacing);
            content.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(9, 9, paddingV, paddingV);
            _ui.Frame(content, DesignerInk.Panel, DesignerInk.Line);
            if (!string.IsNullOrEmpty(title)) Label(content, title, 17, DesignerInk.Text);
            return content;
        }

        internal RectTransform Row(Transform parent, float height = 34, float spacing = 6)
        {
            var row = SetupControls.Row(parent);
            row.GetComponent<HorizontalLayoutGroup>().spacing = spacing;
            SetupControls.Size(row, height);
            return row;
        }

        internal static void Size(RectTransform rect, float height, float width = 0)
        {
            SetupControls.Size(rect, height, width);
            var layout = rect.GetComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = width;
        }

        internal ScrollRect Scroll(Transform parent, string name)
        {
            var scroll = SetupControls.Scroll(parent);
            scroll.name = name;
            SetupControls.Fill(scroll.viewport, 5, 4, 19, 4);
            scroll.GetComponent<Image>().color = DesignerInk.Panel;
            scroll.verticalScrollbar.GetComponent<Image>().color = DesignerInk.Recess;
            scroll.verticalScrollbar.targetGraphic.color = DesignerInk.Edge;
            scroll.content.GetComponent<VerticalLayoutGroup>().spacing = 4;
            return scroll;
        }

        internal static void Stripe(Transform parent, Color color, bool underline = false)
        {
            var stripe = SetupControls.Node(parent, "State marker");
            stripe.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            stripe.anchorMin = Vector2.zero;
            stripe.anchorMax = underline ? Vector2.right : Vector2.up;
            stripe.offsetMin = Vector2.zero;
            stripe.offsetMax = underline ? new Vector2(0, 3) : new Vector2(3, 0);
            SetupControls.Background(stripe, color).raycastTarget = false;
        }

        internal Button Button(Transform parent, string text, Action pressed, float width = 0, float height = 32,
            bool primary = false, bool active = false, Color? accentOverride = null,
            bool tab = false, bool left = false)
        {
            var accent = accentOverride ?? DesignerInk.Amber;
            var fill = primary ? DesignerInk.Amber : tab ? DesignerInk.Panel :
                active ? accent == DesignerInk.Good ? DesignerInk.Available :
                    accent == DesignerInk.Danger ? DesignerInk.Brick : DesignerInk.Selection :
                left ? DesignerInk.Panel : DesignerInk.Control;
            var edge = primary || active && !left && !tab ? accent : tab || left ? DesignerInk.Panel : DesignerInk.Edge;
            var root = SetupControls.Node(parent, text);
            root.gameObject.SetActive(false);
            var face = _ui.Frame(root, Color.white, edge, chamfered: primary);
            face.raycastTarget = true;
            var button = root.gameObject.AddComponent<Button>();
            button.targetGraphic = face;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = button.colors;
            colors.fadeDuration = 0.07f;
            colors.colorMultiplier = 1;
            colors.normalColor = fill;
            colors.highlightedColor = Color.Lerp(fill, primary ? Color.white : DesignerInk.Amber, 0.14f);
            colors.pressedColor = Color.Lerp(fill, primary ? Color.black : DesignerInk.Amber, 0.24f);
            colors.selectedColor = colors.normalColor;
            colors.disabledColor = active ? fill : primary ? DesignerInk.Track : DesignerInk.Recess;
            button.colors = colors;
            if (pressed != null) button.onClick.AddListener(() =>
            {
                if (button != null && button.isActiveAndEnabled && button.IsInteractable()) pressed();
            });
            var ink = primary ? DesignerInk.Frame : active ? accent : DesignerInk.Text;
            var label = Label(root, text, 16, ink, left ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter);
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = 16;
            SetupControls.Fill(label.rectTransform, left ? 10 : 4, tab ? 3 : 1, 5, 1);
            if (active && (tab || left)) Stripe(root, accent, tab);
            Size(root, height, width);
            root.gameObject.SetActive(true);
            return button;
        }

        internal InputField Search(Transform parent, string query, string hint, Action<string> onChange)
        {
            var input = _ui.Input(parent, query, hint, 80, onChange);
            ((SetupInputField)input).UseDesignerPalette();
            return input;
        }
    }
}
