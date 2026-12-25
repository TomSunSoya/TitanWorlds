using System;
using System.Collections.Generic;

namespace TitanWorlds.Preview
{
    // All coordinates are logical pixels relative to the chart center, just
    // like projection and picking. Omitting a caption never removes a target.
    internal sealed class DesignerLabelLayout
    {
        internal readonly struct Box
        {
            internal readonly double X, Y, Width, Height;
            internal Box(double x, double y, double width, double height)
            { X = x; Y = y; Width = width; Height = height; }

            internal bool Intersects(Box other) =>
                Math.Abs(X - other.X) < (Width + other.Width) / 2 + 3 &&
                Math.Abs(Y - other.Y) < (Height + other.Height) / 2 + 3;
        }

        internal readonly List<(DesignerTarget Target, string Text, Box Bounds)> Labels = new(38);
        private readonly List<Box> _reserved = new(124);
        internal (ChartPoint From, ChartPoint To)? Leader { get; private set; }

        internal void Clear()
        {
            Labels.Clear();
            _reserved.Clear();
            Leader = null;
        }

        internal void Arrange(DesignerProjection plot, DesignerSystem model, DesignerTarget selected,
            DesignerTarget hover, Dictionary<DesignerTarget, string> captions, ISet<int> destinations,
            double width, double height)
        {
            Clear();
            if (width <= 0 || height <= 0) return;
            if (plot.UnitsPerAu > 0) _reserved.Add(new Box(45 - width / 2, height / 2 - 13, 90, 26));
            if (plot.HasInset)
                _reserved.Add(new Box(plot.InsetCenter.X, plot.InsetCenter.Y, 2 * plot.InsetRadius, 2 * plot.InsetRadius));

            int visible = 0;
            foreach (var m in plot.Markers)
            {
                if (m.Local) continue;
                if (Math.Abs(m.Point.X) < width / 2 && Math.Abs(m.Point.Y) < height / 2) visible++;
                int diameter = m.Target.Equals(selected) || m.Target.Equals(plot.Parent) ? 36 : 28;
                _reserved.Add(new Box(m.Point.X, m.Point.Y, diameter, diameter));
            }

            // At full-system scale, name the primaries first. Extra moon labels
            // return in the family view or as zooming reduces visible density.
            int budget = Math.Max(8, Math.Min(38, (int)(width * height / 16500)));
            bool dense = model != null && plot.Scope == OrbitScope.System && visible > budget;
            for (int priority = 0; priority <= 5 && Labels.Count < budget; priority++)
            foreach (var m in plot.Markers)
            {
                if (m.Local || !captions.TryGetValue(m.Target, out string text)) continue;
                var row = model?.Find(m.Target);
                int rank = m.Target.Equals(selected) ? 0 : m.Target.Equals(hover) ? 1 :
                    m.Target.Equals(plot.Parent) || row?.Birth == true ? 2 :
                    m.Target.Kind == DesignerKind.Body && destinations?.Contains(m.Target.Id) == true ? 3 :
                    row?.IsMoon == true ? 5 : 4;
                if (rank != priority || dense && rank == 5) continue;
                if (dense && rank >= 2 && row != null) text = row.Address;
                Place(m, text, width, height, rank);
                if (Labels.Count >= budget) break;
            }
        }

        private void Place(DesignerMarker marker, string caption, double width, double height, int rank)
        {
            var p = marker.Point;
            if (Math.Abs(p.X) > width / 2 || Math.Abs(p.Y) > height / 2) return;
            double w = 12 + 9 * caption.Length;
            double dx = (p.X < 0 ? -1 : 1) * (w / 2 + 22);
            double dy = p.Y < 0 ? -33 : 33;
            // Prefer the side away from the crowded chart center.
            for (int i = 0; i < (rank < 3 ? 8 : 4); i++)
            {
                double x = i == 2 || i == 3 ? 0 : (i & 1) == 0 ? dx : -dx;
                double y = i < 2 ? 0 : i == 2 ? dy : i == 3 ? -dy : i < 6 ? dy * 0.70 : -dy * 0.70;
                if (TryPlace(x, y)) return;
            }

            // Eight moons can surround the selected primary on every side.
            // Search farther out only for this one label and connect it to its marker.
            if (rank != 0) return;
            double outward = Math.Atan2(p.Y, p.X);
            for (int radius = 48; radius <= 240; radius += 12)
            for (int i = 0; i < 16; i++)
            {
                double angle = outward + (i % 2 == 0 ? i / 2 : -(i + 1) / 2) * Math.PI / 8;
                double ux = Math.Cos(angle), uy = Math.Sin(angle);
                if (!TryPlace(radius * ux, radius * uy)) continue;
                double edge = Math.Min(w / (2 * Math.Abs(ux)), 10 / Math.Abs(uy));
                Leader = (new ChartPoint(p.X + 18 * ux, p.Y + 18 * uy),
                    new ChartPoint(p.X + (radius - edge) * ux, p.Y + (radius - edge) * uy));
                return;
            }

            bool TryPlace(double x, double y)
            {
                var candidate = new Box(p.X + x, p.Y + y, w, 20);
                if (Math.Abs(candidate.X) + w / 2 + 2 > width / 2 ||
                    Math.Abs(candidate.Y) + 12 > height / 2) return false;
                foreach (var other in _reserved)
                    if (candidate.Intersects(other)) return false;
                _reserved.Add(candidate);
                Labels.Add((marker.Target, caption, candidate));
                return true;
            }
        }
    }
}
