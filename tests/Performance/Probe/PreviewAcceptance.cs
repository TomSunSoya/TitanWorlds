using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using TitanWorlds.Configuration;
using TitanWorlds.Diagnostics;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using TitanWorlds.Plugin;
using TitanWorlds.Preview;
using UnityEngine;
using UnityEngine.UI;

namespace TitanWorlds.Performance
{
    // These are native UI method calls, not physical mouse observations.
    // The driver stages an integrity reference slot, which is never loaded here.
    internal sealed partial class PerformanceProbePlugin
    {
        private static T ReadPanelField<T>(object o, string name) =>
            (T)AccessTools.Field(o.GetType(), name).GetValue(o);

        private static IEnumerator UntilReady(Func<bool> ready, double seconds, string reason)
        {
            double deadline = Now + seconds;
            while (!ready())
            {
                if (Now > deadline) throw new TimeoutException(reason);
                yield return null;
            }
        }

        private IEnumerator StartFromPreview(int members, bool period)
        {
            Check((members == 1 || members == 4) && cfg.Mode == "FIX" && !cfg.DiagnosticSmeltConflict &&
                  cfg.FeedMode == "none" && cfg.SaveSlot.Length > 0 && cfg.SaveSlot != cfg.Slot,
                "dedicated generation fixture");
            var owner = UIRoot.instance.galaxySelect;
            double start = Now;
            int gc = GC.CollectionCount(0);
            AccessTools.Method(typeof(UIMainMenu), "OnNewGameButtonClick").Invoke(UIRoot.instance.uiMainMenu, null);
            yield return UntilReady(() => owner.active, 40, "native selector");
            owner.sandboxToggle.isOn = false;
            owner.darkFogToggle.isOn = true;
            ReadPanelField<GameDesc>(owner, "gameDesc").achievementEnable = false;
            for (int i = 0; i < 6; i++) yield return null;
            var open = owner.backBtnRect.parent.GetComponentsInChildren<Button>()
                .First(b => b.GetComponentsInChildren<Text>().Any(t => t.text == "Titan Worlds"));
            Check(open.IsInteractable(), "setup button available");
            open.onClick.Invoke();
            var hooks = typeof(TitanWorldsPlugin).Assembly.GetType("TitanWorlds.GameIntegration.GalaxySetupHooks", true);
            var panels = (IDictionary)AccessTools.Field(hooks, "Panels").GetValue(null);
            object panel = ReadPanelField<object>(panels[owner], "Panel");
            var draft = NewGameSettings.CreateNaturalGeneration();
            if (period)
            {
                Check(members == 1 && cfg.SaveSlot == "period" + cfg.Build, "dedicated period control");
                expectedSeed = 4645;
            }
            draft.Mode = GenerationMode.Master;
            draft.Seed = expectedSeed;
            draft.StarCount = 20;
            draft.Expanded = true;
            draft.Master = MasterDesign.CreateGalacticTemplate(members);
            if (period)
            {
                draft.Master.Stars[0].Layout = P2Profile.CreateNewGeneration();
                draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth();
            }
            else
            {
                draft.Master.Stars[0].Layout.PlanetaryLayout = PlanetaryLayout.CreateBirth();
                foreach (var layout in new[] { draft.Layout.PlanetaryLayout, draft.Master.Stars[0].Layout.PlanetaryLayout })
                {
                    layout.BirthSizeSteps = 10;
                    layout.Primaries = new WeightedCount(9, 9);
                    layout.Giants = new WeightedCount(1, 1);
                    layout.Moons = new WeightedCount(6, 6);
                }
            }
            var store = ReadPanelField<UserProfileStore>(panel, "_profiles");
            string name = "Acceptance " + cfg.RunId;
            Check(!store.List().Contains(name), "fresh local profile name");
            store.Save(name, draft);
            var loaded = store.Load(name);
            double request = Now;
            AccessTools.Method(panel.GetType(), "LoadDraft").Invoke(panel, new object[] { loaded, name });
            AccessTools.Method(panel.GetType(), "RenderTab").Invoke(panel, null);
            PreviewRequests queue = ReadPanelField<PreviewRequests>(panel, "_previews");
            var button = ReadPanelField<Button>(panel, "_startButton");
            yield return UntilReady(() =>
            {
                if (queue.Status == PreviewStatus.Failed || ReadPanelField<string>(panel, "_previewFailure") != null)
                    throw new InvalidOperationException("preview failed: " + queue.Error);
                return queue.TryGetStart(out var frozen) && frozen.Seed == expectedSeed &&
                    frozen.CopyLayout().PlanetaryLayout.BirthSizeSteps == (period ? 2 : 10) && button.IsInteractable();
            }, 90, "interactive preview");
            double preview = Now;
            int stars = queue.Result.StarCount, bodies = queue.Result.TotalBodies;
            Check(queue.Result.Expanded && stars == 20 && bodies == (period ? 232 : 300),
                "expected system and body count in preview", bodies.ToString());
            UIGalaxySelect.willPlayCombatCutscene = false;
            button.onClick.Invoke();
            yield return UntilReady(() => owner.GoalSetting.active, 30, "native goal chooser");
            Check(owner.GoalSetting.gameDesc.isCombatMode && !owner.GoalSetting.gameDesc.isSandboxMode, "combat and normal mode");
            yield return new WaitForEndOfFrame();
            double begin = Now;
            owner.GoalSetting.OnGoalButtonClick((int)EGoalLevel.Off);
            DSPGame.SkipPrologue = true;
            double galaxy = -1, local = -1, visible = -1, factory = -1;
            var stages = new List<object>();
            int previous = -1;
            while (true)
            {
                yield return new WaitForEndOfFrame();
                double elapsed = Now - begin;
                if (elapsed > 300) throw new TimeoutException("generated world");
                if (DSPGame.IsMenuDemo || GameMain.data?.gameDesc?.galaxySeed != expectedSeed) continue;
                if (galaxy < 0 && GameMain.galaxy?.starCount == stars) galaxy = elapsed;
                var p = GameMain.localPlanet;
                if (p == null) continue;
                if (local < 0) local = elapsed;
                if (p.factingCompletedStage != previous)
                {
                    previous = p.factingCompletedStage;
                    stages.Add(new { stage = previous, elapsed });
                }
                if (visible < 0 && p.loaded && p.meshRenderers != null && p.meshRenderers.Any(r => r != null && r.isVisible && r.enabled))
                    visible = elapsed;
                if (p.factoryLoaded && factory < 0) factory = elapsed;
                if (GameMain.isRunning && p.factoryLoaded && GameMain.data.guideComplete && visible >= 0 &&
                    !GameMain.isLoading && !GameMain.isPaused && UIMessageBox.activeCount == 0 &&
                    GameMain.mainPlayer?.controller != null) break;
            }
            double ready = Now - begin;
            readyTick = GameMain.gameTick;
            Record("generation", new { members, stars, bodies, queueSeconds = preview - request,
                menuSeconds = request - start, goalSeconds = begin - preview, galaxy, local, visible, factory,
                ready, stages, readyTick, gc0 = GC.CollectionCount(0) - gc, managedBytes = GC.GetTotalMemory(false) });
            CheckWorldAudit();
            yield return UntilReady(() => GameMain.gameTick >= readyTick + 180, 90, "world playable");
            var data = GameMain.data;
            Check(GameMain.galaxy.stars.Sum(s => s.planetCount) == bodies && GameMain.galaxy.starCount == stars &&
                data.gameDesc.isCombatMode && !data.gameDesc.isSandboxMode &&
                GameMain.localPlanet.realRadius == (period ? 200 : 1000),
                "live world matches preview counts, birth radius and game mode");
            var snap = CompatibilityReport.BuildSnapshot();
            var row = snap.Rows.Single(x => x.Feature == TitanWorlds.Compatibility.FeatureId.CentralMultiStarPhysics);
            Check(snap.WorldKey == "expanded" && row.StateKey == (members == 1 ? "not-applicable" : "enabled"),
                "single and central systems report distinct physics eligibility", row.StateKey);
            string main = GameSave.SavePath(cfg.SaveSlot), side = SaveMetadataStore.SidecarPath(main);
            Check(!File.Exists(main) && !File.Exists(side), "empty new world save slot");
            double saving = Now;
            bool saved = GameSave.SaveCurrentGame(cfg.SaveSlot);
            double seconds = Now - saving;
            Check(saved && File.Exists(side) && File.Exists(main), "generated world saved");
            string a = HashFile(main), b = HashFile(side);
            var c = SaveMetadataStore.Load(main, a);
            Check(c.Contract != null && c.MainSaveBytes == new FileInfo(main).Length &&
                c.PluginVersion == cfg.ExpectedProductVersion && !c.Contract.Input.IsPeaceMode &&
                c.Contract.Input.Seed == expectedSeed, "new world contract validated", c.Error);
            if (period)
            {
                RecordPeriod("firstPeriod", c.Contract, a, b);
                string first = Path.Combine(runDir, "initial.dsv");
                File.Copy(main, first);
                File.Copy(side, first + ".twmeta");
                long initialTick = GameMain.gameTick;
                yield return UntilReady(() => GameMain.gameTick >= initialTick + 120, 30, "advance before overwrite");
                saving = Now;
                Check(GameSave.SaveCurrentGame(cfg.SaveSlot), "overwrite the verified slot");
                seconds = Now - saving;
                string previousContract = c.Contract.ContractSha256;
                string previousHash = a;
                a = HashFile(main);
                b = HashFile(side);
                c = SaveMetadataStore.Load(main, a);
                Check(a != previousHash && c.Contract != null && c.Contract.ContractSha256 == previousContract &&
                    c.PluginVersion == cfg.ExpectedProductVersion, "new bytes and same contract after overwrite", c.Error);
                RecordPeriod("overwrittenPeriod", c.Contract, a, b);
            }
            Record("archiveOutput", new { a, b, contract = c.Contract.ContractSha256, seconds, bytes = new FileInfo(main).Length });
            Record("archiveRuntime", new { stars, bodies, geometry = Geometry(), state = row.StateKey,
                summary = CompatibilityReport.BuildDiagnosticSummary(false) });
            Record("newWorldFeatures", BuildFeatureAudit());
        }

        private void RecordPeriod(string name, P2Contract contract, string mainHash, string sideHash)
        {
            var planet = GameMain.galaxy.stars[2].planets[10];
            const long expected = 0x408E366F291E5C62L;
            long live = BitConverter.DoubleToInt64Bits(planet.orbitalPeriod);
            long stored = BitConverter.DoubleToInt64Bits(contract.Stars[2].Bodies[10].OrbitalPeriodSeconds);
            Check(planet.id == 311 && contract.Input.Seed == 4645 && contract.GeneratorVersion == "titanworlds-layout-4-astro" &&
                !contract.Input.IsPeaceMode && live == expected && stored == expected,
                "period for planet 311 is exact", live.ToString("X16") + "/" + stored.ToString("X16"));
            Record(name, new
            {
                tick = GameMain.gameTick, planet = planet.id, seed = contract.Input.Seed,
                live = live.ToString("X16"), stored = stored.ToString("X16"),
                contract = contract.ContractSha256, mainHash, sideHash
            });
        }
    }
}
