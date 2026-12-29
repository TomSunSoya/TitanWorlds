using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Migration;
using UnityEngine;
using UnityEngine.UI;
using Host = TitanWorlds.Migration.GalaxySurvey.SystemInfo;

namespace TitanWorlds.UI
{
    // Both the running starmap and the save designer use detached observations.
    // Only the former supplies native navigation callbacks. Neither can write a save.
    internal sealed class GalaxySurveyPanel : IDisposable
    {
        private readonly RectTransform root;
        private readonly SetupControls ui;
        private readonly Action close, refresh;
        private readonly Action<int> focus, navigate, plan;
        private readonly MigrationPlan draft;
        private readonly Action<int, SystemRecipe> applyTemplate;
        private readonly bool protectMarks;
        private RectTransform panel;
        private GalaxySurvey data;
        private SurveyGoal goal;
        private int selected, vein = (int)EVeinType.Titanium;
        private bool nearby, unbuilt, bookmarks, mapOnly, overview, zh;
        private Vector2 size;
        private readonly UpgradeStarMap.View view = new UpgradeStarMap.View();
        private SurveyShortlist List => SurveyShortlist.Current;
        private string L(string en, string cn) => zh ? cn : en;
        private string Mineral => GalaxySetupPanel.VeinLabel((EVeinType)vein, zh);

        internal GalaxySurveyPanel(RectTransform parent, SetupControls controls, GalaxySurvey snapshot,
            Action back, Action reload = null, Action<int> locate = null, Action<int> route = null,
            Action<int> inspect = null, bool protect = true,
            MigrationPlan workingPlan = null, Action<int, SystemRecipe> suggest = null)
        {
            ui = controls;
            close = back;
            refresh = reload;
            focus = locate;
            navigate = route;
            plan = inspect;
            draft = workingPlan;
            applyTemplate = suggest;
            protectMarks = protect;
            goal = snapshot.CanInspect ? SurveyGoal.Editable : SurveyGoal.Mineral;
            root = SetupControls.Node(parent, "Titan Worlds · Galaxy insights");
            SetupControls.Fill(root);
            SetupControls.Background(root, DspTheme.ModalScrim).raycastTarget = true;
            root.gameObject.AddComponent<UIBlockZone>();
            root.gameObject.AddComponent<UIScrollZone>();
            try { Replace(snapshot); }
            catch { Dispose(); throw; }
        }

        internal void Replace(GalaxySurvey snapshot)
        {
            data = snapshot;
            if (!data.Available(goal)) goal = SurveyGoal.Mineral;
            Render();
        }

        internal void Resize()
        {
            if (root != null && (((RectTransform)root.parent).rect.size != size ||
                (Localization.CurrentLanguageLCID == 2052) != zh)) Render();
        }

        public void Dispose()
        {
            if (root == null) return;
            root.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(root.gameObject);
        }

        private void Text(Transform parent, string text, float height = 32, int font = 15, Color? tint = null)
        {
            var t = ui.Label(parent, text, font, tint ?? DspTheme.Ink);
            t.resizeTextForBestFit = true;
            t.resizeTextMinSize = 12;
            t.resizeTextMaxSize = font;
            SetupControls.Size(t.rectTransform, height);
        }

        private void ActionButton(Transform parent, string label, Action action, bool active = false, float width = 0,
            bool enabled = true)
        {
            var owner = panel;
            var b = ui.StyledButton(parent, label, () =>
            {
                if (owner != null && owner == panel && root != null && root.gameObject.activeInHierarchy) action();
            }, width, 32, active: active);
            b.interactable = enabled;
        }

        private string Title(SurveyGoal g) => g switch
        {
            SurveyGoal.Mineral => L("Minerals", "找矿"),
            SurveyGoal.Industry => L("Industry", "工业"),
            SurveyGoal.Sphere => L("Dyson", "戴森球"),
            SurveyGoal.Hub => L("Logistics", "物流"),
            SurveyGoal.Scenery => L("Scenery", "景观"),
            SurveyGoal.Development => L("Factories", "开发"),
            SurveyGoal.Fog => L("Dark Fog", "黑雾"),
            _ => L("Editable", "可改造")
        };

        private string Amount(int type, bool emptySystems) =>
            data.KnownTotal(type, emptySystems)?.ToString("N0") ?? L("unknown", "未知");

