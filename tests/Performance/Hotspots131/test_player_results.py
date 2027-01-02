"""Small, synthetic checks of the evidence gates. No DSP binary or save file needed."""
import csv
import io
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

import player_results as results
import verify_save_payload as payload
import compare_assault as assault
import verify_round2 as round2


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        (self.folder / "isolated.flag").touch()

    def test_six_large_and_one_small_exclude_warmup(self):
        def write(changed=False):
            with (self.folder / "scans.tsv").open("w", newline="") as out:
                rows = csv.writer(out, delimiter="\t")
                rows.writerow("phase seed planet algorithm theme radius bytes ms scanHash rawHash".split())
                for i, body in enumerate([110, 110, 111, 106, 108, 115, 401, 101, 1007] + results.BIG):
                    marker = "b" if changed and i == 0 else "a"
                    rows.writerow(["measurement" if i else "warmup", 20, body, 1, 3,
                                   min(max(i, 1) * 100 + 100, 1000), 8, i or 999, marker * 64, "-"])
        write()
        bodies, samples, times = results.scan(self.folder, False)
        self.assertEqual(len(bodies), 14)
        self.assertEqual(samples["warmup"], 999)
        self.assertEqual(times, {"total": 105, "five_x": 69, "one_x": 1})
        with self.assertRaisesRegex(ValueError, "raw regeneration"):
            results.scan(self.folder, True)
        write(changed=True)
        with self.assertRaisesRegex(ValueError, "Warmup result"):
            results.scan(self.folder, False)

    def test_append_is_a_subphase_of_the_same_six_bodies(self):
        lines = [f"TW_AREA_VEINS planet={planet} scale=5 actualSolid=512 appendMs={i}.00"
                 for i, planet in enumerate(results.BIG, 1)]
        records, samples = results.placement_times("\n".join(
            ["TW_AREA_VEINS planet=111 scale=1.5 appendMs=100"] + lines))
        self.assertEqual(sum(samples), 21)
        self.assertEqual([int(r["planet"]) for r in records], results.BIG)
        with self.assertRaisesRegex(ValueError, "placement sample"):
            results.placement_times("\n".join(lines + [lines[0]]))

    def test_length_prefixed_preview_does_not_hide_game_byte_changes(self):
        def saved(preview, body=b"progress"):
            image = b"\x89PNG\r\n\x1a\n" + preview + b"\0\0\0\0IEND\xaeB\x60\x82"
            header = bytearray(57)
            header[:6] = b"VFSAVE"
            size = 57 + len(image) + len(body)
            struct.pack_into("<qi", header, 6, size, 8)
            struct.pack_into("<qqi", header, 37, 62018, len(preview) + 123, len(image))
            stream = io.BytesIO(header + image + body)
            protected, count = payload.split(stream, size, 62018)
            self.assertEqual(count, len(image))
            return protected, stream

        a, left = saved(b"small")
        b, right = saved(b"larger-IEND-VFSAVE")
        self.assertEqual(a, b)
        self.assertEqual(payload.compare([left, right])["payload_bytes"], len(b"progress"))
        for change in (b"progres", b"Progress", b"progress!"):
            with self.assertRaisesRegex(ValueError, "Different payload"):
                payload.compare([saved(b"a")[1], saved(b"b", change)[1]])
        with self.assertRaisesRegex(ValueError, "Invalid preview size"):
            damaged = bytearray(saved(b"img")[1].getvalue())
            struct.pack_into("<i", damaged, 53, len(damaged))
            payload.split(io.BytesIO(damaged), len(damaged), 62018)

    def test_plan_needs_all_five_contracts(self):
        def rows(last):
            return "\n".join(f"PLAN sample={i} verify={i+2} preview={i+10} result={h * 64}"
                             for i, h in enumerate(["a"] * 4 + [last], -1))
        self.assertEqual(results.migration(rows("a"))[2], {"verify": 3.5, "preview": 11.5})
        with self.assertRaisesRegex(ValueError, "contract"):
            results.migration(rows("b"))

    def test_battle_comparison_keeps_hp_and_beams_separate(self):
        header = "\t".join(assault.COLUMNS) + "\n"
        rows = [f"{i}\t12\t12\t3\t2\t100\t1\t80\t100" for i in range(2650, 9850)]
        before = assault.parse_trace(header + "\n".join(rows))
        rows[4] = rows[4].replace("\t3\t", "\t2\t")
        rows[-1] = rows[-1].replace("\t80\t", "\t70\t")
        after = assault.parse_trace(header + "\n".join(rows))
        changes = assault.compare(before, after)
        self.assertEqual(set(changes), {"beams", "currentHp"})
        self.assertEqual(changes["beams"]["first"], 2654)
        self.assertEqual(changes["currentHp"]["maximum_difference"], 10)
        self.assertEqual(assault.hp_summary(before, after)["max_delta"], 10)
        after[-1] = after[-1][:-1] + (120,)
        summary = assault.hp_summary(before, after)
        self.assertEqual(summary["max_delta"], 0)
        self.assertEqual(summary["absolute_hp_delta_counts"], {0: 7199})
        self.assertEqual(summary["longest_different_run"], 0)
        self.assertEqual(summary["different_capacity_or_entity_count"], 1)
        rows[10] = rows[9]
        with self.assertRaisesRegex(ValueError, "misaligned"):
            assault.parse_trace(header + "\n".join(rows))

    def test_missed_tick_and_power_loss_fail(self):
        rows = [[i, 1934 + 120 * i, 11879, 9216, 1, 1, 10, 100, 30, 30, 2, i, i, 0, 0, "af"]
                for i in range(13)]

        def read():
            text = "\n".join("\t".join(map(str, row)) for row in rows)
            (self.folder / "dense.tsv").write_text(text)
            return results.dense(self.folder, True)

        self.assertEqual(read()[0]["snapshots"], rows)
        rows[3][1] += 1
        with self.assertRaisesRegex(ValueError, "ticks"):
            read()
        rows[3][1] -= 1
        rows[6][8] -= 1
        with self.assertRaisesRegex(ValueError, "Power"):
            read()

    def test_median_uses_paired_ratios_and_enforces_order(self):
        pairs = ["a1:b1", "a2:b2", "a3:b3"]
        times = {"a1": 100, "b1": 90, "b2": 180, "a2": 300, "a3": 200, "b3": 210}
        inputs = {"base": results.REFERENCE, "next": "a" * 64}

        def capture(root, name, arm, action, qualify):
            index = list(times).index(name)
            cfg = dict(slot="fixture", writerBuild=29659, main="x", side="y", probe="p", options="o",
                       core=inputs[arm], zip="z")
            row = dict(start=str(index) + "0", finish=str(index) + "1", metrics_ms={"preview": times[name]})
            return cfg, "same", row

        with patch.object(results, "capture", capture), patch.object(results, "check_pair"), \
                patch.object(results, "digest", return_value="z"):
            report = results.summarize(self.folder, "upgrade-profile", pairs)
            self.assertAlmostEqual(report["median_percent"]["preview"], -10)
            with self.assertRaisesRegex(ValueError, "order"):
                results.summarize(self.folder, "upgrade-profile", list(reversed(pairs)))
            with self.assertRaisesRegex(ValueError, "Three pairs"):
                results.summarize(self.folder, "upgrade-profile", pairs[:2])

    def test_round2_verifier_checks_ab_ba_ab_and_native_calls(self):
        rep = round2.read("native-r2")
        bad = {**rep, "pairs": [list(rep["pairs"][0]), list(rep["pairs"][1]), list(rep["pairs"][2])]}
        bad["pairs"][0] = [{**bad["pairs"][0][0]}, {**bad["pairs"][0][1], "native_calls": 0}]
        with self.assertRaisesRegex(ValueError, "native call count"):
            round2.check_pairs(bad, "native")
        rev = {**rep, "pairs": [rep["pairs"][1], rep["pairs"][0], rep["pairs"][2]]}
        with self.assertRaisesRegex(ValueError, "AB/BA/AB"):
            round2.check_pairs(rev, "native")


if __name__ == "__main__":
    unittest.main()
