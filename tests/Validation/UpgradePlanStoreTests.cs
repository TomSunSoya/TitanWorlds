using System;
using System.IO;
using System.Linq;
using TitanWorlds.Migration;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void RegisterPlanStore(Action<string, Action> run)
        {
            run("drafts: exact source binding, named versions, a single replaceable autosave and undo", P5DysonUiTests.WithReferences(DraftRoundTrip));
            run("drafts: changed and corrupt entries stay isolated", P5DysonUiTests.WithReferences(DraftQuarantine));
            run("drafts: a new analysis must reject newly protected targets without partial effects", P5DysonUiTests.WithReferences(DraftRecheck));
            run("drafts: comparison totals use actual choices, untouched systems and no simulated ore", P5DysonUiTests.WithReferences(DraftTotals));
            run("jobs: named copy, receipt integrity, separate history and fresh process", P5DysonUiTests.WithReferences(() => UpgradePair(Draft(), false, "工业扩展 A")));
            run("jobs: named UXAssist copy reopens and cleans up after interruption", P5DysonUiTests.WithReferences(() => UpgradePair(Draft(), true, "Mining-2")));
            run("jobs: automatic output name and original generation stay intact", P5DysonUiTests.WithReferences(() => UpgradePair(Draft(), false, "")));
            run("jobs: an empty DSPModSave directory is carried verbatim", P5DysonUiTests.WithReferences(() => UpgradePair(Draft(), true, "Empty", true)));
            run("jobs: copy labels cannot become paths or special file names", CopyLabels);
            run("jobs: every active third party remains a blocker, companion data is separate", CopyProfiles);
        }

        private static void CopyProfiles()
        {
            var own = Plugin.TitanWorldsPlugin.Guid;
            string[] others = { own + ".mod", own.ToUpperInvariant(), "org.soardev.uxassist", "crecheng.DSPModSave",
                "net.titanworlds.plugin.nebula", "org.soardev.cheatenabler", "dsp.common-api.CommonAPI", "example" };
            Require(UpgradeModReport.Blockers(others.Append(own)).Length == others.Length);
            Require(UpgradeModReport.Blockers(new[] { own }).Length == 0);
            Require(others.All(id => !string.IsNullOrWhiteSpace(UpgradeModReport.Reason(id, true)) &&
                !string.IsNullOrWhiteSpace(UpgradeModReport.Reason(id, false))));
            Require(!UpgradeModReport.Reason("C:\\Users\\sample", false).Contains("sample"));
        }

        private static void CopyLabels()
        {
            foreach (string invalid in new[] { "a.xlsx", "../xyz", "c:\\saves", "a/b", "a?b", new string('a', 17), "a\nb", "\"!", "a:b" })
                InvalidUpgrade(() => UpgradeDescription.CheckLabel(invalid));
            Require(UpgradeDescription.CheckLabel("  矿区_1  ") == "矿区_1");
            Require(UpgradeDescription.CheckLabel(null) == "");
        }

        private static void WithBook(Action<string, UpgradePlanStore, UpgradeEditor> test)
        {
            string root = Path.Combine(Path.GetTempPath(), "tw-plan-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "plans");
            string saves = Path.Combine(root, "saves");
            Directory.CreateDirectory(saves);
            try
            {
                var store = new UpgradePlanStore(folder, saves, new string('a', 64), new string('b', 64), null);
                var editor = new UpgradeEditor(PlanFor(Generate(Draft(), null)));
                editor.Pick(5); editor.Lock();
                editor.ApplyProposal(editor.Plan.Propose(new[] { 2, 3 }, new SystemRecipe { Kind = RecipeKind.Mining }));
                editor.Pick(3);
                test(folder, store, editor);
                Require(Directory.GetFiles(saves).Length == 0);
            }
            finally { Directory.Delete(root, true); }
        }

        private static void DraftRoundTrip() => WithBook((folder, store, editor) =>
        {
            var a = store.Save(editor, "行星 · A", "第一组");
            store.Save(editor, "Auto", "", true);
            var key = editor.Key;
            editor.Discard(true);
            var b = store.Save(editor, "B", "");
            store.Save(editor, "Auto", "", true);
            var files = store.List(editor.Plan);
            Require(files.Items.Count == 3 && files.Invalid == 0 && files.Items.First().Automatic &&
                files.Items[0].Data.Edits.Length == 0 && files.Items.Single(d => d.Id == a.Id).Note == "第一组");
            Require(Directory.GetFiles(folder).Length == 3 && a.Id != b.Id);
            store.Restore(editor, a);
            Require(editor.Plan.Changes.Count == 2 && editor.Host == 3 && editor.Key == key &&
                editor.Plan.Index.Get(5).Classify() == Eligibility.Protected);
            editor.Travel(false);
            Require(editor.Plan.Changes.Count == 0);
            editor.Travel(true);
            Require(editor.Plan.Changes.Count == 2);
            string saves = Path.Combine(Path.GetDirectoryName(folder), "saves");
            foreach (var other in new[]
            {
                new UpgradePlanStore(folder, saves, new string('f', 64), new string('b', 64), null),
                new UpgradePlanStore(folder, saves, new string('a', 64), new string('c', 64), null),
                new UpgradePlanStore(folder, saves, new string('a', 64), new string('b', 64), new string('d', 64))
            })
            {
                Require(other.List(editor.Plan).Items.Count == 0);
                InvalidUpgrade(() => other.Restore(editor, a));
            }
            InvalidUpgrade(() => new UpgradePlanStore(saves, saves, new string('a', 64), new string('b', 64), null));
        });

        private static void DraftQuarantine() => WithBook((folder, store, editor) =>
        {
            string intent = editor.Plan.Intent();
            InvalidUpgrade(() => store.Save(editor, " ", ""));
            InvalidUpgrade(() => store.Save(editor, "name", new string('x', 121)));
            var a = store.Save(editor, "A", "");
            var b = store.Save(editor, "B", "");
            var auto = store.Save(editor, "Auto", "", true);
            var file = Directory.GetFiles(folder, "*-" + a.Id + ".twplan").Single();
            File.AppendAllText(file, " ");
            var filtered = store.List(editor.Plan);
            Require(filtered.Invalid == 1 && filtered.Items.Count == 2 && filtered.Items.Any(x => x.Id == b.Id));
            InvalidUpgrade(() => store.Restore(editor, a));
            store.Save(editor, "Changed", "", true);
            InvalidUpgrade(() => store.Restore(editor, auto));
            Require(editor.Plan.Intent() == intent && Directory.GetFiles(folder).Length == 3);
            string automatic = Directory.GetFiles(folder, "*-auto.twplan").Single();
            File.WriteAllText(automatic, "incomplete");
            InvalidUpgrade(() => store.Save(editor, "Auto", "", true));
            Require(File.ReadAllText(automatic) == "incomplete" && store.Save(editor, "C", "").Name == "C");
            Require(store.List(editor.Plan).Invalid == 2 && Directory.GetFiles(folder).Length == 4);
        });

        private static void DraftRecheck() => WithBook((folder, store, editor) =>
        {
            var pending = store.Save(editor, "Before", "");
            var reopened = new UpgradeEditor(PlanFor(editor.Plan.Source));
            reopened.Plan.Index.Get(3).Reasons = Protection.Visited | Protection.Factory;
            reopened.Pick(4);
            var intent = reopened.Plan.Intent();
            InvalidUpgrade(() => store.Restore(reopened, pending));
            var visible = store.List(reopened.Plan).Items.Single();
            InvalidUpgrade(() => store.Restore(reopened, visible));
            Require(reopened.Plan.Intent() == intent && !reopened.CanUndo && reopened.Host == 4 &&
                reopened.Plan.Index.Get(5).Reasons == Protection.None);
            var fresh = new UpgradeEditor(PlanFor(editor.Plan.Source));
            store.Restore(fresh, store.List(fresh.Plan).Items.Single());
            Require(fresh.Plan.Changes.Count == 2 && fresh.Plan.Capture().Locked.Single() == 5);
            fresh.Travel(false);
            Require(fresh.Plan.Changes.Count == 0 && fresh.Plan.Capture().Locked.Length == 0);
        });

        private static void DraftTotals()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var old = UpgradeTotals.Measure(plan.Source);
            var r = new SystemRecipe { Kind = RecipeKind.Rebuild, MinPlanets = 4, MaxPlanets = 4, MinMoons = 2, MaxMoons = 2,
                MinSize = 10, MaxSize = 10, Giants = 0, ChangeStars = true, Double = 100, Triple = 0 };
            var preview = plan.Propose(new[] { 2, 3 }, r);
            plan.ApplyProposal(preview);
            var after = UpgradeTotals.Measure(plan.Source, plan.Capture().Edits);
            Require(after.Bodies - old.Bodies == preview.After - preview.Before && after.Large >= 12 &&
                after.Moons - old.Moons == preview.MoonsAfter - preview.MoonsBefore && after.Multiple >= 2 &&
                after.Primaries + after.Moons == after.Bodies && after.Required == 0);
        }
    }
}
