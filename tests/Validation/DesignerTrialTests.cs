using System;
using System.IO;
using System.Linq;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using TitanWorlds.UI;
using TitanWorlds.Validation;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void RegisterTrialTests(Action<string, Action> run)
        {
            foreach (DesignerTemplate id in Enum.GetValues(typeof(DesignerTemplate)))
                run("designer official template " + id + " replays both contracts and preserves the previous draft",
                    P5DysonUiTests.WithReferences(() => OfficialTemplate(id)));
            run("same-galaxy copy rebinds native identity, reconstructs families and recomputes seeds",
                P5DysonUiTests.WithReferences(CopyPreview));
            run("same-galaxy copy rejects home, occupied, wide, unavailable and foreign destinations",
                P5DysonUiTests.WithReferences(CopyRestrictions));
            run("same-galaxy copy captures inherited families in a new draft without editing the source",
                P5DysonUiTests.WithReferences(CopyInherited));
            run("same-galaxy copy verifies a dense 80 by 32 trial through the detached analysis queue",
                P5DysonUiTests.WithReferences(DenseCopyTrial));
            run("designer 511 and 512 body worlds select the correct verification path",
                P5DysonUiTests.WithReferences(TrialThreshold));
            run("designer undo after failed preview restores authorization only after a fresh result",
                P5DysonUiTests.WithReferences(FailedPreviewUndo));
            run("designer discard distinguishes expanded and vanilla generation in both languages",
                P5DysonUiTests.WithReferences(DiscardMode));
            run("same-galaxy copy preserves source focus for one-step undo and redoes into the new destination",
                P5DysonUiTests.WithReferences(CopyUndo));
            run("designer trial cannot replace a draft after a different preview, settings change or external write",
                P5DysonUiTests.WithReferences(StaleTrial));
            run("designer trial isolates a full native preview and rechecks combat, resources and themes",
                P5DysonUiTests.WithReferences(TrialSetup));
            run("designer trial ignores canceled and rejected deferred previews and consumes the latest exactly once",
                P5DysonUiTests.WithReferences(DeferredTrial));
        }

        // Real native host generation and the designer's controlled orbit fixture.
        // This does not simulate the terrain, Player or save-file I/O.
        private static P2Contract ReplayTrial(NewGameSettings settings, bool combat)
        {
            string profile = UserProfileJson.Serialize(settings);
            var decoded = UserProfileJson.Parse(profile);
            Require(profile == UserProfileJson.Serialize(decoded));
            var created = Generate(decoded, null, combat);
            var json = P2ContractJson.ToCanonicalJson(created);
            var restored = P2ContractJson.FromJson(JsonValue.Parse(json));
            Require(P2ContractJson.ComputeInputFingerprint(restored) == created.InputFingerprint);
            Require(P2ContractJson.ComputeContractSha256(restored) == created.ContractSha256);
            Generate(settings, restored, combat);
            Require(json == P2ContractJson.ToCanonicalJson(restored));
            return created;
        }

        private static GalaxySnapshot TrialSnapshot(P2Contract world)
        {
            var snap = Program.BirthSizeSnapshot(world);
            // The controlled contract only carries the generator fields. Keep
            // the snapshot descriptor independent from its canonical inputs.
            snap.Input.CreationVersion = "offline-designer-fixture";
            snap.Input.Seed = world.Input.Seed;
            snap.Input.ResourceMultiplier = world.Input.ResourceMultiplier;
            snap.Input.IsPeaceMode = world.Input.IsPeaceMode;
            snap.Input.Combat = world.Input.Combat;
            snap.Master = world.Master;
            snap.Galactic = world.Galactic;
            snap.Central = world.BirthCentral;
            snap.UsesNaturalLayout = world.UsesNaturalLayout;
            snap.Expanded = true;
            if (world.UsesAstrophysicalRules) snap.AstrophysicalSystems = world.Stars;
            foreach (var star in world.Stars)
                foreach (var body in star.Bodies)
                    if (body.Rotation == BodyRotationChoice.LaySide)
                    {
                        var p = snap.Stars[star.Index].Planets[body.Index];
                        p.Singularity = "LaySide";
                        p.RotationPeriod = 900;
                        p.Obliquity = 90;
                    }
            return snap;
        }

        private static void OfficialTemplate(DesignerTemplate id)
        {
            var s = DesignerTemplates.Open(id);
            var initial = UserProfileJson.Serialize(s);
            Require(s.Edits.Hosts.Count == 1 && s.StarCount == 20 && s.Mode == GenerationMode.Master &&
                s.AstrophysicalRules == true && JsonValue.Parse(initial).Get("schemaVersion").AsInt() == 14);
            var stars = GalacticCentralContractTests.NativeHosts(Desc(s)).stars;
            if (stars[0].seed != s.Edits.For(1).NativeSeed)
                throw new Exception($"Wrong host seed for {id}. Got {stars[0].seed}.");
            Require(stars.Length == s.StarCount);
            foreach (bool combat in new[] { false, true })
            {
                var world = ReplayTrial(s, combat);
                GalaxyValidator.Validate(TrialSnapshot(world), world);
                Require(world.BirthPlanetId == 103 && world.Stars[0].Bodies[2].Birth);
                var home = world.Stars[0].Bodies;
                if (id == DesignerTemplate.TwinSuns)
                {
                    Require(world.BirthCentral.Members.Length == 2 &&
                        world.BirthCentral.Members[1].Spectr.ToString() == "K");
                    Require(home.Length == 15 && home.Count(b => b.IsMoon) == 6);
                }
                else
                {
                    Require(world.BirthCentral == null && home.Length == 9 && home[1].Gas && home[2].ParentIndex == 1);
                    Require(home.Count(b => b.IsMoon && b.ParentIndex == 1) == 5 && home[1].GasScale > 0);
                }
                var original = Draft();
                string before = UserProfileJson.Serialize(original);
                var origin = new DesignerOrigin(original, null, 0, null, null, null);
                using var trial = origin.Template(id);
                trial.Advance(request => TrialSnapshot(world));
                Require(trial.CanApply && trial.Destination == 1 && trial.Changes == null);
                Require(UserProfileJson.Serialize(original) == before);
                var applied = trial.Take(original, null, null, null);
                Require(applied != null && UserProfileJson.Serialize(applied) == initial);
                Require(!trial.CanApply && trial.Take(original, null, null, null) == null);
                applied.Edits.Hosts.Clear();
                Require(UserProfileJson.Serialize(DesignerTemplates.Open(id)) == initial);
            }
        }

        private static NewGameSettings SourceDraft(bool stars = true, bool planets = true)
        {
            var s = Draft();
            var native = GalacticCentralContractTests.NativeHosts(Desc(s));
            s.Edits = new GalaxyEdits(s.Seed, s.StarCount);
            var source = Edit(native.stars[4]);
            if (stars)
            {
                source.Resize(2);
                source.Members[0] = StarChoice.K;
                source.Members[1] = StarChoice.Auto;
                source.Rolls[0] = 3;
            }
            if (planets)
            {
                var tree = source.Planets = new PlanetTree();
                tree.Remove(tree.Add(0, false, 2).Key);
                var giant = tree.Add(0, true, 4);
                var rocky = tree.Add(0, false, 5);
                var moon = tree.Add(giant.Key, false, 3);
                moon.Rotation = BodyRotationChoice.LaySide;
                moon.ThemeId = 1;
                moon.Fixed = true;
                moon.Roll = 6;
                giant.GroupLocked = true;
                rocky.IncludeVeins = 2;
                rocky.ExcludeVeins = 4;
            }
            s.Edits.Hosts.Add(5, source);
            s.Edits.Hosts.Add(11, Edit(native.stars[10], StarChoice.G));
            return s;
        }

        private static void CopyRestrictions()
        {
            var draft = SourceDraft();
            var raw = TrialSnapshot(Generate(draft, null));
            var result = GalaxyPreview.FromSnapshot(raw);
            var before = UserProfileJson.Serialize(draft);
            void Refuse(int from, int to, CopyBlock expected)
            {
                Require(DesignerCopy.TargetBlock(draft, result, from, to) == expected);
                try { DesignerCopy.Prepare(draft, result, from, to); }
                catch (InvalidOperationException) { return; }
                throw new Exception("Unexpected editable destination.");
            }
            Refuse(1, 2, CopyBlock.Birth);
            Refuse(5, 1, CopyBlock.Birth);
            Refuse(5, 5, CopyBlock.SameHost);
            Refuse(5, 11, CopyBlock.Occupied);
            Refuse(2, 5, CopyBlock.Occupied);
            Refuse(5, 0, CopyBlock.Unavailable);
            Refuse(5, 21, CopyBlock.Unavailable);
            draft.Master.UsesWideSystems = true;
            Refuse(5, 17, CopyBlock.Wide);
            draft.Master.UsesWideSystems = false;
            draft.Seed++;
            Refuse(5, 17, CopyBlock.Unavailable);
            draft.Seed--;
            draft.Edits.For(5).NativeSeed++;
            Refuse(5, 17, CopyBlock.Unavailable);
            draft.Edits.For(5).NativeSeed--;
            raw.MasterStartBlockReason = "missing dependency";
            result = GalaxyPreview.FromSnapshot(raw);
            Refuse(5, 17, CopyBlock.Unavailable);
            Require(UserProfileJson.Serialize(draft) == before);
        }

        private static void CopyInherited()
        {
            foreach (var maximum in new[] { 1, 4 })
            {
                var draft = Draft(maximum);
                string original = UserProfileJson.Serialize(draft);
                var preview = GalaxyPreview.FromSnapshot(TrialSnapshot(Generate(draft, null)));
                var source = preview.Systems.Skip(1).OrderByDescending(x => x.MemberCount)
                    .ThenByDescending(x => x.Moons).First();
                int target = source.StarId == 17 ? 12 : 17;
                var candidate = DesignerCopy.Prepare(draft, preview, source.StarId, target);
                var copy = candidate.Edits.For(target);
                Require(candidate.Edits.Hosts.Count == 1 && copy.NativeSeed == preview.Systems[target - 1].NativeSeed &&
                    copy.Members.Length == source.MemberCount && copy.Members.All(m => m == StarChoice.Auto));
                Require(copy.Planets.Nodes.Count == source.Bodies.Count &&
                    copy.Planets.Nodes.All(n => !n.HasOverrides && n.Roll == 0 && !n.Fixed && !n.GroupLocked));
                var generated = ReplayTrial(candidate, false);
                GalaxyValidator.Validate(TrialSnapshot(generated), generated);
                var origin = new DesignerOrigin(draft, preview, source.StarId, null, null, null);
                using var trial = origin.Copy(target);
                trial.Advance(request => TrialSnapshot(generated));
                Require(trial.CanApply && draft.Edits == null && UserProfileJson.Serialize(draft) == original);
                var dest = trial.Result.Systems[target - 1];
                Require(dest.Bodies.Count == source.Bodies.Count && dest.Moons == source.Moons &&
                    dest.MemberCount == source.MemberCount && dest.Bodies.All(p => p.Id / 100 == target));
                var accepted = trial.Take(draft, preview, null, null);
                var history = new DesignerHistory();
                history.Record(draft.Edits, DesignerTarget.Star(source.StarId));
                Require(history.Travel(false, draft.Seed, draft.StarCount, accepted.Edits, DesignerTarget.Star(target),
                    edits => edits == null, out var undo) && undo.Edits == null && undo.Selection.Host == source.StarId);
            }
        }

        private static void TrialThreshold()
        {
            foreach (int count in new[] { 511, 512 })
            {
                var draft = Draft();
                // 19 outer hosts with 26 bodies, plus 17 or 18 at home.
                foreach (var layout in new[] { draft.Layout.PlanetaryLayout, draft.Master.Stars[0].Layout.PlanetaryLayout })
                {
                    bool home = layout == draft.Master.Stars[0].Layout.PlanetaryLayout;
                    int moons = home ? count - 19 * 26 - 12 : 14;
                    layout.Primaries = new WeightedCount(12, 12);
                    layout.Giants = new WeightedCount(2, 2);
                    layout.Moons = new WeightedCount(moons, moons);
                    layout.RockySizes = new WeightedCount(2, 3);
                    layout.GiantSizes = new WeightedCount(2, 2);
                }
                var world = Generate(draft, null);
                var snap = TrialSnapshot(world);
                var queue = new PreviewRequests();
                var request = queue.BeginImmediate(draft.Freeze());
                Require(world.TotalBodies == count && !PreviewAnalysis.ShouldDefer(world, false, true) &&
                    !PreviewAnalysis.ShouldDefer(world, true, false));
                bool deferred = PreviewAnalysis.ShouldDefer(world, true, true);
                Require(deferred == (count == 512));
                if (deferred)
                {
                    request.BeginAnalysis(snap, world, () => { });
                    Program.WaitForAnalysis(request);
                    Require(!queue.TryGetStart(out _) && queue.CompleteAnalysis(request));
                }
                else
                {
                    GalaxyValidator.Validate(snap, world);
                    Require(queue.Complete(request, GalaxyPreview.FromSnapshot(snap)));
                }
                Require(queue.Result.TotalBodies == count && queue.TryGetStart(out var authorized) &&
                    ReferenceEquals(authorized, request.Settings));
            }
        }

        private static void FailedPreviewUndo()
        {
            var draft = SourceDraft();
            var baseline = TrialSnapshot(Generate(draft, null));
            var history = new DesignerHistory();
            var selected = DesignerTarget.Star(5, 1);
            var preview = GalaxyPreview.FromSnapshot(baseline);
            var candidate = DesignerCopy.Prepare(draft, preview, 5, 17);
            history.Record(draft.Edits, selected);
            var queue = new PreviewRequests();
            var pending = queue.BeginImmediate(candidate.Freeze());
            Require(queue.Fail(pending, "fixture: orbit clearance") && !queue.TryGetStart(out _));
            Require(history.Travel(false, draft.Seed, draft.StarCount, candidate.Edits, DesignerTarget.Star(17),
                edits => GalaxySetupPanel.DesignRulesError(draft, edits, null) == null, out var undo));
            Require(undo.Selection.Equals(selected) && ReferenceEquals(undo.Edits, draft.Edits));
            candidate.Edits = undo.Edits;
            var retry = queue.BeginImmediate(candidate.Freeze());
            Require(!queue.Complete(pending, preview) && !queue.TryGetStart(out _));
            var restored = GalaxyPreview.FromSnapshot(TrialSnapshot(Generate(candidate, null)));
            Require(DesignerSystem.MatchesGalaxy(candidate, restored) && queue.Complete(retry, restored) &&
                queue.TryGetStart(out var authorized) && ReferenceEquals(authorized, retry.Settings) &&
                authorized.CopyEdits().For(17) == null);
        }

        private static void DiscardMode()
        {
            foreach (bool expanded in new[] { true, false })
            {
                var draft = SourceDraft();
                draft.Expanded = expanded;
                draft.Edits = null;
                draft.Mode = GenerationMode.Simple;
                var frozen = draft.Freeze();
                Require(frozen.Expanded == expanded && frozen.CopyMaster() == null && !frozen.HasEdits);
                Require(GalaxySetupPanel.DiscardDesignPrompt(expanded, false).Contains(expanded ? "sidecars" : "vanilla"));
                Require(GalaxySetupPanel.DiscardDesignPrompt(expanded, true).Contains(expanded ? "副档" : "原版"));
            }
        }

        private static void DenseCopyTrial()
        {
            var draft = Draft();
            draft.StarCount = 80;
            foreach (var layout in new[] { draft.Layout.PlanetaryLayout, draft.Master.Stars[0].Layout.PlanetaryLayout })
            {
                layout.Primaries = new WeightedCount(16, 16);
                layout.Giants = new WeightedCount(2, 2);
                layout.Moons = new WeightedCount(16, 16);
                layout.RockySizes = new WeightedCount(2, 3);
                layout.GiantSizes = new WeightedCount(2, 2);
            }
            var before = Generate(draft, null);
            var preview = GalaxyPreview.FromSnapshot(TrialSnapshot(before));
            Require(preview.Systems.Count == 80 && preview.TotalBodies == 2560);
            var origin = new DesignerOrigin(draft, preview, 79, null, null, null);
            using var trial = origin.Copy(80);
            var candidate = draft.Clone();
            candidate.Edits = trial.Request.Settings.CopyEdits();
            var world = Generate(candidate, null);
            string input = world.InputFingerprint, contract = world.ContractSha256;
            int commits = 0;
            trial.Advance(request =>
            {
                var snap = TrialSnapshot(world);
                request.BeginAnalysis(snap, world, () => commits++);
                return snap;
            });
            Require(commits == 0 && !trial.CanApply && trial.Request.Analysis != null);
            Program.WaitForAnalysis(trial.Request);
            trial.Advance(null);
            Require(trial.CanApply && trial.Result.TotalBodies == 2560 && commits == 1);
            Require(trial.Request.Settings.CentralPreviewFingerprint == input &&
                world.InputFingerprint == input && world.ContractSha256 == contract);
            Require(trial.Changes.Hosts.SequenceEqual(new[] { 80 }) && trial.Changes.Added == 32 &&
                trial.Changes.Removed == 32 && trial.Changes.Bodies.Keys.All(b => b.Host == 80));
            var accepted = trial.Take(draft, preview, null, null);
            Require(draft.Edits == null && accepted.Edits.Hosts.Count == 1 && accepted.Edits.For(80).Planets.Nodes.Count == 32);
        }

        private static void CopyUndo()
        {
            var draft = SourceDraft();
            var result = GalaxyPreview.FromSnapshot(TrialSnapshot(Generate(draft, null)));
            var candidate = DesignerCopy.Prepare(draft, result, 5, 17);
            var history = new DesignerHistory();
            var source = DesignerTarget.Body(5, draft.Edits.For(5).Planets.Nodes.Last().Key);
            var target = DesignerTarget.Star(17);
            history.Record(draft.Edits, source);
            bool Valid(GalaxyEdits edits) => GalaxySetupPanel.DesignRulesError(draft, edits, null) == null;
            Require(history.Travel(false, draft.Seed, draft.StarCount, candidate.Edits, target, Valid, out var undo));
            Require(ReferenceEquals(undo.Edits, draft.Edits) && undo.Edits.For(17) == null &&
                undo.Selection.Equals(source) && history.UndoCount == 0 && history.RedoCount == 1);
            Require(history.Travel(true, draft.Seed, draft.StarCount, undo.Edits, undo.Selection, Valid, out var redo));
            Require(ReferenceEquals(redo.Edits, candidate.Edits) && redo.Selection.Equals(target) &&
                history.RedoCount == 0 && history.UndoCount == 1);
        }

        private static void StaleTrial()
        {
            var draft = SourceDraft();
            var old = Generate(draft, null);
            var preview = GalaxyPreview.FromSnapshot(TrialSnapshot(old));
            var next = Generate(DesignerCopy.Prepare(draft, preview, 5, 17), null);
            var before = UserProfileJson.Serialize(draft);
            var dir = Directory.CreateTempSubdirectory("tw-trial-");
            try
            {
                var store = new UserProfileStore(dir.FullName);
                var revision = store.SaveVersioned("p", draft, null);
                var origin = new DesignerOrigin(draft, preview, 5, store, "p", revision);
                for (int scenario = 0; scenario < 8; scenario++)
                {
                    using var trial = origin.Copy(17);
                    var result = TrialSnapshot(next);
                    if (scenario == 0) result.MasterStartBlockReason = "missing dependency";
                    if (scenario == 1) result.Stars[3].Seed++;
                    if (scenario == 2) result.Stars[16].Seed++;
                    try { trial.Advance(_ => result); }
                    catch (InvalidOperationException) when (scenario is 1 or 2) { }
                    Require(trial.CanApply == (scenario >= 3));
                    if (scenario == 3) draft.AstrophysicalRules = true;
                    var current = scenario == 4 ? GalaxyPreview.FromSnapshot(TrialSnapshot(old)) : preview;
                    if (scenario == 5) trial.Dispose();
                    if (scenario == 6) draft.Edits.For(5).Planets.Nodes.Last().Roll++;
                    if (scenario == 7) store.Save("p", Draft(), revision);
                    try { Require(trial.Take(draft, current, "p", revision) == null && scenario != 7); }
                    catch (UserProfileChangedException) when (scenario == 7) { }
                    if (scenario == 3) draft.AstrophysicalRules = false;
                    if (scenario == 6) draft.Edits.For(5).Planets.Nodes.Last().Roll--;
                    Require(!trial.CanApply && UserProfileJson.Serialize(draft) == before);
                }
                Require(store.Load("p").Edits == null);
                var clean = new DesignerOrigin(draft, preview, 0, null, null, null);
                using var pending = clean.Template(DesignerTemplate.TwinSuns);
                pending.Advance(_ => { pending.Dispose(); return null; });
                Require(!pending.CanApply && pending.Take(draft, preview, null, null) == null);
                using var failed = clean.Template(DesignerTemplate.GiantsCradle);
                Reject(() => failed.Advance(_ => throw new TitanWorldsGenerationException("orbit", "host", "no room")));
                Require(!failed.CanApply && failed.Result == null && UserProfileJson.Serialize(draft) == before);
            }
            finally { dir.Delete(true); }
        }

        private static void TrialSetup()
        {
            var draft = Draft();
            var template = DesignerTemplate.TwinSuns;
            var active = draft.Freeze();
            var original = Desc(draft);
            original.savedThemeIds = new[] { 1, 2 };
            var frozen = NewGameDescriptor.Freeze(original, active, UniverseGen.algoVersion);
            var panel = new GalaxySetupHooks.Setup { Previewed = active, PreviewDescriptor = frozen,
                PreviewSource = original, PanelStart = () => active };
            var scratch = new GalaxySetupHooks.Setup();
            var origin = new DesignerOrigin(draft, null, 0, null, null, null);
            using var trial = origin.Template(template);
            var world = Generate(DesignerTemplates.Open(template), null);
            trial.Advance(request => GalaxySetupHooks.GeneratePreviewForRequest(original, request.Settings, scratch, null,
                descriptor =>
                {
                    var selection = GalaxySetupHooks.PanelPreviewFor(descriptor, GenerationContext.Current);
                    Require(selection.AllowDeferredAnalysis && !selection.FastProbe &&
                        descriptor.galaxySeed == request.Settings.Seed && descriptor.galaxySeed != draft.Seed);
                    selection.Preview = TrialSnapshot(world);
                    GalaxyValidator.Validate(selection.Preview, world);
                    selection.Settings.CentralPreviewFingerprint = world.InputFingerprint;
                    return new GalaxyData { stars = Array.Empty<StarData>() };
                }, request));
            Require(trial.CanApply && !scratch.PreviewIsCurrent && panel.PreviewIsCurrent &&
                ReferenceEquals(scratch.Previewed, trial.Request.Settings) && ReferenceEquals(panel.Previewed, active) &&
                original.galaxySeed == draft.Seed && GenerationContext.Current == GenerationContext.Vanilla);
            bool Current() => GalaxySetupPanel.SameTrialEnvironment(scratch.PreviewDescriptor, original);
            Require(Current());
            original.isPeaceMode = false;
            Require(!Current());
            original.isPeaceMode = true;
            original.resourceMultiplier++;
            Require(!Current());
            original.resourceMultiplier--;
            original.savedThemeIds = new[] { 1, 3 };
            Require(!Current());
            original.savedThemeIds = null;
            Require(!Current());
            Require(GalaxySetupPanel.SameTrialEnvironment(frozen, scratch.PreviewDescriptor));
        }

        private static void DeferredTrial()
        {
            var draft = Draft();
            var origin = new DesignerOrigin(draft, null, 0, null, null, null);
            const DesignerTemplate id = DesignerTemplate.GiantsCradle;
            int published = 0;
            foreach (var scenario in new[] { 0, 1, 2, 3 })
            {
                var world = Generate(DesignerTemplates.Open(id), null);
                var snapshot = TrialSnapshot(world);
                using var trial = origin.Template(id);
                if (scenario == 2) snapshot.Stars[0].Planets[0].Seed++;
                trial.Advance(request =>
                {
                    request.BeginAnalysis(snapshot, world, () => published++);
                    return snapshot;
                });
                Require(!trial.CanApply && trial.Computing);
                if (scenario == 0) trial.Dispose();
                else
                {
                    Program.WaitForAnalysis(trial.Request);
                    if (scenario == 1) trial.Dispose();
                }
                if (scenario == 2) Reject(() => trial.Advance(null));
                else trial.Advance(null);
                Require(!trial.Computing && published == (scenario == 3 ? 1 : 0));
                Require(trial.CanApply == (scenario == 3));
                if (trial.CanApply)
                    Require(trial.Request.Settings.CentralPreviewFingerprint == world.InputFingerprint &&
                        trial.Take(draft, null, null, null) != null);
                Require(trial.Take(draft, null, null, null) == null);
            }
        }

        private static void CopyPreview()
        {
            foreach (var type in new[] { (true, true), (false, true), (true, false) })
            {
                var s = SourceDraft(type.Item1, type.Item2);
                string before = UserProfileJson.Serialize(s);
                var old = Generate(s, null);
                var preview = GalaxyPreview.FromSnapshot(TrialSnapshot(old));
                var candidate = DesignerCopy.Prepare(s, preview, 5, 17);
                var src = s.Edits.For(5);
                var target = candidate.Edits.For(17);
                Require(target.HostId == 17 && target.NativeSeed == old.Stars[16].Seed &&
                    target.NativeSeed != src.NativeSeed && target.Rolls.All(n => n == 0) &&
                    src.Members.SequenceEqual(target.Members));
                Require(candidate.Edits.For(5).ToJson().ToJson() == src.ToJson().ToJson());
                if (type.Item2)
                {
                    var tree = target.Planets;
                    var primary = tree.Children(0);
                    var moon = tree.Children(primary[0].Key).Single();
                    Require(primary.Count == 2 && primary[0].Key == 1 && primary[0].Giant && primary[0].GroupLocked);
                    Require(moon.Steps == 3 && moon.Fixed && moon.Roll == 0 && moon.ThemeId == 1 &&
                        moon.Rotation == BodyRotationChoice.LaySide && primary[1].IncludeVeins == 2 && primary[1].ExcludeVeins == 4);
                }
                else Require(target.Planets == null);
                var next = ReplayTrial(candidate, false);
                GalaxyValidator.Validate(TrialSnapshot(next), next);
                Require(next.Stars[4].Bodies.Select(b => b.GenSeed).SequenceEqual(old.Stars[4].Bodies.Select(b => b.GenSeed)));
                Require(next.Stars[16].Bodies.First().GenSeed != old.Stars[4].Bodies.First().GenSeed);
                var origin = new DesignerOrigin(s, preview, 5, null, null, null);
                using var trial = origin.Copy(17);
                trial.Advance(request => TrialSnapshot(next));
                Require(trial.CanApply && trial.Changes.Hosts.SequenceEqual(new[] { 17 }));
                if (type.Item2) Require(trial.Changes.Added == 3 && trial.Changes.Removed == old.Stars[16].Bodies.Length);
                Require(trial.Result.Systems[16].Bodies.All(b => b.Id / 100 == 17));
                Require(before == UserProfileJson.Serialize(s));
                var accepted = trial.Take(s, preview, null, null);
                Require(UserProfileJson.Serialize(accepted) == UserProfileJson.Serialize(candidate));
                accepted.Edits.For(17).Members = Array.Empty<StarChoice>();
                accepted.Edits.For(17).Planets?.Nodes.Clear();
                Require(before == UserProfileJson.Serialize(s));
            }
        }
    }
}
