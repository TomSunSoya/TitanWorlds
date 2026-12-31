using System.Collections.Generic;
using System.Linq;
using TitanWorlds.Models;

namespace TitanWorlds.Migration
{
    internal sealed class UpgradeTotals
    {
        internal int Systems, Bodies, Moons, Giants, Large, Multiple, Required, Excluded, Themes, Rotations;
        internal int Primaries => Bodies - Moons;

        // These are design counts. Resource availability and quantities
        // require a separate survey after the game has regenerated scans.
        internal static UpgradeTotals Measure(P2Contract original, IEnumerable<HostEdit> edits = null)
        {
            var changes = edits?.ToDictionary(e => e.HostId);
            var result = new UpgradeTotals { Systems = original.Stars.Length };
            foreach (var star in original.Stars)
            {
                int id = star.Index + 1;
                int count = original.Galactic?.ForHost(id).Count ?? (id == 1 ? original.Central?.Members.Length ?? 1 : 1);
                if (changes != null && changes.TryGetValue(id, out var edit))
                {
                    if (edit.Members.Length > 0) count = edit.Members.Length;
                    foreach (var b in edit.Planets.Nodes)
                        result.Add(b.Parent != 0, b.Giant, b.Steps == SizeChoices.MaximumHalfSteps, b.IncludeVeins,
                            b.ExcludeVeins, b.ThemeId, b.Rotation);
                }
                else
                    foreach (var b in star.Bodies)
                        result.Add(b.IsMoon, b.Gas, b.ActualRadius == SizeChoices.RockyBaselineRadius * 5, b.IncludeVeins,
                            b.ExcludeVeins, b.ThemeOverride, b.Rotation);
                if (count > 1) result.Multiple++;
            }
            return result;
        }

        private void Add(bool moon, bool giant, bool large, uint include, uint exclude, int theme, BodyRotationChoice rotation)
        {
            Bodies++;
            if (moon) Moons++;
            if (giant) Giants++;
            if (large && !giant) Large++;
            if (include != 0) Required++;
            if (exclude != 0) Excluded++;
            if (theme != 0) Themes++;
            if (rotation != BodyRotationChoice.Auto) Rotations++;
        }
    }
}
