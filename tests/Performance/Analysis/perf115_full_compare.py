#!/usr/bin/env python3
"""Strict paired analysis for Titan Worlds 1.1.5 full-version comparisons.

Reads isolated raw run directories, validates every expected run against the
trusted plan, probe build manifest and tested-products manifest, recomputes
metrics from raw CSV samples, checks process independence and guard receipts,
and applies pre-registered primary and anti-regression thresholds. Never
launches a game and never writes into the raw root.
"""
from __future__ import annotations

import argparse
import csv
import datetime
import glob
import json
import math
import os
import statistics
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import perf115_validation_v2 as V  # noqa: E402

SCHEMA_EXPERIMENT = "titanworlds-perf115-full-experiment-v1"
SCHEMA_RESULT = "titanworlds-perf115-full-comparison-v1"
SCHEMA_GUARD = "titanworlds-perf115-guard-v1"
REQUIRED_MS = 120.0


def _median(values):
    return statistics.median(values) if values else None


def _nearest(values, p):
    if not values:
        return None
    s = sorted(values)
    return s[max(1, min(len(s), math.ceil(len(s) * p))) - 1]


def _finite(v):
    try:
        x = float(v)
        return x if math.isfinite(x) else None
    except (TypeError, ValueError):
        return None


def _read_csv(path, label, errors):
    if not os.path.isfile(path):
        errors.append("missing " + label)
        return [], []
    try:
        with open(path, newline="", encoding="utf-8-sig") as f:
            r = csv.DictReader(f)
            return r.fieldnames or [], list(r)
    except Exception as e:
        errors.append("unreadable " + label + ": " + type(e).__name__)
        return [], []


def _parse_iso(text):
    t = str(text)
    if t.endswith("Z"):
        t = t[:-1] + "+00:00"
    return datetime.datetime.fromisoformat(t).timestamp()


def raw_window_metrics(run_dir, window_name, errors):
    out = {"window": window_name}
    fpath = os.path.join(run_dir, window_name + ".frames.csv")
    fields, rows = _read_csv(fpath, window_name + ".frames.csv", errors)
    want = ["frame_index", "time_ms", "interval_ms", "ticks_in_frame", "event"]
    if fields != want:
        errors.append(window_name + ".frames.csv columns mismatch")
        return out
    intervals = []
    ticks_per_frame = []
    for i, row in enumerate(rows):
        iv = _finite(row.get("interval_ms"))
        tk = V._strict_int(row.get("ticks_in_frame"))
        if iv is None or iv <= 0:
            errors.append(window_name + ".frames.csv invalid interval at row " + str(i))
            continue
        if tk is None or tk < 0:
            errors.append(window_name + ".frames.csv invalid ticks at row " + str(i))
            continue
        if V._strict_int(row.get("frame_index")) != i:
            errors.append(window_name + ".frames.csv non-sequential frame_index")
        intervals.append(iv)
        ticks_per_frame.append(tk)
    seconds = sum(intervals) / 1000.0
    frames = len(intervals)
    ticks = sum(ticks_per_frame)
    out.update({
        "seconds": seconds, "frames": frames, "ticks": ticks,
        "fps": frames / seconds if seconds > 0 else None,
        "tps": ticks / seconds if seconds > 0 else None,
        "frame_p50_ms": _median(intervals), "frame_p95_ms": _nearest(intervals, 0.95),
        "frame_p99_ms": _nearest(intervals, 0.99), "frame_max_ms": max(intervals) if intervals else None,
        "frame_mean_ms": sum(intervals) / frames if frames else None,
        "frac_over_33": sum(1 for v in intervals if v > 33.3333333333333) / frames if frames else None,
        "frac_over_50": sum(1 for v in intervals if v > 50) / frames if frames else None,
        "frac_over_100": sum(1 for v in intervals if v > 100) / frames if frames else None,
    })
    tpath = os.path.join(run_dir, window_name + ".ticks.csv")
    if os.path.isfile(tpath):
        tfields, trows = _read_csv(tpath, window_name + ".ticks.csv", errors)
        walls = []
        for i, row in enumerate(trows):
            w = _finite(row.get("wall_ms"))
            if w is None or w < 0:
                errors.append(window_name + ".ticks.csv invalid wall_ms at row " + str(i))
                continue
            walls.append(w)
        out.update({
            "sampled_ticks": len(walls),
            "tick_p50_ms": _median(walls), "tick_p95_ms": _nearest(walls, 0.95),
            "tick_p99_ms": _nearest(walls, 0.99), "tick_max_ms": max(walls) if walls else None,
            "tick_mean_ms": sum(walls) / len(walls) if walls else None,
        })
    return out


