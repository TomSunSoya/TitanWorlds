"""Negative controls for the 1.1.5 Player evidence. No game or private data required."""

from pathlib import Path
import json
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import player, diagnostics as diag, state, suite


def row(kind, **fields):
    return dict(kind=kind, **fields)


def views():
    return {
        "trip": [
            row(
                "view",
                preset=preset,
                cameraPosition=[n],
                ticks=600,
                frames=900,
                seconds=10,
                validGpuFrames=0,
                frameTiming=False,
            )
            for n, preset in enumerate(["surface", "far", "surface"])
        ]
        + [
            row("pause", start=10, end=10, frames=100, seconds=2),
            row("resume", start=10, end=11),
            row("starmap", visibleSeconds=3),
        ]
    }


def view_data():
    for scene in ("s0", "s1"):
        for height in (1080, 2160):
            for index, suffix in enumerate(["", 2, 3, 4, 5]):
                for arm, product in (("b", "baseline-1.1.4"), ("c", "candidate-1.1.5-rc3")):
                    p99 = 10 if arm == "b" else [20, 9, 10, 11, 12][index]
                    yield dict(
                        runId=f"rcc-worlds1-view{suffix}-{scene}-{height}-{arm}",
                        product=product,
                        runSettings=dict(scene=scene, height=height),
                        views=[
                            dict(ticks=650, frames=1040, seconds=10.4, p50Ms=6, p95Ms=8, p99Ms=p99)
                            for _ in range(3)
                        ],
                    )


class DiagnosticTests(unittest.TestCase):
    def test_keeps_original_and_reverse_pairs(self):
        rec = suite.view_pairs(list(view_data()))["s0-1080"]["near"]
        self.assertAlmostEqual(rec["fps"]["baseline"], 100)
        self.assertAlmostEqual(rec["tps"]["candidate"], 62.5)
        self.assertAlmostEqual(rec["p99Ms"]["changePct"], 10)
        self.assertEqual(rec["p99Ms"]["adverse5"], 3)
        self.assertEqual(rec["p99Ms"]["decreases"], 1)
        self.assertEqual(len(rec["p99Ms"]["pairs"]), 5)
        self.assertEqual(rec["p99Ms"]["maximum"], 100)

    def test_rejects_duplicate_original_view(self):
        rows = list(view_data())
        with self.assertRaisesRegex(ValueError, "duplicate"):
            suite.view_pairs(rows + [rows[0]])

    def test_rejects_different_view_settings(self):
        rows = list(view_data())
        rows[-1]["runSettings"]["vsync"] = 2
        with self.assertRaisesRegex(ValueError, "settings"):
            suite.view_pairs(rows)

    def test_rejects_relabelled_view_arm(self):
        rows = list(view_data())
        rows[1]["product"] = rows[0]["product"]
        with self.assertRaisesRegex(ValueError, "product"):
            suite.view_pairs(rows)

    def test_pause_and_camera_require_actual_changes(self):
        diag.views(views())
        for index, field, value in (
            (3, "end", 11),
            (1, "cameraPosition", [0]),
            (5, "visibleSeconds", 2.9),
            (4, "end", 10),
            (0, "seconds", 9.99),
        ):
            record = views()
            record["trip"][index][field] = value
            with self.subTest(field=field, index=index), self.assertRaises(ValueError):
                diag.views(record)

    def test_no_gpu_time_without_observed_counter(self):
        record = views()
        record["trip"][0]["validGpuFrames"] = 1
        with self.assertRaisesRegex(ValueError, "GPU time"):
            diag.views(record)

    def test_no_other_process_in_gpu_counters(self):
        with patch.object(diag, "read_rows", return_value=[dict(pid="50"), dict(pid="51")]):
            with self.assertRaisesRegex(ValueError, "unbound"):
                diag.graphics_samples(Path("ignored"), 50)

    def test_invalid_worker_clock(self):
        m = {
            "taskObservation": dict(
                task=1601,
                following=1651,
                mask=1,
                barrier=False,
                workers=15,
                fromTick=10560,
                toTick=13120,
                frequency=10_000_000,
            )
        }
        line = dict(tick=10560, ordinal=0, calls=1, count=15, begin=200, end=203, next=204)
        for rows, why in (
            ([line, line], "duplicate"),
            ([line], "incomplete"),
            ([dict(line, next=202)], "clock"),
        ):
            with (
                patch.object(diag, "read_rows", return_value=rows),
                self.assertRaisesRegex(ValueError, why),
            ):
                diag.workers(Path("ignored"), m)

    def test_goal_clock_keeps_the_transition_separate(self):
        series = [
            dict(tick=t, begin=10 * t + 1, end=10 * t + (8 if t == 302 else 2), live=int(t < 302))
            for t in range(5101)
        ]
        m = dict(
            goalClock=dict(firstObserved=0, finish=5100, steps=5101, frequency=10000, valid=5101),
            fixtureBoundary=dict(start=300, finish=5100),
            fixtureCopper=[dict(tick=302, goal2402=dict(live=False))],
        )
        with patch.object(diag, "read_rows", return_value=series):
            result = diag.goal_spans(Path("ignored"), m)
            self.assertEqual(result["firstFinished"], 302)
            self.assertEqual(result["phase"], 2)
            self.assertAlmostEqual(result["transitionMs"], 0.7)
            self.assertEqual(sum(r["n"] for r in result["scenarioMs"].values()), 5100)
            series[304]["live"] = 1
            with self.assertRaisesRegex(ValueError, "reactivated"):
                diag.goal_spans(Path("ignored"), m)
            series[304]["live"] = 0
            series[302]["live"] = 1
            with self.assertRaisesRegex(ValueError, "live bit"):
                diag.goal_spans(Path("ignored"), m)
            series.pop(302)
            with self.assertRaisesRegex(ValueError, "gap"):
                diag.goal_spans(Path("ignored"), m)


