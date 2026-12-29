using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    /// <summary>A setup field whose focus is visible before its value changes.</summary>
    internal sealed class SetupInputField : InputField
    {
        internal static readonly Color IdleFill = new Color(0.069f, 0.130f, 0.173f);
        private static readonly Color EditingFill = new Color(0.089f, 0.212f, 0.281f);
        private SetupInputRim _focusEdge;
        private bool _designer;

        internal void UseDesignerPalette()
        {
            _designer = true;
            caretColor = DesignerInk.Amber;
            textComponent.color = DesignerInk.Text;
            placeholder.color = DesignerInk.Dim;
            selectionColor = DesignerInk.Selection;
            ShowFocus(isFocused);
        }

        internal void Prepare(RectTransform rect)
        {
            // The text is assigned after InputField.OnEnable. DSP's mesh
            // generator needs geometry info before the first pointer hit test.
            if (textComponent.useMeshGenerator) textComponent.meshGenerator.EnableGeometryInfo();
            customCaretColor = true;
            caretColor = DspTheme.Cyan;
            caretWidth = 2;

            RectTransform edge = SetupControls.Node(rect, "Input rim");
            SetupControls.Fill(edge);
            _focusEdge = edge.gameObject.AddComponent<SetupInputRim>();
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
            if (_designer)
            {
                if (targetGraphic != null) targetGraphic.color = focused ? DesignerInk.Control : DesignerInk.Recess;
                if (_focusEdge != null) _focusEdge.color = focused ? DesignerInk.Amber : DesignerInk.Edge;
                return;
            }
            if (targetGraphic != null) targetGraphic.color = focused ? EditingFill : IdleFill;
            if (_focusEdge != null) _focusEdge.color = focused ? DspTheme.ActiveBorder : DspTheme.CardBorder;
        }
    }

    /// <summary>A sprite-free one-unit rim, including on legacy fields that do not need a skin.</summary>
    internal sealed class SetupInputRim : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect rect = GetPixelAdjustedRect();
            float thickness = Mathf.Min(1f, 0.5f * Mathf.Min(rect.width, rect.height));
            if (thickness <= 0) return;

            Color32 tint = color;
            Strip(rect.xMin, rect.yMin, rect.xMax, rect.yMin + thickness);
            Strip(rect.xMin, rect.yMax - thickness, rect.xMax, rect.yMax);
            Strip(rect.xMin, rect.yMin + thickness, rect.xMin + thickness, rect.yMax - thickness);
            Strip(rect.xMax - thickness, rect.yMin + thickness, rect.xMax, rect.yMax - thickness);

            void Strip(float left, float bottom, float right, float top)
            {
                if (left >= right || bottom >= top) return;
                int first = mesh.currentVertCount;
                mesh.AddVert(new Vector2(left, bottom), tint, Vector2.zero);
                mesh.AddVert(new Vector2(left, top), tint, Vector2.zero);
                mesh.AddVert(new Vector2(right, top), tint, Vector2.zero);
                mesh.AddVert(new Vector2(right, bottom), tint, Vector2.zero);
                mesh.AddTriangle(first, first + 1, first + 2);
                mesh.AddTriangle(first, first + 2, first + 3);
            }
        }
    }
}
