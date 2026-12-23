using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Shows the central-system member list and syncs the right-side physical metrics
    /// of UIStarDetail to whichever member star is currently selected or viewed.
    /// </summary>
    internal static class CentralStarmapPresentation
    {
        private sealed class DetailMetricState
        {
            internal CentralMultiStarSystem System;
            internal int MemberIndex = -2;
            internal int Language;
        }

        private static readonly Dictionary<UIStarDetail, DetailMetricState> DetailStates =
            new Dictionary<UIStarDetail, DetailMetricState>();
        private static MemberCard _map;
        private static MemberCard _detail;

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(CentralStarmapPresentation);
            Patch(typeof(UIStarmap), "_OnLateUpdate", nameof(RefreshMap));
            Patch(typeof(UIStarmap), "_OnClose", nameof(HideMap));
            Patch(typeof(UIStarDetail), "OnStarDataSet", nameof(RefreshDetailMetrics));
            Patch(typeof(UIStarDetail), "_OnUpdate", nameof(RefreshDetail));
            Patch(typeof(UIStarDetail), "_OnClose", nameof(HideDetail));
            return 5;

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
            DetailStates.Clear();
        }

        internal static string FormatMemberType(StarData star, int memberIndex) =>
            star == null ? "" : memberIndex >= 0 ? $"{(char)('A' + memberIndex)} · {star.typeString}" : star.typeString;

        internal static string FormatAge(StarData star)
        {
            if (star == null) return "";
            return Localization.isKMG
                ? (star.age * star.lifetime).ToString("#,##0 ") + Localization.Translate("百万亿年")
                : (star.age * star.lifetime * 0.01f).ToString("#,##0.00 ") + Localization.Translate("百万亿年");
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
            int selected = CentralStarmapMembers.TryGetActiveMember(star, out _, out int idx) ? idx : -1;
            Show(ref _map, __instance.screenCanvas.transform, style, system, selected, inStarDetails: false);
        }

        private static void RefreshDetailMetrics(UIStarDetail __instance)
        {
            if (__instance == null) return;
            if (!TryGetSystem(__instance.star, out CentralMultiStarSystem system))
            {
                DetailStates.Remove(__instance);
                return;
            }
            int selected = CentralStarmapMembers.TryGetActiveMember(__instance.star, out _, out int idx) ? idx : -1;
            SyncDetailMetrics(__instance, system, selected, force: true);
        }

        private static void RefreshDetail(UIStarDetail __instance)
        {
            if (__instance == null || !__instance.active || !TryGetSystem(__instance.star, out CentralMultiStarSystem system))
            {
                HideDetail(__instance);
                return;
            }

            int selected = CentralStarmapMembers.TryGetActiveMember(__instance.star, out _, out int idx) ? idx : -1;
            SyncDetailMetrics(__instance, system, selected, force: false);

            if (__instance.baseInfoBtn?.highlighted != true)
            {
                _detail?.Hide();
                return;
            }
            if (__instance.typeText == null || __instance.rectTrans == null) return;
            Show(ref _detail, __instance.rectTrans, __instance.typeText, system, selected, inStarDetails: true);
        }

        private static void SyncDetailMetrics(UIStarDetail detail, CentralMultiStarSystem system, int memberIndex, bool force)
        {
            int language = Localization.CurrentLanguageLCID;
            if (!DetailStates.TryGetValue(detail, out DetailMetricState state))
            {
                state = new DetailMetricState();
                DetailStates.Add(detail, state);
            }
            if (!force && ReferenceEquals(state.System, system) &&
                state.MemberIndex == memberIndex && state.Language == language)
                return;

            state.System = system;
            state.MemberIndex = memberIndex;
            state.Language = language;

            StarData shown = memberIndex >= 0 && memberIndex < system.VisualMembers.Length
                ? system.VisualMembers[memberIndex]
                : system.Host;
            ApplyStarMetrics(detail, shown, memberIndex);
        }

        private static void ApplyStarMetrics(UIStarDetail detail, StarData star, int memberIndex)
        {
            // Keep nameInput bound to the host so renaming never leaks a member suffix.
            if (detail.typeText != null) detail.typeText.text = FormatMemberType(star, memberIndex);
            if (detail.massValueText != null) detail.massValueText.text = star.mass.ToString("0.000") + " M    ";
            if (detail.spectrValueText != null) detail.spectrValueText.text = star.spectr.ToString();
            if (detail.radiusValueText != null) detail.radiusValueText.text = star.radius.ToString("0.00") + " R    ";
            if (detail.luminoValueText != null) detail.luminoValueText.text = ((double)star.dysonLumino).ToString("0.000") + " L    ";
            if (detail.temperatureValueText != null) detail.temperatureValueText.text = star.temperature.ToString("#,##0") + " K";
            if (detail.ageValueText != null) detail.ageValueText.text = FormatAge(star);
        }

        private static bool TryGetSystem(StarData star, out CentralMultiStarSystem system)
        {
            system = null;
            return star != null && ReferenceEquals(star.galaxy, GameMain.data?.galaxy) &&
                CentralMultiStarRuntime.TryGet(star, out system) && !system.TakenOver;
        }

        private static void Show(ref MemberCard card, Transform parent, Text style, CentralMultiStarSystem system,
            int selectedMember, bool inStarDetails)
        {
            if (card == null || !card.IsUnder(parent))
            {
                card?.Dispose();
                card = new MemberCard(parent, style, inStarDetails);
            }
            card.Show(system, selectedMember);
        }

        private static void HideMap() => _map?.Hide();

        private static void HideDetail(UIStarDetail __instance)
        {
            if (__instance != null) DetailStates.Remove(__instance);
            _detail?.Hide();
        }

        private sealed class MemberRowClickHandler : MonoBehaviour, IPointerClickHandler
        {
            internal MemberCard Owner;
            internal int MemberIndex;

            public void OnPointerClick(PointerEventData eventData)
            {
                if (eventData.button != PointerEventData.InputButton.Left || Owner == null) return;
                Owner.HandleRowClick(MemberIndex, eventData.clickCount >= 2);
            }
        }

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
            private int _selectedMember = -2;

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
                    if (inStarDetails && i >= 1 && i <= 4)
                    {
                        row.raycastTarget = true;
                        var handler = row.gameObject.AddComponent<MemberRowClickHandler>();
                        handler.Owner = this;
                        handler.MemberIndex = i - 1;
                    }
                }
            }

            internal bool IsUnder(Transform parent) => _root != null && _root.parent == parent;

            internal void HandleRowClick(int memberIndex, bool focusCamera)
            {
                if (_system != null && memberIndex >= 0 && memberIndex < _system.VisualMembers.Length)
                    CentralStarmapMembers.SelectMemberFromCard(_system, memberIndex, focusCamera);
            }

            internal void Show(CentralMultiStarSystem system, int selectedMember)
            {
                if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);
                string name = system.Host.displayName;
                int language = Localization.CurrentLanguageLCID;
                if (ReferenceEquals(_system, system) && _name == name && _language == language && _selectedMember == selectedMember)
                    return;
                _system = system;
                _name = name;
                _language = language;
                _selectedMember = selectedMember;

                bool chinese = language == 2052;
                int count = system.VisualMembers.Length;
                _rows[0].text = chinese ? $"中心 {count} 星" : $"Central system · {count} stars";
                int shownRows = _inStarDetails ? count + 2 : 2;
                if (_inStarDetails)
                {
                    for (int i = 0; i < count; i++)
                    {
                        StarData star = system.VisualMembers[i];
                        bool active = i == selectedMember;
                        _rows[i + 1].color = active ? SetupControls.Accent : SetupControls.Muted;
                        _rows[i + 1].text = $"{(active ? "▶ " : "")}{name} {(char)('A' + i)} · {star.typeString}  {star.mass:0.00} M";
                    }
                    _rows[count + 1].color = SetupControls.Muted;
                    _rows[count + 1].text = (chinese ? "合计光度 " : "Total luminosity ") + system.Contract.TotalLuminosity.ToString("0.000") + " L";
                }
                else
                {
                    var summary = new StringBuilder(96);
                    for (int i = 0; i < count; i++)
                    {
                        if (i > 0) summary.Append("   ·   ");
                        if (i == selectedMember) summary.Append("▶ ");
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
