using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;

namespace TitanWorlds.Performance
{
    // End-of-frame diagnostic run only. Never attach observers to protected render,
    // upload, factory, or simulation helpers in order to time them.
    internal sealed partial class PerformanceProbePlugin
    {
        private IEnumerator TravelAcceptance(bool travel)
        {
            Check(GameMain.localPlanet != null && (!travel || GameMain.localPlanet.id == 103), "local world ready");
            var ui = UIRoot.instance.uiGame;
            var f = GameMain.localPlanet.factory;
            var measurements = new List<object>();
            Record("trip", measurements);
            for (int i = 0; i < 5; i++) yield return new WaitForEndOfFrame();
            if (travel) CheckDisplay(f, "origin");
            yield return InspectView("surface", measurements);
            yield return InspectView("far", measurements);

            GameMain.Pause();
            try
            {
                for (int i = 0; i < 4; i++) yield return null;
                long t = GameMain.gameTick;
                double t0 = Now;
                int frame = Time.frameCount;
                while (Now - t0 < 2.0) yield return null;
                Check(GameMain.gameTick == t && Time.frameCount > frame, "simulation stopped while rendering continued");
                measurements.Add(new { kind = "pause", start = t, end = GameMain.gameTick,
                    frames = Time.frameCount - frame, seconds = Now - t0 });
            }
            finally { GameMain.Resume(); }
            long resumed = GameMain.gameTick;
            double wait = Now;
            while (GameMain.gameTick < resumed + 30)
            {
                if (Now - wait > 15) throw new TimeoutException("resume");
                yield return null;
            }
            measurements.Add(new { kind = "resume", start = resumed, end = GameMain.gameTick, seconds = Now - wait });
            double opened = Now;
            ui.OpenStarmapWithCurrentLocation();
            while (!ui.starmap.isFullOpened || !ui.starmap.starmapScreenUI.activeInHierarchy)
            {
                if (Now - opened > 20) throw new TimeoutException("open star map");
                yield return null;
            }
            double active = Now;
            int frame0 = Time.frameCount;
            while (Now - active < 3) yield return null;
            double closing = Now;
            ui.ShutStarmapImmediately();
            while (ui.starmap.isFullOpened || ui.starmap.starmapScreenUI.activeInHierarchy)
            {
                if (Now - closing > 20) throw new TimeoutException("close star map");
                yield return null;
            }
            measurements.Add(new { kind = "starmap", openSeconds = active - opened, closeSeconds = Now - closing,
                visibleSeconds = closing - active, frames = Time.frameCount - frame0 });
            yield return InspectView("surface", measurements);
            if (!travel)
            {
                Record("viewFeatures", BuildFeatureAudit());
                CheckWorldAudit();
                yield break;
            }
            var before = ScanPlanet(f, 103, "tour", "start");
            yield return TravelLeg(211, measurements);
            var first = ScanPlanet(f, 103, "tour", "remote-start");
            long begin = GameMain.gameTick;
            wait = Now;
            while (GameMain.gameTick < begin + 900)
            {
                if (Now - wait > 90) throw new TimeoutException("remote simulation");
                yield return null;
            }
            var second = ScanPlanet(f, 103, "tour", "remote-end");
            Check(first.Cycles > before.Cycles && second.Cycles > first.Cycles, "production continues while away");
            measurements.Add(new { kind = "remote", planet = 103, start = begin, end = GameMain.gameTick,
                departureCycles = before.Cycles, firstCycles = first.Cycles, lastCycles = second.Cycles });
            yield return TravelLeg(103, measurements);
            var updated = ScanPlanet(GameMain.localPlanet.factory, 103, "tour", "return");
            Check(updated.StructureFingerprint == before.StructureFingerprint &&
                  updated.ConnectionsFingerprint == before.ConnectionsFingerprint &&
                  updated.Entities == before.Entities && updated.Cycles > second.Cycles, "same factory structure on return");
            measurements.Add(new { kind = "revisit", entities = updated.Entities, cycles = updated.Cycles,
                before.StructureFingerprint, before.ConnectionsFingerprint });
            Record("tripFeatures", BuildFeatureAudit());
            CheckWorldAudit();
        }

