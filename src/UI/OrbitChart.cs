using System;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    internal sealed class OrbitChart : MaskableGraphic
    {
        private const int CircleSegments = 96;
        private static readonly Color[] Colors =
        {
            new Color(0.34f, 0.70f, 0.91f), new Color(0.94f, 0.62f, 0.32f),
            new Color(0.69f, 0.53f, 0.88f), new Color(0.40f, 0.79f, 0.56f)
        };
        private static readonly Color AxisColor = new Color(0.34f, 0.57f, 0.68f, 0.32f);
        private static readonly Color GridColor = new Color(0.34f, 0.57f, 0.68f, 0.22f);
        private static readonly Color MarkerShadow = new Color(0.02f, 0.06f, 0.09f, 0.95f);
        private static readonly Vector2[] UnitCircle = BuildUnitCircle();
        internal static readonly Color CriticalColor = new Color(0.88f, 0.48f, 0.52f);
        internal static readonly Color PlanetColor = new Color(0.80f, 0.86f, 0.98f);
        internal static readonly Color DysonColor = new Color(0.45f, 0.80f, 0.73f);

        private Vector2[][] _points;
        private double _extent;
        internal double Extent => _extent;
        private float _criticalRadius;
        private float _planetRadius;
        private float _minimumDysonRadius;
        private float _maximumDysonRadius;
        private float[] _rooms;

        internal static Color ColorFor(int index) => Colors[index];

        internal void SetPoints(Vector2[][] starTrajectories, float criticalRadius, float planetRadius,
            float minimumDysonRadius, float maximumDysonRadius, bool fullSystem = false, double[] roomsAu = null)
        {
            _points = starTrajectories;
            _rooms = roomsAu == null ? null : Array.ConvertAll(roomsAu, room => PositiveRadius((float)room));
            _criticalRadius = PositiveRadius(criticalRadius);
            _planetRadius = PositiveRadius(planetRadius);
            _minimumDysonRadius = PositiveRadius(minimumDysonRadius);
            _maximumDysonRadius = PositiveRadius(maximumDysonRadius);
            double boundary = Mathf.Max(Mathf.Max(_planetRadius, _criticalRadius), Mathf.Max(_minimumDysonRadius, _maximumDysonRadius));
            double extent = 0;
            if (starTrajectories != null)
            {
                // A single radial extent keeps the rings and both projected axes on the same AU scale.
                for (int star = 0; star < starTrajectories.Length; star++)
                {
                    Vector2[] trajectory = starTrajectories[star];
                    if (trajectory == null) continue;
                    double room = _rooms != null && star < _rooms.Length ? _rooms[star] : 0;
                    foreach (Vector2 point in trajectory)
                        if (IsFinite(point.x) && IsFinite(point.y))
                            extent = Math.Max(extent, Math.Sqrt((double)point.x * point.x + (double)point.y * point.y) + room);
                }
            }
            _extent = fullSystem || extent <= 0 ? Math.Max(extent, boundary) : extent;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_points == null || _points.Length == 0 || _extent <= 0) return;
            Rect rect = rectTransform.rect;
            float plotRadius = 0.45f * Mathf.Min(rect.width, rect.height);
            if (plotRadius <= 0) return;
            double scale = plotRadius / _extent;
            Vector2 center = rect.center;
            float dysonInner = (float)(Math.Min(_minimumDysonRadius, _extent) * scale);
            float dysonOuter = (float)(Math.Min(_maximumDysonRadius, _extent) * scale);
            if (dysonInner > 0 && dysonOuter > dysonInner)
                Annulus(mesh, center, dysonInner, dysonOuter, WithAlpha(DysonColor, 0.09f), 1, 0);

            Line(mesh, new Vector2(rect.xMin, center.y), new Vector2(rect.xMax, center.y), 0.5f, AxisColor);
            Line(mesh, new Vector2(center.x, rect.yMin), new Vector2(center.x, rect.yMax), 0.5f, AxisColor);
            for (int quarter = 1; quarter <= 3; quarter++)
                Ring(mesh, center, plotRadius * quarter * 0.25f, 0.5f, GridColor);

            if (_minimumDysonRadius <= _extent) Ring(mesh, center, dysonInner, 0.5f, WithAlpha(DysonColor, 0.75f));
            if (_maximumDysonRadius <= _extent && dysonOuter != dysonInner)
                Ring(mesh, center, dysonOuter, 0.5f, WithAlpha(DysonColor, 0.75f));
            if (_planetRadius <= _extent)
                Ring(mesh, center, (float)(_planetRadius * scale), 0.55f, WithAlpha(PlanetColor, 0.80f));
            if (_criticalRadius <= _extent)
                Ring(mesh, center, (float)(_criticalRadius * scale), 0.65f, CriticalColor, 3, 3);

            // A wide system's rooms, around each star's starting phase.
            for (int star = 0; _rooms != null && star < _points.Length && star < _rooms.Length; star++)
            {
                Vector2[] trajectory = _points[star];
                if (trajectory == null || trajectory.Length == 0 || !IsFinite(trajectory[0].x) || !IsFinite(trajectory[0].y)) continue;
                Ring(mesh, Project(trajectory[0], center, scale), (float)(_rooms[star] * scale), 0.65f,
                    WithAlpha(ColorFor(star % Colors.Length), 0.7f), 3, 3);
            }

            for (int star = 0; star < _points.Length; star++)
            {
                Vector2[] trajectory = _points[star];
                if (trajectory == null || trajectory.Length == 0) continue;
                Color line = Color.Lerp(ColorFor(star % Colors.Length), Color.white, 0.15f);
                Path(mesh, trajectory, center, scale, WithAlpha(line, 0.9f));
            }

            // Keep the center of the crosshair open so tightly packed phases remain legible.
            Crosshair(mesh, center, Vector2.right, plotRadius);
            Crosshair(mesh, center, Vector2.up, plotRadius);
            for (int star = 0; star < _points.Length; star++)
            {
                Vector2[] trajectory = _points[star];
                if (trajectory == null || trajectory.Length == 0) continue;
                Vector2 phase = trajectory[0];
                if (!IsFinite(phase.x) || !IsFinite(phase.y)) continue;
                Vector2 origin = Project(phase, center, scale);
                Color starColor = ColorFor(star % Colors.Length);
                Diamond(mesh, origin, 5.0f, MarkerShadow);
                Diamond(mesh, origin, 3.9f, Color.Lerp(starColor, Color.white, 0.24f));
                Diamond(mesh, origin, 1.5f, Color.Lerp(starColor, Color.white, 0.8f));
            }
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static float PositiveRadius(float value) => value > 0 && IsFinite(value) ? value : 0;

        private static Color WithAlpha(Color tint, float alpha) => new Color(tint.r, tint.g, tint.b, alpha);

        private static Vector2 Project(Vector2 point, Vector2 center, double scale) =>
            center + new Vector2((float)(point.x * scale), (float)(point.y * scale));

        private static Vector2[] BuildUnitCircle()
        {
            var points = new Vector2[CircleSegments + 1];
            for (int i = 0; i < CircleSegments; i++)
            {
                float theta = 2 * Mathf.PI * i / CircleSegments;
                points[i] = new Vector2(Mathf.Cos(theta), Mathf.Sin(theta));
            }
            points[CircleSegments] = points[0];
            return points;
        }

        private static void Ring(VertexHelper mesh, Vector2 center, float radius, float halfWidth, Color32 tint,
            int dash = 1, int gap = 0)
        {
            if (radius <= 0) return;
            halfWidth = Mathf.Min(halfWidth, radius * 0.5f);
            Annulus(mesh, center, radius - halfWidth, radius + halfWidth, tint, dash, gap);
        }

        private static void Annulus(VertexHelper mesh, Vector2 center, float inner, float outer, Color32 tint,
            int dash, int gap)
        {
            for (int i = 0; i < CircleSegments; i++)
            {
                if (i % (dash + gap) >= dash) continue;
                Vector2 from = UnitCircle[i];
                Vector2 to = UnitCircle[i + 1];
                Quad(mesh, center + from * outer, center + from * inner,
                    center + to * inner, center + to * outer, tint);
            }
        }

        private static void Path(VertexHelper mesh, Vector2[] trajectory, Vector2 center, double scale, Color32 tint)
        {
            const float halfWidth = 0.7f;
            bool hasPoint = false;
            int lastPair = -1;
            Vector2 previous = default;
            Vector2 incoming = default;

            foreach (Vector2 point in trajectory)
            {
                if (!IsFinite(point.x) || !IsFinite(point.y))
                {
                    EndRun();
                    continue;
                }
                Vector2 next = Project(point, center, scale);
                if (!hasPoint)
                {
                    previous = next;
                    hasPoint = true;
                    continue;
                }
                Vector2 delta = next - previous;
                float length = delta.magnitude;
                if (length <= 0.001f) continue;
                Vector2 outgoing = new Vector2(-delta.y, delta.x) / length;
                Vector2 offset = outgoing * halfWidth;
                if (lastPair >= 0)
                {
                    // Join the path continuously at each sample, with a bounded miter at sharp turns.
                    Vector2 bisector = incoming + outgoing;
                    float projection = Vector2.Dot(bisector, outgoing);
                    if (projection > 0.25f)
                        offset = bisector * (halfWidth / projection);
                    else
                        EndRun();
                }
                AppendPair(previous, offset);
                hasPoint = true;
                previous = next;
                incoming = outgoing;
            }
            EndRun();

            void EndRun()
            {
                if (lastPair >= 0) AppendPair(previous, incoming * halfWidth);
                hasPoint = false;
                lastPair = -1;
            }

            void AppendPair(Vector2 pivot, Vector2 offset)
            {
                int pair = mesh.currentVertCount;
                mesh.AddVert(pivot - offset, tint, Vector2.zero);
                mesh.AddVert(pivot + offset, tint, Vector2.zero);
                if (lastPair >= 0)
                {
                    mesh.AddTriangle(lastPair, lastPair + 1, pair + 1);
                    mesh.AddTriangle(lastPair, pair + 1, pair);
                }
                lastPair = pair;
            }
        }

        private static void Crosshair(VertexHelper mesh, Vector2 center, Vector2 axis, float plotRadius)
        {
            Vector2 inner = axis * Mathf.Min(2f, plotRadius * 0.2f);
            Vector2 outer = axis * Mathf.Min(7f, plotRadius * 0.7f);
            Line(mesh, center - outer, center - inner, 0.7f, PlanetColor);
            Line(mesh, center + inner, center + outer, 0.7f, PlanetColor);
        }

        private static void Diamond(VertexHelper mesh, Vector2 center, float radius, Color32 tint) =>
            Quad(mesh, center - Vector2.up * radius, center - Vector2.right * radius,
                center + Vector2.up * radius, center + Vector2.right * radius, tint);

        private static void Line(VertexHelper mesh, Vector2 start, Vector2 end, float halfWidth, Color32 tint)
        {
            Vector2 delta = end - start;
            if (delta.sqrMagnitude < 0.0001f) return;
            Vector2 normal = new Vector2(-delta.y, delta.x).normalized * halfWidth;
            Quad(mesh, start - normal, start + normal, end + normal, end - normal, tint);
        }

        private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 tint)
        {
            int index = mesh.currentVertCount;
            mesh.AddVert(a, tint, Vector2.zero);
            mesh.AddVert(b, tint, Vector2.zero);
            mesh.AddVert(c, tint, Vector2.zero);
            mesh.AddVert(d, tint, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index, index + 2, index + 3);
        }
    }
}
