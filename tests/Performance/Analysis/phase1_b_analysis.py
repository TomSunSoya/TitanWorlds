#!/usr/bin/env python3
"""Offline B-row analysis for Titan Worlds 1.1.5 phase-1 revision 4.

Reads validated raw run directories (read-only), computes full/grouped frame
statistics, frame buckets, feed adjacency, tick-10800 scenario spikes, M2
checkpoint flows and worker-boundary snapshots. No machine paths are emitted.
"""
from __future__ import annotations

import argparse
import csv
import glob
import json
import math
import os
import sys
from collections import defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import perf115_analysis as A
import perf115_validation_v2 as V
import phase1_report as R


def pct(vals, p):
    return V._p95(vals) if p == 0.95 else (V._p99(vals) if p == 0.99 else V._median(vals))


def stats(vals):
    vals = [v for v in vals if v is not None and math.isfinite(v)]
    if not vals:
        return None
    return {"n": len(vals), "mean": sum(vals) / len(vals), "p50": V._median(vals),
            "p95": V._p95(vals), "p99": V._p99(vals), "max": max(vals)}


def bucket_name(event):
    ev = str(event or "").strip()
    if "feed" in ev and "check" in ev:
        return "feed+check"
    if "feed" in ev:
        return "feed"
    if "check" in ev:
        return "check"
    return "normal"


def tif_bucket(n):
    return str(n) if n <= 4 else "5plus"


def prev_bucket(v):
    if v is None:
        return "first"
    if v <= 33.3333333333:
        return "le33"
    if v <= 100.0:
        return "33to100"
    return "gt100"


def load_frames(run_dir, rep):
    frames = []
    for w in rep.get("windows") or []:
        name = w.get("name")
        p = os.path.join(run_dir, name + ".frames.csv")
        if not os.path.isfile(p):
            continue
        with open(p, newline="", encoding="utf-8-sig") as f:
            rows = list(csv.DictReader(f))
        prev = None
        for r in rows:
            iv = V._parse_float(r.get("interval_ms"))
            if iv is None or not math.isfinite(iv):
                continue
            ev = str(r.get("event") or "")
            frames.append({"runId": rep.get("runId"), "window": name,
                           "frameIndex": V._parse_int(r.get("frame_index")),
                           "intervalMs": iv, "ticksInFrame": V._parse_int(r.get("ticks_in_frame")) or 0,
                           "event": ev, "category": bucket_name(ev), "prevMs": prev,
                           "prevBucket": prev_bucket(prev)})
            prev = iv
    return frames


def load_ticks(run_dir, rep):
    rows_all = []
    for w in rep.get("windows") or []:
        name = w.get("name")
        p = os.path.join(run_dir, name + ".ticks.csv")
        if not os.path.isfile(p):
            continue
        with open(p, newline="", encoding="utf-8-sig") as f:
            for r in csv.DictReader(f):
                tick = V._parse_int(r.get("tick"))
                if tick is None:
                    continue
                row = {"window": name, "tick": tick, "wallMs": V._parse_float(r.get("wall_ms")),
                       "event": r.get("event") or ""}
                for c in V.M1_METRIC_COLUMNS:
                    row[c] = V._parse_float(r.get(c))
                rows_all.append(row)
    return rows_all


def group_entry_info(rep):
    cfg = rep.get("config") or {}
    const = {"build": rep.get("build"), "scenario": rep.get("scenario"), "mode": rep.get("mode"),
             "requestedWorkers": cfg.get("requestedWorkers"), "width": cfg.get("expectedWidth", cfg.get("width")),
             "height": cfg.get("expectedHeight", cfg.get("height")), "cameraPreset": cfg.get("cameraPreset"),
             "feedMode": cfg.get("feedMode"), "feedIntervalTicks": cfg.get("feedIntervalTicks"),
             "primeFeed": bool(cfg.get("primeFeed")),
             "diagnosticSmeltConflict": bool(cfg.get("diagnosticSmeltConflict")),
             "disableNativeCounters": bool(cfg.get("disableNativeCounters")),
             "disableMetricRead": bool(cfg.get("disableMetricRead")),
             "disableResources": bool(cfg.get("disableResources"))}
    for key in ("feedClearDuringPause", "feedStopTick", "feedResumeTick"):
        if key in cfg and cfg.get(key) is not None:
            const[key] = cfg.get(key)
    return const


