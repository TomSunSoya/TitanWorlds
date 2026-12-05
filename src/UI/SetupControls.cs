using System;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    /// <summary>uGUI controls using the galaxy-select screen's font and locale settings.</summary>
    internal sealed class SetupControls
    {
        private readonly Text _labelStyle;
        private static readonly Color Ink = new Color(0.91f, 0.95f, 0.97f);
        private static readonly Color ButtonFill = new Color(0.14f, 0.24f, 0.31f);
        private static readonly Color SelectedFill = new Color(0.18f, 0.39f, 0.47f);
        private static readonly Color EmphasisFill = new Color(0.14f, 0.41f, 0.51f);
        private static readonly Color NormalTint = new Color(0.83f, 0.85f, 0.88f);
        private static readonly Color PressedTint = new Color(0.70f, 0.81f, 0.84f);
        private static readonly Color DisabledTint = new Color(0.54f, 0.60f, 0.66f, 0.55f);
        private static readonly Color SelectionTint = new Color(0.26f, 0.49f, 0.58f, 0.9f);
        private static readonly Color ScrollFill = new Color(0.042f, 0.075f, 0.102f);
        private static readonly Color RailFill = new Color(0.06f, 0.15f, 0.20f);
        private static readonly Color GripFill = new Color(0.30f, 0.52f, 0.63f);
        private static readonly Navigation NoNavigation = new Navigation { mode = Navigation.Mode.None };
        internal static readonly Color Panel = new Color(0.065f, 0.105f, 0.14f);
        internal static readonly Color Muted = new Color(0.70f, 0.81f, 0.86f);
        internal static readonly Color Accent = new Color(0.55f, 0.83f, 0.89f);
        internal static readonly Color Warning = new Color(0.96f, 0.76f, 0.48f);

        internal SetupControls(UIGalaxySelect owner) : this(owner.startButtonText) { }

        internal SetupControls(Text labelStyle) => _labelStyle = labelStyle;

        internal static RectTransform Node(Transform parent, string name)
        {
            var node = new GameObject(name, typeof(RectTransform));
            node.layer = parent.gameObject.layer;
            var rect = (RectTransform)node.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        internal static void Fill(RectTransform rect, float left = 0, float bottom = 0,
            float right = 0, float top = 0)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        internal static Image Background(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        internal Text Label(Transform parent, string text, int size = 17, Color? color = null)
        {
            var label = Node(parent, "Label").gameObject.AddComponent<Text>();
            label.font = _labelStyle.font;
            label.layoutLocaleSettings = _labelStyle.layoutLocaleSettings;
            label.localeApplyCoef = _labelStyle.localeApplyCoef;
            label.useMeshGenerator = _labelStyle.useMeshGenerator;
            label.fontSize = size;
            label.text = text;
            label.color = color ?? Ink;
            label.supportRichText = false;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.alignment = TextAnchor.MiddleLeft;
            return label;
        }

        internal Button Button(Transform parent, string text, Action pressed, float width = 0)
        {
            RectTransform rect = Node(parent, "Button");
            Image image = Background(rect, ButtonFill);
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = NoNavigation;
            ColorBlock colors = button.colors;
            colors.highlightedColor = Color.white;
            colors.colorMultiplier = 1.2f;
            colors.normalColor = NormalTint;
            colors.pressedColor = PressedTint;
            colors.selectedColor = Color.white;
            colors.disabledColor = DisabledTint;
            button.colors = colors;
            button.onClick.AddListener(() => pressed());
            Text label = Label(rect, text, 17);
            label.alignment = TextAnchor.MiddleCenter;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = 17;
            Fill(label.rectTransform, 6, 1, 6, 1);
            Size(rect, 34, width);
            return button;
        }

        internal static void Choice(Button button, bool active)
        {
            button.targetGraphic.color = active ? SelectedFill : ButtonFill;
            ColorBlock colors = button.colors;
            colors.disabledColor = active ? Color.white : DisabledTint;
            button.colors = colors;
            button.interactable = !active;
        }

        internal static void Emphasize(Button button) => button.targetGraphic.color = EmphasisFill;

        internal InputField Input(Transform parent, string value, string hint, int characterLimit,
            Action<string> changed = null)
        {
            RectTransform rect = Node(parent, "Input");
            Image image = Background(rect, SetupInputField.IdleFill);
            var input = rect.gameObject.AddComponent<SetupInputField>();
            input.targetGraphic = image;
            input.navigation = NoNavigation;
            input.selectionColor = SelectionTint;
            input.textComponent = Label(rect, "");
            Fill(input.textComponent.rectTransform, 8, 1, 8, 1);
            Text placeholder = Label(rect, hint, 16, Muted);
            Fill(placeholder.rectTransform, 8, 1, 8, 1);
            input.placeholder = placeholder;
            input.characterLimit = characterLimit;
            input.lineType = InputField.LineType.SingleLine;
            input.SetTextWithoutNotify(value);
            input.Prepare(rect);
            if (changed != null) input.onValueChanged.AddListener(valueChanged => changed(valueChanged));
            Size(rect, 34);
            return input;
        }

        internal static RectTransform Column(Transform parent, string name, float spacing = 8)
        {
            RectTransform rect = Node(parent, name);
            VerticalLayoutGroup layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return rect;
        }

        internal static RectTransform Row(Transform parent)
        {
            RectTransform rect = Node(parent, "Row");
            HorizontalLayoutGroup layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 8;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = true;
            Size(rect, 34);
            return rect;
        }

        internal static void Size(RectTransform rect, float height, float width = 0)
        {
            LayoutElement layout = rect.GetComponent<LayoutElement>() ?? rect.gameObject.AddComponent<LayoutElement>();
            layout.preferredHeight = height;
            layout.minHeight = height;
            layout.flexibleHeight = 0;
            layout.flexibleWidth = width > 0 ? 0 : 1;
            if (width > 0) layout.preferredWidth = width;
        }

        internal static ScrollRect Scroll(Transform parent)
        {
            RectTransform rect = Node(parent, "Scroll");
            Background(rect, ScrollFill);
            var scrollLayout = rect.gameObject.AddComponent<LayoutElement>();
            scrollLayout.minHeight = 72;
            scrollLayout.flexibleHeight = 1;
            var scroll = rect.gameObject.AddComponent<ScrollRect>();
            RectTransform viewport = Node(rect, "Viewport");
            Fill(viewport, 12, 8, 27, 8);
            viewport.gameObject.AddComponent<RectMask2D>();
            RectTransform content = Column(viewport, "Content");
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1);
            content.sizeDelta = Vector2.zero;
            content.anchoredPosition = Vector2.zero;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = content;
            scroll.viewport = viewport;
            scroll.horizontal = false;
            scroll.verticalScrollbar = CreateVerticalScrollbar(rect);
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 35;
            return scroll;
        }

        private static Scrollbar CreateVerticalScrollbar(RectTransform parent)
        {
            RectTransform rail = Node(parent, "Scrollbar");
            rail.anchorMin = new Vector2(1, 0);
            rail.anchorMax = Vector2.one;
            rail.offsetMin = new Vector2(-17, 8);
            rail.offsetMax = new Vector2(-6, -8);
            Background(rail, RailFill);
            RectTransform slide = Node(rail, "Slide");
            Fill(slide, 1, 2, 1, 2);
            RectTransform handle = Node(slide, "Handle");
            Fill(handle);
            Image grip = Background(handle, GripFill);
            var bar = rail.gameObject.AddComponent<Scrollbar>();
            bar.targetGraphic = grip;
            bar.navigation = NoNavigation;
            bar.handleRect = handle;
            bar.direction = Scrollbar.Direction.BottomToTop;
            return bar;
        }
    }
}