        private IEnumerator InspectView(string preset, List<object> observations)
        {
            cfg.CameraPreset = preset;
            yield return ApplyCamera();
            int startFrame = Time.frameCount;
            long startTick = GameMain.gameTick;
            double start = Now, prev = start;
            var durations = new List<double>();
            bool frameTiming = FrameTimingManager.IsFeatureEnabled();
            var gpu = new List<double>();
            var timings = new FrameTiming[1];
            ulong previous = 0;
            int generation0 = GC.CollectionCount(0);
            while (Now - start < 10)
            {
                yield return new WaitForEndOfFrame();
                double current = Now;
                durations.Add((current - prev) * 1000);
                prev = current;
                if (frameTiming)
                {
                    FrameTimingManager.CaptureFrameTimings();
                    if (FrameTimingManager.GetLatestTimings(1, timings) != 0 &&
                        timings[0].frameStartTimestamp != previous && timings[0].gpuFrameTime > 0)
                    {
                        previous = timings[0].frameStartTimestamp;
                        gpu.Add(timings[0].gpuFrameTime);
                    }
                }
            }
            var camera = Camera.main;
            Check(camera != null && camera.isActiveAndEnabled && durations.Count > 10, "active camera and rendered frames", preset);
            durations.Sort();
            gpu.Sort();
            observations.Add(new { kind = "view", preset, frameTiming, validGpuFrames = gpu.Count,
                gpuP50Ms = gpu.Count > 0 ? (double?)gpu[gpu.Count / 2] : null, screenWidth = Screen.width, screenHeight = Screen.height,
                frames = Time.frameCount - startFrame, ticks = GameMain.gameTick - startTick, seconds = prev - start,
                cameraPosition = new[] { camera.transform.position.x, camera.transform.position.y, camera.transform.position.z },
                gc0 = GC.CollectionCount(0) - generation0, p50Ms = durations[durations.Count / 2],
                p95Ms = durations[durations.Count * 95 / 100], p99Ms = durations[durations.Count * 99 / 100] });
        }

