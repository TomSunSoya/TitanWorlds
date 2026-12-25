using System;
using System.Collections.Generic;

namespace TitanWorlds.Preview
{
    // Canvas-local units, origin at the center, positive Y up. No native references.
    internal readonly struct ChartPoint
    {
        internal readonly double X, Y;
        internal ChartPoint(double x, double y) { X = x; Y = y; }
        internal double Length => Math.Sqrt(X * X + Y * Y);
        internal double SquaredDistance(ChartPoint p) => (X - p.X) * (X - p.X) + (Y - p.Y) * (Y - p.Y);

        internal ChartPoint Rotate(double radians)
        {
            double c = Math.Cos(radians), s = Math.Sin(radians);
            return new ChartPoint(X * c - Y * s, X * s + Y * c);
        }
    }

    internal sealed class DesignerCamera
    {
        internal double Zoom { get; private set; } = 1;
        internal double Yaw, Tilt;
        internal ChartPoint Offset { get; private set; }
        internal void Reset(double tilt = 0)
        {
            Zoom = 1;
            Offset = default;
            Yaw = 0;
            Tilt = tilt;
        }

        internal void Pan(double dx, double dy) => Offset = new ChartPoint(Offset.X + dx, Offset.Y + dy);

        internal void ZoomAt(ChartPoint cursor, double factor)
        {
            if (!DesignerProjection.Positive(factor)) return;
            double next = Math.Max(0.4, Math.Min(8, Zoom * factor));
            double ratio = next / Zoom;
            Offset = new ChartPoint(cursor.X + (Offset.X - cursor.X) * ratio,
                cursor.Y + (Offset.Y - cursor.Y) * ratio);
            Zoom = next;
        }

        internal ChartPoint Project(ChartPoint p) => new ChartPoint(Offset.X + p.X * Zoom, Offset.Y + p.Y * Zoom);
    }

    internal readonly struct DesignerMarker
    {
        internal readonly DesignerTarget Target;
        internal readonly ChartPoint Point;
        internal readonly bool Local;
        internal DesignerMarker(DesignerTarget target, ChartPoint point, bool local = false)
        {
            Target = target;
            Point = point;
            Local = local;
        }
    }

    internal readonly struct DesignerCircle
    {
        internal readonly DesignerTarget Target;
        internal readonly ChartPoint Center;
        internal readonly double Radius;
        internal readonly bool Local;
        internal DesignerCircle(DesignerTarget target, ChartPoint center, double radius, bool local)
        {
            Target = target;
            Center = center;
            Radius = radius;
            Local = local;
        }
    }

    internal readonly struct DesignerHit
    {
        internal readonly DesignerTarget Target;
        internal readonly int Position, Count;
        internal DesignerHit(DesignerTarget target, int position, int count)
        {
            Target = target;
            Position = position;
            Count = count;
        }
    }

    internal enum OrbitScope { System, Moons, Stars }

    // A single projection feeds the mesh, marker labels and hit testing. Only the
    // selected system is projected. Angles separate symbols; they are not ephemerides.
    internal sealed class DesignerProjection
    {
        internal readonly List<DesignerMarker> Markers = new List<DesignerMarker>(48);
        internal readonly List<DesignerCircle> Rings = new List<DesignerCircle>(32);
        internal ChartPoint Origin { get; private set; }
        internal double Extent { get; private set; }
        internal double UnitsPerAu { get; private set; }
        internal bool HasInset { get; private set; }
        internal ChartPoint InsetCenter { get; private set; }
        internal double InsetRadius { get; private set; }
        internal double InsetUnitsPerAu { get; private set; }
        internal OrbitScope Scope { get; private set; }
        internal DesignerTarget Parent { get; private set; }
        private readonly List<(double distance, int kind, int id, int host)> _hits =
            new List<(double, int, int, int)>(12);
        private double _halfWidth, _halfHeight;

        internal static bool Positive(double d) => d > 0 && !double.IsInfinity(d);
        internal static bool Valid(ChartPoint point) => !double.IsNaN(point.X) && !double.IsInfinity(point.X) &&
            !double.IsNaN(point.Y) && !double.IsInfinity(point.Y);

        private void Begin(double width, double height, DesignerCamera camera)
        {
            Markers.Clear();
            Rings.Clear();
            HasInset = false;
            InsetCenter = default;
            InsetRadius = InsetUnitsPerAu = UnitsPerAu = 0;
            Parent = default;
            Scope = OrbitScope.System;
            _halfWidth = Math.Max(1, width * 0.5);
            _halfHeight = Math.Max(1, height * 0.5);
            Extent = Math.Max(1, Math.Min(_halfWidth, _halfHeight) - 32);
            Origin = camera.Offset;
        }

