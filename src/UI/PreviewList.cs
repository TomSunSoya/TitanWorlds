using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Preview;

namespace TitanWorlds.UI
{
    // Keep source indices rather than filtered row numbers. A tied highlight
    // locates one body, while a normal row opens the original system.
    internal sealed class PreviewList
    {
        private const int PaddingRows = 2;
        private readonly List<(int System, int Body)> _entries = new List<(int, int)>();

        internal PreviewList(GalaxyPreview preview, SystemListFilter filter)
        {
            bool birth = filter == SystemListFilter.BirthLargestRocky;
            bool largest = birth || filter == SystemListFilter.GalaxyLargestRocky;
            // Allow room for a second line of location text in narrow windows.
            RowHeight = largest ? 46 : 32;
            for (int i = 0; i < preview.Systems.Count; i++)
            {
                var system = preview.Systems[i];
                if (!largest)
                {
                    if (PreviewNavigationState.MatchesFilter(preview, system, filter))
                        _entries.Add((i, -1));
                    continue;
                }
                if (birth && system.StarId != preview.Highlights.BirthStarId) continue;
                RockyHighlight maximum = birth ? preview.Highlights.BirthLargestRocky : preview.Highlights.GalaxyLargestRocky;
                if (maximum == null || !maximum.SizeKnown) continue;
                double radius = Math.Round(maximum.Radius, 3);
                for (int j = 0; j < system.Bodies.Count; j++)
                {
                    var body = system.Bodies[j];
                    if (body.SizeCategory == PlanetSizeCategory.Rocky && Math.Round(body.Radius, 3) == radius)
                        _entries.Add((i, j));
                }
            }
        }

        internal int Count => _entries.Count;
        internal (int System, int Body) this[int index] => _entries[index];
        internal int RowHeight { get; }
        internal int Stride => RowHeight + 5;
        internal int Height => Count == 0 ? 0 : Count * Stride - 5;

        internal (int First, int End) Visible(double top, double viewportHeight)
        {
            int first = (int)Math.Floor(top / Stride) - PaddingRows;
            int end = (int)Math.Ceiling((top + viewportHeight) / Stride) + PaddingRows;
            return (Math.Clamp(first, 0, Count), Math.Clamp(end, 0, Count));
        }
    }
}
