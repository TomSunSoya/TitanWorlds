using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TitanWorlds.Performance
{
    // FIX is an isolated acceptance experiment. It never contributes a timing pair.
    internal sealed partial class PerformanceProbePlugin
    {
        private Action<long> fixtureStep;

        private IEnumerator RunAcceptance(string[] spec)
        {
            if (spec.Length == 1 && spec[0] == "workers" && workerDiagnostic)
            {
                yield return WorkerAcceptance();
                yield break;
            }
            if (cfg.Mode != "FIX" || cfg.FeedMode != "none" || cfg.PrimeFeed || cfg.SaveAndFingerprint)
                throw new InvalidDataException("A diagnostic fixture requires FIX and no feed/save.");
            if (cfg.Scenario == "Archive")
            {
                yield return ArchiveAcceptance();
                yield break;
            }
            if (spec.Length == 1 && spec[0] == "travel")
            {
                yield return TravelAcceptance(true);
                yield break;
            }
            if (spec.Length == 1 && spec[0] == "views" && (cfg.Scenario == "S0" || cfg.Scenario == "S1"))
            {
                yield return TravelAcceptance(false);
                yield break;
            }
            if (spec.Length == 1 && cfg.DiagnosticSmeltConflict &&
                (spec[0] == "power-call" || spec[0] == "power-consumer"))
            {
                yield return VerifyPowerConflict();
                yield break;
            }
            bool longOutlet = spec.Length == 8 && spec[7] == "long-outlet" &&
                (spec[0] == "control" || spec[0] == "blocked");
            if ((!longOutlet && spec.Length != 7) || !cfg.ComponentDetail || GameMain.localPlanet?.id != 103)
                throw new InvalidDataException("Expected mode, source tick and the copper module entity identifiers on 103.");
            string mode = spec[0];
            if (!new[] { "control", "shortage", "blocked", "blackout", "proliferated" }.Contains(mode))
                throw new InvalidDataException("Unknown mixture experiment.");
            long origin = long.Parse(spec[1], CultureInfo.InvariantCulture);
            int first = int.Parse(spec[2], CultureInfo.InvariantCulture);
            int last = int.Parse(spec[3], CultureInfo.InvariantCulture);
            int inBox = int.Parse(spec[4], CultureInfo.InvariantCulture);
            int outBox = int.Parse(spec[5], CultureInfo.InvariantCulture);
            int generator = int.Parse(spec[6], CultureInfo.InvariantCulture);
            PlanetFactory f = GameMain.localPlanet.factory;
            var input = f.factoryStorage.storagePool[f.entityPool[inBox].storageId];
            var output = f.factoryStorage.storagePool[f.entityPool[outBox].storageId];
            int genId = f.entityPool[generator].powerGenId;
            int net = f.powerSystem.genPool[genId].networkId;
            Check(net > 0 && genId > 0 && input.GetItemCount(1002) > 0 &&
                  first <= inBox && inBox < outBox && outBox <= last &&
                  first <= generator && generator <= last, "copper storage and live generator");
            var ids = new List<int>();
            for (int i = first; i <= last; i++)
            {
                int a = f.entityPool[i].assemblerId;
                if (a == 0) continue;
                var m = f.factorySystem.assemblerPool[a];
                Check(m.recipeId == 3 && f.powerSystem.consumerPool[m.pcId].networkId == net,
                    "native copper recipe on selected grid", i.ToString());
                ids.Add(a);
            }
            Check(ids.Count == 10, "ten copper smelters", ids.Count.ToString());
            long start = origin + 600, restore = start + (longOutlet ? 32400 : 3000);
            long finish = restore + (longOutlet ? 3600 : 1800);
            Check(GameMain.gameTick >= origin && GameMain.gameTick < start - 300, "fixture loaded before scheduled boundary");
            Record("fixtureBoundary", new { mode, origin, start, restore, finish, first, last, inBox, outBox, generator, net, longOutlet });
            var events = new List<object>();
            var observations = new List<object>();
            Record("fixtureChanges", events);
            Record("fixtureCopper", observations);
            int stock = 0;
            PowerGeneratorComponent detached = default;
            bool wasLive = true;
            long lastObservation = -1;
            InstallLogicHookOnly();
            Record("fixtureAudit", BuildFeatureAudit());
            CheckWorldAudit();
            // Copy the native scenario task span after LogicFrame. Never call the
            // determinator directly, change progress, or patch its observer.
            var tm = GameMain.logic.threadController.threadManager;
            int scenarioIndex = tm.GetTaskIndexByEnumValue((int)EGameLogicTask.Scenario);
            bool observeGoal = !longOutlet && (mode == "control" || mode == "proliferated");
            long firstObserved = start - 300;
            int steps = checked((int)(finish - firstObserved + 1));
            long[] begins = new long[steps], ends = new long[steps];
            bool[] liveAtEnd = new bool[steps];
            if (observeGoal)
            {
                Check(scenarioIndex >= 0, "scenario task present");
                SetProfilerState(true);
                nativeCountersEnabled = true;
                nativeCounterFrequency = PerformanceCounter.Frequency;
            }
            fixtureStep = tick =>
            {
                if (tick < start - 300 || tick > finish) return;
                // Observe the unmodified end of the step, then change only the upstream
                // storage or generator. The first affected update is the following tick.
                var d = GameMain.gameScenario.goalLogic.determinators.FirstOrDefault(x => x?.protoId == 2402);
                bool live = d != null && d.isInitedAndNotFinished;
                if (observeGoal)
                {
                    int index = (int)(tick - firstObserved);
                    begins[index] = tm.performanceCountersOnTaskBegin[scenarioIndex];
                    ends[index] = tm.performanceCountersOnTaskEnd[scenarioIndex];
                    liveAtEnd[index] = live;
                }
                bool changed = live != wasLive;
                wasLive = live;
                if (changed || (tick - origin) % 150 == 0 || tick == start + 1 || tick == restore + 1)
                {
                    feedPhaseLabel = tick <= start ? "before" : tick <= restore ? mode : "recovery";
                    RunCheckpoint(tick);
                    // Completed goals leave the active determinator list. Consult
                    // the persisted goal data separately from the active flag.
                    var goal = GameMain.data.goalSystem.GetGoalDataById(2402);
                    observations.Add(CopperSnapshot(f, ids, input, output, genId, net, tick, live, goal));
                    lastObservation = tick;
                }
                if (longOutlet && tick == firstObserved)
                {
                    // Same initial stock on both arms. Capture the pre-fill
                    // inventory above and account for every external item.
                    foreach (int item in new[] { 1001, 1002 })
                    {
                        int boxes = 0, amount = 0;
                        for (int i = 1; i < f.entityCursor; i++)
                        {
                            var e = f.entityPool[i];
                            if (e.id != i || e.protoId != 2101 || e.storageId <= 0) continue;
                            var store = f.factoryStorage.storagePool[e.storageId];
                            if (store.GetItemCount(item) < 1000) continue;
                            boxes++;
                            amount += store.AddItem(item, 1200, 0, out _, false);
                        }
                        Check(boxes == 8 && amount == 9600, "long control starts with sufficient finite ore", item.ToString());
                        events.Add(new { tick, item, amount, boxes, inc = 0 });
                    }
                }
                if (tick == start)
                {
                    if (mode == "shortage" || mode == "proliferated")
                    {
                        int count = input.GetItemCount(1002);
                        stock = input.TakeItem(1002, count, out int inc);
                        Check(stock > 0 && stock == count && inc == 0, "remove selected unsprayed input");
                        int returned = mode == "proliferated" ? input.AddItem(1002, stock, 4 * stock, out _, false) : 0;
                        Check(mode != "proliferated" || returned == stock, "equal upstream stack with spray points");
                        events.Add(new { tick, item = 1002, amount = returned - stock, removed = stock, returned, inc = 4 * returned });
                    }
                    else if (mode == "blocked")
                    {
                        stock = output.AddItem(1104, 20000, 0, out _, false);
                        Check(stock > 0 && output.AddItem(1104, 1, 0, out _, false) == 0, "outlet full");
                        events.Add(new { tick, item = 1104, amount = stock, inc = 0 });
                    }
                    else if (mode == "blackout")
                    {
                        // Park the partially burning rod as well as the queued rods.
                        // ClearFuel removes only the queue, leaving the active rod burning.
                        detached = f.powerSystem.genPool[genId];
                        Check(detached.fuelCount > 0 && detached.fuelId == 1803, "finite fuel stock");
                        f.powerSystem.genPool[genId].ClearFuel();
                        f.powerSystem.genPool[genId].fuelEnergy = 0;
                        f.powerSystem.genPool[genId].curFuelId = 0;
                        events.Add(new { tick, item = 1803, amount = -detached.fuelCount, joules = -detached.fuelEnergy });
                    }
                }
                if (tick == restore)
                {
                    if (mode == "shortage")
                    {
                        int amount = input.AddItem(1002, stock, 0, out _, false);
                        Check(amount == stock, "return exact input");
                        events.Add(new { tick, item = 1002, amount, inc = 0 });
                    }
                    if (mode == "blocked")
                    {
                        int amount = output.TakeItem(1104, stock, out int inc);
                        Check(amount == stock && inc == 0, "remove exact output obstruction");
                        events.Add(new { tick, item = 1104, amount = -amount, inc });
                    }
                    if (mode == "blackout")
                    {
                        f.powerSystem.genPool[genId].SetNewFuel(detached.fuelId, detached.fuelCount, detached.fuelInc);
                        f.powerSystem.genPool[genId].fuelEnergy = detached.fuelEnergy;
                        f.powerSystem.genPool[genId].curFuelId = detached.curFuelId;
                        events.Add(new { tick, item = 1803, amount = (int)detached.fuelCount, joules = detached.fuelEnergy });
                    }
                }
            };
            double limit = Now + (longOutlet ? 785 : 240);
            try
            {
                while (GameMain.gameTick < finish && status != "FAIL")
                {
                    if (Now > limit) throw new TimeoutException("mixture fixture");
                    yield return null;
                }
            }
            finally { fixtureStep = null; }
            WriteCheckpointFiles();
            if (observeGoal)
            {
                int valid = 0;
                using (var spanFile = new StreamWriter(Path.Combine(runDir, "goal-spans.csv"), false, new System.Text.UTF8Encoding(false)))
                {
                    spanFile.WriteLine("tick,begin,end,live");
                    for (int i = 0; i < steps; i++)
                    {
                        if (begins[i] > 0 && ends[i] >= begins[i]) valid++;
                        spanFile.WriteLine($"{firstObserved+i},{begins[i]},{ends[i]},{(liveAtEnd[i] ? 1 : 0)}");
                    }
                }
                Record("goalClock", new { firstObserved, finish, steps, valid, frequency = nativeCounterFrequency });
                GoalData final = GameMain.data.goalSystem.GetGoalDataById(2402);
                Check(final != null && final.stage == (mode == "proliferated" ? EGoalStage.Completed : EGoalStage.Enabled),
                    "native final goal stage", final?.stage.ToString() ?? "missing");
                Record("goalState", new { stage = final.stage.ToString(), final.currentValue, final.targetValue });
            }
            Check(lastObservation == finish && GameMain.gameTick >= finish, "exact final mixture checkpoint");
            int expectedChanges = mode == "control" ? 0 : mode == "proliferated" ? 1 : 2;
            Check(events.Count == expectedChanges + (longOutlet ? 2 : 0), "complete fixture interventions");
            Record("fixtureEndGoal", GoalSummary());
        }

        private static object CopperSnapshot(PlanetFactory f, List<int> ids, StorageComponent input,
            StorageComponent output, int generator, int net, long tick, bool live, GoalData goal)
        {
            var grid = f.powerSystem.netPool[net];
            var gen = f.powerSystem.genPool[generator];
            var machines = ids.Select(id =>
            {
                var a = f.factorySystem.assemblerPool[id];
                return new { id, a.replicating, a.recipeId, a.time, a.cycleCount, a.extraTime,
                    a.extraCycleCount, a.speedOverride, a.extraSpeed, a.forceAccMode,
                    a.incUsed, a.extraPowerRatio, inc = a.incServed[0], served = a.served[0],
                    produced = a.produced[0], need = a.needs[0],
                    required = f.powerSystem.consumerPool[a.pcId].requiredEnergy };
            }).ToArray();
            int upstream = input.GetItemCount(1002, out int points);
            return new
            {
                tick, upstream, points, downstream = output.GetItemCount(1104),
                grid.energyCapacity, grid.energyRequired, grid.energyServed, grid.consumerRatio,
                gen.fuelCount, gen.fuelEnergy, gen.curFuelId, machines,
                goal2402 = goal == null ? null : new { live,
                    state = goal.stage.ToString(), goal.currentValue, goal.targetValue }
            };
        }
    }
}
