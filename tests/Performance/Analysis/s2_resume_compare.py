#!/usr/bin/env python3
"""Paired analysis for the revision-7 S2 synchronized-vs-delayed group resume test.

The analyzer consumes isolated raw run directories plus the explicit r7
experiment/plan files. It never treats a missing, mismatched, partial or
materially-unequal pair as a formal comparison. The recovered stable window
must be the same full 960 ticks in both arms and is reconciled from M2 factory
checkpoints, split-group feed records and per-planet material conservation.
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

SCHEMA = "titanworlds-perf115-r7-resume-analysis-v1"
EXPERIMENT_SCHEMA = "titanworlds-perf115-r7-resume-experiment-v1"
EXPECTED_BUILD = "29659"
EXPECTED_SCENARIO = "S2"
EXPECTED_SLOT = "stress-midflight"
ARMS = ("S", "D")
REQUIRED_SEGMENTS = ("steady", "transition_stop", "depleted", "transition_resume", "recovered")
PLANETS = [103, 211, 310, 408]
MIN_PAIRS = 3
STOP_TICK = 11520
RESUME_TICK = 12800
SPLIT_TICK = 12830
FEED_INTERVAL = 160
FEED_REMAINDER = 0
STABLE_TICKS = 960
CYCLE_TICKS = 60
MIN_STABLE_FLOOR = 600
EXPECTED_SERVICED = 1992602
EXPECTED_TOTAL_CYCLES = (STABLE_TICKS // CYCLE_TICKS) * EXPECTED_SERVICED
SCHEDULE_PERIOD_TICKS = 480
TIME_STEP_UNITS = 10000
TIME_SPENT_UNITS = 600000
INVENTORY_FIELDS = ("stationStorage", "stationInTransitItems", "boxStorage")
PHASE_TOLERANCE_TICKS = 10.0
PHASE_SHIFT_TOLERANCE_TICKS = 10.0
TIME_SUM_TOLERANCE_FACTOR = 1


def _read_csv(path):
    with open(path, newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))


def _event_has(ev, token):
    return token in [x.strip() for x in str(ev or "").split(";") if x.strip()]


def _median(vals):
    s = sorted(vals)
    n = len(s)
    if not n:
        return None
    return s[n // 2] if n % 2 else (s[n // 2 - 1] + s[n // 2]) / 2.0


def _pct(vals, p):
    s = sorted(vals)
    if not s:
        return None
    return s[max(1, min(len(s), math.ceil(len(s) * p))) - 1]


def _summary(vals, threshold=None):
    vals = [float(v) for v in vals if v is not None and math.isfinite(float(v))]
    if not vals:
        return {"n": 0, "min": None, "mean": None, "p50": None, "p95": None, "p99": None,
                "max": None, "threshold": threshold, "aboveCount": 0, "aboveFraction": None}
    out = {
        "n": len(vals), "min": min(vals), "mean": sum(vals) / len(vals),
        "p50": _median(vals), "p95": _pct(vals, 0.95), "p99": _pct(vals, 0.99), "max": max(vals),
        "threshold": threshold,
    }
    if threshold is not None:
        above = sum(1 for v in vals if v > threshold)
        out["aboveCount"] = above
        out["aboveFraction"] = above / len(vals)
    return out


def _metric_stats(rows, col, threshold=None):
    vals = []
    for row in rows:
        raw = row.get(col)
        if raw is None or str(raw).strip() == "":
            continue
        v = V._parse_float(raw)
        if v is not None and math.isfinite(v) and v >= 0:
            vals.append(v)
    return _summary(vals, threshold)


def _sanitize(value, root):
    if isinstance(value, str):
        text = value
        for needle, repl in ((os.path.abspath(root), "<isolated-root>"),
                             (os.path.abspath(root).replace("\\", "/"), "<isolated-root>")):
            text = text.replace(needle, repl)
        return re.sub(r"[A-Za-z]:[\\/][^\s\"']*", "<local-path>", text)
    if isinstance(value, list):
        return [_sanitize(v, root) for v in value]
    if isinstance(value, dict):
        return {k: _sanitize(v, root) for k, v in value.items()}
    return value


def _pos_int(v):
    return isinstance(v, int) and not isinstance(v, bool) and v > 0


def _parse_counts(text, label, errors):
    s = str(text or "").strip()
    out = {}
    if not s:
        return out
    for part in s.split(";"):
        part = part.strip()
        if not part:
            continue
        if ":" not in part:
            errors.append(f"{label}: invalid inventory token {part!r}")
            return out
        k, v = part.split(":", 1)
        ki, vi = V._parse_int(k), V._parse_int(v)
        if ki is None or ki <= 0 or vi is None or vi < 0:
            errors.append(f"{label}: invalid inventory pair {part!r}")
            return out
        out[ki] = out.get(ki, 0) + vi
    return out


def _add_maps(a, b):
    out = {str(k): int(v) for k, v in a.items()}
    for k, v in b.items():
        key = str(k)
        out[key] = out.get(key, 0) + int(v)
    return {k: out[k] for k in sorted(out)}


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
    if exp.get("probeVersion") != V.R7_PROBE_VERSION:
        errors.append(f"experiment probeVersion must be {V.R7_PROBE_VERSION}")
    fixed = exp["fixed"]
    req = exp["requirements"]
    if fixed.get("build") != EXPECTED_BUILD or fixed.get("scenario") != EXPECTED_SCENARIO or fixed.get("slot") != EXPECTED_SLOT:
        errors.append("experiment must target 29659 / S2 / stress-midflight")
    for k, want in (("requestedWorkers", 15), ("width", 3840), ("height", 2160),
                    ("cameraPreset", "surface"), ("windowAction", "steady"),
                    ("displayMode", "fullscreen"), ("autoThreadStrategy", 1),
                    ("feedMode", "phases"), ("feedIntervalTicks", FEED_INTERVAL),
                    ("feedRemainder", FEED_REMAINDER), ("primeFeed", True),
                    ("windowCount", 1), ("windowNames", "measure")):
        got = fixed.get(k)
        if isinstance(want, bool):
            ok = isinstance(got, bool) and got == want
        elif isinstance(want, int) and not isinstance(want, bool):
            ok = V._parse_int(got) == want
        else:
            ok = str(got) == str(want)
        if not ok:
            errors.append(f"experiment fixed.{k}={got!r} != required {want!r}")
    for k in ("windowSecondsM1", "windowSecondsM2"):
        v = V._parse_float(fixed.get(k))
        if v is None or v < 135.0:
            errors.append(f"experiment fixed.{k} must reserve at least 135 seconds")
    min_pairs = V._parse_int(req.get("minM1PerArm", MIN_PAIRS))
    if min_pairs is None or min_pairs < MIN_PAIRS:
        errors.append(f"experiment requirements.minM1PerArm must be >= {MIN_PAIRS}")
    min_stable = V._parse_int(req.get("minStableTicks"))
    if min_stable is None or min_stable < MIN_STABLE_FLOOR:
        errors.append(f"experiment requirements.minStableTicks must be >= {MIN_STABLE_FLOOR}")
    stab_n = V._parse_int(req.get("stableComparisonTicks"))
    if stab_n is None or stab_n < STABLE_TICKS or stab_n % (FEED_INTERVAL * 3) != 0:
        errors.append(f"experiment stableComparisonTicks must be >= {STABLE_TICKS} and a multiple of {FEED_INTERVAL * 3}")
    cyc = V._parse_int(req.get("expectedCycleTicks"))
    if cyc is None or cyc <= 0 or (stab_n is not None and stab_n % cyc != 0):
        errors.append("experiment expectedCycleTicks invalid or does not divide stableComparisonTicks")
    if req.get("stableComparisonSegment") != "recovered":
        errors.append("experiment stableComparisonSegment must be recovered")
    arms = exp["arms"]
    if set(arms.keys()) != set(ARMS):
        errors.append(f"experiment arms keys {sorted(arms.keys())} != {list(ARMS)}")
    sched = exp["schedule"]
    stop_tick = V._parse_int(sched.get("stopTick"))
    resume_tick = V._parse_int(sched.get("resumeTick"))
    split_tick = V._parse_int(sched.get("splitTick"))
    if (stop_tick, resume_tick, split_tick) != (STOP_TICK, RESUME_TICK, SPLIT_TICK):
        errors.append(f"experiment schedule ticks ({stop_tick},{resume_tick},{split_tick}) != required ({STOP_TICK},{RESUME_TICK},{SPLIT_TICK})")
    if sched.get("stableTicks") is not None and V._parse_int(sched.get("stableTicks")) != stab_n:
        errors.append("experiment schedule.stableTicks mismatch")
    for arm, delayed in (("S", False), ("D", True)):
        ac = arms.get(arm)
        if not isinstance(ac, dict):
            errors.append(f"experiment arms.{arm} invalid")
            continue
        if ac.get("feedClearDuringPause") is not True:
            errors.append(f"experiment arms.{arm} must set feedClearDuringPause=true")
        for k, want in (("feedStopTick", stop_tick), ("feedResumeTick", resume_tick), ("feedSplitTick", split_tick)):
            if V._parse_int(ac.get(k)) != want:
                errors.append(f"experiment arms.{arm}.{k} != schedule {want}")
        if ac.get("feedDelayedResume") is not delayed:
            errors.append(f"experiment arms.{arm}.feedDelayedResume must be {delayed}")
    segs = sched.get("segments")
    if not isinstance(segs, list) or not segs:
        errors.append("experiment schedule segments missing")
        return None
    names = []
    prev_end = None
    seg_by_name = {}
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
        if prev_end is not None and st is not None and st < prev_end:
            errors.append(f"experiment segment {name} overlaps previous")
        if prev_end is None and st is None:
            pass
        prev_end = en if en is not None else prev_end
        if seg.get("stable") is True and st is not None and en is not None:
            if en - st < (min_stable or MIN_STABLE_FLOOR):
                errors.append(f"experiment stable segment {name} shorter than {min_stable}")
        seg_by_name[name] = seg
    for required in REQUIRED_SEGMENTS:
        if required not in names:
            errors.append(f"experiment missing required segment {required}")
    rec = seg_by_name.get("recovered") or {}
    if V._parse_int(rec.get("endTick")) is not None and V._parse_int(rec.get("startTick")) is not None:
        if rec["endTick"] - rec["startTick"] != stab_n:
            errors.append(f"experiment recovered segment length {rec['endTick']-rec['startTick']} != stableComparisonTicks {stab_n}")
        if rec.get("stable") is not True:
            errors.append("experiment recovered segment must be stable")
    ck = sched.get("m2Checkpoints")
    if not isinstance(ck, dict):
        errors.append("experiment schedule.m2Checkpoints missing")
    else:
        cs, ce, cstep = V._parse_int(ck.get("startTick")), V._parse_int(ck.get("endTick")), V._parse_int(ck.get("intervalTicks"))
        if None in (cs, ce, cstep) or cstep <= 0 or ce <= cs:
            errors.append("experiment schedule.m2Checkpoints invalid")
        else:
            if cstep != FEED_INTERVAL:
                errors.append("experiment m2Checkpoints interval must match feed cadence")
            for tick in (seg_by_name.get("depleted", {}).get("startTick"), rec.get("startTick"), rec.get("endTick")):
                if tick is not None and (tick < cs or tick > ce or (tick - cs) % cstep != 0):
                    errors.append(f"experiment checkpoint grid missing required tick {tick}")
            if rec.get("endTick") is not None and ce < rec["endTick"]:
                errors.append("experiment m2Checkpoints do not cover recovered end")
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
        if sum(1 for r in runs_m2 if isinstance(r, dict) and r.get("arm") == arm) != 1:
            errors.append(f"experiment M2 arm {arm} must have exactly one run")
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
    need = max(MIN_PAIRS, min_pairs or MIN_PAIRS)
    for arm in ARMS:
        reps = reps_by_arm[arm]
        if len(reps) != len(set(reps)):
            errors.append(f"experiment M1 arm {arm} has duplicate replicates")
        if len(set(reps)) < need:
            errors.append(f"experiment M1 arm {arm} has fewer than {need} unique planned replicates")
    if all(reps_by_arm[a] for a in ARMS):
        sets = [set(reps_by_arm[a]) for a in ARMS]
        if sets[0] != sets[1]:
            errors.append(f"experiment M1 replicate sets differ: S={sorted(sets[0])} D={sorted(sets[1])}")
        elif sets[0] != set(range(1, len(sets[0]) + 1)):
            errors.append(f"experiment M1 replicates must be contiguous 1..N: {sorted(sets[0])}")
    # Declared M1 pair order: each replicate appears twice (one S, one D), pairs
    # are adjacent and the first-run arm alternates between consecutive pairs.
    pairs = {}
    pair_seq = []
    for spec in runs_m1:
        if not isinstance(spec, dict):
            continue
        rep = spec.get("replicate")
        pairs.setdefault(rep, []).append(spec)
        if rep not in pair_seq:
            pair_seq.append(rep)
    if len(runs_m1) != 2 * len(pair_seq):
        errors.append("experiment M1 runs must be exactly two per planned replicate")
    first_arms = []
    for i in range(0, len(runs_m1) - 1, 2):
        a, b = runs_m1[i], runs_m1[i + 1]
        if not isinstance(a, dict) or not isinstance(b, dict):
            continue
        if a.get("replicate") != b.get("replicate"):
            errors.append(f"experiment M1 pair positions {i},{i+1} have different replicates")
        elif {a.get("arm"), b.get("arm")} != set(ARMS):
            errors.append(f"experiment M1 replicate {a.get('replicate')} pair must contain one S and one D")
        else:
            first_arms.append(a.get("arm"))
    for i in range(len(first_arms) - 1):
        if first_arms[i] == first_arms[i + 1]:
            errors.append(f"experiment M1 first-run arm does not alternate: {first_arms}")
    exp["_seg_by_name"] = seg_by_name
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


def _config_matches(exp, run_spec, entry, cfg, mode, errors, rid, identity, launch):
    fixed = exp["fixed"]
    arm_cfg = exp["arms"].get(run_spec["arm"], {})
    want = {
        "runId": run_spec["runId"], "build": fixed["build"], "scenario": fixed["scenario"],
        "slot": fixed["slot"], "mode": mode, "requestedWorkers": fixed["requestedWorkers"],
        "width": fixed["width"], "height": fixed["height"], "cameraPreset": fixed["cameraPreset"],
        "windowAction": fixed["windowAction"], "displayMode": fixed["displayMode"],
        "autoThreadStrategy": fixed["autoThreadStrategy"], "warmupSeconds": fixed["warmupSeconds"],
        "windowCount": fixed["windowCount"], "windowNames": fixed["windowNames"],
        "windowSeconds": fixed["windowSecondsM2" if mode == "M2" else "windowSecondsM1"],
        "feedMode": fixed["feedMode"], "feedIntervalTicks": fixed["feedIntervalTicks"],
        "feedRemainder": fixed["feedRemainder"], "primeFeed": fixed["primeFeed"],
        "extraObservationSeconds": fixed["extraObservationSeconds"],
        "componentDetail": False, "saveAndFingerprint": False, "expectColdLoad": False,
        "feedClearDuringPause": arm_cfg.get("feedClearDuringPause", False),
        "feedStopTick": arm_cfg.get("feedStopTick", -1),
        "feedResumeTick": arm_cfg.get("feedResumeTick", -1),
        "feedSplitTick": arm_cfg.get("feedSplitTick", -1),
        "feedDelayedResume": arm_cfg.get("feedDelayedResume", False),
    }
    if mode == "M2":
        ck = exp["schedule"].get("m2Checkpoints", {})
        want.update({"checkPlan": "s2-historical", "checkStartTick": ck.get("startTick"),
                     "checkEndTick": ck.get("endTick"), "checkIntervalTicks": ck.get("intervalTicks")})
    else:
        want.update({"checkPlan": "none"})
    for k, w in want.items():
        got_entry = entry.get(k)
        if k == "width":
            got_cfg = cfg.get("expectedWidth")
        elif k == "height":
            got_cfg = cfg.get("expectedHeight")
        elif k == "displayMode":
            # The probe reports Unity's actual mode in identity, outside its INI.
            full = identity.get("fullScreen")
            got_cfg = ("fullscreen" if full else "windowed") if isinstance(full, bool) else None
        elif k == "autoThreadStrategy":
            # The driver owns this option. Strict validation also checks the XML.
            opts = launch.get("optionsReadback")
            got_cfg = V._strict_int(opts.get(k)) if isinstance(opts, dict) else None
        else:
            got_cfg = cfg.get(k)
        if k in ("displayMode", "autoThreadStrategy") and k in cfg and cfg[k] != got_cfg:
            errors.append(f"{rid}: config {k} conflicts with runtime evidence")
        if isinstance(w, bool):
            ok_e = isinstance(got_entry, bool) and got_entry == w
            ok_c = isinstance(got_cfg, bool) and got_cfg == w
        elif isinstance(w, int) and not isinstance(w, bool):
            ok_e = V._parse_int(got_entry) == w
            ok_c = V._parse_int(got_cfg) == w
        elif isinstance(w, float):
            ok_e = V._num_equal(got_entry, w)
            ok_c = V._num_equal(got_cfg, w)
        else:
            ok_e = str(got_entry) == str(w)
            ok_c = str(got_cfg) == str(w)
        if not ok_e:
            errors.append(f"{rid}: plan {k}={got_entry!r} != required {w!r}")
        if not ok_c:
            errors.append(f"{rid}: config {k}={got_cfg!r} != required {w!r}")


GROUP_INT_FIELDS = (
    "affected", "active", "provided", "output",
    "suppliedAssemblers", "suppliedChanged", "clearedAssemblers", "clearedNonZero",
    "earlyAffected", "delayedAffected", "earlyActive", "delayedActive",
    "earlySuppliedAssemblers", "delayedSuppliedAssemblers",
    "earlyClearedAssemblers", "delayedClearedAssemblers",
    "earlyProvided", "delayedProvided", "earlyOutput", "delayedOutput",
    "earlyCycles", "delayedCycles", "earlyServed", "delayedServed",
    "earlyProducedStock", "delayedProducedStock",
    "earlyNeedsStock", "delayedNeedsStock",
)


def _strict_nonneg_int(d, key, label, errors):
    if not isinstance(d, dict):
        errors.append(f"{label}: record not object, missing {key}")
        return None
    if key not in d or d.get(key) is None:
        errors.append(f"{label}: missing required field {key}")
        return None
    v = V._strict_int(d.get(key))
    if v is None or v < 0:
        errors.append(f"{label}: invalid required field {key}={d.get(key)!r}")
        return None
    return v


def _parse_group_record(fr, label, errors):
    out = {}
    ok = True
    for key in GROUP_INT_FIELDS:
        v = _strict_nonneg_int(fr, key, label, errors)
        if v is None:
            ok = False
        out[key] = v
    if not isinstance(fr, dict) or not isinstance(fr.get("supplyMode"), str):
        errors.append(f"{label}: missing required supplyMode")
        ok = False
    return out if ok else None


def _circ_dist(a, b, period):
    d = (float(a) - float(b)) % period
    return min(d, period - d)


def _hist_phase_ticks(hist, active_count, label, field, errors):
    if not isinstance(hist, list) or len(hist) != 10:
        errors.append(f"{label}: missing/invalid {field} histogram")
        return None
    if any(not isinstance(x, int) or isinstance(x, bool) or x < 0 for x in hist):
        errors.append(f"{label}: invalid {field} histogram values")
        return None
    if active_count is None or sum(hist) != active_count:
        errors.append(f"{label}: {field} histogram sum {sum(hist)} != active {active_count}")
        return None
    if active_count <= 0:
        return None
    center = sum((k + 0.5) * hist[k] for k in range(10)) / float(active_count)
    return center * CYCLE_TICKS / 10.0


def _verify_feed_records(exp, run_spec, rep, errors, rid, group_ref):
    start_err = len(errors)
    cfg = rep.get("config") or {}
    m = rep.get("measurements") or {}
    feeds_obj = rep.get("feedSummary") or {}
    records = feeds_obj.get("records")
    if not isinstance(records, list):
        errors.append(f"{rid}: feed records invalid")
        return {"stable": None, "phaseData": None}
    arm = run_spec["arm"]
    ready = V._parse_int(m.get("readyTick"))
    obs_end = V._parse_int(m.get("feedObservationEndTick"))
    interval = V._parse_int(cfg.get("feedIntervalTicks"))
    rem = V._parse_int(cfg.get("feedRemainder"))
    if None in (ready, obs_end, interval, rem) or interval <= 0:
        errors.append(f"{rid}: feed schedule fields missing/invalid")
        return {"stable": None, "phaseData": None}
    segs = exp["_seg_by_name"]
    rec_end = V._parse_int(segs["recovered"].get("endTick"))
    if obs_end < (rec_end or 0):
        errors.append(f"{rid}: feed observation ends before recovered segment")
    stop = V._parse_int(cfg.get("feedStopTick"))
    resume = V._parse_int(cfg.get("feedResumeTick"))
    split = V._parse_int(cfg.get("feedSplitTick"))
    if (stop, resume, split) != (STOP_TICK, RESUME_TICK, SPLIT_TICK):
        errors.append(f"{rid}: feed tick schedule ({stop},{resume},{split}) differs from required")
    exp_events = []
    for t in range(ready + 1, obs_end + 1):
        if t == split:
            sm = "delayed" if arm == "D" else "none"
            exp_events.append((t, sm, False))
            continue
        if t % interval != rem:
            continue
        paused = stop <= t < resume
        if t == resume:
            sm = "early" if arm == "D" else "all"
        else:
            sm = "none" if paused else "all"
        exp_events.append((t, sm, True))
    prime = [r for r in records if isinstance(r, dict) and r.get("phase") == "prime"]
    sched = [r for r in records if isinstance(r, dict) and r.get("phase") != "prime"]
    if bool(cfg.get("primeFeed")):
        if len(prime) != 1:
            errors.append(f"{rid}: expected exactly one prime feed record")
        else:
            pr = prime[0]
            if pr.get("action") != "supply+clear" or pr.get("supplyEnabled") is not True or pr.get("clearEnabled") is not True or pr.get("supplyMode") != "all":
                errors.append(f"{rid}: prime record is not supply+clear all")
    if [V._parse_int(r.get("tick")) for r in sched] != [t for t, _, _ in exp_events]:
        errors.append(f"{rid}: scheduled feed tick sequence differs from fixed r7 logical schedule")
    s2 = m.get("s2Ready") or {}
    svc = V._parse_int(s2.get("serviced"))
    if svc is None or svc <= 0:
        errors.append(f"{rid}: missing s2Ready.serviced")
        svc = 0
    elif svc != EXPECTED_SERVICED:
        errors.append(f"{rid}: s2Ready.serviced {svc} != required sample {EXPECTED_SERVICED}")
    min_running = float(exp["requirements"].get("minRunningActiveFraction", 0.95))
    max_stopped = float(exp["requirements"].get("maxStoppedActiveFraction", 0.0))
    by_tick = {}
    group_counts = {}
    run_counts = None
    for fr, (tick, mode, clear) in zip(sched, exp_events):
        if V._parse_int(fr.get("tick")) != tick:
            continue
        by_tick[tick] = fr
        supply = mode != "none"
        want_action = V._r7_action(mode, clear)
        if fr.get("action") != want_action or fr.get("supplyEnabled") is not supply or fr.get("clearEnabled") is not clear or fr.get("supplyMode") != mode:
            errors.append(f"{rid}: feed tick {tick} expected mode={mode} clear={clear} action={want_action}, got mode={fr.get('supplyMode')} flags=({fr.get('supplyEnabled')},{fr.get('clearEnabled')}) action={fr.get('action')}")
        ea, da = V._strict_int(fr.get("earlyAffected")), V._strict_int(fr.get("delayedAffected"))
        if ea is None or da is None or ea + da != svc or ea <= 0 or da <= 0 or abs(ea - da) * 50 > svc + 50:
            errors.append(f"{rid}: feed tick {tick} invalid split group counts ({ea},{da}) for serviced {svc}")
            continue
        group_counts[tick] = (ea, da)
        pair = (ea, da)
        if run_counts is None:
            run_counts = pair
        elif run_counts != pair:
            errors.append(f"{rid}: split group counts vary within run: {pair} vs {run_counts}")
        if group_ref.get("counts") is None:
            group_ref["counts"] = pair
        elif group_ref["counts"] != pair:
            errors.append(f"split group counts differ across runs/records: {pair} vs {group_ref['counts']}")
        if mode == "all":
            if V._strict_int(fr.get("earlySuppliedAssemblers")) != ea or V._strict_int(fr.get("delayedSuppliedAssemblers")) != da:
                errors.append(f"{rid}: feed tick {tick} all-supply group supplied counts mismatch")
        elif mode == "early":
            if V._strict_int(fr.get("earlySuppliedAssemblers")) != ea or V._strict_int(fr.get("delayedSuppliedAssemblers")) != 0 or V._strict_int(fr.get("delayedProvided")) != 0:
                errors.append(f"{rid}: feed tick {tick} early-supply mismatch")
        elif mode == "delayed":
            if V._strict_int(fr.get("delayedSuppliedAssemblers")) != da or V._strict_int(fr.get("earlySuppliedAssemblers")) != 0 or V._strict_int(fr.get("earlyProvided")) != 0:
                errors.append(f"{rid}: feed tick {tick} delayed-supply mismatch")
        if clear:
            if V._strict_int(fr.get("earlyClearedAssemblers")) != ea or V._strict_int(fr.get("delayedClearedAssemblers")) != da:
                errors.append(f"{rid}: feed tick {tick} clear-all group counts mismatch")
        else:
            if V._strict_int(fr.get("clearedAssemblers")) != 0 or V._strict_int(fr.get("output")) != 0:
                errors.append(f"{rid}: feed tick {tick} cleared/output while clear disabled")
    if run_counts is None:
        errors.append(f"{rid}: no valid split group counts in scheduled records")
        return {"stable": None, "phaseData": None, "services": svc, "groupCounts": None}
    ea_ref, da_ref = run_counts
    if run_counts != group_ref.get("counts"):
        errors.append(f"{rid}: run split group counts {run_counts} != baseline {group_ref.get('counts')}")
    checks = {"resume": False, "split": False, "stable": False}
    # Depleted window: stopped and no supply.
    dep = segs["depleted"]
    for t, fr in by_tick.items():
        if dep["startTick"] <= t < dep["endTick"]:
            if V._parse_int(fr.get("active")) != 0 or V._parse_int(fr.get("earlyActive")) != 0 or V._parse_int(fr.get("delayedActive")) != 0:
                errors.append(f"{rid}: depleted feed tick {t} active not zero")
            if (V._parse_int(fr.get("provided")) or 0) != 0 or (V._parse_int(fr.get("suppliedAssemblers")) or 0) != 0 or (V._parse_int(fr.get("suppliedChanged")) or 0) != 0:
                errors.append(f"{rid}: depleted feed tick {t} supplied items/assemblers")
            if (V._parse_int(fr.get("earlyProvided")) or 0) != 0 or (V._parse_int(fr.get("delayedProvided")) or 0) != 0:
                errors.append(f"{rid}: depleted feed tick {t} group provided non-zero")
    # Resume tick 12800 (pre-event depleted state, post-event clear differs by arm).
    r0 = by_tick.get(resume)
    if r0 is None:
        errors.append(f"{rid}: resume tick {resume} record missing")
    else:
        checks["resume"] = True
        if V._parse_int(r0.get("active")) != 0 or V._parse_int(r0.get("earlyActive")) != 0 or V._parse_int(r0.get("delayedActive")) != 0:
            errors.append(f"{rid}: resume tick {resume} pre-event active not zero")
        if V._parse_int(r0.get("earlyServed")) != 0 or V._parse_int(r0.get("delayedServed")) != 0:
            errors.append(f"{rid}: resume tick {resume} pre-event served not depleted")
        if (V._parse_int(r0.get("provided")) or 0) <= 0:
            errors.append(f"{rid}: resume tick {resume} supplied no input")
        if arm == "S":
            if r0.get("supplyMode") != "all" or r0.get("action") != "supply+clear":
                errors.append(f"{rid}: S resume tick must be supply+clear all")
            if V._strict_int(r0.get("earlyProvided")) is None or V._strict_int(r0.get("earlyProvided")) <= 0 or V._strict_int(r0.get("delayedProvided")) is None or V._strict_int(r0.get("delayedProvided")) <= 0:
                errors.append(f"{rid}: S resume tick must supply both groups")
        else:
            if r0.get("supplyMode") != "early" or r0.get("action") != "supply-early+clear":
                errors.append(f"{rid}: D resume tick must be supply-early+clear")
            if V._strict_int(r0.get("delayedProvided")) != 0 or (V._strict_int(r0.get("earlyProvided")) or 0) <= 0:
                errors.append(f"{rid}: D resume tick must only supply early group")
            if V._strict_int(r0.get("earlyClearedAssemblers")) != ea_ref or V._strict_int(r0.get("delayedClearedAssemblers")) != da_ref:
                errors.append(f"{rid}: D resume tick must clear both groups")
    # Split tick 12830: both traverse; only D delayed group is supplied; no clear.
    rs = by_tick.get(split)
    split_phase = None
    if rs is None:
        errors.append(f"{rid}: split tick {split} record missing")
    else:
        checks["split"] = True
        if rs.get("supplyMode") != ("delayed" if arm == "D" else "none"):
            errors.append(f"{rid}: split tick supplyMode mismatch")
        want_action = "supply-delayed-only" if arm == "D" else "traverse-only"
        if rs.get("action") != want_action:
            errors.append(f"{rid}: split tick action {rs.get('action')!r} != {want_action!r}")
        if rs.get("clearEnabled") is not False or V._parse_int(rs.get("output")) != 0 or V._parse_int(rs.get("clearedAssemblers")) != 0:
            errors.append(f"{rid}: split tick must not clear output")
        if arm == "D":
            if (V._parse_int(rs.get("earlyProvided")) or 0) != 0 or V._parse_int(rs.get("earlySuppliedAssemblers")) != 0:
                errors.append(f"{rid}: D split tick supplied early group")
            if V._parse_int(rs.get("delayedSuppliedAssemblers")) != da_ref or (V_parse_int_ge(rs.get("delayedProvided"), 1) is not True):
                errors.append(f"{rid}: D split tick did not supply delayed group")
            if V._parse_int(rs.get("delayedActive")) != 0 or V._parse_int(rs.get("delayedServed")) != 0:
                errors.append(f"{rid}: D split tick delayed group not inactive/depleted")
            if V._parse_int(rs.get("earlyActive")) != ea_ref or (V._parse_int(rs.get("earlyServed")) or 0) <= 0:
                errors.append(f"{rid}: D split tick early group not active")
            if V._parse_int(rs.get("active")) != V._parse_int(rs.get("earlyActive")):
                errors.append(f"{rid}: D split tick active != earlyActive")
        else:
            if (V._parse_int(rs.get("provided")) or 0) != 0 or (V._parse_int(rs.get("suppliedAssemblers")) or 0) != 0 or (V._parse_int(rs.get("suppliedChanged")) or 0) != 0:
                errors.append(f"{rid}: S split traverse-only supplied items")
            if V._parse_int(rs.get("active")) != svc:
                errors.append(f"{rid}: S split tick not fully active")
            if V._parse_int(rs.get("earlyActive")) != ea_ref or V._parse_int(rs.get("delayedActive")) != da_ref:
                errors.append(f"{rid}: S split tick group active below threshold")
            if (V._parse_int(rs.get("earlyServed")) or 0) <= 0 or (V._parse_int(rs.get("delayedServed")) or 0) <= 0:
                errors.append(f"{rid}: S split tick group served depleted")
        if rep.get("mode") == "M2":
            eh, dh = _hist(rs.get("earlyProgressHistogram")), _hist(rs.get("delayedProgressHistogram"))
            if eh is None or dh is None:
                errors.append(f"{rid}: M2 split histograms invalid")
            else:
                split_phase = {
                    "tick": split,
                    "early": eh, "delayed": dh,
                    "earlyActive": V._parse_int(rs.get("earlyActive")),
                    "delayedActive": V._parse_int(rs.get("delayedActive")),
                }
                if arm == "D" and (sum(dh) != 0 or V._parse_int(rs.get("delayedActive")) != 0):
                    errors.append(f"{rid}: D split delayed histogram must be empty")
                if arm == "S" and (sum(eh) != V._parse_int(rs.get("earlyActive")) or sum(dh) != V._parse_int(rs.get("delayedActive"))):
                    errors.append(f"{rid}: S split histograms do not match group active")
    # Steady and recovered cadence events: all active/supplied/cleared with material movement.
    for seg_name in ("steady", "recovered"):
        seg = segs[seg_name]
        for t, fr in by_tick.items():
            if not (seg["startTick"] <= t < seg["endTick"]):
                continue
            if fr.get("supplyMode") != "all" or fr.get("action") != "supply+clear":
                errors.append(f"{rid}: {seg_name} tick {t} is not supply+clear all")
            if seg_name == "recovered":
                if V._parse_int(fr.get("active")) != svc:
                    errors.append(f"{rid}: recovered tick {t} not fully active")
                if V._parse_int(fr.get("earlyActive")) != ea_ref or V._parse_int(fr.get("delayedActive")) != da_ref:
                    errors.append(f"{rid}: recovered tick {t} group active not full")
            else:
                if V._parse_int(fr.get("active")) is None or V._parse_int(fr.get("active")) < min_running * svc:
                    errors.append(f"{rid}: {seg_name} tick {t} active below running threshold")
            if (V._parse_int(fr.get("earlyProvided")) or 0) <= 0 or (V._parse_int(fr.get("delayedProvided")) or 0) <= 0:
                errors.append(f"{rid}: {seg_name} tick {t} group provided non-positive")
            if (V._parse_int(fr.get("earlyOutput")) or 0) <= 0 or (V._parse_int(fr.get("delayedOutput")) or 0) <= 0:
                errors.append(f"{rid}: {seg_name} tick {t} group cleared output non-positive")
            if (V._parse_int(fr.get("earlyServed")) or 0) <= 0 or (V._parse_int(fr.get("delayedServed")) or 0) <= 0:
                errors.append(f"{rid}: {seg_name} tick {t} group served depleted")
    # Stable endpoints and interval aggregates.
    rec_seg = segs["recovered"]
    st, en = rec_seg["startTick"], rec_seg["endTick"]
    f0, f1 = by_tick.get(st), by_tick.get(en)
    if f0 is None or f1 is None:
        errors.append(f"{rid}: stable endpoint feed record missing ({st}/{en})")
        return {"recordCount": len(records), "scheduledCount": len(sched), "services": svc,
                "groupCounts": {"early": ea_ref, "delayed": da_ref}, "checks": checks,
                "stable": None, "phaseData": None}
    checks["stable"] = True
    sel = [fr for t, fr in sorted(by_tick.items()) if st < t <= en]
    expected_ticks = list(range(st, en + 1, FEED_INTERVAL))
    actual_ticks = [st] + [V._parse_int(fr.get("tick")) for fr in sel]
    if actual_ticks != expected_ticks or len(sel) != (en - st) // FEED_INTERVAL:
        errors.append(f"{rid}: stable event grid {actual_ticks[:4]}..{actual_ticks[-2:]} != expected {expected_ticks[:4]}..{expected_ticks[-2:]}")
    strict_ok = True
    parsed_events = []
    for tick, fr in [(st, f0)] + [(V._parse_int(fr.get("tick")), fr) for fr in sel]:
        p = _parse_group_record(fr, f"{rid} stable tick {tick}", errors)
        if p is None:
            strict_ok = False
        parsed_events.append((tick, fr, p))
    # Validate per-event supply/clear invariants and per-group material conservation.
    event_rows = []
    if all(p is not None for _, _, p in parsed_events) and len(parsed_events) == len(expected_ticks):
        for idx, (tick, fr, p) in enumerate(parsed_events):
            label = f"{rid} stable tick {tick}"
            if fr.get("supplyMode") != "all" or fr.get("clearEnabled") is not True or fr.get("supplyEnabled") is not True:
                errors.append(f"{label}: not full supply+clear all")
            if p["affected"] != svc or p["active"] != svc:
                errors.append(f"{label}: affected/active {p['affected']}/{p['active']} != serviced {svc}")
            if p["earlyAffected"] != ea_ref or p["delayedAffected"] != da_ref or p["earlyAffected"] + p["delayedAffected"] != svc:
                errors.append(f"{label}: split group device counts invalid ({p['earlyAffected']},{p['delayedAffected']})")
            if p["earlyActive"] != ea_ref or p["delayedActive"] != da_ref or p["earlyActive"] + p["delayedActive"] != svc:
                errors.append(f"{label}: split group active counts not full ({p['earlyActive']},{p['delayedActive']})")
            if p["suppliedAssemblers"] != svc or p["earlySuppliedAssemblers"] != ea_ref or p["delayedSuppliedAssemblers"] != da_ref:
                errors.append(f"{label}: supplied group counts mismatch")
            if p["clearedAssemblers"] != svc or p["earlyClearedAssemblers"] != ea_ref or p["delayedClearedAssemblers"] != da_ref:
                errors.append(f"{label}: cleared group counts mismatch")
            for g, cnt in (("early", ea_ref), ("delayed", da_ref)):
                served = p[f"{g}Served"]
                provided = p[f"{g}Provided"]
                out = p[f"{g}Output"]
                pstock = p[f"{g}ProducedStock"]
                if served > 8 * cnt:
                    errors.append(f"{label}: {g} served {served} > 8*count")
                if provided > 8 * cnt:
                    errors.append(f"{label}: {g} provided {provided} > 8*count")
                if served + provided != 8 * cnt:
                    errors.append(f"{label}: {g} served+provided {served}+{provided} != 8*count {8*cnt}")
                if out != pstock:
                    errors.append(f"{label}: {g} cleared output {out} != produced stock {pstock}")
            if p["provided"] != p["earlyProvided"] + p["delayedProvided"] or p["output"] != p["earlyOutput"] + p["delayedOutput"]:
                errors.append(f"{label}: group totals do not reconcile with aggregate provided/output")
            event_rows.append({
                "tick": tick,
                "early": {k: p[f"early{k}"] for k in ("Active", "SuppliedAssemblers", "ClearedAssemblers",
                                                     "Provided", "Output", "Cycles", "Served",
                                                     "ProducedStock", "NeedsStock")},
                "delayed": {k: p[f"delayed{k}"] for k in ("Active", "SuppliedAssemblers", "ClearedAssemblers",
                                                         "Provided", "Output", "Cycles", "Served",
                                                         "ProducedStock", "NeedsStock")},
            })
        # Per-interval conservation between consecutive stable pre-event snapshots.
        for prev, cur in zip(parsed_events, parsed_events[1:]):
            t_prev, _, pp = prev
            t_cur, _, pc = cur
            for g, cnt in (("early", ea_ref), ("delayed", da_ref)):
                cdelta = pc[f"{g}Cycles"] - pp[f"{g}Cycles"]
                if cdelta < 0:
                    errors.append(f"{rid}: stable {g} cycles regress {t_prev}->{t_cur}")
                if pp[f"{g}Served"] + pp[f"{g}Provided"] - cdelta != pc[f"{g}Served"]:
                    errors.append(f"{rid}: stable {g} served balance mismatch {t_prev}->{t_cur}: {pp[f'{g}Served']}+{pp[f'{g}Provided']}-{cdelta} != {pc[f'{g}Served']}")
                if pc[f"{g}ProducedStock"] != cdelta:
                    errors.append(f"{rid}: stable {g} produced stock {pc[f'{g}ProducedStock']} != interval cycles {cdelta} at {t_cur}")
                if pc[f"{g}Output"] != cdelta:
                    errors.append(f"{rid}: stable {g} cleared output {pc[f'{g}Output']} != interval cycles {cdelta} at {t_cur}")
                if pc[f"{g}Provided"] != cdelta:
                    errors.append(f"{rid}: stable {g} provided {pc[f'{g}Provided']} != interval cycles {cdelta} at {t_cur}")
    else:
        strict_ok = False
        if len(parsed_events) != len(expected_ticks):
            errors.append(f"{rid}: stable events incomplete")
    # Group totals and endpoint snapshots use strict values only (never missing defaults).
    gdelta_cycles = {"early": None, "delayed": None}
    provided_sum = {"early": None, "delayed": None}
    output_sum = {"early": None, "delayed": None}
    group_snapshots = {"start": None, "end": None}
    post_event_inventory = None
    if all(p is not None for _, _, p in parsed_events):
        p0, p1 = parsed_events[0][2], parsed_events[-1][2]
        if p0 is None or p1 is None:
            strict_ok = False
        else:
            for g in ("early", "delayed"):
                gdelta_cycles[g] = p1[f"{g}Cycles"] - p0[f"{g}Cycles"]
                provided_sum[g] = sum(pe[2][f"{g}Provided"] for pe in parsed_events[1:])
                output_sum[g] = sum(pe[2][f"{g}Output"] for pe in parsed_events[1:])
            group_snapshots = {
                "start": {g: {k: p0[f"{g}{k}"] for k in ("Active", "Served", "ProducedStock", "NeedsStock", "Cycles", "Provided", "Output")}
                          for g in ("early", "delayed")},
                "end": {g: {k: p1[f"{g}{k}"] for k in ("Active", "Served", "ProducedStock", "NeedsStock", "Cycles", "Provided", "Output")}
                        for g in ("early", "delayed")},
            }
            # Post-event WIP inventory (after supply+clear) is deterministic: served=8/unit, produced=0.
            post_event_inventory = {
                pos: {g: {"Served": 8 * cnt, "ProducedStock": 0, "Active": cnt}
                      for g, cnt in (("early", ea_ref), ("delayed", da_ref))}
                for pos in ("start", "end")
            }
    else:
        strict_ok = False
    hist = None
    phase_stable = []
    if rep.get("mode") == "M2":
        if all(p is not None for _, _, p in parsed_events):
            def _h(fr):
                eh = _hist(fr.get("earlyProgressHistogram"))
                dh = _hist(fr.get("delayedProgressHistogram"))
                return {"early": eh, "delayed": dh}
            hist = {"start": _h(f0), "end": _h(f1), "split": _h(rs) if rs else None}
            for tick, fr, p in parsed_events:
                eh = _hist(fr.get("earlyProgressHistogram"))
                dh = _hist(fr.get("delayedProgressHistogram"))
                if eh is None or dh is None:
                    errors.append(f"{rid}: stable M2 histogram invalid at tick {tick}")
                    strict_ok = False
                    continue
                if sum(eh) != p["earlyActive"] or sum(dh) != p["delayedActive"]:
                    errors.append(f"{rid}: stable M2 histogram sums do not match group active at tick {tick}")
                    strict_ok = False
                phase_stable.append({"tick": tick, "early": eh, "delayed": dh,
                                     "earlyActive": p["earlyActive"], "delayedActive": p["delayedActive"]})
        else:
            strict_ok = False
    elif rep.get("mode") == "M1":
        for tick, fr, p in parsed_events:
            if fr.get("earlyProgressHistogram") != "" or fr.get("delayedProgressHistogram") != "":
                errors.append(f"{rid}: M1 must not carry progress histograms at stable tick {tick}")
                strict_ok = False
    total_provided = sum(v for v in provided_sum.values() if v is not None) if all(v is not None for v in provided_sum.values()) else None
    total_output = sum(v for v in output_sum.values() if v is not None) if all(v is not None for v in output_sum.values()) else None
    stable_data = {
        "startTick": st, "endTick": en,
        "groupCounts": {"early": ea_ref, "delayed": da_ref},
        "groupCyclesAtStart": {g: group_snapshots["start"][g]["Cycles"] for g in ("early", "delayed")} if group_snapshots["start"] else None,
        "groupCyclesAtEnd": {g: group_snapshots["end"][g]["Cycles"] for g in ("early", "delayed")} if group_snapshots["end"] else None,
        "groupCycleDelta": ({"total": (gdelta_cycles["early"] + gdelta_cycles["delayed"]) if all(v is not None for v in gdelta_cycles.values()) else None,
                             **gdelta_cycles} if all(v is not None for v in gdelta_cycles.values()) else None),
        "postEventInventory": post_event_inventory,
        "preEventSnapshotNote": "Feed group snapshots are recorded before each event; raw Served/ProducedStock can differ between S and D by the 30-tick phase boundary. Post-event inventory (served=8 per assembler, produced=0) and full factory inventory maps are compared for equality; raw pre-event snapshots are validated per arm and compared M1 vs same-arm M2.",
        "groupServedChange": ({g: group_snapshots["end"][g]["Served"] - group_snapshots["start"][g]["Served"] for g in ("early", "delayed")}
                              if group_snapshots["start"] else None),
        "groupProducedStockChange": ({g: group_snapshots["end"][g]["ProducedStock"] - group_snapshots["start"][g]["ProducedStock"] for g in ("early", "delayed")}
                                     if group_snapshots["start"] else None),
        "providedSum": ({"total": total_provided, **provided_sum} if strict_ok else None),
        "outputSum": ({"total": total_output, **output_sum} if strict_ok else None),
        "eventCount": len(sel),
        "eventTicks": actual_ticks,
        "hist": hist,
        "groupSnapshots": group_snapshots,
        "perEvent": event_rows if strict_ok else None,
        "strictOk": bool(strict_ok and len(errors) == start_err),
        "conservationPassed": bool(strict_ok and len(errors) == start_err),
    }
    phase_data = {"split": split_phase, "stable": phase_stable}
    return {
        "recordCount": len(records), "scheduledCount": len(sched), "services": svc,
        "groupCounts": {"early": ea_ref, "delayed": da_ref},
        "checks": checks,
        "strictOk": bool(strict_ok and len(errors) == start_err),
        "stable": stable_data,
        "phaseData": phase_data,
    }

def V_parse_int_ge(val, minimum):
    v = V._parse_int(val)
    return v is not None and v >= minimum


def _hist(text):
    if not isinstance(text, str):
        return None
    parts = text.split(",")
    if len(parts) != 10:
        return None
    out = []
    for part in parts:
        v = V._parse_int(part.strip())
        if v is None or v < 0:
            return None
        out.append(v)
    return out


def _m2_state(exp, run_spec, rep, errors, rid, feed_info):
    m = rep.get("measurements") or {}
    svc = V._parse_int((m.get("s2Ready") or {}).get("serviced"))
    if not svc:
        errors.append(f"{rid}: missing s2Ready.serviced")
        return {}
    cps = rep.get("checkpoints")
    if not isinstance(cps, list) or not cps:
        errors.append(f"{rid}: M2 checkpoints missing")
        return {}
    by_tick = {}
    for row in cps:
        if not isinstance(row, dict):
            errors.append(f"{rid}: invalid checkpoint row")
            continue
        t, pid = V._strict_int(row.get("tick")), V._strict_int(row.get("planetId"))
        if t is None or pid is None:
            errors.append(f"{rid}: checkpoint row missing tick/planetId")
            continue
        if pid in by_tick.get(t, {}):
            errors.append(f"{rid}: duplicate checkpoint tick {t} planet {pid}")
            continue
        by_tick.setdefault(t, {})[pid] = row
    ck = exp["schedule"]["m2Checkpoints"]
    start, end, step = ck["startTick"], ck["endTick"], ck["intervalTicks"]
    expected_ticks = list(range(start, end + 1, step))
    if sorted(by_tick) != expected_ticks:
        missing = sorted(set(expected_ticks) - set(by_tick))
        extra = sorted(set(by_tick) - set(expected_ticks))
        errors.append(f"{rid}: M2 checkpoint ticks mismatch missing={missing[:5]} extra={extra[:5]}")
    scans = rep.get("checkpointScans") or []
    scan_tick_vals = [V._parse_int(s.get("tick")) for s in scans if isinstance(s, dict)]
    scan_ticks = sorted(t for t in scan_tick_vals if t is not None)
    if len(scan_ticks) != len(scan_tick_vals) or scan_ticks != expected_ticks:
        errors.append(f"{rid}: checkpointScans ticks do not match planned M2 checkpoints")
    min_running = float(exp["requirements"].get("minRunningActiveFraction", 0.95))
    max_stopped = float(exp["requirements"].get("maxStoppedActiveFraction", 0.0))
    segs = exp["_seg_by_name"]
    dep = segs["depleted"]
    rec = segs["recovered"]
    st, en = rec["startTick"], rec["endTick"]
    cycle_ticks = V._parse_int(exp["requirements"].get("expectedCycleTicks"))
    agg = {}
    for t in expected_ticks:
        rows = by_tick.get(t) or {}
        if sorted(rows) != PLANETS:
            errors.append(f"{rid}: M2 tick {t} planets {sorted(rows)} != {PLANETS}")
            continue
        def s(field):
            vals = [V._strict_int(rows[p].get(field)) for p in PLANETS]
            if any(v is None for v in vals):
                errors.append(f"{rid}: M2 tick {t} invalid {field}")
                return 0
            return sum(vals)
        inv = {}
        for pid in PLANETS:
            for field in INVENTORY_FIELDS:
                if not isinstance(rows[pid].get(field), str):
                    errors.append(f"{rid}: missing inventory field {field} at {t} on {pid}")
                inv[field] = _add_maps(inv.get(field, {}), _parse_counts(rows[pid].get(field), f"{rid} tick {t} planet {pid} {field}", errors))
        agg[t] = {
            "active": s("active"), "cycles": s("cycles"), "servedSum": s("servedSum"),
            "producedSum": s("producedSum"), "needsSum": s("needsSum"), "timeSum": s("timeSum"),
            "assemblers": s("assemblers"), "powerRequired": s("powerRequired"),
            "powerEnergyRequired": s("powerEnergyRequired"), "powerEnergyServed": s("powerEnergyServed"),
            "powerEnergyCapacity": s("powerEnergyCapacity"),
            "inventory": inv,
        }
    feeds = {}
    for fr in ((rep.get("feedSummary") or {}).get("records") or []):
        if isinstance(fr, dict) and fr.get("phase") != "prime":
            t = V._parse_int(fr.get("tick"))
            if t is not None:
                feeds[t] = fr
    # Constant reserved/running-cycle offset between full factory scan and controlled feed scan.
    offsets = []
    for t in expected_ticks:
        if t not in agg or t not in feeds:
            continue
        fr = feeds[t]
        tot = (V._parse_int(fr.get("earlyCycles")) or 0) + (V._parse_int(fr.get("delayedCycles")) or 0)
        offsets.append(agg[t]["cycles"] - tot)
    if offsets and len(set(offsets)) != 1:
        errors.append(f"{rid}: full-factory vs controlled-group cycle offset varies: {sorted(set(offsets))[:4]}")
    offset = offsets[0] if offsets else None
    dep_ticks = [t for t in expected_ticks if dep["startTick"] <= t < dep["endTick"] and t in agg]
    frozen_cycles = None
    for t in dep_ticks:
        a = agg[t]
        if a["active"] > max_stopped * svc:
            errors.append(f"{rid}: M2 depleted tick {t} active {a['active']} above stopped threshold")
        if a["servedSum"] != 0 or a["producedSum"] != 0:
            errors.append(f"{rid}: M2 depleted tick {t} served/produced not zero")
        if frozen_cycles is None:
            frozen_cycles = a["cycles"]
        elif a["cycles"] != frozen_cycles:
            errors.append(f"{rid}: M2 cycles changed while depleted at tick {t}")
    if len(dep_ticks) < 4:
        errors.append(f"{rid}: insufficient depleted checkpoints ({len(dep_ticks)})")
    # Resume checkpoint 12800 (post-event scan, active flag still 0 until next logic tick).
    rc = 12800
    group_counts = feed_info.get("groupCounts") or {}
    if rc in agg:
        a = agg[rc]
        if a["active"] > max_stopped * svc:
            errors.append(f"{rid}: M2 resume checkpoint active {a['active']} not stopped")
        if frozen_cycles is not None and a["cycles"] != frozen_cycles:
            errors.append(f"{rid}: M2 resume checkpoint cycles changed during pause")
        if a["producedSum"] != 0:
            errors.append(f"{rid}: M2 resume checkpoint producedSum not zero")
        want_served = 8 * svc if run_spec["arm"] == "S" else 8 * group_counts.get("early", 0)
        if a["servedSum"] != want_served:
            errors.append(f"{rid}: M2 resume checkpoint servedSum {a['servedSum']} != expected {want_served} for arm {run_spec['arm']}")
    else:
        errors.append(f"{rid}: M2 resume checkpoint {rc} missing")
    # Stable endpoints.
    if st not in agg or en not in agg:
        errors.append(f"{rid}: M2 stable endpoint checkpoints missing")
        return {"aggregates": [agg[t] for t in sorted(agg)], "checks": {}}
    for label, t in (("start", st), ("end", en)):
        a = agg[t]
        if a["active"] != svc:
            errors.append(f"{rid}: M2 stable {label} tick {t} active {a['active']} != serviced {svc} (full-speed precondition failed)")
        if a["servedSum"] != 8 * svc:
            errors.append(f"{rid}: M2 stable {label} tick {t} servedSum {a['servedSum']} != 8*serviced {8*svc} (shortage)")
        if a["producedSum"] != 0:
            errors.append(f"{rid}: M2 stable {label} tick {t} producedSum {a['producedSum']} != 0 (blocked output)")
        if a["powerRequired"] <= 0 or a["powerEnergyServed"] < a["powerEnergyRequired"] or a["powerEnergyCapacity"] < a["powerEnergyRequired"]:
            errors.append(f"{rid}: M2 stable {label} tick {t} power deficient required={a['powerEnergyRequired']} served={a['powerEnergyServed']}")
    for t in expected_ticks:
        if st <= t <= en and t in agg:
            a = agg[t]
            if a["active"] != svc:
                errors.append(f"{rid}: M2 stable checkpoint tick {t} active {a['active']} != serviced {svc} (full-speed precondition failed)")
            if a["servedSum"] != 8 * svc:
                errors.append(f"{rid}: M2 stable checkpoint tick {t} servedSum indicates shortage")
            if a["producedSum"] != 0:
                errors.append(f"{rid}: M2 stable checkpoint tick {t} producedSum indicates blockage")
            if a["powerRequired"] <= 0 or a["powerEnergyServed"] < a["powerEnergyRequired"]:
                errors.append(f"{rid}: M2 stable checkpoint tick {t} power deficient")
    a0, a1 = agg[st], agg[en]
    # This isolated sample has a closed logistics loop. Count ship cargo even
    # when stock leaves a station between two factory scans.
    def logistics_balance(inv):
        return _add_maps(inv["stationStorage"], inv["stationInTransitItems"])
    initial = logistics_balance(a0["inventory"])
    for tick, row in agg.items():
        if st <= tick <= en and logistics_balance(row["inventory"]) != initial:
            errors.append(f"{rid}: station and in-transit inventory imbalance at tick {tick}")
    delta_cycles = a1["cycles"] - a0["cycles"]
    sel = [feeds[t] for t in sorted(feeds) if st < t <= en]
    provided = sum(V._parse_int(fr.get("provided")) or 0 for fr in sel)
    output = sum(V._parse_int(fr.get("output")) or 0 for fr in sel)
    if sel and len(sel) != (en - st) // step:
        errors.append(f"{rid}: stable feed event count {len(sel)} != expected {(en-st)//step}")
    if delta_cycles <= 0:
        errors.append(f"{rid}: stable cycle delta non-positive")
    if provided != delta_cycles or output != delta_cycles:
        errors.append(f"{rid}: stable material mismatch cycles={delta_cycles} provided={provided} cleared={output}")
    if cycle_ticks and (en - st) % cycle_ticks == 0:
        expected_cycles = ((en - st) // cycle_ticks) * svc
        if delta_cycles != expected_cycles:
            errors.append(f"{rid}: stable cycle delta {delta_cycles} != expected full {expected_cycles} ({en-st}/{cycle_ticks}*{svc})")
    stable = {
        "startTick": st, "endTick": en, "cyclesDelta": delta_cycles,
        "providedSum": provided, "clearedOutputSum": output,
        "activeStart": a0["active"], "activeEnd": a1["active"],
        "servedStart": a0["servedSum"], "servedEnd": a1["servedSum"],
        "producedStart": a0["producedSum"], "producedEnd": a1["producedSum"],
        "needsStart": a0["needsSum"], "needsEnd": a1["needsSum"],
        "timeSumStart": a0["timeSum"], "timeSumEnd": a1["timeSum"],
        "timeSumDelta": a1["timeSum"] - a0["timeSum"],
        "powerRequiredEnd": a1["powerEnergyRequired"], "powerServedEnd": a1["powerEnergyServed"],
        "inventoryStart": a0["inventory"], "inventoryEnd": a1["inventory"],
        "inventoryDelta": {field: {
            item: a1["inventory"][field].get(item, 0) - a0["inventory"][field].get(item, 0)
            for item in sorted(set(a0["inventory"][field]) | set(a1["inventory"][field]))
        } for field in INVENTORY_FIELDS},
        "logisticsBalance": initial,
        "cycleOffset": offset,
    }
    return {
        "aggregates": [{"tick": t, **{k: v for k, v in agg[t].items() if k != "inventory"}} for t in sorted(agg)],
        "stable": stable,
        "checks": {"depletedTicks": len(dep_ticks), "frozenCycles": frozen_cycles},
    }


def _load_m1_data(run_dir, rep, errors, rid):
    windows = rep.get("windows") or []
    if len(windows) != 1:
        errors.append(f"{rid}: expected one M1 window")
        return None
    if rep.get("checkpoints") or rep.get("checkpointScans"):
        errors.append(f"{rid}: M1 must not contain checkpoint scans")
    win = windows[0]
    name = win.get("name")
    fp = os.path.join(run_dir, str(name) + ".frames.csv")
    tp = os.path.join(run_dir, str(name) + ".ticks.csv")
    if not os.path.isfile(fp) or not os.path.isfile(tp):
        errors.append(f"{rid}: missing frames/ticks CSV")
        return None
    frames_rows = _read_csv(fp)
    tick_rows = _read_csv(tp)
    wstart, wend = V._parse_int(win.get("startTick")), V._parse_int(win.get("endTick"))
    if wstart is None or wend is None or wend <= wstart:
        errors.append(f"{rid}: invalid window bounds")
        return None
    frames = []
    cum = 0
    zero_ticks = 0
    zero_ms = 0.0
    for i, row in enumerate(frames_rows):
        fi = V._parse_int(row.get("frame_index"))
        iv = V._parse_float(row.get("interval_ms"))
        n = V._parse_int(row.get("ticks_in_frame"))
        if fi != i or iv is None or not math.isfinite(iv) or iv < 0 or n is None or n < 0:
            errors.append(f"{rid}: invalid frame row {i}")
            return None
        t0 = wstart + cum + 1
        cum += n
        t1 = wstart + cum
        ev = str(row.get("event") or "")
        frames.append({"index": i, "interval_ms": iv, "ticks_in_frame": n,
                       "tick_start": t0, "tick_end": t1, "event": ev,
                       "feed": _event_has(ev, "feed"), "check": _event_has(ev, "check")})
        if n == 0:
            zero_ticks += 1
            zero_ms += iv
    if cum != wend - wstart:
        errors.append(f"{rid}: frame tick sum {cum} != window ticks {wend - wstart}")
    feed_frames = {f["index"] for f in frames if f["feed"]}
    for f in frames:
        j = f["index"]
        f["near_feed"] = any((j + d) in feed_frames for d in (-1, 0, 1))
    ticks = {}
    for row in tick_rows:
        t = V._parse_int(row.get("tick"))
        if t is None or t in ticks:
            errors.append(f"{rid}: invalid/duplicate tick row {row.get('tick')!r}")
            return None
        ticks[t] = row
    expected_ticks = list(range(wstart + 1, wend + 1))
    if sorted(ticks) != expected_ticks:
        errors.append(f"{rid}: ticks CSV does not exactly cover window {wstart + 1}..{wend}")
        return None
    tick_frame = {}
    for f in frames:
        if f["ticks_in_frame"] > 0:
            for t in range(f["tick_start"], f["tick_end"] + 1):
                tick_frame[t] = f["index"]
    if sorted(tick_frame) != expected_ticks:
        errors.append(f"{rid}: tick->frame mapping incomplete")
        return None
    return {"window": win, "frames": frames, "ticks": ticks, "tick_frame": tick_frame,
            "start": wstart, "end": wend, "zeroTickFrames": zero_ticks, "zeroTickWallMs": zero_ms}


def _frame_info(frames, idx):
    f = frames[idx]
    prev = frames[idx - 1] if idx > 0 else None
    nxt = frames[idx + 1] if idx + 1 < len(frames) else None
    return {
        "frameIndex": idx, "intervalMs": f["interval_ms"], "ticksInFrame": f["ticks_in_frame"],
        "event": f["event"], "nearFeed": f["near_feed"],
        "prevFrame": None if prev is None else {"frameIndex": prev["index"], "intervalMs": prev["interval_ms"], "event": prev["event"]},
        "nextFrame": None if nxt is None else {"frameIndex": nxt["index"], "intervalMs": nxt["interval_ms"], "event": nxt["event"]},
    }


def _spike_profile(spikes, tick_count, span_ticks):
    ticks = [s["tick"] for s in spikes]
    heights = [s["facilityMs"] for s in spikes if s["facilityMs"] is not None]
    intervals = [b - a for a, b in zip(ticks, ticks[1:])]
    near30 = [d for d in intervals if 25 <= d <= 35]
    near60 = [d for d in intervals if 55 <= d <= 65]
    median_interval = _median(intervals) if intervals else None
    freq = (len(spikes) / float(span_ticks) * 1000.0) if span_ticks > 0 else None
    split = bool(len(spikes) >= 3 and intervals and len(near30) >= max(1, math.ceil(0.6 * len(intervals))))
    return {
        "spikeCount": len(spikes), "spikeTicks": ticks,
        "peakHeightsMs": heights,
        "peakHeightMeanMs": (sum(heights) / len(heights)) if heights else None,
        "peakHeightMaxMs": max(heights) if heights else None,
        "interPeakIntervalsTicks": intervals,
        "medianIntervalTicks": median_interval,
        "near30IntervalCount": len(near30), "near60IntervalCount": len(near60),
        "frequencyPer1000Ticks": freq,
        "splitInto30TickPeaks": split,
    }


def _segment_m1(run_dir, rep, spec, seg, data, feed_records, errors, rid):
    st, en = seg["startTick"], seg["endTick"]
    win = data["window"]
    # The window records (start, end], while the segment is [st, en).
    if data["start"] + 1 > st or data["end"] < en - 1:
        errors.append(f"{rid}: partial window for segment {seg['name']} ({data['start']}..{data['end']} vs {st}..{en})")
    seg_ticks = list(range(st, en))
    missing = [t for t in seg_ticks if t not in data["ticks"]]
    if missing:
        errors.append(f"{rid}: missing {len(missing)} ticks in segment {seg['name']}")
    seg_ticks = [t for t in seg_ticks if t in data["ticks"]]
    tick_rows = [data["ticks"][t] for t in seg_ticks]
    frames = data["frames"]
    tick_frame = data["tick_frame"]
    # Between ticks, elapsed display time belongs to the next logical tick.
    # A trailing zero-tick frame at window end belongs to its last tick.
    idle = [f for f in frames if f["ticks_in_frame"] == 0 and
            st <= min(f["tick_start"], data["end"]) < en]
    idle_ms = sum(f["interval_ms"] for f in idle)
    seg_frame_ids = sorted({tick_frame[t] for t in seg_ticks} | {f["index"] for f in idle})
    seg_frames = [frames[i] for i in seg_frame_ids]

    def tick_stats(rows):
        return {
            "facility": _metric_stats(rows, "w_FactoryFacility", 25.0),
            "power": _metric_stats(rows, "w_FactoryPowerSystem"),
            "wall": _metric_stats(rows, "wall_ms"),
            "scenario": _metric_stats(rows, "m_Scenario"),
        }

    def weighted_tps(rows):
        w = idle_ms
        for r in rows:
            t = V._parse_int(r.get("tick"))
            if t is None or t not in tick_frame:
                continue
            f = frames[tick_frame[t]]
            if f["ticks_in_frame"] > 0:
                w += f["interval_ms"] / f["ticks_in_frame"]
        return (len(rows) / (w / 1000.0)) if w > 0 else None, w / 1000.0

    tps, wall_sec = weighted_tps(tick_rows)
    tick_set = set(seg_ticks)
    feed_in_seg = [fr for fr in feed_records
                   if isinstance(fr, dict) and fr.get("phase") != "prime" and V._parse_int(fr.get("tick")) in tick_set]
    spikes = []
    for t in seg_ticks:
        r = data["ticks"][t]
        fac = V._parse_float(r.get("w_FactoryFacility"))
        if fac is not None and fac > 25.0:
            fi = tick_frame[t]
            spikes.append({
                "tick": t, "phaseMod30": t % 30, "phaseMod60": t % 60,
                "phaseMod160": t % 160, "event": r.get("event") or "",
                "facilityMs": fac, "wallMs": V._parse_float(r.get("wall_ms")),
                "powerMs": V._parse_float(r.get("w_FactoryPowerSystem")),
                "scenarioMs": V._parse_float(r.get("m_Scenario")),
                "frame": _frame_info(frames, fi),
            })
    near_feed_ticks = {t for t in seg_ticks if frames[tick_frame[t]]["near_feed"]}
    ex_feed_ticks = [t for t in seg_ticks if t not in near_feed_ticks]
    clean_ticks = [t for t in ex_feed_ticks if t % 30 != 2 and t != 10800]
    feed_frame_ids = {f["index"] for f in frames if f["feed"]}
    ex_frames = [frames[i] for i in seg_frame_ids if not any((i + d) in feed_frame_ids for d in (-1, 0, 1))]
    rem2_rows = [data["ticks"][t] for t in seg_ticks if t % 30 == 2]
    tick10800 = None
    if 10800 in data["ticks"] and st <= 10800 < en:
        r = data["ticks"][10800]
        tick10800 = {
            "tick": 10800, "wallMs": V._parse_float(r.get("wall_ms")),
            "scenarioMs": V._parse_float(r.get("m_Scenario")),
            "facilityMs": V._parse_float(r.get("w_FactoryFacility")),
            "powerMs": V._parse_float(r.get("w_FactoryPowerSystem")),
            "event": r.get("event") or "",
            "frame": _frame_info(frames, tick_frame[10800]),
        }
    full_stats = tick_stats(tick_rows)
    ex_stats = tick_stats([data["ticks"][t] for t in ex_feed_ticks])
    clean_stats = tick_stats([data["ticks"][t] for t in clean_ticks])
    frame_full = _summary([f["interval_ms"] for f in seg_frames], 100.0)
    frame_ex = _summary([f["interval_ms"] for f in ex_frames], 100.0)
    spikes_ex = [s for s in spikes if s["tick"] not in near_feed_ticks]
    profile = _spike_profile(spikes, len(tick_rows), en - st)
    profile_ex = _spike_profile(spikes_ex, len(ex_feed_ticks), en - st)
    return {
        "runId": rid, "arm": spec["arm"], "replicate": spec.get("replicate"),
        "segment": seg["name"], "startTick": st, "endTick": en,
        "ticks": len(tick_rows), "expectedTicks": en - st,
        "frameCount": len(seg_frames), "zeroTickFrames": len(idle),
        "zeroTickWallMs": idle_ms, "windowZeroTickFrames": data["zeroTickFrames"],
        "windowZeroTickWallMs": data["zeroTickWallMs"],
        "wallSeconds": wall_sec, "tps": tps,
        "metrics": full_stats,
        "frame": frame_full,
        "frameExFeedNeighbors": frame_ex,
        "feed": {
            "eventCount": len(feed_in_seg),
            "supplyCount": sum(1 for fr in feed_in_seg if fr.get("supplyEnabled") is True),
            "clearOnlyCount": sum(1 for fr in feed_in_seg if fr.get("action") == "clear-only"),
            "provided": sum(V._parse_int(fr.get("provided")) or 0 for fr in feed_in_seg),
            "output": sum(V._parse_int(fr.get("output")) or 0 for fr in feed_in_seg),
            "earlyProvided": sum(V._parse_int(fr.get("earlyProvided")) or 0 for fr in feed_in_seg),
            "delayedProvided": sum(V._parse_int(fr.get("delayedProvided")) or 0 for fr in feed_in_seg),
            "durationMsSum": sum(V._parse_float(fr.get("durationMs")) or 0.0 for fr in feed_in_seg),
        },
        "spikes": spikes,
        "spikeCount": len(spikes),
        "spikeTicks": [s["tick"] for s in spikes],
        "spikeProfile": profile,
        "spikesExFeedNeighbors": spikes_ex,
        "spikesExFeedNeighborsCount": len(spikes_ex),
        "spikeTicksExFeedNeighbors": [s["tick"] for s in spikes_ex],
        "spikeProfileExFeedNeighbors": profile_ex,
        "spikesWithFrameOver100": sum(1 for s in spikes if s["frame"]["intervalMs"] > 100.0),
        "spikesExFeedWithFrameOver100": sum(1 for s in spikes_ex if s["frame"]["intervalMs"] > 100.0),
        "rem2": {
            "count": len(rem2_rows),
            "facility": _metric_stats(rem2_rows, "w_FactoryFacility", 25.0),
            "power": _metric_stats(rem2_rows, "w_FactoryPowerSystem"),
            "wall": _metric_stats(rem2_rows, "wall_ms"),
            "scenario": _metric_stats(rem2_rows, "m_Scenario"),
        },
        "tick10800": tick10800,
        "sensitivity": {
            "full": {"ticks": len(tick_rows), **full_stats, "frame": frame_full},
            "ex_feed_neighbors": {"ticks": len(ex_feed_ticks), **ex_stats, "frame": frame_ex},
            "clean_audit": {"ticks": len(clean_ticks), **clean_stats},
            "feedExcludedTicks": len(seg_ticks) - len(ex_feed_ticks),
            "cleanExcludedExtra": len(ex_feed_ticks) - len(clean_ticks),
        },
    }


def _agg_values(values):
    vals = [v for v in values if isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v)]
    if not vals:
        return {"median": None, "min": None, "max": None, "values": []}
    return {"median": _median(vals), "min": min(vals), "max": max(vals), "values": vals}


METRIC_GETTERS = {
    "facilityP50": lambda p: p["metrics"]["facility"]["p50"],
    "facilityP95": lambda p: p["metrics"]["facility"]["p95"],
    "facilityP99": lambda p: p["metrics"]["facility"]["p99"],
    "facilityMean": lambda p: p["metrics"]["facility"]["mean"],
    "facilityMax": lambda p: p["metrics"]["facility"]["max"],
    "facilityAbove25": lambda p: p["metrics"]["facility"]["aboveCount"],
    "powerP50": lambda p: p["metrics"]["power"]["p50"],
    "powerP95": lambda p: p["metrics"]["power"]["p95"],
    "powerP99": lambda p: p["metrics"]["power"]["p99"],
    "wallP50": lambda p: p["metrics"]["wall"]["p50"],
    "wallP95": lambda p: p["metrics"]["wall"]["p95"],
    "wallP99": lambda p: p["metrics"]["wall"]["p99"],
    "wallMean": lambda p: p["metrics"]["wall"]["mean"],
    "frameP50": lambda p: p["frame"]["p50"],
    "frameP95": lambda p: p["frame"]["p95"],
    "frameP99": lambda p: p["frame"]["p99"],
    "frameMean": lambda p: p["frame"]["mean"],
    "frameAbove100": lambda p: p["frame"]["aboveCount"],
    "frameOver100Fraction": lambda p: p["frame"]["aboveFraction"],
    "tps": lambda p: p["tps"],
    "spikeCount": lambda p: p["spikeCount"],
    "spikeFrequencyPer1000Ticks": lambda p: p["spikeProfile"]["frequencyPer1000Ticks"],
    "peakHeightMeanMs": lambda p: p["spikeProfile"]["peakHeightMeanMs"],
    "peakHeightMaxMs": lambda p: p["spikeProfile"]["peakHeightMaxMs"],
    "exFeedFacilityP50": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p50"],
    "exFeedFacilityP95": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p95"],
    "exFeedFacilityP99": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p99"],
    "exFeedFacilityMean": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["mean"],
    "exFeedFacilityAbove25": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["aboveCount"],
    "exFeedFrameOver100Fraction": lambda p: p["sensitivity"]["ex_feed_neighbors"]["frame"]["aboveFraction"],
    "cleanFacilityP50": lambda p: p["sensitivity"]["clean_audit"]["facility"]["p50"],
    "cleanFacilityP95": lambda p: p["sensitivity"]["clean_audit"]["facility"]["p95"],
    "cleanFacilityP99": lambda p: p["sensitivity"]["clean_audit"]["facility"]["p99"],
    "cleanFacilityAbove25": lambda p: p["sensitivity"]["clean_audit"]["facility"]["aboveCount"],
}


def _agg_processes(procs):
    out = {}
    for k, fn in METRIC_GETTERS.items():
        vals = []
        for p in procs:
            try:
                v = fn(p)
            except Exception:
                v = None
            if isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v):
                vals.append(v)
        out[k] = _agg_values(vals)
    return out


def _paired(procs_s, procs_d):
    s_by = {p["replicate"]: p for p in procs_s}
    d_by = {p["replicate"]: p for p in procs_d}
    pairs = []
    for rep in sorted(set(s_by) & set(d_by)):
        delta = {}
        for k, fn in METRIC_GETTERS.items():
            try:
                vs, vd = fn(s_by[rep]), fn(d_by[rep])
            except Exception:
                vs = vd = None
            delta[k] = (vd - vs) if isinstance(vs, (int, float)) and isinstance(vd, (int, float)) and math.isfinite(vs) and math.isfinite(vd) else None
        pairs.append({"replicate": rep, "deltaDminusS": delta})
    med = {k: _median([p["deltaDminusS"][k] for p in pairs if p["deltaDminusS"][k] is not None]) for k in METRIC_GETTERS}
    return pairs, med


def _validate_phase_m2(exp, arm, rep, feed, m2_state, errors, rid):
    """Prove the split intervention at M2: split state, stable progress histograms,
    arm-internal phase progression and endpoint WIP timeSum progression."""
    start_err = len(errors)
    out = {"arm": arm, "allowedAbsoluteDifference": "S vs D absolute phase is not compared",
           "split": None, "stable": [], "wip": None, "notes": [
               "M2 progress histograms are 10 buckets of a.time/timeSpend from active controlled smelters.",
               "S must be in-phase between early/delayed groups; D delayed group must be inactive at 12830 and trail early by about 30 ticks (half of the 60-tick cycle) during the stable segment.",
               "Consecutive stable records are 160 ticks apart, so each group's phase must advance by 160 mod 60 = 40 ticks, allowing bucket and wrap tolerance.",
           ]}
    if not isinstance(feed, dict) or not isinstance(feed.get("phaseData"), dict):
        errors.append(f"{rid}: missing M2 phaseData")
        out["valid"] = False
        return out
    counts = feed.get("groupCounts") or {}
    ea, da = V._strict_int(counts.get("early")), V._strict_int(counts.get("delayed"))
    if ea is None or da is None or ea <= 0 or da <= 0:
        errors.append(f"{rid}: missing/invalid split group counts for phase validation")
        out["valid"] = False
        return out
    pd = feed["phaseData"]
    split = pd.get("split")
    if not isinstance(split, dict):
        errors.append(f"{rid}: M2 split histogram record missing")
    else:
        eh, dh = split.get("early"), split.get("delayed")
        eact, dact = V._strict_int(split.get("earlyActive")), V._strict_int(split.get("delayedActive"))
        eph = _hist_phase_ticks(eh, eact, f"{rid} split tick 12830", "earlyProgressHistogram", errors)
        dph = _hist_phase_ticks(dh, dact, f"{rid} split tick 12830", "delayedProgressHistogram", errors)
        if eact != ea or (arm == "S" and dact != da) or (arm == "D" and dact != 0):
            errors.append(f"{rid}: split tick active counts ({eact}/{dact}) do not match arm {arm} phase scenario")
        if arm == "D":
            if dh != [0] * 10:
                errors.append(f"{rid}: D split delayed group histogram must be empty")
        elif arm == "S":
            if eph is None or dph is None or _circ_dist(eph, dph, CYCLE_TICKS) > PHASE_TOLERANCE_TICKS:
                errors.append(f"{rid}: S split groups are not in phase (early={eph}, delayed={dph})")
        out["split"] = {"earlyHistogram": eh, "delayedHistogram": dh,
                        "earlyActive": eact, "delayedActive": dact,
                        "earlyPhaseTicks": eph, "delayedPhaseTicks": dph,
                        "phaseDistanceTicks": (_circ_dist(eph, dph, CYCLE_TICKS) if eph is not None and dph is not None else None)}
    stable_rows = pd.get("stable")
    segs = exp["_seg_by_name"]
    st, en = segs["recovered"]["startTick"], segs["recovered"]["endTick"]
    expected_ticks = list(range(st, en + 1, FEED_INTERVAL))
    if not isinstance(stable_rows, list) or [V._parse_int(r.get("tick")) for r in stable_rows] != expected_ticks:
        errors.append(f"{rid}: M2 stable histogram records { [r.get('tick') for r in stable_rows] if isinstance(stable_rows, list) else None } != expected {expected_ticks}")
        stable_rows = stable_rows if isinstance(stable_rows, list) else []
    phases = {"early": [], "delayed": []}
    for row in stable_rows:
        tick = V._parse_int(row.get("tick"))
        eact, dact = V._strict_int(row.get("earlyActive")), V._strict_int(row.get("delayedActive"))
        if eact != ea or dact != da:
            errors.append(f"{rid}: M2 stable histogram tick {tick} group active ({eact}/{dact}) != full group counts ({ea}/{da})")
        eh, dh = row.get("early"), row.get("delayed")
        eph = _hist_phase_ticks(eh, eact, f"{rid} stable tick {tick}", "earlyProgressHistogram", errors)
        dph = _hist_phase_ticks(dh, dact, f"{rid} stable tick {tick}", "delayedProgressHistogram", errors)
        if eph is not None:
            phases["early"].append(eph)
        if dph is not None:
            phases["delayed"].append(dph)
        delta = ((dph - eph) % CYCLE_TICKS) if eph is not None and dph is not None else None
        if arm == "S":
            if eph is None or dph is None or _circ_dist(eph, dph, CYCLE_TICKS) > PHASE_TOLERANCE_TICKS:
                errors.append(f"{rid}: S stable tick {tick} groups not in phase (early={eph}, delayed={dph})")
        else:
            if delta is None or abs(delta - 30.0) > PHASE_TOLERANCE_TICKS:
                errors.append(f"{rid}: D stable tick {tick} delayed-early phase offset {delta} != about 30 ticks (tolerance {PHASE_TOLERANCE_TICKS})")
        out["stable"].append({"tick": tick, "earlyPhaseTicks": eph, "delayedPhaseTicks": dph,
                              "offsetDelayedMinusEarlyTicks": delta})
    expected_shift = FEED_INTERVAL % CYCLE_TICKS
    for g in ("early", "delayed"):
        shifts = []
        vals = phases[g]
        for a, b in zip(vals, vals[1:]):
            shift = (b - a) % CYCLE_TICKS
            dist = _circ_dist(shift, expected_shift, CYCLE_TICKS)
            shifts.append({"shiftTicks": shift, "distanceToExpected": dist})
            if dist > PHASE_SHIFT_TOLERANCE_TICKS:
                errors.append(f"{rid}: {g} stable phase shift {shift} != expected {expected_shift} ticks between 160-tick records (tolerance {PHASE_SHIFT_TOLERANCE_TICKS})")
        out[f"{g}PhaseShifts"] = shifts
    # Endpoint WIP timeSum consistency with histogram bounds and exact interval progression.
    aggs = {}
    if isinstance(m2_state, dict):
        for row in m2_state.get("aggregates") or []:
            if isinstance(row, dict) and V._parse_int(row.get("tick")) is not None:
                aggs[V._parse_int(row.get("tick"))] = row
    wip_rows = []
    total_active = ea + da
    time_tol = max(1, TIME_SUM_TOLERANCE_FACTOR * total_active)
    for tick in expected_ticks:
        agg = aggs.get(tick)
        if agg is None:
            errors.append(f"{rid}: M2 stable checkpoint missing for WIP tick {tick}")
            continue
        time_sum = V._strict_int(agg.get("timeSum"))
        if time_sum is None:
            errors.append(f"{rid}: M2 stable checkpoint tick {tick} missing timeSum")
            continue
        row = next((r for r in stable_rows if V._parse_int(r.get("tick")) == tick), None)
        bound_row = {"tick": tick, "timeSum": time_sum}
        if isinstance(row, dict):
            lower = 0.0
            upper = 0.0
            for g, cnt in (("early", ea), ("delayed", da)):
                h = row.get(g)
                if isinstance(h, list) and len(h) == 10 and sum(h) == cnt:
                    for k, c in enumerate(h):
                        lower += c * (k * TIME_SPENT_UNITS / 10.0)
                        upper += c * (min(10, k + 1) * TIME_SPENT_UNITS / 10.0)
                else:
                    lower = None
                    break
            if lower is not None:
                bound_row["histogramLower"] = lower
                bound_row["histogramUpper"] = upper
                if time_sum < lower - time_tol or time_sum > upper + time_tol:
                    errors.append(f"{rid}: WIP timeSum {time_sum} at tick {tick} outside histogram-derived WIP range [{lower}, {upper}] tolerance {time_tol}")
                    bound_row["withinHistogramRange"] = False
                else:
                    bound_row["withinHistogramRange"] = True
        wip_rows.append(bound_row)
    for prev, cur in zip(wip_rows, wip_rows[1:]):
        ap, ac = aggs.get(prev["tick"]), aggs.get(cur["tick"])
        cp, cc = V._strict_int(ap.get("cycles")), V._strict_int(ac.get("cycles"))
        if cp is None or cc is None:
            errors.append(f"{rid}: missing checkpoint cycles for WIP progression {prev['tick']}->{cur['tick']}")
            continue
        delta_cycles = cc - cp
        expected_delta = total_active * FEED_INTERVAL * TIME_STEP_UNITS - delta_cycles * TIME_SPENT_UNITS
        actual_delta = cur["timeSum"] - prev["timeSum"]
        diff = actual_delta - expected_delta
        if abs(diff) > time_tol:
            errors.append(f"{rid}: WIP timeSum progression {prev['tick']}->{cur['tick']} actual delta {actual_delta} != expected {expected_delta} (difference {diff}, tolerance {time_tol})")
        prev["nextTimeSumDelta"] = actual_delta
        prev["expectedNextTimeSumDelta"] = expected_delta
        prev["nextTimeSumDiff"] = diff
    closure = None
    if wip_rows and all(V._parse_int(r["tick"]) in aggs for r in (wip_rows[0], wip_rows[-1])):
        a0, a1 = aggs.get(wip_rows[0]["tick"]), aggs.get(wip_rows[-1]["tick"])
        c0, c1 = V._strict_int(a0.get("cycles")), V._strict_int(a1.get("cycles"))
        if c0 is not None and c1 is not None:
            exp_closure = total_active * (en - st) * TIME_STEP_UNITS - (c1 - c0) * TIME_SPENT_UNITS
            actual_closure = wip_rows[-1]["timeSum"] - wip_rows[0]["timeSum"]
            closure = {"startTick": st, "endTick": en, "actualDelta": actual_closure,
                       "expectedDelta": exp_closure, "difference": actual_closure - exp_closure,
                       "tolerance": time_tol * 6}
            if abs(actual_closure - exp_closure) > time_tol * 6:
                errors.append(f"{rid}: WIP endpoint timeSum closure {actual_closure} != expected {exp_closure} (difference {actual_closure - exp_closure})")
    out["wip"] = {"rows": wip_rows, "closure": closure,
                  "rule": "timeSum is continuous phase progress; absolute phase may differ between S and D, but within-arm histogram phase shift and checkpoint timeSum progression must close."}
    out["valid"] = len(errors) == start_err
    return out


def _validate_m2_arm_material(arm, entry, exp, errors):
    start_err = len(errors)
    rid = (entry or {}).get("runId")
    out = {"runId": rid, "qualified": False, "summary": None, "errors": []}
    if not isinstance(entry, dict) or entry.get("state") is None or entry.get("feed") is None:
        errors.append(f"{rid}: M2 arm {arm} missing state/feed for material validation")
        out["errors"] = list(errors[start_err:])
        return out
    state = entry["state"]
    feed = entry["feed"]
    stable = state.get("stable") if isinstance(state, dict) else None
    fstable = feed.get("stable") if isinstance(feed, dict) else None
    if not isinstance(stable, dict):
        errors.append(f"{rid}: M2 arm {arm} missing state.stable")
    if not isinstance(fstable, dict):
        errors.append(f"{rid}: M2 arm {arm} missing feed.stable")
    if not isinstance(stable, dict) or not isinstance(fstable, dict):
        out["errors"] = list(errors[start_err:])
        return out
    if fstable.get("strictOk") is not True:
        errors.append(f"{rid}: M2 arm {arm} feed.stable strictOk is not true")
    svc = V._strict_int(feed.get("services"))
    if svc != EXPECTED_SERVICED:
        errors.append(f"{rid}: M2 arm {arm} serviced {svc} != expected {EXPECTED_SERVICED}")
    gc = feed.get("groupCounts")
    if not isinstance(gc, dict):
        errors.append(f"{rid}: M2 arm {arm} missing groupCounts")
        gc = {}
    ea = V._strict_int(gc.get("early"))
    da = V._strict_int(gc.get("delayed"))
    if ea is None or da is None or ea <= 0 or da <= 0:
        errors.append(f"{rid}: M2 arm {arm} empty/missing split group counts {gc!r}")
    elif svc is not None and ea + da != svc:
        errors.append(f"{rid}: M2 arm {arm} group counts {ea}+{da} != serviced {svc}")
    expected_total = (STABLE_TICKS // CYCLE_TICKS) * svc if svc else None
    if expected_total is not None and expected_total != EXPECTED_TOTAL_CYCLES:
        errors.append(f"{rid}: M2 arm {arm} expected total cycles {expected_total} != {EXPECTED_TOTAL_CYCLES}")
    summary = {"runId": rid, "arm": arm, "serviced": svc, "groupCounts": {"early": ea, "delayed": da},
               "expectedGroupCycles": ({"early": 16 * ea, "delayed": 16 * da} if ea is not None and da is not None else None),
               "expectedTotalCycles": EXPECTED_TOTAL_CYCLES, "state": {}, "feed": {}}
    # Required state.stable fields present and strict.
    state_int_fields = ("cyclesDelta", "providedSum", "clearedOutputSum", "servedStart", "servedEnd",
                        "producedStart", "producedEnd", "activeStart", "activeEnd", "timeSumStart",
                        "timeSumEnd", "timeSumDelta")
    for key in state_int_fields:
        v = _strict_nonneg_int(stable, key, f"{rid}: M2 arm {arm} state.stable", errors) if key not in ("timeSumDelta",) else None
        if key == "timeSumDelta":
            if key not in stable or stable.get(key) is None or V._strict_int(stable.get(key)) is None:
                errors.append(f"{rid}: M2 arm {arm} state.stable missing {key}")
                v = None
            else:
                v = V._strict_int(stable.get(key))
        summary["state"][key] = v
    for key in ("inventoryStart", "inventoryEnd", "inventoryDelta"):
        inv = stable.get(key)
        if not isinstance(inv, dict) or any(field not in inv for field in INVENTORY_FIELDS):
            errors.append(f"{rid}: M2 arm {arm} state.stable missing/invalid {key} inventory map")
        elif any(not isinstance(inv.get(field), dict) for field in INVENTORY_FIELDS):
            errors.append(f"{rid}: M2 arm {arm} state.stable {key} inventory submap invalid")
        summary["state"][key] = inv
    # Inventory delta consistency and numeric values.
    inv_s, inv_e, inv_d = stable.get("inventoryStart"), stable.get("inventoryEnd"), stable.get("inventoryDelta")
    if isinstance(inv_s, dict) and isinstance(inv_e, dict) and isinstance(inv_d, dict):
        for field in INVENTORY_FIELDS:
            a0 = inv_s.get(field) if isinstance(inv_s.get(field), dict) else None
            a1 = inv_e.get(field) if isinstance(inv_e.get(field), dict) else None
            ad = inv_d.get(field) if isinstance(inv_d.get(field), dict) else None
            if a0 is None or a1 is None or ad is None:
                continue
            for item in sorted(set(a0) | set(a1) | set(ad)):
                v0, v1, vd = V._strict_int(a0.get(item, 0)), V._strict_int(a1.get(item, 0)), V._strict_int(ad.get(item, 0))
                if None in (v0, v1, vd):
                    errors.append(f"{rid}: M2 arm {arm} invalid inventory count for {field} item {item}")
                elif v1 - v0 != vd:
                    errors.append(f"{rid}: M2 arm {arm} inventory delta mismatch {field} item {item}: {v1}-{v0} != {vd}")
    # Required feed.stable fields and per-group expected work.
    f_int = {}
    for key in ("groupCycleDelta", "providedSum", "outputSum"):
        val = fstable.get(key)
        if not isinstance(val, dict):
            errors.append(f"{rid}: M2 arm {arm} feed.stable missing {key}")
            f_int[key] = {"early": None, "delayed": None, "total": None}
            continue
        e = V._strict_int(val.get("early"))
        d = V._strict_int(val.get("delayed"))
        t = V._strict_int(val.get("total")) if "total" in val else None
        if e is None or d is None or t is None:
            errors.append(f"{rid}: M2 arm {arm} feed.stable {key} missing group/total values {val!r}")
        elif e + d != t:
            errors.append(f"{rid}: M2 arm {arm} feed.stable {key} total {t} != groups {e}+{d}")
        f_int[key] = {"early": e, "delayed": d, "total": t}
    for key in ("groupSnapshots", "perEvent", "eventTicks"):
        if fstable.get(key) is None:
            errors.append(f"{rid}: M2 arm {arm} feed.stable missing {key}")
    if ea is not None and da is not None:
        for g, cnt in (("early", ea), ("delayed", da)):
            exp_c = 16 * cnt
            if f_int["groupCycleDelta"].get(g) != exp_c:
                errors.append(f"{rid}: M2 arm {arm} group {g} cycle delta {f_int['groupCycleDelta'].get(g)} != expected 16*{cnt}={exp_c} (difference {(f_int['groupCycleDelta'].get(g) or 0) - exp_c})")
            if f_int["providedSum"].get(g) != exp_c:
                errors.append(f"{rid}: M2 arm {arm} group {g} provided sum {f_int['providedSum'].get(g)} != expected {exp_c} (difference {(f_int['providedSum'].get(g) or 0) - exp_c})")
            if f_int["outputSum"].get(g) != exp_c:
                errors.append(f"{rid}: M2 arm {arm} group {g} cleared sum {f_int['outputSum'].get(g)} != expected {exp_c} (difference {(f_int['outputSum'].get(g) or 0) - exp_c})")
        if svc is not None:
            for key in ("groupCycleDelta", "providedSum", "outputSum"):
                if f_int[key].get("early") is not None and f_int[key].get("delayed") is not None:
                    if f_int[key]["early"] + f_int[key]["delayed"] != EXPECTED_TOTAL_CYCLES:
                        errors.append(f"{rid}: M2 arm {arm} {key} group sum {f_int[key]['early'] + f_int[key]['delayed']} != {EXPECTED_TOTAL_CYCLES}")
    for key, exp_val in (("cyclesDelta", EXPECTED_TOTAL_CYCLES),
                         ("providedSum", EXPECTED_TOTAL_CYCLES),
                         ("clearedOutputSum", EXPECTED_TOTAL_CYCLES)):
        if summary["state"].get(key) != exp_val:
            errors.append(f"{rid}: M2 arm {arm} state.stable {key} {summary['state'].get(key)} != {exp_val} (difference {(summary['state'].get(key) or 0) - exp_val})")
    if svc is not None:
        for key, exp_val in (("servedStart", 8 * svc), ("servedEnd", 8 * svc),
                             ("producedStart", 0), ("producedEnd", 0),
                             ("activeStart", svc), ("activeEnd", svc)):
            if summary["state"].get(key) != exp_val:
                errors.append(f"{rid}: M2 arm {arm} state.stable {key} {summary['state'].get(key)} != {exp_val} (full-speed/no-shortage/no-blockage precondition failed)")
    snap = fstable.get("groupSnapshots")
    if isinstance(snap, dict):
        for pos in ("start", "end"):
            if not isinstance(snap.get(pos), dict):
                errors.append(f"{rid}: M2 arm {arm} feed.stable groupSnapshots.{pos} missing")
                continue
            for g, cnt in (("early", ea), ("delayed", da)):
                gs = snap[pos].get(g)
                if not isinstance(gs, dict):
                    errors.append(f"{rid}: M2 arm {arm} feed.stable groupSnapshots.{pos}.{g} missing")
                    continue
                for key in ("Active", "Served", "ProducedStock", "NeedsStock", "Cycles", "Provided", "Output"):
                    if key not in gs or gs.get(key) is None:
                        errors.append(f"{rid}: M2 arm {arm} feed.stable groupSnapshots.{pos}.{g} missing {key}")
                if cnt is not None and V._strict_int(gs.get("Active")) != cnt:
                    errors.append(f"{rid}: M2 arm {arm} feed.stable groupSnapshots.{pos}.{g} Active {gs.get('Active')} != {cnt}")
                if cnt is not None and V._strict_int(gs.get("Served")) is not None and not (0 < V._strict_int(gs.get("Served")) <= 8 * cnt):
                    errors.append(f"{rid}: M2 arm {arm} feed.stable groupSnapshots.{pos}.{g} Served {gs.get('Served')} out of range")
                if cnt is not None and V._strict_int(gs.get("ProducedStock")) is None:
                    errors.append(f"{rid}: M2 arm {arm} feed.stable groupSnapshots.{pos}.{g} ProducedStock missing")
    # Cross-check state group sums against full factory delta and endpoint snapshots.
    if summary["groupCounts"]["early"] is not None and summary["groupCounts"]["delayed"] is not None:
        gsum = None
        if f_int["groupCycleDelta"].get("early") is not None and f_int["groupCycleDelta"].get("delayed") is not None:
            gsum = f_int["groupCycleDelta"]["early"] + f_int["groupCycleDelta"]["delayed"]
        if summary["state"].get("cyclesDelta") is not None and gsum is not None and summary["state"]["cyclesDelta"] != gsum:
            errors.append(f"{rid}: M2 arm {arm} state cyclesDelta {summary['state']['cyclesDelta']} != group cycle sum {gsum}")
    summary["feed"] = f_int
    summary["groupSnapshots"] = snap
    summary["perEvent"] = fstable.get("perEvent")
    out["summary"] = summary
    out["qualified"] = len(errors) == start_err
    out["errors"] = list(errors[start_err:])
    return out


def _lookup_path(entry, path):
    cur = entry.get(path[0])
    for key in path[1:]:
        if not isinstance(cur, dict) or key not in cur or cur[key] is None:
            return False, None
        cur = cur[key]
    return True, cur


def _stable_equivalence(m2_full, errors):
    if "S" not in m2_full or "D" not in m2_full:
        errors.append("M2 stable comparison requires both S and D")
        return {"equal": False, "groupEqual": False, "arms": {}, "differences": {}, "missing": ["arm"]}
    arms = {}
    for arm in ARMS:
        entry = m2_full.get(arm)
        arms[arm] = _validate_m2_arm_material(arm, entry, None, errors)
    paths = [
        ("state", "stable", "cyclesDelta"), ("state", "stable", "providedSum"),
        ("state", "stable", "clearedOutputSum"), ("state", "stable", "servedStart"),
        ("state", "stable", "servedEnd"), ("state", "stable", "producedStart"),
        ("state", "stable", "producedEnd"), ("state", "stable", "activeStart"),
        ("state", "stable", "activeEnd"), ("state", "stable", "inventoryStart"),
        ("state", "stable", "inventoryEnd"), ("state", "stable", "inventoryDelta"),
        ("feed", "groupCounts"), ("feed", "stable", "groupCycleDelta"),
        ("feed", "stable", "providedSum"), ("feed", "stable", "outputSum"),
        ("feed", "stable", "postEventInventory"),
    ]
    diffs = {}
    missing = []
    for path in paths:
        ok_s, vs = _lookup_path(m2_full.get("S") or {}, path)
        ok_d, vd = _lookup_path(m2_full.get("D") or {}, path)
        name = ".".join(path)
        if not ok_s or not ok_d:
            missing.append(name)
            errors.append(f"stable group comparison missing field {name} (S present={ok_s}, D present={ok_d}); missing values are never treated as equal")
            continue
        if vs != vd:
            diffs[name] = {"S": vs, "D": vd}
            errors.append(f"stable material/group inequality S vs D on {name}: S={vs!r} D={vd!r}")
    qualified = all(arms[a].get("qualified") for a in ARMS)
    group_paths = [p for p in paths if p[0] == "feed"]
    group_diffs = {k: v for k, v in diffs.items() if k.startswith("feed.")}
    group_missing = [m for m in missing if m.startswith("feed.")]
    equal = bool(qualified and not diffs and not missing)
    group_equal = bool(qualified and not group_diffs and not group_missing)
    result = {
        "equal": equal,
        "groupEqual": group_equal,
        "arms": arms,
        "differences": diffs,
        "missing": missing,
        "qualifiedArms": {a: bool(arms[a].get("qualified")) for a in ARMS},
        "explanation": ("Material quantities and split-group cycle/provided/cleared/inventory quantities are individually valid per arm and equal over the same full stable 960-tick window."
                        if equal else
                        "Material quantities are invalid or unequal between S and D over the stable 960-tick window; quantity/phase-boundary differences are reported and no speed-up conclusion is allowed."),
        "wipTimeSumDelta": {
            "S": (((m2_full.get("S") or {}).get("state") or {}).get("stable") or {}).get("timeSumDelta"),
            "D": (((m2_full.get("D") or {}).get("state") or {}).get("stable") or {}).get("timeSumDelta"),
            "note": "Internal time-sum is checked per arm by histogram bounds and interval progression; S/D absolute phase need not match.",
        },
    }
    return result


def _verify_m1_against_m2(exp, rid, arm, feed, m2_full_entry, errors):
    """Per-process M1 equivalence check against the qualified same-arm M2 reference."""
    start_err = len(errors)

    def bad(msg):
        errors.append(f"{rid}: M1 material mismatch arm {arm} {msg}")

    if not isinstance(m2_full_entry, dict):
        bad("missing qualified M2 reference entry; process excluded from formal pairing/peak conclusions")
        return False
    if not m2_full_entry.get("valid") or not isinstance(m2_full_entry.get("state"), dict) or not isinstance(m2_full_entry.get("feed"), dict):
        bad("same-arm M2 run is invalid; process excluded from formal pairing/peak conclusions")
        return False
    # M2 arm qualification is computed before this call and stored on the entry.
    if m2_full_entry.get("materialQualified") is not True:
        bad("same-arm M2 material qualification failed; process excluded from formal pairing/peak conclusions")
        return False
    if not isinstance(feed, dict) or not isinstance(feed.get("stable"), dict):
        bad("missing feed.stable; process excluded")
        return False
    f = feed["stable"]
    m2f = ((m2_full_entry.get("feed") or {}).get("stable") or {})
    if f.get("strictOk") is not True:
        bad("strict feed/group fields incomplete or invalid; process excluded")
    gc = feed.get("groupCounts") or {}
    ea, da = V._strict_int(gc.get("early")), V._strict_int(gc.get("delayed"))
    if ea is None or da is None or ea <= 0 or da <= 0:
        bad("missing/empty split group counts; process excluded")
        return False
    def compare(metric, group, actual, expected, m2v):
        if actual is None:
            bad(f"group {group} {metric} missing; process excluded")
            return
        if expected is not None and actual != expected:
            bad(f"group {group} {metric}: actual {actual}, expected {expected}, difference {actual - expected} (shortfall {expected - actual})")
        if m2v is not None and actual != m2v:
            bad(f"group {group} {metric}: actual {actual} vs qualified M2 {m2v}, difference {actual - m2v}")
    gdelta = f.get("groupCycleDelta") if isinstance(f.get("groupCycleDelta"), dict) else {}
    prov = f.get("providedSum") if isinstance(f.get("providedSum"), dict) else {}
    outsum = f.get("outputSum") if isinstance(f.get("outputSum"), dict) else {}
    m2_gdelta = m2f.get("groupCycleDelta") if isinstance(m2f.get("groupCycleDelta"), dict) else {}
    m2_prov = m2f.get("providedSum") if isinstance(m2f.get("providedSum"), dict) else {}
    m2_out = m2f.get("outputSum") if isinstance(m2f.get("outputSum"), dict) else {}
    for g, cnt in (("early", ea), ("delayed", da)):
        exp_c = 16 * cnt
        compare("cycle delta", g, V._strict_int(gdelta.get(g)), exp_c, V._strict_int(m2_gdelta.get(g)))
        compare("provided sum", g, V._strict_int(prov.get(g)), exp_c, V._strict_int(m2_prov.get(g)))
        compare("cleared output sum", g, V._strict_int(outsum.get(g)), exp_c, V._strict_int(m2_out.get(g)))
    if V._strict_int(prov.get("total")) is None or V._strict_int(outsum.get("total")) is None:
        bad("provided/output total missing")
    else:
        compare("provided total", "all", V._strict_int(prov.get("total")), EXPECTED_TOTAL_CYCLES, V._strict_int(m2_prov.get("total")))
        compare("cleared output total", "all", V._strict_int(outsum.get("total")), EXPECTED_TOTAL_CYCLES, V._strict_int(m2_out.get("total")))
    # Per-event conservation and same-arm M2 equality (strict, no missing defaults).
    pe = f.get("perEvent")
    m2pe = m2f.get("perEvent")
    if not isinstance(pe, list) or not isinstance(m2pe, list):
        bad("per-event material list missing; process excluded")
    else:
        if [r.get("tick") for r in pe] != [r.get("tick") for r in m2pe]:
            bad(f"per-event ticks {[r.get('tick') for r in pe]} != qualified M2 {[r.get('tick') for r in m2pe]}")
        m2_by_tick = {r.get("tick"): r for r in m2pe if isinstance(r, dict)}
        for row in pe:
            tick = row.get("tick") if isinstance(row, dict) else None
            if not isinstance(row, dict):
                bad(f"invalid per-event row {row!r}")
                continue
            m2row = m2_by_tick.get(tick)
            for g, cnt in (("early", ea), ("delayed", da)):
                rg, mg = row.get(g), (m2row or {}).get(g, {}) if isinstance(m2row, dict) else {}
                if not isinstance(rg, dict) or not isinstance(mg, dict):
                    bad(f"tick {tick} group {g} per-event material missing")
                    continue
                for key in ("Provided", "Output", "Served", "ProducedStock", "Active"):
                    av = V._strict_int(rg.get(key))
                    mv = V._strict_int(mg.get(key))
                    if av is None:
                        bad(f"tick {tick} group {g} {key} missing")
                    elif mv is None:
                        bad(f"tick {tick} group {g} {key} qualified M2 value missing")
                    elif av != mv:
                        bad(f"tick {tick} group {g} {key}: actual {av} vs qualified M2 {mv}, difference {av - mv}")
                if V._strict_int(rg.get("Active")) != cnt:
                    bad(f"tick {tick} group {g} active {rg.get('Active')} != full group count {cnt}")
    # Endpoint group snapshots must exist and match same-arm M2.
    snap = f.get("groupSnapshots")
    m2snap = m2f.get("groupSnapshots")
    if not isinstance(snap, dict) or not isinstance(m2snap, dict):
        bad("endpoint group snapshots missing")
    else:
        for pos in ("start", "end"):
            for g in ("early", "delayed"):
                gs = (snap.get(pos) or {}).get(g) if isinstance(snap.get(pos), dict) else None
                ms = (m2snap.get(pos) or {}).get(g) if isinstance(m2snap.get(pos), dict) else None
                if not isinstance(gs, dict) or not isinstance(ms, dict):
                    bad(f"endpoint group snapshot missing {pos}.{g}")
                    continue
                for key in ("Active", "Served", "ProducedStock", "NeedsStock", "Cycles", "Provided", "Output"):
                    av, mv = V._strict_int(gs.get(key)), V._strict_int(ms.get(key))
                    if av is None:
                        bad(f"endpoint {pos} group {g} {key} missing")
                    elif mv is None:
                        bad(f"endpoint {pos} group {g} {key} qualified M2 value missing")
                    elif av != mv:
                        bad(f"endpoint {pos} group {g} {key}: actual {av} vs qualified M2 {mv}, difference {av - mv}")
    if f.get("eventCount") != m2f.get("eventCount"):
        bad(f"eventCount {f.get('eventCount')} != qualified M2 {m2f.get('eventCount')}")
    return len(errors) == start_err


def _boundary_alignment(exp, errors):
    segs = exp["_seg_by_name"]
    rec = segs.get("recovered") or {}
    st, en = V._parse_int(rec.get("startTick")), V._parse_int(rec.get("endTick"))
    if st is None or en is None or en <= st:
        errors.append("boundary alignment requires valid recovered segment")
        return {"valid": False}
    m1_ticks = list(range(st, en))
    m1_events = [t for t in m1_ticks if t % FEED_INTERVAL == FEED_REMAINDER]
    m2_events = [t for t in range(st + 1, en + 1) if t % FEED_INTERVAL == FEED_REMAINDER]
    length = en - st
    valid = (length == STABLE_TICKS and len(m1_ticks) == STABLE_TICKS and len(m1_events) == len(m2_events) == length // FEED_INTERVAL
             and all(b - a == FEED_INTERVAL for a, b in zip(m1_events, m2_events))
             and length % SCHEDULE_PERIOD_TICKS == 0 and length % CYCLE_TICKS == 0)
    if not valid:
        errors.append(f"stable boundary alignment invalid: length={length}, m1Events={m1_events}, m2Events={m2_events}")
    return {
        "valid": valid,
        "m1TimingWindow": f"[{st},{en}) logic ticks {st}..{en-1} recorded before postfix feed/checkpoint events; {len(m1_ticks)} ticks",
        "m2MaterialWindow": f"post-event snapshots at ticks {st} and {en}: cycle delta covers logic ticks {st+1}..{en}; {length} ticks",
        "sameLengthTicks": length,
        "schedulePeriodTicks": SCHEDULE_PERIOD_TICKS,
        "schedulePeriods": length / float(SCHEDULE_PERIOD_TICKS),
        "cycleTicks": CYCLE_TICKS,
        "cyclesPerAssembler": length // CYCLE_TICKS,
        "m1FeedEvents": m1_events,
        "m2FeedEvents": m2_events,
        "feedEventAlignment": "M2 events are the same cadence phase rotated by one 160-tick interval; both windows contain 6 feed/clear events and exactly two 480-tick schedule periods / 16 full 60-tick cycles.",
        "equivalence": ("Both windows are 960 ticks = 2 schedule periods = 16 complete 60-tick cycles. Under verified steady periodic operation and full-speed/no-shortage/no-blockage invariants, the one-tick rotation between pre-event timing rows and post-event material checkpoints has the same phase multiset; no tick is omitted." if valid else "invalid"),
    }


def _peak_comparison(recovered_arm, intervention_established):
    prof = {}
    for arm in ARMS:
        procs = (recovered_arm.get(arm) or {}).get("processes") or []
        rows = [p["spikeProfile"] for p in procs]
        ex_rows = [p.get("spikeProfileExFeedNeighbors") for p in procs if p.get("spikeProfileExFeedNeighbors")]
        def med(vals):
            vals = [v for v in vals if isinstance(v, (int, float))]
            return _median(vals) if vals else None
        prof[arm] = {
            "splitDetectedPerProcess": [r["splitInto30TickPeaks"] for r in rows],
            "splitDetectedProcessCount": sum(1 for r in rows if r["splitInto30TickPeaks"]),
            "processCount": len(rows),
            "spikeCountMedian": med([r["spikeCount"] for r in rows]),
            "frequencyPer1000TicksMedian": med([r["frequencyPer1000Ticks"] for r in rows]),
            "peakHeightMeanMsMedian": med([r["peakHeightMeanMs"] for r in rows]),
            "peakHeightMaxMsMedian": med([r["peakHeightMaxMs"] for r in rows]),
            "near30IntervalsTotal": sum(r["near30IntervalCount"] for r in rows),
            "near60IntervalsTotal": sum(r["near60IntervalCount"] for r in rows),
            "interPeakIntervals": [r["interPeakIntervalsTicks"] for r in rows],
            "exFeedSplitDetectedPerProcess": [r["splitInto30TickPeaks"] for r in ex_rows],
            "exFeedSpikeCounts": [r["spikeCount"] for r in ex_rows],
            "exFeedNear30IntervalsTotal": sum(r["near30IntervalCount"] for r in ex_rows),
        }
    d_split = prof["D"]["splitDetectedProcessCount"]
    s_split = prof["S"]["splitDetectedProcessCount"]
    count = prof["D"]["processCount"]
    if not intervention_established:
        verdict = "INTERVENTION_NOT_ESTABLISHED"
        intervention_status = "INTERVENTION_NOT_ESTABLISHED"
    elif count and d_split >= max(1, math.ceil(0.5 * count)) and d_split > s_split:
        verdict = "INTERVENTION_ESTABLISHED_PEAK_SPLIT_OBSERVED"
        intervention_status = "INTERVENTION_ESTABLISHED_PEAK_SPLIT_OBSERVED"
    elif count and s_split >= max(1, math.ceil(0.5 * count)):
        verdict = "INTERVENTION_ESTABLISHED_UNEXPECTED_S_SPLIT"
        intervention_status = "INTERVENTION_ESTABLISHED_UNEXPECTED_S_SPLIT"
    else:
        verdict = "INTERVENTION_ESTABLISHED_NO_PEAK_SPLIT_OBSERVED"
        intervention_status = "INTERVENTION_ESTABLISHED_NO_PEAK_SPLIT_OBSERVED"
    return {
        "arms": prof,
        "phaseInterventionEstablished": bool(intervention_established),
        "splitVerdict": verdict,
        "interventionStatus": intervention_status,
        "improvementConclusion": "descriptive_only_no_speedup_claim",
        "note": "Compare peak height, frequency, mean and >100ms frame fraction together; a lower P99 alone does not establish improvement. Intervention failure, established intervention without observed split, and observed split are reported separately.",
    }


def _check_goal2402(rep, errors, rid):
    m = rep.get("measurements") or {}
    out = {}
    for label in ("goal.afterLoad", "goal.afterFinalize"):
        g = m.get(label)
        if not isinstance(g, dict):
            errors.append(f"{rid}: missing {label} goal snapshot")
            continue
        tgt_raw = g.get("target2402")
        if not isinstance(tgt_raw, list):
            errors.append(f"{rid}: {label} missing target2402 list")
            continue
        tgt = [x for x in tgt_raw if isinstance(x, dict) and V._parse_int(x.get("protoId")) == 2402]
        if not tgt:
            errors.append(f"{rid}: {label} has no target2402 snapshot entry (protoId 2402)")
            continue
        out[label] = {"activeCount": g.get("activeCount"), "target2402": tgt}
    return out


def analyze(root, experiment_path, expect_probe_sha=None, *, m2_only=False):
    root = os.path.abspath(root)
    errors, warnings = [], []
    exp = _load_experiment(experiment_path, errors)
    result = {
        "schema": SCHEMA,
        "scope": "m2-only" if m2_only else "full",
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
            "Arm S resumes all controlled assemblers at 12800; Arm D resumes parity early group ((planetId+assemblerId)&1)==0 at 12800 and delays the other group to 12830.",
            "Both arms run the same cadence traversal at 12800 and 12830 and both record the same fields; 12830 performs no clear.",
            "Recovered stable comparison uses the same full 960 ticks with material equality gating; facility task spans are not claimable wall-clock savings.",
            "A lower P99 alone is not treated as an improvement; peak height, frequency, mean and >100 ms frame fraction are reported together.",
            "Zero-tick frames count toward frame statistics and elapsed time at the next tick, or the last recorded tick at window end. Multi-tick frames contribute time in proportion to overlap.",
        ],
    }
    if exp is None:
        return _sanitize(result, root)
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
        if set(pdata["entryById"].keys()) != expected_by_plan.get(pkey):
            errors.append(f"plan {pkey} runIds differ from experiment")
    manifest_path = os.path.join(root, "probe-builds.json")
    manifest_ok = os.path.isfile(manifest_path)
    if not manifest_ok:
        errors.append("missing probe-builds.json")
    runs = {}
    group_ref = {"counts": None}
    probe_versions, probe_shas = set(), set()
    for cat, spec in run_specs:
        if m2_only and cat != "m2":
            continue
        rid = spec.get("runId")
        pkey = spec.get("plan", cat)
        mode = "M2" if cat == "m2" else "M1"
        plan_data = plans.get(pkey)
        plan_obj = plan_data["raw"] if plan_data else None
        d = os.path.join(root, str(fixed["build"]), str(fixed["scenario"]), str(rid))
        rec = {"runId": rid, "arm": spec.get("arm"), "category": cat, "mode": mode,
               "valid": False, "errors": [], "dir": d}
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
        warnings.extend(f"{rid}: {message}" for message in val.get("warnings", ()))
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
        if pv != exp.get("probeVersion"):
            errors.append(f"{rid}: probeVersion {pv!r} != experiment {exp.get('probeVersion')!r}")
        run_error_start = len(errors)
        _config_matches(exp, spec, rec["entry"] or {}, rep.get("config") or {}, mode, errors, rid,
                        ident, launch)
        rec["feed"] = _verify_feed_records(exp, spec, rep, errors, rid, group_ref)
        rec["goals"] = _check_goal2402(rep, errors, rid)
        if mode == "M2":
            rec["m2"] = _m2_state(exp, spec, rep, errors, rid, rec["feed"])
            rec["phase"] = _validate_phase_m2(exp, spec.get("arm"), rep, rec["feed"], rec["m2"], errors, rid)
        else:
            data = _load_m1_data(d, rep, errors, rid)
            if data is not None:
                seg_out = {}
                for seg in exp["schedule"]["segments"]:
                    seg_out[seg["name"]] = _segment_m1(
                        d, rep, spec, seg, data, (rep.get("feedSummary") or {}).get("records") or [], errors, rid)
                rec["segments"] = seg_out
                first = exp["schedule"]["segments"][0]
                last = exp["schedule"]["segments"][-1]
                if data["start"] > first["startTick"]:
                    errors.append(f"{rid}: window starts after first analysis segment")
                if data["end"] < last["endTick"]:
                    errors.append(f"{rid}: window ends before final analysis segment")
        rec["analysisErrors"] = errors[run_error_start:]
        runs[rid] = rec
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
    # M2 arms: validate each arm independently, then compare S vs D with explicit state+feed.
    m2_entries = {}
    for arm in ARMS:
        spec = next((s for c, s in run_specs if c == "m2" and s.get("arm") == arm), None)
        rec = runs.get(spec["runId"]) if spec else None
        m2_entries[arm] = {
            "runId": spec["runId"] if spec else None,
            "arm": arm,
            "valid": bool(rec and rec.get("valid")),
            "state": rec.get("m2") if rec else None,
            "feed": rec.get("feed") if rec else None,
            "phase": rec.get("phase") if rec else None,
            "goals": rec.get("goals") if rec else None,
        }
        if exp["requirements"].get("requireM2Pair") and not (rec and rec.get("valid")):
            errors.append(f"M2 arm {arm} is missing or invalid")
    eq = _stable_equivalence(m2_entries, errors)
    for arm in ARMS:
        m2_entries[arm]["materialQualified"] = bool((eq.get("arms") or {}).get(arm, {}).get("qualified"))
    phase_valid = all(isinstance((m2_entries.get(a) or {}).get("phase"), dict) and m2_entries[a]["phase"].get("valid") is True for a in ARMS)
    m2_material_ok = bool(eq.get("equal") and eq.get("groupEqual") and
                          all(m2_entries[a].get("materialQualified") for a in ARMS))
    intervention_established = bool(phase_valid and m2_material_ok and
                                    all(e["valid"] and not runs[e["runId"]].get("analysisErrors")
                                        for e in m2_entries.values()))
    result["m2"] = {
        "S": {k: m2_entries["S"][k] for k in ("runId", "valid", "state", "feed", "goals")},
        "D": {k: m2_entries["D"][k] for k in ("runId", "valid", "state", "feed", "goals")},
        "stableEquivalence": eq,
        "phaseValidation": {
            "S": m2_entries["S"].get("phase"),
            "D": m2_entries["D"].get("phase"),
            "valid": phase_valid,
            "established": intervention_established,
            "rule": "S same-phase at split and stable; D delayed group inactive at 12830 and about 30 ticks offset (tolerance ±10 ticks) during stable; within-arm 160-tick phase shift expected 40 ticks mod 60; endpoint WIP timeSum checked against histogram bounds and exact interval progression.",
        },
    }
    if m2_only:
        result["boundaryAlignment"] = _boundary_alignment(exp, errors)
        result["intervention"] = {
            "established": intervention_established,
            "status": "M2_QUALIFIED" if intervention_established and not errors else "M2_REJECTED",
        }
        result["pass"] = intervention_established and not errors
        result["runs"] = {rid: {k: rec[k] for k in ("arm", "mode", "valid", "errors")}
                          for rid, rec in runs.items()}
        return _sanitize(result, root)
    # M1 per-process material equivalence against same-arm qualified M2, before formal pairing.
    m1_specs = [s for c, s in run_specs if c == "m1"]
    m1_spec_by_id = {s["runId"]: s for s in m1_specs}
    m1_invalid = []
    for spec in m1_specs:
        rid = spec["runId"]
        rec = runs.get(rid)
        if not rec or not rec.get("valid"):
            m1_invalid.append({"runId": rid, "arm": spec["arm"]})
            continue
        arm = spec.get("arm")
        ok = _verify_m1_against_m2(exp, rid, arm, rec.get("feed"), m2_entries.get(arm), errors)
        rec["m1MaterialValid"] = bool(ok and not rec.get("analysisErrors"))
        if not rec["m1MaterialValid"]:
            m1_invalid.append({"runId": rid, "arm": arm})
    m1_valid = [runs.get(s["runId"]) for s in m1_specs
                if runs.get(s["runId"]) and runs[s["runId"]].get("valid") and runs[s["runId"]].get("m1MaterialValid")]
    result["m1"]["invalidProcesses"] = m1_invalid
    result["m1"]["validProcessCount"] = len(m1_valid)
    result["m1"]["plannedProcessCount"] = len(m1_specs)
    # M1 ordering / interleaving / paired replicates.
    min_m1 = max(MIN_PAIRS, V._parse_int(exp["requirements"].get("minM1PerArm", MIN_PAIRS)) or MIN_PAIRS)
    for arm in ARMS:
        if sum(1 for r in m1_valid if r.get("arm") == arm) < min_m1:
            errors.append(f"M1 arm {arm} has fewer than {min_m1} valid material-qualified runs")
    reps_by_arm = {a: sorted({s.get("replicate") for s in m1_specs if s.get("arm") == a}) for a in ARMS}
    planned_reps = reps_by_arm.get("S", [])
    if planned_reps != reps_by_arm.get("D") or not planned_reps:
        errors.append(f"M1 planned replicate sets differ/empty: S={planned_reps} D={reps_by_arm.get('D')}")
    if len(planned_reps) < min_m1:
        errors.append(f"M1 planned pair count {len(planned_reps)} < required {min_m1}")
    if planned_reps != list(range(1, len(planned_reps) + 1)):
        errors.append(f"M1 planned replicates must be contiguous 1..N: {planned_reps}")
    planned_pair_count = len(planned_reps)
    if exp["requirements"].get("requireM1Interleaving") and m1_valid:
        ordered = sorted(m1_valid, key=lambda r: str((r.get("launch") or {}).get("startedUtc") or ""))
        if len(ordered) != len(m1_specs):
            errors.append("M1 interleaving check incomplete because runs are missing/invalid")
        planned_order = [s.get("runId") for s in m1_specs]
        if [r["runId"] for r in ordered] != planned_order:
            errors.append("M1 chronological run order differs from declared interleaved plan order")
        first_arms = [m1_spec_by_id[planned_order[i]]["arm"] for i in range(0, len(planned_order) - 1, 2)]
        for i in range(len(first_arms) - 1):
            if first_arms[i] == first_arms[i + 1]:
                errors.append(f"M1 first-run arms do not alternate: {first_arms}")
        result["m1"]["order"] = [{"runId": r["runId"], "arm": r["arm"],
                                   "startedUtc": (r.get("launch") or {}).get("startedUtc")} for r in ordered]
        result["m1"]["firstArmsPerPair"] = first_arms
    # M1 per-segment metrics and paired differences.
    m1_by_seg = {}
    segs = exp["schedule"]["segments"]
    for seg in segs:
        sname = seg["name"]
        arms_out = {}
        for arm in ARMS:
            members = [r for r in m1_valid if r.get("arm") == arm and r.get("segments")]
            processes = []
            seen = set()
            for r in members:
                spec = m1_spec_by_id.get(r["runId"]) or {}
                rep_idx = spec.get("replicate")
                if not _pos_int(rep_idx) or rep_idx in seen:
                    errors.append(f"segment {sname}: invalid/duplicate replicate for {r['runId']}")
                    continue
                seen.add(rep_idx)
                sm = r["segments"][sname]
                processes.append({**sm, "replicate": rep_idx})
            processes.sort(key=lambda p: p["replicate"])
            if len(processes) != planned_pair_count or seen != set(planned_reps):
                errors.append(f"segment {sname}: arm {arm} valid processes {sorted(seen)} != planned replicates {planned_reps}")
            arms_out[arm] = {"processCount": len(processes), "processes": processes,
                             "aggregate": _agg_processes(processes)}
        paired, paired_med = _paired(arms_out["S"]["processes"], arms_out["D"]["processes"])
        if len(paired) != planned_pair_count:
            errors.append(f"segment {sname}: paired count {len(paired)} != planned {planned_pair_count}")
        entry = {"segment": seg, "arms": arms_out, "paired": paired, "pairedMedianDeltaDMinusS": paired_med}
        if sname == "recovered":
            entry["peakComparison"] = _peak_comparison(arms_out, intervention_established)
        m1_by_seg[sname] = entry
    result["m1"]["perSegment"] = m1_by_seg
    result["boundaryAlignment"] = _boundary_alignment(exp, errors)
    if errors and intervention_established and "recovered" in m1_by_seg:
        # Keep per-run diagnostics, but never infer a split from incomplete pairs.
        pc = m1_by_seg["recovered"]["peakComparison"]
        pc["splitVerdict"] = pc["interventionStatus"] = "TIMING_NOT_QUALIFIED"
    peak_status = ((m1_by_seg.get("recovered") or {}).get("peakComparison") or {}).get("interventionStatus")
    result["intervention"] = {
        "established": intervention_established,
        "phaseValidationPassed": phase_valid,
        "m2MaterialQualified": m2_material_ok,
        "status": peak_status or ("INTERVENTION_NOT_ESTABLISHED" if not intervention_established else "INTERVENTION_ESTABLISHED_NO_PEAK_SPLIT_OBSERVED"),
        "distinctOutcomes": ["INTERVENTION_NOT_ESTABLISHED", "TIMING_NOT_QUALIFIED",
                             "INTERVENTION_ESTABLISHED_UNEXPECTED_S_SPLIT",
                             "INTERVENTION_ESTABLISHED_NO_PEAK_SPLIT_OBSERVED",
                             "INTERVENTION_ESTABLISHED_PEAK_SPLIT_OBSERVED"],
        "note": "Intervention validity requires M2 per-arm material qualification and M2 phase proof before M1 peak split is interpreted; a lower P99 or a split shape alone is not an improvement claim.",
    }
    result["runs"] = {rid: {k: v for k, v in rec.items()
                            if k not in ("dir", "validation", "report", "entry", "launch", "identity", "segments", "m2")}
                      for rid, rec in runs.items()}
    result["pass"] = not errors
    result["formalConclusion"] = not errors
    result["errors"] = errors
    result["warnings"] = warnings
    return _sanitize(result, root)


def render_markdown(result):
    lines = ["# 1.1.5 Phase 1 revision 7 · S2 synchronized vs delayed resume", ""]
    lines.append(f"- pass: **{result.get('pass')}**; formalConclusion: **{result.get('formalConclusion')}**; errors: {len(result.get('errors') or [])}")
    lines.append(f"- probe: `{json.dumps(result.get('probe') or {}, ensure_ascii=False)}`")
    if result.get("errors"):
        lines.append("\n## Errors")
        for e in result["errors"][:40]:
            lines.append(f"- {e}")
    if result.get("warnings"):
        lines.append("\n## Validation warnings")
        lines.extend(f"- {message}" for message in result["warnings"])
    eq = (result.get("m2") or {}).get("stableEquivalence") or {}
    ph = (result.get("m2") or {}).get("phaseValidation") or {}
    it = result.get("intervention") or {}
    ba = result.get("boundaryAlignment") or {}
    lines.append(f"- phase validation: **{ph.get('valid')}**; intervention: **{it.get('status')}**; boundary alignment: **{ba.get('valid')}**")
    lines.append(f"- M1 invalid/excluded processes: `{json.dumps((result.get('m1') or {}).get('invalidProcesses') or [], ensure_ascii=False)}`")
    lines.append("\n## M2 stable 960-tick material reconciliation")
    lines.append(f"- equal: **{eq.get('equal')}**; groupEqual: **{eq.get('groupEqual')}**")
    for arm in ARMS:
        st = (((result.get("m2") or {}).get(arm) or {}).get("state") or {}).get("stable") or {}
        lines.append(f"- {arm}: cyclesDelta={st.get('cyclesDelta')} provided={st.get('providedSum')} cleared={st.get('clearedOutputSum')} served={st.get('servedStart')}->{st.get('servedEnd')} active={st.get('activeStart')}->{st.get('activeEnd')}")
        fl = (((result.get("m2") or {}).get(arm) or {}).get("feed") or {}).get("stable") or {}
        if fl:
            lines.append(f"  - groups: cycleDelta={fl.get('groupCycleDelta')} provided={fl.get('providedSum')} cleared={fl.get('outputSum')} strictOk={fl.get('strictOk')} histStart={fl.get('hist', {}).get('start') if isinstance(fl.get('hist'), dict) else None}")
    lines.append(f"- boundary: {ba.get('m1TimingWindow')} vs {ba.get('m2MaterialWindow')}; {ba.get('equivalence')}")
    lines.append(f"- phase rule: {ph.get('rule')}")
    if result.get("scope") == "m2-only":
        lines.append("\nM2 only. No M1 measurements were evaluated. No performance conclusion.")
        return "\n".join(lines) + "\n"
    lines.append("\n## M1 per-process medians and paired deltas")
    lines.append("| segment | metric | S median | D median | paired D-S median |")
    lines.append("| --- | --- | ---: | ---: | ---: |")
    segs = result.get("m1", {}).get("perSegment") or {}
    for sname in REQUIRED_SEGMENTS:
        entry = segs.get(sname) or {}
        agg = entry.get("arms") or {}
        med = entry.get("pairedMedianDeltaDMinusS") or {}
        for mk in ("facilityP50", "facilityP95", "facilityP99", "facilityMean", "facilityMax",
                   "facilityAbove25", "powerP50", "powerP95", "wallP50", "wallP95", "wallP99",
                   "frameP99", "frameMean", "frameOver100Fraction", "tps", "spikeCount",
                   "spikeFrequencyPer1000Ticks", "peakHeightMeanMs"):
            sv = ((agg.get("S") or {}).get("aggregate") or {}).get(mk, {}).get("median")
            dv = ((agg.get("D") or {}).get("aggregate") or {}).get(mk, {}).get("median")
            dd = med.get(mk)
            def fmt(v):
                return "null" if v is None else (f"{v:.4f}" if isinstance(v, float) else str(v))
            lines.append(f"| {sname} | {mk} | {fmt(sv)} | {fmt(dv)} | {fmt(dd)} |")
    pc = ((segs.get("recovered") or {}).get("peakComparison")) or {}
    lines.append("\n## Recovered peak split assessment")
    lines.append(f"- verdict: **{pc.get('splitVerdict')}**; improvement: `{pc.get('improvementConclusion')}`")
    lines.append(f"- {pc.get('note')}")
    for arm in ARMS:
        prof = ((pc.get("arms") or {}).get(arm)) or {}
        lines.append(f"- {arm}: splitProcesses={prof.get('splitDetectedProcessCount')}/{prof.get('processCount')} "
                     f"spikeCountMedian={prof.get('spikeCountMedian')} freq/1000={prof.get('frequencyPer1000TicksMedian')} "
                     f"peakHeightMean={prof.get('peakHeightMeanMsMedian')} near30={prof.get('near30IntervalsTotal')} near60={prof.get('near60IntervalsTotal')} intervals={prof.get('interPeakIntervals')}")
    lines.append("\n## Notes")
    for n in result.get("notes") or []:
        lines.append(f"- {n}")
    return "\n".join(lines) + "\n"


def main(argv=None):
    p = argparse.ArgumentParser()
    p.add_argument("--root", required=True)
    p.add_argument("--experiment", required=True)
    p.add_argument("--out", required=True)
    p.add_argument("--markdown-out")
    p.add_argument("--expect-probe-sha")
    p.add_argument("--m2-only", action="store_true",
                   help="Check both M2 runs before timing. Never emit a formal performance conclusion.")
    args = p.parse_args(argv)
    res = analyze(args.root, args.experiment, args.expect_probe_sha, m2_only=args.m2_only)
    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(res, f, ensure_ascii=False, indent=2, sort_keys=True, allow_nan=False)
        f.write("\n")
    if args.markdown_out:
        os.makedirs(os.path.dirname(os.path.abspath(args.markdown_out)), exist_ok=True)
        with open(args.markdown_out, "w", encoding="utf-8", newline="\n") as f:
            f.write(render_markdown(res))
    return 0 if res.get("pass") else 1


if __name__ == "__main__":
    sys.exit(main())
