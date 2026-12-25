using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    [System.Flags]
    internal enum BodyChange
    {
        None = 0, Added = 1, Size = 2, Orbit = 4, Theme = 8, Rotation = 16, Veins = 32, Seed = 64, Lock = 128
    }

    // Match explicit trees by durable keys. Resetting a tree can destroy identities, so report
    // that host separately rather than matching its new occupants by their reused DSP slots.
    internal sealed class DesignerChanges
    {
        internal int Stars, Added, Removed, Resized, Orbits, Themes, Rotations, Veins, Seeds, Resets, Locks;
        internal readonly List<int> Hosts = new List<int>();
        internal readonly Dictionary<DesignerTarget, BodyChange> Bodies = new Dictionary<DesignerTarget, BodyChange>();
        internal readonly HashSet<int> ResetHosts = new HashSet<int>();
        internal readonly HashSet<DesignerTarget> ChangedMembers = new HashSet<DesignerTarget>();
        internal readonly Dictionary<int, int> RemovedMembers = new Dictionary<int, int>();
        internal readonly Dictionary<int, int> RemovedByHost = new Dictionary<int, int>();

        internal static DesignerChanges Compare(GalaxyPreview before, GalaxyEdits previous, GalaxyPreview after,
            GalaxyEdits current, int replacedTree = 0)
        {
            if (before == null || after == null || before.Seed != after.Seed ||
                before.Systems.Count != after.Systems.Count) return null;
            var changes = new DesignerChanges();
            for (int i = 0; i < before.Systems.Count; i++)
            {
                SystemPreview a = before.Systems[i], b = after.Systems[i];
                int host = a.StarId;
                if (host != b.StarId || a.NativeSeed != b.NativeSeed) return null;
                int prior = changes.Total;
                var first = before.Galactic?.ForHost(host);
                var second = after.Galactic?.ForHost(host);
                changes.CompareMembers(a, first?.Central ?? (host == 1 ? before.Central : null), previous?.Stellar(host),
                    b, second?.Central ?? (host == 1 ? after.Central : null), current?.Stellar(host));
                var left = previous?.For(host)?.Planets;
                var right = current?.For(host)?.Planets;
                if (host == replacedTree && right != null)
                {
                    // A copied tree has no shared keys with the target's old DSP slots.
                    changes.Removed += a.Bodies.Count;
                    changes.RemovedByHost[host] = a.Bodies.Count;
                    changes.Added += b.Bodies.Count;
                    foreach (var node in right.Nodes) changes.Bodies[DesignerTarget.Body(host, node.Key)] = BodyChange.Added;
                }
                else if (left != null && right == null)
                {
                    changes.Resets++;
                    changes.ResetHosts.Add(host);
                }
                else changes.CompareBodies(a, left, b, right);
                if (prior != changes.Total) changes.Hosts.Add(host);
            }
            return changes;
        }

        private int Total => Stars + Added + Removed + Resized + Orbits + Themes + Rotations + Veins + Seeds + Resets + Locks;

        private void CompareMembers(SystemPreview a, CentralMultiStarContract first, HostEdit previous,
            SystemPreview b, CentralMultiStarContract second, HostEdit current)
        {
            int count = ChangedMembers.Count;
            if (a.MemberCount > b.MemberCount) RemovedMembers[b.StarId] = a.MemberCount - b.MemberCount;
            for (int i = 0; i < b.MemberCount; i++)
            {
                bool wasSet = previous != null && i < previous.Members.Length;
                bool isSet = current != null && i < current.Members.Length;
                bool changed = i >= a.MemberCount || wasSet != isSet || wasSet && isSet &&
                    (previous.Members[i] != current.Members[i] || previous.Rolls[i] != current.Rolls[i]);
                if (first != null && second != null)
                    changed |= i >= first.Members.Length || i >= second.Members.Length ||
                        !first.Members[i].SameAs(second.Members[i]);
                else if (i == 0)
                    changed |= first != second || a.StarType != b.StarType || a.Spectrum != b.Spectrum ||
                        a.Mass != b.Mass || a.Temperature != b.Temperature || a.Luminosity != b.Luminosity;
                if (changed) ChangedMembers.Add(DesignerTarget.Star(b.StarId, i));
            }
            if (ChangedMembers.Count != count || a.MemberCount != b.MemberCount) Stars++;
        }

        private void CompareBodies(SystemPreview a, PlanetTree before, SystemPreview b, PlanetTree after)
        {
            var source = before?.EmissionOrder(a.StarId == 1);
            var target = after?.EmissionOrder(b.StarId == 1);
            if (source != null && source.Count != a.Bodies.Count || target != null && target.Count != b.Bodies.Count)
            {
                Resets++;
                ResetHosts.Add(a.StarId);
                return;
            }
            var byKey = new Dictionary<int, OrbitPreview>();
            var byDesignKey = new Dictionary<int, DesignBody>();
            for (int i = 0; i < a.Bodies.Count; i++)
            {
                int k = source?[i].Key ?? i + 1;
                byKey.Add(k, a.Bodies[i]);
                if (source != null) byDesignKey.Add(k, source[i]);
            }
            for (int i = 0; i < b.Bodies.Count; i++)
            {
                int key = target?[i].Key ?? i + 1;
                var targetId = target == null ? DesignerTarget.Inherited(b.StarId, b.Bodies[i].Id) : DesignerTarget.Body(b.StarId, key);
                if (!byKey.TryGetValue(key, out var old))
                {
                    Added++;
                    Bodies[targetId] = BodyChange.Added;
                    continue;
                }
                byKey.Remove(key);
                OrbitPreview next = b.Bodies[i];
                byDesignKey.TryGetValue(key, out DesignBody oldDesign);
                DesignBody newDesign = target?[i];
                var change = BodyChange.None;
                if (old.Radius != next.Radius || old.IsGas != next.IsGas) { Resized++; change |= BodyChange.Size; }
                if (old.OrbitRadius != next.OrbitRadius || old.ParentId != next.ParentId ||
                    oldDesign != null && newDesign != null && oldDesign.Parent != newDesign.Parent ||
                    old.OrbitIndex != next.OrbitIndex || old.Inclination != next.Inclination || old.Period != next.Period)
                { Orbits++; change |= BodyChange.Orbit; }
                if (old.ThemeId != next.ThemeId || (oldDesign?.ThemeId ?? 0) != (newDesign?.ThemeId ?? 0))
                { Themes++; change |= BodyChange.Theme; }
                if (old.SingularityFlags != next.SingularityFlags ||
                    (oldDesign?.Rotation ?? BodyRotationChoice.Auto) != (newDesign?.Rotation ?? BodyRotationChoice.Auto))
                { Rotations++; change |= BodyChange.Rotation; }
                if ((oldDesign?.IncludeVeins ?? 0) != (newDesign?.IncludeVeins ?? 0) ||
                    (oldDesign?.ExcludeVeins ?? 0) != (newDesign?.ExcludeVeins ?? 0))
                { Veins++; change |= BodyChange.Veins; }
                if (old.Seed != next.Seed || old.InfoSeed != next.InfoSeed) { Seeds++; change |= BodyChange.Seed; }
                if ((oldDesign?.Fixed ?? false) != (newDesign?.Fixed ?? false) ||
                    (oldDesign?.GroupLocked ?? false) != (newDesign?.GroupLocked ?? false))
                { Locks++; change |= BodyChange.Lock; }
                if (change != BodyChange.None) Bodies[targetId] = change;
            }
            Removed += byKey.Count;
            if (byKey.Count > 0) RemovedByHost[a.StarId] = byKey.Count;
        }
    }
}
