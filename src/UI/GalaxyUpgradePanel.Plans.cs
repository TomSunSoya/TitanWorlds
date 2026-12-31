using System;
using System.Linq;
using TitanWorlds.Migration;
using UnityEngine;
using UnityEngine.UI;
using Session = TitanWorlds.Migration.MigrationSession;
using Draft = TitanWorlds.Migration.UpgradePlanStore.Draft;

namespace TitanWorlds.UI
{
    internal static partial class GalaxyUpgradePanel
    {
        private static UpgradePlanStore.Inventory savedPlans;
        private static Draft comparisonA, comparisonB;
        private static string planName = "", planNote = "";
        private static bool draftPending, draftFailed;
        private static float autosaveAt;
        private static Text draftStatus;

        private static void MarkDraftDirty()
        {
            draftPending = true;
            autosaveAt = Time.unscaledTime + 0.8f;
        }

        private static string DraftStatus() => draftFailed ? L("Autosave failed · Save a plan", "自动保存失败，请手动保存方案") :
            draftPending ? L("Saving draft…", "正在保存草稿…") :
            Plan.Revision > 0 ? L("Draft saved", "草稿已保存") : L("Draft", "草稿");

        private static void FlushDraft()
        {
            if (!draftPending || editor == null || editor.Plan != Plan || Plan == null || Session.Busy ||
                Session.Reading || Session.Candidate != null || Session.Verified != null) return;
            draftPending = false;
            try
            {
                // Saving a draft is local configuration only. Verification of
                // the complete input pair remains mandatory before restoring it.
                Session.Plans(false).Save(editor, "Auto", "", automatic: true);
                draftFailed = false;
            }
            catch (Exception ex)
            {
                draftFailed = true;
                Plugin.TitanWorldsPlugin.SafeLogWarning("TW_DRAFT_SAVE " + ex.GetType().Name);
            }
            if (draftStatus != null)
            {
                draftStatus.text = Plan.Changes.Count + L(" edited  ·  ", " 个星系已修改 · ") + DraftStatus();
                draftStatus.color = draftFailed ? DspTheme.Amber : DspTheme.Muted;
            }
        }

        private static void OpenPlans()
        {
            FlushDraft();
            savedPlans = Session.Plans(false).List(Plan);
            comparisonA = comparisonB = null;
            planName = planNote = "";
            page = Page.Plans;
        }

        private static string PlanTitle(Draft item) => item == null ? L("Current draft", "当前草稿") :
            item.Automatic ? L("Auto", "自动保存") : item.Name;

        private static void SavePlan()
        {
            var store = Session.Plans(true);
            var created = store.Save(editor, planName, planNote);
            savedPlans = store.List(Plan);
            comparisonB = savedPlans.Items.Single(d => d.Id == created.Id);
            planName = planNote = "";
        }

        private static void LoadPlan(Draft item)
        {
            bool changedProtection = !item.Data.Marks || Plan.Capture().Locked.Except(item.Data.Locked).Any();
            string warning = changedProtection ? L("\nCheck protection. Manual locks can change and names or pins may allow attribute edits.",
                "\n注意保护设置。手动锁可能改变，命名或标记的星系可能允许修改属性。") : "";
            Ask(L("Replace the draft?", "替换当前草稿？"), PlanTitle(item) +
                L($"    ·    {item.Data.Edits.Length} systems    ·    {item.Data.Locked.Length} locks",
                    $"    ·    {item.Data.Edits.Length} 系修改    ·    {item.Data.Locked.Length} 个锁定") +
                warning + L("\nYou can undo this. Review again before creating a copy.",
                    "\n可撤销本次载入。创建副本前必须重新核对。"), () =>
            {
                Session.Plans(true).Restore(editor, item);
                Session.ForgetPreview();
                search = "";
                filter = -1;
                drawer = compact;
                savedPlans = null;
                comparisonA = comparisonB = null;
                page = Page.Scope;
            });
        }

