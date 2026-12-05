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
        private static readonly Color AxisColor = new Color(0.23f, 0.31f, 0.37f);
        private static readonly Vector2[] UnitCircle = BuildUnitCircle();
        internal static readonly Color CriticalColor = new Color(0.88f, 0.48f, 0.52f);
        internal static readonly Color PlanetColor = new Color(0.80f, 0.86f, 0.98f);
        internal static readonly Color DysonColor = new Color(0.45f, 0.80f, 0.73f);

        private Vector2[][] _points;
        private float _extent;
        private float _criticalRadius;
        private float _planetRadius;
        private float _minimumDysonRadius;
        private float _maximumDysonRadius;

        internal static Color ColorFor(int index) => Colors[index];

        internal void SetPoints(Vector2[][] starTrajectories, float criticalRadius, float planetRadius,
            float minimumDysonRadius, float maximumDysonRadius)
        {
            _points = starTrajectories;
            _criticalRadius = criticalRadius;
            _planetRadius = planetRadius;
            _minimumDysonRadius = minimumDysonRadius;
            _maximumDysonRadius = maximumDysonRadius;
            float extent = Mathf.Max(planetRadius, criticalRadius, maximumDysonRadius);
            if (starTrajectories != null)
                for (int star = 0; star < starTrajectories.Length; star++)
                    foreach (Vector2 point in starTrajectories[star])
                        extent = Mathf.Max(extent, Mathf.Abs(point.x), Mathf.Abs(point.y));
            _extent = extent;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_points == null || _points.Length == 0 || _extent <= 0) return;
            Rect rect = rectTransform.rect;
            float scale = 0.45f * Mathf.Min(rect.width, rect.height) / _extent;
            Vector2 center = rect.center;
            Line(mesh, new Vector2(rect.xMin, center.y), new Vector2(rect.xMax, center.y), 0.5f, AxisColor);
            Line(mesh, new Vector2(center.x, rect.yMin), new Vector2(center.x, rect.yMax), 0.5f, AxisColor);
            Circle(mesh, center, _minimumDysonRadius * scale, DysonColor);
            Circle(mesh, center, _maximumDysonRadius * scale, DysonColor);
            Circle(mesh, center, _criticalRadius * scale, CriticalColor);
            Circle(mesh, center, _planetRadius * scale, PlanetColor);

            for (int star = 0; star < _points.Length; star++)
            {
                Vector2[] trajectory = _points[star];
                if (trajectory == null || trajectory.Length == 0) continue;
                Color line = Color.Lerp(ColorFor(star), Color.white, 0.37f);
                Vector2 origin = trajectory[0] * scale + center;
                Vector2 previous = origin;
                for (int sample = 1; sample < trajectory.Length; sample++)
                {
                    Vector2 next = trajectory[sample] * scale + center;
                    Line(mesh, previous, next, 1.1f, line);
                    previous = next;
                }
                Line(mesh, origin - Vector2.right * 3.1f, origin + Vector2.right * 3.1f, 3.1f,
                    Color.Lerp(line, Color.white, 0.48f));
            }
            Line(mesh, center - Vector2.right * 4, center + Vector2.right * 4, 1.25f, PlanetColor);
            Line(mesh, center - Vector2.up * 4, center + Vector2.up * 4, 1.25f, PlanetColor);
        }

        private static Vector2[] BuildUnitCircle()
        {
            var points = new Vector2[CircleSegments + 1];
            for (int i = 0; i <= CircleSegments; i++)
            {
                float theta = 2 * Mathf.PI * i / CircleSegments;
                points[i] = new Vector2(Mathf.Cos(theta), Mathf.Sin(theta));
            }
            return points;
        }

        private static void Circle(VertexHelper mesh, Vector2 center, float radius, Color32 tint)
        {
            Vector2 previous = center + UnitCircle[0] * radius;
            for (int i = 1; i <= CircleSegments; i++)
            {
                Vector2 next = center + UnitCircle[i] * radius;
                Line(mesh, previous, next, 0.8f, tint);
                previous = next;
            }
        }

        private static void Line(VertexHelper mesh, Vector2 start, Vector2 end, float halfWidth, Color32 tint)
        {
            Vector2 delta = end - start;
            if (delta.sqrMagnitude < 0.0001f) return;
            Vector2 normal = new Vector2(-delta.y, delta.x).normalized * halfWidth;
            int index = mesh.currentVertCount;
            mesh.AddVert(start - normal, tint, Vector2.zero);
            mesh.AddVert(start + normal, tint, Vector2.zero);
            mesh.AddVert(end + normal, tint, Vector2.zero);
            mesh.AddVert(end - normal, tint, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index, index + 2, index + 3);
        }
    }
}
