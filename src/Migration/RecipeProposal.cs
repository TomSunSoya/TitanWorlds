using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TitanWorlds.Compatibility;
using TitanWorlds.Models;

namespace TitanWorlds.Migration
{
    internal sealed partial class MigrationPlan
    {
        // Offer an explicit shortcut from a search to a local template. If a
        // player has selected a system, never substitute a different one.
        internal (int Host, SystemRecipe Recipe) Suggest(GalaxySurvey report, SurveyGoal goal, int vein,
            int selected, bool withoutFactories, SurveyShortlist shortlist)
        {
            if (report == null || !report.CanInspect || report.Layout != Source.ContractSha256 ||
                string.IsNullOrEmpty(report.Layout)) return default;
            SystemRecipe recipe = goal switch
            {
                SurveyGoal.Mineral when vein >= 1 && vein <= 14 =>
                    new SystemRecipe { Kind = RecipeKind.Mining, Mineral = vein, Quantity = 1 },
                SurveyGoal.Industry when Source.UsesNaturalLayout => new SystemRecipe { Kind = RecipeKind.Industry },
                SurveyGoal.Sphere when AllowStellarEdits => new SystemRecipe { Kind = RecipeKind.Dyson, Primary = StarChoice.O },
                SurveyGoal.Scenery when Source.UsesNaturalLayout =>
                    new SystemRecipe { Kind = RecipeKind.Moons, Size = FixedMoonSize ? 2 : 4 },
                _ => null
            };
            if (recipe == null) return default;
            foreach (var s in report.Systems.Where(s => selected == 0 || selected == s.Id)
                .OrderBy(s => s.Distance).ThenBy(s => s.Id))
            {
                if (withoutFactories && s.Factories != 0 || shortlist != null && !shortlist.Contains(report.Layout, s.Id) ||
                    !ReferenceEquals(s.Dependencies, Index.Get(s.Id)) || Source.Edits?.For(s.Id) != null ||
                    Changes.ContainsKey(s.Id) || s.Dependencies.Classify(ProtectMarks) is not (Eligibility.Full or Eligibility.Limited))
                    continue;
                if (Propose(new[] { s.Id }, recipe).Edits.Count == 1) return (s.Id, recipe);
            }
            return default;
        }

        internal sealed class Proposal
        {
            internal readonly string Ticket;
            internal readonly int[] Scope;
            internal readonly SystemRecipe Recipe;
            internal readonly SortedDictionary<int, SkipReason> Skipped = new SortedDictionary<int, SkipReason>();
            internal readonly List<HostEdit> Edits = new List<HostEdit>();
            internal int Before, After, MoonsBefore, MoonsAfter, GiantsBefore, GiantsAfter, Added, Removed;
            internal int UnchangedStars, Twins, Triples, Singles;
            internal string Seal;

            internal Proposal(string ticket, int[] scope, SystemRecipe recipe)
            {
                Ticket = ticket;
                Scope = scope;
                Recipe = recipe.Copy();
            }

            internal string Digest()
            {
                var text = new StringBuilder(Ticket);
                foreach (var id in Scope) text.Append('/').Append(id);
                foreach (var edit in Edits) text.Append('|').Append(edit.ToJson().ToJson());
                foreach (var skipped in Skipped) text.Append(':').Append(skipped.Key).Append('/').Append(skipped.Value);
                return MethodFingerprint.Sha256(text.ToString());
            }

            internal void Add(HostEdit edit, HostEdit original)
            {
                var before = original.Planets.Nodes;
                var after = edit.Planets.Nodes;
                Before += before.Count;
                After += after.Count;
                MoonsBefore += before.Count(n => n.Parent != 0);
                MoonsAfter += after.Count(n => n.Parent != 0);
                GiantsBefore += before.Count(n => n.Giant);
                GiantsAfter += after.Count(n => n.Giant);
                Added += after.Count(n => original.Planets.Find(n.Key) == null);
                Removed += before.Count(n => edit.Planets.Find(n.Key) == null);
                if (edit.Members.Length == 0) UnchangedStars++;
                if (edit.Members.Length == 1) Singles++;
                if (edit.Members.Length == 2) Twins++;
                if (edit.Members.Length == 3) Triples++;
                Edits.Add(edit);
            }
        }

        internal Proposal Propose(IEnumerable<int> requested, SystemRecipe recipe)
        {
            recipe.Validate();
            int[] ids = requested.Distinct().OrderBy(id => id).ToArray();
            var result = new Proposal(Intent(), ids, recipe);
            HostEdit pattern = recipe.Kind == RecipeKind.Layout ? SystemRecipe.ReadLayout(recipe.Layout) : null;
            foreach (int id in ids)
            {
                var host = Index.Get(id);
                if (id == 1 || host.Classify(ProtectMarks) is not (Eligibility.Full or Eligibility.Limited))
                { result.Skipped.Add(id, SkipReason.Protected); continue; }
                if (Changes.ContainsKey(id)) { result.Skipped.Add(id, SkipReason.Planned); continue; }
                // Do not overwrite an earlier design or upgrade, even if a
                // freshly loaded snapshot still regards its host as editable.
                if (Source.Edits?.For(id) != null) { result.Skipped.Add(id, SkipReason.InheritedDesign); continue; }
                var before = Original(id);
                var edit = before.Clone();
                SkipReason? why = result.Recipe.ApplyTo(this, edit, pattern);
                if (why == null)
                {
                    CheckEdit(edit);
                    if (SystemRecipe.ExportLayout(edit) == SystemRecipe.ExportLayout(before)) why = SkipReason.NoChange;
                }
                if (why.HasValue) result.Skipped.Add(id, why.Value);
                else result.Add(edit, before);
            }
            result.Seal = result.Digest();
            return result;
        }

        internal void ApplyProposal(Proposal shown)
        {
            Require(shown != null && shown.Edits.Count != 0 && shown.Ticket == Intent() &&
                shown.Digest() == shown.Seal, "Template preview expired. Review again.");
            var actual = Propose(shown.Scope, shown.Recipe);
            Require(shown.Seal == actual.Seal, "Template preview expired. Review again.");
            var next = Capture();
            next.Edits = next.Edits.Concat(actual.Edits).ToArray();
            Restore(next);
        }
    }
}
