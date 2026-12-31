using System;
using System.Collections.Generic;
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
        private static SystemRecipe recipe;
        private static string layoutText, plannerNote;
        private static bool showTargets;
        private static ScrollRect settingsScroll, templateScroll, targetScroll;

        private static void BeginPlanner()
        {
            scope = new HashSet<int> { Selected };
            showTargets = false;
            layoutText = plannerNote = null;
            settingsScroll = templateScroll = targetScroll = null;
            ChooseRecipe(Plan.Source.UsesNaturalLayout && editor.State == Eligibility.Full ? RecipeKind.Industry : RecipeKind.Mining);
            page = Page.Planner;
        }

        private static void ChooseRecipe(RecipeKind kind)
        {
            settingsScroll = null;
            plannerNote = null;
            recipe = new SystemRecipe { Kind = kind, Layout = layoutText };
            if (kind == RecipeKind.Moons) { recipe.Size = Plan.FixedMoonSize ? 2 : 4; recipe.Quantity = 3; }
            if (kind == RecipeKind.Dyson) recipe.Primary = StarChoice.O;
            showTargets = false;
        }

        private static string RecipeTitle(RecipeKind kind) => kind switch
        {
            RecipeKind.Industry => L("Industrial worlds", "工业天堂"),
            RecipeKind.Mining => L("Mining district", "矿业星区"),
            RecipeKind.Dyson => L("Dyson heart", "戴森之心"),
            RecipeKind.Moons => L("Moon garden", "卫星乐园"),
            RecipeKind.Twin => L("Twin suns", "双日奇观"),
            RecipeKind.Supply => L("Resource coverage", "资源补全"),
            RecipeKind.Rebuild => L("Custom generation", "自定义再生成"),
            _ => L("Shared layout", "共享布局")
        };

        private static string SkipLabel(SkipReason skip) => skip switch
        {
            SkipReason.Planned => L("In draft", "草稿已修改"),
            SkipReason.InheritedDesign => L("Prior design", "已有设计"),
            SkipReason.Limited => L("Attributes only", "仅限属性"),
            SkipReason.Incompatible => L("Incompatible", "不适用"),
            SkipReason.NoChange => L("No change", "无变化"),
            SkipReason.Capacity => L("No room", "空间不足"),
            _ => L("Protected", "受保护")
        };

        private static ScrollRect ResumeList(Transform parent, ScrollRect old)
        {
            var list = SetupControls.Scroll(parent);
            if (old != null) list.content.anchoredPosition = old.content.anchoredPosition;
            return list;
        }

        private static void Planner()
        {
            var r = recipe;
            Line(window, L("Quick design    /    ", "快速改造    /    ") + RecipeTitle(r.Kind) +
                L("    ·    Apply to draft first. A single undo restores the whole batch.",
                    "    ·    先应用到草稿，可整批撤销。"), 36, DspTheme.Cyan, 18);
            var tabs = SetupControls.Row(window);
            Button(tabs, L("Current", "当前星系"), 0, () => scope = new HashSet<int> { Selected });
            var picks = SurveyShortlist.Current.For(Plan.Source.ContractSha256);
            Button(tabs, L("Shortlist", "候选清单") + " " + picks.Length, 0, () => scope = new HashSet<int>(picks), enabled: picks.Length > 0);
            Button(tabs, L("All systems", "全部星系"), 0, () => scope = new HashSet<int>(Plan.Index.Hosts.Select(h => h.Id)));
            Button(tabs, L("Clear selection", "取消全选"), 0, () => scope.Clear());
            bool slim = window.sizeDelta.x < 1060;
            if (slim) Button(tabs, showTargets ? L("Settings", "查看参数") : L("Targets", "选择目标"), 0, () => showTargets = !showTargets);

            MigrationPlan.Proposal draft = null;
            string issue = null;
            if (r.Kind == RecipeKind.Layout && string.IsNullOrEmpty(layoutText)) issue = L("Choose or import a layout.", "请选择或导入布局。");
            else if (r.Kind == RecipeKind.Supply && r.SupplyMask == 0) issue = L("Choose a mineral.", "请至少选择一种矿物。");
            else
            {
                try { draft = Plan.Propose(scope, r); }
                catch (Exception e) { issue = Friendly(e); }
            }
            var columns = SetupControls.Row(window);
            columns.GetComponent<LayoutElement>().flexibleHeight = 1;
            var choices = Pane(columns, "Recipes", slim ? 185 : 215);
            templateScroll = ResumeList(choices, templateScroll);
            var templates = templateScroll.content;
            foreach (RecipeKind kind in Enum.GetValues(typeof(RecipeKind)))
            {
                bool requiresStarEditing = kind == RecipeKind.Twin || kind == RecipeKind.Dyson;
                bool allowed = (!requiresStarEditing || Plan.AllowStellarEdits) &&
                    (Plan.Source.UsesNaturalLayout || kind == RecipeKind.Mining || kind == RecipeKind.Supply);
                Button(templates, RecipeTitle(kind), 0, () => ChooseRecipe(kind), kind == r.Kind, allowed);
            }
            if (!Plan.AllowStellarEdits)
                Line(templates, Plan.Source.UsesNaturalLayout ?
                    L("Native stars retained.", "本档保留原生单星。") : L("Fixed layout. Minerals only here.", "固定布局仅开放矿物模板。"), 64, DspTheme.Muted, 14);
            if (!slim || !showTargets)
            {
                settingsScroll = ResumeList(Pane(columns, "Recipe settings", 0), settingsScroll);
                RecipeSettings(settingsScroll.content, r);
            }
            if (!slim || showTargets)
            {
                var targets = Pane(columns, "Affected systems", 0);
                Line(targets, L("Select systems   ·   ", "点选星系   ·   ") + scope.Count, 28, DspTheme.Cyan);
                targetScroll = ResumeList(targets, targetScroll);
                foreach (var h in Plan.Index.Hosts)
                {
                    bool selected = scope.Contains(h.Id);
                    string status = StateLabel(State(h.Id));
                    if (selected && draft != null) status = draft.Skipped.TryGetValue(h.Id, out var skipped) ?
                        SkipLabel(skipped) : L("Will change", "将修改");
                    Button(targetScroll.content, (selected ? "✓ " : "") + Name(h.Id) + "  ·  " + status,
                        0, () => { if (!scope.Remove(h.Id)) scope.Add(h.Id); }, selected);
                }
            }
            if (issue != null) Line(window, issue, 46, DspTheme.Amber);
            else
            {
                string changed = L($"Change {draft.Edits.Count} systems    ·    Skip {draft.Skipped.Count}",
                    $"修改 {draft.Edits.Count} 系    ·    跳过 {draft.Skipped.Count} 系");
                string counts = L($"Bodies {draft.Before} → {draft.After}    Moons {draft.MoonsBefore} → {draft.MoonsAfter}    Giants {draft.GiantsBefore} → {draft.GiantsAfter}",
                    $"天体 {draft.Before} → {draft.After}    卫星 {draft.MoonsBefore} → {draft.MoonsAfter}    巨行星 {draft.GiantsBefore} → {draft.GiantsAfter}");
                Line(window, changed + "    ·    " + counts, slim ? 46 : 32, DspTheme.Success);
            }
            var footer = SetupControls.Row(window);
            Button(footer, L("Back", "返回"), 118, Back);
            Line(footer, L("Earlier designs are skipped.", "自动跳过原档设计和已修改星系。"), 38, DspTheme.Muted, 14);
            Button(footer, L("Review targets", "核对目标"), 168, () => ReviewRecipe(draft), true, draft?.Edits.Count > 0);
        }

        private static void ReviewRecipe(MigrationPlan.Proposal draft)
        {
            string header = RecipeTitle(draft.Recipe.Kind) + L($"    +{draft.Added} new   −{draft.Removed} removed",
                $"    新增 {draft.Added} 颗   移除 {draft.Removed} 颗");
            string lines = string.Join("\n", draft.Edits.Select(e => RecipeImpact(e, draft.Recipe.Kind)));
            if (draft.Skipped.Count > 0)
                lines += "\n" + L("Skipped", "跳过") + "    " + string.Join("   ·   ", draft.Skipped.GroupBy(s => s.Value)
                    .Select(g => SkipLabel(g.Key) + " " + g.Count()));
            string warning = draft.Removed == 0 ? "" : L("Replaces existing bodies. Their IDs can refer to different worlds.\n",
                "将替换原有天体，原编号可能对应新的星球。\n");
            Ask(L("Apply to draft?", "确认应用到草稿？"), header + "\n" + warning + lines, () =>
            {
                editor.ApplyProposal(draft);
                Session.ForgetPreview();
                filter = -2;
                search = "";
                drawer = compact;
                page = Page.Scope;
            });
        }

        private static string RecipeImpact(HostEdit edit, RecipeKind kind)
        {
            var before = Plan.Original(edit.HostId).Planets;
            var after = edit.Planets;
            string title = Name(edit.HostId) + L($"    Bodies {before.Nodes.Count} → {after.Nodes.Count}",
                $"    天体 {before.Nodes.Count} → {after.Nodes.Count}");
            var choices = new List<string>();
            if (edit.Members.Length != 0)
            {
                int prior = Plan.Source.Galactic?.ForHost(edit.HostId).Count ?? 1;
                choices.Add(L($"Stars {prior} → {edit.Members.Length} ", $"恒星 {prior} → {edit.Members.Length} ") +
                    string.Join(" + ", edit.Members.Select(StarLabel)));
            }
            if (kind == RecipeKind.Rebuild || kind == RecipeKind.Layout)
                choices.Add(L($"Moons {after.Nodes.Count(n => n.Parent != 0)}  ·  Giants {after.Nodes.Count(n => n.Giant)}",
                    $"卫星 {after.Nodes.Count(n => n.Parent != 0)}  ·  巨行星 {after.Nodes.Count(n => n.Giant)}"));
            else foreach (var node in after.EmissionOrder(false))
            {
                var previous = before.Find(node.Key);
                string name = UpgradeEditor.Address(after, node.Key);
                if (previous == null || previous.Steps != node.Steps)
                    choices.Add(name + "  " + (previous == null ? L("new ", "新增 ") : previous.Steps * .5 + "× → ") + node.Steps * .5 + "×");
                if (node.Rotation != BodyRotationChoice.Auto && previous?.Rotation != node.Rotation)
                    choices.Add(name + "  " + GalaxySetupPanel.RotationLabel(node.Rotation, zh));
                for (int i = 1; i <= 14; i++)
                    if ((node.IncludeVeins & (1u << i)) != 0)
                        choices.Add(name + "  + " + GalaxySetupPanel.VeinLabel((EVeinType)i, zh));
            }
            return title + (choices.Count == 0 ? "" : "\n    " + string.Join("    ·    ", choices));
        }

        private static void Stepper(Transform pane, string name, int value, int min, int max, Action<int> change,
            int step = 1, string formatted = null)
        {
            var row = SetupControls.Row(pane);
            Line(row, name + "    " + (formatted ?? value.ToString()), 34, DspTheme.Ink, 15);
            Button(row, "−", 36, () => change(Math.Max(min, value - step)), enabled: value > min);
            Button(row, "+", 36, () => change(Math.Min(max, value + step)), enabled: value < max);
        }

        private static void RecipeSettings(RectTransform pane, SystemRecipe r)
        {
            void Count(string label) => Stepper(pane, label, r.Quantity, 1, 8, n => r.Quantity = n);
            void Radius() => Stepper(pane, L("Size", "尺寸"), r.Size, 2, 10, n => r.Size = n, formatted: (r.Size * .5).ToString("0.#") + "×");
            void SelectStar(int member)
            {
                var options = UpgradeEditor.EligibleStarChoices(member).ToList();
                int index = options.IndexOf(member == 0 ? r.Primary : r.Companion);
                Stepper(pane, member == 0 ? L("Primary", "主星") : L("Companion", "伴星"), index, 0, options.Count - 1,
                    n => { if (member == 0) r.Primary = options[n]; else r.Companion = options[n]; }, formatted: StarLabel(options[index]));
            }
            switch (r.Kind)
            {
                case RecipeKind.Industry:
                    Line(pane, L("Enlarge the largest rocky primaries first. Add missing primaries without shrinking existing worlds.",
                        "优先放大已有的大型岩质主行星，数量不足时补建，不缩小原有行星。"), 78);
                    Count(L("Rocky primaries", "岩质主行星数")); Radius();
                    break;
                case RecipeKind.Mining:
                case RecipeKind.Supply:
                    bool mining = r.Kind == RecipeKind.Mining;
                    Line(pane, mining ? L("Require one mineral on the largest rocky bodies in each system, up to the chosen count.",
                        "每系优先在较大的岩质天体上设置矿种必出，最多选中指定数量。") :
                        L("Distribute required minerals across rocky bodies. At least one body per type in each target system.",
                            "将必出矿物分摊至岩质天体。每个目标星系内，每种至少指定一颗天体。"), 82);
                    if (mining) Count(L("Bodies per system", "每系最多天体数"));
                    RectTransform row = null;
                    for (int i = 1; i <= 14; i++)
                    {
                        if (i % 2 == 1) row = SetupControls.Row(pane);
                        int id = i;
                        Button(row, GalaxySetupPanel.VeinLabel((EVeinType)i, zh), 0, () =>
                        {
                            if (mining) r.Mineral = id; else r.SupplyMask ^= 1u << id;
                        }, mining ? r.Mineral == id : (r.SupplyMask & (1u << id)) != 0);
                    }
                    break;
                case RecipeKind.Dyson:
                    Line(pane, L("Choose the primary star and enlarge the first rocky primary for 1:1 tidal lock. Review actual orbits before creating a copy.",
                        "指定主星，扩建第一颗岩质主行星并设为 1:1 潮汐锁定。创建副本前请核对实际轨道。"), 96);
                    SelectStar(0); Radius();
                    break;
                case RecipeKind.Moons:
                    Line(pane, L("Add moons to one gas giant per system. Add a new giant if no single parent has enough slots.",
                        "每系为一颗巨行星增加卫星。没有合适母体时，新增一颗巨行星。"), 78);
                    Count(L("New moons", "新增卫星数"));
                    if (Plan.FixedMoonSize) Line(pane, L("Layout 1 moons stay at 1×.", "布局 1 卫星固定为 1×。"), 42); else Radius();
                    break;
                case RecipeKind.Twin:
                    Line(pane, L("Turn eligible single stars into binaries. Skip existing multiple stars.",
                        "将符合条件的单星改造为双星，保留已有多星系统。"), 72);
                    SelectStar(0); SelectStar(1);
                    break;
                case RecipeKind.Rebuild: GenerationSettings(pane, r); break;
                case RecipeKind.Layout: LayoutSettings(pane); break;
            }
        }

        private static void LayoutSettings(RectTransform pane)
        {
            Line(pane, L("Copy body choices and explicit stellar choices. Each target keeps its own seed. Imported layouts only create drafts.",
                "复制天体布局和指定恒星。每系保留自己的种子。导入内容仅用于预览草稿。"), 82);
            Button(pane, L("Use selected system", "使用当前星系布局"), 0, () =>
            {
                layoutText = recipe.Layout = SystemRecipe.ExportLayout(editor.Current);
                scope.Remove(Selected);
                plannerNote = L("Choose destination systems.", "请选择目标星系。");
            }, enabled: editor.Editable);
            Button(pane, L("Copy layout to clipboard", "复制布局到剪贴板"), 0, () =>
            {
                GUIUtility.systemCopyBuffer = SystemRecipe.ExportLayout(editor.Current);
                plannerNote = L("Layout copied without a seed or save name.", "布局已复制，不含种子和存档名。");
            }, enabled: editor.Editable);
            Button(pane, L("Import clipboard layout", "从剪贴板导入布局"), 0, () =>
            {
                var incoming = SystemRecipe.ReadLayout(GUIUtility.systemCopyBuffer);
                layoutText = recipe.Layout = SystemRecipe.ExportLayout(incoming);
                plannerNote = L("Imported. Review the targets.", "已导入，请核对目标。");
            });
            if (plannerNote != null) Line(pane, plannerNote, 48, DspTheme.Success);
            if (!string.IsNullOrEmpty(layoutText))
            {
                var pattern = SystemRecipe.ReadLayout(layoutText);
                Line(pane, L($"Bodies {pattern.Planets.Nodes.Count}   ·   Star choices {pattern.Members.Length}",
                    $"天体 {pattern.Planets.Nodes.Count} 颗   ·   指定恒星 {pattern.Members.Length} 颗"), 40);
            }
        }

        private static void GenerationSettings(RectTransform pane, SystemRecipe r)
        {
            Line(pane, L("Replace the selected layouts under their original rules. Percentages are probabilities per draw.",
                "按原生成规则替换所选布局。百分比为每次抽取概率。"), 68, DspTheme.Amber);
            Stepper(pane, L("Minimum primaries", "最少主行星"), r.MinPlanets, Math.Max(1, (r.MaxMoons + 7) / 8), r.MaxPlanets, n => r.MinPlanets = n);
            Stepper(pane, L("Maximum primaries", "最多主行星"), r.MaxPlanets, r.MinPlanets, Math.Min(16, 32 - r.MaxMoons), n => r.MaxPlanets = n);
            Stepper(pane, L("Minimum moons", "最少卫星"), r.MinMoons, 0, r.MaxMoons, n => r.MinMoons = n);
            Stepper(pane, L("Maximum moons", "最多卫星"), r.MaxMoons, r.MinMoons, Math.Min(8 * r.MinPlanets, 32 - r.MaxPlanets), n => r.MaxMoons = n);
            Stepper(pane, L("Min. rocky size", "最小岩质尺寸"), r.MinSize, 2, r.MaxSize, n => r.MinSize = n, formatted: r.MinSize * .5 + "×");
            Stepper(pane, L("Max. rocky size", "最大岩质尺寸"), r.MaxSize, r.MinSize, 10, n => r.MaxSize = n, formatted: r.MaxSize * .5 + "×");
            if (Plan.FixedMoonSize) Line(pane, L("Layout 1 moons stay at 1×.", "布局 1 卫星固定为 1×。"), 36, DspTheme.Muted);
            Stepper(pane, L("Giant %", "巨行星 %"), r.Giants, 0, 100, n => r.Giants = n, 5);
            if (Plan.AllowStellarEdits)
            {
                Button(pane, r.ChangeStars ? L("Regenerate stars", "重新生成恒星组") : L("Keep stars", "保留恒星组"),
                    0, () => r.ChangeStars = !r.ChangeStars, r.ChangeStars);
                if (r.ChangeStars)
                {
                    Stepper(pane, L("Binary %", "双星 %"), r.Double, 0, 100 - r.Triple, n => r.Double = n, 5);
                    Stepper(pane, L("Triple %", "三星 %"), r.Triple, 0, 100 - r.Double, n => r.Triple = n, 5);
                }
            }
            var themes = ThemeCatalog.EligibleThemes(false, false).Select(t => t.Id)
                .Where(id => Plan.Source.EffectiveThemeIds.Contains(id)).Prepend(0).ToList();
            Stepper(pane, L("Rocky theme", "岩质主题"), themes.IndexOf(r.Theme), 0, themes.Count - 1,
                n => r.Theme = themes[n], formatted: Theme(r.Theme));
            if (r.Theme != 0) Stepper(pane, L("Theme %", "指定主题 %"), r.ThemePercent, 0, 100, n => r.ThemePercent = n, 5);
            Stepper(pane, L("Rotation", "自转"), (int)r.Rotation, 0, (int)BodyRotationChoice.ClockwiseRotate,
                n => r.Rotation = (BodyRotationChoice)n, formatted: GalaxySetupPanel.RotationLabel(r.Rotation, zh));
            if (r.Rotation != BodyRotationChoice.Auto)
                Stepper(pane, L("Rotation %", "指定自转 %"), r.RotationPercent, 0, 100, n => r.RotationPercent = n, 5);
            Stepper(pane, L("Variation", "变化序号"), r.Variation, 0, 999, n => r.Variation = n);
        }
    }
}
