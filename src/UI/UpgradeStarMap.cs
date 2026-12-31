using System;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // Entirely backed by the verified snapshot. No references to freed GalaxyData or native cameras.
    internal sealed class UpgradeStarMap : MaskableGraphic, IPointerClickHandler, IBeginDragHandler, IDragHandler
    {
        internal sealed class View
        {
            internal double Yaw;
            internal double Tilt = 0.42;
        }

        private DesignerMap _map;
        private View _view;
        private int _selected;
        private Action<int> _pick;
        private Func<int, Color> _status;
        private Func<int, bool> _changed;

        internal void BindUpgrade(SystemPreview[] systems, View view, int selected, Action<int> pick, Func<int, Color> status,
            Func<int, bool> changed = null)
        {
            _map = new DesignerMap(systems);
            _view = view;
            _selected = selected;
            _pick = pick;
            _status = status;
            _changed = changed;
            raycastTarget = true;
            SetVerticesDirty();
        }

        private float Scale => Mathf.Max(1, Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) * 0.5f - 23);

        public void OnPointerClick(PointerEventData e)
        {
            if (_map == null || _view == null || _pick == null || e.button != PointerEventData.InputButton.Left || e.dragging ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position, e.pressEventCamera, out var point)) return;
            Vector2 v = (point - rectTransform.rect.center) / Scale;
            int id = _map.Pick(v.x, v.y, 12.0 / Scale, _view.Yaw, _view.Tilt, _selected);
            if (id != 0) _pick(id);
        }

        public void OnBeginDrag(PointerEventData e) => e.eligibleForClick = false;

        public void OnDrag(PointerEventData e)
        {
            if (_view == null || e.button != PointerEventData.InputButton.Left) return;
            _view.Yaw += e.delta.x * 0.009;
            _view.Tilt = Math.Max(-1.56, Math.Min(1.56, _view.Tilt + e.delta.y * 0.009));
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_map == null || _view == null) return;
            Vector2 center = rectTransform.rect.center;
            float scale = Scale;
            var grid = new Color(0.2f, 0.57f, 0.75f, 0.22f);
            // Two rings and up to two badges per system. Bound the vertex
            // count at the supported 999-system ceiling of the UI mesh.
            int segments = _map.Systems.Count > 600 ? 8 : 20;
            for (int i = 1; i <= 4; i++) Ring(mesh, center, scale * i / 4, 1.35f, grid, 96);
            foreach (SystemPreview system in _map.Systems)
            {
                var p = _map.Project(system, _view.Yaw, _view.Tilt);
                Vector2 v = center + new Vector2((float)p.X, (float)p.Y) * scale;
                Color color = _status == null ? StarColor(system) : _status(system.StarId);
                float r = (float)(3.8 + p.Depth + Math.Min(2.1, Math.Sqrt(system.Luminosity) * 0.5));
                Ring(mesh, v, r + 4, r + 4, new Color(color.r, color.g, color.b, 0.13f), segments);
                Ring(mesh, v, r, r, color, segments);
            }
            // Draw markers above the complete star field, including stars later in the host array.
            foreach (var system in _map.Systems)
            {
                bool edited = _changed?.Invoke(system.StarId) == true;
                if (system.StarId != 1 && !edited) continue;
                var p = _map.Project(system, _view.Yaw, _view.Tilt);
                Vector2 v = center + new Vector2((float)p.X, (float)p.Y) * scale;
                if (system.StarId == 1) Ring(mesh, v, 8, 1.7f, DspTheme.Amber, 24);
                if (!edited) continue;
                Vector2 badge = v + new Vector2(6, 6);
                Ring(mesh, badge, 5.1f, 5.1f, new Color(0.02f, 0.09f, 0.1f), 4);
                Ring(mesh, badge, 3.8f, 3.8f, new Color(0.42f, 1, 0.62f), 4);
            }
            foreach (var system in _map.Systems)
                if (system.StarId == _selected)
                {
                    var p = _map.Project(system, _view.Yaw, _view.Tilt);
                    Ring(mesh, center + new Vector2((float)p.X, (float)p.Y) * scale, 14, 2.3f, DspTheme.Cyan, 32);
                }
        }

        private static Color StarColor(SystemPreview system) => system.StarType switch
        {
            "BlackHole" => new Color(0.8f, 0.49f, 1f),
            "NeutronStar" => new Color(0.37f, 0.92f, 1f),
            "WhiteDwarf" => new Color(0.94f, 0.97f, 1f),
            _ => system.Spectrum switch
            {
                "O" or "B" => new Color(0.41f, 0.66f, 1f),
                "A" or "F" => new Color(0.85f, 0.93f, 1f),
                "G" => new Color(1f, 0.91f, 0.6f),
                "K" => new Color(1f, 0.68f, 0.32f),
                _ => new Color(1f, 0.43f, 0.27f)
            }
        };

        internal static void Ring(VertexHelper mesh, Vector2 center, float radius, float width, Color color, int segments)
        {
            for (int i = 0; i <= segments; i++)
            {
                float angle = 2f * Mathf.PI * i / segments;
                var v = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                int index = mesh.currentVertCount;
                mesh.AddVert(center + v * radius, color, Vector2.zero);
                mesh.AddVert(center + v * (radius - width), color, Vector2.zero);
                if (i == 0) continue;
                mesh.AddTriangle(index - 2, index - 1, index);
                mesh.AddTriangle(index, index - 1, index + 1);
            }
        }
    }
}
