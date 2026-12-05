using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    internal sealed class MoonOrbitRow : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private const float Gap = 5f;
        private Text label, heading, radius;
        private PlanetData parent;
        private Localizer positionLocalizer;
        private bool layoutPending;
        private Vector2 nativeAnchorMin, nativeSize, nativePosition;
        private HorizontalWrapMode nativeWrap;
        private VerticalWrapMode nativeVerticalWrap;
        private bool nativeEllipsis;
        private string fullRelationship;
        private UIButtonTip tip;

        internal static MoonOrbitRow Create(Text heading, Text period)
        {
            var hit = new GameObject("Titan Worlds moon orbit", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            hit.layer = heading.gameObject.layer;
            var area = (RectTransform)hit.transform;
            area.SetParent(heading.transform, false);
            area.anchorMin = new Vector2(0f, 1f);
            area.anchorMax = Vector2.one;
            area.pivot = new Vector2(0.5f, 1f);
            area.anchoredPosition = Vector2.zero;
            // The native heading rect is 32 high. Its next sibling starts 20 units below it.
            var next = period == null ? null : period.transform.parent as RectTransform;
            float height = next != null && next.parent == heading.transform.parent
                ? heading.rectTransform.anchoredPosition.y - next.anchoredPosition.y : heading.fontSize;
            area.sizeDelta = new Vector2(0f, Mathf.Clamp(height, 1f, heading.rectTransform.rect.height));
            hit.GetComponent<Image>().color = Color.clear;
            return hit.AddComponent<MoonOrbitRow>();
        }

        internal void Show(Text rowHeading, Text relationship, Text radiusValue, PlanetData orbitParent)
        {
            var rect = relationship.rectTransform;
            if (label == null)
            {
                label = relationship;
                nativeAnchorMin = rect.anchorMin;
                nativeSize = rect.sizeDelta;
                nativePosition = rect.anchoredPosition;
                nativeWrap = label.horizontalOverflow;
                nativeVerticalWrap = label.verticalOverflow;
                nativeEllipsis = label.truncateWithEllipsis;
                // The stock annotation's position-only Localizer reapplies the native horizontal
                // offset whenever the info tab reopens. Let it resume on the ordinary row.
                var localizer = label.GetComponent<Localizer>();
                if (localizer != null && localizer.enabled && string.IsNullOrEmpty(localizer.stringKey) &&
                    localizer.posApplyTrans == null && !string.IsNullOrEmpty(localizer.xParamKey))
                {
                    positionLocalizer = localizer;
                    localizer.enabled = false;
                }
            }
            heading = rowHeading;
            radius = radiusValue;
            parent = orbitParent;
            gameObject.SetActive(true);
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            layoutPending = false;
            var rect = label.rectTransform;
            float width = AvailableWidth(heading.rectTransform.rect.width, heading.preferredWidth, radius.preferredWidth,
                out float left, out float right);
            rect.anchorMin = new Vector2(0f, nativeAnchorMin.y);
            rect.offsetMin = new Vector2(left, rect.offsetMin.y);
            rect.offsetMax = new Vector2(-right, rect.offsetMax.y);
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.truncateWithEllipsis = true;

            string prefix = "环绕空格".Translate();
            string name = parent.displayName;
            fullRelationship = prefix + name;
            label.text = fullRelationship;
            if (width <= 0f) label.text = "";
            else if (label.preferredWidth > width)
            {
                string starName = parent.star?.displayName;
                string systemPrefix = string.IsNullOrEmpty(starName) ? null : starName + "星球名连接符".Translate();
                label.text = prefix + CompactName(name, parent.overrideName, systemPrefix);
            }
            if (tip != null) UpdateTip();
        }

        internal static float AvailableWidth(float rowWidth, float headingWidth, float radiusWidth, out float left, out float right)
        {
            right = Mathf.Min(rowWidth, Mathf.Ceil(radiusWidth) + Gap);
            left = Mathf.Min(rowWidth - right, Mathf.Ceil(headingWidth) + Gap);
            return rowWidth - left - right;
        }

        // Use the actual generated suffix, which also covers numeric names in large systems.
        // A player-given name is literal even if it starts with the same star name.
        internal static string CompactName(string name, string customName, string systemPrefix) =>
            string.IsNullOrEmpty(customName) && !string.IsNullOrEmpty(systemPrefix) &&
            name != null && name.Length > systemPrefix.Length && name.StartsWith(systemPrefix, StringComparison.Ordinal)
                ? name.Substring(systemPrefix.Length) : name;

        internal void Restore()
        {
            if (label == null) return;
            var rect = label.rectTransform;
            rect.anchorMin = nativeAnchorMin;
            rect.sizeDelta = nativeSize;
            rect.anchoredPosition = nativePosition;
            label.horizontalOverflow = nativeWrap;
            label.verticalOverflow = nativeVerticalWrap;
            label.truncateWithEllipsis = nativeEllipsis;
            if (positionLocalizer != null) positionLocalizer.enabled = true;
            positionLocalizer = null;
            label = heading = radius = null;
            parent = null;
            fullRelationship = null;
            gameObject.SetActive(false);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (label == null || tip != null) return;
            tip = Instantiate(Configs.builtin.uiButtonTipPrefab, transform);
            tip.subTextComp.supportRichText = false;
            UpdateTip();
        }

        private void UpdateTip() =>
            tip.SetTip(false, "轨道半径", "{0}", 4, new Vector2(-6f, 0f), 240, transform, "", fullRelationship);

        public void OnPointerExit(PointerEventData eventData) => CloseTip();
        private void OnEnable()
        {
            Localization.OnLanguageChange += RequestLayout;
            RequestLayout();
        }

        private void OnDisable()
        {
            Localization.OnLanguageChange -= RequestLayout;
            CloseTip();
        }

        private void RequestLayout() => layoutPending = true;
        private void OnRectTransformDimensionsChange() => RequestLayout();
        private void LateUpdate()
        {
            if (layoutPending && label != null) ApplyLayout();
        }

        private void CloseTip()
        {
            if (tip == null) return;
            Destroy(tip.gameObject);
            tip = null;
        }
    }
}