def process_resources_max(run_dir, errors):
    out = {"peak_working_set_bytes": None, "peak_private_bytes": None}
    path = os.path.join(run_dir, "process-resources.csv")
    if not os.path.isfile(path):
        errors.append("missing process-resources.csv")
        return out
    _, rows = _read_csv(path, "process-resources.csv", errors)
    for col, key in (("working_set_bytes", "peak_working_set_bytes"), ("private_bytes", "peak_private_bytes")):
        vals = []
        for row in rows:
            v = V._strict_int(row.get(col))
            if v is not None and v >= 0:
                vals.append(v)
        if vals:
            out[key] = max(vals)
    return out


def validate_guard_chain(root, expected_ids, errors, excluded_ids=None):
    excluded_ids = set(excluded_ids or [])
    receipt_dir = os.path.join(root, "setup", "guard-receipts")
    paths = sorted(glob.glob(os.path.join(receipt_dir, "*.json")))
    if not paths:
        errors.append("guard receipts missing")
        return {"batches": [], "tailMinSeconds": None}
    receipts = []
    for p in paths:
        try:
            g = V.load_json(p)
        except Exception as e:
            errors.append("guard receipt unreadable: " + type(e).__name__)
            continue
        if not isinstance(g, dict) or g.get("schema") != SCHEMA_GUARD:
            errors.append("guard receipt schema mismatch")
            continue
        receipts.append((p, g))
    receipts.sort(key=lambda pg: str(pg[1].get("guardBatchStartUtc", "")))
    seen_exit = {}
    prev = None
    tails = []
    batch_summaries = []
    expected = set(expected_ids)
    for p, g in receipts:
        if g.get("cancelled") is not False:
            errors.append("guard receipt cancelled not false")
        if g.get("error"):
            err_text = str(g.get("error"))
            explained = any(str(rid) in err_text for rid in set(excluded_ids or []))
            if not explained:
                errors.append("guard receipt error present")
        if g.get("remainingProcesses") != 0:
            errors.append("guard receipt remainingProcesses not zero")
        for phase in ("before", "endGuard", "after"):
            if not isinstance(g.get(phase), dict) or g.get(phase) != g.get("before"):
                errors.append("guard receipt options state changed (" + phase + ")")
        if prev is not None:
            if g.get("previousBatchId") != prev.get("batchId"):
                errors.append("guard receipt previousBatchId chain mismatch")
            if g.get("previousBatchAfterHash") != (prev.get("after") or {}).get("sha256"):
                errors.append("guard receipt previousBatchAfterHash chain mismatch")
            if str(g.get("guardBatchStartUtc", "")) < str(prev.get("guardBatchEndUtc", "")):
                errors.append("guard receipt batch time overlaps previous batch")
        exits = g.get("exits")
        if not isinstance(exits, list) or not exits:
            errors.append("guard receipt exits empty")
            exits = []
        last_exit = None
        for ex in exits:
            if not isinstance(ex, dict):
                errors.append("guard receipt exit not object")
                continue
            rid = ex.get("runId")
            if rid in seen_exit:
                errors.append("duplicate guard exit for run " + str(rid))
            seen_exit[rid] = ex
            if rid not in expected and rid not in excluded_ids:
                errors.append("guard receipt has unexpected exit run " + str(rid))
            is_excluded = rid in excluded_ids
            if not is_excluded:
                if ex.get("exitCode") != 0:
                    errors.append("guard exit nonzero for " + str(rid))
                if ex.get("timedOut") is not False or ex.get("cancelled") is not False:
                    errors.append("guard exit timed out/cancelled for " + str(rid))
                if ex.get("error"):
                    errors.append("guard exit error for " + str(rid))
            if ex.get("remainingProcessesAtExit") != 0:
                errors.append("guard exit remaining processes for " + str(rid))
            if ex.get("optionsMatch") is not True:
                errors.append("guard exit options mismatch for " + str(rid))
            try:
                ex_dt = _parse_iso(ex.get("exitedUtc"))
                st_dt = _parse_iso(ex.get("startedUtc"))
                if ex_dt < st_dt:
                    errors.append("guard exit before start for " + str(rid))
                if last_exit is None or ex_dt > last_exit:
                    last_exit = ex_dt
            except Exception:
                errors.append("guard exit bad timestamp for " + str(rid))
        try:
            end_dt = _parse_iso(g.get("guardBatchEndUtc"))
            if last_exit is None:
                errors.append("guard receipt no valid exit time")
            else:
                tail = end_dt - last_exit
                tails.append(tail)
                if tail < REQUIRED_MS:
                    errors.append("guard receipt tail below 120s")
        except Exception:
            errors.append("guard receipt bad end timestamp")
        batch_summaries.append({"batchId": g.get("batchId"), "runCount": len(exits)})
        prev = g
    for rid in sorted(expected):
        if rid not in seen_exit:
            errors.append("expected run missing from guard receipts: " + rid)
    return {"batches": batch_summaries, "tailMinSeconds": min(tails) if tails else None,
            "firstStartUtc": receipts[0][1].get("guardBatchStartUtc") if receipts else None,
            "lastEndUtc": receipts[-1][1].get("guardBatchEndUtc") if receipts else None}


