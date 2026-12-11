using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.GameIntegration
{
    /// <summary>Present a tagged virtual anchor without changing native targets, colliders or route IDs.</summary>
    internal static class VirtualAnchorPresentation
    {
        private const string AnchorNameEn = "Rogue system";
        private const string AnchorNameZh = "流浪系统";
        private const string AnchorLabelEn = "Rogue system · virtual anchor";
        private const string AnchorLabelZh = "流浪系统 · 虚拟锚点";
        private const string AnchorTypeEn = "Stationary virtual anchor";
        private const string AnchorTypeZh = "静止虚拟锚点";
        private const string StartingWorldAnchorEn = "Starting world\nRogue system · virtual anchor";
        private const string StartingWorldAnchorZh = "即将登陆\n流浪系统 · 虚拟锚点";
        private const string RogueSuffixEn = " · Rogue system";
        private const string RogueSuffixZh = " · 流浪系统";

        private static readonly Color AnchorColor = new Color(0.60f, 0.79f, 0.87f, 0.94f);
        private static readonly FieldInfo VirtualNodes = AccessTools.Field(typeof(UIVirtualStarmap), "starPool");
        private static readonly ConditionalWeakTable<Renderer, RendererState> RendererStates = new ConditionalWeakTable<Renderer, RendererState>();
        private static readonly ConditionalWeakTable<StarSimulator, WorldState> WorldStates = new ConditionalWeakTable<StarSimulator, WorldState>();
        private static readonly ConditionalWeakTable<object, Diamond> Markers = new ConditionalWeakTable<object, Diamond>();
        private static readonly ConditionalWeakTable<UIVirtualStarmap, PreviewMapState> PreviewMaps = new ConditionalWeakTable<UIVirtualStarmap, PreviewMapState>();
        private static readonly ConditionalWeakTable<UIStarDetail, DetailState> Details = new ConditionalWeakTable<UIStarDetail, DetailState>();
        private static readonly ConditionalWeakTable<Text, LabelState> Labels = new ConditionalWeakTable<Text, LabelState>();
        private static readonly ConditionalWeakTable<UIVirtualStarmap.StarNode, PreviewLabelState> PreviewLabels = new ConditionalWeakTable<UIVirtualStarmap.StarNode, PreviewLabelState>();
        private static readonly ConditionalWeakTable<UISpaceGuideEntry, GuideState> GuideEntries = new ConditionalWeakTable<UISpaceGuideEntry, GuideState>();
        private static readonly List<WeakReference<IRestore>> Restores = new List<WeakReference<IRestore>>();

        private interface IRestore { void Restore(); }

        private sealed class RendererState : IRestore
        {
            internal Renderer Renderer;
            private bool _hidden, _enabled;
            internal void Hide(bool hidden)
            {
                if (Renderer == null) return;
                if (hidden)
                {
                    if (!_hidden) _enabled = Renderer.enabled;
                    _hidden = true;
                    if (Renderer.enabled) Renderer.enabled = false;
                }
                else Restore();
            }
            public void Restore()
            {
                if (_hidden && Renderer != null) Renderer.enabled = _enabled;
                _hidden = false;
            }
        }

        private sealed class WorldState : IRestore
        {
            internal StarSimulator Simulator;
            internal RendererState[] Renderers;
            private bool _hidden, _flareEnabled;
            internal void Apply(bool hidden)
            {
                foreach (RendererState renderer in Renderers) renderer?.Hide(hidden);
                if (Simulator == null || Simulator.sunFlare == null) return;
                if (hidden)
                {
                    if (!_hidden) _flareEnabled = Simulator.sunFlare.enabled;
                    _hidden = true;
                    if (Simulator.sunFlare.enabled) Simulator.sunFlare.enabled = false;
                }
                else Restore();
            }
            public void Restore()
            {
                if (_hidden && Simulator != null && Simulator.sunFlare != null) Simulator.sunFlare.enabled = _flareEnabled;
                _hidden = false;
                foreach (RendererState renderer in Renderers) renderer?.Hide(false);
            }
        }

        private sealed class Diamond : IRestore
        {
            internal RectTransform Rect;
            public void Restore() { if (Rect != null) UnityEngine.Object.Destroy(Rect.gameObject); }
        }

        private sealed class PreviewMapState
        {
            internal List<UIVirtualStarmap.StarNode> Nodes;
        }

        private sealed class LabelState : IRestore
        {
            internal Text Label;
            private string _nativeText, _applied;
            private Vector2 _nativeSize;

            internal void Set(string label, bool resize)
            {
                if (Label.text == label) return;
                if (_applied == null || Label.text != _applied)
                {
                    _nativeText = Label.text;
                    _nativeSize = Label.rectTransform.sizeDelta;
                }
                _applied = label;
                Label.text = label;
                if (resize) Label.rectTransform.sizeDelta = new Vector2(Label.preferredWidth, Label.rectTransform.sizeDelta.y);
            }

            public void Restore()
            {
                if (_applied != null && Label != null && Label.text == _applied)
                {
                    Label.text = _nativeText;
                    Label.rectTransform.sizeDelta = _nativeSize;
                }
                _applied = null;
            }
        }

        private sealed class PreviewLabelState : IRestore
        {
            internal UIVirtualStarmap.StarNode Node;
            private string _nativeText, _applied;

            internal void Set(string label)
            {
                if (_applied == null || Node.textContent != _applied) _nativeText = Node.textContent;
                Node.textContent = _applied = label;
            }

            public void Restore()
            {
                if (_applied != null && Node.textContent == _applied) Node.textContent = _nativeText;
                _applied = null;
                RestoreLabel(Node.nameText);
            }
        }

        private sealed class GuideState : IRestore
        {
            internal UISpaceGuideEntry Entry;
            private string _applied;
            private Sprite _nativeIcon;
            private Vector2 _pin, _indicator;
            private bool _replacedIcon;

            internal void Set(string label, bool circle)
            {
                if (Entry.nameText.text != label)
                {
                    if (_applied == null || Entry.nameText.text != _applied)
                    {
                        _pin = Entry.pinRectTrans.anchoredPosition;
                        _indicator = Entry.indicatorRectTrans.anchoredPosition;
                    }
                    _applied = label;
                    LabelState text = SetLabel(Entry.nameText, label, resize: false);
                    float width = text.Label.preferredWidth;
                    // Match the native layout of the pin and target buttons.
                    text.Label.rectTransform.sizeDelta = new Vector2(width + 42, 80);
                    Entry.pinRectTrans.anchoredPosition = new Vector2(width * 0.4f + 40, 0);
                    Entry.indicatorRectTrans.anchoredPosition = new Vector2(width * 0.4f + 60, 0);
                }
                if (circle && Entry.markIcon.sprite != Entry.circleSprite)
                {
                    _nativeIcon = Entry.markIcon.sprite;
                    _replacedIcon = true;
                    Entry.markIcon.sprite = Entry.circleSprite;
                }
            }

            public void Restore()
            {
                if (Entry == null) return;
                if (_applied != null && Entry.nameText != null && Entry.nameText.text == _applied)
                {
                    Entry.pinRectTrans.anchoredPosition = _pin;
                    Entry.indicatorRectTrans.anchoredPosition = _indicator;
                }
                RestoreLabel(Entry.nameText);
                if (_replacedIcon && Entry.markIcon != null && Entry.markIcon.sprite == Entry.circleSprite)
                    Entry.markIcon.sprite = _nativeIcon;
                _applied = null;
                _replacedIcon = false;
            }
        }

        private sealed class DetailState : IRestore
        {
            internal UIStarDetail Detail;
            internal bool Applied, Interactable;
            private string _name, _type;
            private string[] _values;
            private Text[] _targets;
            private Image _icon;
            private bool _iconEnabled;
            private Diamond _iconMarker;
            private Text[] Values => _targets ?? (_targets = new[] { Detail.massValueText, Detail.spectrValueText, Detail.radiusValueText,
                Detail.luminoValueText, Detail.temperatureValueText, Detail.ageValueText });

            internal void Apply()
            {
                if (!Applied)
                {
                    Interactable = Detail.nameInput.interactable;
                    _name = Detail.nameInput.text;
                    _type = Detail.typeText.text;
                    // Exact native star-detail prefab: a direct child named icon,
                    // separate from resource icons and the native route controls.
                    _icon = Detail.rectTrans.Find("icon")?.GetComponent<Image>();
                    if (_icon != null) _iconEnabled = _icon.enabled;
                    Text[] values = Values;
                    _values = new string[values.Length];
                    for (int i = 0; i < values.Length; i++) _values[i] = values[i].text;
                }
                Applied = true;
                Detail.nameInput.interactable = false;
                Detail.nameInput.text = AnchorName();
                Detail.typeText.text = AnchorType();
                foreach (Text value in Values) value.text = "—";
                if (_icon != null)
                {
                    _icon.enabled = false;
                    _iconMarker = GetMarker(this, Detail.typeText);
                    RectTransform icon = _icon.rectTransform;
                    _iconMarker.Rect.anchorMin = icon.anchorMin;
                    _iconMarker.Rect.anchorMax = icon.anchorMax;
                    _iconMarker.Rect.anchoredPosition = icon.anchoredPosition +
                        Vector2.Scale(new Vector2(0.5f, 0.5f) - icon.pivot, icon.rect.size);
                    _iconMarker.Rect.localScale = Vector3.one * 1.25f;
                    _iconMarker.Rect.gameObject.SetActive(true);
                }
            }

            internal void Leave()
            {
                // The original OnStarDataSet has already populated the newly
                // selected ordinary star. Restore only our input restriction.
                if (Applied && Detail != null) Detail.nameInput.interactable = Interactable;
                RestoreIcon();
                Applied = false;
            }

            public void Restore()
            {
                if (Applied && Detail != null)
                {
                    Detail.nameInput.interactable = Interactable;
                    Detail.nameInput.text = _name;
                    Detail.typeText.text = _type;
                    Text[] values = Values;
                    for (int i = 0; i < values.Length; i++) values[i].text = _values[i];
                }
                RestoreIcon();
                Applied = false;
            }

            private void RestoreIcon()
            {
                if (Applied && _icon != null) _icon.enabled = _iconEnabled;
                if (_iconMarker?.Rect != null) _iconMarker.Rect.gameObject.SetActive(false);
            }
        }

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(VirtualAnchorPresentation);
            PatchHelpers.Postfix(harmony, typeof(StarSimulator), nameof(StarSimulator.SetStarData), patch, nameof(RefreshWorldStar));
            PatchHelpers.Postfix(harmony, typeof(StarSimulator), nameof(StarSimulator.UpdateUniversalPosition), patch, nameof(RefreshWorldStar));
            PatchHelpers.Postfix(harmony, typeof(StarSimulator), "LateUpdate", patch, nameof(RefreshWorldStar));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapStarObject), "_OnLateUpdate", patch, nameof(RefreshMapObject));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapStar), "_OnLateUpdate", patch, nameof(RefreshMapLabel));
            PatchHelpers.Postfix(harmony, typeof(UIStarmapStar), "_OnClose", patch, nameof(CloseMapLabel));
            PatchHelpers.Postfix(harmony, typeof(UIVirtualStarmap), nameof(UIVirtualStarmap.OnGalaxyDataReset), patch, nameof(ResetPreviewMap));
            PatchHelpers.Postfix(harmony, typeof(UIVirtualStarmap), "_OnLateUpdate", patch, nameof(RefreshPreviewMap));
            PatchHelpers.Postfix(harmony, typeof(UISpaceGuideEntry), nameof(UISpaceGuideEntry.OnObjectChange), patch, nameof(RefreshGuide));
            PatchHelpers.Postfix(harmony, typeof(UISpaceGuideEntry), "_OnLateUpdate", patch, nameof(RefreshGuide));
            PatchHelpers.Postfix(harmony, typeof(UIStarDetail), "OnStarDataSet", patch, nameof(RefreshDetail));
            PatchHelpers.Postfix(harmony, typeof(UIStarDetail), nameof(UIStarDetail.RefreshDynamicProperties), patch, nameof(RefreshDetail));
            var labelTranspiler = PatchHelpers.Hook(patch, nameof(AnchorCursorLabels));
            foreach (string method in new[] { "UpdateCursorView", "SandboxRightClickFastTravelLogic" })
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), method), transpiler: labelTranspiler);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UISailIndicator), nameof(UISailIndicator.DetermineVisible)),
                transpiler: labelTranspiler);
            PatchHelpers.Postfix(harmony, typeof(UIPlanetGlobe), "_OnUpdate", patch, nameof(RefreshGlobeLabel));
            PatchHelpers.Postfix(harmony, typeof(UIPlanetGlobe), "OnAstroNameChange", patch, nameof(RefreshGlobeLabel));
            return 17;
        }

        private static IEnumerable<CodeInstruction> AnchorCursorLabels(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            MethodInfo name = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.displayName));
            MethodInfo type = PatchHelpers.DeclaredGetter(typeof(StarData), nameof(StarData.typeString));
            MethodInfo anchorName = PatchHelpers.DeclaredMethod(typeof(VirtualAnchorPresentation), nameof(DisplayStarName));
            MethodInfo anchorType = PatchHelpers.DeclaredMethod(typeof(VirtualAnchorPresentation), nameof(DisplayStarType));
            int names = 0, types = 0;
            var result = new List<CodeInstruction>(instructions);
            foreach (CodeInstruction instruction in result)
            {
                if (instruction.Calls(name))
                {
                    // Same stack shape as the getter: StarData -> string. All
                    // native target priority, range, ETA and buttons remain native.
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = anchorName;
                    names++;
                }
                else if (instruction.Calls(type))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = anchorType;
                    types++;
                }
            }
            bool cursor = __originalMethod.Name == "UpdateCursorView";
            if (names != (cursor ? 3 : 1) || types != (cursor ? 1 : 0))
                throw new InvalidOperationException("The verified navigation text getters changed in " + __originalMethod.Name +
                    ": names=" + names + ", types=" + types + ".");
            return result;
        }

        private static string DisplayStarName(StarData star) => VirtualAnchorRuntime.IsAnchor(star)
            ? AnchorName() : star.displayName;

        private static string DisplayStarType(StarData star) => VirtualAnchorRuntime.IsAnchor(star)
            ? AnchorType() : star.typeString;

        private static T Track<T>(T item) where T : class, IRestore
        {
            if (Restores.Count > 256) Restores.RemoveAll(reference => !reference.TryGetTarget(out _));
            Restores.Add(new WeakReference<IRestore>(item));
            return item;
        }

        private static RendererState GetOrCreateRendererState(Renderer renderer)
        {
            if (renderer == null) return null;
            if (!RendererStates.TryGetValue(renderer, out RendererState state))
            {
                state = Track(new RendererState { Renderer = renderer });
                RendererStates.Add(renderer, state);
            }
            return state;
        }

        private static void HideRenderer(Renderer renderer, bool hidden)
        {
            if (renderer == null || (!hidden && Restores.Count == 0)) return;
            if (!RendererStates.TryGetValue(renderer, out RendererState state))
            {
                if (!hidden) return;
                state = Track(new RendererState { Renderer = renderer });
                RendererStates.Add(renderer, state);
            }
            state.Hide(hidden);
        }

        private static void HideMarker(object owner)
        {
            if (Markers.TryGetValue(owner, out Diamond marker) && marker.Rect != null && marker.Rect.gameObject.activeSelf)
                marker.Rect.gameObject.SetActive(false);
        }

        private static void RefreshWorldStar(StarSimulator __instance)
        {
            bool anchor = VirtualAnchorRuntime.IsAnchor(__instance.starData);
            if (!anchor && Restores.Count == 0) return;
            if (!WorldStates.TryGetValue(__instance, out WorldState state))
            {
                if (!anchor) return;
                Renderer[] renderers = __instance.GetComponentsInChildren<Renderer>(true);
                var rendererStates = new RendererState[renderers.Length];
                for (int i = 0; i < renderers.Length; i++)
                    rendererStates[i] = GetOrCreateRendererState(renderers[i]);
                state = Track(new WorldState { Simulator = __instance, Renderers = rendererStates });
                WorldStates.Add(__instance, state);
            }
            state.Apply(anchor);
        }

        private static void RefreshMapObject(UIStarmapStarObject __instance)
        {
            bool anchor = VirtualAnchorRuntime.IsAnchor(__instance.star);
            if (!anchor && Restores.Count == 0) return;
            HideRenderer(__instance.spotObj, anchor);
            HideRenderer(__instance.massObj, anchor);
            HideRenderer(__instance.blackObj, anchor);
        }

        private static void RefreshMapLabel(UIStarmapStar __instance)
        {
            bool anchor = VirtualAnchorRuntime.IsAnchor(__instance.star);
            if (!anchor)
            {
                if (Restores.Count > 0) HideMarker(__instance);
                RestoreLabel(__instance.nameText);
                return;
            }
            SetLabel(__instance.nameText, AnchorLabel());
            Diamond marker = GetMarker(__instance, __instance.nameText);
            marker.Rect.anchoredPosition = __instance.projectedCoord;
            bool visible = __instance.projected && __instance.gameObject.activeInHierarchy;
            if (marker.Rect.gameObject.activeSelf != visible) marker.Rect.gameObject.SetActive(visible);
        }

        private static void CloseMapLabel(UIStarmapStar __instance)
        {
            if (Restores.Count > 0) HideMarker(__instance);
            RestoreLabel(__instance.nameText);
        }

        private static Diamond GetMarker(object owner, Text reference)
        {
            if (Markers.TryGetValue(owner, out Diamond marker) && marker.Rect != null) return marker;
            Markers.Remove(owner);
            var root = new GameObject("Titan Worlds virtual-anchor diamond", typeof(RectTransform));
            var rect = (RectTransform)root.transform;
            rect.SetParent(reference.transform.parent, false);
            rect.anchorMin = reference.rectTransform.anchorMin;
            rect.anchorMax = reference.rectTransform.anchorMax;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(12, 12);
            rect.localRotation = Quaternion.Euler(0, 0, 45);
            for (int i = 0; i < 4; i++)
            {
                var edge = new GameObject("Outline", typeof(RectTransform), typeof(Image));
                var line = (RectTransform)edge.transform;
                line.SetParent(rect, false);
                bool horizontal = i < 2;
                line.sizeDelta = horizontal ? new Vector2(12, 2) : new Vector2(2, 12);
                line.anchoredPosition = horizontal ? new Vector2(0, i == 0 ? -6 : 6) : new Vector2(i == 2 ? -6 : 6, 0);
                Image graphic = edge.GetComponent<Image>();
                graphic.color = AnchorColor;
                graphic.raycastTarget = false;
            }
            marker = Track(new Diamond { Rect = rect });
            Markers.Add(owner, marker);
            return marker;
        }

        private static void ResetPreviewMap(UIVirtualStarmap __instance)
        {
            PreviewMaps.Remove(__instance);
            PreviewMaps.Add(__instance, new PreviewMapState { Nodes = (List<UIVirtualStarmap.StarNode>)VirtualNodes.GetValue(__instance) });
            RefreshPreviewMap(__instance);
        }

        private static void RefreshPreviewMap(UIVirtualStarmap __instance)
        {
            if (!PreviewMaps.TryGetValue(__instance, out PreviewMapState map) || map.Nodes == null) return;
            bool anchor = map.Nodes.Count > 0 && map.Nodes[0].active && VirtualAnchorRuntime.IsAnchor(map.Nodes[0].starData);
            HideRenderer(__instance.starPointBirth, anchor);
            bool selectionAtAnchor = anchor && __instance.starPointSelection.gameObject.activeInHierarchy &&
                (__instance.starPointSelection.transform.localPosition - (Vector3)map.Nodes[0].starData.position).sqrMagnitude < 1e-8f;
            HideRenderer(__instance.starPointSelection, selectionAtAnchor);
            foreach (UIVirtualStarmap.StarNode node in map.Nodes)
            {
                bool isAnchor = node.active && VirtualAnchorRuntime.IsAnchor(node.starData);
                HideRenderer(node.pointRenderer, isAnchor);
                if (!isAnchor)
                {
                    if (Restores.Count > 0) HideMarker(node);
                    if (PreviewLabels.TryGetValue(node, out PreviewLabelState oldLabel)) oldLabel.Restore();
                    continue;
                }
                PreviewLabelState label = PreviewLabels.GetValue(node, owner => Track(new PreviewLabelState { Node = owner }));
                label.Set(Localization.CurrentLanguageLCID == 2052 ? StartingWorldAnchorZh : StartingWorldAnchorEn);
                SetLabel(node.nameText, node.textContent);
                Diamond marker = GetMarker(node, node.nameText);
                marker.Rect.anchoredPosition = node.nameText.rectTransform.anchoredPosition - new Vector2(18, 6);
                bool visible = __instance.gameObject.activeInHierarchy && node.nameText.gameObject.activeInHierarchy;
                if (marker.Rect.gameObject.activeSelf != visible) marker.Rect.gameObject.SetActive(visible);
            }
        }

        private static void RefreshGuide(UISpaceGuideEntry __instance)
        {
            if (__instance.guideType == ESpaceGuideType.Star &&
                VirtualAnchorRuntime.IsAnchor(__instance.parent.galaxy?.StarById(__instance.objId)))
            {
                GuideLabel(__instance, AnchorLabel(), circle: true);
                return;
            }
            else if (__instance.guideType == ESpaceGuideType.Planet)
            {
                PlanetData planet = __instance.parent.galaxy?.PlanetById(__instance.objId);
                if (planet != null && VirtualAnchorRuntime.IsAnchor(planet.star))
                {
                    string displayName = planet.displayName ?? "";
                    if (__instance.radius > 0)
                    {
                        GuideLabel(__instance, displayName);
                        return;
                    }
                    string suffix = Localization.CurrentLanguageLCID == 2052 ? RogueSuffixZh : RogueSuffixEn;
                    string current = __instance.nameText.text;
                    if (current != null && current.Length == displayName.Length + suffix.Length &&
                        current.StartsWith(displayName, StringComparison.Ordinal) &&
                        current.EndsWith(suffix, StringComparison.Ordinal))
                        return;
                    GuideLabel(__instance, displayName + suffix);
                    return;
                }
            }
            if (GuideEntries.TryGetValue(__instance, out GuideState oldEntry)) oldEntry.Restore();
        }

        private static void GuideLabel(UISpaceGuideEntry entry, string label, bool circle = false)
        {
            GuideEntries.GetValue(entry, owner => Track(new GuideState { Entry = owner })).Set(label, circle);
        }

        private static void RefreshDetail(UIStarDetail __instance)
        {
            bool anchor = VirtualAnchorRuntime.IsAnchor(__instance.star);
            if (!anchor && Restores.Count == 0) return;
            if (!Details.TryGetValue(__instance, out DetailState detail))
            {
                if (!anchor) return;
                detail = Track(new DetailState { Detail = __instance });
                Details.Add(__instance, detail);
            }
            if (anchor) detail.Apply();
            else detail.Leave();
        }

        private static void RefreshGlobeLabel(UIPlanetGlobe __instance)
        {
            if (__instance.nameInput == null || __instance.nameInput.isFocused || __instance.nameInputTruncateText == null) return;
            if (GameMain.localPlanet != null || !VirtualAnchorRuntime.IsAnchor(GameMain.localStar))
            {
                RestoreLabel(__instance.nameInputTruncateText);
                return;
            }
            // Native textComponent remains the editable persisted name. Only its
            // unfocused, truncated HUD label identifies the virtual-anchor system.
            SetLabel(__instance.nameInputTruncateText, AnchorName(), resize: false);
        }

        private static LabelState SetLabel(Text text, string label, bool resize = true)
        {
            LabelState state = Labels.GetValue(text, owner => Track(new LabelState { Label = owner }));
            state.Set(label, resize);
            return state;
        }

        private static void RestoreLabel(Text text)
        {
            if (text != null && Labels.TryGetValue(text, out LabelState state)) state.Restore();
        }

        internal static string AnchorName() => Localization.CurrentLanguageLCID == 2052 ? AnchorNameZh : AnchorNameEn;
        private static string AnchorLabel() => Localization.CurrentLanguageLCID == 2052 ? AnchorLabelZh : AnchorLabelEn;
        internal static string AnchorType() => Localization.CurrentLanguageLCID == 2052 ? AnchorTypeZh : AnchorTypeEn;

        internal static void DisposeAll()
        {
            foreach (WeakReference<IRestore> reference in Restores)
            {
                if (!reference.TryGetTarget(out IRestore value)) continue;
                try { value.Restore(); }
                catch (Exception error)
                {
                    TitanWorlds.Plugin.TitanWorldsPlugin.SafeLogWarning("TW_ANCHOR_PRESENTATION_RESTORE_FAILED " + error.Message);
                }
            }
            Restores.Clear();
            RendererStates.Clear();
            WorldStates.Clear();
            Markers.Clear();
            PreviewMaps.Clear();
            Details.Clear();
            Labels.Clear();
            PreviewLabels.Clear();
            GuideEntries.Clear();
        }
    }
}
