"""Independent, synthetic checks for the planning report reader."""
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct
import tempfile
import unittest

from verify_player_pair import check_history, check_rules, vanilla_reference


class ResultChecks(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        root = Path(scratch.name)
        self.guid = "1aa5" * 8
        self.path = root / f"TW-Check-{self.guid}.twresult"
        self.source = root / "original.dsv"
        self.copy = root / f"TW-Upgraded-矿区-{self.guid[-15:]}.dsv"
        self.a = {"stars": [{}, {"bodies": [{"isMoon": False, "gas": False}]}]}
        self.b = {"stars": [{}, {"seed": 73, "bodies": [
            {"isMoon": False, "gas": False}, {"isMoon": True, "parentIndex": 0, "gas": False}]}],
            "designer": {"hosts": [{"host": 2, "nativeSeed": 73, "planets": {"bodies": [
                {"key": 12, "parent": 9, "giant": False, "includeVeins": 16, "excludeVeins": 2},
                {"key": 9, "parent": 0, "giant": False}]}}]}}
        self.scans = {201: Counter({1: 50}), 202: Counter({4: 100})}

    def write_result(self, *, tick=128, host=2, moons=1, name="original", label="矿区", coverage=1, suffix=b""):
        def text(value):
            data = value.encode()
            return struct.pack("<H", len(data)) + data
        payload = b"THR1 " + self.guid.encode() + text(name) + text(label)
        payload += struct.pack("<qHH5i14i", tick, 1, host, 1, 2, 0, moons, 1, coverage, *([0] * 13)) + suffix
        self.path.write_bytes(payload + hashlib.sha256(payload).digest())

    def check(self):
        return check_history(self.path, self.source, self.copy, 128, {2}, self.a, self.b, {201: self.scans[201]})

    def test_vanilla_marker_is_the_only_permitted_change(self):
        data = bytearray(57)
        data[:6] = b"VFSAVE"
        struct.pack_into("<i", data, 14, 8)
        struct.pack_into("<4i", data, 21, 0, 10, 35, 29659)
        struct.pack_into("<i", data, 53, 4)
        data += struct.pack("<i", 20200403) + bytes(17) + struct.pack("<Qii", 0, 13, 23)
        data += bytes(17) + b"\x01X" + struct.pack("<i", 11) + bytes(24)
        offset = len(data)
        data += struct.pack("<ii", 20200403, 20200403) + bytes(200)
        struct.pack_into("<q", data, 6, len(data))
        self.source.write_bytes(data)
        struct.pack_into("<i", data, offset, 20260401)
        self.copy.write_bytes(data)
        contract = dict(schemaVersion=13, upgrades=dict(hosts=[]), designer=dict(hosts=[]),
                        contractSha256="a", inputFingerprint="b")
        self.copy.with_suffix(".dsv.twmeta").write_text(json.dumps(dict(
            mainSaveBytes=len(data), mainSaveSha256=hashlib.sha256(data).hexdigest(),
            contractSha256="a", inputFingerprint="b", contract=contract)), encoding="utf-8")
        self.assertEqual(vanilla_reference(self.source, self.copy, offset + 50)[1], contract)
        struct.pack_into("<i", data, offset, 20200403)
        for changed in (57, offset + 4, len(data) - 1):
            wrong = data.copy()
            wrong[changed] ^= 1
            self.source.write_bytes(wrong)
            with self.assertRaisesRegex(ValueError, "outside"):
                vanilla_reference(self.source, self.copy, offset + 50)

    def test_named_history(self):
        self.write_result()
        result = self.check()
        self.assertEqual((result["before"], result["after"], result["moonsAfter"]), (1, 2, 1))
        self.assertEqual(check_rules(self.b, {2}, self.scans), 2)

    def test_wrong_provenance_or_coverage_with_valid_digest(self):
        for changes in (dict(tick=42), dict(host=1), dict(name="other"), dict(label="other"),
                        dict(label="../"), dict(moons=0), dict(coverage=2), dict(suffix=b"!")):
            with self.subTest(changes=changes):
                self.write_result(**changes)
                with self.assertRaises(ValueError):
                    self.check()

    def test_wrong_hash(self):
        self.write_result()
        data = self.path.read_bytes()
        self.path.write_bytes(data[:-1] + bytes([data[-1] ^ 1]))
        with self.assertRaises(ValueError):
            self.check()

    def test_changed_parent_or_minimum_resource_guarantee(self):
        for bad in (Counter({4: 0}), Counter({4: 73, 1: 60})):
            with self.assertRaisesRegex(ValueError, "mineral"):
                check_rules(self.b, {2}, {**self.scans, 202: bad})
        self.b["stars"][1]["bodies"][1]["parentIndex"] = 1
        with self.assertRaisesRegex(ValueError, "parent"):
            check_rules(self.b, {2}, self.scans)


if __name__ == "__main__":
    unittest.main()
