using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx;
using TitanWorlds.Api;
using TitanWorlds.Models;
using UnityEngine;

namespace WideProbe
{
    // Starts a wide multi-star game by code, logs the rule per central host, plays, saves, reloads and captures.
    // Flags: --wide-probe (run), --wide-off (option off, for the unchanged-contract check), --wide-stars N (birth stars, default 2),
    // --wide-seed N, --wide-quick (skip the minute of play),
    // --wide-nosuns (a provider that makes no suns: the refusal check; the default run needs MultiSun).
    [BepInPlugin("tw.wide.probe", "TitanWorlds wide probe", "0.1.0")]
    [BepInDependency("net.titanworlds.plugin")]
    public class Plugin : BaseUnityPlugin
    {
        private const string Flag = "--wide-probe";
        private const string SaveName = "wideprobe";
        private const double Gap = 0.5;
        private static readonly BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private string[] _args;
        private string _out;
        private int _exceptions, _failures;
        private readonly List<string> _firstExceptions = new List<string>();
        private Assembly _tw;

        private void Awake()
        {
            _args = Environment.GetCommandLineArgs();
            if (!_args.Contains(Flag)) return;
            _out = Path.Combine(Paths.BepInExRootPath, "widepr");
            Directory.CreateDirectory(_out);
            _tw = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "TitanWorlds");
            if (_args.Contains("--wide-nosuns")) RegisterProvider();
            Application.logMessageReceived += OnLog;
            DSPGame.backgroundPause = false;
            StartCoroutine(Run());
        }

        // Own methods: a 1.1.3 build has no WideSystems, and the baseline run must not load it.
        private static void RegisterProvider() => WideSystems.RegisterSunProvider("tw.wide.probe", 1, new NoSuns());

        private sealed class NoSuns : ISunProvider
        {
            public IReadOnlyList<SunSpan> CreateSuns(GalaxyData galaxy, IReadOnlyList<int> wideHostIds) => new SunSpan[0];
            public void Discard(GalaxyData galaxy) { }
        }

        private static void SetWide(MasterDesign master) => master.UsesWideSystems = true;
        private static bool ProviderRegistered() => WideSystems.HasSunProvider;

