"""Strict Plan C evidence recomputer and integrity verifier (R8).

Never trusts precomputed summary flags, match booleans, diff counts, or medians.
All conclusions are independently recomputed from per-run, per-planet, per-session,
and per-tick raw records. Contains zero game data, paths, usernames, or tokens.
"""
import argparse
from datetime import datetime
import json
import math
from pathlib import Path
from statistics import median
import sys

SCHEMA = "titanworlds.1.3.1-planc.evidence.v1"
EXPECTED_QUAL_BODY_IDS = [110, 110, 111, 106, 108, 115, 401, 101, 1007, 103, 104, 105, 304, 314, 1501]
EXPECTED_MEAS_BODY_IDS = [110, 111, 106, 108, 115, 401, 101, 1007, 103, 104, 105, 304, 314, 1501]
EXPECTED_FIVE_X_IDS = [103, 104, 105, 304, 314, 1501]
METRICS = ("total_ms", "five_x_ms", "one_x_ms", "other_eight_ms", "append_five_x_ms")
FORBIDDEN_PII_TOKENS = ("c:\\users", "d:\\project", "c:/users", "d:/project", "\\pc1\\", "/pc1/", "tomsun")


def require(cond: bool, msg: str) -> None:
    if not cond:
        raise ValueError(msg)


def parse_utc(text: str) -> datetime:
    return datetime.fromisoformat(text.replace("Z", "+00:00"))


def check_sanitized(raw_text: str) -> None:
    low = raw_text.lower()
    for tok in FORBIDDEN_PII_TOKENS:
        require(tok not in low, f"PII/path token leaked in public evidence: {tok}")


def validate_planet_rows(rows: list, expected_ids: list, label: str, require_native_hits: bool) -> dict:
    require(len(rows) == len(expected_ids), f"{label}: expected {len(expected_ids)} planet rows, got {len(rows)}")
    seen_keys = set()
    for occ, (row, exp_id) in enumerate(zip(rows, expected_ids)):
        for field in (
            "run", "pair_id", "order", "is_warmup", "occurrence_index", "scene", "seed",
            "body_id", "algo_id", "scale", "config_hash", "observer_hash", "artifact_hashes",
            "actual_backend", "requested_threads", "actual_threads", "hits", "fallbacks",
            "elapsed_ms", "exported_bytes", "scan_hash", "raw_hash_incl_biomo"
        ):
            require(field in row, f"{label}[{occ}]: missing required field '{field}'")
        require(row["occurrence_index"] == occ, f"{label}[{occ}]: occurrence_index mismatch ({row['occurrence_index']})")
        require(row["body_id"] == exp_id, f"{label}[{occ}]: expected body_id={exp_id}, got {row['body_id']}")
        key = (row["run"], row["occurrence_index"], row["body_id"])
        require(key not in seen_keys, f"{label}: duplicate planet key {key}")
        seen_keys.add(key)
        require(isinstance(row["scan_hash"], str) and len(row["scan_hash"]) >= 16, f"{label}[{occ}]: bad scan_hash")
        require(isinstance(row["raw_hash_incl_biomo"], str) and len(row["raw_hash_incl_biomo"]) >= 16,
                f"{label}[{occ}]: bad raw_hash_incl_biomo")
        require(row["exported_bytes"] > 0, f"{label}[{occ}]: non-positive exported_bytes")
        require(row["elapsed_ms"]["total"] >= 0.0, f"{label}[{occ}]: negative elapsed_ms.total")
        if require_native_hits and row["actual_backend"] != "Managed":
            # Ensure native arm did not silently fall back across the whole run.
            hits = row["hits"]
            require(hits["terrain"] >= 0 and hits["vein"] >= 0, f"{label}[{occ}]: negative hit count")
    if require_native_hits:
        total_hits = sum(r["hits"]["terrain"] + r["hits"]["vein"] for r in rows)
        if any(r["actual_backend"] != "Managed" for r in rows):
            require(total_hits > 0, f"{label}: native backend claimed but total kernel hits == 0")
    return {
        "count": len(rows),
        "hashes": [(r["occurrence_index"], r["body_id"], r["scan_hash"], r["raw_hash_incl_biomo"]) for r in rows],
        "backends": sorted({r["actual_backend"] for r in rows}),
        "total_vein_hits": sum(r["hits"]["vein"] for r in rows),
        "total_terrain_hits": sum(r["hits"]["terrain"] for r in rows),
        "total_fallbacks": sum(r["fallbacks"]["vein"] + r["fallbacks"]["terrain"] for r in rows),
    }


def compute_run_metrics(rows: list) -> dict:
    require(len(rows) == 14, f"expected 14 measurement rows, got {len(rows)}")
    totals = [r["elapsed_ms"]["total"] for r in rows]
    appends = [r["elapsed_ms"].get("vein_append", 0.0) for r in rows[-6:]]
    return {
        "total_ms": sum(totals),
        "five_x_ms": sum(totals[-6:]),
        "one_x_ms": totals[0],
        "other_eight_ms": sum(totals[:8]),
        "append_five_x_ms": sum(appends),
    }


