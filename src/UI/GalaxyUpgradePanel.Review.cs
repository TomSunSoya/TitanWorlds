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
        private static string copyLabel = "";

        private static string Theme(int id) => id == 0 ? L("Auto", "自动") : ThemeCatalog.DisplayName(id, zh);

        private static IEnumerable<string> DescribeRules(DesignBody a, DesignBody b)
        {
            if (a == null || a.Steps != b.Steps)
                yield return L("Size ", "尺寸 ") + (a == null ? "" : a.Steps * .5 + "× → ") + b.Steps * .5 + "×";
            if (a == null || a.Giant != b.Giant)
                yield return b.Giant ? L("Giant", "巨行星") : L("Rocky", "岩质");
            if (a == null || a.ThemeId != b.ThemeId)
                yield return L("Theme rule  ", "主题设定  ") + (a == null ? "" : Theme(a.ThemeId) + " → ") + Theme(b.ThemeId);
            if (a == null || a.Rotation != b.Rotation)
                yield return L("Rotation  ", "自转  ") + (a == null ? "" : GalaxySetupPanel.RotationLabel(a.Rotation, zh) + " → ") +
                    GalaxySetupPanel.RotationLabel(b.Rotation, zh);
            for (int v = 1; v <= 14; v++)
            {
                int before = a == null ? 0 : MineralChoice(a, v), after = MineralChoice(b, v);
                if (before == after) continue;
                yield return GalaxySetupPanel.VeinLabel((EVeinType)v, zh) + "   " + MineralState(before) + " → " + MineralState(after);
            }
        }

        private static void DescribeHost(RectTransform pane, int id, P2Contract target)
        {
            var a = Plan.Original(id);
            var b = target.Edits.For(id);
            int oldStars = Plan.Source.Galactic?.ForHost(id).Count ?? 1;
            int newStars = target.Galactic?.ForHost(id).Count ?? 1;
            var old = a.Planets.EmissionOrder(false);
            var next = b.Planets.EmissionOrder(false);
            Line(pane, Name(id), 38, DspTheme.Cyan, 20);
            Line(pane, L("Stars ", "恒星 ") + oldStars + " → " + newStars +
                L("     Bodies ", "    天体 ") + old.Count + " → " + next.Count +
                L("     Rescan ", "    重扫 ") + next.Count, 36);
            if (Plan.Index.Get(id).Hives > 0)
                Line(pane, L("Verified unchanged geometry and eight hive orbits.", "已核对天体几何与八条巢穴轨道不变。"), 42, DspTheme.Success);
            for (int i = 0; i < Math.Max(a.Members.Length, b.Members.Length); i++)
            {
                string prior = i < a.Members.Length ? StarLabel(a.Members[i]) : L("Inherited", "继承");
                string after = i < b.Members.Length ? StarLabel(b.Members[i]) : L("Inherited", "继承");
                if (prior != after) Line(pane, (char)('A' + i) + "   " + prior + " → " + after, 32);
            }
            foreach (var previous in old)
                if (b.Planets.Find(previous.Key) == null)
                    Line(pane, L("Removed   ", "已移除   ") + UpgradeEditor.Address(a.Planets, previous.Key), 32, DspTheme.Danger);
            for (int j = 0; j < next.Count; j++)
            {
                var node = next[j];
                int i = old.FindIndex(item => item.Key == node.Key);
                BodyContract before = i < 0 ? null : Plan.Source.Stars[id - 1].Bodies[i];
                BodyContract after = target.Stars[id - 1].Bodies[j];
                string prefix = i < 0 ? L("New", "新增") : UpgradeEditor.Address(a.Planets, node.Key);
                var lines = DescribeRules(i < 0 ? null : old[i], node).ToList();
                if (before == null || before.ThemeId != after.ThemeId || lines.Count > 0)
                    lines.Add(L("Resolved theme  ", "实际主题  ") + (before == null ? "" : Theme(before.ThemeId) + " → ") + Theme(after.ThemeId));
                if (before == null || before.OrbitRadiusAu != after.OrbitRadiusAu || before.OrbitalPeriodSeconds != after.OrbitalPeriodSeconds)
                    lines.Add((node.Parent == 0 ? L("Stellar orbit  ", "距恒星或重心  ") : L("Parent orbit  ", "距母体  ")) +
                        (before == null ? "" : before.OrbitRadiusAu.ToString("G6") + " → ") + after.OrbitRadiusAu.ToString("G6") + " AU");
                if (before != null && (before.GenSeed != after.GenSeed || before.InfoSeed != after.InfoSeed))
                    lines.Add(L("Generation seeds change", "生成种子改变"));
                if (before != null && i == j && old[i].Parent == node.Parent && lines.Count == 0) continue;
                int key = node.Key;
                Button(pane, prefix + "   →   " + UpgradeEditor.Address(b.Planets, key) + "      " + L("Edit", "定位编辑"), 0, () =>
                {
                    Session.ForgetPreview();
                    editor.Pick(id, key);
                    picker = Picker.None;
                    drawer = compact;
                    page = Page.Design;
                });
                foreach (string line in lines) Line(pane, "  " + line, 34, DspTheme.Ink, 15);
            }
        }

        private static void Confirm()
        {
            var target = Session.PreviewWorld;
            if (target == null || Plan.Changes.Count == 0 && !Plan.ImportingVanilla)
            {
                page = Page.Scope;
                Scope();
                return;
            }
            if (!Plan.Changes.ContainsKey(reviewHost)) reviewHost = 0;
            int count = Plan.Changes.Count;
            int scans = Plan.Changes.Keys.Sum(id => target.Stars[id - 1].Bodies.Length);
            string summary = count + L(" systems changed   ·   ", " 个星系有变更   ·   ") + scans +
                L(" bodies to scan   ·   ", " 颗需重扫   ·   ") + (target.Stars.Length - count) +
                L(" systems retained", " 个星系保留");
            Line(window, summary, 38, DspTheme.Success, 19);
            if (Session.HasCompanion)
                Line(window, L("DSPModSave · The original companion will be copied byte for byte.",
                    "DSPModSave · 将逐字节复制原伴随档。"), 36, DspTheme.Cyan);
            if (count == 0)
                Line(window, L("Convert as-is. All native systems, scans and progress stay in place. Only the copy needs Titan Worlds.",
                    "原样迁移，保留原版星系、扫描和进度。仅新副本需要 Titan Worlds。"), 48, DspTheme.Cyan);
            else if (Plan.Source.IsVanillaOverlay)
                Line(window, L("Selected native systems are rebuilt. Even a single edit can change their orbits, themes and deposits.",
                    "选中的原版星系将按新布局重建。即使只调整一条规则，也可能改变本系轨道、主题和矿物。"), 48, DspTheme.Amber);
            else Line(window, L("A mineral edit can also change other deposits on that planet. Quantities are known only after rescanning.",
                "调整一种矿物也可能改变同一星球上其他矿物的数量和位置。实际数量需重扫后确认。"), 48, DspTheme.Amber);
            var columns = SetupControls.Row(window);
            columns.GetComponent<LayoutElement>().flexibleHeight = 1;
            var left = SetupControls.Scroll(Pane(columns, "Changed hosts", compact ? 200 : 270));
            Button(left.content, L("Whole galaxy", "全银河对比"), 0, () => reviewHost = 0, reviewHost == 0);
            Line(left.content, L("Edited systems", "已修改的星系"), 32, DspTheme.Cyan);
            foreach (int id in Plan.Changes.Keys)
            {
                var item = Button(left.content, Name(id), 0, () => reviewHost = id, id == reviewHost);
                if (id == reviewHost) SetupControls.ScrollToChild(left, (RectTransform)item.transform);
            }
            var comparison = SetupControls.Scroll(Pane(columns, "Before and after", 0)).content;
            if (reviewHost == 0)
            {
                Line(comparison, L("Original   →   Proposed copy", "原档   →   计划副本"), 42, DspTheme.Cyan, 19);
                Totals(comparison, UpgradeTotals.Measure(Plan.Source), UpgradeTotals.Measure(target));
                Line(comparison, L("These are design counts. Check known mineral coverage after restart.",
                    "此处统计设计规则，重启验证后可查看已知矿物覆盖情况。"), 52, DspTheme.Muted);
            }
            else DescribeHost(comparison, reviewHost, target);
            var footer = SetupControls.Row(window);
            Button(footer, L("Back to plan", "返回计划"), 158, Back);
            ui.Input(footer, copyLabel, L("Optional copy label · 16 characters", "副本名（可选，最多 16 字）"),
                UpgradeDescription.LabelLength, value => copyLabel = value);
            Button(footer, L("Prepare copy", "准备副本"), 180, () =>
            {
                string label = UpgradeDescription.CheckLabel(copyLabel);
                string named = label.Length == 0 ? L("Automatic name", "自动命名") : MigrationFiles.FinalPrefix + label + "-…";
                Ask(L("Prepare a separate copy?", "确认创建独立副本？"), Session.Slot + "   →   " + named + "\n" + summary + "\n" +
                    L("Restart DSP to verify. The original stays playable. Older plugins cannot read upgraded saves.",
                    "需要重启游戏以验证副本。原档仍可独立读取，旧插件不能读取升级格式。"), () => Session.StartNamed(label));
            }, true);
        }
    }
}