        internal void Galaxy(DesignerMap map, DesignerCamera camera, double width, double height, ISet<int> filter)
        {
            Begin(width, height, camera);
            foreach (var system in map.Systems)
            {
                if (filter != null && !filter.Contains(system.StarId)) continue;
                var p = map.Project(system, camera.Yaw, camera.Tilt);
                var position = camera.Project(new ChartPoint(p.X * Extent, p.Y * Extent));
                if (Valid(position)) Markers.Add(new DesignerMarker(DesignerTarget.Star(system.StarId), position));
            }
        }

        internal void System(DesignerSystem model, DesignerTarget selected, DesignerCamera camera,
            double width, double height, OrbitScope scope, bool proportional, StellarTracks tracks, bool inset)
        {
            Begin(width, height, camera);
            var focus = model.Find(selected);
            if (focus != null)
            {
                int parentId = focus.IsMoon ? focus.Parent : focus.Target.Id;
                foreach (var row in model.Rows)
                    if (!row.IsMoon && row.Target.Id == parentId) { Parent = row.Target; break; }
            }

            bool hasMoons = Parent.IsPlanet && Count(model, Parent.Id, out _) > 0;
            if (scope == OrbitScope.Moons && hasMoons)
            {
                Scope = scope;
                Markers.Add(new DesignerMarker(Parent, Origin));
                UnitsPerAu = PlaceFamily(model, Parent.Id, camera, Extent, 23, proportional, false);
                return;
            }

            Scope = scope == OrbitScope.Stars && tracks != null ? OrbitScope.Stars : OrbitScope.System;
            if (Scope == OrbitScope.Stars)
                UnitsPerAu = Positive(tracks.OuterAu) ? Extent * camera.Zoom / tracks.OuterAu : 0;
            else
            {
                double inner = Math.Min(Extent * 0.35, model.MemberCount > 1 ? 47 : 21);
                UnitsPerAu = PlaceFamily(model, 0, camera, Extent, inner, proportional, false);
            }
            for (int i = 0; i < model.MemberCount; i++)
            {
                ChartPoint offset = default;
                if (UnitsPerAu > 0 && tracks != null && i < tracks.Paths.Length)
                {
                    var start = tracks.Paths[i][0];
                    offset = new ChartPoint(start.X * UnitsPerAu, start.Y * UnitsPerAu).Rotate(camera.Yaw);
                }
                else if (model.MemberCount > 1)
                    offset = new ChartPoint(Math.Min(26, Extent * 0.19) * camera.Zoom, 0)
                        .Rotate(camera.Yaw + 0.31 + 2 * Math.PI * i / model.MemberCount);
                var p = new ChartPoint(Origin.X + offset.X, Origin.Y + offset.Y);
                if (Valid(p)) Markers.Add(new DesignerMarker(DesignerTarget.Star(model.Host, i), p));
            }
            if (Scope == OrbitScope.Stars) return;

            // The small ticks around primaries identify individual moons, even
            // when the physical separation is too small at the full-system scale.
            foreach (var body in model.Rows)
            {
                if (!body.IsMoon || !TryMarker(FindParent(model, body), false, out var center)) continue;
                int n = Count(model, body.Parent, out _);
                var delta = new ChartPoint(27, 0).Rotate(camera.Yaw + 0.7 + (body.MoonOrdinal - 1) * 2 * Math.PI / n);
                Markers.Add(new DesignerMarker(body.Target, new ChartPoint(center.X + delta.X, center.Y + delta.Y)));
            }
            if (inset && hasMoons && width >= 350 && height >= 280 && FindInset())
            {
                Markers.Add(new DesignerMarker(Parent, InsetCenter, true));
                InsetUnitsPerAu = PlaceFamily(model, Parent.Id, camera, InsetRadius - 13, 12, proportional, true);
            }
        }

        private static DesignerTarget FindParent(DesignerSystem model, DesignerBodyRow moon) =>
            model.Tree == null ? DesignerTarget.Inherited(model.Host, moon.Parent) : DesignerTarget.Body(model.Host, moon.Parent);

        private bool FindInset()
        {
            InsetRadius = Math.Min(79, Math.Min(_halfWidth, _halfHeight) * 0.37);
            for (int i = 0; i < 4; i++)
            {
                double x = (_halfWidth - InsetRadius - 12) * (i % 2 == 0 ? 1 : -1);
                double y = (_halfHeight - InsetRadius - 12) * (i < 2 ? -1 : 1);
                bool fits = true;
                foreach (var marker in Markers)
                    if (Math.Abs(marker.Point.X - x) <= InsetRadius + 17 && Math.Abs(marker.Point.Y - y) <= InsetRadius + 17)
                    { fits = false; break; }
                if (!fits) continue;
                HasInset = true;
                InsetCenter = new ChartPoint(x, y);
                return true;
            }
            return false;
        }

