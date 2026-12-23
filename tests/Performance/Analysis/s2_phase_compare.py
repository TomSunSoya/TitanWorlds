#!/usr/bin/env python3
"""Paired analysis for the revision-6 S2 production / supply-pause experiment.

The analyzer consumes only isolated raw run directories and the explicit
experiment/plan files. Missing runs, invalid strict validation, wrong probe or
config identity, wrong tick phases, missing stop/recovery or window coverage
errors never produce a formal PASS conclusion.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import perf115_validation_v2 as V  # noqa: E402

SCHEMA = "titanworlds-perf115-s2-phase-analysis-v1"
EXPERIMENT_SCHEMA = "titanworlds-perf115-s2-phase-experiment-v1"
EXPECTED_BUILD = "29659"
EXPECTED_SCENARIO = "S2"
LEGACY_PROBE_VERSIONS = ("perf115-probe-1.1.0-r4", "perf115-probe-1.1.0-r5")
REQUIRED_SEGMENTS = ("steady", "transition_stop", "depleted", "transition_resume", "recovered")
ARMS = ("A", "B")
MIN_PAIRS = 3


def _stats(vals):
    vals = [float(v) for v in vals if v is not None and math.isfinite(float(v))]
    if not vals:
        return {"n": 0, "p50": None, "p95": None, "max": None, "mean": None}
    s = sorted(vals)
    n = len(s)
    p50 = s[n // 2] if n % 2 else (s[n // 2 - 1] + s[n // 2]) / 2.0
    p95 = s[max(1, min(n, math.ceil(0.95 * n))) - 1]
    return {"n": n, "p50": p50, "p95": p95, "max": max(vals), "mean": sum(vals) / n}


def _metric_stats(rows, col):
    vals = []
    for row in rows:
        raw = row.get(col)
        if raw is None or str(raw).strip() == "":
            continue
        v = V._parse_float(raw)
        if v is not None and math.isfinite(v) and v >= 0:
            vals.append(v)
    return _stats(vals)


def _read_csv(path):
    with open(path, newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))


def _event_has(ev, token):
    return token in [x.strip() for x in str(ev or "").split(";") if x.strip()]


def _sanitize_strings(value, root):
    if isinstance(value, str):
        text = value
        for needle, repl in ((os.path.abspath(root), "<isolated-root>"),
                             (os.path.abspath(root).replace("\\", "/"), "<isolated-root>")):
            text = text.replace(needle, repl)
        text = re.sub(r"[A-Za-z]:[\\/][^\s\"']*", "<local-path>", text)
        return text
    if isinstance(value, list):
        return [_sanitize_strings(v, root) for v in value]
    if isinstance(value, dict):
        return {k: _sanitize_strings(v, root) for k, v in value.items()}
    return value


def _pos_int(v):
    return isinstance(v, int) and not isinstance(v, bool) and v > 0


def _load_experiment(path, errors):
    if not os.path.isfile(path):
        errors.append("experiment file missing")
        return None
    try:
        exp = V.load_json(path)
    except Exception as e:
        errors.append(f"experiment file unreadable: {type(e).__name__}")
        return None
    if not isinstance(exp, dict) or exp.get("schema") != EXPERIMENT_SCHEMA:
        errors.append("experiment schema mismatch")
        return None
    for key in ("fixed", "arms", "schedule", "plans", "runs", "requirements"):
        if not isinstance(exp.get(key), dict):
            errors.append(f"experiment missing/invalid {key}")
    if errors:
        return None
    fixed = exp["fixed"]
    req = exp["requirements"]
    if fixed.get("feedMode") != "phases":
        errors.append("experiment fixed.feedMode must be phases")
    interval = V._parse_int(fixed.get("feedIntervalTicks"))
    remainder = V._parse_int(fixed.get("feedRemainder"))
    if interval is None or interval <= 0:
        errors.append("experiment fixed.feedIntervalTicks invalid")
    if remainder is None or remainder < 0 or (interval and remainder >= interval):
        errors.append("experiment fixed.feedRemainder invalid")
    min_pairs = V._parse_int(req.get("minM1PerArm", MIN_PAIRS))
    if min_pairs is None or min_pairs < MIN_PAIRS:
        errors.append(f"experiment requirements.minM1PerArm must be >= {MIN_PAIRS} (three planned pairs cannot be lowered)")
    # Arms and schedule consistency.
    arms = exp["arms"]
    if set(arms.keys()) != set(ARMS):
        errors.append(f"experiment arms keys {sorted(arms.keys())} != {list(ARMS)}")
    sched = exp["schedule"]
    stop_tick = V._parse_int(sched.get("stopTick"))
    resume_tick = V._parse_int(sched.get("resumeTick"))
    if stop_tick is None or stop_tick < 0:
        errors.append("experiment schedule.stopTick invalid")
    if resume_tick is None or resume_tick < 0:
        errors.append("experiment schedule.resumeTick invalid")
    if stop_tick is not None and resume_tick is not None and resume_tick <= stop_tick:
        errors.append("experiment schedule.resumeTick must be after stopTick")
    for arm in ARMS:
        ac = arms.get(arm)
        if not isinstance(ac, dict):
            errors.append(f"experiment arms.{arm} invalid")
            continue
        clear = ac.get("feedClearDuringPause")
        st = V._parse_int(ac.get("feedStopTick"))
        rs = V._parse_int(ac.get("feedResumeTick"))
        if not isinstance(clear, bool):
            errors.append(f"experiment arms.{arm}.feedClearDuringPause invalid")
        if arm == "A":
            if clear is not False or st != -1 or rs != -1:
                errors.append("experiment arms.A must be continuous control (feedClearDuringPause=false, stop=-1, resume=-1)")
        else:
            if clear is not True:
                errors.append("experiment arms.B must set feedClearDuringPause=true")
            if stop_tick is not None and st != stop_tick:
                errors.append(f"experiment arms.B.feedStopTick {st} != schedule.stopTick {stop_tick}")
            if resume_tick is not None and rs != resume_tick:
                errors.append(f"experiment arms.B.feedResumeTick {rs} != schedule.resumeTick {resume_tick}")
            if st is not None and rs is not None and rs <= st:
                errors.append("experiment arms.B resume must be after stop")
    # Segments: unique non-empty names, required roles, valid ranges and stable lengths.
    segs = sched.get("segments")
    if not isinstance(segs, list) or not segs:
        errors.append("experiment schedule segments missing")
        return None
    names = []
    prev_end = None
    prev_start = None
    for seg in segs:
        if not isinstance(seg, dict) or not isinstance(seg.get("name"), str) or not seg.get("name").strip():
            errors.append("experiment invalid segment")
            continue
        name = seg["name"]
        if name in names:
            errors.append(f"experiment duplicate segment name {name}")
        names.append(name)
        st, en = V._parse_int(seg.get("startTick")), V._parse_int(seg.get("endTick"))
        if st is None or en is None or st < 0 or en <= st:
            errors.append(f"experiment segment {name} invalid tick range")
        if not isinstance(seg.get("stable"), bool):
            errors.append(f"experiment segment {name} stable flag invalid")
        if prev_start is not None and st is not None and st <= prev_start:
            errors.append(f"experiment segment {name} is not in increasing tick order")
        if prev_end is not None and st is not None and st < prev_end:
            errors.append(f"experiment segment {name} overlaps previous")
        if st is not None:
            prev_start = st
        if en is not None:
            prev_end = en
        if seg.get("stable") is True:
            need = V._parse_int(req.get("minStableTicks"))
            if need is None or need < 0:
                errors.append("experiment requirements.minStableTicks invalid")
            elif st is not None and en is not None and en - st < need:
                errors.append(f"experiment stable segment {name} shorter than {need} ticks")
    for required in REQUIRED_SEGMENTS:
        if required not in names:
            errors.append(f"experiment missing required segment {required}")
    # M2 checkpoint schedule.
    ck = sched.get("m2Checkpoints")
    if not isinstance(ck, dict):
        errors.append("experiment schedule.m2Checkpoints missing")
    else:
        ck_start = V._parse_int(ck.get("startTick"))
        ck_end = V._parse_int(ck.get("endTick"))
        ck_step = V._parse_int(ck.get("intervalTicks"))
        if ck_start is None or ck_end is None or ck_step is None or ck_step <= 0 or ck_end <= ck_start:
            errors.append("experiment schedule.m2Checkpoints invalid")
        elif ck_end >= 0 and stop_tick is not None and resume_tick is not None:
            if ck_start < 0:
                errors.append("experiment schedule.m2Checkpoints negative start")
    runs_m2 = exp["runs"].get("m2")
    runs_m1 = exp["runs"].get("m1")
    if not isinstance(runs_m2, list) or not isinstance(runs_m1, list):
        errors.append("experiment runs.m2/runs.m1 missing")
        return None
    ids = [r.get("runId") for r in runs_m2 + runs_m1 if isinstance(r, dict)]
    if len(ids) != len(set(ids)):
        errors.append("experiment duplicate runId")
    for spec in runs_m2:
        if not isinstance(spec, dict) or not isinstance(spec.get("runId"), str) or spec.get("arm") not in ARMS:
            errors.append("experiment invalid M2 run spec")
    for arm in ARMS:
        arm_runs = [r for r in runs_m2 if isinstance(r, dict) and r.get("arm") == arm]
        if len(arm_runs) != 1:
            errors.append(f"experiment M2 arm {arm} must have exactly one run (found {len(arm_runs)})")
    # M1 replicate pairing: unique positive integers, identical contiguous sets per arm.
    reps_by_arm = {a: [] for a in ARMS}
    for spec in runs_m1:
        if not isinstance(spec, dict) or not isinstance(spec.get("runId"), str) or spec.get("arm") not in ARMS:
            errors.append("experiment invalid M1 run spec")
            continue
        rep = spec.get("replicate")
        if not _pos_int(rep):
            errors.append(f"experiment M1 run {spec.get('runId')} replicate must be a positive integer")
            continue
        reps_by_arm[spec["arm"]].append(rep)
    for arm in ARMS:
        reps = reps_by_arm[arm]
        if len(reps) != len(set(reps)):
            errors.append(f"experiment M1 arm {arm} has duplicate replicate numbers")
        if len(reps) < max(MIN_PAIRS, min_pairs or MIN_PAIRS):
            errors.append(f"experiment M1 arm {arm} has fewer than {max(MIN_PAIRS, min_pairs or MIN_PAIRS)} runs")
        if len(set(reps)) < max(MIN_PAIRS, min_pairs or MIN_PAIRS):
            errors.append(f"experiment M1 arm {arm} has fewer than {max(MIN_PAIRS, min_pairs or MIN_PAIRS)} unique planned replicates")
    if all(reps_by_arm[a] for a in ARMS):
        sets = [set(reps_by_arm[a]) for a in ARMS]
        if sets[0] != sets[1]:
            errors.append(f"experiment M1 replicate sets differ between arms: A={sorted(sets[0])} B={sorted(sets[1])}")
        elif sets[0] != set(range(1, len(sets[0]) + 1)):
            errors.append(f"experiment M1 replicate numbers must be contiguous 1..N: {sorted(sets[0])}")
    return exp

def _load_plans(exp_path, exp, errors):
    base = os.path.dirname(os.path.abspath(exp_path))
    plans = {}
    for key, rel in exp.get("plans", {}).items():
        if not isinstance(rel, str) or not rel:
            errors.append(f"experiment plan {key} missing path")
            continue
        p = rel if os.path.isabs(rel) else os.path.join(base, rel)
        if not os.path.isfile(p):
            errors.append(f"plan {key} missing")
            continue
        try:
            pj = V.load_json(p)
            canon = V.canonical_plan(pj)
        except Exception as e:
            errors.append(f"plan {key} invalid: {e}")
            continue
        plans[key] = {"path": p, "raw": pj, "canonical": canon,
                      "entryById": {e["runId"]: e for e in canon["runs"]}}
    return plans


def _config_matches(exp, run_spec, entry, cfg, mode, errors, run_id):
    fixed = exp["fixed"]
    arm = exp["arms"].get(run_spec["arm"], {})
    expected = {
        "runId": run_spec["runId"], "build": fixed["build"], "scenario": fixed["scenario"],
        "slot": fixed["slot"], "mode": mode, "requestedWorkers": fixed["requestedWorkers"],
        "width": fixed["width"], "height": fixed["height"], "cameraPreset": fixed["cameraPreset"],
        "windowAction": fixed["windowAction"], "displayMode": fixed["displayMode"],
        "autoThreadStrategy": fixed["autoThreadStrategy"], "warmupSeconds": fixed["warmupSeconds"],
        "windowCount": fixed["windowCount"], "windowNames": fixed["windowNames"],
        "feedMode": fixed["feedMode"], "feedIntervalTicks": fixed["feedIntervalTicks"],
        "feedRemainder": fixed["feedRemainder"], "primeFeed": fixed["primeFeed"],
        "extraObservationSeconds": fixed["extraObservationSeconds"],
        "componentDetail": False, "saveAndFingerprint": False, "expectColdLoad": False,
        "feedClearDuringPause": arm.get("feedClearDuringPause", False),
        "feedStopTick": arm.get("feedStopTick", -1), "feedResumeTick": arm.get("feedResumeTick", -1),
    }
    if mode == "M2":
        ck = exp["schedule"].get("m2Checkpoints", {})
        expected.update({"checkPlan": "s2-historical", "checkStartTick": ck.get("startTick"),
                         "checkEndTick": ck.get("endTick"), "checkIntervalTicks": ck.get("intervalTicks")})
        expected["windowSeconds"] = fixed["windowSecondsM2"]
    else:
        expected.update({"checkPlan": "none", "windowSeconds": fixed["windowSecondsM1"]})
    for k, want in expected.items():
        got = entry.get(k)
        if k == "width":
            got = cfg.get("expectedWidth")
        elif k == "height":
            got = cfg.get("expectedHeight")
        if isinstance(want, bool):
            ok = isinstance(got, bool) and got == want
        elif isinstance(want, int) and not isinstance(want, bool):
            ok = V._parse_int(got) == want
        elif isinstance(want, float):
            ok = V._num_equal(got, want)
        else:
            ok = str(got) == str(want)
        if not ok:
            errors.append(f"{run_id}: config/plan {k}={got!r} != required {want!r}")
    # Report config must carry the same arm fields (strict validator already
    # checked plan/report/config agreement, this catches a stale/mismatched plan).
    for k in ("feedClearDuringPause", "feedStopTick", "feedResumeTick"):
        if k in entry:
            want = entry[k]
            got = cfg.get(k)
            if k == "feedClearDuringPause":
                ok = isinstance(got, bool) and got == want
            else:
                ok = V._parse_int(got) == V._parse_int(want)
            if not ok:
                errors.append(f"{run_id}: report config {k}={got!r} != plan {want!r}")


def _verify_feed_records(exp, run_spec, rep, errors, run_id):
    """Arm-specific feed/clear schedule, stop/resume, and M1 active checks."""
    cfg = rep.get("config") or {}
    m = rep.get("measurements") or {}
    records = ((rep.get("feedSummary") or {}).get("records") or [])
    if not isinstance(records, list):
        errors.append(f"{run_id}: feed records invalid")
        return {"records": 0}
    ready = V._parse_int(m.get("readyTick"))
    obs_end = V._parse_int(m.get("feedObservationEndTick"))
    interval = V._parse_int(cfg.get("feedIntervalTicks"))
    rem = V._parse_int(cfg.get("feedRemainder"))
    if None in (ready, obs_end, interval, rem) or interval <= 0:
        errors.append(f"{run_id}: feed schedule fields missing/invalid")
        return {"records": len(records)}
    arm = run_spec["arm"]
    arm_cfg = exp["arms"].get(arm, {})
    clear_pause = bool(arm_cfg.get("feedClearDuringPause"))
    stop_tick = V._parse_int(arm_cfg.get("feedStopTick"))
    resume_tick = V._parse_int(arm_cfg.get("feedResumeTick"))
    if stop_tick is None:
        stop_tick = -1
    if resume_tick is None:
        resume_tick = -1
    if clear_pause and (stop_tick < 0 or resume_tick <= stop_tick):
        errors.append(f"{run_id}: experiment arm B stop/resume schedule invalid")
    windows = rep.get("windows") or []
    exp_events = []
    for t in range(ready + 1, obs_end + 1):
        if t % interval != rem:
            continue
        paused = clear_pause and t >= stop_tick and (resume_tick < 0 or t < resume_tick)
        exp_events.append((t, not paused, True))
    prime = [r for r in records if isinstance(r, dict) and r.get("phase") == "prime"]
    sched = [r for r in records if isinstance(r, dict) and r.get("phase") != "prime"]
    if bool(cfg.get("primeFeed")):
        if len(prime) != 1:
            errors.append(f"{run_id}: expected exactly one prime feed record")
        else:
            pr = prime[0]
            if pr.get("action") != "supply+clear" or pr.get("supplyEnabled") is not True or pr.get("clearEnabled") is not True:
                errors.append(f"{run_id}: prime record is not supply+clear")
    if [V._parse_int(r.get("tick")) for r in sched] != [t for t, _, _ in exp_events]:
        errors.append(f"{run_id}: scheduled feed tick sequence differs from fixed logical schedule")
    if V._parse_int(m.get("feedObservationEndTick")) is None or obs_end < exp["schedule"]["segments"][-1]["endTick"]:
        errors.append(f"{run_id}: feed observation does not cover final analysis segment")
    # Per-record action expectations.
    pause_records = []
    for fr, (tick, supply, clear) in zip(sched, exp_events):
        if V._parse_int(fr.get("tick")) != tick:
            continue
        action = "supply+clear" if supply and clear else ("clear-only" if clear else "none")
        if fr.get("action") != action or fr.get("supplyEnabled") is not supply or fr.get("clearEnabled") is not clear:
            errors.append(f"{run_id}: feed tick {tick} action {fr.get('action')!r} flags ({fr.get('supplyEnabled')},{fr.get('clearEnabled')}) != expected {action}")
        if not supply:
            pause_records.append(fr)
    s2 = m.get("s2Ready") or {}
    svc = V._parse_int(s2.get("serviced"))
    if svc is None or svc <= 0:
        errors.append(f"{run_id}: missing s2Ready.serviced")
        svc = 0
    min_running = float(exp["requirements"].get("minRunningActiveFraction", 0.95))
    max_stopped = float(exp["requirements"].get("maxStoppedActiveFraction", 0.0))
    seg_by_name = {s["name"]: s for s in exp["schedule"]["segments"]}
    steady = seg_by_name.get("steady") or {}
    depleted = seg_by_name.get("depleted") or {}
    recovered = seg_by_name.get("recovered") or {}
    for fr in sched:
        tick = V._parse_int(fr.get("tick"))
        affected = V._parse_int(fr.get("affected"))
        active = V._parse_int(fr.get("active"))
        if tick is None or affected is None or active is None:
            errors.append(f"{run_id}: feed record missing tick/affected/active")
            continue
        if svc and affected != svc:
            errors.append(f"{run_id}: feed tick {tick} affected {affected} != serviced {svc}")
    if arm == "B":
        if not pause_records:
            errors.append(f"{run_id}: Arm B has no clear-only records during supply pause")
        if not any(V._parse_int(fr.get("tick")) == stop_tick for fr in sched if V._parse_int(fr.get("tick")) == stop_tick):
            errors.append(f"{run_id}: Arm B stop tick {stop_tick} has no clear-only record")
        pause_output = 0
        for fr in pause_records:
            tick = V._parse_int(fr.get("tick"))
            if V._parse_int(fr.get("provided")) != 0 or V._parse_int(fr.get("suppliedAssemblers")) != 0 or V._parse_int(fr.get("suppliedChanged")) != 0:
                errors.append(f"{run_id}: clear-only tick {tick} supplied items/assemblers")
            affected = V._parse_int(fr.get("affected"))
            if affected is not None and V._parse_int(fr.get("clearedAssemblers")) != affected:
                errors.append(f"{run_id}: clear-only tick {tick} did not clear all affected assemblers")
            out = V._parse_int(fr.get("output")) or 0
            pause_output += out
            if tick is not None and depleted.get("startTick", 0) <= tick < depleted.get("endTick", 0):
                if svc and V._parse_int(fr.get("active")) > max_stopped * svc:
                    errors.append(f"{run_id}: Arm B active {fr.get('active')} at depleted feed tick {tick} above stopped threshold")
        if pause_output <= 0:
            errors.append(f"{run_id}: Arm B clear-only events never cleared positive output")
        resume_records = [fr for fr in sched if V._parse_int(fr.get("tick")) == resume_tick]
        if len(resume_records) != 1 or resume_records[0].get("action") != "supply+clear":
            errors.append(f"{run_id}: Arm B resume tick {resume_tick} has no supply+clear record")
        else:
            rr = resume_records[0]
            if (V._parse_int(rr.get("provided")) or 0) <= 0 or (V._parse_int(rr.get("suppliedChanged")) or 0) <= 0:
                errors.append(f"{run_id}: Arm B resume tick {resume_tick} supplied no input")
        for fr in sched:
            tick = V._parse_int(fr.get("tick"))
            active = V._parse_int(fr.get("active"))
            if tick is None or active is None or not svc:
                continue
            if steady.get("startTick", 0) <= tick < steady.get("endTick", 0) and active < min_running * svc:
                errors.append(f"{run_id}: Arm B active {active} too low in steady segment at tick {tick}")
            if recovered.get("startTick", 0) <= tick < recovered.get("endTick", 0) and active < min_running * svc:
                errors.append(f"{run_id}: Arm B active {active} not recovered at tick {tick}")
    else:
        if pause_records:
            errors.append(f"{run_id}: Arm A unexpectedly has clear-only records")
        for fr in sched:
            tick = V._parse_int(fr.get("tick"))
            active = V._parse_int(fr.get("active"))
            if tick is None or active is None or not svc:
                continue
            if steady.get("startTick", 0) <= tick < steady.get("endTick", 0) and active < min_running * svc:
                errors.append(f"{run_id}: Arm A active {active} too low in steady segment at tick {tick}")
            if depleted.get("startTick", 0) <= tick < depleted.get("endTick", 0) and active < min_running * svc:
                errors.append(f"{run_id}: Arm A active {active} too low in depleted-window tick {tick}")
            if recovered.get("startTick", 0) <= tick < recovered.get("endTick", 0) and active < min_running * svc:
                errors.append(f"{run_id}: Arm A active {active} too low in recovered segment at tick {tick}")
    return {
        "recordCount": len(records),
        "scheduledCount": len(sched),
        "clearOnlyCount": len(pause_records),
        "firstScheduledTick": exp_events[0][0] if exp_events else None,
        "lastScheduledTick": exp_events[-1][0] if exp_events else None,
        "feedObservationEndTick": obs_end,
        "services": svc,
    }


def _check_goal2402(rep, errors, run_id):
    m = rep.get("measurements") or {}
    out = {}
    for label in ("goal.afterLoad", "goal.afterFinalize"):
        g = m.get(label)
        if not isinstance(g, dict):
            errors.append(f"{run_id}: missing {label} goal snapshot (revision-6 probe required)")
            out[label] = None
            continue
        targets = g.get("target2402")
        if not isinstance(targets, list) or not targets:
            errors.append(f"{run_id}: {label} missing target2402 snapshot")
            out[label] = {"activeCount": g.get("activeCount"), "target2402": None}
            continue
        found = [t for t in targets if isinstance(t, dict) and V._parse_int(t.get("protoId")) == 2402]
        if not found:
            errors.append(f"{run_id}: {label} target2402 has no protoId 2402 entry")
            out[label] = {"activeCount": g.get("activeCount"), "target2402": None}
            continue
        out[label] = {
            "activeCount": g.get("activeCount"),
            "determinatorCursor": g.get("determinatorCursor"),
            "target2402": [{"index": t.get("index"), "type": t.get("type"),
                            "protoId": t.get("protoId"), "parameters": t.get("parameters"),
                            "active": t.get("active")} for t in found],
        }
    return out


def _m2_state(exp, run_spec, rep, errors, run_id):
    cfg = rep.get("config") or {}
    m = rep.get("measurements") or {}
    cps = rep.get("checkpoints")
    if not isinstance(cps, list) or not cps:
        errors.append(f"{run_id}: M2 checkpoints missing")
        return {}
    by_tick = {}
    planet_rows = []
    for row in cps:
        if not isinstance(row, dict):
            errors.append(f"{run_id}: M2 checkpoint row not object")
            continue
        tick = V._strict_int(row.get("tick"))
        pid = V._strict_int(row.get("planetId"))
        if tick is None or pid is None:
            errors.append(f"{run_id}: M2 checkpoint row missing tick/planetId")
            continue
        planet_rows.append({
            "tick": tick, "planetId": pid,
            "active": V._strict_int(row.get("active")),
            "cycles": V._strict_int(row.get("cycles")),
            "servedSum": V._strict_int(row.get("servedSum")),
            "producedSum": V._strict_int(row.get("producedSum")),
            "needsSum": V._strict_int(row.get("needsSum")),
            "timeSum": V._strict_int(row.get("timeSum")),
            "powerRequired": V._strict_int(row.get("powerRequired")),
            "powerEnergyRequired": V._strict_int(row.get("powerEnergyRequired")),
            "powerEnergyServed": V._strict_int(row.get("powerEnergyServed")),
            "powerEnergyCapacity": V._strict_int(row.get("powerEnergyCapacity")),
            "powerEnergyStored": V._strict_int(row.get("powerEnergyStored")),
            "stationEnergy": V._strict_int(row.get("stationEnergy")),
            "stationStorage": row.get("stationStorage"),
            "boxStorage": row.get("boxStorage"),
            "stationUsedSlots": V._strict_int(row.get("stationUsedSlots")),
            "boxUsedSlots": V._strict_int(row.get("boxUsedSlots")),
            "productRegister": row.get("productRegister"),
            "consumeRegister": row.get("consumeRegister"),
            "fingerprint": row.get("fingerprint"),
            "tickCheckFingerprint": row.get("tickCheckFingerprint"),
        })
        agg = by_tick.setdefault(tick, {
            "tick": tick, "rows": 0, "planets": [], "active": 0, "cycles": 0,
            "producedSum": 0, "servedSum": 0, "needsSum": 0, "timeSum": 0,
            "powerRequired": 0, "powerEnergyRequired": 0, "powerEnergyServed": 0,
            "powerEnergyCapacity": 0, "powerEnergyStored": 0, "stationEnergy": 0,
            "productNonEmpty": 0, "consumeNonEmpty": 0,
        })
        agg["rows"] += 1
        agg["planets"].append(pid)
        for src, dst in (("active", "active"), ("cycles", "cycles"), ("producedSum", "producedSum"),
                         ("servedSum", "servedSum"), ("needsSum", "needsSum"), ("timeSum", "timeSum"),
                         ("powerRequired", "powerRequired"), ("powerEnergyRequired", "powerEnergyRequired"),
                         ("powerEnergyServed", "powerEnergyServed"), ("powerEnergyCapacity", "powerEnergyCapacity"),
                         ("powerEnergyStored", "powerEnergyStored"), ("stationEnergy", "stationEnergy")):
            v = V._strict_int(row.get(src))
            if v is None:
                errors.append(f"{run_id}: checkpoint tick {tick} planet {pid} invalid {src}")
            else:
                agg[dst] += v
        if str(row.get("productRegister") or "").strip():
            agg["productNonEmpty"] += 1
        if str(row.get("consumeRegister") or "").strip():
            agg["consumeNonEmpty"] += 1
    ck = exp["schedule"].get("m2Checkpoints", {})
    start = V._parse_int(ck.get("startTick"))
    end = V._parse_int(ck.get("endTick"))
    step = V._parse_int(ck.get("intervalTicks"))
    expected_ticks = list(range(start, end + 1, step)) if None not in (start, end, step) and step > 0 else []
    missing = [t for t in expected_ticks if t not in by_tick]
    if missing:
        errors.append(f"{run_id}: missing M2 checkpoints at ticks {missing[:8]}")
    extra_ticks = sorted(t for t in by_tick if t not in set(expected_ticks))
    if extra_ticks:
        errors.append(f"{run_id}: unexpected extra M2 checkpoints at ticks {extra_ticks[:8]}")
    for tick, agg in by_tick.items():
        if agg["rows"] != 4 or sorted(agg["planets"]) != [103, 211, 310, 408]:
            errors.append(f"{run_id}: M2 checkpoint tick {tick} planet rows {sorted(agg['planets'])} != [103,211,310,408]")
    s2 = m.get("s2Ready") or {}
    svc = V._parse_int(s2.get("serviced")) or 0
    if svc <= 0:
        errors.append(f"{run_id}: missing s2Ready.serviced")
    req = exp["requirements"]
    min_running = float(req.get("minRunningActiveFraction", 0.95))
    max_stopped = float(req.get("maxStoppedActiveFraction", 0.0))
    seg = {s["name"]: s for s in exp["schedule"]["segments"]}
    steady, depleted, recovered = seg.get("steady", {}), seg.get("depleted", {}), seg.get("recovered", {})
    arm = run_spec["arm"]
    checks = {"runningChecks": 0, "stoppedChecks": 0}

    def _running(agg, label):
        if svc and agg["active"] < min_running * svc:
            errors.append(f"{run_id}: {label} tick {agg['tick']} active {agg['active']} below running threshold")
        # Factory production-stat registers (productRegister/consumeRegister) are
        # recorded for evidence, but are not a hard running criterion: they can be
        # empty for some intervals even when active/cycles prove real production.
        checks["runningChecks"] += 1

    def _in(agg, segment):
        return segment.get("startTick", 0) <= agg["tick"] < segment.get("endTick", 0)

    ordered = [by_tick[t] for t in sorted(by_tick)]
    if arm == "A":
        selected = [a for a in ordered if a["tick"] >= steady.get("startTick", 0) and a["tick"] <= recovered.get("endTick", -1)]
        for agg in selected:
            _running(agg, "Arm A continuous")
        for a, b in zip(selected, selected[1:]):
            if b["cycles"] <= a["cycles"]:
                errors.append(f"{run_id}: Arm A cycles did not increase ({a['tick']}->{b['tick']})")
    else:
        steady_cks = [a for a in ordered if _in(a, steady)]
        for agg in steady_cks:
            _running(agg, "Arm B steady")
        for a, b in zip(steady_cks, steady_cks[1:]):
            if b["cycles"] <= a["cycles"]:
                errors.append(f"{run_id}: Arm B steady cycles did not increase ({a['tick']}->{b['tick']})")
        dep_cks = [a for a in ordered if _in(a, depleted)]
        if len(dep_cks) < 4:
            errors.append(f"{run_id}: Arm B depleted checkpoints insufficient ({len(dep_cks)})")
        for agg in dep_cks:
            if svc and agg["active"] > max_stopped * svc:
                errors.append(f"{run_id}: Arm B did not stop: active {agg['active']} at tick {agg['tick']}")
            if agg["servedSum"] != 0:
                errors.append(f"{run_id}: Arm B input not depleted (servedSum {agg['servedSum']}) at tick {agg['tick']}")
            if agg["producedSum"] != 0:
                errors.append(f"{run_id}: Arm B output not cleared (producedSum {agg['producedSum']}) at depleted tick {agg['tick']}")
            checks["stoppedChecks"] += 1
        if dep_cks:
            base_cycles = dep_cks[0]["cycles"]
            for agg in dep_cks[1:]:
                if agg["cycles"] != base_cycles:
                    errors.append(f"{run_id}: Arm B cycles changed while stopped ({base_cycles}->{agg['cycles']} at tick {agg['tick']})")
        rec_cks = [a for a in ordered if a["tick"] >= recovered.get("startTick", 0) and a["tick"] <= recovered.get("endTick", -1)]
        if len(rec_cks) < 4:
            errors.append(f"{run_id}: Arm B recovered checkpoints insufficient ({len(rec_cks)})")
        for agg in rec_cks:
            _running(agg, "Arm B recovered")
        for a, b in zip(rec_cks, rec_cks[1:]):
            if b["cycles"] <= a["cycles"]:
                errors.append(f"{run_id}: Arm B did not recover cycles ({a['tick']}->{b['tick']})")
        if dep_cks and rec_cks and rec_cks[-1]["cycles"] <= dep_cks[-1]["cycles"]:
            errors.append(f"{run_id}: Arm B recovered cycles not above stopped cycles")
    return {
        "checkpointTicks": expected_ticks,
        "aggregates": [by_tick[t] for t in sorted(by_tick)],
        "planetRows": planet_rows,
        "checks": checks,
        "serviced": svc,
        "goals": _check_goal2402(rep, errors, run_id),
    }


def _load_m1_series(run_dir, rep, errors, run_id):
    win = (rep.get("windows") or [{}])[0]
    name = win.get("name")
    if not name:
        errors.append(f"{run_id}: window name missing")
        return None
    fp = os.path.join(run_dir, str(name) + ".frames.csv")
    tp = os.path.join(run_dir, str(name) + ".ticks.csv")
    if not os.path.isfile(fp) or not os.path.isfile(tp):
        errors.append(f"{run_id}: missing frames.csv/ticks.csv")
        return None
    frames_raw = _read_csv(fp)
    ticks_raw = _read_csv(tp)
    frames = []
    cum = 0
    for i, row in enumerate(frames_raw):
        n = V._parse_int(row.get("ticks_in_frame"))
        iv = V._parse_float(row.get("interval_ms"))
        tms = V._parse_float(row.get("time_ms"))
        if n is None or iv is None or tms is None:
            errors.append(f"{run_id}: invalid frame row {i}")
            return None
        tick_start = int(win.get("startTick", 0)) + cum + 1
        cum += n
        tick_end = int(win.get("startTick", 0)) + cum
        ev = str(row.get("event") or "")
        frames.append({"index": i, "interval_ms": iv, "time_ms": tms, "ticks_in_frame": n,
                       "tick_start": tick_start, "tick_end": tick_end,
                       "feed": _event_has(ev, "feed"), "check": _event_has(ev, "check")})
    for i, f in enumerate(frames):
        f["adjacent"] = (not f["feed"] and
                         ((i > 0 and frames[i - 1]["feed"]) or
                          (i + 1 < len(frames) and frames[i + 1]["feed"])))
    ticks = {}
    for row in ticks_raw:
        t = V._parse_int(row.get("tick"))
        if t is None:
            continue
        ticks[t] = row
    return {"window": win, "frames": frames, "ticks": ticks}


def _segment_m1_metrics(series, seg, feed_records):
    ticks_rows = [series["ticks"][t] for t in range(seg["startTick"], seg["endTick"])
                  if t in series["ticks"]]
    tick_by_t = {V._parse_int(r.get("tick")): r for r in ticks_rows}
    seg_frames = []
    weighted_ms = 0.0
    for f in series["frames"]:
        lo = max(f["tick_start"], seg["startTick"])
        hi = min(f["tick_end"], seg["endTick"] - 1)
        count = max(0, hi - lo + 1)
        if count <= 0:
            continue
        seg_frames.append(f)
        if f["ticks_in_frame"] > 0:
            weighted_ms += f["interval_ms"] * (count / float(f["ticks_in_frame"]))
    category_intervals = {"feed": [], "adjacent": [], "normal": []}
    for f in seg_frames:
        cat = "feed" if f["feed"] else ("adjacent" if f["adjacent"] else "normal")
        category_intervals[cat].append(f["interval_ms"])
    feed_records = [fr for fr in feed_records
                    if isinstance(fr, dict) and fr.get("phase") != "prime" and
                    V._parse_int(fr.get("tick")) is not None and
                    seg["startTick"] <= V._parse_int(fr.get("tick")) < seg["endTick"]]
    rem2_ticks = [r for t, r in sorted(tick_by_t.items()) if t % 30 == 2]
    tick10800 = None
    if 10800 in tick_by_t:
        r = tick_by_t[10800]
        tick10800 = {
            "tick": 10800,
            "wallMs": V._parse_float(r.get("wall_ms")),
            "m_Scenario": V._parse_float(r.get("m_Scenario")),
            "w_FactoryFacility": V._parse_float(r.get("w_FactoryFacility")),
            "w_FactoryPowerSystem": V._parse_float(r.get("w_FactoryPowerSystem")),
            "event": r.get("event") or "",
        }
    return {
        "tickCount": len(ticks_rows),
        "expectedTicks": seg["endTick"] - seg["startTick"],
        "wallSeconds": weighted_ms / 1000.0,
        "tps": (len(ticks_rows) / (weighted_ms / 1000.0)) if weighted_ms > 0 else None,
        "facility": _metric_stats(ticks_rows, "w_FactoryFacility"),
        "power": _metric_stats(ticks_rows, "w_FactoryPowerSystem"),
        "wall": _metric_stats(ticks_rows, "wall_ms"),
        "scenario": _metric_stats(ticks_rows, "m_Scenario"),
        "frame": _stats([f["interval_ms"] for f in seg_frames]),
        "frameCategories": {k: _stats(v) for k, v in category_intervals.items()},
        "rem2": {
            "count": len(rem2_ticks),
            "wall": _metric_stats(rem2_ticks, "wall_ms"),
            "facility": _metric_stats(rem2_ticks, "w_FactoryFacility"),
            "power": _metric_stats(rem2_ticks, "w_FactoryPowerSystem"),
            "scenario": _metric_stats(rem2_ticks, "m_Scenario"),
        },
        "feed": {
            "eventCount": len(feed_records),
            "durationMs": _stats([V._parse_float(fr.get("durationMs")) for fr in feed_records]),
            "provided": sum(V._parse_int(fr.get("provided")) or 0 for fr in feed_records),
            "output": sum(V._parse_int(fr.get("output")) or 0 for fr in feed_records),
            "clearOnlyCount": sum(1 for fr in feed_records if fr.get("action") == "clear-only"),
            "supplyCount": sum(1 for fr in feed_records if fr.get("supplyEnabled") is True),
            "active": [V._parse_int(fr.get("active")) for fr in feed_records],
        },
        "tick10800": tick10800,
        "windowStartTick": V._parse_int(series["window"].get("startTick")),
        "windowEndTick": V._parse_int(series["window"].get("endTick")),
    }


def _agg_values(values):
    vals = [v for v in values if isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v)]
    if not vals:
        return {"median": None, "min": None, "max": None, "values": []}
    return {"median": V._median(vals), "min": min(vals), "max": max(vals), "values": values}


def _paired_delta(a_val, b_val):
    if isinstance(a_val, (int, float)) and isinstance(b_val, (int, float)) and math.isfinite(a_val) and math.isfinite(b_val):
        return b_val - a_val
    return None


def analyze(root, experiment_path, expect_probe_sha=None):
    root = os.path.abspath(root)
    errors, warnings = [], []
    exp = _load_experiment(experiment_path, errors)
    result = {
        "schema": SCHEMA,
        "experiment": os.path.basename(experiment_path),
        "pass": False,
        "formalConclusion": False,
        "errors": errors,
        "warnings": warnings,
        "probe": {},
        "runs": {},
        "m2": {},
        "m1": {},
        "notes": [
            "Descriptive paired measurements only; facility/power task spans are not converted into claimable wall-clock savings.",
            "Arm A is the continuous feed+clear control; Arm B pauses supply only while clear-only events continue at the same cadence, then resumes.",
        ],
    }
    if exp is None:
        return result
    plans = _load_plans(experiment_path, exp, errors)
    fixed = exp["fixed"]
    run_specs = []
    for cat in ("m2", "m1"):
        for spec in exp["runs"].get(cat, []):
            if isinstance(spec, dict):
                run_specs.append((cat, spec))
    expected_by_plan = {}
    for cat, specs in exp["runs"].items():
        for spec in specs:
            if isinstance(spec, dict):
                expected_by_plan.setdefault(spec.get("plan", cat), set()).add(spec.get("runId"))
    for pkey, pdata in plans.items():
        plan_ids = set(pdata["entryById"].keys())
        want = expected_by_plan.get(pkey)
        if want is not None and plan_ids != want:
            errors.append(f"plan {pkey} runIds {sorted(plan_ids)} != experiment {sorted(want)}")
    manifest_path = os.path.join(root, "probe-builds.json")
    manifest_ok = os.path.isfile(manifest_path)
    if not manifest_ok:
        errors.append("missing probe-builds.json")
    runs = {}
    probe_shas = set()
    probe_versions = set()
    for cat, spec in run_specs:
        rid = spec.get("runId")
        arm = spec.get("arm")
        pkey = spec.get("plan", cat)
        mode = "M2" if cat == "m2" else "M1"
        plan_data = plans.get(pkey)
        plan_obj = plan_data["raw"] if plan_data else None
        d = os.path.join(root, str(fixed["build"]), str(fixed["scenario"]), str(rid))
        rec = {"runId": rid, "arm": arm, "category": cat, "mode": mode, "valid": False,
               "errors": [], "dir": d}
        if not os.path.isdir(d):
            errors.append(f"{rid}: missing run directory")
            rec["errors"].append("missing run directory")
            runs[rid] = rec
            continue
        if plan_obj is None:
            errors.append(f"{rid}: missing plan {pkey}")
            runs[rid] = rec
            continue
        val = V.validate_run_dir(d, expected_plan=plan_obj, probe_manifest=manifest_path if manifest_ok else None,
                                 strict=True, allow_legacy=False)
        rec["validation"] = val
        rec["valid"] = not val["errors"]
        if val["errors"]:
            rec["errors"] = list(val["errors"])
            errors.append(f"{rid}: strict validation failed: {val['errors'][:5]}")
        rep = val.get("report") if isinstance(val.get("report"), dict) else None
        ident = val.get("identity") if isinstance(val.get("identity"), dict) else {}
        launch = val.get("launch") if isinstance(val.get("launch"), dict) else {}
        rec["report"] = rep
        rec["entry"] = plan_data["entryById"].get(rid) if plan_data else None
        rec["launch"] = launch
        rec["identity"] = ident
        if not rec["valid"] or rep is None:
            runs[rid] = rec
            continue
        pv = str(rep.get("probeVersion") or "")
        psha = str(launch.get("probeSha256") or ident.get("probeAssemblySha256") or "").lower()
        probe_versions.add(pv)
        if psha:
            probe_shas.add(psha)
        rec["probeVersion"] = pv
        rec["probeSha256"] = psha
        if pv in LEGACY_PROBE_VERSIONS:
            errors.append(f"{rid}: legacy probe version {pv} is not allowed for revision-6 S2 comparison")
        if pv != exp.get("probeVersion"):
            errors.append(f"{rid}: probeVersion {pv!r} != experiment {exp.get('probeVersion')!r}")
        _config_matches(exp, spec, rec["entry"] or {}, rep.get("config") or {}, mode, errors, rid)
        rec["feedEvents"] = [
            {k: fr.get(k) for k in ("tick", "phase", "action", "affected", "provided", "output", "active",
                                    "supplyEnabled", "clearEnabled", "suppliedAssemblers", "suppliedChanged",
                                    "clearedAssemblers", "clearedNonZero", "durationMs")}
            for fr in ((rep.get("feedSummary") or {}).get("records") or []) if isinstance(fr, dict)
        ]
        if mode == "M2":
            rec["feed"] = _verify_feed_records(exp, spec, rep, errors, rid)
            rec["m2"] = _m2_state(exp, spec, rep, errors, rid)
        else:
            rec["goals"] = _check_goal2402(rep, errors, rid)
            rec["feed"] = _verify_feed_records(exp, spec, rep, errors, rid)
            series = _load_m1_series(d, rep, errors, rid)
            if series is not None:
                seg_metrics = {}
                for seg in exp["schedule"]["segments"]:
                    seg_metrics[seg["name"]] = _segment_m1_metrics(
                        series, seg, (rep.get("feedSummary") or {}).get("records") or [])
                rec["segments"] = seg_metrics
                first = exp["schedule"]["segments"][0]
                last = exp["schedule"]["segments"][-1]
                for seg in exp["schedule"]["segments"]:
                    sm = seg_metrics[seg["name"]]
                    if sm["tickCount"] != sm["expectedTicks"]:
                        errors.append(f"{rid}: window coverage insufficient for segment {seg['name']} ({sm['tickCount']}/{sm['expectedTicks']} ticks)")
                win = series["window"]
                if V._parse_int(win.get("startTick")) is None or V._parse_int(win.get("startTick")) > first["startTick"]:
                    errors.append(f"{rid}: window starts after first analysis segment")
                if V._parse_int(win.get("endTick")) is None or V._parse_int(win.get("endTick")) < last["endTick"]:
                    errors.append(f"{rid}: window ends before final analysis segment")
        runs[rid] = rec
    # Uniform probe identity.
    if len(probe_versions) > 1:
        errors.append(f"probe versions differ across runs: {sorted(probe_versions)}")
    if len(probe_shas) > 1:
        errors.append(f"probe hashes differ across runs: {sorted(probe_shas)}")
    if expect_probe_sha and probe_shas and probe_shas != {str(expect_probe_sha).lower()}:
        errors.append(f"probe hash {sorted(probe_shas)} != expected {expect_probe_sha.lower()}")
    if not probe_shas:
        errors.append("no valid probe hash found")
    result["probe"] = {"versions": sorted(probe_versions), "sha256": sorted(probe_shas),
                       "uniform": len(probe_versions) == 1 and len(probe_shas) == 1}
    # M1 interleaving, count and pre-planned replicate pairing.
    m1_specs = [s for c, s in run_specs if c == "m1"]
    m1_spec_by_id = {s["runId"]: s for s in m1_specs}
    m1_valid = [runs.get(s["runId"]) for s in m1_specs if runs.get(s["runId"]) and runs[s["runId"]].get("valid")]
    min_m1 = max(MIN_PAIRS, V._parse_int(exp["requirements"].get("minM1PerArm", MIN_PAIRS)) or MIN_PAIRS)
    for arm in ARMS:
        if sum(1 for r in m1_valid if r.get("arm") == arm) < min_m1:
            errors.append(f"M1 arm {arm} has {sum(1 for r in m1_valid if r.get('arm') == arm)} valid runs < {min_m1}")
    planned_reps_by_arm = {arm: sorted({s.get("replicate") for s in m1_specs if s.get("arm") == arm}) for arm in ARMS}
    planned_reps = planned_reps_by_arm.get("A", [])
    if planned_reps != planned_reps_by_arm.get("B") or not planned_reps:
        errors.append(f"M1 planned replicate sets differ/empty: A={planned_reps_by_arm.get('A')} B={planned_reps_by_arm.get('B')}")
    if len(planned_reps) < max(MIN_PAIRS, min_m1):
        errors.append(f"M1 planned pair count {len(planned_reps)} < required {max(MIN_PAIRS, min_m1)}")
    if planned_reps != list(range(1, len(planned_reps) + 1)):
        errors.append(f"M1 planned replicates must be contiguous 1..N: {planned_reps}")
    planned_pair_count = len(planned_reps)
    if exp["requirements"].get("requireM1Interleaving") and m1_valid:
        ordered = sorted(m1_valid, key=lambda r: str((r.get("launch") or {}).get("startedUtc") or ""))
        arms = [r.get("arm") for r in ordered]
        if len(ordered) != len(m1_specs):
            errors.append("M1 interleaving check incomplete because some runs are invalid/missing")
        if any(arms[i] == arms[i + 1] for i in range(len(arms) - 1)):
            errors.append(f"M1 arms are not interleaved chronologically: {arms}")
        planned_order = [s.get("runId") for s in m1_specs]
        if [r["runId"] for r in ordered] != planned_order:
            errors.append("M1 chronological run order differs from declared interleaved plan order")
        result["m1"]["order"] = [{"runId": r["runId"], "arm": r["arm"],
                                   "startedUtc": (r.get("launch") or {}).get("startedUtc")} for r in ordered]
    # M2 arms.
    for arm in ("A", "B"):
        spec = next((s for c, s in run_specs if c == "m2" and s.get("arm") == arm), None)
        if not spec:
            continue
        rec = runs.get(spec["runId"])
        result["m2"][arm] = {
            "runId": spec["runId"],
            "valid": bool(rec and rec.get("valid")),
            "state": rec.get("m2") if rec else None,
        }
        if exp["requirements"].get("requireM2Pair") and not (rec and rec.get("valid")):
            errors.append(f"M2 arm {arm} is missing or invalid")
    # M1 metrics by arm/segment.
    m1_by_seg = {}
    segs = exp["schedule"]["segments"]
    for seg in segs:
        sname = seg["name"]
        arms_out = {}
        for arm in ARMS:
            members = [r for r in m1_valid if r.get("arm") == arm and r.get("segments")]
            processes = []
            seen_reps = set()
            for r in members:
                spec = m1_spec_by_id.get(r["runId"]) or {}
                rep_idx = spec.get("replicate")
                if not _pos_int(rep_idx) or rep_idx in seen_reps:
                    errors.append(f"segment {sname}: invalid/duplicate replicate for {r['runId']}")
                    continue
                seen_reps.add(rep_idx)
                sm = r["segments"][sname]
                processes.append({
                    "runId": r["runId"], "replicate": rep_idx,
                    "facility": sm["facility"], "power": sm["power"], "wall": sm["wall"],
                    "scenario": sm["scenario"], "frame": sm["frame"], "frameCategories": sm["frameCategories"],
                    "rem2": sm["rem2"], "feed": sm["feed"], "tick10800": sm["tick10800"],
                    "tps": sm["tps"], "tickCount": sm["tickCount"],
                    "wallSeconds": sm["wallSeconds"],
                })
            if len(processes) != planned_pair_count or seen_reps != set(planned_reps):
                errors.append(f"segment {sname}: arm {arm} valid processes {sorted(seen_reps)} != planned replicates {planned_reps}")
            metrics = {}
            for mk, getter in (
                ("facilityP50", lambda p: p["facility"]["p50"]),
                ("facilityP95", lambda p: p["facility"]["p95"]),
                ("powerP50", lambda p: p["power"]["p50"]),
                ("powerP95", lambda p: p["power"]["p95"]),
                ("wallP50", lambda p: p["wall"]["p50"]),
                ("wallP95", lambda p: p["wall"]["p95"]),
                ("frameP50", lambda p: p["frame"]["p50"]),
                ("frameP95", lambda p: p["frame"]["p95"]),
                ("tps", lambda p: p["tps"]),
            ):
                metrics[mk] = _agg_values([getter(p) for p in processes])
            arms_out[arm] = {"processCount": len(processes), "processes": processes, "aggregate": metrics}
        paired = []
        a_by_rep = {p["replicate"]: p for p in arms_out["A"]["processes"]}
        b_by_rep = {p["replicate"]: p for p in arms_out["B"]["processes"]}
        if set(a_by_rep) != set(planned_reps) or set(b_by_rep) != set(planned_reps):
            errors.append(f"segment {sname}: paired replicate sets A={sorted(a_by_rep)} B={sorted(b_by_rep)} != planned {planned_reps}")
        for rep_idx in planned_reps:
            pa, pb = a_by_rep.get(rep_idx), b_by_rep.get(rep_idx)
            if pa is None or pb is None:
                errors.append(f"segment {sname}: missing valid pair for replicate {rep_idx}")
                continue
            delta = {}
            for mk, getter in (("facilityP50", lambda p: p["facility"]["p50"]),
                               ("facilityP95", lambda p: p["facility"]["p95"]),
                               ("powerP50", lambda p: p["power"]["p50"]),
                               ("powerP95", lambda p: p["power"]["p95"]),
                               ("wallP50", lambda p: p["wall"]["p50"]),
                               ("wallP95", lambda p: p["wall"]["p95"]),
                               ("tps", lambda p: p["tps"])):
                delta[mk] = _paired_delta(getter(pa), getter(pb))
            paired.append({"replicate": rep_idx, "deltaBminusA": delta})
        if len(paired) != planned_pair_count:
            errors.append(f"segment {sname}: paired count {len(paired)} != planned {planned_pair_count}")
        paired_med = {mk: _agg_values([p["deltaBminusA"].get(mk) for p in paired])["median"]
                      for mk in ("facilityP50", "facilityP95", "powerP50", "powerP95", "wallP50", "wallP95", "tps")}
        m1_by_seg[sname] = {"segment": seg, "arms": arms_out, "paired": paired, "pairedMedianDeltaBMinusA": paired_med}
    result["m1"]["perSegment"] = m1_by_seg
    result["runs"] = {rid: {k: v for k, v in rec.items()
                            if k not in ("dir", "validation", "report", "entry", "launch", "identity", "segments", "m2")}
                      for rid, rec in runs.items()}
    # Final conclusion only when every check passed.
    result["pass"] = not errors
    result["formalConclusion"] = not errors
    result["errors"] = errors
    result["warnings"] = warnings
    return _sanitize_strings(result, root)


def render_markdown(result):
    lines = [
        "# S2 production / supply-pause paired analysis (revision 6)",
        "",
        f"- pass: `{result.get('pass')}` · formalConclusion: `{result.get('formalConclusion')}`",
        f"- probe versions: `{result.get('probe', {}).get('versions')}` · sha256: `{result.get('probe', {}).get('sha256')}`",
        f"- errors: {len(result.get('errors') or [])}",
        "",
    ]
    if result.get("errors"):
        lines += ["## Errors", ""] + [f"- {e}" for e in result["errors"][:80]] + [""]
    lines += [
        "说明：下列差异为描述性测量；设施/供电跨度是逻辑任务耗时，不是可直接节省的墙钟时间。",
        "",
        "## M1 paired segments (29659, S2, 4K, 15 workers)",
        "",
        "| segment | arm | n | facility P50/P95 ms | power P50/P95 ms | logic wall P50/P95 ms | TPS |",
        "| --- | --- | ---: | ---: | ---: | ---: | ---: |",
    ]
    for sname, seg in (result.get("m1", {}).get("perSegment") or {}).items():
        for arm in ("A", "B"):
            a = seg["arms"][arm]
            agg = a["aggregate"]
            def f(k):
                v = agg[k]["median"]
                return "—" if v is None else f"{v:.3f}"
            lines.append(f"| {sname} | {arm} | {a['processCount']} | {f('facilityP50')}/{f('facilityP95')} | "
                         f"{f('powerP50')}/{f('powerP95')} | {f('wallP50')}/{f('wallP95')} | {f('tps')} |")
        pd = seg.get("pairedMedianDeltaBMinusA") or {}
        def d(k):
            v = pd.get(k)
            return "—" if v is None else f"{v:+.3f}"
        lines.append(f"| {sname} | B−A paired median | {len(seg.get('paired') or [])} | {d('facilityP50')}/{d('facilityP95')} | "
                     f"{d('powerP50')}/{d('powerP95')} | {d('wallP50')}/{d('wallP95')} | {d('tps')} |")
    lines += [
        "",
        "### Paired replicate deltas (B−A, same replicate index)",
        "",
        "| segment | replicate | facility P50/P95 Δ ms | power P50/P95 Δ ms | logic wall P50/P95 Δ ms | TPS Δ |",
        "| --- | ---: | ---: | ---: | ---: | ---: |",
    ]
    for sname, seg in (result.get("m1", {}).get("perSegment") or {}).items():
        for pair in seg.get("paired") or []:
            d = pair.get("deltaBminusA") or {}
            def dd(k):
                v = d.get(k)
                return "—" if v is None else f"{v:+.3f}"
            lines.append(f"| {sname} | {pair.get('replicate')} | {dd('facilityP50')}/{dd('facilityP95')} | "
                         f"{dd('powerP50')}/{dd('powerP95')} | {dd('wallP50')}/{dd('wallP95')} | {dd('tps')} |")
    lines += [
        "",
        "## M1 per-process details",
        "",
    ]
    for sname, seg in (result.get("m1", {}).get("perSegment") or {}).items():
        lines += [f"### {sname}", "",
                  "| runId | arm | ticks | facility P50/P95 | power P50/P95 | wall P50/P95 | TPS | frame P50/P95 | rem2 n | tick10800 wall/scenario/facility | feed events |",
                  "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |"]
        for arm in ("A", "B"):
            for p in seg["arms"][arm]["processes"]:
                def fm(obj):
                    return f"{obj['p50']:.3f}/{obj['p95']:.3f}" if obj.get("p50") is not None else "—/—"
                t = p.get("tick10800")
                tstr = "—" if not t else f"{t.get('wallMs')}/{t.get('m_Scenario')}/{t.get('w_FactoryFacility')}"
                lines.append(f"| {p['runId']} | {arm} | {p['tickCount']} | {fm(p['facility'])} | {fm(p['power'])} | "
                             f"{fm(p['wall'])} | {p['tps']:.3f} | {fm(p['frame'])} | {p['rem2']['count']} | {tstr} | {p['feed']['eventCount']} |")
        lines.append("")
        lines += [
            "| runId | arm | feed events (supply/clear-only) | feed provided/output | feed frame P50/P95 ms | adjacent P50/P95 ms | normal P50/P95 ms | rem2 n | rem2 facility P50/P95 ms | rem2 power P50/P95 ms | tick10800 wall/scenario/facility/power ms |",
            "| --- | --- | --- | --- | --- | --- | --- | ---: | --- | --- | --- |",
        ]
        for arm in ("A", "B"):
            for p in seg["arms"][arm]["processes"]:
                def fm2(obj):
                    return f"{obj['p50']:.3f}/{obj['p95']:.3f}" if obj.get("p50") is not None else "—/—"
                fc = p["frameCategories"]
                t = p.get("tick10800")
                tstr = "—" if not t else "/".join("—" if t.get(k) is None else f"{t.get(k):.3f}" for k in ("wallMs", "m_Scenario", "w_FactoryFacility", "w_FactoryPowerSystem"))
                lines.append(
                    f"| {p['runId']} | {arm} | {p['feed']['eventCount']} ({p['feed']['supplyCount']}/{p['feed']['clearOnlyCount']}) | "
                    f"{p['feed']['provided']}/{p['feed']['output']} | {fm2(fc['feed'])} | {fm2(fc['adjacent'])} | {fm2(fc['normal'])} | {p['rem2']['count']} | "
                    f"{fm2(p['rem2']['facility'])} | {fm2(p['rem2']['power'])} | {tstr} |")
        lines.append("")
    lines += ["## M2 state qualification", ""]
    for arm in ("A", "B"):
        a = result.get("m2", {}).get(arm) or {}
        st = a.get("state") or {}
        lines.append(f"- Arm {arm} (`{a.get('runId')}`): valid={a.get('valid')} checks={st.get('checks')} serviced={st.get('serviced')}")
        for agg in (st.get("aggregates") or []):
            if agg["tick"] in (10720, 11360, 11520, 11840, 12000, 12320, 12640, 12800, 12960, 13280, 13600, 13760):
                lines.append(f"  - tick {agg['tick']}: active={agg['active']} cycles={agg['cycles']} served={agg['servedSum']} "
                             f"produced={agg['producedSum']} powerReqW={agg['powerEnergyRequired'] * 60} registers={agg['productNonEmpty']}/{agg['consumeNonEmpty']}")
    lines += ["", "## Goal 2402 snapshots", ""]
    for rid, r in (result.get("runs") or {}).items():
        if r.get("goals"):
            lines.append(f"- `{rid}`: afterLoad={r['goals'].get('goal.afterLoad')} afterFinalize={r['goals'].get('goal.afterFinalize')}")
    return "\n".join(lines) + "\n"


def main(argv=None):
    p = argparse.ArgumentParser()
    p.add_argument("--root", required=True)
    p.add_argument("--experiment", required=True)
    p.add_argument("--out", required=True)
    p.add_argument("--markdown-out")
    p.add_argument("--expect-probe-sha")
    a = p.parse_args(argv)
    res = analyze(a.root, a.experiment, expect_probe_sha=a.expect_probe_sha)
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    tmp = a.out + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(res, f, indent=2, ensure_ascii=False)
    os.replace(tmp, a.out)
    if a.markdown_out:
        os.makedirs(os.path.dirname(os.path.abspath(a.markdown_out)), exist_ok=True)
        with open(a.markdown_out, "w", encoding="utf-8") as f:
            f.write(render_markdown(res))
    summary = {"pass": res["pass"], "formalConclusion": res["formalConclusion"],
               "runs": len(res.get("runs") or {}), "errors": len(res.get("errors") or [])}
    print(json.dumps(summary, ensure_ascii=False))
    return 0 if res["pass"] else 1


if __name__ == "__main__":
    sys.exit(main())
