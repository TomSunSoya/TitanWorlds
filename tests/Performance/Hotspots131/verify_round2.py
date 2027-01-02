"""Recompute the Round-2 1.3.1 measurements and diagnostics without opening DSP or private files."""
from datetime import datetime
import json
import math
from pathlib import Path
from statistics import median


ROOT = Path(__file__).resolve().parents[3] / "docs/release/evidence/1.3.1-r2"


def require(valid, message):
    if not valid:
        raise ValueError(message)


def read(name):
    return json.loads((ROOT / (name + ".json")).read_text(encoding="utf-8"))


def check_pairs(report, group):
    rows = report["pairs"]
    require(len(rows) == len(report["paired_percent"]) == 3, f"{group}: expected 3 pairs")
    expected_arms = ["managed", "sse2"] if group == "native" else ["base", "next"]
    deltas = []
    last_end = None
    seen = set()
    for i, pair in enumerate(rows):
        require([a["arm"] for a in pair] == expected_arms, f"{group}: wrong arm order")
        ordered = list(reversed(pair)) if i == 1 else pair
        for arm in ordered:
            start = datetime.fromisoformat(arm["start"])
            finish = datetime.fromisoformat(arm["finish"])
            require((last_end is None or last_end < start) and start < finish, f"{group}: bad AB/BA/AB timestamps")
            last_end = finish
            require(arm["case"] not in seen and not arm["overlap"], f"{group}: duplicate or overlapped run")
            seen.add(arm["case"])
            if group == "native":
                require(arm["native_calls"] == (0 if arm["arm"] == "managed" else 32697), "wrong native call count")
        if group == "large-formal":
            ma, mb = pair[0]["phases"], pair[1]["phases"]
        elif group == "migration":
            require(all(len(a["samples_ms"][k]) == 5 for a in pair for k in ("verify", "preview")),
                    "missing migration sample")
            ma = {k: median(pair[0]["samples_ms"][k][1:]) for k in ("verify", "preview")}
            mb = {k: median(pair[1]["samples_ms"][k][1:]) for k in ("verify", "preview")}
        else:
            for a in pair:
                require(len(a["samples_ms"]["per_body"]) == 14 and len(a["samples_ms"]["append_per_body"]) == 6,
                        f"{group}: unexpected body roster")
            ma = {
                "total": sum(pair[0]["samples_ms"]["per_body"]),
                "five_x": sum(pair[0]["samples_ms"]["per_body"][-6:]),
                "one_x": pair[0]["samples_ms"]["per_body"][0],
                "append_five_x": sum(pair[0]["samples_ms"]["append_per_body"]),
            }
            mb = {
                "total": sum(pair[1]["samples_ms"]["per_body"]),
                "five_x": sum(pair[1]["samples_ms"]["per_body"][-6:]),
                "one_x": pair[1]["samples_ms"]["per_body"][0],
                "append_five_x": sum(pair[1]["samples_ms"]["append_per_body"]),
            }
        delta = {k: 100.0 * (mb[k] / ma[k] - 1.0) for k in ma}
        require(all(math.isclose(delta[k], report["paired_percent"][i][k], abs_tol=1e-8) for k in delta),
                f"{group}: pair delta mismatch")
        deltas.append(delta)
    med = {k: median(d[k] for d in deltas) for k in deltas[0]}
    require(all(math.isclose(med[k], report["median_percent"][k], abs_tol=1e-8) for k in med),
            f"{group}: median mismatch")
    return med