class PlayerTests(unittest.TestCase):
    def test_activity_uses_all_factories_at_each_tick(self):
        def sample(tick, planet, active, cycles):
            return dict(
                tick=str(tick), planet_id=str(planet), entities="20", assemblers="6",
                active=str(active), cycles=str(cycles),
            )

        rows = [
            sample(200, 103, 1, 12), sample(100, 211, 3, 4),
            sample(200, 211, 0, 6), sample(100, 103, 6, 10),
        ]
        data = state.activity_by_tick(rows)
        self.assertEqual([r["tick"] for r in data], [100, 200])
        self.assertEqual([r["active"] for r in data], [9, 1])
        self.assertEqual([r["cycles"] for r in data], [14, 18])
        for bad in (rows[:-1], rows + rows[:1], rows + [sample(300, 103, 7, 18)]):
            with self.assertRaises(ValueError):
                state.activity_by_tick(bad)

    def test_refuses_relative_escape(self):
        with tempfile.TemporaryDirectory() as d, self.assertRaisesRegex(ValueError, "escapes"):
            player.checked(Path(d), "../elsewhere")

    def test_initial_inventory_requires_full_agreement(self):
        with tempfile.TemporaryDirectory() as d:
            p = Path(d)
            initial = dict(game={"a": [8, "123"]}, docs={"b": [4, "456"]}, options=["abc", 1, 32])
            for name in ("before", "last"):
                (p / f"inventory-{name}.json").write_text(json.dumps(initial))
            self.assertEqual(player.original_inventories(p)["game"], 1)
            for change in (
                {"options": ["abc", 2, 32]},
                {"options": ["abc", 1, 16]},
                {"docs": {"b": [4, "789"]}},
                {"game": {"different": [8, "123"]}},
            ):
                (p / "inventory-last.json").write_text(json.dumps(dict(initial, **change)))
                with self.subTest(change=change), self.assertRaisesRegex(ValueError, "changed"):
                    player.original_inventories(p)

    def test_no_pass_from_cleanup_only(self):
        normal = dict(
            assertions=[{"pass": True}],
            stage="complete",
            status="PASS",
            observersRemoved=True,
            uploadGuardPassed=True,
            failure=None,
        )
        self.assertEqual(player.check_votes("test", normal), 1)
        for change in (
            dict(assertions=[]),
            dict(assertions=[{"pass": False}]),
            dict(status="FAIL"),
            dict(observersRemoved=False),
            dict(uploadGuardPassed=False),
            dict(stage="running"),
        ):
            with self.subTest(change=change), self.assertRaises(ValueError):
                player.check_votes("test", dict(normal, **change))
