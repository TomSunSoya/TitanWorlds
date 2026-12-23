#!/usr/bin/env python3
"""Offline, path-independent phase-1 sanitized report/evidence generator.

Reads an isolated raw root (read-only), validates runs with the revision-4
strict validator, checks the complete expected run-ID set from explicit plans
and writes sanitized JSON evidence + Markdown. No machine paths, raw saves, or
game files are written to the outputs.
"""
from __future__ import annotations

import argparse
import csv
import glob
import hashlib
import json
import os
import sys
from collections import defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import perf115_analysis as A
import perf115_validation_v2 as V

REQUIRED_PREFIXES = ("core-", "b-", "c-", "d-", "e-", "f-", "diag-", "save-", "r4-")


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def strip_paths(obj):
    if isinstance(obj, dict):
        out = {}
        for k, v in obj.items():
            kl = str(k).lower()
            if "path" in kl or kl in ("expectedgameroot", "expectedprofiledir", "profile",
                                      "documentfolder", "realoptionsfile", "profile", "user"):
                continue
            out[k] = strip_paths(v)
        return out
    if isinstance(obj, list):
        return [strip_paths(x) for x in obj]
    if isinstance(obj, str) and (":\\" in obj or ":/" in obj or "\\Users\\" in obj):
        return "[redacted-path]"
    return obj


def compact_world(w):
    if not isinstance(w, dict):
        return w
    return {k: w.get(k) for k in ("totalEntitiesLoaded", "factoryCount", "loadedFactories", "gameTick",
                                  "gameTime", "sandbox", "running", "local")}


RAW_NAMES = ["run-probe-report.json", "identity.json", "process-exited.json", "launch.json",
             "options-readback.json", "plan-entry-source.json", "probe-config.ini", "m2-checkpoints.csv",
             "m2-scans.csv", "m2-components.csv", "saved-fingerprint.json", "cold-load-fingerprint.json",
             "expected-saved-fingerprint.json", "inspect.json", "prefabs.json", "process-resources.csv",
             "Player.log", "BepInEx-LogOutput.log"]


def raw_digest(run_dir):
    out = {}
    names = set(RAW_NAMES)
    for pat in ("*.frames.csv", "*.ticks.csv", "*.resources.csv"):
        names.update(os.path.basename(p) for p in glob.glob(os.path.join(run_dir, pat)))
    for name in sorted(names):
        p = os.path.join(run_dir, name)
        if os.path.isfile(p):
            out[name] = {"bytes": os.path.getsize(p), "sha256": sha256(p)}
    return out


def process_resources(run_dir):
    p = os.path.join(run_dir, "process-resources.csv")
    if not os.path.isfile(p):
        return None
    rows = []
    with open(p, encoding="utf-8") as f:
        for r in csv.DictReader(f):
            try:
                rows.append({k: float(v) if str(v).strip() != "" else None for k, v in r.items()})
            except ValueError:
                pass
    if not rows:
        return None
    dur = rows[-1].get("offset_ms")
    cpu = rows[-1].get("cpu_ms_total")
    return {"samples": len(rows), "durationMs": dur,
            "peakWorkingSetBytes": max((r.get("working_set_bytes") or 0) for r in rows),
            "peakPeakWorkingSetBytes": max((r.get("peak_working_set_bytes") or 0) for r in rows),
            "peakPrivateBytes": max((r.get("private_bytes") or 0) for r in rows),
            "lastCpuMs": cpu,
            "avgCoreEquivFullRun": (cpu / dur) if cpu is not None and dur else None}


def longest_frames(run_dir, report):
    best = None
    frames_total = 0
    windows = report.get("windows") if isinstance(report, dict) else None
    if not isinstance(windows, list):
        return None, 0
    for w in windows:
        name = w.get("name")
        if not isinstance(name, str):
            continue
        p = os.path.join(run_dir, name + ".frames.csv")
        if not os.path.isfile(p):
            continue
        try:
            with open(p, newline="", encoding="utf-8-sig") as f:
                rows = list(csv.DictReader(f))
        except Exception:
            continue
        for i, r in enumerate(rows):
            frames_total += 1
            iv = V._parse_float(r.get("interval_ms"))
            if iv is None or not V.math.isfinite(iv):
                continue
            if best is None or iv > best["intervalMs"]:
                best = {"runId": report.get("runId"), "window": name, "frameIndex": i,
                        "frameTimeMs": V._parse_float(r.get("time_ms")),
                        "intervalMs": iv, "ticksInFrame": V._parse_int(r.get("ticks_in_frame")) or 0,
                        "event": (r.get("event") or "").strip()}
    return best, frames_total


def m2_summary(run_dir, report):
    p = os.path.join(run_dir, "m2-checkpoints.csv")
    scans_p = os.path.join(run_dir, "m2-scans.csv")
    if not os.path.isfile(p) and not os.path.isfile(scans_p):
        return None
    rows = []
    if os.path.isfile(p):
        with open(p, newline="", encoding="utf-8-sig") as f:
            rows = list(csv.DictReader(f))
    scans = []
    if os.path.isfile(scans_p):
        with open(scans_p, newline="", encoding="utf-8-sig") as f:
            scans = list(csv.DictReader(f))
    timeline = []
    for r in rows:
        power = {}
        for k in ("power_required", "power_energy_required", "power_energy_served",
                  "power_energy_capacity", "power_energy_stored"):
            v = V._parse_float(r.get(k))
            if v is not None and V.math.isfinite(v):
                power[k] = v
                if k != "power_energy_stored":
                    power[k + "_w"] = v * 60.0
        # Keep only clear, bounded scanner fields; never multiply energyStored.
        item = {
            "tick": V._parse_int(r.get("tick")), "planetId": V._parse_int(r.get("planet_id")),
            "kind": r.get("kind"), "phase": r.get("phase"), "scanId": V._parse_int(r.get("scan_id")),
            "index": V._parse_int(r.get("index")),
            "entities": V._parse_int(r.get("entities")) or 0,
            "assemblers": V._parse_int(r.get("assemblers")) or 0,
            "active": V._parse_int(r.get("active")) or 0,
            "belts": V._parse_int(r.get("belts")) or 0,
            "inserters": V._parse_int(r.get("inserters")) or 0,
            "stations": V._parse_int(r.get("stations")) or 0,
            "shipsInTransit": V._parse_int(r.get("ships_in_transit")) or 0,
            "storageBoxes": V._parse_int(r.get("storage_boxes")) or 0,
            "recipes": r.get("recipes"), "cycles": V._parse_int(r.get("cycles")) or 0,
            "servedSum": V._parse_int(r.get("served_sum")) or 0,
            "producedSum": V._parse_int(r.get("produced_sum")) or 0,
            "needsSum": V._parse_int(r.get("needs_sum")) or 0,
            "power": power,
            "stationStorage": r.get("station_storage"), "boxStorage": r.get("box_storage"),
            "boxSlots": V._parse_int(r.get("box_slots")) or 0,
            "assemblerBuffers": r.get("assembler_buffers"),
            "fingerprint": r.get("fingerprint"),
        }
        for extra in ("box_capacity", "box_used_slots", "box_free_slots", "box_slot_detail",
                      "station_slot_detail", "station_in_transit_items", "assembler_buffers_by_recipe",
                      "belt_items", "inserter_items", "structure_fingerprint",
                      "connections_fingerprint", "tickcheck_fingerprint",
                      "box_slot_detail", "station_demand", "station_supply", "inventory_notes"):
            if extra in r:
                item[extra] = r.get(extra)
        timeline.append(item)
    return {"tickCount": len({x["tick"] for x in timeline}), "rowCount": len(rows),
            "scanCount": len(scans), "scans": scans, "timeline": timeline}


