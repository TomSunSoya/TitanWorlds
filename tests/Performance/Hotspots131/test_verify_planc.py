"""Negative tamper tests for verify_planc.py (R8) and build_native_trial.py (R4)."""
import copy
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import build_native_trial  # noqa: E402
import verify_planc  # noqa: E402


def _make_planet_row(run_name, occ, body_id, backend, zip_sha, total_ms, terrain_hits=1, vein_hits=10):
    return {
        "run": run_name,
        "pair_id": "p0",
        "order": "AB",
        "is_warmup": occ == 0 and body_id == 110,
        "occurrence_index": occ,
        "scene": "seed20-l4-20sys",
        "seed": 20,
        "body_id": body_id,
        "algo_id": 1,
        "scale": 5.0 if body_id in verify_planc.EXPECTED_FIVE_X_IDS else 1.0,
        "config_hash": "cfg00000000000000",
        "observer_hash": "obs00000000000000",
        "artifact_hashes": {
            "zip_sha256": zip_sha,
            "core_sha256": "c" * 64,
            "nebula_sha256": "b" * 64,
            "native_sha256": "n" * 64,
        },
        "actual_backend": backend,
        "requested_threads": 1,
        "actual_threads": 1,
        "hits": {"vein": vein_hits if backend != "Managed" else 0,
                 "terrain": terrain_hits if backend != "Managed" else 0,
                 "parallel": 0},
        "fallbacks": {"vein": 0, "terrain": 0},
        "elapsed_ms": {"total": total_ms, "terrain": total_ms * 0.5, "vein_append": total_ms * 0.3},
        "exported_bytes": 123456,
        "scan_hash": f"{body_id:016x}",
        "raw_hash_incl_biomo": f"{body_id + 1000:016x}",
    }


def _valid_doc():
    z = "a" * 64
    q_m = [_make_planet_row("q-m", i, bid, "Managed", z, 100.0, 0, 0)
           for i, bid in enumerate(verify_planc.EXPECTED_QUAL_BODY_IDS)]
    q_n = [_make_planet_row("q-n", i, bid, "AVX2", z, 50.0, 1, 10)
           for i, bid in enumerate(verify_planc.EXPECTED_QUAL_BODY_IDS)]

    def make_pair(idx, t0, order):
        ctrl_rows = [_make_planet_row(f"c-{idx}", i, bid, "Managed", z, 100.0, 0, 0)
                     for i, bid in enumerate(verify_planc.EXPECTED_MEAS_BODY_IDS)]
        cand_rows = [_make_planet_row(f"n-{idx}", i, bid, "AVX2", z, 50.0, 1, 10)
                     for i, bid in enumerate(verify_planc.EXPECTED_MEAS_BODY_IDS)]
        first = (f"2027-01-02T10:{t0:02d}:00Z", f"2027-01-02T10:{t0:02d}:10Z")
        second = (f"2027-01-02T10:{t0:02d}:20Z", f"2027-01-02T10:{t0:02d}:30Z")
        if order == "AB":
            cs, cf = first
            ns, nf = second
        else:
            ns, nf = first
            cs, cf = second
        return {
            "control": {"start": cs, "finish": cf, "overlap": False, "planets": ctrl_rows},
            "candidate": {"start": ns, "finish": nf, "overlap": False, "planets": cand_rows},
        }

    ticks = [{"tick": 2650 + i, "fixed_hash": f"f{i}", "units_hash": f"u{i}", "raiders_hash": f"r{i}"} for i in range(5)]
    return {
        "schema": verify_planc.SCHEMA,
        "products": {"final_zip": {"sha256": z}},
        "qualification": {
            "runs": [
                {"arm": "Managed", "declared_backend": "Managed", "start": "2027-01-02T09:00:00Z",
                 "finish": "2027-01-02T09:00:10Z", "overlap": False, "planets": q_m},
                {"arm": "AVX2", "declared_backend": "AVX2", "start": "2027-01-02T09:00:20Z",
                 "finish": "2027-01-02T09:00:30Z", "overlap": False, "planets": q_n},
            ]
        },
        "comparisons": {
            "c_vs_managed": {
                "expected_control_zip": z,
                "expected_candidate_zip": z,
                "expected_candidate_backend": "AVX2",
                "pairs": [make_pair(0, 1, "AB"), make_pair(1, 2, "BA"), make_pair(2, 3, "AB")],
            }
        },
        "nebula": [{
            "host_backend": "AVX2",
            "guest_backend": "Managed",
            "listener_released": True,
            "host": {"zip_sha256": z, "backend": "AVX2", "errors": 0, "terrain_hits": 10, "vein_hits": 100,
                     "world_digest": "w" * 64, "key_planets_raw": {"103": "abc"}},
            "guest": {"zip_sha256": z, "backend": "Managed", "errors": 0, "terrain_hits": 0, "vein_hits": 0,
                      "world_digest": "w" * 64, "key_planets_raw": {"103": "abc"}},
        }],
        "dark_fog": [{
            "case": "v06",
            "zip_sha256": z,
            "expected_ticks": 5,
            "claimed_diff_count": 0,
            "baseline_ticks": copy.deepcopy(ticks),
            "candidate_ticks": copy.deepcopy(ticks),
        }],
        "isolation": {
            "elapsed_before_release_s": 125.0,
            "remaining_players": 0,
            "options_guard_restored": True,
            "steam": {"before_count": 606, "after_count": 606, "diff_records": 0, "before_sha256": "s", "after_sha256": "s"},
            "docs": {"before_count": 676, "after_count": 676, "diff_records": 0, "before_sha256": "d", "after_sha256": "d"},
        },
        "claimed_verdict": {"qualification_all_match": True, "dark_fog_zero_diffs": True},
    }


