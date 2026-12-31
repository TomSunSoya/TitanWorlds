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

        private static void UpgradeVeinRoutes()
        {
            var methods = UpgradeScanPatches.Methods().ToArray();
            Require(methods.Length == 5);
            foreach (var method in methods)
            {
                CodeInstruction[] Original() => P5DysonUiTests.OriginalInstructions(method).Cast<CodeInstruction>().ToArray();
                var code = UpgradeScanPatches.Route(Original()).ToArray();
                foreach (string name in new[] { "FromGame", "FromData" })
                    Require(code.Count(i => i.Calls(PatchHelpers.DeclaredMethod(typeof(UpgradeScanPatches), name))) == 2);
                Require(!code.Any(i => i.LoadsField(PatchHelpers.DeclaredField(typeof(DSPGame), nameof(DSPGame.GameDesc))) ||
                    i.LoadsField(PatchHelpers.DeclaredField(typeof(GameMain), nameof(GameMain.data)))));
                InvalidUpgrade(() => UpgradeScanPatches.Route(Original().Concat(Original())).ToList());
                InvalidUpgrade(() => UpgradeScanPatches.Route(Original().Where(i =>
                    !i.LoadsField(PatchHelpers.DeclaredField(typeof(DSPGame), nameof(DSPGame.GameDesc))))).ToList());
            }
        }

        private static void UpgradeReadGuards()
        {
            var type = typeof(MigrationSession);
            void Set(string name, object value) => PatchHelpers.DeclaredField(type, name).SetValue(null, value);
            var begin = PatchHelpers.DeclaredMethod(type, "BlockBegin");
            var previous = GameMain.data;
            try
            {
                GameMain.data = null;
                Require(!MigrationSession.Reading && (bool)begin.Invoke(null, null));
                Require(SaveMetadataPatch.Prefix("ordinary", out var idle) && idle == null);
                foreach (bool returned in new[] { false, true })
                {
                    var request = new PrivateImport("T", "native/T.dsv", "vault/copy");
                    Set("reader", request);
                    Set("menuReturned", returned);
                    Require(MigrationSession.Reading);
                    Require(!SaveMetadataPatch.Prefix("ordinary", out var state) && state == null);
                    Require(!AutoSaveSidecarPatch.Prefix(out var rotation) && rotation == null);
                    Require(!(bool)begin.Invoke(null, null) && request.Returning && !request.Succeeded);
                }
                Require(!MigrationSession.FinishReturn(false) && !MigrationSession.Reading && MigrationSession.ReturnPending);
                Require(!MigrationSession.FinishReturn(false) && MigrationSession.ReturnPending);
                Require(MigrationSession.FinishReturn(true) && !MigrationSession.ReturnPending && !MigrationSession.FinishReturn(true));
                Require((bool)begin.Invoke(null, null) && SaveMetadataPatch.Prefix("ordinary", out _));
                Require(AutoSaveSidecarPatch.Prefix(out var normal) && normal != null);
                bool saved = false;
                AutoSaveSidecarPatch.Finalizer(ref saved, normal, null);
            }
            finally
            {
                GameMain.data = previous;
                MigrationSession.Reset();
            }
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

        private static void UpgradeNavigationHistory()
        {
            var editor = new UpgradeEditor(PlanFor(Generate(Draft(), null)));
            editor.Pick(2);
            editor.Edit(edit =>
            {
                edit.Planets = new PlanetTree();
                edit.Planets.Add(0, false, 6);
                edit.Planets.Add(0, false, 4);
            });
            editor.Choose(2);
            editor.Edit(edit => edit.Planets.Add(2, false, 2));
            int moon = editor.Key;
            editor.Pick(1);
            editor.Travel(false);
            Require(editor.Host == 2 && editor.Key == 2 && editor.Current.Planets.Find(moon) == null);
            editor.Pick(3);
            editor.Travel(true);
            Require(editor.Host == 2 && editor.Key == moon && editor.Current.Planets.Find(moon).Parent == 2);
            editor.Travel(false);
            Require(editor.Host == 2 && editor.Key == 2);
            editor.Edit(edit => edit.Planets.Add(2, false, 4));
            Require(!editor.CanRedo && editor.Current.Planets.Find(editor.Key).Steps == 4);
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

        private static void UpgradeDesignConstraints()
        {
            var primaryChoices = UpgradeEditor.EligibleStarChoices(0).ToArray();
            Require(!primaryChoices.Contains(StarChoice.RandomMainSequence) && !primaryChoices.Contains(StarChoice.AnyGiant));
            var companionChoices = UpgradeEditor.EligibleStarChoices(1).ToArray();
            Require(companionChoices.Contains(StarChoice.RandomMainSequence) && companionChoices.Contains(StarChoice.AnyGiant));

            var edit = new HostEdit { HostId = 2, NativeSeed = 123, Planets = new PlanetTree() };
            edit.Planets.Add(0, false, 6);
            edit.Resize(2);
            edit.Members[0] = StarChoice.G;
            edit.Members[1] = StarChoice.K;
            edit.Rolls[1] = 7;
            InvalidUpgrade(() => UpgradeEditor.SetMember(edit, 0, StarChoice.RandomMainSequence));
            InvalidUpgrade(() => UpgradeEditor.SetMember(edit, 0, StarChoice.AnyGiant));
            UpgradeEditor.SetMember(edit, 1, StarChoice.Auto);
            Require(edit.Members[1] == StarChoice.Auto && edit.Rolls[1] == 0);
            edit.Validate(20);

            var sizes = new PlanetTree();
            var rockyParent = sizes.Add(0, false, 6);
            var rockyMoon = sizes.Add(rockyParent.Key, false, 6);
            var giantParent = sizes.Add(0, true, 4);
            var giantMoon = sizes.Add(giantParent.Key, false, 6);
            UpgradeEditor.StepBounds(sizes, rockyParent, out int minSteps, out int maxSteps);
            Require(minSteps == 6 && maxSteps == SizeChoices.MaximumHalfSteps);
            UpgradeEditor.StepBounds(sizes, rockyMoon, out minSteps, out maxSteps);
            Require(minSteps == 2 && maxSteps == 6);
            UpgradeEditor.StepBounds(sizes, giantMoon, out minSteps, out maxSteps);
            Require(minSteps == 2 && maxSteps == SizeChoices.MaximumHalfSteps);

            Require(!UpgradeEditor.CanToggleRole(sizes, giantParent));
            giantMoon.Steps = 4;
            Require(UpgradeEditor.CanToggleRole(sizes, giantParent));

            var primaryCap = new PlanetTree();
            for (int i = 0; i < PlanetaryLayout.MaximumPrimaries; i++)
            {
                Require(UpgradeEditor.CanAddPrimary(primaryCap));
                primaryCap.Add(0, false, 2);
            }
            Require(!UpgradeEditor.CanAddPrimary(primaryCap));

            var moonCap = new PlanetTree();
            var host = moonCap.Add(0, true, 4);
            for (int i = 0; i < PlanetaryLayout.MaximumMoonsPerParent; i++)
            {
                Require(UpgradeEditor.CanAddMoon(moonCap, host));
                moonCap.Add(host.Key, false, 2);
            }
            Require(!UpgradeEditor.CanAddMoon(moonCap, host));
            var locked = moonCap.Add(0, true, 4);
            locked.GroupLocked = true;
            Require(!UpgradeEditor.CanAddMoon(moonCap, locked));

            var bodyCap = new PlanetTree();
            for (int i = 0; i < 4; i++) bodyCap.Add(0, true, 4);
            for (int i = 0; i < 28; i++) bodyCap.Add((i / 8) + 1, false, 2);
            Require(bodyCap.Nodes.Count == PlanetaryLayout.MaximumBodies);
            Require(!UpgradeEditor.CanAddPrimary(bodyCap) && !UpgradeEditor.CanAddMoon(bodyCap, bodyCap.Find(4)));

            var removal = new PlanetTree();
            var sole = removal.Add(0, false, 6);
            Require(!UpgradeEditor.CanRemove(removal, sole));
            var fixedPrimary = removal.Add(0, false, 6);
            fixedPrimary.Fixed = true;
            Require(!UpgradeEditor.CanRemove(removal, fixedPrimary));
            var fixedMoon = removal.Add(sole.Key, false, 2);
            fixedMoon.Fixed = true;
            Require(!UpgradeEditor.CanRemove(removal, sole) && !UpgradeEditor.CanRemove(removal, fixedMoon));
            fixedMoon.Fixed = false;
            Require(UpgradeEditor.CanRemove(removal, sole) && UpgradeEditor.CanRemove(removal, fixedMoon));
        }
    }
}
