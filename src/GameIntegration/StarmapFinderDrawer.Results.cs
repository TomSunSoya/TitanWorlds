using System;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    internal sealed partial class StarmapFinderDrawer
    {
        private sealed class ResultRow
        {
            internal RectTransform Root, Members;
            internal Image SizeFill, SizeBorder;
            internal Text SizeText, Planet, Summary, Host, MemberCount, Distance;
            internal Button Nav;
            internal StarmapFinderEntry Entry;
        }

        private void RenderPage(bool scrollToTop)
        {
            int start = page.Index * StarmapFinderPage.Size;
            int visible = Math.Min(StarmapFinderPage.Size, result.Matches.Count - start);
            while (rows.Count < visible) rows.Add(CreateRow(rows.Count));
            for (int i = 0; i < rows.Count; i++)
            {
                ResultRow row = rows[i];
                row.Root.gameObject.SetActive(i < visible);
                row.Entry = i < visible ? result.Matches[start + i] : null;
                if (row.Entry != null) BindRow(row);
            }
            UpdateNavigation(GameMain.mainPlayer?.navigation?.indicatorAstroId ?? 0);
            previousButton.interactable = page.Index > 0;
            nextButton.interactable = page.Index + 1 < page.Count;
            pageText.text = (page.Index + 1) + " / " + page.Count;
            if (scrollToTop)
            {
                scroll.StopMovement();
                scroll.content.anchoredPosition = Vector2.zero;
            }
        }

        private ResultRow CreateRow(int index)
        {
            var row = new ResultRow { Root = SetupControls.Node(scroll.content, "Result " + index) };
            SetupControls.Size(row.Root, 65);
            SetupControls.Background(row.Root, DspTheme.CardFill).raycastTarget = false;
            RectTransform size = Pill(row.Root, "Size pill", 44, 8, 4,
                out row.SizeFill, out row.SizeBorder, out row.SizeText);
            row.Planet = RowLabel(row.Root, 16, DspTheme.Ink);
            Top(row.Planet.rectTransform, 0, 1, size.sizeDelta.x + 14, 66, 3, 21);
            row.Summary = RowLabel(row.Root, 13, DspTheme.Muted);
            Top(row.Summary.rectTransform, 0, 1, 9, 66, 24, 18);
            row.Members = Pill(row.Root, "Host count", 32, 8, 43,
                out Image memberFill, out Image memberBorder, out row.MemberCount);
            memberFill.color = DspTheme.TargetRowFill;
            memberBorder.color = DspTheme.AmberBorder;
            row.MemberCount.color = DspTheme.Amber;
            row.Host = RowLabel(row.Root, 13, DspTheme.Cyan);
            row.Distance = RowLabel(row.Root, 13, DspTheme.Muted);
            Top(row.Distance.rectTransform, 0.48f, 1, 0, 66, 42, 20);
            Button focus = Button(row.Root, "Focus", "定位", "Focus", () => Focus(row.Entry));
            Top((RectTransform)focus.transform, 1, 1, -61, 6, 6, 24);
            row.Nav = Button(row.Root, "Nav", "导航", "Nav", () => Navigate(row.Entry));
            Top((RectTransform)row.Nav.transform, 1, 1, -61, 6, 35, 24);
            return row;
        }

        private Text RowLabel(Transform host, int size, Color tint)
        {
            Text caption = controls.Label(host, "", size, tint);
            caption.resizeTextForBestFit = true;
            caption.resizeTextMinSize = 11;
            caption.resizeTextMaxSize = size;
            return caption;
        }

        private RectTransform Pill(RectTransform host, string name, float width, float x, float top,
            out Image face, out Image rim, out Text label)
        {
            RectTransform rect = SetupControls.Node(host, name);
            Top(rect, 0, 0, x, -x - width, top, 18);
            face = SetupControls.Background(rect, Color.white);
            face.sprite = skin.PillSprite;
            face.type = Image.Type.Sliced;
            face.raycastTarget = false;
            rim = Rim(rect, skin.PillBorderSprite, Color.white);
            face.pixelsPerUnitMultiplier = rim.pixelsPerUnitMultiplier = 22f / 18f;
            label = RowLabel(rect, 13, DspTheme.Ink);
            label.alignment = TextAnchor.MiddleCenter;
            SetupControls.Fill(label.rectTransform, 2, 0, 2, 0);
            return rect;
        }

        private static void BindRow(ResultRow row)
        {
            StarmapFinderEntry entry = row.Entry;
            row.SizeText.text = PreviewHighlights.FormatMultiplier(entry.SizeMultiplier, entry.RealRadius);
            DspTheme.SizeBadgeTierColors(entry.SizeTier, out Color fill, out Color border, out Color ink);
            row.SizeFill.color = fill;
            row.SizeBorder.color = border;
            row.SizeText.color = ink;
            row.Planet.text = entry.PlanetName + (entry.IsBirth ? L(" · 出生", " · Birth") : "") +
                (entry.IsMoon ? L(" · 卫星", " · Moon") : "");
            string summary = entry.ThemeName;
            if (!entry.IsGas)
            {
                string surface = entry.WaterItemId switch
                {
                    1000 => L("水", "Water"), 1116 => L("硫酸", "Sulfuric acid"),
                    -1 => L("熔岩", "Lava"), -2 => L("冰", "Ice"), 0 => L("无水", "Dry"), _ => null
                };
                if (surface != null) summary += " · " + surface;
            }
            var flags = entry.Singularities;
            if ((flags & StarmapSingularityFlags.TidalLocked1To1) != 0) summary += L(" · 1:1 潮汐", " · 1:1 lock");
            if ((flags & StarmapSingularityFlags.TidalLocked2) != 0) summary += L(" · 1:2 潮汐", " · 1:2 lock");
            if ((flags & StarmapSingularityFlags.TidalLocked4) != 0) summary += L(" · 1:4 潮汐", " · 1:4 lock");
            if ((flags & StarmapSingularityFlags.LaySide) != 0) summary += L(" · 横躺", " · Horizontal");
            if ((flags & StarmapSingularityFlags.ClockwiseRotate) != 0) summary += L(" · 逆向", " · Retrograde");
            row.Summary.text = summary;
            bool multiple = entry.StarMemberCount >= 2;
            row.Members.gameObject.SetActive(multiple);
            if (multiple) row.MemberCount.text = entry.StarMemberCount + L("星", "S");
            Top(row.Host.rectTransform, 0, 0.48f, multiple ? 46 : 9, 4, 42, 20);
            row.Host.text = entry.StarName;
            row.Distance.text = L($"{entry.StarDistanceLy:F1} LY · 卫星 {entry.DirectMoonCount}",
                $"{entry.StarDistanceLy:F1} LY · Moons {entry.DirectMoonCount}");
        }

        private void Focus(StarmapFinderEntry entry)
        {
            PlanetData planet = entry == null ? null : GameMain.galaxy?.PlanetById(entry.PlanetId);
            if (planet?.star == null) return;
            map.SetViewStar(planet.star, forceRefresh: true);
            double radius = planet.realRadius * 0.00025;
            map.screenCameraController.SetViewTarget(planet, null, null, null, VectorLF3.zero,
                radius * 3.0, radius * 6.0, lockRot: true, immediate: false);
            map.focusPlanet = null;
            map.focusStar = null;
            map.focusHive = null;
            map.focusEnemyId = 0;
        }

        private void Navigate(StarmapFinderEntry entry)
        {
            PlanetData planet = entry == null ? null : GameMain.galaxy?.PlanetById(entry.PlanetId);
            PlayerNavigation nav = GameMain.mainPlayer?.navigation;
            if (planet == null || nav == null) return;
            nav.indicatorAstroId = nav.indicatorAstroId == planet.astroId ? 0 : planet.astroId;
            UpdateNavigation(nav.indicatorAstroId);
        }

        private void UpdateNavigation(int indicator)
        {
            lastIndicator = indicator;
            foreach (ResultRow row in rows)
                if (row.Entry != null) Highlight(row.Nav, row.Entry.PlanetId == indicator);
        }
    }
}
