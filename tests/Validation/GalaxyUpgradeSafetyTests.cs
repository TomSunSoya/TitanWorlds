using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using TitanWorlds.GameIntegration;
using System.Linq;
using TitanWorlds.Migration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void UpgradeReaderRoute()
        {
            var method = typeof(GameSave).GetMethod("LoadCurrentGame", new[] { typeof(string) });
            var original = P5DysonUiTests.OriginalInstructions(method).Cast<CodeInstruction>().ToArray();
            var patched = MigrationSession.Route(original).ToArray();
            Require(patched.Length == original.Length + 1);
            Require(patched.Count(i => (i.operand as MethodInfo)?.Name == "ResolveNativePath") == 1);
            InvalidUpgrade(() => MigrationSession.Route(original.Concat(original)).ToList());
            InvalidUpgrade(() => MigrationSession.Route(Array.Empty<CodeInstruction>()).ToList());
            var start = P5DysonUiTests.OriginalInstructions(typeof(GameMain).GetMethod("Start",
                BindingFlags.Instance | BindingFlags.NonPublic)).Cast<CodeInstruction>().ToArray();
            int call = Array.FindIndex(start, i => Equals(i.operand, method));
            int scan = Array.FindIndex(start, i => (i.operand as MethodInfo)?.Name == "StartAutoScanning");
            Require(call > 0 && scan > call && start.Skip(call).Take(scan - call)
                .Any(i => i.opcode == System.Reflection.Emit.OpCodes.Brfalse_S || i.opcode == System.Reflection.Emit.OpCodes.Brfalse));
            bool success = true;
            SaveLoadScopePatch.Finalizer(null, ref success, null);
            Require(success);
        }

        private static void UpgradeIsolation()
        {
            PrivateImport Start() => new PrivateImport("T", "native/T.dsv", "vault/copy");
            foreach (int action in Enumerable.Range(0, 7))
            {
                var ticket = Start();
                bool playable = action != 3;
                if (action == 1) InvalidUpgrade(() => ticket.Claim("B", true));
                else
                {
                    Require(ticket.Claim("T", true) == "vault/copy");
                    if (action == 2) InvalidUpgrade(() => ticket.Resolve("native/B.dsv", true));
                    else
                    {
                        Require(ticket.Resolve("native/T.dsv", true) == "vault/copy");
                        if (action == 4) InvalidUpgrade(() => ticket.Resolve("native/T.dsv", true));
                    }
                }
                bool passed = ticket.Finish(ref playable, action != 5, action == 6 ? new IOException() : null);
                Require(passed == (action == 0) && !playable && ticket.Returning);
                InvalidUpgrade(() => ticket.Claim("T", true));
            }
            var blocked = Start();
            InvalidUpgrade(() => blocked.Claim("T", false));
        }

        private static void UpgradeProjection()
        {
            var tree = new PlanetTree();
            var a = tree.Add(0, false, 6);
            var b = tree.Add(0, true, 4);
            var sat = tree.Add(a.Key, false, 2);
            var primary = UI.OrbitProjection.Project(tree, a.Key);
            Require(primary.Count == 2 && primary.All(x => x.Key != sat.Key && x.Orbit > 0));
            var group = UI.OrbitProjection.Project(tree, sat.Key);
            Require(group.Count == 2 && group[0].Key == a.Key && group[0].Orbit == 0 && group[1].Key == sat.Key);
            tree.Reparent(sat.Key, b.Key);
            group = UI.OrbitProjection.Project(tree, sat.Key);
            Require(group[0].Key == b.Key && group[1].Key == sat.Key);
            var deps = new GalaxyDependencyIndex(new[] { 4, 3, 2 });
            deps.Hive(2, 1000009, 0, 0);
            deps.Hive(2, 1000016, 7, 0);
            Require(deps.Get(2).Occupied == 129);
            deps.Tinder(2, 1000009, 1000017);
            deps.Relay(2, 301, 302, 201, true);
            Require(deps.Get(3).Links.Count == 3 && deps.Get(3).Links.All(l => l.From == 2 && l.To == 3));
            Require(deps.Get(3).Links.Count(l => l.Kind == LinkKind.Seed) == 1);
        }

        private static void UpgradeHistory()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var editor = new UpgradeEditor(plan);
            editor.Pick(2);
            var before = plan.Intent();
            var batch = plan.PreviewMineral(new[] { 1, 2, 2 }, 7, false);
            Require(!editor.CanUndo && plan.Changes.Count == 0 && batch.Protected == 1 && batch.Edits.Count == 1);
            editor.Apply(batch);
            Require(plan.Changes.Count == 1 && editor.CanUndo);
            editor.Travel(false);
            Require(plan.Changes.Count == 0 && before != plan.Intent() && editor.CanRedo);
            InvalidUpgrade(() => editor.Apply(batch));
            editor.Travel(true);
            editor.Discard(true);
            editor.Edit(edit =>
            {
                edit.Planets = new PlanetTree();
                edit.Planets.Add(0, false, 2);
                edit.Planets.Add(0, false, 4);
            });
            editor.Choose(2);
            editor.Edit(edit => edit.Planets.Add(2, false, 2));
            int key = editor.Key;
            Require(key == 3 && UpgradeEditor.Address(editor.Current.Planets, key) == "II-1");
            editor.Edit(edit => edit.Planets.Find(key).IncludeVeins = 1u << 4);
            editor.Edit(edit => edit.Planets.Reparent(key, 1));
            Require(editor.Key == key && UpgradeEditor.Address(editor.Current.Planets, key) == "I-1");
            editor.Travel(false);
            Require(editor.Key == key && editor.Current.Planets.Find(key).Parent == 2 &&
                editor.Current.Planets.Find(key).IncludeVeins == 1u << 4);
            editor.Choose(2);
            editor.Edit(edit => edit.Planets.Move(2, -1));
            Require(editor.Key == 2 && editor.Current.Planets.EmissionOrder(false)[0].Key == 2);
            var token = plan.Intent();
            InvalidUpgrade(() => editor.Edit(edit => edit.Planets.Find(2).Steps = 1));
            Require(token == plan.Intent());
            for (int i = 0; i < 36; i++)
                editor.Edit(edit => edit.Planets.Find(2).Steps = 4 + (i + 1) % 2);
            int n = 0;
            while (editor.CanUndo) { editor.Travel(false); n++; }
            Require(n == 30);
            var different = PlanFor(Generate(Draft(), null));
            InvalidUpgrade(() => different.Restore(plan.Capture()));
        }

        private static void UpgradeIntent()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var old = Changed(plan, 2);
            var newer = plan.Current(2);
            newer.Planets.Nodes[0].Rotation = BodyRotationChoice.ClockwiseRotate;
            plan.Select(newer);
            InvalidUpgrade(() => plan.Verify(old));
            var current = Changed(plan, 2);
            var tampered = MigrationPlan.Clone(current);
            var host = tampered.Stars[1];
            host.Bodies[0].ThemeId = host.Bodies[0].ThemeId == 1 ? 2 : 1;
            InvalidUpgrade(() => plan.Verify(tampered));
        }

        private static void UpgradeThemeIntent()
        {
            var plan = PlanFor(Generate(Draft(), null));
            Require(plan.ProposeMineral((int)EVeinType.Oil, false) == 19);
            Require(plan.Changes.Values.Sum(e => e.Planets.Nodes.Count(n => n.ExcludeVeins != 0)) == 197);
            Require(plan.Changes.Values.SelectMany(e => e.Planets.Nodes).All(n => n.ThemeId == 0));
            var result = plan.Prepare();
            foreach (int id in plan.Changes.Keys)
            {
                var source = plan.Source.Stars[id - 1];
                foreach (var b in result.Stars[id - 1].Bodies)
                    Require(b.ThemeOverride == 0 && b.ThemeId == source.Bodies[b.Index].ThemeId);
            }
        }

        private static void UpgradeProtectedKeys()
        {
            var initial = Generate(Draft(), null);
            var s = Draft();
            var tree = new PlanetTree();
            tree.Add(0, false, 2).IncludeVeins = 1u << (int)EVeinType.Titanium;
            tree.Add(0, false, 2).ExcludeVeins = 1u << (int)EVeinType.Titanium;
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            s.Edits.Hosts.Add(2, new HostEdit { HostId = 2, NativeSeed = initial.Stars[1].Seed, Planets = tree });
            var plan = PlanFor(Generate(s, null, true));
            plan.Index.Hive(2, 1000009, 0, 0);
            var swap = plan.Current(2);
            swap.Planets.Move(2, -1);
            InvalidUpgrade(() => plan.Select(swap));
            var replace = plan.Current(2);
            replace.Planets.Remove(2);
            replace.Planets.Add(0, false, 2);
            InvalidUpgrade(() => plan.Select(replace));
            Require(plan.Changes.Count == 0);
        }

        private static void UpgradeLegacyQuarantine()
        {
            string name = MigrationFiles.CheckPrefix + Guid.NewGuid().ToString("N") + ".dsv";
            Require(MigrationFiles.Pending(name));
            Require(MigrationFiles.Pending(name.ToLowerInvariant()));
            Require(!MigrationFiles.Pending("Ordinary.dsv"));
        }
    }
}
