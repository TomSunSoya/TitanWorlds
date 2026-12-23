import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import tables


class MeasurementTables(unittest.TestCase):
    def test_save_rows_keep_slow_pairs_and_report_milliseconds(self):
        pair = dict(build="29151", mode="M0", scenario="S3", pairId=33,
                    baseMadeMetrics=dict(save_seconds=0.2), candidateMetrics=dict(save_seconds=0.22))
        lines = []
        tables._save_times([pair], lines)
        self.assertIn("200.00 | 220.00 | -20.00 | -10.00% | 是", "\n".join(lines))
        for broken in (dict(pair, mode="M1"), dict(pair, candidateMetrics={})):
            with self.assertRaises(ValueError):
                tables._save_times([broken], [])

    def test_paired_changes_are_not_a_ratio_of_medians(self):
        pairs = [({"x": a}, {"x": b}) for a, b in [(10, 9), (20, 25), (100, 110)]]
        self.assertEqual(tables._cell(pairs, "x"), "20.000 → 25.000 (+10.00%)")
        self.assertEqual(tables._cell(pairs, "x", True), "20.000 → 25.000 (-10.00%)")
        with self.assertRaises(ValueError):
            tables._change(0, 3)

    def test_separate_percentage_points_from_relative_changes(self):
        common = dict(tps=50, fps=25, frame_p95_ms=40, frame_p99_ms=80,
                      load_seconds=3, peak_working_set_bytes=1048576, peak_private_bytes=2097152)
        data = [dict(baseMadeMetrics=dict(common, frac_over_100=0.10),
                     candidateMetrics=dict(common, frac_over_100=0.08))]
        lines = []
        tables._summary({"display": data}, lines)
        self.assertIn("10.00% → 8.00% (-2.00 pp)", "\n".join(lines))
        self.assertIn("3.000 → 3.000 (+0.00%) | — | 1.000 → 1.000", "\n".join(lines))

    def test_no_incomplete_calibration_table(self):
        with self.assertRaises(ValueError):
            tables._controls(dict(thresholdReview=dict(calibration=[]), additionalCalibration={}), [])
