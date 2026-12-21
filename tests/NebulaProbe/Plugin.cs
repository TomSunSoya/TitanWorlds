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
// Results: PROBE lines in the BepInEx log and BepInEx/nebula-probe.txt; the game quits itself.
[BepInPlugin("titanworlds.nebulaprobe", "Titan Worlds Nebula Probe", "0.0.1")]
public class Plugin : BaseUnityPlugin
{
    private const string Flag = "--nebula-probe";
    private const int Seed = 4711, Stars = 20;
    private const string SaveName = "nebulaprobe";
    private const string Bridge = "net.titanworlds.plugin.nebula";
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private readonly Assembly _tw = typeof(TitanWorldsPlugin).Assembly;
    private StreamWriter _out;
    private int _failures;

    private void Awake()
    {
        if (!Array.Exists(Environment.GetCommandLineArgs(), a => a == Flag)) return;
        _out = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "nebula-probe.txt")) { AutoFlush = true };
        DSPGame.backgroundPause = false;
        StartCoroutine(Run());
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

    private IEnumerator Run()
    {
        yield return new WaitUntil(() => VFPreload.done && UIRoot.instance != null && UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active);
        yield return new WaitForSecondsRealtime(2);
        var bridge = Chainloader.PluginInfos.TryGetValue(Bridge, out var info) ? info.Instance as IMultiplayerModWithSettings : null;
        Check("bridge plugin loaded and implements the Nebula interface", bridge != null);
        if (bridge == null) { Quit(); yield break; }
        var format = _tw.GetType("TitanWorlds.Persistence.HostWorldSync").GetField("FormatVersion", Any).GetRawConstantValue();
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
        var hooks = _tw.GetType("TitanWorlds.GameIntegration.GalaxySetupHooks");
        var setup = Activator.CreateInstance(hooks.GetNestedType("Setup", Any));
        var preview = hooks.GetMethod("GeneratePreview", Any);
        Func<GameDesc, GalaxyData> create = UniverseGen.CreateGalaxy;
        preview.Invoke(null, new object[] { original, frozen, setup, null, create });
        var descriptor = (GameDesc)setup.GetType().GetField("PreviewDescriptor", Any).GetValue(setup);
        var selectionType = hooks.GetNestedType("Selection", Any);
        var selection = Activator.CreateInstance(selectionType, Any, null, new object[] { frozen, null, false }, null);
        var selections = hooks.GetField("Selections", Any).GetValue(null);
        selections.GetType().GetMethod("Add").Invoke(selections, new[] { descriptor, selection });
        var sync = _tw.GetType("TitanWorlds.Persistence.HostWorldSync");
        Check("host previews with its own star-name language", descriptor.starNameLCID != 0, descriptor.starNameLCID.ToString());
        byte[] lobby = Export(sync, () => sync.GetMethod("FromSettings", Any).Invoke(null, new object[] { frozen, descriptor }));
        Say("lobby payload bytes=" + lobby.Length);

        // 1 host new game
        int before = Generations;
        yield return Started(before, () => DSPGame.StartGameSkipPrologue(descriptor));
        var host = Last();
        var hostDesc = GameMain.data.gameDesc;
        Check("host new game is a Titan Worlds world", host.Context == "NewGame" && host.Expanded && host.Contract != null, host.Context);
        Say("host snapshot=" + host.Snapshot + " contract=" + host.Contract);
        byte[] running = Export(bridge);
        Say("running payload bytes=" + running.Length + " kind=" + running[4]);
        Check("running host exports a contract", running[4] == 1);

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
        Import(bridge, running);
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
        Import(bridge, new byte[] { 1, 0, 0, 0, 0 }); // format 1, kind None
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

    private static byte[] Export(IMultiplayerModWithSettings bridge)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream)) bridge.Export(w);
        return stream.ToArray();
    }

    private static byte[] Export(Type sync, Func<object> world)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream)) sync.GetMethod("Write", Any).Invoke(null, new[] { w, world() });
        return stream.ToArray();
    }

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
