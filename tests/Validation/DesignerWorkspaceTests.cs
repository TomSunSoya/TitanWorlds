using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Preview;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void RegisterWorkspaceTests(Action<string, Action> run)
        {
            run("designer opens the current rules without losing the selected birth size or weights",
                P5DysonUiTests.WithReferences(DesignerEntryDraft));
            run("Master retains independent weight groups across presets, Expert edits and reload",
                P5DysonUiTests.WithReferences(BirthWeightInheritance));
            run("adding moons stays on the original primary across capture, preview and history", MoonListSelection);
            run("star inspector orbit edits preserve protected orbits, IDs and locked groups", PrimaryOrbitEdits);
            run("designer captures a deferred moon by identity and rejects stale host/tree mappings", WorkspaceIdentity);
            run("designer reparent eligibility, undo history and recovery follow stable body keys", WorkspaceTransfer);
            run("designer projection, hit cycle and cursor zoom agree at three widths", WorkspaceProjection);
            run("designer separates satellite AU, schematic and unknown distances", WorkspaceScales);
            run("designer search preserves host numbers and navigation does not edit profiles", WorkspaceSearch);
            run("designer stellar paths use the verified quadruple and preserve both digests",
                P5DysonUiTests.WithReferences(WorkspaceTracks));
            run("designer filters and diagnostics use exact IDs, safe paths and known limits", WorkspaceDiagnostics);
            run("designer entry, navigation, confirmation and preview lifecycle use the real panel",
                P5DysonUiTests.WithReferences(WorkspacePanelBindings));
            run("designer inner and outer zoom, local moon chart, rings and stale angles stay pickable", WorkspaceGeometry);
            run("designer transfer ignores occluding locked hosts, stars and empty targets", WorkspaceOcclusion);
            run("designer dense captions preserve selection, reserve markers and expose hovered moons", WorkspaceCaptions);
            run("designer connects the selected primary when eight moons occupy the nearby label positions", CrowdedPrimary);
            run("designer routes the selected label between eight moon markers", LeaderClearance);
            run("designer template and recovery prompts match the draft and available history",
                P5DysonUiTests.WithReferences(DesignerPromptText));
            run("preview row refresh tolerates an absent scroll view", P5DysonUiTests.WithReferences(MissingScroll));
            run("designer release discards missing labels and ignores late input", P5DysonUiTests.WithReferences(ReleasedChart));
            run("designer overlays intercept pointer events and passive labels leave map picking intact",
                P5DysonUiTests.WithReferences(WorkspaceOverlays));
            run("designer rejects incomplete or stale galaxies and shows equal-result override changes", WorkspacePublication);
            run("designer profile conflicts before prompting and before writing retain the external file", WorkspaceVersions);
        }

        private static void WorkspaceOcclusion()
        {
            var plot = new DesignerProjection();
            plot.System(new DesignerSystem(1, null, SnapshotForTree(Home(), 1)), DesignerTarget.Star(1),
                new DesignerCamera(), 412, 380, OrbitScope.System, false, null, false);
            plot.Markers.Clear();
            plot.Rings.Clear();
            plot.Markers.Add(new DesignerMarker(DesignerTarget.Star(1, 1), default));
            plot.Markers.Add(new DesignerMarker(DesignerTarget.Body(1, 2), default));
            plot.Markers.Add(new DesignerMarker(DesignerTarget.Body(1, 1), new ChartPoint(3, 0)));
            var allowed = new HashSet<int> { 1 };
            Require(plot.Pick(default, default).Count == 3);
            var hit = plot.Pick(default, default, destinations: allowed);
            Require(hit.Count == 1 && hit.Target.Equals(DesignerTarget.Body(1, 1)));
            allowed.Clear();
            Require(plot.Pick(default, default, destinations: allowed).Count == 0);
            plot.Rings.Add(new DesignerCircle(DesignerTarget.Body(1, 3), new ChartPoint(12, 0), 12, false));
            allowed.Add(3);
            Require(plot.Pick(default, default, destinations: allowed).Target.Equals(DesignerTarget.Body(1, 3)));
        }

        private static void WorkspacePublication()
        {
            var s = Draft();
            var snap = new GalaxySnapshot { Input = new GenerationInput { Seed = s.Seed }, StarCount = s.StarCount,
                Stars = Enumerable.Range(1, s.StarCount).Select(i => new StarSnapshot { Id = i, Seed = 100 + i }).ToArray() };
            snap.Stars[16].Planets = new[] { new PlanetSnapshot { Id = 1701, Theme = 1, Type = "Desert", RealRadius = 200 } };
            var preview = GalaxyPreview.FromSnapshot(snap);
            var tree = new PlanetTree();
            tree.Add(0, false, 2);
            var edits = s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            edits.Hosts.Add(17, new HostEdit { HostId = 17, NativeSeed = 117, Planets = tree });
            Require(DesignerSystem.MatchesGalaxy(s, preview));
            var after = edits.Clone();
            after.For(17).Planets.Nodes[0].ThemeId = 1;
            after.For(17).Planets.Nodes[0].Rotation = BodyRotationChoice.Normal;
            after.For(17).Planets.Nodes[0].Fixed = true;
            after.For(17).Resize(1);
            var diff = DesignerChanges.Compare(preview, edits, preview, after);
            Require(diff.Themes == 1 && diff.Rotations == 1 && diff.Hosts.SequenceEqual(new[] { 17 }));
            Require(diff.ChangedMembers.SetEquals(new[] { DesignerTarget.Star(17) }) && diff.Locks == 1);
            snap.Input.Seed++;
            Require(!DesignerSystem.MatchesGalaxy(s, GalaxyPreview.FromSnapshot(snap)));
            snap.Input.Seed--;
            snap.Stars[16].Seed++;
            Require(!DesignerSystem.MatchesGalaxy(s, GalaxyPreview.FromSnapshot(snap)));
            snap.Stars[16].Seed--;
            snap.Stars[4].Id = 6;
            Require(!DesignerSystem.MatchesGalaxy(s, GalaxyPreview.FromSnapshot(snap)));
            snap.Stars[4] = null;
            Require(!DesignerSystem.MatchesGalaxy(s, GalaxyPreview.FromSnapshot(snap)));
        }

        private static void WorkspaceVersions()
        {
            var directory = Directory.CreateTempSubdirectory("tw-designer-");
            try
            {
                var store = new UserProfileStore(directory.FullName);
                var initial = store.SaveVersioned("draft", Draft(), null);
                var original = store.LoadVersioned("draft", out var browsed);
                Require(initial.Matches(browsed));
                var changed = original.Clone();
                changed.Seed++;
                var external = store.SaveVersioned("draft", changed, browsed);
                File.SetLastWriteTimeUtc(external.Path, browsed.Modified);
                void RejectChange(Action action)
                {
                    try { action(); }
                    catch (UserProfileChangedException) { return; }
                    throw new Exception("Expected a stale profile rejection.");
                }
                RejectChange(() => store.CheckVersion("draft", browsed));
                RejectChange(() => store.SaveVersioned("draft", original, browsed));
                RejectChange(() => store.RenameVersioned("draft", "renamed", browsed));
                RejectChange(() => store.Delete("draft", browsed));
                Require(store.LoadVersioned("draft", out var current).Seed == changed.Seed);
                var renamed = store.RenameVersioned("draft", "renamed", current);
                store.CheckVersion("renamed", renamed);
                store.Delete("renamed", renamed);
                RejectChange(() => store.CheckVersion("renamed", renamed));
            }
            finally { directory.Delete(true); }
        }

        private static SystemPreview SnapshotForTree(PlanetTree tree, int id, Func<int, double> radius = null, int seed = 0)
        {
            var planets = tree.Compile(id == 1).Select(b => new PlanetSnapshot
            {
                Id = id * 100 + b.Index + 1, Seed = seed, OrbitIndex = b.OrbitIndex, OrbitAround = b.ParentOrdinal,
                ParentPlanetId = b.IsMoon ? id * 100 + b.ParentIndex + 1 : 0, Theme = b.Index + 1,
                RealRadius = b.Gas ? b.GasScale * 80 : b.TerrestrialRadius,
                Type = b.Gas ? "Gas" : "Desert", GasItems = b.Gas ? new[] { 1120, 1121 } : null,
                OrbitRadius = radius?.Invoke(b.Index) ?? (b.IsMoon ? 0.015 * b.MoonSlot : b.PrimaryOrdinal * 0.8)
            }).ToArray();
            return GalaxyPreview.FromSnapshot(new GalaxySnapshot { StarCount = 1, BirthPlanetId = 103,
                Stars = new[] { new StarSnapshot { Id = id, Seed = 100 + id, Planets = planets } } }).Systems[0];
        }

        private static void DesignerEntryDraft()
        {
            foreach (var mode in new[] { GenerationMode.Simple, GenerationMode.Expert })
            {
                var draft = NewGameSettings.CreateNaturalGeneration();
                draft.Mode = mode;
                draft.Seed = 5590604;
                draft.StarCount = 64;
                draft.Expanded = true;
                draft.AstrophysicalRules = false;
                var rules = draft.Layout.PlanetaryLayout;
                rules.BirthSizeSteps = 8;
                rules.RockySizes = new WeightedCount(2, 4, new[] { 8, 2, 1 });
                rules.GiantSizes = new WeightedCount(8, 10, new[] { 2, 3, 5 });
                var before = UserProfileJson.Serialize(draft);
                draft.Master = MasterDesign.CreateGalacticTemplate(1);
                UI.GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
                draft.Mode = GenerationMode.Master;
                var frozen = draft.Freeze();
                Require(frozen.Seed == 5590604 && frozen.StarCount == 64 && !frozen.UsesAstrophysicalRules);
                var birth = frozen.CopyMaster().Stars[0].Layout.PlanetaryLayout;
                Require(birth.BirthSizeSteps == 8 && birth.RockySizes.Weights.SequenceEqual(rules.RockySizes.Weights) &&
                    birth.GiantSizes.Weights.SequenceEqual(rules.GiantSizes.Weights));
                var current = draft.Master.Stars[0].Layout.PlanetaryLayout;
                var overrides = new UI.GalaxySetupPanel.BirthWeightOverrides();
                current.RockySizes.Weights[0] = 1;
                overrides.MarkEdited(draft, current.RockySizes);
                UI.GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
                Require(current.RockySizes.Weights[0] == 1 && rules.RockySizes.Weights[0] == 8);
                draft.Mode = mode;
                TitanWorlds.Configuration.GenerationPresets.Apply(draft, TitanWorlds.Configuration.GenerationPreset.LargeWorlds);
                draft.Layout.PlanetaryLayout.BirthSizeSteps = 6;
                UI.GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
                overrides.Sync(draft);
                Require(current.BirthSizeSteps == 6 && current.RockySizes.Weights[0] == 1 &&
                    current.GiantSizes.Weights.SequenceEqual(draft.Layout.PlanetaryLayout.GiantSizes.Weights) &&
                    !ReferenceEquals(current.RockySizes, draft.Layout.PlanetaryLayout.RockySizes) &&
                    !ReferenceEquals(current.GiantSizes, draft.Layout.PlanetaryLayout.GiantSizes));
                draft.Layout.PlanetaryLayout = rules;
                draft.Expanded = true;
                draft.Master = null;
                Require(UserProfileJson.Serialize(draft) == before);
            }
        }

        private static void BirthWeightInheritance()
        {
            foreach (bool customizeRocky in new[] { true, false })
            {
                var draft = NewGameSettings.CreateNaturalGeneration();
                draft.Mode = GenerationMode.Expert;
                GenerationPresets.Apply(draft, GenerationPreset.MorePlanets);
                draft.Master = MasterDesign.CreateGalacticTemplate(1);
                var overrides = UI.GalaxySetupPanel.BirthWeightOverrides.FromDraft(draft);
                void Enter()
                {
                    UI.GalaxySetupPanel.PrepareMasterBirthLayout(draft, draft.Master);
                    overrides.Sync(draft);
                    draft.Mode = GenerationMode.Master;
                    draft.Freeze();
                }
                Enter();
                // After a visit without any birth edits, Expert changes must still flow through.
                draft.Mode = GenerationMode.Expert;
                var outside = draft.Layout.PlanetaryLayout;
                Require(UI.GalaxySetupPanel.ChangePlanetaryWeight(outside.RockySizes, 2, 10, 2, 222));
                overrides.MarkEdited(draft, outside.RockySizes);
                Enter();
                var birth = draft.Master.Stars[0].Layout.PlanetaryLayout;
                Require(birth.RockySizes.Weight(2) == 222 && !ReferenceEquals(outside.RockySizes, birth.RockySizes));
                var edited = customizeRocky ? birth.RockySizes : birth.GiantSizes;
                Require(UI.GalaxySetupPanel.ChangePlanetaryWeight(edited, 2, 10, 2, 111));
                overrides.MarkEdited(draft, edited);
                draft.Mode = GenerationMode.Simple;
                GenerationPresets.Apply(draft, GenerationPreset.MoonRich);
                Enter();
                Require((customizeRocky ? birth.RockySizes : birth.GiantSizes).Weight(2) == 111);
                Require((customizeRocky ? birth.GiantSizes : birth.RockySizes).Weight(2) != 111);

                draft = UserProfileJson.Parse(UserProfileJson.Serialize(draft));
                overrides = UI.GalaxySetupPanel.BirthWeightOverrides.FromDraft(draft);
                draft.Mode = GenerationMode.Expert;
                GenerationPresets.Apply(draft, GenerationPreset.LargeWorlds);
                Enter();
                birth = draft.Master.Stars[0].Layout.PlanetaryLayout;
                outside = draft.Layout.PlanetaryLayout;
                Require((customizeRocky ? birth.RockySizes : birth.GiantSizes).Weight(2) == 111);
                var inherited = customizeRocky ? birth.GiantSizes : birth.RockySizes;
                var source = customizeRocky ? outside.GiantSizes : outside.RockySizes;
                Require(GenerationPresets.SameWeights(inherited, source) && !ReferenceEquals(inherited.Weights, source.Weights));
            }
        }

        private static void MoonListSelection()
        {
            var preview = SnapshotForTree(Home(), 1);
            var inherited = new DesignerSystem(1, null, preview);
            var tree = PlanetTree.Capture(preview);
            var parent = inherited.AddMoon(tree, DesignerTarget.Inherited(1, 102));
            Require(parent.Equals(DesignerTarget.Body(1, tree.Children(0)[1].Key)));
            var edit = new HostEdit { HostId = 1, NativeSeed = 101, Planets = tree };
            var pending = new DesignerSystem(1, edit, null);
            Require(pending.Find(parent).Address == "II");
            Require(pending.Rows.Where(r => r.Parent == parent.Id).Select(r => r.Address)
                .SequenceEqual(new[] { "II-1", "II-2", "II-3" }));
            var next = tree.Clone();
            Require(pending.AddMoon(next, parent).Equals(parent));
            Require(tree.Children(parent.Id).Count == 3 && next.Children(parent.Id).Count == 4);
            var edits = new GalaxyEdits(1, 20);
            edits.Hosts.Add(1, edit);
            var changed = edits.Clone();
            changed.For(1).Planets = next;
            var ready = new DesignerSystem(1, changed.For(1), SnapshotForTree(next, 1));
            Require(!ready.Mismatch && ready.Resolve(parent).Equals(parent));
            Require(ready.Find(DesignerTarget.Body(1, next.BirthKey)).Result.Id == 103);
            var history = new DesignerHistory();
            history.Record(edits, parent);
            Require(history.Travel(false, 1, 20, changed, parent, _ => true, out var undo) &&
                undo.Selection.Equals(parent) && undo.Edits.For(1).Planets.Children(parent.Id).Count == 3);
            Require(history.Travel(true, 1, 20, undo.Edits, undo.Selection, _ => true, out var redo) &&
                redo.Selection.Equals(parent) && redo.Edits.For(1).Planets.Children(parent.Id).Count == 4);
        }

        private static void PrimaryOrbitEdits()
        {
            var home = Home();
            var model = new DesignerSystem(1, new HostEdit { HostId = 1, Planets = home }, null);
            Require(model.PrimaryCount == 3 && model.CanAddPrimary);
            Require(model.Rows.Where(r => !r.IsMoon || r.Birth).All(r => !model.CanRemove(r)));
            var star = DesignerTarget.Star(1);
            var next = home.Clone();
            Require(model.AddPrimary(next, star).Equals(star));
            var fourth = next.Children(0)[3];
            next.Add(fourth.Key, false, 2);
            var result = SnapshotForTree(next, 1);
            var inherited = new DesignerSystem(1, null, result);
            var row = inherited.Rows.Single(r => r.Address == "IV");
            Require(inherited.CanRemove(row));
            var captured = PlanetTree.Capture(result);
            Require(inherited.RemoveBody(captured, row, star).Equals(star));
            captured.Validate(true);
            Require(captured.Nodes.Count == home.Nodes.Count && captured.Children(0).Count == 3);
            Require(captured.Compile(true)[2].Birth);
            var moonRow = inherited.Rows.Single(r => r.Address == "IV-1");
            Require(inherited.CanRemove(moonRow));
            var moonTree = PlanetTree.Capture(result);
            var afterMoonRemoval = inherited.RemoveBody(moonTree, moonRow, moonRow.Target);
            moonTree.Validate(true);
            var expectedParent = DesignerTarget.Body(1, moonTree.Children(0)[3].Key);
            Require(afterMoonRemoval.Equals(expectedParent) && moonTree.Children(expectedParent.Id).Count == 0);
            var afterEdit = new GalaxyEdits(1, 20);
            afterEdit.Hosts.Add(1, new HostEdit { HostId = 1, NativeSeed = 101, Planets = moonTree });
            var moonHistory = new DesignerHistory();
            // The first inherited removal starts with no edits and with the moon selected.
            moonHistory.Record(null, moonRow.Target, InheritedFocus.Capture(inherited, moonRow.Target));
            Require(moonHistory.Travel(false, 1, 20, afterEdit, afterMoonRemoval, _ => true, out var moonUndo));
            Require(moonUndo.Edits == null && moonUndo.Selection.Equals(star) && moonUndo.Focus.HasValue);
            var restored = new DesignerSystem(1, null, SnapshotForTree(next, 1));
            var selected = moonUndo.Focus.Value.Resolve(restored);
            Require(selected.HasValue && restored.Find(selected.Value).Address == "IV-1");
            Require(moonUndo.Focus.Value.Resolve(new DesignerSystem(1, null, null)) == null);
            Require(moonUndo.Focus.Value.Resolve(new DesignerSystem(1, null, SnapshotForTree(home, 1))) == null);
            Require(moonUndo.Focus.Value.Resolve(new DesignerSystem(1, null, SnapshotForTree(next, 1, seed: 999))) == null);
            Require(moonHistory.Travel(true, 1, 20, null, selected.Value, _ => true, out var moonRedo,
                InheritedFocus.Capture(restored, selected.Value)));
            Require(moonRedo.Selection.Equals(expectedParent) && moonRedo.Edits.For(1).Planets.Children(expectedParent.Id).Count == 0);
            Require(moonHistory.Travel(false, 1, 20, moonRedo.Edits, moonRedo.Selection, _ => true, out var again));
            Require(again.Focus?.Resolve(restored)?.Equals(selected.Value) == true);
            fourth.GroupLocked = true;
            var locked = new DesignerSystem(1, new HostEdit { HostId = 1, Planets = next }, null);
            Require(locked.Rows.Where(r => r.Ordinal == 4).All(r => !locked.CanRemove(r)));
            var outer = new PlanetTree();
            outer.Add(0, false, 2);
            DesignerSystem Model() => new DesignerSystem(2, new HostEdit { HostId = 2, Planets = outer }, null);
            var single = Model();
            Require(!single.CanRemove(single.Rows.Single()));
            while (outer.Children(0).Count < PlanetaryLayout.MaximumPrimaries) outer.Add(0, false, 2);
            Require(!Model().CanAddPrimary);
        }

        private static void WorkspaceIdentity()
        {
            var result = SnapshotForTree(Home(), 1);
            var inherited = new DesignerSystem(1, null, result);
            var previewMoon = DesignerTarget.Inherited(1, 105);
            Require(!inherited.Mismatch && inherited.Find(previewMoon).Address == "I-1");
            Require(inherited.Rows[1].Target.Id == 105 && inherited.Rows[3].Result.Id == 103);
            var tree = PlanetTree.Capture(result);
            var selected = inherited.CaptureSelection(tree, previewMoon);
            var edit = new HostEdit { HostId = 1, NativeSeed = 101, Planets = tree };
            var current = new DesignerSystem(1, edit, result);
            Require(current.Find(selected).Result.Id == 105 && current.Find(selected).Parent == tree.Children(0)[0].Key);
            Require(current.Find(DesignerTarget.Body(1, tree.BirthKey)).Result.Id == 103);
            Require(current.Find(previewMoon) == null && current.Find(DesignerTarget.Body(2, selected.Id)) == null);
            Require(current.Resolve(DesignerTarget.Star(1, 3)).Equals(DesignerTarget.Star(1)));
            Require(new DesignerSystem(2, null, result).Mismatch);
            edit.NativeSeed++;
            Require(new DesignerSystem(1, edit, result).Mismatch);
            edit.NativeSeed--;
            var altered = edit.Clone();
            altered.Planets.Find(selected.Id).Steps--;
            Require(new DesignerSystem(1, altered, result).Mismatch);
            altered = edit.Clone();
            altered.Planets.Find(selected.Id).ThemeId = 11;
            Require(new DesignerSystem(1, altered, result).Mismatch);
            var destination = tree.Children(0)[2];
            Require(DesignerEditing.Destination(tree, selected.Id, destination.Key) == MoonDestination.TooSmall);
            destination.Steps = tree.Find(selected.Id).Steps;
            tree.Reparent(selected.Id, destination.Key);
            var stale = new DesignerSystem(1, edit, result);
            Require(stale.Mismatch && stale.Rows.All(r => r.Result == null));
            var updated = new DesignerSystem(1, edit, SnapshotForTree(tree, 1));
            Require(!updated.Mismatch && updated.Find(selected).Address == "III-1");
            Require(updated.AfterRemoval(selected.Id).Id == tree.Children(0)[2].Key);
        }

        private static void WorkspaceTransfer()
        {
            var tree = new PlanetTree();
            var small = tree.Add(0, false, 2);
            var full = tree.Add(0, true, 2);
            for (int i = 0; i < 8; i++) tree.Add(full.Key, false, 2);
            var src = tree.Add(0, false, 6);
            var dest = tree.Add(0, true, 8);
            var moon = tree.Add(src.Key, false, 4);
            moon.IncludeVeins = 1u << 4;
            moon.Rotation = BodyRotationChoice.TidalLocked;
            MoonDestination Rule(DesignBody p) => DesignerEditing.Destination(tree, moon.Key, p.Key);
            Require(Rule(small) == MoonDestination.TooSmall && Rule(src) == MoonDestination.Current);
            Require(Rule(full) == MoonDestination.Full && Rule(moon) == MoonDestination.NotPrimary);
            dest.GroupLocked = true;
            Require(Rule(dest) == MoonDestination.Locked);
            dest.GroupLocked = false;
            Require(Rule(dest) == MoonDestination.Allowed);
            Require(DesignerEditing.ChangeClearsSettings(moon) && !DesignerEditing.ChangeClearsSettings(src));
            var home = Home();
            Require(DesignerEditing.Destination(home, home.BirthKey, 1) == MoonDestination.Protected);
            var state = new GalaxyEdits(20, 20);
            state.Hosts.Add(15, new HostEdit { HostId = 15, NativeSeed = 115, Planets = tree });
            var selected = DesignerTarget.Body(15, moon.Key);
            var history = new DesignerHistory();
            history.Record(state, selected);
            var next = state.Clone();
            next.For(15).Planets.Reparent(moon.Key, dest.Key);
            next.For(15).Validate(20);
            Require(!history.Travel(false, 20, 20, next, selected, _ => false, out _) && history.UndoCount == 1);
            Require(history.Travel(false, 20, 20, next, selected, _ => true, out var undo));
            Require(undo.Selection.Equals(selected) && undo.Edits.For(15).Planets.Find(moon.Key).Parent == src.Key);
            Require(history.Travel(true, 20, 20, state, selected, _ => true, out var redo));
            var moved = redo.Edits.For(15).Planets.Find(redo.Selection.Id);
            Require(moved.Parent == dest.Key && moved.Steps == 4 && moved.IncludeVeins == moon.IncludeVeins);
            for (int i = 0; i < 31; i++) history.Record(next, selected);
            Require(history.UndoCount == 30 && history.RedoCount == 0);
            Require(!history.Travel(false, 21, 20, state, selected, _ => true, out _) && history.UndoCount == 0);
        }

        private static void DesignerPromptText()
        {
            string Message(int count) => UI.GalaxySetupPanel.TemplateReplacement(20, count, false);
            Require(!Message(0).Contains("0 edited") && Message(0).Contains("seed 20 and all rules"));
            Require(Message(1).Contains("1 edited system.") && Message(2).Contains("2 edited systems."));
            Require(UI.GalaxySetupPanel.TemplateReplacement(20, 1, true).Contains("1 个逐系设计"));
            Require(UI.GalaxySetupPanel.PreviewRecovery(true, true).Contains("撤销"));
            Require(!UI.GalaxySetupPanel.PreviewRecovery(false, false).Contains("Undo"));
        }

        private static void LeaderClearance()
        {
            var tree = new PlanetTree();
            for (int i = 0; i < 16; i++) tree.Add(0, false, 10);
            for (int i = 0; i < 8; i++) tree.Add(1, false, 2);
            for (int i = 0; i < 8; i++) tree.Add(2, false, 2);
            var edit = new HostEdit { HostId = 15, NativeSeed = 115, Planets = tree };
            edit.Resize(4);
            var model = new DesignerSystem(15, edit, null);
            var selected = DesignerTarget.Body(15, 1);
            var plot = new DesignerProjection();
            var labels = new DesignerLabelLayout();
            var captions = model.Rows.ToDictionary(row => row.Target, row => row.Address + "  5×");
            foreach (int width in new[] { 412, 556, 746 })
            for (int i = 0; i < 32; i++)
            {
                var camera = new DesignerCamera { Yaw = i * Math.PI / 16 };
                int height = width == 746 ? 538 : 430;
                plot.System(model, selected, camera, width, height, OrbitScope.System, false, null, true);
                Require(plot.Markers.Count(m => !m.Local) == 36);
                labels.Arrange(plot, model, selected, default, captions, null, width, height);
                Require(labels.Leader.HasValue && labels.Labels[0].Target.Equals(selected));
                var (from, to) = labels.Leader.Value;
                foreach (var m in plot.Markers.Where(m => model.Find(m.Target)?.IsMoon == true))
                for (int sample = 0; sample <= 80; sample++)
                {
                    var point = new ChartPoint(from.X + (to.X - from.X) * sample / 80,
                        from.Y + (to.Y - from.Y) * sample / 80);
                    Require(point.SquaredDistance(m.Point) >= 64 - 1e-6);
                }
            }
        }

        private static void CrowdedPrimary()
        {
            var tree = new PlanetTree();
            for (int i = 0; i < 16; i++) tree.Add(0, false, 10);
            for (int i = 0; i < 16; i++) tree.Add(1 + i / 8, false, 2);
            var edit = new HostEdit { HostId = 15, NativeSeed = 115, Planets = tree };
            var model = new DesignerSystem(15, edit, SnapshotForTree(tree, 15));
            var captions = model.Rows.ToDictionary(r => r.Target, r => r.Address + "  5×");
            var plot = new DesignerProjection();
            var layout = new DesignerLabelLayout();
            var selected = DesignerTarget.Body(15, 1);
            int connected = 0;
            foreach (int width in new[] { 412, 556, 760 })
            for (int i = 0; i < 16; i++)
            {
                var camera = new DesignerCamera { Yaw = i * Math.PI / 8 };
                plot.System(model, selected, camera, width, 430, OrbitScope.System, false, null, true);
                layout.Arrange(plot, model, selected, default, captions, null, width, 430);
                var label = layout.Labels.First();
                Require(label.Target.Equals(selected) && label.Text == captions[selected]);
                Require(plot.TryMarker(selected, false, out var origin));
                if (layout.Leader is var leader && leader.HasValue)
                {
                    connected++;
                    var (start, end) = leader.Value;
                    Require(Math.Abs(start.SquaredDistance(origin) - 324) < 1e-5);
                    Require(DesignerProjection.Valid(end) && end.SquaredDistance(origin) > 324);
                }
                if (plot.HasInset)
                    Require(!label.Bounds.Intersects(new DesignerLabelLayout.Box(plot.InsetCenter.X, plot.InsetCenter.Y,
                        2 * plot.InsetRadius, 2 * plot.InsetRadius)));
                foreach (var m in plot.Markers)
                    if (!m.Local) Require(!label.Bounds.Intersects(new DesignerLabelLayout.Box(m.Point.X, m.Point.Y, 28, 28)));
            }
            Require(connected > 0);
            layout.Clear();
            Require(!layout.Leader.HasValue);
        }

        private static void WorkspaceCaptions()
        {
            var tree = new PlanetTree();
            for (int i = 0; i < 16; i++) tree.Add(0, false, 10);
            for (int i = 0; i < 16; i++) tree.Add(1 + i / 8, false, 2);
            var model = new DesignerSystem(15, new HostEdit { HostId = 15, NativeSeed = 115, Planets = tree },
                SnapshotForTree(tree, 15));
            var captions = model.Rows.ToDictionary(row => row.Target, row => row.Address + "  5×");
            captions.Add(DesignerTarget.Star(15), "A");
            var plot = new DesignerProjection();
            var labels = new DesignerLabelLayout();
            var camera = new DesignerCamera();
            var focus = DesignerTarget.Body(15, 12);
            var moon = DesignerTarget.Body(15, 17);
            int hoverCount = 0;
            foreach (int width in new[] { 412, 556, 760 })
            foreach (bool au in new[] { false, true })
            for (int angle = 0; angle < 12; angle++)
            {
                camera.Yaw = angle * Math.PI / 6;
                plot.System(model, focus, camera, width, 430, OrbitScope.System, au, null, false);
                labels.Arrange(plot, model, focus, moon, captions, null, width, 430);
                Require(labels.Labels.Count > 0 && labels.Labels.Count <= width * 430 / 16500);
                Require(labels.Labels[0].Target.Equals(focus) && labels.Labels[0].Text == captions[focus]);
                for (int i = 0; i < labels.Labels.Count; i++)
                {
                    var item = labels.Labels[i];
                    var box = item.Bounds;
                    if (item.Target.Equals(moon)) hoverCount++;
                    else if (item.Target.IsPlanet && !item.Target.Equals(focus))
                        Require(!model.Find(item.Target).IsMoon && item.Text == model.Find(item.Target).Address);
                    Require(Math.Abs(box.X) + box.Width / 2 <= width / 2 && Math.Abs(box.Y) + box.Height / 2 <= 215);
                    for (int j = 0; j < i; j++) Require(!box.Intersects(labels.Labels[j].Bounds));
                    foreach (var marker in plot.Markers)
                        Require(!box.Intersects(new DesignerLabelLayout.Box(marker.Point.X, marker.Point.Y, 28, 28)));
                }
                Require(plot.Markers.Count == 33 && plot.Rings.Count == 16);
            }
            Require(hoverCount > 0);
            plot.System(model, moon, camera, 760, 540, OrbitScope.Moons, false, null, false);
            labels.Arrange(plot, model, moon, default, captions, null, 760, 540);
            Require(labels.Labels[0].Target.Equals(moon) && labels.Labels.Count > 2);
            labels.Clear();
            Require(labels.Labels.Count == 0);
        }

        private static void WorkspaceProjection()
        {
            var tree = new PlanetTree();
            for (int i = 0; i < 16; i++) tree.Add(0, false, 10);
            for (int i = 0; i < 16; i++) tree.Add(1 + i / 8, false, 2);
            var model = new DesignerSystem(15, new HostEdit { HostId = 15, NativeSeed = 115, Planets = tree },
                SnapshotForTree(tree, 15));
            Require(!model.Mismatch && model.Rows.Count == 32);
            var map = new DesignerProjection();
            var camera = new DesignerCamera();
            foreach (var width in new[] { 1024, 1180, 1480 })
            {
                var layout = new DesignerPanes(width, true);
                Require(Math.Abs(layout.Chart - (width == 1480 ? 760 : width == 1180 ? 556 : 412)) < 0.01);
                map.System(model, DesignerTarget.Star(15), camera, layout.Chart, 500, OrbitScope.System, false, null, false);
                Require(map.Markers.Count == 33 && map.Rings.Count == 16 && map.UnitsPerAu == 0);
                foreach (var m in map.Markers)
                {
                    var hit = map.Pick(m.Point, default);
                    Require(hit.Target.Equals(m.Target));
                }
                Require(map.Pick(new ChartPoint(layout.Chart, 0), default).Count == 0);
            }
            var cursor = new ChartPoint(92, -55);
            camera.Pan(24, -8);
            var world = new ChartPoint(68, -47);
            camera.ZoomAt(cursor, 1.7);
            Require(camera.Project(world).SquaredDistance(cursor) < 1e-12);
            camera.Reset();
            Require(camera.Zoom == 1 && camera.Offset.Length == 0);
        }

        private static void WorkspaceScales()
        {
            var tree = Home();
            var m = new DesignerSystem(1, null, SnapshotForTree(tree, 1));
            var focus = DesignerTarget.Inherited(1, 103);
            var p = new DesignerProjection();
            var cam = new DesignerCamera();
            p.System(m, focus, cam, 720, 500, OrbitScope.System, true, null, true);
            Require(p.HasInset && p.Parent.Id == 102 && p.InsetUnitsPerAu > p.UnitsPerAu * 10);
            Require(Math.Abs(p.UnitsPerAu * 2.4 - p.Extent) < 1e-8);
            Require(p.TryMarker(focus, true, out var x) && p.Pick(x, default).Target.Equals(focus));
            p.System(m, focus, cam, 720, 500, OrbitScope.Moons, true, null, true);
            Require(p.Scope == OrbitScope.Moons && !p.HasInset && p.Rings.Count == 2 &&
                Math.Abs(p.UnitsPerAu * 0.03 - p.Extent) < 1e-8);
            var unknown = new DesignerSystem(1, null, SnapshotForTree(tree, 1, i => i == 0 ? double.NaN : 0));
            p.System(unknown, focus, cam, 720, 500, OrbitScope.System, true, null, true);
            Require(p.UnitsPerAu == 0 && p.Markers.All(v => DesignerProjection.Valid(v.Point)));
            var partial = new DesignerSystem(1, null, SnapshotForTree(tree, 1, i => i == 0 ? double.PositiveInfinity : 1));
            p.System(partial, focus, cam, 720, 500, OrbitScope.System, true, null, false);
            Require(!p.TryMarker(DesignerTarget.Inherited(1, 101), false, out _) && partial.Rows.Count == 6);
        }

        private static void WorkspaceSearch()
        {
            var settings = Draft();
            string json = UserProfileJson.Serialize(settings);
            var preview = GalaxyPreview.FromSnapshot(new GalaxySnapshot { StarCount = 20, BirthStarId = 1,
                Stars = Enumerable.Range(1, 20).Select(i => new StarSnapshot { Id = i, Seed = 100 + i, X = i == 1 ? 0 : 5,
                    DisplayName = "Star " + i }).ToArray() });
            var edits = new GalaxyEdits(settings.Seed, 20);
            edits.Hosts.Add(15, new HostEdit { HostId = 15, NativeSeed = 115 });
            var filter = new HashSet<int>();
            foreach (var star in preview.Systems)
                if (DesignerSearch.Matches(star, edits, DesignerFilter.Edited, "star")) filter.Add(star.StarId);
            Require(filter.SetEquals(new[] { 15 }));
            Require(DesignerSearch.Matches(preview.Systems[14], edits, DesignerFilter.All, "#15") &&
                !DesignerSearch.Matches(preview.Systems[14], edits, DesignerFilter.All, "1"));
            var projection = new DesignerProjection();
            var map = new DesignerMap(preview.Systems);
            var camera = new DesignerCamera();
            projection.Galaxy(map, camera, 700, 460, filter);
            Require(projection.Markers.Count == 1 && projection.Markers[0].Target.Host == 15);
            filter.Add(16);
            for (int i = 0; i < 20; i++)
            {
                camera.Yaw = i * 0.18;
                projection.Galaxy(map, camera, 700, 460, filter);
                var hit = projection.Pick(projection.Markers[0].Point, DesignerTarget.Star(15));
                Require(hit.Target.Host == 16 && hit.Position == 2 && hit.Count == 2);
            }
            Require(settings.Edits == null && UserProfileJson.Serialize(settings) == json);
        }

        private static void WorkspaceTracks()
        {
            var draft = Draft();
            var stars = GalacticCentralContractTests.NativeHosts(Desc(draft));
            draft.Edits = new GalaxyEdits(draft.Seed, draft.StarCount);
            draft.Edits.Hosts.Add(17, Edit(stars.stars[16], StarChoice.K, StarChoice.M, StarChoice.WhiteDwarf, StarChoice.M));
            var contract = RoundTrip(draft);
            var central = contract.Galactic.ForHost(17).Central;
            var tracks = new StellarTracks(central);
            Require(tracks.Paths.Length == 4 && tracks.Paths.All(p => p.Length == 257 && p.All(DesignerProjection.Valid)));
            Require(tracks.DysonAvailable && !tracks.Wide && tracks.OuterAu > 0);
            Require(P2ContractJson.ComputeInputFingerprint(contract) == contract.InputFingerprint &&
                P2ContractJson.ComputeContractSha256(contract) == contract.ContractSha256);
        }

        private static void WorkspaceDiagnostics()
        {
            Require(DesignerEditing.ErrorHost("galactic.host[15].orbits[0]", 20) == 15);
            Require(DesignerEditing.ErrorHost("designer.host[15].bodies[0].themeId", 20) == 15);
            Require(DesignerEditing.ErrorHost("galactic.systems[0]", 20) == 1);
            foreach (string invalid in new[] { null, "galactic.host[0]", "galactic.systems[20]", "galactic.host[99]",
                "galactic.host[", "master.stars[1]", "galactic.host[-1]", "designer.planet[9]" })
                Require(DesignerEditing.ErrorHost(invalid, 20) == 0);
            Require(DesignerSearch.MatchesName("Volcanic ash", 9, "ASH") &&
                DesignerSearch.MatchesName("火山灰", 9, "山灰") &&
                DesignerSearch.MatchesName(null, 9, " #9 ") && !DesignerSearch.MatchesName("19", 19, "#9"));
            var t = new PlanetTree();
            var first = t.Add(0, false, 4);
            var second = t.Add(0, true, 2);
            t.BirthKey = t.Add(second.Key, false, 2).Key;
            var another = t.Add(second.Key, false, 2);
            Require(DesignerEditing.Destination(t, another.Key, first.Key) == MoonDestination.BirthOrbit);
            t.Add(0, false, 4);
            Require(DesignerEditing.Destination(t, another.Key, first.Key) == MoonDestination.Allowed);
            foreach (int width in new[] { 1024, 1100, 1179, 1180, 1320, 1480 })
            foreach (bool drawer in new[] { false, true })
            {
                var panes = new DesignerPanes(width, drawer);
                Require(panes.Chart >= 412 && panes.Tree >= 220 &&
                    Math.Abs(panes.Tree + panes.Chart + panes.Inspector + (panes.Inspector > 0 ? 56 : 44) - width) < 0.01);
                Require((panes.Inspector == 0) == (width < 1180 && !drawer));
            }
        }

        private static void MissingScroll()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(UI.GalaxySetupPanel);
            var panel = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            var rows = type.GetField("_systemRows", flags);
            rows.SetValue(panel, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(rows.FieldType));
            type.GetMethod("RefreshSystemRows", flags).Invoke(panel, BindingFlags.DoNotWrapExceptions, null, null, null);
        }

        private static void ReleasedChart()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var type = typeof(UI.DesignerStarMap);
            var chart = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            foreach (string name in new[] { "_labels", "_captions", "_layout" })
            {
                var field = type.GetField(name, flags);
                field.SetValue(chart, Activator.CreateInstance(field.FieldType, true));
            }
            var labels = (System.Collections.IList)type.GetField("_labels", flags).GetValue(chart);
            labels.Add(Activator.CreateInstance(labels.GetType().GetGenericArguments()[0]));
            type.GetField("_interactive", flags).SetValue(chart, true);
            type.GetField("_camera", flags).SetValue(chart, new DesignerCamera());
            type.GetMethod("Release", flags).Invoke(chart, BindingFlags.DoNotWrapExceptions, null, null, null);
            Require(labels.Count == 0 && !(bool)type.GetField("_interactive", flags).GetValue(chart));
            Require(type.GetField("_camera", flags).GetValue(chart) == null);
            type.GetMethod("Release", flags).Invoke(chart, BindingFlags.DoNotWrapExceptions, null, null, null);
            foreach (string name in new[] { "OnDrag", "OnScroll" })
                type.GetMethod(name, flags).Invoke(chart, new object[] { null });
        }

        private static void WorkspaceOverlays()
        {
            static bool SetsRaycast(MethodBase method, bool value)
            {
                var il = P5DysonUiTests.OriginalInstructions(method);
                var operand = il[0].GetType().GetField("operand");
                var opcode = il[0].GetType().GetField("opcode");
                for (int i = 1; i < il.Count; i++)
                    if (operand.GetValue(il[i]) is MethodInfo setter && setter.Name == "set_raycastTarget" &&
                        opcode.GetValue(il[i - 1]).Equals(value ? System.Reflection.Emit.OpCodes.Ldc_I4_1 :
                            System.Reflection.Emit.OpCodes.Ldc_I4_0)) return true;
                return false;
            }
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            foreach (var type in new[] { typeof(UI.GalaxySetupPanel), typeof(UI.DesignerTrialWindow) })
                Require(SetsRaycast(type.GetConstructors(flags).Single(), true));
            Require(SetsRaycast(typeof(UI.DesignerStarMap).GetMethod("PlaceLabel", flags), false));
            Require(SetsRaycast(typeof(UI.DesignerStarMap).GetMethod("UpdateLeader", flags), false));
            Require(SetsRaycast(typeof(UI.SetupControls).GetMethod("Label", flags), false));
            Require(UI.DesignerInk.Backdrop.a == 1f);
        }

        private static void WorkspacePanelBindings()
        {
            string[] Calls(string name)
            {
                var method = typeof(UI.GalaxySetupPanel).GetMethod(name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new MissingMethodException(name);
                var il = P5DysonUiTests.OriginalInstructions(method);
                var operand = il[0].GetType().GetField("operand");
                return il.Cast<object>().Select(i => operand.GetValue(i)).OfType<MethodInfo>().Select(m => m.Name).ToArray();
            }
            Require(Calls("RenderTab").Contains("RenderDesignerWorkspace"));
            Require(Calls("RenderHeader").Contains("EnterDesigner"));
            var entry = Calls("EnterDesigner");
            Require(!entry.Contains("Ask") && entry.Contains("ChangeMode") && entry.Contains("ToggleDesigner"));
            Require(Calls("DrawDesignerInspector").Contains("RenderPrimaryOrbits"));
            Require(Calls("DrawDesignerTree").Contains("AddPrimaryOrbit"));
            Require(Calls("ChangeMode").Contains("PrepareMasterBirthLayout") && Calls("ChangeMode").Contains("Sync"));
            Require(typeof(UI.GalaxySetupPanel).GetMethod("PrepareMasterBirthLayout",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetParameters().Length == 2);
            Require(Calls("EditWeight").Contains("MarkEdited") && Calls("LoadDraft").Contains("FromDraft"));
            Require(Calls("RenderPlanetDesigner").Contains("RenderMoonList"));
            Require(Calls("ConfirmBodyRemoval").Contains("Ask"));
            Require(Calls("ToggleDesigner").Contains("CheckDesignRules"));
            Require(Calls("Start").Contains("TryGetStart") && Calls("Start").Contains("get_CurrentDesignerPreview"));
            Require(Calls("ComputePreview").Contains("AcceptDesignerPreview"));
            Require(Calls("Close").Contains("ReleaseDesignerPreview"));
            Require(Calls("ApplyDesign").Contains("SchedulePreview") && Calls("ChangeTree").Contains("Validate"));
            Require(Calls("SelectParent").Contains("Ask") && Calls("ChangeRole").Contains("Ask"));
            Require(Calls("Tick").Contains("TickTrial") && Calls("Tick").Contains("CloseTrial") &&
                Calls("Close").Contains("CloseTrial") && Calls("Dispose").Contains("CloseTrial") &&
                Calls("ResetPreviewRequest").Contains("CloseTrial"));
            Require(Calls("DrawDesignerHeader").Contains("BrowseTemplates") &&
                Calls("RenderSavedProfileList").Contains("BrowseTemplates") &&
                Calls("RenderMasterSettings").Contains("BrowseTemplates") &&
                Calls("DrawDesignerInspector").Contains("BrowseCopy"));
            var apply = Calls("ApplyTrial");
            Require(apply.Contains("RequireAdoptableSettings") && apply.Contains("TrialStillCurrent") &&
                apply.Contains("ScratchMatches") && apply.Contains("Take") && apply.Contains("LoadDraft") &&
                apply.Count(name => name == "ApplyDesign") == 1 && !apply.Any(name => name is "Save" or "Start"));
            foreach (string name in new[] { "SelectDesignerObject", "SelectDesignHost", "SwitchDesignerView",
                "PickDesignerTarget", "SetOrbitScope", "DrawHostResults", "ToggleDesignerDetail", "DrawDesignerChart",
                "OpenTrial", "QueueTrial", "TickTrial", "DiscardTrial", "CloseTrial", "PickTrialTarget", "SelectTrialView" })
                Require(!Calls(name).Any(call => call is "SchedulePreview" or "ComputePreview" or "ApplyDesign" or "Save"));
        }

        private static void WorkspaceGeometry()
        {
            var preview = SnapshotForTree(Home(), 1);
            var model = new DesignerSystem(1, null, preview);
            var focus = DesignerTarget.Inherited(1, 103);
            var camera = new DesignerCamera();
            var plot = new DesignerProjection();
            foreach (bool au in new[] { true, false })
            foreach (int width in new[] { 412, 556, 760 })
            foreach (var scope in new[] { OrbitScope.Moons, OrbitScope.System })
            for (int i = 0; i < 16; i++)
            {
                camera.Reset();
                camera.Yaw = Math.PI * i / 8;
                camera.Pan(3, -7);
                camera.ZoomAt(new ChartPoint(23, -4), 0.86);
                plot.System(model, focus, camera, width, 400, scope, au, null, true);
                foreach (var marker in plot.Markers)
                {
                    var hit = plot.Pick(marker.Point, default);
                    Require(hit.Target.Equals(marker.Target));
                }
                var ring = plot.Rings.First();
                var location = new ChartPoint(ring.Center.X + ring.Radius, ring.Center.Y);
                Require(plot.Pick(location, default).Count > 0);
            }
            camera.ZoomAt(default, double.NaN);
            Require(camera.Zoom == 0.86);
            camera.ZoomAt(default, 200);
            Require(camera.Zoom == 8);
            camera.ZoomAt(default, 0.0001);
            Require(camera.Zoom == 0.4);
        }
    }
}
