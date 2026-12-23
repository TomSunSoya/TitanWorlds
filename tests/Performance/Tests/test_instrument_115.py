import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import instrument, player


class InstrumentTests(unittest.TestCase):
    root = Path(__file__).resolve().parents[1] / "Scenarios" / "1.1.5-rc3"

    def test_instrument_controls_only_change_mode_and_id(self):
        formal = player.load(self.root / "formal-plan.json")["runs"]
        records = instrument.plan(self.root)
        self.assertEqual(42, len(records))
        self.assertEqual(24, sum(bool(r.get("saveAndFingerprint")) for r in records))
        for field, value in (("width", 1024), ("mode", "M0"), ("product", "new")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                first = dict(records[0], **{field: value})
                instrument.check_plan(formal, [first] + records[1:])
        for bad in (records[1:], records[::-1], records + records[:1]):
            with self.subTest(n=len(bad)), self.assertRaises(ValueError):
                instrument.check_plan(formal, bad)

    def test_only_the_two_frozen_pairs_can_be_replaced(self):
        prior = self.root.with_name("1.1.5-rc2")
        initial, extra = instrument.historical_plan(prior), instrument.repeats(prior)
        result = instrument.replacements(initial, extra)
        self.assertEqual(42, len(result))
        self.assertEqual(extra, [b for a, b in zip(initial, result) if a != b])
        self.assertFalse(player.REPEAT_CONTROLS.intersection(r["runId"] for r in result))
        for bad in (extra[1:], extra[::-1], extra + extra[:1],
                    [dict(extra[0], saveSlot="other")] + extra[1:],
                    [dict(extra[0], windowSeconds=50)] + extra[1:]):
            with self.assertRaises(ValueError):
                instrument.replacements(initial, bad)

    def test_peak_retry_keeps_the_first_valid_observation_and_the_original_sample(self):
        with TemporaryDirectory() as path:
            folder = Path(path)
            (folder / "process-resources.csv").write_text(
                "working_set_bytes,peak_working_set_bytes\n2048,4096\n", encoding="utf-8"
            )
            audit = folder / "process-peak-retries.json"
            good = dict(sample=0, initial=1024, working=2048, peaks=[1536, 4096])
            for data in ([], [good], [dict(good, peaks=[4096])]):
                audit.write_text(json.dumps(data), encoding="utf-8")
                self.assertEqual(player.peak_readback(folder), data)
            for bad in ([good, good], [dict(good, working=2049)], [dict(good, sample=-1)],
                        [dict(good, initial=2048)], [dict(good, peaks=[2048, 4096])],
                        [dict(good, peaks=[8192])], [dict(good, peaks=[-1, 4096])],
                        [dict(good, peaks=[512, 1536, 4096])]):
                audit.write_text(json.dumps(bad), encoding="utf-8")
                with self.assertRaises(ValueError):
                    player.peak_readback(folder)

    def test_flags_individual_product_interference(self):
        def metric(tps, p95):
            return dict(tps=tps, frame_p95_ms=p95, frame_p99_ms=90)

        zero = [metric(50, 40)] * 3
        result = instrument.compare(zero, [metric(50, 42)] * 3)
        self.assertFalse(result["investigate"])
        self.assertTrue(instrument.compare(zero, [metric(52, 40)] * 3)["investigate"])
        self.assertTrue(instrument.compare(zero, [metric(48, 40)] * 3)["investigate"])
        self.assertTrue(instrument.compare(zero, [metric(50, 42.01)] * 3)["investigate"])
        with self.assertRaises(ValueError):
            instrument.compare(zero, zero[:2])
