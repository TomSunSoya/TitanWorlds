using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    // Match explicit trees by durable keys. Resetting a tree can destroy identities, so report
    // that host separately rather than matching its new occupants by their reused DSP slots.
    internal sealed class DesignerChanges
    {
        internal int Stars, Added, Removed, Resized, Orbits, Themes, Rotations, Veins, Seeds, Resets;
        internal readonly List<int> Hosts = new List<int>();

        internal static DesignerChanges Compare(GalaxyPreview before, GalaxyEdits previous, GalaxyPreview after, GalaxyEdits current)
        {
            if (before == null || after == null || before.Systems.Count != after.Systems.Count) return null;
            var changes = new DesignerChanges();
            for (int i = 0; i < before.Systems.Count; i++)
            {
                SystemPreview a = before.Systems[i], b = after.Systems[i];
                int host = a.StarId;
                if (host != b.StarId || a.NativeSeed != b.NativeSeed) return null;
                int prior = changes.Total;
                var first = before.Galactic?.ForHost(host);
                var second = after.Galactic?.ForHost(host);
                if (a.MemberCount != b.MemberCount || a.StarType != b.StarType || a.Spectrum != b.Spectrum ||
                    a.Mass != b.Mass || a.Luminosity != b.Luminosity || !SameMembers(first?.Central, second?.Central))
                    changes.Stars++;
                var left = previous?.For(host)?.Planets;
                var right = current?.For(host)?.Planets;
                if (left != null && right == null) changes.Resets++;
                else changes.CompareBodies(a, left, b, right);
                if (prior != changes.Total) changes.Hosts.Add(host);
            }
            return changes;
        }

        private int Total => Stars + Added + Removed + Resized + Orbits + Themes + Rotations + Veins + Seeds + Resets;

        private static bool SameMembers(CentralMultiStarContract a, CentralMultiStarContract b)
        {
            if (a == null || b == null) return a == b;
            if (a.Members.Length != b.Members.Length) return false;
            for (int i = 0; i < a.Members.Length; i++)
                if (a.Members[i].Seed != b.Members[i].Seed || a.Members[i].Type != b.Members[i].Type ||
                    a.Members[i].Spectr != b.Members[i].Spectr || a.Members[i].Mass != b.Members[i].Mass) return false;
            return true;
        }

        private void CompareBodies(SystemPreview a, PlanetTree before, SystemPreview b, PlanetTree after)
        {
            var source = before?.EmissionOrder(a.StarId == 1);
            var target = after?.EmissionOrder(b.StarId == 1);
            if (source != null && source.Count != a.Bodies.Count || target != null && target.Count != b.Bodies.Count)
            {
                Resets++;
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
                if (!byKey.TryGetValue(key, out var old)) { Added++; continue; }
                byKey.Remove(key);
                OrbitPreview next = b.Bodies[i];
                byDesignKey.TryGetValue(key, out DesignBody oldDesign);
                DesignBody newDesign = target?[i];
                if (old.Radius != next.Radius || old.IsGas != next.IsGas) Resized++;
                if (old.OrbitRadius != next.OrbitRadius || old.ParentId != next.ParentId ||
                    old.OrbitIndex != next.OrbitIndex || old.Inclination != next.Inclination || old.Period != next.Period) Orbits++;
                if (old.ThemeId != next.ThemeId) Themes++;
                if (old.SingularityFlags != next.SingularityFlags) Rotations++;
                if ((oldDesign?.IncludeVeins ?? 0) != (newDesign?.IncludeVeins ?? 0) ||
                    (oldDesign?.ExcludeVeins ?? 0) != (newDesign?.ExcludeVeins ?? 0)) Veins++;
                if (old.Seed != next.Seed || old.InfoSeed != next.InfoSeed) Seeds++;
            }
            Removed += byKey.Count;
        }
    }
}