        private void OnLog(string condition, string stack, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error) return;
            _exceptions++;
            if (_firstExceptions.Count < 8) _firstExceptions.Add(condition);
            Logger.LogWarning("WIDEPROBE_EXC " + type + " " + condition);
        }

        private string Arg(string name, string fallback)
        {
            int index = Array.IndexOf(_args, name);
            return index >= 0 && index + 1 < _args.Length ? _args[index + 1] : fallback;
        }

        private IEnumerator Run()
        {
            yield return new WaitUntil(() => VFPreload.done && UIRoot.instance != null && UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active);
            yield return new WaitForSecondsRealtime(2);
            bool baseline = _args.Contains("--wide-baseline");
            bool wide = !baseline && !_args.Contains("--wide-off");
            int seed = int.Parse(Arg("--wide-seed", "1234"), CultureInfo.InvariantCulture);
            int stars = int.Parse(Arg("--wide-stars", "2"), CultureInfo.InvariantCulture);
            Logger.LogInfo($"WIDEPROBE start wide={wide} seed={seed} birthStars={stars} provider={(baseline ? false : ProviderRegistered())}");

            GameDesc desc = Describe(seed);
            try { desc = Select(desc, Settings(seed, stars, wide)); }
            catch (Exception error)
            {
                Fail("settings: " + error);
                Quit();
                yield break;
            }
            DSPGame.StartGameSkipPrologue(desc);
            yield return WaitLoaded("new game");
            if (!Loaded()) { Quit(); yield break; }
            yield return new WaitForSecondsRealtime(8);
            if (baseline)
            {
                Logger.LogInfo("WIDEPROBE baseline contractSha256=" + ContractHash());
                Quit();
                yield break;
            }
            Analyse("new");

            if (!_args.Contains("--wide-quick")) yield return new WaitForSecondsRealtime(60);
            yield return Capture("system", openStarmap: true, zoomAu: 18);
            yield return Capture("starmap", openStarmap: true);

            string before = Fingerprint();
            Logger.LogInfo("WIDEPROBE saving " + SaveName);
            bool saved = false;
            try { saved = GameSave.SaveCurrentGame(SaveName); }
            catch (Exception error) { Fail("save: " + error); }
            Logger.LogInfo("WIDEPROBE saved=" + saved);
            if (!saved) { Fail("save returned false"); Quit(); yield break; }

            DSPGame.StartGame(SaveName);
            yield return new WaitForSecondsRealtime(5);
            yield return WaitLoaded("reload");
            if (!Loaded()) { Quit(); yield break; }
            yield return new WaitForSecondsRealtime(8);
            Analyse("reload");
            string after = Fingerprint();
            if (before != after) Fail("hosts differ after reload:\n" + before + "\n" + after);
            else Logger.LogInfo("WIDEPROBE reload matches the new game: " + before.Replace('\n', ';'));
            yield return new WaitForSecondsRealtime(20);
            yield return Capture("reload");
            Logger.LogInfo($"WIDEPROBE exceptions={_exceptions} failures={_failures}");
            foreach (string line in _firstExceptions) Logger.LogInfo("WIDEPROBE first exception: " + line);
            Quit();
        }

        private static GameDesc Describe(int seed)
        {
            var desc = new GameDesc();
            desc.SetForNewGame(UniverseGen.algoVersion, seed, 64, 1, 1f);
            desc.isPeaceMode = false; // Dark Fog on
            return desc;
        }

        private NewGameSettings Settings(int seed, int birthStars, bool wide)
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Mode = GenerationMode.Master;
            settings.Expanded = true;
            settings.Seed = seed;
            settings.StarCount = 64;
            MasterDesign master = MasterDesign.CreateGalacticTemplate(birthStars);
            foreach (MasterStar star in master.Stars) star.Layout.GeneratorVersionStamp = settings.Layout.GeneratorVersionStamp;
            master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth(); // matches the default outside layout
            if (wide) SetWide(master);
            settings.Master = master;
            return settings;
        }

        // The way the setup panel hands its settings to the new game: a preview, then a selection per descriptor.
        private GameDesc Select(GameDesc desc, NewGameSettings settings)
        {
            FrozenNewGameSettings frozen = settings.Freeze();
            Type hooks = _tw.GetType("TitanWorlds.GameIntegration.GalaxySetupHooks", true);
            Type selection = hooks.GetNestedType("Selection", All);
            object setup = Activator.CreateInstance(hooks.GetNestedType("Setup", All), true);
            hooks.GetMethod("GeneratePreview", All).Invoke(null,
                new object[] { desc, frozen, setup, null, (Func<GameDesc, GalaxyData>)UniverseGen.CreateGalaxy });
            var previewed = (GameDesc)Get(setup, "PreviewDescriptor");
            object table = hooks.GetField("Selections", All).GetValue(null);
            object entry = Activator.CreateInstance(selection, All, null, new object[] { frozen, null, false }, null);
            table.GetType().GetMethod("Add").Invoke(table, new object[] { previewed, entry });
            return previewed;
        }

        private IEnumerator WaitLoaded(string what)
        {
            float t0 = Time.realtimeSinceStartup;
            yield return new WaitUntil(() => Loaded() || Time.realtimeSinceStartup - t0 > 600);
            if (!Loaded()) Fail(what + " did not load within 600 s");
        }

        private static bool Loaded()
        {
            PlanetData p = GameMain.localPlanet;
            return GameMain.isRunning && p != null && p.loaded && p.factoryLoaded;
        }

        private string ContractHash()
        {
            object contract = _tw.GetType("TitanWorlds.GameIntegration.P2Runtime", true).GetMethod("ContractFor", All).Invoke(null, new object[] { GameMain.galaxy });
            return (string)Get(contract, "ContractSha256");
        }

        private void Analyse(string label)
        {
            GalaxyData galaxy = GameMain.galaxy;
            object contract = _tw.GetType("TitanWorlds.GameIntegration.P2Runtime", true).GetMethod("ContractFor", All).Invoke(null, new object[] { galaxy });
            Logger.LogInfo($"WIDEPROBE {label} stars={galaxy.starCount} contractSha256={Get(contract, "ContractSha256")} suns={Get(contract, "Suns")}");
            if (label == "new" && _args.Contains("--wide-off")) Logger.LogInfo("WIDEPROBE off contractSha256=" + ContractHash());
            Type runtime = _tw.GetType("TitanWorlds.GameIntegration.CentralMultiStarRuntime", true);
            var systems = ((IEnumerable)runtime.GetMethod("Enumerate", All).Invoke(null, new object[] { galaxy })).Cast<object>()
                .OrderBy(s => ((StarData)Get(s, "Host")).id).ToList();
            int wide = 0, compact = 0;
            var rows = new StringBuilder("host\tmembers\ttypes\trooms\tseparations\troomReach\tplanetStart\tfirstPlanetOrbit\tfirstPlanetLum\tmode\tnote\n");
            foreach (object system in systems)
            {
                StarData host = (StarData)Get(system, "Host");
                object central = Get(system, "Contract");
                bool isWide = (bool)Get(central, "IsWide");
                if (isWide) wide++; else compact++;
                var members = ((Array)Get(central, "Members")).Cast<object>().ToArray();
                var orbits = ((MasterOrbit[])Get(central, "Orbits"));
                double[] rooms = members.Select(m => Math.Min(2.5 * (double)(float)Get(m, "OrbitScaler"), 6.0)).ToArray();
                double[] mass = members.Select(m => (double)(float)Get(m, "Mass")).ToArray();
                string note = Check(system, central, host, orbits, rooms, mass, isWide, out double reach, out double start);
                if (note != "") { _failures++; Logger.LogError("WIDEPROBE_FAIL host " + host.id + ": " + note); }
                PlanetData first = host.planetCount > 0 ? host.planets[0] : null;
                rows.Append(host.id).Append('\t').Append(members.Length).Append('\t')
                    .Append(string.Join("+", members.Select(m => Get(m, "Spectr") + "/" + Get(m, "Type")).ToArray())).Append('\t')
                    .Append(string.Join(",", rooms.Select(F).ToArray())).Append('\t')
                    .Append(string.Join(",", orbits.Select(o => F(o.SeparationAu)).ToArray())).Append('\t')
                    .Append(F(reach)).Append('\t').Append(F(start)).Append('\t')
                    .Append(first == null ? "" : F(first.orbitRadius)).Append('\t').Append(first == null ? "" : F(first.luminosity)).Append('\t')
                    .Append(isWide ? "wide" : "compact").Append('\t').Append(note).Append('\n');
            }
            Logger.LogInfo($"WIDEPROBE {label} central hosts={systems.Count} wide={wide} compact={compact} failures={_failures}");
            File.WriteAllText(Path.Combine(_out, "hosts-" + label + ".tsv"), rows.ToString());
            foreach (string line in rows.ToString().Split('\n')) if (line.Length > 0) Logger.LogInfo("WIDEPROBE " + label + " " + line);
        }

        // The rule, recomputed here from members' orbit scalers and masses, against what the contract holds.
        private string Check(object system, object central, StarData host, MasterOrbit[] orbits, double[] rooms, double[] mass,
            bool isWide, out double reach, out double planetStart)
        {
            var problems = new List<string>();
            int n = rooms.Length;
            var reachOf = new Dictionary<int, double>();
            var massOf = new Dictionary<int, double>();
            for (int i = 0; i < n; i++) { reachOf[i + 1] = rooms[i]; massOf[i + 1] = mass[i]; }
            reach = 0;
            planetStart = 0;
            bool birth = host.id == 1;
            foreach (MasterOrbit orbit in orbits.OrderBy(o => o.Id))
            {
                double left = reachOf[orbit.LeftId], right = reachOf[orbit.RightId];
                double total = massOf[orbit.LeftId] + massOf[orbit.RightId];
                double minimum = left + right + Gap;
                if (isWide)
                {
                    if (orbit.SeparationAu + 1e-9 < minimum) problems.Add($"orbit {orbit.Id} separation {orbit.SeparationAu} < {minimum}");
                    if (!birth && Math.Abs(orbit.SeparationAu - minimum) > 1e-9) problems.Add($"orbit {orbit.Id} is not the smallest: {orbit.SeparationAu} vs {minimum}");
                }
                reachOf[orbit.Id] = Math.Max(left + orbit.SeparationAu * massOf[orbit.RightId] / total,
                    right + orbit.SeparationAu * massOf[orbit.LeftId] / total);
                massOf[orbit.Id] = total;
                reach = reachOf[orbit.Id];
            }
            planetStart = reach + Gap;
            if (!isWide) return string.Join("; ", problems.ToArray());

            double edge = (double)Get(central, "InnermostEdgeAu");
            if (edge + 1e-4 < planetStart) problems.Add($"first planet edge {edge} < {planetStart}");
            if (Math.Abs((double)Get(central, "RoomReachAu") - reach) > 1e-9) problems.Add("RoomReachAu differs");
            if (!WideSystems.IsWide(GameMain.galaxy, host.id)) problems.Add("IsWide false");
            StarData[] visual = (StarData[])Get(system, "VisualMembers");
            for (int i = 0; i < n; i++)
                if (Math.Abs(WideSystems.RoomAu(visual[i]) - rooms[i]) > 1e-6) problems.Add($"RoomAu(member {i}) {WideSystems.RoomAu(visual[i])} vs {rooms[i]}");
            if (host.initialHiveCount != 0 || host.maxHiveCount != 0) problems.Add("host has hive counts");
            // At runtime the members are where the contract puts them.
            object kin = Get(system, "Kinematics");
            kin.GetType().GetMethod("Update", All).Invoke(kin, new object[] { GameMain.gameTick });
            var positions = (VectorLF3[])Get(kin, "Positions");
            if (n == 2)
            {
                double actual = (positions[0] - positions[1]).magnitude / 40000.0;
                if (Math.Abs(actual - orbits[0].SeparationAu) > 1e-3) problems.Add($"runtime separation {actual} vs {orbits[0].SeparationAu}");
            }
            return string.Join("; ", problems.ToArray());
        }

        private string Fingerprint()
        {
            var text = new StringBuilder();
            Type runtime = _tw.GetType("TitanWorlds.GameIntegration.CentralMultiStarRuntime", true);
            foreach (object system in ((IEnumerable)runtime.GetMethod("Enumerate", All).Invoke(null, new object[] { GameMain.galaxy })).Cast<object>()
                         .OrderBy(s => ((StarData)Get(s, "Host")).id))
            {
                object central = Get(system, "Contract");
                text.Append(((StarData)Get(system, "Host")).id).Append(' ').Append(Get(central, "IsWide")).Append(' ')
                    .Append(string.Join(",", ((MasterOrbit[])Get(central, "Orbits")).Select(o => F(o.SeparationAu)).ToArray())).Append(' ')
                    .Append(F((double)Get(central, "InnermostOrbitAu"))).Append('\n');
            }
            // A host's discarded wide attempt must not change the ocean-world count, which steers later systems' planets.
            GalaxyData galaxy = GameMain.galaxy;
            var themes = new StringBuilder();
            foreach (StarData star in galaxy.stars)
                foreach (PlanetData planet in star.planets) themes.Append(planet.theme).Append(',');
            using (SHA256 sha = SHA256.Create())
                text.Append("habitable ").Append(galaxy.habitableCount).Append(" themes ")
                    .Append(BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(themes.ToString())), 0, 6));
            return text.ToString();
        }

        private IEnumerator Capture(string name, bool openStarmap = false, double zoomAu = 0)
        {
            UIGame ui = UIRoot.instance.uiGame;
            try
            {
                if (openStarmap)
                {
                    ui.OpenStarmap();
                    if (GameMain.localStar != null) ui.starmap.SetViewStar(GameMain.localStar, true);
                    if (zoomAu > 0 && GameMain.localStar != null)
                    {
                        // Starmap units are 0.00025 per universe unit; 40000 units per AU.
                        double dist = zoomAu * 40000 * 0.00025;
                        ui.starmap.screenCameraController.SetViewTarget(null, GameMain.localStar, null, null, VectorLF3.zero, dist, dist * 2, false, true);
                        ui.starmap.screenCameraController.distWanted = dist;
                    }
                }
            }
            catch (Exception error) { Logger.LogWarning("WIDEPROBE capture setup " + name + ": " + error.Message); }
            yield return new WaitForSecondsRealtime(6);
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(_out, name + ".png");
            ScreenCapture.CaptureScreenshot(path);
            yield return new WaitForSecondsRealtime(2);
            Logger.LogInfo("WIDEPROBE screenshot " + path);
            if (openStarmap) { try { ui.ShutStarmapImmediately(); } catch { } }
        }

        private static object Get(object target, string name)
        {
            Type type = target.GetType();
            PropertyInfo property = type.GetProperty(name, All);
            if (property != null) return property.GetValue(target, null);
            FieldInfo field = type.GetField(name, All);
            if (field != null) return field.GetValue(target);
            throw new MissingMemberException(type.Name, name);
        }

        private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

        private void Fail(string message)
        {
            _failures++;
            Logger.LogError("WIDEPROBE_FAIL " + message);
        }

        private void Quit()
        {
            Logger.LogInfo("WIDEPROBE done, quitting");
            GameSave.dontSaveToLastExit = true;
            Application.Quit();
        }
    }
}
