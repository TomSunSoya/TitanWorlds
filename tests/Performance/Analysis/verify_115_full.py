#!/usr/bin/env python3
"""Read-only one-command verifier for Titan Worlds 1.1.5 full-version evidence.

Accepts an explicit committed evidence manifest, private raw roots mapped by
name, and an independent output directory. Re-validates every expected run,
raw file tree digest, guard receipt chain, paired comparison, preregistered
threshold, committed summary and acceptance-page facts. Missing inputs, altered
raw data, wrong thresholds or short runs return nonzero. Never starts a game,
never writes to the raw root and never publishes.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import perf115_validation_v2 as V  # noqa: E402
import perf115_full_compare as C  # noqa: E402

SCHEMA_EVIDENCE = "titanworlds-perf115-full-evidence-v1"
SCHEMA_SUMMARY = "titanworlds-perf115-full-summary-v1"
SCHEMA_VERIFICATION = "titanworlds-perf115-full-verification-v1"


def _sha_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _tree_digest(path, errors, label):
    if not os.path.isdir(path):
        errors.append("missing directory " + label)
        return None
    h = hashlib.sha256()
    count = 0
    for base, dirs, files in os.walk(path):
        dirs.sort()
        files.sort()
        for name in files:
            full = os.path.join(base, name)
            rel = os.path.relpath(full, path).replace("\\", "/")
            try:
                size = os.path.getsize(full)
                digest = _sha_file(full)
            except Exception as e:
                errors.append(f"{label}: unreadable file {rel}: {type(e).__name__}")
                continue
            h.update((rel + "\n" + str(size) + "\n" + digest + "\n").encode("utf-8"))
            count += 1
    return {"sha256": h.hexdigest(), "fileCount": count}


def _receipts_digest(root, errors):
    h = hashlib.sha256()
    count = 0
    d = os.path.join(root, "setup", "guard-receipts")
    if not os.path.isdir(d):
        errors.append("missing guard-receipts directory")
        return {"sha256": h.hexdigest(), "fileCount": 0}
    for name in sorted(os.listdir(d)):
        full = os.path.join(d, name)
        if not os.path.isfile(full) or not name.endswith(".json"):
            continue
        h.update((name + "\n" + _sha_file(full) + "\n").encode("utf-8"))
        count += 1
    return {"sha256": h.hexdigest(), "fileCount": count}


def _safe_repo_file(repo, rel, errors, label):
    if not V._safe_rel(rel):
        errors.append(label + " unsafe relative path")
        return None
    full = os.path.abspath(os.path.join(repo, rel))
    root = os.path.abspath(repo)
    if not (full == root or full.startswith(root + os.sep)):
        errors.append(label + " escapes repository")
        return None
    if not os.path.isfile(full):
        errors.append(label + " missing: " + rel)
        return None
    return full


def _load_trusted(repo, desc, errors, label):
    if not isinstance(desc, dict):
        errors.append(label + " description invalid")
        return None, None
    full = _safe_repo_file(repo, desc.get("path"), errors, label)
    if full is None:
        return None, None
    sha = _sha_file(full)
    if str(desc.get("sha256", "")).lower() != sha:
        errors.append(label + " hash mismatch")
        return None, None
    try:
        return V.load_json(full), full
    except Exception as e:
        errors.append(label + " unreadable: " + type(e).__name__)
        return None, None


def _extract_primary_configs(plans_loaded, experiment, errors):
    """Verify 29659/4K/15-worker primary process configuration from plans."""
    primary = experiment.get("primary") or {}
    wanted = []
    for pair in experiment.get("pairs") or []:
        if pair.get("kind", "primary") != "primary":
            continue
        if pair.get("scenario") != primary.get("scenario", "S2"):
            continue
        if pair.get("mode") != primary.get("mode", "M1"):
            continue
        if pair.get("window") != primary.get("window", "measure"):
            continue
        wanted.extend([pair.get("base"), pair.get("candidate")])
    entries = {}
    for plan in plans_loaded:
        try:
            can = V.canonical_plan(plan)
        except Exception:
            continue
        for e in can["runs"]:
            entries[e["runId"]] = e
    for rid in wanted:
        e = entries.get(rid)
        if e is None:
            errors.append("primary config missing plan entry " + str(rid))
            continue
        if str(e.get("build")) != "29659":
            errors.append(f"primary entry {rid} build must be 29659")
        if V._parse_int(e.get("width")) != 3840 or V._parse_int(e.get("height")) != 2160:
            errors.append(f"primary entry {rid} must use 4K 3840x2160")
        if V._parse_int(e.get("requestedWorkers")) != 15:
            errors.append(f"primary entry {rid} must request 15 workers")
        if str(e.get("displayMode")) != "fullscreen":
            errors.append(f"primary entry {rid} must be fullscreen")
        if str(e.get("cameraPreset")) != "surface":
            errors.append(f"primary entry {rid} must use the surface camera preset")
        if str(e.get("mode")) != "M1":
            errors.append(f"primary entry {rid} must be M1")


def _scan_for_leaks(obj, label, errors):
    patterns = [re.compile(r"(?<![A-Za-z])[A-Za-z]:[\\/]"), re.compile(r"/Users/", re.I),
                re.compile(r"\\Users\\", re.I), re.compile(r"TCLI_AUTH_TOKEN")]
    def walk(x, p):
        if isinstance(x, dict):
            for k, v in x.items():
                walk(k, p + "/key")
                walk(v, p + "/" + str(k))
        elif isinstance(x, list):
            for i, v in enumerate(x):
                walk(v, p + "/" + str(i))
        elif isinstance(x, str):
            for pat in patterns:
                if pat.search(x):
                    errors.append(f"{label}: unsanitized machine-path/token pattern at {p}")
                    return
    walk(obj, "")


def _verify_m2_block(block, raw_roots, repo_root, errors, warnings):
    """Recompute same-tick M2 checkpoint equality for the final DLL pair."""
    if not isinstance(block, dict) or block.get("schema") != "titanworlds-perf115-m2-equivalence-v1":
        errors.append("m2: schema mismatch")
        return {"pass": False}
    plan, _ = _load_trusted(repo_root, block.get("plan"), errors, "m2.plan")
    product, product_path = _load_trusted(repo_root, block.get("productManifest"), errors, "m2.productManifest")
    probe, probe_path = _load_trusted(repo_root, block.get("probeManifest"), errors, "m2.probeManifest")
    root_name = block.get("rawRoot")
    if root_name not in raw_roots:
        errors.append("m2: missing private raw root argument")
        return {"pass": False}
    root = os.path.abspath(raw_roots[root_name])
    if not os.path.isdir(root):
        errors.append("m2: private raw root directory missing")
        return {"pass": False}
    for rel, want in (block.get("rootFiles") or {}).items():
        if not V._safe_rel(rel):
            errors.append("m2: unsafe root file path")
            continue
        full = os.path.abspath(os.path.join(root, rel))
        if not full.startswith(root + os.sep) or not os.path.isfile(full):
            errors.append("m2: missing raw root file " + rel)
        elif _sha_file(full).lower() != str(want).lower():
            errors.append("m2: raw root file hash mismatch " + rel)
    rdigest = _receipts_digest(root, errors)
    exp_rd = block.get("guardReceiptsSha256")
    if not isinstance(exp_rd, dict) or rdigest.get("sha256") != exp_rd.get("sha256") or rdigest.get("fileCount") != exp_rd.get("fileCount"):
        errors.append("m2: guard receipts digest mismatch")
    runs = block.get("runs")
    if not isinstance(runs, list) or len(runs) != 2:
        errors.append("m2: runs missing/invalid")
        return {"pass": False}
    digests = []
    details = []
    entries = V.canonical_plan(plan)["runs"] if plan else []
    expected_ids = {entry["runId"] for entry in entries}
    if len(entries) == 2:
        params = [{k: v for k, v in entry.items() if k not in ("runId", "product")} for entry in entries]
        if params[0] != params[1] or params[0].get("mode") != "M2":
            errors.append("m2: baseline and candidate plans differ beyond product and run ID")
    else:
        errors.append("m2: plan must contain exactly two runs")
    ids = [entry.get("runId") for entry in runs if isinstance(entry, dict)]
    if len(set(ids)) != 2 or set(ids) != expected_ids:
        errors.append("m2: expected two distinct planned runs")
    if (len({entry.get("productSha256") for entry in runs if isinstance(entry, dict)}) != 2 or
            len({entry.get("probeSha256") for entry in runs if isinstance(entry, dict)}) != 1):
        errors.append("m2: expected distinct products with the same probe")
    if {entry.get("productVersion") for entry in runs if isinstance(entry, dict)} != {"1.1.4", "1.1.5"}:
        errors.append("m2: expected 1.1.4 and 1.1.5")
    inputs = set()
    guard_errors = []
    guard = C.validate_guard_chain(root, expected_ids, guard_errors)
    errors.extend("m2: " + message for message in guard_errors)
    measured_feeds = []
    exits = []
    product_hashes = set()
    if plan is not None and product_path is not None and probe_path is not None:
        import csv as _csv
        for run in runs:
            if not isinstance(run, dict) or not isinstance(run.get("runId"), str) or not V._safe_rel(run.get("relPath")):
                errors.append("m2: run entry invalid")
                continue
            rid = run["runId"]
            rel = run["relPath"]
            full = os.path.abspath(os.path.join(root, rel))
            if not full.startswith(root + os.sep):
                errors.append("m2: run path escapes root")
                continue
            dig = _tree_digest(full, errors, "m2/" + rid)
            exp_tree = run.get("treeSha256")
            if not isinstance(exp_tree, dict) or dig is None or dig.get("sha256") != exp_tree.get("sha256") or dig.get("fileCount") != exp_tree.get("fileCount"):
                errors.append("m2: raw tree digest mismatch for " + rid)
            info = V.validate_run_dir(full, expected_plan=plan, probe_manifest=probe_path,
                                      strict=True, allow_legacy=False, product_manifest=product_path)
            warnings.extend(f"m2/{rid}: {msg}" for msg in info.get("warnings", []))
            for e in info.get("errors", []):
                errors.append(f"m2/{rid}: {e}")
            if info.get("errors"):
                continue
            tp = info.get("testedProduct") or {}
            ident = info.get("identity") or {}
            rep = info.get("report") or {}
            if tp.get("id") != run.get("productId") or ident.get("productVersion") != run.get("productVersion") or str(ident.get("productSha256", "")).lower() != str(run.get("productSha256", "")).lower():
                errors.append("m2: tested product identity mismatch for " + rid)
            if str(ident.get("probeAssemblySha256", "")).lower() != str(run.get("probeSha256", "")).lower():
                errors.append("m2: probe identity mismatch for " + rid)
            if rep.get("status") != run.get("status") or rep.get("mode") != "M2":
                errors.append("m2: report status/mode mismatch for " + rid)
            launch = info["launch"]
            inputs.add((launch["sampleMainSha256"], launch["sampleSidecarSha256"]))
            product_hashes.add(ident.get("productSha256"))
            exits.append((info.get("exit") or {}).get("exitedUtc"))
            fields = ("action", "active", "affected", "provided", "output", "earlyCycles",
                      "delayedCycles", "earlyServed", "delayedServed")
            measured_feeds.append({rec["tick"]: tuple(rec.get(k) for k in fields)
                                   for rec in rep["feedSummary"]["records"] if rec["phase"] == "measure"})
            passed = sum(1 for a in rep.get("assertions", []) if isinstance(a, dict) and a.get("pass") is True)
            if passed != run.get("assertionsPassed") or len(rep.get("assertions", [])) != run.get("assertionCount"):
                errors.append("m2: assertion count mismatch for " + rid)
            cp = os.path.join(full, "m2-checkpoints.csv")
            if not os.path.isfile(cp):
                errors.append("m2: missing checkpoint CSV for " + rid)
                continue
            with open(cp, newline="", encoding="utf-8-sig") as f:
                rows = list(_csv.DictReader(f))
            if not rows:
                errors.append("m2: empty checkpoint CSV for " + rid)
                continue
            cols = [c for c in rows[0].keys() if c != "scan_ms"]
            norm = sorted(({c: r[c] for c in cols} for r in rows), key=lambda r: (int(r["tick"]), int(r["planet_id"])))
            text = json.dumps(norm, sort_keys=True, separators=(",", ":"))
            digest = hashlib.sha256(text.encode("utf-8")).hexdigest()
            if digest != run.get("normalizedRowsSha256") or len(text.encode("utf-8")) != run.get("normalizedRowsBytes"):
                errors.append("m2: normalized checkpoint rows digest mismatch for " + rid)
            if len(cols) != run.get("columnsCompared"):
                errors.append("m2: compared column count mismatch for " + rid)
            ticks = sorted({int(r["tick"]) for r in rows})
            if ticks != run.get("ticks"):
                errors.append("m2: checkpoint ticks mismatch for " + rid)
            eq = block.get("checkpointEquality") or {}
            if len(rows) != eq.get("rowsPerRun") or len(cols) != eq.get("columnsCompared") or ticks != list(range(eq.get("firstTick"), eq.get("lastTick") + 1, 160)) or len(ticks) != eq.get("tickCount"):
                errors.append("m2: checkpoint equality metadata mismatch for " + rid)
            if digest != eq.get("normalizedRowsSha256"):
                errors.append("m2: checkpoint normalized hash differs from equality digest")
            digests.append(digest)
            details.append({"runId": rid, "rows": len(rows), "columnsCompared": len(cols), "ticks": len(ticks), "assertionsPassed": passed})
    if len(digests) == 2 and digests[0] != digests[1]:
        errors.append("m2: baseline and candidate checkpoint rows differ")
    if len(inputs) != 1:
        errors.append("m2: input main or sidecar differs between products")
    common = set.intersection(*(set(v) for v in measured_feeds)) if len(measured_feeds) == 2 else set()
    if not set(range(12960, 13921, 160)).issubset(common):
        errors.append("m2: stable feed window incomplete")
    if not common or any(measured_feeds[0][t] != measured_feeds[1][t] for t in common):
        errors.append("m2: missing or unequal common in-window feed events")
    ok = len(digests) == 2 and not any(e.startswith("m2:") or e.startswith("m2/") for e in errors)
    return {"pass": ok, "runs": details, "commonMeasuredFeedTicks": sorted(common),
            "exits": exits, "guardEndUtc": guard.get("lastEndUtc"), "productHashes": sorted(product_hashes),
            "equalitySha256": digests[0] if len(digests) == 2 and digests[0] == digests[1] else None}


def verify_document(evidence, raw_roots, output_dir, repo_root, errors=None, warnings=None):
    errors = [] if errors is None else errors
    warnings = [] if warnings is None else warnings
    if not isinstance(evidence, dict) or evidence.get("schema") != SCHEMA_EVIDENCE:
        errors.append("evidence schema mismatch")
        return None
    repo_root = os.path.abspath(repo_root)
    out_abs = os.path.normcase(os.path.realpath(output_dir))
    for name, root in raw_roots.items():
        root_abs = os.path.normcase(os.path.realpath(root))
        if out_abs == root_abs or out_abs.startswith(root_abs + os.sep):
            errors.append("output directory must not be inside raw root " + name)
            return None
    groups = evidence.get("groups")
    if not isinstance(groups, list) or not groups:
        errors.append("evidence groups missing")
        groups = []
    seen_names = set()
    analyzed = {}
    seen_builds = set()
    for group in groups:
        if not isinstance(group, dict):
            errors.append("group is not an object")
            continue
        name = group.get("name")
        if not isinstance(name, str) or not name or name in seen_names:
            errors.append("invalid/duplicate group name")
            continue
        seen_names.add(name)
        group_errors = []
        # Ensure nested group validation errors propagate to global pass/fail.
        def ge():
            return group_errors
        experiment, _ = _load_trusted(repo_root, group.get("experiment"), ge(), f"{name}.experiment")
        product_manifest, product_path = _load_trusted(repo_root, group.get("productManifest"), ge(), f"{name}.productManifest")
        probe_manifest, probe_path = _load_trusted(repo_root, group.get("probeManifest"), ge(), f"{name}.probeManifest")
        plans_desc = group.get("plans")
        plans_loaded = []
        if not isinstance(plans_desc, list) or not plans_desc:
            group_errors.append("plans missing")
        else:
            for i, pd in enumerate(plans_desc):
                plan, _ = _load_trusted(repo_root, pd, group_errors, f"{name}.plans[{i}]")
                if plan is not None:
                    plans_loaded.append(plan)
        root_name = group.get("rawRoot")
        if root_name not in raw_roots:
            group_errors.append("missing private raw root argument for group " + name)
            root = None
        else:
            root = os.path.abspath(raw_roots[root_name])
            if not os.path.isdir(root):
                group_errors.append("private raw root directory missing for group " + name)
                root = None
        if root is not None:
            # Verify trusted root files before analysis.
            for rel, want in (group.get("rootFiles") or {}).items():
                if not V._safe_rel(rel):
                    group_errors.append("unsafe root file path " + str(rel))
                    continue
                full = os.path.abspath(os.path.join(root, rel))
                if not full.startswith(root + os.sep) or not os.path.isfile(full):
                    group_errors.append("missing raw root file " + rel)
                elif _sha_file(full).lower() != str(want).lower():
                    group_errors.append("raw root file hash mismatch " + rel)
            # Guard receipt digest.
            rdigest = _receipts_digest(root, group_errors)
            exp_rd = group.get("guardReceiptsSha256")
            if not isinstance(exp_rd, dict) or rdigest.get("sha256") != exp_rd.get("sha256") or rdigest.get("fileCount") != exp_rd.get("fileCount"):
                group_errors.append("guard receipts digest mismatch")
            # Raw run tree digests.
            raw_runs = group.get("rawRuns")
            if not isinstance(raw_runs, dict) or not raw_runs:
                group_errors.append("rawRuns digests missing")
                raw_runs = {}
            for rid, desc in sorted(raw_runs.items()):
                if not isinstance(rid, str) or not isinstance(desc, dict):
                    group_errors.append("rawRuns entry invalid")
                    continue
                rel = desc.get("relPath")
                if not V._safe_rel(rel):
                    group_errors.append(f"rawRuns unsafe relPath for {rid}")
                    continue
                full = os.path.abspath(os.path.join(root, rel))
                if not full.startswith(root + os.sep):
                    group_errors.append(f"rawRuns path escapes root for {rid}")
                    continue
                digest = _tree_digest(full, group_errors, f"{name}/{rid}")
                exp_tree = desc.get("treeSha256")
                if not isinstance(exp_tree, dict) or digest is None or digest.get("sha256") != exp_tree.get("sha256") or digest.get("fileCount") != exp_tree.get("fileCount"):
                    group_errors.append(f"raw tree digest mismatch for {rid}")
            # Excluded raw runs (optional tree digests).
            for ex in group.get("excludedRuns") or []:
                if not isinstance(ex, dict) or not isinstance(ex.get("runId"), str) or not isinstance(ex.get("reason"), str) or not ex.get("reason"):
                    group_errors.append("excluded run entry invalid")
                    continue
                rel = ex.get("relPath")
                if rel is not None:
                    if not V._safe_rel(rel):
                        group_errors.append("excluded run unsafe relPath")
                        continue
                    full = os.path.abspath(os.path.join(root, rel))
                    present = os.path.isdir(full)
                    if bool(ex.get("present")) != present:
                        group_errors.append("excluded run presence mismatch for " + ex["runId"])
                    if present and isinstance(ex.get("treeSha256"), dict):
                        digest = _tree_digest(full, group_errors, f"{name}/{ex['runId']}")
                        if digest is None or digest.get("sha256") != ex["treeSha256"].get("sha256") or digest.get("fileCount") != ex["treeSha256"].get("fileCount"):
                            group_errors.append("excluded run raw tree digest mismatch for " + ex["runId"])
        if experiment is not None and product_path is not None and probe_path is not None and plans_loaded and not any(
                "plans missing" in e or "experiment " in e or "productManifest" in e or "probeManifest" in e for e in group_errors):
            _extract_primary_configs(plans_loaded, experiment, group_errors)
            try:
                analysis = C.analyze(root, plans_loaded, experiment, product_path, probe_manifest=probe_path)
            except Exception as e:
                group_errors.append("analysis failed: " + type(e).__name__ + ": " + str(e))
                analysis = None
            if analysis is not None:
                for e in analysis.get("errors", []):
                    group_errors.append("analysis: " + e)
                for w in analysis.get("warnings", []):
                    warnings.append(name + ": " + w)
                if analysis.get("pass") is not True:
                    group_errors.append("paired analysis did not pass")
                # Cross-check expected/actual run ID sets.
                expected_ids = group.get("expectedRunIds")
                actual_ids = sorted(analysis.get("expectedRunIds") or [])
                if expected_ids != actual_ids:
                    group_errors.append("expected run ID set mismatch")
                exp_excl = sorted((x.get("runId") for x in experiment.get("excludedRuns") or []))
                if sorted(analysis.get("excludedRunIds") or []) != exp_excl:
                    group_errors.append("excluded run ID set mismatch")
                for p in analysis.get("pairs") or []:
                    if isinstance(p, dict) and "error" not in p:
                        seen_builds.add(str(p.get("build")))
                analyzed[name] = analysis
        for e in group_errors:
            errors.append(f"{name}: {e}")
    if "29151" not in seen_builds:
        errors.append("cross-build 29151 coverage missing from verified pairs")
    if "29659" not in seen_builds:
        errors.append("main build 29659 coverage missing from verified pairs")
    # Compare committed summary to recomputation.
    summary_obj = evidence.get("summary")
    committed_summary = None
    if not isinstance(summary_obj, dict):
        errors.append("evidence summary reference missing")
    else:
        committed_summary, _ = _load_trusted(repo_root, summary_obj, errors, "summary")
    recomputed_summary = {"schema": SCHEMA_SUMMARY, "groups": analyzed}
    if committed_summary is not None:
        if json.dumps(committed_summary, sort_keys=True, ensure_ascii=False, allow_nan=False) != json.dumps(recomputed_summary, sort_keys=True, ensure_ascii=False, allow_nan=False):
            errors.append("committed summary differs from recomputed evidence")
        if not all(isinstance(g, dict) and g.get("pass") is True for g in (committed_summary.get("groups") or {}).values()):
            errors.append("committed summary groups do not all pass")
    _scan_for_leaks(recomputed_summary, "recomputed summary", errors)
    # Acceptance page facts and hash.
    acc = evidence.get("acceptance")
    if not isinstance(acc, dict):
        errors.append("acceptance reference missing")
    else:
        acc_path = _safe_repo_file(repo_root, acc.get("path"), errors, "acceptance")
        if acc_path:
            if str(acc.get("sha256", "")).lower() != _sha_file(acc_path):
                errors.append("acceptance page hash mismatch")
            try:
                with open(acc_path, encoding="utf-8") as handle:
                    text = handle.read()
            except Exception:
                errors.append("acceptance page unreadable")
                text = ""
            for fact in evidence.get("acceptanceFacts") or []:
                if str(fact) not in text:
                    errors.append("acceptance page missing fact: " + str(fact)[:80])
            if evidence.get("status") not in text:
                errors.append("acceptance page missing status")
    m2_result = None
    if "m2" in evidence:
        m2_evidence = evidence.get("m2Evidence")
        if m2_evidence is not None:
            committed_m2, _ = _load_trusted(repo_root, m2_evidence, errors, "m2Evidence")
            if committed_m2 is not None and json.dumps(committed_m2, sort_keys=True, ensure_ascii=False, allow_nan=False) != json.dumps(evidence.get("m2"), sort_keys=True, ensure_ascii=False, allow_nan=False):
                errors.append("m2: m2Evidence reference differs from embedded m2 block")
        m2_result = _verify_m2_block(evidence.get("m2"), raw_roots, repo_root, errors, warnings)
        if m2_result.get("pass"):
            for name, group in analyzed.items():
                formal = group["processes"]
                if {x["productSha256"] for x in formal} != set(m2_result["productHashes"]):
                    errors.append(f"{name}: M2 and timing product hashes differ")
                guard_start = (group.get("guard") or {}).get("firstStartUtc")
                guard_end = m2_result.get("guardEndUtc")
                if not guard_start or not guard_end or C._parse_iso(guard_end) > C._parse_iso(guard_start):
                    errors.append(f"{name}: M2 qualification must precede timing")

    elif evidence.get("status") == "READY_FOR_CODEX":
        errors.append("m2: evidence block missing for READY_FOR_CODEX")
    # A replay can establish data integrity, but cannot grant release approval.
    coverage = {name: value["planCoverage"] for name, value in analyzed.items()}
    subsets = {name: {"pass": value["validatedSubsetPass"], "primary": value["primary"],
                      "missingMetrics": value["missingMetrics"],
                      "notApplicableMetrics": value["notApplicableMetrics"]}
               for name, value in analyzed.items()}
    save_measured = any(c["metric"] == "save_seconds" and c["pairCount"] and c["pass"]
                        for group in analyzed.values() for c in group["antiRegression"])
    if evidence.get("status") == "READY_FOR_CODEX" and not save_measured:
        errors.append("release: required save_seconds comparison missing")
    reviewable = bool(not errors and m2_result and m2_result.get("pass") and save_measured and
                      coverage and all(c["complete"] for c in coverage.values()))
    # Scope rejection-safe summary output.
    result = {
        "schema": SCHEMA_VERIFICATION, "pass": not errors, "errors": errors,
        "warnings": warnings, "groups": sorted(analyzed.keys()),
        "originalPlanCoverage": coverage, "validatedSubsets": subsets,
        "releaseStatus": "PENDING_INDEPENDENT_REVIEW" if reviewable else "BLOCKED",
        "summarySha256": hashlib.sha256(json.dumps(recomputed_summary, sort_keys=True, ensure_ascii=False, allow_nan=False).encode("utf-8")).hexdigest(),
        "m2": m2_result,
    }
    if output_dir:
        os.makedirs(output_dir, exist_ok=True)
        def _write(name, obj):
            tmp = os.path.join(output_dir, name + ".tmp")
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(obj, f, indent=2, ensure_ascii=False, allow_nan=False)
                f.write("\n")
            os.replace(tmp, os.path.join(output_dir, name))
        _write("summary.json", recomputed_summary)
        _write("verification.json", result)
    return result


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--evidence", default=os.path.join(os.path.dirname(HERE), "..", "..", "docs", "release", "evidence", "1.1.5-full", "evidence.json"))
    p.add_argument("--raw-root", action="append", required=True, help="NAME=PATH private raw root mapping")
    p.add_argument("--output", required=True)
    p.add_argument("--m2-only", action="store_true",
                   help="Verify the S2 M2 block before timing. Never qualifies a release.")
    args = p.parse_args(argv)
    repo_root = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
    raw_roots = {}
    for item in args.raw_root:
        if "=" not in item:
            print("invalid --raw-root; expected NAME=PATH", file=sys.stderr)
            return 2
        k, v = item.split("=", 1)
        if not k or k in raw_roots:
            print("invalid/duplicate raw root name", file=sys.stderr)
            return 2
        raw_roots[k] = v
    errors = []
    try:
        evidence = V.load_json(args.evidence)
    except Exception as e:
        print(json.dumps({"pass": False, "errors": ["evidence unreadable: " + type(e).__name__]}, indent=2))
        return 1
    if args.m2_only:
        block = evidence.get("m2", evidence)
        warnings = []
        out = os.path.normcase(os.path.realpath(args.output))
        for root in raw_roots.values():
            base = os.path.normcase(os.path.realpath(root))
            if out == base or out.startswith(base + os.sep):
                p.error("output must be outside every raw root")
        m2 = _verify_m2_block(block, raw_roots, repo_root, errors, warnings)
        result = {"scope": "m2-only", "pass": m2["pass"] and not errors, "m2": m2,
                  "releaseStatus": "BLOCKED", "errors": errors, "warnings": warnings}
        os.makedirs(args.output, exist_ok=True)
        with open(os.path.join(args.output, "m2-verification.json"), "w", encoding="utf-8") as out_file:
            json.dump(result, out_file, indent=2, ensure_ascii=False, allow_nan=False)
        print(json.dumps(result, ensure_ascii=False))
        return 0 if result["pass"] else 1
    result = verify_document(evidence, raw_roots, args.output, repo_root, errors=errors)
    if result is None:
        result = {"schema": SCHEMA_VERIFICATION, "pass": False, "errors": errors}
    print(json.dumps({k: result.get(k) for k in ("pass", "errors", "warnings", "originalPlanCoverage",
                                                  "validatedSubsets", "releaseStatus")}, ensure_ascii=False, indent=2))
    return 0 if result["pass"] else 1


if __name__ == "__main__":
    sys.exit(main())
