using System;
using System.Linq;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using TitanWorlds.GameIntegration;
using TitanWorlds.Generation;

namespace TitanWorlds.ValidationTests
{
    internal static partial class DesignerTests
    {
        private static void RegisterRecipes(Action<string, Action> run)
        {
            run("planner: six presets honor saved identities and capacities", P5DysonUiTests.WithReferences(RecipePresets));
            run("planner: suggestions respect the chosen host, goal, shortlist and existing progress", P5DysonUiTests.WithReferences(RecipeSuggestions));
            run("planner: one atomic undo, overlapping requests and stale authorization", P5DysonUiTests.WithReferences(RecipeScope));
            run("planner: skip prior edits, visits, locks and unsafe activity", P5DysonUiTests.WithReferences(RecipeProtect));
            run("planner: replacement order, deterministic draws and fresh keys", P5DysonUiTests.WithReferences(RecipeDistribution));
            run("planner: old moon rules, fixed layouts and limited hosts", P5DysonUiTests.WithReferences(RecipeOldRules));
            run("planner: template export is portable and rejects invalid imports", P5DysonUiTests.WithReferences(RecipeShare));
            run("planner: native hosts and mixed edited orbital fixtures replay in all modes", P5DysonUiTests.WithReferences(RecipeReplay));
            run("planner: settings reject invalid totals, masks, ranges and locks", RecipeLimits);
        }

        private static void RecipeSuggestions()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var systems = plan.Index.Hosts.Select(h => SurveyHost(h.Id, h.Id, evidence: h)).ToArray();
            var survey = new GalaxySurvey(systems, 1, false, false, plan.Source.ContractSha256, 9);
            var list = new SurveyShortlist();
            plan.Index.Get(2).Reasons |= Protection.Logistics;
            plan.Index.Get(3).Reasons |= Protection.Hive;
            list.Toggle(survey.Layout, 6);
            var before = plan.Intent();
            var recommendation = plan.Suggest(survey, SurveyGoal.Mineral, 7, 0, false, null);
            Require(recommendation.Host == 3 && recommendation.Recipe.Mineral == 7);
            Require(plan.Suggest(survey, SurveyGoal.Mineral, 7, 2, false, null).Recipe == null);
            Require(plan.Suggest(survey, SurveyGoal.Scenery, 7, 3, false, null).Recipe == null);
            Require(plan.Suggest(survey, SurveyGoal.Sphere, 7, 0, false, list).Host == 6);
            Require(plan.Suggest(survey, SurveyGoal.Industry, 7, 5, false, list).Recipe == null);
            Require(before == plan.Intent() && plan.Changes.Count == 0);
        }

        private static void RecipePresets()
        {
            var source = Generate(Draft(), null);
            foreach (var kind in new[] { RecipeKind.Industry, RecipeKind.Mining, RecipeKind.Supply, RecipeKind.Dyson,
                RecipeKind.Moons, RecipeKind.Twin })
            {
                var plan = PlanFor(source);
                var recipe = new SystemRecipe { Kind = kind, Size = 8, Quantity = 2,
                    Primary = kind == RecipeKind.Dyson ? StarChoice.O : StarChoice.G };
                var choice = plan.Propose(Enumerable.Range(1, source.Stars.Length), recipe);
                Require(choice.Edits.Count != 0 && choice.Edits.Count + choice.Skipped.Count == source.Stars.Length &&
                    !plan.Changes.Any() && choice.Skipped[1] == SkipReason.Protected);
                foreach (var h in choice.Edits)
                {
                    var n = h.Planets.Nodes;
                    Require(h.NativeSeed == source.Stars[h.HostId - 1].Seed);
                    switch (kind)
                    {
                        case RecipeKind.Industry: Require(n.Count(p => p.Parent == 0 && !p.Giant && p.Steps >= 8) >= 2); break;
                        case RecipeKind.Mining: Require(n.Any(p => p.IncludeVeins == 16) && n.Count(p => p.IncludeVeins != 0) <= 2); break;
                        case RecipeKind.Supply: Require(n.Aggregate(0u, (m, p) => m | p.IncludeVeins) == recipe.SupplyMask); break;
                        case RecipeKind.Dyson: Require(h.Members[0] == StarChoice.O && n.Any(p => p.Rotation == BodyRotationChoice.TidalLocked)); break;
                        case RecipeKind.Moons: Require(n.Count(p => p.Parent != 0 && h.Planets.Find(p.Parent).Giant && p.Steps == 8) >= 2); break;
                        case RecipeKind.Twin: Require(h.Members.SequenceEqual(new[] { StarChoice.G, StarChoice.K })); break;
                    }
                }
                plan.ApplyProposal(choice);
                Require(plan.Prepare().Upgrades.Hosts.Count == choice.Edits.Count);
            }
        }

