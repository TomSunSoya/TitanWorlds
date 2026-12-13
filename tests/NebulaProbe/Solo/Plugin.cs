using System;
using System.Collections;
using System.Reflection;
using BepInEx;
using TitanWorlds.Models;
using TitanWorlds.Plugin;
using UnityEngine;

namespace TitanWorlds.SoloProbe;

// With --tw-solo-probe: one Titan Worlds new game as the panel starts it, then quit. References no Nebula type, so it
// loads in an instance without Nebula; the result is in the BepInEx log (PROBE lines).
[BepInPlugin("titanworlds.soloprobe", "Titan Worlds Solo Probe", "0.0.1")]
public class Plugin : BaseUnityPlugin
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private void Awake()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--tw-solo-probe") >= 0)
        {
            DSPGame.backgroundPause = false;
            StartCoroutine(Run());
        }
    }

    private IEnumerator Run()
    {
        yield return new WaitUntil(() => VFPreload.done && UIRoot.instance != null && UIRoot.instance.uiMainMenu != null && UIRoot.instance.uiMainMenu.active);
        yield return new WaitForSecondsRealtime(2);
        var settings = NewGameSettings.CreateNaturalGeneration();
        settings.Expanded = true;
        settings.Seed = 4711;
        settings.StarCount = 20;
        var frozen = settings.Freeze();
        var original = new GameDesc();
        original.SetForNewGame(UniverseGen.algoVersion, 4711, 20, 1, 1f);
        var hooks = typeof(TitanWorldsPlugin).Assembly.GetType("TitanWorlds.GameIntegration.GalaxySetupHooks");
        var setup = Activator.CreateInstance(hooks.GetNestedType("Setup", Any));
        Func<GameDesc, GalaxyData> create = UniverseGen.CreateGalaxy;
        hooks.GetMethod("GeneratePreview", Any).Invoke(null, new object[] { original, frozen, setup, null, create });
        var descriptor = (GameDesc)setup.GetType().GetField("PreviewDescriptor", Any).GetValue(setup);
        var selection = Activator.CreateInstance(hooks.GetNestedType("Selection", Any), Any, null, new object[] { frozen, null, false }, null);
        var selections = hooks.GetField("Selections", Any).GetValue(null);
        selections.GetType().GetMethod("Add").Invoke(selections, new[] { descriptor, selection });
        int before = TitanWorldsPlugin.SuccessfulNewGame;
        DSPGame.StartGameSkipPrologue(descriptor);
        float t0 = Time.realtimeSinceStartup;
        yield return new WaitUntil(() => TitanWorldsPlugin.SuccessfulNewGame > before || Time.realtimeSinceStartup - t0 > 300);
        yield return new WaitUntil(() => GameMain.localPlanet != null && GameMain.localPlanet.factoryLoaded || Time.realtimeSinceStartup - t0 > 300);
        Logger.LogInfo("PROBE solo new game: context=" + TitanWorldsPlugin.LastContext + " expanded=" + TitanWorldsPlugin.LastGenerationExpanded +
            " snapshot=" + TitanWorldsPlugin.LastSnapshotHash + " failed=" + TitanWorldsPlugin.FailedGenerations);
        GameSave.dontSaveToLastExit = true;
        Application.Quit();
    }
}
