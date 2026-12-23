"""The stable-only run cannot reuse a superseded measurement or silently drop a pair."""
from copy import deepcopy
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
import verify_115_latest as gate
from acceptance115 import instrument, player, timing


class StableReview(unittest.TestCase):
    def setUp(self):
        self.plan = player.load(gate.SC / "formal-plan.json")["runs"]
        self.pairs = player.load(gate.SC / "experiment.json")["pairs"]

    def test_initial_scope(self):
        self.assertEqual(len(self.pairs), 23)
        self.assertEqual({e["build"] for e in self.plan}, {"29659"})
        self.assertEqual(len(instrument.plan(gate.SC)), 18)
        timing.check_orders(self.pairs, self.plan, latest=True)
        timing.layout(gate.SC)

    def test_incomplete_group(self):
        with self.assertRaises(ValueError):
            timing.check_orders(self.pairs[:-1], self.plan[:-2], latest=True)

    def test_swapped_order(self):
        self.pairs[1]["order"].reverse()
        with self.assertRaises(ValueError):
            timing.check_orders(self.pairs, self.plan, latest=True)

    def test_unrelated_candidate(self):
        self.plan[1]["product"] = "candidate-1.1.5-rc3"
        with self.assertRaises(ValueError):
            timing.check_orders(self.pairs, self.plan, latest=True)

    def test_late_arm_change(self):
        self.plan[3]["windowSeconds"] -= 1
        with self.assertRaises(ValueError):
            timing.check_orders(self.pairs, self.plan, latest=True)

    def test_probe_config(self):
        controls = deepcopy(instrument.plan(gate.SC))
        controls[0]["slot"] += "-replacement"
        with self.assertRaises(ValueError):
            instrument.check_plan(self.plan, controls, latest=True)

    def test_different_group_sets(self):
        self.assertEqual(player.installed_features(gate.CAND) - player.installed_features(timing.BASE),
                         {"GalaxySaveLock"})
        self.assertNotIn("GalaxySaveLock", player.installed_features("candidate-1.1.5-rc3"))

    def test_output_is_disjoint(self):
        with tempfile.TemporaryDirectory() as name:
            root = Path(name)
            with self.assertRaises(ValueError):
                gate.verify(root, root / "bad")
            self.assertFalse((root / "bad").exists())
            with self.assertRaises(ValueError):
                gate.verify(root, gate.REPO / "bad")
