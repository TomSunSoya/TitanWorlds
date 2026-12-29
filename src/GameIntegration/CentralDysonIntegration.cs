using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TitanWorlds.Generation;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using TitanWorlds.Validation;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    internal static class CentralDysonIntegration
    {
        internal const int PlanetOrbitClearance = 2200;
        internal const int InitialSwarmClearance = 500;
        private const float EditorScale = 0.00025f;

        private static readonly Dictionary<UIDysonEditor, EditorStars> EditorViews =
            new Dictionary<UIDysonEditor, EditorStars>();

        internal static int Install(Harmony harmony)
        {
            var patch = typeof(CentralDysonIntegration);
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(StarData), "get_dysonLumino"),
                postfix: PatchHelpers.Hook(patch, nameof(FinishLuminosity)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(DysonSphere), nameof(DysonSphere.Init), typeof(GameData), typeof(StarData)),
                postfix: PatchHelpers.Hook(patch, nameof(FinishInitialization)));
            harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIDysonEditor), "_OnLateUpdate"),
                postfix: PatchHelpers.Hook(patch, nameof(UpdateEditor)));
            var clearHook = PatchHelpers.Hook(patch, nameof(ClearEditor));
            foreach (string method in new[] { "OnViewStarChange", "_OnClose", "_OnDestroy" })
                harmony.Patch(PatchHelpers.DeclaredMethod(typeof(UIDysonEditor), method), prefix: clearHook);
            return 6;
        }

        internal static void DisposeAll()
        {
            foreach (EditorStars view in EditorViews.Values) view.Dispose();
            EditorViews.Clear();
        }

        // Single gate for the shared sphere: wide hosts and taken-over systems stay native.
        internal static bool TryGetSharedSphere(StarData star, out CentralMultiStarSystem system) =>
            CentralMultiStarRuntime.TryGet(star, out system) && system.SharesSphere && !system.TakenOver;

        internal static void FinishLuminosity(StarData __instance, ref float __result)
        {
            if (TryGetSharedSphere(__instance, out CentralMultiStarSystem system))
                __result = (float)system.Contract.DysonLumino;
        }

        internal static CentralMultiStarSystem SphereSystem(DysonSphere sphere) =>
            TryGetSharedSphere(sphere.starData, out CentralMultiStarSystem system) ? system : null;

        internal static void FinishInitialization(DysonSphere __instance)
        {
            if (!CentralMultiStarRuntime.TryGet(__instance.starData, out CentralMultiStarSystem system))
            {
                ApplyDesignedSingle(__instance, P2Runtime.ContractFor(__instance.starData?.galaxy));
                return;
            }
            if (!system.SharesSphere || system.TakenOver) return;
            ModeConfig mode = Configs.freeMode;
            ApplySystem(__instance, system.Contract, mode.solarSailEnergyPerTick, mode.dysonNodeEnergyPerTick,
                mode.dysonFrameEnergyPerTick, mode.dysonShellEnergyPerTick);
        }

        // Both new games and imports call DysonSphere.Init before the first
        // layer/swarm is created or read. Never resize an imported layer or sail orbit.
        internal static void ApplyDesignedSingle(DysonSphere sphere, P2Contract world)
        {
            var star = sphere.starData;
            if (star == null || world?.UsesDesignerDysonLimitsFor(star.id) != true) return;
            // A non-Master natural save has no stellar census. Its v12 edits
            // retain the native star and can change only the planetary system.
            bool nativeSingle = world.Master == null && world.Upgrades?.Extended == true &&
                world.Galactic == null && world.Central == null && star.id > 1 &&
                world.Edits?.For(star.id)?.Members.Length == 0;
            P2Contract.Require(nativeSingle || world.Galactic?.ForHost(star.id)?.Count == 1,
                "designer.dyson", "The edited host is missing its central Dyson system.");
            var radii = SingleOrbitLimits(star, world.Stars[star.index]);
            sphere.minOrbitRadius = radii.Minimum;
            sphere.maxOrbitRadius = radii.Maximum;
            sphere.defOrbitRadius = radii.Default;
        }

        private static double SingleMinimum(StarData star)
        {
            float native = Math.Max(4000f, star.physicsRadius * 1.5f);
            if (star.type == EStarType.GiantStar) native *= 0.6f;
            double surface = Math.Max(star.physicsRadius, (double)star.acdiskRadius * 800);
            return Math.Ceiling(Math.Max(Math.Max(4000f, native), surface + SizeOrbitPlanner.SurfaceGap) / 100) * 100;
        }

        // Settle adds SurfaceGap outside this boundary. Reserve the same 1,000
        // units of usable orbit width as the central planner, plus native avoidance.
        internal static double SinglePlanetBoundary(StarData star) =>
            SingleMinimum(star) + CentralMultiStarContract.RequiredDysonInterval +
                PlanetOrbitClearance - SizeOrbitPlanner.SurfaceGap;

        internal static (float Minimum, float Maximum, float Default) SingleOrbitLimits(StarData star, StarContract planets)
        {
            CentralMultiStarContract.ReadPlanetLimits(planets, true, out double orbitAu, out double edgeAu);
            float avoid = (float)(orbitAu * SizeOrbitPlanner.UnitsPerAu);
            float native = (float)(star.dysonRadius * SizeOrbitPlanner.UnitsPerAu);
            double nativeMax = Math.Round(native * 2f / 100f) * 100;
            double maximum = Math.Floor(Math.Min(nativeMax, Math.Min(avoid - PlanetOrbitClearance,
                edgeAu * SizeOrbitPlanner.UnitsPerAu - SizeOrbitPlanner.SurfaceGap)));
            double minimum = SingleMinimum(star);
            if (!(minimum >= 4000 && maximum - minimum >= InitialSwarmClearance))
                throw new TitanWorldsGenerationException("Designer", $"host {star.id} dyson.radius",
                    "The starting Dyson layer and swarm do not fit between the star and its first planet group.");
            double preferred = Math.Round(native / 100f) * 100;
            return ((float)minimum, (float)maximum,
                (float)Math.Max(minimum + InitialSwarmClearance, Math.Min(maximum, preferred)));
        }

        internal static void ApplySystem(DysonSphere sphere, CentralMultiStarContract contract,
            long sailUnit, long nodeUnit, long frameUnit, long shellUnit)
        {
            var radii = OrbitLimits(contract.MinimumDysonAu, contract.MaximumDysonAu,
                sphere.defOrbitRadius, sphere.avoidOrbitRadius);
            sphere.minOrbitRadius = radii.Minimum;
            sphere.maxOrbitRadius = radii.Maximum;
            sphere.defOrbitRadius = radii.Default;
            sphere.gravity = (float)(86646732.73933044 * (double)contract.TotalMass) * 4f;

            // Scale the stock units once, from the exact sum of member thousandths.
            int milli = CentralDysonEnergy.ToLuminosityMilli((float)contract.DysonLumino);
            sphere.energyGenPerSail = CentralDysonEnergy.ScaleUnit(sailUnit, milli);
            sphere.energyGenPerNode = CentralDysonEnergy.ScaleUnit(nodeUnit, milli);
            sphere.energyGenPerFrame = CentralDysonEnergy.ScaleUnit(frameUnit, milli);
            sphere.energyGenPerShell = CentralDysonEnergy.ScaleUnit(shellUnit, milli);
        }

        internal static (float Minimum, float Maximum, float Default) OrbitLimits(double minimumAu,
            double maximumAu, float nativeDefault, float avoidOrbit)
        {
            double minimum = Math.Ceiling(minimumAu * GalaxyData.AU);
            double maximum = Math.Floor(maximumAu * GalaxyData.AU);
            if (!(minimum >= 4000) || !(maximum <= avoidOrbit - PlanetOrbitClearance + 0.05) ||
                !(maximum - minimum >= InitialSwarmClearance))
                throw new TitanWorldsGenerationException("Central multi-star", "dyson.radius",
                    "The frozen Dyson interval has no safe native starting layer and swarm orbit.");
            return ((float)minimum, (float)maximum,
                (float)Math.Max(minimum + InitialSwarmClearance, Math.Min(maximum, nativeDefault)));
        }

        private static void UpdateEditor(UIDysonEditor __instance)
        {
            if (!TryGetSharedSphere(__instance.selection?.viewStar, out CentralMultiStarSystem system))
            {
                ClearEditor(__instance);
                return;
            }
            if (!EditorViews.TryGetValue(__instance, out EditorStars view) || !ReferenceEquals(view.System, system))
            {
                ClearEditor(__instance);
                view = new EditorStars(__instance, system);
                EditorViews.Add(__instance, view);
            }
            if (!view.Available) return;
            long tick = GameMain.gameTick;
            if (view.HasTick && view.LastTick == tick) return;
            view.LastTick = tick;
            view.HasTick = true;
            system.Contract.WritePositions(tick, view.Offsets);
            for (int i = 0; i < view.Offsets.Length; i++)
            {
                MasterVector point = view.Offsets[i] * (GalaxyData.AU * EditorScale);
                view.Transforms[i].localPosition = view.Center + new Vector3((float)point.X, (float)point.Y, (float)point.Z);
            }
        }

        private static void ClearEditor(UIDysonEditor __instance)
        {
            if (!EditorViews.TryGetValue(__instance, out EditorStars view)) return;
            EditorViews.Remove(__instance);
            view.Dispose();
        }

        private sealed class EditorStars : IDisposable
        {
            private readonly Material[] _materials;
            internal CentralMultiStarSystem System { get; }
            internal Transform[] Transforms { get; }
            internal MasterVector[] Offsets { get; }
            internal Vector3 Center { get; }
            internal bool Available { get; private set; }
            internal bool HasTick { get; set; }
            internal long LastTick { get; set; }

            internal EditorStars(UIDysonEditor editor, CentralMultiStarSystem system)
            {
                System = system;
                StarData[] members = system.VisualMembers;
                Transforms = new Transform[members.Length];
                Offsets = new MasterVector[members.Length];
                _materials = new Material[members.Length];
                Renderer source = editor.starRenderer;
                Mesh mesh = source == null ? null : source.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null || editor.starMats == null) return;
                Transforms[0] = source.transform;
                Center = source.transform.localPosition;
                try
                {
                    for (int i = 1; i < members.Length; i++)
                    {
                        Material material = editor.starMats.GetInstMaterial(members[i]);
                        if (material == null)
                            throw new InvalidOperationException("The native editor star material is unavailable.");
                        _materials[i] = material;
                        if (members[i].type == EStarType.GiantStar)
                        {
                            material.SetFloat("_NoiseTile", material.GetFloat("_NoiseTile") * 3f);
                            material.SetFloat("_ChaosTile", material.GetFloat("_ChaosTile") / 3f);
                        }
                        var item = new GameObject("Titan Worlds Dyson member " + (char)('A' + i), typeof(MeshFilter), typeof(MeshRenderer));
                        Transforms[i] = item.transform;
                        item.layer = source.gameObject.layer;
                        item.transform.SetParent(source.transform.parent, false);
                        item.transform.localRotation = source.transform.localRotation;
                        item.transform.localScale = members[i].viewRadius * (2 * EditorScale) * Vector3.one;
                        item.GetComponent<MeshFilter>().sharedMesh = mesh;
                        item.GetComponent<MeshRenderer>().sharedMaterial = material;
                    }
                    Available = true;
                }
                catch (Exception error)
                {
                    Dispose();
                    TitanWorldsPlugin.SafeLogWarning("Central stellar display in the Dyson editor is unavailable: " + error.Message);
                }
            }

            public void Dispose()
            {
                if (Transforms[0] != null) Transforms[0].localPosition = Center;
                for (int i = 1; i < Transforms.Length; i++)
                {
                    if (Transforms[i] != null)
                    {
                        Transforms[i].gameObject.SetActive(false);
                        UnityEngine.Object.Destroy(Transforms[i].gameObject);
                    }
                    if (_materials[i] != null) UnityEngine.Object.Destroy(_materials[i]);
                    Transforms[i] = null;
                    _materials[i] = null;
                }
                Available = false;
            }
        }
    }
}