def recompute_qualification(qual: dict, expected_zip_sha: str) -> dict:
    runs = qual["runs"]
    require(len(runs) >= 2, "qualification requires at least Managed + 1 native arm")
    by_arm = {}
    spans = []
    for run in runs:
        arm = run["arm"]
        require(arm not in by_arm, f"duplicate qualification arm: {arm}")
        require(run["overlap"] is False, f"qual {arm}: overlap detected")
        start, finish = parse_utc(run["start"]), parse_utc(run["finish"])
        require(start < finish, f"qual {arm}: invalid timestamps")
        spans.append((start, finish, arm))
        rows = run["planets"]
        for r in rows:
            require(r["artifact_hashes"]["zip_sha256"] == expected_zip_sha,
                    f"qual {arm}: artifact zip_sha256 mismatch ({r['artifact_hashes']['zip_sha256']} != {expected_zip_sha})")
        info = validate_planet_rows(rows, EXPECTED_QUAL_BODY_IDS, f"qual-{arm}", require_native_hits=(arm != "Managed"))
        if arm == "Managed":
            require(info["backends"] == ["Managed"], f"qual Managed arm used wrong backend: {info['backends']}")
            require(info["total_vein_hits"] == 0 and info["total_terrain_hits"] == 0,
                    "qual Managed arm recorded native hits")
        else:
            expected_backend = run["declared_backend"]
            require(info["backends"] == [expected_backend],
                    f"qual {arm}: declared backend {expected_backend} != row backends {info['backends']}")
            require(info["total_fallbacks"] == 0, f"qual {arm}: unexpected fallbacks={info['total_fallbacks']}")
        by_arm[arm] = info

    spans.sort()
    for i in range(1, len(spans)):
        require(spans[i - 1][1] < spans[i][0], f"qualification overlap between {spans[i - 1][2]} and {spans[i][2]}")

    require("Managed" in by_arm, "qualification missing Managed reference arm")
    ref_hashes = by_arm["Managed"]["hashes"]
    for arm, info in by_arm.items():
        require(info["hashes"] == ref_hashes, f"qual {arm}: scanHash/rawHash mismatch vs Managed reference")

    return {"arms": sorted(by_arm.keys()), "matched_rows": len(ref_hashes), "all_raw_match": True}


def recompute_paired_comparison(group: dict, label: str, expected_order: tuple = ("AB", "BA", "AB")) -> dict:
    pairs = group["pairs"]
    require(len(pairs) == len(expected_order), f"{label}: expected {len(expected_order)} pairs, got {len(pairs)}")
    last_end = None
    deltas = []
    ctrl_metrics = []
    cand_metrics = []
    for i, (pair, order_tag) in enumerate(zip(pairs, expected_order)):
        ctrl, cand = pair["control"], pair["candidate"]
        require(ctrl["overlap"] is False and cand["overlap"] is False, f"{label} pair {i}: overlap detected")
        ordered = (ctrl, cand) if order_tag == "AB" else (cand, ctrl)
        for item in ordered:
            s, f = parse_utc(item["start"]), parse_utc(item["finish"])
            require(s < f and (last_end is None or last_end < s), f"{label} pair {i}: chronology violation")
            last_end = f
        c_info = validate_planet_rows(ctrl["planets"], EXPECTED_MEAS_BODY_IDS, f"{label}-p{i}-ctrl", False)
        n_info = validate_planet_rows(cand["planets"], EXPECTED_MEAS_BODY_IDS, f"{label}-p{i}-cand", True)
        require(c_info["hashes"] == n_info["hashes"], f"{label} pair {i}: control/candidate raw/scan hash mismatch")
        if "expected_control_zip" in group:
            for r in ctrl["planets"]:
                require(r["artifact_hashes"]["zip_sha256"] == group["expected_control_zip"],
                        f"{label} pair {i}: control zip mismatch")
        if "expected_candidate_zip" in group:
            for r in cand["planets"]:
                require(r["artifact_hashes"]["zip_sha256"] == group["expected_candidate_zip"],
                        f"{label} pair {i}: candidate zip mismatch")
        if "expected_candidate_backend" in group:
            require(n_info["backends"] == [group["expected_candidate_backend"]],
                    f"{label} pair {i}: candidate backend mismatch {n_info['backends']}")
        mc = compute_run_metrics(ctrl["planets"])
        mn = compute_run_metrics(cand["planets"])
        ctrl_metrics.append(mc)
        cand_metrics.append(mn)
        deltas.append({k: 100.0 * (mn[k] / mc[k] - 1.0) if mc[k] > 0 else 0.0 for k in METRICS})
    return {
        "pair_count": len(pairs),
        "control_median_ms": {k: median(m[k] for m in ctrl_metrics) for k in METRICS},
        "candidate_median_ms": {k: median(m[k] for m in cand_metrics) for k in METRICS},
        "paired_median_percent": {k: median(d[k] for d in deltas) for k in METRICS},
        "all_hashes_match": True,
    }


