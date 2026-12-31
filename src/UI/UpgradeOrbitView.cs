using System;
using System.Collections.Generic;
using TitanWorlds.Migration;
using TitanWorlds.Models;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TitanWorlds.UI
{
    // Schematic, not physical AU. The diagram and hit test share one projection.
    internal static class OrbitProjection
    {
        internal readonly struct Dot
        {
            internal readonly int Key;
            internal readonly float X, Y, Orbit;
            internal readonly bool Gas;
            internal Dot(DesignBody body, float orbit, double a)
            {
                Key = body.Key; Gas = body.Giant; Orbit = orbit;
                X = (float)(Math.Cos(a) * orbit);
                Y = (float)(Math.Sin(a) * orbit);
            }
        }

        internal static List<Dot> Project(PlanetTree tree, int selected)
        {
            var focus = tree.Find(selected);
            if (focus == null) throw new ArgumentException("Missing selection.");
            var group = tree.Children(focus.Parent);
            var result = new List<Dot>();
            if (focus.Parent != 0) result.Add(new Dot(tree.Find(focus.Parent), 0, 0));
            for (int i = 0; i < group.Count; i++)
                result.Add(new Dot(group[i], .15f + .85f * (i + 1) / group.Count, .68 + i * 2.399963229728653));
            return result;
        }

    }

    internal sealed class UpgradeOrbitView : MaskableGraphic, IPointerClickHandler
    {
        private readonly List<OrbitProjection.Dot> dots = new List<OrbitProjection.Dot>();
        private readonly List<RectTransform> labels = new List<RectTransform>();
        private Action<int> pick;
        private int selected;
        private bool local;
        private float Scale => Mathf.Max(1f, Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) * .5f - 30);

        internal void Bind(SetupControls ui, PlanetTree tree, int key, Action<int> onPick)
        {
            pick = onPick;
            selected = key;
            local = tree.Find(key).Parent != 0;
            dots.AddRange(OrbitProjection.Project(tree, key));
            foreach (var dot in dots)
            {
                bool active = dot.Key == selected;
                var label = ui.Label(rectTransform, UpgradeEditor.Address(tree, dot.Key), active ? 16 : 14,
                    active ? DspTheme.Cyan : DspTheme.Ink);
                label.alignment = TextAnchor.MiddleCenter;
                label.rectTransform.anchorMin = label.rectTransform.anchorMax = new Vector2(.5f, .5f);
                label.rectTransform.sizeDelta = new Vector2(86, 24);
                labels.Add(label.rectTransform);
            }
            raycastTarget = true;
            SetVerticesDirty();
            PlaceLabels();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            PlaceLabels();
        }

        private void PlaceLabels()
        {
            if (labels == null || labels.Count == 0) return;
            float r = Scale;
            for (int i = 0; i < labels.Count; i++)
            {
                var dot = dots[i];
                labels[i].anchoredPosition = new Vector2(dot.X * r, dot.Y * r - 21);
                labels[i].gameObject.SetActive(dot.Key == selected || dots.Count <= 8 || r > 240);
            }
        }

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || e.dragging ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position, e.pressEventCamera, out var point)) return;
            var offset = point - rectTransform.rect.center;
            int best = 0;
            float nearest = 18 * 18;
            foreach (var dot in dots)
            {
                var d = (offset - new Vector2(dot.X, dot.Y) * Scale).sqrMagnitude;
                if (d <= nearest) { best = dot.Key; nearest = d; }
            }
            if (best > 0) pick(best);
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var center = rectTransform.rect.center;
            float scale = Scale;
            if (!local)
            {
                UpgradeStarMap.Ring(mesh, center, 23, 23, new Color(1f, .72f, .38f, .12f), 40);
                UpgradeStarMap.Ring(mesh, center, 11, 11, DspTheme.Amber, 40);
            }
            foreach (var dot in dots)
                if (dot.Orbit > 0)
                    UpgradeStarMap.Ring(mesh, center, scale * dot.Orbit, dot.Key == selected ? 1.8f : 1,
                        dot.Key == selected ? DspTheme.Cyan : new Color(.25f, .47f, .61f, .58f), 120);
            foreach (var dot in dots)
            {
                var position = center + new Vector2(dot.X, dot.Y) * scale;
                float r = dot.Gas ? 10 : 7;
                UpgradeStarMap.Ring(mesh, position, r + 4, r + 4, DspTheme.WindowFill, 32);
                UpgradeStarMap.Ring(mesh, position, r, r, dot.Gas ? new Color(.67f, .65f, 1) : DspTheme.Success, 32);
                if (dot.Key == selected) UpgradeStarMap.Ring(mesh, position, 15, 2, DspTheme.Cyan, 32);
            }
        }
    }
}
