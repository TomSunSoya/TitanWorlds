"""Recompute the Round-3 (Plan B-v2 C++ Native SIMD, ABI v3) 1.3.1 evidence without opening DSP."""
from datetime import datetime
import json
import math
from pathlib import Path
from statistics import median


SUMMARY_PATH = Path(__file__).resolve().parents[3] / "docs/release/evidence/1.3.1-native/summary.json"
EXPECTED_CORE = "5a1559add0bf1257c18d141dad769f4aab3c2db8be215124f8e016f19eb7c608"
EXPECTED_NEBULA = "e0950f395fe2a6e7b1aa8a4f1b7ac2c5d323b545e13162675d89e9ea19696de1"
EXPECTED_NATIVE = "f7c8163a0623259bd7f1da7b15685d2aea8d4a1eb3811fbeba94eef8adcc82fb"
EXPECTED_WORLD = "35849a4aade60214923c353a8550e0d21832124a9ee1b2ca40746d1ea8e3fb11"
EXPECTED_TESTED_ZIP = "8cd1a86ab006e07ca6d47f75a6d71984cfb9e2f1c7de16e7c65214115fd8343f"
METRICS = ("total", "five_x", "one_x", "append_five_x")


def require(valid, message):
    if not valid:
        raise ValueError(message)


def parse_utc(text):
    return datetime.fromisoformat(text.replace("Z", "+00:00"))


def scan_metrics(samples):
    per_body = samples["per_body"]
    append_six = samples["append_per_body"]
    require(len(per_body) == 14 and len(append_six) == 6, "unexpected scan sample lengths")
    return {
        "total": sum(per_body),
        "five_x": sum(per_body[-6:]),
        "one_x": per_body[0],
        "append_five_x": sum(append_six),
    }


def check_no_overlap(entries, label):
    spans = sorted((parse_utc(e["start"]), parse_utc(e["finish"]), e["case"]) for e in entries)
    seen = set()
    last_end = None
    for start, finish, case in spans:
        require(case not in seen, f"{label}: duplicate case {case}")
        seen.add(case)
        require(start < finish, f"{label}: invalid interval for {case}")
        require(last_end is None or last_end < start, f"{label}: overlapping interval for {case}")
        last_end = finish