def _plan_entries(plans, errors):
    entries = {}
    for plan_obj in plans:
        try:
            can = V.canonical_plan(plan_obj)
        except Exception as e:
            errors.append("plan invalid: " + str(e))
            continue
        for entry in can["runs"]:
            rid = entry["runId"]
            if rid in entries:
                errors.append("duplicate plan runId " + rid)
            entries[rid] = (entry, plan_obj)
    return entries


def _process_summary(run_dir, report, window_name, errors):
    raw = raw_window_metrics(run_dir, window_name, errors)
    res = process_resources_max(run_dir, errors)
    w = next((x for x in (report.get("windows") or []) if isinstance(x, dict) and x.get("name") == window_name), None)
    if w is None:
        errors.append("report missing window " + window_name)
        w = {}
    out = dict(raw)
    out.update(res)
    out["load_seconds"] = ((report.get("measurements") or {}).get("load") or {}).get("seconds")
    save = (report.get("measurements") or {}).get("save")
    out["save_seconds"] = save.get("seconds") if isinstance(save, dict) and save.get("success") else None
    out["gc0"] = w.get("gc0")
    out["gc1"] = w.get("gc1")
    out["gc2"] = w.get("gc2")
    out["report_tps"] = w.get("tps")
    out["report_fps"] = w.get("fps")
    out["report_frame_p95_ms"] = w.get("frameP95Ms")
    out["report_frame_p99_ms"] = w.get("frameP99Ms")
    for field in ("load_seconds", "save_seconds"):
        if out[field] is not None:
            secs = _finite(out[field])
            if secs is None or secs <= 0:
                errors.append("invalid duration for " + field)
                out[field] = None
    return out


def _signed_diff(base, cand):
    if base is None or cand is None:
        return None
    b, c = _finite(base), _finite(cand)
    if b is None or c is None:
        return None
    if b == 0:
        return {"base": b, "candidate": c, "absolute": c - b, "pct": None}
    return {"base": b, "candidate": c, "absolute": c - b, "pct": (c - b) / b * 100.0}


def validate_experiment_rules(experiment, errors):
    if experiment.get("preregistered") is not True:
        errors.append("experiment is not preregistered")
    primary = experiment.get("primary") or {}
    metric = primary.get("metric")
    maximize = primary.get("maximize")
    capped_wall = primary.get("cappedGoal") is True
    if not (metric in ("tps", "fps") or (metric == "tick_mean_ms" and capped_wall)):
        errors.append("primary metric must be TPS/FPS or a preregistered capped-goal wall metric")
    if metric in ("tps", "fps") and maximize is not True:
        errors.append("primary throughput metric must maximize")
    if metric == "tick_mean_ms" and maximize is not False:
        errors.append("capped wall metric must minimize")
    try:
        threshold = float(primary.get("thresholdPct"))
    except (TypeError, ValueError):
        threshold = None
    if threshold is None or not math.isfinite(threshold) or threshold < 5.0:
        errors.append("primary threshold must be at least 5%")
    min_pairs = V._parse_int(primary.get("minPairs", 0))
    if min_pairs is None or min_pairs < 3:
        errors.append("primary minPairs must be at least 3")
    anti = experiment.get("antiRegression") or {}
    checks = anti.get("checks") or []
    checks_by_metric = {}
    for c in checks:
        if isinstance(c, dict) and c.get("metric"):
            checks_by_metric.setdefault(str(c["metric"]), []).append(c)
    required = [
        ("tps", "maxDecreasePct", 3.0, "maximize"),
        ("frame_p95_ms", "maxIncreasePct", 5.0, "minimize"),
        ("frame_p99_ms", "maxIncreasePct", 5.0, "minimize"),
        ("load_seconds", "maxIncreasePct", 5.0, "minimize"),
        ("save_seconds", "maxIncreasePct", 5.0, "minimize"),
        ("peak_working_set_bytes", "maxIncreasePct", 5.0, "minimize"),
        ("peak_private_bytes", "maxIncreasePct", 5.0, "minimize"),
    ]
    for m, key, limit, direction in required:
        found = [c for c in checks_by_metric.get(m, []) if c.get("direction", "minimize") == direction]
        if not found:
            errors.append("antiRegression missing required check " + m + "/" + direction)
            continue
        for c in found:
            try:
                val = float(c.get(key))
            except (TypeError, ValueError):
                val = None
            if val is None or not math.isfinite(val) or val < 0 or val > limit:
                errors.append(f"antiRegression {m} threshold weaker than {limit}%")
    for chk in checks:
        if not isinstance(chk.get("required", True), bool):
            errors.append("antiRegression required must be boolean")
        if chk.get("required") is False and (not isinstance(chk.get("notApplicableReason"), str)
                                            or not chk["notApplicableReason"].strip()):
            errors.append("optional metric requires notApplicableReason")
    scenarios = set(anti.get("requiredScenarios") or [])
    for sc in ("S0", "S1", "S3", "S4"):
        if sc not in scenarios:
            errors.append("antiRegression requiredScenarios missing " + sc)

