using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.GameIntegration
{
    // Verified 29151 and 29659. The loading screen waits at GameLoader frame 7 until the entire
    // local star has loaded, even when the factory beneath it is already ready.
    internal static class LoadingPerformance
    {
        private sealed class DrawCounts
        {
            internal int Main;
            internal int Map;
        }

        private static readonly ConditionalWeakTable<FactoryModel, DrawCounts> Counts =
            new ConditionalWeakTable<FactoryModel, DrawCounts>();
        private static Action advance;
        private static bool advancing;

        internal static int Install(Harmony harmony)
        {
            if (TitanWorldsPlugin.Identity?.ExactAssemblyMatched != true) return 0;
            var type = typeof(LoadingPerformance);
            var step = PatchHelpers.DeclaredMethod(typeof(PlanetModelingManager), "ModelingPlanetCoroutine", Type.EmptyTypes);
            advance = (Action)step.CreateDelegate(typeof(Action));
            harmony.Patch(step, postfix: PatchHelpers.Hook(type, nameof(AfterModelStep)));
            PatchHelpers.Prefix(harmony, typeof(FactoryModel), nameof(FactoryModel.DrawInstancedBatches), type, nameof(DrawFactory));
            PatchHelpers.Prefix(harmony, typeof(FactoryModel), "DrawMinimapBatches", type, nameof(DrawMap));
            return 3 + DenseFactoryPerformance.Install(harmony);
        }

        internal static bool Owns(PlanetData planet) =>
            TitanWorldsPlugin.ExactBuildMatched && !DSPGame.IsMenuDemo &&
            P2Runtime.CurrentContract != null && planet.galaxy == GameMain.galaxy &&
            ReferenceEquals(P2Runtime.CurrentContract, P2Runtime.ContractFor(planet.galaxy));

        private static bool Waiting(FactoryModel model)
        {
            if (!GameMain.isLoading || GameMain.isRunning || GameMain.gameTick <= 0) return false;
            var planet = model.planet;
            if (planet == null || planet != GameMain.localPlanet || planet.factoryModel != model ||
                !planet.factoryLoaded || planet.factory == null || planet.star?.planets == null ||
                !Owns(planet)) return false;

            // Resume normal drawing throughout the last body's modeling pass.
            // Waiting until star.loaded leaves too few frames for initial camera culling.
            var star = planet.star;
            int pending = 0;
            for (int i = 0; i < star.planetCount; i++)
                if (!star.planets[i].loaded && ++pending == 2) return true;
            return false;
        }

        // Allow each path to initialize its buffers. Never suppress explicit
        // renders, readiness transitions or the first playable frame.
        private static bool DrawFactory(FactoryModel __instance, bool forceRender) =>
            forceRender || !Waiting(__instance) || Counts.GetOrCreateValue(__instance).Main++ < 2;

        private static bool DrawMap(FactoryModel __instance) =>
            !Waiting(__instance) || Counts.GetOrCreateValue(__instance).Map++ < 2;

        // Only advance the existing mesh/seam loop. Do not dequeue another planet,
        // render the height map, or run a factory load or completion callback early.
        private static void AfterModelStep(ref PlanetData ___currentModelingPlanet, ref int ___currentModelingStage)
        {
            if (advancing || ___currentModelingStage != 2 || !GameMain.isRunning ||
                GameMain.isLoading || GameMain.isPaused || GameMain.localPlanet != null) return;
            var planet = ___currentModelingPlanet;
            if (planet == null || !planet.wanted || planet.star == null ||
                planet.star != GameMain.localStar || planet.star.loaded || !Owns(planet)) return;

            double budget = Math.Min(0.006, Time.unscaledDeltaTime * 0.08);
            if (budget < 0.002) return;
            long start = Stopwatch.GetTimestamp();
            long allowance = (long)(Stopwatch.Frequency * budget);
            advancing = true;
            try
            {
                for (int i = 0; i < 3 && ___currentModelingStage == 2 &&
                    ___currentModelingPlanet == planet && planet.wanted; i++)
                {
                    if (Stopwatch.GetTimestamp() - start >= allowance) break;
                    advance();
                }
            }
            finally { advancing = false; }
        }
    }
}