def _load_json_input(path, errors, label):
    if path is None:
        errors.append(f"missing required input: {label}")
        return None
    if isinstance(path, dict):
        return path
    if not isinstance(path, str) or not os.path.isfile(path):
        errors.append(f"missing/unreadable input {label}")
        return None
    try:
        return V.load_json(path)
    except Exception as e:
        errors.append(f"invalid input {label}: {type(e).__name__}")
        return None


def _validate_probe_builds(obj, errors):
    if obj is None:
        return None
    if isinstance(obj, list):
        out = []
        for item in obj:
            v = _validate_probe_builds(item, errors)
            if v is not None:
                out.append(v)
        return out
    if not isinstance(obj, dict):
        errors.append("probeBuilds input must be an object")
        return None
    if obj.get("schema") != V.PROBE_MANIFEST_SCHEMA:
        errors.append("probeBuilds schema mismatch")
    if obj.get("algorithm") != V.PROBE_SOURCE_ALGORITHM:
        errors.append("probeBuilds algorithm mismatch")
    if not V._check_hex(obj.get("sourceCommit"), 40) or not V._check_hex(obj.get("sourceSha256"), 64):
        errors.append("probeBuilds source identity invalid")
    if not obj.get("sdkVersion") or not obj.get("buildArgs"):
        errors.append("probeBuilds sdk/buildArgs missing")
    builds = obj.get("builds")
    if not isinstance(builds, dict) or not builds:
        errors.append("probeBuilds no builds")
    else:
        for bid, b in builds.items():
            if not isinstance(b, dict):
                errors.append(f"probeBuilds {bid} invalid")
                continue
            labels = b.get("builds")
            if not isinstance(labels, list) or not labels:
                errors.append(f"probeBuilds {bid} missing independent build labels")
                continue
            hs = {x.get("dllSha256") for x in labels if isinstance(x, dict)}
            if len(hs) != 1 or not V._check_hex(next(iter(hs)), 64) or str(b.get("dllSha256", "")).lower() != str(next(iter(hs))).lower():
                errors.append(f"probeBuilds {bid} rebuild hashes disagree")
    return strip_paths(obj)


def _validate_legacy_revalidation(obj, errors):
    if obj is None:
        return None
    if not isinstance(obj, dict):
        errors.append("legacyRevalidation input must be an object")
        return None
    for key in ("schema", "runCount", "validCount", "invalid"):
        if key not in obj:
            errors.append(f"legacyRevalidation missing {key}")
    rc = V._parse_int(obj.get("runCount"))
    vc = V._parse_int(obj.get("validCount"))
    inv = obj.get("invalid")
    if rc is None or vc is None or not isinstance(inv, list):
        errors.append("legacyRevalidation counts invalid")
    elif vc + len(inv) != rc:
        errors.append("legacyRevalidation counts do not add up")
    return strip_paths(obj)


def _validate_historical(obj, errors):
    if obj is None:
        return None
    if not isinstance(obj, dict):
        errors.append("historical input must be an object")
        return None
    if obj.get("schema") != "titanworlds-perf115-history-v1":
        errors.append("historical schema mismatch")
    if obj.get("pass") is not True:
        errors.append("historical recompute pass is not true")
    if obj.get("errors"):
        errors.append("historical recompute has errors")
    arms = obj.get("arms")
    if not isinstance(arms, dict) or not arms:
        errors.append("historical recompute has no arms")
    compact = {
        "schema": obj.get("schema"), "method": obj.get("method"),
        "arms": {k: {"median": v.get("median"), "range": v.get("range"),
                     "processCount": v.get("processCount"),
                     "windowCount": v.get("windowCount"),
                     "expectedMedian": v.get("expectedMedian"),
                     "medianDeltaFromExpected": v.get("medianDeltaFromExpected"),
                     "recomputePass": v.get("recomputePass")}
                 for k, v in (arms or {}).items() if isinstance(v, dict)},
        "observations": obj.get("observations"),
        "independentCheck": obj.get("independentCheck"),
        "warnings": obj.get("warnings"), "errors": obj.get("errors"), "pass": obj.get("pass"),
    }
    return strip_paths(compact)


def _load_plans(plan_inputs, root, errors):
    """Return list of canonical plan dicts + signatures."""
    plans = []
    for item in plan_inputs or []:
        obj = item
        if isinstance(item, str):
            if not os.path.isfile(item):
                errors.append("plan input missing")
                continue
            try:
                obj = V.load_json(item)
            except Exception as e:
                errors.append(f"plan input invalid: {type(e).__name__}")
                continue
        try:
            can = V.canonical_plan(obj)
            sig = V.plan_signature(obj)
            plans.append({"canonical": can, "signature": sig, "runIds": [r["runId"] for r in can["runs"]],
                          "raw": obj})
        except Exception as e:
            errors.append(f"plan invalid: {e}")
    return plans


def _ts_close(a, b, tol=1e-3):
    try:
        return abs(V._parse_iso(a) - V._parse_iso(b)) <= tol
    except Exception:
        return False


