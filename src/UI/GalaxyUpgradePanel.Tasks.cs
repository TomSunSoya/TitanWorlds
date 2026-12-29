using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.UI;
using Session = TitanWorlds.Migration.MigrationSession;

namespace TitanWorlds.UI
{
    internal static partial class GalaxyUpgradePanel
    {
        private static MigrationPlan.Batch batch;
        private static HashSet<int> scope;
        private static bool include;
        private static int reviewHost;

        private static void Instructions()
        {
            var pane = SetupControls.Scroll(window).content;
            if (Session.Verified != null)
            {
                Line(pane, L("Independent import passed", "新进程读回已通过"), 44, DspTheme.Success, 21);
                Line(pane, L("Keep a new slot named ", "保留为新存档  ") + Session.Verified, 48);
                Line(pane, L("Keep the original. Load the copy with this build or a compatible newer version.",
                    "保留原始存档。请用当前版本或兼容的新版插件读取副本。"), 52, DspTheme.Muted);
                Button(window, L("Keep verified copy", "保留已验证副本"), 240, () =>
                    Ask(L("Keep both saves?", "保留两份独立存档？"), Session.Verified, Session.Publish), true);
                return;
            }
            if (Session.Candidate != null)
            {
                bool ready = Session.Candidate.StartsWith(MigrationFiles.FinalPrefix, StringComparison.Ordinal);
                Line(pane, ready ? L("The new slot is ready", "新存档已就绪") :
                    L("Restart DSP to verify the copy", "请重启游戏继续验证"), 48, DspTheme.Success, 20);
                Line(pane, ready ? Session.Candidate : L("Private task  ", "隔离任务  ") + ShortJob(Session.Candidate), 38);
                Line(pane, ready ? L("Both slots are independent. Load the original if you want to go back.",
                    "两个存档彼此独立。要回到之前的进度，请读取原档。") :
                    L("The copy is outside normal saves. After restarting, open Galaxy upgrade at the main menu and choose Resume verification.",
                    "候选副本保存在普通存档以外。重启游戏后，在主菜单打开银河升级，选择继续验证。"), 84);
                Button(window, L("Done", "完成"), 135, () => { Session.Reset(); Close(); });
                return;
            }
            Line(pane, L("Keep the original and edit a separate copy", "保留原档，调整独立副本"), 44, DspTheme.Cyan, 21);
            if (!string.IsNullOrEmpty(selectedSlot))
            {
                string slot = selectedSlot;
                string path = GameSave.SavePath(slot);
                bool eligible = !slot.StartsWith("_", StringComparison.Ordinal) && Path.GetFileName(slot) == slot &&
                    File.Exists(path) && File.Exists(path + ".twmeta") && !MigrationFiles.Pending(path);
                DateTime timestamp = File.GetLastWriteTimeUtc(path);
                string stamp = timestamp.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss");
                Line(pane, slot + "    ·    " + stamp, 44);
                if (!eligible) Line(pane, L("Select a root-level manual save with its matching .twmeta file.",
                    "请在根目录选择主副档配对的手动存档。"), 48, DspTheme.Amber);
                else
                {
                    try
                    {
                        using var companion = UpgradeCompanion.Open(path);
                        if (UpgradeCompanion.Read(companion) != null)
                            Line(pane, L("UXAssist v2 companion detected. Check that it belongs to this save.",
                                "检测到 UXAssist v2 伴随档。请确认它与所选存档配套。"), 48, DspTheme.Cyan);
                    }
                    catch (Exception error) when (error is IOException || error is InvalidDataException ||
                        error is UnauthorizedAccessException)
                    {
                        eligible = false;
                        Line(pane, Friendly(error), 70, DspTheme.Amber);
                    }
                }
                Button(pane, L("Analyze this save", "分析这份存档"), 240, () =>
                {
                    if (!AtSaveList || UIRoot.instance.loadGameWindow.selected?.saveName != slot)
                        throw new InvalidDataException(L("Reselect the save.", "请重新选档。"));
                    Ask(L("Analyze the selected snapshot?", "分析所选进度？"), slot + "\n" +
                        stamp + "\n" + L("This replaces the open plan. The native reader will return to the main menu before play.",
                        "将替换当前计划。读取完毕会返回主菜单，不进入游玩。"), () =>
                    {
                        if (!AtSaveList || UIRoot.instance.loadGameWindow.selected?.saveName != slot ||
                            File.GetLastWriteTimeUtc(path) != timestamp)
                            throw new InvalidDataException(L("The selection changed.", "选档或源档已改变，请重新选择。"));
                        Session.Analyze(slot);
                        Close();
                    });
                }, true, eligible);
            }
            else Button(pane, L("Choose a manual save", "选择手动存档"), 250, () =>
            {
                Close();
                if (!AtSaveList) UIRoot.instance.OpenLoadGameWindow();
            }, true);
            if (Plan != null)
                Button(pane, L("Return to plan   ·   ", "返回当前计划   ·   ") + Session.Slot, 0, () => page = Page.Scope);
            Line(pane, L("DSP 29659 solo · Expanded Simple, Expert or Master. Natural layouts 1–4 or fixed multiplier layouts. Titan Worlds only, no wide systems. Test copies only.",
                "DSP 29659 单机 · 简单、专家、大师扩展档，支持自然布局 1–4 和固定倍率布局。只加载 Titan Worlds，不支持宽距多星。仅用测试副本。"), 80, DspTheme.Muted);
            Line(pane, L("Keep companion files. Only a .moddsv with a single UXAssist v2 record can be copied.",
                "请保留伴随档。仅可携带只含一条 UXAssist v2 记录的 .moddsv 文件。"), 54, DspTheme.Muted);
            if (Session.Jobs.Quarantined > 0)
                Line(pane, L("Isolated tasks with missing or inconsistent records  ", "验证记录异常，已隔离任务数  ") +
                    Session.Jobs.Quarantined, 48, DspTheme.Amber);
            if (Session.Recovered > 0)
                Line(pane, L("Recovered tasks  ", "恢复任务  ") + Session.Recovered);
            foreach (var job in Session.Jobs.Jobs)
            {
                var row = SetupControls.Row(pane);
                Line(row, L("Task  ", "任务  ") + ShortJob(job.Name) +
                    (job.CompanionHash == null ? "" : "  ·  UXAssist") + "  ·  " +
                    (job.Tick / 216000) + " h " + ((job.Tick / 3600) % 60) + " m    " +
                    File.GetLastWriteTime(MigrationFiles.JobPath(Session.Vault, job.Name)).ToString("yyyy-MM-dd HH:mm"), 36);
                Button(row, job.FreshProcess ? L("Resume verification", "继续验证") : L("Restart required", "需要重启"),
                    202, () => Ask(L("Verify this copy?", "验证这个副本？"),
                        ShortJob(job.Name) + L("  ·  This will replace the open plan. No normal save will be created.",
                        "  ·  将替换当前计划，此步骤不会创建可玩存档。"), () => { Session.Resume(job.Name); Close(); }),
                    true, job.FreshProcess);
            }
        }

