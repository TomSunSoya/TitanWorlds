using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    /// <summary>A setup field whose focus is visible before its value changes.</summary>
    internal sealed class SetupInputField : InputField
    {
        internal static readonly Color IdleFill = new Color(0.105f, 0.185f, 0.235f);
        private static readonly Color EditingFill = new Color(0.13f, 0.29f, 0.36f);
        private Image _focusEdge;

        internal void Prepare(RectTransform rect)
        {
            // The text is assigned after InputField.OnEnable. DSP's mesh
            // generator needs geometry info before the first pointer hit test.
            if (textComponent.useMeshGenerator) textComponent.meshGenerator.EnableGeometryInfo();
            customCaretColor = true;
            caretColor = SetupControls.Accent;
            caretWidth = 2;

            RectTransform edge = SetupControls.Node(rect, "Editing indicator");
            edge.anchorMin = Vector2.zero;
            edge.anchorMax = Vector2.right;
            edge.offsetMin = new Vector2(2, 0);
            edge.offsetMax = new Vector2(-2, 3);
            _focusEdge = SetupControls.Background(edge, SetupControls.Accent);
            _focusEdge.raycastTarget = false;
            onEndEdit.AddListener(_ => ShowFocus(false));
            ShowFocus(false);
        }

        public override void OnSelect(BaseEventData eventData)
        {
            base.OnSelect(eventData);
            if (!IsActive() || !IsInteractable()) return;
            ShowFocus(true);
            if (!isFocused) ActivateInputField();
        }

        public override void OnPointerClick(PointerEventData eventData)
        {
            base.OnPointerClick(eventData);
            if (eventData.button == PointerEventData.InputButton.Left && IsActive() && IsInteractable())
                ShowFocus(true);
        }

        public override void OnDeselect(BaseEventData eventData)
        {
            base.OnDeselect(eventData);
            ShowFocus(false);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            ShowFocus(false);
        }

        private void ShowFocus(bool focused)
        {
            if (targetGraphic != null) targetGraphic.color = focused ? EditingFill : IdleFill;
            if (_focusEdge != null) _focusEdge.enabled = focused;
        }
    }
}
