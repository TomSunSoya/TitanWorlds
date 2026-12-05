using System;
using System.Collections.Generic;
using HarmonyLib;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Lets the player identify and select every physical host in the starting hierarchy.</summary>
    internal static class MasterStarmapRoster
    {
        private static readonly Dictionary<UIStarmap, Roster> Rosters = new Dictionary<UIStarmap, Roster>();

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(MasterStarmapRoster);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "_OnLateUpdate", Type.EmptyTypes),
                postfix: PatchHelpers.Hook(patch, nameof(Refresh)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "_OnClose", Type.EmptyTypes),
                postfix: PatchHelpers.Hook(patch, nameof(Close)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "_OnFree", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(Release)));
            return 3;
        }

        internal static void DisposeAll()
        {
            foreach (Roster roster in Rosters.Values) roster.Dispose();
            Rosters.Clear();
        }

        private static void Refresh(UIStarmap __instance)
        {
            StarData host = __instance.focusStar?.star ?? __instance.viewStarSystem ?? __instance.viewStar ?? GameMain.localStar;
            if (!__instance.active || __instance.routeSelectMode != 0 ||
                !TryGetRoster(host, GameMain.data?.galaxy, out int count))
            {
                Close(__instance);
                return;
            }
            Text style = UIRoot.instance?.uiGame?.starDetail?.typeText;
            if (style == null || __instance.screenCanvas == null) return;
            if (!Rosters.TryGetValue(__instance, out Roster roster))
            {
                roster = new Roster(__instance, style);
                Rosters.Add(__instance, roster);
            }
            roster.Show(host, count);
        }

        private static void Close(UIStarmap __instance)
        {
            if (Rosters.TryGetValue(__instance, out Roster roster)) roster.Hide();
        }

        private static void Release(UIStarmap __instance)
        {
            if (!Rosters.TryGetValue(__instance, out Roster roster)) return;
            Rosters.Remove(__instance);
            roster.Dispose();
        }

        internal static bool TryGetRoster(StarData host, GalaxyData activeGalaxy, out int count)
        {
            if (activeGalaxy != null && host != null && ReferenceEquals(host.galaxy, activeGalaxy) &&
                MasterGalaxyAdapter.TryGetMemberCount(activeGalaxy, out count) &&
                (uint)host.index < (uint)count && ReferenceEquals(activeGalaxy.stars[host.index], host))
                return true;
            count = 0;
            return false;
        }

        private sealed class Roster
        {
            private readonly UIStarmap _map;
            private readonly RectTransform _root;
            private readonly Text _title;
            private readonly Button[] _buttons = new Button[4];
            private readonly Text[] _labels = new Text[4];
            private readonly string[] _displayNames = new string[4];
            private GalaxyData _galaxy;
            private int _selectedIndex = -1;
            private int _language;

            internal Roster(UIStarmap map, Text style)
            {
                _map = map;
                _root = SetupControls.Node(map.screenCanvas.transform, "Titan Worlds starting-system hosts");
                _root.anchorMin = _root.anchorMax = new Vector2(0.5f, 1f);
                _root.pivot = new Vector2(0.5f, 1f);
                _root.anchoredPosition = new Vector2(0f, -18f);
                _root.sizeDelta = new Vector2(474f, 67f);
                SetupControls.Background(_root, SetupControls.Panel).raycastTarget = false;

                var controls = new SetupControls(style);
                RectTransform content = SetupControls.Column(_root, "Hosts", 3);
                SetupControls.Fill(content, 8, 6, 8, 5);
                _title = controls.Label(content, "", 16, SetupControls.Accent);
                _title.alignment = TextAnchor.MiddleCenter;
                // The native localized font can be taller than this single-line row.
                _title.verticalOverflow = VerticalWrapMode.Overflow;
                SetupControls.Size(_title.rectTransform, 18);
                RectTransform buttons = SetupControls.Row(content);
                for (int i = 0; i < _buttons.Length; i++)
                {
                    int index = i;
                    _buttons[i] = controls.Button(buttons, "", () => Select(index), 108);
                    _labels[i] = _buttons[i].GetComponentInChildren<Text>(includeInactive: true);
                }
            }

            internal void Show(StarData host, int count)
            {
                // The native star detail can rename a member without moving focus.
                for (int i = 0; i < count; i++)
                {
                    string name = host.galaxy.stars[i].displayName ?? string.Empty;
                    if (_displayNames[i] == name) continue;
                    _displayNames[i] = name;
                    _labels[i].text = (char)('A' + i) + " · " + name;
                }
                int language = Localization.CurrentLanguageLCID;
                if (ReferenceEquals(_galaxy, host.galaxy) && _selectedIndex == host.index && _language == language &&
                    _root.gameObject.activeSelf) return;
                _galaxy = host.galaxy;
                _language = language;
                _root.gameObject.SetActive(true);
                string title = language == 2052
                    ? "出生星系 · " + count + " 颗恒星"
                    : "Starting system · " + count + " stars";
                if (_title.text != title) _title.text = title;
                for (int i = 0; i < _buttons.Length; i++)
                {
                    bool present = i < count;
                    _buttons[i].gameObject.SetActive(present);
                    if (!present) continue;
                    SetupControls.Choice(_buttons[i], i == host.index);
                    _buttons[i].interactable = true;
                }
                _selectedIndex = host.index;
            }

            internal void Hide()
            {
                if (_root != null) _root.gameObject.SetActive(false);
                _selectedIndex = -1;
            }

            internal void Dispose()
            {
                foreach (Button button in _buttons)
                    if (button != null) button.onClick.RemoveAllListeners();
                Hide();
                _galaxy = null;
                if (_root != null) UnityEngine.Object.Destroy(_root.gameObject);
            }

            private void Select(int index)
            {
                UIStarmapStar[] entries = _map.starUIs;
                if (!_map.active || _map.routeSelectMode != 0 || entries == null || (uint)index >= (uint)entries.Length) return;
                UIStarmapStar entry = entries[index];
                // A repeat roster click should keep selection. Native double-click
                // navigation remains available on the original starmap star.
                if (entry != null && entry != _map.focusStar && TryGetRoster(entry.star, _galaxy, out _)) _map.OnStarClick(entry);
            }
        }
    }
}