def build_guard_audit(root, run_dirs, expected_ids, excl):
    """Audit every launch's guard receipt/tail without inventing missing receipts."""
    chain_errors = []
    receipt_dir = os.path.join(root, "setup", "guard-receipts")
    receipts = []
    for rp in sorted(glob.glob(os.path.join(receipt_dir, "*.json"))):
        rel = os.path.relpath(rp, root).replace(os.sep, "/")
        try:
            obj = V.load_json(rp)
        except Exception as e:
            chain_errors.append(f"guard receipt {os.path.basename(rp)} unreadable: {type(e).__name__}")
            continue
        if not isinstance(obj, dict):
            chain_errors.append(f"guard receipt {os.path.basename(rp)} not object")
            continue
        receipts.append({"path": rel, "name": os.path.basename(rp), "obj": obj})
    def _start_key(rec):
        try:
            return V._parse_iso(rec["obj"].get("guardBatchStartUtc"))
        except Exception:
            return float("inf")
    receipts.sort(key=lambda r: (_start_key(r), r["name"]))
    prev = None
    exit_index = {}
    receipt_by_batch = {}
    receipt_by_path = {}
    receipt_exits = []
    seen_exit_pids = {}
    for rec in receipts:
        g = rec["obj"]
        bid = str(g.get("batchId") or "")
        if bid in receipt_by_batch:
            chain_errors.append(f"duplicate guard receipt batchId {bid}")
        receipt_by_batch[bid] = {"receipt": g, "path": rec["path"]}
        receipt_by_path[rec["path"]] = {"receipt": g, "path": rec["path"]}
        if g.get("schema") != V.GUARD_SCHEMA:
            chain_errors.append(f"guard receipt {rec['name']} schema mismatch")
        if os.path.splitext(rec["name"])[0] != bid:
            chain_errors.append(f"guard receipt {rec['name']} batchId mismatch")
        if g.get("before") != g.get("endGuard") or g.get("before") != g.get("after"):
            chain_errors.append(f"guard receipt {bid} real options state changed")
        if g.get("remainingProcesses") != 0:
            chain_errors.append(f"guard receipt {bid} remainingProcesses {g.get('remainingProcesses')} != 0")
        exits = g.get("exits") if isinstance(g.get("exits"), list) else []
        if V._parse_int(g.get("processedRuns")) != len(exits):
            chain_errors.append(f"guard receipt {bid} processedRuns != exits count")
        prev_id, prev_hash, prev_end = g.get("previousBatchId"), g.get("previousBatchAfterHash"), g.get("previousBatchEndUtc")
        if prev is None:
            if prev_id not in (None, "") or prev_hash not in (None, "") or prev_end not in (None, ""):
                chain_errors.append(f"guard receipt {bid} previous fields present on first batch")
        else:
            pg = prev["obj"]
            if prev_id != pg.get("batchId"):
                chain_errors.append(f"guard receipt {bid} previousBatchId mismatch")
            if str(prev_hash or "") != str((pg.get("after") or {}).get("sha256", "")):
                chain_errors.append(f"guard receipt {bid} previousBatchAfterHash mismatch")
            if not _ts_close(prev_end, pg.get("guardBatchEndUtc")):
                chain_errors.append(f"guard receipt {bid} previousBatchEndUtc mismatch")
            if not _safe_le(prev_end, g.get("guardBatchStartUtc")):
                chain_errors.append(f"guard receipt {bid} overlaps previous batch")
        try:
            bstart = V._parse_iso(g.get("guardBatchStartUtc"))
            bend = V._parse_iso(g.get("guardBatchEndUtc"))
            if bend < bstart:
                chain_errors.append(f"guard receipt {bid} batch end before start")
        except Exception:
            chain_errors.append(f"guard receipt {bid} bad batch timestamps")
            bstart = bend = None
        prev_ids = []
        for e in exits:
            if not isinstance(e, dict):
                chain_errors.append(f"guard receipt {bid} exit not object")
                continue
            rid = e.get("runId")
            if rid in exit_index:
                chain_errors.append(f"guard receipt {bid} duplicate exit runId {rid}")
            exit_index[rid] = {"receipt": g, "exit": e, "path": rec["path"]}
            receipt_exits.append((rid, e, rec["path"], bid))
            pid = e.get("pid")
            if pid in seen_exit_pids:
                chain_errors.append(f"guard receipt duplicate exit pid {pid} ({seen_exit_pids[pid]} and {rid})")
            seen_exit_pids[pid] = rid
            prev_ids.append(rid)
            try:
                st = V._parse_iso(e.get("startedUtc"))
                en = V._parse_iso(e.get("exitedUtc"))
                if bstart is not None and st < bstart:
                    chain_errors.append(f"guard receipt {bid} exit {rid} started before batch start")
                if bend is not None and en > bend:
                    chain_errors.append(f"guard receipt {bid} exit {rid} exited after batch end")
                if bend is not None and (bend - en) < 119.999:
                    chain_errors.append(f"guard receipt {bid} exit {rid} tail {(bend - en):.3f}s below 120s")
            except Exception:
                chain_errors.append(f"guard receipt {bid} exit {rid} bad timestamps")
        if g.get("cancelled") not in (False, True):
            chain_errors.append(f"guard receipt {bid} cancelled invalid")
        prev = rec
    rows = []
    for rid in sorted(run_dirs):
        d = run_dirs[rid][0]
        category = "selected" if rid in expected_ids else ("excluded" if rid in excl else "undeclared")
        launch_p = os.path.join(d, "launch.json")
        exit_p = os.path.join(d, "process-exited.json")
        launch = None
        exit_obj = None
        if os.path.isfile(launch_p):
            try:
                launch = V.load_json(launch_p)
            except Exception:
                launch = None
        if not isinstance(launch, dict):
            launch = None
        if os.path.isfile(exit_p):
            try:
                exit_obj = V.load_json(exit_p)
            except Exception:
                exit_obj = None
        exit_file_present = os.path.isfile(exit_p)
        exit_valid = isinstance(exit_obj, dict)
        if not exit_valid:
            exit_obj = None
        hit = exit_index.get(rid)
        gexit = hit["exit"] if hit else None
        grec = hit["receipt"] if hit else None
        rec_path = hit["path"] if hit else None
        if grec is None and launch is not None:
            lr_path = str(launch.get("guardReceipt") or "").replace("\\", "/")
            l_bid = str(launch.get("batchId") or "")
            found = receipt_by_path.get(lr_path) or receipt_by_batch.get(l_bid)
            if found is not None:
                grec = found["receipt"]
                rec_path = found["path"]
        tail = None
        tail_ok = False
        if gexit is not None and grec is not None:
            try:
                tail = V._parse_iso(grec.get("guardBatchEndUtc")) - V._parse_iso(gexit.get("exitedUtc"))
                tail_ok = tail >= 119.999
            except Exception:
                tail = None
        mismatch = []
        protection = []
        if launch is not None:
            if grec is not None:
                if launch.get("batchId") != grec.get("batchId"):
                    mismatch.append("batchId")
                if str(launch.get("guardReceipt") or "").replace("\\", "/") != rec_path:
                    mismatch.append("guardReceipt")
            if gexit is not None:
                if launch.get("pid") != gexit.get("pid"):
                    mismatch.append("pid")
                if gexit.get("runId") != rid:
                    mismatch.append("runId")
                if not _ts_close(launch.get("startedUtc"), gexit.get("startedUtc")):
                    mismatch.append("startedUtc")
                if rec_path is None:
                    mismatch.append("guardReceipt")
            if exit_obj is not None:
                if exit_obj.get("runId") != rid:
                    mismatch.append("exitRunId")
                if exit_obj.get("pid") != (gexit or {}).get("pid") or exit_obj.get("pid") != launch.get("pid"):
                    mismatch.append("exitPid")
                if not _ts_close(exit_obj.get("startedUtc"), launch.get("startedUtc")):
                    mismatch.append("exitStartedUtc")
                if gexit is not None and not _ts_close(exit_obj.get("exitedUtc"), gexit.get("exitedUtc")):
                    mismatch.append("exitedUtc")
                if exit_obj.get("batchId") != launch.get("batchId"):
                    mismatch.append("exitBatchId")
                if exit_obj.get("guardReceipt") != launch.get("guardReceipt"):
                    mismatch.append("exitGuardReceipt")
                if gexit is not None:
                    for key in ("exitCode", "optionsMatch", "remainingProcessesAtExit", "cancelled", "timedOut"):
                        if exit_obj.get(key) != gexit.get(key):
                            protection.append(f"exit-receipt-{key}")
        if gexit is not None:
            if gexit.get("optionsMatch") is not True:
                protection.append("optionsMatch")
            if gexit.get("remainingProcessesAtExit") != 0:
                protection.append("remainingProcessesAtExit")
            if gexit.get("cancelled") is not False:
                protection.append("cancelled")
            if gexit.get("timedOut") is not False:
                protection.append("timedOut")
            if gexit.get("error") not in (None, ""):
                protection.append("exitError")
            if exit_obj is not None and exit_obj.get("error") not in (None, ""):
                protection.append("exit-receipt-error")
        if launch is None:
            state = "no-launch-json"
        elif not exit_file_present:
            state = "missing-exit-receipt"
        elif not exit_valid:
            state = "unreadable-exit-receipt"
        elif gexit is None:
            state = "guard-exit-missing"
        elif mismatch:
            state = "identity-mismatch"
        elif protection:
            state = "guard-state-failed"
        elif not tail_ok:
            state = "tail-short"
        else:
            state = "verified"
        rows.append({
            "runId": rid, "category": category,
            "launchPresent": launch is not None,
            "guardExitPresent": gexit is not None,
            "exitReceiptPresent": exit_valid,
            "exitReceiptFilePresent": exit_file_present,
            "pid": (gexit or {}).get("pid") if gexit else (launch or {}).get("pid"),
            "batchId": ((grec or {}).get("batchId") if grec else (launch or {}).get("batchId")),
            "exitedUtc": (gexit or {}).get("exitedUtc"),
            "exitCode": (gexit or {}).get("exitCode") if gexit else (exit_obj or {}).get("exitCode"),
            "optionsMatch": (gexit or {}).get("optionsMatch") if gexit else (exit_obj or {}).get("optionsMatch"),
            "remainingProcessesAtExit": (gexit or {}).get("remainingProcessesAtExit") if gexit else (exit_obj or {}).get("remainingProcessesAtExit"),
            "timedOut": (gexit or {}).get("timedOut") if gexit else (exit_obj or {}).get("timedOut"),
            "exitCancelled": (gexit or {}).get("cancelled") if gexit else (exit_obj or {}).get("cancelled"),
            "exitError": (gexit or {}).get("error") if gexit else (exit_obj or {}).get("error"),
            "tailSeconds": round(tail, 6) if tail is not None else None,
            "tailSatisfied": bool(tail_ok),
            "guardVerified": state == "verified",
            "batchError": bool(grec.get("error") not in (None, "")) if grec else None,
            "batchCancelled": bool(grec.get("cancelled")) if grec else None,
            "state": state, "mismatch": mismatch, "protection": protection,
            "note": ("historical missing exit receipt; not reconstructed" if state == "missing-exit-receipt" else
                     ("failed batch; guard tail verified" if state == "verified" and grec and grec.get("error") not in (None, "") else
                      ("guard protection failed" if state == "guard-state-failed" else ""))),
        })
    launches = [r for r in rows if r["launchPresent"]]
    exit_receipts = [r for r in rows if r["exitReceiptPresent"]]
    guarded = [r for r in rows if r["guardExitPresent"]]
    verifiable = [r for r in rows if r["guardExitPresent"] and r["tailSeconds"] is not None]
    selected = [r for r in rows if r["category"] == "selected"]
    selected_unverified = [r["runId"] for r in selected if not r["guardVerified"]]
    # Reconcile every guard-receipt exit against run directories, launches and exit receipts.
    unmatched_receipt_exits = []
    for rid, e, rec_path, bid in receipt_exits:
        if rid not in run_dirs:
            chain_errors.append(f"guard receipt {bid} exit {rid} has no run directory")
            unmatched_receipt_exits.append(rid)
            continue
        d = run_dirs[rid][0]
        lp = os.path.join(d, "launch.json")
        launch_obj = None
        if os.path.isfile(lp):
            try:
                launch_obj = V.load_json(lp)
            except Exception:
                launch_obj = None
        if not isinstance(launch_obj, dict):
            chain_errors.append(f"guard receipt {bid} exit {rid} has no valid launch.json")
            unmatched_receipt_exits.append(rid)
            continue
        if launch_obj.get("pid") != e.get("pid"):
            chain_errors.append(f"guard receipt {bid} exit {rid} pid differs from launch.json")
        if launch_obj.get("batchId") != bid:
            chain_errors.append(f"guard receipt {bid} exit {rid} launch batchId differs")
        if str(launch_obj.get("guardReceipt") or "").replace("\\", "/") != rec_path:
            chain_errors.append(f"guard receipt {bid} exit {rid} launch guardReceipt path differs")
        xp = os.path.join(d, "process-exited.json")
        if not os.path.isfile(xp):
            chain_errors.append(f"guard receipt {bid} exit {rid} has no process-exited.json")
        else:
            try:
                xo = V.load_json(xp)
                if not isinstance(xo, dict) or xo.get("runId") != rid or xo.get("pid") != e.get("pid"):
                    chain_errors.append(f"guard receipt {bid} exit {rid} process-exited identity mismatch")
            except Exception:
                chain_errors.append(f"guard receipt {bid} exit {rid} process-exited unreadable")
    # Every launch must point to an existing guard receipt and batch.
    for row in rows:
        if not row["launchPresent"]:
            continue
        d = run_dirs[row["runId"]][0]
        try:
            launch_obj = V.load_json(os.path.join(d, "launch.json"))
        except Exception:
            launch_obj = None
        if not isinstance(launch_obj, dict):
            continue
        lr_path = str(launch_obj.get("guardReceipt") or "").replace("\\", "/")
        l_bid = str(launch_obj.get("batchId") or "")
        if l_bid not in receipt_by_batch:
            chain_errors.append(f"launch {row['runId']} batchId {l_bid or '<missing>'} has no guard receipt")
        elif receipt_by_batch[l_bid]["path"] != lr_path:
            chain_errors.append(f"launch {row['runId']} guardReceipt path differs from guard receipt batch")
        if row["guardExitPresent"] and not row["exitReceiptPresent"]:
            chain_errors.append(f"guard exit {row['runId']} has no valid process-exited receipt")
    if len(receipt_exits) != len(guarded):
        chain_errors.append(f"guard receipt exit total {len(receipt_exits)} != guard exit rows {len(guarded)}")
    audit = {
        "schema": "titanworlds-perf115-guard-audit-v1",
        "receiptCount": len(receipts),
        "receiptExitCount": len(receipt_exits),
        "unmatchedReceiptExitRunIds": unmatched_receipt_exits,
        "chainValid": not chain_errors,
        "chainErrors": chain_errors,
        "launchCount": len(launches),
        "exitReceiptCount": len(exit_receipts),
        "guardExitCount": len(guarded),
        "tailVerifiableCount": len(verifiable),
        "selectedCount": len(selected),
        "selectedVerifiedCount": sum(1 for r in selected if r["guardVerified"]),
        "selectedUnverifiedRunIds": selected_unverified,
        "missingExitReceiptRunIds": [r["runId"] for r in rows if not r["exitReceiptPresent"] and r["launchPresent"]],
        "missingGuardExitRunIds": [r["runId"] for r in rows if r["launchPresent"] and not r["guardExitPresent"]],
        "unverifiedRunIds": [r["runId"] for r in rows if r["launchPresent"] and not r["guardVerified"]],
        "processes": rows,
    }
    return audit, chain_errors


