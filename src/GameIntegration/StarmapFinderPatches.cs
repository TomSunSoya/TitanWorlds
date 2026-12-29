using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace TitanWorlds.GameIntegration
{
    internal static class StarmapFinderPatches
    {
        private static readonly Dictionary<UIStarmap, StarmapFinderDrawer> Drawers =
            new Dictionary<UIStarmap, StarmapFinderDrawer>();
        private static readonly Action<UIStarmap> UpdateCursorView = (Action<UIStarmap>)
            PatchHelpers.DeclaredMethod(typeof(UIStarmap), "UpdateCursorView").CreateDelegate(typeof(Action<UIStarmap>));

        internal static int Install(Harmony harmony)
        {
            var map = typeof(UIStarmap);
            var hooks = typeof(StarmapFinderPatches);
            PatchHelpers.Postfix(harmony, map, "_OnOpen", hooks, nameof(OpenMap));
            PatchHelpers.Postfix(harmony, map, "_OnUpdate", hooks, nameof(UpdateMap));
            PatchHelpers.Prefix(harmony, map, "_OnClose", hooks, nameof(CloseDrawer));
            PatchHelpers.Prefix(harmony, map, nameof(UIStarmap.FadeOut), hooks, nameof(ReleaseFocus));
            PatchHelpers.Prefix(harmony, map, nameof(UIStarmap.ChangingToMilkyWay), hooks, nameof(ReleaseFocus));
            PatchHelpers.Prefix(harmony, map, "_OnFree", hooks, nameof(ReleaseMap));
            PatchHelpers.Prefix(harmony, map, "_OnDestroy", hooks, nameof(ReleaseMap));
            PatchHelpers.Prefix(harmony, map, "MouseHoverCheck", hooks, nameof(AllowMapHover));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), "CameraControl"),
                prefix: PatchHelpers.Hook(hooks, nameof(BeforeCameraControl)),
                finalizer: PatchHelpers.Hook(hooks, nameof(AfterCameraControl)));
            return 9;
        }

        private static void OpenMap(UIStarmap __instance)
        {
            if (!Drawers.ContainsKey(__instance))
                Drawers.Add(__instance, new StarmapFinderDrawer(__instance, StarmapBadgePatches.SkinFor(__instance)));
        }

        private static void UpdateMap(UIStarmap __instance)
        {
            if (!__instance.isFullOpened || !__instance.starmapScreenUI.activeInHierarchy ||
                !Drawers.TryGetValue(__instance, out var drawer)) return;

            if (Input.GetKeyDown(KeyCode.F) && !VFInput.inputing &&
                (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
                drawer.OpenAndFocus();

            if (!drawer.IsOpen) return;
            // Unity can deactivate the text editor before this update while its GameObject
            // is still selected. VFInput considers that selection to be text input.
            var events = EventSystem.current;
            if (Input.GetKeyDown(KeyCode.Escape) && (drawer.Search.isFocused ||
                (events != null && events.currentSelectedGameObject == drawer.Search.gameObject)))
            {
                ReleaseFocus(__instance);
                VFInput.UseEscape();
            }
            else if (VFInput.escape)
            {
                if (!drawer.HideInsights()) drawer.Close();
                VFInput.UseEscape();
            }
            else drawer.Tick();
        }

        private static void ReleaseFocus(UIStarmap __instance)
        {
            if (Drawers.TryGetValue(__instance, out var drawer) && drawer.IsOpen)
                drawer.Search.DeactivateInputField();
            EventSystem.current?.SetSelectedGameObject(null);
        }

        private static void CloseDrawer(UIStarmap __instance)
        {
            if (Drawers.TryGetValue(__instance, out var drawer)) drawer.Close();
            else EventSystem.current?.SetSelectedGameObject(null);
        }

        internal static bool OverFinder(UIStarmap map) =>
            Drawers.TryGetValue(map, out var drawer) && drawer.ContainsPointer(Input.mousePosition);

        private static bool AllowMapHover(UIStarmap __instance)
        {
            if (!OverFinder(__instance)) return true;
            __instance.mouseHoverStar = null;
            __instance.mouseHoverPlanet = null;
            __instance.mouseHoverHive = null;
            __instance.mouseHoverEnemyId = 0;
            // The native hit test normally dismisses the previous hover tip here and
            // preserves any explicitly focused target's controls.
            UpdateCursorView(__instance);
            return false;
        }

        private static void BeforeCameraControl(StarmapCamera __instance, out Vector2? __state)
        {
            __state = null;
            if ((!VFInput._cameraRTSRotateButton.pressing && !VFInput._cameraRTSRollButton.pressing) ||
                !OverFinder(__instance.uiStarmap)) return;
            // CameraControl also advances the focus/zoom animation. Mask just its drag input.
            __state = VFInput.mouseMoveAxis;
            VFInput.SetMouseMoveAxisDirect(Vector2.zero);
        }

        private static void AfterCameraControl(Vector2? __state)
        {
            if (__state.HasValue) VFInput.SetMouseMoveAxisDirect(__state.Value);
        }

        private static void ReleaseMap(UIStarmap __instance)
        {
            if (!Drawers.TryGetValue(__instance, out var drawer)) return;
            Drawers.Remove(__instance);
            drawer.Dispose();
        }

        internal static void DisposeAll()
        {
            foreach (var drawer in Drawers.Values) drawer.Dispose();
            Drawers.Clear();
        }
    }
}
