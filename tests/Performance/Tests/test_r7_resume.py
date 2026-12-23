import copy
import json
import os
import shutil
import sys
import tempfile
import unittest
import unittest.mock

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
ANALYSIS_DIR = os.path.normpath(os.path.join(HERE, "..", "Analysis"))
if ANALYSIS_DIR not in sys.path:
    sys.path.insert(0, ANALYSIS_DIR)

import perf115_validation_v2 as V
import s2_resume_compare as R7
import test_analysis as T

PROBE_SHA = "d" * 64
READY = 10243
OBS_END = 14240
PLANETS = [103, 211, 310, 408]
WINDOW_START = 10560
WINDOW_END = 13920
SVC = R7.EXPECTED_SERVICED
EA = SVC // 2
DA = SVC - EA
CYCLE = 60
TIME_STEP = 10000


def write_json(path, obj):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(obj, f)


def write_text(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)


def phase_early(tick):
    return ((tick - 12960) + 10) % CYCLE


def phase_group(arm, group, tick):
    p = phase_early(tick)
    if arm == "D" and group == "delayed":
        return (p + 30) % CYCLE
    return p


def hist_for_phase(count, phase):
    if count <= 0:
        return ",".join(["0"] * 10)
    bucket = min(9, int((phase % CYCLE) * 10 // CYCLE))
    arr = [0] * 10
    arr[bucket] = int(count)
    return ",".join(str(x) for x in arr)


def wraps_since(p0, elapsed):
    return (p0 + elapsed) // CYCLE


def group_cycles(arm, tick):
    base_e, base_d = 10_000_000, 20_000_000
    if tick < 12960:
        return base_e, base_d
    elapsed = tick - 12960
    e = base_e + EA * wraps_since(10, elapsed)
    p0_d = 10 if arm == "S" else 40
    d = base_d + DA * wraps_since(p0_d, elapsed)
    return e, d


def feed_tick_schedule():
    ticks = []
    for t in range(READY + 1, OBS_END + 1):
        if t == 12830:
            ticks.append((t, "split"))
        elif t % 160 == 0:
            ticks.append((t, "cadence"))
    return ticks


def record_phase(tick):
    return "measure" if WINDOW_START < tick <= WINDOW_END else "outside"


def make_feed_records(mode, arm):
    M2 = mode == "M2"

    def base(tick, phase):
        ec, dc = group_cycles(arm, tick)
        return {
            "tick": tick, "readyTick": READY, "plannedTick": READY if phase == "prime" else tick,
            "actualTick": READY if phase == "prime" else tick, "phase": phase,
            "startOffsetMs": 0.0, "endOffsetMs": 1.0, "durationMs": 1.0,
            "affected": SVC, "provided": 0, "output": 0, "active": SVC,
            "action": "supply+clear", "supplyEnabled": True, "clearEnabled": True,
            "suppliedAssemblers": SVC, "suppliedChanged": SVC, "clearedAssemblers": SVC, "clearedNonZero": 0,
            "supplyMode": "all",
            "earlyAffected": EA, "delayedAffected": DA, "earlyActive": EA, "delayedActive": DA,
            "earlySuppliedAssemblers": EA, "delayedSuppliedAssemblers": DA,
            "earlyClearedAssemblers": EA, "delayedClearedAssemblers": DA,
            "earlyProvided": 0, "delayedProvided": 0, "earlyOutput": 0, "delayedOutput": 0,
            "earlyCycles": ec, "delayedCycles": dc,
            "earlyServed": 8 * EA, "delayedServed": 8 * DA,
            "earlyProducedStock": 0, "delayedProducedStock": 0,
            "earlyNeedsStock": 0, "delayedNeedsStock": 0,
            "earlyProgressHistogram": hist_for_phase(EA, phase_group(arm, "early", tick)) if M2 else "",
            "delayedProgressHistogram": hist_for_phase(DA, phase_group(arm, "delayed", tick)) if M2 else "",
        }

    recs = []
    p = base(READY, "prime")
    p.update({"provided": 0, "earlyProvided": 0, "delayedProvided": 0, "suppliedChanged": 0,
              "suppliedAssemblers": SVC, "clearedAssemblers": SVC, "clearedNonZero": 0,
              "earlyOutput": 0, "delayedOutput": 0, "output": 0})
    p["earlyProgressHistogram"] = hist_for_phase(EA, phase_group(arm, "early", READY)) if M2 else ""
    p["delayedProgressHistogram"] = hist_for_phase(DA, phase_group(arm, "delayed", READY)) if M2 else ""
    recs.append(p)

    stable_ticks = list(range(12960, 13921, 160))
    prev_cycles = group_cycles(arm, stable_ticks[0])
    stable_snap = {}
    for tick in stable_ticks:
        ec, dc = group_cycles(arm, tick)
        if tick == stable_ticks[0]:
            snap = {"served": {"early": 2 * EA, "delayed": 2 * DA},
                    "provided": {"early": 6 * EA, "delayed": 6 * DA},
                    "stock": {"early": EA, "delayed": DA},
                    "output": {"early": EA, "delayed": DA}}
        else:
            cdelta = {"early": ec - prev_cycles[0], "delayed": dc - prev_cycles[1]}
            snap = {
                "served": {"early": 8 * EA - cdelta["early"], "delayed": 8 * DA - cdelta["delayed"]},
                "provided": {"early": cdelta["early"], "delayed": cdelta["delayed"]},
                "stock": {"early": cdelta["early"], "delayed": cdelta["delayed"]},
                "output": {"early": cdelta["early"], "delayed": cdelta["delayed"]},
            }
        prev_cycles = (ec, dc)
        stable_snap[tick] = snap

    for t, kind in feed_tick_schedule():
        phase = record_phase(t)
        ec, dc = group_cycles(arm, t)
        r = base(t, phase)
        r["earlyCycles"], r["delayedCycles"] = ec, dc
        paused = 11520 <= t < 12800
        if t == 12800:
            r.update({"active": 0, "earlyActive": 0, "delayedActive": 0,
                      "earlyServed": 0, "delayedServed": 0,
                      "earlyClearedAssemblers": EA, "delayedClearedAssemblers": DA,
                      "clearedAssemblers": SVC, "clearedNonZero": 0,
                      "earlyOutput": 0, "delayedOutput": 0, "output": 0,
                      "earlyProducedStock": 0, "delayedProducedStock": 0,
                      "earlyProgressHistogram": hist_for_phase(0, 0) if M2 else "",
                      "delayedProgressHistogram": hist_for_phase(0, 0) if M2 else ""})
            if arm == "S":
                r.update({"supplyMode": "all", "action": "supply+clear", "provided": 8 * SVC,
                          "earlyProvided": 8 * EA, "delayedProvided": 8 * DA,
                          "suppliedChanged": SVC,
                          "earlySuppliedAssemblers": EA, "delayedSuppliedAssemblers": DA,
                          "suppliedAssemblers": SVC})
            else:
                r.update({"supplyMode": "early", "action": "supply-early+clear", "provided": 8 * EA,
                          "earlyProvided": 8 * EA, "delayedProvided": 0,
                          "suppliedChanged": EA,
                          "earlySuppliedAssemblers": EA, "delayedSuppliedAssemblers": 0,
                          "suppliedAssemblers": EA})
        elif t == 12830:
            if arm == "S":
                r.update({"supplyMode": "none", "action": "traverse-only", "supplyEnabled": False,
                          "clearEnabled": False, "provided": 0, "earlyProvided": 0, "delayedProvided": 0,
                          "suppliedAssemblers": 0, "suppliedChanged": 0,
                          "earlySuppliedAssemblers": 0, "delayedSuppliedAssemblers": 0,
                          "clearedAssemblers": 0, "clearedNonZero": 0,
                          "earlyClearedAssemblers": 0, "delayedClearedAssemblers": 0,
                          "earlyOutput": 0, "delayedOutput": 0, "output": 0,
                          "earlyServed": 7 * EA, "delayedServed": 7 * DA,
                          "earlyProducedStock": 0, "delayedProducedStock": 0,
                          "earlyProgressHistogram": hist_for_phase(EA, phase_group(arm, "early", t)) if M2 else "",
                          "delayedProgressHistogram": hist_for_phase(DA, phase_group(arm, "delayed", t)) if M2 else ""})
            else:
                r.update({"supplyMode": "delayed", "action": "supply-delayed-only", "clearEnabled": False,
                          "provided": 8 * DA, "earlyProvided": 0, "delayedProvided": 8 * DA,
                          "suppliedAssemblers": DA, "suppliedChanged": DA,
                          "earlySuppliedAssemblers": 0, "delayedSuppliedAssemblers": DA,
                          "clearedAssemblers": 0, "clearedNonZero": 0,
                          "earlyClearedAssemblers": 0, "delayedClearedAssemblers": 0,
                          "earlyOutput": 0, "delayedOutput": 0, "output": 0,
                          "active": EA, "earlyActive": EA, "delayedActive": 0,
                          "earlyServed": 7 * EA, "delayedServed": 0,
                          "earlyProducedStock": 0, "delayedProducedStock": 0,
                          "earlyProgressHistogram": hist_for_phase(EA, phase_group(arm, "early", t)) if M2 else "",
                          "delayedProgressHistogram": hist_for_phase(0, 0) if M2 else ""})
        elif paused:
            r.update({"supplyMode": "none", "action": "clear-only", "supplyEnabled": False,
                      "provided": 0, "earlyProvided": 0, "delayedProvided": 0,
                      "suppliedAssemblers": 0, "suppliedChanged": 0,
                      "earlySuppliedAssemblers": 0, "delayedSuppliedAssemblers": 0,
                      "active": 0, "earlyActive": 0, "delayedActive": 0,
                      "earlyServed": 0, "delayedServed": 0,
                      "earlyClearedAssemblers": EA, "delayedClearedAssemblers": DA,
                      "clearedAssemblers": SVC, "clearedNonZero": 0,
                      "earlyOutput": 0, "delayedOutput": 0, "output": 0,
                      "earlyProducedStock": 0, "delayedProducedStock": 0,
                      "earlyProgressHistogram": hist_for_phase(0, 0) if M2 else "",
                      "delayedProgressHistogram": hist_for_phase(0, 0) if M2 else ""})
        elif t in stable_snap:
            sn = stable_snap[t]
            r.update({
                "provided": sn["provided"]["early"] + sn["provided"]["delayed"],
                "earlyProvided": sn["provided"]["early"], "delayedProvided": sn["provided"]["delayed"],
                "suppliedChanged": SVC, "suppliedAssemblers": SVC,
                "earlySuppliedAssemblers": EA, "delayedSuppliedAssemblers": DA,
                "output": sn["output"]["early"] + sn["output"]["delayed"],
                "earlyOutput": sn["output"]["early"], "delayedOutput": sn["output"]["delayed"],
                "clearedAssemblers": SVC, "clearedNonZero": SVC,
                "earlyClearedAssemblers": EA, "delayedClearedAssemblers": DA,
                "earlyProducedStock": sn["stock"]["early"], "delayedProducedStock": sn["stock"]["delayed"],
                "earlyServed": sn["served"]["early"], "delayedServed": sn["served"]["delayed"],
                "earlyActive": EA, "delayedActive": DA, "active": SVC,
                "earlyProgressHistogram": hist_for_phase(EA, phase_group(arm, "early", t)) if M2 else "",
                "delayedProgressHistogram": hist_for_phase(DA, phase_group(arm, "delayed", t)) if M2 else "",
            })
        else:
            r.update({
                "provided": 2 * SVC, "earlyProvided": 2 * EA, "delayedProvided": 2 * DA,
                "suppliedChanged": SVC, "suppliedAssemblers": SVC,
                "earlySuppliedAssemblers": EA, "delayedSuppliedAssemblers": DA,
                "output": 2 * SVC, "earlyOutput": 2 * EA, "delayedOutput": 2 * DA,
                "clearedAssemblers": SVC, "clearedNonZero": SVC,
                "earlyClearedAssemblers": EA, "delayedClearedAssemblers": DA,
                "earlyProducedStock": 2 * EA, "delayedProducedStock": 2 * DA,
                "earlyServed": 6 * EA, "delayedServed": 6 * DA,
                "earlyActive": EA, "delayedActive": DA, "active": SVC,
                "earlyProgressHistogram": hist_for_phase(EA, phase_group(arm, "early", t)) if M2 else "",
                "delayedProgressHistogram": hist_for_phase(DA, phase_group(arm, "delayed", t)) if M2 else "",
            })
        recs.append(r)
    return recs


def split_int(total, n=4):
    base, rem = divmod(int(total), n)
    return [base + (1 if k < rem else 0) for k in range(n)]


def make_checkpoints(arm):
    rows = []
    scans = []
    idx = 0
    for t in range(10560, 13921, 160):
        idx += 1
        ec, dc = group_cycles(arm, t)
        total_cycles = ec + dc + 10
        cyc = split_int(total_cycles)
        if t < 12000:
            total_active, served_total = SVC, 8 * SVC
        elif t < 12800:
            total_active, served_total = 0, 0
        elif t == 12800:
            total_active = 0
            served_total = 8 * SVC if arm == "S" else 8 * EA
        else:
            total_active = SVC
            served_total = 8 * SVC
        if t >= 12960:
            time_total = (EA * phase_group(arm, "early", t) * TIME_STEP
                          + DA * phase_group(arm, "delayed", t) * TIME_STEP)
        else:
            time_total = 0
        active_per = split_int(total_active)
        served_per = split_int(served_total)
        time_per = split_int(time_total)
        assemblers_per = split_int(SVC)
        phase_label = "measure" if WINDOW_START < t <= WINDOW_END else "outside"
        for k, pid in enumerate(PLANETS):
            active = active_per[k]
            rows.append({
                "tick": t, "phase": phase_label,
                "kind": "checkpoint", "index": idx, "planetId": pid,
                "active": active, "cycles": cyc[k], "servedSum": served_per[k], "producedSum": 0,
                "needsSum": 0, "timeSum": time_per[k], "assemblers": assemblers_per[k],
                "powerRequired": 1000 if active else 0,
                "powerEnergyRequired": 4000 if active else 0,
                "powerEnergyServed": 4000 if active else 0,
                "powerEnergyCapacity": 10000,
                "stationStorage": "1001:100", "stationInTransitItems": "", "boxStorage": "",
                "productRegister": "", "consumeRegister": "",
            })
        scans.append({"tick": t, "index": idx, "rowCount": 4, "phase": phase_label,
                      "windowName": "measure" if phase_label == "measure" else "outside"})
    return rows, scans


def frame_profile(arm, tick, rep_idx):
    s_spikes = {12981 + 60 * k for k in range(16) if 12960 <= 12981 + 60 * k < 13920}
    d_spikes = set()
    for k in range(16):
        for base in (12981, 13011):
            tk = base + 60 * k
            if 12960 <= tk < 13920:
                d_spikes.add(tk)
    spikes = s_spikes if arm == "S" else d_spikes
    if tick in spikes:
        return (100.0 if arm == "S" else 55.0), (150.0 if arm == "S" else 80.0)
    return 20.0 + rep_idx * 0.01, 30.0


def make_m1_files(run_dir, rid, arm, rep_idx):
    ticks = list(range(WINDOW_START + 1, WINDOW_END + 1))
    feed_ticks = {t for t, _ in feed_tick_schedule() if WINDOW_START < t <= WINDOW_END}
    tcols = ["tick", "wall_ms"] + V.M1_METRIC_COLUMNS + ["event"]
    trows = []
    frames = []
    cum_ms = 0.0
    for i, t in enumerate(ticks):
        facility, frame_ms = frame_profile(arm, t, rep_idx)
        ev = "feed" if t in feed_ticks else ""
        cum_ms += frame_ms
        frames.append({"frame_index": i, "time_ms": cum_ms, "interval_ms": frame_ms,
                       "ticks_in_frame": 1, "event": ev})
        row = {c: 0.0 for c in tcols if c not in ("tick", "event")}
        row.update({"tick": t, "wall_ms": 25.0, "m_Scenario": 1.0, "w_FactoryFacility": facility,
                    "w_FactoryPowerSystem": 5.0, "event": ev})
        trows.append(row)
    write_text(os.path.join(run_dir, "measure.ticks.csv"),
               ",".join(tcols) + "\n" + "\n".join(",".join(str(r.get(c, "")) for c in tcols) for r in trows) + "\n")
    fcols = ["frame_index", "time_ms", "interval_ms", "ticks_in_frame", "event"]
    write_text(os.path.join(run_dir, "measure.frames.csv"),
               ",".join(fcols) + "\n" + "\n".join(",".join(str(r.get(c, "")) for c in fcols) for r in frames) + "\n")


class R7ResumeFixture:
    def __init__(self, tmp, write_m1=True):
        self.tmp = tmp
        self.root = os.path.join(tmp, "root")
        os.makedirs(os.path.join(self.root, "29659", "S2"), exist_ok=True)
        write_json(os.path.join(self.root, "probe-builds.json"), {})
        self.fixed = {
            "build": "29659", "scenario": "S2", "slot": "stress-midflight",
            "requestedWorkers": 15, "width": 3840, "height": 2160,
            "cameraPreset": "surface", "windowAction": "steady", "displayMode": "fullscreen",
            "autoThreadStrategy": 1, "warmupSeconds": 10, "windowCount": 1, "windowNames": "measure",
            "windowSecondsM1": 140, "windowSecondsM2": 140,
            "feedMode": "phases", "feedIntervalTicks": 160, "feedRemainder": 0, "primeFeed": True,
            "extraObservationSeconds": 0,
        }
        self.exp = {
            "schema": R7.EXPERIMENT_SCHEMA, "name": "synthetic r7", "probeVersion": V.R7_PROBE_VERSION,
            "fixed": self.fixed,
            "arms": {
                "S": {"feedClearDuringPause": True, "feedStopTick": 11520, "feedResumeTick": 12800,
                      "feedSplitTick": 12830, "feedDelayedResume": False},
                "D": {"feedClearDuringPause": True, "feedStopTick": 11520, "feedResumeTick": 12800,
                      "feedSplitTick": 12830, "feedDelayedResume": True},
            },
            "schedule": {
                "stopTick": 11520, "resumeTick": 12800, "splitTick": 12830, "stableTicks": 960,
                "segments": [
                    {"name": "steady", "startTick": 10640, "endTick": 11440, "stable": True},
                    {"name": "transition_stop", "startTick": 11520, "endTick": 12000, "stable": False},
                    {"name": "depleted", "startTick": 12000, "endTick": 12800, "stable": True},
                    {"name": "transition_resume", "startTick": 12800, "endTick": 12960, "stable": False},
                    {"name": "recovered", "startTick": 12960, "endTick": 13920, "stable": True},
                ],
                "m2Checkpoints": {"startTick": 10560, "endTick": 13920, "intervalTicks": 160},
            },
            "plans": {"m2": "plan-m2.json", "m1": "plan-m1.json"},
            "runs": {
                "m2": [{"runId": "r7-s2-m2-s", "arm": "S", "plan": "m2"},
                       {"runId": "r7-s2-m2-d", "arm": "D", "plan": "m2"}],
                "m1": [
                    {"runId": "r7-s2-m1-s1", "arm": "S", "replicate": 1, "plan": "m1"},
                    {"runId": "r7-s2-m1-d1", "arm": "D", "replicate": 1, "plan": "m1"},
                    {"runId": "r7-s2-m1-d2", "arm": "D", "replicate": 2, "plan": "m1"},
                    {"runId": "r7-s2-m1-s2", "arm": "S", "replicate": 2, "plan": "m1"},
                    {"runId": "r7-s2-m1-s3", "arm": "S", "replicate": 3, "plan": "m1"},
                    {"runId": "r7-s2-m1-d3", "arm": "D", "replicate": 3, "plan": "m1"},
                ],
            },
            "requirements": {
                "minM1PerArm": 3, "minStableTicks": 600, "minRunningActiveFraction": 0.95,
                "maxStoppedActiveFraction": 0.0, "requireM2Pair": True, "requireM1Interleaving": True,
                "requireStableMaterialEquivalence": True, "stableComparisonTicks": 960,
                "stableComparisonSegment": "recovered", "expectedCycleTicks": 60,
            },
        }
        self.exp_path = os.path.join(self.root, "experiment.json")
        write_json(self.exp_path, self.exp)
        def entry(rid, arm, mode):
            return {
                "build": "29659", "scenario": "S2", "slot": "stress-midflight",
                "warmupSeconds": 10, "windowSeconds": 140, "windowCount": 1, "windowNames": "measure",
                "requestedWorkers": 15, "width": 3840, "height": 2160, "cameraPreset": "surface",
                "windowAction": "steady", "displayMode": "fullscreen", "autoThreadStrategy": 1,
                "feedMode": "phases", "feedIntervalTicks": 160, "feedRemainder": 0, "primeFeed": True,
                "extraObservationSeconds": 0, "componentDetail": False, "saveAndFingerprint": False,
                "expectColdLoad": False, "runId": rid, "mode": mode,
                "feedClearDuringPause": True, "feedStopTick": 11520, "feedResumeTick": 12800,
                "feedSplitTick": 12830, "feedDelayedResume": arm == "D",
                "checkPlan": "s2-historical" if mode == "M2" else "none",
                **({"checkStartTick": 10560, "checkEndTick": 13920, "checkIntervalTicks": 160} if mode == "M2" else {}),
            }
        m2_doc = {"schema": V.PLAN_SCHEMA, "runs": [entry("r7-s2-m2-s", "S", "M2"), entry("r7-s2-m2-d", "D", "M2")]}
        m1_doc = {"schema": V.PLAN_SCHEMA, "runs": [entry(s["runId"], s["arm"], "M1") for s in self.exp["runs"]["m1"]]}
        write_json(os.path.join(self.root, "plan-m2.json"), m2_doc)
        write_json(os.path.join(self.root, "plan-m1.json"), m1_doc)
        m2_by_id = {e["runId"]: e for e in V.canonical_plan(m2_doc)["runs"]}
        m1_by_id = {e["runId"]: e for e in V.canonical_plan(m1_doc)["runs"]}
        self.reports, self.launches, self.identities, self.dirs = {}, {}, {}, {}
        all_specs = self.exp["runs"]["m2"] + self.exp["runs"]["m1"]
        for idx, spec in enumerate(all_specs):
            rid, arm = spec["runId"], spec["arm"]
            mode = "M2" if rid in m2_by_id else "M1"
            entry_c = (m2_by_id if mode == "M2" else m1_by_id)[rid]
            cfg = {
                "runId": rid, "build": "29659", "scenario": "S2", "mode": mode, "slot": "stress-midflight",
                "warmupSeconds": 10.0, "windowSeconds": 140.0, "windowCount": 1, "windowNames": "measure",
                "extraObservationSeconds": 0.0, "requestedWorkers": 15, "expectedWidth": 3840, "expectedHeight": 2160,
                "cameraPreset": "surface", "windowAction": "steady",
                "feedMode": "phases", "feedIntervalTicks": 160, "feedRemainder": 0,
                "feedStopAfterReadyTicks": -1, "feedResumeAfterReadyTicks": -1, "primeFeed": True,
                "checkPlan": entry_c["checkPlan"], "checkStartTick": entry_c.get("checkStartTick", 10320),
                "checkEndTick": entry_c.get("checkEndTick", 11040), "checkIntervalTicks": entry_c.get("checkIntervalTicks", 120),
                "componentDetail": False, "saveAndFingerprint": False, "expectColdLoad": False,
                "feedClearDuringPause": True, "feedStopTick": 11520, "feedResumeTick": 12800,
                "feedSplitTick": 12830, "feedDelayedResume": arm == "D",
            }
            feeds = make_feed_records(mode, arm)
            m = {
                "readyTick": READY, "feedObservationEndTick": OBS_END,
                "s2Ready": {"serviced": SVC, "active": SVC, "factories": 4, "totalEntities": 1993717,
                            "reservedRecipe": 1024, "shipsInTransit": 320},
                "goal.afterLoad": {"activeCount": 1, "determinatorCursor": 50,
                                   "active": [{"index": 39, "type": "D", "protoId": 2402, "parameters": [1]}],
                                   "target2402": [{"index": 39, "type": "D", "protoId": 2402, "parameters": [1], "active": True}]},
                "goal.afterFinalize": {"activeCount": 0, "determinatorCursor": 50, "active": [],
                                       "target2402": [{"index": 39, "type": "D", "protoId": 2402, "parameters": [1], "active": False}]},
            }
            report = {
                "schema": "titanworlds-perf115-run-v1", "probeVersion": V.R7_PROBE_VERSION,
                "runId": rid, "mode": mode, "scenario": "S2", "build": "29659", "status": "PASS",
                "stage": "complete", "uploadGuardPassed": True, "observersRemoved": True, "failure": "",
                "config": cfg, "measurements": m,
                "feedSummary": {"count": len(feeds), "records": feeds},
            }
            run_dir = os.path.join(self.root, "29659", "S2", rid)
            os.makedirs(run_dir, exist_ok=True)
            self.dirs[rid] = run_dir
            if mode == "M2":
                cps, scans = make_checkpoints(arm)
                report["checkpoints"] = cps
                report["checkpointScans"] = scans
                report["windows"] = [{"name": "measure", "startTick": WINDOW_START, "endTick": WINDOW_END}]
            else:
                report["windows"] = [{"name": "measure", "startTick": WINDOW_START, "endTick": WINDOW_END}]
                report["checkpoints"] = []
                report["checkpointScans"] = []
                if write_m1:
                    make_m1_files(run_dir, rid, arm, spec.get("replicate", 0))
            self.reports[rid] = report
            self.launches[rid] = {"startedUtc": f"2026-12-18T00:00:{idx * 10:02d}.0000000Z",
                                  "optionsReadback": {"autoThreadStrategy": 1},
                                  "probeSha256": PROBE_SHA}
            self.identities[rid] = {"probeVersion": V.R7_PROBE_VERSION, "probeAssemblySha256": PROBE_SHA,
                                    "fullScreen": True}

    def fake_validate(self, run_dir, expected_plan=None, probe_manifest=None, strict=True, allow_legacy=False):
        rid = os.path.basename(os.path.normpath(run_dir))
        return {"errors": [], "report": self.reports[rid], "launch": self.launches[rid],
                "identity": self.identities[rid]}

    def analyze(self, *, m2_only=False):
        with unittest.mock.patch.object(V, "validate_run_dir", side_effect=self.fake_validate):
            return R7.analyze(self.root, self.exp_path, m2_only=m2_only)


class R7ResumeCompareTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="r7-resume-tests-")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def _fx(self):
        return R7ResumeFixture(self.tmp)

    def test_m2_gate_never_promotes_partial_timing(self):
        fx = self._fx()
        for rid, path in fx.dirs.items():
            if fx.reports[rid]["mode"] == "M1":
                shutil.rmtree(path)
        gate = fx.analyze(m2_only=True)
        self.assertTrue(gate["pass"], gate["errors"])
        self.assertFalse(gate["formalConclusion"])
        self.assertEqual(len(gate["runs"]), 2)
        self.assertFalse(gate["m1"])
        self.assertIn("No performance conclusion", R7.render_markdown(gate))
        self.assertFalse(fx.analyze()["pass"])
        ev = next(e for e in fx.reports["r7-s2-m2-d"]["feedSummary"]["records"] if e["tick"] == 13920)
        ev["earlyCycles"] += 1
        ev["delayedCycles"] -= 1
        self.assertFalse(fx.analyze(m2_only=True)["pass"])
        shutil.rmtree(fx.dirs["r7-s2-m2-d"])
        self.assertFalse(fx.analyze(m2_only=True)["pass"])

    def test_driver_owned_options_need_actual_evidence(self):
        fx = self._fx()
        rid = "r7-s2-m2-s"
        self.assertTrue(fx.analyze(m2_only=True)["pass"])
        original = fx.fake_validate
        def with_warning(*args, **kwargs):
            return dict(original(*args, **kwargs), warnings=["test warning"])
        with unittest.mock.patch.object(fx, "fake_validate", side_effect=with_warning):
            result = fx.analyze(m2_only=True)
            self.assertTrue(result["pass"])
            self.assertIn(f"{rid}: test warning", R7.render_markdown(result))
        for obj, field, bad, label in (
            (fx.identities[rid], "fullScreen", False, "displayMode"),
            (fx.launches[rid]["optionsReadback"], "autoThreadStrategy", 0, "autoThreadStrategy"),
        ):
            saved = obj[field]
            for value in (bad, None):
                obj[field] = value
                result = fx.analyze(m2_only=True)
                self.assertFalse(result["pass"])
                self.assertIn(label, " ".join(result["errors"]))
            obj[field] = saved

    def test_zero_tick_elapsed_time_and_boundary_assignment(self):
        # Frame 2 spans two segments. Elapsed time splits 50/50, while both
        # segments include the full frame in the display latency distribution.
        frames = []
        for i, (n, start, ms) in enumerate([(1, 1, 30), (0, 2, 120), (2, 2, 80), (0, 4, 20)]):
            frames.append(dict(index=i, ticks_in_frame=n, tick_start=start, interval_ms=ms,
                               feed=False, near_feed=False))
        data = dict(start=0, end=3, window={}, frames=frames, zeroTickFrames=2, zeroTickWallMs=140,
                    tick_frame={1: 0, 2: 2, 3: 2}, ticks={i: {"tick": i} for i in (1, 2, 3)})
        parts = []
        for lo, hi in ((1, 2), (2, 3), (3, 4)):
            errors = []
            parts.append(R7._segment_m1("", {}, {"arm": "D"}, dict(name="split", startTick=lo, endTick=hi),
                                        data, [], errors, "case"))
            self.assertFalse(errors)
        self.assertEqual([p["zeroTickFrames"] for p in parts], [0, 1, 1])
        self.assertEqual([p["frameCount"] for p in parts], [1, 2, 2])
        self.assertAlmostEqual(sum(p["wallSeconds"] for p in parts), 0.25)
        self.assertEqual(parts[1]["frame"]["aboveCount"], 1)
        self.assertEqual(parts[1]["tps"], 6.25)

    def test_closed_logistics_loop_includes_in_transit_stock(self):
        fx = self._fx()
        for arm in ("s", "d"):
            row = next(x for x in fx.reports["r7-s2-m2-" + arm]["checkpoints"]
                       if x["tick"] == 13920 and x["planetId"] == 103)
            row.update(stationStorage="1001:70", stationInTransitItems="1001:30")
        self.assertTrue(fx.analyze(m2_only=True)["pass"])
        row["stationInTransitItems"] = "1001:29"
        result = fx.analyze(m2_only=True)
        self.assertFalse(result["pass"])
        self.assertIn("in-transit inventory imbalance", " ".join(result["errors"]))

    def test_positive_pairing_m2_reconciliation_histograms_and_m1_peaks(self):
        fx = self._fx()
        res = fx.analyze()
        self.assertTrue(res["pass"], res["errors"])
        self.assertTrue(res["formalConclusion"])
        eq = res["m2"]["stableEquivalence"]
        self.assertTrue(eq["equal"])
        self.assertTrue(eq["groupEqual"])
        self.assertTrue(eq["arms"]["S"]["qualified"])
        self.assertTrue(eq["arms"]["D"]["qualified"])
        self.assertEqual(res["m2"]["S"]["state"]["stable"]["cyclesDelta"], 31881632)
        self.assertEqual(res["m2"]["D"]["state"]["stable"]["cyclesDelta"], 31881632)
        self.assertEqual(res["m2"]["S"]["state"]["stable"]["providedSum"], 31881632)
        self.assertEqual(res["m2"]["D"]["state"]["stable"]["clearedOutputSum"], 31881632)
        for arm in ("S", "D"):
            gd = res["m2"][arm]["feed"]["stable"]["groupCycleDelta"]
            self.assertEqual(gd, {"early": 16 * EA, "delayed": 16 * DA, "total": 31881632})
            self.assertEqual(res["m2"][arm]["goals"]["goal.afterFinalize"]["target2402"][0]["protoId"], 2402)
        self.assertTrue(res["m2"]["phaseValidation"]["valid"])
        self.assertTrue(res["m2"]["phaseValidation"]["established"])
        self.assertTrue(res["boundaryAlignment"]["valid"])
        self.assertEqual(res["m1"]["firstArmsPerPair"], ["S", "D", "S"])
        self.assertEqual(res["m1"]["invalidProcesses"], [])
        seg = res["m1"]["perSegment"]["recovered"]
        self.assertEqual(seg["arms"]["S"]["processCount"], 3)
        self.assertEqual(seg["arms"]["D"]["processCount"], 3)
        self.assertEqual(len(seg["paired"]), 3)
        pc = seg["peakComparison"]
        self.assertEqual(pc["splitVerdict"], "INTERVENTION_ESTABLISHED_PEAK_SPLIT_OBSERVED")
        self.assertEqual(pc["improvementConclusion"], "descriptive_only_no_speedup_claim")
        self.assertEqual(pc["arms"]["D"]["splitDetectedProcessCount"], 3)
        self.assertEqual(pc["arms"]["S"]["splitDetectedProcessCount"], 0)
        self.assertEqual(res["intervention"]["status"], "INTERVENTION_ESTABLISHED_PEAK_SPLIT_OBSERVED")
        sd = res["m2"]["S"]["feed"]["stable"]["hist"]
        dd = res["m2"]["D"]["feed"]["stable"]["hist"]
        self.assertIsNotNone(sd["split"])
        self.assertEqual(sum(dd["split"]["delayed"]), 0)
        self.assertGreater(sum(dd["split"]["early"]), 0)
        for row in res["m2"]["phaseValidation"]["D"]["stable"]:
            self.assertTrue(abs(row["offsetDelayedMinusEarlyTicks"] - 30.0) <= 10.0)
        text = R7.render_markdown(res)
        self.assertIn("INTERVENTION_ESTABLISHED_PEAK_SPLIT_OBSERVED", text)
        self.assertIn("boundary alignment", text)

    def test_intervention_not_established_and_no_split_are_separate(self):
        fx = self._fx()
        for rid, rec in fx.reports.items():
            if rec["mode"] != "M1" or not rid.endswith(("d1", "d2", "d3")):
                continue
            make_m1_files(fx.dirs[rid], rid, "S", int(rid[-1]))
        res = fx.analyze()
        self.assertTrue(res["pass"], res["errors"])
        pc = res["m1"]["perSegment"]["recovered"]["peakComparison"]
        self.assertEqual(pc["splitVerdict"], "INTERVENTION_ESTABLISHED_NO_PEAK_SPLIT_OBSERVED")
        self.assertEqual(res["intervention"]["status"], "INTERVENTION_ESTABLISHED_NO_PEAK_SPLIT_OBSERVED")
        fx = self._fx()
        for rec in fx.reports["r7-s2-m2-d"]["feedSummary"]["records"]:
            if rec["tick"] in range(12960, 13921, 160):
                rec["delayedProgressHistogram"] = rec["earlyProgressHistogram"]
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["formalConclusion"])
        self.assertFalse(res["m2"]["phaseValidation"]["valid"])
        self.assertEqual(res["intervention"]["status"], "INTERVENTION_NOT_ESTABLISHED")
        self.assertEqual(res["m1"]["perSegment"]["recovered"]["peakComparison"]["splitVerdict"],
                         "INTERVENTION_NOT_ESTABLISHED")
        self.assertTrue(any("phase offset" in e or "not in phase" in e for e in res["errors"]), res["errors"])

    def test_audit_counterexamples_rejected(self):
        def event(rec, tick):
            return next(x for x in rec["feedSummary"]["records"] if x["tick"] == tick)

        fx = self._fx()
        f = event(fx.reports["r7-s2-m2-d"], 13920)
        f["earlyCycles"] += 1
        f["delayedCycles"] -= 1
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["formalConclusion"])
        self.assertFalse(res["m2"]["stableEquivalence"]["equal"])
        self.assertFalse(res["m2"]["stableEquivalence"]["groupEqual"])
        self.assertFalse(res["m2"]["stableEquivalence"]["arms"]["D"]["qualified"])
        self.assertTrue(any("r7-s2-m2-d" in e and "early" in e and "15940817" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        del event(fx.reports["r7-s2-m2-d"], 13920)["delayedCycles"]
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["m2"]["stableEquivalence"]["equal"])
        self.assertTrue(any("delayedCycles" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        for r in fx.reports["r7-s2-m2-d"]["feedSummary"]["records"]:
            r["earlyAffected"], r["delayedAffected"] = 0, SVC
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["m2"]["stableEquivalence"]["equal"])
        self.assertTrue(any("group" in e and ("0" in e or "empty" in e) for e in res["errors"]), res["errors"])
        fx = self._fx()
        for row in fx.reports["r7-s2-m2-d"]["checkpoints"]:
            if row["tick"] == 13920:
                row["timeSum"] += 100000000
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["m2"]["phaseValidation"]["valid"])
        self.assertTrue(any("WIP timeSum progression" in e or "timeSum" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        del fx.reports["r7-s2-m2-d"]["measurements"]["goal.afterFinalize"]
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("r7-s2-m2-d" in e and "goal.afterFinalize" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        del fx.reports["r7-s2-m1-s1"]["measurements"]["goal.afterLoad"]
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertEqual(res["intervention"]["status"], "TIMING_NOT_QUALIFIED")
        self.assertEqual(res["m1"]["validProcessCount"], 5)
        self.assertEqual(len(res["m1"]["perSegment"]["recovered"]["paired"]), 2)
        self.assertTrue(any("r7-s2-m1-s1" in e and "goal.afterLoad" in e for e in res["errors"]), res["errors"])

    def test_m1_per_process_missing_cycles_and_supply_are_named_and_excluded(self):
        fx = self._fx()
        e = next(x for x in fx.reports["r7-s2-m1-d1"]["feedSummary"]["records"] if x["tick"] == 13920)
        e["delayedCycles"] -= 30
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["formalConclusion"])
        txt = " | ".join(res["errors"])
        self.assertIn("r7-s2-m1-d1", txt)
        self.assertIn("M1 material mismatch arm D group delayed cycle delta", txt)
        self.assertIn("-30", txt)
        self.assertIn("shortfall 30", txt)
        self.assertIn({"runId": "r7-s2-m1-d1", "arm": "D"}, res["m1"]["invalidProcesses"])
        seg = res["m1"]["perSegment"]["recovered"]
        self.assertEqual(seg["arms"]["D"]["processCount"], 2)
        self.assertNotIn("r7-s2-m1-d1", [p["runId"] for p in seg["arms"]["D"]["processes"]])
        self.assertEqual(len(seg["paired"]), 2)
        self.assertNotIn(1, [p["replicate"] for p in seg["paired"]])
        fx = self._fx()
        e = next(x for x in fx.reports["r7-s2-m1-s1"]["feedSummary"]["records"] if x["tick"] == 13120)
        e["earlyProvided"] -= 4
        e["provided"] -= 4
        res = fx.analyze()
        self.assertFalse(res["pass"])
        txt = " | ".join(res["errors"])
        self.assertIn("r7-s2-m1-s1", txt)
        self.assertIn("group early", txt)
        self.assertIn("-4", txt)
        self.assertIn({"runId": "r7-s2-m1-s1", "arm": "S"}, res["m1"]["invalidProcesses"])
        fx = self._fx()
        del next(x for x in fx.reports["r7-s2-m1-s2"]["feedSummary"]["records"] if x["tick"] == 13920)["delayedServed"]
        res = fx.analyze()
        self.assertFalse(res["pass"])
        txt = " | ".join(res["errors"])
        self.assertIn("r7-s2-m1-s2", txt)
        self.assertIn("delayedServed", txt)
        self.assertIn({"runId": "r7-s2-m1-s2", "arm": "S"}, res["m1"]["invalidProcesses"])

    def test_missing_split_tick_and_wrong_split_actions_rejected(self):
        fx = self._fx()
        recs = fx.reports["r7-s2-m1-d1"]["feedSummary"]["records"]
        rec = next(r for r in recs if r["tick"] == 12830)
        recs.remove(rec)
        fx.reports["r7-s2-m1-d1"]["feedSummary"]["count"] = len(recs)
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("tick sequence" in e or "split tick" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        recs = fx.reports["r7-s2-m2-s"]["feedSummary"]["records"]
        rec = next(r for r in recs if r["tick"] == 12830)
        rec["provided"] = 8
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("traverse-only supplied" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        recs = fx.reports["r7-s2-m2-d"]["feedSummary"]["records"]
        rec = next(r for r in recs if r["tick"] == 12830)
        rec["clearEnabled"] = True
        rec["clearedAssemblers"] = SVC
        rec["output"] = 4
        rec["earlyOutput"] = 4
        rec["earlyProducedStock"] = 4
        rec["earlyClearedAssemblers"] = EA
        rec["delayedClearedAssemblers"] = DA
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("split tick" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        recs = fx.reports["r7-s2-m2-d"]["feedSummary"]["records"]
        rec = next(r for r in recs if r["tick"] == 12830)
        rec["earlyProvided"] = 8
        rec["earlySuppliedAssemblers"] = EA
        rec["suppliedAssemblers"] = SVC
        rec["suppliedChanged"] = SVC
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("D split tick supplied early" in e for e in res["errors"]), res["errors"])

    def test_resume_phase_and_group_half_negative_cases(self):
        fx = self._fx()
        recs = fx.reports["r7-s2-m2-d"]["feedSummary"]["records"]
        rec = next(r for r in recs if r["tick"] == 12800)
        rec.update({"supplyMode": "all", "action": "supply+clear", "provided": 8 * SVC,
                    "earlyProvided": 8 * EA, "delayedProvided": 8 * DA, "suppliedChanged": SVC,
                    "earlySuppliedAssemblers": EA, "delayedSuppliedAssemblers": DA,
                    "suppliedAssemblers": SVC})
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("D resume tick must be supply-early+clear" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        for rec in fx.reports["r7-s2-m2-s"]["feedSummary"]["records"]:
            rec["earlyAffected"], rec["delayedAffected"] = 6, 2
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("split group counts" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        recs = fx.reports["r7-s2-m2-d"]["feedSummary"]["records"]
        rec = next(r for r in recs if r["tick"] == 12830)
        rec["delayedActive"] = DA
        rec["active"] = SVC
        rec["delayedProgressHistogram"] = hist_for_phase(DA, 0)
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("delayed group not inactive" in e or "delayed histogram must be empty" in e for e in res["errors"]), res["errors"])

    def test_material_inequality_and_checkpoint_state_rejected(self):
        fx = self._fx()
        for row in fx.reports["r7-s2-m2-d"]["checkpoints"]:
            if row["tick"] == 13920:
                row["cycles"] += 1
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["m2"]["stableEquivalence"]["groupEqual"])
        self.assertTrue(any("cyclesDelta" in e or "group cycle" in e or "cycle delta" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        for row in fx.reports["r7-s2-m2-d"]["checkpoints"]:
            if row["tick"] == 12800:
                row["servedSum"] = 16
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("resume checkpoint servedSum" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        for row in fx.reports["r7-s2-m2-d"]["checkpoints"]:
            if row["tick"] == 13920:
                row["stationStorage"] = "1001:90"
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertFalse(res["m2"]["stableEquivalence"]["equal"])
        self.assertTrue(any("inventoryEnd" in e or "inventory" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        for row in fx.reports["r7-s2-m2-s"]["checkpoints"]:
            if row["tick"] == 13120 and row["planetId"] == 103:
                row["servedSum"] = 8
                row["powerEnergyServed"] = 50
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("servedSum" in e or "power" in e or "active" in e for e in res["errors"]), res["errors"])

    def test_window_pairs_interleaving_and_missing_run_rejected(self):
        fx = self._fx()
        fx.reports["r7-s2-m1-s1"]["windows"][0]["endTick"] = 13500
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("partial window" in e or "window ends" in e or "tick->frame" in e or "does not exactly cover" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        fx.launches["r7-s2-m1-d1"]["startedUtc"] = "2026-12-18T00:02:00.0000000Z"
        fx.launches["r7-s2-m1-s2"]["startedUtc"] = "2026-12-18T00:00:45.0000000Z"
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("chronological" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        shutil.rmtree(os.path.join(fx.root, "29659", "S2", "r7-s2-m1-d3"))
        res = fx.analyze()
        self.assertFalse(res["pass"])
        self.assertTrue(any("missing run directory" in e for e in res["errors"]), res["errors"])
        fx = self._fx()
        exp = copy.deepcopy(fx.exp)
        exp["runs"]["m1"][2]["replicate"] = 1
        p = os.path.join(self.tmp, "bad-exp.json")
        write_json(p, exp)
        errs = []
        R7._load_experiment(p, errs)
        self.assertTrue(any("duplicate replicates" in e for e in errs), errs)
        fx = self._fx()
        exp = copy.deepcopy(fx.exp)
        exp["runs"]["m1"] = [
            {"runId": "r7-s2-m1-s1", "arm": "S", "replicate": 1, "plan": "m1"},
            {"runId": "r7-s2-m1-d1", "arm": "D", "replicate": 1, "plan": "m1"},
            {"runId": "r7-s2-m1-s2", "arm": "S", "replicate": 2, "plan": "m1"},
            {"runId": "r7-s2-m1-d2", "arm": "D", "replicate": 2, "plan": "m1"},
            {"runId": "r7-s2-m1-s3", "arm": "S", "replicate": 3, "plan": "m1"},
            {"runId": "r7-s2-m1-d3", "arm": "D", "replicate": 3, "plan": "m1"},
        ]
        p = os.path.join(self.tmp, "bad-exp2.json")
        write_json(p, exp)
        errs = []
        R7._load_experiment(p, errs)
        self.assertTrue(any("alternate" in e for e in errs), errs)


class RealSingleRunValidationFlowTests(unittest.TestCase):
    """Real strict single-run validation flow: actual plan file, real run
    directory artefacts and real V.validate_run_dir, then analyzer feed/goal
    checks on the validated report (no mocked validate_run_dir)."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="r7-real-flow-")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def test_real_r7_single_m1_run_through_strict_validator_and_analyzer(self):
        scen_dir = os.path.normpath(os.path.join(HERE, "..", "Scenarios"))
        plan_path = os.path.join(scen_dir, "s2-resume-m1-plan.json")
        exp_path = os.path.join(scen_dir, "s2-resume-sync-delayed.json")
        plan_doc = V.load_json(plan_path)
        rid = "r7-s2-m1-s1"
        fx = R7ResumeFixture(self.tmp)
        realroot = os.path.join(self.tmp, "realroot")
        cfg_over = {
            "warmupSeconds": 10.0, "windowSeconds": 140.0, "windowCount": 1,
            "windowNames": "measure", "requestedWorkers": 15, "width": 3840, "height": 2160,
            "feedMode": "phases", "feedIntervalTicks": 160, "feedRemainder": 0, "primeFeed": True,
            "feedClearDuringPause": True, "feedStopTick": 11520, "feedResumeTick": 12800,
            "checkPlan": "none",
        }
        d = T.make_run(realroot, run_id=rid, mode="M1", scenario="S2", slot="stress-midflight",
                       cfg_over=cfg_over, intervals=[10.0] * 4, ticks_per_frame=[1] * 4,
                       n_windows=1)
        # Replace window mock CSVs with our deterministic r7 M1 CSV stream.
        make_m1_files(d, rid, "S", 1)
        for name in ("window0.frames.csv", "window0.ticks.csv", "window0.resources.csv"):
            fp = os.path.join(d, name)
            if os.path.isfile(fp):
                os.remove(fp)
        # Build a strict resources CSV covering the full window and matching window report fields.
        ticks = list(range(WINDOW_START + 1, WINDOW_END + 1))
        intervals = [frame_profile("S", t, 1)[1] for t in ticks]
        seconds = sum(intervals) / 1000.0
        frames = len(intervals)
        feed_in_win = [x for x in fx.reports[rid]["feedSummary"]["records"]
                       if x["phase"] != "prime" and WINDOW_START < x["tick"] <= WINDOW_END]
        event_frames = len(feed_in_win)
        def pct(vals, p):
            sv = sorted(vals)
            return sv[max(1, min(len(sv), int(-(-p * len(sv) // 1)))) - 1]
        # nearest-rank p95/p99 implementation used by the validator
        def vp(vals, p):
            sv = sorted(vals)
            import math as _m
            return sv[max(1, min(len(sv), _m.ceil(p * len(sv)))) - 1]
        walls = [25.0] * len(ticks)
        res_lines = ["offset_ms,cpu_ms_total,working_set_bytes,private_bytes,managed_bytes,gc0,gc1,gc2,working_set_available,private_available"]
        n_samp = 300
        for k in range(n_samp):
            off = seconds * 1000.0 * k / (n_samp - 1)
            res_lines.append(f"{off:.3f},{k * 1.0:.3f},100000,90000,1000,0,0,0,true,true")
        write_text(os.path.join(d, "measure.resources.csv"), "\n".join(res_lines) + "\n")
        window = {
            "name": "measure", "mode": "M1", "scenario": "S2", "phase": "measure",
            "startTick": WINDOW_START, "endTick": WINDOW_END, "startOffsetSeconds": 0.0,
            "seconds": seconds, "frames": frames, "ticks": len(ticks), "fps": frames / seconds,
            "tps": len(ticks) / seconds, "ticksPerFrame": 1.0,
            "frameMeanMs": sum(intervals) / len(intervals), "frameP50Ms": V._median(intervals),
            "frameP95Ms": vp(intervals, 0.95), "frameP99Ms": vp(intervals, 0.99),
            "frameMaxMs": max(intervals),
            "fracOver33": sum(1 for x in intervals if x > 33.3333333333333) / len(intervals),
            "fracOver50": sum(1 for x in intervals if x > 50.0) / len(intervals),
            "fracOver100": sum(1 for x in intervals if x > 100.0) / len(intervals),
            "tickMeanMs": sum(walls) / len(walls), "tickP50Ms": V._median(walls),
            "tickP95Ms": vp(walls, 0.95), "tickP99Ms": vp(walls, 0.99), "tickMaxMs": max(walls),
            "feedEvents": event_frames, "feedMs": float(event_frames), "checkEvents": 0, "checkMs": 0.0,
            "eventFrames": event_frames, "normalFrames": frames - event_frames,
            "normalFrameP50Ms": None, "eventFrameP50Ms": None, "overflow": False, "valid": True,
            "validationError": "", "usedNativeCounters": True, "usedResources": True,
            "managedStart": 1000, "managedEnd": 1000, "gc0": 0, "gc1": 0, "gc2": 0,
            "workersStart": 15, "workersMid": 15, "workersEnd": 15, "metricsReady": True,
            "metricUnavailableReason": "", "resourceNotes": "synthetic-real-flow",
        }
        report_path = os.path.join(d, "run-probe-report.json")
        report = V.load_json(report_path)
        cfg = report["config"]
        cfg.update({"feedMode": "phases", "feedIntervalTicks": 160, "feedRemainder": 0,
                    "primeFeed": True, "feedClearDuringPause": True, "feedStopTick": 11520,
                    "feedResumeTick": 12800, "feedSplitTick": 12830, "feedDelayedResume": False,
                    "windowSeconds": 140.0, "windowCount": 1, "windowNames": "measure",
                    "warmupSeconds": 10.0, "requestedWorkers": 15, "expectedWidth": 3840,
                    "expectedHeight": 2160, "expectedGameRoot": os.path.join(realroot, "29659", "game"),
                    "expectedProfileDir": os.path.join(realroot, "29659", "profile")})
        report["probeVersion"] = V.R7_PROBE_VERSION
        report["config"] = cfg
        report["measurements"].update(fx.reports[rid]["measurements"])
        for old_key in ("workers.boundary.window0.start", "workers.boundary.window0.end"):
            new_key = old_key.replace("window0", "measure")
            if old_key in report["measurements"]:
                report["measurements"][new_key] = report["measurements"].pop(old_key)
        report["feedSummary"] = fx.reports[rid]["feedSummary"]
        report["windows"] = [window]
        report["checkpoints"] = []
        report["checkpointScans"] = []
        write_json(report_path, report)
        ident_path = os.path.join(d, "identity.json")
        ident = V.load_json(ident_path)
        ident["probeVersion"] = V.R7_PROBE_VERSION
        ident["config"] = cfg
        write_json(ident_path, ident)
        # Copy the actual repository r7 M1 plan and bind launch plan hashes/signature to it.
        plan_copy = os.path.join(d, "plan-entry-source.json")
        write_json(plan_copy, plan_doc)
        launch_path = os.path.join(d, "launch.json")
        launch = V.load_json(launch_path)
        launch["planSignature"] = V.plan_signature(plan_doc)
        launch["planSha256"] = T.sha_file(plan_copy)
        launch["probeManifestSha256"] = T.sha_file(os.path.join(realroot, "probe-builds.json"))
        write_json(launch_path, launch)
        # Real strict validator (not mocked).
        val = V.validate_run_dir(d, expected_plan=plan_doc,
                                 probe_manifest=os.path.join(realroot, "probe-builds.json"),
                                 strict=True, allow_legacy=False)
        self.assertEqual(val["errors"], [], val["errors"])
        rep = val["report"]
        exp = R7._load_experiment(exp_path, [])
        errors = []
        feed = R7._verify_feed_records(exp, {"runId": rid, "arm": "S"}, rep, errors, rid, {"counts": None})
        goals = R7._check_goal2402(rep, errors, rid)
        boundary = R7._boundary_alignment(exp, errors)
        self.assertEqual(errors, [])
        self.assertTrue(feed["stable"]["strictOk"])
        self.assertEqual(feed["stable"]["groupCycleDelta"]["total"], 31881632)
        self.assertEqual(feed["groupCounts"], {"early": EA, "delayed": DA})
        self.assertEqual(goals["goal.afterLoad"]["target2402"][0]["protoId"], 2402)
        self.assertTrue(boundary["valid"])


class ValidatorR7Tests(unittest.TestCase):
    def _cfg(self, arm="S"):
        return {
            "feedMode": "phases", "feedIntervalTicks": 20, "feedRemainder": 0,
            "primeFeed": True, "feedClearDuringPause": True,
            "feedStopTick": 40, "feedResumeTick": 80,
            "feedSplitTick": 85, "feedDelayedResume": arm == "D",
        }

    def _records(self, arm="S", mode="M1"):
        M2 = mode == "M2"
        recs = []
        def rec(t, phase, mode_name, clear):
            supply = mode_name != "none"
            r = {
                "tick": t, "readyTick": 0, "plannedTick": 0 if phase == "prime" else t,
                "actualTick": 0 if phase == "prime" else t, "phase": phase,
                "startOffsetMs": 0.0, "endOffsetMs": 1.0, "durationMs": 1.0,
                "affected": 8, "provided": 0, "output": 0, "active": 0,
                "action": V._r7_action(mode_name, clear), "supplyEnabled": supply, "clearEnabled": clear,
                "suppliedAssemblers": 0, "suppliedChanged": 0, "clearedAssemblers": 0, "clearedNonZero": 0,
                "supplyMode": mode_name,
                "earlyAffected": 4, "delayedAffected": 4, "earlyActive": 0, "delayedActive": 0,
                "earlySuppliedAssemblers": 0, "delayedSuppliedAssemblers": 0,
                "earlyClearedAssemblers": 0, "delayedClearedAssemblers": 0,
                "earlyProvided": 0, "delayedProvided": 0, "earlyOutput": 0, "delayedOutput": 0,
                "earlyCycles": 10, "delayedCycles": 20, "earlyServed": 4, "delayedServed": 4,
                "earlyProducedStock": 0, "delayedProducedStock": 0,
                "earlyNeedsStock": 0, "delayedNeedsStock": 0,
                "earlyProgressHistogram": "", "delayedProgressHistogram": "",
            }
            if mode_name in ("all", "early"):
                grp = "early" if mode_name == "early" else "all"
                r["earlySuppliedAssemblers"] = 4
                r["earlyProvided"] = 4
                r["suppliedAssemblers"] += 4
                r["suppliedChanged"] += 4
                r["provided"] += 4
                r["earlyActive"] = 4
                if grp == "all":
                    r["delayedSuppliedAssemblers"] = 4
                    r["delayedProvided"] = 4
                    r["suppliedAssemblers"] += 4
                    r["suppliedChanged"] += 4
                    r["provided"] += 4
                    r["delayedActive"] = 4
            elif mode_name == "delayed":
                r["delayedSuppliedAssemblers"] = 4
                r["delayedProvided"] = 4
                r["suppliedAssemblers"] = 4
                r["suppliedChanged"] = 4
                r["provided"] = 4
                r["delayedActive"] = 4
            r["active"] = r["earlyActive"] + r["delayedActive"]
            if clear:
                r["earlyClearedAssemblers"] = 4
                r["delayedClearedAssemblers"] = 4
                r["clearedAssemblers"] = 8
                r["earlyProducedStock"] = 1
                r["delayedProducedStock"] = 1
                r["earlyOutput"] = 1
                r["delayedOutput"] = 1
                r["output"] = 2
                r["clearedNonZero"] = 2
            if M2:
                r["earlyProgressHistogram"] = hist_for_phase(r["earlyActive"], 0)
                r["delayedProgressHistogram"] = hist_for_phase(r["delayedActive"], 0)
            return r
        recs.append(rec(0, "prime", "all", True))
        recs.append(rec(20, "measure", "all", True))
        recs.append(rec(40, "measure", "none", True))
        recs.append(rec(60, "measure", "none", True))
        recs.append(rec(80, "measure", "early" if arm == "D" else "all", True))
        recs.append(rec(85, "measure", "delayed" if arm == "D" else "none", False))
        recs.append(rec(100, "measure", "all", True))
        recs.append(rec(120, "measure", "all", True))
        return recs

    def _validate(self, cfg, recs, mode="M1", probe_version=None):
        report = {
            "probeVersion": probe_version or V.R7_PROBE_VERSION,
            "scenario": "S2", "mode": mode,
            "measurements": {"readyTick": 0, "feedObservationEndTick": 120,
                             "s2Ready": {"serviced": 8}},
            "feedSummary": {"count": len(recs), "records": recs},
        }
        errors = []
        info = {"probeVersion": report["probeVersion"]}
        windows = [{"name": "measure", "startTick": 0, "endTick": 200}]
        V._feed_validation(cfg, report, windows, {}, errors, True, info)
        return errors

    def test_r7_valid_feed_schedules_s_and_d(self):
        for arm in ("S", "D"):
            for mode in ("M1", "M2"):
                errs = self._validate(self._cfg(arm), self._records(arm, mode), mode)
                self.assertEqual(errs, [], (arm, mode, errs))

    def test_r7_feed_negative_cases(self):
        recs = [r for r in self._records("D") if r["tick"] != 85]
        errs = self._validate(self._cfg("D"), recs)
        self.assertTrue(any("tick sequence" in e for e in errs), errs)
        recs = self._records("D")
        next(r for r in recs if r["tick"] == 85)["supplyMode"] = "none"
        errs = self._validate(self._cfg("D"), recs)
        self.assertTrue(any("supplyMode" in e or "action" in e for e in errs), errs)
        recs = self._records("S")
        r = next(r for r in recs if r["tick"] == 85)
        r["clearEnabled"] = True
        r["clearedAssemblers"] = 8
        r["earlyClearedAssemblers"] = 4
        r["delayedClearedAssemblers"] = 4
        r["output"] = r["earlyOutput"] = r["delayedOutput"] = r["earlyProducedStock"] = r["delayedProducedStock"] = 1
        errs = self._validate(self._cfg("S"), recs)
        self.assertTrue(any("action" in e or "clear" in e for e in errs), errs)
        recs = self._records("S", "M1")
        recs[1]["earlyProgressHistogram"] = hist_for_phase(4, 0)
        errs = self._validate(self._cfg("S"), recs, "M1")
        self.assertTrue(any("histogram must be empty" in e for e in errs), errs)
        recs = self._records("S", "M2")
        recs[1]["earlyProgressHistogram"] = hist_for_phase(3, 0)
        errs = self._validate(self._cfg("S"), recs, "M2")
        self.assertTrue(any("histogram" in e.lower() for e in errs), errs)
        recs = self._records("S")
        recs[1]["output"] += 1
        errs = self._validate(self._cfg("S"), recs)
        self.assertTrue(any("output" in e or "group output" in e for e in errs), errs)
        cfg = self._cfg("S")
        cfg.pop("feedSplitTick")
        errs = self._validate(cfg, self._records("S"))
        self.assertTrue(any("feedSplitTick" in e for e in errs), errs)

    def test_r7_plan_optional_keys_and_legacy_signature_stability(self):
        legacy = {"schema": V.PLAN_SCHEMA, "runs": [dict(V.PLAN_DEFAULTS)]}
        legacy["runs"][0].update({"runId": "legacy", "build": "29659", "scenario": "S2",
                                  "mode": "M1", "slot": "stress-midflight"})
        sig0 = V.plan_signature(legacy)
        can = V.canonical_plan(legacy)
        self.assertNotIn("feedSplitTick", can["runs"][0])
        self.assertNotIn("feedDelayedResume", can["runs"][0])
        r6 = copy.deepcopy(legacy)
        r6["runs"][0].update({"feedMode": "phases", "feedClearDuringPause": True,
                              "feedStopTick": 11520, "feedResumeTick": 12800})
        sig_r6 = V.plan_signature(r6)
        r7 = copy.deepcopy(r6)
        r7["runs"][0].update({"feedSplitTick": 12830, "feedDelayedResume": True})
        can7 = V.canonical_plan(r7)
        self.assertNotEqual(sig_r6, sig0)
        self.assertNotEqual(V.plan_signature(r7), sig_r6)
        self.assertEqual(can7["runs"][0]["feedSplitTick"], 12830)
        self.assertIs(can7["runs"][0]["feedDelayedResume"], True)
        bad = copy.deepcopy(r7)
        bad["runs"][0]["feedSplitTick"] = 12800
        with self.assertRaises(Exception):
            V.canonical_plan(bad)
        bad = copy.deepcopy(r7)
        bad["runs"][0]["feedSplitTick"] = 12960
        with self.assertRaises(Exception):
            V.canonical_plan(bad)
        bad = copy.deepcopy(r7)
        bad["runs"][0]["feedSplitTick"] = -1
        with self.assertRaises(Exception):
            V.canonical_plan(bad)
        bad = copy.deepcopy(legacy)
        bad["runs"][0]["feedDelayedResume"] = True
        with self.assertRaises(Exception):
            V.canonical_plan(bad)
        bad = copy.deepcopy(r6)
        bad["runs"][0]["feedDelayedResume"] = "yes"
        with self.assertRaises(Exception):
            V.canonical_plan(bad)
        self.assertIn(V.R7_PROBE_VERSION, V.SUPPORTED_PROBE_VERSIONS)


if __name__ == "__main__":
    unittest.main()
