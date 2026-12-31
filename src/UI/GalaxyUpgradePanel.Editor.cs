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
        private enum Picker { None, Theme, Spin, Parent, Member }
        private static Picker picker;
        private static int filter = -1, member;
        private static string search = "";
        private static bool drawer;
        private static int Selected => editor.Host;
        private static Eligibility State(int id) => Plan.Index.Get(id).Classify(Plan.ProtectMarks);
        private static string Name(int id) => "#" + id + "  " + Session.Systems[id - 1].Name;

        private static string StateLabel(Eligibility state) => state switch
        {
            Eligibility.Full => L("Editable", "可编辑"),
            Eligibility.Limited => L("Limited", "受限"),
            Eligibility.Protected => L("Protected", "已保护"),
            Eligibility.Busy => L("In use", "暂不可改"),
            _ => L("Unknown", "证据不足")
        };

        private static Color Status(int id) => State(id) switch
        {
            Eligibility.Limited => DspTheme.Amber,
            Eligibility.Full => DspTheme.Success,
            Eligibility.Protected => DspTheme.Muted,
            Eligibility.Busy => DspTheme.Danger,
            _ => new Color(.83f, .72f, 1)
        };

        private static string Reason(HostDependencies host)
        {
            if (host.Reasons == Protection.None) return L("No recorded visit or protected dependency. A remote scan can already show resources.",
                "未记录到访或受保护依赖。自动扫描可能已经显示资源。");
            string[] names = zh ? new[] { "出生", "已到访", "玩家所在", "工厂", "地表变动", "戴森工程", "物流", "导航",
                "已命名", "已标记", "太空巢穴", "中继站", "地面基地", "在途种子", "战斗", "运输中", "警告",
                "未解析引用", "手动锁定", "旧版卫星大于岩质母体", "固定布局" } : new[] { "Home", "Visited", "Current location", "Factory", "Surface change",
                "Dyson project", "Logistics", "Navigation", "Named", "Pinned", "Hive", "Relay", "Ground base",
                "Seed in transit", "Battle", "Transit", "Warning", "Unresolved", "Locked", "Legacy moon larger than rocky parent", "Fixed layout" };
            var reasons = new List<string>();
            for (int i = 0; i < names.Length; i++)
                if (((int)host.Reasons & (1 << i)) != 0) reasons.Add(names[i]);
            return string.Join(" · ", reasons);
        }

        private static RectTransform Pane(Transform parent, string name, float width)
        {
            var pane = SetupControls.Column(parent, name, 6);
            var layout = pane.gameObject.AddComponent<LayoutElement>();
            layout.flexibleWidth = width == 0 ? 1 : 0;
            if (width != 0) layout.minWidth = layout.preferredWidth = width;
            pane.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(12, 12, 12, 12);
            ui.Frame(pane, DspTheme.CardFill, DspTheme.CardBorder);
            return pane;
        }

        private static void Workspace(out RectTransform left, out RectTransform center, out RectTransform right)
        {
            var row = SetupControls.Row(window);
            var box = row.GetComponent<LayoutElement>();
            box.minHeight = 155;
            box.flexibleHeight = 1;
            row.GetComponent<HorizontalLayoutGroup>().spacing = 12;
            float width = window.sizeDelta.x;
            left = Pane(row, "Navigator", width > 1360 ? 280 : width < 900 ? 202 : 232);
            center = !compact || !drawer ? Pane(row, "Projection", 0) : null;
            right = !compact || drawer ? Pane(row, "Inspector", compact ? 0 : width > 1360 ? 384 : 336) : null;
        }

        private static void Toolbar(string caption)
        {
            var row = SetupControls.Row(window);
            Line(row, caption, 36, DspTheme.Cyan, 18);
            if (compact) Button(row, drawer ? L("Map", "图示") : L("Details", "详情"), 90, () => drawer = !drawer);
            Button(row, L("Undo", "撤销"), 85, () => Travel(false), enabled: editor.CanUndo);
            Button(row, L("Redo", "重做"), 85, () => Travel(true), enabled: editor.CanRedo);
        }

        private static void Travel(bool forward)
        {
            editor.Travel(forward);
            Session.ForgetPreview();
            picker = Picker.None;
            if (!editor.Editable) page = Page.Scope;
        }

        private static void Pick(int id)
        {
            editor.Pick(id);
            picker = Picker.None;
            if (compact) drawer = true;
        }

        private static void Footer()
        {
            var row = SetupControls.Row(window);
            if (page == Page.Design)
                Button(row, L("← Galaxy", "← 返回银河"), 144, () => { drawer = false; Back(); });
            else
                Button(row, L("Change save", "更换存档"), 135, () =>
                {
                    FlushDraft();
                    Session.RefreshJobs();
                    page = Page.Source;
                });
            int count = Plan.Changes.Count;
            draftStatus = Line(row, count + L(" edited  ·  ", " 个星系已修改 · ") + DraftStatus(),
                36, draftFailed ? DspTheme.Amber : DspTheme.Muted, 15);
            if (count > 0 && window.sizeDelta.x > 850)
                Button(row, L("Clear plan", "清空计划"), 128, () => Ask(L("Clear all edits?", "清除全部变更？"),
                    string.Join("\n", Plan.Changes.Keys.Select(Name)), () => { editor.Discard(true); Session.ForgetPreview(); }));
            Button(row, count == 0 && Plan.ImportingVanilla ? L("Convert as-is", "原样迁移") : L("Review changes", "核对差异"), 172, () =>
            {
                FlushDraft();
                Session.PreviewChanges();
                page = Page.Review;
                reviewHost = 0;
            }, true, count > 0 || Plan.ImportingVanilla);
        }

        private static void Scope()
        {
            var hosts = Plan.Index.Hosts;
            var host = Plan.Index.Get(Selected);
            Toolbar(L("Galaxy    /    ", "银河    /    ") + Name(Selected) + "    ·    " + StateLabel(editor.State));
            Workspace(out var left, out var center, out var right);
            var query = SetupControls.Row(left);
            var input = ui.Input(query, search, L("ID or name", "编号或名称"), 48, value => search = value);
            Button(query, L("Find", "查找"), 64, () => search = input.text.Trim());
            var switches = SetupControls.Row(left);
            Button(switches, L("All", "全部"), 0, () => { search = ""; filter = -1; }, filter == -1);
            Button(switches, L("Edited", "已改"), 0, () => filter = -2, filter == -2);
            if (SurveyShortlist.Current.For(Plan.Source.ContractSha256).Length > 0)
                Button(switches, L("List", "候选"), 0, () => filter = -3, filter == -3);
            var scroll = SetupControls.Scroll(left);
            RectTransform focus = null;
            int found = 0;
            foreach (var item in hosts)
            {
                int id = item.Id;
                bool edited = Plan.Changes.ContainsKey(id);
                if (filter == -2 && !edited || filter == -3 && !SurveyShortlist.Current.Contains(Plan.Source.ContractSha256, id) ||
                    filter >= 0 && (int)State(id) != filter) continue;
                if (search.Length > 0 && id.ToString() != search.TrimStart('#') &&
                    Session.Systems[id - 1].Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                found++;
                var btn = Button(scroll.content, (edited ? "◆ " : "") + Name(id) + " · " + StateLabel(State(id)),
                    0, () => Pick(id), id == Selected, color: Status(id));
                if (id == Selected) focus = (RectTransform)btn.transform;
            }
            if (found == 0) Line(scroll.content, L("No matches", "没有匹配项"), 40);
            else if (focus != null) SetupControls.ScrollToChild(scroll, focus);
            if (center != null)
            {
                var legend = SetupControls.Row(center);
                foreach (Eligibility value in Enum.GetValues(typeof(Eligibility)))
                {
                    int n = hosts.Count(h => State(h.Id) == value);
                    Button(legend, StateLabel(value) + " " + n, 0, () => filter = (int)value, filter == (int)value);
                }
                var map = SetupControls.Node(center, "Saved systems");
                map.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;
                map.gameObject.AddComponent<UpgradeStarMap>().BindUpgrade(Session.Systems, view, Selected,
                    id => Act(() => Pick(id)), Status, Plan.Changes.ContainsKey);
                int scanned = hosts.Count(h => h.Scanned > 0 && State(h.Id) is Eligibility.Full or Eligibility.Limited);
                Line(center, L("Scanned and eligible  ", "有扫描记录且可编辑  ") + scanned +
                    L("    ·    ◆ edited   /   Drag to rotate", "    ·    ◆ 有修改    /    拖动旋转"), 42, DspTheme.Muted, 14);
            }
            if (right != null)
            {
                Line(right, Name(Selected), 34, Status(Selected), 19);
                var info = SetupControls.Scroll(right).content;
                Line(info, Reason(host), 58, Status(Selected));
                Line(info, L("Scanned ", "已扫描 ") + host.Scanned + "/" + host.Bodies +
                    L("     Factories ", "     工厂 ") + host.Factories);
                Line(info, L("Hives ", "巢穴 ") + host.Hives + L("   Bases ", "   基地 ") + host.Bases +
                    L("   Seeds ", "   种子 ") + host.Tinders);
                if (host.Hives != 0)
                {
                    string slots = string.Join("  ", Enumerable.Range(0, 8).Select(i =>
                        ((host.Occupied & (1 << i)) == 0 ? "·" : "◆") + (i + 1)));
                    Line(info, slots, 34, DspTheme.Amber);
                    Line(info, L("◆ occupied. All eight orbit slots must stay fixed.", "◆ 占用槽位。升级须保留全部八条轨道。"), 48);
                }
                foreach (var link in host.Links)
                {
                    int other = link.From == Selected ? link.To : link.From;
                    string why = zh ? new[] { "种子", "搜索落点", "登陆", "标记", "攻击", "运输" }[(int)link.Kind] : link.Kind.ToString();
                    Button(info, why + "   #" + link.From + " → #" + link.To + "   ·   " + link.Target, 0,
                        () => Pick(other), enabled: other != Selected);
                }
                Line(info, editor.State switch
                {
                    Eligibility.Full => L("Remote scans may change. Only approved systems are rebuilt.", "远程看到的资源可能改变。仅重建你确认的星系。"),
                    Eligibility.Limited when !Plan.Source.UsesNaturalLayout =>
                        L("Fixed layout. Change minerals or rotation only.", "固定布局存档仅可调整矿物和自转。"),
                    Eligibility.Limited => L("Keep all bodies, parents and orbits. Only property edits are available.", "保留天体身份、母体及轨道，仅可调整属性。"),
                    Eligibility.Busy => L("Wait for traffic or combat to finish and analyze a later save.", "等待在途任务或战斗结束，再另存分析。"),
                    Eligibility.Unsupported => L("Missing or inconsistent dependencies. This system stays isolated.", "依赖缺失或不一致，本系不能升级。"),
                    _ => L("Existing progress is protected. Only a manual lock can be removed.", "已有进度受保护。仅能解除本次手动锁。")
                }, 80, DspTheme.Muted, 15);
                bool locked = (host.Reasons & Protection.Locked) != 0;
                if (locked || editor.Editable && !Plan.Changes.ContainsKey(Selected))
                    Button(info, locked ? L("Unlock", "解除手动锁") : L("Lock system", "锁定本系"), 0, () => { editor.Lock(); Session.ForgetPreview(); });
                if (Plan.Changes.Count == 0 && !Plan.Source.IsVanillaOverlay)
                    Button(info, Plan.ProtectMarks ? L("Protect names & pins ✓", "保护标记及命名 ✓") :
                        L("Limit names & pins", "标记及命名仅限修改属性"), 0, () => { editor.ToggleMarks(); Session.ForgetPreview(); });
                if (Plan.Changes.ContainsKey(Selected)) RemoveHost(info);
                Button(right, L("Edit system", "编辑星系"), 0, () =>
                {
                    drawer = false;
                    page = Page.Design;
                }, true, editor.Editable);
                Button(right, L("Batch mineral rule", "批量矿物规则"), 0, BeginBatch,
                    enabled: hosts.Any(h => State(h.Id) is Eligibility.Full or Eligibility.Limited));
            }
            Footer();
        }

        private static void RemoveHost(Transform parent) =>
            Button(parent, L("Remove these edits", "撤回本系变更"), 0, () => Ask(L("Restore this system?", "还原本系？"),
                Name(Selected) + L("   ·   Undo will restore the edits.", "   ·   可以撤销本次还原。"),
                () => { editor.Discard(false); Session.ForgetPreview(); }), color: DspTheme.Danger);
    }
}
