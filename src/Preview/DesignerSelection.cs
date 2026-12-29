using System;
using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Preview
{
    // Body IDs belong to one preview. Only explicit node keys survive a new preview.
    internal enum DesignerKind { None, Star, Inherited, Body }

    internal readonly struct DesignerTarget : IEquatable<DesignerTarget>
    {
        internal readonly int Host, Id;
        internal readonly DesignerKind Kind;
        private DesignerTarget(int host, DesignerKind kind, int id)
        {
            Host = host;
            Kind = kind;
            Id = id;
        }

        internal static DesignerTarget Star(int host, int slot = 0) => new DesignerTarget(host, DesignerKind.Star, slot);
        internal static DesignerTarget Body(int host, int key) => new DesignerTarget(host, DesignerKind.Body, key);
        internal static DesignerTarget Inherited(int host, int id) => new DesignerTarget(host, DesignerKind.Inherited, id);
        internal bool IsPlanet => Kind == DesignerKind.Body || Kind == DesignerKind.Inherited;
        internal DesignerTarget Persistent => Kind == DesignerKind.Inherited ? Star(Host) : this;
        public bool Equals(DesignerTarget other) => Host == other.Host && Id == other.Id && Kind == other.Kind;
        public override bool Equals(object obj) => obj is DesignerTarget other && Equals(other);
        public override int GetHashCode() => (Host * 397 ^ (int)Kind) * 397 ^ Id;
    }

    internal sealed class DesignerBodyRow
    {
        internal readonly DesignerTarget Target;
        internal readonly DesignBody Node;
        internal readonly OrbitPreview Result;
        internal readonly int Parent, Ordinal, MoonOrdinal;
        internal readonly bool Birth, Giant;
        internal readonly string Address;
        internal bool IsMoon => Parent != 0;
        internal int Steps => Node?.Steps ?? (Result != null &&
            SizeChoices.TryGetHalfSteps(Result.SizeCategory, Result.Radius, out int steps) ? steps : 0);

        internal DesignerBodyRow(DesignerTarget target, int parent, int ordinal, int moonOrdinal,
            bool birth, bool giant, DesignBody node, OrbitPreview result)
        {
            Target = target;
            Parent = parent;
            Ordinal = ordinal;
            MoonOrdinal = moonOrdinal;
            Birth = birth;
            Giant = giant;
            Node = node;
            Result = result;
            Address = DesignerSystem.Roman(ordinal) + (moonOrdinal == 0 ? "" : "-" + moonOrdinal);
        }
    }

    // Display order is parent-first. Never infer the game ID from a row index.
    internal sealed class DesignerSystem
    {
        private static readonly string[] Numbers = { "", "I", "II", "III", "IV", "V", "VI", "VII", "VIII",
            "IX", "X", "XI", "XII", "XIII", "XIV", "XV", "XVI" };
        internal static string Roman(int ordinal) => ordinal > 0 && ordinal < Numbers.Length ? Numbers[ordinal] : ordinal.ToString();

        internal readonly int Host, MemberCount;
        internal readonly SystemPreview Result;
        internal readonly PlanetTree Tree;
        internal readonly List<DesignerBodyRow> Rows = new List<DesignerBodyRow>();
        private readonly Dictionary<int, DesignerBodyRow> _byId = new Dictionary<int, DesignerBodyRow>();
        internal readonly bool Mismatch;

        // Every projected host number is used as an index. Check this once at
        // publication, including edits outside the currently selected system.
        internal static bool MatchesGalaxy(NewGameSettings settings, GalaxyPreview preview)
        {
            if (preview == null || preview.Seed != settings.Seed || preview.StarCount != settings.StarCount ||
                preview.Systems.Count != settings.StarCount) return false;
            for (int i = 0; i < preview.Systems.Count; i++)
            {
                var system = preview.Systems[i];
                if (system.StarId != i + 1) return false;
                var edit = settings.Edits?.For(i + 1);
                if (edit != null && (edit.HostId != system.StarId || edit.NativeSeed != system.NativeSeed ||
                    edit.Members.Length != 0 && edit.Members.Length != system.MemberCount ||
                    edit.Planets != null && !Matches(edit.Planets, edit.Planets.EmissionOrder(i == 0), system)))
                    return false;
            }
            return true;
        }

        internal DesignerSystem(int host, HostEdit edit, SystemPreview result)
        {
            Host = host;
            Tree = edit?.Planets;
            MemberCount = edit?.Members.Length > 0 ? edit.Members.Length : result?.MemberCount ?? 1;
            if (result != null && (result.StarId != host || result.MemberCount != MemberCount ||
                edit != null && (edit.HostId != host || edit.NativeSeed != result.NativeSeed)))
            {
                result = null;
                Mismatch = true;
            }

            if (Tree != null)
            {
                var order = Tree.EmissionOrder(host == 1);
                if (result != null && !Matches(Tree, order, result))
                {
                    result = null;
                    Mismatch = true;
                }
                var indices = new Dictionary<int, int>();
                for (int i = 0; i < order.Count; i++) indices.Add(order[i].Key, i);
                int ordinal = 0;
                foreach (var parent in Tree.Children(0))
                {
                    Add(parent, ++ordinal, 0);
                    int moon = 0;
                    foreach (var child in Tree.Children(parent.Key)) Add(child, ordinal, ++moon);
                }
                void Add(DesignBody node, int planet, int moon)
                {
                    var target = DesignerTarget.Body(host, node.Key);
                    Append(new DesignerBodyRow(target, node.Parent, planet, moon,
                        node.Key == Tree.BirthKey, node.Giant, node, result?.Bodies[indices[node.Key]]));
                }
            }
            else if (result != null)
            {
                var seen = new HashSet<int>();
                var moons = new Dictionary<int, List<OrbitPreview>>();
                foreach (var body in result.Bodies)
                {
                    if (body.Id <= 0 || !seen.Add(body.Id)) { Mismatch = true; return; }
                    if (!body.IsMoon) continue;
                    if (!moons.TryGetValue(body.ParentId, out var group)) moons[body.ParentId] = group = new List<OrbitPreview>();
                    group.Add(body);
                }
                int ordinal = 0;
                foreach (var parent in result.Bodies)
                {
                    if (parent.IsMoon) continue;
                    Append(Inherited(parent, ++ordinal, 0));
                    if (!moons.TryGetValue(parent.Id, out var children)) continue;
                    int index = 0;
                    foreach (var moon in children) Append(Inherited(moon, ordinal, ++index));
                }
                if (Rows.Count != result.Bodies.Count)
                {
                    Mismatch = true;
                    Rows.Clear();
                    _byId.Clear();
                    return;
                }
            }
            Result = result;
        }

        private static bool Matches(PlanetTree tree, List<DesignBody> order, SystemPreview result)
        {
            if (order.Count != result.Bodies.Count) return false;
            var emitted = new Dictionary<int, int>();
            for (int i = 0; i < order.Count; i++)
            {
                var node = order[i];
                var actual = result.Bodies[i];
                if (actual.Id != result.StarId * 100 + i + 1 || actual.IsGas != node.Giant ||
                    !SizeChoices.TryGetHalfSteps(actual.SizeCategory, actual.Radius, out int steps) || steps != node.Steps ||
                    node.ThemeId != 0 && node.ThemeId != actual.ThemeId ||
                    actual.IsBirth != (node.Key == tree.BirthKey) || actual.IsMoon != (node.Parent != 0) ||
                    node.Parent != 0 && (!emitted.TryGetValue(node.Parent, out int parent) || actual.ParentId != parent))
                    return false;
                emitted.Add(node.Key, actual.Id);
            }
            return true;
        }

        private DesignerBodyRow Inherited(OrbitPreview body, int ordinal, int moon) =>
            new DesignerBodyRow(DesignerTarget.Inherited(Host, body.Id), moon == 0 ? 0 : body.ParentId,
                ordinal, moon, body.IsBirth, body.IsGas, null, body);

        private void Append(DesignerBodyRow row)
        {
            _byId.Add(row.Target.Id, row);
            Rows.Add(row);
        }

        internal DesignerBodyRow Find(DesignerTarget target) =>
            target.Host == Host && target.IsPlanet && _byId.TryGetValue(target.Id, out var row) &&
            row.Target.Equals(target) ? row : null;

        internal DesignerTarget Resolve(DesignerTarget target)
        {
            if (target.Host == Host && (target.Kind == DesignerKind.Star && target.Id >= 0 && target.Id < MemberCount ||
                Find(target) != null)) return target;
            return DesignerTarget.Star(Host);
        }

        // Capture assigns keys in emission order, not in the order of the visible tree.
        internal DesignerTarget CaptureSelection(PlanetTree captured, DesignerTarget selected)
        {
            if (Result == null || Tree != null || Find(selected) == null) return DesignerTarget.Star(Host);
            var order = captured.EmissionOrder(Host == 1);
            if (order.Count != Result.Bodies.Count) return DesignerTarget.Star(Host);
            for (int i = 0; i < order.Count; i++)
                if (Result.Bodies[i].Id == selected.Id) return DesignerTarget.Body(Host, order[i].Key);
            return DesignerTarget.Star(Host);
        }

        internal int PrimaryCount => Rows.Count(row => !row.IsMoon);

        internal bool CanAddPrimary => !Mismatch && Rows.Count > 0 &&
            Rows.Count < PlanetaryLayout.MaximumBodies && PrimaryCount < PlanetaryLayout.MaximumPrimaries;

        internal bool CanRemove(DesignerBodyRow row)
        {
            if (Mismatch || row == null || Find(row.Target) != row || row.Birth ||
                row.Node != null && Tree.Protected(row.Node)) return false;
            if (row.IsMoon) return true;
            if (Host != 1) return PrimaryCount > 1;
            // Removing III must not leave a first-orbit moon in a two-planet birth system.
            return row.Ordinal > 2 && (PrimaryCount > 3 || !Rows.Any(r => r.IsMoon && r.Ordinal == 1));
        }

        // An inherited row carries a native ID. Resolve it before changing the captured tree's order.
        private int EditKey(PlanetTree tree, DesignerTarget target)
        {
            var body = Tree == null ? CaptureSelection(tree, target) : target;
            if (body.Kind != DesignerKind.Body || body.Host != Host || tree.Find(body.Id) == null)
                throw new TitanWorldsGenerationException("Designer", "designer.host",
                    "Refresh the preview before editing this body.");
            return body.Id;
        }

        internal DesignerTarget AddPrimary(PlanetTree tree, DesignerTarget selection)
        {
            var planet = tree.Add(0, false, SizeChoices.MinimumHalfSteps);
            return selection.Kind == DesignerKind.Star ? selection : DesignerTarget.Body(Host, planet.Key);
        }

        internal DesignerTarget AddMoon(PlanetTree tree, DesignerTarget primary)
        {
            int key = EditKey(tree, primary);
            tree.Add(key, false, SizeChoices.MinimumHalfSteps);
            return DesignerTarget.Body(Host, key);
        }

        internal DesignerTarget RemoveBody(PlanetTree tree, DesignerBodyRow row, DesignerTarget selection)
        {
            if (!CanRemove(row))
                throw new TitanWorldsGenerationException("Designer", "designer.host",
                    "This body is protected.");
            int key = EditKey(tree, row.Target);
            var next = selection.Kind == DesignerKind.Star ? selection : AfterRemoval(key, tree);
            tree.Remove(key);
            return next;
        }

        internal DesignerTarget AfterRemoval(int key, PlanetTree tree = null)
        {
            tree ??= Tree;
            var node = tree.Find(key);
            if (node.Parent != 0) return DesignerTarget.Body(Host, node.Parent);
            var primaries = tree.Children(0);
            int index = primaries.IndexOf(node);
            return primaries.Count <= 1 ? DesignerTarget.Star(Host) :
                DesignerTarget.Body(Host, primaries[index + 1 < primaries.Count ? index + 1 : index - 1].Key);
        }
    }

    internal enum MoonDestination { Allowed, Current, Locked, TooSmall, Full, BirthOrbit, Protected, NotPrimary }

    internal static class DesignerEditing
    {
        internal static int ErrorHost(string path, int count)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            const string byId = "galactic.host[", byDesign = "designer.host[", byIndex = "galactic.systems[";
            bool index = path.StartsWith(byIndex, StringComparison.Ordinal);
            bool design = path.StartsWith(byDesign, StringComparison.Ordinal);
            if (!index && !design && !path.StartsWith(byId, StringComparison.Ordinal)) return 0;
            int start = index ? byIndex.Length : design ? byDesign.Length : byId.Length;
            int end = path.IndexOf(']', start);
            if (end <= start || !int.TryParse(path.Substring(start, end - start), out int n) || n < 0 || n > count) return 0;
            if (index) n++;
            return n > count ? 0 : n;
        }

        internal static MoonDestination Destination(PlanetTree tree, int moonKey, int planetKey)
        {
            var moon = tree?.Find(moonKey);
            var planet = tree?.Find(planetKey);
            if (moon == null || moon.Parent == 0 || moonKey == tree.BirthKey || tree.Protected(moon))
                return MoonDestination.Protected;
            if (planet == null || planet.Parent != 0) return MoonDestination.NotPrimary;
            if (planetKey == moon.Parent) return MoonDestination.Current;
            if (planet.GroupLocked) return MoonDestination.Locked;
            if (!planet.Giant && moon.Steps > planet.Steps) return MoonDestination.TooSmall;
            if (tree.Children(planetKey).Count >= PlanetaryLayout.MaximumMoonsPerParent) return MoonDestination.Full;
            if (tree.BirthKey != 0)
            {
                var primaries = tree.Children(0);
                if (primaries.Count == 2 && planet == primaries[0]) return MoonDestination.BirthOrbit;
            }
            return MoonDestination.Allowed;
        }

        internal static bool ChangeClearsSettings(DesignBody body) => body.ThemeId != 0 || !body.Giant &&
            (body.IncludeVeins != 0 || body.ExcludeVeins != 0 ||
             body.Rotation is BodyRotationChoice.TidalLocked or BodyRotationChoice.TidalLocked2 or BodyRotationChoice.TidalLocked4);
    }
}