        private string Explain() => goal switch
        {
            SurveyGoal.Mineral => Mineral + (vein == (int)EVeinType.Oil ? L(" · raw amount", " · 储量值") : "") +
                L($"    Known {Amount(vein, false)}    Factory-free systems {Amount(vein, true)}",
                    $"    已知总量 {Amount(vein, false)}    无工厂星系 {Amount(vein, true)}") +
                (nearby ? L("    Rank by amount / (1 + LY)", "    按储量 ÷ (1 + 光年) 排序") : ""),
            SurveyGoal.Industry => L("Largest surveyed land area per system, relative to a dry 1× planet. Terrain can limit building.",
                "按系内单颗最大已知陆地面积估算，以 1× 全陆地为单位。实际建设还受地形影响。"),
            SurveyGoal.Sphere => L("Higher Dyson luminosity first. Falls back to stellar light. Check orbit clearance separately.",
                "按戴森光度排序，缺失时采用恒星光度。轨道空间需另行确认。"),
            SurveyGoal.Hub => data.FactorySystems < 2 ? L("Requires factories in at least two systems.", "至少需要两个有工厂的星系。") :
                L("Shortest mean straight-line distance to systems with factories. No ship or warp simulation.",
                    "到各工厂星系的平均直线距离越短越靠前，不含航线和曲速模拟。"),
            SurveyGoal.Scenery => L("Each extra sun scores four points, each moon one.", "每颗额外恒星计 4 分，每颗卫星计 1 分。"),
            SurveyGoal.Development => L("Systems ranked by planets with factories. A factory alone does not imply active production.",
                "按有工厂的天体数量排列。存在工厂不代表正在生产。"),
            SurveyGoal.Fog => L("Fewest hive, relay, base, seed and combat indicators first. No guarantee of safety.",
                "按巢穴、中继、基地、种子及战斗标记从少到多排序，不保证航线安全。"),
            _ => L("Editable systems first, then limited systems. The saved snapshot decides actual eligibility.",
                "优先完整改造，其次仅限属性。最终资格以重新分析的存档为准。")
        };

        private string Why(Host s) => goal switch
        {
            SurveyGoal.Mineral when s.Known == 0 => s.Rocky == 0 ? L("No rock", "无岩质天体") :
                s.Pending > 0 ? L("Awaiting scan", "待扫描") : L("Unobserved", "未观测"),
            SurveyGoal.Mineral => Mineral + $" {s.Amount[vein]:N0}" + L($" · {s.Known}/{s.Rocky} known", $" · 已知 {s.Known}/{s.Rocky}"),
            SurveyGoal.Industry => s.LandSamples == 0 ? L("Unknown terrain", "地形未知") : L($"Land ≈ {s.LargestLand:0.##}×", $"陆地约 {s.LargestLand:0.##}×"),
            SurveyGoal.Sphere => L($"Light {s.Dyson:0.###}", $"光度 {s.Dyson:0.###}"),
            SurveyGoal.Hub => L($"Mean {s.HubDistance:0.##} LY", $"平均 {s.HubDistance:0.##} 光年"),
            SurveyGoal.Scenery => L($"{s.Star.MemberCount} suns · {s.Moons} moons", $"{s.Star.MemberCount} 星 · {s.Moons} 颗卫星"),
            SurveyGoal.Development => L($"{s.Factories} / {s.Bodies} with factories", $"{s.Factories} / {s.Bodies} 有工厂"),
            SurveyGoal.Fog => L($"{s.Dependencies.Hives} hives · {s.Dependencies.Bases} bases · {s.Activity} signals",
                $"{s.Dependencies.Hives} 巢穴 · {s.Dependencies.Bases} 基地 · {s.Activity} 标记"),
            _ => s.Dependencies.Classify(protectMarks) switch
            {
                Eligibility.Full => L("Editable", "可编辑"), Eligibility.Limited => L("Limited", "受限"),
                Eligibility.Protected => L("Protected", "已保护"), Eligibility.Busy => L("In use", "暂不可改"),
                _ => L("Unknown", "证据不足")
            }
        };

        private void Change() { selected = 0; Render(); }

