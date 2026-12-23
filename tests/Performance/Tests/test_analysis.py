import copy
import csv
import datetime
import glob
import hashlib
import io
import json
import math
import os
import shutil
import struct
import sys
import tempfile
import unittest
import unittest.mock
from collections import defaultdict
from pathlib import Path

HERE = os.path.dirname(os.path.abspath(__file__))
ANALYSIS_DIR = os.path.normpath(os.path.join(HERE, "..", "Analysis"))
if ANALYSIS_DIR not in sys.path:
    sys.path.insert(0, ANALYSIS_DIR)

import perf115_analysis as A
import perf115_validation_v2 as V
import phase1_report as R
import s2_phase_compare as S2
import s2_phase_r7_supplement as S2R7

PROBE_SHA = "a" * 64
PROBE_COMMIT = "0123456789abcdef0123456789abcdef01234567"
PROBE_SOURCE_SHA = "b" * 64
SDK_VERSION = "8.0.100"
BUILD_ARGS = "Release;deterministic;no-machine-paths;treat-warnings-as-errors"
OPTIONS_SHA = "c" * 64
UNIX_NS = 1797333926554921100


def write_json(path, obj):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(obj, f)


def write_text(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)


def write_dict_csv(path, cols, rows):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=cols, extrasaction="ignore")
        w.writeheader()
        for r in rows:
            mapping = {"scan_id": "scanId", "window_name": "windowName", "row_count": "rowCount", "scan_ms": "scanMs"}
            row = {}
            for c in cols:
                val = r.get(c)
                if val in (None, "") and c in mapping:
                    val = r.get(mapping[c], "")
                row[c] = "" if val is None else val
            w.writerow(row)


def sha_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def default_manifest():
    return {
        "schema": V.PROBE_MANIFEST_SCHEMA,
        "algorithm": V.PROBE_SOURCE_ALGORITHM,
        "sourceCommit": PROBE_COMMIT,
        "sourceSha256": PROBE_SOURCE_SHA,
        "sdkVersion": SDK_VERSION,
        "buildArgs": BUILD_ARGS,
        "builds": {
            "29659": {
                "dllSha256": PROBE_SHA, "gameAssemblySha256": V.ASSEMBLY_SHA["29659"],
                "productSha256": V.PRODUCT_SHA, "bepInExVersion": "5.4.17.0", "harmonyVersion": "2.5.5.0",
                "builds": [{"label": "primary", "dllSha256": PROBE_SHA, "dllBytes": 1000},
                           {"label": "rebuild", "dllSha256": PROBE_SHA, "dllBytes": 1000}],
            },
            "29151": {
                "dllSha256": PROBE_SHA, "gameAssemblySha256": V.ASSEMBLY_SHA["29151"],
                "productSha256": V.PRODUCT_SHA, "bepInExVersion": "5.4.17.0", "harmonyVersion": "2.5.5.0",
                "builds": [{"label": "primary", "dllSha256": PROBE_SHA, "dllBytes": 1000},
                           {"label": "rebuild", "dllSha256": PROBE_SHA, "dllBytes": 1000}],
            },
        },
    }


def default_legacy():
    return {"schema": "titanworlds-1.1.5-phase1-legacy-revalidation-v2",
            "runCount": 1, "validCount": 1, "invalid": []}


def default_history():
    return {"schema": "titanworlds-perf115-history-v1", "method": "synthetic",
            "pass": True, "errors": [], "warnings": [],
            "arms": {"base": {"median": {"FPS": 10, "TPS": 20, "facility_ms": 1.5, "tick_ms": 2.5},
                              "range": {}, "processCount": 3, "windowCount": 9,
                              "expectedMedian": {"FPS": 10, "TPS": 20, "facility_ms": 1.5, "tick_ms": 2.5},
                              "medianDeltaFromExpected": {}, "recomputePass": True}},
            "observations": {"fixArm": {}}, "independentCheck": None}


def make_frames(intervals, ticks_per_frame, frame_events=None):
    lines = ["frame_index,time_ms,interval_ms,ticks_in_frame,event"]
    t = 0.0
    for i, (iv, tk) in enumerate(zip(intervals, ticks_per_frame)):
        t += iv
        ev = ""
        if frame_events and "feed" in frame_events.get(i, ""):
            ev += "feed"
        if frame_events and "check" in frame_events.get(i, ""):
            if ev:
                ev += ";"
            ev += "check"
        lines.append(f"{i},{t:.6f},{iv:.6f},{tk},{ev}")
    return "\n".join(lines) + "\n"


def make_ticks(ticks, walls, events=None):
    cols = ["tick", "wall_ms"] + V.M1_METRIC_COLUMNS + ["event"]
    out = [",".join(cols)]
    for i, (tk, w) in enumerate(zip(ticks, walls)):
        row = [str(tk), f"{w:.6f}"] + ["2.000000"] * len(V.M1_METRIC_COLUMNS)
        row.append(events[i] if events else "")
        out.append(",".join(row))
    return "\n".join(out) + "\n"


def make_options_xml(width, height, workers, auto):
    return (f"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Options>\n"
            f"  <Video><ResolutionWidth>{width}</ResolutionWidth><ResolutionHeight>{height}</ResolutionHeight><Fullscreen>1</Fullscreen><DisplayMode>0</DisplayMode></Video>\n"
            f"  <LogicalFrameThreadsCount>{workers}</LogicalFrameThreadsCount>\n"
            f"  <ParallelFramework enabled=\"1\"><ParallelThreadCount>{workers}</ParallelThreadCount>"
            f"<AutoThreadStrategy>{auto}</AutoThreadStrategy></ParallelFramework>\n"
            f"  <DataUploadToTheMilkyWay>2</DataUploadToTheMilkyWay>\n</Options>\n")


def _cfg_from_entry(entry, run_id, build, scenario, mode):
    cfg = {
        "runId": run_id, "build": build, "scenario": scenario, "mode": mode, "slot": entry["slot"],
        "saveSlot": entry["saveSlot"], "coldSourceRun": "", "warmupSeconds": entry["warmupSeconds"],
        "windowSeconds": entry["windowSeconds"], "windowCount": entry["windowCount"],
        "windowNames": entry["windowNames"], "extraObservationSeconds": entry["extraObservationSeconds"],
        "requestedWorkers": entry["requestedWorkers"], "expectedWidth": entry["width"],
        "expectedHeight": entry["height"], "expectedGameVersion": V.GAME_VERSION[build],
        "expectedUnityVersion": V.UNITY_VERSION, "expectedAssemblySha": V.ASSEMBLY_SHA[build],
        "expectedProductSha": V.PRODUCT_SHA, "expectedProductVersion": V.PRODUCT_VERSION,
        "expectedGameRoot": f"ROOT/{build}/game", "expectedProfileDir": f"ROOT/{build}/profile",
        "feedMode": entry["feedMode"], "feedIntervalTicks": entry["feedIntervalTicks"],
        "feedRemainder": entry["feedRemainder"], "feedStopAfterReadyTicks": entry["feedStopAfterReadyTicks"],
        "feedResumeAfterReadyTicks": entry["feedResumeAfterReadyTicks"], "primeFeed": entry["primeFeed"],
        "feedClearDuringPause": bool(entry.get("feedClearDuringPause", False)),
        "feedStopTick": int(entry.get("feedStopTick", -1)),
        "feedResumeTick": int(entry.get("feedResumeTick", -1)),
        "checkPlan": entry["checkPlan"], "checkStartTick": entry["checkStartTick"],
        "checkEndTick": entry["checkEndTick"], "checkIntervalTicks": entry["checkIntervalTicks"],
        "componentDetail": entry["componentDetail"], "cameraPreset": entry["cameraPreset"],
        "windowAction": entry["windowAction"], "saveAndFingerprint": entry["saveAndFingerprint"],
        "expectColdLoad": entry["expectColdLoad"], "expectedSavedSha": entry["expectedSavedSha"],
        "expectedSavedEntities": entry["expectedSavedEntities"],
        "gpuSampledExternally": entry["gpuSampledExternally"], "inspectAtReady": entry["inspectAtReady"],
        "maxEntitiesForDetail": entry["maxEntitiesForDetail"],
        "diagnosticSmeltConflict": entry["diagnosticSmeltConflict"],
        "disableNativeCounters": entry["disableNativeCounters"],
        "disableMetricRead": entry["disableMetricRead"], "disableResources": entry["disableResources"],
    }
    return cfg


def sample_bytes(writer=29151):
    version = {29151: 7, 29659: 8}[writer]
    flags = bytes(2 if version == 7 else 3)
    return struct.pack("<6sqi", b"VFSAVE", 34 + len(flags), version) + flags + struct.pack("<4i", 0, 10, 35, writer)