        private static string ShortJob(string name) => name.Substring(MigrationFiles.CheckPrefix.Length, 8);

        private static void BeginBatch()
        {
            page = Page.Batch;
            scope = new HashSet<int> { Selected };
            include = false;
            mineral = (int)EVeinType.Oil;
            RefreshBatch();
        }

        private static void RefreshBatch()
        {
            batch = null;
            batch = Plan.PreviewMineral(scope, mineral, include);
        }

        private static void BatchPage()
        {
            Line(window, L("Batch · only default mineral choices on eligible rocky bodies", "批量操作 · 仅影响符合条件的岩质天体和默认矿种规则"),
                38, DspTheme.Cyan, 19);
            var row = SetupControls.Row(window);
            Button(row, L("This system", "当前星系"), 0, () => { scope = new HashSet<int> { Selected }; RefreshBatch(); });
            Button(row, L("All systems", "全部星系"), 0, () =>
            {
                scope = new HashSet<int>(Plan.Index.Hosts.Select(h => h.Id));
                RefreshBatch();
            });
            Button(row, L("Require", "必出"), 0, () => { include = true; RefreshBatch(); }, include);
            Button(row, L("Exclude", "禁用"), 0, () => { include = false; RefreshBatch(); }, !include);
            var columns = SetupControls.Row(window);
            var element = columns.GetComponent<LayoutElement>();
            element.flexibleHeight = 1;
            var list = SetupControls.Scroll(Pane(columns, "Target systems", 0)).content;
            foreach (var h in Plan.Index.Hosts)
            {
                int id = h.Id;
                Button(list, (scope.Contains(id) ? "✓  " : "") + Name(id), 0, () =>
                {
                    if (!scope.Remove(id)) scope.Add(id);
                    RefreshBatch();
                }, scope.Contains(id));
            }
            var kinds = SetupControls.Scroll(Pane(columns, "Minerals", compact ? 184 : 230)).content;
            for (int i = 1; i <= 14; i++)
            {
                int type = i;
                Button(kinds, GalaxySetupPanel.VeinLabel((EVeinType)type, zh), 0,
                    () => { mineral = type; RefreshBatch(); }, mineral == type);
            }
            var impact = SetupControls.Scroll(Pane(columns, "Batch impact", 0)).content;
            if (batch != null)
            {
                Line(impact, GalaxySetupPanel.VeinLabel((EVeinType)mineral, zh) + (include ? L("  Required", "  必出") :
                    L("  Excluded", "  禁用")), 32, DspTheme.Cyan, 18);
                Line(impact, batch.Edits.Count + L(" systems   ·   ", " 个星系   ·   ") + batch.Hits.Count +
                    L(" changes", " 项变更"), 38, DspTheme.Success, 17);
                Line(impact, L("Skipped systems  ", "跳过星系  ") + batch.Protected +
                    L(" protected   /   ", " 受保护   /   ") + batch.Planned + L(" already edited", " 已编辑"), 54);
                Line(impact, L("Skipped bodies  ", "跳过天体  ") + batch.Giants + L(" giants   /   ", " 巨行星   /   ") +
                    batch.Explicit + L(" explicit   /   ", " 已指定   /   ") + batch.Locked + L(" locked", " 已锁定"), 62);
                foreach (var item in batch.Edits)
                    Line(impact, Name(item.HostId) + "   " + string.Join(", ", batch.Hits.Where(h => h.Host == item.HostId)
                        .Select(h => UpgradeEditor.Address(item.Planets, h.Key))), 48, DspTheme.Muted, 14);
            }
            var footer = SetupControls.Row(window);
            Button(footer, L("Cancel", "取消"), 142, Back);
            Button(footer, L("Apply to draft", "应用到草稿"), 190, () =>
            {
                editor.Apply(batch); Session.ForgetPreview(); batch = null; page = Page.Scope;
            }, true, batch != null && batch.Hits.Count != 0);
        }
    }
}
