using System;
using System.Linq;
using TitanWorlds.GameIntegration;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.UI;
using Session = TitanWorlds.Migration.MigrationSession;

namespace TitanWorlds.UI
{
    internal static partial class GalaxyUpgradePanel
    {
        private static void Choose(int key)
        {
            editor.Choose(key);
            picker = Picker.None;
            if (compact) drawer = true;
        }

        private static void Change(Action<HostEdit> command)
        {
            editor.Edit(command);
            picker = Picker.None;
            Session.ForgetPreview();
        }

        private static void Design()
        {
            var edit = editor.Current;
            var tree = edit.Planets;
            int key = editor.Key;
            var body = tree.Find(key);
            bool full = editor.State == Eligibility.Full;
            string address = UpgradeEditor.Address(tree, key);
            Toolbar(Name(Selected) + "    /    " + address + "    ·    " + StateLabel(editor.State));
            Workspace(out var left, out var center, out var right);
            Line(left, L("Body tree", "天体树"), 34, DspTheme.Cyan, 19);
            var list = SetupControls.Scroll(left);
            var items = list.content;
            int stars = edit.Members.Length;
            int originalCount = Plan.Source.Galactic?.ForHost(Selected).Count ?? 1;
            Line(items, (stars == 0 ? L("Original stars  ", "沿用恒星  ") : L("Designed stars  ", "指定恒星  ")) +
                (stars == 0 ? originalCount : stars), 28, DspTheme.Muted, 14);
            if (!Plan.Source.UsesNaturalLayout)
                Line(items, L("Fixed layout. Minerals and rotation only.", "固定布局，仅可调整矿物和自转。"), 52, DspTheme.Muted, 14);
            else if (!Plan.AllowStellarEdits)
                Line(items, L("Single star retained. Edit planets and moons below.", "保留原单星，可在下方编辑行星和卫星。"), 52, DspTheme.Muted, 14);
            if (full && Plan.AllowStellarEdits)
            {
                var starCount = SetupControls.Row(items);
                for (int k = 0; k <= MasterDesign.MaxStars; k++)
                {
                    int count = k;
                    Button(starCount, k == 0 ? "↺" : count.ToString(), 0, () =>
                    {
                        void Apply() => Change(e =>
                        {
                            if (count == 0) { e.Members = Array.Empty<StarChoice>(); e.Rolls = Array.Empty<int>(); }
                            else e.Resize(count);
                        });
                        if (count < stars || stars == 0 && count < originalCount)
                            Ask(L("Replace stellar settings?", "更改恒星组？"),
                                Name(Selected) + "   " + (stars == 0 ? originalCount : stars) + " → " +
                                (count == 0 ? L("Inherited", "继承") : count.ToString()) +
                                L("   ·   Removed member choices will be cleared.", "   ·   将清除移除成员的设置。"), Apply);
                        else Apply();
                    }, count == stars);
                }
                for (int k = 0; k < stars; k++)
                {
                    int i = k;
                    Button(items, (char)('A' + i) + "    " + StarLabel(edit.Members[i]), 0, () =>
                    { member = i; picker = Picker.Member; drawer = true; });
                }
            }
            Line(items, L("Planets and moons", "行星与卫星"), 30, DspTheme.Muted, 15);
            RectTransform selectedRow = null;
            foreach (var node in tree.EmissionOrder(false))
            {
                int id = node.Key;
                string text = (node.Parent == 0 ? "" : "     └  ") + UpgradeEditor.Address(tree, id) +
                    (node.Giant ? L("   Giant ", "   巨行星 ") : node.Parent == 0 ? L("   Rocky ", "   岩质 ") : L("   Moon ", "   卫星 ")) +
                    (node.Steps * .5).ToString("0.#") + "×" + (node.HasOverrides ? "   ◆" : "");
                var btn = Button(items, text, 0, () => Choose(id), key == id);
                if (key == id) selectedRow = (RectTransform)btn.transform;
            }
            if (selectedRow != null) SetupControls.ScrollToChild(list, selectedRow);
            if (full)
            {
                Button(items, L("Share this layout", "复制本系布局"), 0, () =>
                {
                    BeginPlanner();
                    ChooseRecipe(RecipeKind.Layout);
                    layoutText = recipe.Layout = SystemRecipe.ExportLayout(editor.Current);
                    scope.Remove(Selected);
                    plannerNote = L("Choose destination systems or export.", "请选择目标星系或导出。");
                });
                var row = SetupControls.Row(left);
                bool canAddPrimary = UpgradeEditor.CanAddPrimary(tree);
                Button(row, L("+ Rocky", "+ 岩质"), 0, () => Change(e => e.Planets.Add(0, false, 2)), enabled: canAddPrimary);
                Button(row, L("+ Giant", "+ 巨星"), 0, () => Change(e => e.Planets.Add(0, true, 2)), enabled: canAddPrimary);
            }
            if (center != null)
            {
                Line(center, body.Parent == 0 ? L("System   ·   schematic", "星系轨道   ·   结构示意") :
                    L("Moons of ", "卫星局部图   ·   母体 ") + UpgradeEditor.Address(tree, body.Parent), 32, DspTheme.Cyan, 18);
                var chart = SetupControls.Node(center, "Orbit schematic");
                chart.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;
                chart.gameObject.AddComponent<UpgradeOrbitView>().Bind(ui, tree, key, k => Act(() => Choose(k)));
                Line(center, L("Icons enlarged. Distances and phases are illustrative.", "图标放大，间距与相位仅示意。卫星视图采用独立比例。"),
                    44, DspTheme.Muted, 14);
                if (body.Parent != 0) Button(center, L("Go to parent", "返回母体"), 0, () => Choose(body.Parent));
                else if (full && !tree.Protected(body))
                    Button(center, L("+ Add moon here", "+ 为当前行星添加卫星"), 0,
                        () => Change(e => e.Planets.Add(key, false, Plan.NewMoonSteps(body))), true,
                        UpgradeEditor.CanAddMoon(tree, body));
                if (!full)
                    Line(center, L("Protected geometry. No body or orbit can move.", "已锁定天体结构与轨道。仅可调整允许的属性。"), 44, DspTheme.Amber);
            }
            if (right != null)
            {
                Line(right, L("Properties    /    ", "天体属性    /    ") + address, 34, DspTheme.Cyan, 18);
                DrawProperties(SetupControls.Scroll(right).content, edit, body, full);
            }
            Footer();
        }

