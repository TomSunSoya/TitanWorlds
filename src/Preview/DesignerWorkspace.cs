using System;
using System.Collections.Generic;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    internal readonly struct DesignerPanes
    {
        internal readonly bool Compact;
        internal readonly double Tree, Chart, Inspector;
        internal DesignerPanes(double width, bool drawer)
        {
            Compact = width < 1180;
            double t = Math.Max(0, Math.Min(1, (width - 1180) / 300));
            Tree = Compact ? 220 : 232 + 48 * t;
            Inspector = Compact && !drawer ? 0 : 336 + 48 * t;
            Chart = width - 32 - Tree - Inspector - (Inspector > 0 ? 24 : 12);
        }
    }

    // Inherited IDs belong to a single preview. Remember the orbit and native seeds,
    // then resolve a fresh target only when the corresponding preview is ready.
    internal readonly struct InheritedFocus
    {
        private readonly int _host, _nativeSeed, _ordinal, _moonOrdinal, _seed, _infoSeed;
        private readonly bool _birth, _giant;

        private InheritedFocus(DesignerSystem system, DesignerBodyRow row)
        {
            _host = system.Host;
            _nativeSeed = system.Result.NativeSeed;
            _ordinal = row.Ordinal;
            _moonOrdinal = row.MoonOrdinal;
            _seed = row.Result.Seed;
            _infoSeed = row.Result.InfoSeed;
            _birth = row.Birth;
            _giant = row.Giant;
        }

        internal static InheritedFocus? Capture(DesignerSystem system, DesignerTarget target)
        {
            if (target.Kind != DesignerKind.Inherited || system?.Result == null || system.Tree != null) return null;
            var row = system.Find(target);
            return row?.Result == null ? null : new InheritedFocus(system, row);
        }

        internal DesignerTarget? Resolve(DesignerSystem system)
        {
            if (system?.Result == null || system.Tree != null || system.Host != _host ||
                system.Result.NativeSeed != _nativeSeed) return null;
            foreach (var row in system.Rows)
                if (row.Ordinal == _ordinal && row.MoonOrdinal == _moonOrdinal &&
                    row.Birth == _birth && row.Giant == _giant &&
                    row.Result.Seed == _seed && row.Result.InfoSeed == _infoSeed)
                    return row.Target;
            return null;
        }
    }

    // Store only draft references (writes always fork a clone) and persistent
    // selections. In particular, history must not hold onto 30 galaxy snapshots.
    internal readonly struct DesignerRevision
    {
        internal readonly GalaxyEdits Edits;
        internal readonly DesignerTarget Selection;

        internal readonly InheritedFocus? Focus;

        internal DesignerRevision(GalaxyEdits edits, DesignerTarget selection, InheritedFocus? focus)
        {
            Edits = edits;
            Selection = selection.Persistent;
            Focus = focus;
        }
    }

    internal sealed class DesignerHistory
    {
        private readonly List<DesignerRevision> _undo = new List<DesignerRevision>();
        private readonly List<DesignerRevision> _redo = new List<DesignerRevision>();
        internal int UndoCount => _undo.Count;
        internal int RedoCount => _redo.Count;

        internal void Record(GalaxyEdits edits, DesignerTarget selection, InheritedFocus? focus = null)
        {
            _undo.Add(new DesignerRevision(edits, selection, focus));
            if (_undo.Count > 30) _undo.RemoveAt(0);
            _redo.Clear();
        }

        internal void Clear()
        {
            _undo.Clear();
            _redo.Clear();
        }

        internal bool Travel(bool redo, int seed, int count, GalaxyEdits current, DesignerTarget selection,
            Func<GalaxyEdits, bool> validate, out DesignerRevision next, InheritedFocus? focus = null)
        {
            var from = redo ? _redo : _undo;
            var to = redo ? _undo : _redo;
            next = default;
            if (from.Count == 0) return false;
            var candidate = from[from.Count - 1];
            if (candidate.Edits != null && (candidate.Edits.Seed != seed || candidate.Edits.StarCount != count))
            {
                Clear();
                return false;
            }
            if (!validate(candidate.Edits)) return false;
            to.Add(new DesignerRevision(current, selection, focus));
            from.RemoveAt(from.Count - 1);
            next = candidate;
            return true;
        }
    }

    internal enum DesignerFilter { All, Home, Edited }

    internal static class DesignerSearch
    {
        internal static bool Matches(SystemPreview system, GalaxyEdits edits, DesignerFilter filter, string query)
        {
            if (filter == DesignerFilter.Home && system.StarId != 1 ||
                filter == DesignerFilter.Edited && edits?.For(system.StarId) == null) return false;
            return MatchesName(system.Name, system.StarId, query);
        }

        internal static bool MatchesName(string name, int id, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            query = query.Trim();
            if (query.StartsWith("#", StringComparison.Ordinal))
                return int.TryParse(query.Substring(1), out int host) && host == id;
            return int.TryParse(query, out int number) ? number == id :
                (name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    // Sample the actual stellar paths once per host and result. Zoom, pan,
    // switching scopes and redrawing the canvas re-use the same arrays.
    internal sealed class StellarTracks
    {
        internal readonly ChartPoint[][] Paths;
        internal readonly double OuterAu;
        internal readonly double Critical, MinimumDyson, MaximumDyson, Innermost;
        internal readonly bool Wide;
        internal readonly double[] Rooms;
        internal bool DysonAvailable => !Wide && DesignerProjection.Positive(MinimumDyson) &&
            DesignerProjection.Positive(MaximumDyson) && MaximumDyson >= MinimumDyson;

        internal StellarTracks(CentralMultiStarContract central)
        {
            const int samples = 256;
            Wide = central.IsWide;
            Rooms = Wide ? central.RoomsAu : null;
            Critical = Wide ? 0 : central.CriticalRadiusAu;
            MinimumDyson = Wide ? 0 : central.MinimumDysonAu;
            MaximumDyson = Wide ? 0 : central.MaximumDysonAu;
            Innermost = central.InnermostOrbitAu;
            double shortest = double.PositiveInfinity, longest = 0;
            foreach (var orbit in central.Orbits)
            {
                shortest = Math.Min(shortest, orbit.PeriodSeconds);
                longest = Math.Max(longest, orbit.PeriodSeconds);
            }
            double duration = Math.Min(longest, shortest * 8);
            Paths = new ChartPoint[central.Members.Length][];
            var positions = new MasterVector[Paths.Length];
            for (int i = 0; i < Paths.Length; i++) Paths[i] = new ChartPoint[samples + 1];
            for (int j = 0; j <= samples; j++)
            {
                central.WritePositions((long)Math.Round(j * duration * 60 / samples), positions);
                for (int i = 0; i < Paths.Length; i++)
                {
                    var p = Paths[i][j] = new ChartPoint(positions[i].X, positions[i].Z);
                    double room = Rooms != null && i < Rooms.Length && DesignerProjection.Positive(Rooms[i]) ? Rooms[i] : 0;
                    if (DesignerProjection.Valid(p)) OuterAu = Math.Max(OuterAu, p.Length + room);
                }
            }
        }
    }
}
