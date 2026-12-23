#!/usr/bin/env python3
"""Summarize phase-1 raw run directories into sanitized JSON/Markdown.

Uses only the Python standard library and perf115_analysis.py. Raw paths are
never written to the JSON/Markdown output; runs are identified by RunId only.
"""
from __future__ import annotations

import argparse
import glob
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import perf115_analysis as A


def excluded_ids(root):
    p = os.path.join(root, "excluded-runs.json")
    if os.path.isfile(p):
        try:
            return set(A.read_json(p).keys())
        except Exception:
            return set()
    return set()


def find_runs(root):
    dirs = []
    excluded = excluded_ids(root)
    for p in glob.glob(os.path.join(root, "*", "*", "*", "run-probe-report.json")):
        d = os.path.dirname(p)
        try:
            rep = A.read_json(p)
        except Exception:
            continue
        rid = rep.get("runId", "")
        if not any(rid.startswith(pref) for pref in ("core-", "b-", "c-", "d-", "e-", "f-", "diag-", "save-")):
            continue
        if rid in excluded:
            continue
        dirs.append((rid, d, rep))
    dirs.sort(key=lambda x: x[0])
    return dirs


def group_core(items):
    groups = {}
    for rid, d, rep in items:
        if not rid.startswith("core-"):
            continue
        cfg = rep.get("config") or {}
        key = (str(rep.get("scenario")), str(rep.get("mode")), str(cfg.get("requestedWorkers")),
               str(cfg.get("width", cfg.get("expectedWidth"))), str(cfg.get("height", cfg.get("expectedHeight"))), str(cfg.get("cameraPreset")))
        groups.setdefault(key, []).append(d)
    out = {}
    comparisons = {}
    for key, dirs in sorted(groups.items()):
        agg = A.aggregate_runs(dirs)
        gkey = "|".join(key)
        arm = next(iter(agg["arms"].values())) if len(agg["arms"]) == 1 else None
        out[gkey] = {"group": list(key), "processCount": agg.get("processCount"), "windowCount": agg.get("windowCount"),
                     "pass": agg.get("pass"), "errors": agg.get("errors"), "median": arm["median"] if arm else None,
                     "range": arm["range"] if arm else None,
                     "runs": [{"runId": s.get("runId"), "processMedian": s.get("processMedian"),
                               "windows": s.get("windowsRaw"), "load": s.get("load"), "world": s.get("world"),
                               "validation": s.get("validation")} for s in agg.get("summaries", [])],
                     "armFull": arm}
    # M0 vs M1 probe overhead comparisons for each scenario
    scenarios = sorted({k[0] for k in groups})
    for scen in scenarios:
        m0 = [d for k, ds in groups.items() if k[0] == scen and k[1] == "M0" and k[2] == "15" and k[3] == "3840" and k[4] == "2160" for d in ds]
        m1 = [d for k, ds in groups.items() if k[0] == scen and k[1] == "M1" and k[2] == "15" and k[3] == "3840" and k[4] == "2160" for d in ds]
        if m0 and m1:
            comparisons[scen] = A.compare_arms(m0, m1, "M0", "M1")
    return out, comparisons


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--root", required=True)
    p.add_argument("--output", required=True)
    p.add_argument("--markdown")
    args = p.parse_args()
    items = find_runs(args.root)
    core, overhead = group_core(items)
    extra = {}
    for rid, d, rep in items:
        if rid.startswith(("b-", "c-", "d-", "e-", "f-", "diag-", "save-")):
            s = A.summarize_run(d)
            extra[rid] = {
                "scenario": rep.get("scenario"), "mode": rep.get("mode"), "build": rep.get("build"),
                "config": {k: (rep.get("config") or {}).get(k) for k in
                           ("requestedWorkers", "width", "height", "expectedWidth", "expectedHeight",
                            "cameraPreset", "feedMode", "checkPlan",
                            "checkIntervalTicks", "saveSlot", "expectColdLoad", "diagnosticSmeltConflict",
                            "disableNativeCounters", "disableMetricRead", "disableResources")},
                "valid": s.get("valid"), "validation": s.get("validation"),
                "processMedian": s.get("processMedian"),
                "windows": s.get("windowsRaw"),
                "load": s.get("load"), "save": s.get("save"), "coldLoad": s.get("coldLoad"),
                "world": s.get("world"),
                "feedCount": len(((rep.get("feedSummary") or {}).get("records") or [])),
                "checkpointRows": len(rep.get("checkpoints") or []),
                "checkSum": rep.get("checkSum"),
            }
    result = {
        "schema": "titanworlds-perf115-summary-v1",
        "runCount": len(items),
        "coreGroups": core,
        "overheadM0vsM1": overhead,
        "otherRuns": extra,
    }
    with open(args.output, "w", encoding="utf-8") as f:
        json.dump(result, f, indent=2)
    if args.markdown:
        lines = ["# Phase 1 summary", "", "## Core groups (median of process medians)", "",
                 "| Scenario | Mode | Requested workers | Window | FPS | TPS | Frame P50 | Frame P95 | Frame P99 | Max frame | Tick P50 | Facility | Power | Transport | Scenario |",
                 "| --- | --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"]
        def fm(d, k):
            v = d.get(k)
            return f"{v:.3f}" if isinstance(v, (int, float)) and not isinstance(v, bool) else "-"
        for key, g in sorted(core.items()):
            m = g.get("median") or {}
            lines.append(f"| {g['group'][0]} | {g['group'][1]} | {g['group'][2]} | {g['group'][3]}x{g['group'][4]} | "
                         f"{fm(m,'fps')} | {fm(m,'tps')} | {fm(m,'frame_p50_ms')} | {fm(m,'frame_p95_ms')} | "
                         f"{fm(m,'frame_p99_ms')} | {fm(m,'frame_max_ms')} | {fm(m,'tick_ms')} | "
                         f"{fm(m,'w_FactoryFacility_median_ms')} | {fm(m,'w_FactoryPowerSystem_median_ms')} | "
                         f"{fm(m,'w_FactoryTransport_median_ms')} | {fm(m,'m_Scenario_median_ms')} |")
        lines += ["", "## M0 vs M1 probe overhead flags", ""]
        for scen, cmp in sorted(overhead.items()):
            lines.append(f"- {scen}: " + ("; ".join(cmp.get("flags", [])) or "within thresholds") +
                         f" (TPS {cmp.get('metrics',{}).get('tps',{}).get('pctDiff',0):+.3f}%, "
                         f"P95 {cmp.get('metrics',{}).get('frame_p95_ms',{}).get('pctDiff',0):+.3f}%)")
        with open(args.markdown, "w", encoding="utf-8") as f:
            f.write("\n".join(lines) + "\n")
    print(json.dumps({"runs": len(items), "coreGroups": len(core), "overhead": list(overhead.keys())}))


if __name__ == "__main__":
    main()