def analyze(root, plans, experiment, product_manifest, probe_manifest=None):
    root = os.path.abspath(root)
    errors = []
    warnings = []
    if not isinstance(experiment, dict) or experiment.get("schema") != SCHEMA_EXPERIMENT:
        raise ValueError("experiment schema mismatch")
    validate_experiment_rules(experiment, errors)
    plans_list = plans if isinstance(plans, list) else [plans]
    entries = _plan_entries(plans_list, errors)
    probe_manifest = probe_manifest or os.path.join(root, "probe-builds.json")
    pairs = experiment.get("pairs")
    if not isinstance(pairs, list) or not pairs:
        raise ValueError("experiment has no pairs")
    base_product = experiment.get("baseProduct")
    candidate_product = experiment.get("candidateProduct")
    if not base_product or not candidate_product or base_product == candidate_product:
        raise ValueError("experiment products invalid")
    expected = set()
    excluded = {}
    for ex in experiment.get("excludedRuns", []) or []:
        rid = ex.get("runId")
        reason = ex.get("reason")
        if not rid or not reason or rid in excluded:
            raise ValueError("invalid excludedRuns entry")
        excluded[rid] = reason
    pair_seen = set()
    for idx, pair in enumerate(pairs):
        if not isinstance(pair, dict):
            raise ValueError("pair not object")
        pid = V._parse_int(pair.get("pairId"))
        if pid is None or pid <= 0 or pid in pair_seen:
            raise ValueError("invalid/duplicate pairId")
        pair_seen.add(pid)
        for key in ("base", "candidate"):
            rid = pair.get(key)
            if not isinstance(rid, str) or not rid or rid in expected:
                raise ValueError("invalid/duplicate pair run id")
            expected.add(rid)
        if not pair.get("scenario") or not pair.get("mode") or not pair.get("window"):
            raise ValueError("pair missing scenario/mode/window")
    overlap = expected & set(excluded)
    if overlap:
        errors.append("run both expected and excluded: " + ",".join(sorted(overlap)))

    runs = {}
    for pair in pairs:
        for key, want_product in (("base", base_product), ("candidate", candidate_product)):
            rid = pair[key]
            if rid in runs:
                continue
            if rid not in entries:
                errors.append("run missing from plans: " + rid)
                continue
            entry, plan_obj = entries[rid]
            if entry.get("product") != want_product:
                errors.append(f"plan product mismatch for {rid}: {entry.get('product')} != {want_product}")
            d = os.path.join(root, str(entry["build"]), str(entry["scenario"]), rid)
            if not os.path.isdir(d):
                errors.append("missing raw run directory " + rid)
                continue
            mismatch = [field for field in ("scenario", "mode") if pair[field] != entry[field]]
            if str(pair.get("build", entry["build"])) != str(entry["build"]):
                mismatch.append("build")
            if pair["window"] not in entry["windowNames"].split(","):
                mismatch.append("window")
            if mismatch:
                errors.append(f"{rid}: declared pair differs from plan on {','.join(mismatch)}")
                continue
            info = V.validate_run_dir(d, expected_plan=plan_obj, probe_manifest=probe_manifest,
                                      strict=True, allow_legacy=False, product_manifest=product_manifest,
                                      allowed_failed_exits=set(excluded.keys()))
            for e in info.get("errors", []):
                errors.append(f"{rid}: {e}")
            warnings.extend(f"{rid}: {w}" for w in info.get("warnings", []))
            tp = info.get("testedProduct") or {}
            if tp.get("id") != want_product:
                errors.append(f"{rid}: tested product id mismatch")
            if info.get("errors"):
                continue
            report = info.get("report") or {}
            ident = info.get("identity") or {}
            launch = info.get("launch") or {}
            exit_obj = info.get("exit") or {}
            for label, obj in (("report", report), ("identity", ident), ("launch", launch)):
                for field in ("runId", "build", "scenario", "mode"):
                    key_name = "planRunId" if label == "launch" and field == "runId" else field
                    if str(obj.get(key_name)) != str(entry[field]):
                        errors.append(f"{rid}: {label} {field} differs from plan")
            if ident.get("fullScreen") is not (entry["displayMode"] == "fullscreen"):
                errors.append(f"{rid}: fullscreen state differs from plan")
            metrics = _process_summary(d, report, pair["window"], errors)
            runs[rid] = {
                "runId": rid, "relPath": f"{entry['build']}/{entry['scenario']}/{rid}",
                "build": entry["build"], "scenario": entry["scenario"], "mode": entry["mode"],
                "window": pair["window"], "productId": want_product,
                "productVersion": ident.get("productVersion"), "productSha256": str(ident.get("productSha256") or "").lower(),
                "probeSha256": str(ident.get("probeAssemblySha256") or "").lower(),
                "pid": ident.get("pid"), "planEntry": entry,
                "config": report.get("config") or {}, "sampleMainSha256": launch.get("sampleMainSha256"),
                "sampleSidecarSha256": launch.get("sampleSidecarSha256"),
                "startedUtc": launch.get("startedUtc"), "exitedUtc": exit_obj.get("exitedUtc"),
                "metrics": metrics,
            }
    # unexpected raw run directories inside the planned scenario folders only
    seen_dirs = set(expected) | set(excluded)
    scenario_dirs = {(entry["build"], entry["scenario"]) for entry, _ in entries.values()}
    for build, scenario in sorted(scenario_dirs):
        base = os.path.join(root, build, scenario)
        if not os.path.isdir(base):
            continue
        for name in sorted(os.listdir(base)):
            full = os.path.join(base, name)
            if os.path.isdir(full) and name not in seen_dirs:
                errors.append("unexpected raw run directory " + name)
    # Exclusions explain why a subset can be replayed, never why it is complete.
    planned = set(entries)
    omitted = planned - expected - set(excluded)
    if omitted:
        errors.append("planned runs not accounted for: " + ",".join(sorted(omitted)))
    # Independence and sequential execution.
    all_runs = sorted(runs.values(), key=lambda r: _parse_iso(r["startedUtc"]) if r.get("startedUtc") else 0)
    pids = {}
    for i, r in enumerate(all_runs):
        pid = r.get("pid")
        if pid in pids:
            errors.append(f"duplicate pid {pid} for {r['runId']} and {pids[pid]}")
        pids[pid] = r["runId"]
        if i > 0:
            prev = all_runs[i - 1]
            try:
                if _parse_iso(r["startedUtc"]) < _parse_iso(prev["exitedUtc"]):
                    errors.append(f"processes overlap: {prev['runId']} and {r['runId']}")
            except Exception:
                errors.append("invalid process timestamps")
    guard = validate_guard_chain(root, sorted(expected), errors, set(excluded.keys()))

    # Pair checks and metrics.
    pair_results = []
    primary_cfg = experiment.get("primary") or {}
    min_pairs = V._parse_int(primary_cfg.get("minPairs", 3))
    if min_pairs is None or min_pairs < 3:
        raise ValueError("primary minPairs must be >= 3")
    metric_names = set()
    for pair in pairs:
        a = runs.get(pair["base"])
        b = runs.get(pair["candidate"])
        if a is None or b is None:
            pair_results.append({"pairId": pair["pairId"], "kind": pair.get("kind", "primary"),
                                 "error": "missing validated run"})
            continue
        if a["productId"] != base_product or b["productId"] != candidate_product:
            errors.append(f"pair {pair['pairId']} product roles reversed")
        if a["productSha256"] == b["productSha256"]:
            errors.append(f"pair {pair['pairId']} products share identical bytes")
        # Same plan/config except selected product and run id.
        ea = dict(a["planEntry"]); eb = dict(b["planEntry"])
        for k in ("runId", "product"):
            ea.pop(k, None); eb.pop(k, None)
        # Only the output slot may differ. Never overwrite the other arm's save.
        if ea.get("saveAndFingerprint") and eb.get("saveAndFingerprint"):
            slot_a, slot_b = ea.pop("saveSlot", ""), eb.pop("saveSlot", "")
            if not slot_a or not slot_b or slot_a.casefold() == slot_b.casefold():
                errors.append(f"pair {pair['pairId']} needs distinct save output slots")
        if ea != eb:
            errors.append(f"pair {pair['pairId']} plan entries differ beyond product/runId")
        if (a["build"], a["scenario"], a["mode"], a["window"]) != (b["build"], b["scenario"], b["mode"], b["window"]):
            errors.append(f"pair {pair['pairId']} base/candidate scenario/build/mode/window differ")
        if a["sampleMainSha256"] != b["sampleMainSha256"]:
            errors.append(f"pair {pair['pairId']} sample main differs")
        if a["sampleSidecarSha256"] != b["sampleSidecarSha256"]:
            errors.append(f"pair {pair['pairId']} sample sidecar differs")
        if (a["probeSha256"], b["probeSha256"]) != (a["probeSha256"], a["probeSha256"]):
            errors.append(f"pair {pair['pairId']} probes differ")
        # recomputed metric self-consistency against report validated earlier
        for side, r in (("base", a), ("candidate", b)):
            m = r["metrics"]
            for rk, mk in (("report_tps", "tps"), ("report_fps", "fps"),
                           ("report_frame_p95_ms", "frame_p95_ms"), ("report_frame_p99_ms", "frame_p99_ms")):
                rv, mv = m.get(rk), m.get(mk)
                if rv is None or mv is None or abs(float(rv) - float(mv)) > 1e-6 * max(1.0, abs(float(rv))):
                    errors.append(f"{r['runId']} raw/report {mk} mismatch")
        diffs = {}
        for k in ("tps", "fps", "frame_p50_ms", "frame_p95_ms", "frame_p99_ms", "frame_mean_ms",
                  "frame_max_ms", "frac_over_33", "frac_over_50", "frac_over_100", "tick_p50_ms",
                  "tick_p95_ms", "tick_p99_ms", "tick_mean_ms", "tick_max_ms", "load_seconds",
                  "save_seconds", "peak_working_set_bytes", "peak_private_bytes", "gc0", "gc1", "gc2"):
            metric_names.add(k)
            diffs[k] = _signed_diff(a["metrics"].get(k), b["metrics"].get(k))
        pair_results.append({
            "pairId": pair["pairId"], "kind": pair.get("kind", "primary"),
            "build": a["build"], "scenario": pair["scenario"], "mode": pair["mode"], "window": pair["window"],
            "base": a["runId"], "candidate": b["runId"],
            "baseMadeMetrics": a["metrics"], "candidateMetrics": b["metrics"], "diffs": diffs,
            "executionOrder": [x["runId"] for x in all_runs if x["runId"] in (a["runId"], b["runId"])],
        })
    # Primary threshold.
    primary_pairs = [p for p in pair_results if "error" not in p and
                     p["scenario"] == primary_cfg.get("scenario", "S2") and
                     p["mode"] == primary_cfg.get("mode", "M1") and
                     p["window"] == primary_cfg.get("window", "measure") and p["kind"] == "primary"]
    primary_metric = primary_cfg.get("metric", "tps")
    maximize = bool(primary_cfg.get("maximize", True))
    threshold_pct = float(primary_cfg.get("thresholdPct", 5.0))
    primary_improvements = []
    primary_orders = []
    for p in sorted(primary_pairs, key=lambda x: x["pairId"]):
        d = p["diffs"].get(primary_metric)
        if d is None or d.get("pct") is None:
            errors.append(f"primary pair {p['pairId']} missing metric {primary_metric}")
            continue
        improvement = d["pct"] if maximize else -d["pct"]
        primary_improvements.append(improvement)
        order = p.get("executionOrder", [])
        if order == [p["base"], p["candidate"]]:
            primary_orders.append("base-first")
        elif order == [p["candidate"], p["base"]]:
            primary_orders.append("candidate-first")
        else:
            errors.append(f"primary pair {p['pairId']} execution order invalid")
    if len(primary_pairs) < min_pairs:
        errors.append(f"primary pairs {len(primary_pairs)} < required {min_pairs}")
    for i in range(1, len(primary_orders)):
        if primary_orders[i] == primary_orders[i - 1]:
            errors.append("primary pair execution order does not alternate")
            break
    median_imp = _median(primary_improvements)
    same_dir = sum(1 for v in primary_improvements if v > 0)
    primary_pass = False
    if median_imp is not None and len(primary_improvements) >= min_pairs:
        same_ok = same_dir >= math.ceil(2 * len(primary_improvements) / 3)
        threshold_ok = median_imp >= threshold_pct
        primary_pass = threshold_ok and same_ok
        if not threshold_ok:
            errors.append(f"primary median improvement {median_imp:.3f}% < required {threshold_pct:.3f}%")
        if not same_ok:
            errors.append(f"primary pair direction consistency {same_dir}/{len(primary_improvements)} below 2/3")
    primary_out = {
        "metric": primary_metric, "maximize": maximize, "thresholdPct": threshold_pct,
        "minPairs": min_pairs, "pairCount": len(primary_pairs),
        "pairImprovementPct": primary_improvements, "medianImprovementPct": median_imp,
        "sameDirectionCount": same_dir, "orders": primary_orders, "pass": primary_pass,
    }
    subset_pass = not errors and set(runs) == expected
    coverage = {
        "planned": len(planned), "included": len(expected), "validated": len(runs),
        "fraction": len(runs) / len(planned) if planned else 0,
        "excludedPlanned": sorted(planned & set(excluded)),
        "missingOrInvalid": sorted(planned - set(runs)),
        "complete": bool(planned) and planned == set(runs),
    }
    if not coverage["complete"]:
        errors.append(f"original plan incomplete: {len(runs)}/{len(planned)} validated")
    # Anti-regression thresholds.
    anti_cfg = experiment.get("antiRegression") or {}
    checks = anti_cfg.get("checks") or []
    anti_results = []
    anti_scenarios = anti_cfg.get("requiredScenarios") or []
    pair_by_scenario = {}
    for p in pair_results:
        if "error" in p:
            continue
        pair_by_scenario.setdefault((p["build"], p["scenario"], p["mode"], p["window"]), []).append(p)
    evaluated = set()
    missing_metrics = []
    optional_metrics = []
    for key, plist in sorted(pair_by_scenario.items()):
        for check_idx, chk in enumerate(checks):
            metric = chk.get("metric")
            if not metric:
                raise ValueError("antiRegression check missing metric")
            scenarios = chk.get("scenarios")
            if scenarios is not None and key[1] not in scenarios:
                continue
            mode = chk.get("mode")
            if mode is not None and key[2] != mode:
                continue
            window = chk.get("window")
            if window is not None and key[3] != window:
                continue
            evaluated.add(check_idx)
            vals = []
            missing = []
            for p in sorted(plist, key=lambda x: x["pairId"]):
                d = p["diffs"].get(metric)
                if not d or _finite(d.get("pct")) is None:
                    missing.append(p["pairId"])
                else:
                    vals.append((p["pairId"], d["pct"]))
            if missing:
                optional = not vals and chk.get("required") is False and bool(chk.get("notApplicableReason"))
                gap = {"build": key[0], "scenario": key[1], "mode": key[2], "window": key[3],
                       "metric": metric, "pairIds": missing}
                if optional:
                    optional_metrics.append(dict(gap, reason=chk["notApplicableReason"]))
                else:
                    missing_metrics.append(gap)
                    errors.append(f"required anti-regression metric {metric} missing for {key} pairs {missing}")
                if not vals:
                    continue
            med = _median([v for _, v in vals])
            violations = []
            for pid, pct in vals:
                if chk.get("direction", "minimize") == "maximize":
                    if pct < -float(chk.get("maxDecreasePct", 3.0)):
                        violations.append({"pairId": pid, "pct": pct})
                else:
                    if pct > float(chk.get("maxIncreasePct", 5.0)):
                        violations.append({"pairId": pid, "pct": pct})
            median_violation = False
            if med is not None:
                if chk.get("direction", "minimize") == "maximize":
                    median_violation = med < -float(chk.get("maxDecreasePct", 3.0))
                else:
                    median_violation = med > float(chk.get("maxIncreasePct", 5.0))
            ok = not missing
            if violations:
                if len(vals) < 3:
                    ok = False
                    errors.append(f"anti-regression suspected {key[1]}/{metric}: {len(vals)} pair(s) exceed threshold; expand to >=3 pairs")
                elif median_violation:
                    ok = False
                    errors.append(f"anti-regression {key[1]}/{metric}: median change {med:.3f}% exceeds threshold")
                else:
                    warnings.append(f"anti-regression single-pair variation {key[1]}/{metric}")
            anti_results.append({
                "build": key[0], "scenario": key[1], "mode": key[2], "window": key[3], "metric": metric,
                "pairCount": len(vals), "pairPct": vals, "medianPct": med,
                "violations": violations, "pass": ok,
            })
    for idx, chk in enumerate(checks):
        if idx not in evaluated:
            errors.append(f"antiRegression check matches no measured group: {chk['metric']}")
    for sc in anti_scenarios:
        if not any(p["scenario"] == sc for p in pair_results if "error" not in p):
            errors.append("missing anti-regression scenario " + str(sc))
    result = {
        "schema": SCHEMA_RESULT, "name": experiment.get("name"),
        "pass": not errors, "errors": errors, "warnings": warnings,
        "planCoverage": coverage, "validatedSubsetPass": subset_pass,
        "missingMetrics": missing_metrics, "notApplicableMetrics": optional_metrics,
        "runCount": len(runs), "expectedRunIds": sorted(expected),
        "excludedRunIds": sorted(excluded), "processes": [
            {k: r[k] for k in ("runId", "relPath", "build", "scenario", "mode", "window", "productId",
                               "productVersion", "productSha256", "probeSha256", "pid", "startedUtc", "exitedUtc",
                               "metrics")}
            for r in sorted(runs.values(), key=lambda x: x["runId"])],
        "pairs": pair_results, "primary": primary_out, "antiRegression": anti_results,
        "guard": guard,
        "thresholds": {"primary": primary_cfg, "antiRegression": checks},
    }
    return result


