"""Preregistered comparisons are append-only, including the first noisy pair."""

from pathlib import Path
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import timing

SCENARIOS = Path(__file__).resolve().parents[1] / "Scenarios" / "1.1.5-rc3"


def samples(percent, case="S2", mode="M1"):
    base = dict(
        tps=100,
        fps=100,
        frame_p95_ms=80,
        frame_p99_ms=100,
        load_seconds=5,
        peak_working_set_bytes=1000,
        peak_private_bytes=900,
        gc0=1,
        gc1=1,
        gc2=0,
        frac_over_33=0.12,
        frac_over_50=0.02,
        frac_over_100=0,
    )
    return [
        dict(
            pairId=i + 1,
            build="29659",
            scenario=case,
            mode=mode,
            baseMadeMetrics=base,
            candidateMetrics=dict(base, tps=100 + p),
        )
        for i, p in enumerate(percent)
    ]


class PreregistrationTests(unittest.TestCase):
    def test_registered_documents(self):
        path, files, runs = timing.layout(SCENARIOS)
        self.assertEqual(len(runs), 2 * len(timing.load(path)["pairs"]))
        self.assertEqual(len(timing.load(files[0])["runs"]), 70)
        for p in files[1:]:
            self.assertTrue(timing.load(p)["runs"])

    def test_save_outlier_triggers_independent_confirmation(self):
        data = samples([0] * 3, "S1", "M0")
        for p in data:
            p["baseMadeMetrics"]["save_seconds"] = 1
            p["candidateMetrics"]["save_seconds"] = 1
        data[0]["candidateMetrics"]["save_seconds"] = 1.06
        self.assertEqual(timing.review_thresholds(data)["extend"], ["29659-S1-M0"])

    def test_unregistered_first_round_cannot_justify_repetition(self):
        with self.assertRaisesRegex(ValueError, "original 35 pairs"):
            timing.check_first_round(samples([7] * 35))

    def test_each_formal_input_has_matching_state_controls(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp)
            for name, manifest in (
                ("checks", "state-samples.json"),
                ("flow", "split-state-samples.json"),
            ):
                target = base / name / "samples/samples-manifest.json"
                target.parent.mkdir(parents=True)
                shutil.copyfile(SCENARIOS / manifest, target)
            runs = timing.layout(SCENARIOS)[2]
            timing.match_inputs(base, SCENARIOS, runs)
            with self.assertRaisesRegex(ValueError, "missing M2"):
                timing.match_inputs(base, SCENARIOS, [dict(runs[0], slot="flow8-29659")])
            target.write_text("{}")
            with self.assertRaisesRegex(ValueError, "manifest drift"):
                timing.match_inputs(base, SCENARIOS, runs)

    def test_primary_review_at_six_not_five(self):
        check = timing.review_thresholds(samples([5, 5, 6, 6]))
        self.assertEqual(check["extend"], [timing.PRIMARY])
        self.assertFalse(timing.review_thresholds(samples([6, 6, 6, 6]))["extend"])

    def test_count_a_reverse_result(self):
        all_rows = samples([10, 11, -1, 9])
        group = timing.review_thresholds(all_rows)
        self.assertEqual(group["extend"], [timing.PRIMARY])
        self.assertEqual(group["groups"][timing.PRIMARY]["metrics"]["tps"]["decreases"], 1)

    def test_preserve_penalty_after_five(self):
        all_rows = samples([8] * 5)
        for r in all_rows:
            r["candidateMetrics"]["frame_p99_ms"] = 106
        group = timing.review_thresholds(all_rows)
        self.assertNotIn(timing.PRIMARY, group["extend"])
        item = group["groups"][timing.PRIMARY]["metrics"]["frame_p99_ms"]
        self.assertFalse(item["withinLimit"])
        self.assertEqual(len(item["flagged"]), 5)

    def test_review_two_outliers_not_hidden_by_median(self):
        all_rows = samples([8] * 4)
        for r in all_rows[:2]:
            r["candidateMetrics"]["load_seconds"] = 5.3
        result = timing.review_thresholds(all_rows)
        self.assertIn("load_seconds", result["reasons"][timing.PRIMARY])

    def test_review_at_eighty_percent_of_limit(self):
        rows = samples([8] * 4)
        for r in rows:
            r["candidateMetrics"]["frame_p99_ms"] = 104
        self.assertEqual(timing.review_thresholds(rows)["extend"], [timing.PRIMARY])

    def test_required_save_must_be_positive(self):
        rows = samples([0] * 3, "S1", "M0")
        for r in rows:
            r["baseMadeMetrics"]["save_seconds"] = 0.5
            r["candidateMetrics"]["save_seconds"] = 0
        with self.assertRaisesRegex(ValueError, "save_seconds"):
            timing.review_thresholds(rows)

    def test_fraction_in_points(self):
        rows = samples([7] * 4)
        for r in rows:
            r["candidateMetrics"].update(frac_over_33=0.14)
        data = timing.review_thresholds(rows)["groups"][timing.PRIMARY]["metrics"]
        self.assertAlmostEqual(data["frac_over_33"]["changePoints"], 2)
        self.assertIsNone(timing.growth([5, 0], [10, 1])["changePct"])

    def test_rejects_reordered_primary_pair_or_altered_save_config(self):
        exp = timing.load(SCENARIOS / "experiment.json")
        runs = timing.load(SCENARIOS / "formal-plan.json")["runs"]
        exp["pairs"][1]["order"].reverse()
        with self.assertRaisesRegex(ValueError, "unbalanced"):
            timing.check_orders(exp["pairs"], runs)
        exp["pairs"][1]["order"].reverse()
        runs[-1]["windowSeconds"] += 1
        with self.assertRaisesRegex(ValueError, "configuration"):
            timing.check_orders(exp["pairs"], runs)
