using System.Collections.Generic;
using HarmonyLib;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    internal struct StarmapBadgeLayout
    {
        private int lastId, lastLanguage;
        private string lastText;
        private object lastFont;
        private bool lastBubbleActive;

        internal bool Changed(int id, string text, bool bubbleActive, object font, int language)
        {
            if (id == lastId && lastText == text && lastBubbleActive == bubbleActive &&
                ReferenceEquals(lastFont, font) && lastLanguage == language) return false;
            lastId = id;
            lastText = text;
            lastBubbleActive = bubbleActive;
            lastFont = font;
            lastLanguage = language;
            return true;
        }

        internal void Reset() => this = default;
        internal static float Offset(float preferredWidth, bool bubbleActive) =>
            preferredWidth + 6f + (bubbleActive ? 24f : 0f);
        internal static string StarLabel(int count, bool hasGlyph, bool chinese) =>
            count + (hasGlyph ? "★" : chinese ? "星" : "S");
    }

    internal static class StarmapBadgePatches
    {
        private static readonly Dictionary<UIStarmap, MapBadges> Maps = new Dictionary<UIStarmap, MapBadges>();

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(StarmapBadgePatches);
            PatchHelpers.Postfix(harmony, typeof(UIStarmapPlanet), "_OnInit", patch, nameof(UpdatePlanet));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapPlanet), "_OnLateUpdate", patch, nameof(UpdatePlanet));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapPlanet), "_OnFree", patch, nameof(ResetPlanet));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapStar), "_OnInit", patch, nameof(UpdateStar));
            var updateStar = PatchHelpers.Hook(patch, nameof(UpdateStar));
            updateStar.priority = Priority.Last; // Measure the text after other mods have edited the label.
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmapStar), "_OnLateUpdate"), postfix: updateStar);
            PatchHelpers.Postfix(harmony, typeof(UIStarmapStar), "_OnClose", patch, nameof(ResetStar));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapStar), "_OnFree", patch, nameof(ResetStar));
            PatchHelpers.Postfix(harmony, typeof(UIStarmap), "_OnFree", patch, nameof(Release));
            PatchHelpers.Postfix(harmony, typeof(UIStarmap), "_OnDestroy", patch, nameof(Release));
            return 9;
        }

        private static MapBadges For(UIStarmap map)
        {
            if (!Maps.TryGetValue(map, out MapBadges badges))
            {
                badges = new MapBadges(map);
                Maps.Add(map, badges);
            }
            return badges;
        }

        internal static DspSkin SkinFor(UIStarmap map) => For(map).Skin;

        private static void UpdatePlanet(UIStarmapPlanet __instance)
        {
            PlanetData planet = __instance.planet;
            Text name = __instance.nameText;
            if (planet == null || name == null || __instance.starmap == null) return;
            MapBadges map = For(__instance.starmap);
            Pill pill = map.For(name);
            bool bubble = __instance.bubbleBtn != null && __instance.bubbleBtn.gameObject.activeSelf;
            if (!pill.Layout.Changed(planet.id, name.text, bubble, name.font, Localization.CurrentLanguageLCID)) return;
            if (!PlanetSizeBadgeLayout.TryFormat(planet.realRadius, planet.type == EPlanetType.Gas,
                planet.gasItems, out string label, out _, out _, out int tier))
            {
                pill.Hide();
                return;
            }
            DspTheme.SizeBadgeTierColors(tier, out Color fill, out Color border, out Color ink);
            pill.Show(map.Skin, name, bubble, label, fill, border, ink);
        }

        private static void UpdateStar(UIStarmapStar __instance)
        {
            StarData star = __instance.star;
            Text name = __instance.nameText;
            if (star == null || name == null || __instance.starmap == null) return;
            MapBadges map = For(__instance.starmap);
            Pill pill = map.For(name);
            bool bubble = __instance.bubbleBtn != null && __instance.bubbleBtn.gameObject.activeSelf;
            int language = Localization.CurrentLanguageLCID;
            if (!pill.Layout.Changed(star.id, name.text, bubble, name.font, language)) return;
            int count = StarmapFinderDataSource.GetMembers(star, out _);
            if (count < 2)
            {
                pill.Hide();
                return;
            }
            string label = StarmapBadgeLayout.StarLabel(count, name.font != null && name.font.HasCharacter('★'),
                language == 2052);
            pill.Show(map.Skin, name, bubble, label, new Color32(77, 52, 24, 248),
                new Color32(234, 180, 86, 255), new Color32(255, 226, 165, 255));
        }

        private static void ResetPlanet(UIStarmapPlanet __instance) => Reset(__instance.starmap, __instance.nameText);
        private static void ResetStar(UIStarmapStar __instance) => Reset(__instance.starmap, __instance.nameText);
        private static void Reset(UIStarmap map, Text name)
        {
            if (map != null && name != null && Maps.TryGetValue(map, out MapBadges badges) &&
                badges.Pills.TryGetValue(name, out Pill pill))
            {
                pill.Hide();
                pill.Layout.Reset();
            }
        }

        private static void Release(UIStarmap __instance)
        {
            if (!Maps.TryGetValue(__instance, out MapBadges badges)) return;
            Maps.Remove(__instance);
            badges.Dispose();
        }

        internal static void DisposeAll()
        {
            foreach (MapBadges badges in Maps.Values) badges.Dispose();
            Maps.Clear();
        }

        private sealed class MapBadges
        {
            internal readonly Dictionary<Text, Pill> Pills = new Dictionary<Text, Pill>();
            internal readonly DspSkin Skin;

            internal MapBadges(UIStarmap map) =>
                Skin = new DspSkin(null, map.starUIPrefab != null ? map.starUIPrefab.nameText : map.playerNameText);

            internal Pill For(Text name)
            {
                if (!Pills.TryGetValue(name, out Pill pill)) Pills.Add(name, pill = new Pill());
                return pill;
            }

            internal void Dispose()
            {
                foreach (Pill pill in Pills.Values) pill.Dispose();
                Pills.Clear();
                Skin.Dispose();
            }
        }

        private sealed class Pill
        {
            internal StarmapBadgeLayout Layout;
            private RectTransform root;
            private Image face, rim;
            private Text caption;

            internal void Show(DspSkin skin, Text name, bool bubble, string label, Color fill, Color border, Color ink)
            {
                if (root == null)
                {
                    root = SetupControls.Node(name.transform, "Titan Worlds starmap badge");
                    root.anchorMin = root.anchorMax = root.pivot = new Vector2(0f, 0.5f);
                    face = root.gameObject.AddComponent<Image>();
                    face.sprite = skin.PillSprite;
                    RectTransform edge = SetupControls.Node(root, "Border");
                    SetupControls.Fill(edge);
                    rim = edge.gameObject.AddComponent<Image>();
                    rim.sprite = skin.PillBorderSprite;
                    face.type = rim.type = Image.Type.Sliced;
                    face.raycastTarget = rim.raycastTarget = false;
                    RectTransform text = SetupControls.Node(root, "Caption");
                    SetupControls.Fill(text);
                    caption = text.gameObject.AddComponent<Text>();
                    caption.fontSize = 12;
                    caption.alignment = TextAnchor.MiddleCenter;
                    caption.horizontalOverflow = HorizontalWrapMode.Overflow;
                    caption.verticalOverflow = VerticalWrapMode.Overflow;
                    caption.raycastTarget = caption.supportRichText = false;
                }
                caption.font = name.font;
                caption.layoutLocaleSettings = name.layoutLocaleSettings;
                caption.localeApplyCoef = name.localeApplyCoef;
                caption.useMeshGenerator = name.useMeshGenerator;
                caption.text = label;
                caption.color = ink;
                face.color = fill;
                rim.color = border;
                root.sizeDelta = new Vector2(Mathf.Max(27f, Mathf.Ceil(caption.preferredWidth) + 12f), 19f);
                root.anchoredPosition = new Vector2(StarmapBadgeLayout.Offset(name.preferredWidth, bubble), 0f);
                if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
            }

            internal void Hide()
            {
                if (root != null && root.gameObject.activeSelf) root.gameObject.SetActive(false);
            }

            internal void Dispose()
            {
                Hide();
                if (root != null) Object.Destroy(root.gameObject);
            }
        }
    }
}