def group_label_const(g):
    # Use every normalized constant dimension so incompatible resolutions, cameras,
    # feed schedules, worker settings and disable flags never pool together.
    keys = ("build", "scenario", "mode", "requestedWorkers", "width", "height",
            "cameraPreset", "feedMode", "feedIntervalTicks", "primeFeed",
            "diagnosticSmeltConflict", "disableNativeCounters", "disableMetricRead",
            "disableResources")
    keys = keys + tuple(k for k in ("feedClearDuringPause", "feedStopTick", "feedResumeTick") if k in g)
    return "|".join(f"{k}={g.get(k)}" for k in keys)


def analyze(root, plan_paths, excluded_path=None, allow_legacy=False, probe_builds=None):
    root = os.path.abspath(root)
    excl = {}
    if excluded_path and os.path.isfile(excluded_path):
        excl = V.load_json(excluded_path) or {}
    plans = []
    for pp in plan_paths or []:
        plans.append(pp if isinstance(pp, dict) else V.load_json(pp))
    exp = {}
    for p in plans:
        for e in V.canonical_plan(p)["runs"]:
            exp[e["runId"]] = p
    if probe_builds is not None:
        manifests = probe_builds
    else:
        manifest_path = os.path.join(root, "probe-builds.json")
        manifests = V.load_json(manifest_path) if os.path.isfile(manifest_path) else None
    runs = []
    for rd in sorted(glob.glob(os.path.join(root, "*", "*", "*"))):
        if not os.path.isdir(rd):
            continue
        rid = os.path.basename(rd)
        if rid in excl or (exp and rid not in exp):
            continue
        val = A.validate_run_dir(rd, expected_plan=exp.get(rid), probe_manifest=manifests,
                                 strict=not allow_legacy, allow_legacy=allow_legacy)
        if val["errors"]:
            runs.append({"runId": rid, "errors": val["errors"], "valid": False})
            continue
        rep = val["report"]
        runs.append({"runId": rid, "dir": rd, "report": rep, "valid": True})
    groups = defaultdict(list)
    for r in runs:
        if not r.get("valid"):
            continue
        g = group_entry_info(r["report"])
        groups[group_label_const(g)].append(r)
    out_groups = {}
    tick10800 = {}
    boundaries = {}
    for gname, members in sorted(groups.items()):
        all_frames = []
        proc_summary = []
        task_metric_vals = defaultdict(list)
        for r in members:
            rd = r["dir"]; rep = r["report"]
            frames = load_frames(rd, rep)
            all_frames.extend(frames)
            ticks = load_ticks(rd, rep)
            # per-process window medians -> process median (same convention as analyzer)
            wins = rep.get("windows") or []
            per_win = []
            for w in wins:
                per_win.append({
                    "fps": V._parse_float(w.get("fps")), "tps": V._parse_float(w.get("tps")),
                    "frameP95Ms": V._parse_float(w.get("frameP95Ms")),
                    "frameP99Ms": V._parse_float(w.get("frameP99Ms")),
                    "frameMaxMs": V._parse_float(w.get("frameMaxMs")),
                    "frameP50Ms": V._parse_float(w.get("frameP50Ms")),
                    "tickP50Ms": V._parse_float(w.get("tickP50Ms")),
                    "tickP95Ms": V._parse_float(w.get("tickP95Ms")),
                    "ticksPerFrame": V._parse_float(w.get("ticksPerFrame")),
                })
            pmed = {}
            for k in ("fps", "tps", "frameP50Ms", "frameP95Ms", "frameP99Ms", "frameMaxMs",
                      "tickP50Ms", "tickP95Ms", "ticksPerFrame"):
                vals = [x[k] for x in per_win if x[k] is not None]
                if vals:
                    pmed[k] = V._median(vals)
            proc_summary.append({"runId": r["runId"], "processMedian": pmed})
            for t in ticks:
                for c in V.M1_METRIC_COLUMNS:
                    if t.get(c) is not None and t[c] >= 0:
                        task_metric_vals[c].append(t[c])
                if t["tick"] == 10800:
                    tick10800.setdefault(gname, []).append({
                        "runId": r["runId"], "window": t["window"], "wallMs": t["wallMs"],
                        "m_Scenario": t.get("m_Scenario"), "w_FactoryFacility": t.get("w_FactoryFacility"),
                        "w_FactoryPowerSystem": t.get("w_FactoryPowerSystem"),
                        "m_GalacticTransport": t.get("m_GalacticTransport"),
                        "m_DysonSphereBeforeTick": t.get("m_DysonSphereBeforeTick"),
                        "m_Statistics": t.get("m_Statistics"), "event": t["event"]})
            # worker boundary snapshots
            m = rep.get("measurements") or {}
            for k, v in m.items():
                if k.startswith("workers.boundary.") and isinstance(v, dict):
                    workers = v.get("workers") or []
                    boundaries.setdefault(gname, []).append({
                        "runId": r["runId"], "boundary": k,
                        "enabled": v.get("enabledWorkerThreadCount"),
                        "workerThreadCount": v.get("workerThreadCount"),
                        "workersRunningValues": [w.get("running") for w in workers],
                        "runningCount": sum(1 for w in workers if w.get("running", 0) != 0),
                        "processorIndices": [w.get("runningProcessor") for w in workers],
                    })
        # group stats
        def agg_proc(key):
            vals = [p["processMedian"].get(key) for p in proc_summary if p["processMedian"].get(key) is not None]
            if not vals:
                return None
            return {"median": V._median(vals), "min": min(vals), "max": max(vals), "values": vals}
        buckets = {}
        for dim, fn in (("event", lambda f: f["category"]),
                        ("ticksInFrame", lambda f: tif_bucket(f["ticksInFrame"])),
                        ("prevFrame", lambda f: f["prevBucket"])):
            by = defaultdict(list)
            for f in all_frames:
                by[fn(f)].append(f["intervalMs"])
            buckets[dim] = {k: stats(v) for k, v in sorted(by.items())}
        # event/ticks cross bucket
        cross = defaultdict(list)
        for f in all_frames:
            cross[f["category"] + "|" + tif_bucket(f["ticksInFrame"])].append(f["intervalMs"])
        buckets["event_ticks"] = {k: stats(v) for k, v in sorted(cross.items())}
        task_stats = {c: stats(vals) for c, vals in task_metric_vals.items() if vals}
        all_frame_stats = stats([f["intervalMs"] for f in all_frames])
        frame_max_two_level = (agg_proc("frameMaxMs") or {}).get("median")
        feed_durations = []
        for r in members:
            fs = ((r["report"].get("measurements") or {}).get("feedSummary") or (r["report"].get("feedSummary") or {}))
            for fr in (fs.get("records") or []):
                d = V._parse_float(fr.get("durationMs"))
                if d is not None:
                    feed_durations.append(d)
        out_groups[gname] = {
            "processCount": len(members), "runIds": [r["runId"] for r in members],
            "windowCount": sum(len(r["report"].get("windows") or []) for r in members),
            "frameCount": len(all_frames),
            "metrics": {k: agg_proc(k) for k in ("fps", "tps", "frameP50Ms", "frameP95Ms", "frameP99Ms",
                                                  "frameMaxMs", "tickP50Ms", "tickP95Ms", "ticksPerFrame")},
            "allFrames": all_frame_stats,
            "frameMaxAllRawMs": all_frame_stats["max"] if all_frame_stats else None,
            "frameMaxTwoLevelMedianMs": frame_max_two_level,
            "buckets": buckets,
            "taskMetrics": task_stats,
            "feedDurationMs": stats(feed_durations),
            "perProcess": proc_summary,
        }
    # M2 observations
    m2_runs = []
    for r in runs:
        if not r.get("valid") or r["report"].get("mode") != "M2":
            continue
        rep = r["report"]; rd = r["dir"]
        scans = []
        p = os.path.join(rd, "m2-scans.csv")
        if os.path.isfile(p):
            with open(p, newline="", encoding="utf-8-sig") as f:
                scans = list(csv.DictReader(f))
        checkpoints = []
        cp = os.path.join(rd, "m2-checkpoints.csv")
        if os.path.isfile(cp):
            with open(cp, newline="", encoding="utf-8-sig") as f:
                rows = list(csv.DictReader(f))
            by_tick = defaultdict(lambda: {"rows": 0, "active": 0, "cycles": 0, "produced": 0,
                                           "powerRequiredW": 0.0, "energyRequiredW": 0.0,
                                           "energyServedW": 0.0, "energyCapacityW": 0.0, "energyStoredJ": 0.0,
                                           "boxSlots": 0, "assemblerBuffers": ""})
            for cr in rows:
                tk = V._parse_int(cr.get("tick"))
                if tk is None:
                    continue
                b = by_tick[tk]
                b["rows"] += 1
                b["active"] += V._parse_int(cr.get("active")) or 0
                b["cycles"] += V._parse_int(cr.get("cycles")) or 0
                b["produced"] += V._parse_int(cr.get("produced_sum")) or 0
                b["powerRequiredW"] += V._parse_float(cr.get("power_required_w")) or 0.0
                b["energyRequiredW"] += V._parse_float(cr.get("power_energy_required_w")) or 0.0
                b["energyServedW"] += V._parse_float(cr.get("power_energy_served_w")) or 0.0
                b["energyCapacityW"] += V._parse_float(cr.get("power_energy_capacity_w")) or 0.0
                b["energyStoredJ"] += V._parse_float(cr.get("power_energy_stored")) or 0.0
                b["boxSlots"] += V._parse_int(cr.get("box_slots")) or 0
                if cr.get("assembler_buffers"):
                    b["assemblerBuffers"] += ("|" if b["assemblerBuffers"] else "") + cr["assembler_buffers"]
            checkpoints = [dict(tick=t, **v) for t, v in sorted(by_tick.items())]
        save = (rep.get("measurements") or {}).get("save")
        cold = (rep.get("measurements") or {}).get("coldLoad")
        m2_ck = os.path.join(rd, "m2-checkpoints.csv")
        goal_after = (rep.get("measurements") or {}).get("goal.afterLoad")
        world_goal = ((rep.get("measurements") or {}).get("world") or {}).get("goal")
        m2_runs.append({
            "runId": r["runId"], "build": rep.get("build"), "scenario": rep.get("scenario"),
            "scanCount": len(scans), "checkpointTickCount": len(checkpoints), "timeline": checkpoints,
            "checkpointSha256": R.sha256(m2_ck) if os.path.isfile(m2_ck) else None,
            "save": R.strip_paths(save), "coldLoad": R.strip_paths(cold),
            "worldTick": ((rep.get("measurements") or {}).get("world") or {}).get("gameTick"),
            "readyTick": (rep.get("measurements") or {}).get("readyTick"),
            "goalAfterLoadActiveCount": len(goal_after.get("active") or []) if isinstance(goal_after, dict) else None,
            "worldGoalActiveCount": len(world_goal.get("active") or []) if isinstance(world_goal, dict) else None,
            "goalSnapshotTiming": "pre-warmup (goal.afterLoad and world.goal are recorded before warmup; no end-of-run goal snapshot)",
        })
    return R.strip_paths({
        "schema": "titanworlds-perf115-b-analysis-v1",
        "rootVerifiedRuns": sum(1 for r in runs if r.get("valid")),
        "invalidRuns": [{"runId": r["runId"], "errors": r.get("errors")} for r in runs if not r.get("valid")],
        "groups": out_groups,
        "tick10800": tick10800,
        "workerBoundaries": boundaries,
        "m2Runs": m2_runs,
    })


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--root", required=True)
    p.add_argument("--plan", action="append", required=True)
    p.add_argument("--excluded")
    p.add_argument("--allow-legacy", action="store_true")
    p.add_argument("--output", required=True)
    a = p.parse_args()
    res = analyze(a.root, a.plan, a.excluded, a.allow_legacy)
    with open(a.output, "w", encoding="utf-8") as f:
        json.dump(res, f, indent=2)
    print(json.dumps({"groups": len(res["groups"]), "verifiedRuns": res["rootVerifiedRuns"],
                      "invalidRuns": len(res["invalidRuns"])}))
    return 0 if not res["invalidRuns"] else 1


if __name__ == "__main__":
    sys.exit(main())
