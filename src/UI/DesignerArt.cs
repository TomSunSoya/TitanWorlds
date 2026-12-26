using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // Geometry only. No game textures, runtime materials, per-marker GameObjects or cameras.
    internal readonly struct DesignerArt
    {
        private readonly VertexHelper _mesh;
        private readonly Vector2 _offset;
        internal DesignerArt(VertexHelper mesh, Vector2 offset) { _mesh = mesh; _offset = offset; }

        internal static Color Alpha(Color color, float alpha) => new Color(color.r, color.g, color.b, alpha);

        private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
        {
            int i = _mesh.currentVertCount;
            _mesh.AddVert(_offset + a, color, Vector2.zero);
            _mesh.AddVert(_offset + b, color, Vector2.zero);
            _mesh.AddVert(_offset + c, color, Vector2.zero);
            _mesh.AddVert(_offset + d, color, Vector2.zero);
            _mesh.AddTriangle(i, i + 1, i + 2);
            _mesh.AddTriangle(i, i + 2, i + 3);
        }

        internal void Rect(Vector2 center, float width, float height, Color color)
        {
            Vector2 x = new Vector2(width * 0.5f, 0), y = new Vector2(0, height * 0.5f);
            Quad(center - x - y, center - x + y, center + x + y, center + x - y, color);
        }

        internal void Line(Vector2 a, Vector2 b, Color color, float width = 1)
        {
            var d = b - a;
            if (d.sqrMagnitude < 0.00001f) return;
            var n = new Vector2(-d.y, d.x) * (0.5f * width / d.magnitude);
            Quad(a + n, b + n, b - n, a - n, color);
        }

        internal void Corners(Vector2 center, float r, Color color)
        {
            float inset = Mathf.Min(r * 0.55f, 7);
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            {
                var p = center + new Vector2(r * x, r * y);
                Line(p, p - Vector2.right * (x * inset), color, 2);
                Line(p, p - Vector2.up * (y * inset), color, 2);
            }
        }

        internal void Diamond(Vector2 p, float r, Color color) =>
            Quad(p + Vector2.up * r, p + Vector2.right * r, p - Vector2.up * r, p - Vector2.right * r, color);

        internal void Ring(Vector2 center, float radius, Color color, float width = 1, int steps = 72, bool dashed = false)
        {
            if (radius <= 0 || width <= 0 || float.IsNaN(radius) || float.IsInfinity(radius)) return;
            float outer = radius + width * 0.5f;
            float inner = Mathf.Max(0, radius - width * 0.5f);
            for (int i = 0; i <= steps; i++)
            {
                float angle = i * (Mathf.PI * 2 / steps);
                var d = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                int index = _mesh.currentVertCount;
                _mesh.AddVert(_offset + center + d * outer, color, Vector2.zero);
                _mesh.AddVert(_offset + center + d * inner, color, Vector2.zero);
                if (i == 0 || dashed && (i - 1) % 6 >= 3) continue;
                _mesh.AddTriangle(index - 2, index - 1, index);
                _mesh.AddTriangle(index, index - 1, index + 1);
            }
        }

        internal void Disc(Vector2 center, float r, Color color, int steps = 18)
        {
            int first = _mesh.currentVertCount;
            _mesh.AddVert(_offset + center, color, Vector2.zero);
            for (int i = 0; i <= steps; i++)
            {
                float a = i * (Mathf.PI * 2 / steps);
                _mesh.AddVert(_offset + center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r, color, Vector2.zero);
                if (i > 0) _mesh.AddTriangle(first, first + i, first + i + 1);
            }
        }

        internal void Star(Vector2 center, float r, Color color)
        {
            Disc(center, 2 * r, Alpha(color, 0.06f));
            Disc(center, 1.45f * r, Alpha(color, 0.12f));
            Disc(center, r, color);
            Disc(center + new Vector2(-r, r) * 0.12f, r * 0.65f, Color.Lerp(color, DesignerInk.Text, 0.45f));
        }

        internal void Planet(Vector2 center, float r, bool giant, bool moon, int theme)
        {
            Color color = moon ? DesignerInk.Text :
                giant ? (theme % 2 == 0 ? DesignerInk.Rgb(0xe4b375) : DesignerInk.Rgb(0xd9be9c)) :
                theme % 3 == 0 ? DesignerInk.Rgb(0xdf865b) :
                theme % 3 == 1 ? DesignerInk.Rgb(0xa2b699) : DesignerInk.Rgb(0xd9bd85);
            Disc(center, r, color);
            if (giant)
            {
                Line(center + new Vector2(-0.93f, -0.08f) * r, center + new Vector2(0.69f, 0.58f) * r,
                    Alpha(DesignerInk.Brick, 0.46f), r * 0.26f);
                Line(center + new Vector2(-1.34f, -0.55f) * r, center + new Vector2(1.34f, 0.4f) * r,
                    DesignerInk.Text, 1.65f);
            }
            else
            {
                Disc(center + new Vector2(-0.29f, 0.36f) * r, 0.25f * r, Alpha(DesignerInk.Frame, 0.38f), 9);
                Disc(center + new Vector2(0.35f, -0.12f) * r, 0.17f * r, Alpha(DesignerInk.Frame, 0.45f), 8);
                if (!moon) Line(center - Vector2.right * (r * 0.7f),
                    center + new Vector2(0.12f, -0.42f) * r, Alpha(DesignerInk.Frame, 0.28f), r * 0.3f);
            }
        }
    }
}
