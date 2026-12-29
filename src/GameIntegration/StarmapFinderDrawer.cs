using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    // Attached to the drawer panel so hiding any of its parents also releases the native event.
    internal sealed class StarmapFinderRefresh : MonoBehaviour
    {
        private GalaxyData subscribedGalaxy;
        private bool namesDirty;
        private float nextScanCheck;

        private void Watch(GalaxyData galaxy)
        {
            if (subscribedGalaxy == galaxy) return;
            if (subscribedGalaxy != null) subscribedGalaxy.onAstroNameChange -= OnAstroNameChange;
            subscribedGalaxy = galaxy;
            if (galaxy != null) galaxy.onAstroNameChange += OnAstroNameChange;
            namesDirty = true;
        }

        private void OnAstroNameChange(int astroId) => namesDirty = true;
        internal void Invalidate() => namesDirty = true;
        private void OnEnable() => Watch(GameMain.galaxy);
        internal void Detach() => Watch(null);
        internal void OnDisable() => Detach();
        internal void OnDestroy() => Detach();

        internal bool NeedsCapture(GalaxyData galaxy, float now, bool scanning, StarmapFinderDataSource source)
        {
            Watch(galaxy);
            if (namesDirty) return true;
            if (now < nextScanCheck) return false;
            nextScanCheck = now + 0.5f;
            return scanning || source.ContextChanged();
        }

        internal void BeginCapture(float now)
        {
            namesDirty = false;
            nextScanCheck = now + 0.5f;
        }
    }

    internal sealed class StarmapFinderPage
    {
        internal const int Size = 32;
        internal int Count { get; private set; } = 1;
        internal int Index { get; private set; }
        internal StarmapFinderQuery Query { get; private set; } = new StarmapFinderQuery();

        internal void Update(int matchCount, bool reset)
        {
            Count = Math.Max(1, (matchCount + Size - 1) / Size);
            Index = reset ? 0 : Math.Min(Index, Count - 1);
        }

        internal bool Move(int delta)
        {
            int next = Math.Max(0, Math.Min(Count - 1, Index + delta));
            if (Index == next) return false;
            Index = next;
            return true;
        }

        internal void ResetQuery()
        {
            Query = new StarmapFinderQuery();
            Index = 0;
        }
    }

    internal sealed partial class StarmapFinderDrawer : IDisposable
    {
        private readonly UIStarmap map;
        private readonly RectTransform parent;
        private readonly Canvas canvas;
        private readonly SetupControls controls;
        private readonly DspSkin skin;
        private readonly StarmapFinderDataSource source = new StarmapFinderDataSource();
        private readonly StarmapFinderPage page = new StarmapFinderPage();
        private StarmapFinderQuery query => page.Query;
        private IReadOnlyList<StarmapFinderEntry> entries;
        private StarmapFinderResult result;
        private readonly List<FilterControl> filters = new List<FilterControl>();
        private readonly List<ResultRow> rows = new List<ResultRow>();
        private readonly List<(Text label, string zh, string en)> translations =
            new List<(Text, string, string)>();
        private bool expanded = true;
        private bool scanning;
        private readonly StarmapFinderRefresh refresh;
        private int lastIndicator;
        private Vector2 parentSize;
        private readonly Button toggleButton;
        private Button filtersButton, scanButton, previousButton, nextButton;
        private Text countText, pageText, noticeText, statusText;
        private RectTransform filterGrid;
        private ScrollRect scroll;
        private GalaxySurveyPanel survey;
        private StarmapFinderDataSource surveyContext;
        private GalaxyData surveyGalaxy;

        internal RectTransform Toggle => (RectTransform)toggleButton.transform;
        internal RectTransform Panel { get; }
        internal InputField Search { get; private set; }
        internal bool IsOpen => Panel != null && Panel.gameObject.activeSelf;

        internal StarmapFinderDrawer(UIStarmap map, DspSkin skin)
        {
            this.map = map;
            this.skin = skin;
            controls = new SetupControls(skin.LabelStyle);
            parent = (RectTransform)map.starmapScreenUI.transform;
            canvas = parent.GetComponentInParent<Canvas>();
            toggleButton = Button(parent, "Titan Worlds Finder Toggle", "天体检索 · Ctrl+F", "Finder · Ctrl+F",
                () => { if (IsOpen) Close(); else Open(); });
            BottomLeft(Toggle, 18, 18, 154, 32);
            Toggle.gameObject.AddComponent<UIBlockZone>();
            Panel = SetupControls.Node(parent, "Titan Worlds Finder Drawer");
            Panel.gameObject.SetActive(false);
            refresh = Panel.gameObject.AddComponent<StarmapFinderRefresh>();
            BottomLeft(Panel, 18, 56, 464, 600);
            Image panelFace = SetupControls.Background(Panel, DspTheme.WindowFill);
            panelFace.raycastTarget = true;
            Rim(Panel, skin.FrameSprite, DspTheme.WindowBorder);
            Panel.gameObject.AddComponent<UIBlockZone>();
            Panel.gameObject.AddComponent<UIScrollZone>();
            BuildPanel();
            Localization.OnLanguageChange += OnLanguageChange;
        }

        private void BuildPanel()
        {
            Text title = controls.Label(Panel, "", 19, DspTheme.Cyan);
            title.verticalOverflow = VerticalWrapMode.Overflow;
            Translate(title, "天体检索", "Planet finder");
            Top(title.rectTransform, 0, 0, 12, -120, 8, 26);
            var insights = Button(Panel, "Galaxy insights", "银河洞察", "Insights", ShowInsights);
            Top((RectTransform)insights.transform, 0, 0, 124, -208, 9, 24);
            countText = controls.Label(Panel, "", 14, DspTheme.Muted);
            countText.alignment = TextAnchor.MiddleRight;
            Top(countText.rectTransform, 0, 1, 212, 81, 8, 26);
            Button reset = Button(Panel, "Reset", "重置", "Reset", ResetFilters);
            Top((RectTransform)reset.transform, 1, 1, -72, 10, 9, 24);

            Search = controls.Input(Panel, "", "", 100, value => { query.SearchText = value; RefreshQuery(true); });
            Search.name = "Search";
            Translate((Text)Search.placeholder, "搜索行星、恒星或主题", "Search planet, star or theme");
            Top((RectTransform)Search.transform, 0, 1, 10, 157, 39, 29);
            Button clear = Button(Panel, "Clear", "×", "×", () => Search.text = "");
            Top((RectTransform)clear.transform, 1, 1, -151, 119, 39, 29);
            filtersButton = Button(Panel, "Filters", "", "", () => { expanded = !expanded; Arrange(); });
            Top((RectTransform)filtersButton.transform, 1, 1, -113, 10, 39, 29);
            filterGrid = SetupControls.Node(Panel, "Filter choices");
            Top(filterGrid, 0, 1, 10, 10, 74, 116);
            BuildFilters();

            scanButton = Button(Panel, "Scan observed", "扫描已观测星系", "Scan observed", () =>
            {
                Recapture(false);
                StartScan();
                UpdateStatus();
            });
            noticeText = controls.Label(Panel, "", 13, DspTheme.Muted);
            statusText = controls.Label(Panel, "", 13, DspTheme.Muted);
            scroll = SetupControls.Scroll(Panel);
            scroll.name = "Results";
            SetupControls.Fill(scroll.viewport, 3, 3, 21, 3);
            scroll.viewport.gameObject.AddComponent<UIScrollZone>();
            scroll.content.GetComponent<VerticalLayoutGroup>().spacing = 3;

            previousButton = Button(Panel, "Previous", "‹ 上一页", "‹ Previous", () => ChangePage(-1));
            nextButton = Button(Panel, "Next", "下一页 ›", "Next ›", () => ChangePage(1));
            BottomLeft((RectTransform)previousButton.transform, 10, 8, 92, 25);
            RectTransform next = (RectTransform)nextButton.transform;
            next.anchorMin = next.anchorMax = next.pivot = Vector2.right;
            next.anchoredPosition = new Vector2(-10, 8);
            next.sizeDelta = new Vector2(92, 25);
            pageText = controls.Label(Panel, "", 14, DspTheme.Muted);
            pageText.alignment = TextAnchor.MiddleCenter;
            RectTransform pageLabel = pageText.rectTransform;
            pageLabel.anchorMin = Vector2.zero;
            pageLabel.anchorMax = Vector2.right;
            pageLabel.offsetMin = new Vector2(107, 8);
            pageLabel.offsetMax = new Vector2(-107, 33);
        }

        private static void BottomLeft(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        // Place a fixed-height row between two horizontal anchor fractions.
        private static void Top(RectTransform rect, float left, float right, float insetLeft, float insetRight,
            float y, float height)
        {
            rect.anchorMin = new Vector2(left, 1);
            rect.anchorMax = new Vector2(right, 1);
            rect.offsetMin = new Vector2(insetLeft, -y - height);
            rect.offsetMax = new Vector2(-insetRight, -y);
        }

        private void Arrange()
        {
            // The DSP scaler matches canvas height. At automatic 4K this is normally 1080 UI units.
            parentSize = parent.rect.size;
            Panel.sizeDelta = CalculateSize(parentSize.x, parentSize.y);
            filterGrid.gameObject.SetActive(expanded);
            filtersButton.GetComponentInChildren<Text>().text =
                expanded ? L("收起筛选 ▴", "Filters ▴") : L("筛选条件 ▾", "Filters ▾");
            float toolbarY = expanded ? 192 : 74;
            Top(noticeText.rectTransform, 0, 1, 12, 128, toolbarY, 25);
            Top((RectTransform)scanButton.transform, 1, 1, -123, 10, toolbarY, 25);
            Top(statusText.rectTransform, 0, 1, 12, 10, toolbarY + 26, 21);
            SetupControls.Fill((RectTransform)scroll.transform, 10, 40, 10, toolbarY + (scanning ? 50 : 30));
        }

        internal static Vector2 CalculateSize(float canvasWidth, float canvasHeight) =>
            new Vector2(Mathf.Min(464, Mathf.Max(1, canvasWidth - 36)),
                Mathf.Min(600, Mathf.Max(230, canvasHeight - 56 - 414)));

        private Button Button(Transform host, string name, string zh, string en, Action action)
        {
            Button button = controls.Button(host, "", action);
            button.name = name;
            Image face = button.image;
            face.sprite = skin.ChamferedFillSprite;
            face.type = Image.Type.Sliced;
            face.color = DspTheme.CardFill;
            Image edge = Rim((RectTransform)button.transform, skin.ChamferedFrameSprite, DspTheme.CardBorder);
            edge.transform.SetAsFirstSibling();
            Text label = button.GetComponentInChildren<Text>(true);
            label.resizeTextMaxSize = label.fontSize = 15;
            Translate(label, zh, en);
            return button;
        }

        private static Image Rim(RectTransform rect, Sprite sprite, Color color)
        {
            RectTransform border = SetupControls.Node(rect, "Border");
            SetupControls.Fill(border);
            Image image = SetupControls.Background(border, color);
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.raycastTarget = false;
            return image;
        }

        private static void Highlight(Button button, bool active)
        {
            button.image.color = active ? DspTheme.CardSelectedFill : DspTheme.CardFill;
            button.GetComponentInChildren<Text>(true).color = active ? DspTheme.Cyan : DspTheme.Ink;
        }

        private void Translate(Text label, string zh, string en)
        {
            if (zh.Length == 0 && en.Length == 0) return;
            label.text = L(zh, en);
            translations.Add((label, zh, en));
        }

        private static string L(string zh, string en) => Localization.CurrentLanguageLCID == 2052 ? zh : en;

        private void OnLanguageChange()
        {
            foreach (var item in translations) item.label.text = L(item.zh, item.en);
            foreach (FilterControl filter in filters) filter.ShowChoice();
            if (IsOpen) Recapture(false);
        }

        internal bool ContainsPointer(Vector2 screenPoint)
        {
            if (survey != null) return true;
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            return Hit(Toggle) || Hit(Panel);
            bool Hit(RectTransform rect) => rect != null && rect.gameObject.activeInHierarchy &&
                RectTransformUtility.RectangleContainsScreenPoint(rect, screenPoint, camera);
        }

        internal void OpenAndFocus()
        {
            HideInsights();
            if (!IsOpen) Open();
            EventSystem.current?.SetSelectedGameObject(Search.gameObject);
            Search.ActivateInputField();
        }

        private void Open()
        {
            Panel.gameObject.SetActive(true);
            Highlight(toggleButton, true);
            Recapture(false);
            Arrange();
        }

        internal void Close()
        {
            HideInsights();
            refresh.Detach();
            Search.DeactivateInputField();
            EventSystem.current?.SetSelectedGameObject(null);
            Panel.gameObject.SetActive(false);
            Highlight(toggleButton, false);
        }

        internal void Tick()
        {
            if (!IsOpen || !Panel.gameObject.activeInHierarchy) return;
            if (parentSize != parent.rect.size) Arrange();
            if (survey != null)
            {
                if (surveyGalaxy != GameMain.galaxy) { HideInsights(); return; }
                if (refresh.NeedsCapture(GameMain.galaxy, Time.unscaledTime, false, surveyContext)) ShowInsights();
                survey?.Resize();
                return;
            }
            if (refresh.NeedsCapture(GameMain.galaxy, Time.unscaledTime, scanning, source)) Recapture(false);
            int indicator = GameMain.mainPlayer?.navigation?.indicatorAstroId ?? 0;
            if (lastIndicator != indicator) UpdateNavigation(indicator);
        }

        internal bool HideInsights()
        {
            if (survey == null) return false;
            survey.Dispose();
            survey = null;
            surveyContext = null;
            surveyGalaxy = null;
            refresh.Invalidate();
            return true;
        }

        private void ShowInsights()
        {
            if (!IsOpen || GameMain.galaxy == null || GameMain.data == null) return;
            Search.DeactivateInputField();
            EventSystem.current?.SetSelectedGameObject(null);
            try
            {
                // Do not run the finder's active query or queue more scans.
                refresh.BeginCapture(Time.unscaledTime);
                surveyContext ??= new StarmapFinderDataSource();
                surveyContext.TrackSurveyContext();
                var snapshot = GalaxySurveySource.Capture(GameMain.data);
                surveyGalaxy = GameMain.galaxy;
                if (survey != null) { survey.Replace(snapshot); return; }
                survey = new GalaxySurveyPanel(parent, controls, snapshot, () => HideInsights(), ShowInsights,
                    id => SelectResult(id, false), id => SelectResult(id, true));
            }
            catch (Exception error)
            {
                HideInsights();
                noticeText.text = L("暂时无法汇总，请重新打开星图。", "Survey unavailable. Reopen the starmap.");
                Plugin.TitanWorldsPlugin.SafeLogWarning("TW_SURVEY " + error.GetType().Name);
            }
        }

        private void SelectResult(int id, bool route)
        {
            if (survey == null || surveyGalaxy != GameMain.galaxy || surveyContext.ContextChanged())
            { HideInsights(); return; }
            var entry = new StarmapFinderEntry { PlanetId = id };
            HideInsights();
            if (route) Navigate(entry); else Focus(entry);
        }

        private void Recapture(bool resetPage)
        {
            refresh.BeginCapture(Time.unscaledTime);
            entries = source.Capture();
            RefreshQuery(resetPage);
        }

        private void RefreshQuery(bool resetPage)
        {
            if (entries == null) return;
            result = StarmapFinderEngine.FilterAndSort(entries, query);
            page.Update(result.Matches.Count, resetPage);
            if (scanning || query.RequiredVeinType.HasValue) StartScan();
            UpdateStatus();
            RenderPage(resetPage);
        }

        private void StartScan()
        {
            scanning = result.ObservedUnscannedCount > 0;
            if (scanning) source.RequestScanObserved();
        }

        private void UpdateStatus()
        {
            countText.text = L($"匹配 {result.Matches.Count} / {result.TotalEntries}", $"{result.Matches.Count} / {result.TotalEntries} matches");
            noticeText.text = source.Sandbox || source.ObservationLevel >= 4
                ? L("可观测全部星系的资源", "Resources visible across the galaxy")
                : L($"宇宙探索 {source.ObservationLevel} 级 · 仅显示已观测资源",
                    $"Exploration Lv. {source.ObservationLevel} · Observed resources only");
            statusText.gameObject.SetActive(scanning);
            if (scanning)
                statusText.text = L($"后台扫描中 · 剩余 {result.ObservedUnscannedCount} 颗待扫（不加载工厂）",
                    $"Background scan · {result.ObservedUnscannedCount} remaining (no factories loaded)");
            scanButton.interactable = !scanning && result.ObservedUnscannedCount > 0;
            Arrange();
        }

        private void ChangePage(int delta)
        {
            if (page.Move(delta)) RenderPage(true);
        }

        public void Dispose()
        {
            Localization.OnLanguageChange -= OnLanguageChange;
            Close();
            UnityEngine.Object.Destroy(Panel.gameObject);
            UnityEngine.Object.Destroy(Toggle.gameObject);
            controls.Dispose();
        }
    }
}
