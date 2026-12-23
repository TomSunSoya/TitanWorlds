"""The interrupted diagnostic may account for its own missing save and nothing else."""

from pathlib import Path
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import resumption as resume
from acceptance115 import player


class StateResumeTests(unittest.TestCase):
    def test_repeat_is_the_exact_original_pair_with_fresh_identifiers(self):
        raw = resume.load(resume.SC / "state-complete.json")["runs"]
        selected = resume.controls(resume.SC)
        self.assertEqual(len(selected), 20)
        self.assertEqual(selected[:-2], raw[:-2])
        self.assertEqual(
            selected[-2:], [dict(r, runId=r["runId"] + "-resume") for r in raw[-2:]]
        )
        self.assertFalse(set(r["runId"] for r in raw[-2:]) & {r["runId"] for r in selected})

    def test_both_plans_remain_immutable(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for name in ("state-complete.json", "state-resume.json"):
                shutil.copyfile(resume.SC / name, root / name)
            for name in ("state-complete.json", "state-resume.json"):
                path = root / name
                original = path.read_bytes()
                path.write_bytes(original + b"\n")
                with self.subTest(name=name), self.assertRaisesRegex(ValueError, "changed"):
                    resume.controls(root)
                path.write_bytes(original)

    def test_no_other_error_can_be_excused(self):
        name = resume.interruption()["cancelled"]
        event = dict(runId=name, error="cancelled")
        guard = dict(exits=[event], error="stopped batch")
        expected = [
            "guard receipt error recorded: stopped batch",
            "guard receipt cancelled true",
            f"guard receipt exit {name} exitCode -1 != 0",
            f"guard receipt exit {name} timed out/cancelled",
            f"guard receipt exit {name} error recorded: cancelled",
        ]
        resume.check_completed_control(guard, expected)
        for errors in ([], expected[1:], expected + ["mismatch"], expected * 2, expected[::-1]):
            with self.subTest(errors=errors), self.assertRaisesRegex(ValueError, "additional"):
                resume.check_completed_control(guard, errors)
        event["runId"] += "-resume"
        with self.assertRaisesRegex(ValueError, "additional"):
            resume.check_completed_control(guard, expected)

    def test_cold_sources_reject_an_interrupted_arm_or_different_slot(self):
        inputs = {}
        for group, rows in (("checks", resume.controls(resume.SC)),
                            ("flow", resume.load(resume.SC / "split-plan.json")["runs"])):
            for row in rows:
                if row.get("saveAndFingerprint"):
                    slot, rid = row["saveSlot"], row["runId"]
                    inputs[rid] = dict(
                        root=group, original=f"{group}/{row['build']}/{row['scenario']}/{rid}",
                        files=["run-probe-report.json", "saved-fingerprint.json",
                               f"saved/{slot}.dsv", f"saved/{slot}.dsv.twmeta"],
                    )
        self.assertEqual(len(player.cold_sources(resume.SC, inputs)), 16)
        old = resume.interruption()["cancelled"]
        newer = old + "-resume"
        wrong = inputs.copy()
        wrong[old] = wrong.pop(newer)
        with self.assertRaisesRegex(ValueError, "input set"):
            player.cold_sources(resume.SC, wrong)
        inputs[newer]["files"][-1] = "saved/other.dsv.twmeta"
        with self.assertRaisesRegex(ValueError, "source files"):
            player.cold_sources(resume.SC, inputs)

    def test_changed_pause_inventory_fails(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "resumed").mkdir()
            (root / "resumed/STOP-20261220-070349").write_bytes(b"cancel")
            (root / "inventory-checks-stop.json").write_bytes(b"{}")
            with self.assertRaisesRegex(ValueError, "inventories"):
                resume.check_interruption(root / "checks", [], {})

    def test_interruption_does_not_excuse_a_timeout_or_tree_change(self):
        note = resume.interruption()
        name = note["cancelled"]
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "run-probe-report.json").write_text(
                '{"status":"RUNNING","uploadGuardPassed":true,"runId":"' + name + '"}'
            )
            (root / "identity.json").write_text(
                '{"runId":"' + name + '","probeAssemblySha256":"r9","productSha256":"base"}'
            )
            rec = dict(tree=note["tree"], probe="r9", productSha256="base", runId=name)
            end = dict(exitCode=-1, cancelled=True, timedOut=False, savedArtifacts={})
            event = dict(end, exitedUtc=note["exitUtc"])
            updated = rec.copy()
            resume.exclude_interrupted(note, updated, root, event, end, "r9")
            self.assertEqual(updated["status"], "EXCLUDED")
            for changes in (dict(timedOut=True), dict(exitCode=0), dict(cancelled=False),
                            dict(savedArtifacts={"partial": "unused"})):
                with self.subTest(changes=changes), self.assertRaises(ValueError):
                    resume.exclude_interrupted(note, rec, root, event, {**end, **changes}, "r9")
            with self.assertRaises(ValueError):
                resume.exclude_interrupted(note, dict(rec, tree={}), root, event, end, "r9")
