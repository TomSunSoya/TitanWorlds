import hashlib
from pathlib import Path
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from cold_activity import check_native_activity


class ColdActivityTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.activity = dict(
            laterRegisterTick=102, laterPlanet=103, laterItem=1101, laterProduct=1, laterConsumption=0
        )
        self.first = dict(activity=self.activity, firstLogicTick=101, registerNonEmptyPlanets=0)
        self.before = self.row(7, 1)
        self.current = self.row(7, 1)
        self.write("ready", 7)
        self.write("first", 7)

    def write(self, key, cycles, extra=0, active=1, entity=25):
        buf = struct.pack("<7i", 103, 1, entity, 1, cycles, extra, active)
        (self.root / (key + "-activity.bin")).write_bytes(buf)
        self.activity[key + "Activity"] = hashlib.sha256(buf).hexdigest()

    @staticmethod
    def row(cycles, active, products="", consumption=""):
        return {
            103: dict(
                ints=dict(Assemblers=1, Cycles=cycles, Active=active),
                low=dict(productregister=products, consumeregister=consumption),
            )
        }

    def verify(self, earlier=True):
        return check_native_activity(self.root, self.first, self.before, self.current, earlier)

    def test_empty_first_tick_and_later_production_are_distinct(self):
        self.assertTrue(self.verify())
        self.activity["laterRegisterTick"] = 101
        with self.assertRaises(ValueError):
            self.verify()
        self.activity["laterRegisterTick"] = -1
        with self.assertRaises(ValueError):
            self.verify()
        self.assertTrue(self.verify(False))

    def test_later_output_cannot_replace_first_tick_events(self):
        self.write("first", 8)
        self.current = self.row(8, 1)
        with self.assertRaisesRegex(ValueError, "productregister"):
            self.verify()
        self.first["registerNonEmptyPlanets"] = 1
        self.current = self.row(8, 1, "1101:1", "1001:1")
        self.assertFalse(self.verify())

    def test_missing_bonus_cycle_is_detected(self):
        self.write("first", 7, extra=1)
        with self.assertRaises(ValueError):
            self.verify()

    def test_mismatched_row_coverage_and_machine_are_detected(self):
        self.current[103]["ints"]["Assemblers"] = 2
        with self.assertRaises(ValueError):
            self.verify()
        self.current = self.row(7, 1)
        self.write("first", 7, entity=26)
        with self.assertRaises(ValueError):
            self.verify()

    def test_corrupt_binary_is_rejected(self):
        self.activity["firstActivity"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "digest"):
            self.verify()
        (self.root / "first-activity.bin").write_bytes(b"x")
        with self.assertRaisesRegex(ValueError, "truncated"):
            self.verify()
