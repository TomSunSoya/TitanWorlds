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
            internal readonly int Host, Key;
            internal readonly MigrationPlan.Snapshot Snapshot;
            internal Entry(UpgradeEditor editor)
            {
                Host = editor.Host; Key = editor.Key; Snapshot = editor.Plan.Capture();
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
            undo.Add(before);
            if (undo.Count > 30) undo.RemoveAt(0);
            redo.Clear();
        }

        internal void Travel(bool forward)
        {
            var source = forward ? redo : undo;
            if (source.Count == 0) return;
            var target = forward ? undo : redo;
            var previous = new Entry(this);
            Entry entry = source[source.Count - 1];
            Plan.Restore(entry.Snapshot);
            Pick(entry.Host, entry.Key);
            source.RemoveAt(source.Count - 1);
            target.Add(previous);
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