def write_markdown(result, path):
    lines = ["# Titan Worlds 1.1.5 paired comparison", "",
             "Result: **" + ("PASS" if result["pass"] else "FAIL") + "**", "",
             "Primary: " + json.dumps(result["primary"], ensure_ascii=False), ""]
    if result["errors"]:
        lines += ["## Errors", ""] + ["- " + e for e in result["errors"]] + [""]
    lines += ["", "## Coverage", "",
              "Original plan: " + json.dumps(result["planCoverage"], sort_keys=True),
              "Validated subset: " + str(result["validatedSubsetPass"]),
              "Missing metrics: " + json.dumps(result["missingMetrics"], sort_keys=True),
              "N/A: " + json.dumps(result["notApplicableMetrics"], sort_keys=True)]
    if result["warnings"]:
        lines += ["## Warnings", ""] + ["- " + w for w in result["warnings"]] + [""]
    lines += ["## Pairs", "", "| Pair | Kind | Scenario | Mode | Base | Candidate | TPS base | TPS cand | TPS diff % | P95 base | P95 cand | P95 diff % | Order |",
              "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |"]
    for p in result["pairs"]:
        if "error" in p:
            lines.append(f"| {p.get('pairId')} | error | {p.get('error')} |" + " |" * 9)
            continue
        d = p["diffs"]
        def pv(k):
            x = d.get(k)
            return "" if x is None else f"{x['pct']:.3f}" if x.get("pct") is not None else f"abs {x['absolute']}"
        bm = p["baseMadeMetrics"]
        cm = p["candidateMetrics"]
        lines.append(f"| {p['pairId']} | {p.get('kind')} | {p['scenario']} | {p['mode']} | {p['base']} | {p['candidate']} | "
                     f"{bm.get('tps',0):.4f} | {cm.get('tps',0):.4f} | {pv('tps')} | "
                     f"{bm.get('frame_p95_ms',0):.3f} | {cm.get('frame_p95_ms',0):.3f} | {pv('frame_p95_ms')} | {','.join(p.get('executionOrder', []))} |")
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--root", required=True)
    p.add_argument("--plan", action="append", required=True)
    p.add_argument("--experiment", required=True)
    p.add_argument("--product-manifest", required=True)
    p.add_argument("--probe-manifest")
    p.add_argument("--output")
    p.add_argument("--markdown")
    args = p.parse_args(argv)
    plans = [V.load_json(x) for x in args.plan]
    experiment = V.load_json(args.experiment)
    result = analyze(args.root, plans, experiment, args.product_manifest, args.probe_manifest)
    if args.output:
        with open(args.output, "w", encoding="utf-8") as f:
            json.dump(result, f, indent=2, allow_nan=False)
    if args.markdown:
        write_markdown(result, args.markdown)
    print(json.dumps({"pass": result["pass"], "errors": result["errors"], "warnings": result["warnings"],
                      "primary": result["primary"]}, ensure_ascii=False, indent=2))
    return 0 if result["pass"] else 1


if __name__ == "__main__":
    sys.exit(main())
