using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Diagnostics;
using TitanWorlds.Generation;
using TitanWorlds.Preview;
using TitanWorlds.Validation;

namespace TitanWorlds.Models
{
    internal enum BodyRotationChoice
    {
        Auto = 0,
        Normal = 1,
        TidalLocked = 2,
        TidalLocked2 = 3,
        TidalLocked4 = 4,
        LaySide = 5,
        ClockwiseRotate = 6
    }

    internal sealed class DesignBody
    {
        internal int Key, Parent, Steps, Roll, ThemeId;
        internal BodyRotationChoice Rotation;
        internal uint IncludeVeins, ExcludeVeins;
        internal bool Giant, Fixed, GroupLocked;
        internal bool HasOverrides => ThemeId != 0 || Rotation != BodyRotationChoice.Auto || IncludeVeins != 0 || ExcludeVeins != 0;
        internal void ClearIncompatibleForRole()
        {
            ThemeId = 0;
            if (!Giant) return;
            IncludeVeins = 0;
            ExcludeVeins = 0;
            if (Rotation is BodyRotationChoice.TidalLocked or BodyRotationChoice.TidalLocked2 or BodyRotationChoice.TidalLocked4)
                Rotation = BodyRotationChoice.Auto;
        }
        internal DesignBody Clone() => (DesignBody)MemberwiseClone();
    }

