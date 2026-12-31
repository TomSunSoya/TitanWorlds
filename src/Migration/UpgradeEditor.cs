using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Models;
using static TitanWorlds.Migration.MigrationPlan;

namespace TitanWorlds.Migration
{
    // Navigation never edits the plan. History stores the selected host and stable
    // tree key with the exact pre-command state. It cannot cross a source session.
    internal sealed class UpgradeEditor
    {
        internal readonly MigrationPlan Plan;
        internal int Host { get; private set; }
        internal int Key { get; private set; }
        internal bool CanUndo => undo.Count != 0;
        internal bool CanRedo => redo.Count != 0;
        internal bool Editable => State == Eligibility.Full || State == Eligibility.Limited;
        internal Eligibility State => Plan.Index.Get(Host).Classify(Plan.ProtectMarks);
        internal HostEdit Current => Plan.Current(Host);
        internal bool HasWork => Plan.Changes.Count > 0 || Plan.Index.Hosts.Any(h => (h.Reasons & Protection.Locked) != 0);
        private readonly List<Entry> undo = new List<Entry>(), redo = new List<Entry>();

        private sealed class Entry
        {
            internal readonly (int Host, int Key) Before;
            internal (int Host, int Key) After;
            internal MigrationPlan.Snapshot Snapshot;
            internal Entry(UpgradeEditor editor)
            {
                Before = (editor.Host, editor.Key);
                Snapshot = editor.Plan.Capture();
            }
        }

        internal UpgradeEditor(MigrationPlan plan)
        {
            Plan = plan;
            Pick(plan.Index.Hosts.FirstOrDefault(h => h.Classify(plan.ProtectMarks) is Eligibility.Full or Eligibility.Limited)?.Id ?? 1);
        }

        internal void Pick(int host, int key = 0)
        {
            Plan.Index.Get(host);
            Host = host;
            Key = 0;
            if (!Editable) return;
            var tree = Current.Planets;
            Key = tree.Find(key)?.Key ?? tree.EmissionOrder(false)[0].Key;
        }

        internal void Choose(int key)
        {
            Require(Editable && Current.Planets.Find(key) != null, "This body is no longer available.");
            Key = key;
        }

        private void Record(Entry before)
        {
            before.After = (Host, Key);
            undo.Add(before);
            if (undo.Count > 30) undo.RemoveAt(0);
            redo.Clear();
        }

        internal void Travel(bool forward)
        {
            var source = forward ? redo : undo;
            if (source.Count == 0) return;
            var target = forward ? undo : redo;
            var previous = Plan.Capture();
            Entry entry = source[source.Count - 1];
            Plan.Restore(entry.Snapshot);
            // Browsing after a command must not replace either of its focus targets.
            var focus = forward ? entry.After : entry.Before;
            Pick(focus.Host, focus.Key);
            entry.Snapshot = previous;
            source.RemoveAt(source.Count - 1);
            target.Add(entry);
        }

        internal void Edit(Action<HostEdit> modify)
        {
            Require(Editable, "Protected system.");
            var next = Current;
            string previous = next.ToJson().ToJson();
            var keys = new HashSet<int>(next.Planets.Nodes.Select(n => n.Key));
            int parent = next.Planets.Find(Key)?.Parent ?? 0;
            modify(next);
            next.Validate(Plan.Source.Stars.Length);
            string proposed = next.ToJson().ToJson();
            if (previous == proposed) return;
            var old = new Entry(this);
            if (Equivalent(next, Plan.Original(Host))) Plan.Remove(Host);
            else Plan.Select(next);
            var added = next.Planets.Nodes.FirstOrDefault(n => !keys.Contains(n.Key));
            int selected = added?.Key ?? next.Planets.Find(Key)?.Key ?? parent;
            Pick(Host, selected);
            Record(old);
        }

        // A removed, newly created node leaves a larger key cursor. If the live
        // identities and settings are identical, there is no effective edit.
        private static bool Equivalent(HostEdit a, HostEdit b)
        {
            var x = a.ToJson();
            var y = b.ToJson();
            x.Get("planets").Members.RemoveAll(m => m.Key == "next");
            y.Get("planets").Members.RemoveAll(m => m.Key == "next");
            return x.ToJson() == y.ToJson();
        }

        internal void Apply(MigrationPlan.Batch batch)
        {
            var old = new Entry(this);
            if (Plan.ApplyBatch(batch) > 0) Record(old);
        }

