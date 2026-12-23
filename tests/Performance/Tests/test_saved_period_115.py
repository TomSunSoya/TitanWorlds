from pathlib import Path
import struct
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import period


def world():
    stars = [
        {"index": n, "bodies": [{"index": j} for j in range(12 if n < 12 else 11)]}
        for n in range(20)
    ]
    stars[2]["bodies"][10].update(
        isMoon=True, orbitalPeriodSeconds=struct.unpack(">d", bytes.fromhex(period.BITS))[0]
    )
    return {
        "stars": stars, "schemaVersion": 9, "generatorVersion": "titanworlds-layout-4-astro",
        "galactic": {"maximum": 1},
        "input": {"seed": 4645, "isPeaceMode": False, "isSandboxMode": False},
    }


class PrecisionChecks(unittest.TestCase):
    def test_adjacent_double_that_used_to_break_the_contract(self):
        original = world()
        period.check_orbit(original)
        original["stars"][2]["bodies"][10]["orbitalPeriodSeconds"] = 966.80427764624994
        with self.assertRaisesRegex(ValueError, "planet 311"):
            period.check_orbit(original)

    def test_unrelated_success_cannot_substitute_for_the_real_fixture(self):
        for branch, key, value in [
            ("input", "seed", 20), ("galactic", "maximum", 2),
            ("input", "isPeaceMode", True), ("input", "isSandboxMode", True),
        ]:
            candidate = world()
            candidate[branch][key] = value
            with self.subTest(field=key), self.assertRaises(ValueError):
                period.check_orbit(candidate)