class TestVerifyPlanC(unittest.TestCase):
    def test_valid_document_passes(self):
        out = verify_planc.verify_document(_valid_doc())
        self.assertTrue(out["qualification"]["all_raw_match"])
        self.assertEqual(out["dark_fog"]["v06"]["diff_count"], 0)
        self.assertAlmostEqual(out["comparisons"]["c_vs_managed"]["paired_median_percent"]["total_ms"], -50.0)

    def test_neg1_tamper_raw_hash(self):
        doc = _valid_doc()
        doc["qualification"]["runs"][1]["planets"][4]["raw_hash_incl_biomo"] = "deadbeefdeadbeef"
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg2_delete_planet_row(self):
        doc = _valid_doc()
        del doc["qualification"]["runs"][1]["planets"][3]
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg3_duplicate_planet_row(self):
        doc = _valid_doc()
        doc["qualification"]["runs"][1]["planets"].append(copy.deepcopy(doc["qualification"]["runs"][1]["planets"][0]))
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg4_swap_backends(self):
        doc = _valid_doc()
        doc["qualification"]["runs"][0]["planets"][0]["actual_backend"] = "AVX2"
        doc["qualification"]["runs"][1]["planets"][0]["actual_backend"] = "Managed"
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg5_all_calls_fallback(self):
        doc = _valid_doc()
        for r in doc["qualification"]["runs"][1]["planets"]:
            r["hits"]["terrain"] = 0
            r["hits"]["vein"] = 0
            r["fallbacks"]["terrain"] = 1
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg6_substitute_zip_hash(self):
        doc = _valid_doc()
        doc["qualification"]["runs"][1]["planets"][0]["artifact_hashes"]["zip_sha256"] = "b" * 64
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg7_tamper_mid_combat_tick_keep_endpoints(self):
        doc = _valid_doc()
        doc["dark_fog"][0]["candidate_ticks"][2]["units_hash"] = "tampered"
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_neg8_summary_flag_lies_pass(self):
        doc = _valid_doc()
        doc["dark_fog"][0]["candidate_ticks"][2]["raiders_hash"] = "tampered"
        doc["dark_fog"][0]["claimed_diff_count"] = 0
        doc["claimed_verdict"]["dark_fog_zero_diffs"] = True
        with self.assertRaises(ValueError):
            verify_planc.verify_document(doc)

    def test_build_native_trial_rejects_missing_and_duplicate_anchors(self):
        with self.assertRaises(SystemExit):
            build_native_trial.patch_source("no anchor here")
        dup = build_native_trial.START_ANCHOR + "\nif (uniformLimit) limitSq[j] = 1;\n" + build_native_trial.END_ANCHOR
        with self.assertRaises(SystemExit):
            build_native_trial.patch_source(dup + "\n" + dup)


if __name__ == "__main__":
    unittest.main()
