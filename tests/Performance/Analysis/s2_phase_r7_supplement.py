#!/usr/bin/env python3
"""Revision-7 supplementary analysis over the frozen revision-6 S2 raw runs.

This script does not modify the revision-6 evidence JSON/Markdown or raw run
directories. It independently recomputes per-process tail statistics, spike
locations, frame/neighbor mapping, sensitivity sets, pre-planned pairing
checks and M2 four-planet conservation from the original raw files.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import os
import re
import statistics
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import perf115_validation_v2 as V  # noqa: E402

SCHEMA = "titanworlds-perf115-r7-r6-supplement-v1"
EXPERIMENT_SCHEMA = "titanworlds-perf115-s2-phase-experiment-v1"
REQUIRED_SEGMENTS = ("steady", "transition_stop", "depleted", "transition_resume", "recovered")
ARMS = ("A", "B")
PLANETS = [103, 211, 310, 408]
MIN_PAIRS = 3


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
        "n": len(vals), "min": min(vals), "mean": statistics.fmean(vals),
        "p50": _median(vals), "p95": _pct(vals, 0.95), "p99": _pct(vals, 0.99),
        "max": max(vals), "threshold": threshold,
    }
    if threshold is not None:
        above = sum(1 for v in vals if v > threshold)
        out["aboveCount"] = above
        out["aboveFraction"] = above / len(vals)
        out["aboveTicks"] = None
    return out


def _tick_metric(rows, col, threshold=None):
    vals = [V._parse_float(r.get(col)) for r in rows]
    vals = [v for v in vals if v is not None and math.isfinite(v) and v >= 0]
    return _summary(vals, threshold)


def _sanitize(value, root):
    if isinstance(value, str):
        t = value.replace(os.path.abspath(root), "<isolated-root>")
        t = t.replace(os.path.abspath(root).replace("\\", "/"), "<isolated-root>")
        return re.sub(r"[A-Za-z]:[\\/][^\s\"']*", "<local-path>", t)
    if isinstance(value, list):
        return [_sanitize(v, root) for v in value]
    if isinstance(value, dict):
        return {k: _sanitize(v, root) for k, v in value.items()}
    return value


def _load_exp(path, errors):
    if not os.path.isfile(path):
        errors.append("experiment file missing")
        return None
    try:
        exp = V.load_json(path)
    except Exception as e:
        errors.append(f"experiment unreadable: {type(e).__name__}")
        return None
    if not isinstance(exp, dict) or exp.get("schema") != EXPERIMENT_SCHEMA:
        errors.append("experiment schema mismatch")
        return None
    for k in ("fixed", "arms", "schedule", "plans", "runs", "requirements"):
        if not isinstance(exp.get(k), dict):
            errors.append(f"experiment missing/invalid {k}")
    if errors:
        return None
    if set(exp["arms"].keys()) != set(ARMS):
        errors.append("experiment arms mismatch")
    req = exp["requirements"]
    min_pairs = V._parse_int(req.get("minM1PerArm"))
    if min_pairs is None or min_pairs < MIN_PAIRS:
        errors.append(f"experiment minM1PerArm must be >= {MIN_PAIRS}")
    segs = exp["schedule"].get("segments")
    names = []
    if not isinstance(segs, list) or not segs:
        errors.append("experiment segments missing")
    else:
        prev_end = None
        for seg in segs:
            if not isinstance(seg, dict) or not seg.get("name"):
                errors.append("experiment invalid segment")
                continue
            if seg["name"] in names:
                errors.append(f"experiment duplicate segment {seg['name']}")
            names.append(seg["name"])
            st, en = V._parse_int(seg.get("startTick")), V._parse_int(seg.get("endTick"))
            if st is None or en is None or st < 0 or en <= st:
                errors.append(f"experiment invalid segment range {seg['name']}")
            if prev_end is not None and st is not None and st < prev_end:
                errors.append(f"experiment overlapping segment {seg['name']}")
            if en is not None:
                prev_end = en
            if seg.get("stable") is True:
                need = V._parse_int(req.get("minStableTicks"))
                if need is None or st is None or en is None or en - st < need:
                    errors.append(f"experiment stable segment {seg['name']} shorter than {need} ticks")
        for required in REQUIRED_SEGMENTS:
            if required not in names:
                errors.append(f"experiment missing required segment {required}")
    stop_tick = V._parse_int(exp["schedule"].get("stopTick"))
    resume_tick = V._parse_int(exp["schedule"].get("resumeTick"))
    if stop_tick is None or resume_tick is None or resume_tick <= stop_tick:
        errors.append("experiment stop/resume schedule invalid")
    arm_b = exp["arms"].get("B") or {}
    arm_a = exp["arms"].get("A") or {}
    if arm_a.get("feedClearDuringPause") is not False or V._parse_int(arm_a.get("feedStopTick")) != -1 or V._parse_int(arm_a.get("feedResumeTick")) != -1:
        errors.append("experiment arm A control fields invalid")
    if arm_b.get("feedClearDuringPause") is not True or V._parse_int(arm_b.get("feedStopTick")) != stop_tick or V._parse_int(arm_b.get("feedResumeTick")) != resume_tick:
        errors.append("experiment arm B fields disagree with schedule")
    m1 = exp["runs"].get("m1")
    m2 = exp["runs"].get("m2")
    if not isinstance(m1, list) or not isinstance(m2, list):
        errors.append("experiment runs missing")
        return None
    reps = {a: [] for a in ARMS}
    ids = set()
    for cat, specs in (("m2", m2), ("m1", m1)):
        for s in specs:
            if not isinstance(s, dict) or not isinstance(s.get("runId"), str) or s.get("arm") not in ARMS:
                errors.append(f"experiment invalid {cat} run spec")
                continue
            if s["runId"] in ids:
                errors.append(f"experiment duplicate runId {s['runId']}")
            ids.add(s["runId"])
            if cat == "m1":
                rep = s.get("replicate")
                if not isinstance(rep, int) or isinstance(rep, bool) or rep <= 0:
                    errors.append(f"experiment invalid replicate for {s['runId']}")
                else:
                    reps[s["arm"]].append(rep)
    for arm in ARMS:
        r = reps[arm]
        if len(r) != len(set(r)):
            errors.append(f"experiment duplicate replicate in arm {arm}")
        if len(r) < max(MIN_PAIRS, min_pairs or MIN_PAIRS):
            errors.append(f"experiment arm {arm} fewer than {max(MIN_PAIRS, min_pairs or MIN_PAIRS)} runs")
        if len(set(r)) < max(MIN_PAIRS, min_pairs or MIN_PAIRS):
            errors.append(f"experiment arm {arm} fewer than {max(MIN_PAIRS, min_pairs or MIN_PAIRS)} unique planned replicates")
    if reps["A"] and set(reps["A"]) != set(reps["B"]):
        errors.append("experiment replicate sets differ between arms")
    elif reps["A"] and set(reps["A"]) != set(range(1, len(reps["A"]) + 1)):
        errors.append("experiment replicate numbers not contiguous 1..N")
    for arm in ARMS:
        if sum(1 for s in m2 if isinstance(s, dict) and s.get("arm") == arm) != 1:
            errors.append(f"experiment M2 arm {arm} must have exactly one run")
    return exp


def _load_frames_ticks(run_dir, rep, errors, rid):
    windows = rep.get("windows") or []
    if len(windows) != 1:
        errors.append(f"{rid}: expected one M1 window")
        return None
    win = windows[0]
    name = win.get("name")
    if not isinstance(name, str) or not name:
        errors.append(f"{rid}: window name missing")
        return None
    fp = os.path.join(run_dir, name + ".frames.csv")
    tp = os.path.join(run_dir, name + ".ticks.csv")
    if not os.path.isfile(fp) or not os.path.isfile(tp):
        errors.append(f"{rid}: missing window CSVs")
        return None
    frows = _read_csv(fp)
    trows = _read_csv(tp)
    start = V._parse_int(win.get("startTick"))
    end = V._parse_int(win.get("endTick"))
    if start is None or end is None or end < start:
        errors.append(f"{rid}: invalid window bounds")
        return None
    frames = []
    cum = 0
    zero_ticks = 0
    zero_ms = 0.0
    for i, row in enumerate(frows):
        fi = V._parse_int(row.get("frame_index"))
        iv = V._parse_float(row.get("interval_ms"))
        n = V._parse_int(row.get("ticks_in_frame"))
        if fi != i or iv is None or not math.isfinite(iv) or iv < 0 or n is None or n < 0:
            errors.append(f"{rid}: invalid frame row {i}")
            return None
        t0 = start + cum + 1
        cum += n
        t1 = start + cum
        ev = str(row.get("event") or "")
        frames.append({"index": i, "interval_ms": iv, "ticks_in_frame": n,
                       "tick_start": t0, "tick_end": t1, "event": ev,
                       "feed": _event_has(ev, "feed"), "check": _event_has(ev, "check")})
        if n == 0:
            zero_ticks += 1
            zero_ms += iv
    if cum != end - start:
        errors.append(f"{rid}: frame tick sum {cum} != window ticks {end - start}")
    feed_frames = {f["index"] for f in frames if f["feed"]}
    for f in frames:
        j = f["index"]
        f["feed_adjacent"] = (not f["feed"] and ((j - 1) in feed_frames or (j + 1) in feed_frames))
        f["near_feed"] = any((j + d) in feed_frames for d in (-1, 0, 1))
    ticks = {}
    for row in trows:
        t = V._parse_int(row.get("tick"))
        if t is None or t in ticks:
            errors.append(f"{rid}: invalid/duplicate tick row {row.get('tick')!r}")
            return None
        ticks[t] = row
    expected_ticks = list(range(start + 1, end + 1))
    if sorted(tickskeys := ticks.keys()) != expected_ticks:
        errors.append(f"{rid}: ticks CSV does not exactly cover window {start + 1}..{end}")
        return None
    tick_frame = {}
    for f in frames:
        for t in range(f["tick_start"], f["tick_end"] + 1):
            if f["ticks_in_frame"] > 0:
                tick_frame[t] = f["index"]
    if set(tick_frame) != set(expected_ticks):
        errors.append(f"{rid}: tick->frame mapping incomplete")
        return None
    return {"window": win, "frames": frames, "ticks": ticks, "tick_frame": tick_frame,
            "start": start, "end": end, "zeroTickFrames": zero_ticks,
            "zeroTickWallMs": zero_ms, "feed_frames": feed_frames}


def _frame_info(frames, idx):
    f = frames[idx]
    prev = frames[idx - 1] if idx > 0 else None
    nxt = frames[idx + 1] if idx + 1 < len(frames) else None
    return {
        "frameIndex": idx, "intervalMs": f["interval_ms"], "ticksInFrame": f["ticks_in_frame"],
        "event": f["event"], "isFeed": f["feed"], "isCheck": f["check"],
        "nearFeed": f["near_feed"],
        "prevFrame": None if prev is None else {"frameIndex": prev["index"], "intervalMs": prev["interval_ms"], "event": prev["event"]},
        "nextFrame": None if nxt is None else {"frameIndex": nxt["index"], "intervalMs": nxt["interval_ms"], "event": nxt["event"]},
    }


def _pos_int(v):
    return isinstance(v, int) and not isinstance(v, bool) and v > 0


def _recompute_m1(run_dir, rep, spec, seg, data, feed_records, errors, feed_interval=160):
    rid = spec["runId"]
    arm = spec["arm"]
    st, en = seg["startTick"], seg["endTick"]
    win = data["window"]
    if data["start"] > st or data["end"] < en:
        errors.append(f"{rid}: partial window for segment {seg['name']} ({data['start']}..{data['end']} vs {st}..{en})")
    seg_ticks = list(range(st, en))
    missing = [t for t in seg_ticks if t not in data["ticks"]]
    if missing:
        errors.append(f"{rid}: missing {len(missing)} ticks in segment {seg['name']}")
    seg_ticks = [t for t in seg_ticks if t in data["ticks"]]
    tick_rows = [data["ticks"][t] for t in seg_ticks]
    frames = data["frames"]
    tick_frame = data["tick_frame"]
    seg_frame_ids = sorted({tick_frame[t] for t in seg_ticks})
    seg_frames = [frames[i] for i in seg_frame_ids]
    feed_frames = data["feed_frames"]

    def tick_stats(rows):
        return {
            "facility": _tick_metric(rows, "w_FactoryFacility", 25.0),
            "power": _tick_metric(rows, "w_FactoryPowerSystem"),
            "wall": _tick_metric(rows, "wall_ms"),
            "scenario": _tick_metric(rows, "m_Scenario"),
        }

    def frame_stats(fs):
        vals = [f["interval_ms"] for f in fs]
        stat = _summary(vals, 100.0)
        return stat

    def weighted_tps(rows):
        w = 0.0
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
                   if fr.get("phase") != "prime" and V._parse_int(fr.get("tick")) in tick_set]

    spikes = []
    for t in seg_ticks:
        r = data["ticks"][t]
        fac = V._parse_float(r.get("w_FactoryFacility"))
        if fac is not None and fac > 25.0:
            fi = tick_frame[t]
            spikes.append({
                "tick": t, "phaseMod30": t % 30, "phaseMod60": t % 60,
                "phaseMod160": t % 160, "phaseModFeedInterval": t % feed_interval if feed_interval else None,
                "event": r.get("event") or "",
                "facilityMs": fac, "wallMs": V._parse_float(r.get("wall_ms")),
                "powerMs": V._parse_float(r.get("w_FactoryPowerSystem")),
                "scenarioMs": V._parse_float(r.get("m_Scenario")),
                "frame": _frame_info(frames, fi),
            })
    near_feed_ticks = {t for t in seg_ticks if frames[tick_frame[t]]["near_feed"]}
    ex_feed_ticks = [t for t in seg_ticks if t not in near_feed_ticks]
    clean_ticks = [t for t in ex_feed_ticks if t % 30 != 2 and t != 10800]
    ex_rows = [data["ticks"][t] for t in ex_feed_ticks]
    clean_rows = [data["ticks"][t] for t in clean_ticks]
    ex_frames = [frames[i] for i in seg_frame_ids if not any((i + d) in feed_frames for d in (-1, 0, 1))]
    spikes_ex = [s for s in spikes if s["tick"] not in near_feed_ticks]
    rem2_rows = [data["ticks"][t] for t in seg_ticks if t % 30 == 2]
    tick10800 = None
    if 10800 in data["ticks"] and st <= 10800 < en:
        r = data["ticks"][10800]
        tick10800 = dict({
            "tick": 10800,
            "wallMs": V._parse_float(r.get("wall_ms")),
            "scenarioMs": V._parse_float(r.get("m_Scenario")),
            "facilityMs": V._parse_float(r.get("w_FactoryFacility")),
            "powerMs": V._parse_float(r.get("w_FactoryPowerSystem")),
            "event": r.get("event") or "",
        }, frame=_frame_info(frames, tick_frame[10800]))
    full_stats = tick_stats(tick_rows)
    ex_stats = tick_stats(ex_rows)
    clean_stats = tick_stats(clean_rows)
    frame_full = frame_stats(seg_frames)
    frame_ex = frame_stats(ex_frames)
    return {
        "runId": rid, "arm": arm, "replicate": spec.get("replicate"),
        "segment": seg["name"], "startTick": st, "endTick": en,
        "ticks": len(tick_rows), "expectedTicks": en - st,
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
            "durationMsSum": sum(V._parse_float(fr.get("durationMs")) or 0.0 for fr in feed_in_seg),
        },
        "spikes": spikes,
        "spikeCount": len(spikes),
        "spikeTicks": [s["tick"] for s in spikes],
        "spikesExFeedNeighbors": spikes_ex,
        "spikesExFeedNeighborsCount": len(spikes_ex),
        "spikeTicksExFeedNeighbors": [s["tick"] for s in spikes_ex],
        "spikesWithFrameOver100": sum(1 for s in spikes if s["frame"]["intervalMs"] > 100.0),
        "spikesExFeedWithFrameOver100": sum(1 for s in spikes_ex if s["frame"]["intervalMs"] > 100.0),
        "rem2": {
            "count": len(rem2_rows),
            "facility": _tick_metric(rem2_rows, "w_FactoryFacility", 25.0),
            "power": _tick_metric(rem2_rows, "w_FactoryPowerSystem"),
            "wall": _tick_metric(rem2_rows, "wall_ms"),
            "scenario": _tick_metric(rem2_rows, "m_Scenario"),
        },
        "tick10800": tick10800,
        "sensitivity": {
            "full": {"ticks": len(tick_rows), **full_stats, "frame": frame_full},
            "ex_feed_neighbors": {"ticks": len(ex_feed_ticks), **ex_stats, "frame": frame_ex},
            "clean_audit": {"ticks": len(clean_ticks), **clean_stats},
            "feed_excluded_ticks": len(seg_ticks) - len(ex_feed_ticks),
            "excluded_rem2_or_10800_extra": len(ex_feed_ticks) - len(clean_ticks),
        },
    }


def _aggregate_processes(procs):
    keys = [
        ("facilityP50", lambda p: p["metrics"]["facility"]["p50"]),
        ("facilityP95", lambda p: p["metrics"]["facility"]["p95"]),
        ("facilityP99", lambda p: p["metrics"]["facility"]["p99"]),
        ("facilityMean", lambda p: p["metrics"]["facility"]["mean"]),
        ("facilityMax", lambda p: p["metrics"]["facility"]["max"]),
        ("facilityAbove25", lambda p: p["metrics"]["facility"]["aboveCount"]),
        ("powerP50", lambda p: p["metrics"]["power"]["p50"]),
        ("powerP95", lambda p: p["metrics"]["power"]["p95"]),
        ("powerP99", lambda p: p["metrics"]["power"]["p99"]),
        ("wallP50", lambda p: p["metrics"]["wall"]["p50"]),
        ("wallP95", lambda p: p["metrics"]["wall"]["p95"]),
        ("wallP99", lambda p: p["metrics"]["wall"]["p99"]),
        ("wallMean", lambda p: p["metrics"]["wall"]["mean"]),
        ("frameP50", lambda p: p["frame"]["p50"]),
        ("frameP95", lambda p: p["frame"]["p95"]),
        ("frameP99", lambda p: p["frame"]["p99"]),
        ("frameMean", lambda p: p["frame"]["mean"]),
        ("frameOver100", lambda p: p["frame"]["aboveCount"]),
        ("tps", lambda p: p["tps"]),
        ("spikeCount", lambda p: p["spikeCount"]),
        ("exFeedFacilityP50", lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p50"]),
        ("exFeedFacilityP95", lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p95"]),
        ("exFeedFacilityP99", lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p99"]),
        ("exFeedFacilityAbove25", lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["aboveCount"]),
        ("cleanFacilityP50", lambda p: p["sensitivity"]["clean_audit"]["facility"]["p50"]),
        ("cleanFacilityP95", lambda p: p["sensitivity"]["clean_audit"]["facility"]["p95"]),
        ("cleanFacilityP99", lambda p: p["sensitivity"]["clean_audit"]["facility"]["p99"]),
        ("cleanFacilityAbove25", lambda p: p["sensitivity"]["clean_audit"]["facility"]["aboveCount"]),
        ("exFeedFrameP99", lambda p: p["sensitivity"]["ex_feed_neighbors"]["frame"]["p99"]),
        ("exFeedFrameOver100", lambda p: p["sensitivity"]["ex_feed_neighbors"]["frame"]["aboveCount"]),
    ]
    out = {}
    for k, fn in keys:
        vals = [fn(p) for p in procs if fn(p) is not None]
        out[k] = {"median": _median(vals) if vals else None,
                  "min": min(vals) if vals else None, "max": max(vals) if vals else None,
                  "values": vals}
    return out


def _paired(procs_a, procs_b):
    a = {p["replicate"]: p for p in procs_a}
    b = {p["replicate"]: p for p in procs_b}
    metrics = {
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
        "frameOver100": lambda p: p["frame"]["aboveCount"],
        "tps": lambda p: p["tps"],
        "spikeCount": lambda p: p["spikeCount"],
        "exFeedFacilityP50": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p50"],
        "exFeedFacilityP95": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p95"],
        "exFeedFacilityP99": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["p99"],
        "exFeedFacilityMean": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["mean"],
        "exFeedFacilityAbove25": lambda p: p["sensitivity"]["ex_feed_neighbors"]["facility"]["aboveCount"],
        "cleanFacilityP50": lambda p: p["sensitivity"]["clean_audit"]["facility"]["p50"],
        "cleanFacilityP95": lambda p: p["sensitivity"]["clean_audit"]["facility"]["p95"],
        "cleanFacilityP99": lambda p: p["sensitivity"]["clean_audit"]["facility"]["p99"],
        "cleanFacilityAbove25": lambda p: p["sensitivity"]["clean_audit"]["facility"]["aboveCount"],
        "exFeedFrameP99": lambda p: p["sensitivity"]["ex_feed_neighbors"]["frame"]["p99"],
        "exFeedFrameOver100": lambda p: p["sensitivity"]["ex_feed_neighbors"]["frame"]["aboveCount"],
    }
    pairs = []
    for rep in sorted(set(a) & set(b)):
        delta = {}
        for k, fn in metrics.items():
            va, vb = fn(a[rep]), fn(b[rep])
            delta[k] = (vb - va) if va is not None and vb is not None else None
        pairs.append({"replicate": rep, "deltaBminusA": delta})
    med = {k: _median([p["deltaBminusA"][k] for p in pairs if p["deltaBminusA"][k] is not None])
           for k in metrics}
    return pairs, med


def _m2_conservation(run_dir, rep, spec, exp, errors):
    rid = spec["runId"]
    arm = spec["arm"]
    m = rep.get("measurements") or {}
    svc = V._parse_int((m.get("s2Ready") or {}).get("serviced"))
    if not svc:
        errors.append(f"{rid}: missing serviced")
        return {}
    feeds = {V._parse_int(fr.get("tick")): fr for fr in
             ((rep.get("feedSummary") or {}).get("records") or []) if fr.get("phase") != "prime"}
    cps = rep.get("checkpoints") or []
    scans = rep.get("checkpointScans") or []
    ck = exp["schedule"].get("m2Checkpoints") or {}
    st, en, step = V._parse_int(ck.get("startTick")), V._parse_int(ck.get("endTick")), V._parse_int(ck.get("intervalTicks"))
    expected_ticks = list(range(st, en + 1, step)) if None not in (st, en, step) and step > 0 else []
    by_tick = {}
    for row in cps:
        t, pid = V._strict_int(row.get("tick")), V._strict_int(row.get("planetId"))
        if t is None or pid is None:
            errors.append(f"{rid}: M2 checkpoint missing tick/planetId")
            continue
        by_tick.setdefault(t, {})[pid] = row
    if sorted(by_tick) != expected_ticks:
        errors.append(f"{rid}: M2 checkpoint ticks differ from planned {expected_ticks[:4]}.. ({sorted(by_tick)[:4]}..)")
        return {}
    scan_by_tick = {}
    for s in scans:
        t = V._parse_int(s.get("tick"))
        if t is not None:
            scan_by_tick.setdefault(t, []).append(s)
    violations = []
    if len(scan_by_tick) != len(expected_ticks) or any(len(v) != 1 for v in scan_by_tick.values()):
        violations.append("checkpoint scan rows do not one-to-one match checkpoint ticks")
    base_served = None
    base_active = None
    prev_agg = None
    prev_rows = None
    planet_series = []
    per_planet_deltas = []
    cumulative_output_after_first = 0
    scans_summary = []
    for t in expected_ticks:
        rows = by_tick[t]
        if sorted(rows) != PLANETS:
            errors.append(f"{rid}: M2 tick {t} planets {sorted(rows)} != {PLANETS}")
            continue
        fr = feeds.get(t)
        if fr is None:
            errors.append(f"{rid}: M2 checkpoint tick {t} has no feed/clear event")
            continue
        scan = scan_by_tick.get(t)
        if scan:
            scans_summary.append({"tick": t, "phase": scan[0].get("phase"), "windowName": scan[0].get("windowName"),
                                  "scanMs": scan[0].get("scanMs"), "rowCount": scan[0].get("rowCount")})
            if V._parse_int(scan[0].get("rowCount")) != 4:
                violations.append(f"scan tick {t} rowCount != 4")
            for pid, row in rows.items():
                if str(row.get("phase")) != str(scan[0].get("phase")):
                    violations.append(f"checkpoint tick {t} planet {pid} phase mismatch vs scan")
        agg = {k: sum(V._strict_int(rows[p].get(k)) or 0 for p in PLANETS) for k in
               ("active", "cycles", "servedSum", "producedSum", "needsSum", "timeSum", "powerEnergyRequired")}
        if base_served is None and fr.get("supplyEnabled") is True:
            base_served = {p: V._strict_int(rows[p].get("servedSum")) for p in PLANETS}
            base_active = {p: V._strict_int(rows[p].get("active")) for p in PLANETS}
        if base_served is not None and fr.get("supplyEnabled") is True:
            if agg["servedSum"] != 8 * svc:
                violations.append(f"tick {t}: supplied servedSum {agg['servedSum']} != 8*serviced")
            for p in PLANETS:
                if V._strict_int(rows[p].get("servedSum")) != base_served[p]:
                    violations.append(f"tick {t} planet {p}: supplied servedSum != initial full {base_served[p]}")
        if fr.get("clearEnabled") is True and agg["producedSum"] != 0:
            violations.append(f"tick {t}: post-clear producedSum {agg['producedSum']} != 0")
        if agg["active"] != V._strict_int(fr.get("active")):
            violations.append(f"tick {t}: active {agg['active']} != feed active {fr.get('active')}")
        if fr.get("supplyEnabled") is True:
            if (V._parse_int(fr.get("provided")) or 0) <= 0 or V._parse_int(fr.get("suppliedChanged")) != svc or V._parse_int(fr.get("suppliedAssemblers")) != svc:
                violations.append(f"tick {t}: supply counts inconsistent with serviced")
        else:
            if (V._parse_int(fr.get("provided")) or 0) != 0 or (V._parse_int(fr.get("suppliedChanged")) or 0) != 0 or (V._parse_int(fr.get("suppliedAssemblers")) or 0) != 0:
                violations.append(f"tick {t}: clear-only record supplied input")
            if prev_agg is not None:
                for p in PLANETS:
                    if V._strict_int(rows[p].get("servedSum")) > V._strict_int(prev_rows[p].get("servedSum")):
                        violations.append(f"tick {t} planet {p}: servedSum increased without supply")
        if V._parse_int(fr.get("clearedAssemblers")) != svc or V._parse_int(fr.get("affected")) != svc:
            violations.append(f"tick {t}: cleared/affected != serviced")
        if prev_agg is not None:
            delta = agg["cycles"] - prev_agg["cycles"]
            if delta != V._parse_int(fr.get("output")):
                violations.append(f"tick {t}: aggregate cycle delta {delta} != cleared output {fr.get('output')}")
            if prev_agg and prev_rows is not None:
                pdelta = {}
                for p in PLANETS:
                    d = V._strict_int(rows[p].get("cycles")) - V._strict_int(prev_rows[p].get("cycles"))
                    pdelta[p] = d
                    if d < 0:
                        violations.append(f"tick {t} planet {p}: negative cycle delta {d}")
                per_planet_deltas.append({"tick": t, "deltas": pdelta, "sum": sum(pdelta.values()),
                                          "clearedOutput": V._parse_int(fr.get("output"))})
            cumulative_output_after_first += V._parse_int(fr.get("output")) or 0
        prev_agg = agg
        prev_rows = rows
        planet_series.append({"tick": t, "phase": rows[PLANETS[0]].get("phase"),
                              "planets": [{"planetId": p, "active": V._strict_int(rows[p].get("active")),
                                           "cycles": V._strict_int(rows[p].get("cycles")),
                                           "servedSum": V._strict_int(rows[p].get("servedSum")),
                                           "producedSum": V._strict_int(rows[p].get("producedSum")),
                                           "powerEnergyRequired": V._strict_int(rows[p].get("powerEnergyRequired")),
                                           "fingerprint": rows[p].get("fingerprint"),
                                           "tickCheckFingerprint": rows[p].get("tickCheckFingerprint")}
                                          for p in PLANETS]})
    if len(planet_series) >= 2:
        first, last = planet_series[0], planet_series[-1]
        cyc_delta = sum(last["planets"][i]["cycles"] - first["planets"][i]["cycles"] for i in range(4))
        if cyc_delta != cumulative_output_after_first:
            violations.append(f"cumulative cycle delta {cyc_delta} != sum cleared outputs {cumulative_output_after_first}")
    if violations:
        errors.extend(f"{rid}: M2 conservation {v}" for v in violations[:8])
    return {
        "runId": rid, "arm": arm, "serviced": svc,
        "checkpointTicks": expected_ticks,
        "scanCount": len(scans),
        "scanMsSum": sum(V._parse_float(s.get("scanMs")) or 0.0 for s in scans if isinstance(s, dict)),
        "feedDurationMsSum": sum(V._parse_float(fr.get("durationMs")) or 0.0 for fr in feeds.values()),
        "scanOrder": "feed_supply_clear_then_checkpoint_in_LogicPostfix; checkpoint rows are post-clear and post-supply at the same tick",
        "baseServed": base_served, "baseActive": base_active,
        "checks": {"violations": violations,
                   "cyclesDeltaEqualsClearedOutput": not any("cycle delta" in v for v in violations),
                   "fourPlanetTotalsMatchFeed": not any("active" in v or "servedSum" in v or "producedSum" in v for v in violations),
                   "supplyAndClearCountsValid": not any("supply" in v or "clear" in v or "cleared" in v for v in violations)},
        "planetSeries": planet_series,
        "perPlanetCycleDeltas": per_planet_deltas,
        "cumulativeOutputAfterFirst": cumulative_output_after_first,
        "violationCount": len(violations),
    }


def _load_plans(exp_path, exp, errors):
    base = os.path.dirname(os.path.abspath(exp_path))
    plans = {}
    for key, rel in (exp.get("plans") or {}).items():
        p = rel if os.path.isabs(rel) else os.path.join(base, rel)
        if not os.path.isfile(p):
            errors.append(f"plan {key} missing")
            continue
        try:
            raw = V.load_json(p)
            plans[key] = {"raw": raw, "entries": {e["runId"]: e for e in V.canonical_plan(raw)["runs"]}}
        except Exception as e:
            errors.append(f"plan {key} invalid: {e}")
    return plans


def analyze(root, experiment_path, expect_probe_sha=None):
    root = os.path.abspath(root)
    errors = []
    exp = _load_exp(experiment_path, errors)
    result = {
        "schema": SCHEMA, "sourceRevision": "r6", "pass": False, "errors": errors,
        "notes": [
            "Revision-7 supplementary analysis; original revision-6 JSON/Markdown remain untouched.",
            "Descriptive thresholds facility>25 ms and frame>100 ms are not acceptance targets; full distributions are reported.",
            "Facility/power task spans are not convertible to claimable wall-clock savings.",
        ],
        "rules": {
            "tickOwnership": "Each logic tick belongs to exactly one half-open segment [startTick,endTick); duplicate/missing ticks are errors.",
            "frameMapping": "Window ticks are window.startTick+1..window.endTick; frame i covers cumulative ticks_in_frame; each tick maps to exactly one frame. Zero-tick frames cover no logic tick and are counted separately; their interval_ms is not allocated to any segment TPS denominator.",
            "segmentFrameStats": "A frame intersecting a segment by at least one logic tick is counted once per process/window/frame_index in that segment; cross-segment frames are included in every intersected segment with their full interval_ms. Frame stats are deduplicated by frame index.",
            "frameExFeedNeighbors": "Frames j (and ticks mapped to them) are excluded from the feed-sensitivity set when any of frames j-1,j,j+1 carries the feed event flag; frame categories are not double-counted.",
            "tpsDenominator": "TPS = segment tick count / sum(interval_ms * segment_tick_count_in_frame / ticks_in_frame) / 1000. Cross-boundary frames contribute proportionally; zero-tick frames carry no ticks and are excluded and reported separately. Partial windows that do not cover a segment are rejected.",
            "percentiles": "P50 is the usual median (even count average); P95/P99 are nearest-rank sorted[ceil(p*n)-1]; mean is arithmetic mean; max is raw maximum.",
            "sensitivity": "full = all segment ticks; ex_feed_neighbors = ticks whose frame or adjacent frame has event flag feed; clean_audit = ex_feed_neighbors excluding tick%30==2 and tick==10800 (matching independent audit raw.py). rem2 and tick10800 are reported separately.",
        },
        "probe": {}, "m1": {"segments": {}}, "m2": {},
    }
    if exp is None:
        return result, root
    plans = _load_plans(experiment_path, exp, errors)
    manifest = os.path.join(root, "probe-builds.json")
    if not os.path.isfile(manifest):
        errors.append("missing probe-builds.json")
    probe_shas, probe_versions = set(), set()
    m1_specs = [s for s in exp["runs"].get("m1", []) if isinstance(s, dict)]
    m2_specs = [s for s in exp["runs"].get("m2", []) if isinstance(s, dict)]
    specs = [("m2", s) for s in m2_specs] + [("m1", s) for s in m1_specs]
    reports = {}
    for cat, spec in specs:
        rid = spec.get("runId")
        pkey = spec.get("plan", cat)
        plan_data = plans.get(pkey)
        d = os.path.join(root, str(exp["fixed"]["build"]), str(exp["fixed"]["scenario"]), str(rid))
        if not os.path.isdir(d):
            errors.append(f"{rid}: missing run directory")
            continue
        if plan_data is None:
            errors.append(f"{rid}: missing plan {pkey}")
            continue
        val = V.validate_run_dir(d, expected_plan=plan_data["raw"],
                                 probe_manifest=manifest if os.path.isfile(manifest) else None,
                                 strict=True, allow_legacy=False)
        if val["errors"]:
            errors.append(f"{rid}: strict validation failed: {val['errors'][:5]}")
            continue
        rep = val["report"]
        reports[rid] = rep
        launch = val.get("launch") or {}
        ident = val.get("identity") or {}
        probe_versions.add(str(rep.get("probeVersion") or ""))
        psha = str(launch.get("probeSha256") or ident.get("probeAssemblySha256") or "").lower()
        if psha:
            probe_shas.add(psha)
    if len(probe_versions) != 1 or len(probe_shas) != 1:
        errors.append(f"probe identity not uniform: versions={sorted(probe_versions)} hashes={sorted(probe_shas)}")
    if expect_probe_sha and probe_shas != {expect_probe_sha.lower()}:
        errors.append(f"probe hash {sorted(probe_shas)} != expected {expect_probe_sha}")
    result["probe"] = {"versions": sorted(probe_versions), "sha256": sorted(probe_shas)}
    # M1 independent recomputation.
    segs = exp["schedule"]["segments"]
    for seg in segs:
        by_arm = {a: [] for a in ARMS}
        for spec in m1_specs:
            rid = spec["runId"]
            rep = reports.get(rid)
            if rep is None:
                continue
            d = os.path.join(root, str(exp["fixed"]["build"]), str(exp["fixed"]["scenario"]), str(rid))
            recs = ((rep.get("feedSummary") or {}).get("records") or [])
            data = _load_frames_ticks(d, rep, errors, rid)
            if data is None:
                continue
            by_arm[spec["arm"]].append(_recompute_m1(
                d, rep, spec, seg, data, recs, errors,
                V._parse_int((exp.get("fixed") or {}).get("feedIntervalTicks")) or 160))
        planned_reps = sorted({s.get("replicate") for s in m1_specs if s.get("arm") == "A"})
        if sorted(p["replicate"] for p in by_arm["A"]) != planned_reps or sorted(p["replicate"] for p in by_arm["B"]) != planned_reps:
            errors.append(f"segment {seg['name']}: replicate pairing incomplete/incorrect")
        pairs, med = _paired(by_arm["A"], by_arm["B"])
        if len(pairs) != len(planned_reps) or len(pairs) < MIN_PAIRS:
            errors.append(f"segment {seg['name']}: paired count {len(pairs)} != planned {len(planned_reps)}/{MIN_PAIRS}")
        result["m1"]["segments"][seg["name"]] = {
            "segment": seg,
            "A": {"processes": by_arm["A"], "aggregate": _aggregate_processes(by_arm["A"])},
            "B": {"processes": by_arm["B"], "aggregate": _aggregate_processes(by_arm["B"])},
            "paired": pairs,
            "pairedMedianDeltaBminusA": med,
        }
    # M1 per-run window diagnostics.
    diag = {}
    for spec in m1_specs:
        rid = spec["runId"]
        rep = reports.get(rid)
        if rep is None:
            continue
        d = os.path.join(root, str(exp["fixed"]["build"]), str(exp["fixed"]["scenario"]), str(rid))
        data = _load_frames_ticks(d, rep, [], rid)
        if data:
            diag[rid] = {"startTick": data["start"], "endTick": data["end"],
                         "ticks": len(data["ticks"]), "frames": len(data["frames"]),
                         "zeroTickFrames": data["zeroTickFrames"], "zeroTickWallMs": data["zeroTickWallMs"],
                         "windowSeconds": sum(f["interval_ms"] for f in data["frames"]) / 1000.0}
    result["m1"]["windowDiagnostics"] = diag
    # M2 conservation.
    for spec in m2_specs:
        rid = spec["runId"]
        rep = reports.get(rid)
        if rep is None:
            continue
        result["m2"][spec["arm"]] = {
            "runId": rid,
            "conservation": _m2_conservation(
                os.path.join(root, str(exp["fixed"]["build"]), str(exp["fixed"]["scenario"]), str(rid)),
                rep, spec, exp, errors),
        }
    result["pass"] = not errors
    result["errors"] = errors
    return _sanitize(result, root), root


def render_markdown(result):
    lines = [
        "# Revision-7 supplementary analysis over revision-6 S2 raw runs",
        "",
        f"- pass: `{result.get('pass')}` · errors: {len(result.get('errors') or [])}",
        f"- probe: `{result.get('probe', {}).get('versions')}` / `{result.get('probe', {}).get('sha256')}`",
        "",
        "Original revision-6 JSON/Markdown are unchanged; this is an independent recomputation. "
        "Facility/power spans are not claimable wall-clock savings; thresholds >25 ms facility and >100 ms frame are descriptive.",
        "",
        "## Rules",
        "",
    ]
    for k, v in (result.get("rules") or {}).items():
        lines.append(f"- **{k}**: {v}")
    if result.get("errors"):
        lines += ["", "## Errors", ""] + [f"- {e}" for e in result["errors"]]
    lines += ["", "## Per-process tail statistics by segment", ""]
    for sname, seg in (result.get("m1", {}).get("segments") or {}).items():
        lines += [f"### {sname}", "",
                  "| runId | arm | rep | ticks | facility mean/P50/P95/P99/max | >25 | power P50/P95/P99 | wall mean/P50/P95/P99/max | frame mean/P50/P95/P99/max | frame>100 | spikes | exFeed facility P50/P95/P99 | clean facility P50/P95/P99 | TPS |",
                  "| --- | --- | ---: | ---: | --- | ---: | --- | --- | --- | ---: | ---: | --- | --- | ---: |"]
        procs = []
        for arm in ARMS:
            procs += seg[arm]["processes"]
        for p in procs:
            m = p["metrics"]
            fac, pwr, wal = m["facility"], m["power"], m["wall"]
            fr = p["frame"]
            ex = p["sensitivity"]["ex_feed_neighbors"]["facility"]
            cl = p["sensitivity"]["clean_audit"]["facility"]
            def q(v):
                return "—" if v is None else f"{v:.3f}"
            lines.append(
                f"| {p['runId']} | {p['arm']} | {p['replicate']} | {p['ticks']}/{p['expectedTicks']} | "
                f"{q(fac['mean'])}/{q(fac['p50'])}/{q(fac['p95'])}/{q(fac['p99'])}/{q(fac['max'])} | {fac['aboveCount']} | "
                f"{q(pwr['p50'])}/{q(pwr['p95'])}/{q(pwr['p99'])} | {q(wal['mean'])}/{q(wal['p50'])}/{q(wal['p95'])}/{q(wal['p99'])}/{q(wal['max'])} | "
                f"{q(fr['mean'])}/{q(fr['p50'])}/{q(fr['p95'])}/{q(fr['p99'])}/{q(fr['max'])} | {fr['aboveCount']} | {p['spikeCount']} | "
                f"{q(ex['p50'])}/{q(ex['p95'])}/{q(ex['p99'])} | {q(cl['p50'])}/{q(cl['p95'])}/{q(cl['p99'])} | {q(p['tps'])} |")
        lines += ["", "Paired deltas (B−A) per replicate:", "",
                  "| replicate | facility P50/P95/P99/mean/above25 Δ | wall P50/P95/P99 Δ | frame P50/P95/P99/over100 Δ | spikes Δ | exFeed facility P50/P95/P99 Δ | clean facility P50/P95/P99 Δ | TPS Δ |",
                  "| ---: | --- | --- | --- | ---: | --- | --- | ---: |"]
        for pair in seg["paired"]:
            d = pair["deltaBminusA"]
            def dq(k):
                return "—" if d.get(k) is None else f"{d[k]:+.3f}"
            lines.append(
                f"| {pair['replicate']} | {dq('facilityP50')}/{dq('facilityP95')}/{dq('facilityP99')}/{dq('facilityMean')}/{dq('facilityAbove25')} | "
                f"{dq('wallP50')}/{dq('wallP95')}/{dq('wallP99')} | {dq('frameP50')}/{dq('frameP95')}/{dq('frameP99')}/{dq('frameOver100')} | {dq('spikeCount')} | "
                f"{dq('exFeedFacilityP50')}/{dq('exFeedFacilityP95')}/{dq('exFeedFacilityP99')} | {dq('cleanFacilityP50')}/{dq('cleanFacilityP95')}/{dq('cleanFacilityP99')} | {dq('tps')} |")
        lines.append("")
    lines += ["## Spikes (>25 ms facility) and frame neighbors", ""]
    for sname, seg in (result.get("m1", {}).get("segments") or {}).items():
        for arm in ARMS:
            for p in seg[arm]["processes"]:
                if p["spikes"]:
                    lines.append(f"- `{p['runId']}` {sname}: {p['spikeCount']} spikes at ticks {p['spikeTicks']} "
                                 f"(ex-feed/neighbors {p['spikesExFeedNeighborsCount']}, ex-feed frame>100 {p['spikesExFeedWithFrameOver100']}, "
                                 f"mod60={sorted(set(s['phaseMod60'] for s in p['spikes']))})")
                    for s in p["spikes"][:3]:
                        fr = s["frame"]
                        lines.append(f"  - tick {s['tick']} fac={s['facilityMs']:.3f} wall={s['wallMs']:.3f} frame#{fr['frameIndex']} "
                                     f"interval={fr['intervalMs']:.3f} prev={fr['prevFrame']} next={fr['nextFrame']}")
    lines += ["", "## M2 four-planet conservation", ""]
    for arm in ARMS:
        m2 = (result.get("m2") or {}).get(arm)
        if not m2:
            continue
        c = m2.get("conservation") or {}
        lines.append(f"- Arm {arm} (`{m2.get('runId')}`): violations={c.get('violationCount')} checks={c.get('checks')} "
                     f"scanMsSum={c.get('scanMsSum')} feedDurationMsSum={c.get('feedDurationMsSum')}")
    return "\n".join(lines) + "\n"


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True)
    ap.add_argument("--experiment", required=True)
    ap.add_argument("--probe-sha")
    ap.add_argument("--out", required=True)
    ap.add_argument("--markdown-out")
    a = ap.parse_args(argv)
    res, root = analyze(a.root, a.experiment, a.probe_sha)
    res = _sanitize(res, root)
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    tmp = a.out + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(res, f, indent=2, ensure_ascii=False)
    os.replace(tmp, a.out)
    if a.markdown_out:
        os.makedirs(os.path.dirname(os.path.abspath(a.markdown_out)), exist_ok=True)
        with open(a.markdown_out, "w", encoding="utf-8") as f:
            f.write(render_markdown(res))
    print(json.dumps({"pass": res["pass"], "errors": len(res["errors"])}, ensure_ascii=False))
    return 0 if res["pass"] else 1


if __name__ == "__main__":
    sys.exit(main())
