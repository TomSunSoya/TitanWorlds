using System;
using System.Collections;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using NebulaAPI;
using NebulaAPI.Interfaces;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.NebulaProbe;

// With --nebula-probe: a Titan Worlds new game, save, load, then loopback Nebula clients that import what the host
// exported and start the way Nebula's client does (SetForNewGame from the host packet, StartGameSkipPrologue).
// --nebula-probe-roundtrip runs only the bit-exact contract round trip instead.
// Results: PROBE lines in the BepInEx log and BepInEx/nebula-probe.txt; the game quits itself.
[BepInPlugin("titanworlds.nebulaprobe", "Titan Worlds Nebula Probe", "0.0.1")]
public class Plugin : BaseUnityPlugin
{
    private const string Flag = "--nebula-probe";
    private const int Seed = 4711, Stars = 20;
    private const string SaveName = "nebulaprobe";
    private const string RoundTripFlag = "--nebula-probe-roundtrip";
    private const int RoundTripSeed = 4645, RoundTripStars = 20, WatchedPlanet = 311;
    private const int PayloadKind = 8; // after the blob's length and format version
    private const string Bridge = "net.titanworlds.plugin.nebula";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private readonly Assembly _tw = typeof(TitanWorldsPlugin).Assembly;
    private StreamWriter _out;
    private int _failures;