        private static void PlansPage()
        {
            Line(window, L("Plans for this exact save   ·   choose A and B to compare, or restore a draft.",
                "仅列出与本次主副档和伴随档完全匹配的方案。选择 A、B 对比，或载入草稿。"), 40, DspTheme.Cyan, 17);
            var row = SetupControls.Row(window);
            ui.Input(row, planName, L("Plan name", "方案名称"), 36, v => planName = v);
            ui.Input(row, planNote, L("Note (optional)", "备注（可选）"), 120, v => planNote = v);
            Button(row, L("Save as new", "另存新方案"), 144, SavePlan, true);
            if (savedPlans.Invalid > 0)
                Line(window, L("Unreadable plans skipped   ", "已跳过无法读取的方案   ") + savedPlans.Invalid, 32, DspTheme.Amber);
            var cols = SetupControls.Row(window);
            cols.GetComponent<LayoutElement>().flexibleHeight = 1;
            var list = SetupControls.Scroll(Pane(cols, "Saved plans", 0)).content;
            void Item(Draft item)
            {
                var card = SetupControls.Column(list, "Local plan", 3);
                string title = PlanTitle(item);
                if (item != null) title += "    ·    " + item.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                Line(card, title, 44, DspTheme.Cyan);
                if (!string.IsNullOrEmpty(item?.Note)) Line(card, item.Note, 72, DspTheme.Muted, 14);
                var actions = SetupControls.Row(card);
                Line(actions, (item == null ? Plan.Changes.Count : item.Data.Edits.Length) + L(" edits", " 系修改"), 34);
                Button(actions, "A", 42, () => comparisonA = item, item == comparisonA);
                Button(actions, "B", 42, () => comparisonB = item, item == comparisonB);
                if (item != null) Button(actions, L("Restore", "载入"), 84, () => LoadPlan(item));
            }
            Item(null);
            foreach (Draft item in savedPlans.Items) Item(item);
            var pane = SetupControls.Scroll(Pane(cols, "Plan comparison", 0)).content;
            var a = comparisonA?.Data ?? Plan.Capture();
            var b = comparisonB?.Data ?? Plan.Capture();
            Line(pane, "A    " + PlanTitle(comparisonA) + "\nB    " + PlanTitle(comparisonB), 64, DspTheme.Cyan, 17);
            Totals(pane, UpgradeTotals.Measure(Plan.Source, a.Edits), UpgradeTotals.Measure(Plan.Source, b.Edits));
            Line(pane, L("Manual locks  ", "手动锁  ") + a.Locked.Length + " → " + b.Locked.Length);
            string ProtectionName(bool marks) => marks ? L("Protect", "保护") : L("Limit", "受限");
            Line(pane, L("Names and pins  ", "命名和标记  ") + ProtectionName(a.Marks) + " → " + ProtectionName(b.Marks), 40);
            var first = a.Edits.ToDictionary(e => e.HostId, e => e.ToJson().ToJson());
            var second = b.Edits.ToDictionary(e => e.HostId, e => e.ToJson().ToJson());
            foreach (int id in first.Keys.Union(second.Keys).OrderBy(id => id))
            {
                first.TryGetValue(id, out var left);
                second.TryGetValue(id, out var right);
                if (left != right) Line(pane, (left == null ? "B" : right == null ? "A" : "A ≠ B") + "    " + Name(id), 36);
            }
            var footer = SetupControls.Row(window);
            Button(footer, L("Back to draft", "返回草稿"), 150, Back);
            Line(footer, L("Drafts never appear in the save list.", "方案仅用于编辑，不会出现在游戏存档列表里。"), 36, DspTheme.Muted, 14);
        }

        private static void Totals(Transform pane, UpgradeTotals a, UpgradeTotals b)
        {
            void Pair(string en, string cn, int x, int y) =>
                Line(pane, L(en, cn) + "      " + x + "  →  " + y, 32, x == y ? DspTheme.Muted : DspTheme.Ink);
            Pair("Systems", "星系", a.Systems, b.Systems);
            Pair("Multiple stars", "多星系统", a.Multiple, b.Multiple);
            Pair("Primary planets", "主行星", a.Primaries, b.Primaries);
            Pair("Moons", "卫星", a.Moons, b.Moons);
            Pair("Gas giants", "巨行星", a.Giants, b.Giants);
            Pair("5× rocky bodies", "5× 岩质天体", a.Large, b.Large);
            Pair("Explicit themes", "指定主题天体", a.Themes, b.Themes);
            Pair("Rotation overrides", "指定自转天体", a.Rotations, b.Rotations);
            Pair("Bodies with required minerals", "指定必出矿物的天体", a.Required, b.Required);
            Pair("Bodies with excluded minerals", "指定禁用矿物的天体", a.Excluded, b.Excluded);
        }
    }
}
