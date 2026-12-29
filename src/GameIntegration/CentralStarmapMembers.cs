using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Draws the central members in the native starmap. The whole group remains
    /// one native star entry for labels, markers, routes and navigation, while
    /// individual unmerged members can be hovered, selected, framed and inspected.
    /// </summary>
    internal static class CentralStarmapMembers
    {
        private const double MapScale = 0.00025;
        // The native glow quad is 3.7 body diameters wide. The group collapses into
        // one star when its outermost member sits inside the host's inner glow.
        internal const double MergeRatio = 3.0;
        internal const double SplitRatio = 3.6;
        // Focusing on the group frames its whole physics extent.
        internal const double FocusNear = 2.0;
        internal const double FocusFar = 3.5;
        // Native sandbox arrival keeps physicsRadius + 500 from the star.
        internal const double ArrivalClearance = 500.0;
        private const float HoverPixels = 600f;

        private readonly struct HitTarget
        {
            internal readonly MapMembers Map;
            internal readonly int MemberIndex;

            internal HitTarget(MapMembers map, int memberIndex)
            {
                Map = map;
                MemberIndex = memberIndex;
            }
        }

        private sealed class SelectionState
        {
            internal CentralMultiStarSystem HoverSystem;
            internal int HoverMember = -1;
            internal CentralMultiStarSystem FocusSystem;
            internal int FocusMember = -1;
            internal CentralMultiStarSystem ViewSystem;
            internal int ViewMember = -1;
            internal CentralMultiStarSystem PendingViewSystem;
            internal int PendingViewMember = -1;
            internal UIStarmapStar LastCursorStar;
            internal int LastCursorMember = -1;
        }

        private struct CursorSwap
        {
            internal bool Active;
            internal UIStarmapStar Target;
            internal bool OrigProjected;
            internal Vector2 OrigCoord;
            internal MapMembers Map;
            internal int MemberIndex;
            internal bool IsFocused;
        }

        private static readonly Dictionary<UIStarmapStar, MapMembers> Hosts = new Dictionary<UIStarmapStar, MapMembers>();
        private static readonly Dictionary<UIStarmapStarObject, MapMembers> Primaries = new Dictionary<UIStarmapStarObject, MapMembers>();
        private static readonly Dictionary<GameObject, HitTarget> HitTargets = new Dictionary<GameObject, HitTarget>();
        private static readonly Dictionary<UIStarmap, SelectionState> Selections = new Dictionary<UIStarmap, SelectionState>();

        private static readonly Action<UIStarmap> RefreshCursor = (Action<UIStarmap>)
            PatchHelpers.DeclaredMethod(typeof(UIStarmap), "UpdateCursorView", Type.EmptyTypes)
                .CreateDelegate(typeof(Action<UIStarmap>));
        private static readonly Action<UIStarmap> NotifyFocusChanged = (Action<UIStarmap>)
            PatchHelpers.DeclaredMethod(typeof(UIStarmap), "OnFocusTargetChange", Type.EmptyTypes)
                .CreateDelegate(typeof(Action<UIStarmap>));
        private static readonly Action<UIStarmap, int> TriggerFocusCamera = (Action<UIStarmap, int>)
            PatchHelpers.DeclaredMethod(typeof(UIStarmap), "OnCursorFunction2Click", typeof(int))
                .CreateDelegate(typeof(Action<UIStarmap, int>));
        private static readonly FieldInfo ForceUpdateCursorViewField =
            PatchHelpers.DeclaredField(typeof(UIStarmap), "forceUpdateCursorView");

        private static UIStarmap _activeHoverMap;
        private static bool _framingSingleMember;

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(CentralStarmapMembers);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmapStarObject), "_OnLateUpdate"),
                transpiler: PatchHelpers.Hook(patch, nameof(UseMemberPosition)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmapStar), "_OnLateUpdate"),
                prefix: PatchHelpers.Hook(patch, nameof(Prepare)),
                postfix: PatchHelpers.Hook(patch, nameof(DrawCompanions)),
                transpiler: PatchHelpers.Hook(patch, nameof(MapLabelOcclusion)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmapStar), "_OnClose"),
                postfix: PatchHelpers.Hook(patch, nameof(Release)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmapStar), "_OnFree"),
                prefix: PatchHelpers.Hook(patch, nameof(Release)));
            MethodInfo hoverCheck = PatchHelpers.DeclaredMethod(typeof(UIStarmap), "MouseHoverCheck");
            harmony.Patch(hoverCheck,
                prefix: PatchHelpers.Hook(patch, nameof(BeginHoverCheck)),
                postfix: PatchHelpers.Hook(patch, nameof(HoverCompanions)),
                finalizer: PatchHelpers.Hook(patch, nameof(EndHoverCheck)));
            harmony.Patch(hoverCheck,
                transpiler: PatchHelpers.Hook(patch, nameof(MapHoverHit)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "CalcRightClickFastTravelTarget", typeof(Vector3)),
                postfix: PatchHelpers.Hook(patch, nameof(KeepArrivalOutside)));

            HarmonyMethod singleFrame = PatchHelpers.Hook(patch, nameof(FrameSingleMember));
            singleFrame.priority = Priority.HigherThanNormal;
            HarmonyMethod groupFrame = PatchHelpers.Hook(patch, nameof(FrameGroup));
            HarmonyMethod endFrame = PatchHelpers.Hook(patch, nameof(EndFrameSingleMember));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.SetViewTarget), typeof(PlanetData), typeof(StarData),
                    typeof(EnemyDFHiveSystem), typeof(Player), typeof(VectorLF3), typeof(Quaternion), typeof(double), typeof(double),
                    typeof(bool), typeof(bool)), prefix: singleFrame, finalizer: endFrame);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.SetViewTarget), typeof(PlanetData), typeof(StarData),
                    typeof(EnemyDFHiveSystem), typeof(Player), typeof(VectorLF3), typeof(Quaternion), typeof(double), typeof(double),
                    typeof(bool), typeof(bool)), prefix: groupFrame);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.SetViewTarget), typeof(PlanetData), typeof(StarData),
                    typeof(EnemyDFHiveSystem), typeof(Player), typeof(VectorLF3), typeof(double), typeof(double),
                    typeof(bool), typeof(bool)), prefix: singleFrame, finalizer: endFrame);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.SetViewTarget), typeof(PlanetData), typeof(StarData),
                    typeof(EnemyDFHiveSystem), typeof(Player), typeof(VectorLF3), typeof(double), typeof(double),
                    typeof(bool), typeof(bool)), prefix: groupFrame);

            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "UpdateCursorView", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(BeforeUpdateCursorView)),
                postfix: PatchHelpers.Hook(patch, nameof(AfterUpdateCursorView)),
                finalizer: PatchHelpers.Hook(patch, nameof(RestoreCursorView)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "OnStarClick", typeof(UIStarmapStar)),
                prefix: PatchHelpers.Hook(patch, nameof(BeforeStarClick)),
                finalizer: PatchHelpers.Hook(patch, nameof(AfterStarClick)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "OnCursorFunction2Click", typeof(int)),
                prefix: PatchHelpers.Hook(patch, nameof(BeforeCursorFunction2Click)),
                finalizer: PatchHelpers.Hook(patch, nameof(AfterCursorFunction2Click)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "OnFocusTargetChange", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(BeforeFocusTargetChange)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "_OnClose", Type.EmptyTypes),
                postfix: PatchHelpers.Hook(patch, nameof(ClearSelection)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), nameof(UIStarmap.FadeOut)),
                postfix: PatchHelpers.Hook(patch, nameof(ClearSelection)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), nameof(UIStarmap.ChangingToMilkyWay)),
                postfix: PatchHelpers.Hook(patch, nameof(ClearSelection)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "_OnFree", Type.EmptyTypes),
                prefix: PatchHelpers.Hook(patch, nameof(ClearSelection)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.DisablePositionLock), Type.EmptyTypes),
                postfix: PatchHelpers.Hook(patch, nameof(AfterDisablePositionLock)));
            harmony.Patch(PatchHelpers.DeclaredGetter(typeof(UIStarmap), nameof(UIStarmap.viewTargetUPos)),
                postfix: PatchHelpers.Hook(patch, nameof(AddViewedMemberOffset)));
            harmony.Patch(PatchHelpers.DeclaredGetter(typeof(UIStarmap), nameof(UIStarmap.viewTargetUPosWanted)),
                postfix: PatchHelpers.Hook(patch, nameof(AddViewedMemberOffset)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "set_viewTargetUPos", typeof(VectorLF3)),
                prefix: PatchHelpers.Hook(patch, nameof(SubtractViewedMemberOffset)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "set_viewTargetUPosWanted", typeof(VectorLF3)),
                prefix: PatchHelpers.Hook(patch, nameof(SubtractViewedMemberOffset)));
            return 21;
        }

        internal static void DisposeAll()
        {
            foreach (MapMembers map in Hosts.Values) map.Dispose();
            Hosts.Clear();
            Primaries.Clear();
            HitTargets.Clear();
            Selections.Clear();
            _activeHoverMap = null;
            _framingSingleMember = false;
        }

        // ---- Pure helpers ------------------------------------------------------

        internal static void SingleMemberFocusDistances(StarData member, out double minDist, out double maxDist)
        {
            float phys = member != null ? Mathf.Max(1f, member.physicsRadius) : 1f;
            float rad = member != null ? Mathf.Max(0.1f, member.radius) : 1f;
            minDist = phys * 0.9 * MapScale;
            maxDist = phys * Mathf.Pow(rad * 0.4f, -0.4f) * 3.0 * MapScale;
            maxDist = Math.Max(maxDist, minDist * 2.2);
        }

        internal static int ResolveMemberChoice(int hoverMember, int memberCount, bool merged) =>
            merged || memberCount <= 1 || hoverMember < 0 || hoverMember >= memberCount ? -1 : hoverMember;

        internal static string MemberDisplayName(StarData host, int memberIndex) =>
            host == null ? "" : memberIndex < 0 ? host.displayName : $"{host.displayName} {(char)('A' + memberIndex)}";

        internal static string MemberCursorHeader(StarData host, int memberIndex) =>
            "<color=\"#FFFFFFB0\">" + MemberDisplayName(host, memberIndex) + "</color>\n";

        internal static bool PromotePendingView(int pendingMember, int memberCount, bool planetOrHiveView, bool sameHost) =>
            pendingMember >= 0 && pendingMember < memberCount && !planetOrHiveView && sameHost;

        // ---- Cross-class coordination ------------------------------------------

        internal static bool TryGetActiveMember(StarData host, out CentralMultiStarSystem system, out int memberIndex)
        {
            system = null;
            memberIndex = -1;
            UIStarmap starmap = UIRoot.instance?.uiGame?.starmap;
            if (starmap == null || !starmap.active || host == null ||
                !CentralMultiStarRuntime.TryGet(host, out system) || system.TakenOver ||
                !Selections.TryGetValue(starmap, out SelectionState state))
                return false;

            int count = system.VisualMembers.Length;
            if (starmap.focusStar != null && ReferenceEquals(starmap.focusStar.star, host) &&
                ReferenceEquals(state.FocusSystem, system) && state.FocusMember >= 0 && state.FocusMember < count)
            {
                memberIndex = state.FocusMember;
                return true;
            }
            if (starmap.focusStar == null && starmap.viewPlanet == null && ReferenceEquals(starmap.viewStar, host) &&
                ReferenceEquals(state.ViewSystem, system) && state.ViewMember >= 0 && state.ViewMember < count)
            {
                memberIndex = state.ViewMember;
                return true;
            }
            return false;
        }

        internal static void SelectMemberFromCard(CentralMultiStarSystem system, int memberIndex, bool focusCamera)
        {
            UIStarmap starmap = UIRoot.instance?.uiGame?.starmap;
            if (starmap == null || !starmap.active || system == null || system.TakenOver ||
                memberIndex < 0 || memberIndex >= system.VisualMembers.Length)
                return;

            MapMembers match = null;
            foreach (MapMembers map in Hosts.Values)
            {
                if (ReferenceEquals(map.HostUI.starmap, starmap) && ReferenceEquals(map.System, system))
                {
                    match = map;
                    break;
                }
            }
            if (match == null) return;

            SelectionState state = StateFor(starmap);
            state.FocusSystem = system;
            state.FocusMember = memberIndex;
            state.PendingViewSystem = null;
            state.PendingViewMember = -1;
            starmap.focusPlanet = null;
            starmap.focusHive = null;
            starmap.focusDoodad = null;
            starmap.focusEnemyId = 0;
            starmap.focusStar = match.HostUI;
            NotifyFocusChanged(starmap);
            ForceUpdateCursorViewField.SetValue(starmap, true);
            RefreshCursor(starmap);
            if (focusCamera) TriggerFocusCamera(starmap, 0);
        }

        // ---- Native code shape -------------------------------------------------

        /// <summary>Only the host object's native position read changes.</summary>
        private static IEnumerable<CodeInstruction> UseMemberPosition(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo position = PatchHelpers.DeclaredField(typeof(StarData), nameof(StarData.uPosition));
            MethodInfo mapPosition = PatchHelpers.DeclaredMethod(typeof(CentralStarmapMembers), nameof(MapPosition));
            int count = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.LoadsField(position))
                {
                    count++;
                    // Keep branch labels on the instruction replacing the field read.
                    instruction.opcode = OpCodes.Ldarg_0;
                    instruction.operand = null;
                    yield return instruction;
                    yield return new CodeInstruction(OpCodes.Call, mapPosition);
                }
                else yield return instruction;
            }
            if (count != 1) throw new InvalidOperationException("Expected one native starmap star position read.");
        }

        private static IEnumerable<CodeInstruction> MapLabelOcclusion(IEnumerable<CodeInstruction> instructions) =>
            MapRaycastHit(instructions);

        private static IEnumerable<CodeInstruction> MapHoverHit(IEnumerable<CodeInstruction> instructions) =>
            MapRaycastHit(instructions);

        /// <summary>Maps a member collider hit to the host object after the native raycast.</summary>
        private static IEnumerable<CodeInstruction> MapRaycastHit(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo collider = PatchHelpers.DeclaredGetter(typeof(RaycastHit), nameof(RaycastHit.collider));
            MethodInfo gameObject = PatchHelpers.DeclaredGetter(typeof(Component), nameof(Component.gameObject));
            var hits = new List<int>();
            for (int i = 0; i + 1 < code.Count; i++)
                if (code[i].Calls(collider) && code[i + 1].Calls(gameObject)) hits.Add(i + 1);
            if (hits.Count != 1) throw new InvalidOperationException("Expected one native starmap raycast hit object.");
            code.Insert(hits[0] + 1, new CodeInstruction(OpCodes.Call,
                PatchHelpers.DeclaredMethod(typeof(CentralStarmapMembers), nameof(MapHit))));
            return code;
        }

        // ---- Native callbacks --------------------------------------------------

        private static SelectionState StateFor(UIStarmap map)
        {
            if (!Selections.TryGetValue(map, out SelectionState state))
            {
                state = new SelectionState();
                Selections.Add(map, state);
            }
            return state;
        }

        private static void ClearSelection(UIStarmap __instance)
        {
            if (__instance != null) Selections.Remove(__instance);
        }

        private static void BeginHoverCheck(UIStarmap __instance)
        {
            _activeHoverMap = __instance;
            if (__instance != null && Selections.TryGetValue(__instance, out SelectionState state))
            {
                state.HoverSystem = null;
                state.HoverMember = -1;
            }
        }

        private static void EndHoverCheck() => _activeHoverMap = null;

        private static VectorLF3 MapPosition(StarData star, UIStarmapStarObject owner)
        {
            return Primaries.Count > 0 && !ReferenceEquals(owner, null) &&
                Primaries.TryGetValue(owner, out MapMembers map) && !map.Merged
                ? map.System.Kinematics.Positions[0]
                : star.uPosition;
        }

        private static GameObject MapHit(GameObject hit)
        {
            if (HitTargets.Count == 0 || hit == null || !HitTargets.TryGetValue(hit, out HitTarget target) || target.Map.Merged)
                return hit;

            if (_activeHoverMap != null && ReferenceEquals(target.Map.HostUI.starmap, _activeHoverMap))
            {
                SelectionState state = StateFor(_activeHoverMap);
                state.HoverSystem = target.Map.System;
                state.HoverMember = target.MemberIndex;
            }
            return target.Map.HostObject.gameObject;
        }

        private static void Prepare(UIStarmapStar __instance, out MapMembers __state)
        {
            if (!CentralMultiStarRuntime.TryGet(__instance.star, out CentralMultiStarSystem system) || system.TakenOver)
            {
                Release(__instance);
                __state = null;
                return;
            }
            if (!Hosts.TryGetValue(__instance, out MapMembers map) || !ReferenceEquals(map.System, system))
            {
                Release(__instance);
                map = new MapMembers(__instance, system);
                Hosts.Add(__instance, map);
                Primaries.Add(map.HostObject, map);
                if (map.HostObject != null) HitTargets[map.HostObject.gameObject] = new HitTarget(map, 0);
            }
            map.BeginFrame();
            __state = map;
        }

        private static void DrawCompanions(MapMembers __state)
        {
            __state?.Draw();
        }

        private static void Release(UIStarmapStar __instance)
        {
            if (Hosts.Count == 0 || !Hosts.TryGetValue(__instance, out MapMembers map)) return;
            Hosts.Remove(__instance);
            Primaries.Remove(map.HostObject);
            if (map.HostObject != null) HitTargets.Remove(map.HostObject.gameObject);
            map.Dispose();
        }

        private static void HoverCompanions(UIStarmap __instance, bool ___hoverOnMarkerIcon)
        {
            if (Hosts.Count == 0 || __instance == null) return;
            if (!Selections.TryGetValue(__instance, out SelectionState state)) state = null;

            if (___hoverOnMarkerIcon || UIStarmap.isChangingToMilkyWay || __instance.screenCamera == null ||
                __instance.mouseHoverPlanet != null || __instance.mouseHoverHive != null ||
                __instance.mouseHoverEnemyId != 0 || StarmapFinderPatches.OverFinder(__instance))
            {
                if (state != null)
                {
                    state.HoverSystem = null;
                    state.HoverMember = -1;
                }
                return;
            }

            Vector3 mouse = Input.mousePosition;
            mouse.z = 0f;

            if (__instance.mouseHoverStar != null)
            {
                if (Hosts.TryGetValue(__instance.mouseHoverStar, out MapMembers hoveredMap) && !hoveredMap.Merged)
                {
                    state = state ?? StateFor(__instance);
                    if (!ReferenceEquals(state.HoverSystem, hoveredMap.System) || state.HoverMember < 0)
                    {
                        int bestIdx = -1;
                        float bestDist = HoverPixels, bestDepth = float.PositiveInfinity;
                        int memberCount = hoveredMap.System.VisualMembers.Length;
                        for (int idx = 0; idx < memberCount; idx++)
                        {
                            UIStarmapStarObject obj = hoveredMap.MemberObject(idx);
                            if (obj == null || !obj.gameObject.activeInHierarchy) continue;
                            Vector3 point = __instance.screenCamera.WorldToScreenPoint(obj.transform.localPosition);
                            float depth = point.z;
                            point.z = 0f;
                            float distance = (point - mouse).sqrMagnitude;
                            if (!PreferHover(distance, depth, idx, bestDist, bestDepth, bestIdx < 0 ? int.MaxValue : bestIdx)) continue;
                            bestIdx = idx;
                            bestDist = distance;
                            bestDepth = depth;
                        }
                        if (bestIdx >= 0)
                        {
                            state.HoverSystem = hoveredMap.System;
                            state.HoverMember = bestIdx;
                        }
                    }
                    if (__instance.focusStar == null && state.HoverMember != state.LastCursorMember)
                        RefreshCursor(__instance);
                }
                else if (state != null)
                {
                    state.HoverSystem = null;
                    state.HoverMember = -1;
                }
                return;
            }

            // The stock world-space ray is authoritative. When it misses, choose a
            // visible companion by screen distance, depth and then host ID.
            float nearestDistance = HoverPixels, nearestDepth = float.PositiveInfinity;
            int nearestId = int.MaxValue;
            int nearestMember = -1;
            MapMembers nearest = null;
            foreach (MapMembers map in Hosts.Values)
            {
                if (map.Merged || !ReferenceEquals(map.HostUI.starmap, __instance) || map.Companions == null) continue;
                int hostId = map.System.Host.id;
                for (int i = 0; i < map.Companions.Length; i++)
                {
                    UIStarmapStarObject companion = map.Companions[i];
                    if (companion == null || !companion.gameObject.activeInHierarchy) continue;
                    Vector3 point = __instance.screenCamera.WorldToScreenPoint(companion.transform.localPosition);
                    float depth = point.z;
                    point.z = 0f;
                    float distance = (point - mouse).sqrMagnitude;
                    if (!PreferHover(distance, depth, hostId, nearestDistance, nearestDepth, nearestId)) continue;
                    nearest = map;
                    nearestMember = i + 1;
                    nearestDistance = distance;
                    nearestDepth = depth;
                    nearestId = hostId;
                }
            }
            if (nearest != null)
            {
                state = state ?? StateFor(__instance);
                __instance.mouseHoverStar = nearest.HostUI;
                state.HoverSystem = nearest.System;
                state.HoverMember = nearestMember;
                if (__instance.focusStar == null) RefreshCursor(__instance);
            }
            else if (state != null)
            {
                state.HoverSystem = null;
                state.HoverMember = -1;
            }
        }

        internal static bool PreferHover(float distance, float depth, int hostId, float bestDistance, float bestDepth, int bestHostId) =>
            depth >= 0.1f && distance < HoverPixels &&
            (distance < bestDistance ||
                distance == bestDistance && (depth < bestDepth || depth == bestDepth && hostId < bestHostId));

        private static void BeforeStarClick(UIStarmap __instance, UIStarmapStar star)
        {
            if (__instance == null || star == null) return;
            SelectionState state = StateFor(__instance);
            if (!Hosts.TryGetValue(star, out MapMembers map) || map.Merged)
            {
                state.FocusSystem = null;
                state.FocusMember = -1;
                state.PendingViewSystem = null;
                state.PendingViewMember = -1;
                return;
            }

            int memberCount = map.System.VisualMembers.Length;
            int clicked = ReferenceEquals(state.HoverSystem, map.System)
                ? ResolveMemberChoice(state.HoverMember, memberCount, false)
                : -1;
            if (clicked < 0) clicked = 0;

            if (ReferenceEquals(__instance.focusStar, star))
            {
                if (!ReferenceEquals(state.FocusSystem, map.System) || state.FocusMember != clicked)
                {
                    // Switching to a different member inside the same host must run the
                    // single-click selection path rather than triggering a double-click zoom.
                    state.FocusSystem = map.System;
                    state.FocusMember = clicked;
                    state.PendingViewSystem = null;
                    state.PendingViewMember = -1;
                    __instance.focusStar = null;
                }
                else
                {
                    state.PendingViewSystem = map.System;
                    state.PendingViewMember = clicked;
                }
            }
            else
            {
                state.FocusSystem = map.System;
                state.FocusMember = clicked;
                state.PendingViewSystem = null;
                state.PendingViewMember = -1;
            }
        }

        private static void AfterStarClick(UIStarmap __instance)
        {
            if (__instance != null && Selections.TryGetValue(__instance, out SelectionState state))
            {
                state.PendingViewSystem = null;
                state.PendingViewMember = -1;
            }
        }

        private static void BeforeCursorFunction2Click(UIStarmap __instance)
        {
            if (__instance == null || __instance.focusStar == null ||
                !Selections.TryGetValue(__instance, out SelectionState state))
                return;
            if (Hosts.TryGetValue(__instance.focusStar, out MapMembers map) && !map.Merged &&
                ReferenceEquals(state.FocusSystem, map.System) && state.FocusMember >= 0 &&
                state.FocusMember < map.System.VisualMembers.Length)
            {
                state.PendingViewSystem = map.System;
                state.PendingViewMember = state.FocusMember;
            }
        }

        private static void AfterCursorFunction2Click(UIStarmap __instance)
        {
            if (__instance != null && Selections.TryGetValue(__instance, out SelectionState state))
            {
                // Some direct paths (detail card double click / the magnifier delegate)
                // reach SetViewTarget without an intervening OnFocusTargetChange, so the
                // pending member was never promoted to the viewed member.
                if (PromotePendingView(state.PendingViewMember,
                        state.PendingViewSystem?.VisualMembers.Length ?? 0,
                        __instance.viewPlanet != null || __instance.viewHive != null || __instance.viewPlayer != null,
                        __instance.viewStar != null && ReferenceEquals(state.PendingViewSystem?.Host, __instance.viewStar)))
                {
                    state.ViewSystem = state.PendingViewSystem;
                    state.ViewMember = state.PendingViewMember;
                }
                state.PendingViewSystem = null;
                state.PendingViewMember = -1;
            }
        }

        private static void BeforeFocusTargetChange(UIStarmap __instance)
        {
            if (__instance == null || !Selections.TryGetValue(__instance, out SelectionState state)) return;

            if (__instance.viewPlanet == null && __instance.viewHive == null && __instance.viewPlayer == null &&
                __instance.viewStar != null && state.PendingViewSystem != null &&
                ReferenceEquals(state.PendingViewSystem.Host, __instance.viewStar) && state.PendingViewMember >= 0)
            {
                state.ViewSystem = state.PendingViewSystem;
                state.ViewMember = state.PendingViewMember;
                state.PendingViewSystem = null;
                state.PendingViewMember = -1;
            }
            else if (__instance.viewPlanet != null || __instance.viewHive != null || __instance.viewPlayer != null ||
                state.ViewSystem == null || !ReferenceEquals(__instance.viewStar, state.ViewSystem.Host))
            {
                state.ViewSystem = null;
                state.ViewMember = -1;
            }

            if (__instance.focusStar == null || state.FocusSystem == null ||
                !ReferenceEquals(__instance.focusStar.star, state.FocusSystem.Host))
            {
                state.FocusSystem = null;
                state.FocusMember = -1;
            }
        }

        private static void AfterDisablePositionLock(StarmapCamera __instance)
        {
            UIStarmap map = __instance?.uiStarmap;
            if (map != null && Selections.TryGetValue(map, out SelectionState state))
            {
                state.ViewSystem = null;
                state.ViewMember = -1;
            }
        }

        private static bool TryGetViewedMemberOffset(UIStarmap map, out VectorLF3 offset)
        {
            offset = VectorLF3.zero;
            if (map == null || map.viewPlanet != null || map.viewStar == null ||
                !Selections.TryGetValue(map, out SelectionState state) ||
                state.ViewSystem == null || state.ViewSystem.TakenOver ||
                !ReferenceEquals(state.ViewSystem.Host, map.viewStar) ||
                state.ViewMember < 0 || state.ViewMember >= state.ViewSystem.VisualMembers.Length)
                return false;

            CentralStarKinematics kinematics = state.ViewSystem.Kinematics;
            kinematics.Update(GameMain.gameTick);
            offset = kinematics.Positions[state.ViewMember] - map.viewStar.uPosition;
            return true;
        }

        private static void AddViewedMemberOffset(UIStarmap __instance, ref VectorLF3 __result)
        {
            if (TryGetViewedMemberOffset(__instance, out VectorLF3 offset)) __result += offset;
        }

        private static void SubtractViewedMemberOffset(UIStarmap __instance, ref VectorLF3 value)
        {
            if (TryGetViewedMemberOffset(__instance, out VectorLF3 offset)) value -= offset;
        }

        private static void BeforeUpdateCursorView(UIStarmap __instance, out CursorSwap __state)
        {
            __state = default;
            if (__instance == null) return;
            SelectionState state = Selections.TryGetValue(__instance, out SelectionState existing) ? existing : null;

            UIStarmapStar target = null;
            bool isFocused = false;
            int memberIdx = -1;
            if (__instance.focusPlanet == null && __instance.focusHive == null &&
                __instance.focusDoodad == null && __instance.focusEnemyId == 0)
            {
                if (__instance.focusStar != null)
                {
                    target = __instance.focusStar;
                    isFocused = true;
                    if (state != null && Hosts.TryGetValue(target, out MapMembers fm) && !fm.Merged &&
                        ReferenceEquals(state.FocusSystem, fm.System))
                        memberIdx = ResolveMemberChoice(state.FocusMember, fm.System.VisualMembers.Length, false);
                }
                else if (__instance.mouseHoverPlanet == null && __instance.mouseHoverHive == null &&
                    __instance.mouseHoverDoodad == null && __instance.mouseHoverEnemyId == 0 &&
                    __instance.mouseHoverStar != null)
                {
                    target = __instance.mouseHoverStar;
                    if (state != null && Hosts.TryGetValue(target, out MapMembers hm) && !hm.Merged &&
                        ReferenceEquals(state.HoverSystem, hm.System))
                        memberIdx = ResolveMemberChoice(state.HoverMember, hm.System.VisualMembers.Length, false);
                }
            }

            if (target != null && memberIdx >= 0 && Hosts.TryGetValue(target, out MapMembers map) && !map.Merged)
            {
                UIStarmapStarObject memberObj = map.MemberObject(memberIdx);
                if (memberObj != null)
                {
                    bool projected = __instance.WorldPointIntoScreen(memberObj.vpos, out Vector2 coord);
                    coord = new Vector2(Mathf.Round(coord.x), Mathf.Round(coord.y));
                    __state = new CursorSwap
                    {
                        Active = true,
                        Target = target,
                        OrigProjected = target.projected,
                        OrigCoord = target.projectedCoord,
                        Map = map,
                        MemberIndex = memberIdx,
                        IsFocused = isFocused
                    };
                    target.projected = projected;
                    target.projectedCoord = coord;
                    state = state ?? StateFor(__instance);
                    if (!ReferenceEquals(state.LastCursorStar, target) || state.LastCursorMember != memberIdx)
                        ForceUpdateCursorViewField.SetValue(__instance, true);
                    return;
                }
            }

            if (state != null && state.LastCursorMember >= 0)
            {
                state.LastCursorStar = null;
                state.LastCursorMember = -1;
                ForceUpdateCursorViewField.SetValue(__instance, true);
            }
        }

        private static void AfterUpdateCursorView(UIStarmap __instance, CursorSwap __state)
        {
            if (!__state.Active || __instance?.cursorViewTrans == null ||
                !__instance.cursorViewTrans.gameObject.activeSelf || __instance.cursorViewText == null)
                return;

            SelectionState state = StateFor(__instance);
            state.LastCursorStar = __state.Target;
            state.LastCursorMember = __state.MemberIndex;

            __instance.cursorViewText.text = FormatMemberCursorText(
                __state.Map.System, __state.MemberIndex, __state.IsFocused);
            Vector2 size = new Vector2(
                __instance.cursorViewText.preferredWidth * 0.5f + 44f,
                __instance.cursorViewText.preferredHeight * 0.5f + 14f);
            __instance.cursorViewTrans.sizeDelta = size;
            if (__instance.cursorRightDeco != null)
                __instance.cursorRightDeco.sizeDelta = new Vector2(size.y - 12f, 5f);
        }

        private static void RestoreCursorView(CursorSwap __state)
        {
            if (!__state.Active || __state.Target == null) return;
            __state.Target.projected = __state.OrigProjected;
            __state.Target.projectedCoord = __state.OrigCoord;
        }

        private static string FormatMemberCursorText(CentralMultiStarSystem system, int memberIndex, bool isFocused)
        {
            StarData host = system.Host;
            StarData member = system.VisualMembers[memberIndex];
            CentralStarKinematics kinematics = system.Kinematics;
            kinematics.Update(GameMain.gameTick);
            VectorLF3 memberPos = kinematics.Positions[memberIndex];

            string header = MemberCursorHeader(host, memberIndex);
            string typeLine = member.typeString + "\n";

            Player player = GameMain.mainPlayer;
            if (player == null) return header + typeLine;

            double distance = (memberPos - player.uPosition).magnitude - member.physicsRadius - 100.0;
            string distanceLine;
            if (distance < 50.0) distanceLine = string.Format(Localization.Translate("已靠近"));
            else if (distance < 5000.0) distanceLine = string.Format(Localization.Translate("距离米"), distance);
            else if (distance < 2400000.0) distanceLine = string.Format(Localization.Translate("距离日距"), distance / 40000.0);
            else distanceLine = string.Format(Localization.Translate("距离光年"), distance / 2400000.0);

            string etaLine = "";
            Mecha mecha = player.mecha;
            if (mecha != null && distance > 5000.0)
            {
                bool local = ReferenceEquals(host, GameMain.localStar);
                double speed = 0.0001;
                if (mecha.thrusterLevel >= 2) speed = mecha.maxSailSpeed;
                if (mecha.thrusterLevel >= 3 && local) speed += mecha.maxWarpSpeed * 0.03;
                if (mecha.thrusterLevel >= 3 && !local) speed += mecha.maxWarpSpeed * 0.98;
                float seconds = (float)(distance / speed);
                if (player.planetId != 0 && player.planetData != null)
                {
                    float altitude = player.position.magnitude - player.planetData.realRadius;
                    seconds += Mathf.Clamp01((800f - altitude) / 800f) * 9f;
                }
                if (mecha.thrusterLevel >= 3 && !local) seconds += 20f;
                if (seconds >= 0f && seconds < 720000f)
                {
                    int total = (int)seconds;
                    int hours = total / 3600;
                    int minutes = total / 60 % 60;
                    int secs = total % 60;
                    if (seconds < 60f) etaLine = string.Format(Localization.Translate("最快秒"), secs);
                    else if (seconds < 600f) etaLine = string.Format(Localization.Translate("最快分秒"), minutes, secs);
                    else if (seconds < 3600f) etaLine = string.Format(Localization.Translate("最快分钟"), minutes);
                    else etaLine = string.Format(Localization.Translate("需要驱动引擎4"), hours, minutes);
                }
                else if (distance < 2400000.0) etaLine = string.Format(Localization.Translate("需要驱动引擎"), 2);
                else etaLine = string.Format(Localization.Translate("需要驱动引擎"), 4);
            }

            return header + typeLine + distanceLine + etaLine;
        }

        private static void KeepArrivalOutside(UIStarmap __instance, bool __result, ref VectorLF3 ___fastTravelRightTarget,
            PlanetData ___fastTravelRightTargetPlanet, StarData ___fastTravelRightTargetStar)
        {
            if (!__result || ___fastTravelRightTargetPlanet != null) return;
            StarData star = ___fastTravelRightTargetStar ?? __instance.viewStarSystem;
            if (!CentralMultiStarRuntime.TryGetMembers(star, out CentralStarKinematics members)) return;
            double preferred = ___fastTravelRightTargetStar == null ? 0 : Math.Min(members.ArrivalReach + ArrivalClearance,
                (GameMain.mainPlayer.uPosition - members.Center).magnitude + 5.0);
            ___fastTravelRightTarget = SafeArrival(members, ___fastTravelRightTarget, preferred);
        }

        private static void FrameSingleMember(StarmapCamera __instance, PlanetData planet, StarData star,
            EnemyDFHiveSystem hive, Player player, ref double minDist, ref double maxDist)
        {
            _framingSingleMember = false;
            if (planet != null || hive != null || player != null || star == null || __instance?.uiStarmap == null)
                return;
            if (!Selections.TryGetValue(__instance.uiStarmap, out SelectionState state) ||
                state.PendingViewSystem == null || !ReferenceEquals(state.PendingViewSystem.Host, star) ||
                state.PendingViewMember < 0 || state.PendingViewMember >= state.PendingViewSystem.VisualMembers.Length)
                return;

            SingleMemberFocusDistances(state.PendingViewSystem.VisualMembers[state.PendingViewMember], out minDist, out maxDist);
            _framingSingleMember = true;
        }

        private static void EndFrameSingleMember() => _framingSingleMember = false;

        private static void FrameGroup(PlanetData planet, StarData star, EnemyDFHiveSystem hive, Player player,
            ref double minDist, ref double maxDist)
        {
            if (_framingSingleMember || planet != null || hive != null || player != null ||
                !CentralMultiStarRuntime.TryGetMembers(star, out CentralStarKinematics members))
                return;
            double reach = members.ArrivalReach * MapScale;
            minDist = Math.Max(minDist, reach * FocusNear);
            maxDist = Math.Max(maxDist, reach * FocusFar);
        }

        // ---- Rules -------------------------------------------------------------

        /// <summary>Native UIStarmapStarObject body radius in map units at a camera distance.</summary>
        internal static float DisplayedRadius(float distance, float starRadius, float viewRadius) =>
            DisplayedRadiusWithGrowth(distance, (float)Math.Pow(Mathf.Max(1f, starRadius), 0.15000000596046448), viewRadius);

        private static float DisplayedRadiusWithGrowth(float distance, float growth, float viewRadius)
        {
            float relative = distance / Mathf.Max(0.0001f, viewRadius);
            float scale = Mathf.Max(1f, (float)Math.Pow(relative / (160f / growth), 0.7));
            return scale * viewRadius;
        }

        internal static bool ShouldMerge(bool merged, double extent, double displayedRadius) =>
            extent < displayedRadius * (merged ? SplitRatio : MergeRatio);

        /// <summary>Keeps a sandbox arrival clear of the members and compact-star disks.</summary>
        internal static VectorLF3 SafeArrival(CentralStarKinematics members, VectorLF3 target, double preferredDistance)
        {
            VectorLF3 direction = target - members.Center;
            double length = direction.magnitude;
            direction = length > 1e-6 ? direction / length : new VectorLF3(0, 0, 1);
            if (preferredDistance > 0) target = members.Center + direction * preferredDistance;
            return members.IsArrivalClear(target, ArrivalClearance)
                ? target
                : members.Center + direction * (members.ArrivalReach + ArrivalClearance);
        }

        private sealed class MapMembers
        {
            internal readonly UIStarmapStar HostUI;
            internal readonly UIStarmapStarObject HostObject;
            internal readonly CentralMultiStarSystem System;
            private readonly float _displayGrowth;
            private readonly float _viewRadius;
            private readonly double _frozenEdge;
            internal UIStarmapStarObject[] Companions { get; private set; }
            internal bool Merged = true;

            internal MapMembers(UIStarmapStar host, CentralMultiStarSystem system)
            {
                HostUI = host;
                HostObject = host.starObject;
                System = system;
                _displayGrowth = (float)Math.Pow(Mathf.Max(1f, system.Host.radius), 0.15000000596046448);
                _viewRadius = (float)(system.Host.viewRadius * MapScale);
                _frozenEdge = system.Contract.StellarEdgeAu * CentralStarKinematics.UnitsPerAu * MapScale;
            }

            internal UIStarmapStarObject MemberObject(int memberIndex)
            {
                if (memberIndex == 0) return HostObject;
                int companionIndex = memberIndex - 1;
                return Companions != null && (uint)companionIndex < (uint)Companions.Length
                    ? Companions[companionIndex]
                    : null;
            }

            private void CreateCompanions()
            {
                Companions = new UIStarmapStarObject[System.VisualMembers.Length - 1];
                UIStarmapStarObject prefab = HostUI.objPrefab;
                try
                {
                    for (int i = 0; i < Companions.Length; i++)
                    {
                        UIStarmapStarObject companion = UnityEngine.Object.Instantiate(prefab, prefab.transform.parent);
                        Companions[i] = companion;
                        companion.gameObject.name = "Titan Worlds central member " + (char)('B' + i);
                        companion._Create();
                        companion._Init(System.VisualMembers[i + 1]);
                        companion._Open();
                        companion.gameObject.SetActive(false);
                        HitTargets[companion.gameObject] = new HitTarget(this, i + 1);
                    }
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            internal void BeginFrame()
            {
                CentralStarKinematics members = System.Kinematics;
                UIStarmap starmap = HostUI.starmap;
                if (UIStarmap.isChangingToMilkyWay || starmap == null || starmap.screenCamera == null)
                {
                    SetMerged(starmap, true);
                    return;
                }
                if (Selections.TryGetValue(starmap, out SelectionState sel) &&
                    ReferenceEquals(sel.ViewSystem, System) && sel.ViewMember >= 0)
                {
                    members.Update(GameMain.gameTick);
                    Merged = false;
                    return;
                }
                StarData host = System.Host;
                Vector3 view = (host.uPosition - starmap.viewTargetUPos) * MapScale;
                float distance = (view - starmap.screenCamera.transform.position).magnitude;
                float shown = DisplayedRadiusWithGrowth(distance, _displayGrowth, _viewRadius);
                if (distance < _frozenEdge * FocusFar)
                {
                    // A giant's icon may be larger than the split threshold even
                    // at near range. Nearby orbiting members must still be drawn.
                    members.Update(GameMain.gameTick);
                    Merged = false;
                    return;
                }
                if (ShouldMerge(Merged, _frozenEdge, shown))
                {
                    SetMerged(starmap, true);
                    return;
                }
                members.Update(GameMain.gameTick);
                SetMerged(starmap, ShouldMerge(Merged, members.Extent * MapScale, shown));
            }

            private void SetMerged(UIStarmap starmap, bool merged)
            {
                if (merged && !Merged && starmap != null && Selections.TryGetValue(starmap, out SelectionState state))
                {
                    if (ReferenceEquals(state.HoverSystem, System))
                    {
                        state.HoverSystem = null;
                        state.HoverMember = -1;
                    }
                    if (ReferenceEquals(state.FocusSystem, System))
                    {
                        state.FocusSystem = null;
                        state.FocusMember = -1;
                    }
                }
                Merged = merged;
            }

            internal void Draw()
            {
                bool show = !Merged && HostObject != null && HostObject.gameObject.activeInHierarchy;
                if (!show && Companions == null) return;
                if (show && Companions == null) CreateCompanions();
                Material hostSpot = show && HostObject.spotObj != null ? HostObject.spotObj.sharedMaterial : null;
                foreach (UIStarmapStarObject companion in Companions)
                {
                    if (companion == null) continue;
                    if (companion.gameObject.activeSelf != show) companion.gameObject.SetActive(show);
                    if (!show) continue;
                    companion._LateUpdate();
                    // The focused native star draws its glow above the others.
                    if (hostSpot != null && companion.spotObj != null && companion.spotObj.sharedMaterial != null)
                        companion.spotObj.sharedMaterial.renderQueue = hostSpot.renderQueue;
                }
            }

            internal void Dispose()
            {
                if (Companions == null) return;
                foreach (UIStarmapStarObject companion in Companions)
                {
                    if (companion == null) continue;
                    HitTargets.Remove(companion.gameObject);
                    companion.gameObject.SetActive(false);
                    if (companion.created) companion._Destroy();
                    else UnityEngine.Object.Destroy(companion.gameObject);
                }
                Companions = null;
            }
        }
    }
}
