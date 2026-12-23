#!/usr/bin/env python3
"""Offline analysis for Titan Worlds 1.1.5 phase-1 performance evidence.

Standard library only. Does not require DSP or any game asset. All paths are
arguments or relative to the supplied evidence; no machine paths are embedded.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import datetime
import os
import re
import statistics
import sys
from collections import defaultdict

SCHEMA_RUN = "titanworlds-perf115-run-v1"
SCHEMA_IDENTITY = "titanworlds-perf115-identity"
PRODUCT_SHA = "1a4821bfcb2c50f45d9648ebc497aaa8616609b665bc5c55c8774c888a467a7e"
PRODUCT_VERSION = "1.1.4"
EXPECTED_MVID = {"29659": "a3d02def-bb21-4a0a-8d49-f164919b9105", "29151": "4da04a9a-1afb-4478-934f-c1a2256c5347"}
UNITY_VERSION = "2022.3.62f3c1"
ASSEMBLY_SHA = {
    "29659": "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c",
    "29151": "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c",
}
GAME_VERSION = {"29659": "0.10.35.29659", "29151": "0.10.35.29151"}
M1_METRIC_COLUMNS = [
    "m_GalacticTransport", "m_DysonSphereBeforeTick", "m_Scenario", "m_Statistics", "m_WarningSystem",
    "w_FactoryFacility", "w_FactoryPowerSystem", "w_FactoryTransport", "w_FactoryInserter",
    "w_FactoryCargoPath", "w_FactoryStorage", "w_FactorySplitter", "w_FactoryConstructionSystem",
    "w_FactoryLabResearch", "w_FactoryLabOutput",
]
FEATURE_NAMES = [
    "LoadingWaitDraw", "ModelingAdvance", "MinimapUpload", "FirstLandingUpload",
    "FlattenLocalization", "SingleInputSmelt", "ProliferatorGoalRead",
]
ALLOWED_PROBE_METHODS = {
    "GameLogic::LogicFrame", "GameSave::LoadCurrentGame", "GameData::Import", "PlanetFactory::Import",
    "GameSave::SaveCurrentGame", "GameData::Export", "PlanetFactory::Export",
    "SaveMetadataStore::HashFile", "SaveMetadataStore::Load",
}
HISTORICAL_ARMS = {
    "base": ("tourbase", {"FPS": 13.899, "TPS": 27.921, "facility_ms": 19.327, "tick_ms": 25.837}),
    "fix": ("tourbenchfix", {"FPS": 13.753, "TPS": 27.755, "facility_ms": 19.360, "tick_ms": 25.953}),
    "native": ("tourbenchnative", {"FPS": 12.884, "TPS": 26.037, "facility_ms": 21.851, "tick_ms": 28.409}),
}


def median(values):
    """Usual median; even count averages the two middle values."""
    if not values:
        raise ValueError("empty sample")
    s = sorted(values)
    n = len(s)
    if n % 2:
        return s[n // 2]
    return (s[n // 2 - 1] + s[n // 2]) / 2.0


def percentile_nearest_rank(values, p):
    """Sorted ceil(p*N)-th sample (1-based)."""
    if not values:
        raise ValueError("empty sample")
    if not (0 < p <= 1):
        raise ValueError("p out of range")
    s = sorted(values)
    rank = max(1, min(len(s), math.ceil(p * len(s))))
    return s[rank - 1]


def fraction_above(values, threshold):
    if not values:
        return float("nan")
    return sum(1 for v in values if v > threshold) / len(values)


def mean(values):
    return sum(values) / len(values) if values else float("nan")


def read_json(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def read_csv_rows(path):
    with open(path, newline="", encoding="utf-8-sig") as f:
        reader = csv.DictReader(f)
        return reader.fieldnames or [], list(reader)


def read_historical_frames(path):
    with open(path, encoding="utf-8-sig") as f:
        return [float(x.strip()) for x in f if x.strip()]


def read_historical_events(path):
    with open(path, encoding="utf-8-sig") as f:
        return [json.loads(line) for line in f if line.strip()]


def read_historical_ticks(path):
    fields, rows = read_csv_rows(path)
    out = []
    for r in rows:
        out.append({
            "tick": int(r["tick"]),
            "wall": float(r["wall"]),
            "facility": float(r["facility"]),
            "power": float(r["power"]) if r.get("power") not in (None, "") else None,
            "transport": float(r["transport"]) if r.get("transport") not in (None, "") else None,
            "galaxy": float(r["galaxy"]) if r.get("galaxy") not in (None, "") else None,
            "dysonBefore": float(r["dysonBefore"]) if r.get("dysonBefore") not in (None, "") else None,
        })
    return fields, out


# ---------------------------------------------------------------------------
# Historical nine-process recomputation
# ---------------------------------------------------------------------------
def analyze_history(runs_root, published_path=None, independent_path=None, expected_arms=None):
    errors = []
    warnings = []
    arms = {}
    raw_tick_samples = {}
    for arm_key, (prefix, expected_medians) in HISTORICAL_ARMS.items():
        if expected_arms and arm_key in expected_arms:
            expected_medians = expected_arms[arm_key]
        runs = []
        for n in (2, 3, 4):
            run_name = f"{prefix}{n}"
            d = os.path.join(runs_root, run_name)
            if not os.path.isdir(d):
                errors.append(f"missing historical run {run_name}")
                continue
            events = read_historical_events(os.path.join(d, "events.jsonl"))
            ends = {e["data"]["phase"]: e for e in events if e["kind"] == "end"}
            starts = {e["data"]["phase"]: e for e in events if e["kind"] == "start"}
            counts_events = sorted(e["tick"] for e in events if e["kind"] == "counts")
            windows = []
            all_ticks_for_run = []
            for w in range(3):
                phase = f"bench{w}"
                if phase not in ends:
                    errors.append(f"{run_name}: missing end event {phase}")
                    continue
                ticks_fields, ticks = read_historical_ticks(os.path.join(d, phase + ".ticks.csv"))
                frames = read_historical_frames(os.path.join(d, phase + ".frames.csv"))
                end = ends[phase]["data"]
                elapsed = float(end["elapsed"])
                if elapsed <= 0:
                    errors.append(f"{run_name}/{phase}: non-positive elapsed")
                    continue
                tick_delta = int(end["ticks"])
                if len(ticks) != tick_delta:
                    warnings.append(f"{run_name}/{phase}: sampled tick rows {len(ticks)} != event ticks {tick_delta}")
                fps = len(frames) / elapsed
                tps = tick_delta / elapsed
                fac = median([t["facility"] for t in ticks])
                tick_ms = median([t["wall"] for t in ticks])
                req = {"FPS": fps, "TPS": tps, "facility_ms": fac, "tick_ms": tick_ms}
                windows.append({"phase": phase, "frames": len(frames), "ticks": tick_delta, "sampled": len(ticks),
                                "elapsed": elapsed, "raw": req,
                                "facility_values": [t["facility"] for t in ticks],
                                "wall_values": [t["wall"] for t in ticks],
                                "counts_events": counts_events, "start_tick": int(starts.get(phase, {}).get("data", {}).get("tick", 0)),
                                **{k: v for k, v in req.items()}})
                all_ticks_for_run.extend((phase, t) for t in ticks)
                raw_tick_samples.setdefault(arm_key, []).append((run_name, phase, ticks))
            if len(windows) != 3:
                errors.append(f"{run_name}: expected 3 windows, got {len(windows)}")
                continue
            run_median = {k: median([w[k] for w in windows]) for k in ("FPS", "TPS", "facility_ms", "tick_ms")}
            runs.append({"run": run_name, "hash": None, "windows": windows, "median": run_median})
            # capture candidate hash from BepInEx log if available
            log_path = os.path.join(d, "BepInEx-LogOutput.log")
            if os.path.exists(log_path):
                with open(log_path, encoding="utf-8", errors="replace") as f:
                    txt = f.read()
                m = re.search(r"TW_PLUGIN_START[^\n]*assemblySha256=([0-9a-fA-F]+)", txt)
                if m:
                    runs[-1]["productSha256"] = m.group(1).lower()
        if len(runs) != 3:
            continue
        arm_median = {k: median([r["median"][k] for r in runs]) for k in ("FPS", "TPS", "facility_ms", "tick_ms")}
        arm_range = {k: [min(r["median"][k] for r in runs), max(r["median"][k] for r in runs)]
                     for k in ("FPS", "TPS", "facility_ms", "tick_ms")}
        delta = {k: arm_median[k] - expected_medians[k] for k in expected_medians}
        ok = all(abs(v) <= 0.002 for v in delta.values())
        if not ok:
            errors.append(f"historical arm {arm_key} median differs from expected: {arm_median} vs {expected_medians}")
        arms[arm_key] = {
            "processes": runs,
            "processCount": 3,
            "windowCount": 9,
            "median": arm_median,
            "range": arm_range,
            "expectedMedian": expected_medians,
            "medianDeltaFromExpected": delta,
            "recomputePass": ok,
        }

    # Detailed historical revision-2 fix arm observations.
    fix_prefix = "tourbenchfix"
    total_tick_rows = 0
    slow_samples = []
    counts_by_run = {}
    check_ticks = set()
    for n in (2, 3, 4):
        run_name = f"{fix_prefix}{n}"
        d = os.path.join(runs_root, run_name)
        if not os.path.isdir(d):
            continue
        events = read_historical_events(os.path.join(d, "events.jsonl"))
        counts = sorted(e["tick"] for e in events if e["kind"] == "counts")
        counts_by_run[run_name] = counts
        for t in counts:
            check_ticks.add((run_name, t))
        for w in range(3):
            path = os.path.join(d, f"bench{w}.ticks.csv")
            _, ticks = read_historical_ticks(path)
            total_tick_rows += len(ticks)
            for t in ticks:
                if t["wall"] > 80.0:
                    slow_samples.append({"run": run_name, "window": f"bench{w}", "tick": t["tick"], "wall_ms": t["wall"],
                                         "coincides_counts_event": (run_name, t["tick"]) in set((rn, ct) for rn in counts_by_run for ct in counts_by_run[rn])})
    slow_all_coincide = all(s["coincides_counts_event"] for s in slow_samples)
    phase_samples = []
    other_samples = []
    for arm_key in ("fix",):
        for run_name, phase, ticks in raw_tick_samples.get(arm_key, []):
            for t in ticks:
                if t["tick"] % 30 == 2:
                    phase_samples.append({"run": run_name, "phase": phase, "tick": t["tick"], "wall": t["wall"],
                                          "is_check": (run_name, t["tick"]) in check_ticks})
                else:
                    other_samples.append(t["wall"])
    non_check_phase = [p for p in phase_samples if not p["is_check"]]
    observations = {
        "fixArm": {
            "logicalTickRows": total_tick_rows,
            "over80msSamples": len(slow_samples),
            "over80Details": slow_samples,
            "allOver80CoincideWithCountsEvents": slow_all_coincide,
            "countsEventsPerProcess": counts_by_run,
            "countsEventTickInterval": 120,
            "phaseModulo30Remainder2Samples": len(phase_samples),
            "phaseModulo30Remainder2NonCheckSamples": len(non_check_phase),
            "phaseModulo30Remainder2CoincidingCheckSamples": len(phase_samples) - len(non_check_phase),
            "phaseModulo30Remainder2MedianWallMs": median([p["wall"] for p in non_check_phase]) if non_check_phase else None,
            "otherSamplesMedianWallMs": median(other_samples) if other_samples else None,
            "goalStateRecordedInHistoricalProbe": False,
            "coincidenceIsCorrelationOnly": True,
        },
        "publishedCaveat": None,
    }
    if published_path and os.path.exists(published_path):
        pub = read_json(published_path)
        observations["publishedCaveat"] = pub.get("environmentCaveat")
        observations["publishedCandidateScopeNote"] = pub.get("candidateScopeNote")
        observations["publishedArms"] = {k: v.get("median") for k, v in (pub.get("arms") or {}).items()}
        for arm_key, arm in arms.items():
            pa = pub.get("arms", {}).get(arm_key, {}).get("median")
            if pa:
                for k in ("FPS", "TPS", "facility_ms", "tick_ms"):
                    if abs(float(pa[k]) - arm["median"][k]) > 0.002:
                        errors.append(f"published median mismatch {arm_key}.{k}: {pa[k]} vs {arm['median'][k]}")
    independent_check = None
    if independent_path and os.path.exists(independent_path):
        ind = read_json(independent_path)
        independent_check = {}
        for m in ind.get("measurements", []):
            name = m["name"]
            key = {"base": "base", "fix": "fix", "native": "native"}.get(name, name)
            if key in arms:
                keys4 = ("FPS", "TPS", "facility_ms", "tick_ms")
                diffs = [abs(arms[key]["median"][k] - float(m["summary"][i])) for i, k in enumerate(keys4)]
                independent_check[name] = {"summary": m["summary"], "maxAbsDiff": max(diffs), "match": max(diffs) <= 0.002}
                if max(diffs) > 0.002:
                    errors.append(f"independent.json mismatch for {name}: max diff {max(diffs)}")
    return {
        "schema": "titanworlds-perf115-history-v1",
        "method": "3 arms x 3 independent processes x 3 windows; window median first, process median second, arm median last; FPS=frames/elapsed; TPS=tickDelta/elapsed; P50 median of tick wall/facility columns. Windows are not independent processes.",
        "arms": arms,
        "observations": observations,
        "independentCheck": independent_check,
        "errors": errors,
        "warnings": warnings,
        "pass": not errors,
    }


# ---------------------------------------------------------------------------
# New-probe validation
# ---------------------------------------------------------------------------
def _parse_float_or_none(v):
    if v is None or v == "":
        return None
    try:
        return float(v)
    except ValueError:
        return None


def _sha_file(p):
    import hashlib
    return hashlib.sha256(open(p,'rb').read()).hexdigest()


def parse_iso(text):
    t = str(text)
    if t.endswith("Z"): t = t[:-1] + "+00:00"
    return datetime.datetime.fromisoformat(t).timestamp()


def validate_run_dir(run_dir, expected_plan=None, strict_logs=True):
    errors = []
    warnings = []
    info = {"runDir": run_dir, "errors": errors, "warnings": warnings}
    report_path = os.path.join(run_dir, "run-probe-report.json")
    if not os.path.isfile(report_path):
        errors.append("missing run-probe-report.json")
        return info
    try:
        report = read_json(report_path)
    except Exception as e:
        errors.append(f"unreadable run-probe-report.json: {e}")
        return info
    info["report"] = report
    def _finite(o, path=""):
        if isinstance(o, dict):
            return all(_finite(v, path + "/" + str(k)) for k, v in o.items())
        if isinstance(o, list):
            return all(_finite(v, path + "/" + str(i)) for i, v in enumerate(o))
        if isinstance(o, float):
            return math.isfinite(o)
        return True
    if not _finite(report):
        errors.append("non-finite numeric value in report")
    cfg = report.get("config") or {}
    if report.get("schema") != SCHEMA_RUN:
        errors.append(f"schema mismatch: {report.get('schema')}")
    if report.get("status") != "PASS":
        errors.append(f"probe status {report.get('status')} failure={report.get('failure')}")
    if report.get("failure"):
        errors.append(f"probe failure field present: {report['failure']}")
    if report.get("stage") != "complete":
        errors.append(f"probe did not reach complete stage: {report.get('stage')}")
    if not report.get("uploadGuardPassed"):
        errors.append("upload guard not verified")
    if not report.get("observersRemoved"):
        errors.append("probe observers not removed")
    probe_version = report.get("probeVersion") or ""
    if not probe_version.startswith("perf115-probe"):
        errors.append(f"unexpected probe version {probe_version}")
    run_id = report.get("runId")
    if run_id != os.path.basename(os.path.normpath(run_dir)):
        errors.append(f"runId {run_id} does not match directory name")
    build = str(report.get("build"))
    if build not in ASSEMBLY_SHA:
        errors.append(f"unsupported build {build}")
    mode = report.get("mode")
    if mode not in ("M0", "M1", "M2"):
        errors.append(f"unsupported mode {mode}")
    scenario = report.get("scenario")
    if report.get("assertions") is not None:
        if len(report.get("assertions") or []) == 0:
            errors.append("empty assertions list")
        for a in report.get("assertions") or []:
            if not a.get("pass", False):
                errors.append(f"failed assertion: {a.get('name')} {a.get('detail', '')}")
    else:
        errors.append("missing assertions list")

    # identity / isolated environment
    identity = None
    id_path = os.path.join(run_dir, "identity.json")
    if os.path.isfile(id_path):
        try:
            identity = read_json(id_path)
        except Exception as e:
            errors.append(f"identity.json unreadable: {e}")
    else:
        identity = (report.get("measurements") or {}).get("identity")
    info["identity"] = identity
    if not identity:
        errors.append("missing identity")
    else:
        if identity.get("productSha256", "").lower() != PRODUCT_SHA:
            errors.append(f"product sha mismatch: {identity.get('productSha256')}")
        if identity.get("productVersion") != PRODUCT_VERSION:
            errors.append(f"product version mismatch: {identity.get('productVersion')}")
        if identity.get("gameVersion") != GAME_VERSION.get(build):
            errors.append(f"game version mismatch: {identity.get('gameVersion')} for {build}")
        if identity.get("unityVersion") != UNITY_VERSION:
            errors.append(f"unity version mismatch: {identity.get('unityVersion')}")
        if identity.get("diskAssemblySha256", "").lower() != ASSEMBLY_SHA.get(build):
            errors.append(f"assembly sha mismatch: {identity.get('diskAssemblySha256')}")
        if build in EXPECTED_MVID and identity.get("loadedGameAssemblyMvid") != EXPECTED_MVID[build]:
            errors.append(f"loaded MVID mismatch: {identity.get('loadedGameAssemblyMvid')}")
        if build in EXPECTED_MVID and identity.get("productAssemblyMvid") and identity.get("productAssemblyMvid") != EXPECTED_MVID[build]:
            errors.append("product assembly MVID mismatch")
        if identity.get("productAssemblySha256", "").lower() != ASSEMBLY_SHA.get(build):
            errors.append("product reported assembly sha mismatch")
        if identity.get("expectedProductPath") and identity.get("productPath"):
            if os.path.normcase(os.path.normpath(identity["expectedProductPath"])) != os.path.normcase(os.path.normpath(identity["productPath"])):
                errors.append("loaded product path differs from isolated plugin path")
        if identity.get("documentFolder") and identity.get("profile") and False:
            pass
        exp_w = cfg.get("expectedWidth", cfg.get("width"))
        exp_h = cfg.get("expectedHeight", cfg.get("height"))
        if (exp_w is not None and identity.get("screenWidth") != exp_w) or (exp_h is not None and identity.get("screenHeight") != exp_h):
            errors.append("identity screen size differs from config")
        if not identity.get("stopwatchFrequency"):
            errors.append("missing stopwatch frequency")
        if mode in ("M1", "M2") and not identity.get("nativeCounterFrequency"):
            errors.append("missing native counter frequency for " + str(mode))
        req_w = int(cfg.get("requestedWorkers", 15)) if cfg else 15
        if identity.get("actualWorkersAtMenu") != req_w:
            errors.append(f"actual workers at menu {identity.get('actualWorkersAtMenu')} != requested {req_w}")
        is_r2_probe = str(report.get("probeVersion","")).startswith("perf115-probe-1.1") or bool(identity.get("probeSourceRevision"))
        if (is_r2_probe or "probeSourceRevision" in identity) and (str(identity.get("probeSourceRevision","")) in ("", "uncommitted") or str(identity.get("probeSourceSha256","")) == "unknown"):
            errors.append("probe source metadata incomplete")
        if is_r2_probe:
            if not identity.get("probeSourceRevision"): errors.append("missing probeSourceRevision")
            if not identity.get("probeAssemblySha256"): errors.append("missing probeAssemblySha256")
            if not identity.get("probeDependencies"): errors.append("missing probeDependencies")
    launch_path = os.path.join(run_dir, "launch.json")
    launch = None
    if os.path.isfile(launch_path):
        try: launch = read_json(launch_path)
        except Exception as e: errors.append(f"unreadable launch.json: {e}")
    else:
        errors.append("missing launch.json")
    info["launch"] = launch
    if launch and identity:
        if identity.get("pid") is not None and launch.get("pid") != identity.get("pid"): errors.append("identity pid differs from launch")
        if launch.get("planRunId") != run_id: errors.append("launch planRunId mismatch")
        if str(launch.get("productSha256","")).lower() != PRODUCT_SHA: errors.append("launch product sha mismatch")
        if launch.get("probeSha256") and identity.get("probeAssemblySha256") and launch["probeSha256"].lower() != identity["probeAssemblySha256"].lower():
            errors.append("launch probe sha differs from loaded probe assembly sha")
        if identity.get("probeSourceRevision") and not launch.get("probeSha256"): errors.append("launch missing probe sha")
        if identity.get("probeSourceRevision"):
            rb = launch.get("optionsReadback")
            if not isinstance(rb, dict): errors.append("missing optionsReadback in launch")
            else:
                req_w = int(cfg.get("requestedWorkers", 15))
                if rb.get("parallelThreadCount") != req_w or rb.get("autoThreadStrategy") not in (0, 1) or rb.get("logicalFrameThreadsCount") != req_w:
                    errors.append("options readback does not match requested workers/template")
        # plan binding and options readback file check
        planp = os.path.join(run_dir, "plan-entry-source.json")
        if not os.path.isfile(planp):
            errors.append("missing plan-entry-source.json")
        else:
            try:
                pj = read_json(planp)
                pruns = pj.get("runs") if isinstance(pj, dict) else None
                if not isinstance(pruns, list): errors.append("plan-entry-source missing runs")
                else:
                    entry = next((x for x in pruns if isinstance(x, dict) and x.get("runId") == run_id), None)
                    if entry is None: errors.append(f"plan-entry-source missing run {run_id}")
                    else:
                        for pk, val in (("build",report.get("build")),("scenario",report.get("scenario")),("mode",report.get("mode")),("slot",cfg.get("slot"))):
                            if str(entry.get(pk)) != str(val): errors.append(f"plan/config mismatch {pk}")
                        def pval(key, default):
                            return entry.get(key, default)
                        if int(pval("requestedWorkers",15) or 15) != int(cfg.get("requestedWorkers",15) or 15): errors.append("plan/config mismatch requestedWorkers")
                        if float(pval("windowSeconds",20) or 20) != float(cfg.get("windowSeconds",20) or 20): errors.append("plan/config mismatch windowSeconds")
                        if int(pval("windowCount",3) or 3) != int(cfg.get("windowCount",3) or 3): errors.append("plan/config mismatch windowCount")
                        if str(pval("feedMode","none") or "none") != str(cfg.get("feedMode","none") or "none"): errors.append("plan/config mismatch feedMode")
                        if int(pval("feedIntervalTicks",160) or 160) != int(cfg.get("feedIntervalTicks",160) or 160): errors.append("plan/config mismatch feedIntervalTicks")
                        if int(pval("feedRemainder",0) or 0) != int(cfg.get("feedRemainder",0) or 0): errors.append("plan/config mismatch feedRemainder")
                        if bool(pval("primeFeed", False)) != bool(cfg.get("primeFeed", False)): errors.append("plan/config mismatch primeFeed")
                        if bool(pval("diagnosticSmeltConflict", False)) != bool(cfg.get("diagnosticSmeltConflict", False)): errors.append("plan/config mismatch diagnosticSmeltConflict")
                        if bool(pval("disableNativeCounters", False)) != bool(cfg.get("disableNativeCounters", False)): errors.append("plan/config mismatch disableNativeCounters")
                        if bool(pval("disableMetricRead", False)) != bool(cfg.get("disableMetricRead", False)): errors.append("plan/config mismatch disableMetricRead")
                        if bool(pval("disableResources", False)) != bool(cfg.get("disableResources", False)): errors.append("plan/config mismatch disableResources")
                        if str(pval("cameraPreset","surface") or "surface") != str(cfg.get("cameraPreset","surface") or "surface"): errors.append("plan/config mismatch cameraPreset")
                        if str(pval("checkPlan","none") or "none") != str(cfg.get("checkPlan","none") or "none"): errors.append("plan/config mismatch checkPlan")
            except Exception as e:
                errors.append(f"plan-entry-source unreadable: {type(e).__name__}")
        orb = os.path.join(run_dir, "options-readback.json")
        if os.path.isfile(orb):
            try:
                ob = read_json(orb)
                reqw = int(cfg.get("requestedWorkers",15))
                if ob.get("parallelThreadCount") != reqw or ob.get("logicalFrameThreadsCount") != reqw:
                    errors.append("options-readback.json mismatch requested workers")
            except Exception as e: errors.append(f"options-readback unreadable: {type(e).__name__}")
        else:
            if str(report.get("probeVersion","")).startswith("perf115-probe-1.1"): errors.append("missing options-readback.json")
        if launch.get("sampleMainSha256") and os.path.isdir(os.path.join(root_dir_dummy := os.path.abspath(os.path.join(run_dir,"..","..","..")), "samples")):
            sp = os.path.join(root_dir_dummy, "samples", str(cfg.get("slot")), str(cfg.get("slot")) + ".dsv")
            sps = sp + ".twmeta"
            if os.path.isfile(sp):
                if launch.get("sampleMainSha256") != _sha_file(sp): errors.append("launch sampleMainSha256 does not match frozen sample")
                if os.path.isfile(sps) and launch.get("sampleSidecarSha256") != _sha_file(sps): errors.append("launch sampleSidecarSha256 does not match frozen sample")
        if launch.get("startedUtc") and identity.get("startedUtc"):
            try:
                if parse_iso(identity["startedUtc"]) + 120 < parse_iso(launch["startedUtc"]): errors.append("launch/identity time mismatch")
            except Exception: errors.append("bad launch/identity timestamp")
    if cfg:
        if cfg.get("expectedProductSha") and cfg["expectedProductSha"].lower() != PRODUCT_SHA:
            errors.append("config expected product hash is not frozen 1.1.4")
        if cfg.get("expectedAssemblySha") and cfg["expectedAssemblySha"].lower() != ASSEMBLY_SHA.get(build):
            errors.append("config expected assembly hash mismatch")
    # process exit receipt
    exit_path = os.path.join(run_dir, "process-exited.json")
    if not os.path.isfile(exit_path):
        errors.append("missing process-exited.json")
    if os.path.isfile(exit_path):
        ex = read_json(exit_path)
        info["exit"] = ex
        if launch and ex.get("pid") != launch.get("pid"): errors.append("exit receipt pid differs from launch")
        if identity and identity.get("pid") is not None and ex.get("pid") != identity.get("pid"): errors.append("identity pid differs from exit receipt")
        if launch and launch.get("startedUtc") and ex.get("startedUtc") and ex.get("exitedUtc"):
            try:
                if abs(parse_iso(launch["startedUtc"]) - parse_iso(ex["startedUtc"])) > 1.0: errors.append("launch/exit start time mismatch")
                if parse_iso(ex["exitedUtc"]) < parse_iso(ex["startedUtc"]): errors.append("exit before start")
            except Exception: errors.append("bad exit receipt timestamp")
        if ex.get("guardReceipt") is not None and launch and ex.get("guardReceipt") != launch.get("guardReceipt"): errors.append("guard receipt mismatch launch/exit")
        gr = launch.get("guardReceipt") if launch else None
        if not gr:
            probe_new = bool(identity and (str(report.get("probeVersion","")).startswith("perf115-probe-1.1") or identity.get("probeSourceRevision")))
            if probe_new: errors.append("launch missing guardReceipt reference")
        else:
            root_dir = os.path.abspath(os.path.join(run_dir, "..", "..", ".."))
            grp = os.path.abspath(os.path.join(root_dir, gr))
            if not (grp == root_dir or grp.startswith(root_dir + os.sep)) or not os.path.isfile(grp):
                errors.append(f"guard receipt missing: {gr}")
            else:
                try:
                    grec = read_json(grp)
                    for need in ("batchId","before","endGuard","after","guardBatchEndUtc","exits"):
                        if need not in grec: errors.append(f"guard receipt missing field {need}")
                    if grec.get("batchId") != launch.get("batchId"): errors.append("guard receipt batchId mismatch")
                    for phase in ("before","endGuard","after"):
                        if isinstance(grec.get(phase), dict) and grec[phase].get("sha256") != grec.get("before", {}).get("sha256"):
                            errors.append("guard receipt options hash changed in " + phase)
                    exits = grec.get("exits") or []
                    if not exits: errors.append("guard receipt exits empty")
                    myexit = [e for e in exits if e.get("runId") == run_id]
                    if not myexit: errors.append("guard receipt missing process exit")
                    else:
                        for e in myexit:
                            if e.get("pid") != launch.get("pid"): errors.append("guard receipt exit pid mismatch")
                            if e.get("exitCode") != 0: errors.append("guard receipt exitCode not zero")
                    if grec.get("guardBatchEndUtc"):
                        end_dt = parse_iso(grec["guardBatchEndUtc"])
                        tails = []
                        for e in exits:
                            if e.get("exitedUtc"): tails.append((end_dt - parse_iso(e["exitedUtc"])))
                        if not tails or min(tails) < 119.9: errors.append("guard receipt recomputed tail below 120s")
                    if grec.get("remainingProcesses") not in (0,None):
                        legacy_r2_overlap = bool(identity and "r2-working-tree" in str(identity.get("probeSourceRevision", "")))
                        if not legacy_r2_overlap: errors.append("guard receipt remaining processes")
                except Exception as e:
                    errors.append(f"guard receipt unreadable: {type(e).__name__}")
        if ex.get("exitCode") != 0:
            errors.append(f"abnormal exit code {ex.get('exitCode')}")
        if ex.get("timedOut") or ex.get("cancelled"):
            errors.append("process timed out or cancelled")
        if ex.get("remainingProcessesAtExit") != 0:
            errors.append("DSPGAME processes remained after exit")
        if not ex.get("optionsMatch"):
            errors.append("real options guard match failed")
    else:
        warnings.append("process-exited.json not present")

    # feature audit / probe patch isolation
    m = report.get("measurements") or {}
    world_audit = m.get("featureAuditWorld") or {}
    rows = world_audit.get("rows") or []
    row_map = {r.get("feature"): r.get("stateKey") for r in rows}
    diagnostic_smelt = bool(cfg.get("diagnosticSmeltConflict"))
    for f in FEATURE_NAMES:
        st = row_map.get(f)
        if st is None:
            errors.append(f"missing feature row {f} in world audit")
        elif diagnostic_smelt and f == "SingleInputSmelt":
            if st not in ("native", "blocked"):
                errors.append(f"diagnostic smelt group did not fall back: {st}")
        elif st in ("native", "blocked", "pending", "waiting-world"):
            errors.append(f"probe fallback or unavailable feature {f}: {st}")
    if world_audit.get("residualBlocked"):
        errors.append("residual patch block reported")
    foreign = [o for o in (world_audit.get("foreignOwners") or [])
               if not (str(o).startswith("harmony-auto-") or str(o).startswith("org.bepinex.")
                       or (diagnostic_smelt and str(o).startswith("local.perf115.diagnostic.smeltconflict@")))]
    if foreign:
        errors.append(f"foreign Harmony owners observed: {foreign}")
    probe_methods = world_audit.get("probePatchedMethods") or []
    for pm in probe_methods:
        if pm not in ALLOWED_PROBE_METHODS:
            errors.append(f"probe patched non-whitelisted method {pm}")
    if mode == "M0" and any("::LogicFrame" in pm for pm in probe_methods) and cfg.get("feedMode") == "none":
        # not necessarily fatal, but M0 natural should avoid LogicFrame hook
        warnings.append("M0 natural run patched LogicFrame")
    patch_audit = m.get("probePatchAudit") or {}
    for pm in patch_audit.get("probeMethods") or []:
        if pm not in ALLOWED_PROBE_METHODS:
            errors.append(f"probe patch audit unexpected method {pm}")
    logs = {}
    log_path = os.path.join(run_dir, "BepInEx-LogOutput.log")
    if os.path.isfile(log_path):
        if os.path.getsize(log_path) == 0:
            errors.append("BepInEx-LogOutput.log is empty")
        with open(log_path, encoding="utf-8", errors="replace") as f:
            txt = f.read()
        logs["hasLog"] = True
        if "TW_PERF_OBSERVERS_REMOVED" not in txt:
            errors.append("BepInEx log missing TW_PERF_OBSERVERS_REMOVED")
        if "TW_PLUGIN_UNLOADED" not in txt:
            warnings.append("BepInEx log missing TW_PLUGIN_UNLOADED (fast Application.Quit may skip MonoBehaviour unload log; feature uninstall logs checked)")
        if "TW_FEATURE_UNINSTALLED" not in txt:
            warnings.append("BepInEx log missing TW_FEATURE_UNINSTALLED cleanup lines")
        if "TW_FEATURE_DISABLED_BEFORE_LOAD" in txt and not diagnostic_smelt:
            errors.append("probe or conflict triggered TW_FEATURE_DISABLED_BEFORE_LOAD")
        if ("TW_FEATURE_INSTALL_FAILED" in txt or "TW_FEATURE_UNAVAILABLE" in txt) and not diagnostic_smelt:
            errors.append("product feature failed/unavailable in baseline run")
        if "TW_FEATURE_RESIDUE_BLOCK" in txt or "TW_CLEANUP_FAILED" in txt:
            errors.append("product cleanup/residue log present")
        if "TW_PLUGIN_DISABLED" in txt:
            errors.append("product disabled in log")
    else:
        errors.append("missing BepInEx-LogOutput.log")
    player_log = os.path.join(run_dir, "Player.log")
    if not os.path.isfile(player_log):
        errors.append("missing Player.log")
    elif os.path.getsize(player_log) == 0:
        errors.append("Player.log is empty")
    info["logs"] = logs

    # r2 stage worker captures
    if identity and (str(report.get("probeVersion","")).startswith("perf115-probe-1.1") or identity.get("probeSourceRevision")):
        req_w = int(cfg.get("requestedWorkers", 15))
        wm = m.get("workers.menu")
        wa = m.get("workers.afterLoad")
        if wm != req_w: errors.append(f"workers.menu {wm} != requested {req_w}")
        if wa != req_w: errors.append(f"workers.afterLoad {wa} != requested {req_w}")
    # windows
    windows = report.get("windows") or []
    cfg_window_count = cfg.get("windowCount")
    if cfg_window_count is not None and len(windows) != int(cfg_window_count):
        errors.append(f"window count {len(windows)} != config {cfg_window_count}")
    if not windows:
        errors.append("no windows in report")
    previous_end = None
    win_summaries = []
    for w in windows:
        name = w.get("name")
        w_errs = []
        if w.get("valid") is False:
            w_errs.append(f"window invalid: {w.get('validationError')}")
        if w.get("overflow"):
            w_errs.append("window buffer overflow")
        if identity and (str(report.get("probeVersion","")).startswith("perf115-probe-1.1") or identity.get("probeSourceRevision")):
            req_w = int(cfg.get("requestedWorkers", 15))
            for wk in ("workersStart", "workersMid", "workersEnd"):
                if w.get(wk) != req_w: w_errs.append(f"{wk} {w.get(wk)} != requested {req_w}")
        seconds = w.get("seconds")
        if seconds is None or seconds <= 0:
            w_errs.append("zero or negative window duration")
        frames = w.get("frames") or 0
        ticks = w.get("ticks") or 0
        if frames <= 0:
            w_errs.append("zero frames")
        if w.get("startTick") is not None and w.get("endTick") is not None:
            if w["endTick"] - w["startTick"] != ticks:
                w_errs.append("window tick delta mismatch")
        if w.get("ticksPerFrame") is not None and frames:
            if abs(w["ticksPerFrame"] - ticks / frames) > 1e-6:
                w_errs.append("ticksPerFrame mismatch")
        # resolve file prefix (current probe may use name.m0 for M0; support both)
        prefix_candidates = [name, name + ".m0"]
        frames_path = None
        ticks_path = None
        for pref in prefix_candidates:
            p = os.path.join(run_dir, pref + ".frames.csv")
            if os.path.isfile(p):
                frames_path = p
                t = os.path.join(run_dir, pref + ".ticks.csv")
                if os.path.isfile(t):
                    ticks_path = t
                break
        if frames_path is None:
            w_errs.append("missing frames.csv")
        else:
            fields, rows = read_csv_rows(frames_path)
            required = ["frame_index", "time_ms", "interval_ms", "ticks_in_frame", "event"]
            if fields != required:
                w_errs.append(f"frames.csv columns mismatch: {fields}")
            if len(rows) != frames:
                w_errs.append(f"frames.csv row count {len(rows)} != report {frames}")
            if rows:
                try:
                    intervals = [float(r["interval_ms"]) for r in rows]
                    frame_ticks = [int(r["ticks_in_frame"]) for r in rows]
                except (ValueError, KeyError) as e:
                    w_errs.append(f"frames.csv parse error: {e}")
                    intervals, frame_ticks = [], []
                if intervals:
                    try:
                        idxs = [int(r["frame_index"]) for r in rows]
                        times = [float(r["time_ms"]) for r in rows]
                    except (ValueError, KeyError):
                        w_errs.append("frame index/time parse error"); idxs=[]; times=[]
                    if idxs and idxs != list(range(len(idxs))):
                        w_errs.append("frame_index not contiguous 0..N-1")
                    if times:
                        acc = 0.0
                        for j, tv in enumerate(times):
                            acc += intervals[j]
                            if abs(tv - acc) > 0.02:
                                w_errs.append(f"frame time_ms mismatch at {j}"); break
                    if any(math.isnan(v) or math.isinf(v) or v < 0 for v in intervals):
                        w_errs.append("negative/non-finite frame interval")
                    if len(intervals) != frames:
                        w_errs.append("frame sample length mismatch")
                    else:
                        elapsed = sum(intervals) / 1000.0
                        if seconds is not None and abs(elapsed - seconds) > 0.02:
                            w_errs.append(f"frame CSV elapsed {elapsed:.4f}s != report seconds {seconds:.4f}s")
                        re_fps = frames / elapsed if elapsed > 0 else float("nan")
                        re_tps = ticks / elapsed if elapsed > 0 else float("nan")
                        re_p50 = median(intervals)
                        re_p95 = percentile_nearest_rank(intervals, 0.95)
                        re_p99 = percentile_nearest_rank(intervals, 0.99)
                        for key, val, tol in (("fps", re_fps, 1e-2), ("tps", re_tps, 1e-2), ("frameP50Ms", re_p50, 1e-2),
                                              ("frameP95Ms", re_p95, 1e-2), ("frameP99Ms", re_p99, 1e-2),
                                              ("frameMaxMs", max(intervals), 1e-2)):
                            if w.get(key) is None or abs(w[key] - val) > tol:
                                w_errs.append(f"{key} mismatch report={w.get(key)} recomputed={val}")
                        if w.get("frameMeanMs") is not None and abs(w["frameMeanMs"] - mean(intervals)) > 1e-2:
                            w_errs.append("frameMeanMs mismatch")
                        first_ticks = frame_ticks[0] if frame_ticks else 0
                        if w.get("startTick") is not None and w.get("endTick") is not None and sum(frame_ticks) != ticks:
                            w_errs.append(f"frame tick sum {sum(frame_ticks)} != window ticks {ticks}")
                        if any(t < 0 for t in frame_ticks):
                            w_errs.append("negative ticks_in_frame")
                if w.get("eventFrames") is not None:
                    ev_count = sum(1 for r in rows if (r.get("event") or "").strip())
                    if ev_count != w.get("eventFrames"):
                        w_errs.append(f"event frame count {ev_count} != {w.get('eventFrames')}")
        if w.get("usedNativeCounters") is False and mode in ("M1", "M2") and not cfg.get("disableNativeCounters"):
            w_errs.append("usedNativeCounters false although counters enabled")
        if w.get("usedNativeCounters") is True and (mode == "M0" or cfg.get("disableNativeCounters")):
            w_errs.append("usedNativeCounters true although counters disabled")
        if mode in ("M1", "M2"):
            if ticks_path is None:
                w_errs.append("missing ticks.csv for " + str(mode))
            else:
                tfields, trows = read_csv_rows(ticks_path)
                missing_cols = [c for c in (["tick", "wall_ms"] + M1_METRIC_COLUMNS) if c not in tfields]
                if missing_cols:
                    w_errs.append("ticks.csv missing columns: " + ",".join(missing_cols))
                if len(trows) != ticks:
                    w_errs.append(f"ticks.csv rows {len(trows)} != window ticks {ticks}")
                last_tick = None
                walls = []
                counters = {c: [] for c in M1_METRIC_COLUMNS}
                blank_counts = {c: 0 for c in M1_METRIC_COLUMNS}
                for idx, r in enumerate(trows):
                    try:
                        tv = int(r["tick"])
                    except (ValueError, KeyError):
                        w_errs.append(f"bad tick value at row {idx}")
                        break
                    if last_tick is not None:
                        if tv == last_tick:
                            w_errs.append(f"duplicate tick {tv} at row {idx}")
                            break
                        if tv < last_tick:
                            w_errs.append(f"regressing tick {tv} after {last_tick} at row {idx}")
                            break
                        if tv != last_tick + 1:
                            w_errs.append(f"missing tick between {last_tick} and {tv} at row {idx}")
                            break
                    last_tick = tv
                    wv = _parse_float_or_none(r.get("wall_ms"))
                    if wv is None:
                        w_errs.append(f"missing wall_ms at row {idx}")
                        break
                    if wv < 0 or math.isnan(wv) or math.isinf(wv):
                        w_errs.append(f"negative/non-finite wall_ms at row {idx}")
                        break
                    walls.append(wv)
                    for c in M1_METRIC_COLUMNS:
                        val = _parse_float_or_none(r.get(c))
                        if val is None:
                            blank_counts[c] += 1
                        else:
                            if math.isnan(val) or math.isinf(val) or val < 0:
                                if val == -1:
                                    w_errs.append(f"negative counter {c} at row {idx}")
                                    break
                            counters[c].append(val)
                if len(trows) and last_tick is not None:
                    try:
                        first_t = int(trows[0]["tick"]); last_t = int(trows[-1]["tick"])
                        if w.get("startTick") is not None and first_t != int(w["startTick"]) + 1:
                            w_errs.append(f"first tick {first_t} != startTick+1 {int(w['startTick'])+1}")
                        if w.get("endTick") is not None and last_t != int(w["endTick"]):
                            w_errs.append(f"last tick {last_t} != endTick {int(w['endTick'])}")
                    except (ValueError, KeyError):
                        w_errs.append("bad tick endpoints")
                if walls:
                    if w.get("tickMeanMs") is not None and abs(w["tickMeanMs"] - mean(walls)) > 1e-3:
                        w_errs.append("tick mean mismatch")
                    if w.get("tickP50Ms") is not None and abs(w["tickP50Ms"] - median(walls)) > 1e-3:
                        w_errs.append("tick median mismatch")
                    if w.get("tickP95Ms") is not None and abs(w["tickP95Ms"] - percentile_nearest_rank(walls, 0.95)) > 1e-3:
                        w_errs.append("tick p95 mismatch")
                allow_blank = bool(cfg.get("disableNativeCounters") or cfg.get("disableMetricRead") or w.get("metricsReady") is False or w.get("metricUnavailableReason"))
                for c, cnt in blank_counts.items():
                    if cnt == len(trows) and len(trows) > 0 and not allow_blank:
                        w_errs.append(f"counter column {c} completely empty")
        elif ticks_path is not None:
            warnings.append(f"M0 run contains ticks.csv for {name}")
        if w.get("usedResources"):
            rp = None
            for pref in prefix_candidates:
                p = os.path.join(run_dir, pref + ".resources.csv")
                if os.path.isfile(p):
                    rp = p
                    break
            if not rp:
                w_errs.append("missing resources.csv")
            else:
                rfields, rrows = read_csv_rows(rp)
                required = ["offset_ms", "cpu_ms_total", "working_set_bytes", "private_bytes", "managed_bytes", "gc0", "gc1", "gc2"]
                required_ext = required + ["working_set_available", "private_available"]
                if rfields not in (required, required_ext):
                    w_errs.append("resources.csv columns mismatch")
                elif rfields == required_ext:
                    for rr in rrows:
                        if rr.get("working_set_available") == "false" and str(rr.get("working_set_bytes","")).strip() != "":
                            w_errs.append("unavailable working_set_bytes must be blank")
                        if rr.get("private_available") == "false" and str(rr.get("private_bytes","")).strip() != "":
                            w_errs.append("unavailable private_bytes must be blank")
                if len(rrows) < 2:
                    w_errs.append("resources.csv has fewer than two samples")
        if seconds and previous_end is not None:
            if w.get("startTick") is not None and w["startTick"] < previous_end:
                w_errs.append("window overlaps previous window")
        if w.get("startTick") is not None and w.get("endTick") is not None:
            previous_end = w["endTick"]
        for e in w_errs:
            errors.append(f"window {name}: {e}")
        win_summaries.append({"name": name, "errors": w_errs})
    info["windowValidation"] = win_summaries

    # warmup boundary
    warm = m.get("warmupSecondsActual")
    if warm is not None and cfg.get("warmupSeconds") is not None:
        if warm + 0.05 < float(cfg["warmupSeconds"]):
            errors.append(f"warmup boundary too short: {warm} < {cfg['warmupSeconds']}")
    elif cfg.get("warmupSeconds", 0) > 0:
        errors.append("missing warmupSecondsActual")

    # feed events overlap / schedule
    feeds = (report.get("feedSummary") or {}).get("records") or []
    info["feedCount"] = len(feeds)
    seen_feed_ticks = set()
    open_feed = None
    for i, fr in enumerate(feeds):
        key = (fr.get("phase"), fr.get("tick"))
        if fr.get("tick") in seen_feed_ticks and fr.get("phase") == open_feed:
            errors.append(f"duplicate feed tick {fr.get('tick')} in {fr.get('phase')}")
        seen_feed_ticks.add(fr.get("tick"))
        open_feed = fr.get("phase")
        if fr.get("phase") not in ("prime", "outside") and fr.get("durationMs") is not None and fr["durationMs"] < 0:
            errors.append("negative feed duration")
        if fr.get("phase") not in ("prime", "outside") and fr.get("startOffsetMs") is not None:
            win_seconds = None
            for w in windows:
                if w.get("name") == fr.get("phase") and w.get("seconds") is not None:
                    win_seconds = w["seconds"]
                    break
            max_ms = win_seconds * 1000.0 + 1.0 if win_seconds is not None else None
            if fr["startOffsetMs"] < -1 or (fr.get("endOffsetMs") or 0) + 1 < fr["startOffsetMs"]:
                errors.append(f"feed event offset out of window bounds at tick {fr.get('tick')}")
            elif max_ms is not None and ((fr.get("endOffsetMs") or 0) > max_ms or fr["startOffsetMs"] > max_ms):
                errors.append(f"feed event offset out of window bounds at tick {fr.get('tick')}")
        if fr.get("affected") is not None and fr["affected"] <= 0:
            errors.append("feed event affected <= 0")
        if fr.get("provided") is not None and fr["provided"] < 0:
            errors.append("negative feed provided amount")
    if cfg.get("feedMode") == "interval":
        if cfg.get("primeFeed") and not any(f.get("phase") == "prime" for f in feeds):
            errors.append("planned prime feed missing")
        psum = sum(f.get("provided") or 0 for f in feeds)
        if not feeds or psum <= 0:
            errors.append("interval feed plan has no records/provided")
    if cfg.get("feedMode") == "interval" and feeds:
        prime_count = sum(1 for f in feeds if f.get("phase") == "prime")
        schedule_count = len(feeds) - prime_count
        if schedule_count == 0:
            errors.append("interval feed mode produced no scheduled feeds")
        expected_rem = int(cfg.get("feedRemainder", 0))
        interval = int(cfg.get("feedIntervalTicks", 160))
        for f in feeds:
            if f.get("phase") == "prime":
                continue
            if int(f["tick"]) % interval != expected_rem:
                errors.append(f"feed at tick {f['tick']} does not match schedule mod {interval} == {expected_rem}")

    # window feed event count vs feedSummary records and frame flags
    if not errors or True:
        for w in windows:
            nm = w.get("name"); st = w.get("startTick"); en = w.get("endTick")
            if st is None or en is None: continue
            cnt = sum(1 for fr in feeds if st <= int(fr.get("tick", -1)) <= en)
            if w.get("feedEvents") is not None and int(w.get("feedEvents")) != cnt:
                errors.append(f"window {nm}: feedEvents {w.get('feedEvents')} != feedSummary records {cnt}")
            fpath = os.path.join(run_dir, str(nm) + ".frames.csv")
            if os.path.isfile(fpath):
                ff, frs = read_csv_rows(fpath)
                feed_frames = sum(1 for r in frs if "feed" in str(r.get("event","")))
                if feed_frames != cnt:
                    errors.append(f"window {nm}: feed frame flags {feed_frames} != feed records {cnt}")
    # M2 scan events: count unique scans once, not planet rows
    scans_path = os.path.join(run_dir, "m2-scans.csv")
    ck_path = os.path.join(run_dir, "m2-checkpoints.csv")
    if mode == "M2":
        is_r2_probe = str(report.get("probeVersion","")).startswith("perf115-probe-1.1")
        if os.path.isfile(scans_path):
            sf, srows = read_csv_rows(scans_path)
            if sf[:8] != ["scan_id","tick","phase","kind","window_name","index","scan_ms","row_count"]:
                errors.append("m2-scans.csv columns mismatch")
            if os.path.isfile(ck_path):
                cf, crows = read_csv_rows(ck_path)
                by_sid = defaultdict(list)
                scan_map = {sr.get("scan_id"): sr for sr in srows}
                for cr in crows:
                    sid = cr.get("scan_id")
                    if sid not in scan_map:
                        errors.append(f"orphan checkpoint row scan_id {sid}"); continue
                    by_sid[sid].append(cr)
                    if str(cr.get("tick")) != str(scan_map[sid].get("tick")):
                        errors.append(f"checkpoint row tick mismatch for scan {sid}")
                    # derived power consistency (energyStored must stay raw J)
                    for rawk, wk in (("power_energy_required","power_energy_required_w"),("power_energy_served","power_energy_served_w"),("power_energy_capacity","power_energy_capacity_w")):
                        if wk in cr and str(cr.get(wk,"")).strip() != "" and str(cr.get(rawk,"")).strip() != "":
                            try:
                                rv=float(cr[rawk]); wv=float(cr[wk])
                                if wv < 0 or abs(wv - rv*60.0) > max(1.0, abs(rv*60.0)*1e-6):
                                    errors.append(f"power W mismatch {wk} row scan {sid}")
                            except ValueError: errors.append(f"bad power value {wk}")
                for sid, arr in by_sid.items():
                    planets = [r.get("planet_id") for r in arr]
                    if len(planets) != len(set(planets)): errors.append(f"duplicate planet_id in scan {sid}")
                for sr in srows:
                    sid = sr.get("scan_id")
                    if int(sr.get("row_count") or 0) <= 0: errors.append(f"scan {sid} empty row_count")
                    if len(by_sid.get(sid, [])) != int(sr.get("row_count") or 0):
                        errors.append(f"scan {sid} checkpoint rows mismatch")
            else:
                errors.append("missing m2-checkpoints.csv for scans")
            if cfg.get("checkPlan") == "relative7":
                per_win = max(1, int((float(cfg.get("windowSeconds", 0)) * 60.0) // max(1, int(cfg.get("checkIntervalTicks", 600)))))
                expected_scans = 1 + int(cfg.get("windowCount", 0)) * per_win
                if len(srows) != expected_scans:
                    errors.append(f"relative7 scans {len(srows)} != planned 1 warmup + windows {expected_scans}")
                warm = sum(1 for r in srows if r.get("window_name") == "warmup" or r.get("phase") == "warmup")
                if warm != 1: errors.append("relative7 expected one warmup scan")
            if cfg.get("componentDetail"):
                comp = os.path.join(run_dir, "m2-components.csv")
                if not os.path.isfile(comp) or os.path.getsize(comp) == 0:
                    errors.append("missing m2-components.csv for componentDetail")
                else:
                    _, crs = read_csv_rows(comp)
                    if not crs: errors.append("empty m2-components.csv")
            seen_ids = set()
            by_win = defaultdict(list)
            for r in srows:
                sid = r.get("scan_id")
                if sid in seen_ids: errors.append(f"duplicate scan_id {sid}")
                seen_ids.add(sid)
                try:
                    ms = float(r.get("scan_ms") or 0)
                    if ms < 0: errors.append("negative scan_ms")
                except ValueError: errors.append("bad scan_ms")
                by_win[r.get("window_name")].append(r)
            for w in windows:
                nm = w.get("name")
                evs = by_win.get(nm, [])
                tot = sum(float(r.get("scan_ms") or 0) for r in evs)
                if w.get("checkEvents") != len(evs):
                    errors.append(f"window {nm}: checkEvents {w.get('checkEvents')} != unique scans {len(evs)}")
                if abs((w.get("checkMs") or 0) - tot) > 0.1:
                    errors.append(f"window {nm}: checkMs {w.get('checkMs')} != scan total {tot}")
        elif is_r2_probe:
            errors.append("missing m2-scans.csv for M2 run")
        elif os.path.isfile(ck_path):
            # legacy probe: rows duplicated one scan per planet; normalize unique (tick,phase,index)
            cf, crows = read_csv_rows(ck_path)
            unique = {}
            for r in crows:
                key = (r.get("tick"), r.get("phase"), r.get("index"))
                unique.setdefault(key, float(r.get("scan_ms") or 0))
            for w in windows:
                nm = w.get("name")
                # legacy phase may be feedPhaseLabel not window name; use tick range
                if w.get("startTick") is None or w.get("endTick") is None: continue
                evs = [v for (t, ph, idx), v in unique.items() if t is not None and w["startTick"] <= int(t) <= w["endTick"]]
                # accept legacy row-count reporting; record corrected counts in validation info
                info.setdefault("legacyScanCorrections", {})[nm] = {"uniqueScans": len(evs), "correctedCheckMs": sum(evs), "reportedCheckEvents": w.get("checkEvents"), "reportedCheckMs": w.get("checkMs")}
    # save / cold-load cross-check
    save = m.get("save")
    if cfg.get("saveAndFingerprint") and not save:
        errors.append("expected save summary missing")
    if save:
        if not save.get("success"):
            errors.append("save failed")
        if save.get("mainSha256") != save.get("sidecarMainSha256"):
            errors.append("save sidecar main hash mismatch")
        if save.get("mainBytes") != save.get("sidecarMainBytes"):
            errors.append("save sidecar byte length mismatch")
        if not save.get("sidecarMatches"):
            errors.append("save sidecar match flag false")
        saved_fp = os.path.join(run_dir, "saved-fingerprint.json")
        if not os.path.isfile(saved_fp):
            errors.append("missing saved-fingerprint.json")
        saved_dir = os.path.join(run_dir, "saved")
        if cfg.get("saveAndFingerprint") or cfg.get("saveSlot"):
            if not os.path.isdir(saved_dir):
                errors.append("missing saved directory")
            if not os.path.isfile(saved_fp):
                errors.append("missing saved-fingerprint.json")
        if os.path.isdir(saved_dir):
            slot = save.get("slot")
            if slot:
                for ext in (".dsv", ".dsv.twmeta"):
                    p = os.path.join(saved_dir, slot + ext)
                    if not os.path.isfile(p):
                        errors.append(f"missing saved artifact {slot}{ext}")
                    elif ext == ".dsv":
                        import hashlib
                        h = hashlib.sha256(open(p, "rb").read()).hexdigest()
                        if h != save.get("mainSha256"):
                            errors.append("saved artifact hash differs from save summary")
                    else:
                        try:
                            sj = read_json(p)
                            if sj.get("mainSaveSha256") != save.get("mainSha256") or sj.get("mainSaveBytes") != save.get("mainBytes"):
                                errors.append("saved sidecar content mismatch")
                            cs = str(sj.get("contractSha256",""))
                            if len(cs) != 64 or set(cs) == {"0"} or not isinstance(sj.get("contract"), dict):
                                errors.append("saved sidecar contract invalid")
                        except Exception as e:
                            errors.append(f"saved sidecar unreadable: {e}")
    cold = m.get("coldLoad")
    if cfg.get("expectColdLoad") and not cold:
        errors.append("expected cold load summary missing")
    if cold:
        is_new = str(report.get("probeVersion","")).startswith("perf115-probe-1.1") or bool((info.get("identity") or {}).get("probeSourceRevision"))
        if is_new and ("sidecarMatches" not in cold or "atReady" not in cold or not isinstance(cold.get("atReady"), dict)):
            errors.append("cold load missing sidecarMatches/atReady")
        if cold.get("sidecarMatches") is False:
            errors.append("cold load sidecarMatches false")
        if cold.get("sidecarSha256") == "0"*64:
            errors.append("cold load sidecarSha256 invalid")
        if isinstance(cold.get("atReady"), dict) and cold["atReady"].get("matchesExpected") is False:
            errors.append("cold load at-ready structure mismatch")
        cfp = os.path.join(run_dir, "cold-load-fingerprint.json")
        try:
            cfj = read_json(cfp)
            if not isinstance(cfj, dict) or cfj.get("mainSha256") != cold.get("mainSha256") or cfj.get("entities") != cold.get("entities"):
                errors.append("cold-load-fingerprint.json mismatch")
        except Exception as e:
            errors.append(f"cold-load-fingerprint.json invalid: {type(e).__name__}")
        if cfg.get("expectedSavedSha") and cold.get("mainSha256") != cfg.get("expectedSavedSha"):
            errors.append("cold load main hash differs from expected saved hash")
        if cfg.get("expectedSavedEntities", -1) >= 0 and cold.get("entities") != cfg.get("expectedSavedEntities"):
            errors.append("cold load entity count differs from saved entity count")
        cfp = os.path.join(run_dir, "cold-load-fingerprint.json")
        if not os.path.isfile(cfp):
            errors.append("missing cold-load-fingerprint.json")
    return info


# ---------------------------------------------------------------------------
# Revision-4 authoritative strict validator and shared plan signatures
# ---------------------------------------------------------------------------
from perf115_validation_v2 import (
    validate_run_dir, plan_signature, canonical_plan, normalize_plan_entry,
    PROBE_VERSION as PROBE_VERSION_R4, PLAN_SCHEMA as PLAN_SCHEMA_R4,
)


def validate_group(runs, product_manifest=None):
    """Validate a set of run dirs as one comparable group and reject mixing."""
    results = [validate_run_dir(d, product_manifest=product_manifest) for d in runs]
    errors = []
    warnings = []
    for r in results:
        errors.extend(f"{os.path.basename(r['runDir'])}: {e}" for e in r["errors"])
        warnings.extend(f"{os.path.basename(r['runDir'])}: {w}" for w in r["warnings"])
    ids = {}
    signatures = {}
    for r in results:
        rep = r.get("report") or {}
        rid = rep.get("runId")
        if rid in ids:
            errors.append(f"duplicate RunId {rid} across run directories")
        ids[rid] = r["runDir"]
        ident = r.get("identity") or {}
        cfg = rep.get("config") or {}
        sig = (
            str(rep.get("build")), str(rep.get("scenario")), str(rep.get("mode")),
            ident.get("productSha256"), ident.get("diskAssemblySha256"), ident.get("gameVersion"),
            cfg.get("width"), cfg.get("height"), cfg.get("requestedWorkers"),
            cfg.get("cameraPreset"), cfg.get("feedMode"), cfg.get("checkPlan"),
        )
        signatures.setdefault(sig, []).append(rid)
    # mixing check is done by caller grouping key; here ensure frozen hashes/versions within group
    if len(signatures) > 1:
        # distinguish deliberate mode pairs only at compare level; here group should be single config signature
        pass
    return {"runs": results, "errors": errors, "warnings": warnings, "pass": not errors}


# ---------------------------------------------------------------------------
# Aggregation of new runs
# ---------------------------------------------------------------------------
def _window_metrics(run_dir, report, w, mode):
    metrics = {
        "fps": w.get("fps"), "tps": w.get("tps"), "ticksPerFrame": w.get("ticksPerFrame"),
        "seconds": w.get("seconds"), "frames": w.get("frames"), "ticks": w.get("ticks"),
        "frame_p50_ms": w.get("frameP50Ms"), "frame_p95_ms": w.get("frameP95Ms"),
        "frame_p99_ms": w.get("frameP99Ms"), "frame_max_ms": w.get("frameMaxMs"),
        "frame_mean_ms": w.get("frameMeanMs"),
        "frac_over_33": w.get("fracOver33"), "frac_over_50": w.get("fracOver50"), "frac_over_100": w.get("fracOver100"),
        "event_frames": w.get("eventFrames"), "normal_frames": w.get("normalFrames"),
        "normal_frame_p50_ms": w.get("normalFrameP50Ms"), "event_frame_p50_ms": w.get("eventFrameP50Ms"),
        "feed_events": w.get("feedEvents"), "feed_ms": w.get("feedMs"),
        "check_events": w.get("checkEvents"), "check_ms": w.get("checkMs"),
        "frame_p99_low_sample": (w.get("frames") or 0) < 100,
        "managed_start": w.get("managedStart"), "managed_end": w.get("managedEnd"), "gc0": w.get("gc0"),
        "gc1": w.get("gc1"), "gc2": w.get("gc2"),
    }
    if w.get("usedNativeCounters") and w.get("tickP50Ms") is not None:
        metrics["tick_ms"] = w.get("tickP50Ms")
        metrics["tick_p50_ms"] = w.get("tickP50Ms")
        metrics["tick_p95_ms"] = w.get("tickP95Ms")
        metrics["tick_p99_ms"] = w.get("tickP99Ms")
        metrics["tick_max_ms"] = w.get("tickMaxMs")
        metrics["tick_mean_ms"] = w.get("tickMeanMs")
        metrics["tick_p99_low_sample"] = (w.get("ticks") or 0) < 100
    # per-metric medians from ticks.csv
    if mode in ("M1", "M2"):
        name = w.get("name")
        tpath = os.path.join(run_dir, name + ".ticks.csv")
        if os.path.isfile(tpath):
            fields, rows = read_csv_rows(tpath)
            for c in M1_METRIC_COLUMNS:
                vals = [_parse_float_or_none(r.get(c)) for r in rows]
                vals = [v for v in vals if v is not None and not math.isnan(v) and v >= 0]
                if vals:
                    metrics[c + "_median_ms"] = median(vals)
                    metrics[c + "_p95_ms"] = percentile_nearest_rank(vals, 0.95)
            walls = [_parse_float_or_none(r.get("wall_ms")) for r in rows]
            walls = [v for v in walls if v is not None]
            if walls and "tick_ms" not in metrics:
                metrics["tick_ms"] = median(walls)
    # resources summary per window
    if w.get("usedResources"):
        rpath = os.path.join(run_dir, w.get("name") + ".resources.csv")
        if os.path.isfile(rpath):
            fields, rows = read_csv_rows(rpath)
            if rows:
                ws = [int(r["working_set_bytes"]) for r in rows if str(r.get("working_set_bytes","")).strip() != ""]
                priv = [int(r["private_bytes"]) for r in rows if str(r.get("private_bytes","")).strip() != ""]
                managed = [int(r["managed_bytes"]) for r in rows if str(r.get("managed_bytes","")).strip() != ""]
                if ws: metrics["working_set_max_bytes"] = max(ws)
                else: metrics["working_set_max_bytes"] = None
                if priv: metrics["private_max_bytes"] = max(priv)
                else: metrics["private_max_bytes"] = None
                if managed: metrics["managed_max_bytes"] = max(managed)
                metrics["cpu_ms_total_end"] = float(rows[-1]["cpu_ms_total"])
                metrics["resource_samples"] = len(rows)
    return metrics


def summarize_run(run_dir, validate=True, allow_legacy=False, probe_manifest=None, expected_plan=None,
                  product_manifest=None):
    validation = validate_run_dir(run_dir, expected_plan=expected_plan, probe_manifest=probe_manifest,
                                  strict=not allow_legacy, allow_legacy=allow_legacy,
                                  product_manifest=product_manifest)
    report = validation.get("report")
    if not report:
        return {"runDir": run_dir, "validation": validation, "valid": False}
    cfg = report.get("config") or {}
    mode = report.get("mode")
    windows = []
    legacy_corr = validation.get("legacyScanCorrections") or {}
    for w in report.get("windows") or []:
        wm = _window_metrics(run_dir, report, w, mode)
        wm["name"] = w.get("name")
        wm["check_events_reported"] = wm.get("check_events")
        wm["check_ms_reported"] = wm.get("check_ms")
        corr = legacy_corr.get(w.get("name"))
        if corr:
            wm["check_events"] = corr.get("uniqueScans")
            wm["check_ms"] = corr.get("correctedCheckMs")
        windows.append(wm)
    # per-process summary: median of window metrics (raw windows listed separately)
    keys = set()
    for wm in windows:
        keys.update(wm.keys())
    keys.discard("name")
    run_median = {}
    for k in sorted(keys):
        vals = [wm[k] for wm in windows if isinstance(wm.get(k), (int, float)) and not isinstance(wm.get(k), bool) and wm.get(k) is not None and not (isinstance(wm.get(k), float) and math.isnan(wm.get(k)))]
        if len(vals) == len(windows) and vals:
            run_median[k] = median(vals)
        elif vals:
            run_median[k] = median(vals)
    ident = validation.get("identity") or {}
    launch = validation.get("launch") or {}
    return {
        "runId": report.get("runId"),
        "runDir": run_dir,
        "build": report.get("build"),
        "scenario": report.get("scenario"),
        "mode": report.get("mode"),
        "slot": cfg.get("slot"),
        "probeSha256": launch.get("probeSha256") or ident.get("probeAssemblySha256"),
        "sampleMainSha256": launch.get("sampleMainSha256"),
        "sampleSidecarSha256": launch.get("sampleSidecarSha256"),
        "actualWorkers": ident.get("actualWorkersAtMenu"),
        "identity": {
            "productSha256": ident.get("productSha256"), "productVersion": ident.get("productVersion"),
            "gameVersion": ident.get("gameVersion"), "assemblySha256": ident.get("diskAssemblySha256"),
            "unityVersion": ident.get("unityVersion"), "probeVersion": report.get("probeVersion"),
            "probeSourceRevision": ident.get("probeSourceRevision"),
            "actualWorkersAtMenu": ident.get("actualWorkersAtMenu"),
            "screenWidth": ident.get("screenWidth"), "screenHeight": ident.get("screenHeight"),
            "fullScreen": ident.get("fullScreen"), "loadedMvid": ident.get("loadedGameAssemblyMvid"),
        },
        "config": cfg,
        "windowsRaw": windows,
        "windowCount": len(windows),
        "processMedian": run_median,
        "world": (report.get("measurements") or {}).get("world"),
        "load": (report.get("measurements") or {}).get("load"),
        "save": (report.get("measurements") or {}).get("save"),
        "coldLoad": (report.get("measurements") or {}).get("coldLoad"),
        "validation": {"pass": not validation["errors"],
                       "errors": validation["errors"], "warnings": validation["warnings"],
                       "historical": validation.get("historical", False),
                       "strict": validation.get("strict", True),
                       "planSignature": validation.get("planSignature")},
        "historical": validation.get("historical", False),
        "valid": not validation["errors"],
    }


def signature_of(run_summary):
    rep = run_summary
    cfg = rep.get("config") or {}
    ident = rep.get("identity") or {}
    sig = {
        "build": str(rep.get("build")), "scenario": str(rep.get("scenario")), "slot": str(rep.get("slot")),
        "mode": str(rep.get("mode")),
        "productSha256": str(ident.get("productSha256")), "assemblySha256": str(ident.get("assemblySha256")),
        "unityVersion": str(ident.get("unityVersion")), "gameVersion": str(ident.get("gameVersion")),
        "probeSha256": str(rep.get("probeSha256")),
        "probeSourceRevision": str(ident.get("probeSourceRevision")),
        "sampleMainSha256": str(rep.get("sampleMainSha256")), "sampleSidecarSha256": str(rep.get("sampleSidecarSha256")),
        "requestedWorkers": int(cfg.get("requestedWorkers", 15) if cfg.get("requestedWorkers") is not None else 15),
        "actualWorkers": ident.get("actualWorkersAtMenu"),
        "width": ident.get("screenWidth") if ident.get("screenWidth") is not None else cfg.get("expectedWidth", cfg.get("width")),
        "height": ident.get("screenHeight") if ident.get("screenHeight") is not None else cfg.get("expectedHeight", cfg.get("height")),
        "fullScreen": ident.get("fullScreen"),
        "cameraPreset": str(cfg.get("cameraPreset")),
        "cameraWindowAction": str(cfg.get("windowAction")),
        "feedMode": str(cfg.get("feedMode")), "feedIntervalTicks": str(cfg.get("feedIntervalTicks")),
        "feedRemainder": str(cfg.get("feedRemainder")), "primeFeed": str(cfg.get("primeFeed")),
        "feedStopAfterReadyTicks": str(cfg.get("feedStopAfterReadyTicks")),
        "feedResumeAfterReadyTicks": str(cfg.get("feedResumeAfterReadyTicks")),
        "checkPlan": str(cfg.get("checkPlan")), "checkStartTick": str(cfg.get("checkStartTick")),
        "checkEndTick": str(cfg.get("checkEndTick")), "checkIntervalTicks": str(cfg.get("checkIntervalTicks")),
        "componentDetail": str(cfg.get("componentDetail")),
        "windowSeconds": str(cfg.get("windowSeconds")), "windowCount": str(cfg.get("windowCount")),
        "windowNames": str(cfg.get("windowNames")),
        "diagnosticSmeltConflict": bool(cfg.get("diagnosticSmeltConflict")),
        "disableNativeCounters": bool(cfg.get("disableNativeCounters")),
        "disableMetricRead": bool(cfg.get("disableMetricRead")),
        "disableResources": bool(cfg.get("disableResources")),
        "saveSlot": str(cfg.get("saveSlot")), "saveAndFingerprint": bool(cfg.get("saveAndFingerprint")),
        "expectColdLoad": bool(cfg.get("expectColdLoad")),
        "expectedSavedSha": str(cfg.get("expectedSavedSha")), "expectedSavedEntities": str(cfg.get("expectedSavedEntities")),
    }
    # Revision-6 optional feed phase keys distinguish arms only when present;
    # older report configs omit them and keep their original grouping signature.
    for key in ("feedClearDuringPause", "feedStopTick", "feedResumeTick"):
        if key in cfg and cfg.get(key) is not None:
            sig[key] = str(cfg.get(key))
    return sig


def group_key_of(run_summary, include_mode=True):
    sig = signature_of(run_summary)
    keys = [k for k in sig if not (k == "mode" and not include_mode)]
    return tuple(sig[k] for k in keys)


def aggregate_runs(run_dirs, allow_mixed=False, product_manifest=None):
    summaries = [summarize_run(d, product_manifest=product_manifest) for d in run_dirs]
    errors = []
    warnings = []
    all_ids = [s.get("runId") for s in summaries if s.get("runId")]
    if len(all_ids) != len(set(all_ids)):
        errors.append("duplicate RunId across run directories: " + ",".join(sorted({x for x in all_ids if all_ids.count(x) > 1})))
    for s in summaries:
        for e in (s.get("validation") or {}).get("errors", []):
            errors.append(f"{s.get('runId') or os.path.basename(s['runDir'])}: {e}")
        for w in (s.get("validation") or {}).get("warnings", []):
            warnings.append(f"{s.get('runId') or os.path.basename(s['runDir'])}: {w}")
    groups = defaultdict(list)
    for s in summaries:
        if not s.get("valid", False):
            continue
        groups[group_key_of(s)].append(s)
    arm_out = {}
    for gkey, members in groups.items():
        # mixing guard: reject conflicting identity within a group
        hashes = {(m["identity"].get("productSha256"), m["identity"].get("assemblySha256"),
                   m["identity"].get("gameVersion"), m["identity"].get("unityVersion")) for m in members}
        if len(hashes) > 1 and not allow_mixed:
            errors.append(f"mixed version/hash identities in group {gkey}: {sorted(hashes)}")
            continue
        ids = [m["runId"] for m in members]
        if len(ids) != len(set(ids)):
            errors.append(f"duplicate RunId in group {gkey}")
        keys = set()
        for m in members:
            keys.update(m["processMedian"].keys())
        arm_median = {}
        arm_range = {}
        for k in sorted(keys):
            vals = [m["processMedian"][k] for m in members if k in m["processMedian"] and isinstance(m["processMedian"][k], (int, float)) and not isinstance(m["processMedian"][k], bool)
                    and not (isinstance(m["processMedian"][k], float) and math.isnan(m["processMedian"][k]))]
            if len(vals) == len(members) and vals:
                arm_median[k] = median(vals)
                arm_range[k] = [min(vals), max(vals)]
        arm_out["|".join(str(x) for x in gkey)] = {
            "groupKey": list(gkey),
            "processCount": len(members),
            "windowCount": sum(m["windowCount"] for m in members),
            "median": arm_median,
            "range": arm_range,
            "runs": [{"runId": m["runId"], "windows": m["windowsRaw"], "processMedian": m["processMedian"],
                      "load": m["load"], "save": m["save"], "coldLoad": m["coldLoad"], "world": m["world"],
                      "config": m["config"], "identity": m["identity"]} for m in members],
        }
    return {
        "schema": "titanworlds-perf115-aggregate-v1",
        "note": "Each process contributes the median of its windows; arms aggregate process medians. Windows are never counted as independent processes.",
        "processCount": len([s for s in summaries if s.get("valid")]),
        "windowCount": sum(s.get("windowCount", 0) for s in summaries if s.get("valid")),
        "arms": arm_out,
        "summaries": summaries,
        "errors": errors,
        "warnings": warnings,
        "pass": not errors,
    }


def compare_arms(run_dirs_a, run_dirs_b, label_a="A", label_b="B", allowed_diffs=None, product_manifest=None):
    agg_a = aggregate_runs(run_dirs_a, product_manifest=product_manifest)
    agg_b = aggregate_runs(run_dirs_b, product_manifest=product_manifest)
    if agg_a.get("errors") or agg_b.get("errors"):
        return {"schema": "titanworlds-perf115-compare-v1", "pass": False,
                "errors": agg_a.get("errors", []) + agg_b.get("errors", [])}
    arms_a = list(agg_a["arms"].values())
    arms_b = list(agg_b["arms"].values())
    if len(arms_a) != 1 or len(arms_b) != 1:
        return {"schema": "titanworlds-perf115-compare-v1", "pass": False,
                "errors": [f"compare expects one arm per side, got {len(arms_a)} and {len(arms_b)}"]}
    sa = [s for s in agg_a["summaries"] if s.get("valid")]
    sb = [s for s in agg_b["summaries"] if s.get("valid")]
    sigs_a = {tuple(sorted(signature_of(x).items())) for x in sa}
    sigs_b = {tuple(sorted(signature_of(x).items())) for x in sb}
    if len(sigs_a) != 1 or len(sigs_b) != 1:
        return {"schema": "titanworlds-perf115-compare-v1", "pass": False,
                "errors": ["compare arms must each have a single signature"]}
    diffs = {}
    for k in signature_of(sa[0]):
        va = signature_of(sa[0])[k]; vb = signature_of(sb[0])[k]
        if va != vb: diffs[k] = [va, vb]
    allowed = set(allowed_diffs or [])
    if allowed_diffs is None:
        # allow mode-only default for historical M0 vs M1 comparisons
        allowed = {"mode"}
    undeclared = sorted(k for k in diffs if k not in allowed)
    if undeclared:
        return {"schema": "titanworlds-perf115-compare-v1", "pass": False,
                "errors": ["undeclared factor differences: " + ", ".join(f"{k}={diffs[k]}" for k in undeclared)],
                "factorDiffs": diffs}
    a, b = arms_a[0], arms_b[0]
    ma, mb = a["median"], b["median"]
    out = {}
    flags = []
    for k in ("fps", "tps", "frame_p50_ms", "frame_p95_ms", "frame_p99_ms", "frame_max_ms",
              "ticksPerFrame", "tick_ms", "w_FactoryFacility_median_ms", "w_FactoryPowerSystem_median_ms",
              "w_FactoryTransport_median_ms", "m_Scenario_median_ms", "m_GalacticTransport_median_ms"):
        if k in ma and k in mb and ma[k] not in (None, 0):
            absd = mb[k] - ma[k]
            pct = absd / ma[k] * 100.0
            out[k] = {"A": ma[k], "B": mb[k], "absDiff": absd, "pctDiff": pct}
    if "tps" in out and abs(out["tps"]["pctDiff"]) > 3.0:
        flags.append(f"TPS median change {out['tps']['pctDiff']:.3f}% exceeds 3% investigation line")
    if "frame_p95_ms" in out and out["frame_p95_ms"]["pctDiff"] > 5.0:
        flags.append(f"P95 frame interval increased {out['frame_p95_ms']['pctDiff']:.3f}% exceeds 5% investigation line")
    return {
        "schema": "titanworlds-perf115-compare-v1",
        "labelA": label_a, "labelB": label_b,
        "processCountA": a["processCount"], "processCountB": b["processCount"],
        "factorDiffs": diffs, "allowedDiffs": sorted(allowed),
        "metrics": out, "flags": flags,
        "thresholds": {"tpsMedianPercent": 3.0, "p95IncreasePercent": 5.0},
        "rawA": a, "rawB": b,
        "pass": True,
    }

# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------
def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    sub = p.add_subparsers(dest="cmd", required=True)
    ph = sub.add_parser("history")
    ph.add_argument("--runs", required=True)
    ph.add_argument("--published")
    ph.add_argument("--independent")
    ph.add_argument("--output", required=True)
    ph.add_argument("--markdown")

    pv = sub.add_parser("validate")
    pv.add_argument("--run", action="append", required=True)
    pv.add_argument("--plan")
    pv.add_argument("--probe-manifest")
    pv.add_argument("--product-manifest")
    pv.add_argument("--allow-legacy", action="store_true")
    pv.add_argument("--output")

    ps = sub.add_parser("plan-signature")
    ps.add_argument("--plan", required=True)

    pa = sub.add_parser("aggregate")
    pa.add_argument("--run", action="append", required=True)
    pa.add_argument("--product-manifest")
    pa.add_argument("--output", required=True)
    pa.add_argument("--markdown")

    pc = sub.add_parser("compare")
    pc.add_argument("--a", action="append", required=True)
    pc.add_argument("--b", action="append", required=True)
    pc.add_argument("--product-manifest")
    pc.add_argument("--label-a", default="A")
    pc.add_argument("--label-b", default="B")
    pc.add_argument("--output")
    pc.add_argument("--markdown")

    args = p.parse_args(argv)
    if args.cmd == "history":
        res = analyze_history(args.runs, args.published, args.independent)
        with open(args.output, "w", encoding="utf-8") as f:
            json.dump(res, f, indent=2)
        if args.markdown:
            write_history_markdown(res, args.markdown)
        print(json.dumps({"pass": res["pass"], "errors": res["errors"], "arms": {k: v["median"] for k, v in res["arms"].items()}}, indent=2))
        return 0 if res["pass"] else 1
    if args.cmd == "plan-signature":
        try:
            with open(args.plan, encoding="utf-8-sig") as f:
                pj = json.load(f)
            sig = plan_signature(pj)
            can = canonical_plan(pj)
            print(json.dumps({"schema": "titanworlds-perf115-plan-signature-v1", "signature": sig,
                              "runIds": [r["runId"] for r in can["runs"]]}, indent=2))
            return 0
        except Exception as e:
            print(json.dumps({"schema": "titanworlds-perf115-plan-signature-v1", "error": str(e)}, indent=2))
            return 1
    if args.cmd == "validate":
        expected_plan = None
        if args.plan:
            with open(args.plan, encoding="utf-8-sig") as f:
                expected_plan = json.load(f)
        if args.allow_legacy:
            results = [validate_run_dir(d, expected_plan=expected_plan, probe_manifest=args.probe_manifest,
                                        strict=False, allow_legacy=True, product_manifest=args.product_manifest) for d in args.run]
        else:
            results = [validate_run_dir(d, expected_plan=expected_plan, probe_manifest=args.probe_manifest,
                                        strict=True, allow_legacy=False, product_manifest=args.product_manifest) for d in args.run]
        errors = []
        warnings = []
        seen_ids = set()
        for r in results:
            rid = (r.get("report") or {}).get("runId") or os.path.basename(r["runDir"])
            if rid in seen_ids:
                errors.append(f"duplicate RunId {rid} across run directories")
            seen_ids.add(rid)
            errors.extend(f"{rid}: {e}" for e in r["errors"])
            warnings.extend(f"{rid}: {w}" for w in r["warnings"])
        res = {"schema": "titanworlds-perf115-validate-v1", "runs": results, "errors": errors,
               "warnings": warnings, "pass": not errors,
               "historical": any(r.get("historical") for r in results),
               "strict": not args.allow_legacy}
        if args.output:
            with open(args.output, "w", encoding="utf-8") as f:
                json.dump(res, f, indent=2)
        print(json.dumps({"pass": res["pass"], "errors": res["errors"], "warnings": res["warnings"]}, indent=2))
        return 0 if res["pass"] else 1
    if args.cmd == "aggregate":
        res = aggregate_runs(args.run, product_manifest=args.product_manifest)
        with open(args.output, "w", encoding="utf-8") as f:
            json.dump(res, f, indent=2)
        if args.markdown:
            write_aggregate_markdown(res, args.markdown)
        print(json.dumps({"pass": res["pass"], "errors": res["errors"], "arms": {k: {"processes": v["processCount"], "windows": v["windowCount"], "median": {kk: v["median"].get(kk) for kk in ("fps", "tps", "frame_p95_ms", "tick_ms")}} for k, v in res["arms"].items()}}, indent=2))
        return 0 if res["pass"] else 1
    if args.cmd == "compare":
        res = compare_arms(args.a, args.b, args.label_a, args.label_b, product_manifest=args.product_manifest)
        if args.output:
            with open(args.output, "w", encoding="utf-8") as f:
                json.dump(res, f, indent=2)
        if args.markdown:
            write_compare_markdown(res, args.markdown)
        print(json.dumps({"pass": res["pass"], "flags": res.get("flags"), "metrics": res.get("metrics"), "errors": res.get("errors")}, indent=2))
        return 0 if res["pass"] else 1
    return 2


def write_history_markdown(res, path):
    lines = ["# Historical nine-process recomputation", "",
             "| Arm | Processes | FPS median | TPS median | Facility ms | Tick ms | Range FPS | Range TPS | Pass |",
             "| --- | ---: | ---: | ---: | ---: | ---: | --- | --- | --- |"]
    for k in ("base", "fix", "native"):
        a = res["arms"].get(k)
        if not a:
            continue
        m = a["median"]
        lines.append(f"| {k} | 3 | {m['FPS']:.3f} | {m['TPS']:.3f} | {m['facility_ms']:.3f} | {m['tick_ms']:.3f} | "
                     f"{a['range']['FPS'][0]:.3f}–{a['range']['FPS'][1]:.3f} | {a['range']['TPS'][0]:.3f}–{a['range']['TPS'][1]:.3f} | {a['recomputePass']} |")
    obs = res["observations"]["fixArm"]
    lines += ["", f"- Fix arm logical tick rows: {obs['logicalTickRows']}; samples >80 ms: {obs['over80msSamples']}; all coincide with counts events: {obs['allOver80CoincideWithCountsEvents']}.",
              f"- Fix arm tick % 30 == 2 non-check samples: {obs['phaseModulo30Remainder2NonCheckSamples']}; median {obs['phaseModulo30Remainder2MedianWallMs']:.3f} ms vs other median {obs['otherSamplesMedianWallMs']:.3f} ms."]
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def write_aggregate_markdown(res, path):
    lines = ["# Aggregate summary", "",
             "Each process contributes the median of its windows; arms aggregate process medians. Windows are not independent processes.", "",
             "| Group | Processes | Windows | FPS | TPS | Frame P50 ms | Frame P95 ms | Frame P99 ms | Tick P50 ms | Facility ms | Power ms | Transport ms | Scenario ms |",
             "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"]
    def fmt(d, k):
        v = d.get(k)
        return f"{v:.3f}" if isinstance(v, (int, float)) and not isinstance(v, bool) else "-"
    for key, arm in sorted(res.get("arms", {}).items()):
        m = arm["median"]
        lines.append(f"| {key} | {arm['processCount']} | {arm['windowCount']} | {fmt(m,'fps')} | {fmt(m,'tps')} | "
                     f"{fmt(m,'frame_p50_ms')} | {fmt(m,'frame_p95_ms')} | {fmt(m,'frame_p99_ms')} | {fmt(m,'tick_ms')} | "
                     f"{fmt(m,'w_FactoryFacility_median_ms')} | {fmt(m,'w_FactoryPowerSystem_median_ms')} | "
                     f"{fmt(m,'w_FactoryTransport_median_ms')} | {fmt(m,'m_Scenario_median_ms')} |")
    if res.get("errors"):
        lines += ["", "## Errors", ""] + [f"- {e}" for e in res["errors"]]
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def write_compare_markdown(res, path):
    lines = ["# Comparison", "", f"A={res.get('labelA')} B={res.get('labelB')}", ""]
    if res.get("errors"):
        lines += ["Errors:"] + [f"- {e}" for e in res["errors"]]
    else:
        lines += ["| Metric | A | B | Abs diff | Pct diff |", "| --- | ---: | ---: | ---: | ---: |"]
        for k, v in res.get("metrics", {}).items():
            lines.append(f"| {k} | {v['A']:.4f} | {v['B']:.4f} | {v['absDiff']:+.4f} | {v['pctDiff']:+.2f}% |")
        lines += ["", "Flags: " + ("; ".join(res.get("flags", [])) or "none")]
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


if __name__ == "__main__":
    sys.exit(main())