        private static string StarLabel(StarChoice type) => type switch
        {
            StarChoice.Auto => L("Auto", "自动"),
            StarChoice.RandomMainSequence => L("Main sequence", "随机主序星"),
            StarChoice.BlackHole => L("Black hole", "黑洞"),
            StarChoice.WhiteDwarf => L("White dwarf", "白矮星"),
            StarChoice.RedGiant => L("Red giant", "红巨星"),
            StarChoice.BlueGiant => L("Blue giant", "蓝巨星"),
            StarChoice.AnyGiant => L("Any giant", "随机巨星"),
            StarChoice.NeutronStar => L("Neutron star", "中子星"),
            _ => type + L(" star", " 型")
        };

        private static void DrawProperties(RectTransform pane, HostEdit edit, DesignBody body, bool full)
        {
            int key = body.Key;
            var tree = edit.Planets;
            void Set(Action<DesignBody> update) => Change(e => update(e.Planets.Find(key)));
            if (picker != Picker.None)
            {
                Button(pane, L("← Properties", "← 返回属性"), 0, () => picker = Picker.None);
                switch (picker)
                {
                    case Picker.Member:
                        if (member < 0 || member >= edit.Members.Length) { picker = Picker.None; return; }
                        foreach (StarChoice option in UpgradeEditor.EligibleStarChoices(member))
                            Button(pane, StarLabel(option), 0, () => Change(e => UpgradeEditor.SetMember(e, member, option)),
                                option == edit.Members[member]);
                        break;
                    case Picker.Theme:
                        Button(pane, L("Auto", "自动选择"), 0, () => Set(b => b.ThemeId = 0), body.ThemeId == 0);
                        foreach (var option in ThemeCatalog.EligibleThemes(body.Giant, false))
                        {
                            if (!Plan.Source.EffectiveThemeIds.Contains(option.Id)) continue;
                            Button(pane, option.DisplayName + "   #" + option.Id, 0,
                                () => Set(b => b.ThemeId = option.Id), body.ThemeId == option.Id);
                        }
                        break;
                    case Picker.Spin:
                        foreach (BodyRotationChoice choice in Enum.GetValues(typeof(BodyRotationChoice)))
                        {
                            if (body.Giant && choice is BodyRotationChoice.TidalLocked or BodyRotationChoice.TidalLocked2 or BodyRotationChoice.TidalLocked4)
                                continue;
                            Button(pane, GalaxySetupPanel.RotationLabel(choice, zh), 0,
                                () => Set(b => b.Rotation = choice), choice == body.Rotation);
                        }
                        break;
                    case Picker.Parent:
                        foreach (var target in tree.Children(0))
                        {
                            string name = UpgradeEditor.Address(tree, target.Key);
                            string why = target.Key == body.Parent ? L("Current", "当前") :
                                target.GroupLocked ? L("Locked", "已锁定") : tree.Children(target.Key).Count >= 8 ?
                                L("Eight moons", "已满八颗") : !target.Giant && target.Steps < body.Steps ?
                                L("Moon too large", "卫星大于母体") : null;
                            Button(pane, name + "   " + target.Steps * .5 + "×   " + why, 0, () =>
                                Ask(L("Move this moon?", "更换卫星母体？"),
                                    UpgradeEditor.Address(tree, key) + " → " + name,
                                    () => Change(e => e.Planets.Reparent(key, target.Key))), enabled: why == null);
                        }
                        break;
                }
                return;
            }

            if (tree.Protected(body))
            {
                Line(pane, L("This group was locked in the original design.", "原设计已锁定该天体组。"), 54, DspTheme.Amber);
                return;
            }
            var original = Plan.Original(Selected).Planets;
            int oldIndex = original.EmissionOrder(false).FindIndex(n => n.Key == key);
            if (oldIndex >= 0)
                Line(pane, L("Original theme  ", "原档实际主题  ") +
                    ThemeCatalog.DisplayName(Plan.Source.Stars[Selected - 1].Bodies[oldIndex].ThemeId, zh), 36, DspTheme.Muted, 15);
            else Line(pane, L("New body · awaiting preview", "新增天体 · 等待预览"), 30, DspTheme.Success);
            UpgradeEditor.StepBounds(tree, body, out int minSteps, out int maxSteps);
            if (Plan.FixedMoonSize && body.Parent != 0)
            {
                minSteps = maxSteps = SizeChoices.MinimumHalfSteps;
                Line(pane, L("Layout 1 keeps moons at 1×.", "自然布局 1 的卫星固定为 1×。"), 32, DspTheme.Muted);
            }
            var size = SetupControls.Row(pane);
            Button(size, "−", 42, () => Set(b => b.Steps--), enabled: full && !body.Fixed && body.Steps > minSteps);
            Line(size, (body.Steps * .5).ToString("0.#") + "×", 32, DspTheme.Cyan, 19).alignment = TextAnchor.MiddleCenter;
            Button(size, "+", 42, () => Set(b => b.Steps++), enabled: full && !body.Fixed && body.Steps < maxSteps);
            Button(pane, L("Theme   ·   ", "主题设定   ·   ") +
                (body.ThemeId == 0 ? L("Auto", "自动") : ThemeCatalog.DisplayName(body.ThemeId, zh)),
                0, () => picker = Picker.Theme, enabled: Plan.Source.UsesNaturalLayout);
            Button(pane, L("Rotation   ·   ", "自转   ·   ") + GalaxySetupPanel.RotationLabel(body.Rotation, zh),
                0, () => picker = Picker.Spin);
            if (full)
            {
                if (body.Parent != 0)
                    Button(pane, L("Change parent", "更换母体"), 0, () => picker = Picker.Parent);
                else if (compact)
                    Button(pane, L("+ Add moon", "+ 添加卫星"), 0,
                        () => Change(e => e.Planets.Add(key, false, Plan.NewMoonSteps(body))),
                        enabled: UpgradeEditor.CanAddMoon(tree, body));
                var order = SetupControls.Row(pane);
                var siblings = tree.Children(body.Parent);
                Button(order, L("Move in", "前移"), 0, () => Change(e => e.Planets.Move(key, -1)), enabled: siblings[0] != body);
                Button(order, L("Move out", "后移"), 0, () => Change(e => e.Planets.Move(key, 1)), enabled: siblings.Last() != body);
            }
            if (!body.Giant)
            {
                Line(pane, L("Minerals · ", "矿脉 · ") + GalaxySetupPanel.VeinLabel((EVeinType)mineral, zh), 30, DspTheme.Cyan);
                var states = SetupControls.Row(pane);
                uint bit = 1u << mineral;
                for (int i = 0; i < 3; i++)
                {
                    int value = i;
                    Button(states, MineralState(value), 0, () => Set(b =>
                    {
                        b.IncludeVeins &= ~bit;
                        b.ExcludeVeins &= ~bit;
                        if (value == 1) b.IncludeVeins |= bit;
                        if (value == 2) b.ExcludeVeins |= bit;
                    }), MineralChoice(body, mineral) == i);
                }
                RectTransform row = null;
                for (int i = 1; i <= 14; i++)
                {
                    int id = i;
                    if (i % 2 == 1) row = SetupControls.Row(pane);
                    int mode = MineralChoice(body, id);
                    Button(row, (mode == 0 ? "· " : mode == 1 ? "+ " : "− ") +
                        GalaxySetupPanel.VeinLabel((EVeinType)id, zh), 0, () => mineral = id, id == mineral);
                }
                Line(pane, L("· Default   + Required   − Excluded. Actual quantities depend on scanning.",
                    "· 默认   + 必出   − 禁用。实际数量待重扫。"), 48, DspTheme.Muted, 14);
            }
            if (!full) return;
            if (body.Parent == 0)
                Button(pane, body.Giant ? L("Change to rocky", "改为岩质") : L("Change to giant", "改为巨行星"), 0, () =>
                    Ask(L("Change body type?", "改变天体类型？"),
                        L("Clears the theme and incompatible mineral and rotation settings.",
                        "将清除指定主题及不兼容的矿种和旋转规则。"), () => Set(b => { b.Giant = !b.Giant; b.ClearIncompatibleForRole(); })),
                    enabled: UpgradeEditor.CanToggleRole(tree, body));
            Button(pane, L("Remove body and moons", "移除天体及其卫星"), 0, () =>
                Ask(L("Remove these bodies?", "移除下列天体？"),
                    string.Join("   ·   ", tree.Nodes.Where(n => n.Key == key || n.Parent == key)
                        .Select(n => UpgradeEditor.Address(tree, n.Key))),
                    () => Change(e => e.Planets.Remove(key))), enabled: UpgradeEditor.CanRemove(tree, body),
                color: DspTheme.Danger);
        }

        private static int MineralChoice(DesignBody body, int id) =>
            (body.IncludeVeins & (1u << id)) != 0 ? 1 : (body.ExcludeVeins & (1u << id)) != 0 ? 2 : 0;
        private static string MineralState(int value) => value == 1 ? L("Required", "必出") :
            value == 2 ? L("Excluded", "禁用") : L("Default", "默认");
    }
}