def recompute_nebula(sessions: list, expected_zip_sha: str) -> dict:
    require(len(sessions) >= 1, "nebula requires at least 1 session")
    seen_dirs = set()
    for s in sessions:
        tag = f"{s['host_backend']}->{s['guest_backend']}"
        require(tag not in seen_dirs, f"duplicate nebula direction: {tag}")
        seen_dirs.add(tag)
        for side_name in ("host", "guest"):
            side = s[side_name]
            require(side["zip_sha256"] == expected_zip_sha, f"nebula {tag} {side_name}: zip mismatch")
            require(side["errors"] == 0, f"nebula {tag} {side_name}: errors={side['errors']}")
            require(side["backend"] == s[f"{side_name}_backend"], f"nebula {tag} {side_name}: backend mismatch")
            if side["backend"] != "Managed":
                require(side["terrain_hits"] + side["vein_hits"] > 0, f"nebula {tag} {side_name}: zero native hits")
        require(s["host"]["world_digest"] == s["guest"]["world_digest"], f"nebula {tag}: world digest mismatch")
        require(s["host"]["key_planets_raw"] == s["guest"]["key_planets_raw"], f"nebula {tag}: key planet raw mismatch")
        require(s["listener_released"] is True, f"nebula {tag}: listener not released")
    return {"directions": sorted(seen_dirs), "count": len(sessions)}


def recompute_dark_fog(runs: list, expected_zip_sha: str) -> dict:
    require(len(runs) >= 1, "dark_fog requires at least 1 run")
    results = {}
    for r in runs:
        case = r["case"]
        require(r["zip_sha256"] == expected_zip_sha, f"dark_fog {case}: zip mismatch")
        base_ticks = r["baseline_ticks"]
        cand_ticks = r["candidate_ticks"]
        require(len(base_ticks) == r["expected_ticks"] and len(cand_ticks) == r["expected_ticks"],
                f"dark_fog {case}: tick count mismatch ({len(base_ticks)}/{len(cand_ticks)} != {r['expected_ticks']})")
        diff_ticks = []
        for idx, (bt, ct) in enumerate(zip(base_ticks, cand_ticks)):
            require(bt["tick"] == ct["tick"], f"dark_fog {case}[{idx}]: tick index mismatch")
            if (bt["fixed_hash"] != ct["fixed_hash"] or
                bt["units_hash"] != ct["units_hash"] or
                bt["raiders_hash"] != ct["raiders_hash"]):
                diff_ticks.append(bt["tick"])
        if "claimed_diff_count" in r:
            require(r["claimed_diff_count"] == len(diff_ticks),
                    f"dark_fog {case}: claimed_diff_count={r['claimed_diff_count']} != recomputed {len(diff_ticks)}")
        results[case] = {
            "ticks": len(base_ticks),
            "diff_count": len(diff_ticks),
            "first_diff_tick": diff_ticks[0] if diff_ticks else None,
        }
    return results


def recompute_isolation(iso: dict) -> dict:
    require(iso["elapsed_before_release_s"] >= 120.0, "isolation elapsed < 120s")
    require(iso["remaining_players"] == 0, "isolation lingering players")
    require(iso["options_guard_restored"] is True, "options guard not restored")
    for key in ("steam", "docs"):
        m = iso[key]
        require(m["before_count"] == m["after_count"] and m["diff_records"] == 0 and m["before_sha256"] == m["after_sha256"],
                f"isolation {key} manifest mismatch")
    return {"elapsed_s": iso["elapsed_before_release_s"], "steam_diffs": 0, "docs_diffs": 0}


def verify_document(data: dict) -> dict:
    require(data.get("schema") == SCHEMA, f"unexpected schema: {data.get('schema')}")
    final_zip = data["products"]["final_zip"]["sha256"]
    require(isinstance(final_zip, str) and len(final_zip) == 64, "invalid final_zip sha256")
    out = {
        "schema": SCHEMA,
        "final_zip_sha256": final_zip,
        "qualification": recompute_qualification(data["qualification"], final_zip),
        "comparisons": {},
        "nebula": recompute_nebula(data["nebula"], final_zip),
        "dark_fog": recompute_dark_fog(data["dark_fog"], final_zip),
        "isolation": recompute_isolation(data["isolation"]),
    }
    for name, group in data.get("comparisons", {}).items():
        out["comparisons"][name] = recompute_paired_comparison(group, name)
    # Never allow a claimed summary flag to contradict recomputed truth.
    if "claimed_verdict" in data:
        cv = data["claimed_verdict"]
        if "qualification_all_match" in cv:
            require(cv["qualification_all_match"] == out["qualification"]["all_raw_match"],
                    "claimed qualification_all_match disagrees with recomputed result")
        if "dark_fog_zero_diffs" in cv:
            actual_zero = all(v["diff_count"] == 0 for v in out["dark_fog"].values())
            require(cv["dark_fog_zero_diffs"] == actual_zero,
                    "claimed dark_fog_zero_diffs disagrees with recomputed per-tick diffs")
    return out


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("evidence", type=Path, help="Path to sanitized Plan C evidence JSON")
    args = ap.parse_args()
    raw = args.evidence.read_text(encoding="utf-8")
    check_sanitized(raw)
    result = verify_document(json.loads(raw))
    print(json.dumps(result, indent=2, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
