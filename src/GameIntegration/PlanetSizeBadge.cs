using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    [DefaultExecutionOrder(-10)] // Restore the field before the native InputField.LateUpdate activates it.
    internal sealed class PlanetSizeBadge : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private const float Height = 22f;
        private const float HorizontalPadding = 16f;
        private readonly Vector3[] corners = new Vector3[4];
        private UIPlanetDetail detail;
        private RectTransform header, host, visualRoot, limitedName;
        private Vector2 originalOffsetMax;
        private DspSkin skin;
        private Image face, rim;
        private Text caption;
        private UIButtonTip tip;
        private string tooltipEn, tooltipZh, measuredName;
        private bool layoutPending, lastMenuActive;
        private float lastHeaderWidth;

        internal static void UpdateFor(UIPlanetDetail detail)
        {
            if (detail == null || detail.nameInput == null ||
                !(detail.nameInput.transform.parent is RectTransform header)) return;
            var badge = header.GetComponentInChildren<PlanetSizeBadge>(true);
            if (badge == null)
            {
                if (detail.planet == null) return;
                RectTransform host = SetupControls.Node(header, "Titan Worlds planet size");
                badge = host.gameObject.AddComponent<PlanetSizeBadge>();
                badge.Initialize(detail, header, host);
            }
            badge.Refresh();
        }

        private void Initialize(UIPlanetDetail owner, RectTransform parent, RectTransform rect)
        {
            detail = owner;
            header = parent;
            host = rect;
            host.anchorMin = host.anchorMax = Vector2.zero;
            host.pivot = new Vector2(0f, 0.5f);

            // Only the graphics are hidden during rename. The host continues polling focus.
            visualRoot = SetupControls.Node(host, "Size pill");
            SetupControls.Fill(visualRoot);
            face = visualRoot.gameObject.AddComponent<Image>();
            face.raycastTarget = true;
            RectTransform border = SetupControls.Node(visualRoot, "Border");
            SetupControls.Fill(border);
            rim = border.gameObject.AddComponent<Image>();
            rim.raycastTarget = false;
            skin = new DspSkin(null, detail.nameInput.textComponent);
            face.sprite = skin.PillSprite;
            rim.sprite = skin.PillBorderSprite;
            face.type = rim.type = Image.Type.Sliced;

            RectTransform label = SetupControls.Node(visualRoot, "Multiplier");
            SetupControls.Fill(label);
            caption = label.gameObject.AddComponent<Text>();
            caption.fontSize = 14;
            caption.alignment = TextAnchor.MiddleCenter;
            caption.horizontalOverflow = HorizontalWrapMode.Wrap;
            caption.verticalOverflow = VerticalWrapMode.Truncate;
            caption.truncateWithEllipsis = true;
            caption.supportRichText = false;
            caption.raycastTarget = false;
        }

        private void Refresh()
        {
            PlanetData planet = detail.planet;
            if (planet == null || !PlanetSizeBadgeLayout.TryFormat(planet.realRadius, planet.type == EPlanetType.Gas,
                planet.gasItems, out string label, out tooltipEn, out tooltipZh, out int tier))
            {
                tooltipEn = tooltipZh = null;
                Restore();
                return;
            }
            caption.text = label;
            DspTheme.SizeBadgeTierColors(tier, out Color fill, out Color border, out Color ink);
            face.color = fill;
            rim.color = border;
            caption.color = ink;
            RequestLayout();
            UpdateLayout();
        }

        private void LateUpdate() => UpdateLayout();

        private void UpdateLayout()
        {
            if (tooltipEn == null || detail == null) return;
            InputField input = detail.nameInput;
            if (input == null || Editing(input) || !input.isActiveAndEnabled || !isActiveAndEnabled)
            {
                Restore();
                return;
            }

            // DSP copies the full name to overText in UIInputField.Update, including native icon tags.
            Text name = detail.nameUIInput != null && detail.nameUIInput.overText != null
                ? detail.nameUIInput.overText : input.textComponent;
            Text style = input.textComponent != null ? input.textComponent : detail.typeText;
            if (name == null || style == null)
            {
                Restore();
                return;
            }
            var menu = detail.menuButton != null ? detail.menuButton.transform as RectTransform : null;
            bool menuActive = menu != null && menu.gameObject.activeInHierarchy;
            float headerWidth = header.rect.width;
            if (!layoutPending && measuredName == name.text && lastMenuActive == menuActive &&
                lastHeaderWidth == headerWidth) return;
            measuredName = name.text;
            lastMenuActive = menuActive;
            lastHeaderWidth = headerWidth;
            ApplyLayout(input, name, style, menuActive ? menu : null);
            layoutPending = false;
        }

        private static bool Editing(InputField input) => input.isFocused || input.m_ShouldActivateNextUpdate;

        private void ApplyLayout(InputField input, Text name, Text style, RectTransform activeMenu)
        {
            RestoreNameWidth();
            visualRoot.gameObject.SetActive(true);
            caption.font = style.font;
            caption.layoutLocaleSettings = style.layoutLocaleSettings;
            caption.localeApplyCoef = style.localeApplyCoef;
            caption.useMeshGenerator = style.useMeshGenerator;
            float width = Mathf.Clamp(Mathf.Ceil(caption.preferredWidth) + HorizontalPadding, 32f, 96f);
            Rect nameBox = BoundsInHeader(name.rectTransform);
            float textWidth = name.rectTransform.rect.width;
            float nameWidth = textWidth > 0f ? nameBox.width * Mathf.Clamp01(name.preferredWidth / textWidth) : 0f;
            float y = nameBox.center.y;
            Rect menuBox = activeMenu != null ? BoundsInHeader(activeMenu) : default;
            // The stock base-info menu sits below the name. Only a menu on this row consumes its width.
            bool menuOnRow = activeMenu != null && PlanetSizeBadgeLayout.MenuLimitsRow(y - Height / 2f, y + Height / 2f,
                menuBox.yMin, menuBox.yMax);
            Rect panel = header.rect;
            float left = panel.xMin + PlanetSizeBadgeLayout.EdgePadding;
            PlanetSizeBadgeLayout.ComputePosition(left, panel.xMax, nameBox.xMin, nameWidth, menuBox.xMin,
                menuOnRow, width, out float x, out float maxNameRight, out bool fitsInline);
            if (!fitsInline && maxNameRight <= Mathf.Max(nameBox.xMin, left))
            {
                // No room to display both even after clipping the name.
                Restore();
                return;
            }

            if (!fitsInline)
            {
                var inputRect = (RectTransform)input.transform;
                Vector3 limit = inputRect.InverseTransformPoint(header.TransformPoint(new Vector3(maxNameRight, y)));
                float trim = inputRect.rect.xMax - limit.x;
                if (trim > 0f)
                {
                    limitedName = inputRect;
                    originalOffsetMax = inputRect.offsetMax;
                    inputRect.offsetMax = originalOffsetMax - new Vector2(trim, 0f);
                }
            }
            host.sizeDelta = new Vector2(width, Height);
            host.anchoredPosition = new Vector2(x - panel.xMin, y - panel.yMin);
            if (tip != null) UpdateTip();
        }

        private Rect BoundsInHeader(RectTransform rect)
        {
            rect.GetWorldCorners(corners);
            Vector2 min = header.InverseTransformPoint(corners[0]);
            Vector2 max = min;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector2 point = header.InverseTransformPoint(corners[i]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private void RestoreNameWidth()
        {
            if (limitedName != null) limitedName.offsetMax = originalOffsetMax;
            limitedName = null;
        }

        private void Restore()
        {
            RestoreNameWidth();
            CloseTip();
            if (visualRoot != null && visualRoot.gameObject.activeSelf) visualRoot.gameObject.SetActive(false);
            RequestLayout();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (tip != null || !visualRoot.gameObject.activeInHierarchy || Editing(detail.nameInput) ||
                Configs.builtin == null || Configs.builtin.uiButtonTipPrefab == null) return;
            tip = Instantiate(Configs.builtin.uiButtonTipPrefab, transform);
            tip.titleComp.supportRichText = false;
            tip.subTextComp.supportRichText = false;
            UpdateTip();
        }

        private void UpdateTip()
        {
            bool zh = Localization.CurrentLanguageLCID == 2052;
            // The first starmap tab projects above the name row into the tooltip's width.
            float above = 6f;
            if (detail.baseInfoBtn != null && detail.baseInfoBtn.gameObject.activeInHierarchy)
            {
                var firstTab = (RectTransform)detail.baseInfoBtn.transform;
                above += Mathf.Max(0f, BoundsInHeader(firstTab).yMax - BoundsInHeader(host).yMax);
            }
            string title = limitedName != null ? detail.planet.displayName : null;
            if (string.IsNullOrEmpty(title)) title = zh ? "行星尺寸倍率" : "Planet size multiplier";
            tip.SetTip(false, "{0}", "{0}", 7, new Vector2(host.rect.width, above), 260, transform,
                title, zh ? tooltipZh : tooltipEn);
        }

        public void OnPointerExit(PointerEventData eventData) => CloseTip();

        private void CloseTip()
        {
            if (tip == null) return;
            Destroy(tip.gameObject);
            tip = null;
        }

        private void RequestLayout() => layoutPending = true;
        private void OnRectTransformDimensionsChange() => RequestLayout();

        private void OnEnable()
        {
            Localization.OnLanguageChange += RequestLayout;
            RequestLayout();
        }

        private void OnDisable()
        {
            Localization.OnLanguageChange -= RequestLayout;
            Restore();
        }

        private void OnDestroy()
        {
            Restore();
            skin?.Dispose();
        }
    }
}