        private void Render()
        {
            if (panel != null)
            {
                panel.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(panel.gameObject);
            }
            zh = Localization.CurrentLanguageLCID == 2052;
            size = ((RectTransform)root.parent).rect.size;
            panel = SetupControls.Column(root, "Survey", 6);
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(.5f, .5f);
            panel.anchoredPosition = Vector2.zero;
            float width = Mathf.Min(1220, size.x - 30);
            bool narrow = width < 860;
            panel.sizeDelta = new Vector2(width, Mathf.Min(840, size.y - 32));
            panel.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(16, 16, 15, 15);
            var fill = DspTheme.WindowFill;
            fill.a = 1;
            ui.Frame(panel, fill, DspTheme.WindowBorder, true);
            var header = SetupControls.Row(panel);
            Text(header, L("Galaxy insights", "银河洞察") + $"    ·    {data.Tick / 216000}h {data.Tick / 3600 % 60}m",
                34, 20, DspTheme.Cyan);
            if (refresh != null) ActionButton(header, L("Refresh", "刷新快照"), refresh, width: 102);
            ActionButton(header, L("Back", "返回"), close, width: 86);
            Text(panel, L($"{data.Systems.Length} systems   ·   {data.Bodies} bodies incl. {data.Moons} moons   ·   {data.Visited} visited   ·   {data.FactorySystems} with factories",
                $"{data.Systems.Length} 个星系   ·   {data.Bodies} 颗天体，含 {data.Moons} 颗卫星   ·   已到访 {data.Visited} 系   ·   有工厂 {data.FactorySystems} 系"), 24, 16);
            var tabs = SetupControls.Row(panel);
            foreach (SurveyGoal option in Enum.GetValues(typeof(SurveyGoal)))
            {
                if (!data.CanInspect && option >= SurveyGoal.Fog || option == SurveyGoal.Fog && !data.Combat) continue;
                ActionButton(tabs, Title(option), () => { goal = option; overview = false; Change(); }, goal == option);
            }
            if (goal == SurveyGoal.Mineral)
            {
                RectTransform row = null;
                for (int n = 1; n <= 14; n++)
                {
                    int id = n;
                    if ((id - 1) % 7 == 0) row = SetupControls.Row(panel);
                    ActionButton(row, GalaxySetupPanel.VeinLabel((EVeinType)id, zh), () => { vein = id; overview = mapOnly = false; Change(); }, id == vein);
                }
            }
            var filters = SetupControls.Row(panel);
            if (goal == SurveyGoal.Mineral)
            {
                ActionButton(filters, overview ? L("Ranking", "返回排行") : L("All amounts", "储量总表"),
                    () => { overview = !overview; mapOnly = false; Render(); }, overview);
                ActionButton(filters, L("Prefer nearby", "距离优先"), () => { nearby = !nearby; Change(); }, nearby);
            }
            ActionButton(filters, L("No factories", "仅无工厂"), () => { unbuilt = !unbuilt; Change(); }, unbuilt);
            if (!string.IsNullOrEmpty(data.Layout))
                ActionButton(filters, L("Shortlist", "仅看候选") + "  " + List.For(data.Layout).Length,
                    () => { bookmarks = !bookmarks; Change(); }, bookmarks);
            if (narrow) ActionButton(filters, mapOnly ? L("Ranking", "排行") : L("Map", "星图"), () => { mapOnly = !mapOnly; Render(); });
            Text(panel, Explain(), 32, 15, DspTheme.Amber);
            var ranked = data.Rank(goal, vein, nearby, unbuilt, protectMarks)
                .Where(s => !bookmarks || List.Contains(data.Layout, s.Id)).ToArray();
            if (selected == 0 || !data.ById.ContainsKey(selected)) selected = ranked.FirstOrDefault()?.Id ?? 0;
            var content = SetupControls.Row(panel);
            var flex = content.GetComponent<LayoutElement>();
            flex.minHeight = 100;
            flex.flexibleHeight = 1;
            if (!narrow || mapOnly) DrawMap(content, ranked);
            if (!narrow || !mapOnly)
            {
                if (overview) DrawTotals(content);
                else DrawList(content, ranked);
            }
            if (data.ById.TryGetValue(selected, out var current)) DrawSelection(current);
            else if (draft != null)
            {
                var row = SetupControls.Row(panel);
                Text(row, L("No match in the current survey. You can preview a design.",
                    "当前观测没有匹配结果，可先预览改造方案。"), 38, 15, DspTheme.Muted);
                Suggest(row);
            }
            string tech = data.Sandbox ? L("Sandbox", "沙盒") : L("Exploration Lv. ", "宇宙探索 ") + data.Level;
            Text(panel, tech + L($"   ·   Rocky worlds   {data.Known} surveyed   /   {data.Pending} pending   /   {data.Hidden} unobserved",
                $"   ·   岩质天体   {data.Known} 已知   /   {data.Pending} 待扫描   /   {data.Hidden} 未观测"), 23, 14, DspTheme.Muted);
        }

