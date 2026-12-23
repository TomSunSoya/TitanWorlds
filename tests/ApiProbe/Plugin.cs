using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx;
using HarmonyLib;
using TitanWorlds.Api;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ApiProbe
{
    // Drives CentralSystems in game. Does nothing unless the game starts with --tw-api-probe.
    //  1. A new game whose birth system is a central binary 3 AU apart, Dark Fog on (settings and descriptor through
    //     TitanWorlds' own types, as its new-game screen builds them).
    //  2. In a UniverseGen.CreateGalaxy postfix after TitanWorlds' own (what the core does): TakeOver per host, then the
    //     members become galaxy stars (index, id, astroId, galaxy, stars, starCount, astrosData, star graph).
    //  3. HostStarIds, Members and Positions against TitanWorlds' own contract and kinematics, from the main thread and a
    //     worker; play 150 s; save; reload the save; play; screenshots; quit.
    // Every line the checks write starts with API_PROBE; a failed check is API_PROBE FAIL.
    [BepInPlugin("tw.apiprobe", "TitanWorlds API probe", "0.1.0")]
    [BepInDependency("net.titanworlds.plugin")]
    public class Plugin : BaseUnityPlugin
    {
        private const string Flag = "--tw-api-probe";
        // Second flag: no TakeOver and no append, to see what TitanWorlds alone triggers.
        private const string PlainFlag = "--tw-api-probe-plain";
        private static bool _plain;
        private const int Seed = 4242, Stars = 24;
        private const double SeparationAu = 3.0;
        private const string SaveName = "tw-api-probe";
        private const float PlaySeconds = 150f;
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        private static Plugin _self;
        private static int _failures, _exceptions;
        private static bool _append;
        private static string _out;

        private void Awake()
        {
            if (!Environment.GetCommandLineArgs().Contains(Flag)) return;
            _self = this;
            _plain = Environment.GetCommandLineArgs().Contains(PlainFlag);
            _out = Path.Combine(Paths.BepInExRootPath, "apiprobe");
            Directory.CreateDirectory(_out);
            DSPGame.backgroundPause = false;
            Application.logMessageReceivedThreaded += (text, stack, type) =>
            {
                if (type != LogType.Exception) return;
                Interlocked.Increment(ref _exceptions);
                Log("EXCEPTION " + text + "\n" + stack);
            };
            new Harmony("tw.apiprobe").PatchAll(typeof(Patches));
            StartCoroutine(Run());
        }

        private static void Log(string text) => _self.Logger.LogInfo("API_PROBE " + text);

        private static void Check(bool ok, string what)
        {
            if (!ok) _failures++;
            _self.Logger.LogInfo("API_PROBE " + (ok ? "ok   " : "FAIL ") + what);
        }

        private static class Patches
        {
            // After TitanWorlds' own postfix (and any other), as the core's will run.
            [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter("net.titanworlds.plugin")]
            [HarmonyPatch(typeof(UniverseGen), nameof(UniverseGen.CreateGalaxy))]
            private static void AfterCreateGalaxy(GalaxyData __result)
            {
                if (_append && __result != null) TakeOverAndAppend(__result);
            }
        }

        // What the core does after generation and load.
        private static void TakeOverAndAppend(GalaxyData galaxy)
        {
            IReadOnlyList<int> hosts = CentralSystems.HostStarIds(galaxy);
            int generated = galaxy.starCount;
            Log($"CreateGalaxy: {generated} stars, hosts [{string.Join(",", hosts)}], generated count {CentralSystems.GeneratedStarCount(galaxy)}");
            if (hosts.Count == 0) return;
            var added = new List<(int Host, int K, StarData Member)>();
            foreach (int host in hosts)
            {
                CentralSystems.TakeOver(galaxy, host);
                IReadOnlyList<StarData> members = CentralSystems.Members(galaxy, host);
                for (int k = 0; k < members.Count; k++) added.Add((host, k, members[k]));
            }
            var stars = new StarData[generated + added.Count];
            Array.Copy(galaxy.stars, stars, generated);
            var positions = new Dictionary<int, VectorLF3[]>();
            int count = generated;
            if (galaxy.astrosData.Length < (generated + added.Count + 1) * 100)
                Array.Resize(ref galaxy.astrosData, (generated + added.Count + 1) * 100);
            foreach (var (host, k, member) in added)
            {
                StarData h = galaxy.StarById(host);
                if (!positions.TryGetValue(host, out VectorLF3[] at))
                    positions[host] = at = new VectorLF3[CentralSystems.Members(galaxy, host).Count];
                CentralSystems.Positions(galaxy, host, 0, at);
                member.galaxy = galaxy;
                member.index = count;
                member.id = count + 1;
                member.position = h.position;
                member.uPosition = at[k];
                member.planets = new PlanetData[0];
                member.planetCount = 0;
                member.hiveAstroOrbits = Enumerable.Range(0, 8).Select(_ => new AstroOrbitData()).ToArray();
                stars[count++] = member;
                ref AstroData slot = ref galaxy.astrosData[member.astroId];
                slot.id = member.astroId;
                slot.type = EAstroType.Star;
                slot.uPos = slot.uPosNext = member.uPosition;
                slot.uRot = slot.uRotNext = Quaternion.identity;
                slot.uRadius = member.physicsRadius;
            }
            galaxy.stars = stars;
            galaxy.starCount = count;
            UniverseGen.CreateGalaxyStarGraph(galaxy);
            Log($"appended {added.Count} members: starCount {galaxy.starCount}, generated count {CentralSystems.GeneratedStarCount(galaxy)}");
        }

        private IEnumerator Run()
        {
            yield return new WaitUntil(() => VFPreload.done && UIRoot.instance != null && UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active);
            yield return new WaitForSecondsRealtime(2);

            GameDesc desc = null;
            try { desc = PrepareNewGame(); }
            catch (Exception error) { Fatal("preparing the new game: " + error); }
            if (desc == null) yield break;
            Log("starting the new game");
            DSPGame.StartGameSkipPrologue(desc);
            yield return WaitLoaded(300);
            if (!Loaded()) { Fatal("the new game did not load"); yield break; }
            yield return new WaitForSecondsRealtime(10);

            Inspect("new game");
            DumpAbnormal("new game");
            yield return Capture("surface");
            float end = Time.realtimeSinceStartup + PlaySeconds;
            while (Time.realtimeSinceStartup < end)
            {
                yield return new WaitForSecondsRealtime(10);
                Compare("playing");
            }
            yield return Starmap("starmap");

            Log("saving");
            bool saved = GameSave.SaveCurrentGame(SaveName);
            Check(saved, "the save succeeded");
            string path = GameSave.SavePath(SaveName);
            Check(File.Exists(path) && File.Exists(path + ".twmeta"), "the save and its metadata exist");

            Log("reloading the save");
            _append = !_plain;
            DSPGame.StartGame(SaveName);
            yield return new WaitForSecondsRealtime(5);
            yield return WaitLoaded(300);
            if (!Loaded()) { Fatal("the save did not load"); yield break; }
            yield return new WaitForSecondsRealtime(10);
            Inspect("reloaded");
            DumpAbnormal("reloaded");
            for (int i = 0; i < 3; i++)
            {
                yield return new WaitForSecondsRealtime(10);
                Compare("reloaded");
            }
            yield return Capture("reloaded");
            DumpAbnormal("end");
            Log($"done: {_failures} failed checks, {_exceptions} exceptions");
            Quit();
        }

        private static GameDesc PrepareNewGame()
        {
            Assembly tw = typeof(CentralSystems).Assembly;
            Type hooks = tw.GetType("TitanWorlds.GameIntegration.GalaxySetupHooks", true);
            var settings = NewGameSettings.CreateNewGeneration(true);
            settings.Mode = GenerationMode.Master;
            settings.Expanded = true;
            settings.Seed = Seed;
            settings.StarCount = Stars;
            MasterDesign master = MasterDesign.CreateGalacticTemplate(2);
            master.Orbits[0].SeparationAu = SeparationAu;
            foreach (MasterStar star in master.Stars) star.Layout.GeneratorVersionStamp = settings.Layout.GeneratorVersionStamp;
            settings.Master = master;
            FrozenNewGameSettings frozen = settings.Freeze();

            var original = new GameDesc();
            original.SetForNewGame(UniverseGen.algoVersion, Seed, Stars, 1, 1f);
            original.isPeaceMode = false;
            original.combatSettings.SetDefault();

            // The preview the new-game screen runs; it also stamps the fingerprint the start checks.
            _append = !_plain;
            object setup = Activator.CreateInstance(hooks.GetNestedType("Setup", All), true);
            var create = new Func<GameDesc, GalaxyData>(UniverseGen.CreateGalaxy);
            hooks.GetMethod("GeneratePreview", All).Invoke(null, new object[] { original, frozen, setup, null, create });
            var descriptor = (GameDesc)setup.GetType().GetField("PreviewDescriptor", All).GetValue(setup);
            Check(descriptor != null, "the preview produced a descriptor");

            Type selectionType = hooks.GetNestedType("Selection", All);
            object selection = Activator.CreateInstance(selectionType, All, null, new object[] { frozen, null, false }, null);
            object table = hooks.GetField("Selections", All).GetValue(null);
            table.GetType().GetMethod("Add").Invoke(table, new[] { descriptor, selection });
            return descriptor;
        }

        private static bool Loaded()
        {
            PlanetData planet = GameMain.localPlanet;
            return GameMain.isRunning && planet != null && planet.loaded && planet.factoryLoaded;
        }

        private static IEnumerator WaitLoaded(float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!Loaded() && Time.realtimeSinceStartup < end) yield return null;
        }

        // ---- Checks -------------------------------------------------------------

        // TitanWorlds' own record of the system (internal type, so by reflection).
        private static object System(GalaxyData galaxy, int host)
        {
            Type runtime = typeof(CentralSystems).Assembly.GetType("TitanWorlds.GameIntegration.CentralMultiStarRuntime", true);
            MethodInfo tryGet = runtime.GetMethods(All).First(m => m.Name == "TryGet" && m.GetParameters().Length == 3 &&
                m.GetParameters()[1].ParameterType == typeof(int));
            object[] args = { galaxy, host, null };
            return (bool)tryGet.Invoke(null, args) ? args[2] : null;
        }

        // Every triggered abnormality of the game's runtime data, with its determinator and parameters.
        private static void DumpAbnormal(string stage)
        {
            var data = GameMain.data.abnormalData;
            int n = 0;
            for (int id = 1; id < 100; id++)
                for (int i = 0; i < 30; i++)
                {
                    AbnormalityRuntimeData r = data.runtimeDatas[id * 30 + i];
                    if (r.protoId <= 0) continue;
                    n++;
                    AbnormalityProto proto = LDB.abnormalities.Select(r.protoId);
                    Log($"{stage}: ABNORMAL proto {r.protoId} {proto?.DeterminatorName} params [{string.Join(",", proto?.DeterminatorParams ?? new long[0])}] " +
                        $"tick {r.triggerTime} evidences [{string.Join(",", r.evidences ?? new long[0])}]");
                }
            Log($"{stage}: {n} abnormalities, checkVersion {data.checkVersion}");
        }

        private static void Inspect(string stage)
        {
            if (_plain) { Compare(stage); return; }
            GalaxyData galaxy = GameMain.galaxy;
            IReadOnlyList<int> hosts = CentralSystems.HostStarIds(galaxy);
            // The galactic template also draws multi-star systems elsewhere; the birth system is host 1.
            Check(hosts.Contains(1) && hosts.SequenceEqual(hosts.OrderBy(i => i)), $"{stage}: hosts ascending, birth system among them ({string.Join(",", hosts)})");
            int host = 1;
            int appended = hosts.Sum(h => CentralSystems.Members(galaxy, h).Count);
            IReadOnlyList<StarData> members = CentralSystems.Members(galaxy, host);
            Check(members.Count == 2, $"{stage}: two members");
            Check(CentralSystems.IsTakenOver(galaxy, host), $"{stage}: taken over");
            Check(CentralSystems.GeneratedStarCount(galaxy) == Stars && galaxy.starCount == Stars + appended && galaxy.stars.Length == Stars + appended,
                $"{stage}: generated {CentralSystems.GeneratedStarCount(galaxy)}, starCount {galaxy.starCount}, stars {galaxy.stars.Length}");
            for (int i = 0; i < members.Count; i++)
            {
                StarData member = members[i];
                Check(member.galaxy == galaxy && member.index >= Stars && ReferenceEquals(galaxy.stars[member.index], member) &&
                    member.id == member.index + 1 && member.astroId == member.id * 100, $"{stage}: member {i} is galaxy star {member.id}");
            }
            if (members.Count == 2)
            {
                double apartAu = (members[0].uPosition - members[1].uPosition).magnitude / 40000.0;
                Check(Math.Abs(apartAu - SeparationAu) < 0.2, $"{stage}: members {apartAu:F3} AU apart (asked {SeparationAu})");
            }
            Check(GameMain.localStar != null && GameMain.localStar.id == host, $"{stage}: the local star is the host");
            Check(GameMain.data.dysonSpheres.Length == galaxy.starCount, $"{stage}: a sphere slot per galaxy star ({GameMain.data.dysonSpheres.Length})");
            var sims = GameMain.universeSimulator.starSimulators;
            Check(sims.Length == galaxy.starCount, $"{stage}: a star simulator per galaxy star ({sims.Length})");
            int simulators = FindObjectsOfType<StarSimulator>().Length;
            Check(simulators == galaxy.starCount, $"{stage}: no extra TitanWorlds member simulators ({simulators} for {galaxy.starCount} stars)");
            Compare(stage);
        }

        private static void Compare(string stage)
        {
            GalaxyData galaxy = GameMain.galaxy;
            int host = 1;
            long tick = GameMain.gameTick;
            // Read the member record first: Update below would write it and make the check below vacuous.
            StarData member = CentralSystems.Members(galaxy, host)[1];
            VectorLF3 recorded = member.uPosition;
            object system = System(galaxy, host);
            Type type = system.GetType();
            object contract = type.GetProperty("Contract", All).GetValue(system);
            StarData star = galaxy.StarById(host);
            var offsets = (Array)contract.GetType().GetMethod("PositionsAt", All).Invoke(contract, new object[] { tick });
            object kinematics = type.GetProperty("Kinematics", All).GetValue(system);
            kinematics.GetType().GetMethod("Update", All).Invoke(kinematics, new object[] { tick });
            var live = (VectorLF3[])kinematics.GetType().GetProperty("Positions", All).GetValue(kinematics);
            var mine = new VectorLF3[offsets.Length];
            CentralSystems.Positions(galaxy, host, tick, mine);
            bool exact = true, same = true;
            for (int i = 0; i < offsets.Length; i++)
            {
                object o = offsets.GetValue(i);
                var v = new VectorLF3((double)o.GetType().GetProperty("X").GetValue(o), (double)o.GetType().GetProperty("Y").GetValue(o),
                    (double)o.GetType().GetProperty("Z").GetValue(o));
                exact &= mine[i] == star.uPosition + v * 40000.0;
                same &= mine[i] == live[i];
            }
            Check(exact && same, $"{stage}: Positions equal host + offset * 40000 and the kinematics at tick {tick}");

            // Any thread, once the galaxy is published: a worker reads the same values at another tick.
            Type runtime = typeof(CentralSystems).Assembly.GetType("TitanWorlds.GameIntegration.CentralMultiStarRuntime", true);
            var published = (Array)runtime.GetMethod("SimulationSystems", All).Invoke(null, new object[] { galaxy });
            Check(published != null && published.GetValue(host - 1) == system, $"{stage}: the galaxy is published, the worker read takes the lock-free path");
            long later = tick + 12345;
            var fromWorker = new VectorLF3[offsets.Length];
            var fromMain = new VectorLF3[offsets.Length];
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { CentralSystems.Positions(galaxy, host, later, fromWorker); } catch (Exception e) { failure = e; }
            });
            thread.Start();
            thread.Join();
            CentralSystems.Positions(galaxy, host, later, fromMain);
            Check(failure == null && fromWorker.SequenceEqual(fromMain), $"{stage}: a worker thread gets the same positions" + (failure == null ? "" : " " + failure));

            // TitanWorlds wrote the member record in its own game tick: it sits at a pose of the last ticks, not at
            // the pose a provider stored at tick 0.
            var pose = new VectorLF3[offsets.Length];
            bool written = false;
            for (long t = Math.Max(tick - 2, 1); t <= tick + 1 && !written; t++)
            {
                CentralSystems.Positions(galaxy, host, t, pose);
                written = (recorded - pose[1]).magnitude < 1e-6;
            }
            Check(tick < 3 || written, $"{stage}: the member record was written by the game tick");
            Check(GameMain.localStar == null || GameMain.localStar.id == host, $"{stage}: still in the birth system");
            Check(GameMain.localPlanet != null, $"{stage}: still on a planet");
        }

        // ---- Screens ------------------------------------------------------------

        private static IEnumerator Capture(string name)
        {
            for (int i = 0; i < 3; i++) yield return null;
            yield return new WaitForEndOfFrame();
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            string path = Path.Combine(_out, name + ".png");
            File.WriteAllBytes(path, shot.EncodeToPNG());
            Destroy(shot);
            Log("screenshot " + path);
        }

        private static IEnumerator Starmap(string name)
        {
            UIGame ui = UIRoot.instance.uiGame;
            ui.OpenStarmapWithCurrentLocation();
            yield return new WaitForSecondsRealtime(6);
            UIStarmap map = ui.starmap;
            // The host star's system view, close enough to show the members the native map now draws.
            StarData host = GameMain.galaxy.StarById(1);
            map.SetViewStar(host, true);
            map.screenCameraController.SetViewTarget(null, host, null, null, VectorLF3.zero, 25.0, 60.0, false, true);
            yield return new WaitForSecondsRealtime(4);
            int created = FindObjectsOfType<Transform>().Count(t => t.name.StartsWith("Titan Worlds central member "));
            Check(_plain ? created > 0 : created == 0, $"starmap: {(_plain ? "TitanWorlds draws its member objects" : "no TitanWorlds member objects")} ({created})");
            Log($"starmap: view star {map.viewStar?.displayName}, {map.starUIs?.Length} star entries for {GameMain.galaxy.starCount} stars");
            yield return Capture(name);
            ui.ShutStarmap();
            yield return new WaitForSecondsRealtime(3);
        }

        private static void Fatal(string text)
        {
            _failures++;
            _self.Logger.LogError("API_PROBE FAIL " + text);
            Quit();
        }

        private static void Quit()
        {
            GameSave.dontSaveToLastExit = true;
            Application.Quit();
        }
    }
}