def _safe_le(a, b):
    try:
        return V._parse_iso(a) <= V._parse_iso(b)
    except Exception:
        return False


def load_corrections(corrections, errors):
    if corrections is None:
        return None
    obj = corrections
    if isinstance(corrections, str):
        if not os.path.isfile(corrections):
            errors.append("corrections input missing")
            return None
        try:
            obj = V.load_json(corrections)
        except Exception as e:
            errors.append(f"corrections input invalid: {type(e).__name__}")
            return None
    if not isinstance(obj, dict):
        errors.append("corrections input must be an object")
        return None
    for key in ("excludedReasonOverrides", "expectedM2CheckpointHashes"):
        val = obj.get(key)
        if val is not None and not isinstance(val, dict):
            errors.append(f"corrections {key} must be an object")
    notes = obj.get("notes")
    if notes is not None and (not isinstance(notes, list) or any(not isinstance(x, str) for x in notes)):
        errors.append("corrections notes must be a string list")
    return obj


def build(root, excluded_path=None, plans=None, probe_builds=None, legacy_revalidation=None,
          historical=None, allow_legacy=False, require_aux=True, include_b_analysis=False,
          corrections=None):
    root = os.path.abspath(root)
    errors = []
    warnings = []
    if not os.path.isdir(root):
        errors.append("raw root missing")
    # Auxiliary inputs are never silently replaced with null.
    # Keep the original path inputs so the shared strict validator can verify the
    # manifest file hash recorded in launch.json (parsed objects carry no file hash).
    validation_manifests = None
    if isinstance(probe_builds, (list, tuple)):
        pbi_list = []
        validation_manifests = []
        for item in probe_builds:
            obj = _load_json_input(item, errors, "probeBuilds")
            if obj is not None:
                pbi_list.append(obj)
                validation_manifests.append(item)
        pbi = _validate_probe_builds(pbi_list, errors)
    else:
        pbi = _load_json_input(probe_builds, errors, "probeBuilds") if require_aux or probe_builds is not None else None
        pbi = _validate_probe_builds(pbi, errors)
        validation_manifests = probe_builds if probe_builds is not None else None
    lri = _load_json_input(legacy_revalidation, errors, "legacyRevalidation") if require_aux or legacy_revalidation is not None else None
    lri = _validate_legacy_revalidation(lri, errors)
    hist = _load_json_input(historical, errors, "historicalRecompute") if require_aux or historical is not None else None
    hist = _validate_historical(hist, errors)
    # Excluded manifest
    excl = {}
    expl = excluded_path
    if expl is None and os.path.isfile(os.path.join(root, "excluded-runs.json")):
        expl = os.path.join(root, "excluded-runs.json")
    if expl is not None:
        if not os.path.isfile(expl):
            errors.append("excluded manifest missing")
        else:
            try:
                raw = V.load_json(expl)
                if not isinstance(raw, dict):
                    raise ValueError("excluded manifest must be object")
                for k, v in raw.items():
                    if not isinstance(k, str) or not k:
                        raise ValueError("bad excluded id")
                    if not isinstance(v, dict) or not str(v.get("reason", "")).strip():
                        raise ValueError("excluded entry missing reason")
                    excl[k] = str(v.get("reason", ""))
            except Exception as e:
                errors.append(f"excluded manifest invalid: {type(e).__name__}")
                excl = {}
    corrections_in = load_corrections(corrections, errors)
    # Plans from explicit input. Each plan is canonicalized and duplicate runIds
    # across conflicting plans are rejected; identical duplicate inputs are
    # deduplicated by canonical signature so every expected ID is unambiguous.
    decoded_plans = []
    seen_plan_sigs = set()
    plan_owner = {}
    for item in plans or []:
        obj = item
        if isinstance(item, str):
            if not os.path.isfile(item):
                errors.append("plan input missing")
                continue
            try:
                obj = V.load_json(item)
            except Exception as e:
                errors.append(f"plan input invalid: {type(e).__name__}")
                continue
        elif not isinstance(item, dict):
            errors.append("plan input invalid type")
            continue
        try:
            can = V.canonical_plan(obj)
            sig = V.plan_signature(obj)
        except Exception as e:
            errors.append(f"plan invalid: {e}")
            continue
        if sig in seen_plan_sigs:
            continue
        seen_plan_sigs.add(sig)
        plan = {"canonical": can, "signature": sig,
                "runIds": [r["runId"] for r in can["runs"]], "raw": obj}
        for rid in plan["runIds"]:
            if rid in plan_owner and plan_owner[rid]["signature"] != sig:
                errors.append(f"runId {rid} appears in conflicting plans")
            else:
                plan_owner[rid] = plan
        decoded_plans.append(plan)
    # scan depth-3 run directories (even if report missing -> corrupted)
    run_dirs = {}
    for build_dir in sorted(glob.glob(os.path.join(root, "*"))):
        if not os.path.isdir(build_dir) or os.path.basename(build_dir) not in ("29659", "29151"):
            continue
        for scen_dir in sorted(glob.glob(os.path.join(build_dir, "*"))):
            if not os.path.isdir(scen_dir) or os.path.basename(scen_dir) in ("game", "profile", "user"):
                continue
            for run_dir in sorted(glob.glob(os.path.join(scen_dir, "*"))):
                if not os.path.isdir(run_dir):
                    continue
                rid = os.path.basename(run_dir)
                run_dirs.setdefault(rid, []).append(run_dir)
    embedded_plans = []
    embedded_by_sig = {}
    embedded_owner = {}
    for rid, dlist in sorted(run_dirs.items()):
        if rid in excl:
            continue
        for d in dlist:
            pp = os.path.join(d, "plan-entry-source.json")
            if not os.path.isfile(pp):
                continue
            try:
                po = V.load_json(pp)
                sig = V.plan_signature(po)
                if sig in embedded_by_sig:
                    continue
                can = V.canonical_plan(po)
            except Exception as e:
                errors.append(f"{rid}: embedded plan invalid: {e}")
                continue
            plan = {"canonical": can, "signature": sig,
                    "runIds": [r["runId"] for r in can["runs"]], "raw": po}
            embedded_by_sig[sig] = plan
            for rid2 in plan["runIds"]:
                if rid2 in embedded_owner and embedded_owner[rid2]["signature"] != sig:
                    errors.append(f"runId {rid2} appears in conflicting embedded plans")
                else:
                    embedded_owner[rid2] = plan
            embedded_plans.append(plan)
    if not run_dirs and not errors:
        errors.append("empty raw root: no runs found")
    expected_source = decoded_plans if decoded_plans else embedded_plans
    expected_plan_by_id = {}
    for p in expected_source:
        for rid in p["runIds"]:
            if rid in expected_plan_by_id and expected_plan_by_id[rid]["signature"] != p["signature"]:
                errors.append(f"runId {rid} has multiple conflicting plan entries")
            else:
                expected_plan_by_id[rid] = p
    expected_ids = set(expected_plan_by_id)
    if not expected_ids:
        errors.append("no expected run IDs established")
    if decoded_plans and embedded_plans:
        # every embedded plan must match one supplied plan signature
        supplied_sigs = {p["signature"] for p in decoded_plans}
        for p in embedded_plans:
            if p["signature"] not in supplied_sigs:
                errors.append(f"embedded plan {p['signature'][:12]} not present in supplied plans")
    found_ids = set(run_dirs)
    excluded_ids = set(excl)
    # Bidirectional ID checks: every expected ID must be a valid, non-excluded
    # directory; historical exclusions outside the plan are allowed when their
    # directory exists with a reason, but dangling/planned exclusions fail.
    for rid in sorted(expected_ids & excluded_ids):
        errors.append(f"planned run is excluded: {rid}")
    for rid in sorted(expected_ids - found_ids):
        errors.append(f"missing planned run directory: {rid}")
    for rid in sorted(found_ids - expected_ids):
        if rid not in excluded_ids:
            errors.append(f"unexpected/undeclared run directory: {rid}")
    for rid in sorted(excluded_ids - found_ids):
        errors.append(f"excluded manifest references missing directory: {rid}")
    for rid, dirs in run_dirs.items():
        if len(dirs) > 1:
            errors.append(f"duplicate run directory for {rid}")
        for d in dirs:
            if os.path.isdir(d) and not os.listdir(d):
                errors.append(f"{rid}: empty run directory")
    applied_exclusion_overrides = {}
    if corrections_in:
        for rid, reason in sorted((corrections_in.get("excludedReasonOverrides") or {}).items()):
            if not isinstance(reason, str) or not reason.strip():
                errors.append(f"correction exclusion override invalid for {rid}")
                continue
            if rid not in excluded_ids:
                errors.append(f"correction exclusion override for non-excluded run {rid}")
                continue
            if rid not in found_ids:
                errors.append(f"correction exclusion override for missing run {rid}")
                continue
            old_reason = excl.get(rid, "")
            excl[rid] = reason
            applied_exclusion_overrides[rid] = {"originalReason": old_reason, "correctedReason": reason}
    # prepare entries
    run_index = []
    run_status = {}
    other = {}
    core_all = []
    raw_index = {}
    longest = {}
    m2 = {}
    load_save = {}
    all_ids = []
    valid_record_ids = []
    grouped = defaultdict(list)
    for rid in sorted(found_ids | expected_ids):
        if rid in excluded_ids:
            dirs = run_dirs.get(rid, [])
            if rid in expected_ids:
                run_status[rid] = {"state": "invalid", "errors": ["planned run is excluded"],
                                   "reason": excl.get(rid, "")}
            elif not dirs:
                run_status[rid] = {"state": "invalid", "errors": ["excluded manifest references missing directory"],
                                   "reason": excl.get(rid, "")}
            elif len(dirs) > 1:
                run_status[rid] = {"state": "invalid", "errors": ["duplicate run directory"],
                                   "reason": excl.get(rid, "")}
            elif not os.listdir(dirs[0]):
                run_status[rid] = {"state": "invalid", "errors": ["empty run directory"],
                                   "reason": excl.get(rid, "")}
            else:
                run_status[rid] = {"state": "excluded", "reason": excl.get(rid, "")}
            continue
        if rid not in expected_ids:
            run_status[rid] = {"state": "unexpected", "errors": ["unexpected/undeclared run directory"]}
            continue
        if rid not in found_ids:
            run_status[rid] = {"state": "missing", "errors": ["missing planned run directory"]}
            continue
        if len(run_dirs[rid]) > 1:
            run_status[rid] = {"state": "invalid", "errors": ["duplicate run directory"]}
            continue
        d = run_dirs[rid][0]
        if not os.listdir(d):
            run_status[rid] = {"state": "corrupted", "errors": ["empty run directory"]}
            continue
        rep = None
        rp = os.path.join(d, "run-probe-report.json")
        if not os.path.isfile(rp):
            run_status[rid] = {"state": "corrupted", "errors": ["missing run-probe-report.json"]}
            errors.append(f"{rid}: missing run-probe-report.json")
            continue
        try:
            rep = V.load_json(rp)
        except Exception as e:
            run_status[rid] = {"state": "corrupted", "errors": [f"unreadable report: {type(e).__name__}"]}
            errors.append(f"{rid}: unreadable report: {type(e).__name__}")
            continue
        if not isinstance(rep, dict):
            run_status[rid] = {"state": "corrupted", "errors": ["report not object"]}
            errors.append(f"{rid}: report not object")
            continue
        chosen = expected_plan_by_id.get(rid)
        if chosen is None:
            errors.append(f"{rid}: not present in supplied plans")
            run_status[rid] = {"state": "invalid", "errors": ["no expected plan entry"]}
            continue
        expected_plan_obj = chosen["raw"]
        # validate through the shared strict validator
        val = A.validate_run_dir(d, expected_plan=expected_plan_obj, probe_manifest=validation_manifests,
                                 strict=not allow_legacy, allow_legacy=allow_legacy)
        valid = not val["errors"]
        if not valid:
            errors.append(f"{rid}: validation failed: {val['errors'][:6]}")
            run_status[rid] = {"state": "invalid", "errors": val["errors"],
                               "warnings": val["warnings"], "planSignature": val.get("planSignature"),
                               "historical": val.get("historical")}
        else:
            run_status[rid] = {"state": "valid", "warnings": val["warnings"],
                               "planSignature": val.get("planSignature"),
                               "historical": val.get("historical")}
        all_ids.append(rid)
        if valid:
            valid_record_ids.append(rid)
        s = A.summarize_run(d, allow_legacy=allow_legacy, probe_manifest=pbi,
                            expected_plan=expected_plan_obj)
        raw_ident = val.get("identity") if isinstance(val.get("identity"), dict) else {}
        ident = dict(s.get("identity") or {})
        ident.update({k: v for k, v in raw_ident.items() if v is not None})
        cfg = rep.get("config") if isinstance(rep.get("config"), dict) else {}
        raw_index[rid] = raw_digest(d)
        lf, nframes = longest_frames(d, rep)
        longest[rid] = {"longestFrame": lf, "frames": nframes}
        load = (rep.get("measurements") or {}).get("load")
        save = (rep.get("measurements") or {}).get("save")
        cold = (rep.get("measurements") or {}).get("coldLoad")
        if load or save or cold:
            load_save[rid] = {"build": rep.get("build"), "scenario": rep.get("scenario"),
                              "mode": rep.get("mode"), "slot": cfg.get("slot"),
                              "probeSha256": s.get("probeSha256"),
                              "load": strip_paths(load), "save": strip_paths(save),
                              "coldLoad": strip_paths(cold), "processResources": process_resources(d)}
        ms = m2_summary(d, rep)
        if ms is not None:
            m2[rid] = ms
        entry = {
            "runId": rid, "build": rep.get("build"), "scenario": rep.get("scenario"),
            "mode": rep.get("mode"), "probeVersion": rep.get("probeVersion"),
            "coldQualification": ((val.get("cold") or {}).get("qualification") if val.get("cold") else None),
            "probeSha256": s.get("probeSha256"),
            "actualWorkers": s.get("actualWorkers"),
            "sampleMainSha256": s.get("sampleMainSha256"),
            "sampleSidecarSha256": s.get("sampleSidecarSha256"),
            "state": run_status[rid]["state"],
            "historical": bool(s.get("historical")),
            "planSignature": val.get("planSignature"),
            "config": ({k: cfg.get(k) for k in ("requestedWorkers", "expectedWidth", "expectedHeight",
                                               "cameraPreset", "windowAction", "feedMode", "feedIntervalTicks",
                                               "feedRemainder", "primeFeed", "checkPlan", "checkIntervalTicks",
                                               "componentDetail", "saveSlot", "expectColdLoad",
                                               "diagnosticSmeltConflict", "disableNativeCounters",
                                               "disableMetricRead", "disableResources", "expectedSavedSha",
                                               "expectedSavedEntities", "coldLoadObservation")
                       } | {k: cfg.get(k) for k in ("feedClearDuringPause", "feedStopTick", "feedResumeTick")
                            if k in cfg}),
            "identity": {k: ident.get(k) for k in ("screenWidth", "screenHeight", "fullScreen",
                                                   "actualWorkersAtMenu", "probeSourceRevision",
                                                   "probeSourceCommit", "probeSourceSha256", "probeSdkVersion",
                                                   "probeSourceTreeAlgorithm", "probeBuildArguments",
                                                   "probeDependencies", "gameVersion", "unityVersion",
                                                   "loadedMvid")},
            "valid": valid,
            "validation": {"pass": valid, "errors": val["errors"], "warnings": val["warnings"],
                           "historical": val.get("historical"), "strict": val.get("strict")},
            "processMedian": s.get("processMedian"),
            "windows": [{k: w.get(k) for k in ("name", "seconds", "frames", "ticks", "fps", "tps",
                                               "frameMeanMs", "frameP50Ms", "frameP95Ms", "frameP99Ms",
                                               "frameMaxMs", "fracOver33", "fracOver50", "fracOver100",
                                               "tickP50Ms", "tickP95Ms", "tickP99Ms", "tickMaxMs",
                                               "eventFrames", "normalFrames", "feedEvents", "feedMs",
                                               "checkEvents", "checkMs", "gc0", "gc1", "gc2",
                                               "usedNativeCounters", "usedResources", "workersStart",
                                               "workersMid", "workersEnd", "metricsReady",
                                               "metricUnavailableReason", "resourceNotes")}
                          for w in (rep.get("windows") if isinstance(rep.get("windows"), list)
                                    else s.get("windowsRaw", []))],
            "load": strip_paths(load), "save": strip_paths(save), "coldLoad": strip_paths(cold),
            "world": compact_world(s.get("world")),
            "processResources": process_resources(d), "longestFrame": lf,
            "savedFingerprint": None,
        }
        fp = None
        try:
            fp_path = os.path.join(d, "saved-fingerprint.json")
            if os.path.isfile(fp_path):
                fp = V.load_json(fp_path)
        except Exception:
            fp = None
        if isinstance(fp, dict):
            entry["savedFingerprint"] = {k: fp.get(k) for k in ("mainSha256", "mainBytes", "entities", "cycles",
                                                               "producedSum", "fingerprint", "assemblers", "belts",
                                                               "inserters", "stations", "storageBoxes",
                                                               "contractSha256", "structureFingerprint")}
        run_index.append(entry)
        if rid.startswith("core-") and valid:
            grouped[A.group_key_of(s)].append((s, entry))
        else:
            other[rid] = entry
    # groups from already validated summaries
    groups = {}
    for gkey, members in sorted(grouped.items()):
        runs = [x[0] for x in members]
        keys = set()
        for m in runs:
            keys.update((m.get("processMedian") or {}).keys())
        med = {}
        rng = {}
        for k in sorted(keys):
            vals = [m["processMedian"][k] for m in runs
                    if k in m["processMedian"] and isinstance(m["processMedian"][k], (int, float))
                    and not isinstance(m["processMedian"][k], bool)
                    and not (isinstance(m["processMedian"][k], float) and not V.math.isfinite(m["processMedian"][k]))]
            if len(vals) == len(runs) and vals:
                med[k] = V._median(vals)
                rng[k] = [min(vals), max(vals)]
        gmax = None
        for srun, entry in members:
            lf = longest.get(entry["runId"], {}).get("longestFrame")
            if lf and (gmax is None or lf["intervalMs"] > gmax["intervalMs"]):
                gmax = dict(lf)
        groups["|".join(str(x) for x in gkey)] = {
            "group": list(gkey), "processCount": len(members),
            "windowCount": sum(x["windowCount"] for x in runs),
            "pass": all(x.get("valid") for x in runs),
            "median": med, "range": rng, "groupMaxFrame": gmax,
            "groupMaxFrameMs": gmax["intervalMs"] if gmax else None,
            "runs": [x[1] for x in members],
        }
    # global longest frame over all present non-excluded frames
    global_max = None
    for rid, x in longest.items():
        lf = x.get("longestFrame")
        if lf and (global_max is None or lf["intervalMs"] > global_max["intervalMs"]):
            global_max = dict(lf)
    # Batch completeness: every expected ID must exist, be declared by exactly
    # one unambiguous plan, be non-excluded and have exactly one valid record.
    planned_excluded_ids = sorted(expected_ids & excluded_ids)
    missing_ids = sorted(expected_ids - found_ids)
    unexpected_ids = sorted(found_ids - expected_ids - excluded_ids)
    dangling_excluded_ids = sorted(excluded_ids - found_ids)
    invalid_ids = sorted(rid for rid, st in run_status.items()
                         if st.get("state") not in ("valid", "excluded"))
    valid_ids = sorted(rid for rid, st in run_status.items() if st.get("state") == "valid")
    valid_index_ids = sorted(r["runId"] for r in run_index if r.get("valid"))
    batch_complete = (
        bool(expected_ids)
        and not missing_ids
        and not unexpected_ids
        and not dangling_excluded_ids
        and not planned_excluded_ids
        and valid_ids == sorted(expected_ids)
        and valid_index_ids == sorted(expected_ids)
        and valid_record_ids and sorted(valid_record_ids) == sorted(expected_ids)
        and len([r for r in run_index if r.get("valid")]) == len(expected_ids)
        and all(run_status.get(rid, {}).get("state") == "valid" for rid in expected_ids)
    )
    guard_audit, guard_errors = build_guard_audit(root, run_dirs, expected_ids, excl)
    if guard_errors:
        errors.extend(f"guard audit: {e}" for e in guard_errors)
    if guard_audit["selectedUnverifiedRunIds"] or guard_audit["selectedVerifiedCount"] != guard_audit["selectedCount"]:
        errors.append("guard audit: selected runs not guard-verified: " +
                      ",".join(guard_audit["selectedUnverifiedRunIds"] or ["count-mismatch"]))
    m2_hashes = {}
    for rid, dig in sorted(raw_index.items()):
        if "m2-checkpoints.csv" in dig:
            m2_hashes[rid] = dig["m2-checkpoints.csv"]["sha256"]
    corrections_out = None
    if corrections_in:
        corrections_out = {
            "schema": corrections_in.get("schema", "titanworlds-1.1.5-phase1-corrections-v1"),
            "date": corrections_in.get("date"), "appliesTo": corrections_in.get("appliesTo"),
            "notes": corrections_in.get("notes") or [],
            "nonDestructiveCheck": strip_paths(corrections_in.get("nonDestructiveCheck")),
            "appliedExcludedReasonOverrides": applied_exclusion_overrides,
            "m2CheckpointSha256": m2_hashes,
        }
        for rid, want in sorted((corrections_in.get("expectedM2CheckpointHashes") or {}).items()):
            got = m2_hashes.get(rid)
            if not V._check_hex(str(want), 64):
                errors.append(f"corrections expectedM2CheckpointHashes invalid for {rid}")
            elif got is None:
                errors.append(f"corrections expectedM2CheckpointHashes run missing m2-checkpoints.csv: {rid}")
            elif got.lower() != str(want).lower():
                errors.append(f"corrections m2 checkpoint hash mismatch for {rid}: {got} != {want}")
    pass_all = (not errors) and batch_complete
    plan_summary = [{"signature": p["signature"], "runIds": p["runIds"],
                     "source": "explicit" if any(p is q for q in decoded_plans) else "embedded"}
                    for p in expected_source]
    b_analysis = None
    if include_b_analysis:
        import phase1_b_analysis as B
        b_analysis = B.analyze(root, [p["raw"] for p in expected_source], expl if isinstance(expl, str) else None,
                               allow_legacy=allow_legacy, probe_builds=pbi)
    result = strip_paths({
        "schema": "titanworlds-1.1.5-phase1-performance-evidence-v3",
        "date": "2026-12-18",
        "stage": "1.1.5 performance work stage - phase 1 revision 4 corrected; tested product is 1.1.4",
        "testedProduct": {"version": V.PRODUCT_VERSION,
                          "zipSha256": "cd851febcb1ec306a47b7315dc4f7ec1edbb72eb177ca922d9752cd8f1980b1f",
                          "dllSha256": V.PRODUCT_SHA},
        "units": {"fps": "frames / same-window wall seconds",
                  "tps": "tick delta / same-window wall seconds",
                  "power": "energyStored stays raw J; only per-tick energyRequired/energyServed/energyCapacity (and powerRequired) x60 produce W",
                  "taskStageMs": "task stage span (not exclusive CPU)",
                  "groupMaxFrameMs": "maximum of raw frame interval_ms samples across the group, not median of window maxima",
                  "frameMaxTwoLevelMedianMs": "process-level median of per-window frameMaxMs (two-level peak median), reported separately from raw group max"},
        "runCount": len(all_ids), "expectedRunCount": len(expected_ids),
        "validRunCount": len(valid_ids), "excludedRunCount": len([r for r in run_status.values() if r.get("state") == "excluded"]),
        "planValidation": {"plans": plan_summary, "expectedRunIds": sorted(expected_ids),
                           "foundRunIds": sorted(found_ids), "missingRunIds": missing_ids,
                           "unexpectedRunIds": unexpected_ids, "invalidRunIds": invalid_ids,
                           "excludedRunIds": sorted(excluded_ids),
                           "plannedExcludedRunIds": planned_excluded_ids,
                           "danglingExcludedRunIds": dangling_excluded_ids,
                           "validRunIds": valid_ids,
                           "validRecordRunIds": valid_index_ids,
                           "nonEmptyExpected": bool(expected_ids),
                           "batchComplete": batch_complete},
        "runStatus": run_status,
        "runIndex": run_index, "coreGroups": groups, "otherRuns": other,
        "m2Summaries": m2, "loadSaveCold": load_save, "longestFrames": longest,
        "globalLongestFrame": global_max, "rawDigestIndex": raw_index,
        "m2CheckpointSha256": m2_hashes,
        "guardAudit": guard_audit,
        "corrections": corrections_out,
        "excludedRuns": excl, "errors": errors, "warnings": warnings,
        "pass": pass_all,
        "rawLocationScheme": "<isolated-root>/<build>/<scenario>/<runId>/ (raw evidence retained outside public repo)",
        "probeBuilds": pbi,
        "historicalRecompute": hist,
        "legacyRevalidation": lri,
        "bAnalysis": b_analysis,
    })
    # Final sanitization guard operates on decoded JSON strings (raw JSON escaping
    # turns quotes into backslashes and would create false "colon-backslash" matches).
    import re as _re
    def _has_abs_path(o):
        if isinstance(o, dict):
            return any(_has_abs_path(v) for v in o.values())
        if isinstance(o, list):
            return any(_has_abs_path(v) for v in o)
        if isinstance(o, str):
            return bool(_re.search(r"[A-Za-z]:[\\/]|\\Users\\|/Users/|\\home\\|/home/", o))
        return False
    if _has_abs_path(result):
        result = strip_paths(result)
        if _has_abs_path(result):
            result["errors"].append("sanitized output still contains an absolute path")
            result["pass"] = False
    return result