        private void DrawMap(Transform parent, Host[] ranked)
        {
            var pane = SetupControls.Column(parent, "Distribution", 2);
            pane.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            var map = SetupControls.Node(pane, "Survey map");
            map.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;
            var weights = new Dictionary<int, double>();
            foreach (var h in ranked) weights[h.Id] = data.Score(h, goal, vein, nearby, protectMarks).Value;
            double max = weights.Count == 0 ? 0 : weights.Values.Max();
            Color Heat(int id) => weights.TryGetValue(id, out var w)
                ? Color.Lerp(new Color(.16f, .51f, .72f), DspTheme.Amber, max > 0 ? (float)Math.Sqrt(w / max) : 0)
                : new Color(.25f, .32f, .39f);
            map.gameObject.AddComponent<UpgradeStarMap>().BindUpgrade(data.Map, view, selected, Choose,
                Heat, id => List.Contains(data.Layout, id));
            Text(pane, L("Blue → gold by rank   ·   Gray outside results   ·   ◆ Shortlist",
                "蓝 → 金 表示得分升高   ·   灰色未入选   ·   ◆ 候选"), 26, 13, DspTheme.Muted);
        }

        private void Choose(int id) { selected = id; Render(); }

        private void Suggest(Transform row)
        {
            if (draft == null || applyTemplate == null) return;
            var choice = draft.Suggest(data, goal, vein, selected, unbuilt, bookmarks ? List : null);
            if (choice.Recipe == null) return;
            ActionButton(row, L("Plan #", "规划 #") + choice.Host,
                () => applyTemplate(choice.Host, choice.Recipe), width: 110);
        }

        private void DrawTotals(Transform parent)
        {
            var list = SetupControls.Scroll(parent);
            list.GetComponent<LayoutElement>().flexibleWidth = 1;
            Text(list.content, L("All known amounts   /   In factory-free systems   ·   # of worlds",
                "已知总量   /   无工厂星系储量   ·   含矿天体数"), 42, 15, DspTheme.Cyan);
            for (int i = 1; i <= 14; i++)
            {
                int id = i;
                string label = GalaxySetupPanel.VeinLabel((EVeinType)id, zh);
                if (id == (int)EVeinType.Oil) label += L(" (raw)", "（储量值）");
                ActionButton(list.content, label + "    " + Amount(id, false) + "  /  " + Amount(id, true) +
                    "    ·    " + (data.Known == 0 ? "—" : data.Occurrences[id].ToString()),
                    () => { vein = id; overview = false; Change(); }, id == vein);
            }
        }

        private void DrawList(Transform parent, Host[] ranked)
        {
            var scroll = SetupControls.Scroll(parent);
            scroll.GetComponent<LayoutElement>().flexibleWidth = 1;
            if (ranked.Length == 0)
                Text(scroll.content, L("No matches. Check filters and survey coverage.", "没有符合条件的星系，请检查筛选条件和观测范围。"), 62);
            RectTransform active = null;
            for (int i = 0; i < ranked.Length; i++)
            {
                var h = ranked[i];
                string title = (i + 1) + "    #" + h.Id + "  " + h.Star.Name + $"     {h.Distance:0.0} LY";
                string note = (List.Contains(data.Layout, h.Id) ? "◆   " : "") + Why(h);
                var owner = panel;
                var b = ui.StyledButton(scroll.content, title + "\n" + note, () =>
                {
                    if (owner != null && owner == panel) Choose(h.Id);
                }, height: 58, active: h.Id == selected);
                if (h.Id == selected) active = (RectTransform)b.transform;
            }
            if (active != null) SetupControls.ScrollToChild(scroll, active);
        }

        private void DrawSelection(Host h)
        {
            var row = SetupControls.Row(panel);
            int body = h.Target(goal, vein);
            string target = body > 0 ? "   →   #" + body : "";
            Text(row, "#" + h.Id + "  " + h.Star.Name + target + "    ·    " + Why(h), 46, 16, DspTheme.Cyan);
            if (!string.IsNullOrEmpty(data.Layout))
                ActionButton(row, List.Contains(data.Layout, h.Id) ? L("Remove", "移出候选") : L("Shortlist", "加入候选"),
                    () => { List.Toggle(data.Layout, h.Id); if (bookmarks) selected = 0; Render(); },
                    List.Contains(data.Layout, h.Id), 108);
            if (plan != null) ActionButton(row, L("Inspect", "查看该系"), () => plan(h.Id), width: 108);
            Suggest(row);
            if (focus != null) ActionButton(row, L("Focus", "定位"), () => focus(body), width: 78, enabled: body > 0);
            if (navigate != null) ActionButton(row, L("Toggle nav", "切换导航"), () => navigate(body), width: 103, enabled: body > 0);
        }
    }
}