        private IEnumerator TravelLeg(int id, List<object> observations)
        {
            PlanetData p = GameMain.galaxy.PlanetById(id);
            var sail = GameMain.mainPlayer.controller.actionSail;
            var changes = new List<object>();
            var type = typeof(PlanetModelingManager);
            var modelPlanet = AccessTools.Field(type, "currentModelingPlanet");
            var modelStage = AccessTools.Field(type, "currentModelingStage");
            var factoryPlanet = AccessTools.Field(type, "currentFactingPlanet");
            var factoryStage = AccessTools.Field(type, "currentFactingStage");
            int previousModel = -1, previousFactory = -1;
            bool loaded = p.factoryLoaded;
            var start = Now;
            double entered = -1, starReady = -1, localized = -1, ready = -1, visible = -1, landed = -1;
            int frame0 = Time.frameCount;
            int gc0 = GC.CollectionCount(0);
            long tick = GameMain.gameTick;
            sail.StartFastTravelToPlanet(p);
            do
            {
                yield return new WaitForEndOfFrame();
                double t = Now - start;
                if (t > 180) throw new TimeoutException("travel leg " + id);
                int model = modelPlanet.GetValue(null) == p ? (int)modelStage.GetValue(null) : -1;
                int factory = factoryPlanet.GetValue(null) == p ? (int)factoryStage.GetValue(null) : -1;
                if (model != previousModel || factory != previousFactory)
                {
                    changes.Add(new { t, model, factory, frame = Time.frameCount - frame0 });
                    previousModel = model;
                    previousFactory = factory;
                }
                if (entered < 0 && GameMain.localStar == p.star) entered = t;
                if (starReady < 0 && p.star.loaded) starReady = t;
                if (localized < 0 && GameMain.localPlanet == p) localized = t;
                if (ready < 0 && p.factoryLoaded) ready = t;
                if (GameMain.localPlanet != p) continue;
                if (visible < 0 && Camera.main != null && Camera.main.isActiveAndEnabled && p.loaded &&
                    p.meshRenderers != null && p.meshRenderers.Any(r => r != null && r.isVisible && r.enabled))
                {
                    // A measurable proxy for the first rendered local frame. Surface
                    // renderers can be visible in other cameras, so keep it distinct
                    // from the point where input and simulation are ready.
                    visible = t;
                }
                if (visible >= 0 && !sail.fastTravelling && !GameMain.isLoading && !GameMain.isPaused && GameMain.isRunning && p.factoryLoaded && p.factory != null &&
                    GameMain.mainPlayer.controller != null && UIMessageBox.activeCount == 0)
                {
                    landed = t;
                    break;
                }
            } while (true);
            long atRest = GameMain.gameTick;
            for (int i = 0; i < 20; i++) yield return null;
            Check(GameMain.gameTick > atRest && visible >= 0 && ready >= 0 && localized >= 0 && entered >= 0,
                "loaded visible system and advancing after arrival", id.ToString());
            observations.Add(new { kind = "travel", planet = id, wasFactoryLoaded = loaded, entered,
                starReady, localized, ready, visible, landed, firstTick = tick, arrivalTick = atRest,
                frames = Time.frameCount - frame0, gc0 = GC.CollectionCount(0) - gc0, changes });
            CheckDisplay(p.factory, "arrival-" + id);
        }

        private void CheckDisplay(PlanetFactory f, string where)
        {
            int models = 0, collisions = 0, badModels = 0, badCollisions = 0, broken = 0;
            int machines = 0, belts = 0, stations = 0, sorters = 0;
            for (int i = 1; i < f.entityCursor; i++)
            {
                var entity = f.entityPool[i];
                if (entity.id != i) continue;
                if (entity.beltId > 0) belts++;
                if (entity.inserterId > 0) sorters++;
                if (entity.protoId != 2302 && entity.protoId != 2304 && entity.stationId <= 0) continue;
                if (entity.stationId > 0) stations++;
                else
                {
                    machines++;
                    if (entity.assemblerId <= 0 || f.factorySystem.assemblerPool[entity.assemblerId].entityId != i) broken++;
                }
                if (entity.modelId > 0) models++;
                else badModels++;
                if (entity.colliderId > 0) collisions++;
                else badCollisions++;
            }
            int terrain = f.planet.meshColliders.Count(c => c != null && c.enabled && c.sharedMesh != null);
            Check(terrain > 0 && f.planet.meshRenderers.Any(r => r != null && r.enabled), "terrain meshes live", where);
            var map = f.blockContainer;
            int entries = map.cursor;
            Check(entries > 0 && map.computeBuffer != null, "live map buffer", where);
            var readback = new MiniBlock[entries];
            map.computeBuffer.GetData(readback, 0, 0, entries);
            var expected = MemoryMarshal.AsBytes(new ReadOnlySpan<MiniBlock>(map.blockPool, 0, entries));
            var actual = MemoryMarshal.AsBytes(new ReadOnlySpan<MiniBlock>(readback));
            bool same = expected.SequenceEqual(actual);
            Record("display." + where, new { f.planet.id, entities = f.entityCount, machines, belts, sorters, stations,
                models, collisions, badModels, badCollisions, broken, terrain, entries, bytes = actual.Length, gpuMatches = same });
            Check(same, "GPU map buffer byte equality", where);
            Check(badModels == 0 && badCollisions == 0 && broken == 0 && stations > 0 &&
                (f.planet.id != 103 || (machines >= 304 && belts > 0 && sorters > 0)),
                "loaded display, collision and assembly links", where);
        }
    }
}
