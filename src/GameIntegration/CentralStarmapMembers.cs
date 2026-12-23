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
    /// one native star entry: any member hit selects the host, and labels, markers,
    /// routes and navigation stay on the host record.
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

        private static readonly Dictionary<UIStarmapStar, MapMembers> Hosts = new Dictionary<UIStarmapStar, MapMembers>();
        private static readonly Dictionary<UIStarmapStarObject, MapMembers> Primaries = new Dictionary<UIStarmapStarObject, MapMembers>();
        private static readonly Dictionary<GameObject, MapMembers> HitOwners = new Dictionary<GameObject, MapMembers>();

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
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "MouseHoverCheck"),
                postfix: PatchHelpers.Hook(patch, nameof(HoverCompanions)),
                transpiler: PatchHelpers.Hook(patch, nameof(MapHoverHit)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIStarmap), "CalcRightClickFastTravelTarget", typeof(Vector3)),
                postfix: PatchHelpers.Hook(patch, nameof(KeepArrivalOutside)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.SetViewTarget), typeof(PlanetData), typeof(StarData),
                    typeof(EnemyDFHiveSystem), typeof(Player), typeof(VectorLF3), typeof(Quaternion), typeof(double), typeof(double),
                    typeof(bool), typeof(bool)), prefix: PatchHelpers.Hook(patch, nameof(FrameGroup)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarmapCamera), nameof(StarmapCamera.SetViewTarget), typeof(PlanetData), typeof(StarData),
                    typeof(EnemyDFHiveSystem), typeof(Player), typeof(VectorLF3), typeof(double), typeof(double),
                    typeof(bool), typeof(bool)), prefix: PatchHelpers.Hook(patch, nameof(FrameGroup)));
            return 8;
        }

        internal static void DisposeAll()
        {
            foreach (MapMembers map in Hosts.Values) map.Dispose();
            Hosts.Clear();
            Primaries.Clear();
            HitOwners.Clear();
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

        private static VectorLF3 MapPosition(StarData star, UIStarmapStarObject owner)
        {
            return Primaries.Count > 0 && !ReferenceEquals(owner, null) &&
                Primaries.TryGetValue(owner, out MapMembers map) && !map.Merged
                ? map.System.Kinematics.Positions[0]
                : star.uPosition;
        }

        private static GameObject MapHit(GameObject hit) =>
            HitOwners.Count > 0 && hit != null && HitOwners.TryGetValue(hit, out MapMembers map) && !map.Merged
                ? map.HostObject.gameObject
                : hit;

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
            map.Dispose();
        }

        private static void HoverCompanions(UIStarmap __instance, bool ___hoverOnMarkerIcon)
        {
            if (Hosts.Count == 0 || ___hoverOnMarkerIcon || UIStarmap.isChangingToMilkyWay || __instance.screenCamera == null ||
                __instance.mouseHoverStar != null || __instance.mouseHoverPlanet != null ||
                __instance.mouseHoverHive != null || __instance.mouseHoverEnemyId != 0 ||
                StarmapFinderPatches.OverFinder(__instance))
                return;

            // The stock world-space ray is authoritative. When it misses, choose a
            // visible companion by screen distance, depth and then host ID.
            Vector3 mouse = Input.mousePosition;
            mouse.z = 0f;
            float nearestDistance = HoverPixels, nearestDepth = float.PositiveInfinity;
            int nearestId = int.MaxValue;
            MapMembers nearest = null;
            foreach (MapMembers map in Hosts.Values)
            {
                if (map.Merged || !ReferenceEquals(map.HostUI.starmap, __instance) || map.Companions == null) continue;
                int hostId = map.System.Host.id;
                foreach (UIStarmapStarObject companion in map.Companions)
                {
                    if (companion == null || !companion.gameObject.activeInHierarchy) continue;
                    Vector3 point = __instance.screenCamera.WorldToScreenPoint(companion.transform.localPosition);
                    float depth = point.z;
                    point.z = 0f;
                    float distance = (point - mouse).sqrMagnitude;
                    if (!PreferHover(distance, depth, hostId, nearestDistance, nearestDepth, nearestId)) continue;
                    nearest = map;
                    nearestDistance = distance;
                    nearestDepth = depth;
                    nearestId = hostId;
                }
            }
            if (nearest != null) __instance.mouseHoverStar = nearest.HostUI;
        }

        internal static bool PreferHover(float distance, float depth, int hostId, float bestDistance, float bestDepth, int bestHostId) =>
            depth >= 0.1f && distance < HoverPixels &&
            (distance < bestDistance ||
                distance == bestDistance && (depth < bestDepth || depth == bestDepth && hostId < bestHostId));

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

        private static void FrameGroup(PlanetData planet, StarData star, EnemyDFHiveSystem hive, Player player,
            ref double minDist, ref double maxDist)
        {
            if (planet != null || hive != null || player != null ||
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
                        HitOwners.Add(companion.gameObject, this);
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
                    Merged = true;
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
                    Merged = true;
                    return;
                }
                members.Update(GameMain.gameTick);
                Merged = ShouldMerge(Merged, members.Extent * MapScale, shown);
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
                    HitOwners.Remove(companion.gameObject);
                    companion.gameObject.SetActive(false);
                    if (companion.created) companion._Destroy();
                    else UnityEngine.Object.Destroy(companion.gameObject);
                }
                Companions = null;
            }
        }
    }
}