def render_markdown(ev):
    lines = ["# Phase-1 sanitized summary (generated)", "",
             f"- runs: {ev['runCount']} expected: {ev.get('expectedRunCount')} valid: {ev.get('validRunCount')} pass: {ev['pass']} errors: {len(ev['errors'])}",
             f"- global longest frame: {json.dumps(ev.get('globalLongestFrame'), ensure_ascii=False)}", "",
             "## Core groups", "",
             "| scenario | mode | workers (req/actual) | screen | camera | n | FPS | TPS | P95 ms | max frame ms | pass |",
             "| --- | --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | --- |"]
    for k, g in sorted(ev["coreGroups"].items()):
        m = g.get("median") or {}
        r0 = (g.get("runs") or [{}])[0]
        cfg = r0.get("config") or {}
        idt = r0.get("identity") or {}
        lines.append(f"| {r0.get('scenario')} | {r0.get('mode')} | {cfg.get('requestedWorkers')}/{r0.get('actualWorkers')} | "
                     f"{idt.get('screenWidth')}x{idt.get('screenHeight')} | {cfg.get('cameraPreset')} | {g['processCount']} | "
                     f"{m.get('fps', 0) or 0:.3f} | {m.get('tps', 0) or 0:.3f} | {m.get('frame_p95_ms', 0) or 0:.3f} | "
                     f"{g.get('groupMaxFrameMs') or m.get('frame_max_ms', 0) or 0:.3f} | {g.get('pass')} |")
    lines += ["", "## Other/invalid runs", "",
              "| runId | state | build | scenario | mode | probe sha | workers | valid | FPS | TPS | P95 | longest frame ms |",
              "| --- | --- | --- | --- | --- | --- | --- | --- | ---: | ---: | ---: | ---: |"]
    for rid, r in sorted(ev["otherRuns"].items()):
        m = r.get("processMedian") or {}
        lf = r.get("longestFrame") or {}
        cfg = r.get("config") or {}
        idt = r.get("identity") or {}
        psha = str(r.get("probeSha256") or "")[:10]
        lines.append(f"| {rid} | {r.get('state')} | {r.get('build')} | {r.get('scenario')} | {r.get('mode')} | {psha} | "
                     f"{cfg.get('requestedWorkers')}/{idt.get('actualWorkersAtMenu')} | {r.get('valid')} | "
                     f"{m.get('fps', 0) or 0:.3f} | {m.get('tps', 0) or 0:.3f} | {m.get('frame_p95_ms', 0) or 0:.3f} | "
                     f"{lf.get('intervalMs', 0) or 0:.3f} |")
    lines += ["", "## Run status", ""]
    for rid, st in sorted(ev.get("runStatus", {}).items()):
        lines.append(f"- {rid}: {st.get('state')}" + (f" ({len(st.get('errors', []))} errors)" if st.get("errors") else "")
                     + (f" - {st.get('reason')}" if st.get("state") == "excluded" and st.get("reason") else ""))
    ga = ev.get("guardAudit")
    if isinstance(ga, dict):
        lines += ["", "## Guard audit", "",
                  f"- receipts: {ga.get('receiptCount')} chainValid: {ga.get('chainValid')} "
                  f"launches: {ga.get('launchCount')} exitReceipts: {ga.get('exitReceiptCount')} "
                  f"guardExits: {ga.get('guardExitCount')} tailVerifiable: {ga.get('tailVerifiableCount')} "
                  f"selectedVerified: {ga.get('selectedVerifiedCount')}/{ga.get('selectedCount')}",
                  f"- missing exit receipts: {', '.join(ga.get('missingExitReceiptRunIds') or []) or 'none'}",
                  "",
                  "| runId | category | state | tail s | guard verified | batch error | exit code |",
                  "| --- | --- | --- | ---: | --- | --- | ---: |"]
        for row in ga.get("processes") or []:
            if row.get("category") == "selected" and row.get("guardVerified"):
                continue
            tail = row.get("tailSeconds")
            lines.append(f"| {row.get('runId')} | {row.get('category')} | {row.get('state')} | "
                         f"{'%.3f' % tail if isinstance(tail, (int, float)) else ''} | "
                         f"{row.get('guardVerified')} | {row.get('batchError')} | {row.get('exitCode')} |")
    if ev.get("errors"):
        lines += ["", "## Errors", ""] + [f"- {e}" for e in ev["errors"]]
    return "\n".join(lines) + "\n"