    // Node keys survive edits. DSP IDs are assigned only when emitting a complete plan.
    internal sealed class PlanetTree
    {
        internal const uint ValidVeinMask = 0x7FFEu;
        internal const int WaterworldThemeId = 16;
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
                if (node.ThemeId < 0)
                    throw Error("Invalid planet theme override.");
                if (node.Key == BirthKey && node.ThemeId == WaterworldThemeId)
                    throw Error("The birth world cannot use the Waterworld theme.");
                if (!Enum.IsDefined(typeof(BodyRotationChoice), node.Rotation))
                    throw Error("Invalid planet rotation trait.");
                if (node.Giant)
                {
                    if (node.Rotation == BodyRotationChoice.TidalLocked ||
                        node.Rotation == BodyRotationChoice.TidalLocked2 ||
                        node.Rotation == BodyRotationChoice.TidalLocked4)
                        throw Error("Giants cannot use tidal lock or orbital resonance.");
                    if (node.IncludeVeins != 0 || node.ExcludeVeins != 0)
                        throw Error("Giants cannot configure mineral vein overrides.");
                }
                if ((node.IncludeVeins & ~ValidVeinMask) != 0 || (node.ExcludeVeins & ~ValidVeinMask) != 0 ||
                    (node.IncludeVeins & node.ExcludeVeins) != 0)
                    throw Error("Invalid or conflicting mineral vein overrides.");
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
            // Outer layout-1 systems may have several primary sizes. The tree
            // already fixes all three counts and each individual body size.
            layout.Validate(birth, requireExact: birth || layout.RandomizeAllSizes);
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
                    GasScale = item.Giant ? item.Steps * 5 : 0,
                    ThemeOverride = item.ThemeId, Rotation = item.Rotation,
                    IncludeVeins = item.IncludeVeins, ExcludeVeins = item.ExcludeVeins
                };
            }
            return plan;
        }

        internal JsonValue ToJson()
        {
            var nodes = JsonValue.Array(null);
            foreach (var n in Nodes)
            {
                var body = JsonValue.Object(null).Add("key", JsonValue.Number(n.Key))
                    .Add("parent", JsonValue.Number(n.Parent)).Add("giant", JsonValue.Bool(n.Giant))
                    .Add("steps", JsonValue.Number(n.Steps)).Add("roll", JsonValue.Number(n.Roll))
                    .Add("fixed", JsonValue.Bool(n.Fixed)).Add("locked", JsonValue.Bool(n.GroupLocked));
                if (n.ThemeId != 0) body.Add("theme", JsonValue.Number(n.ThemeId));
                if (n.Rotation != BodyRotationChoice.Auto) body.Add("rotation", JsonValue.String(n.Rotation.ToString()));
                if (n.IncludeVeins != 0) body.Add("includeVeins", JsonValue.Number(n.IncludeVeins));
                if (n.ExcludeVeins != 0) body.Add("excludeVeins", JsonValue.Number(n.ExcludeVeins));
                nodes.Items.Add(body);
            }
            return JsonValue.Object(null).Add("next", JsonValue.Number(_next)).Add("birth", JsonValue.Number(BirthKey))
                .Add("bodies", nodes);
        }

        /// <summary>The tree with every field of every body at its widest admitted value, to bound profile length.</summary>
        internal static PlanetTree Widest()
        {
            string rotation = "";
            foreach (string name in Enum.GetNames(typeof(BodyRotationChoice))) if (name.Length > rotation.Length) rotation = name;
            var tree = new PlanetTree { _next = int.MaxValue, BirthKey = int.MaxValue - 1 };
            for (int i = 0; i < PlanetaryLayout.MaximumBodies; i++)
                tree.Nodes.Add(new DesignBody
                {
                    Key = int.MaxValue - 1 - i, Parent = int.MaxValue - 1, Steps = SizeChoices.MaximumHalfSteps, Roll = int.MaxValue,
                    ThemeId = int.MaxValue, Rotation = (BodyRotationChoice)Enum.Parse(typeof(BodyRotationChoice), rotation),
                    IncludeVeins = ValidVeinMask, ExcludeVeins = ValidVeinMask, Giant = false, Fixed = false, GroupLocked = false
                });
            return tree;
        }

        internal static PlanetTree Read(JsonValue doc)
        {
            PlanetaryLayout.RequireFields(doc, "designer.planets", "next", "birth", "bodies");
            var result = new PlanetTree { _next = doc.Get("next").AsInt(), BirthKey = doc.Get("birth").AsInt() };
            var nodes = doc.Get("bodies").AsArray();
            if (nodes.Count > PlanetaryLayout.MaximumBodies) throw Error("Body limit reached.");
            foreach (var node in nodes)
            {
                if (node.Type != JsonValue.Kind.Object) throw new FormatException("Invalid designer.body object.");
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in node.Members)
                {
                    if (!seenKeys.Add(member.Key))
                        throw new FormatException("Duplicate field in designer.body.");
                    switch (member.Key)
                    {
                        case "key":
                        case "parent":
                        case "giant":
                        case "steps":
                        case "roll":
                        case "fixed":
                        case "locked":
                        case "theme":
                        case "rotation":
                        case "includeVeins":
                        case "excludeVeins":
                            break;
                        default:
                            throw new FormatException("Unknown field in designer.body.");
                    }
                }
                if (!seenKeys.Contains("key") || !seenKeys.Contains("parent") || !seenKeys.Contains("giant") ||
                    !seenKeys.Contains("steps") || !seenKeys.Contains("roll") || !seenKeys.Contains("fixed") ||
                    !seenKeys.Contains("locked"))
                    throw new FormatException("Missing required field in designer.body.");
                var body = new DesignBody
                {
                    Key = node.Get("key").AsInt(), Parent = node.Get("parent").AsInt(), Giant = node.Get("giant").AsBool(),
                    Steps = node.Get("steps").AsInt(), Roll = node.Get("roll").AsInt(),
                    Fixed = node.Get("fixed").AsBool(), GroupLocked = node.Get("locked").AsBool()
                };
                if (seenKeys.Contains("theme"))
                {
                    int theme = node.Get("theme").AsInt();
                    if (theme <= 0) throw new FormatException("Invalid theme override in designer.body.");
                    body.ThemeId = theme;
                }
                if (seenKeys.Contains("rotation"))
                {
                    string name = node.Get("rotation").AsString();
                    if (!Enum.TryParse(name, out BodyRotationChoice rot) || rot.ToString() != name || rot == BodyRotationChoice.Auto)
                        throw new FormatException("Invalid rotation override in designer.body.");
                    body.Rotation = rot;
                }
                if (seenKeys.Contains("includeVeins"))
                {
                    int include = node.Get("includeVeins").AsInt();
                    if (include <= 0 || ((uint)include & ~ValidVeinMask) != 0)
                        throw new FormatException("Invalid includeVeins override in designer.body.");
                    body.IncludeVeins = (uint)include;
                }
                if (seenKeys.Contains("excludeVeins"))
                {
                    int exclude = node.Get("excludeVeins").AsInt();
                    if (exclude <= 0 || ((uint)exclude & ~ValidVeinMask) != 0)
                        throw new FormatException("Invalid excludeVeins override in designer.body.");
                    body.ExcludeVeins = (uint)exclude;
                }
                if ((body.IncludeVeins & body.ExcludeVeins) != 0)
                    throw new FormatException("Conflicting vein overrides in designer.body.");
                result.Nodes.Add(body);
            }
            return result;
        }

        private static TitanWorldsGenerationException Error(string reason) =>
            new TitanWorldsGenerationException("System designer", "designer.planets", reason);
    }
}
