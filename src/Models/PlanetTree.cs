using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Preview;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    internal sealed class DesignBody
    {
        internal int Key, Parent, Steps, Roll;
        internal bool Giant, Fixed, GroupLocked;
        internal DesignBody Clone() => (DesignBody)MemberwiseClone();
    }

    // Node keys survive edits. DSP IDs are assigned only when emitting a complete plan.
    internal sealed class PlanetTree
    {
        internal readonly List<DesignBody> Nodes = new List<DesignBody>();
        internal int BirthKey;
        private int _next = 1;

        internal PlanetTree Clone()
        {
            var copy = new PlanetTree { BirthKey = BirthKey, _next = _next };
            foreach (var item in Nodes) copy.Nodes.Add(item.Clone());
            return copy;
        }

        internal DesignBody Find(int key) => Nodes.Find(item => item.Key == key);
        internal List<DesignBody> Children(int parent) => Nodes.FindAll(item => item.Parent == parent);
        internal bool Protected(DesignBody item) => item.GroupLocked || Find(item.Parent)?.GroupLocked == true;

        internal static PlanetTree Capture(SystemPreview system)
        {
            var tree = new PlanetTree();
            var keys = new Dictionary<int, int>();
            foreach (var body in system.Bodies)
            {
                if (!SizeChoices.TryGetHalfSteps(body.SizeCategory, body.Radius, out int steps))
                    throw Error("Cannot represent the preview radius.");
                int parent = 0;
                if (body.IsMoon && !keys.TryGetValue(body.ParentId, out parent)) throw Error("Missing parent in preview.");
                var row = tree.Add(parent, body.IsGas, steps);
                keys.Add(body.Id, row.Key);
                if (body.IsBirth) tree.BirthKey = row.Key;
            }
            tree.Validate(system.StarId == 1);
            return tree;
        }

        internal DesignBody Add(int parent, bool giant, int steps)
        {
            if (_next >= int.MaxValue || Nodes.Count >= PlanetaryLayout.MaximumBodies) throw Error("Body limit reached.");
            if (parent != 0 && (Find(parent) == null || Find(parent).GroupLocked)) throw Error("Cannot add to this parent.");
            var item = new DesignBody { Key = _next++, Parent = parent, Giant = giant, Steps = steps };
            Nodes.Add(item);
            return item;
        }

        internal void Remove(int key)
        {
            var item = Find(key);
            if (item == null || Protected(item) || key == BirthKey || Children(key).Any(child => child.Key == BirthKey))
                throw Error("This body is protected.");
            Nodes.RemoveAll(node => node.Key == key || node.Parent == key);
        }

        internal void Move(int key, int delta)
        {
            var node = Find(key);
            var group = Children(node.Parent);
            int next = group.IndexOf(node) + delta;
            if (next < 0 || next >= group.Count || Protected(node) || Protected(group[next]))
                throw Error("Cannot move a protected body or move outside this group.");
            int a = Nodes.IndexOf(node), b = Nodes.IndexOf(group[next]);
            (Nodes[a], Nodes[b]) = (Nodes[b], Nodes[a]);
        }

        internal void Reparent(int key, int parent)
        {
            var node = Find(key);
            var target = Find(parent);
            if (node == null || node.Parent == 0 || key == BirthKey || Protected(node) ||
                target == null || target.Parent != 0 || target.GroupLocked)
                throw Error("Cannot transfer this satellite.");
            Nodes.Remove(node);
            node.Parent = parent;
            Nodes.Add(node);
        }

        internal bool Reroll(DesignBody node, PlanetaryLayout weights, int galaxySeed, int host)
        {
            if (Protected(node) || node.Fixed || node.Roll == int.MaxValue || node.Key == BirthKey) return false;
            WeightedCount distribution = node.Giant ? weights.GiantSizes : weights.RockySizes;
            int min = 2, max = 10;
            if (!node.Giant)
                foreach (var moon in Children(node.Key)) min = Math.Max(min, moon.Steps);
            if (node.Parent != 0 && !Find(node.Parent).Giant) max = Find(node.Parent).Steps;
            int total = 0;
            for (int n = min; n <= max; n++) if (n != node.Steps) total += distribution.Weight(n);
            if (total == 0) return false;
            int stream = ContractFactory.MixSeed(galaxySeed, host, 1502);
            int pick = ContractFactory.MixSeed(stream, node.Key, node.Roll++) % total;
            for (int n = min; n <= max; n++)
                if (n != node.Steps && (pick -= distribution.Weight(n)) < 0)
                {
                    node.Steps = n;
                    return true;
                }
            throw Error("No eligible size.");
        }

        internal void Validate(bool birth)
        {
            if (Nodes.Count < 1 || Nodes.Count > PlanetaryLayout.MaximumBodies || _next <= 1 || (birth ? BirthKey <= 0 : BirthKey != 0))
                throw Error("Invalid body count or birth marker.");
            var seen = new HashSet<int>();
            foreach (DesignBody node in Nodes)
            {
                if (!seen.Add(node.Key) || node.Key < 1 || node.Key >= _next || node.Roll < 0)
                    throw Error("Invalid or repeated body key.");
                SizeChoices.Validate(node.Steps);
                if (node.Parent == 0) continue;
                var parent = Find(node.Parent);
                if (node.Giant || node.GroupLocked || parent == null || parent.Parent != 0)
                    throw Error("A satellite must be rocky and orbit a primary.");
                if (!parent.Giant && node.Steps > parent.Steps)
                    throw Error("A moon cannot exceed its rocky parent. Enlarge its parent first.");
            }
            var primaries = Children(0);
            if (primaries.Count < 1 || primaries.Count > PlanetaryLayout.MaximumPrimaries)
                throw Error("Choose 1–16 primary planets.");
            foreach (var parent in primaries)
                if (Children(parent.Key).Count > PlanetaryLayout.MaximumMoonsPerParent)
                    throw Error("Only eight moons fit on a parent.");
            if (!birth) return;
            if (primaries.Count < 2 || primaries[0].Giant || !primaries[1].Giant ||
                Children(primaries[1].Key).FirstOrDefault()?.Key != BirthKey)
                throw Error("Keep a rocky first orbit, a giant second orbit and its first birth moon.");
            if (primaries.Count == 2 && Children(primaries[0].Key).Count > 0)
                throw Error("Add a third primary before assigning moons to the first orbit.");
        }

        // Derive a local contract envelope without widening any unedited system's distribution.
        internal P2Profile Project(P2Profile basis, bool birth)
        {
            Validate(birth);
            var result = basis.Clone();
            PlanetaryLayout layout = result.PlanetaryLayout;
            int primaries = Children(0).Count;
            int giants = Nodes.Count(n => n.Giant);
            layout.Primaries = new WeightedCount(primaries, primaries);
            layout.Giants = new WeightedCount(giants, giants);
            layout.Moons = new WeightedCount(Nodes.Count - primaries, Nodes.Count - primaries);
            layout.RockySizes = new WeightedCount(2, 10);
            layout.GiantSizes = new WeightedCount(2, 10);
            layout.GiantMoons = new MoonPreference(8, 1);
            layout.RockyMoons = new MoonPreference(8, 1);
            if (birth) layout.BirthSizeSteps = Find(BirthKey).Steps;
            layout.Validate(birth, requireExact: true);
            return result;
        }

        internal List<DesignBody> EmissionOrder(bool birth)
        {
            Validate(birth);
            var primaries = Children(0);
            var order = new List<DesignBody>();
            for (int i = 0; i < primaries.Count; i++)
            {
                order.Add(primaries[i]);
                if (!birth || i != 0) order.AddRange(Children(primaries[i].Key));
                if (birth && i == 1) order.AddRange(Children(primaries[0].Key));
            }
            return order;
        }

        internal BodySpec[] Compile(bool birth)
        {
            var order = EmissionOrder(birth);
            var plan = new BodySpec[order.Count];
            int ordinal = 0;
            for (int i = 0; i < order.Count; i++)
            {
                var item = order[i];
                bool moon = item.Parent != 0;
                int parent = moon ? order.IndexOf(Find(item.Parent)) : 0;
                int slot = moon ? Children(item.Parent).IndexOf(item) + 1 : 0;
                int primary = moon ? plan[parent].PrimaryOrdinal : ++ordinal;
                plan[i] = new BodySpec
                {
                    Index = i, Gas = item.Giant, Birth = item.Key == BirthKey, IsMoon = moon,
                    ParentIndex = parent, ParentOrdinal = moon ? primary : 0, PrimaryOrdinal = primary,
                    MoonSlot = slot, OrbitIndex = moon ? slot : primary, SizeSteps = item.Steps,
                    TerrestrialRadius = item.Giant ? SizeChoices.RockyBaselineRadius : item.Steps * 100,
                    GasScale = item.Giant ? item.Steps * 5 : 0
                };
            }
            return plan;
        }

        internal JsonValue ToJson()
        {
            var nodes = JsonValue.Array(null);
            foreach (var n in Nodes)
                nodes.Items.Add(JsonValue.Object(null).Add("key", JsonValue.Number(n.Key))
                    .Add("parent", JsonValue.Number(n.Parent)).Add("giant", JsonValue.Bool(n.Giant))
                    .Add("steps", JsonValue.Number(n.Steps)).Add("roll", JsonValue.Number(n.Roll))
                    .Add("fixed", JsonValue.Bool(n.Fixed)).Add("locked", JsonValue.Bool(n.GroupLocked)));
            return JsonValue.Object(null).Add("next", JsonValue.Number(_next)).Add("birth", JsonValue.Number(BirthKey))
                .Add("bodies", nodes);
        }

        internal static PlanetTree Read(JsonValue doc)
        {
            PlanetaryLayout.RequireFields(doc, "designer.planets", "next", "birth", "bodies");
            var result = new PlanetTree { _next = doc.Get("next").AsInt(), BirthKey = doc.Get("birth").AsInt() };
            var nodes = doc.Get("bodies").AsArray();
            if (nodes.Count > PlanetaryLayout.MaximumBodies) throw Error("Body limit reached.");
            foreach (var node in nodes)
            {
                PlanetaryLayout.RequireFields(node, "designer.body", "key", "parent", "giant", "steps", "roll", "fixed", "locked");
                result.Nodes.Add(new DesignBody
                {
                    Key = node.Get("key").AsInt(), Parent = node.Get("parent").AsInt(), Giant = node.Get("giant").AsBool(),
                    Steps = node.Get("steps").AsInt(), Roll = node.Get("roll").AsInt(),
                    Fixed = node.Get("fixed").AsBool(), GroupLocked = node.Get("locked").AsBool()
                });
            }
            return result;
        }

        private static TitanWorldsGenerationException Error(string reason) =>
            new TitanWorldsGenerationException("System designer", "designer.planets", reason);
    }
}
