using System;
using System.Collections.Generic;
using TitanWorlds.Models;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // The graphic uses immutable previews and UI-local geometry only. The same
    // marker list drives the mesh, the caption pool, hover and pointer selection.
    internal sealed class DesignerStarMap : MaskableGraphic, IPointerClickHandler, IBeginDragHandler,
        IDragHandler, IScrollHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private readonly DesignerProjection _plot = new DesignerProjection();
        private readonly List<(RectTransform Plate, Text Label)> _labels = new();
        private readonly DesignerLabelLayout _layout = new DesignerLabelLayout();
        private RectTransform _leader;
        private readonly Dictionary<DesignerTarget, string> _captions = new Dictionary<DesignerTarget, string>();
        private DesignerControls _ui;
        private DesignerCamera _camera;
        private DesignerMap _galaxy;
        private GalaxyEdits _edits;
        private ISet<int> _filter;
        private DesignerSystem _model;
        private StellarTracks _tracks;
        private DesignerTarget _selected, _hover;
        private OrbitScope _scope;
        private bool _au, _boundaries, _dragPan, _zh, _reproject;
        private HashSet<int> _destinations;
        private Action<DesignerHit, bool> _pick;
        private Func<DesignerTarget, string> _describe;
        private Text _readout, _legend;
        private PointerEventData _pointer;
        private int _used;
        private string _summary;
        private bool _interactive;

        internal void Initialize(DesignerControls ui, Text readout, Text legend, bool zh,
            Action<DesignerHit, bool> pick, Func<DesignerTarget, string> describe)
        {
            _ui = ui;
            _readout = readout;
            _legend = legend;
            _zh = zh;
            _pick = pick;
            _describe = describe;
            raycastTarget = true;
        }

        internal void ShowGalaxy(DesignerCamera camera, DesignerMap map, GalaxyEdits edits, ISet<int> visible, int host)
        {
            _camera = camera;
            _galaxy = map;
            _filter = visible;
            _edits = edits;
            _model = null;
            _tracks = null;
            _destinations = null;
            _selected = DesignerTarget.Star(host);
            _captions.Clear();
            foreach (var system in map.Systems)
                if (system.StarId == host || system.StarId == 1 || edits?.For(system.StarId) != null)
                    _captions[DesignerTarget.Star(system.StarId)] = "#" + system.StarId;
            Show();
        }

        internal void ShowSystem(DesignerCamera camera, DesignerSystem system, DesignerTarget selected,
            StellarTracks tracks, OrbitScope scope, bool au, bool boundaries, HashSet<int> destinations)
        {
            _camera = camera;
            _galaxy = null;
            _filter = null;
            _edits = null;
            _model = system;
            _tracks = tracks;
            _scope = scope;
            _au = au;
            _boundaries = boundaries;
            _destinations = destinations;
            _selected = selected;
            _captions.Clear();
            for (int i = 0; i < system.MemberCount; i++)
                _captions[DesignerTarget.Star(system.Host, i)] = ((char)('A' + i)).ToString();
            foreach (var row in system.Rows)
                _captions[row.Target] = row.Address + (row.Steps > 0 && (!row.IsMoon || row.Target.Equals(selected))
                    ? $"  {row.Steps * 0.5:0.#}×" : "");
            Show();
        }

        private void Show()
        {
            _hover = default;
            _summary = _filter != null && !_filter.Contains(_selected.Host) ? "" : _describe(_selected);
            _readout.text = _summary;
            _interactive = true;
            _reproject = true;
            SetVerticesDirty();
        }

        internal void Suspend()
        {
            _interactive = false;
            _pointer = null;
            _hover = default;
            if (_readout != null) _readout.text = "";
            if (_legend != null) _legend.text = "";
        }

        internal void Release()
        {
            Suspend();
            _camera = null;
            _galaxy = null;
            _edits = null;
            _model = null;
            _filter = null;
            _tracks = null;
            _destinations = null;
            _captions.Clear();
            _selected = default;
            _layout.Clear();
            if (_leader != null) _leader.gameObject.SetActive(false);
            _reproject = false;
            _used = 0;
            HideLabelsFrom(0);
            if (this != null) SetVerticesDirty();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            _reproject = true;
        }

        private void Project()
        {
            if (_camera == null || !_reproject) return;
            Rect bounds = rectTransform.rect;
            if (bounds.width <= 0 || bounds.height <= 0) return;
            _reproject = false;
            if (_galaxy != null)
                _plot.Galaxy(_galaxy, _camera, bounds.width, bounds.height, _filter);
            else
                _plot.System(_model, _selected, _camera, bounds.width, bounds.height, _scope,
                    _au, _tracks, _destinations == null);
            _labelsDirty = true;
        }

        private void LateUpdate()
        {
            if (_camera == null) return;
            Project();
            if (_labelsDirty) ArrangeLabels();
            if (!_interactive || _pointer == null || _pointer.dragging) return;
            var hit = Hit(_pointer.position, _pointer.enterEventCamera, false);
            if (hit.Target.Equals(_hover)) return;
            _hover = hit.Target;
            _labelsDirty = true;
            _readout.text = hit.Count == 0 ? _summary :
                (_hover.Equals(_selected) ? "" : _zh ? "悬停 · " : "Hover · ") + _describe(_hover) + Overlap(hit);
        }

        private string Overlap(DesignerHit hit) => hit.Count <= 1 ? "" :
            (_zh ? $" · 重叠 {hit.Count}，重复点选切换" : $" · {hit.Count} overlap, click to cycle");

        internal void Fit()
        {
            if (!_interactive) return;
            _camera.Reset(_galaxy == null ? 0 : 0.42);
            RefreshGeometry();
        }

        internal void Focus()
        {
            if (!_interactive) return;
            Project();
            if (!_plot.TryMarker(_selected, false, out ChartPoint p)) return;
            _camera.Pan(-p.X, -p.Y);
            if (_camera.Zoom < 1.5) _camera.ZoomAt(default, 1.5 / _camera.Zoom);
            RefreshGeometry();
        }

        internal void Zoom(double factor)
        {
            if (!_interactive) return;
            _camera.ZoomAt(default, factor);
            RefreshGeometry();
        }

        private void RefreshGeometry()
        {
            _reproject = true;
            _hover = default;
            if (_interactive) _readout.text = _summary;
            Project();
            SetVerticesDirty();
        }

        private bool Local(Vector2 screen, Camera camera, out ChartPoint point)
        {
            point = default;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screen, camera, out var local))
                return false;
            var offset = local - rectTransform.rect.center;
            point = new ChartPoint(offset.x, offset.y);
            return true;
        }

        private DesignerHit Hit(Vector2 screen, Camera camera, bool cycle)
        {
            Project();
            if (_reproject || !Local(screen, camera, out var point)) return default;
            var hit = _plot.Pick(point, _selected, cycle, _destinations);
            // Explain a disabled parent on hover, but never obscure an eligible one.
            return !cycle && _destinations != null && hit.Count == 0 ? _plot.Pick(point, _selected, false) : hit;
        }

        public void OnPointerEnter(PointerEventData e) { if (_interactive) _pointer = e; }
        public void OnPointerExit(PointerEventData e)
        {
            _pointer = null;
            _hover = default;
            _labelsDirty = true;
            if (_interactive) _readout.text = _summary;
        }

        public void OnPointerClick(PointerEventData e)
        {
            if (!_interactive || e.button != PointerEventData.InputButton.Left || e.dragging) return;
            var hit = Hit(e.position, e.pressEventCamera, true);
            if (hit.Count > 0) _pick(hit, e.clickCount == 2 && hit.Count == 1);
        }

        public void OnBeginDrag(PointerEventData e)
        {
            e.eligibleForClick = false;
            _dragPan = e.button != PointerEventData.InputButton.Left ||
                Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        }

        public void OnDrag(PointerEventData e)
        {
            if (!_interactive || !Local(e.position, e.pressEventCamera, out var end) ||
                !Local(e.position - e.delta, e.pressEventCamera, out var begin)) return;
            double dx = end.X - begin.X, dy = end.Y - begin.Y;
            if (_dragPan) _camera.Pan(dx, dy);
            else
            {
                _camera.Yaw += (dx + (_galaxy == null ? dy * 0.4 : 0)) * 0.009;
                if (_galaxy != null) _camera.Tilt = Math.Max(-1.56, Math.Min(1.56, _camera.Tilt + dy * 0.009));
            }
            RefreshGeometry();
        }

        public void OnScroll(PointerEventData e)
        {
            if (!_interactive || !Local(e.position, e.enterEventCamera, out var point)) return;
            if (_plot.InsideInset(point)) { e.Use(); return; }
            _camera.ZoomAt(point, Math.Pow(1.18, Math.Max(-4, Math.Min(4, e.scrollDelta.y))));
            RefreshGeometry();
            e.Use();
        }

        private static Vector2 Vec(ChartPoint p) => new Vector2((float)p.X, (float)p.Y);
        private static Color StellarColor(int slot) => slot switch
        {
            0 => DesignerInk.Amber, 1 => DesignerInk.Text,
            2 => DesignerInk.Good, _ => DesignerInk.Rgb(0xea946f)
        };

        private bool Available(DesignerTarget target) => _destinations != null &&
            target.Kind == DesignerKind.Body && _destinations.Contains(target.Id);

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_camera == null) return;
            Project();
            if (_reproject) return;
            Rect rect = rectTransform.rect;
            var a = new DesignerArt(mesh, rect.center);
            var origin = Vec(_plot.Origin);
            a.Rect(Vector2.zero, rect.width, rect.height, DesignerInk.Sky);
            for (int i = 1; i < 104; i++)
            {
                float x = ((i * 137 % 211) / 211f - 0.5f) * rect.width;
                float y = ((i * i * 31 % 227) / 227f - 0.5f) * rect.height;
                a.Rect(new Vector2(x, y), 1.2f, 1.2f, DesignerArt.Alpha(DesignerInk.Secondary, 0.33f));
            }
            if (_galaxy != null)
            {
                DrawGalaxy(a, origin);
                return;
            }

            a.Line(new Vector2(-rect.width / 2, origin.y), new Vector2(rect.width / 2, origin.y), DesignerInk.Line);
            a.Line(new Vector2(origin.x, -rect.height / 2), new Vector2(origin.x, rect.height / 2), DesignerInk.Line);
            if (_plot.Scope != OrbitScope.Moons && _plot.UnitsPerAu > 0 && _tracks != null) DrawStars(a, origin);
            foreach (var ring in _plot.Rings)
                if (!ring.Local) DrawRing(a, ring);
            foreach (var marker in _plot.Markers)
                if (!marker.Local) DrawBody(a, marker);

            if (_plot.HasInset)
            {
                Vector2 box = Vec(_plot.InsetCenter);
                float side = (float)_plot.InsetRadius * 2;
                if (_plot.TryMarker(_selected, false, out var source))
                    a.Line(Vec(source), box, DesignerArt.Alpha(DesignerInk.Gold, 0.5f));
                a.Rect(box, side, side, DesignerInk.Edge);
                a.Rect(box, side - 2, side - 2, DesignerInk.Panel);
                foreach (var ring in _plot.Rings)
                    if (ring.Local) DrawRing(a, ring);
                foreach (var marker in _plot.Markers)
                    if (marker.Local) DrawBody(a, marker);
            }
            if (_plot.UnitsPerAu > 0)
            {
                var start = new Vector2(12 - rect.width / 2, rect.height / 2 - 15);
                a.Line(start, start + Vector2.right * 64, DesignerInk.Text, 1.5f);
                for (int i = 0; i <= 4; i++)
                {
                    Vector2 x = start + Vector2.right * (i * 16);
                    a.Line(x, x + Vector2.up * (i % 2 == 0 ? 6 : 3), DesignerInk.Text);
                }
            }
        }

        private void DrawGalaxy(DesignerArt a, Vector2 origin)
        {
            for (int i = 1; i <= 4; i++)
                a.Ring(origin, (float)(_plot.Extent * _camera.Zoom * i / 4), DesignerInk.Line, 1, 96, true);
            foreach (var m in _plot.Markers)
            {
                var host = _galaxy.Systems[m.Target.Host - 1];
                var color = host.StarType switch
                {
                    "BlackHole" => DesignerInk.Rgb(0xc5b2ab),
                    "WhiteDwarf" or "NeutronStar" => DesignerInk.Text,
                    _ => host.Spectrum switch
                    {
                        "M" or "K" => DesignerInk.Rgb(0xeb9360),
                        "G" or "F" => DesignerInk.Gold,
                        _ => DesignerInk.Text
                    }
                };
                float r = 3.6f + Mathf.Min(2.8f, Mathf.Sqrt(Mathf.Max(0, (float)host.Luminosity)));
                a.Star(Vec(m.Point), r, color);
            }
            foreach (var m in _plot.Markers)
            {
                Vector2 p = Vec(m.Point);
                if (m.Target.Host == 1) a.Ring(p, 12, DesignerInk.Gold, 1.6f, 28);
                if (_edits?.For(m.Target.Host) != null) a.Diamond(p + new Vector2(10, 10), 4.5f, DesignerInk.Good);
            }
            if (_plot.TryMarker(_selected, false, out var current)) a.Corners(Vec(current), 19, DesignerInk.Amber);
        }

        private void DrawRing(DesignerArt art, DesignerCircle ring)
        {
            bool selected = ring.Target.Equals(_selected) || ring.Target.Equals(_plot.Parent) && !ring.Local;
            art.Ring(Vec(ring.Center), (float)ring.Radius, selected ? DesignerInk.Track : DesignerInk.Orbit,
                selected ? 1.65f : 1, ring.Radius > 180 ? 144 : 72);
        }

        private void DrawBody(DesignerArt a, DesignerMarker m)
        {
            var center = Vec(m.Point);
            bool selected = m.Target.Equals(_selected);
            float r;
            if (m.Target.Kind == DesignerKind.Star)
            {
                r = _plot.UnitsPerAu > 0 && _model.MemberCount > 1 ? 6 : m.Target.Id == 0 ? 12 : 9;
                a.Star(center, r, StellarColor(m.Target.Id));
            }
            else
            {
                var row = _model.Find(m.Target);
                if (row == null) return;
                r = row.IsMoon ? 5.5f : row.Giant ? 11 : 8.5f;
                if (row.Birth) a.Ring(center, r + 4, DesignerInk.Gold, 1.6f, 28);
                if (!m.Local && _plot.Scope == OrbitScope.System && !row.IsMoon &&
                    _model.Result.MoonsOf(row.Result.Id) > 0)
                    a.Ring(center, 27, DesignerInk.Edge, 1, 48, true);
                a.Planet(center, r, row.Giant, row.IsMoon, row.Result.ThemeId);
                if (Available(m.Target)) a.Ring(center, r + 8, DesignerInk.Good, 2, 42, true);
                else if (m.Target.Equals(_plot.Parent) && !selected) a.Ring(center, r + 5, DesignerInk.Track, 1.8f, 28);
            }
            if (selected) a.Corners(center, r + 6, DesignerInk.Amber);
        }

        private void DrawStars(DesignerArt a, Vector2 origin)
        {
            float scale = (float)_plot.UnitsPerAu;
            if (_boundaries && _plot.Scope == OrbitScope.System)
            {
                if (_tracks.DysonAvailable)
                {
                    float first = (float)_tracks.MinimumDyson * scale, last = (float)_tracks.MaximumDyson * scale;
                    a.Ring(origin, (first + last) / 2, DesignerArt.Alpha(DesignerInk.Good, 0.17f), last - first);
                    a.Ring(origin, first, DesignerInk.Good);
                    a.Ring(origin, last, DesignerInk.Good);
                }
                if (DesignerProjection.Positive(_tracks.Critical))
                    a.Ring(origin, (float)_tracks.Critical * scale, DesignerInk.Danger, 1.3f, 96, true);
            }
            for (int i = 0; i < _tracks.Paths.Length; i++)
            {
                var path = _tracks.Paths[i];
                var color = DesignerArt.Alpha(StellarColor(i), 0.65f);
                Vector2 start = origin + Vec(path[0].Rotate(_camera.Yaw)) * scale;
                if (_boundaries && _tracks.Rooms != null && i < _tracks.Rooms.Length &&
                    DesignerProjection.Positive(_tracks.Rooms[i]))
                    a.Ring(start, (float)_tracks.Rooms[i] * scale, color, 1, 72, true);
                Vector2 previous = start;
                for (int j = 1; j < path.Length; j++)
                {
                    var point = origin + Vec(path[j].Rotate(_camera.Yaw)) * scale;
                    a.Line(previous, point, color);
                    previous = point;
                }
            }
        }

        private bool _labelsDirty;

        // Reposition a bounded pool outside OnPopulateMesh. Layout changes in
        // the canvas rebuild callback would re-enter uGUI's rebuild registry.
        private void ArrangeLabels()
        {
            _labelsDirty = false;
            _used = 0;
            Rect area = rectTransform.rect;
            _layout.Arrange(_plot, _model, _selected, _hover, _captions, _destinations, area.width, area.height);
            UpdateLeader();
            foreach (var label in _layout.Labels) PlaceLabel(label.Target, label.Text, label.Bounds);
            HideLabelsFrom(_used);
            if (!_interactive) return;
            string legend;
            if (_galaxy != null)
                legend = _zh ? "金环 出生系   ◆ 已编辑   四角框 选中" : "Ring · home   ◆ edited   Brackets · selected";
            else if (_plot.UnitsPerAu > 0)
            {
                double distance = 64 / _plot.UnitsPerAu;
                string origin = _plot.Scope == OrbitScope.Moons ? (_zh ? "距母体" : "from parent") :
                    _model.MemberCount > 1 ? (_zh ? "距重心" : "from center of mass") : (_zh ? "距恒星" : "from star");
                legend = $"{origin} · " + (_zh ? "标尺 " : "Scale bar ") + $"{distance:0.####} AU";
            }
            else if (_au)
                legend = _zh ? "缺少轨道距离 · 暂用结构示意" : "Distances unavailable · showing schematic";
            else legend = _zh ? "结构示意 · 图标放大，位置仅示意" : "Schematic · enlarged markers, illustrative positions";
            if (_plot.HasInset) legend += _zh ? " · 卫星局部图独立比例" : " · Moon inset uses its own scale";
            _legend.text = legend;
        }

        private void UpdateLeader()
        {
            if (!_layout.Leader.HasValue)
            {
                if (_leader != null) _leader.gameObject.SetActive(false);
                return;
            }
            if (_leader == null)
            {
                _leader = SetupControls.Node(transform, "Selected marker connector");
                _leader.SetAsFirstSibling();
                SetupControls.Background(_leader, DesignerInk.Amber).raycastTarget = false;
            }
            var (from, to) = _layout.Leader.Value;
            var delta = Vec(to) - Vec(from);
            _leader.sizeDelta = new Vector2(delta.magnitude, 1.25f);
            _leader.anchoredPosition = (Vec(from) + Vec(to)) * 0.5f;
            _leader.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);
            _leader.gameObject.SetActive(true);
        }

        private void HideLabelsFrom(int first)
        {
            // The native panel can tear down its children before releasing the chart.
            for (int i = _labels.Count - 1; i >= first; i--)
            {
                RectTransform plate = _labels[i].Plate;
                if (plate == null) _labels.RemoveAt(i);
                else plate.gameObject.SetActive(false);
            }
        }

        private void PlaceLabel(DesignerTarget target, string caption, DesignerLabelLayout.Box box)
        {
            if (_used == _labels.Count) _labels.Add(default);
            var (rect, item) = _labels[_used];
            if (rect == null)
            {
                rect = SetupControls.Node(transform, "Chart caption");
                SetupControls.Background(rect, DesignerArt.Alpha(DesignerInk.Sky, 0.91f)).raycastTarget = false;
                item = null;
            }
            if (item == null || item.rectTransform == null || item.rectTransform.parent != rect)
            {
                item = _ui.Label(rect, "", 14, DesignerInk.Text, TextAnchor.MiddleCenter);
                SetupControls.Fill(item.rectTransform, 2, 0, 2, 0);
                item.resizeTextForBestFit = true;
                item.resizeTextMinSize = 12;
                item.resizeTextMaxSize = 14;
                _labels[_used] = (rect, item);
            }
            _used++;
            rect.sizeDelta = new Vector2((float)box.Width, (float)box.Height);
            rect.anchoredPosition = new Vector2((float)box.X, (float)box.Y);
            item.text = caption;
            item.color = target.Equals(_selected) ? DesignerInk.Amber : target.Equals(_hover) ? DesignerInk.Gold :
                Available(target) ? DesignerInk.Good : DesignerInk.Text;
            rect.gameObject.SetActive(true);
        }
    }
}