        internal void ApplyProposal(MigrationPlan.Proposal preview)
        {
            var old = new Entry(this);
            Plan.ApplyProposal(preview);
            Pick(preview.Edits.Any(e => e.HostId == Host) ? Host : preview.Edits[0].HostId);
            Record(old);
        }

        internal void Restore(MigrationPlan.Snapshot data, int host, int key)
        {
            Plan.Index.Get(host);
            var old = new Entry(this);
            Plan.Restore(data);
            try { Pick(host, key); }
            catch
            {
                Plan.Restore(old.Snapshot);
                Pick(old.Before.Host, old.Before.Key);
                throw;
            }
            Record(old);
        }

        internal void Lock()
        {
            var old = new Entry(this);
            Plan.Lock(Host, (Plan.Index.Get(Host).Reasons & Protection.Locked) == 0);
            Pick(Host);
            Record(old);
        }

        internal void ToggleMarks()
        {
            Require(Plan.Changes.Count == 0, "Clear edits before changing protection.");
            var old = new Entry(this);
            Plan.ProtectMarks = !Plan.ProtectMarks;
            Plan.Restore(Plan.Capture());
            Pick(Host);
            Record(old);
        }

        internal void Discard(bool all)
        {
            if (all ? Plan.Changes.Count == 0 : !Plan.Changes.ContainsKey(Host)) return;
            var old = new Entry(this);
            if (all) Plan.Clear(); else Plan.Remove(Host);
            Pick(Host);
            Record(old);
        }

        internal static IEnumerable<StarChoice> EligibleStarChoices(int member)
        {
            foreach (StarChoice choice in Enum.GetValues(typeof(StarChoice)))
                if (member != 0 || choice <= StarChoice.BlackHole) yield return choice;
        }

        internal static void SetMember(HostEdit edit, int member, StarChoice choice)
        {
            Require(edit != null && member >= 0 && member < edit.Members.Length, "Invalid star slot.");
            Require(member != 0 || choice <= StarChoice.BlackHole, "Select a concrete primary star type.");
            if (edit.Members[member] != choice || choice == StarChoice.Auto)
            {
                edit.Members[member] = choice;
                edit.Rolls[member] = 0;
            }
        }

        internal static void StepBounds(PlanetTree tree, DesignBody body, out int minSteps, out int maxSteps)
        {
            minSteps = body.Parent == 0 && !body.Giant
                ? Math.Max(2, tree.Children(body.Key).Select(c => c.Steps).DefaultIfEmpty(2).Max())
                : 2;
            DesignBody parent = body.Parent == 0 ? null : tree.Find(body.Parent);
            maxSteps = parent != null && !parent.Giant ? parent.Steps : SizeChoices.MaximumHalfSteps;
        }

        internal static bool CanToggleRole(PlanetTree tree, DesignBody body) =>
            body != null && body.Parent == 0 && !tree.Protected(body) &&
            (!body.Giant || tree.Children(body.Key).All(c => c.Steps <= body.Steps));

        internal static bool CanAddPrimary(PlanetTree tree) =>
            tree != null && tree.Children(0).Count < PlanetaryLayout.MaximumPrimaries &&
            tree.Nodes.Count < PlanetaryLayout.MaximumBodies;

        internal static bool CanAddMoon(PlanetTree tree, DesignBody parent) =>
            tree != null && parent != null && parent.Parent == 0 && !tree.Protected(parent) &&
            tree.Children(parent.Key).Count < PlanetaryLayout.MaximumMoonsPerParent &&
            tree.Nodes.Count < PlanetaryLayout.MaximumBodies;

        internal static bool CanRemove(PlanetTree tree, DesignBody body) =>
            tree != null && body != null && !tree.Protected(body) && !body.Fixed &&
            tree.Children(body.Key).All(c => !c.Fixed) && (body.Parent != 0 || tree.Children(0).Count > 1);

        internal static string Address(PlanetTree tree, int key)
        {
            DesignBody node = tree.Find(key);
            if (node == null) return "—";
            int primary = tree.Children(0).FindIndex(p => p.Key == (node.Parent == 0 ? key : node.Parent));
            string[] digits = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII", "XIII", "XIV", "XV", "XVI" };
            string address = primary >= 0 && primary < digits.Length ? digits[primary] : "?";
            return node.Parent == 0 ? address : address + "-" + (1 + tree.Children(node.Parent).FindIndex(n => n.Key == key));
        }
    }
}