def main():
    campaign = read("campaign-r2")
    require(not campaign["overlapped_runs"], "Unexpected overlapped run in clean Round-2 campaign")
    prods = campaign["products"]
    require(prods["next"]["zip"] == "0c8fb18826b8297cf7671f9b3f1e21ebe0b2d07561df204386f8362c0aa3b3d1", "unexpected ZIP")

    mono = read("mono-r2")
    for arm, key in [("baseline", "base"), ("r1", "r1"), ("next", "next"), ("trial", "trial")]:
        require(mono[arm]["plugin"] == prods[key]["core"], f"mono plugin mismatch: {arm}")
        require(all(len(v["ms"]) == 7 for v in mono[arm]["series"].values()), f"incomplete mono series: {arm}")
    require(mono["native_edge_checks"] == dict(exact_results=20520, invalid_calls_refused=8, fallback_modes_passed=4),
            "unexpected native edge counts")
    print("Mono build-5-4645 ms:",
          round(mono["baseline"]["series"]["build-5-4645/product"]["median_ms"], 4),
          round(mono["r1"]["series"]["build-5-4645/product"]["median_ms"], 4),
          round(mono["next"]["series"]["build-5-4645/product"]["median_ms"], 4),
          round(mono["trial"]["series"]["build-5-4645/product"]["median_ms"], 4))

    combat = read("combat-rootcause")
    require(len(combat["multithreaded_vanilla_pairs"]) == 2 and
            all(p["fixed"]["diffs"] > 0 and p["units_diag"]["diffs"] > 0 for p in combat["multithreaded_vanilla_pairs"]),
            "expected multi-thread vanilla divergence")
    require(len(combat["single_thread_pairs"]) == 9 and
            all(p[k]["diffs"] == 0 for p in combat["single_thread_pairs"]
                for k in ("fixed", "units_diag", "raiders_window")),
            "expected zero single-thread combat diffs across all 9 pairs")
    print("Combat root cause: 2 MT vanilla pairs diverged, 9 ST pairs 0/7200 diffs")

    cold = read("cold-diag-r2")
    require(len(cold["runs"]) == 9 and all(not r["overlap"] for r in cold["runs"]), "cold diag incomplete")
    times = [r["request_to_playable_ms"] for r in cold["runs"]]
    print(f"Cold load re55c9a8d8ac44: 9 clean runs {min(times):.1f}-{max(times):.1f} ms")

    scans = read("scans-r2")
    native = read("native-r2")
    require(native["decision"] == "experimental-not-shipped", "native decision changed")
    require(scans["identical_output"] == native["identical_output"], "scan vs native output mismatch")
    require(native["module_sha256"] == prods["trial"]["module"], "native module mismatch")
    for name, rep in [("scans", scans), ("native", native), ("migration", read("migration-r2")),
                      ("large-formal", read("large-formal-r2"))]:
        rates = check_pairs(rep, name)
        print(name, " ".join(f"{k}={v:+.3f}%" for k, v in rates.items()))

    large = read("large-formal-r2")
    w = {r["workload"] for pair in large["pairs"] for r in pair} | {r["workload"] for r in large["qualification"]}
    require(len(w) == 1 and len({r["workload"] for r in large["restart"]}) == 1, "large workload mismatch")
    require(large["payload_check"]["payload_bytes"] == 160753938 and
            large["payload_check"]["payload_sha256"] == "2ef19dac8c6b7ac2e82b62023e6a61333d948a8740af6da603c6f5a08397667f",
            "large payload mismatch")

    dense = read("dense-r2")
    snaps = dense["cases"][0]["snapshots"]
    require(dense["identical"] and dense["cases"][1]["snapshots"] == snaps and len(snaps) == 13, "dense mismatch")
    require([r[1] for r in snaps] == list(range(1934, 3375, 120)) and
            all(r[8] == r[9] > 0 for r in snaps) and snaps[-1][8] == 55355000, "dense power/tick mismatch")
    require((dense["feed"], dense["output"]) == (221184, 211968), "dense balance mismatch")

    compat = read("compatibility-r2")
    require(len(compat["legacy_readbacks"]) == 8 and len(compat["vanilla_migrations"]) == 20, "compat counts")
    require(compat["transit_logistics"][0]["states"] == compat["transit_logistics"][1]["states"], "transit mismatch")
    neb = compat["nebula_loopback"]
    require(neb["players"] == 2 and neb["errors"] == 0 and neb["listenerReleased"] and neb["guarded"], "nebula check")
    require(any(r.get("planet_311_bits") == "408E366F291E5C62" for r in compat["legacy_readbacks"]), "missing 4645 bits")

    iso = read("isolation-r2")
    require(iso["docs"]["match"] and iso["steam"]["match"] and
            iso["docs"]["diffRecords"] == 0 and iso["steam"]["diffRecords"] == 0 and
            iso["remaining_players"] == 0 and iso["elapsed_before_release_s"] >= 120 and
            iso["options_guard_restored"], "isolation check failed")
    print(f"Verified {campaign['single_player_runs']} SP + {campaign['nebula_loopback_runs']} Nebula runs. "
          f"Docs {iso['docs']['after']}/0 diffs, Steam {iso['steam']['after']}/0 diffs.")


if __name__ == "__main__":
    main()