        private static void RecipeScope()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var editor = new UpgradeEditor(plan);
            var recipe = new SystemRecipe { Kind = RecipeKind.Mining, Mineral = 7, Quantity = 2 };
            var selected = new[] { 3, 2, 3, 1 };
            var pending = plan.Propose(selected, recipe);
            plan.Lock(3, true);
            InvalidUpgrade(() => editor.ApplyProposal(pending));
            Require(!editor.CanUndo && !plan.Changes.Any());
            plan.Lock(3, false);
            pending = plan.Propose(selected, recipe);
            pending.Edits[0].Planets.Nodes.First().Steps = 177;
            InvalidUpgrade(() => editor.ApplyProposal(pending));
            Require(!editor.CanUndo && !plan.Changes.Any());
            pending = plan.Propose(selected, recipe);
            pending.Recipe.Mineral = 1;
            InvalidUpgrade(() => editor.ApplyProposal(pending));
            pending = plan.Propose(selected, recipe);
            editor.ApplyProposal(pending);
            Require(plan.Changes.Keys.SequenceEqual(new[] { 2, 3 }));
            Require(plan.Propose(selected, recipe).Skipped[3] == SkipReason.Planned);
            editor.Travel(false);
            Require(!plan.Changes.Any() && !editor.CanUndo);
            editor.Travel(true);
            Require(plan.Changes.Count == 2 && editor.CanUndo);
        }

        private static void RecipeProtect()
        {
            var source = Changed(PlanFor(Generate(Draft(), null)), 2);
            var plan = PlanFor(source);
            plan.Index.Get(3).Reasons |= Protection.Visited;
            plan.Index.Get(4).Reasons |= Protection.Relay;
            plan.Index.Get(5).Reasons |= Protection.Unresolved;
            plan.Lock(6, true);
            var pending = plan.Propose(Enumerable.Range(1, 7), new SystemRecipe { Kind = RecipeKind.Rebuild });
            Require(pending.Skipped[2] == SkipReason.InheritedDesign && pending.Edits.Single().HostId == 7);
            plan.Index.Get(7).Reasons |= Protection.Combat;
            InvalidUpgrade(() => plan.ApplyProposal(pending));
            Require(!plan.Changes.Any());
        }

        private static void RecipeDistribution()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var r = new SystemRecipe { Kind = RecipeKind.Rebuild, MinPlanets = 4, MaxPlanets = 4, MinMoons = 28, MaxMoons = 28,
                Giants = 0, Rotation = BodyRotationChoice.LaySide, RotationPercent = 100, ChangeStars = true,
                Double = 0, Triple = 100, Theme = 1, ThemePercent = 100 };
            var many = plan.Propose(new[] { 3, 5, 2 }, r);
            var alone = plan.Propose(new[] { 3 }, r).Edits.Single();
            Require(many.Edits.Single(h => h.HostId == 3).ToJson().ToJson() == alone.ToJson().ToJson());
            Require(many.Triples == 3 && many.Added == 96 && many.Removed == many.Before);
            foreach (var h in many.Edits)
            {
                var before = plan.Original(h.HostId);
                Require(h.Planets.Nodes.Count == 32 && h.Planets.Nodes.All(n =>
                    before.Planets.Find(n.Key) == null && n.Rotation == BodyRotationChoice.LaySide && n.ThemeId == 1));
                Require(h.Planets.Children(0).All(n => h.Planets.Children(n.Key).Count <= 8));
            }
            r.Variation++;
            Require(plan.Propose(new[] { 3 }, r).Edits.Single().ToJson().ToJson() != alone.ToJson().ToJson());
            r.Giants = 100;
            var gas = plan.Propose(new[] { 2 }, r).Edits.Single();
            Require(gas.Planets.Children(0).All(p => p.Giant && !p.HasOverrides));
            r.Theme = 50000;
            Require(plan.Propose(new[] { 2 }, r).Skipped[2] == SkipReason.Incompatible);
        }

        private static void RecipeOldRules()
        {
            var single = PlanFor(Generate(UpgradeDraft(GenerationMode.Simple, 1, false), null));
            var rebuilt = new SystemRecipe { Kind = RecipeKind.Rebuild, MinSize = 8, MaxSize = 10, MinMoons = 4 };
            var result = single.Propose(new[] { 2, 3 }, rebuilt);
            Require(result.Edits.SelectMany(e => e.Planets.Nodes).Where(n => n.Parent > 0).All(n => n.Steps == 2));
            rebuilt.ChangeStars = true;
            Require(single.Propose(new[] { 2 }, rebuilt).Skipped[2] == SkipReason.Incompatible);
            var fixedPlan = PlanFor(Generate(FixedDraft(GenerationMode.Expert, false), null));
            Require(fixedPlan.Propose(new[] { 2 }, new SystemRecipe { Kind = RecipeKind.Moons }).Skipped[2] == SkipReason.Limited);
            var mining = new SystemRecipe { Kind = RecipeKind.Mining };
            var fixedChanges = fixedPlan.Propose(Enumerable.Range(2, 5), mining);
            fixedPlan.ApplyProposal(fixedChanges);
            Require(fixedPlan.Prepare().Upgrades.Extended);
            single.Index.Get(3).Reasons = Protection.Hive;
            Require(single.Propose(new[] { 3 }, new SystemRecipe { Kind = RecipeKind.Industry }).Skipped[3] == SkipReason.Limited);
            Require(single.Propose(new[] { 3 }, mining).Edits.Count == 1);
        }

        private static void RecipeShare()
        {
            var plan = PlanFor(Generate(Draft(), null));
            var original = plan.Current(2);
            original.Resize(2);
            original.Members[1] = StarChoice.K;
            original.Planets.Nodes.First(b => !b.Giant).IncludeVeins = 128;
            string exported = SystemRecipe.ExportLayout(original);
            Require(!exported.Contains("nativeSeed") && !exported.Contains("host"));
            var imported = new SystemRecipe { Kind = RecipeKind.Layout, Layout = exported };
            var pending = plan.Propose(new[] { 3 }, imported);
            var result = pending.Edits.Single();
            Require(result.NativeSeed == plan.Source.Stars[2].Seed && result.HostId == 3 && result.NativeSeed != original.NativeSeed);
            Require(result.Members[1] == StarChoice.K && result.Planets.Nodes.Any(n => n.IncludeVeins == 128));
            Require(SystemRecipe.ExportLayout(result) == exported);
            InvalidUpgrade(() => SystemRecipe.ReadLayout(exported.Replace("\"fixed\":false", "\"fixed\":true")));
            InvalidUpgrade(() => SystemRecipe.ReadLayout(exported.Replace("\"stars\"", "\"path\"")));
            InvalidUpgrade(() => SystemRecipe.ReadLayout(exported.Replace("\"K\"", "\"012\"")));
            InvalidUpgrade(() => SystemRecipe.ReadLayout(new string('x', 33000)));
        }

        private static void RecipeReplay()
        {
            foreach (var mode in new[] { GenerationMode.Master, GenerationMode.Simple, GenerationMode.Expert })
            {
                var settings = UpgradeDraft(mode, 4, false);
                var plan = PlanFor(Generate(settings, null));
                var r = new SystemRecipe { Kind = RecipeKind.Rebuild, MinPlanets = 3, MaxPlanets = 3,
                    ChangeStars = mode == GenerationMode.Master, Double = 100, Triple = 0, Giants = 0 };
                plan.ApplyProposal(plan.Propose(new[] { 2, 3 }, r));
                var target = plan.Prepare();
                var desc = Desc(settings);
                var galaxy = GalacticCentralContractTests.NativeHosts(desc);
                try
                {
                    foreach (var host in galaxy.stars)
                    {
                        bool restoring = !plan.Changes.ContainsKey(host.id);
                        var group = CentralMultiStarRuntime.Prepare(galaxy, host, desc, target, restoring);
                        StarContract star = target.Stars[host.index];
                        if (!restoring) GalacticCentralContractTests.SettlePlanetFixture(target.LayoutFor(host.index), host,
                            group?.Contract, star, target.UsesDesignerDysonLimitsFor(host.id));
                        CentralMultiStarRuntime.Finish(galaxy, group, star, target, restoring);
                    }
                    plan.Verify(target);
                    Stamp(target);
                    var restored = MigrationPlan.Clone(target);
                    plan.Verify(restored);
                    Require(Generate(settings, restored).ContractSha256 == target.ContractSha256);
                }
                finally { CentralMultiStarRuntime.Unregister(galaxy); }
            }
        }

        private static void RecipeLimits()
        {
            InvalidUpgrade(() => new SystemRecipe { Double = 95, Triple = 15 }.Validate());
            InvalidUpgrade(() => new SystemRecipe { MaxPlanets = 16, MaxMoons = 17 }.Validate());
            InvalidUpgrade(() => new SystemRecipe { MinPlanets = 1, MaxMoons = 9 }.Validate());
            InvalidUpgrade(() => new SystemRecipe { MinSize = 1 }.Validate());
            InvalidUpgrade(() => new SystemRecipe { Kind = RecipeKind.Supply, SupplyMask = 1 }.Validate());
            InvalidUpgrade(() => new SystemRecipe { Rotation = (BodyRotationChoice)99 }.Validate());
        }
    }
}
