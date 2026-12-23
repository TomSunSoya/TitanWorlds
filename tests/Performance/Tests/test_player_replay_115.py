import contextlib
import io
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
import verify_115_player as replay


class ReplayChecks(unittest.TestCase):
    def test_blocked_replay_has_a_distinct_nonzero_exit(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            raw = root / "raw"
            raw.mkdir()
            (raw / "inventory-before.json").write_bytes(b"{}")
            for code, outcome in (
                (0, dict(passed=True, evidenceVerified=True)),
                (3, dict(passed=False, evidenceVerified=True, localVerdict="BLOCKED")),
                (1, dict(passed=False, error="changed file")),
            ):
                target = root / str(code)
                with patch.object(replay, "replay", return_value=outcome), contextlib.redirect_stdout(io.StringIO()):
                    self.assertEqual(replay.main(["--raw-root", str(raw), "--output", str(target)]), code)
                self.assertEqual(replay.player.load(target / "verification.json"), outcome)

    def test_client_is_a_separate_required_gate(self):
        ok = dict(localVerdict="GO", clientStatus="PASS")
        blocked = dict(localVerdict="BLOCKED", clientStatus="BLOCKED")
        verified = dict(client={"client": True}, clientReceipts=[1, 2], clientImport={"loaderCount": 12})
        pending = dict(pendingImport={"status": "BLOCKED"})
        self.assertTrue(replay.validate_installation_verdict(ok, verified))
        self.assertFalse(replay.validate_installation_verdict(blocked, pending))
        for index, trial in (
            (ok, pending), (blocked, verified), (ok, {}), (blocked, {}),
            (ok, {**verified, **pending}), (blocked, dict(pending, clientReceipts=[])),
            (ok, dict(client={"client": True})), (dict(blocked, localVerdict="GO"), pending),
        ):
            with self.assertRaises(ValueError):
                replay.validate_installation_verdict(index, trial)

    def test_preview_distinguishes_moons_and_gas_products(self):
        sample = dict(stars=[dict(planets=[
            dict(parentPlanetId=0, type="Ice"), dict(parentPlanetId=102, type="Ocean"),
            dict(parentPlanetId=0, type="Gas", gas=dict(items=[1121, 1120])),
            dict(parentPlanetId=0, type="Gas", gas=dict(items=[1011, 1120])),
        ])])
        self.assertEqual(replay.manual.preview_composition(sample), dict(rocky=1, moons=1, gas=1, ice=1))
        sample["stars"][0]["planets"][-1]["gas"]["items"] = [0]
        with self.assertRaises(ValueError):
            replay.manual.preview_composition(sample)

    def test_complete_first_batch_required_before_extensions(self):
        runs = [dict(runId=str(n), status="PASS", tree=dict(sha256=str(n))) for n in range(70)]
        for run in runs[:36]:
            run["saved"] = {}
        index = dict(schema="tw-115-initial-comparison-1", guard="guard",
                     totals=dict(pairs=35, runs=70, saves=36),
                     treeSha256s={r["runId"]: r["tree"]["sha256"] for r in runs})
        batch = dict(runs=runs, guardReceipt="guard")
        replay.check_initial_batch(index, batch, runs)
        for bad in (dict(batch, runs=runs[::-1]), dict(batch, guardReceipt="different"),
                    dict(batch, runs=runs[:-1]),
                    dict(batch, runs=runs[:-1] + [dict(runs[-1], tree=dict(sha256="different"))])):
            with self.assertRaises(ValueError):
                replay.check_initial_batch(index, bad, runs)
        del runs[0]["saved"]
        with self.assertRaises(ValueError):
            replay.check_initial_batch(index, batch, runs)

    def test_measured_save_rejects_a_changed_value_even_if_all_hash_fields_were_copied(self):
        body = dict(inputFingerprint="a", contractSha256="b", period=1.0, gameVersion="29151")
        old = dict(schema="titanworlds-p2-savemeta", schemaVersion=2, pluginVersion="1.1.3",
                   inputFingerprint="a", contractSha256="b", contract=body)
        new = dict(old, pluginVersion="1.1.5")
        self.assertEqual(replay.player.same_saved_world(old, new, "1.1.5"), replay.player.normalized(body))
        for changed in (dict(new, contract=dict(body, period=1.0000000000000002)),
                        dict(new, contract=dict(body, gameVersion="29659")),
                        dict(new, schemaVersion=1), old, dict(new, inputFingerprint="c")):
            with self.assertRaises(ValueError):
                replay.player.same_saved_world(old, changed, "1.1.5")

    def test_short_window_exclusions_require_both_exact_source_and_exact_errors(self):
        source = replay.EV.with_name("1.1.5-rc2") / "m2-incomplete.json"
        original = replay.player.load(source)
        for item in original["rows"]:
            record = dict(runId=item["runId"], tree=item["tree"])
            replay.player.short_window_exclusion(source, record, item["errors"])
            self.assertEqual(record["status"], "EXCLUDED")
            for changes in (dict(tree={}), dict(runId="new-run")):
                with self.assertRaises(ValueError):
                    replay.player.short_window_exclusion(source, dict(record, **changes), item["errors"])
            with self.assertRaises(ValueError):
                replay.player.short_window_exclusion(source, record, ["different failure"])

    def test_compilation_inputs_reject_extra_files_and_changes(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            tree = root / "src" / "deep"
            tree.mkdir(parents=True)
            src = tree / "Test.cs"
            src.write_bytes(b"before\n")
            for item in replay.delivery.BUILD_FILES:
                script = root / item
                script.parent.mkdir(exist_ok=True)
                script.write_bytes(b"build\n")
            expected = replay.delivery.compiled_files(root)
            self.assertEqual(len(expected), 4)
            src.write_bytes(b"before\r\n")
            self.assertEqual(expected, replay.delivery.compiled_files(root))
            src.write_bytes(b"after\n")
            self.assertNotEqual(expected, replay.delivery.compiled_files(root))
            src.write_bytes(b"before\n")
            (tree / "Extra.cs").write_text("other")
            self.assertNotEqual(expected, replay.delivery.compiled_files(root))

    def test_frozen_source_inventory(self):
        # A future checkout may compile a newer version. The actual replay
        # checks the working files, while this test checks the saved inventory.
        proof = replay.player.load(replay.EV / "compiled-inputs.json")
        files = proof["files"]
        self.assertEqual(len(files), proof["count"])
        self.assertEqual(replay.player.normalized(files), replay.delivery.SOURCE_HASH)
        self.assertEqual(proof["sourceSha256"], replay.delivery.SOURCE_HASH)
        self.assertIn("src/GameIntegration/ProductionSteps.cs", files)

    def test_old_release_refusal_is_not_a_generic_error(self):
        coverage = dict(planned=24, validated=22, complete=False)
        reasons = [
            "formal: M2 qualification must precede timing",
            "release: required save_seconds comparison missing",
        ]
        previous = {
            "pass": False,
            "releaseStatus": "BLOCKED",
            "m2": {"pass": True},
            "originalPlanCoverage": {"formal": coverage},
            "errors": reasons,
        }
        verify = replay.delivery.validate_historical_refusal
        self.assertEqual(verify(previous), coverage)
        for changes in (
            {"pass": True},
            {"errors": ["missing file"]},
            {"errors": reasons[:1]},
            {"errors": reasons[1:]},
            {"m2": {"pass": False}},
            {"originalPlanCoverage": {"formal": dict(coverage, validated=24)}},
        ):
            with self.subTest(change=changes), self.assertRaises(ValueError):
                verify(dict(previous, **changes))

    def test_early_power_fallback_has_one_detach_and_six_at_exit(self):
        feature = "SingleInputSmelt"
        rest = sorted(replay.player.FEATURES - {feature})

        def detach(name):
            return f"TW_FEATURE_UNINSTALLED feature={name}"

        log = [detach(feature), "TW_FEATURE_DISABLED_BEFORE_LOAD feature=" + feature]
        log += [detach(k) for k in rest]
        check = replay.player.check_power_teardown
        check("\n".join(log))
        for bad in (log[1:], log[:-1], [log[1], log[0]] + log[2:], log + [log[-1]]):
            with self.subTest(lines=bad), self.assertRaises(ValueError):
                check("\n".join(bad))

    def test_refuse_output_under_inputs_or_nonempty(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            raw, repo = base / "raw", base / "repo"
            raw.mkdir()
            repo.mkdir()
            (raw / "inventory-before.json").write_text("{}")
            for path in (raw, repo, raw / "subdir", repo / "subdir", base):
                with self.subTest(output=path), self.assertRaises(ValueError):
                    replay.reserve_output(raw, path, repo)
            self.assertEqual(replay.reserve_output(raw, base / "new", repo), (base / "new").resolve())
            self.assertEqual((raw / "inventory-before.json").read_text(), "{}")

    def test_bound_file_must_be_present_and_exact(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            path = base / "sample"
            path.write_bytes(b"1234")
            refs = {"sample": replay.player.sha(path)}
            replay.validate_checksums(base, refs)
            path.write_bytes(b"1235")
            with self.assertRaisesRegex(ValueError, "changed"):
                replay.validate_checksums(base, refs)
            with self.assertRaisesRegex(ValueError, "changed"):
                replay.validate_checksums(base, {"other": refs["sample"]})

    def test_rejects_missing_duplicate_or_changed_exclusions(self):
        a, b = dict(runId="a", status="PASS"), dict(runId="b", status="EXCLUDED")
        spec = dict(expectedRunIds=["a", "b"], excludedRunIds=["b"])

        def check(rows):
            replay.verify_expected(spec, dict(roots=[dict(batches=[dict(runs=rows)])]))

        check([a, b])
        for bad in ([a], [a, b, b], [a, dict(b, status="PASS")]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                check(bad)

    def test_refuse_nonpublic_payload(self):
        with self.assertRaisesRegex(ValueError, "unsafe"):
            replay.public_record("example", {"detail": r"C:\Private\sample"})
        with self.assertRaises(ValueError):
            replay.public_record("example", {"number": float("nan")})

    def test_replay_rejects_partial_results(self):
        self.assertIn("docs/release/1.1.5-acceptance.md", replay.required_files())
        self.assertIn(
            "tests/Performance/Scenarios/1.1.5-rc3/formal-plan.json", replay.required_files()
        )
        self.assertIn("docs/release/evidence/1.1.5-rc3/m2-equivalence.json", replay.required_files())
