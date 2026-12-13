using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    /// <summary>uGUI controls using the galaxy-select screen's font and locale settings.</summary>
    internal sealed class SetupControls : IDisposable
    {
        private const float ControlHeight = 30f;
        private const int MaxWeight = WeightedCount.MaximumWeight;
        private readonly ConditionalWeakTable<WeightedCount, WeightBarScale> _weightScales =
            new ConditionalWeakTable<WeightedCount, WeightBarScale>();
        private readonly UIGalaxySelect _owner;
        private readonly Text _labelStyle;
        private DspSkin _skin;
        private int _skinUsers;
        private bool _disposed;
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

        internal SetupControls(UIGalaxySelect owner) : this(owner != null ? owner.startButtonText : null) => _owner = owner;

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
            Text style = _skin?.LabelStyle ?? _labelStyle;
            if (style != null)
            {
                label.font = style.font;
                label.layoutLocaleSettings = style.layoutLocaleSettings;
                label.localeApplyCoef = style.localeApplyCoef;
                label.useMeshGenerator = style.useMeshGenerator;
            }
            label.fontSize = size;
            label.text = text;
            label.color = color ?? DspTheme.Ink;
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
            Action<string> changed = null) => CreateInput(parent, value, hint, characterLimit, changed);

        private SetupInputField CreateInput(Transform parent, string value, string hint, int characterLimit,
            Action<string> changed = null, Action<string> ended = null, bool compact = false)
        {
            RectTransform rect = Node(parent, "Input");
            Image image = Background(rect, SetupInputField.IdleFill);
            var input = rect.gameObject.AddComponent<SetupInputField>();
            input.targetGraphic = image;
            input.navigation = NoNavigation;
            input.selectionColor = SelectionTint;
            Text valueLabel = input.textComponent = Label(rect, "", compact ? 13 : 17);
            Text placeholder = Label(rect, hint, compact ? 12 : 16, Muted);
            float inset = compact ? 3 : 8;
            Fill(valueLabel.rectTransform, inset, 1, inset, 1);
            Fill(placeholder.rectTransform, inset, 1, inset, 1);
            if (compact) valueLabel.alignment = placeholder.alignment = TextAnchor.MiddleCenter;
            input.placeholder = placeholder;
            input.characterLimit = characterLimit;
            input.lineType = InputField.LineType.SingleLine;
            input.SetTextWithoutNotify(value);
            input.Prepare(rect);
            if (changed != null) input.onValueChanged.AddListener(valueChanged => changed(valueChanged));
            if (ended != null) input.onEndEdit.AddListener(valueEnded => ended(valueEnded));
            Size(rect, 34);
            return input;
        }

        internal RectTransform Card(Transform parent, string name, string title = null, Color? accentColor = null,
            int paddingH = 12, int paddingV = 10, float spacing = 8)
        {
            EnsureSkinAvailable();
            RectTransform root = Column(parent, name, 0);
            root.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(paddingH, paddingH, paddingV, paddingV);
            Frame(root, DspTheme.CardFill, accentColor ?? DspTheme.CardBorder, chamfered: true);
            RectTransform content = Column(root, "Content", spacing);
            if (!string.IsNullOrEmpty(title))
                SizedLabel(content, title, 19, accentColor ?? DspTheme.Cyan, 26, TextAnchor.MiddleLeft);
            return content;
        }

        internal Image Frame(RectTransform rect, Color fill, Color border, bool chamfered = false) =>
            Surface(rect, fill, border, chamfered ? SurfaceShape.Chamfered : SurfaceShape.Frame);

        internal Button StyledButton(Transform parent, string text, Action pressed, float width = 0, float height = 32,
            bool primary = false, bool active = false, Color? accentOverride = null)
        {
            EnsureSkinAvailable();
            RectTransform rect = Node(parent, "DSP button");
            Color accent = accentOverride ?? DspTheme.Cyan;
            Button button = SurfaceButton(rect, pressed, primary, active, accent);
            Text caption = ButtonLabel(rect, text, primary || active ? accent : DspTheme.Ink);
            float inset = width > 0 && width < 28 ? 2 : 6;
            Fill(caption.rectTransform, inset, 1, inset, 1);
            ControlSize(rect, height, width);
            return button;
        }

        internal Button PresetCard(Transform parent, string title, string description, bool active, bool dimWhenInactive,
            Action pressed)
        {
            EnsureSkinAvailable();
            RectTransform root = Column(parent, "Preset card", 0);
            root.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(13, 12, 8, 9);
            Button button = SurfaceButton(root, pressed, primary: false, active, DspTheme.Cyan,
                dimmed: dimWhenInactive && !active);
            Image status = Decoration(root, "Preset status",
                active ? DspTheme.ActiveBorder : DspTheme.CardBorder, ignoreLayout: true);
            RectTransform bar = status.rectTransform;
            bar.anchorMin = Vector2.zero;
            bar.anchorMax = Vector2.up;
            bar.offsetMin = new Vector2(3, 6);
            bar.offsetMax = new Vector2(6, -6);

            RectTransform content = Column(root, "Preset copy", 3);
            RectTransform titleRow = Row(content);
            Size(titleRow, 22);
            titleRow.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            SizedLabel(titleRow, title, 17, active ? DspTheme.Cyan : dimWhenInactive ? DspTheme.Muted : DspTheme.Ink,
                22, TextAnchor.MiddleLeft);
            if (active)
                Badge(titleRow, Skin.IsChinese ? "当前" : "Active", DspTheme.CardSelectedFill, DspTheme.ActiveBorder,
                    DspTheme.Cyan, 20, 56);
            if (!string.IsNullOrEmpty(description))
            {
                Text copy = Label(content, description, 15, DspTheme.Muted);
                copy.verticalOverflow = VerticalWrapMode.Overflow;
                copy.alignment = TextAnchor.UpperLeft;
            }
            return button;
        }

        internal RectTransform Badge(Transform parent, string text, Color fill, Color border, Color ink,
            float height = 22, float minWidth = 0)
        {
            EnsureSkinAvailable();
            RectTransform rect = Node(parent, "Badge");
            Surface(rect, fill, border, SurfaceShape.Pill, height);
            var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(9, 9, 0, 0);
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            Text caption = Label(rect, text, 13, ink);
            caption.horizontalOverflow = HorizontalWrapMode.Overflow;
            caption.verticalOverflow = VerticalWrapMode.Overflow;
            caption.alignment = TextAnchor.MiddleCenter;
            var size = rect.gameObject.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = height;
            size.minWidth = Mathf.Max(minWidth, height);
            return rect;
        }

        internal Button ToggleRow(Transform parent, string label, string detail, bool value, bool interactable, Action pressed)
        {
            EnsureSkinAvailable();
            RectTransform row = Row(parent);
            Size(row, string.IsNullOrEmpty(detail) ? ControlHeight : 44);
            DetailBlock(row, label, detail);
            RectTransform pill = Node(row, "Toggle switch");
            Button button = SurfaceButton(pill, pressed, primary: false, active: value, DspTheme.Cyan,
                shape: SurfaceShape.Pill, pillHeight: 26);
            button.interactable = interactable;
            ControlSize(pill, 30, 72);
            row.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            bool zh = Skin.IsChinese;
            Text caption = ButtonLabel(pill, value ? (zh ? "开" : "On") : (zh ? "关" : "Off"),
                !interactable ? DspTheme.Muted : value ? DspTheme.Cyan : DspTheme.Ink);
            Fill(caption.rectTransform, value ? 8 : 23, 1, value ? 23 : 8, 1);

            RectTransform thumb = Node(pill, "Switch thumb");
            thumb.anchorMin = thumb.anchorMax = new Vector2(value ? 1 : 0, 0.5f);
            thumb.sizeDelta = new Vector2(12, 12);
            thumb.anchoredPosition = new Vector2(value ? -14 : 14, 0);
            Surface(thumb, value && interactable ? DspTheme.Cyan : DspTheme.Muted,
                DspTheme.CardBorder, SurfaceShape.Pill, 12);
            return button;
        }

        internal RectTransform StepperRow(Transform parent, string label, string rangeHint, string text, int charLimit,
            float inputWidth, Action<string> onChanged, Action<string> onEndEdit, Action decrement, Action increment,
            bool canDecrement, bool canIncrement, out SetupInputField input, Action extraAction = null, string extraLabel = null)
        {
            EnsureSkinAvailable();
            RectTransform row = Row(parent);
            Size(row, string.IsNullOrEmpty(rangeHint) ? ControlHeight : 38);
            row.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
            DetailBlock(row, label, rangeHint);
            AddStepper(row, text, charLimit, inputWidth, onChanged, onEndEdit, decrement, increment,
                canDecrement, canIncrement, out input, out _, out _);
            if (extraAction != null) StyledButton(row, extraLabel, extraAction, 78, ControlHeight);
            return row;
        }

        internal RectTransform SliderStepperRow(Transform parent, string label, int min, int max, int currentValue,
            string textValue, Action<int> onSlide, Action<string> onChanged, Action<string> onEndEdit, Action decrement,
            Action increment, out Slider slider, out SetupInputField input)
        {
            EnsureSkinAvailable();
            RectTransform row = Row(parent);
            Size(row, ControlHeight);
            Text caption = SizedLabel(row, label, 16, DspTheme.Ink, ControlHeight, TextAnchor.MiddleLeft);
            LayoutElement captionSize = caption.GetComponent<LayoutElement>();
            captionSize.minWidth = 70;
            captionSize.preferredWidth = 120;
            captionSize.flexibleWidth = 0;
            max = Math.Max(min, max);
            int validValue = Mathf.Clamp(currentValue, min, max);
            Slider control = slider = MakeSlider(row, min, max, validValue);

            string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

            AddStepper(row, textValue ?? Format(validValue), 12, 62, null, onEndEdit, null, null, false, false,
                out SetupInputField field, out Button less, out Button more);
            input = field;
            field.onValueChanged.AddListener(TextChanged);
            less.onClick.AddListener(() => Step(-1, decrement));
            more.onClick.AddListener(() => Step(1, increment));
            UpdateSteppers(validValue);
            control.onValueChanged.AddListener(value =>
            {
                int next = Mathf.RoundToInt(value);
                UpdateFromSlider(next);
                onSlide?.Invoke(next);
            });
            return row;

            void TextChanged(string value)
            {
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
                    parsed >= min && parsed <= max)
                {
                    control.SetValueWithoutNotify(parsed);
                    UpdateSteppers(parsed);
                }
                onChanged?.Invoke(value);
            }

            void UpdateSteppers(int value)
            {
                less.interactable = value > min;
                more.interactable = value < max;
            }

            void UpdateFromSlider(int value)
            {
                field.SetTextWithoutNotify(Format(value));
                UpdateSteppers(value);
            }

            void Step(int direction, Action handler)
            {
                int current = Mathf.RoundToInt(control.value);
                if ((direction < 0 && current <= min) || (direction > 0 && current >= max)) return;
                int next = current + direction;
                if (handler == null)
                {
                    control.value = next;
                    return;
                }
                // A step handler is the only model notification for its gesture.
                control.SetValueWithoutNotify(next);
                UpdateFromSlider(next);
                handler();
            }
        }

        // Choices are contiguous. Use firstChoice = 2 for the nine half-steps from 1× to 5×.
        // Read committed weights after validation, which can accept or reject multiple pending edits at once.
        internal void WeightBarGrid(Transform parent, int firstChoice, Func<int, string> label,
            WeightedCount weights, string hint, Func<int, string> text, Action<int, string> onChanged,
            Action<int, string> onEndEdit, out SetupInputField[] inputs, int choiceCount, int columns)
        {
            EnsureSkinAvailable();
            var scale = _weightScales.GetValue(weights, group => new WeightBarScale(group));
            RectTransform row = null;
            var cells = new WeightBarHandle[choiceCount];
            inputs = new SetupInputField[cells.Length];
            bool zh = Skin.IsChinese;
            RectTransform tools = Row(parent);
            Size(tools, 26);
            Text help = SizedLabel(tools, hint, 16, DspTheme.Muted, 26, TextAnchor.MiddleLeft);
            var less = StyledButton(tools, "−", null, 28, 26);
            Text caption = SizedLabel(tools, "", 15, DspTheme.Cyan, 26, TextAnchor.MiddleCenter);
            ControlSize(caption.rectTransform, 26, 84);
            var more = StyledButton(tools, "+", null, 28, 26);
            less.onClick.AddListener(() => ChangeScale(-1));
            more.onClick.AddListener(() => ChangeScale(1));
            for (int index = 0; index < cells.Length; index++)
            {
                if (index % columns == 0)
                {
                    row = Row(parent);
                    var layout = row.GetComponent<HorizontalLayoutGroup>();
                    layout.spacing = 4;
                    layout.childForceExpandWidth = true;
                    Size(row, 120);
                }
                int choice = firstChoice + index;
                string header = label?.Invoke(choice) ?? (choice * 0.5).ToString("0.#", CultureInfo.InvariantCulture) + "×";
                WeightBarHandle cell = MakeWeightCell(row, header, weights.Weight(choice), text?.Invoke(choice), value =>
                {
                    onChanged?.Invoke(choice, value);
                    Refresh();
                }, value =>
                {
                    onEndEdit?.Invoke(choice, value);
                    Refresh();
                }, Refresh);
                cells[index] = cell;
                inputs[index] = cell.Input;
            }
            ChangeScale(0);

            void ChangeScale(int direction)
            {
                scale.Step(direction);
                caption.text = (zh ? "满格 " : "Scale ") + scale.Top.ToString(CultureInfo.InvariantCulture);
                less.interactable = scale.CanDecrease;
                more.interactable = scale.CanIncrease;
                Refresh();
            }

            void Refresh()
            {
                bool overflow = false;
                for (int i = 0; i < cells.Length; i++)
                {
                    WeightBarHandle cell = cells[i];
                    cell.CommittedWeight = Mathf.Clamp(weights.Weight(firstChoice + i), 0, MaxWeight);
                    cell.UpdateBar(scale.Top);
                    overflow |= cell.DisplayWeight > scale.Top;
                }
                help.text = overflow ? (zh ? "橙色柱超过满格，点 + 放大刻度。" : "Orange bars exceed the scale. Press + to expand.") : hint;
                help.color = overflow ? Warning : DspTheme.Muted;
            }
        }

        internal static void ScrollToChild(ScrollRect scroll, RectTransform target)
        {
            if (scroll == null || target == null || !scroll.vertical || scroll.content == null ||
                !target.gameObject.activeInHierarchy || !target.IsChildOf(scroll.content)) return;
            RectTransform viewport = scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)scroll.transform);
            LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);

            Rect view = viewport.rect;
            var corners = new Vector3[4];
            BoundsY(scroll.content, viewport, corners, out float contentBottom, out float contentTop);
            float overflow = contentTop - contentBottom - view.height;
            scroll.StopMovement();
            if (overflow <= 0.01f) return;
            BoundsY(target, viewport, corners, out float bottom, out float top);
            float padding = Mathf.Clamp((view.height - (top - bottom)) * 0.5f, 0, 10);
            float shift = top > view.yMax - padding ? view.yMax - padding - top :
                bottom < view.yMin + padding ? view.yMin + padding - bottom : 0;
            if (top - bottom > view.height) shift = view.yMax - top;
            if (Mathf.Abs(shift) > 0.01f)
                scroll.verticalNormalizedPosition = Mathf.Clamp01((view.yMin - contentBottom - shift) / overflow);
        }

        private static void BoundsY(RectTransform rect, RectTransform space, Vector3[] corners,
            out float bottom, out float top)
        {
            rect.GetWorldCorners(corners);
            bottom = float.PositiveInfinity;
            top = float.NegativeInfinity;
            foreach (Vector3 corner in corners)
            {
                float y = space.InverseTransformPoint(corner).y;
                bottom = Mathf.Min(bottom, y);
                top = Mathf.Max(top, y);
            }
        }

        private enum SurfaceShape { Frame, Chamfered, Pill }

        private DspSkin Skin => _skin ??= new DspSkin(_owner, _labelStyle);

        private void EnsureSkinAvailable()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SetupControls));
        }

        private Image Surface(RectTransform rect, Color fill, Color border, SurfaceShape shape, float pillHeight = 22)
        {
            EnsureSkinAvailable();
            var surface = rect.GetComponent<SetupControlSkinUse>();
            if (surface != null && surface.Owner != this)
                throw new InvalidOperationException("A styled surface already belongs to another controls instance.");
            Image face = rect.GetComponent<Image>();
            if (face == null)
            {
                face = Background(rect, fill);
                face.raycastTarget = false;
            }
            face.color = fill;
            Image rim;
            if (surface == null)
            {
                rim = Decoration(rect, "DSP border", border, ignoreLayout: true);
                Fill(rim.rectTransform);
                surface = rect.gameObject.AddComponent<SetupControlSkinUse>();
            }
            else
            {
                rim = surface.Rim;
                rim.color = border;
            }

            float pixelsPerUnit = shape == SurfaceShape.Pill ? 22f / Mathf.Max(1f, pillHeight) : 1f;
            surface.Configure(this, rim, skin =>
            {
                (face.sprite, rim.sprite) = shape switch
                {
                    SurfaceShape.Pill => (skin.PillSprite, skin.PillBorderSprite),
                    SurfaceShape.Chamfered => (skin.ChamferedFillSprite, skin.ChamferedFrameSprite),
                    _ => (skin.FrameFillSprite, skin.FrameSprite)
                };
                face.type = rim.type = Image.Type.Sliced;
                face.pixelsPerUnitMultiplier = rim.pixelsPerUnitMultiplier = pixelsPerUnit;
            });
            return face;
        }

        internal DspSkin RetainSkin()
        {
            if (_disposed) return null;
            _skinUsers++;
            return Skin;
        }

        internal void ReleaseSkin()
        {
            if (--_skinUsers == 0) DestroySkin();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DestroySkin();
        }

        private void DestroySkin()
        {
            _skin?.Dispose();
            _skin = null;
        }

        private Button SurfaceButton(RectTransform rect, Action pressed, bool primary, bool active, Color accent,
            bool dimmed = false, SurfaceShape shape = SurfaceShape.Chamfered, float pillHeight = 22)
        {
            // Selectable applies its current tint immediately on enable. Configure the new
            // button first so its white tintable sprite never fades in from default white.
            rect.gameObject.SetActive(false);
            Color rim = primary || active
                ? new Color(accent.r, accent.g, accent.b, active ? 0.85f : 0.65f)
                : DspTheme.CardBorder;
            Image face = Surface(rect, Color.white, rim, shape, pillHeight);
            face.raycastTarget = true;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = face;
            button.navigation = NoNavigation;
            Color selected = Color.Lerp(DspTheme.CardSelectedFill, accent, 0.2f);
            ColorBlock colors = button.colors;
            colors.colorMultiplier = 1;
            colors.fadeDuration = 0.08f;
            colors.normalColor = primary || active ? selected : dimmed ? DspTheme.WindowFill : DspTheme.CardFill;
            colors.highlightedColor = primary || active ? Color.Lerp(selected, accent, 0.15f) : DspTheme.CardSelectedFill;
            colors.pressedColor = Color.Lerp(DspTheme.CardSelectedFill, accent, 0.32f);
            colors.selectedColor = colors.highlightedColor;
            colors.disabledColor = new Color(0.040f, 0.080f, 0.114f, 0.77f);
            button.colors = colors;
            if (pressed != null) button.onClick.AddListener(() => pressed());
            rect.gameObject.SetActive(true);
            return button;
        }

        private Text ButtonLabel(Transform parent, string text, Color ink) =>
            FitLabel(Label(parent, text, 16, ink), 16, TextAnchor.MiddleCenter);

        internal Text SizedLabel(Transform parent, string text, int fontSize, Color ink, float height, TextAnchor alignment)
        {
            Text caption = FitLabel(Label(parent, text, fontSize, ink), fontSize, alignment);
            Size(caption.rectTransform, height);
            return caption;
        }

        private static Text FitLabel(Text caption, int fontSize, TextAnchor alignment)
        {
            caption.alignment = alignment;
            caption.resizeTextForBestFit = true;
            caption.resizeTextMinSize = 10;
            caption.resizeTextMaxSize = fontSize;
            return caption;
        }

        private void DetailBlock(Transform parent, string label, string detail)
        {
            bool hasDetail = !string.IsNullOrEmpty(detail);
            RectTransform copy = Column(parent, "Label and hint", 1);
            Size(copy, hasDetail ? 35 : 22);
            SizedLabel(copy, label, 16, DspTheme.Ink, 20, TextAnchor.MiddleLeft);
            if (hasDetail)
                SizedLabel(copy, detail, 13, DspTheme.Muted, 14, TextAnchor.MiddleLeft);
        }

        private void AddStepper(Transform parent, string text, int charLimit, float inputWidth, Action<string> onChanged,
            Action<string> onEndEdit, Action decrement, Action increment, bool canDecrement, bool canIncrement,
            out SetupInputField input, out Button less, out Button more)
        {
            const float buttonWidth = 30;
            less = StyledButton(parent, "−", decrement, buttonWidth, ControlHeight);
            less.interactable = canDecrement && decrement != null;
            input = CreateInput(parent, text, "", charLimit, onChanged, onEndEdit, compact: true);
            ControlSize((RectTransform)input.transform, ControlHeight, inputWidth);
            more = StyledButton(parent, "+", increment, buttonWidth, ControlHeight);
            more.interactable = canIncrement && increment != null;
        }

        private Slider MakeSlider(Transform parent, int min, int max, int value)
        {
            RectTransform root = Node(parent, "DSP slider");
            var layout = root.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = 50;
            layout.preferredWidth = 110;
            layout.flexibleWidth = 1;
            layout.minHeight = layout.preferredHeight = ControlHeight;
            Background(root, Color.clear); // Catch track clicks over the entire slider, including gaps around the handle.
            Image track = Decoration(root, "Slider track", DspTheme.WindowFill);
            CenterTrack(track.rectTransform, 6);
            Frame(track.rectTransform, DspTheme.WindowFill, DspTheme.CardBorder);

            RectTransform fillArea = Node(root, "Fill area");
            CenterTrack(fillArea, 4, 6);
            Image fill = Decoration(fillArea, "Slider level", DspTheme.Cyan);
            Fill(fill.rectTransform);

            RectTransform dragArea = Node(root, "Handle area");
            Fill(dragArea, 6, 0, 6, 0);
            RectTransform handle = Node(dragArea, "Slider handle");
            handle.sizeDelta = new Vector2(12, -10);
            Image thumb = Frame(handle, DspTheme.Cyan, DspTheme.ActiveBorder, chamfered: true);
            var slider = root.gameObject.AddComponent<Slider>();
            slider.targetGraphic = thumb;
            slider.navigation = NoNavigation;
            slider.direction = Slider.Direction.LeftToRight;
            slider.fillRect = fill.rectTransform;
            slider.handleRect = handle;
            slider.minValue = min;
            slider.maxValue = max;
            slider.wholeNumbers = true;
            slider.SetValueWithoutNotify(value);
            slider.interactable = min < max;
            return slider;
        }

        private static void CenterTrack(RectTransform rect, float height, float inset = 0)
        {
            rect.anchorMin = new Vector2(0, 0.5f);
            rect.anchorMax = new Vector2(1, 0.5f);
            rect.offsetMin = new Vector2(inset, -height / 2);
            rect.offsetMax = new Vector2(-inset, height / 2);
        }

        private WeightBarHandle MakeWeightCell(Transform parent, string label, int weight, string text,
            Action<string> changed, Action<string> ended, Action refresh)
        {
            weight = Mathf.Clamp(weight, 0, MaxWeight);
            RectTransform column = Column(parent, "Weight " + label, 3);
            var size = column.gameObject.AddComponent<LayoutElement>();
            size.minWidth = 48;
            size.preferredWidth = 58;
            size.flexibleWidth = 1;
            SizedLabel(column, label, 14, DspTheme.Muted, 16, TextAnchor.MiddleCenter);
            RectTransform track = Node(column, "Weight track");
            Size(track, WeightBarHandle.TrackHeight);
            Frame(track, DspTheme.WindowFill, DspTheme.CardBorder).raycastTarget = true;
            RectTransform interior = Node(track, "Track inset");
            Fill(interior, 2, 0, 2, 0);
            Image level = Decoration(interior, "Weight level", DspTheme.Cyan);
            Fill(level.rectTransform);
            RectTransform cap = Decoration(interior, "Weight cap", DspTheme.Ink).rectTransform;
            Fill(cap);
            Image rim = track.GetComponent<SetupControlSkinUse>().Rim;
            rim.transform.SetAsLastSibling();

            SetupInputField field = CreateInput(column, text ?? weight.ToString(CultureInfo.InvariantCulture), "", 12,
                changed, ended, compact: true);
            Size((RectTransform)field.transform, 28);
            var handle = track.gameObject.AddComponent<WeightBarHandle>();
            handle.Configure(field, level, cap, rim, refresh, ended);
            return handle;
        }

        private static Image Decoration(Transform parent, string name, Color color, bool ignoreLayout = false)
        {
            RectTransform rect = Node(parent, name);
            var image = Background(rect, color);
            image.raycastTarget = false;
            if (ignoreLayout) rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            return image;
        }

        private static void ControlSize(RectTransform rect, float height, float width)
        {
            Size(rect, height, width);
            if (width > 0) rect.GetComponent<LayoutElement>().minWidth = width;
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

    // View state only. Do not change scale on edits or when rebuilding the same draft.
    internal sealed class WeightBarScale
    {
        private static readonly int[] Steps = { 10, 50, 100, 250, 500, WeightedCount.MaximumWeight };
        private int _index = 1;
        internal int Top => Steps[_index];
        internal bool CanDecrease => _index > 0;
        internal bool CanIncrease => _index < Steps.Length - 1;

        internal WeightBarScale(WeightedCount weights)
        {
            if (weights.Weights == null) return;
            foreach (int value in weights.Weights)
                while (CanIncrease && value > Top) _index++;
        }

        internal void Step(int direction) => _index = Math.Max(0, Math.Min(Steps.Length - 1, _index + direction));
    }

    internal sealed class WeightBarHandle : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler,
        IPointerEnterHandler, IPointerExitHandler
    {
        internal const float TrackHeight = 70f;
        internal SetupInputField Input { get; private set; }
        internal int CommittedWeight { get; set; }
        internal int DisplayWeight => _pointerId.HasValue ? _draggedWeight : CommittedWeight;
        private RectTransform _track;
        private Image _level;
        private RectTransform _cap;
        private Image _rim;
        private Action _refresh;
        private Action<string> _ended;
        private int _groupPeak = 1;
        private int _dragPeak;
        private int _draggedWeight;
        private int? _pointerId;
        private bool _hovered;

        internal void Configure(SetupInputField input, Image level, RectTransform cap, Image rim,
            Action refresh, Action<string> ended)
        {
            Input = input;
            _track = (RectTransform)transform;
            _level = level;
            _cap = cap;
            _rim = rim;
            _refresh = refresh;
            _ended = ended;
        }

        internal static int ComputeDraggedWeight(float localY, float trackHeight, int dragPeak, int maxWeight)
        {
            if (localY <= 0f || trackHeight <= 0f) return 0;
            float weight = localY <= trackHeight
                ? (localY / trackHeight) * dragPeak
                : dragPeak + (localY - trackHeight) * Math.Max(0.25f, dragPeak / Math.Max(1f, trackHeight));
            return (int)Math.Round(Math.Min(maxWeight, Math.Max(0f, weight)));
        }

        internal void UpdateBar(int groupPeak)
        {
            _groupPeak = groupPeak;
            int weight = DisplayWeight;
            float fraction = Mathf.Clamp01((float)weight / groupPeak);
            _level.rectTransform.anchorMax = new Vector2(1, fraction);
            _level.rectTransform.offsetMax = new Vector2(0, weight == 0 ? 2 : 0);
            _level.color = weight == 0 ? DspTheme.CardBorder : weight > groupPeak ? SetupControls.Warning : DspTheme.Cyan;
            _cap.anchorMin = new Vector2(0, Math.Max(0f, fraction - 2f / TrackHeight));
            _cap.anchorMax = new Vector2(1, fraction);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || _pointerId.HasValue) return;
            _pointerId = eventData.pointerId;
            _dragPeak = Math.Max(1, _groupPeak);
            _draggedWeight = CommittedWeight;
            eventData.useDragThreshold = false;
            UpdateBorder();
            ApplyPointer(eventData);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_pointerId == eventData.pointerId) ApplyPointer(eventData);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (_pointerId != eventData.pointerId) return;
            ApplyPointer(eventData);
            _pointerId = null;
            UpdateBorder();
            _ended(Input.text); // Shares the numeric field's end-edit callback and group refresh.
        }

        private void ApplyPointer(PointerEventData eventData)
        {
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_track, eventData.position,
                eventData.pressEventCamera, out Vector2 local)) return;
            Rect rect = _track.rect;
            int next = ComputeDraggedWeight(local.y - rect.yMin, rect.height, _dragPeak, WeightedCount.MaximumWeight);
            int previous = _draggedWeight;
            _draggedWeight = next;
            if (!int.TryParse(Input.text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || next != parsed)
                Input.text = next.ToString(CultureInfo.InvariantCulture);
            else if (previous != next)
                _refresh(); // A pending value can match the field while differing from the committed bar.
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _hovered = true;
            UpdateBorder();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _hovered = false;
            UpdateBorder();
        }

        private void UpdateBorder() => _rim.color = _hovered || _pointerId.HasValue ? DspTheme.ActiveBorder : DspTheme.CardBorder;

        private void OnDisable()
        {
            _hovered = false;
            bool interrupted = _pointerId.HasValue;
            _pointerId = null;
            if (_rim != null) UpdateBorder();
            if (interrupted) _refresh();
        }
    }

    /// <summary>Defers native assets until visible and releases them when the last styled surface is destroyed.</summary>
    internal sealed class SetupControlSkinUse : MonoBehaviour
    {
        internal SetupControls Owner { get; private set; }
        internal Image Rim { get; private set; }
        private DspSkin _skin;
        private Action<DspSkin> _apply;

        internal void Configure(SetupControls owner, Image rim, Action<DspSkin> apply)
        {
            Owner = owner;
            Rim = rim;
            _apply = apply;
            if (isActiveAndEnabled) OnEnable();
        }

        private void OnEnable()
        {
            if (_apply == null) return;
            _skin ??= Owner.RetainSkin();
            if (_skin == null) return;
            _apply(_skin);
            _apply = null;
        }

        private void OnDestroy()
        {
            if (_skin != null) Owner.ReleaseSkin();
        }
    }
}
