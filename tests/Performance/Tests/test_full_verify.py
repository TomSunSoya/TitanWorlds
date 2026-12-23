import copy
import csv
import json
import os
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

HERE = os.path.dirname(os.path.abspath(__file__))
ANALYSIS_DIR = os.path.normpath(os.path.join(HERE, "..", "Analysis"))
if ANALYSIS_DIR not in sys.path:
    sys.path.insert(0, ANALYSIS_DIR)
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import test_analysis as T
import perf115_validation_v2 as V
import perf115_full_compare as C
import verify_115_full as VER

CAND_SHA = "d" * 64
CAND_ID = "candidate-1.1.5-test"
CAND_VERSION = "1.1.5"


def product_manifest():
    return {
        "schema": V.PRODUCT_MANIFEST_SCHEMA,
        "products": {
            V.LEGACY_BASELINE_PRODUCT: {
                "version": V.PRODUCT_VERSION, "dllSha256": V.PRODUCT_SHA,
                "zipSha256": V.PRODUCT_ZIP_SHA, "sourceCommit": "1" * 40,
                "role": "baseline", "sampleFile": "TitanWorlds-1.1.4.dll",
            },
            CAND_ID: {
                "version": CAND_VERSION, "dllSha256": CAND_SHA, "zipSha256": None,
                "sourceCommit": "2" * 40, "role": "candidate", "sampleFile": "TitanWorlds-candidate.dll",
            },
        },
        "probeBindings": [{
            "probeVersion": V.R9_PROBE_VERSION, "sourceCommit": T.PROBE_COMMIT,
            "sourceSha256": T.PROBE_SOURCE_SHA, "compiledAgainst": V.LEGACY_BASELINE_PRODUCT,
            "products": [V.LEGACY_BASELINE_PRODUCT, CAND_ID],
            "builds": {"29659": T.PROBE_SHA, "29151": T.PROBE_SHA},
        }],
    }


def valid_experiment():
    checks = [
        {"metric": "tps", "direction": "maximize", "maxDecreasePct": 3.0},
        {"metric": "frame_p95_ms", "direction": "minimize", "maxIncreasePct": 5.0},
        {"metric": "frame_p99_ms", "direction": "minimize", "maxIncreasePct": 5.0},
        {"metric": "load_seconds", "direction": "minimize", "maxIncreasePct": 5.0},
        {"metric": "save_seconds", "direction": "minimize", "maxIncreasePct": 5.0,
         "required": False, "notApplicableReason": "Synthetic throughput fixture does not save."},
        {"metric": "peak_working_set_bytes", "direction": "minimize", "maxIncreasePct": 5.0},
        {"metric": "peak_private_bytes", "direction": "minimize", "maxIncreasePct": 5.0},
    ]
    return {
        "schema": C.SCHEMA_EXPERIMENT, "name": "synthetic full verification", "preregistered": True,
        "baseProduct": V.LEGACY_BASELINE_PRODUCT, "candidateProduct": CAND_ID,
        "primary": {"metric": "tps", "maximize": True, "thresholdPct": 5.0, "minPairs": 3,
                    "scenario": "S0", "mode": "M1", "window": "window0"},
        "antiRegression": {"checks": checks, "requiredScenarios": ["S0", "S1", "S3", "S4"]},
        "pairs": [], "excludedRuns": [],
    }


class FullVerifyTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="perf115-full-verify-")
        self.root = os.path.join(self.tmp, "raw")
        self.repo = os.path.join(self.tmp, "repo")
        os.makedirs(self.repo, exist_ok=True)
        self.manifest_bytes = None

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def write_repo(self, rel, obj):
        path = os.path.join(self.repo, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        T.write_json(path, obj)
        return path

    def test_rule_rejections(self):
        exp = valid_experiment()
        errs = []
        C.validate_experiment_rules(exp, errs)
        self.assertEqual(errs, [])
        for mutate, needle in [
            (lambda e: e["primary"].__setitem__("thresholdPct", 4.0), "at least 5%"),
            (lambda e: e["primary"].__setitem__("minPairs", 2), "at least 3"),
            (lambda e: e["antiRegression"]["checks"][0].__setitem__("maxDecreasePct", 4.0), "weaker than 3.0%"),
            (lambda e: e["antiRegression"].__setitem__("requiredScenarios", ["S0", "S1", "S3"]), "missing S4"),
            (lambda e: e.__setitem__("preregistered", False), "not preregistered"),
        ]:
            bad = copy.deepcopy(exp)
            mutate(bad)
            be = []
            C.validate_experiment_rules(bad, be)
            self.assertTrue(any(needle in x for x in be), (needle, be))

    def test_invalid_or_waived_metric_cannot_disappear(self):
        self.assertIsNone(C._signed_diff(1.0, float("nan")))
        self.assertIsNone(C._signed_diff("invalid", 1.0))
        exp = valid_experiment()
        chk = next(c for c in exp["antiRegression"]["checks"] if c["metric"] == "save_seconds")
        del chk["notApplicableReason"]
        errors = []
        C.validate_experiment_rules(exp, errors)
        self.assertIn("optional metric requires notApplicableReason", errors)

    def build_dataset(self):
        specs = [
            (1, "S0", "29659", "primary", ("base", "candidate")),
            (2, "S0", "29659", "primary", ("candidate", "base")),
            (3, "S0", "29659", "primary", ("base", "candidate")),
            (4, "S1", "29151", "anti", ("base", "candidate")),
            (5, "S3", "29659", "anti", ("base", "candidate")),
            (6, "S4", "29659", "anti", ("base", "candidate")),
        ]
        role_map = {}
        exec_order = []
        pair_specs = []
        for pid, scenario, build, kind, order in specs:
            pair = {"pairId": pid, "kind": kind, "scenario": scenario, "build": build}
            for role in order:
                rid = f"p{pid}-{role}"
                role_map[rid] = role
                exec_order.append(rid)
                pair[role] = rid
            pair_specs.append(pair)
        entries = []
        for rid in exec_order:
            spec = next(p for p in pair_specs if rid in (p["base"], p["candidate"]))
            role = role_map[rid]
            entries.append({
                "runId": rid, "build": spec["build"], "scenario": spec["scenario"], "mode": "M1",
                "slot": "test-slot", "warmupSeconds": 1.0, "windowSeconds": 0.04,
                "windowCount": 1, "windowNames": "window0", "requestedWorkers": 15,
                "width": 3840, "height": 2160,
                "product": V.LEGACY_BASELINE_PRODUCT if role == "base" else CAND_ID,
            })
        # Product manifest is first written to raw-side temp; then copied byte-identically into repo.
        self.manifest_path = os.path.join(self.tmp, "products.json")
        T.write_json(self.manifest_path, product_manifest())
        self.manifest_bytes = Path(self.manifest_path).read_bytes()
        dirs = {}
        for e in entries:
            rid = e["runId"]
            role = role_map[rid]
            tpf = [1, 1, 1, 1] if role == "base" else [2, 2, 2, 2]
            def mutate(run_dir, report, ident, launch, exit_obj, guard, base_root, manifest_arg,
                       role=role):
                product_id = V.LEGACY_BASELINE_PRODUCT if role == "base" else CAND_ID
                version = V.PRODUCT_VERSION if role == "base" else CAND_VERSION
                sha = V.PRODUCT_SHA if role == "base" else CAND_SHA
                report["measurements"]["load"] = {"seconds": 0.35}
                report["probeVersion"] = V.R9_PROBE_VERSION
                report["config"].update({"expectedProductSha": sha, "expectedProductVersion": version,
                                         "feedSplitTick": -1, "feedDelayedResume": False})
                ident.update({"productSha256": sha, "productVersion": version,
                              "probeVersion": V.R9_PROBE_VERSION,
                              "probeSourceCommit": T.PROBE_COMMIT,
                              "probeSourceRevision": T.PROBE_COMMIT,
                              "probeSourceSha256": T.PROBE_SOURCE_SHA})
                launch.update({"productSha256": sha, "productId": product_id,
                               "productVersion": version,
                               "productManifestSha256": T.sha_file(self.manifest_path)})
                T.write_text(os.path.join(run_dir, "BepInEx-LogOutput.log"),
                             "[Info   :Titan Worlds] TW_PLUGIN_START version=" + version + "\n"
                             "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_OBSERVERS_REMOVED\n"
                             "[Info   :Titan Worlds 1.1.5 Performance Probe] TW_PERF_END PASS\n"
                             "[Info   :Titan Worlds] TW_PLUGIN_UNLOADED\n")
                T.write_json(os.path.join(run_dir, "run-probe-report.json"), report)
                T.write_json(os.path.join(run_dir, "identity.json"), ident)
                T.write_json(os.path.join(run_dir, "launch.json"), launch)
            d = T.make_run(self.root, run_id=rid, build=e["build"], scenario=e["scenario"],
                           mode="M1", plan_entries=entries, ticks_per_frame=tpf, mutate=mutate)
            if role == "candidate":
                self._boost_candidate(d)
            dirs[rid] = d
        return entries, dirs, pair_specs, role_map

    @staticmethod
    def _boost_candidate(run_dir):
        # Rewrite the synthetic window to 9 ms frames with consistent report
        # metrics (+11.1% FPS/TPS) while leaving plan/config inputs identical.
        fpath = os.path.join(run_dir, "window0.frames.csv")
        with open(fpath, newline="", encoding="utf-8") as f:
            rows = list(csv.DictReader(f))
        lines = ["frame_index,time_ms,interval_ms,ticks_in_frame,event"]
        t = 0.0
        for i, row in enumerate(rows):
            t += 9.0
            lines.append(f"{i},{t:.6f},9.000000,{row['ticks_in_frame']},{row['event']}")
        with open(fpath, "w", encoding="utf-8", newline="") as f:
            f.write("\n".join(lines) + "\n")
        rp = os.path.join(run_dir, "run-probe-report.json")
        rep = json.loads(Path(rp).read_text(encoding="utf-8-sig"))
        w = rep["windows"][0]
        seconds = 0.036
        w.update({"seconds": seconds, "fps": 4 / seconds, "tps": 4 / seconds,
                  "frameMeanMs": 9.0, "frameP50Ms": 9.0, "frameP95Ms": 9.0,
                  "frameP99Ms": 9.0, "frameMaxMs": 9.0})
        Path(rp).write_text(json.dumps(rep), encoding="utf-8")

    def test_full_positive_and_single_break_copies(self):
        entries, dirs, pair_specs, role_map = self.build_dataset()
        plan_rel = "tests/Performance/Scenarios/plans/main.json"
        plan_src = os.path.join(dirs[entries[0]["runId"]], "plan-entry-source.json")
        plan_path = os.path.join(self.repo, plan_rel)
        os.makedirs(os.path.dirname(plan_path), exist_ok=True)
        shutil.copyfile(plan_src, plan_path)
        plan_obj = V.load_json(plan_path)
        exp = valid_experiment()
        for p in pair_specs:
            exp["pairs"].append({"pairId": p["pairId"], "kind": p["kind"], "scenario": p["scenario"],
                                 "mode": "M1", "window": "window0", "base": p["base"],
                                 "candidate": p["candidate"]})
        exp_path = self.write_repo("docs/release/evidence/1.1.5-full/experiment.json", exp)
        prod_rel = "tests/Performance/Scenarios/tested-products.json"
        prod_path = os.path.join(self.repo, prod_rel)
        os.makedirs(os.path.dirname(prod_path), exist_ok=True)
        Path(prod_path).write_bytes(self.manifest_bytes)
        probe_rel = "docs/release/evidence/1.1.5-full/probe-builds.json"
        probe_path = os.path.join(self.repo, probe_rel)
        os.makedirs(os.path.dirname(probe_path), exist_ok=True)
        shutil.copyfile(os.path.join(self.root, "probe-builds.json"), probe_path)
        analysis = C.analyze(self.root, [plan_obj], exp, prod_path, probe_manifest=probe_path)
        self.assertTrue(analysis["pass"], analysis["errors"])
        self.assertTrue(analysis["primary"]["pass"])
        self.assertTrue(analysis["planCoverage"]["complete"])
        self.assertTrue(analysis["notApplicableMetrics"])

        def compare(changed):
            return C.analyze(self.root, [plan_obj], changed, prod_path, probe_manifest=probe_path)

        # A real guard warning must reach both the structured result and its run ID.
        log = Path(dirs["p1-base"], "BepInEx-LogOutput.log")
        log_before = log.read_bytes()
        try:
            log.write_bytes(log_before.replace(b"TW_PLUGIN_UNLOADED", b"NO_FINAL_MARKER"))
            warn = compare(exp)
            self.assertTrue(any("p1-base" in w and "TW_PLUGIN_UNLOADED" in w for w in warn["warnings"]))
        finally:
            log.write_bytes(log_before)

        # A timing comparison without save measurements cannot become a
        # release claim simply by labelling it ready.
        # The old analyzer skipped the entire guard if no pair provided the datum.
        for required in (True, None):
            changed = copy.deepcopy(exp)
            chk = next(c for c in changed["antiRegression"]["checks"] if c["metric"] == "save_seconds")
            del chk["notApplicableReason"]
            if required is None:
                del chk["required"]
            else:
                chk.update(required=True, onlyIfPresent=False)
            bad = compare(changed)
            self.assertFalse(bad["pass"])
            self.assertTrue(bad["validatedSubsetPass"])
            self.assertIn("save_seconds missing", " ".join(bad["errors"]))
        for field, value in (("scenario", "S4"), ("mode", "M2"), ("build", "29151"), ("window", "bad")):
            changed = copy.deepcopy(exp)
            changed["pairs"][0][field] = value
            bad = compare(changed)
            self.assertFalse(bad["pass"])
            self.assertIn("declared pair differs from plan on " + field, " ".join(bad["errors"]))
        changed = copy.deepcopy(exp)
        dropped = changed["pairs"].pop()
        changed["excludedRuns"] = [{"runId": dropped[k], "reason": "test"} for k in ("base", "candidate")]
        bad = compare(changed)
        self.assertFalse(bad["pass"])
        self.assertFalse(bad["planCoverage"]["complete"])
        self.assertEqual(bad["planCoverage"]["validated"], 10)
        self.assertEqual(bad["planCoverage"]["planned"], 12)
        self.assertIn("original plan incomplete", " ".join(bad["errors"]))
        missing_id = exp["pairs"][1]["candidate"]
        report_path = os.path.join(dirs[missing_id], "run-probe-report.json")
        original = Path(report_path).read_bytes()
        report = V.load_json(report_path)
        del report["measurements"]["load"]
        T.write_json(report_path, report)
        try:
            bad = compare(exp)
            self.assertFalse(bad["pass"])
            self.assertTrue(any(gap["metric"] == "load_seconds" and gap["pairIds"] == [2]
                                for gap in bad["missingMetrics"]), bad)
        finally:
            Path(report_path).write_bytes(original)
        summary = {"schema": VER.SCHEMA_SUMMARY, "groups": {"synthetic": analysis}}
        summary_path = self.write_repo("docs/release/evidence/1.1.5-full/summary.json", summary)
        acc_rel = "docs/release/1.1.5-acceptance.md"
        acc_path = os.path.join(self.repo, acc_rel)
        os.makedirs(os.path.dirname(acc_path), exist_ok=True)
        Path(acc_path).write_text("Status SYNTHETIC_READY\nDLL " + V.PRODUCT_SHA + "\n", encoding="utf-8")
        raw_runs = {}
        for e in entries:
            rid = e["runId"]
            rel = f"{e['build']}/{e['scenario']}/{rid}"
            dig = VER._tree_digest(os.path.join(self.root, rel), [], "test")
            raw_runs[rid] = {"relPath": rel, "treeSha256": dig}
        re_errors = []
        receipts = VER._receipts_digest(self.root, re_errors)
        self.assertEqual(re_errors, [])
        evidence = {
            "schema": VER.SCHEMA_EVIDENCE,
            "groups": [{
                "name": "synthetic", "rawRoot": "final",
                "experiment": {"path": "docs/release/evidence/1.1.5-full/experiment.json", "sha256": T.sha_file(exp_path)},
                "plans": [{"path": plan_rel, "sha256": T.sha_file(plan_path)}],
                "productManifest": {"path": prod_rel, "sha256": T.sha_file(prod_path)},
                "probeManifest": {"path": probe_rel, "sha256": T.sha_file(probe_path)},
                "expectedRunIds": sorted(e["runId"] for e in entries),
                "excludedRuns": [],
                "rootFiles": {"probe-builds.json": T.sha_file(os.path.join(self.root, "probe-builds.json"))},
                "guardReceiptsSha256": receipts,
                "rawRuns": raw_runs,
            }],
            "summary": {"path": "docs/release/evidence/1.1.5-full/summary.json", "sha256": T.sha_file(summary_path)},
            "acceptance": {"path": acc_rel, "sha256": T.sha_file(acc_path)},
            "acceptanceFacts": ["SYNTHETIC_READY", V.PRODUCT_SHA],
            "status": "SYNTHETIC_READY",
        }
        out = os.path.join(self.tmp, "out")
        good = VER.verify_document(evidence, {"final": self.root}, out, self.repo)
        self.assertTrue(good["pass"], good["errors"])
        self.assertTrue(good["originalPlanCoverage"]["synthetic"]["complete"])
        self.assertTrue(good["validatedSubsets"]["synthetic"]["pass"])
        self.assertEqual(good["releaseStatus"], "BLOCKED")  # No save or M2 evidence.
        forbidden = os.path.join(self.root, "forbidden-output")
        errs = []
        self.assertIsNone(VER.verify_document(evidence, {"final": self.root}, forbidden, self.repo, errors=errs))
        self.assertFalse(os.path.exists(forbidden))
        self.assertTrue(errs)
        # A READY_FOR_CODEX evidence without the M2 equality block is rejected.
        Path(acc_path).write_text("Status READY_FOR_CODEX\nDLL " + V.PRODUCT_SHA + "\n", encoding="utf-8")
        ev_ready = copy.deepcopy(evidence)
        ev_ready["status"] = "READY_FOR_CODEX"
        ev_ready["acceptanceFacts"] = ["READY_FOR_CODEX", V.PRODUCT_SHA]
        ev_ready["acceptance"]["sha256"] = T.sha_file(acc_path)
        ready_res = VER.verify_document(ev_ready, {"final": self.root}, os.path.join(self.tmp, "out-ready"), self.repo)
        self.assertFalse(ready_res["pass"])
        self.assertTrue(any("m2: evidence block missing" in e for e in ready_res["errors"]), ready_res["errors"])
        self.assertIn("release: required save_seconds comparison missing", ready_res["errors"])
        self.assertEqual(ready_res["releaseStatus"], "BLOCKED")
        Path(acc_path).write_text("Status SYNTHETIC_READY\nDLL " + V.PRODUCT_SHA + "\n", encoding="utf-8")
        # Single-break copies: raw CSV changed.
        bad_root = os.path.join(self.tmp, "raw-broken")
        shutil.copytree(self.root, bad_root)
        victim = os.path.join(bad_root, entries[0]["build"], entries[0]["scenario"], entries[0]["runId"],
                              "window0.frames.csv")
        b = Path(victim).read_bytes()
        Path(victim).write_bytes(b.replace(b"10.000000", b"11.000000", 1))
        bad = VER.verify_document(evidence, {"final": bad_root}, os.path.join(self.tmp, "out-bad"), self.repo)
        self.assertFalse(bad["pass"])
        self.assertTrue(any("digest mismatch" in e or "invalid" in e or "validation" in e for e in bad["errors"]), bad["errors"])
        # Missing raw root.
        missing = VER.verify_document(evidence, {}, os.path.join(self.tmp, "out-missing"), self.repo)
        self.assertFalse(missing["pass"])
        # Summary tamper with refreshed hash.
        tampered = copy.deepcopy(summary)
        first = next(iter(tampered["groups"].values()))
        first["primary"]["medianImprovementPct"] = 999.0
        T.write_json(summary_path, tampered)
        ev_sum = copy.deepcopy(evidence)
        ev_sum["summary"]["sha256"] = T.sha_file(summary_path)
        res = VER.verify_document(ev_sum, {"final": self.root}, os.path.join(self.tmp, "out-sum"), self.repo)
        self.assertFalse(res["pass"])
        self.assertTrue(any("committed summary differs" in e for e in res["errors"]), res["errors"])
        # Restore summary, then lower primary threshold with refreshed experiment hash.
        T.write_json(summary_path, summary)
        bad_exp = copy.deepcopy(exp)
        bad_exp["primary"]["thresholdPct"] = 4.0
        T.write_json(exp_path, bad_exp)
        ev_thr = copy.deepcopy(evidence)
        ev_thr["groups"][0]["experiment"]["sha256"] = T.sha_file(exp_path)
        res2 = VER.verify_document(ev_thr, {"final": self.root}, os.path.join(self.tmp, "out-thr"), self.repo)
        self.assertFalse(res2["pass"])
        self.assertTrue(any("at least 5%" in e for e in res2["errors"]), res2["errors"])
        # Acceptance fact missing.
        T.write_json(exp_path, exp)
        Path(acc_path).write_text("Status READY_FOR_CODEX\n", encoding="utf-8")
        ev_acc = copy.deepcopy(evidence)
        ev_acc["acceptance"]["sha256"] = T.sha_file(acc_path)
        res3 = VER.verify_document(ev_acc, {"final": self.root}, os.path.join(self.tmp, "out-acc"), self.repo)
        self.assertFalse(res3["pass"])
        self.assertTrue(any("acceptance page missing fact" in e for e in res3["errors"]), res3["errors"])


if __name__ == "__main__":
    unittest.main()