def main(argv=None):
    p = argparse.ArgumentParser()
    p.add_argument("--root", required=True)
    p.add_argument("--evidence-out", required=True)
    p.add_argument("--markdown-out")
    p.add_argument("--excluded")
    p.add_argument("--plan", action="append", required=True)
    p.add_argument("--legacy-revalidation", required=True)
    p.add_argument("--historical", required=True)
    p.add_argument("--probe-builds", action="append", required=True)
    p.add_argument("--allow-legacy", action="store_true")
    p.add_argument("--include-b-analysis", action="store_true")
    p.add_argument("--corrections")
    a = p.parse_args(argv)
    ev = build(a.root, a.excluded, plans=a.plan, probe_builds=a.probe_builds,
               legacy_revalidation=a.legacy_revalidation, historical=a.historical,
               allow_legacy=a.allow_legacy, require_aux=True,
               include_b_analysis=a.include_b_analysis, corrections=a.corrections)
    os.makedirs(os.path.dirname(os.path.abspath(a.evidence_out)), exist_ok=True)
    tmp = a.evidence_out + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(ev, f, indent=2)
    os.replace(tmp, a.evidence_out)
    if a.markdown_out:
        with open(a.markdown_out, "w", encoding="utf-8") as f:
            f.write(render_markdown(ev))
    out = {"runs": ev["runCount"], "expected": ev["expectedRunCount"],
           "valid": ev["validRunCount"], "pass": ev["pass"], "errors": len(ev["errors"]),
           "evidenceSha256": sha256(a.evidence_out)}
    print(json.dumps(out))
    return 0 if ev["pass"] else 1


if __name__ == "__main__":
    sys.exit(main())