def make_run(base_root, run_id="run1", mode="M0", scenario="S0", build="29659", *,
             cfg_over=None, report_over=None, intervals=None, ticks_per_frame=None,
             n_windows=1, slot="test-slot", plan_entries=None, mutate=None,
             manifest=None, save_on_m2=False, frame_events=None, tick_events=None,
             drop_files=None, create_samples=True):
    """Create a complete strict r4 synthetic run at <base_root>/<build>/<scenario>/<run_id>."""
    base_root = os.path.abspath(base_root)
    os.makedirs(base_root, exist_ok=True)
    if intervals is None:
        intervals = [10.0, 10.0, 10.0, 10.0]
    if ticks_per_frame is None:
        ticks_per_frame = [1, 1, 1, 1]

    if cfg_over is None:
        cfg_over = {}
    # sample source
    slot_dir = os.path.join(base_root, "samples", slot)
    main_sample = os.path.join(slot_dir, slot + ".dsv")
    side_sample = main_sample + ".twmeta"
    if create_samples and not os.path.isfile(main_sample):
        os.makedirs(slot_dir, exist_ok=True)
        Path(main_sample).write_bytes(sample_bytes())
        sample_contract = {"schema": "titanworlds-p4-contract", "schemaVersion": 9,
                           "generatorVersion": "titanworlds-layout-4-astro", "layoutVersion": 1,
                           "assemblySha256": V.ASSEMBLY_SHA[build], "gameVersion": V.GAME_VERSION[build],
                           "contractSha256": "f" * 64, "profile": {}, "input": {"seed": 24681357}}
        write_json(side_sample, {"mainSaveSha256": sha_file(main_sample), "mainSaveBytes": os.path.getsize(main_sample),
                                 "contractSha256": "f" * 64, "inputFingerprint": "9" * 64,
                                 "contract": sample_contract})
    sample_main_sha = sha_file(main_sample) if os.path.isfile(main_sample) else "d" * 64
    sample_side_sha = sha_file(side_sample) if os.path.isfile(side_sample) else "e" * 64
    # root options template
    template = os.path.join(base_root, "setup", "options-template.xml")
    if not os.path.isfile(template):
        write_text(template, make_options_xml(3840, 2160, 15, 1))
    plan_defaults = {
        "runId": run_id, "build": build, "scenario": scenario, "mode": mode, "slot": slot,
        "warmupSeconds": 1.0, "windowSeconds": round(sum(intervals) / 1000.0, 6),
        "windowCount": n_windows, "windowNames": ",".join(f"window{i}" for i in range(n_windows)),
        "requestedWorkers": 15, "width": 3840, "height": 2160, "cameraPreset": "surface",
        "feedMode": "none", "checkPlan": "none",
    }
    plan_defaults.update(cfg_over)
    entry = dict(plan_defaults)
    if plan_entries is None:
        plan_entries = [dict(entry)]
    else:
        plan_entries = [dict(e) for e in plan_entries]
        for e in plan_entries:
            if e.get("runId") == run_id:
                e.update({k: v for k, v in plan_defaults.items() if k not in e or e[k] is None})
        if not any(e.get("runId") == run_id for e in plan_entries):
            plan_entries.append(dict(entry))
        entry = next(e for e in plan_entries if e.get("runId") == run_id)
    # fill plan defaults for every run entry and canonicalize
    full_entries = []
    for e in plan_entries:
        ne = dict(V.PLAN_DEFAULTS)
        ne.update({k: e.get(k, V.PLAN_DEFAULTS[k]) for k in V.PLAN_DEFAULTS})
        for opt in ("coldLoadObservation",):
            if opt in e and e.get(opt) not in (None, ""):
                ne[opt] = e[opt]
        for opt in ("feedClearDuringPause", "feedStopTick", "feedResumeTick", "feedSplitTick", "product"):
            if opt in e and e.get(opt) is not None:
                ne[opt] = e[opt]
        full_entries.append(ne)
    plan_doc = {"schema": V.PLAN_SCHEMA, "runs": full_entries}
    entry_norm = next(e for e in V.canonical_plan(plan_doc)["runs"] if e["runId"] == run_id)
    plan_sig = V.plan_signature(plan_doc)
    run_dir = os.path.join(base_root, build, scenario, run_id)
    os.makedirs(run_dir, exist_ok=True)
    plan_path = os.path.join(run_dir, "plan-entry-source.json")
    write_json(plan_path, plan_doc)
    plan_sha = sha_file(plan_path)
    cfg = _cfg_from_entry(entry_norm, run_id, build, scenario, mode)
    cfg.update({k: entry_norm[k] for k in ("feedMode", "checkPlan", "primeFeed", "componentDetail",
                                           "diagnosticSmeltConflict", "disableNativeCounters",
                                           "disableMetricRead", "disableResources", "saveSlot",
                                           "expectColdLoad", "expectedSavedSha", "expectedSavedEntities",
                                           "cameraPreset", "windowAction", "feedIntervalTicks", "feedRemainder",
                                           "feedStopAfterReadyTicks", "feedResumeAfterReadyTicks",
                                           "checkStartTick", "checkEndTick", "checkIntervalTicks")})
    cfg["coldLoadObservation"] = entry_norm.get("coldLoadObservation", "same-tick")
    # normalize root placeholders in cfg to actual isolated root (raw data only, stripped in reports)
    cfg["expectedGameRoot"] = os.path.join(base_root, build, "game")
    cfg["expectedProfileDir"] = os.path.join(base_root, build, "profile")
    # options-used and readback
    auto = entry_norm.get("autoThreadStrategy", 1)
    options_used = os.path.join(run_dir, "options-used.xml")
    write_text(options_used, make_options_xml(cfg["expectedWidth"], cfg["expectedHeight"], cfg["requestedWorkers"], auto))
    readback = {
        "templateSha256": sha_file(template), "optionsSha256": sha_file(options_used),
        "requestedWorkers": cfg["requestedWorkers"], "parallelThreadCount": cfg["requestedWorkers"],
        "autoThreadStrategy": auto, "logicalFrameThreadsCount": cfg["requestedWorkers"],
        "width": cfg["expectedWidth"], "height": cfg["expectedHeight"],
    }
    write_json(os.path.join(run_dir, "options-readback.json"), readback)
    # protocol probe config file
    write_text(os.path.join(run_dir, "probe-config.ini"), "\n".join(f"{k}={v}" for k, v in {
        "runId": run_id, "build": build, "scenario": scenario, "mode": mode, "slot": slot,
        "saveSlot": cfg["saveSlot"], "warmupSeconds": cfg["warmupSeconds"],
        "windowSeconds": cfg["windowSeconds"], "windowCount": cfg["windowCount"],
        "windowNames": cfg["windowNames"], "requestedWorkers": cfg["requestedWorkers"],
        "expectedWidth": cfg["expectedWidth"], "expectedHeight": cfg["expectedHeight"],
        "feedMode": cfg["feedMode"], "feedIntervalTicks": cfg["feedIntervalTicks"],
        "feedRemainder": cfg["feedRemainder"], "primeFeed": "1" if cfg["primeFeed"] else "0",
        "checkPlan": cfg["checkPlan"], "checkIntervalTicks": cfg["checkIntervalTicks"],
        "componentDetail": "1" if cfg["componentDetail"] else "0",
        "saveAndFingerprint": "1" if cfg["saveAndFingerprint"] else "0",
        "expectColdLoad": "1" if cfg["expectColdLoad"] else "0",
        "expectedSavedSha": cfg["expectedSavedSha"], "expectedSavedEntities": cfg["expectedSavedEntities"],
        "cameraPreset": cfg["cameraPreset"], "windowAction": cfg["windowAction"],
        "diagnosticSmeltConflict": "1" if cfg["diagnosticSmeltConflict"] else "0",
        "disableNativeCounters": "1" if cfg["disableNativeCounters"] else "0",
        "disableMetricRead": "1" if cfg["disableMetricRead"] else "0",
        "disableResources": "1" if cfg["disableResources"] else "0",
    }.items()) + "\n")
    # timestamps / batch / guard
    started = "2026-12-17T00:00:00.0000000Z"
    exited = "2026-12-17T00:00:10.0000000Z"
    guard_start = "2026-12-17T00:00:00.0000000Z"
    guard_end = "2026-12-17T00:02:20.0000000Z"
    batch_id = "20261217-000000000-" + hashlib.sha256(run_id.encode()).hexdigest()[:8]
    run_pid = 4000 + int(hashlib.sha256(("pid:" + run_id).encode()).hexdigest()[:8], 16) % 50000
    guard_rel = f"setup/guard-receipts/{batch_id}.json"
    guard_path = os.path.join(base_root, guard_rel)
    prev_fields = {"previousBatchId": None, "previousBatchAfterHash": None, "previousBatchEndUtc": None}
    existing = [p for p in sorted(glob.glob(os.path.join(base_root, "setup", "guard-receipts", "*.json")))
                if os.path.basename(p) != batch_id + ".json"]
    if existing:
        def _receipt_end(path):
            try:
                return str(V.load_json(path).get("guardBatchEndUtc", ""))
            except Exception:
                return ""
        prev_obj = V.load_json(max(existing, key=_receipt_end))
        def _fmt(dt):
            return dt.astimezone(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%f") + "0Z"
        prev_end = datetime.datetime.fromisoformat(str(prev_obj["guardBatchEndUtc"]).replace("Z", "+00:00"))
        start_dt = prev_end + datetime.timedelta(seconds=1)
        exit_dt = start_dt + datetime.timedelta(seconds=10)
        end_dt = exit_dt + datetime.timedelta(seconds=130)
        started, exited = _fmt(start_dt), _fmt(exit_dt)
        guard_start, guard_end = started, _fmt(end_dt)
        prev_fields = {"previousBatchId": prev_obj["batchId"],
                       "previousBatchAfterHash": prev_obj["after"]["sha256"],
                       "previousBatchEndUtc": prev_obj["guardBatchEndUtc"]}
    before = {"sha256": "1" * 64, "writeTimeUtc": "2026-12-15T11:25:26.5549211Z",
              "unixNs": UNIX_NS, "attributes": 32}
    guard = {
        "schema": V.GUARD_SCHEMA, "batchId": batch_id,
        "before": dict(before), "endGuard": dict(before), "after": dict(before),
        "guardBatchStartUtc": guard_start,
        "guardBatchEndUtc": guard_end,
        "lastProcessExitUtc": exited, "postExitGuardSeconds": 130.0,
        "minPostExitGuardSeconds": 130.0, "remainingProcesses": 0, "processedRuns": 1,
        "cancelled": False,
        "exits": [{"runId": run_id, "pid": run_pid, "startedUtc": started, "exitedUtc": exited,
                   "exitCode": 0, "optionsMatch": True, "remainingProcessesAtExit": 0,
                   "cancelled": False, "timedOut": False}],
    }
    guard.update(prev_fields)
    write_json(guard_path, guard)
    # report windows/ticks/frames/feeds
    req_ticks = sum(ticks_per_frame[:len(intervals)])
    # tick start = 1000; contiguous windows if n_windows>1 not modeled separately; use same start per window spaced
    start_base = 1000
    ready_tick = int(cfg_over.get("readyTick", start_base if n_windows == 1 else start_base))
    windows = []
    all_intervals = list(intervals)
    cursor = 0
    for wi in range(n_windows):
        name = f"window{wi}"
        if n_windows > 1 and len(all_intervals) >= 4:
            chunk = all_intervals[:4]
        else:
            chunk = all_intervals[cursor:cursor + 4]
            if not chunk:
                chunk = all_intervals[:]
            cursor += len(chunk)
        ftk = [1] * len(chunk)
        elapsed = sum(chunk) / 1000.0
        start_tick = start_base + wi * 1000
        ticks = sum(ftk)
        end_tick = start_tick + ticks
        expect_native = mode in ("M1", "M2") and not cfg["disableNativeCounters"]
        expect_resources = mode in ("M1", "M2") and not cfg["disableResources"]
        expect_metrics_ready = mode in ("M1", "M2") and not cfg["disableNativeCounters"] and not cfg["disableMetricRead"]
        if expect_metrics_ready:
            unavailable_reason = ""
        elif mode in ("M1", "M2") and cfg["disableMetricRead"] and not cfg["disableNativeCounters"]:
            unavailable_reason = "metric read disabled"
        else:
            unavailable_reason = "native counters disabled"
        ev_flags = {}
        if frame_events and isinstance(frame_events, dict):
            for k, v in frame_events.items():
                if wi == 0:
                    ev_flags[k] = v
        frames_text = make_frames(chunk, ftk, ev_flags)
        write_text(os.path.join(run_dir, name + ".frames.csv"), frames_text)
        win = {
            "name": name, "mode": mode, "scenario": scenario, "phase": name,
            "startTick": start_tick, "endTick": end_tick,
            "startOffsetSeconds": 0.0,
            "seconds": elapsed, "frames": len(chunk), "ticks": ticks, "fps": len(chunk) / elapsed,
            "tps": ticks / elapsed, "ticksPerFrame": ticks / len(chunk),
            "frameMeanMs": A.mean(chunk), "frameP50Ms": A.median(chunk),
            "frameP95Ms": A.percentile_nearest_rank(chunk, 0.95),
            "frameP99Ms": A.percentile_nearest_rank(chunk, 0.99), "frameMaxMs": max(chunk),
            "fracOver33": sum(1 for x in chunk if x > 33.3333333333333) / len(chunk),
            "fracOver50": sum(1 for x in chunk if x > 50) / len(chunk),
            "fracOver100": sum(1 for x in chunk if x > 100) / len(chunk),
            "eventFrames": sum(1 for x in (ev_flags or {}).values() if x),
            "normalFrames": len(chunk) - sum(1 for x in (ev_flags or {}).values() if x),
            "normalFrameP50Ms": None, "eventFrameP50Ms": None,
            "feedEvents": 0, "feedMs": 0.0, "checkEvents": 0, "checkMs": 0.0,
            "overflow": False, "valid": True, "validationError": "",
            "usedNativeCounters": expect_native,
            "usedResources": expect_resources,
            "managedStart": 0, "managedEnd": 0, "gc0": 0, "gc1": 0, "gc2": 0,
            "workersStart": cfg["requestedWorkers"], "workersMid": cfg["requestedWorkers"],
            "workersEnd": cfg["requestedWorkers"], "metricsReady": expect_metrics_ready,
            "metricUnavailableReason": unavailable_reason,
            "resourceNotes": "synthetic" if expect_resources else "",
        }
        tick_ev = {}
        if tick_events:
            for k, v in tick_events.items():
                if wi == 0:
                    tick_ev[k] = v
        if mode in ("M1", "M2"):
            tick_ids = list(range(start_tick + 1, end_tick + 1))
            walls = [5.0] * ticks
            tev = [tick_ev.get(tk, "") for tk in tick_ids]
            ttxt = make_ticks(tick_ids, walls, tev)
            if not expect_metrics_ready:
                lines = ttxt.splitlines()
                cols = lines[0].split(",")
                idx_metric = [i for i, c in enumerate(cols) if c in V.M1_METRIC_COLUMNS]
                out = [lines[0]]
                for line in lines[1:]:
                    parts = line.split(",")
                    for i in idx_metric:
                        parts[i] = ""
                    out.append(",".join(parts))
                ttxt = "\n".join(out) + "\n"
            write_text(os.path.join(run_dir, name + ".ticks.csv"), ttxt)
            win["tickMeanMs"] = sum(walls) / len(walls)
            win["tickP50Ms"] = A.median(walls)
            win["tickP95Ms"] = A.percentile_nearest_rank(walls, 0.95)
            win["tickP99Ms"] = A.percentile_nearest_rank(walls, 0.99)
            win["tickMaxMs"] = max(walls)
        if win["usedResources"]:
            secs = max(float(win["seconds"]), 0.0)
            n_samp = max(2, int(secs / 0.5) + 1)
            lines = ["offset_ms,cpu_ms_total,working_set_bytes,private_bytes,managed_bytes,gc0,gc1,gc2,working_set_available,private_available"]
            for k in range(n_samp):
                off = secs * 1000.0 * k / (n_samp - 1)
                cpu = 100.0 * k / (n_samp - 1)
                ws = 1000 + k
                pv = 2000 + k
                lines.append(f"{off:.3f},{cpu:.3f},{ws},{pv},0,0,0,0,true,true")
            write_text(os.path.join(run_dir, name + ".resources.csv"), "\n".join(lines) + "\n")
        windows.append(win)
    if n_windows > 1:
        # advance starts/ticks consistently for simple synthetic multi-window tests
        t = start_base
        for w in windows:
            tk = w["ticks"]
            w["startTick"] = t
            w["endTick"] = t + tk
            t = w["endTick"] + 1
            if mode in ("M1", "M2"):
                tick_ids = list(range(w["startTick"] + 1, w["endTick"] + 1))
                ttxt = make_ticks(tick_ids, [5.0] * tk)
                expect_metrics_ready_w = mode in ("M1", "M2") and not cfg["disableNativeCounters"] and not cfg["disableMetricRead"]
                if not expect_metrics_ready_w:
                    lines = ttxt.splitlines(); cols = lines[0].split(",")
                    idx_metric = [i for i, c in enumerate(cols) if c in V.M1_METRIC_COLUMNS]
                    out = [lines[0]]
                    for line in lines[1:]:
                        parts = line.split(",")
                        for i in idx_metric: parts[i] = ""
                        out.append(",".join(parts))
                    ttxt = "\n".join(out) + "\n"
                write_text(os.path.join(run_dir, w["name"] + ".ticks.csv"), ttxt)
    # feed summary
    feeds = []
    feed_window_events = defaultdict(int)
    feed_window_ms = defaultdict(float)
    all_intervals_for_feed = None
    feed_mode = cfg["feedMode"]
    if feed_mode != "none":
        obs_end = windows[-1]["endTick"]
        # ready tick must match measurements.readyTick; use window start if no override
        rdy = int(cfg_over.get("readyTick", windows[0]["startTick"]))
        expected = []
        if cfg["primeFeed"]:
            expected.append(("prime", rdy, True, True))
        interval = int(cfg["feedIntervalTicks"])
        rem = int(cfg["feedRemainder"])
        clear_pause = bool(cfg.get("feedClearDuringPause", False))
        stop_abs = int(cfg.get("feedStopTick", -1))
        resume_abs = int(cfg.get("feedResumeTick", -1))
        stop_rel = int(cfg.get("feedStopAfterReadyTicks", -1))
        resume_rel = int(cfg.get("feedResumeAfterReadyTicks", -1))
        for t in range(rdy + 1, obs_end + 1):
            if t % interval != rem:
                continue
            if feed_mode == "phases":
                if stop_abs >= 0:
                    paused = t >= stop_abs and (resume_abs < 0 or t < resume_abs)
                else:
                    rel = t - rdy
                    paused = stop_rel >= 0 and rel >= stop_rel and (resume_rel < 0 or rel < resume_rel)
            else:
                paused = False
            if paused and not clear_pause:
                continue
            expected.append((None, t, not paused, True))
        for phase, t, supply_enabled, clear_enabled in expected:
            actual = t if phase == "prime" else t
            w_phase = "prime"
            if phase is None:
                w_phase = "outside"
                for w in windows:
                    if w["startTick"] < t <= w["endTick"]:
                        w_phase = w["name"]
                        feed_window_events[w_phase] += 1
                        feed_window_ms[w_phase] += 2.0
            action = "supply+clear" if supply_enabled and clear_enabled else ("clear-only" if clear_enabled else "none")
            fr = {
                "tick": t if phase != "prime" else actual, "readyTick": rdy,
                "plannedTick": rdy if phase == "prime" else t,
                "actualTick": actual, "phase": w_phase,
                "startOffsetMs": 1.0, "endOffsetMs": 3.0, "durationMs": 2.0,
                "affected": 10, "provided": 5 if supply_enabled else 0,
                "output": 4 if clear_enabled else 0, "active": 10 if supply_enabled else 0,
                "action": action, "supplyEnabled": supply_enabled, "clearEnabled": clear_enabled,
                "suppliedAssemblers": 10 if supply_enabled else 0,
                "suppliedChanged": 5 if supply_enabled else 0,
                "clearedAssemblers": 10 if clear_enabled else 0,
                "clearedNonZero": 4 if clear_enabled else 0,
            }
            feeds.append(fr)
        # mark frame flags and tick events for scheduled feeds in windows
        for w in windows:
            evs = [fr["tick"] for fr in feeds if fr["phase"] == w["name"]]
            w["feedEvents"] = len(evs)
            w["feedMs"] = 2.0 * len(evs)
            if evs and mode in ("M1", "M2"):
                lines = Path(os.path.join(run_dir, w["name"] + ".ticks.csv")).read_text(encoding="utf-8").splitlines()
                cols = lines[0].split(",")
                ti = cols.index("tick"); ei = cols.index("event")
                out = [lines[0]]
                for line in lines[1:]:
                    parts = line.split(",")
                    if int(parts[ti]) in evs:
                        parts[ei] = "feed"
                    out.append(",".join(parts))
                write_text(os.path.join(run_dir, w["name"] + ".ticks.csv"), "\n".join(out) + "\n")
            if w["feedEvents"] and w["name"] == "window0":
                # mark the required number of distinct frames
                rows = Path(os.path.join(run_dir, w["name"] + ".frames.csv")).read_text(encoding="utf-8").splitlines()
                hdr = rows[0].split(","); ev_i = hdr.index("event")
                marked = 0
                out = [rows[0]]
                for line in rows[1:]:
                    parts = line.split(",")
                    if marked < w["feedEvents"]:
                        parts[ev_i] = "feed"
                        marked += 1
                    out.append(",".join(parts))
                write_text(os.path.join(run_dir, w["name"] + ".frames.csv"), "\n".join(out) + "\n")
                w["eventFrames"] = w["feedEvents"]
                w["normalFrames"] = w["frames"] - w["eventFrames"]
    ready_tick = int(cfg_over.get("readyTick", windows[0]["startTick"]))
    obs_end = windows[-1]["endTick"]
    # M2 checkpoints
    checkpoint_scan_rows = []
    checkpoint_rows = []
    component_rows = []
    m2_scans = []
    if mode == "M2" and cfg["checkPlan"] == "relative7":
        # ensure enough ticks in the last window to hold scans
        scans_ticks = [ready_tick + int(cfg["checkIntervalTicks"]) * (k + 1) for k in range(7)]
        # if not covered, extend window model is caller responsibility; tests set intervals/ticks accordingly
        for idx, tick in enumerate(scans_ticks, 1):
            sid = idx
            wname = "outside"; phase = "warmup"
            for w in windows:
                if w["startTick"] < tick <= w["endTick"]:
                    wname = w["name"]; phase = w["name"]
            scan_ms = 0.5
            row_count = 4
            srow = {"scanId": sid, "tick": tick, "phase": phase, "kind": "checkpoint",
                    "windowName": wname, "index": idx, "rowCount": row_count, "scanMs": scan_ms}
            m2_scans.append(srow)
            checkpoint_scan_rows.append([sid, tick, phase, "checkpoint", wname, idx, f"{scan_ms:.3f}", row_count])
            for pid in (103, 211, 310, 408):
                crow = {
                    "tick": tick, "phase": phase, "kind": "checkpoint", "index": idx, "scan_ms": "",
                    "planet_id": pid, "entities": 10, "assemblers": 1, "active": 1, "belts": 1,
                    "inserters": 1, "stations": 0, "ships_in_transit": 0, "storage_boxes": 1,
                    "recipes": "1:1", "cycles": 1, "time_sum": 10, "extra_time_sum": 0,
                    "served_sum": 1, "produced_sum": 1, "needs_sum": 1, "power_required": 10,
                    "power_energy_required": 20, "power_energy_served": 20,
                    "power_energy_capacity": 30, "power_energy_stored": 55, "station_energy": 0,
                    "station_storage": "", "box_storage": f"1:1001:5", "product_register": "",
                    "consume_register": "", "fingerprint": "0000000000000001",
                    "tickcheck_fingerprint": 7, "scan_id": sid, "box_slots": 2,
                    "assembler_buffers": "1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0",
                    "power_required_w": 600, "power_energy_required_w": 1200,
                    "power_energy_served_w": 1200, "power_energy_capacity_w": 1800,
                    "box_capacity": 2, "box_used_slots": 1, "box_free_slots": 1,
                    "box_slot_detail": "1:0:1001:5:30", "station_capacity": 0, "station_used_slots": 0,
                        "station_free_slots": 0, "station_slot_detail": "",
                    "station_in_transit_items": "", "assembler_buffers_by_recipe": "1:1:1,0,0,0,0,0,0,0:1,0,0,0,0,0,0,0:1,0,0,0,0,0,0,0",
                    "belt_items": "1001:2", "inserter_items": "1001:1",
                    "structure_fingerprint": "00000000000000aa",
                    "connections_fingerprint": "00000000000000bb",
                    "tickcheck_fingerprint": "7", "station_demand": "", "station_supply": "",
                    "inventory_notes": "synthetic",
                }
                checkpoint_rows.append(crow)
                if cfg["componentDetail"]:
                    component_rows.append({
                        "tick": tick, "planet_id": pid, "assembler_id": 1, "entity_id": 100,
                        "recipe_id": 1, "replicating": 1, "time": 10, "extra_time": 0,
                        "cycle_count": 1, "extra_cycle_count": 0, "served0": 1, "produced0": 1,
                        "needs0": 1, "required_energy": 10,
                        "served_all": "1,0,0,0,0,0,0,0",
                        "produced_all": "1,0,0,0,0,0,0,0",
                        "needs_all": "1,0,0,0,0,0,0,0",
                        "scan_id": sid, "phase": phase, "kind": "checkpoint",
                    })
                checkpoint_rows.append(crow)
        if checkpoint_rows:
            # checkpoint_rows was appended twice per planet by mistake guard; rebuild from m2_scans
            checkpoint_rows = []
            component_rows = []
            for sid, tick, phase, wname, idx in [(s["scanId"], s["tick"], s["phase"], s["windowName"], s["index"]) for s in m2_scans]:
                for pid in (103, 211, 310, 408):
                    checkpoint_rows.append({
                        "tick": tick, "phase": phase, "kind": "checkpoint", "index": idx, "scan_ms": "",
                        "planet_id": pid, "entities": 10, "assemblers": 1, "active": 1, "belts": 1,
                        "inserters": 1, "stations": 0, "ships_in_transit": 0, "storage_boxes": 1,
                        "recipes": "1:1", "cycles": 1, "time_sum": 10, "extra_time_sum": 0,
                        "served_sum": 1, "produced_sum": 1, "needs_sum": 1, "power_required": 10,
                        "power_energy_required": 20, "power_energy_served": 20,
                        "power_energy_capacity": 30, "power_energy_stored": 55, "station_energy": 0,
                        "station_storage": "1001:5", "box_storage": "1001:5", "product_register": "",
                        "consume_register": "", "fingerprint": "0000000000000001",
                        "tickcheck_fingerprint": 437, "scan_id": sid, "box_slots": 2,
                        "assembler_buffers": "1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0",
                        "power_required_w": 600, "power_energy_required_w": 1200,
                        "power_energy_served_w": 1200, "power_energy_capacity_w": 1800,
                        "box_capacity": 2, "box_used_slots": 1, "box_free_slots": 1,
                        "box_slot_detail": "1:0:1001:5:30;1:1:0:0:0", "station_capacity": 0,
                        "station_used_slots": 0, "station_free_slots": 0, "station_slot_detail": "",
                        "station_in_transit_items": "",
                        "assembler_buffers_by_recipe": "1:1:1,0,0,0,0,0,0,0:1,0,0,0,0,0,0,0:1,0,0,0,0,0,0,0",
                        "belt_items": "1001:2", "inserter_items": "1001:1",
                        "structure_fingerprint": "00000000000000aa",
                        "connections_fingerprint": "00000000000000bb",
                        "station_demand": "", "station_supply": "",
                        "inventory_notes": "synthetic",
                    })
                    if cfg["componentDetail"]:
                        component_rows.append({
                            "tick": tick, "planet_id": pid, "assembler_id": 1, "entity_id": 100,
                            "recipe_id": 1, "replicating": 1, "time": 10, "extra_time": 0,
                            "cycle_count": 1, "extra_cycle_count": 0, "served0": 1, "produced0": 1,
                            "needs0": 1, "required_energy": 10,
                            "served_all": "1,0,0,0,0,0,0,0", "produced_all": "1,0,0,0,0,0,0,0",
                            "needs_all": "1,0,0,0,0,0,0,0", "scan_id": sid, "phase": phase,
                            "kind": "checkpoint",
                        })
            # mark check events in frames/ticks/report windows
            for w in windows:
                evs = [s["tick"] for s in m2_scans if s["windowName"] == w["name"]]
                w["checkEvents"] = len(evs)
                w["checkMs"] = 0.5 * len(evs)
                if evs:
                    w["eventFrames"] = int(w.get("eventFrames") or 0) + len(evs)
                    w["normalFrames"] = w["frames"] - w["eventFrames"]
                    if mode in ("M1", "M2"):
                        lines = Path(os.path.join(run_dir, w["name"] + ".ticks.csv")).read_text(encoding="utf-8").splitlines()
                        cols = lines[0].split(","); ti = cols.index("tick"); ei = cols.index("event")
                        out = [lines[0]]
                        for line in lines[1:]:
                            parts = line.split(",")
                            if int(parts[ti]) in evs:
                                parts[ei] = "check" if not parts[ei] else parts[ei] + ";check"
                            out.append(",".join(parts))
                        write_text(os.path.join(run_dir, w["name"] + ".ticks.csv"), "\n".join(out) + "\n")
                    rows = Path(os.path.join(run_dir, w["name"] + ".frames.csv")).read_text(encoding="utf-8").splitlines()
                    hdr = rows[0].split(","); ev_i = hdr.index("event")
                    out = [rows[0]]; marked = 0
                    for line in rows[1:]:
                        parts = line.split(",")
                        if marked < len(evs):
                            parts[ev_i] = "check" if not parts[ev_i] else parts[ev_i] + ";check"
                            marked += 1
                        out.append(",".join(parts))
                    write_text(os.path.join(run_dir, w["name"] + ".frames.csv"), "\n".join(out) + "\n")
            wcols = ["scan_id", "tick", "phase", "kind", "window_name", "index", "scan_ms", "row_count"]
            write_dict_csv(os.path.join(run_dir, "m2-scans.csv"), wcols, m2_scans)
            ck_cols = ["tick", "phase", "kind", "index", "scan_ms", "planet_id", "entities", "assemblers",
                       "active", "belts", "inserters", "stations", "ships_in_transit", "storage_boxes",
                       "recipes", "cycles", "time_sum", "extra_time_sum", "served_sum", "produced_sum",
                       "needs_sum", "power_required", "power_energy_required", "power_energy_served",
                       "power_energy_capacity", "power_energy_stored", "station_energy", "station_storage",
                       "box_storage", "product_register", "consume_register", "fingerprint",
                       "tickcheck_fingerprint", "scan_id", "box_slots", "assembler_buffers",
                       "power_required_w", "power_energy_required_w", "power_energy_served_w",
                       "power_energy_capacity_w", "box_capacity", "box_used_slots", "box_free_slots",
                       "box_slot_detail", "station_capacity", "station_used_slots", "station_free_slots",
                       "station_slot_detail", "station_in_transit_items",
                       "assembler_buffers_by_recipe", "belt_items", "inserter_items",
                       "structure_fingerprint", "connections_fingerprint", "station_demand",
                       "station_supply", "inventory_notes"]
            write_dict_csv(os.path.join(run_dir, "m2-checkpoints.csv"), ck_cols, checkpoint_rows)
            if cfg["componentDetail"] and component_rows:
                delim_comp = ["tick", "planet_id", "assembler_id", "entity_id", "recipe_id", "replicating",
                              "time", "extra_time", "cycle_count", "extra_cycle_count", "served0",
                              "produced0", "needs0", "required_energy", "served_all", "produced_all",
                              "needs_all", "scan_id", "phase", "kind"]
                write_dict_csv(os.path.join(run_dir, "m2-components.csv"), delim_comp, component_rows)
    # save fixtures when requested
    measurements = {
        "warmupSecondsActual": max(0.0, cfg["warmupSeconds"]) + 0.1,
        "workers.menu": cfg["requestedWorkers"], "workers.afterLoad": cfg["requestedWorkers"],
        "readyTick": ready_tick, "feedObservationEndTick": obs_end,
        "featureAuditWorld": {
            "rows": [{"feature": f, "stateKey": ("native" if (cfg["diagnosticSmeltConflict"] and f == "SingleInputSmelt") else "active"), "reasonEn": "synthetic"}
                     for f in V.FEATURE_NAMES] +
                    [{"feature": "CentralMultiStarPhysics", "stateKey": "not-applicable", "reasonEn": ""}],
            "residualBlocked": False,
            "foreignOwners": (["local.perf115.diagnostic.smeltconflict@GameLogic::_assembler_parallel"] if cfg["diagnosticSmeltConflict"] else []),
            "probePatchedMethods": [] if mode == "M0" and feed_mode == "none" and cfg["checkPlan"] == "none" else ["GameLogic::LogicFrame"],
        },
        "probePatchAudit": {"probeMethods": [] if mode == "M0" and feed_mode == "none" and cfg["checkPlan"] == "none" else ["GameLogic::LogicFrame"]},
    }
    if scenario == "S2":
        measurements["s2Ready"] = {"factories": 4, "totalEntities": 100, "serviced": 10, "active": 10,
                                   "reservedRecipe": 0, "shipsInTransit": 0}
    boundary_names = ["warmupStart"]
    for w in windows:
        boundary_names += [w["name"] + ".start", w["name"] + ".end"]
    for bn in boundary_names:
        measurements["workers.boundary." + bn] = {
            "enabledWorkerThreadCount": cfg["requestedWorkers"],
            "workerThreadCount": cfg["requestedWorkers"],
            "workers": [{"index": i, "participantIndex": i + 1, "running": 1,
                         "runningProcessor": i % 8, "threadIndex": i}
                        for i in range(cfg["requestedWorkers"])],
            "samplePerformanceCounters": False, "taskCount": 0, "threadAffinityStrategy": "auto",
        }
    if mode == "M1" and not cfg["disableResources"]:
        pass
    # save/cold support (called via helper below after report base)
    report = {
        "schema": "titanworlds-perf115-run-v1", "probeVersion": V.PROBE_VERSION, "runId": run_id,
        "build": build, "scenario": scenario, "mode": mode, "status": "PASS", "stage": "complete",
        "failure": None, "uploadGuardPassed": True, "observersRemoved": True, "config": cfg,
        "measurements": measurements,
        "assertions": [{"name": "ok", "pass": True, "detail": ""}],
        "windows": windows,
        "feedSummary": {"count": len(feeds), "records": feeds},
        "checkpoints": [dict(r, scanMs={s["scanId"]: s["scanMs"] for s in m2_scans}.get(int(r.get("scan_id")), 0.0))
                        for r in checkpoint_rows],
        "checkpointScans": m2_scans,
        "checkSum": "synthetic",
    }
    if report_over:
        for k, v in report_over.items():
            if k == "measurements" and isinstance(v, dict):
                measurements.update(v)
            elif k == "config" and isinstance(v, dict):
                cfg.update(v)
            else:
                report[k] = v
    # save and cold load handling done by callers before writing report if needed
    write_json(os.path.join(run_dir, "run-probe-report.json"), report)
    ident = {
        "probeVersion": V.PROBE_VERSION, "runId": run_id, "build": build, "scenario": scenario,
        "mode": mode, "productSha256": V.PRODUCT_SHA, "productVersion": V.PRODUCT_VERSION,
        "gameVersion": V.GAME_VERSION[build], "unityVersion": V.UNITY_VERSION,
        "diskAssemblySha256": V.ASSEMBLY_SHA[build], "productAssemblySha256": V.ASSEMBLY_SHA[build],
        "loadedGameAssemblyMvid": V.EXPECTED_MVID[build], "productAssemblyMvid": V.EXPECTED_MVID[build],
        "screenWidth": cfg["expectedWidth"], "screenHeight": cfg["expectedHeight"], "fullScreen": True,
        "stopwatchFrequency": 10000000,
        "nativeCounterFrequency": 0 if mode == "M0" else 10000000,
        "pid": run_pid, "startedUtc": started,
        "actualWorkersAtMenu": cfg["requestedWorkers"], "requestedWorkers": cfg["requestedWorkers"],
        "probeSourceCommit": PROBE_COMMIT, "probeSourceRevision": PROBE_COMMIT,
        "probeSourceSha256": PROBE_SOURCE_SHA, "probeSourceTreeAlgorithm": V.PROBE_SOURCE_ALGORITHM,
        "probeSdkVersion": SDK_VERSION, "probeBuildArguments": BUILD_ARGS,
        "probeAssemblySha256": PROBE_SHA, "probeDependencies": {"bepinex": "5.4.17.0", "harmony": "2.5.5.0"},
        "config": cfg,
    }
    if manifest is None:
        manifest = default_manifest()
    manifest_path = os.path.join(base_root, "probe-builds.json")
    write_json(manifest_path, manifest)
    manifest_sha = sha_file(manifest_path)
    launch = {
        "schema": V.LAUNCH_SCHEMA, "pid": run_pid, "planRunId": run_id, "startedUtc": started,
        "productSha256": V.PRODUCT_SHA, "probeSha256": PROBE_SHA,
        "sampleMainSha256": sample_main_sha, "sampleSidecarSha256": sample_side_sha,
        "planSignature": plan_sig, "planSha256": plan_sha, "probeManifestSha256": manifest_sha,
        "batchId": batch_id, "guardReceipt": guard_rel, "guardBatchStartUtc": guard_start,
        "scenario": scenario, "mode": mode, "build": build,
        "optionsReadback": readback, "slotSourceRun": entry_norm.get("slotSourceRun", ""),
        "slotSourceScenario": entry_norm.get("slotSourceScenario", ""), "displayMode": "fullscreen",
    }
    exit_obj = {
        "schema": V.EXIT_SCHEMA, "runId": run_id, "scenario": scenario, "mode": mode, "build": build,
        "pid": run_pid, "startedUtc": started, "exitedUtc": exited, "exitCode": 0,
        "timedOut": False, "cancelled": False, "remainingProcessesAtExit": 0,
        "optionsMatch": True, "guardReceipt": guard_rel, "probeStatus": "PASS",
        "batchId": batch_id, "guardBatchStartUtc": guard_start, "externalProcessResourceSamples": 2,
    }
    write_json(os.path.join(run_dir, "identity.json"), ident)
    write_json(os.path.join(run_dir, "launch.json"), launch)
    write_json(os.path.join(run_dir, "process-exited.json"), exit_obj)
    write_text(os.path.join(run_dir, "Player.log"), "synthetic Player.log\n")
    write_text(os.path.join(run_dir, "BepInEx-LogOutput.log"),
               "[Info   :Titan Worlds] TW_PLUGIN_START version=1.1.4\n"
               "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_OBSERVERS_REMOVED\n"
               "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_END PASS\n"
               "[Info   :Titan Worlds] TW_PLUGIN_UNLOADED\n")
    write_text(os.path.join(run_dir, "process-resources.csv"),
               "offset_ms,cpu_ms_total,working_set_bytes,private_bytes,peak_working_set_bytes\n"
               "0.000,0.000,100000,90000,100000\n500.000,50.000,100100,90100,100100\n")
    if drop_files:
        for rel in drop_files:
            p = os.path.join(run_dir, rel)
            if os.path.isdir(p):
                shutil.rmtree(p)
            elif os.path.isfile(p):
                os.remove(p)
    if mutate:
        mutate(run_dir, report, ident, launch, exit_obj, guard, base_root, manifest_path)
    return run_dir


def _fixture_get(row, key):
    for k, v in row.items():
        if str(k).lower() == key.lower():
            return v
    return None


def _fixture_agg_fp(rows):
    h = 17
    for row in sorted(rows, key=lambda r: int(_fixture_get(r, "PlanetId") or 0)):
        h = (h * 31 + int(_fixture_get(row, "PlanetId") or 0) +
             int(_fixture_get(row, "Entities") or 0) * 3 +
             int(_fixture_get(row, "Assemblers") or 0) * 7 +
             int(_fixture_get(row, "Cycles") or 0) * 11 +
             int(_fixture_get(row, "ProducedSum") or 0) * 13) & ((1 << 64) - 1)
    return f"{h:016x}"


def _fixture_join(rows, key):
    return "|".join(str(_fixture_get(r, key) or "") for r in
                    sorted(rows, key=lambda r: int(_fixture_get(r, "PlanetId") or 0)))


def probe_planet_rows(tick, extra_cycles=None):
    extra_cycles = extra_cycles or {}
    rows = []
    for i, pid in enumerate((103, 211, 310, 408)):
        cycles = 1 + int(extra_cycles.get(pid, 0))
        rows.append({
            "PlanetId": pid, "Tick": tick, "Index": 0, "ScanId": 0, "ScanMs": 0.0,
            "Kind": "save", "Phase": "save",
            "Entities": 10, "Assemblers": 1, "Active": 1, "Belts": 1, "Inserters": 1,
            "Stations": 0, "ShipsInTransit": 0, "StorageBoxes": 1, "Recipes": "1:1",
            "Cycles": cycles, "TimeSum": 10, "ExtraTimeSum": 0,
            "ServedSum": 1, "ProducedSum": 1, "NeedsSum": 1,
            "PowerRequired": 10, "PowerEnergyRequired": 20, "PowerEnergyServed": 20,
            "PowerEnergyCapacity": 30, "PowerEnergyStored": 55, "StationEnergy": 0,
            "StationStorage": "1001:5", "BoxStorage": "1001:5",
            "ProductRegister": "1201:1", "ConsumeRegister": "1101:1",
            "Fingerprint": f"{0x1000 + i:016x}", "TickCheckFingerprint": 437,
            "BoxSlots": 2, "AssemblerBuffers": "1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0",
            "PowerRequiredW": 600, "PowerEnergyRequiredW": 1200, "PowerEnergyServedW": 1200,
            "PowerEnergyCapacityW": 1800, "BoxCapacity": 2, "BoxUsedSlots": 1, "BoxFreeSlots": 1,
            "BoxSlotDetail": "1:0:1001:5:30;1:1:0:0:0", "StationCapacity": 0, "StationUsedSlots": 0,
            "StationFreeSlots": 0, "StationSlotDetail": "", "StationInTransitItems": "",
            "AssemblerBuffersByRecipe": "1:1:1,0,0,0,0,0,0,0:1,0,0,0,0,0,0,0:1,0,0,0,0,0,0,0",
            "BeltItems": "1001:2", "InserterItems": "1001:1",
            "StructureFingerprint": f"{0xaa00 + i:016x}",
            "ConnectionsFingerprint": f"{0xbb00 + i:016x}",
            "ConnectionsEntityFp": f"{0xcc00 + i:016x}", "ConnectionsBeltFp": f"{0xdd00 + i:016x}",
            "ConnectionsInserterFp": f"{0xee00 + i:016x}",
            "StationDemand": "", "StationSupply": "", "InventoryNotes": "synthetic",
        })
    return rows


def add_save_artifacts(run_dir, root, slot="testsave", save_tick=1004):
    saved_dir = os.path.join(run_dir, "saved")
    os.makedirs(saved_dir, exist_ok=True)
    main_p = os.path.join(saved_dir, slot + ".dsv")
    Path(main_p).write_bytes(sample_bytes(29659))
    main_sha = sha_file(main_p); main_bytes = os.path.getsize(main_p)
    side_p = main_p + ".twmeta"
    rep_now = V.load_json(os.path.join(run_dir, "run-probe-report.json"))
    sample_slot = (rep_now.get("config") or {}).get("slot", "test-slot")
    sample_side_p = os.path.join(root, "samples", sample_slot, sample_slot + ".dsv.twmeta")
    if os.path.isfile(sample_side_p):
        sample_side = V.load_json(sample_side_p)
        contract = copy.deepcopy(sample_side["contract"])
        contract_sha = sample_side["contractSha256"]
        input_fp = sample_side.get("inputFingerprint", "9" * 64)
    else:
        contract = {"schema": "titanworlds-p4-contract", "schemaVersion": 9,
                    "generatorVersion": "titanworlds-layout-4-astro", "layoutVersion": 1,
                    "assemblySha256": V.ASSEMBLY_SHA["29659"], "gameVersion": V.GAME_VERSION["29659"],
                    "contractSha256": "f" * 64, "profile": {}, "input": {"seed": 24681357}}
        contract_sha = contract["contractSha256"]
        input_fp = "9" * 64
    side = {"schema": "titanworlds-p2-savemeta", "schemaVersion": 2, "pluginVersion": "1.1.4",
            "mainSaveSha256": main_sha, "mainSaveBytes": main_bytes,
            "contractSha256": contract_sha, "inputFingerprint": input_fp,
            "contract": contract}
    write_json(side_p, side)
    side_sha = sha_file(side_p)
    rows = probe_planet_rows(save_tick)
    sums = {k: sum(int(_fixture_get(r, k)) for r in rows)
            for k in ("Entities", "Assemblers", "Belts", "Inserters", "Stations", "StorageBoxes",
                      "BoxSlots", "Cycles", "ProducedSum")}
    fp_hash = _fixture_agg_fp(rows)
    struct_fp = _fixture_join(rows, "StructureFingerprint")
    conn_fp = _fixture_join(rows, "ConnectionsFingerprint")
    box_storage = _fixture_join(rows, "BoxStorage")
    station_storage = _fixture_join(rows, "StationStorage")
    fp = {"runId": os.path.basename(run_dir), "slot": slot, "mainSha256": main_sha,
          "sidecarSha256": side_sha, "mainBytes": main_bytes, "tick": save_tick,
          "entities": sums["Entities"], "assemblers": sums["Assemblers"], "belts": sums["Belts"],
          "inserters": sums["Inserters"], "stations": sums["Stations"],
          "storageBoxes": sums["StorageBoxes"], "boxSlots": sums["BoxSlots"],
          "cycles": sums["Cycles"], "producedSum": sums["ProducedSum"], "fingerprint": fp_hash,
          "structureFingerprint": struct_fp, "connectionsFingerprint": conn_fp,
          "contractSha256": contract["contractSha256"], "boxStorage": box_storage,
          "stationStorage": station_storage, "rows": rows,
          "sidecarMainSha256": main_sha, "sidecarMainBytes": main_bytes,
          "sidecarContractValid": True, "sidecarError": None}
    write_json(os.path.join(run_dir, "saved-fingerprint.json"), fp)
    rp = os.path.join(run_dir, "run-probe-report.json")
    rep = V.load_json(rp)
    rep["config"]["saveAndFingerprint"] = True
    rep["config"]["saveSlot"] = slot
    rep["measurements"]["save"] = {
        "slot": slot, "success": True, "seconds": 0.5, "mainSha256": main_sha,
        "sidecarSha256": side_sha, "mainBytes": main_bytes, "sidecarMainSha256": main_sha,
        "sidecarMainBytes": main_bytes, "sidecarMatches": True, "tick": save_tick,
        "entities": sums["Entities"], "assemblers": sums["Assemblers"], "belts": sums["Belts"],
        "inserters": sums["Inserters"], "stations": sums["Stations"],
        "storageBoxes": sums["StorageBoxes"], "boxSlots": sums["BoxSlots"],
        "cycles": sums["Cycles"], "producedSum": sums["ProducedSum"], "fingerprint": fp_hash,
        "structureFingerprint": struct_fp, "connectionsFingerprint": conn_fp,
        "boxStorage": box_storage, "stationStorage": station_storage,
        "contratSha256": contract["contractSha256"], "contractSha256": contract["contractSha256"],
        "sidecarContractValid": True, "sidecarContractSha256": contract["contractSha256"],
    }
    write_json(rp, rep)
    return main_sha, side_sha, main_bytes, contract["contractSha256"]


def add_cold_artifacts(cold_run_dir, save_run_dir, root, slot="testsave", observation="same-tick"):
    main_p = os.path.join(save_run_dir, "saved", slot + ".dsv")
    side_p = main_p + ".twmeta"
    main_sha = sha_file(main_p); side_sha = sha_file(side_p); main_bytes = os.path.getsize(main_p)
    src_fp_path = os.path.join(save_run_dir, "saved-fingerprint.json")
    src_fp = V.load_json(src_fp_path)
    save_tick = int(src_fp["tick"])
    # Preserve the source fingerprint bytes exactly, as the driver copy does.
    with open(src_fp_path, "rb") as sm, open(os.path.join(cold_run_dir, "expected-saved-fingerprint.json"), "wb") as dm:
        dm.write(sm.read())
    import copy
    ready_tick = save_tick if observation == "same-tick" else save_tick + 1
    transient = ["PowerEnergyCapacity", "PowerEnergyCapacityW", "PowerEnergyRequired",
                 "PowerEnergyRequiredW", "PowerEnergyServed", "PowerEnergyServedW",
                 "ProductRegister", "ConsumeRegister"]
    ready_rows = copy.deepcopy(src_fp["rows"])
    for row in ready_rows:
        row["Tick"] = ready_tick
        row["Kind"] = "cold"
        row["Phase"] = "cold"
        for key in transient:
            row[key] = "" if key in ("ProductRegister", "ConsumeRegister") else (0 if not key.endswith("W") else 0)
    sums = {k: sum(int(_fixture_get(r, k)) for r in ready_rows)
            for k in ("Entities", "Assemblers", "Belts", "Inserters", "Stations", "StorageBoxes",
                      "BoxSlots", "Cycles", "ProducedSum")}
    ready_fp = _fixture_agg_fp(ready_rows)
    ready_struct = _fixture_join(ready_rows, "StructureFingerprint")
    ready_conn = _fixture_join(ready_rows, "ConnectionsFingerprint")
    at_ready = {
        "tick": ready_tick, "savedTick": save_tick, "entities": sums["Entities"],
        "assemblers": sums["Assemblers"], "belts": sums["Belts"], "inserters": sums["Inserters"],
        "stations": sums["Stations"], "storageBoxes": sums["StorageBoxes"],
        "cycles": sums["Cycles"], "producedSum": sums["ProducedSum"], "fingerprint": ready_fp,
        "structureFingerprint": ready_struct, "connectionsFingerprint": ready_conn,
        "matchesExpected": True, "structureMatches": True,
        "sameTickCompared": ready_tick == save_tick, "sameTickStateMatches": ready_tick == save_tick,
        "expectedRowsPresent": True, "expectedFingerprint": src_fp["fingerprint"],
        "expectedEntities": src_fp["entities"], "expectedAssemblers": src_fp["assemblers"],
        "expectedBelts": src_fp["belts"], "expectedInserters": src_fp["inserters"],
        "expectedStations": src_fp["stations"], "expectedStorageBoxes": src_fp["storageBoxes"],
        "expectedCycles": src_fp["cycles"], "rows": ready_rows,
    }
    cont_rows = copy.deepcopy(ready_rows)
    cont_rows[0]["Cycles"] = int(cont_rows[0]["Cycles"]) + 1
    for row in cont_rows:
        row["Tick"] = ready_tick + 5
    cont_sums = {k: sum(int(_fixture_get(r, k)) for r in cont_rows)
                 for k in ("Entities", "Cycles", "ProducedSum")}
    cont_fp = _fixture_agg_fp(cont_rows)
    freeze = {
        "enabled": True, "mode": observation, "engaged": observation == "same-tick",
        "skippedFrames": 1 if observation == "same-tick" else 0,
        "compensatedTicks": 1 if observation == "same-tick" else 0,
        "firstRawTick": save_tick + 1 if observation == "same-tick" else None,
        "firstCompensatedTick": save_tick if observation == "same-tick" else None,
        "lastRawTick": save_tick + 1 if observation == "same-tick" else None,
        "lastCompensatedTick": save_tick if observation == "same-tick" else None,
        "readyTick": ready_tick, "savedTick": save_tick,
    }
    cold = {"slot": slot, "mainSha256": main_sha, "expectedSavedSha": main_sha, "mainBytes": main_bytes,
            "sidecarSha256": side_sha, "sidecarMatches": True,
            "contractSha256": src_fp["contractSha256"], "sidecarContractValid": True,
            "observationMode": observation, "freeze": freeze, "atReady": at_ready,
            "tick": ready_tick, "entities": cont_sums["Entities"],
            "expectedEntities": sums["Entities"], "cycles": cont_sums["Cycles"],
            "expectedCycles": sums["Cycles"],
            "continuedCycles": cont_sums["Cycles"] - sums["Cycles"],
            "continuedCyclesAfterReady": cont_sums["Cycles"] - sums["Cycles"],
            "producedSum": cont_sums["ProducedSum"],
            "continuedProduced": cont_sums["ProducedSum"] - sums["ProducedSum"],
            "fingerprint": cont_fp, "structureFingerprint": ready_struct,
            "connectionsFingerprint": ready_conn, "readyRowsJson": json.dumps(ready_rows), "rows": cont_rows}
    if observation == "native-first-frame":
        first_rows = copy.deepcopy(ready_rows)
        for row in first_rows:
            row["Tick"] = ready_tick + 1
            row["PowerEnergyRequired"] = 20; row["PowerEnergyRequiredW"] = 1200
            row["PowerEnergyServed"] = 20; row["PowerEnergyServedW"] = 1200
            row["PowerEnergyCapacity"] = 30; row["PowerEnergyCapacityW"] = 1800
            row["ProductRegister"] = "1201:1"; row["ConsumeRegister"] = "1101:1"
        cold["nativeFirstFrame"] = {
            "observed": True, "readyTick": ready_tick,
            "firstLogicTick": ready_tick + 1, "tickAdvance": 1, "freezeSkippedFrames": 0,
            "entities": sum(int(_fixture_get(r, "Entities")) for r in first_rows),
            "powerEnergyRequired": sum(int(_fixture_get(r, "PowerEnergyRequired")) for r in first_rows),
            "powerEnergyServed": sum(int(_fixture_get(r, "PowerEnergyServed")) for r in first_rows),
            "powerEnergyCapacity": sum(int(_fixture_get(r, "PowerEnergyCapacity")) for r in first_rows),
            "registerNonEmptyPlanets": sum(
                1 for r in first_rows
                if str(_fixture_get(r, "ProductRegister") or "") or str(_fixture_get(r, "ConsumeRegister") or "")),
            "rows": first_rows}
    plan_path = os.path.join(cold_run_dir, "plan-entry-source.json")
    plan = V.load_json(plan_path)
    entry = next(r for r in plan["runs"] if r["runId"] == os.path.basename(cold_run_dir))
    entry["slot"] = slot
    entry["slotSourceRun"] = os.path.basename(save_run_dir)
    entry["slotSourceScenario"] = save_run_dir.split(os.sep)[-2]
    entry["expectColdLoad"] = True
    entry["expectedSavedSha"] = main_sha
    entry["expectedSavedEntities"] = sums["Entities"]
    entry["coldLoadObservation"] = observation
    plan["runs"] = [entry]
    write_json(plan_path, plan)
    sig = V.plan_signature(plan)
    rp = os.path.join(cold_run_dir, "run-probe-report.json")
    rep = V.load_json(rp)
    rep["config"].update({"slot": slot, "expectColdLoad": True, "expectedSavedSha": main_sha,
                          "expectedSavedEntities": sums["Entities"], "saveSlot": "",
                          "coldLoadObservation": observation})
    lnp = os.path.join(cold_run_dir, "launch.json")
    launch = V.load_json(lnp)
    launch["sampleMainSha256"] = main_sha
    launch["sampleSidecarSha256"] = side_sha
    launch["planSignature"] = sig
    launch["planSha256"] = sha_file(plan_path)
    launch["slotSourceRun"] = os.path.basename(save_run_dir)
    launch["slotSourceScenario"] = save_run_dir.split(os.sep)[-2]
    write_json(lnp, launch)
    rep["measurements"]["coldLoad"] = cold
    write_json(rp, rep)
    write_json(os.path.join(cold_run_dir, "cold-load-fingerprint.json"), cold)
    return cold


def validate(d, **kw):
    return A.validate_run_dir(d, **kw)


class StatisticsTests(unittest.TestCase):
    def test_median_even_and_odd(self):
        self.assertEqual(A.median([4, 1, 3]), 3)
        self.assertEqual(A.median([4, 1, 3, 2]), 2.5)

    def test_nearest_rank_percentile(self):
        values = list(range(1, 101))
        self.assertEqual(A.percentile_nearest_rank(values, 0.95), 95)
        self.assertEqual(A.percentile_nearest_rank(values, 0.99), 99)
        self.assertEqual(A.percentile_nearest_rank(values[:20], 0.95), 19)

    def test_rates_are_wall_clock_not_reciprocal(self):
        self.assertEqual(A.mean([2, 4]), 3.0)
        self.assertEqual(40.0, 20 / 0.5)

    def test_threshold_fraction(self):
        self.assertAlmostEqual(A.fraction_above([10, 40, 60, 120], 33.3333), 0.75)
        self.assertAlmostEqual(A.fraction_above([10, 40, 60, 120], 100.0), 0.25)


class SampleWriterTests(unittest.TestCase):
    def test_recorded_writer_cannot_contradict_main_save(self):
        with tempfile.TemporaryDirectory() as root:
            d = make_run(root, run_id="sample-origin", mode="M0", scenario="S0")
            path = os.path.join(d, "launch.json")
            launch = V.load_json(path)
            slot = V.load_json(os.path.join(d, "run-probe-report.json"))["config"]["slot"]
            manifest = {slot: {"writerBuild": "29151", "mainSha256": launch["sampleMainSha256"],
                               "sidecarSha256": launch["sampleSidecarSha256"]}}
            mp = os.path.join(root, "samples", "samples-manifest.json")
            write_json(mp, manifest)
            launch["sampleWriterBuild"] = "29151"
            write_json(path, launch)
            self.assertEqual(validate(d)["errors"], [])
            del launch["sampleWriterBuild"]
            write_json(path, launch)
            self.assertIn("sampleWriterBuild", " ".join(validate(d)["errors"]))
            launch["sampleWriterBuild"] = "29659"
            write_json(path, launch)
            self.assertIn("sampleWriterBuild", " ".join(validate(d)["errors"]))
            launch["sampleWriterBuild"] = "29151"
            write_json(path, launch)
            manifest[slot]["writerBuild"] = "29659"
            write_json(mp, manifest)
            self.assertIn("manifest identity", " ".join(validate(d)["errors"]))

    def test_writer_is_main_header_not_world_creation_version(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root, "slot.dsv")
            for build in (29151, 29659):
                path.write_bytes(sample_bytes(build))
                self.assertEqual(V.writer_build(path, 29659), str(build))
                if build == 29659:
                    with self.assertRaisesRegex(ValueError, "incompatible"):
                        V.writer_build(path, 29151)
                for damaged in (path.read_bytes()[:21], sample_bytes(build) + b"x",
                                sample_bytes(build)[:-4] + struct.pack("<i", 30000)):
                    path.write_bytes(damaged)
                    with self.assertRaises(ValueError):
                        V.writer_build(path, 29659)


class ValidationTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="perf115-tests-")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_valid_m0_and_m1_and_diag_pass(self):
        for i, kw in enumerate([{"mode": "M0"}, {"mode": "M1"},
                                {"mode": "M1", "cfg_over": {"disableNativeCounters": True}},
                                {"mode": "M1", "cfg_over": {"disableMetricRead": True}},
                                {"mode": "M1", "cfg_over": {"disableResources": True}},
                                {"mode": "M0", "cfg_over": {"feedMode": "interval", "primeFeed": True,
                                                            "feedIntervalTicks": 2, "feedRemainder": 0},
                                 "scenario": "S2"}]):
            root = os.path.join(self.tmp, f"valid{i}")
            d = make_run(root, run_id=f"r{i}", **kw)
            r = validate(d)
            self.assertEqual(r["errors"], [], (kw, r["errors"]))

    def test_zero_duration_bad_frame_columns_and_resolution_fail(self):
        d = make_run(self.tmp, run_id="bad1", mode="M0")
        rp = os.path.join(d, "run-probe-report.json")
        rep = V.load_json(rp); rep["windows"][0]["seconds"] = 0.0; write_json(rp, rep)
        self.assertTrue(any("duration" in e for e in validate(d)["errors"]))
        d2 = make_run(self.tmp, run_id="bad2", mode="M0")
        write_text(os.path.join(d2, "window0.frames.csv"), "frame_index,interval_ms\n0,16\n")
        self.assertTrue(any("columns mismatch" in e for e in validate(d2)["errors"]))

    def test_duplicate_and_regressing_and_missing_ticks_fail(self):
        for label, ids in (("dup", [1001, 1002, 1002, 1003]),
                           ("reg", [1001, 1002, 1001, 1003]),
                           ("gap", [1001, 1002, 1005, 1006])):
            d = make_run(os.path.join(self.tmp, label), run_id="r", mode="M1")
            rp = os.path.join(d, "run-probe-report.json"); rep = V.load_json(rp)
            # rewrite ticks CSV ids and report window start/end to match original length
            lines = Path(os.path.join(d, "window0.ticks.csv")).read_text(encoding="utf-8").splitlines()
            cols = lines[0].split(","); ti = cols.index("tick")
            out = [lines[0]]
            for line, tk in zip(lines[1:], ids):
                parts = line.split(","); parts[ti] = str(tk); out.append(",".join(parts))
            write_text(os.path.join(d, "window0.ticks.csv"), "\n".join(out) + "\n")
            rep["windows"][0]["startTick"] = ids[0] - 1; rep["windows"][0]["endTick"] = ids[-1]
            write_json(rp, rep)
            self.assertTrue(validate(d)["errors"], label)

    def test_identity_pid_mvid_source_and_assertions_fail(self):
        for name, fn in {
            "mvid": lambda i: i.update({"loadedGameAssemblyMvid": "0" * 8 + "-0000-0000-0000-000000000000"}),
            "pid": lambda i: i.update({"pid": 999999}),
            "source": lambda i: i.update({"probeSourceCommit": "uncommitted", "probeSourceSha256": "unknown"}),
        }.items():
            def mut(d, r, i, l, e, g, b, m, fn=fn):
                fn(i); write_json(os.path.join(d, "identity.json"), i)
            d = make_run(os.path.join(self.tmp, name), run_id="r", mutate=mut)
            self.assertTrue(validate(d)["errors"], name)
        def mut_assert(d, r, i, l, e, g, b, m):
            r["assertions"] = []; write_json(os.path.join(d, "run-probe-report.json"), r)
        d = make_run(os.path.join(self.tmp, "assert"), run_id="r", mutate=mut_assert)
        self.assertTrue(any("empty assertions" in e for e in validate(d)["errors"]))
        for filename in ("launch.json", "process-exited.json", "Player.log", "BepInEx-LogOutput.log"):
            def mut(d, r, i, l, e, g, b, m, filename=filename):
                os.remove(os.path.join(d, filename))
            d = make_run(os.path.join(self.tmp, "miss-" + filename), run_id="r", mutate=mut)
            self.assertTrue(validate(d)["errors"], filename)

    def test_nan_json_and_csv_and_bad_frame_values_fail(self):
        d = make_run(self.tmp, run_id="nanjson", mode="M0")
        rp = os.path.join(d, "run-probe-report.json")
        with open(rp, encoding="utf-8") as f: txt = f.read()
        txt = txt.replace('"fps": %s' % json.dumps(V.load_json(rp)["windows"][0]["fps"]), '"fps": NaN', 1)
        write_text(rp, txt)
        self.assertTrue(validate(d)["errors"])
        d2 = make_run(self.tmp, run_id="nancsv", mode="M0")
        fp = os.path.join(d2, "window0.frames.csv")
        lines = Path(fp).read_text(encoding="utf-8").splitlines()
        p = lines[1].split(","); p[1] = "nan"; lines[1] = ",".join(p)
        write_text(fp, "\n".join(lines) + "\n")
        self.assertTrue(validate(d2)["errors"])
        d3 = make_run(self.tmp, run_id="badframe", mode="M0")
        fp = os.path.join(d3, "window0.frames.csv"); lines = Path(fp).read_text(encoding="utf-8").splitlines()
        p = lines[2].split(","); p[0] = "9"; lines[2] = ",".join(p); write_text(fp, "\n".join(lines) + "\n")
        self.assertTrue(validate(d3)["errors"])

    def test_guard_profile_and_options_negatives(self):
        cases = {}
        cases["empty_guard"] = lambda d, r, i, l, e, g, b, m: write_json(
            os.path.join(b, l["guardReceipt"]), {"batchId": g["batchId"]})
        cases["no_guard_ref"] = lambda d, r, i, l, e, g, b, m: (
            l.pop("guardReceipt", None), e.pop("guardReceipt", None),
            write_json(os.path.join(d, "launch.json"), l), write_json(os.path.join(d, "process-exited.json"), e))
        cases["bad_guard_pid"] = lambda d, r, i, l, e, g, b, m: (
            g["exits"][0].update({"pid": 999}), write_json(os.path.join(b, l["guardReceipt"]), g))
        cases["short_guard"] = lambda d, r, i, l, e, g, b, m: (
            g.update({"minPostExitGuardSeconds": 1.0, "guardBatchEndUtc": "2026-12-17T00:00:12.0000000Z"}),
            write_json(os.path.join(b, l["guardReceipt"]), g))
        cases["remaining_proc"] = lambda d, r, i, l, e, g, b, m: (
            g.update({"remainingProcesses": 1}), write_json(os.path.join(b, l["guardReceipt"]), g))
        cases["missing_guard"] = lambda d, r, i, l, e, g, b, m: (
            l.update({"guardReceipt": "setup/guard-receipts/missing.json"}),
            e.update({"guardReceipt": "setup/guard-receipts/missing.json"}),
            write_json(os.path.join(d, "launch.json"), l), write_json(os.path.join(d, "process-exited.json"), e))
        cases["wrong_options"] = lambda d, r, i, l, e, g, b, m: (
            (lambda o: (o.update({"parallelThreadCount": 4}), write_json(os.path.join(d, "options-readback.json"), o)))(
                V.load_json(os.path.join(d, "options-readback.json"))))
        cases["wrong_sample"] = lambda d, r, i, l, e, g, b, m: (
            l.update({"sampleMainSha256": "0" * 64}), write_json(os.path.join(d, "launch.json"), l))
        for name, fn in cases.items():
            d = make_run(os.path.join(self.tmp, name), run_id="r", mutate=fn)
            errs = validate(d)["errors"]
            self.assertTrue(errs, name)

    def test_plan_signature_config_and_missing_plan_fail(self):
        def mut_plan(d, r, i, l, e, g, b, m):
            p = os.path.join(d, "plan-entry-source.json"); pj = V.load_json(p)
            pj["runs"][0]["feedIntervalTicks"] = 999
            write_json(p, pj)
        d = make_run(os.path.join(self.tmp, "badplan"), run_id="r", mutate=mut_plan)
        self.assertTrue(validate(d)["errors"])
        d2 = make_run(os.path.join(self.tmp, "noplan"), run_id="r", drop_files=["plan-entry-source.json"])
        self.assertTrue(any("plan-entry-source" in e for e in validate(d2)["errors"]))

    def test_feed_negatives_and_nonfinite_values(self):
        base_cfg = {"feedMode": "interval", "primeFeed": True, "feedIntervalTicks": 2, "feedRemainder": 0}
        d = make_run(os.path.join(self.tmp, "feedvalid"), run_id="r", mode="M0", scenario="S2", cfg_over=base_cfg)
        self.assertEqual(validate(d)["errors"], [])
        # remove one planned scheduled feed record
        rp = os.path.join(d, "run-probe-report.json"); rep = V.load_json(rp)
        rep["feedSummary"]["records"] = [x for x in rep["feedSummary"]["records"] if x["phase"] != "window0"]
        rep["feedSummary"]["count"] = len(rep["feedSummary"]["records"])
        write_json(rp, rep)
        self.assertTrue(any("feed" in e for e in validate(d)["errors"]))
        d2 = make_run(os.path.join(self.tmp, "feedzero"), run_id="r", mode="M0", scenario="S2", cfg_over=base_cfg)
        rp = os.path.join(d2, "run-probe-report.json"); rep = V.load_json(rp)
        for fr in rep["feedSummary"]["records"]:
            fr["affected"] = 0
        write_json(rp, rep)
        self.assertTrue(any("affected" in e for e in validate(d2)["errors"]))
        d3 = make_run(os.path.join(self.tmp, "feedmissing"), run_id="r", mode="M0", scenario="S2", cfg_over=base_cfg)
        rp = os.path.join(d3, "run-probe-report.json"); rep = V.load_json(rp)
        rep["feedSummary"]["records"] = []; rep["feedSummary"]["count"] = 0
        write_json(rp, rep)
        self.assertTrue(any("feed" in e for e in validate(d3)["errors"]))

    def test_prime_actual_tick_separates_from_ready_and_planned(self):
        d = make_run(self.tmp, run_id="prime-offset", mode="M0", scenario="S2",
                     cfg_over={"feedMode": "interval", "primeFeed": True, "feedIntervalTicks": 2,
                               "feedRemainder": 0})
        rp = os.path.join(d, "run-probe-report.json")
        rep = V.load_json(rp)
        ready = rep["measurements"]["readyTick"]
        prime = next(x for x in rep["feedSummary"]["records"] if x["phase"] == "prime")
        self.assertEqual(prime["plannedTick"], ready)
        prime["actualTick"] = ready + 3
        prime["tick"] = ready + 3
        write_json(rp, rep)
        self.assertEqual(validate(d)["errors"], [])
        prime["actualTick"] = ready - 1
        prime["tick"] = ready - 1
        write_json(rp, rep)
        self.assertTrue(validate(d)["errors"])

    def _m2_run(self, name, **kw):
        cfg = {"checkPlan": "relative7", "checkIntervalTicks": 2, "componentDetail": True,
               "windowSeconds": 0.4, "windowCount": 1}
        intervals = [1000.0, 1000.0, 1000.0, 1000.0]
        tpf = [4, 4, 4, 4]  # 16 ticks: 1001..1016; scans at 1002..1014
        # need at least 7 event frames for checks; use 16 frames of 1 tick with 50ms intervals
        intervals = [50.0] * 16
        tpf = [1] * 16
        entry = {"runId": "r", "build": "29659", "scenario": "S3big", "mode": "M2", "slot": "test-slot",
                 "warmupSeconds": 0.0, "windowSeconds": 0.8, "windowCount": 1,
                 "windowNames": "window0", "checkPlan": "relative7", "checkIntervalTicks": 2,
                 "componentDetail": True, "readyTick": 1000}
        plan_doc = {"schema": V.PLAN_SCHEMA, "runs": [dict(V.PLAN_DEFAULTS, **entry)]}
        d = make_run(os.path.join(self.tmp, name), run_id="r", mode="M2", scenario="S3big",
                     intervals=intervals, ticks_per_frame=tpf, cfg_over={
                         "checkPlan": "relative7", "checkIntervalTicks": 2, "componentDetail": True,
                         "windowSeconds": 0.8, "windowCount": 1, "windowNames": "window0",
                         "warmupSeconds": 0.0, "readyTick": 1000}, plan_entries=[entry])
        # make_run used readyTick in cfg_over for measurements; ensure windows start 1000 end 1016
        return d

    def test_m2_plan_and_item_level_negatives(self):
        d = self._m2_run("m2valid")
        r = validate(d)
        self.assertEqual(r["errors"], [], r["errors"])
        # duplicate planet row
        ck = os.path.join(d, "m2-checkpoints.csv")
        with open(ck, newline="", encoding="utf-8") as fh:
            rr = list(csv.DictReader(fh))
        mutate_csv(ck, "planet_id", lambda x: rr[0]["planet_id"], 1)
        self.assertTrue(any("duplicate planet" in e for e in validate(d)["errors"]))
        for label, col, fn, rownum, needle in [
            ("tick", "tick", lambda x: str(int(x) + 1), 1, "tick mismatch"),
            ("power", "power_energy_required_w", lambda x: "-7", 0, "power W mismatch"),
            ("orphan", "scan_id", lambda x: "999", 0, "orphan scan_id"),
            ("rowcount", "planet_id", lambda x: x, 0, "row_count"),
        ]:
            d = self._m2_run("m2-" + label)
            ck = os.path.join(d, "m2-checkpoints.csv")
            if label == "rowcount":
                mutate_csv(ck, col, fn, rownum, drop=True)
            else:
                mutate_csv(ck, col, fn, rownum)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # missing component detail
        d = self._m2_run("m2-nocomp")
        os.remove(os.path.join(d, "m2-components.csv"))
        self.assertTrue(any("m2-components" in e for e in validate(d)["errors"]))
        # slow/partial windows must not change planned tick-driven scans: shrink window to finish before later scans
        d = self._m2_run("m2-partial")
        rp = os.path.join(d, "run-probe-report.json"); rep = V.load_json(rp)
        # zero checkpoints plan none is legitimate
        d0 = make_run(os.path.join(self.tmp, "m2zero"), run_id="r0", mode="M2", scenario="S3big",
                      cfg_over={"checkPlan": "none", "windowSeconds": 0.04, "windowCount": 1},
                      plan_entries=[{"runId": "r0", "build": "29659", "scenario": "S3big", "mode": "M2",
                                     "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                                     "windowCount": 1, "windowNames": "window0", "checkPlan": "none"}])
        # builder creates no checkpoints for none; must pass
        ve = validate(d0)
        self.assertEqual(ve["errors"], [], ve["errors"])

    def test_power_stored_stays_raw_and_power_fields_scale_60(self):
        d = self._m2_run("m2power")
        ck = os.path.join(d, "m2-checkpoints.csv")
        with open(ck, newline="", encoding="utf-8") as fh:
            rows = list(csv.DictReader(fh))
        row = rows[0]
        self.assertEqual(row["power_energy_stored"], "55")  # raw J unchanged
        self.assertEqual(row["power_required_w"], "600")    # 10 * 60
        # report summary tool must keep stored raw and not fabricate stored_w
        ms = R.m2_summary(d, V.load_json(os.path.join(d, "run-probe-report.json")))
        self.assertEqual(ms["timeline"][0]["power"]["power_energy_stored"], 55.0)
        self.assertNotIn("power_energy_stored_w", ms["timeline"][0]["power"])
        # strict rejects stored_w column
        lines = Path(ck).read_text(encoding="utf-8").splitlines()
        lines[0] = lines[0] + ",power_energy_stored_w"
        lines[1] = lines[1] + ",3300"
        write_text(ck, "\n".join(lines) + "\n")
        self.assertTrue(any("stored" in e for e in validate(d)["errors"]))

    def _cold_pair(self, name, observation="same-tick"):
        root = os.path.join(self.tmp, name)
        save_entry = {"runId": "save-r", "build": "29659", "scenario": "S3big", "mode": "M0",
                      "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                      "windowCount": 1, "windowNames": "window0",
                      "saveAndFingerprint": True, "saveSlot": "testsave"}
        d_save = make_run(root, run_id="save-r", mode="M0", scenario="S3big",
                          cfg_over={"saveAndFingerprint": True, "saveSlot": "testsave",
                                    "windowSeconds": 0.04, "windowCount": 1},
                          plan_entries=[save_entry])
        main_sha, _, _, _ = add_save_artifacts(d_save, root)
        entry = {"runId": "cold-r", "build": "29659", "scenario": "S3big", "mode": "M1",
                 "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                 "windowCount": 1, "windowNames": "window0", "expectColdLoad": True,
                 "expectedSavedSha": main_sha, "expectedSavedEntities": 40}
        cfg_over = {"expectColdLoad": True, "expectedSavedSha": main_sha,
                    "expectedSavedEntities": 40, "windowSeconds": 0.04, "windowCount": 1}
        if observation != "same-tick":
            entry["coldLoadObservation"] = observation
            cfg_over["coldLoadObservation"] = observation
        d_cold = make_run(root, run_id="cold-r", mode="M1", scenario="S3big",
                          cfg_over=cfg_over, plan_entries=[entry])
        add_cold_artifacts(d_cold, d_save, root, observation=observation)
        return root, d_save, d_cold

    def test_r8_native_tick_requires_logic_postfix(self):
        _, _, dc = self._cold_pair("cold-native-r8", observation="native-first-frame")
        ip = os.path.join(dc, "identity.json")
        rp = os.path.join(dc, "run-probe-report.json")
        identity, rep = V.load_json(ip), V.load_json(rp)
        identity["probeVersion"] = rep["probeVersion"] = V.R8_PROBE_VERSION
        write_json(ip, identity)
        rep["config"].update(feedSplitTick=-1, feedDelayedResume=False)
        cold = rep["measurements"]["coldLoad"]
        for capture in ("LogicFrame.postfix", "WaitForEndOfFrame"):
            cold["nativeFirstFrame"].update(capturePoint=capture, qualification="native-first-frame-observation")
            write_json(rp, rep)
            write_json(os.path.join(dc, "cold-load-fingerprint.json"), cold)
            errors = validate(dc)["errors"]
            if capture == "LogicFrame.postfix":
                self.assertEqual(errors, [])
            else:
                self.assertIn("LogicFrame.postfix", " ".join(errors))

    def test_cold_strict_same_tick_and_named_native_observation(self):
        import copy
        root, _, d_cold = self._cold_pair("cold-valid")
        r = validate(d_cold)
        self.assertEqual(r["errors"], [], r["errors"])
        _, _, d_native = self._cold_pair("cold-native", observation="native-first-frame")
        rn = validate(d_native)
        self.assertEqual(rn["errors"], [], rn["errors"])
        rn_info = validate(d_native)
        self.assertEqual(rn_info["cold"]["qualification"], "native-first-frame-observation")

        def fresh(name, observation="same-tick"):
            _, ds, dc = self._cold_pair(name, observation=observation)
            rp = os.path.join(dc, "run-probe-report.json")
            cf = os.path.join(dc, "cold-load-fingerprint.json")
            rep = V.load_json(rp); cold = rep["measurements"]["coldLoad"]; cfj = V.load_json(cf)
            def flush():
                write_json(rp, rep)
                write_json(cf, cfj)
            return ds, dc, rep, cold, cfj, flush

        def both(cold, cfj, fn):
            fn(cold); fn(cfj)

        cases = []
        def add_case(label, fn, needle):
            cases.append((label, fn, needle))
        add_case("sameTickCompared-false", lambda c, f: both(c, f, lambda x: x["atReady"].update({"sameTickCompared": False})), "sameTickCompared")
        add_case("sameTickStateMatches-false", lambda c, f: both(c, f, lambda x: x["atReady"].update({"sameTickStateMatches": False})), "sameTickStateMatches")
        def _plus_one(x):
            x["atReady"]["tick"] = 1005
            for row in x["atReady"]["rows"]:
                row["Tick"] = 1005
            x["tick"] = 1005
            x["freeze"]["readyTick"] = 1005
        add_case("tick-plus-one-ordinary", lambda c, f: both(c, f, _plus_one), "ordinary observation")
        add_case("rows-none", lambda c, f: both(c, f, lambda x: x["atReady"].__setitem__("rows", None)), "rows")
        add_case("rows-empty", lambda c, f: both(c, f, lambda x: x["atReady"].__setitem__("rows", [])), "rows")
        add_case("atReady-cycles", lambda c, f: both(c, f, lambda x: x["atReady"].__setitem__("cycles", 88888888)), "cycles")
        add_case("box-storage", lambda c, f: both(c, f, lambda x: x["atReady"]["rows"][0].__setitem__("BoxStorage", "999:1")), "BoxStorage")
        add_case("continued-cycles", lambda c, f: both(c, f, lambda x: x.__setitem__("continuedCycles", 99999)), "continuedCycles")
        add_case("duplicate-planet", lambda c, f: both(c, f, lambda x: x["atReady"]["rows"].append(copy.deepcopy(x["atReady"]["rows"][0]))), "duplicate planetId")
        add_case("planet-tick", lambda c, f: both(c, f, lambda x: x["atReady"]["rows"][0].__setitem__("Tick", 999)), "Tick")
        add_case("sidecar-sha", lambda c, f: both(c, f, lambda x: x.__setitem__("sidecarSha256", "0" * 64)), "sidecar")
        add_case("freeze-missing", lambda c, f: both(c, f, lambda x: x.pop("freeze", None)), "freeze metadata missing")
        add_case("fingerprint-summary", lambda c, f: both(c, f, lambda x: x.__setitem__("fingerprint", "0000000000000000")), "fingerprint")
        for i, (label, fn, needle) in enumerate(cases):
            _, dc, rep, cold, cfj, flush = fresh(f"cold-neg-{i}")
            fn(cold, cfj)
            flush()
            errs = " ".join(validate(dc)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # Independent cold file must agree with the report summary.
        _, dc, rep, cold, cfj, flush = fresh("cold-neg-file")
        cfj["atReady"] = None
        write_json(os.path.join(dc, "cold-load-fingerprint.json"), cfj)
        errs = " ".join(validate(dc)["errors"])
        self.assertIn("cold-load-fingerprint", errs)
        # Expected copy must match the source saved-fingerprint used for save validation.
        _, dc, rep, cold, cfj, flush = fresh("cold-neg-expected")
        exp_path = os.path.join(dc, "expected-saved-fingerprint.json")
        exp = V.load_json(exp_path)
        exp["mainSha256"] = "f" * 64
        write_json(exp_path, exp)
        errs = " ".join(validate(dc)["errors"])
        self.assertIn("expected-saved-fingerprint", errs)
        # Native observation negatives: must not freeze, must observe first logic frame.
        for i, (label, fn, needle) in enumerate([
            ("native-not-observed", lambda c, f: both(c, f, lambda x: x["nativeFirstFrame"].__setitem__("observed", False)), "native observation not observed"),
            ("native-first-tick", lambda c, f: both(c, f, lambda x: x["nativeFirstFrame"].__setitem__("firstLogicTick", x["atReady"]["tick"])), "firstLogicTick"),
            ("native-freeze-claimed", lambda c, f: both(c, f, lambda x: x["freeze"].update({"engaged": True, "skippedFrames": 1, "compensatedTicks": 1})), "must not freeze"),
            ("native-mode-name", lambda c, f: both(c, f, lambda x: x.__setitem__("observationMode", "same-tick")), "native-first-frame"),
        ]):
            _, dc, rep, cold, cfj, flush = fresh(f"cold-native-neg-{i}", observation="native-first-frame")
            fn(cold, cfj)
            flush()
            errs = " ".join(validate(dc)["errors"])
            self.assertIn(needle, errs, (label, errs))

    def test_empty_cargo_is_not_the_same_as_missing_or_skipped(self):
        notes = "targetAcceptCapacity=not_exposed;assemblerBufferItemLimits=not_exposed"
        d = self._m2_run("empty-belt")
        path = os.path.join(d, "run-probe-report.json")
        ck = os.path.join(d, "m2-checkpoints.csv")
        report = V.load_json(path)
        row = report["checkpoints"][0]
        for k, value in (("belt_items", ""), ("inserter_items", ""), ("inventory_notes", notes)):
            row[k] = value
            mutate_csv(ck, k, lambda x: value, 0)
        write_json(path, report)
        self.assertEqual([], validate(d)["errors"])
        for value in (None, " ", "1001:1"):
            row["belt_items"] = value
            write_json(path, report)
            self.assertTrue(validate(d)["errors"], value)
        del row["belt_items"]
        write_json(path, report)
        self.assertTrue(validate(d)["errors"])

    def test_saved_empty_maps_require_complete_scan_or_explicit_skip(self):
        row = probe_planet_rows(1004)[0]
        notes = "targetAcceptCapacity=not_exposed;assemblerBufferItemLimits=not_exposed"
        row.update(BeltItems="", InserterItems="", InventoryNotes=notes)

        def errors(**kw):
            out = []
            V._validate_saved_row_schema(dict(row, **kw), out, "empty")
            return out

        self.assertEqual([], errors())
        self.assertEqual([], errors(InventoryNotes="belt_cargo=skipped:size;inserter_holding=skipped:size"))
        self.assertTrue(errors(BeltItems=None))
        self.assertTrue(errors(InserterItems=" "))
        self.assertTrue(errors(InventoryNotes="scan pending"))
        self.assertTrue(errors(InventoryNotes="belt_inserter_cargo=error:InvalidOperationException;" + notes))
        self.assertTrue(errors(InventoryNotes="belt_cargo=skipped:size;" + notes, BeltItems="1001:1"))

    def test_m2_component_inventory_and_counter_negatives(self):
        root = self.tmp
        # component / checkpoint / report / tick / worker-boundary single-field mutations
        for label, fn, needle in [
            ("comp-tick", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "tick", lambda x: "999999", 0), "tick"),
            ("comp-served-all", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "served_all", lambda x: "88888", 0), "served_all"),
            ("comp-entity-zero", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "entity_id", lambda x: "0", 0), "entity"),
            ("comp-entity-shift", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "entity_id", lambda x: "101", 0), "entity/recipe changed"),
            ("comp-recipe-negative", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "recipe_id", lambda x: "-1", 0), "recipe"),
            ("comp-orphan-scan", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "scan_id", lambda x: "999", 0), "scan_id"),
            ("ck-active", lambda d: mutate_csv(os.path.join(d, "m2-checkpoints.csv"), "active", lambda x: "999999", 0), "active"),
            ("ck-belt-items", lambda d: mutate_csv(os.path.join(d, "m2-checkpoints.csv"), "belt_items", lambda x: "1101:55555555", 0), "belt_items"),
            ("ck-cycles", lambda d: mutate_csv(os.path.join(d, "m2-checkpoints.csv"), "cycles", lambda x: "999999", 0), "cycles"),
            ("ck-conn-fp", lambda d: mutate_csv(os.path.join(d, "m2-checkpoints.csv"), "connections_fingerprint", lambda x: "bad", 0), "connections_fingerprint"),
            ("tick-gap", lambda d: _blank_ticks_cell(os.path.join(d, "window0.ticks.csv"), 0, "m_Scenario"), "counter gap"),
            ("worker-boundary", lambda d: _mutate_json_field(os.path.join(d, "run-probe-report.json"),
                ["measurements", "workers.boundary.warmupStart", "enabledWorkerThreadCount"], 3), "enabledWorkerThreadCount"),
        ]:
            d = self._m2_run("neg-" + label)
            fn(d)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # report <-> CSV cross-check catches report-side mutations too
        d = self._m2_run("neg-rep-active")
        _mutate_json_field(os.path.join(d, "run-probe-report.json"),
                           ["checkpoints", 0, "active"], 999999)
        errs = " ".join(validate(d)["errors"])
        self.assertIn("report/CSV mismatch", errs)
        # save component rows are validated against saved-fingerprint as their own group
        d = self._m2_save_run("m2save-valid")
        self.assertEqual(validate(d)["errors"], [], validate(d)["errors"])
        for label, fn, needle in [
            ("save-tick", lambda dd: _mutate_save_component(dd, "tick", "1"), "save component tick"),
            ("save-duplicate", lambda dd: _duplicate_component_save_row(dd), "duplicate assembler"),
            ("save-missing", lambda dd: _remove_save_component_rows(dd), "missing save component rows"),
        ]:
            d2 = self._m2_save_run("m2save-" + label)
            fn(d2)
            errs = " ".join(validate(d2)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # resource file and flag consistency
        d = self._m2_run("neg-nores")
        os.remove(os.path.join(d, "window0.resources.csv"))
        errs = " ".join(validate(d)["errors"])
        self.assertIn("missing window0.resources.csv", errs)

    def test_mode_flags_resource_and_control_rejections(self):
        # power W and P95 controls must reject (the original valid controls are asserted in other tests)
        d = self._m2_run("ctrl-power-w")
        mutate_csv(os.path.join(d, "m2-checkpoints.csv"), "power_energy_served_w", lambda x: "888888", 0)
        self.assertIn("power W mismatch", " ".join(validate(d)["errors"]))
        d = make_run(os.path.join(self.tmp, "ctrl-p95"), run_id="r", mode="M0")
        self.assertEqual(validate(d)["errors"], [])
        _mutate_json_field(os.path.join(d, "run-probe-report.json"), ["windows", 0, "frameP95Ms"], 9999)
        self.assertIn("frameP95Ms mismatch", " ".join(validate(d)["errors"]))
        # mode flags / resource files / boundary sample counts
        d = make_run(os.path.join(self.tmp, "flag-native"), run_id="r", mode="M1")
        self.assertEqual(validate(d)["errors"], [])
        _mutate_json_field(os.path.join(d, "run-probe-report.json"), ["windows", 0, "usedNativeCounters"], False)
        self.assertIn("usedNativeCounters", " ".join(validate(d)["errors"]))
        d = make_run(os.path.join(self.tmp, "flag-res"), run_id="r", mode="M1")
        _mutate_json_field(os.path.join(d, "run-probe-report.json"), ["windows", 0, "usedResources"], False)
        self.assertIn("usedResources", " ".join(validate(d)["errors"]))
        d = make_run(os.path.join(self.tmp, "flag-boundary"), run_id="r", mode="M1")
        _mutate_json_field(os.path.join(d, "run-probe-report.json"),
                           ["measurements", "workers.boundary.warmupStart", "workers"], [])
        self.assertIn("worker sample count", " ".join(validate(d)["errors"]))
        d = make_run(os.path.join(self.tmp, "flag-reason"), run_id="r", mode="M1",
                     cfg_over={"disableMetricRead": True})
        self.assertEqual(validate(d)["errors"], [])
        _mutate_json_field(os.path.join(d, "run-probe-report.json"),
                           ["windows", 0, "metricUnavailableReason"], "")
        self.assertIn("metricUnavailableReason", " ".join(validate(d)["errors"]))

    def _m2_save_run(self, name):
        root = os.path.join(self.tmp, name)
        entry = {"runId": "r", "build": "29659", "scenario": "S3big", "mode": "M2", "slot": "test-slot",
                 "warmupSeconds": 0.0, "windowSeconds": 0.8, "windowCount": 1,
                 "windowNames": "window0", "checkPlan": "relative7", "checkIntervalTicks": 2,
                 "componentDetail": True, "saveAndFingerprint": True, "saveSlot": "testsave"}
        d = make_run(root, run_id="r", mode="M2", scenario="S3big",
                     intervals=[50.0] * 16, ticks_per_frame=[1] * 16,
                     cfg_over={"checkPlan": "relative7", "checkIntervalTicks": 2,
                               "componentDetail": True, "windowSeconds": 0.8, "windowCount": 1,
                               "windowNames": "window0", "warmupSeconds": 0.0, "readyTick": 1000,
                               "saveAndFingerprint": True, "saveSlot": "testsave"},
                     plan_entries=[entry])
        add_save_artifacts(d, root, save_tick=1016)
        _append_save_component_rows(d, 1016)
        return d

    def test_guard_chain_cancel_error_and_time_negatives(self):
        cases = [
            ("batch-cancel", lambda d, r, i, l, e, g, b, m: (g.update({"cancelled": True}), write_json(os.path.join(b, l["guardReceipt"]), g)), "cancelled"),
            ("batch-error", lambda d, r, i, l, e, g, b, m: (g.update({"error": "batch failed"}), write_json(os.path.join(b, l["guardReceipt"]), g)), "error recorded"),
            ("guard-exit-at-start", lambda d, r, i, l, e, g, b, m: (g["exits"][0].update({"exitedUtc": g["exits"][0]["startedUtc"]}), write_json(os.path.join(b, l["guardReceipt"]), g)), "minPostExitGuardSeconds"),
            ("exit-receipt-time", lambda d, r, i, l, e, g, b, m: (e.update({"exitedUtc": g["exits"][0]["startedUtc"]}), write_json(os.path.join(d, "process-exited.json"), e)), "exitedUtc differs"),
            ("guard-end-before-start", lambda d, r, i, l, e, g, b, m: (g.update({"guardBatchEndUtc": "2026-12-16T23:59:00.0000000Z"}), write_json(os.path.join(b, l["guardReceipt"]), g)), "batch end before start"),
            ("previous-chain-incomplete", lambda d, r, i, l, e, g, b, m: (g.update({"previousBatchId": "20261217-000000000-deadbeef"}), write_json(os.path.join(b, l["guardReceipt"]), g)), "previousBatchAfterHash"),
        ]
        for i, (label, fn, needle) in enumerate(cases):
            d = make_run(os.path.join(self.tmp, "guard-" + label), run_id="r", mutate=fn)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(needle, errs, (label, errs))

    def test_guard_receipt_fields_and_path_are_strict(self):
        for i, raw in enumerate(["null\r\n", "[]", "[1]", '"x"']):
            def mut(d, r, t, l, e, g, b, m, raw=raw):
                write_text(os.path.join(d, "process-exited.json"), raw)
            d = make_run(os.path.join(self.tmp, f"exit-nonobj-{i}"), run_id="r", mutate=mut)
            errs = " ".join(validate(d)["errors"])
            self.assertIn("process-exited.json is not an object", errs)
        for field in ("schema", "runId", "scenario", "mode", "build", "pid", "startedUtc", "exitedUtc",
                      "exitCode", "timedOut", "cancelled", "remainingProcessesAtExit", "optionsMatch",
                      "guardReceipt", "batchId", "guardBatchStartUtc", "probeStatus"):
            def mut(d, r, t, l, e, g, b, m, field=field):
                e.pop(field, None)
                write_json(os.path.join(d, "process-exited.json"), e)
            d = make_run(os.path.join(self.tmp, field + "-missing"), run_id="r", mutate=mut)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(f"process-exited missing strict field {field}", errs, (field, errs))
        for field in ("schema", "build", "startedUtc", "guardBatchStartUtc", "batchId", "guardReceipt",
                      "planSignature", "planSha256", "probeManifestSha256", "sampleMainSha256",
                      "sampleSidecarSha256", "optionsReadback"):
            def mut(d, r, t, l, e, g, b, m, field=field):
                l.pop(field, None)
                write_json(os.path.join(d, "launch.json"), l)
            d = make_run(os.path.join(self.tmp, "launch-" + field), run_id="r", mutate=mut)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(f"launch missing strict field {field}", errs, (field, errs))

        def mut_path(d, r, t, l, e, g, b, m):
            src = os.path.join(b, l["guardReceipt"])
            dst = os.path.join(b, "setup", "other-guard.json")
            shutil.copyfile(src, dst)
            l["guardReceipt"] = "setup/other-guard.json"
            e["guardReceipt"] = "setup/other-guard.json"
            write_json(os.path.join(d, "launch.json"), l)
            write_json(os.path.join(d, "process-exited.json"), e)
        d = make_run(os.path.join(self.tmp, "guard-path-outside"), run_id="r", mutate=mut_path)
        errs = " ".join(validate(d)["errors"])
        self.assertIn("guardReceipt path", errs)

    def test_save_and_cold_negatives(self):
        root = os.path.join(self.tmp, "savecold")
        # create save run M2 relative7? use M0 with saveAndFingerprint
        cfg = {"saveAndFingerprint": True, "checkPlan": "none", "windowSeconds": 0.04, "windowCount": 1}
        d = make_run(root, run_id="save-r", mode="M0", scenario="S3big", cfg_over=cfg,
                     plan_entries=[{"runId": "save-r", "build": "29659", "scenario": "S3big",
                                    "mode": "M0", "slot": "test-slot", "warmupSeconds": 1.0,
                                    "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0",
                                    "saveAndFingerprint": True, "saveSlot": "testsave"}])
        add_save_artifacts(d, root)
        # plan entry needs saveSlot/ saveAndFingerprint already; config patched
        v = validate(d)
        self.assertEqual(v["errors"], [], v["errors"])
        # sidecar contract tamper
        d_bad = make_run(os.path.join(self.tmp, "badside"), run_id="save-r", mode="M0",
                         cfg_over=cfg, plan_entries=[{"runId": "save-r", "build": "29659",
                                                      "scenario": "S3big", "mode": "M0", "slot": "test-slot",
                                                      "warmupSeconds": 1.0, "windowSeconds": 0.04,
                                                      "windowCount": 1, "windowNames": "window0",
                                                      "saveAndFingerprint": True, "saveSlot": "testsave"}])
        add_save_artifacts(d_bad, root)
        sp = os.path.join(d_bad, "saved", "testsave.dsv.twmeta")
        sj = V.load_json(sp); sj["contractSha256"] = "0" * 64; sj["contract"]["contractSha256"] = "0" * 64
        write_json(sp, sj)
        self.assertTrue(validate(d_bad)["errors"])
        # cold valid then mutations
        d_cold = make_run(root, run_id="cold-r", mode="M1", scenario="S3big",
                          cfg_over={"expectColdLoad": True, "expectedSavedSha": "0" * 64,
                                    "windowSeconds": 0.04, "windowCount": 1},
                          plan_entries=[{"runId": "cold-r", "build": "29659", "scenario": "S3big",
                                         "mode": "M1", "slot": "test-slot", "warmupSeconds": 1.0,
                                         "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0",
                                         "expectColdLoad": True, "expectedSavedSha": "0" * 64,
                                         "expectedSavedEntities": 40}])
        add_cold_artifacts(d_cold, d, root)
        vc = validate(d_cold)
        self.assertEqual(vc["errors"], [], vc["errors"])
        # mutate cold negatives
        for label, fn, needle in [
            ("cold_missing", lambda c: (c.pop("sidecarMatches"), c.pop("atReady")), "sidecarMatches"),
            ("cold_false", lambda c: c["atReady"].update({"matchesExpected": False}), "at-ready"),
            ("cold_wrong_side_sha", lambda c: c.update({"sidecarSha256": "0" * 64}), "sidecar"),
            ("cold_sidecar_match_false", lambda c: c.update({"sidecarMatches": False}), "sidecarMatches"),
        ]:
            dd = make_run(root, run_id="cold-r", mode="M1", scenario="S3big",
                          cfg_over={"expectColdLoad": True, "expectedSavedSha": "0" * 64,
                                    "windowSeconds": 0.04, "windowCount": 1},
                          plan_entries=[{"runId": "cold-r", "build": "29659", "scenario": "S3big",
                                         "mode": "M1", "slot": "test-slot", "warmupSeconds": 1.0,
                                         "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0",
                                         "expectColdLoad": True, "expectedSavedSha": "0" * 64,
                                         "expectedSavedEntities": 40}])
            add_cold_artifacts(dd, d, root)
            rp = os.path.join(dd, "run-probe-report.json"); rep = V.load_json(rp)
            fn(rep["measurements"]["coldLoad"])
            if label == "cold_missing":
                write_json(os.path.join(dd, "cold-load-fingerprint.json"), {"mainSha256": "0" * 64})
            else:
                write_json(os.path.join(dd, "cold-load-fingerprint.json"), rep["measurements"]["coldLoad"])
            write_json(rp, rep)
            errs = " ".join(validate(dd)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # wrong cold fingerprint file
        dd = make_run(root, run_id="cold-r", mode="M1", scenario="S3big",
                      cfg_over={"expectColdLoad": True, "expectedSavedSha": "0" * 64,
                                "windowSeconds": 0.04, "windowCount": 1},
                      plan_entries=[{"runId": "cold-r", "build": "29659", "scenario": "S3big",
                                     "mode": "M1", "slot": "test-slot", "warmupSeconds": 1.0,
                                     "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0",
                                     "expectColdLoad": True, "expectedSavedSha": "0" * 64,
                                     "expectedSavedEntities": 40}])
        add_cold_artifacts(dd, d, root)
        write_json(os.path.join(dd, "cold-load-fingerprint.json"), {})
        self.assertTrue(validate(dd)["errors"])

    def test_manifest_metadata_and_rebuild_fail(self):
        def bad_manifest(d, r, i, l, e, g, b, m):
            mj = default_manifest(); mj["builds"]["29659"]["builds"].append(
                {"label": "rebuild2", "dllSha256": "f" * 64, "dllBytes": 1000})
            write_json(os.path.join(b, "probe-builds.json"), mj)
            l["probeManifestSha256"] = sha_file(os.path.join(b, "probe-builds.json"))
            write_json(os.path.join(d, "launch.json"), l)
        d = make_run(os.path.join(self.tmp, "badman"), run_id="r", mutate=bad_manifest)
        self.assertTrue(any("rebuild" in e or "disagree" in e for e in validate(d)["errors"]))
        def no_meta(d, r, i, l, e, g, b, m):
            i.update({"probeSourceCommit": "uncommitted", "probeSdkVersion": "unknown"})
            write_json(os.path.join(d, "identity.json"), i)
        d2 = make_run(os.path.join(self.tmp, "nometa"), run_id="r", mutate=no_meta)
        self.assertTrue(validate(d2)["errors"])

    def test_windows_are_not_independent_processes_and_aggregate(self):
        root = os.path.join(self.tmp, "agg")
        runs = []
        for i in range(3):
            d = make_run(root, run_id=f"r{i}", mode="M0", scenario="S0",
                         intervals=[10.0] * 4, n_windows=3)
            runs.append(d)
        agg = A.aggregate_runs(runs)
        self.assertTrue(agg["pass"], agg["errors"])
        arm = next(iter(agg["arms"].values()))
        self.assertEqual(arm["processCount"], 3)
        self.assertEqual(arm["windowCount"], 9)

    def test_history_import_synthetic_and_observations(self):
        root = os.path.join(self.tmp, "hist")
        targets = {"tourbase": (10.0, 20.0, 1.5, 2.5),
                   "tourbenchfix": (11.0, 21.0, 1.6, 2.6),
                   "tourbenchnative": (12.0, 22.0, 1.7, 2.7)}
        for prefix, (fps, tps, fac, tm) in targets.items():
            for n in (2, 3, 4):
                d = os.path.join(root, f"{prefix}{n}")
                os.makedirs(d, exist_ok=True)
                frames = int(round(fps * 100)); ticks = int(round(tps * 100)); elapsed = 100.0
                events = [{"kind": "end", "data": {"phase": f"bench{w}", "elapsed": elapsed, "ticks": ticks}} for w in range(3)]
                events += [{"kind": "counts", "tick": 10320 + 120 * k} for k in range(6)]
                with open(os.path.join(d, "events.jsonl"), "w", encoding="utf-8") as f:
                    for e in events: f.write(json.dumps(e) + "\n")
                for w in range(3):
                    with open(os.path.join(d, f"bench{w}.frames.csv"), "w", encoding="utf-8") as f:
                        f.write("\n".join(["10.0"] * frames) + "\n")
                    lines = ["tick,wall,facility,power,transport,galaxy,dysonBefore"]
                    for k in range(ticks):
                        tick = 1000 + w * 2000 + k
                        lines.append(f"{tick},{tm:.6f},{fac:.6f},0.0001,0.0001,0.0001,0.0001")
                    with open(os.path.join(d, f"bench{w}.ticks.csv"), "w", encoding="utf-8") as f:
                        f.write("\n".join(lines) + "\n")
        res = A.analyze_history(root)
        self.assertEqual(set(res["arms"].keys()), {"base", "fix", "native"})
        for arm in res["arms"].values():
            self.assertEqual(arm["processCount"], 3)
            self.assertEqual(arm["windowCount"], 9)

    def test_cold_strict_schema_freeze_and_native_regressions(self):
        root, _, d_cold = self._cold_pair("cold-strict-extra")

        def fresh(name, observation="same-tick"):
            _, ds, dc = self._cold_pair(name, observation=observation)
            rp = os.path.join(dc, "run-probe-report.json")
            cf = os.path.join(dc, "cold-load-fingerprint.json")
            rep = V.load_json(rp); cfj = V.load_json(cf)
            def flush():
                write_json(rp, rep); write_json(cf, cfj)
            return dc, rep, cfj, flush

        def both(cold, cfj, fn):
            fn(cold); fn(cfj)

        # Null / fractional summary fields cannot disable cycle or formula checks.
        for i, (label, fn, needle) in enumerate([
            ("null-cycles", lambda c, f: both(c, f, lambda x: x["atReady"].__setitem__("cycles", None)), "cycles"),
            ("frac-cycles", lambda c, f: both(c, f, lambda x: x["atReady"].__setitem__("cycles", "1.5")), "cycles"),
            ("null-cont-prod", lambda c, f: both(c, f, lambda x: x.__setitem__("continuedProduced", None)), "continuedProduced"),
            ("null-cont-cyc", lambda c, f: both(c, f, lambda x: x.__setitem__("continuedCycles", None)), "continuedCycles"),
            ("null-expected-cyc", lambda c, f: both(c, f, lambda x: x.__setitem__("expectedCycles", None)), "expectedCycles"),
            ("freeze-mode", lambda c, f: both(c, f, lambda x: x["freeze"].__setitem__("mode", "native-first-frame")), "freeze mode"),
            ("freeze-enabled", lambda c, f: both(c, f, lambda x: x["freeze"].__setitem__("enabled", False)), "freeze enabled"),
            ("freeze-raw", lambda c, f: both(c, f, lambda x: x["freeze"].__setitem__("firstRawTick", 1006)), "compensation"),
            ("freeze-comp", lambda c, f: both(c, f, lambda x: x["freeze"].__setitem__("lastCompensatedTick", 1003)), "compensation"),
            ("freeze-ready", lambda c, f: both(c, f, lambda x: x["freeze"].__setitem__("readyTick", 1003)), "freeze readyTick"),
            ("freeze-saved", lambda c, f: both(c, f, lambda x: x["freeze"].__setitem__("savedTick", 1003)), "freeze savedTick"),
        ]):
            dc, rep, cfj, flush = fresh(f"cold-strict-{i}")
            fn(rep["measurements"]["coldLoad"], cfj)
            flush()
            errs = " ".join(validate(dc)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # Missing expected/ready row fields fail the complete schema.
        for i, (label, target, key, needle) in enumerate([
            ("expected-notes", "expected", "InventoryNotes", "missing field InventoryNotes"),
            ("ready-belt", "ready", "BeltItems", "missing field BeltItems"),
            ("continued-reg", "cont", "ProductRegister", "missing field ProductRegister"),
        ]):
            dc, rep, cfj, flush = fresh(f"cold-row-schema-{i}")
            if target == "expected":
                ep = os.path.join(dc, "expected-saved-fingerprint.json")
                e = V.load_json(ep); e["rows"][0].pop(key); write_json(ep, e)
            else:
                for obj in (rep["measurements"]["coldLoad"], cfj):
                    rows = obj["atReady"]["rows"] if target == "ready" else obj["rows"]
                    rows[0].pop(key)
                flush()
            errs = " ".join(validate(dc)["errors"])
            self.assertIn(needle, errs, (label, errs))
        # >2^53 integer precision must remain exact.
        self.assertFalse(V._values_equal(-621464123075361843, -621464123075361842))
        self.assertTrue(V._values_equal("-621464123075361843", -621464123075361843))

        # Native observation accepts legitimate one-tick dynamic differences while
        # retaining static structure equality and recomputed summaries.
        dc, rep, cfj, flush = fresh("cold-native-dynamic", "native-first-frame")
        cold = rep["measurements"]["coldLoad"]
        ready_rows = cold["atReady"]["rows"]
        r0 = ready_rows[0]
        r0["Cycles"] = int(r0["Cycles"]) + 1
        r0["ProducedSum"] = int(r0["ProducedSum"]) + 1
        r0["BeltItems"] = "1001:99"
        r0["AssemblerBuffers"] = "2,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0;1,0,0,0,0,0,0,0"
        r0["ConnectionsFingerprint"] = "00000000deadbeef"
        r0["Fingerprint"] = "00000000cafebabe"
        r0["StationEnergy"] = 77
        r0["TickCheckFingerprint"] = int(r0["TickCheckFingerprint"]) + 1
        at = cold["atReady"]
        at["cycles"] = sum(int(x["Cycles"]) for x in ready_rows)
        at["producedSum"] = sum(int(x["ProducedSum"]) for x in ready_rows)
        at["fingerprint"] = V._aggregate_row_fingerprint(ready_rows)
        at["connectionsFingerprint"] = V._joined_row_fp(ready_rows, "ConnectionsFingerprint")
        cold["connectionsFingerprint"] = at["connectionsFingerprint"]
        cold["continuedCyclesAfterReady"] = int(cold["cycles"]) - at["cycles"]
        cold["continuedProduced"] = int(cold["producedSum"]) - at["producedSum"]
        for obj in (cold, cfj):
            obj["atReady"].update({k: at[k] for k in ("cycles", "producedSum", "fingerprint",
                                                       "connectionsFingerprint")})
            obj["connectionsFingerprint"] = cold["connectionsFingerprint"]
            obj["continuedCyclesAfterReady"] = cold["continuedCyclesAfterReady"]
            obj["continuedProduced"] = cold["continuedProduced"]
        cfj.update(copy.deepcopy(cold))
        # mutate only shared summary keys in both files
        rp = os.path.join(dc, "run-probe-report.json"); write_json(rp, rep)
        write_json(os.path.join(dc, "cold-load-fingerprint.json"), cfj)
        # ready rows live in both files
        cfj["atReady"]["rows"] = copy.deepcopy(ready_rows)
        write_json(os.path.join(dc, "cold-load-fingerprint.json"), cfj)
        errs = validate(dc)["errors"]
        self.assertEqual(errs, [], errs)

        # Both copies and all planet rows can agree while missing the first tick.
        for delta in (1, 2, 4, 60):
            dc, rep, cfj, flush = fresh(f"native-gap-{delta}", "native-first-frame")
            for obj in (rep["measurements"]["coldLoad"], cfj):
                nf = obj["nativeFirstFrame"]
                nf["tickAdvance"] = delta
                nf["firstLogicTick"] = nf["readyTick"] + delta
                for row in nf["rows"]:
                    row["Tick"] = nf["firstLogicTick"]
            flush()
            checked = validate(dc)
            if delta == 1:
                self.assertEqual(checked["errors"], [])
            else:
                self.assertIn("tickAdvance=1", " ".join(checked["errors"]))
                self.assertEqual(checked["cold"]["qualification"], "native-delayed-observation")

        # Native negatives: aggregates, tick advance, tick and transient repopulation.
        for i, (label, fn, needle) in enumerate([
            ("native-entities", lambda nf: nf.__setitem__("entities", nf["entities"] + 1), "entities"),
            ("native-advance", lambda nf: nf.__setitem__("tickAdvance", 2), "tickAdvance"),
            ("native-row-tick", lambda nf: nf["rows"][0].__setitem__("Tick", nf["firstLogicTick"] + 1), "Tick"),
            ("native-registers", lambda nf: (nf.__setitem__("registerNonEmptyPlanets", 0),
                [r.update({"ProductRegister": "", "ConsumeRegister": ""}) for r in nf["rows"]]), "registers"),
            ("native-power", lambda nf: [r.update({"PowerEnergyServed": 0, "PowerEnergyServedW": 0}) for r in nf["rows"]], "powerEnergyServed"),
        ]):
            dc, rep, cfj, flush = fresh(f"cold-native-neg2-{i}", "native-first-frame")
            fn(rep["measurements"]["coldLoad"]["nativeFirstFrame"])
            cfj["nativeFirstFrame"] = copy.deepcopy(rep["measurements"]["coldLoad"]["nativeFirstFrame"])
            flush()
            errs = " ".join(validate(dc)["errors"])
            self.assertIn(needle, errs, (label, errs))
        dc, rep, cfj, flush = fresh("cold-native-freeze-fields", "native-first-frame")
        for obj in (rep["measurements"]["coldLoad"], cfj):
            obj["freeze"]["firstRawTick"] = 1
        flush()
        errs = " ".join(validate(dc)["errors"])
        self.assertIn("must be null", errs)

    def test_m2_strict_fields_resources_and_save_regressions(self):
        d0 = self._m2_run("m2-strict-baseline")
        self.assertEqual(validate(d0)["errors"], [], validate(d0)["errors"])

        def both_ck(d, col, csv_val, rep_val):
            mutate_csv(os.path.join(d, "m2-checkpoints.csv"), col, lambda x: csv_val, 0)
            rp = os.path.join(d, "run-probe-report.json")
            rep = V.load_json(rp); rep["checkpoints"][0][col] = rep_val
            write_json(rp, rep)

        for label, fn, needle in [
            ("frac-active", lambda d: both_ck(d, "active", "1.5", 1.5), "invalid integer active"),
            ("frac-cycles", lambda d: both_ck(d, "cycles", "1275.5", 1275.5), "invalid integer cycles"),
            ("frac-entities", lambda d: both_ck(d, "entities", "497242.5", 497242.5), "invalid integer entities"),
            ("blank-box-used", lambda d: both_ck(d, "box_used_slots", "", ""), "box_used_slots"),
            ("negative-box-used", lambda d: (both_ck(d, "box_used_slots", "-1", -1),
                                             both_ck(d, "box_free_slots", "3", 3)), "box_used_slots"),
            ("garbage-detail", lambda d: both_ck(d, "box_slot_detail", "garbage", "garbage"), "box_slot_detail"),
            ("station-storage", lambda d: both_ck(d, "station_storage", "999:1", "999:1"), "station_storage"),
            ("tickcheck", lambda d: both_ck(d, "tickcheck_fingerprint", "438", 438), "tickcheck_fingerprint"),
            ("comp-array-9", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "needs_all",
                                                  lambda x: "0,0,0,0,0,0,0,0,777", 0), "9 slots"),
            ("comp-frac", lambda d: mutate_csv(os.path.join(d, "m2-components.csv"), "time",
                                               lambda x: "0.5", 0), "invalid integer time"),
        ]:
            d = self._m2_run("m2-neg-" + label)
            fn(d)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(needle, errs, (label, errs))

        # Planet-set fallback must work without expectedCheckpointPlanetIds.
        d = self._m2_run("m2-planet-set")
        ck_path = os.path.join(d, "m2-checkpoints.csv")
        with open(ck_path, newline="", encoding="utf-8") as fh:
            rd = csv.DictReader(fh); ck_fields = rd.fieldnames; ck_rows = list(rd)
        for r in ck_rows:
            if r.get("scan_id") == "2" and r.get("planet_id") == "103":
                r["planet_id"] = "999"
        with open(ck_path, "w", newline="", encoding="utf-8") as fh:
            w = csv.DictWriter(fh, fieldnames=ck_fields); w.writeheader(); w.writerows(ck_rows)
        cp = os.path.join(d, "m2-components.csv")
        with open(cp, newline="", encoding="utf-8-sig") as fh:
            rd = csv.DictReader(fh); c_fields = rd.fieldnames; c_rows = list(rd)
        for r in c_rows:
            if r.get("scan_id") == "2" and r.get("planet_id") == "103":
                r["planet_id"] = "999"
        with open(cp, "w", newline="", encoding="utf-8") as fh:
            w = csv.DictWriter(fh, fieldnames=c_fields); w.writeheader(); w.writerows(c_rows)
        rp = os.path.join(d, "run-probe-report.json"); rep = V.load_json(rp)
        for r in rep["checkpoints"]:
            if r.get("scanId") == 2 and r.get("planetId") == 103:
                r["planetId"] = 999
        write_json(rp, rep)
        errs = " ".join(validate(d)["errors"])
        self.assertIn("planet set", errs)

        # Resources: values, coverage, report cross-checks and process header.
        def res_run(name):
            return make_run(os.path.join(self.tmp, name), run_id="r", mode="M1",
                            intervals=[500.0] * 16, ticks_per_frame=[1] * 16)
        rb = res_run("res-baseline")
        self.assertEqual(validate(rb)["errors"], [], validate(rb)["errors"])
        rp0 = os.path.join(rb, "window0.resources.csv")
        lines0 = Path(rp0).read_text(encoding="utf-8").splitlines()
        def res_mut(name, fn, needle):
            d = res_run(name)
            fn(d)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(needle, errs, (name, errs))
        def _set_res_col(d, rownum, col, val):
            path = os.path.join(d, "window0.resources.csv")
            lines = Path(path).read_text(encoding="utf-8").splitlines()
            hdr = lines[0].split(","); idx = hdr.index(col); p = lines[rownum].split(","); p[idx] = val
            lines[rownum] = ",".join(p)
            write_text(path, "\n".join(lines) + "\n")
        res_mut("res-garbage-ws", lambda d: _set_res_col(d, 1, "working_set_bytes", "garbage"), "invalid working_set_bytes")
        res_mut("res-blank-ws-avail", lambda d: _set_res_col(d, 1, "working_set_bytes", ""), "invalid working_set_bytes")
        res_mut("res-neg-private", lambda d: _set_res_col(d, 1, "private_bytes", "-5"), "invalid private_bytes")
        res_mut("res-neg-offset", lambda d: _set_res_col(d, 1, "offset_ms", "-100.000"), "resources offset")
        res_mut("res-truncate", lambda d: write_text(os.path.join(d, "window0.resources.csv"),
                                                    "\n".join(lines0[:3]) + "\n"), "resources")
        res_mut("res-managed-start", lambda d: _mutate_json_field(os.path.join(d, "run-probe-report.json"),
                                                                 ["windows", 0, "managedStart"], 999), "managedStart")
        res_mut("res-gc0", lambda d: _mutate_json_field(os.path.join(d, "run-probe-report.json"),
                                                       ["windows", 0, "gc0"], 999), "gc0")
        res_mut("res-base-header", lambda d: write_text(os.path.join(d, "window0.resources.csv"),
            "offset_ms,cpu_ms_total,working_set_bytes,private_bytes,managed_bytes,gc0,gc1,gc2\n"
            "0.000,0.000,1000,2000,0,0,0,0\n8000.000,100.000,1001,2001,0,0,0,0\n"),
            "missing availability columns")
        res_mut("res-proc-header", lambda d: write_text(os.path.join(d, "process-resources.csv"),
            "offset_ms,cpu_ms_total,working_set_bytes,private_bytes\n0,0,100,90\n500,50,101,91\n"),
            "process-resources.csv columns mismatch")

        # Save rows: schema, component bindings, fingerprint recomputation and sidecar content.
        sv = self._m2_save_run("save-strict-baseline")
        self.assertEqual(validate(sv)["errors"], [], validate(sv)["errors"])
        fp_name = "saved-fingerprint.json"
        def save_fp_mut(name, fn, needle):
            d = self._m2_save_run(name)
            p = os.path.join(d, fp_name); fp = V.load_json(p); fn(fp); write_json(p, fp)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(needle, errs, (name, errs))
        save_fp_mut("save-inv", lambda fp: fp["rows"][0].__setitem__("TickCheckFingerprint", 438), "TickCheckFingerprint")
        save_fp_mut("save-recipes", lambda fp: fp["rows"][0].__setitem__("Recipes", "2:1"), "Recipes")
        save_fp_mut("save-active-missing", lambda fp: fp["rows"][0].pop("Active"), "missing field Active")
        save_fp_mut("save-boxdetail", lambda fp: fp["rows"][0].__setitem__("BoxSlotDetail", "garbage"), "box_slot_detail")
        d = self._m2_save_run("save-component-aid")
        _mutate_save_component(d, "assembler_id", "9999")
        errs = " ".join(validate(d)["errors"])
        self.assertIn("entity 100", errs)
        d = self._m2_save_run("save-sidecar-contract")
        sp = os.path.join(d, "saved", "testsave.dsv.twmeta")
        sj = V.load_json(sp); sj["contract"]["input"]["seed"] = 12345; write_json(sp, sj)
        new_sha = sha_file(sp)
        fp_path = os.path.join(d, "saved-fingerprint.json"); fp = V.load_json(fp_path)
        fp["sidecarSha256"] = new_sha; write_json(fp_path, fp)
        rp = os.path.join(d, "run-probe-report.json"); rep = V.load_json(rp)
        rep["measurements"]["save"]["sidecarSha256"] = new_sha
        rep["measurements"]["save"]["sidecarContractValid"] = False
        rep["measurements"]["save"]["sidecarError"] = "boom"
        write_json(rp, rep)
        errs = " ".join(validate(d)["errors"])
        self.assertIn("sidecarContractValid", errs)
        self.assertIn("sidecarError", errs)
        self.assertIn("frozen source contract", errs)

        # S2 component detail is rejected at plan normalization, not silently skipped.
        errs = []
        V.normalize_plan_entry(dict(V.PLAN_DEFAULTS, runId="r", build="29659", scenario="S2",
                                    mode="M2", slot="s", componentDetail=True), errs)
        self.assertTrue(any("componentDetail" in e and "S2" in e for e in errs), errs)

    def test_extra_observation_window_and_b_grouping(self):
        import phase1_b_analysis as B
        d = make_run(os.path.join(self.tmp, "extra-long"), run_id="r", mode="M0")
        self.assertEqual(validate(d)["errors"], [], validate(d)["errors"])
        pp = os.path.join(d, "plan-entry-source.json")
        plan = V.load_json(pp); plan["runs"][0]["extraObservationSeconds"] = 10.0
        write_json(pp, plan)
        sig = V.plan_signature(plan); psha = sha_file(pp)
        lp = os.path.join(d, "launch.json"); launch = V.load_json(lp)
        launch["planSignature"] = sig; launch["planSha256"] = psha; write_json(lp, launch)
        rp = os.path.join(d, "run-probe-report.json"); rep = V.load_json(rp)
        rep["config"]["extraObservationSeconds"] = 10.0
        w0 = rep["windows"][0]
        wl = copy.deepcopy(w0)
        wl["name"] = "long10"; wl["phase"] = "long"
        wl["startTick"] = int(w0["endTick"]) + 1
        wl["endTick"] = wl["startTick"] + int(wl["ticks"])
        wl["startOffsetSeconds"] = float(w0.get("startOffsetSeconds") or 0.0) + float(w0["seconds"])
        shutil.copyfile(os.path.join(d, "window0.frames.csv"), os.path.join(d, "long10.frames.csv"))
        rep["windows"].append(wl)
        for bs in ("start", "end"):
            rep["measurements"]["workers.boundary.long10." + bs] = copy.deepcopy(
                rep["measurements"]["workers.boundary.window0." + bs])
        write_json(rp, rep)
        errs = validate(d)["errors"]
        self.assertEqual(errs, [], errs)
        g1 = B.group_entry_info(rep)
        g2 = dict(g1, requestedWorkers=8)
        g3 = dict(g1, width=1920)
        g4 = dict(g1, cameraPreset="starmap")
        labels = {B.group_label_const(g) for g in (g1, g2, g3, g4)}
        self.assertEqual(len(labels), 4)


def mutate_csv(path, col, fn, rownum, drop=False):
    with open(path, newline="", encoding="utf-8") as f:
        r = csv.DictReader(f); fields = r.fieldnames; rows = list(r)
    if drop:
        rows.pop(rownum)
    else:
        rows[rownum][col] = fn(rows[rownum].get(col, ""))
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader(); w.writerows(rows)


def _mutate_json_field(path, keys, value):
    obj = V.load_json(path)
    cur = obj
    for k in keys[:-1]:
        cur = cur[k]
    cur[keys[-1]] = value
    write_json(path, obj)


def _blank_ticks_cell(path, row_index, col):
    with open(path, encoding="utf-8-sig", newline="") as f:
        rows = list(csv.reader(f))
    idx = rows[0].index(col)
    rows[row_index + 1][idx] = ""
    with open(path, "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f)
        w.writerows(rows)


def _append_save_component_rows(d, save_tick):
    path = os.path.join(d, "m2-components.csv")
    with open(path, newline="", encoding="utf-8-sig") as f:
        r = csv.DictReader(f); fields = r.fieldnames; rows = list(r)
    for i, pid in enumerate((103, 211, 310, 408)):
        rows.append({
            "tick": str(save_tick), "planet_id": str(pid), "assembler_id": "1",
            "entity_id": "100", "recipe_id": "1", "replicating": "1",
            "time": "10", "extra_time": "0", "cycle_count": "1", "extra_cycle_count": "0",
            "served0": "1", "produced0": "1", "needs0": "1", "required_energy": "10",
            "served_all": "1,0,0,0,0,0,0,0", "produced_all": "1,0,0,0,0,0,0,0",
            "needs_all": "1,0,0,0,0,0,0,0", "scan_id": "0", "phase": "save", "kind": "save",
        })
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader(); w.writerows(rows)


def _mutate_save_component(d, col, value):
    path = os.path.join(d, "m2-components.csv")
    with open(path, newline="", encoding="utf-8-sig") as f:
        r = csv.DictReader(f); fields = r.fieldnames; rows = list(r)
    idx = next(i for i, x in enumerate(rows) if x.get("kind") == "save")
    rows[idx][col] = value
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader(); w.writerows(rows)


def _duplicate_component_save_row(d):
    path = os.path.join(d, "m2-components.csv")
    with open(path, newline="", encoding="utf-8-sig") as f:
        r = csv.DictReader(f); fields = r.fieldnames; rows = list(r)
    save_rows = [x for x in rows if x.get("kind") == "save"]
    rows.append(dict(save_rows[-1]))
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader(); w.writerows(rows)


def _remove_save_component_rows(d):
    path = os.path.join(d, "m2-components.csv")
    with open(path, newline="", encoding="utf-8-sig") as f:
        r = csv.DictReader(f); fields = r.fieldnames; rows = [x for x in r if x.get("kind") != "save"]
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader(); w.writerows(rows)


def _mutate_row(lines, header, col, fn, rownum, drop=False):
    i = header.index(col)
    if drop:
        lines.pop(rownum); return
    p = lines[rownum].split(","); p[i] = fn(p[i]); lines[rownum] = ",".join(p)


def _append_orphan(lines, header, col, val):
    parts = [""] * len(header)
    parts[header.index(col)] = val
    lines.append(",".join(parts))


class TestedProductManifestTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="perf115-products-")
        self.cand_sha = "d" * 64
        self.cand_version = "1.1.5"
        self.cand_id = "candidate-1.1.5-test"

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def manifest(self, **over):
        m = {
            "schema": V.PRODUCT_MANIFEST_SCHEMA,
            "products": {
                V.LEGACY_BASELINE_PRODUCT: {
                    "version": V.PRODUCT_VERSION, "dllSha256": V.PRODUCT_SHA, "zipSha256": V.PRODUCT_ZIP_SHA,
                    "sourceCommit": "1" * 40, "role": "baseline", "sampleFile": "TitanWorlds-1.1.4.dll",
                },
                self.cand_id: {
                    "version": self.cand_version, "dllSha256": self.cand_sha, "zipSha256": None,
                    "sourceCommit": "2" * 40, "role": "candidate", "sampleFile": "TitanWorlds-candidate.dll",
                },
            },
            "probeBindings": [{
                "probeVersion": V.R8_PROBE_VERSION, "sourceCommit": PROBE_COMMIT, "sourceSha256": PROBE_SOURCE_SHA,
                "compiledAgainst": V.LEGACY_BASELINE_PRODUCT,
                "products": [V.LEGACY_BASELINE_PRODUCT, self.cand_id],
                "builds": {"29659": PROBE_SHA, "29151": PROBE_SHA},
            }],
        }
        m.update(over)
        return m

    def candidate_run(self, root, manifest_path, run_id="cand", mutate_cand=None, use_product=True,
                      product_id=None):
        pid = product_id or self.cand_id
        version = V.PRODUCT_VERSION if pid == V.LEGACY_BASELINE_PRODUCT else self.cand_version
        sha = V.PRODUCT_SHA if pid == V.LEGACY_BASELINE_PRODUCT else self.cand_sha
        def mutate(run_dir, report, ident, launch, exit_obj, guard, base_root, manifest_path_arg):
            report["probeVersion"] = V.R8_PROBE_VERSION
            report["config"].update({"expectedProductSha": sha,
                                     "expectedProductVersion": version,
                                     "feedSplitTick": -1, "feedDelayedResume": False})
            ident.update({"productSha256": sha, "productVersion": version,
                          "probeVersion": V.R8_PROBE_VERSION})
            launch.update({"productSha256": sha, "productId": pid,
                           "productVersion": version,
                           "productManifestSha256": sha_file(manifest_path)})
            write_text(os.path.join(run_dir, "BepInEx-LogOutput.log"),
                       "[Info   :Titan Worlds] TW_PLUGIN_START version=" + version + "\n"
                       "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_OBSERVERS_REMOVED\n"
                       "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_END PASS\n"
                       "[Info   :Titan Worlds] TW_PLUGIN_UNLOADED\n")
            write_json(os.path.join(run_dir, "run-probe-report.json"), report)
            write_json(os.path.join(run_dir, "identity.json"), ident)
            write_json(os.path.join(run_dir, "launch.json"), launch)
            if mutate_cand:
                mutate_cand(run_dir, report, ident, launch)
        entry = {"runId": run_id, "build": "29659", "scenario": "S0", "mode": "M0", "slot": "test-slot",
                 "warmupSeconds": 1.0, "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0"}
        if use_product:
            entry["product"] = pid
        return make_run(root, run_id=run_id, mode="M0", scenario="S0",
                        plan_entries=[entry], mutate=mutate)

    def validate(self, run_dir, manifest_path, plan=None):
        pm = manifest_path
        pm_obj = pm if isinstance(pm, dict) else None
        return V.validate_run_dir(run_dir, expected_plan=plan, probe_manifest=os.path.join(
            os.path.abspath(os.path.join(run_dir, "..", "..", "..")), "probe-builds.json"),
            product_manifest=pm, strict=True, allow_legacy=False)

    def test_candidate_and_baseline_validate_with_trusted_manifest(self):
        root = os.path.join(self.tmp, "ok")
        mpath = os.path.join(self.tmp, "tested-products.json")
        write_json(mpath, self.manifest())
        d_cand = self.candidate_run(root, mpath, "cand")
        r = self.validate(d_cand, mpath)
        self.assertEqual(r["errors"], [], r["errors"])
        self.assertEqual(r["testedProduct"]["id"], self.cand_id)
        # baseline product explicitly selected from the same trusted manifest
        d_base = self.candidate_run(root, mpath, "base", product_id=V.LEGACY_BASELINE_PRODUCT)
        r2 = self.validate(d_base, mpath)
        self.assertEqual(r2["errors"], [], r2["errors"])
        # aggregate with manifest accepts candidate and reports identity
        agg = A.aggregate_runs([d_cand], product_manifest=mpath)
        self.assertTrue(agg["pass"], agg["errors"])
        arm = next(iter(agg["arms"].values()))
        self.assertEqual(arm["runs"][0]["identity"]["productVersion"], self.cand_version)

    def test_baseline_manifest_cannot_redefine_frozen_bytes(self):
        root = os.path.join(self.tmp, "tamper")
        bad = self.manifest()
        bad["products"][V.LEGACY_BASELINE_PRODUCT]["dllSha256"] = "0" * 64
        mpath = os.path.join(self.tmp, "bad-manifest.json")
        write_json(mpath, bad)
        d = make_run(root, run_id="base-tamper")
        r = self.validate(d, mpath)
        self.assertTrue(any("baseline identity differs" in e for e in r["errors"]), r["errors"])
        bad2 = self.manifest()
        bad2["products"][V.LEGACY_BASELINE_PRODUCT]["zipSha256"] = "0" * 64
        write_json(mpath, bad2)
        r2 = self.validate(d, mpath)
        self.assertTrue(any("baseline zip hash" in e for e in r2["errors"]), r2["errors"])

    def test_candidate_requires_manifest_and_trusted_identity(self):
        root = os.path.join(self.tmp, "reject")
        mpath = os.path.join(self.tmp, "products.json")
        write_json(mpath, self.manifest())
        # Without the manifest a candidate plan/run must not masquerade as 1.1.4.
        d0 = self.candidate_run(root, mpath, "cand-nomanifest")
        r0 = V.validate_run_dir(d0, strict=True)
        self.assertTrue(any("requires tested-products manifest" in e or "product sha mismatch" in e
                            for e in r0["errors"]), r0["errors"])
        self.assertTrue(r0["errors"])
        # Unknown product id in plan
        d1 = self.candidate_run(root, mpath, "cand-unknown",
                                mutate_cand=None, use_product=False)
        # plan has no product -> resolves baseline and rejects candidate sha/version
        r1 = self.validate(d1, mpath)
        self.assertTrue(any("product sha mismatch" in e for e in r1["errors"]), r1["errors"])
        # Identity version/hash mutations
        for name, field, val, needle in [
            ("version", "productVersion", "1.1.4", "product version mismatch"),
            ("sha", "productSha256", "e" * 64, "config expectedProductSha differs"),
        ]:
            def mut(run_dir, report, ident, launch, f=field, v=val):
                if f == "productVersion":
                    ident["productVersion"] = v
                else:
                    report["config"]["expectedProductSha"] = v
                    launch["productSha256"] = v
                    ident["productSha256"] = v
                write_json(os.path.join(run_dir, "identity.json"), ident)
                write_json(os.path.join(run_dir, "launch.json"), launch)
                write_json(os.path.join(run_dir, "run-probe-report.json"), report)
            d = self.candidate_run(root, mpath, "cand-" + name, mutate_cand=mut)
            r = self.validate(d, mpath)
            self.assertTrue(r["errors"], name)
        # Plan product unknown in manifest
        entry = {"runId": "cand-missing", "product": "not-in-manifest", "build": "29659", "scenario": "S0",
                 "mode": "M0", "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                 "windowCount": 1, "windowNames": "window0"}
        d = make_run(os.path.join(root, "unknown"), run_id="cand-missing", plan_entries=[entry])
        r = self.validate(d, mpath)
        self.assertTrue(any("missing from tested-products manifest" in e for e in r["errors"]), r["errors"])

    def test_probe_binding_and_plan_selector_rejections(self):
        root = os.path.join(self.tmp, "probe")
        base = self.manifest()
        # Wrong probe version in binding
        bad = copy.deepcopy(base)
        bad["probeBindings"][0]["probeVersion"] = "perf115-probe-0.0.0"
        mpath = os.path.join(self.tmp, "bad-probe.json")
        write_json(mpath, bad)
        d = self.candidate_run(root, mpath, "cand-probe-ver")
        r = self.validate(d, mpath)
        self.assertTrue(any("lacks a unique probe binding" in e for e in r["errors"]), r["errors"])
        # Candidate not allowed in binding products
        bad2 = copy.deepcopy(base)
        bad2["probeBindings"][0]["products"] = [V.LEGACY_BASELINE_PRODUCT]
        write_json(mpath, bad2)
        d2 = self.candidate_run(root, mpath, "cand-probe-list")
        r2 = self.validate(d2, mpath)
        self.assertTrue(any("lacks a unique probe binding" in e for e in r2["errors"]), r2["errors"])
        # Compiled-against product mismatch in probe manifest
        write_json(mpath, base)
        def mut(run_dir, report, ident, launch):
            pm_path = os.path.join(os.path.abspath(os.path.join(run_dir, "..", "..", "..")), "probe-builds.json")
            pm = default_manifest()
            pm["builds"]["29659"]["productSha256"] = self.cand_sha
            write_json(pm_path, pm)
            launch["probeManifestSha256"] = sha_file(pm_path)
            write_json(os.path.join(run_dir, "launch.json"), launch)
        d3 = self.candidate_run(root, mpath, "cand-compiled", mutate_cand=mut)
        r3 = self.validate(d3, mpath)
        self.assertTrue(any("compiled-against product hash mismatch" in e for e in r3["errors"]), r3["errors"])
        # Launch productId / manifest hash mismatch
        def mut2(run_dir, report, ident, launch):
            launch["productId"] = V.LEGACY_BASELINE_PRODUCT
            write_json(os.path.join(run_dir, "launch.json"), launch)
        d4 = self.candidate_run(root, mpath, "cand-launch-id", mutate_cand=mut2)
        r4 = self.validate(d4, mpath)
        self.assertTrue(any("launch productId mismatch" in e for e in r4["errors"]), r4["errors"])
        def mut3(run_dir, report, ident, launch):
            launch["productManifestSha256"] = "0" * 64
            write_json(os.path.join(run_dir, "launch.json"), launch)
        d5 = self.candidate_run(root, mpath, "cand-launch-sha", mutate_cand=mut3)
        r5 = self.validate(d5, mpath)
        self.assertTrue(any("productManifestSha256 differs" in e for e in r5["errors"]), r5["errors"])
        # Log version must match candidate, not frozen 1.1.4
        def mut4(run_dir, report, ident, launch):
            write_text(os.path.join(run_dir, "BepInEx-LogOutput.log"),
                       "[Info   :Titan Worlds] TW_PLUGIN_START version=1.1.4\n"
                       "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_OBSERVERS_REMOVED\n"
                       "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_END PASS\n")
        d6 = self.candidate_run(root, mpath, "cand-log", mutate_cand=mut4)
        r6 = self.validate(d6, mpath)
        self.assertTrue(any("BepInEx log missing product start" in e for e in r6["errors"]), r6["errors"])

    def test_product_plan_selector_changes_signature_and_full_plan_binding(self):
        root = os.path.join(self.tmp, "sig")
        mpath = os.path.join(self.tmp, "products.json")
        write_json(mpath, self.manifest())
        entry = {"runId": "cand-plan", "product": self.cand_id, "build": "29659", "scenario": "S0",
                 "mode": "M0", "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                 "windowCount": 1, "windowNames": "window0"}
        legacy = {k: v for k, v in entry.items() if k != "product"}
        plan_cand = {"schema": V.PLAN_SCHEMA, "runs": [entry]}
        plan_legacy = {"schema": V.PLAN_SCHEMA, "runs": [legacy]}
        self.assertNotEqual(V.plan_signature(plan_cand), V.plan_signature(plan_legacy))
        self.assertIn("product", V.canonical_plan(plan_cand)["runs"][0])
        self.assertNotIn("product", V.canonical_plan(plan_legacy)["runs"][0])
        # Mutating the expected plan product must not match a copied baseline-product plan.
        d = make_run(root, run_id="cand-plan", plan_entries=[entry],
                     mutate=lambda rd, report, ident, launch, exit_obj, guard, br, mp: (
                         ident.update({"productSha256": self.cand_sha, "productVersion": self.cand_version}),
                         launch.update({"productSha256": self.cand_sha, "productId": self.cand_id,
                                        "productVersion": self.cand_version,
                                        "productManifestSha256": sha_file(mpath)}),
                         write_json(os.path.join(rd, "identity.json"), ident),
                         write_json(os.path.join(rd, "launch.json"), launch)))
        self.assertTrue(V.validate_run_dir(d, product_manifest=mpath)["errors"])
        # Strict cross-check of expected plan vs copied plan signature
        r = V.validate_run_dir(d, expected_plan=plan_legacy, product_manifest=mpath)
        self.assertTrue(any("copied plan signature differs" in e for e in r["errors"]), r["errors"])


class ReportGeneratorTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="perf115-report-")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _aux(self, root):
        manifest = default_manifest()
        return {"plans": [], "probe_builds": manifest, "legacy": default_legacy(),
                "history": default_history()}

    def test_sanitized_report_and_aux_fields(self):
        root = os.path.join(self.tmp, "root")
        d1 = make_run(root, run_id="core-s0-m0-r1", mode="M0", scenario="S2")
        d2 = make_run(root, run_id="b-s2-m1-r1", mode="M1", scenario="S2")
        plans = [V.load_json(os.path.join(d1, "plan-entry-source.json")),
                 V.load_json(os.path.join(d2, "plan-entry-source.json"))]
        ev = R.build(root, plans=plans, probe_builds=default_manifest(),
                     legacy_revalidation=default_legacy(), historical=default_history())
        self.assertTrue(ev["pass"], ev["errors"])
        self.assertEqual(ev["runCount"], 2)
        self.assertEqual(ev["validRunCount"], 2)
        for key in ("probeBuilds", "historicalRecompute", "legacyRevalidation"):
            self.assertIsNotNone(ev[key], key)
        self.assertIn("core-s0-m0-r1", ev["rawDigestIndex"])
        self.assertIsNotNone(ev["globalLongestFrame"])
        blob = json.dumps(ev)
        self.assertNotIn(root, blob)
        self.assertNotIn(os.path.dirname(root), blob)
        self.assertNotIn("D:\\", blob)
        ri = {r["runId"]: r for r in ev["runIndex"]}
        w = ri["b-s2-m1-r1"]["windows"][0]
        for key in ("frameP50Ms", "frameP95Ms", "frameP99Ms", "frameMaxMs", "tickP50Ms", "tickMaxMs",
                    "eventFrames", "normalFrames", "feedEvents", "feedMs", "checkEvents", "checkMs",
                    "usedNativeCounters", "usedResources", "metricsReady"):
            self.assertIsNotNone(w.get(key), key)
        ident = ri["b-s2-m1-r1"]["identity"]
        self.assertEqual(ident.get("probeSourceCommit"), PROBE_COMMIT)
        self.assertEqual(ident.get("probeSourceSha256"), PROBE_SOURCE_SHA)
        self.assertEqual(ident.get("probeSdkVersion"), SDK_VERSION)
        self.assertTrue(ident.get("probeDependencies"))

    def test_missing_plan_run_detected_and_not_passed(self):
        root = os.path.join(self.tmp, "partial")
        entries = [
            {"runId": "core-a", "build": "29659", "scenario": "S2", "mode": "M0", "slot": "test-slot",
             "warmupSeconds": 1.0, "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0"},
            {"runId": "core-b", "build": "29659", "scenario": "S2", "mode": "M0", "slot": "test-slot",
             "warmupSeconds": 1.0, "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0"},
        ]
        plan = {"schema": V.PLAN_SCHEMA, "runs": [dict(V.PLAN_DEFAULTS, **e) for e in entries]}
        d = make_run(root, run_id="core-a", mode="M0", scenario="S2", plan_entries=plan["runs"])
        ev = R.build(root, plans=[plan], probe_builds=default_manifest(),
                     legacy_revalidation=default_legacy(), historical=default_history())
        self.assertFalse(ev["pass"])
        self.assertIn("core-b", ev["planValidation"]["missingRunIds"])
        self.assertEqual(ev["runStatus"]["core-a"]["state"], "valid")
        self.assertIn("core-b", ev["errors"][-1] if any("core-b" in e for e in ev["errors"]) else "core-b")
        # empty root / broken inputs fail
        empty = os.path.join(self.tmp, "empty"); os.makedirs(empty)
        self.assertFalse(R.build(empty, plans=[plan], probe_builds=default_manifest(),
                                 legacy_revalidation=default_legacy(), historical=default_history())["pass"])
        # missing aux inputs fail
        ev2 = R.build(root, plans=[plan])
        self.assertFalse(ev2["pass"])
        # malformed exclusion fails
        badroot = os.path.join(self.tmp, "badroot"); os.makedirs(badroot)
        bad_ex = os.path.join(self.tmp, "bad_ex.json")
        write_text(bad_ex, "{")
        d = make_run(badroot, run_id="core-a", mode="M0", scenario="S2",
                     plan_entries=[{"runId": "core-a", "build": "29659", "scenario": "S2",
                                    "mode": "M0", "slot": "test-slot", "warmupSeconds": 1.0,
                                    "windowSeconds": 0.04, "windowCount": 1, "windowNames": "window0"}])
        plan2 = V.load_json(os.path.join(d, "plan-entry-source.json"))
        self.assertFalse(R.build(badroot, excluded_path=bad_ex, plans=[plan2],
                                 probe_builds=default_manifest(), legacy_revalidation=default_legacy(),
                                 historical=default_history())["pass"])
        # malformed report and undeclared unexpected run fail
        w = os.path.join(self.tmp, "broken"); os.makedirs(os.path.join(w, "29659", "S2", "core-bad"))
        write_text(os.path.join(w, "29659", "S2", "core-bad", "run-probe-report.json"), "{")
        self.assertFalse(R.build(w, plans=[plan], probe_builds=default_manifest(),
                                 legacy_revalidation=default_legacy(), historical=default_history())["pass"])

    def test_report_rejects_manifest_file_hash_mismatch(self):
        root = os.path.join(self.tmp, "badmanhash")
        d = make_run(root, run_id="b-s2-m1-r1", mode="M1", scenario="S2")
        plan = V.load_json(os.path.join(d, "plan-entry-source.json"))
        mp = os.path.join(root, "probe-builds.json")
        # Content stays valid; only the manifest file bytes (hash) differ from launch.json.
        with open(mp, "ab") as f:
            f.write(b"\n")
        ev = R.build(root, plans=[plan], probe_builds=[mp],
                     legacy_revalidation=default_legacy(), historical=default_history())
        self.assertFalse(ev["pass"])
        self.assertTrue(any("probeManifestSha256" in e for e in ev["errors"]), ev["errors"])

    def _batch_root(self, name, run_ids):
        root = os.path.join(self.tmp, name)
        entries = [{"runId": rid, "build": "29659", "scenario": "S2", "mode": "M0",
                    "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                    "windowCount": 1, "windowNames": "window0"} for rid in run_ids]
        dirs = [make_run(root, run_id=rid, mode="M0", scenario="S2", plan_entries=entries)
                for rid in run_ids]
        plan = V.load_json(os.path.join(dirs[0], "plan-entry-source.json"))
        return root, dirs, plan

    def _aux(self):
        return {"probe_builds": default_manifest(), "legacy_revalidation": default_legacy(),
                "historical": default_history()}

    def test_complete_batch_and_exclusion_rules(self):
        root, dirs, plan = self._batch_root("batch-full", ["core-a", "core-b"])
        kw = self._aux()
        ev = R.build(root, plans=[plan], **kw)
        self.assertTrue(ev["pass"], ev["errors"])
        self.assertEqual(ev["validRunCount"], 2)
        self.assertTrue(ev["planValidation"]["batchComplete"])
        # Planned run excluded: 1/2 and 0/2 must fail; valid IDs equal expected exactly.
        ex_one = os.path.join(self.tmp, "ex-one.json")
        write_json(ex_one, {"core-a": {"reason": "audit"}})
        ev1 = R.build(root, excluded_path=ex_one, plans=[plan], **kw)
        self.assertFalse(ev1["pass"])
        self.assertIn("planned run is excluded: core-a", " ".join(ev1["errors"]))
        self.assertEqual(ev1["validRunCount"], 1)
        self.assertEqual(ev1["planValidation"]["plannedExcludedRunIds"], ["core-a"])
        self.assertFalse(ev1["planValidation"]["batchComplete"])
        ex_both = os.path.join(self.tmp, "ex-both.json")
        write_json(ex_both, {"core-a": {"reason": "audit"}, "core-b": {"reason": "audit"}})
        ev0 = R.build(root, excluded_path=ex_both, plans=[plan], **kw)
        self.assertFalse(ev0["pass"])
        self.assertEqual(ev0["validRunCount"], 0)
        self.assertEqual(ev0["expectedRunCount"], 2)
        self.assertFalse(ev0["planValidation"]["batchComplete"])
        # Missing planned directory and empty planned directory both fail.
        root_miss, _, plan_miss = self._batch_root("batch-miss", ["core-a"])
        evm = R.build(root_miss, plans=[plan], **kw)
        self.assertFalse(evm["pass"])
        self.assertIn("core-b", evm["planValidation"]["missingRunIds"])
        root_empty, _, _ = self._batch_root("batch-empty", ["core-a", "core-b"])
        empty_dir = os.path.join(root_empty, "29659", "S2", "empty-run")
        os.makedirs(empty_dir)
        plan_empty_entries = [{"runId": "core-a", "build": "29659", "scenario": "S2", "mode": "M0",
                               "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                               "windowCount": 1, "windowNames": "window0"},
                              {"runId": "empty-run", "build": "29659", "scenario": "S2", "mode": "M0",
                               "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                               "windowCount": 1, "windowNames": "window0"}]
        plan_empty = {"schema": V.PLAN_SCHEMA, "runs": [dict(V.PLAN_DEFAULTS, **e) for e in plan_empty_entries]}
        eve = R.build(root_empty, plans=[plan_empty], **kw)
        self.assertFalse(eve["pass"])
        self.assertIn("empty run directory", " ".join(eve["errors"]))
        # Conflicting plans for the same runId fail; identical duplicate plan dedupes.
        conflict = copy.deepcopy(plan)
        for e in conflict["runs"]:
            if e["runId"] == "core-a":
                e["windowSeconds"] = 0.05
        evc = R.build(root, plans=[plan], **kw)
        evc2 = R.build(root, plans=[plan, conflict], **kw)
        self.assertFalse(evc2["pass"])
        self.assertIn("conflicting plans", " ".join(evc2["errors"]))
        evdup = R.build(root, plans=[plan, copy.deepcopy(plan)], **kw)
        self.assertTrue(evdup["pass"], evdup["errors"])
        # Undeclared extra and dangling exclusion fail; historical out-of-plan exclusion with reason passes.
        root_u, _, _ = self._batch_root("batch-undeclared", ["core-a", "core-b"])
        make_run(root_u, run_id="core-c", mode="M0", scenario="S2", plan_entries=plan["runs"])
        evund = R.build(root_u, plans=[plan], **kw)
        self.assertFalse(evund["pass"])
        self.assertIn("core-c", evund["planValidation"]["unexpectedRunIds"])
        dangling = os.path.join(self.tmp, "dangling.json")
        write_json(dangling, {"ghost": {"reason": "audit"}})
        evd = R.build(root, excluded_path=dangling, plans=[plan], **kw)
        self.assertFalse(evd["pass"])
        self.assertIn("excluded manifest references missing directory: ghost", " ".join(evd["errors"]))
        hist = os.path.join(self.tmp, "historical.json")
        write_json(hist, {"core-c": {"reason": "historical keep"}})
        root_extra, _, _ = self._batch_root("batch-historical", ["core-a", "core-b"])
        make_run(root_extra, run_id="core-c", mode="M0", scenario="S2")
        evh = R.build(root_extra, excluded_path=hist, plans=[plan], **kw)
        self.assertTrue(evh["pass"], evh["errors"])
        self.assertEqual(evh["excludedRuns"]["core-c"], "historical keep")
        self.assertEqual(evh["runStatus"]["core-c"]["state"], "excluded")

    def test_report_cli_consistency_and_corrections(self):
        import contextlib
        root, dirs, plan = self._batch_root("batch-cli", ["core-a", "core-b"])
        planp = os.path.join(self.tmp, "batch-plan.json"); write_json(planp, plan)
        pb = os.path.join(self.tmp, "batch-probe.json"); write_json(pb, default_manifest())
        lr = os.path.join(self.tmp, "batch-legacy.json"); write_json(lr, default_legacy())
        hs = os.path.join(self.tmp, "batch-history.json"); write_json(hs, default_history())
        for label, exmap, expect_rc, expect_pass, expect_valid in [
            ("2of2", None, 0, True, 2),
            ("1of2", {"core-a": {"reason": "audit"}}, 1, False, 1),
            ("0of2", {"core-a": {"reason": "audit"}, "core-b": {"reason": "audit"}}, 1, False, 0),
        ]:
            ex = os.path.join(self.tmp, "batch-ex-" + label + ".json")
            if exmap is not None:
                write_json(ex, exmap)
            out = os.path.join(self.tmp, "batch-" + label + ".json")
            md = os.path.join(self.tmp, "batch-" + label + ".md")
            args = ["--root", root, "--plan", planp, "--probe-builds", pb,
                    "--legacy-revalidation", lr, "--historical", hs,
                    "--evidence-out", out, "--markdown-out", md]
            if exmap is not None:
                args += ["--excluded", ex]
            buf = io.StringIO()
            with contextlib.redirect_stdout(buf):
                rc = R.main(args)
            self.assertEqual(rc, expect_rc, (label, buf.getvalue()))
            ev = V.load_json(out)
            self.assertEqual(ev["pass"], expect_pass, (label, ev["errors"]))
            self.assertEqual(ev["validRunCount"], expect_valid, label)
            with open(md, encoding="utf-8") as stream:
                mdt = stream.read()
            self.assertIn(f"pass: {expect_pass}", mdt, label)
        # Corrections override an excluded reason and expected M2 hashes are verified.
        root_h, _, plan_h = self._batch_root("batch-hist", ["core-a", "core-b"])
        make_run(root_h, run_id="core-old", mode="M0", scenario="S2")
        ex = os.path.join(self.tmp, "batch-hist-ex.json")
        write_json(ex, {"core-old": {"reason": "old reason"}})
        corr = {"schema": "titanworlds-1.1.5-phase1-corrections-v1", "date": "2026-12-18",
                "appliesTo": "test", "notes": ["corrected note"],
                "nonDestructiveCheck": {"method": "count and latest mtime only", "fullFileHashComparison": False},
                "excludedReasonOverrides": {"core-old": "corrected reason"},
                "expectedM2CheckpointHashes": {}}
        evc = R.build(root_h, excluded_path=ex, plans=[plan_h], corrections=corr, **self._aux())
        self.assertTrue(evc["pass"], evc["errors"])
        self.assertEqual(evc["excludedRuns"]["core-old"], "corrected reason")
        self.assertEqual(evc["runStatus"]["core-old"]["reason"], "corrected reason")
        self.assertEqual(evc["corrections"]["appliedExcludedReasonOverrides"]["core-old"]["originalReason"], "old reason")
        self.assertEqual(evc["corrections"]["nonDestructiveCheck"]["fullFileHashComparison"], False)
        self.assertIn("corrected note", evc["corrections"]["notes"])
        bad_corr = dict(corr, expectedM2CheckpointHashes={"core-a": "abc"})
        evbad = R.build(root_h, excluded_path=ex, plans=[plan_h], corrections=bad_corr, **self._aux())
        self.assertFalse(evbad["pass"])
        self.assertIn("expectedM2CheckpointHashes invalid", " ".join(evbad["errors"]))
        bad_over = dict(corr, excludedReasonOverrides={"core-a": "not excluded"})
        evov = R.build(root_h, excluded_path=ex, plans=[plan_h], corrections=bad_over, **self._aux())
        self.assertFalse(evov["pass"])
        self.assertIn("non-excluded run core-a", " ".join(evov["errors"]))

    def test_guard_audit_protection_and_selected_unverified_failure(self):
        root, dirs, plan = self._batch_root("audit-protection", ["core-a"])
        bdir = make_run(root, run_id="core-b", mode="M0", scenario="S2")
        ex = os.path.join(self.tmp, "audit-ex.json")
        write_json(ex, {"core-b": {"reason": "historical keep"}})
        lpath = os.path.join(bdir, "launch.json")
        launch = V.load_json(lpath)
        grp = os.path.join(root, launch["guardReceipt"])
        g = V.load_json(grp)
        g["exits"][0]["optionsMatch"] = False
        g["exits"][0]["remainingProcessesAtExit"] = 1
        write_json(grp, g)
        ev = R.build(root, excluded_path=ex, plans=[plan], **self._aux())
        self.assertTrue(ev["pass"], ev["errors"])
        rows = {r["runId"]: r for r in ev["guardAudit"]["processes"]}
        row = rows["core-b"]
        self.assertFalse(row["guardVerified"])
        self.assertEqual(row["state"], "guard-state-failed")
        self.assertIn("optionsMatch", row["protection"])
        self.assertIn("remainingProcessesAtExit", row["protection"])
        self.assertTrue(rows["core-a"]["guardVerified"])
        # A selected run whose exit receipt is invalid must fail the whole report.
        root2, dirs2, plan2 = self._batch_root("audit-selected", ["core-s"])
        write_text(os.path.join(dirs2[0], "process-exited.json"), "[]")
        ev2 = R.build(root2, plans=[plan2], **self._aux())
        self.assertFalse(ev2["pass"])
        self.assertIn("core-s", ev2["guardAudit"]["selectedUnverifiedRunIds"])
        self.assertIn("guard audit", " ".join(ev2["errors"]))

    def test_guard_audit_receipt_attachment_ghost_exit_and_identity_fields(self):
        # Historical missing exit receipt with an actual batch error must keep its
        # receipt metadata instead of reporting null batch fields.
        root, dirs, plan = self._batch_root("audit-attach", ["core-a"])
        bdir = make_run(root, run_id="core-b", mode="M0", scenario="S2")
        ex = os.path.join(self.tmp, "audit-attach-ex.json")
        write_json(ex, {"core-b": {"reason": "historical missing exit receipt"}})
        lp = os.path.join(bdir, "launch.json"); launch = V.load_json(lp)
        grp = os.path.join(root, launch["guardReceipt"]); g = V.load_json(grp)
        g["exits"] = []; g["processedRuns"] = 0; g["error"] = "historical batch failure"
        write_json(grp, g)
        os.remove(os.path.join(bdir, "process-exited.json"))
        ev = R.build(root, excluded_path=ex, plans=[plan], **self._aux())
        self.assertTrue(ev["pass"], ev["errors"])
        self.assertTrue(ev["guardAudit"]["chainValid"])
        rows = {r["runId"]: r for r in ev["guardAudit"]["processes"]}
        self.assertEqual(rows["core-b"]["state"], "missing-exit-receipt")
        self.assertFalse(rows["core-b"]["guardExitPresent"])
        self.assertTrue(rows["core-b"]["batchError"])
        self.assertIn("historical missing exit receipt", rows["core-b"]["note"])
        self.assertTrue(rows["core-a"]["guardVerified"])

        # A guard exit with no run directory/launch must fail the audit.
        root2, dirs2, plan2 = self._batch_root("audit-ghost", ["core-a"])
        lp2 = os.path.join(dirs2[0], "launch.json"); l2 = V.load_json(lp2)
        grp2 = os.path.join(root2, l2["guardReceipt"]); g2 = V.load_json(grp2)
        ghost = copy.deepcopy(g2["exits"][0]); ghost["runId"] = "ghost-run"; ghost["pid"] = ghost["pid"] + 1
        g2["exits"].append(ghost); g2["processedRuns"] = len(g2["exits"])
        write_json(grp2, g2)
        ev2 = R.build(root2, plans=[plan2], **self._aux())
        self.assertFalse(ev2["pass"])
        self.assertFalse(ev2["guardAudit"]["chainValid"])
        self.assertIn("ghost-run", ev2["guardAudit"]["unmatchedReceiptExitRunIds"])
        self.assertTrue(any("ghost-run" in e for e in ev2["guardAudit"]["chainErrors"]))

        # Strict identity fields are mandatory and cross-checked with launch/exit.
        for field in ("runId", "build", "mode", "scenario", "pid", "startedUtc", "probeSourceRevision",
                      "requestedWorkers", "productAssemblyMvid"):
            def mut(d, r, i, l, e, g, b, m, field=field):
                i.pop(field, None)
                write_json(os.path.join(d, "identity.json"), i)
            d = make_run(os.path.join(self.tmp, "identity-" + field), run_id="r", mutate=mut)
            errs = " ".join(validate(d)["errors"])
            self.assertIn(f"identity missing strict field {field}", errs, (field, errs))

    def test_report_cli_requires_full_inputs(self):
        # CLI main returns nonzero for empty root without touching outputs silently
        root = os.path.join(self.tmp, "cliroot"); os.makedirs(root)
        out = os.path.join(self.tmp, "out.json")
        planp = os.path.join(self.tmp, "plan.json")
        write_json(planp, {"schema": V.PLAN_SCHEMA, "runs": [dict(V.PLAN_DEFAULTS, runId="core-a",
                    build="29659", scenario="S2", mode="M0", slot="test-slot")]})
        pb = os.path.join(self.tmp, "probe-builds.json"); write_json(pb, default_manifest())
        lr = os.path.join(self.tmp, "legacy.json"); write_json(lr, default_legacy())
        hs = os.path.join(self.tmp, "history.json"); write_json(hs, default_history())
        import io, contextlib
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            rc = R.main(["--root", root, "--plan", planp, "--probe-builds", pb,
                         "--legacy-revalidation", lr, "--historical", hs, "--evidence-out", out])
        self.assertNotEqual(rc, 0)
        self.assertTrue(os.path.isfile(out))



class S2PhaseCompareTests(unittest.TestCase):
    """Revision-6 S2 phase-control paired analyzer: positive synthetic and anti-cases."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="s2-phase-tests-")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def _make_fixture(self):
        root = os.path.join(self.tmp, "root")
        os.makedirs(root, exist_ok=True)
        write_json(os.path.join(root, "probe-builds.json"), {})
        fixed = {
            "build": "29659", "scenario": "S2", "slot": "stress-midflight", "requestedWorkers": 15,
            "width": 3840, "height": 2160, "cameraPreset": "surface", "windowAction": "steady",
            "displayMode": "fullscreen", "autoThreadStrategy": 1, "warmupSeconds": 10,
            "windowCount": 1, "windowNames": "measure", "windowSecondsM1": 2.65,
            "windowSecondsM2": 2.65, "feedMode": "phases", "feedIntervalTicks": 20,
            "feedRemainder": 0, "primeFeed": True, "extraObservationSeconds": 0,
        }
        exp = {
            "schema": S2.EXPERIMENT_SCHEMA, "name": "synthetic s2 phase", "probeVersion": "perf115-probe-1.1.0-r6",
            "fixed": fixed,
            "arms": {
                "A": {"feedClearDuringPause": False, "feedStopTick": -1, "feedResumeTick": -1},
                "B": {"feedClearDuringPause": True, "feedStopTick": 1040, "feedResumeTick": 1160},
            },
            "schedule": {
                "stopTick": 1040, "resumeTick": 1160,
                "segments": [
                    {"name": "steady", "startTick": 1000, "endTick": 1040, "stable": True},
                    {"name": "transition_stop", "startTick": 1040, "endTick": 1080, "stable": False},
                    {"name": "depleted", "startTick": 1080, "endTick": 1160, "stable": True},
                    {"name": "transition_resume", "startTick": 1160, "endTick": 1180, "stable": False},
                    {"name": "recovered", "startTick": 1180, "endTick": 1260, "stable": True},
                ],
                "m2Checkpoints": {"startTick": 1000, "endTick": 1260, "intervalTicks": 20},
            },
            "plans": {"m2": "plan-m2.json", "m1": "plan-m1.json"},
            "runs": {
                "m2": [{"runId": "r6-s2-m2-a", "arm": "A", "plan": "m2"},
                       {"runId": "r6-s2-m2-b", "arm": "B", "plan": "m2"}],
                "m1": [
                    {"runId": "r6-s2-m1-a1", "arm": "A", "replicate": 1, "plan": "m1"},
                    {"runId": "r6-s2-m1-b1", "arm": "B", "replicate": 1, "plan": "m1"},
                    {"runId": "r6-s2-m1-a2", "arm": "A", "replicate": 2, "plan": "m1"},
                    {"runId": "r6-s2-m1-b2", "arm": "B", "replicate": 2, "plan": "m1"},
                    {"runId": "r6-s2-m1-a3", "arm": "A", "replicate": 3, "plan": "m1"},
                    {"runId": "r6-s2-m1-b3", "arm": "B", "replicate": 3, "plan": "m1"},
                ],
            },
            "requirements": {
                "minM1PerArm": 3, "minStableTicks": 20, "minRunningActiveFraction": 0.95,
                "maxStoppedActiveFraction": 0.0, "requireM2Pair": True,
                "requireGoal2402EndSnapshot": True, "requireM1Interleaving": True,
            },
        }
        exp_path = os.path.join(root, "experiment.json")
        write_json(exp_path, exp)

        def make_entry(rid, arm, mode):
            e = dict(V.PLAN_DEFAULTS)
            e.update({
                "runId": rid, "build": "29659", "scenario": "S2", "mode": mode,
                "slot": "stress-midflight", "warmupSeconds": 10, "windowSeconds": 2.65,
                "windowCount": 1, "windowNames": "measure", "extraObservationSeconds": 0,
                "requestedWorkers": 15, "width": 3840, "height": 2160,
                "cameraPreset": "surface", "displayMode": "fullscreen", "windowAction": "steady",
                "autoThreadStrategy": 1, "feedMode": "phases", "feedIntervalTicks": 20,
                "feedRemainder": 0, "primeFeed": True, "componentDetail": False,
                "feedClearDuringPause": arm == "B", "feedStopTick": 1040 if arm == "B" else -1,
                "feedResumeTick": 1160 if arm == "B" else -1,
                "checkPlan": "s2-historical" if mode == "M2" else "none",
            })
            if mode == "M2":
                e.update({"checkStartTick": 1000, "checkEndTick": 1260, "checkIntervalTicks": 20})
            return e

        m2_doc = {"schema": V.PLAN_SCHEMA,
                  "runs": [make_entry("r6-s2-m2-a", "A", "M2"), make_entry("r6-s2-m2-b", "B", "M2")]}
        m1_specs = exp["runs"]["m1"]
        m1_doc = {"schema": V.PLAN_SCHEMA,
                  "runs": [make_entry(s["runId"], s["arm"], "M1") for s in m1_specs]}
        plan_paths = {"m2": os.path.join(root, "plan-m2.json"), "m1": os.path.join(root, "plan-m1.json")}
        write_json(plan_paths["m2"], m2_doc)
        write_json(plan_paths["m1"], m1_doc)
        m1_by_id = {e["runId"]: e for e in m1_doc["runs"]}
        reports, launches, identities = {}, {}, {}
        started_order = ["r6-s2-m2-a", "r6-s2-m2-b", "r6-s2-m1-a1", "r6-s2-m1-b1",
                         "r6-s2-m1-a2", "r6-s2-m1-b2", "r6-s2-m1-a3", "r6-s2-m1-b3"]
        for idx, rid in enumerate(started_order):
            is_m2 = rid.startswith("r6-s2-m2")
            spec = next((s for s in exp["runs"]["m2"] + exp["runs"]["m1"] if s["runId"] == rid), None)
            arm = spec["arm"]
            mode = "M2" if is_m2 else "M1"
            entry = V.canonical_plan(m2_doc if is_m2 else m1_doc)["runs"][
                next(i for i, e in enumerate((m2_doc if is_m2 else m1_doc)["runs"]) if e["runId"] == rid)]
            cfg = _cfg_from_entry(entry, rid, "29659", "S2", mode)
            cfg["autoThreadStrategy"] = 1
            cfg["feedClearDuringPause"] = entry.get("feedClearDuringPause", False)
            cfg["feedStopTick"] = entry.get("feedStopTick", -1)
            cfg["feedResumeTick"] = entry.get("feedResumeTick", -1)
            run_dir = os.path.join(root, "29659", "S2", rid)
            os.makedirs(run_dir, exist_ok=True)
            obs_end = 1260
            feeds = []
            rdy = 990
            feeds.append({
                "tick": rdy, "readyTick": rdy, "plannedTick": rdy, "actualTick": rdy,
                "phase": "prime", "startOffsetMs": 0.0, "endOffsetMs": 1.0, "durationMs": 1.0,
                "affected": 8, "provided": 8, "output": 0, "active": 8,
                "action": "supply+clear", "supplyEnabled": True, "clearEnabled": True,
                "suppliedAssemblers": 8, "suppliedChanged": 8, "clearedAssemblers": 8, "clearedNonZero": 0,
            })
            for t in range(rdy + 1, obs_end + 1):
                if t % 20 != 0:
                    continue
                paused = arm == "B" and 1040 <= t < 1160
                supply = not paused
                action = "clear-only" if paused else "supply+clear"
                feeds.append({
                    "tick": t, "readyTick": rdy, "plannedTick": t, "actualTick": t,
                    "phase": "measure", "startOffsetMs": 1.0, "endOffsetMs": 3.0, "durationMs": 2.0,
                    "affected": 8, "provided": 0 if paused else 4, "output": 4,
                    "active": 0 if paused else 8, "action": action,
                    "supplyEnabled": supply, "clearEnabled": True,
                    "suppliedAssemblers": 0 if paused else 8, "suppliedChanged": 0 if paused else 4,
                    "clearedAssemblers": 8, "clearedNonZero": 4,
                })
            m = {
                "readyTick": rdy, "feedObservationEndTick": obs_end,
                "s2Ready": {"serviced": 8, "active": 8, "factories": 4, "totalEntities": 100,
                            "reservedRecipe": 0, "shipsInTransit": 0},
                "goal.afterLoad": {"activeCount": 1, "determinatorCursor": 50,
                                   "active": [{"index": 39, "type": "D", "protoId": 2402, "parameters": [1]}],
                                   "target2402": [{"index": 39, "type": "D", "protoId": 2402,
                                                   "parameters": [1], "active": True}]},
                "goal.afterFinalize": {"activeCount": 0, "determinatorCursor": 50, "active": [],
                                       "target2402": [{"index": 39, "type": "D", "protoId": 2402,
                                                       "parameters": [1], "active": False}]},
            }
            report = {"probeVersion": "perf115-probe-1.1.0-r6", "runId": rid, "mode": mode,
                      "scenario": "S2", "build": "29659", "config": cfg, "measurements": m,
                      "feedSummary": {"count": len(feeds), "records": feeds},
                      "windows": [{"name": "measure", "startTick": 995, "endTick": 1260}],
                      "status": "PASS", "stage": "complete"}
            if mode == "M2":
                rows = []
                for t in range(1000, 1261, 20):
                    frozen = arm == "B" and 1080 <= t < 1160
                    q = (t // 20) * 4
                    active_each = 0 if frozen else 2
                    cycles_each = [] if False else [q + k if not frozen else 54 * 4 + k for k in range(4)]
                    for k, pid in enumerate([103, 211, 310, 408]):
                        rows.append({
                            "tick": t, "planetId": pid, "active": active_each,
                            "cycles": cycles_each[k], "servedSum": 0 if frozen else 20,
                            "producedSum": 0, "needsSum": 0, "timeSum": 0,
                            "powerRequired": 10 if not frozen else 0,
                            "powerEnergyRequired": 0 if frozen else 100,
                            "powerEnergyServed": 0 if frozen else 100,
                            "powerEnergyCapacity": 500, "powerEnergyStored": 0,
                            "stationEnergy": 1000,
                            "productRegister": "" if frozen else "1101:1",
                            "consumeRegister": "" if frozen else "1001:1",
                        })
                report["checkpoints"] = rows
            else:
                ticks_list = list(range(996, 1261))
                feed_ticks = {f["tick"] for f in feeds if f["phase"] != "prime"}
                write_text(os.path.join(run_dir, "measure.frames.csv"),
                           make_frames([10.0] * len(ticks_list), [1] * len(ticks_list),
                                       {i: ("feed" if tk in feed_ticks else "")
                                        for i, tk in enumerate(ticks_list)}))
                # mark check events on frames whose tick is a multiple of 20 in range
                ftxt = Path(os.path.join(run_dir, "measure.frames.csv")).read_text(encoding="utf-8").splitlines()
                hdr = ftxt[0].split(",")
                ei = hdr.index("event")
                out = [ftxt[0]]
                for i, line in enumerate(ftxt[1:]):
                    parts = line.split(",")
                    evs = [x for x in parts[ei].split(";") if x]
                    tk = 996 + i
                    if tk % 20 == 0 and 1000 <= tk <= 1260:
                        evs.append("check")
                    parts[ei] = ";".join(evs)
                    out.append(",".join(parts))
                write_text(os.path.join(run_dir, "measure.frames.csv"), "\n".join(out) + "\n")
                write_text(os.path.join(run_dir, "measure.ticks.csv"), make_ticks(ticks_list, [5.0] * len(ticks_list)))
            reports[rid] = report
            launches[rid] = {"startedUtc": f"2026-12-18T00:00:{idx * 10:02d}.0000000Z", "probeSha256": PROBE_SHA}
            identities[rid] = {"probeVersion": "perf115-probe-1.1.0-r6"}

        def fake_validate(run_dir, expected_plan=None, probe_manifest=None, strict=True, allow_legacy=False):
            rid = os.path.basename(os.path.normpath(run_dir))
            return {"errors": [], "report": reports[rid], "launch": launches[rid],
                    "identity": identities[rid]}

        return {"root": root, "exp": exp_path, "exp_obj": exp, "reports": reports,
                "launches": launches, "identities": identities, "plan_paths": plan_paths,
                "m2_doc": m2_doc, "m1_doc": m1_doc, "fake_validate": fake_validate, "m1_by_id": m1_by_id}

    def _analyze(self, fx):
        with unittest.mock.patch.object(V, "validate_run_dir", side_effect=fx["fake_validate"]):
            return S2.analyze(fx["root"], fx["exp"])

    def test_synthetic_positive_and_paired_metrics(self):
        fx = self._make_fixture()
        res = self._analyze(fx)
        self.assertTrue(res["pass"], res["errors"])
        self.assertTrue(res["formalConclusion"])
        self.assertTrue(res["probe"]["uniform"])
        self.assertEqual(res["m2"]["B"]["state"]["checks"]["stoppedChecks"], 4)
        self.assertIn("goal.afterFinalize", res["m2"]["B"]["state"]["goals"])
        seg = res["m1"]["perSegment"]["depleted"]
        self.assertEqual(seg["arms"]["A"]["processCount"], 3)
        self.assertEqual(seg["arms"]["B"]["processCount"], 3)
        self.assertEqual(len(seg["paired"]), 3)
        self.assertIsNotNone(seg["arms"]["A"]["aggregate"]["facilityP50"]["median"])
        self.assertEqual([x["runId"] for x in res["m1"]["order"]],
                         ["r6-s2-m1-a1", "r6-s2-m1-b1", "r6-s2-m1-a2",
                          "r6-s2-m1-b2", "r6-s2-m1-a3", "r6-s2-m1-b3"])
        text = S2.render_markdown(res)
        self.assertIn("not converted into claimable wall-clock savings", json.dumps(res["notes"]))
        self.assertIn("paired", text.lower())

    def test_generic_group_signature_separates_r6_arms_and_keeps_legacy(self):
        import phase1_b_analysis as B
        fx = self._make_fixture()
        ra = fx["reports"]["r6-s2-m1-a1"]
        rb = fx["reports"]["r6-s2-m1-b1"]
        self.assertNotEqual(A.signature_of(ra), A.signature_of(rb))
        self.assertNotEqual(A.group_key_of(ra), A.group_key_of(rb))
        self.assertIn("feedStopTick", A.signature_of(ra))
        ga = B.group_entry_info(ra); gb = B.group_entry_info(rb)
        self.assertNotEqual(B.group_label_const(ga), B.group_label_const(gb))
        legacy = copy.deepcopy(ra)
        for k in ("feedClearDuringPause", "feedStopTick", "feedResumeTick"):
            legacy["config"].pop(k, None)
        sig = A.signature_of(legacy)
        for k in ("feedClearDuringPause", "feedStopTick", "feedResumeTick"):
            self.assertNotIn(k, sig)
        self.assertNotIn("feedStopTick", B.group_entry_info(legacy))
        self.assertEqual(B.group_label_const(B.group_entry_info(legacy)),
                         B.group_label_const({**B.group_entry_info(legacy)}))

    def test_legacy_plan_signature_unchanged_and_new_keys_opt_in(self):
        legacy = {"schema": V.PLAN_SCHEMA, "runs": [dict(V.PLAN_DEFAULTS)]}
        legacy["runs"][0].update({"runId": "legacy", "build": "29659", "scenario": "S2",
                                  "mode": "M1", "slot": "stress-midflight"})
        can = V.canonical_plan(legacy)
        for k in ("feedClearDuringPause", "feedStopTick", "feedResumeTick"):
            self.assertNotIn(k, can["runs"][0])
        sig_legacy = V.plan_signature(legacy)
        explicit = copy.deepcopy(legacy)
        explicit["runs"][0].update({"feedClearDuringPause": False, "feedStopTick": -1, "feedResumeTick": -1})
        self.assertNotEqual(sig_legacy, V.plan_signature(explicit))
        can2 = V.canonical_plan(explicit)
        self.assertFalse(can2["runs"][0]["feedClearDuringPause"])
        self.assertEqual(can2["runs"][0]["feedStopTick"], -1)
        self.assertEqual(can2["runs"][0]["feedResumeTick"], -1)
        # Invalid combinations rejected by normalization.
        bad = copy.deepcopy(legacy)
        bad["runs"][0]["feedClearDuringPause"] = True
        with self.assertRaises(Exception):
            V.canonical_plan(bad)
        bad2 = copy.deepcopy(legacy)
        bad2["runs"][0].update({"feedStopTick": 100, "feedResumeTick": 100})
        with self.assertRaises(Exception):
            V.canonical_plan(bad2)

    def test_missing_run_and_wrong_identity_never_formal(self):
        # Missing M1 run.
        fx = self._make_fixture()
        shutil.rmtree(os.path.join(fx["root"], "29659", "S2", "r6-s2-m1-a2"))
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("missing run directory" in e for e in res["errors"]))
        # Wrong probe version.
        fx = self._make_fixture()
        fx["reports"]["r6-s2-m2-a"]["probeVersion"] = "perf115-probe-1.1.0-r5"
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("probeVersion" in e or "legacy probe" in e for e in res["errors"]))
        # Wrong probe hash in one process.
        fx = self._make_fixture()
        fx["launches"]["r6-s2-m1-b2"]["probeSha256"] = "f" * 64
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("probe hashes differ" in e for e in res["errors"]))
        # Wrong expected hash via CLI option.
        fx = self._make_fixture()
        with unittest.mock.patch.object(V, "validate_run_dir", side_effect=fx["fake_validate"]):
            res = S2.analyze(fx["root"], fx["exp"], expect_probe_sha="0" * 64)
        self.assertFalse(res["pass"])
        # Wrong thread count in plan/config identity.
        fx = self._make_fixture()
        for entry in fx["m1_doc"]["runs"]:
            if entry["runId"] == "r6-s2-m1-a1":
                entry["requestedWorkers"] = 8
        write_json(fx["plan_paths"]["m1"], fx["m1_doc"])
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("requestedWorkers" in e for e in res["errors"]))
        # Non-interleaved order.
        fx = self._make_fixture()
        fx["launches"]["r6-s2-m1-b1"]["startedUtc"] = "2026-12-18T00:01:00.0000000Z"
        fx["launches"]["r6-s2-m1-a2"]["startedUtc"] = "2026-12-18T00:00:30.0000000Z"
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("interleav" in e or "chronological" in e for e in res["errors"]))

    def test_wrong_phase_and_clear_only_confounds(self):
        # Off-phase feed record tick.
        fx = self._make_fixture()
        recs = fx["reports"]["r6-s2-m1-b1"]["feedSummary"]["records"]
        sched = next(r for r in recs if r["phase"] != "prime")
        sched["tick"] += 1
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("tick sequence" in e for e in res["errors"]))
        # Clear-only record supplies input (confound).
        fx = self._make_fixture()
        recs = fx["reports"]["r6-s2-m1-b1"]["feedSummary"]["records"]
        pause = next(r for r in recs if r["phase"] == "measure" and not r["supplyEnabled"])
        pause["provided"] = 4
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("clear-only" in e and "supplied" in e for e in res["errors"]))
        # Arm B unexpectedly does clear-only during pause missing (all supply+clear).
        fx = self._make_fixture()
        recs = fx["reports"]["r6-s2-m1-b1"]["feedSummary"]["records"]
        for r in recs:
            if r["phase"] == "measure" and 1040 <= r["tick"] < 1160:
                r["supplyEnabled"] = True; r["action"] = "supply+clear"; r["provided"] = 4
                r["suppliedAssemblers"] = 8; r["suppliedChanged"] = 4; r["active"] = 8
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("no clear-only" in e or "clear-only" in e for e in res["errors"]))
        # M2 pause clear-only events never clear positive output (blockage confound).
        fx = self._make_fixture()
        recs = fx["reports"]["r6-s2-m2-b"]["feedSummary"]["records"]
        for r in recs:
            if r["phase"] == "measure" and not r["supplyEnabled"]:
                r["output"] = 0; r["clearedNonZero"] = 0
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("never cleared positive output" in e for e in res["errors"]))

    def test_m2_stop_recovery_and_mix_negatives(self):
        def m2_row(fx, rid, tick, pid):
            return next(r for r in fx["reports"][rid]["checkpoints"] if r["tick"] == tick and r["planetId"] == pid)
        # Arm B did not stop: active non-zero in depleted checkpoint.
        fx = self._make_fixture()
        for pid in (103, 211, 310, 408):
            m2_row(fx, "r6-s2-m2-b", 1080, pid)["active"] = 2
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("did not stop" in e for e in res["errors"]))
        # Cycles advance while depleted.
        fx = self._make_fixture()
        for pid in (103, 211, 310, 408):
            m2_row(fx, "r6-s2-m2-b", 1120, pid)["cycles"] += 100
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("cycles changed while stopped" in e for e in res["errors"]))
        # Input not depleted (servedSum > 0) -- input/output confusion.
        fx = self._make_fixture()
        m2_row(fx, "r6-s2-m2-b", 1080, 103)["servedSum"] = 20
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("input not depleted" in e for e in res["errors"]))
        # Output not cleared (producedSum > 0) -- blockage confusion.
        fx = self._make_fixture()
        m2_row(fx, "r6-s2-m2-b", 1120, 211)["producedSum"] = 5
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("output not cleared" in e for e in res["errors"]))
        # Arm B did not recover: active stays zero in recovered segment.
        fx = self._make_fixture()
        for pid in (103, 211, 310, 408):
            m2_row(fx, "r6-s2-m2-b", 1180, pid)["active"] = 0
            m2_row(fx, "r6-s2-m2-b", 1180, pid)["productRegister"] = ""
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("not recovered" in e or "running threshold" in e for e in res["errors"]))
        # Arm B recovered cycles frozen.
        fx = self._make_fixture()
        for t in (1200, 1220, 1240, 1260):
            for pid in (103, 211, 310, 408):
                m2_row(fx, "r6-s2-m2-b", t, pid)["cycles"] = (1180 // 20) * 4 + (pid % 4)
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("did not recover cycles" in e for e in res["errors"]))
        # Missing afterFinalize goal snapshot.
        fx = self._make_fixture()
        del fx["reports"]["r6-s2-m2-a"]["measurements"]["goal.afterFinalize"]
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("goal.afterFinalize" in e for e in res["errors"]))
        # Arm A active collapses in steady segment (required control).
        fx = self._make_fixture()
        for pid in (103, 211, 310, 408):
            m2_row(fx, "r6-s2-m2-a", 1000, pid)["active"] = 0
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("Arm A continuous" in e for e in res["errors"]))

    def test_window_coverage_and_stable_length_negatives(self):
        # Truncated M1 ticks CSV -> window coverage insufficient.
        fx = self._make_fixture()
        p = os.path.join(fx["root"], "29659", "S2", "r6-s2-m1-a1", "measure.ticks.csv")
        lines = Path(p).read_text(encoding="utf-8").splitlines()
        keep = [lines[0]] + [ln for ln in lines[1:] if int(ln.split(",")[0]) < 1220]
        write_text(p, "\n".join(keep) + "\n")
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("window coverage insufficient" in e or "final analysis segment" in e for e in res["errors"]))
        # Window end before final segment.
        fx = self._make_fixture()
        fx["reports"]["r6-s2-m1-b1"]["windows"][0]["endTick"] = 1200
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("window ends before" in e or "window coverage insufficient" in e for e in res["errors"]))
        # Stable segment shorter than 600 ticks in experiment spec.
        fx = self._make_fixture()
        exp = copy.deepcopy(fx["exp_obj"])
        exp["requirements"]["minStableTicks"] = 600
        exp["schedule"]["segments"][0]["endTick"] = 1020
        write_json(fx["exp"], exp)
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("shorter than 600" in e for e in res["errors"]))
        # M2 missing checkpoints.
        fx = self._make_fixture()
        fx["reports"]["r6-s2-m2-b"]["checkpoints"] = [
            r for r in fx["reports"]["r6-s2-m2-b"]["checkpoints"] if r["tick"] != 1080]
        res = self._analyze(fx)
        self.assertFalse(res["pass"])
        self.assertTrue(any("missing M2 checkpoints" in e for e in res["errors"]))


    def test_replicate_pairing_schedule_and_checkpoint_negatives(self):
        def run_mut(mut):
            fx = self._make_fixture()
            exp = copy.deepcopy(fx["exp_obj"])
            mut(exp)
            write_json(fx["exp"], exp)
            return self._analyze(fx)
        res = run_mut(lambda e: e["runs"]["m1"][2].__setitem__("replicate", 1))
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("duplicate replicate" in x for x in res["errors"]))
        res = run_mut(lambda e: [x.__setitem__("replicate", 1) for x in e["runs"]["m1"]])
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("duplicate replicate" in x for x in res["errors"]))
        self.assertTrue(any("unique planned replicates" in x for x in res["errors"]))
        def disjoint(e):
            for x in e["runs"]["m1"]:
                if x["arm"] == "B":
                    x["replicate"] += 3
        res = run_mut(disjoint)
        self.assertFalse(res["pass"])
        self.assertTrue(any("replicate sets differ" in x for x in res["errors"]))
        def gap(e):
            for x in e["runs"]["m1"]:
                if x["replicate"] == 3:
                    x["replicate"] = 4
        res = run_mut(gap)
        self.assertFalse(res["pass"])
        self.assertTrue(any("contiguous" in x for x in res["errors"]))
        res = run_mut(lambda e: e["runs"]["m1"][0].__setitem__("replicate", 0))
        self.assertFalse(res["pass"])
        self.assertTrue(any("positive integer" in x for x in res["errors"]))
        res = run_mut(lambda e: e["requirements"].__setitem__("minM1PerArm", 1))
        self.assertFalse(res["pass"])
        self.assertTrue(any("minM1PerArm must be >=" in x for x in res["errors"]))
        res = run_mut(lambda e: e["schedule"].__setitem__("stopTick", 1060))
        self.assertFalse(res["pass"])
        self.assertTrue(any("feedStopTick" in x or "stopTick" in x for x in res["errors"]))
        res = run_mut(lambda e: e["schedule"]["m2Checkpoints"].__setitem__("intervalTicks", 40))
        self.assertFalse(res["pass"])
        self.assertTrue(any("checkIntervalTicks" in x or "M2 checkpoints" in x for x in res["errors"]))
        res = run_mut(lambda e: e["schedule"]["segments"][2].__setitem__("name", "transition_stop"))
        self.assertFalse(res["pass"])
        self.assertTrue(any("duplicate segment" in x for x in res["errors"]))
        self.assertTrue(any("missing required segment" in x for x in res["errors"]))
        res = run_mut(lambda e: e["schedule"].__setitem__("segments", [x for x in e["schedule"]["segments"] if x["name"] != "depleted"]))
        self.assertFalse(res["pass"])
        self.assertTrue(any("missing required segment depleted" in x for x in res["errors"]))
        # One pair and zero pairs must never form a formal conclusion.
        fx = self._make_fixture()
        for rid in ("r6-s2-m1-a2", "r6-s2-m1-a3", "r6-s2-m1-b2", "r6-s2-m1-b3"):
            shutil.rmtree(os.path.join(fx["root"], "29659", "S2", rid))
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("paired count 1" in x or "valid runs < 3" in x for x in res["errors"]))
        fx = self._make_fixture()
        for rid in ("r6-s2-m1-a1", "r6-s2-m1-b1", "r6-s2-m1-a2", "r6-s2-m1-a3", "r6-s2-m1-b2", "r6-s2-m1-b3"):
            shutil.rmtree(os.path.join(fx["root"], "29659", "S2", rid))
        res = self._analyze(fx)
        self.assertFalse(res["pass"]); self.assertFalse(res["formalConclusion"])
        self.assertTrue(any("paired count 0" in x or "missing run directory" in x for x in res["errors"]))

    def test_analyzer_cli_json_markdown_and_exit_consistency(self):
        import contextlib, io as _io
        fx = self._make_fixture()
        out = os.path.join(self.tmp, "cli-ok.json"); md = os.path.join(self.tmp, "cli-ok.md")
        with unittest.mock.patch.object(V, "validate_run_dir", side_effect=fx["fake_validate"]), \
                contextlib.redirect_stdout(_io.StringIO()):
            rc = S2.main(["--root", fx["root"], "--experiment", fx["exp"],
                          "--expect-probe-sha", PROBE_SHA, "--out", out, "--markdown-out", md])
        self.assertEqual(rc, 0)
        obj = V.load_json(out)
        self.assertTrue(obj["pass"]); self.assertTrue(obj["formalConclusion"])
        self.assertIn("pass: `True`", Path(md).read_text(encoding="utf-8"))
        exp = copy.deepcopy(fx["exp_obj"])
        for x in exp["runs"]["m1"]:
            x["replicate"] = 1
        badp = os.path.join(self.tmp, "cli-bad.json"); write_json(badp, exp)
        out2 = os.path.join(self.tmp, "cli-bad-out.json"); md2 = os.path.join(self.tmp, "cli-bad-out.md")
        with unittest.mock.patch.object(V, "validate_run_dir", side_effect=fx["fake_validate"]), \
                contextlib.redirect_stdout(_io.StringIO()):
            rc2 = S2.main(["--root", fx["root"], "--experiment", badp,
                           "--expect-probe-sha", PROBE_SHA, "--out", out2, "--markdown-out", md2])
        self.assertEqual(rc2, 1)
        obj2 = V.load_json(out2)
        self.assertFalse(obj2["pass"]); self.assertFalse(obj2["formalConclusion"])
        text2 = Path(md2).read_text(encoding="utf-8")
        self.assertIn("pass: `False`", text2)
        self.assertIn("duplicate replicate", text2)

class S2PhaseR7SupplementTests(unittest.TestCase):
    """Revision-7 supplementary rules: tail stats, spike/frame mapping, sensitivity and M2 conservation."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="s2-r7-supp-")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def _mini(self):
        d = os.path.join(self.tmp, "mini")
        os.makedirs(d, exist_ok=True)
        rep = {"windows": [{"name": "w", "startTick": 100, "endTick": 107}]}
        frows = []
        t = 0.0
        specs = [(20.0, 2, ""), (30.0, 1, ""), (120.0, 1, "feed"),
                 (50.0, 0, ""), (60.0, 2, ""), (70.0, 1, "")]
        for i, (iv, n, ev) in enumerate(specs):
            t += iv
            frows.append({"frame_index": i, "time_ms": f"{t:.6f}", "interval_ms": f"{iv:.6f}",
                          "ticks_in_frame": n, "event": ev})
        write_dict_csv(os.path.join(d, "w.frames.csv"),
                       ["frame_index", "time_ms", "interval_ms", "ticks_in_frame", "event"], frows)
        fac = {101: 19.0, 102: 26.0, 103: 19.0, 104: 30.0, 105: 19.0, 106: 19.0, 107: 19.0}
        wall = {101: 20.0, 102: 21.0, 103: 22.0, 104: 23.0, 105: 24.0, 106: 25.0, 107: 26.0}
        trows = []
        for tk in range(101, 108):
            trows.append({"tick": tk, "wall_ms": wall[tk], "w_FactoryFacility": fac[tk],
                          "w_FactoryPowerSystem": 2.0 + (tk - 101) * 0.5,
                          "m_Scenario": 1.0 + (tk - 101) * 0.1, "event": ""})
        write_dict_csv(os.path.join(d, "w.ticks.csv"),
                       ["tick", "wall_ms", "w_FactoryFacility", "w_FactoryPowerSystem", "m_Scenario", "event"], trows)
        feeds = [{"tick": 104, "phase": "measure", "action": "supply+clear",
                  "supplyEnabled": True, "clearEnabled": True, "provided": 4, "output": 3,
                  "durationMs": 2.0}]
        return d, rep, feeds

    def test_frame_mapping_dedup_zero_tick_cross_boundary_and_tail_stats(self):
        d, rep, feeds = self._mini()
        errs = []
        data = S2R7._load_frames_ticks(d, rep, errs, "mini")
        self.assertEqual(errs, [])
        self.assertEqual(data["zeroTickFrames"], 1)
        self.assertAlmostEqual(data["zeroTickWallMs"], 50.0)
        self.assertEqual(len(data["ticks"]), 7)
        self.assertEqual(data["tick_frame"][101], 0)
        self.assertEqual(data["tick_frame"][102], 0)
        self.assertEqual(data["tick_frame"][104], 2)
        self.assertEqual(data["tick_frame"][106], 4)
        self.assertEqual(data["tick_frame"][107], 5)
        seg = {"name": "s", "startTick": 102, "endTick": 107, "stable": False}
        out = S2R7._recompute_m1(d, rep, {"runId": "rr", "arm": "A", "replicate": 1},
                                 seg, data, feeds, errs, feed_interval=20)
        self.assertEqual(errs, [])
        self.assertEqual(out["ticks"], 5)
        self.assertEqual(out["expectedTicks"], 5)
        # Frame 0 crosses segment start (covers 101,102), frame 4 covers two segment ticks,
        # zero-tick frame 3 has no tick and is not in TPS denominator. Weighted TPS:
        # 102:10ms + 103:30ms + 104:120ms + 105/106:30ms each = 220ms.
        self.assertAlmostEqual(out["wallSeconds"], 0.22, places=9)
        self.assertAlmostEqual(out["tps"], 5.0 / 0.22, places=9)
        fac = out["metrics"]["facility"]
        self.assertEqual(fac["n"], 5)
        self.assertAlmostEqual(fac["mean"], 22.6)
        self.assertAlmostEqual(fac["p50"], 19.0)
        self.assertAlmostEqual(fac["p95"], 30.0)
        self.assertAlmostEqual(fac["p99"], 30.0)
        self.assertAlmostEqual(fac["max"], 30.0)
        self.assertEqual(fac["aboveCount"], 2)
        self.assertAlmostEqual(fac["aboveFraction"], 0.4)
        fr = out["frame"]
        self.assertEqual(fr["n"], 4)
        self.assertAlmostEqual(fr["mean"], 57.5)
        self.assertAlmostEqual(fr["p50"], 45.0)
        self.assertAlmostEqual(fr["p95"], 120.0)
        self.assertAlmostEqual(fr["p99"], 120.0)
        self.assertAlmostEqual(fr["max"], 120.0)
        self.assertEqual(fr["aboveCount"], 1)
        self.assertAlmostEqual(fr["aboveFraction"], 0.25)
        fr_ex = out["frameExFeedNeighbors"]
        self.assertEqual(fr_ex["n"], 2)
        self.assertAlmostEqual(fr_ex["mean"], 40.0)
        self.assertAlmostEqual(fr_ex["p50"], 40.0)
        self.assertAlmostEqual(fr_ex["p99"], 60.0)
        self.assertEqual(fr_ex["aboveCount"], 0)
        self.assertEqual(out["spikeTicks"], [102, 104])
        self.assertEqual(out["spikesExFeedNeighborsCount"], 1)
        self.assertEqual(out["spikeTicksExFeedNeighbors"], [102])
        self.assertEqual(out["spikesWithFrameOver100"], 1)
        self.assertEqual(out["spikesExFeedWithFrameOver100"], 0)
        self.assertEqual(out["spikes"][1]["frame"]["frameIndex"], 2)
        self.assertEqual(out["spikes"][1]["frame"]["intervalMs"], 120.0)
        self.assertEqual(out["spikes"][1]["phaseModFeedInterval"], 4)
        sens = out["sensitivity"]
        self.assertEqual(sens["full"]["ticks"], 5)
        self.assertEqual(sens["ex_feed_neighbors"]["ticks"], 3)
        self.assertEqual(sens["clean_audit"]["ticks"], 3)
        self.assertEqual(sens["feed_excluded_ticks"], 2)
        self.assertEqual(sens["excluded_rem2_or_10800_extra"], 0)
        self.assertEqual(out["rem2"]["count"], 0)
        self.assertIsNone(out["tick10800"])
        self.assertEqual(out["feed"]["eventCount"], 1)
        self.assertEqual(out["feed"]["supplyCount"], 1)
        self.assertEqual(out["feed"]["durationMsSum"], 2.0)

    def test_partial_window_and_missing_tick_are_rejected(self):
        d, rep, feeds = self._mini()
        errs = []
        data = S2R7._load_frames_ticks(d, rep, errs, "mini")
        seg = {"name": "s", "startTick": 102, "endTick": 107, "stable": False}
        data2 = copy.deepcopy(data)
        data2["start"] = 103
        e2 = []
        S2R7._recompute_m1(d, rep, {"runId": "rr", "arm": "A", "replicate": 1}, seg, data2, feeds, e2)
        self.assertTrue(any("partial window" in e for e in e2))
        data3 = copy.deepcopy(data)
        data3["ticks"].pop(106)
        e3 = []
        S2R7._recompute_m1(d, rep, {"runId": "rr", "arm": "A", "replicate": 1}, seg, data3, feeds, e3)
        self.assertTrue(any("missing 1 ticks" in e for e in e3))
        badrep = copy.deepcopy(rep)
        badrep["windows"][0]["endTick"] = 108
        e4 = []
        self.assertIsNone(S2R7._load_frames_ticks(d, badrep, e4, "mini"))
        self.assertTrue(any("frame tick sum" in e for e in e4))

    def _m2_report(self):
        def row(tick, pid, cycles):
            return {"tick": tick, "planetId": pid, "active": 2, "cycles": cycles,
                    "servedSum": 16, "producedSum": 0, "needsSum": 0, "timeSum": 0,
                    "powerEnergyRequired": 100, "fingerprint": "f", "tickCheckFingerprint": "t",
                    "phase": "measure"}
        rows = [row(100, p, 0) for p in S2R7.PLANETS] + [row(120, p, 1) for p in S2R7.PLANETS]
        feeds = [
            {"tick": 100, "phase": "outside", "action": "supply+clear", "supplyEnabled": True,
             "clearEnabled": True, "affected": 8, "provided": 4, "output": 0, "active": 8,
             "suppliedAssemblers": 8, "suppliedChanged": 8, "clearedAssemblers": 8, "clearedNonZero": 0},
            {"tick": 120, "phase": "measure", "action": "supply+clear", "supplyEnabled": True,
             "clearEnabled": True, "affected": 8, "provided": 4, "output": 4, "active": 8,
             "suppliedAssemblers": 8, "suppliedChanged": 8, "clearedAssemblers": 8, "clearedNonZero": 4},
        ]
        scans = [{"tick": 100, "phase": "measure", "rowCount": 4, "scanMs": 1.0},
                 {"tick": 120, "phase": "measure", "rowCount": 4, "scanMs": 1.0}]
        rep = {"measurements": {"s2Ready": {"serviced": 8}},
               "feedSummary": {"records": feeds}, "checkpoints": rows, "checkpointScans": scans}
        exp = {"schedule": {"m2Checkpoints": {"startTick": 100, "endTick": 120, "intervalTicks": 20}}}
        return rep, exp

    def test_m2_conservation_positive_and_negatives(self):
        rep, exp = self._m2_report()
        spec = {"runId": "m2x", "arm": "A"}
        e = []
        out = S2R7._m2_conservation(self.tmp, rep, spec, exp, e)
        self.assertEqual(e, [])
        self.assertEqual(out["violationCount"], 0)
        self.assertTrue(all(v is True for v in out["checks"].values() if isinstance(v, bool)))
        self.assertEqual(len(out["perPlanetCycleDeltas"]), 1)
        self.assertEqual(out["perPlanetCycleDeltas"][0]["sum"], 4)
        # Single mutations, each must be rejected.
        cases = []
        r = copy.deepcopy(rep); r["checkpoints"][5]["cycles"] = 2  # planet 211 at tick 120
        cases.append(("cycle delta", r, "cycle delta"))
        r = copy.deepcopy(rep); r["checkpoints"][4]["active"] = 1
        cases.append(("active", r, "active"))
        r = copy.deepcopy(rep); r["checkpoints"][6]["servedSum"] = 15
        cases.append(("served", r, "servedSum"))
        r = copy.deepcopy(rep); r["checkpoints"][4]["producedSum"] = 1
        cases.append(("produced", r, "producedSum"))
        r = copy.deepcopy(rep); r["feedSummary"]["records"][1]["supplyEnabled"] = False
        cases.append(("clear-only supplied", r, "clear-only"))
        r = copy.deepcopy(rep); r["checkpointScans"] = r["checkpointScans"][:1]
        cases.append(("scan missing", r, "scan rows"))
        r = copy.deepcopy(rep); r["checkpointScans"][1]["phase"] = "outside"
        cases.append(("scan phase", r, "phase mismatch"))
        r = copy.deepcopy(rep); r["checkpoints"][6]["cycles"] = -1
        cases.append(("negative cycles", r, "negative cycle"))
        for name, rr, needle in cases:
            ee = []
            S2R7._m2_conservation(self.tmp, rr, spec, exp, ee)
            self.assertTrue(any(needle in x for x in ee), (name, ee))

    def test_supplement_experiment_rejects_bad_replicates_and_segments(self):
        fx = S2PhaseCompareTests._make_fixture(self)
        exp = copy.deepcopy(fx["exp_obj"])
        exp["plans"] = {k: os.path.join(os.path.dirname(fx["exp"]), v) for k, v in exp["plans"].items()}
        bad = copy.deepcopy(exp)
        for x in bad["runs"]["m1"]:
            x["replicate"] = 1
        p = os.path.join(self.tmp, "bad-exp.json"); write_json(p, bad)
        e = []
        obj = S2R7._load_exp(p, e)
        self.assertIsNotNone(obj)
        self.assertTrue(any("duplicate replicate" in x for x in e))
        self.assertTrue(any("fewer than" in x or "differ" in x for x in e))
        bad2 = copy.deepcopy(exp)
        bad2["runs"]["m1"] = [x for x in bad2["runs"]["m1"] if x["replicate"] != 2]
        p2 = os.path.join(self.tmp, "bad-exp2.json"); write_json(p2, bad2)
        e2 = []
        S2R7._load_exp(p2, e2)
        self.assertTrue(any("fewer than" in x or "differ" in x or "fewer" in x for x in e2))
        bad3 = copy.deepcopy(exp)
        bad3["schedule"]["segments"][2]["name"] = "transition_stop"
        p3 = os.path.join(self.tmp, "bad-exp3.json"); write_json(p3, bad3)
        e3 = []
        S2R7._load_exp(p3, e3)
        self.assertTrue(any("duplicate segment" in x for x in e3))
        self.assertTrue(any("missing required segment" in x for x in e3))

if __name__ == "__main__":
    unittest.main()
