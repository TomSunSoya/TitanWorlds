from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from phase115 import timeline, calibration


def trace(*items):
    return [
        dict(frame_index=i, ticks_in_frame=n, interval_ms=dt, event="")
        for i, (n, dt) in enumerate(items)
    ]


class PhaseAlignmentTests(unittest.TestCase):
    def test_zero_tick_frames_go_to_next_tick_except_at_end(self):
        frames, times = timeline(trace((0, 3), (0, 4), (3, 30), (0, 7), (1, 8), (0, 9)), 100, 104)
        self.assertEqual([f[1] for f in frames], [101, 101, 101, 104, 104, 104])
        self.assertEqual(dict(times), {101: 17, 102: 10, 103: 10, 104: 24})
        self.assertEqual(sum(times.values()), 61)

    def test_crossing_charges_elapsed_time_proportionally(self):
        frames, times = timeline(trace((3, 90), (1, 5)), 11518, 11522)
        self.assertEqual([11519, 11522], [r[1] for r in frames])
        self.assertEqual(times[11519], 30)
        self.assertEqual(sum(times[t] for t in (11520, 11521, 11522)), 65)

    def test_reject_incomplete_clock_and_nonfinite_frames(self):
        for frames in (
            trace((1, 30)),
            trace((2, float("nan"))),
            trace((2, 0)),
            trace((-1, 8), (3, 20)),
        ):
            with self.assertRaises(ValueError):
                timeline(frames, 90, 92)

    def test_instrument_groups_never_pool_or_substitute_missing_processes(self):
        def run(mode, tps, p95):
            return dict(
                build="29659",
                scenario="S2",
                mode=mode,
                productId="candidate",
                metrics=dict(tps=tps, frame_p95_ms=p95, frame_p99_ms=p95 + 1),
            )

        data = [run("M0", 30, 100)] * 3 + [run("M1", 30, 106)] * 4
        self.assertTrue(calibration(data)[0]["investigate"])
        self.assertFalse(calibration([run("M1", 30, 100)] * 4 + data[:3])[0]["investigate"])
        with self.assertRaises(ValueError):
            calibration(data[:-1])