def main():
    raw = SUMMARY_PATH.read_text(encoding="utf-8")
    for token in ("C:\\Users", "D:\\project", "C:/Users", "D:/project", "pc1", "TomSun"):
        require(token.lower() not in raw.lower(), f"sanitization failure: {token}")
    data = json.loads(raw)

    prods = data["products"]
    require(prods["core_dll"]["sha256"] == EXPECTED_CORE, "core DLL hash mismatch")
    require(prods["nebula_dll"]["sha256"] == EXPECTED_NEBULA, "nebula DLL hash mismatch")
    require(prods["native_dll"]["sha256"] == EXPECTED_NATIVE, "native DLL hash mismatch")
    require(prods["candidate_4k_tested_zip"]["sha256"] == EXPECTED_TESTED_ZIP, "4K-tested ZIP hash mismatch")
    require(prods["native_dll"]["abi_version"] == 3, "unexpected native ABI version")
    require(prods["native_dll"]["aligned_vector_moves"] == 0, "aligned vector moves detected")
    require(all(imp.lower() == "kernel32.dll" or imp.lower().startswith("api-ms-win-crt-")
                for imp in prods["native_dll"]["imports"]), "non-OS import detected")

    # Phase 3A q3 qualification
    q3 = data["qualification_q3"]
    require(q3["matches_r2_sq_next_15_of_15"] is True, "q3 must match r2 sq-next 15/15")
    q3_runs = {r["arm"]: r for r in q3["runs"]}
    require(set(q3_runs) == {"cs", "vein", "terrain", "both"}, "incomplete q3 arms")
    check_no_overlap(q3["runs"], "qualification_q3")
    expected_q3_counts = {
        "cs": ("Managed", -1, 0, 0, 0, 0, 0, 0),
        "vein": ("AVX2", 1, 65394, 0, 0, 0, 0, 0),
        "terrain": ("AVX2", 1, 0, 22, 6, 8, 4, 4),
        "both": ("AVX2", 1, 65394, 22, 6, 8, 4, 4),
    }
    for arm, exp in expected_q3_counts.items():
        r = q3_runs[arm]
        got = (r["backend"], r["widenRadMul"], r["veinHits"], r["terrainHits"],
               r["algo1"], r["algo2"], r["algo4"], r["algo8"])
        require(got == exp, f"q3-{arm} mismatch: {got} != {exp}")
        require(r["veinFallbacks"] == 0 and r["terrainFallbacks"] == 0, f"q3-{arm} unexpected fallback")
        require(not r["overlap"] and r["body_count"] == 15, f"q3-{arm} overlap/body_count error")
        require(r["scan_hash_match_15_of_15"] and r["raw_hash_incl_biomo_match_15_of_15"], f"q3-{arm} hash mismatch")
    print("q3 qualification: 4/4 arms, 15/15 exact scanHash + rawHash (incl. biomoData), 0 fallbacks")

    # Phase 3B 4-arm ablation
    abl = data["ablation_4arm"]
    rounds = abl["rounds"]
    require(len(rounds) == 3, "expected 3 ablation rounds")
    all_abl = [e for rnd in rounds for e in rnd]
    check_no_overlap(all_abl, "ablation_4arm")
    expected_abl_counts = {
        "cs": ("Managed", -1, 0, 0, 0, 0, 0, 0),
        "vein": ("AVX2", 1, 32697, 0, 0, 0, 0, 0),
        "terrain": ("AVX2", 1, 0, 11, 3, 4, 2, 2),
        "both": ("AVX2", 1, 32697, 11, 3, 4, 2, 2),
    }
    paired = {"vein": [], "terrain": [], "both": []}
    abs_vals = {"cs": [], "vein": [], "terrain": [], "both": []}
    for i, rnd in enumerate(rounds):
        by_arm = {e["arm"]: e for e in rnd}
        require(set(by_arm) == {"cs", "vein", "terrain", "both"}, f"ablation round {i} incomplete")
        metrics_by_arm = {}
        for arm, exp in expected_abl_counts.items():
            e = by_arm[arm]
            got = (e["backend"], e["widenRadMul"], e["veinHits"], e["terrainHits"],
                   e["algo1"], e["algo2"], e["algo4"], e["algo8"])
            require(got == exp, f"{e['case']} count mismatch: {got} != {exp}")
            require(e["veinFallbacks"] == 0 and e["terrainFallbacks"] == 0, f"{e['case']} fallback")
            require(not e["overlap"] and e["scan_hash_all_match"], f"{e['case']} overlap/hash")
            metrics_by_arm[arm] = scan_metrics(e["samples_ms"])
            abs_vals[arm].append(metrics_by_arm[arm])
        for arm in ("vein", "terrain", "both"):
            delta = {k: 100.0 * (metrics_by_arm[arm][k] / metrics_by_arm["cs"][k] - 1.0) for k in METRICS}
            for k in METRICS:
                require(math.isclose(delta[k], abl["paired_percent_vs_cs"][arm][i][k], abs_tol=1e-8),
                        f"ablation delta mismatch for {arm} round {i} {k}")
            paired[arm].append(delta)
    for arm in ("cs", "vein", "terrain", "both"):
        for k in METRICS:
            med_ms = round(median(m[k] for m in abs_vals[arm]), 4)
            require(math.isclose(med_ms, abl["median_ms_by_arm"][arm][k], abs_tol=1e-4),
                    f"ablation median ms mismatch for {arm} {k}")
    for arm in ("vein", "terrain", "both"):
        med = {k: median(d[k] for d in paired[arm]) for k in METRICS}
        for k in METRICS:
            require(math.isclose(med[k], abl["median_percent_vs_cs"][arm][k], abs_tol=1e-8),
                    f"ablation median % mismatch for {arm} {k}")
        print(f"ablation {arm} vs 1.3.1 C#:", " ".join(f"{k}={med[k]:+.3f}%" for k in METRICS))

    # Phase 3C direct 1.3.0 vs 1.3.1 both
    direct = data["direct_vs_130"]
    pairs = direct["pairs"]
    require(len(pairs) == 3, "expected 3 direct pairs")
    last_end = None
    b_deltas = []
    b_abs = {"base": [], "both": []}
    for i, pair in enumerate(pairs):
        require([a["arm"] for a in pair] == ["base", "both"], f"direct pair {i} arm mismatch")
        ordered = list(reversed(pair)) if i == 1 else pair
        for arm in ordered:
            start, finish = parse_utc(arm["start"]), parse_utc(arm["finish"])
            require((last_end is None or last_end < start) and start < finish, f"direct AB/BA/AB order error: {arm['case']}")
            require(not arm["overlap"] and arm["scan_hash_all_match"], f"direct overlap/hash error: {arm['case']}")
            last_end = finish
        ma = scan_metrics(pair[0]["samples_ms"])
        mb = scan_metrics(pair[1]["samples_ms"])
        b_abs["base"].append(ma)
        b_abs["both"].append(mb)
        delta = {k: 100.0 * (mb[k] / ma[k] - 1.0) for k in METRICS}
        for k in METRICS:
            require(math.isclose(delta[k], direct["paired_percent"][i][k], abs_tol=1e-8),
                    f"direct pair {i} {k} mismatch")
        b_deltas.append(delta)
    b_med = {k: median(d[k] for d in b_deltas) for k in METRICS}
    for k in METRICS:
        require(math.isclose(b_med[k], direct["median_percent"][k], abs_tol=1e-8), f"direct median mismatch {k}")
    for arm in ("base", "both"):
        for k in METRICS:
            require(math.isclose(round(median(m[k] for m in b_abs[arm]), 4),
                                 direct["median_ms_by_arm"][arm][k], abs_tol=1e-4),
                    f"direct median ms mismatch {arm} {k}")
    print("direct both vs 1.3.0:", " ".join(f"{k}={b_med[k]:+.3f}%" for k in METRICS))

    # Phase 3D bidirectional heterogeneous Nebula loopback
    neb = data["nebula_heterogeneous"]
    require(len(neb) == 2, "expected 2 nebula loopback sessions")
    pairs_seen = set()
    for s in neb:
        pairs_seen.add((s["host_backend"], s["guest_backend"]))
        require(s["host_checks"] == 23 and s["guest_checks"] == 15, f"nebula check count error: {s['session']}")
        require(s["patch_count"] == 272 and s["guest_patch_count"] == 272, f"nebula patchCount error: {s['session']}")
        require(s["players"] == 2 and s["errors"] == 0 and s["listener_released"] and s["guarded"],
                f"nebula health error: {s['session']}")
        require(s["world_digest"] == EXPECTED_WORLD, f"nebula world mismatch: {s['session']}")
    require(pairs_seen == {("AVX2", "Managed"), ("Managed", "AVX2")}, "nebula must cover both heterogeneous directions")
    print("nebula loopback: AVX2<->Managed and Managed<->AVX2, world", EXPECTED_WORLD[:12] + "...")

    # Phase 3E single-thread Dark Fog equivalence
    df = data["dark_fog_single_thread"]
    require(len(df) == 2, "expected 2 Dark Fog runs")
    for r in df:
        require(r["ticks"] == 7200 and r["fixed_diffs"] == 0 and r["units_diag_diffs"] == 0 and
                r["raiders_window_diffs"] == 0 and r["hp_diff"] == 0 and
                r["eq_before"] and r["eq_after"] and r["backend"] == "AVX2" and r["widenRadMul"] == 1,
                f"Dark Fog check failed: {r['case']}")
    print("dark fog ST AVX2: v06 & v14 both 0/7200 diffs")

    # Phase 3F isolation & exit protection
    iso = data["isolation"]
    require(iso["elapsed_before_release_s"] >= 120.0 and iso["remaining_players"] == 0 and
            iso["options_guard_restored"], "isolation guard error")
    require(iso["steam"]["before"] == 606 and iso["steam"]["after"] == 606 and
            iso["steam"]["diffRecords"] == 0 and iso["steam"]["match"], "steam diff")
    require(iso["docs"]["before"] == 676 and iso["docs"]["after"] == 676 and
            iso["docs"]["diffRecords"] == 0 and iso["docs"]["match"], "docs diff")
    print(f"isolation: elapsed={iso['elapsed_before_release_s']:.3f}s, steam 606/0 diffs, docs 676/0 diffs")


if __name__ == "__main__":
    main()
