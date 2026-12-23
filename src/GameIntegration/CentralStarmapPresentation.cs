using System;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Opens only native host details and lists its visual members without creating map targets.</summary>
    internal static class CentralStarmapPresentation
    {
        private static MemberCard _map;
        private static MemberCard _detail;

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(CentralStarmapPresentation);
            Patch(typeof(UIStarmap), "_OnLateUpdate", nameof(RefreshMap));
            Patch(typeof(UIStarmap), "_OnClose", nameof(HideMap));
            Patch(typeof(UIStarDetail), "_OnUpdate", nameof(RefreshDetail));
            Patch(typeof(UIStarDetail), "_OnClose", nameof(HideDetail));
            return 4;

            void Patch(Type type, string name, string postfix) =>
                harmony.Patch(PatchHelpers.DeclaredMethod(type, name, Type.EmptyTypes),
                    postfix: PatchHelpers.Hook(patch, postfix));
        }

        internal static void DisposeAll()
        {
            _map?.Dispose();
            _detail?.Dispose();
            _map = null;
            _detail = null;
        }

        private static void RefreshMap(UIStarmap __instance)
        {
            StarData star = __instance.focusStar?.star ?? __instance.viewStarSystem ?? __instance.viewStar ?? GameMain.localStar;
            if (!__instance.active || __instance.routeSelectMode != 0 ||
                !TryGetSystem(star, out CentralMultiStarSystem system))
            {
                HideMap();
                return;
            }

            Text style = UIRoot.instance?.uiGame?.starDetail?.typeText;
            if (style == null || __instance.screenCanvas == null) return;
            Show(ref _map, __instance.screenCanvas.transform, style, system, inStarDetails: false);
        }

        private static void RefreshDetail(UIStarDetail __instance)
        {
            if (!__instance.active || __instance.baseInfoBtn?.highlighted != true ||
                !TryGetSystem(__instance.star, out CentralMultiStarSystem system))
            {
                HideDetail();
                return;
            }

            if (__instance.typeText == null || __instance.rectTrans == null) return;
            Show(ref _detail, __instance.rectTrans, __instance.typeText, system, inStarDetails: true);
        }

        private static bool TryGetSystem(StarData star, out CentralMultiStarSystem system)
        {
            system = null;
            return star != null && ReferenceEquals(star.galaxy, GameMain.data?.galaxy) &&
                CentralMultiStarRuntime.TryGet(star, out system) && !system.TakenOver;
        }

        private static void Show(ref MemberCard card, Transform parent, Text style, CentralMultiStarSystem system, bool inStarDetails)
        {
            if (card == null || !card.IsUnder(parent))
            {
                card?.Dispose();
                card = new MemberCard(parent, style, inStarDetails);
            }
            card.Show(system);
        }

        private static void HideMap() => _map?.Hide();
        private static void HideDetail() => _detail?.Hide();

        private sealed class MemberCard
        {
            private const float RowMinimumHeight = 23f;
            private const float TextPadding = 4f;
            private const float CardPadding = 7f;
            private readonly RectTransform _root;
            private readonly Text[] _rows;
            private readonly bool _inStarDetails;
            private CentralMultiStarSystem _system;
            private string _name;
            private int _language;

            internal MemberCard(Transform parent, Text style, bool inStarDetails)
            {
                _inStarDetails = inStarDetails;
                _root = SetupControls.Node(parent, inStarDetails ? "Titan Worlds central members detail" : "Titan Worlds central members");
                if (inStarDetails)
                {
                    _root.anchorMin = _root.anchorMax = new Vector2(0, 1);
                    _root.pivot = new Vector2(1, 1);
                    _root.anchoredPosition = new Vector2(-8, -6);
                    _root.sizeDelta = new Vector2(338, 0);
                }
                else
                {
                    _root.anchorMin = _root.anchorMax = new Vector2(0.5f, 1f);
                    _root.pivot = new Vector2(0.5f, 1f);
                    _root.anchoredPosition = new Vector2(0, -18);
                    _root.sizeDelta = new Vector2(492, 0);
                }
                SetupControls.Background(_root, SetupControls.Panel).raycastTarget = false;
                _rows = new Text[inStarDetails ? 6 : 2];
                var controls = new SetupControls(style);
                for (int i = 0; i < _rows.Length; i++)
                {
                    Text row = _rows[i] = controls.Label(_root, "", i == 0 ? 16 : 15,
                        i == 0 ? SetupControls.Accent : SetupControls.Muted);
                    // The native localized font can exceed a 23-unit row at
                    // size 16. The single-line title must not lose its glyphs.
                    if (i == 0) row.verticalOverflow = VerticalWrapMode.Overflow;
                    row.alignment = inStarDetails ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
                    RectTransform rect = row.rectTransform;
                    rect.anchorMin = new Vector2(0, 1);
                    rect.anchorMax = Vector2.one;
                    rect.offsetMin = new Vector2(10, -CardPadding - (i + 1) * RowMinimumHeight);
                    rect.offsetMax = new Vector2(-10, -CardPadding - i * RowMinimumHeight);
                }
            }

            internal bool IsUnder(Transform parent) => _root != null && _root.parent == parent;

            internal void Show(CentralMultiStarSystem system)
            {
                if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);
                string name = system.Host.displayName;
                int language = Localization.CurrentLanguageLCID;
                if (ReferenceEquals(_system, system) && _name == name && _language == language) return;
                _system = system;
                _name = name;
                _language = language;

                bool chinese = language == 2052;
                int count = system.VisualMembers.Length;
                _rows[0].text = chinese ? $"中心 {count} 星" : $"Central system · {count} stars";
                int shownRows = _inStarDetails ? count + 2 : 2;
                if (_inStarDetails)
                {
                    for (int i = 0; i < count; i++)
                    {
                        StarData star = system.VisualMembers[i];
                        _rows[i + 1].text = $"{name} {(char)('A' + i)} · {star.typeString}  {star.mass:0.00} M";
                    }
                    _rows[count + 1].text = (chinese ? "合计光度 " : "Total luminosity ") + system.Contract.TotalLuminosity.ToString("0.000") + " L";
                }
                else
                {
                    var summary = new StringBuilder(96);
                    for (int i = 0; i < count; i++)
                    {
                        if (i > 0) summary.Append("   ·   ");
                        summary.Append((char)('A' + i)).Append(' ').Append(system.VisualMembers[i].typeString);
                    }
                    _rows[1].text = summary.ToString();
                }
                FitRows(shownRows);
            }

            private void FitRows(int shownRows)
            {
                float depth = CardPadding;
                for (int i = 0; i < _rows.Length; i++)
                {
                    Text row = _rows[i];
                    bool shown = i < shownRows;
                    row.gameObject.SetActive(shown);
                    if (!shown) continue;

                    float height = Mathf.Max(RowMinimumHeight, Mathf.Ceil(row.preferredHeight) + TextPadding);
                    row.rectTransform.offsetMax = new Vector2(-10, -depth);
                    depth += height;
                    row.rectTransform.offsetMin = new Vector2(10, -depth);
                }
                _root.sizeDelta = new Vector2(_root.sizeDelta.x, depth + CardPadding);
            }

            internal void Hide()
            {
                if (_root != null && _root.gameObject.activeSelf) _root.gameObject.SetActive(false);
            }

            internal void Dispose()
            {
                if (_root != null) UnityEngine.Object.Destroy(_root.gameObject);
            }
        }
    }
}