        private static int Count(DesignerSystem model, int parent, out double max)
        {
            max = 0;
            int count = 0;
            foreach (var row in model.Rows)
            {
                if (row.Parent != parent) continue;
                count++;
                double au = row.Result?.OrbitRadius ?? 0;
                if (Positive(au)) max = Math.Max(max, au);
            }
            return count;
        }

        private double PlaceFamily(DesignerSystem model, int parent, DesignerCamera camera,
            double extent, double inner, bool proportional, bool local)
        {
            int count = Count(model, parent, out double max);
            if (count == 0) return 0;
            var center = local ? InsetCenter : Origin;
            double zoom = local ? 1 : camera.Zoom;
            double factor = proportional && Positive(max) ? extent * zoom / max : 0;
            if (!Positive(factor)) factor = 0;
            foreach (var row in model.Rows)
            {
                if (row.Parent != parent) continue;
                double distance = row.Result?.OrbitRadius ?? 0;
                if (factor > 0 && !Positive(distance)) continue;
                int i = row.IsMoon ? row.MoonOrdinal : row.Ordinal;
                double radius = factor > 0 ? distance * factor : (inner + (extent - inner) * i / count) * zoom;
                double angle = 2.399963229728653 * i + camera.Yaw;
                var point = new ChartPoint(center.X + Math.Cos(angle) * radius, center.Y + Math.Sin(angle) * radius);
                if (!Valid(point)) continue;
                Rings.Add(new DesignerCircle(row.Target, center, radius, local));
                Markers.Add(new DesignerMarker(row.Target, point, local));
            }
            return factor;
        }

        internal bool InsideInset(ChartPoint p) => HasInset &&
            Math.Abs(p.X - InsetCenter.X) <= InsetRadius && Math.Abs(p.Y - InsetCenter.Y) <= InsetRadius;

        internal bool TryMarker(DesignerTarget target, bool local, out ChartPoint point)
        {
            foreach (var m in Markers)
                if (m.Target.Equals(target) && m.Local == local) { point = m.Point; return true; }
            point = default;
            return false;
        }

        internal DesignerHit Pick(ChartPoint cursor, DesignerTarget current, bool cycle = true,
            ISet<int> destinations = null)
        {
            if (!Valid(cursor) || Math.Abs(cursor.X) > _halfWidth || Math.Abs(cursor.Y) > _halfHeight) return default;
            bool local = InsideInset(cursor);
            _hits.Clear();
            foreach (var marker in Markers)
            {
                if (marker.Local != local || Math.Abs(marker.Point.X) > _halfWidth || Math.Abs(marker.Point.Y) > _halfHeight ||
                    !Eligible(marker.Target, destinations)) continue;
                double distance = marker.Point.SquaredDistance(cursor);
                if (distance <= 12 * 12) AddHit(marker.Target, distance);
            }
            if (_hits.Count == 0)
                foreach (var circle in Rings)
                {
                    if (circle.Local != local || !Eligible(circle.Target, destinations)) continue;
                    double distance = Math.Abs(Math.Sqrt(circle.Center.SquaredDistance(cursor)) - circle.Radius);
                    if (distance <= 4) AddHit(circle.Target, distance);
                }
            if (_hits.Count == 0) return default;
            _hits.Sort();
            int slot = 0;
            if (cycle)
                for (int i = 0; i < _hits.Count; i++)
                {
                    var item = _hits[i];
                    if (current.Host == item.host && (int)current.Kind == item.kind && current.Id == item.id)
                    { slot = (i + 1) % _hits.Count; break; }
                }
            var hit = _hits[slot];
            var target = (DesignerKind)hit.kind == DesignerKind.Star ? DesignerTarget.Star(hit.host, hit.id) :
                (DesignerKind)hit.kind == DesignerKind.Body ? DesignerTarget.Body(hit.host, hit.id) :
                DesignerTarget.Inherited(hit.host, hit.id);
            return new DesignerHit(target, slot + 1, _hits.Count);
        }

        private static bool Eligible(DesignerTarget target, ISet<int> destinations) =>
            destinations == null || target.Kind == DesignerKind.Body && destinations.Contains(target.Id);

        private void AddHit(DesignerTarget target, double distance) =>
            _hits.Add((distance, (int)target.Kind, target.Id, target.Host));
    }
}