    private void Awake()
    {
        bool roundTrip = Array.Exists(Environment.GetCommandLineArgs(), a => a == RoundTripFlag);
        if (!roundTrip && !Array.Exists(Environment.GetCommandLineArgs(), a => a == Flag)) return;
        _out = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "nebula-probe.txt")) { AutoFlush = true };
        DSPGame.backgroundPause = false;
        StartCoroutine(roundTrip ? RunRoundTrip() : Run());
    }

    private void Say(string line)
    {
        Logger.LogInfo("PROBE " + line);
        _out.WriteLine(line);
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _failures++;
        Say((ok ? "ok   " : "FAIL ") + name + (detail.Length > 0 ? " (" + detail + ")" : ""));
    }

    private static int Generations => TitanWorldsPlugin.SuccessfulNewGame + TitanWorldsPlugin.SuccessfulLoad + TitanWorldsPlugin.SuccessfulVanilla;

    private static bool Loaded()
    {
        var p = GameMain.localPlanet;
        return GameMain.isRunning && p != null && p.loaded && p.factoryLoaded;
    }

    // The generation a start triggers, then its start planet.
    private IEnumerator Started(int before, Action start)
    {
        start();
        float t0 = Time.realtimeSinceStartup;
        yield return new WaitUntil(() => Generations > before || Time.realtimeSinceStartup - t0 > 300);
        yield return new WaitUntil(() => Loaded() || Time.realtimeSinceStartup - t0 > 300);
        yield return new WaitForSecondsRealtime(3);
    }

    private (string Context, string Snapshot, string Contract, bool Expanded) Last() =>
        (TitanWorldsPlugin.LastContext, TitanWorldsPlugin.LastSnapshotHash, TitanWorldsPlugin.LastContractSha256, TitanWorldsPlugin.LastGenerationExpanded);

    // The panel's preview of a frozen setting, registered as the selection its start would carry.
    private GameDesc PreviewAndRegister(FrozenNewGameSettings frozen, GameDesc original)
    {
        var hooks = _tw.GetType("TitanWorlds.GameIntegration.GalaxySetupHooks");
        var setup = Activator.CreateInstance(hooks.GetNestedType("Setup", Any));
        Func<GameDesc, GalaxyData> create = UniverseGen.CreateGalaxy;
        hooks.GetMethod("GeneratePreview", Any).Invoke(null, new object[] { original, frozen, setup, null, create });
        var descriptor = (GameDesc)setup.GetType().GetField("PreviewDescriptor", Any).GetValue(setup);
        var selection = Activator.CreateInstance(hooks.GetNestedType("Selection", Any), Any, null, new object[] { frozen, null, false }, null);
        var selections = hooks.GetField("Selections", Any).GetValue(null);
        selections.GetType().GetMethod("Add").Invoke(selections, new[] { descriptor, selection });
        return descriptor;
    }

    private IEnumerator Run()
    {
        yield return new WaitUntil(() => VFPreload.done && UIRoot.instance != null && UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active);
        yield return new WaitForSecondsRealtime(2);
        var bridge = Chainloader.PluginInfos.TryGetValue(Bridge, out var info) ? info.Instance as IMultiplayerModWithSettings : null;
        Check("bridge plugin loaded and implements the Nebula interface", bridge != null);
        if (bridge == null) { Quit(); yield break; }
        var format = (int)_tw.GetType("TitanWorlds.Persistence.HostWorldSync").GetField("FormatVersion", Any).GetRawConstantValue();
        Check("bridge version", bridge.Version == TitanWorldsPlugin.PluginVersion + "+sync" + format && bridge.CheckVersion(bridge.Version, bridge.Version), bridge.Version);

        // The panel's path: preview with a setup (which records the fingerprint), then start with the previewed descriptor.
        var settings = NewGameSettings.CreateNaturalGeneration();
        settings.Expanded = true;
        settings.Seed = Seed;
        settings.StarCount = Stars;
        var frozen = settings.Freeze();
        var original = new GameDesc();
        original.SetForNewGame(UniverseGen.algoVersion, Seed, Stars, 1, 1f);
        original.starNameLCID = Localization.CurrentLanguageLCID; // as the galaxy screen sets it; Nebula's lobby leaves a client at 0
        var descriptor = PreviewAndRegister(frozen, original);
        var sync = _tw.GetType("TitanWorlds.Persistence.HostWorldSync");
        Check("host previews with its own star-name language", descriptor.starNameLCID != 0, descriptor.starNameLCID.ToString());
        // Final, as the host's reply once it started from these settings.
        byte[] lobby = Export(sync, () => Final(sync.GetMethod("FromSettings", Any).Invoke(null, new object[] { frozen, descriptor })));
        Say("lobby payload bytes=" + lobby.Length);

        // 1 host new game
        int before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(descriptor));
        var host = Last();
        var hostDesc = GameMain.data.gameDesc;
        Check("host new game is a Titan Worlds world", host.Context == "NewGame" && host.Expanded && host.Contract != null, host.Context);
        Say("host snapshot=" + host.Snapshot + " contract=" + host.Contract);
        byte[] running = Export(bridge);
        Say("running payload bytes=" + running.Length + " kind=" + running[PayloadKind]);
        Check("running host exports a contract", running[PayloadKind] == 1);
        Check("outside a Nebula session the export is not final", running[PayloadKind + 1] == 0);
        byte[] final = ExportLoaded(sync);

        // 2 save
        bool saved = GameSave.SaveCurrentGame(SaveName);
        string path = GameSave.SavePath(SaveName);
        Check("save succeeds with its sidecar", saved && File.Exists(path) && File.Exists(path + ".twmeta"));

        // 3 load
        before = Generations;
        yield return Started(before, () => DSPGame.StartGame(SaveName));
        var loaded = Last();
        Check("load restores the same world", loaded.Context == "Load" && loaded.Contract == host.Contract && loaded.Snapshot == host.Snapshot,
            loaded.Context + " " + loaded.Snapshot);

        // 4 loopback client of the running world
        Import(bridge, final);
        before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(NebulaClientDesc(hostDesc, hostDesc.galaxyAlgo)));
        var client = Last();
        Check("client generates the host's galaxy from the contract", client.Context == "NewGame" && client.Contract == host.Contract &&
            client.Snapshot == host.Snapshot, client.Context + " " + client.Snapshot);
        bool blocked = !GameSave.SaveCurrentGame(SaveName + "-client");
        Check("client save is blocked", blocked && !File.Exists(GameSave.SavePath(SaveName + "-client")));
        NebulaModAPI.OnMultiplayerGameEnded?.Invoke();

        // 5 loopback client from the lobby payload: Nebula's lobby seed and count are the host menu's, not ours
        Import(bridge, lobby);
        before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(NebulaClientDesc(hostDesc, UniverseGen.algoVersion, 99, 64)));
        var fromLobby = Last();
        Check("client generates the host's galaxy from the lobby settings", fromLobby.Context == "NewGame" && fromLobby.Contract == host.Contract &&
            fromLobby.Snapshot == host.Snapshot, fromLobby.Context + " " + fromLobby.Snapshot);
        NebulaModAPI.OnMultiplayerGameEnded?.Invoke();

        // 6 client of a vanilla host
        Import(bridge, Blob(format, 0, 1)); // kind None, final
        var vanilla = new GameDesc();
        vanilla.SetForNewGame(UniverseGen.algoVersion, Seed, Stars, 1, 1f);
        before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(vanilla));
        Check("client of a vanilla host generates vanilla", !Last().Expanded);
        NebulaModAPI.OnMultiplayerGameEnded?.Invoke();

        // 7 single player again: the state is clear, a new Titan Worlds game still starts
        before = Generations;
        yield return Started(before, () => DSPGame.StartGame(SaveName));
        Check("single player load after the clients", Last().Context == "Load" && Last().Contract == host.Contract);

        Say(_failures == 0 ? "RESULT all checks passed" : "RESULT " + _failures + " checks failed");
        Quit();
    }

    // A Master natural-layout world exported through HostWorldSync and read back must match bit for bit,
    // and a client generating from it must reproduce the host's planet orbit.
    private IEnumerator RunRoundTrip()
    {
        yield return new WaitUntil(() => VFPreload.done && UIRoot.instance != null && UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active);
        yield return new WaitForSecondsRealtime(2);
        var bridge = Chainloader.PluginInfos.TryGetValue(Bridge, out var info) ? info.Instance as IMultiplayerModWithSettings : null;
        Check("bridge plugin loaded", bridge != null);
        if (bridge == null) { Quit(); yield break; }

        var settings = NewGameSettings.CreateNaturalGeneration();
        settings.Mode = GenerationMode.Master;
        settings.Expanded = true;
        settings.Seed = RoundTripSeed;
        settings.StarCount = RoundTripStars;
        settings.Master = MasterDesign.CreateGalacticTemplate(1); // single-star limit
        _tw.GetType("TitanWorlds.UI.GalaxySetupPanel").GetMethod("PrepareMasterBirthLayout", Any).Invoke(null, new object[] { settings, settings.Master });
        var frozen = settings.Freeze();
        var original = new GameDesc();
        original.SetForNewGame(UniverseGen.algoVersion, RoundTripSeed, RoundTripStars, 1, 1f);
        original.starNameLCID = Localization.CurrentLanguageLCID;
        original.isPeaceMode = false;
        original.combatSettings.SetDefault();
        var descriptor = PreviewAndRegister(frozen, original);

        int before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(descriptor));
        var host = Last();
        var hostDesc = GameMain.data.gameDesc;
        Check("host new game is a Master natural Titan Worlds world", host.Context == "NewGame" && host.Expanded && host.Contract != null, host.Context);
        PlanetData hostPlanet = GameMain.galaxy.PlanetById(WatchedPlanet);
        Check("host has the watched planet", hostPlanet != null, WatchedPlanet.ToString());
        if (hostPlanet == null) { Quit(); yield break; }
        double hostPeriod = hostPlanet.orbitalPeriod;

        var sync = _tw.GetType("TitanWorlds.Persistence.HostWorldSync");
        var runtime = _tw.GetType("TitanWorlds.GameIntegration.P2Runtime");
        object contract = runtime.GetMethod("ContractFor", Any).Invoke(null, new object[] { GameMain.data.galaxy });
        Check("host runs a frozen contract", contract != null);
        if (contract == null) { Quit(); yield break; }
        byte[] payload = Export(sync, () => Final(sync.GetMethod("FromContract", Any).Invoke(null, new[] { contract, false })));
        Say("payload bytes=" + payload.Length);
        object read;
        using (var r = new BinaryReader(new MemoryStream(payload))) read = sync.GetMethod("Read", Any).Invoke(null, new object[] { r });
        var kind = read.GetType().GetField("Kind", Any).GetValue(read).ToString();
        Check("payload reads back as a contract", kind == "Contract", kind + " " + read.GetType().GetField("Reason", Any).GetValue(read));
        object back = read.GetType().GetField("Contract", Any).GetValue(read);
        if (back != null)
        {
            Check("input fingerprint is identical", Text(contract, "InputFingerprint") == Text(back, "InputFingerprint"),
                Text(contract, "InputFingerprint") + " vs " + Text(back, "InputFingerprint"));
            Check("contract hash is identical", Text(contract, "ContractSha256") == Text(back, "ContractSha256"));
            var walk = new BitWalk(Say);
            walk.Compare(contract, back, "contract");
            Check("every double and float is bit-identical", walk.Mismatches == 0, walk.Compared + " compared, " + walk.Mismatches + " differ");
        }

        Import(bridge, payload);
        before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(NebulaClientDesc(hostDesc, hostDesc.galaxyAlgo)));
        PlanetData clientPlanet = GameMain.galaxy?.PlanetById(WatchedPlanet);
        Check("client generated the watched planet", clientPlanet != null);
        if (clientPlanet != null)
            Check("planet " + WatchedPlanet + " orbitalPeriod is bit-identical",
                BitConverter.DoubleToInt64Bits(hostPeriod) == BitConverter.DoubleToInt64Bits(clientPlanet.orbitalPeriod),
                BitWalk.Show(hostPeriod) + " vs " + BitWalk.Show(clientPlanet.orbitalPeriod));
        NebulaModAPI.OnMultiplayerGameEnded?.Invoke();

        Say(_failures == 0 ? "RESULT all checks passed" : "RESULT " + _failures + " checks failed");
        Quit();
    }

    private static string Text(object target, string name)
    {
        var type = target.GetType();
        return (type.GetField(name, Any)?.GetValue(target) ?? type.GetProperty(name, Any)?.GetValue(target))?.ToString() ?? "";
    }

    // Walks two object graphs of the same shape and reports every double or float whose bits differ.
    private sealed class BitWalk
    {
        private readonly Action<string> _say;
        private readonly System.Collections.Generic.HashSet<(object, object)> _seen = new(new PairComparer());
        internal int Compared, Mismatches;

        internal BitWalk(Action<string> say) { _say = say; }

        internal static string Show(double v) => v.ToString("R") + " (0x" + BitConverter.DoubleToInt64Bits(v).ToString("X16") + ")";

        internal void Compare(object a, object b, string path)
        {
            if (a == null || b == null)
            {
                if (a != b) _say("  shape " + path + ": " + (a == null ? "null" : "set") + " vs " + (b == null ? "null" : "set"));
                return;
            }
            Type type = a.GetType();
            if (type != b.GetType()) { _say("  shape " + path + ": " + type.Name + " vs " + b.GetType().Name); return; }
            if (a is double da)
            {
                Compared++;
                if (BitConverter.DoubleToInt64Bits(da) != BitConverter.DoubleToInt64Bits((double)b)) Mismatch(path, Show(da), Show((double)b));
                return;
            }
            if (a is float fa)
            {
                Compared++;
                float fb = (float)b;
                if (BitConverter.SingleToInt32Bits(fa) != BitConverter.SingleToInt32Bits(fb))
                    Mismatch(path, fa.ToString("R") + " (0x" + BitConverter.SingleToInt32Bits(fa).ToString("X8") + ")",
                        fb.ToString("R") + " (0x" + BitConverter.SingleToInt32Bits(fb).ToString("X8") + ")");
                return;
            }
            if (type.IsPrimitive || type.IsEnum || a is string) return;
            if (!type.IsValueType && !_seen.Add((a, b))) return;
            if (a is System.Collections.IDictionary || type.Namespace != null && type.Namespace.StartsWith("UnityEngine") && !type.IsValueType) return;
            if (a is System.Collections.IEnumerable listA)
            {
                var itemsA = new System.Collections.Generic.List<object>();
                var itemsB = new System.Collections.Generic.List<object>();
                foreach (object item in listA) itemsA.Add(item);
                foreach (object item in (System.Collections.IEnumerable)b) itemsB.Add(item);
                if (itemsA.Count != itemsB.Count) { _say("  shape " + path + ": length " + itemsA.Count + " vs " + itemsB.Count); return; }
                for (int i = 0; i < itemsA.Count; i++) Compare(itemsA[i], itemsB[i], path + "[" + i + "]");
                return;
            }
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (FieldInfo field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!field.IsStatic) Compare(field.GetValue(a), field.GetValue(b), path + "." + field.Name);
        }

        private void Mismatch(string path, string left, string right)
        {
            Mismatches++;
            _say("  MISMATCH " + path + ": " + left + " vs " + right);
        }

        private sealed class PairComparer : System.Collections.Generic.IEqualityComparer<(object, object)>
        {
            public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);
            public int GetHashCode((object, object) p) =>
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Item1) * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Item2);
        }
    }

    // What Nebula's HandshakeResponseProcessor / LobbyResponseProcessor build on a client.
    private static GameDesc NebulaClientDesc(GameDesc host, int algo, int seed = -1, int stars = -1)
    {
        var desc = new GameDesc();
        desc.SetForNewGame(algo, seed >= 0 ? seed : host.galaxySeed, stars >= 0 ? stars : host.starCount, 1, host.resourceMultiplier);
        desc.isPeaceMode = host.isPeaceMode;
        desc.isSandboxMode = host.isSandboxMode;
        desc.isEnvDamageMode = host.isEnvDamageMode;
        desc.savedThemeIds = (int[])host.savedThemeIds.Clone();
        desc.combatSettings = host.combatSettings;
        return desc;
    }

    // A payload of the given sync format and bytes, length-prefixed as HostWorldSync writes it.
    private static byte[] Blob(int format, params byte[] rest)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream))
        {
            w.Write(4 + rest.Length);
            w.Write(format);
            w.Write(rest);
        }
        return stream.ToArray();
    }

    private static byte[] Export(IMultiplayerModWithSettings bridge)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream)) bridge.Export(w);
        return stream.ToArray();
    }

    private static byte[] Export(Type sync, Func<object> world)
    {
        using var stream = new MemoryStream();
        var write = sync.GetMethod("Write", Any, null, new[] { typeof(BinaryWriter), sync.GetNestedType("HostWorld", Any) }, null);
        using (var w = new BinaryWriter(stream)) write.Invoke(null, new[] { w, world() });
        return stream.ToArray();
    }

    // The bridge's export once the host's game is loaded, which a Nebula session decides.
    private static byte[] ExportLoaded(Type sync)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream))
            sync.GetMethod("Export", Any, null, new[] { typeof(BinaryWriter), typeof(bool) }, null).Invoke(null, new object[] { w, true });
        return stream.ToArray();
    }

    // A client starts only from a world the host marked final.
    private static object Final(object world) => world.GetType().GetMethod("WithFinal", Any).Invoke(world, new object[] { true });

    private static void Import(IMultiplayerModWithSettings bridge, byte[] payload)
    {
        using var r = new BinaryReader(new MemoryStream(payload));
        bridge.Import(r);
    }

    private void Quit()
    {
        _out.Close();
        GameSave.dontSaveToLastExit = true;
        Application.Quit();
    }
}
