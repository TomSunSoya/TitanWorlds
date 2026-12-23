"""Replay the final 1.1.5 package from private files, without running the game.

Use --raw-root for the final campaign, not the superseded power-fix campaign.
All structures written to --output are derived. Original data is never edited.
"""

import argparse
import json
from pathlib import Path
import sys

from acceptance115 import delivery, instrument, manual, period, player, preflight, suite, tables, timing
from mixed_ledger import require
import verify_115_full as full


REPO = Path(__file__).resolve().parents[3]
SC = REPO / "tests/Performance/Scenarios/1.1.5-rc3"
EV = REPO / "docs/release/evidence/1.1.5-rc3"
SCHEMA = "titanworlds-local-115-player-1"


def canonical(value):
    # JSON keys for recipe IDs, tick counts and planet IDs are strings on disk.
    return json.loads(json.dumps(value, allow_nan=False, ensure_ascii=False))


def public_record(name, result):
    data = canonical(result)
    errors = []
    full._scan_for_leaks(data, name, errors)
    require(not errors, "unsafe evidence field " + str(errors[:2]))
    return data


def validate_checksums(repo, files):
    for rel, want in files.items():
        target = player.checked(repo, rel)
        require(target.is_file() and player.sha(target) == want, "changed bound file " + rel)


def required_files():
    """Every preregistration, measurement record, released reference and verdict is bound."""
    names = {
        "first-round.json",
        "formal-evidence.json",
        "formal-summary.json",
        "formal-secondary.json",
        "player-records.json",
        "independent-local.json",
        "compiled-inputs.json",
        "review-checks.json",
        "qualification.json",
        "m2-equivalence.json",
        "cold-r10-inputs.json",
        "cold-r10-builds.json",
        "goal-builds.json",
        "diagnostic-builds.json",
        "outlet-builds.json",
        "period-builds.json",
        "save-regression.json",
    }
    paths = {EV / name for name in names}
    paths.update(EV.parent / name for name in delivery.HISTORY.values())
    paths.update(SC.glob("*.json"))
    paths.update(SC.glob("*.md"))
    if (EV / "client-pending.json").is_file():
        paths.add(EV / "client-pending.json")
    paths.add(EV.parent / "1.1.5-rc2/superseded-index.json")
    paths.update(
        {
            SC / "PROTOCOL.md",
            SC / "INSTRUMENT.md",
            REPO / "scripts/Run-Performance.ps1",
            EV.parent / "1.1.5-full/probe-builds-r9.json",
            EV.parent.parent / "1.1.5-acceptance.md",
            EV.parent.parent / "1.1.5-measurements.md",
        }
    )
    return {f.relative_to(REPO).as_posix() for f in paths}


def verify_expected(index, records):
    actual = [run["runId"] for group in records["roots"] for b in group["batches"] for run in b["runs"]]
    require(sorted(actual) == index["expectedRunIds"], "unexpected or missing process")
    require(len(actual) == len(set(actual)), "duplicate process")
    rejected = [
        run["runId"]
        for group in records["roots"]
        for b in group["batches"]
        for run in b["runs"]
        if run["status"] == "EXCLUDED"
    ]
    require(sorted(rejected) == index["excludedRunIds"], "excluded process list differs")


def check_initial_batch(registered, batch, initial_plan):
    """The first 35 pairs and their save receipts must survive every extension."""
    runs = batch["runs"]
    require(
        registered["schema"] == "tw-115-initial-comparison-1"
        and registered["guard"] == batch["guardReceipt"]
        and len(runs) == 70 and sum("saved" in r for r in runs) == 36
        and registered["totals"] == dict(pairs=35, runs=70, saves=36)
        and [r["runId"] for r in runs] == [r["runId"] for r in initial_plan]
        and all(r["status"] == "PASS" for r in runs)
        and {r["runId"]: r["tree"]["sha256"] for r in runs} == registered["treeSha256s"],
        "initial measurements or save evidence changed",
    )


def collect_installations(raw):
    result = dict(chinese=manual.clean_sessions(raw), english=manual.english_session(raw))
    release = player.load(EV / "independent-local.json")["release"]
    if (EV / "client-pending.json").is_file():
        pending = delivery.pending_import(raw, release)
        fail_closed_equal("client-pending", pending)
        result["pendingImport"] = pending
        return result
    result["client"] = manual.verify_menu(raw / "cli", "29151", "rcc-cli-client")
    result["clientReceipts"] = delivery.manager_receipts(raw)
    result["clientImport"] = delivery.verify_client_import(
        raw, release,
        result["client"], result["english"]["session"],
    )
    return result


def player_records(raw):
    products = player.load(SC / "tested-products.json")["products"]
    rejected = player.load(raw / "tools/rejected.json")
    index = player.manifest(raw, products, rejected)
    index["preflight"] = preflight.audit_preflights(raw, index)
    return public_record("player index", index)


def qualification(raw, index):
    batches = [b for group in index["roots"] for b in group["batches"]]
    installs = collect_installations(raw)
    client = "client" in installs
    require(client == any(g["root"] == "cli" for g in index["roots"]), "unaccounted manager process")

    def boundary(name):
        return next(p["batches"] for p in index["roots"] if p["root"] == name)

    start = min(player.record_time(b["start"]) for b in boundary("formal"))
    initial = player.load(EV / "first-round.json")
    for tag, filename in (("plan", "formal-plan.json"), ("rule", "experiment.json")):
        path = SC / filename
        require(
            initial[tag] == dict(path=path.relative_to(REPO).as_posix(), sha256=player.sha(path)),
            "different first round registration",
        )
    check_initial_batch(initial, min(boundary("formal"), key=lambda b: player.record_time(b["start"])),
                        player.load(SC / "formal-plan.json")["runs"])
    for root in (
        "m2full",
        "checks",
        "flow",
        "read10",
        "period",
        "archive1",
        "worlds1",
        "diag1",
        "fault2",
        "goals",
        "backlog",
        "calibration",
        "clean1",
        "clean2",
        *(("cli",) if client else ()),
    ):
        require(
            max(player.record_time(b["end"]) for b in boundary(root)) <= start,
            "late qualification " + root,
        )
    require(sum(len(b["runs"]) for b in batches) == index["totals"]["processes"], "process count")
    return public_record(
        "qualification",
        dict(
            installations=installs,
            blockedOutputTests=delivery.blocked_output_tests(raw),
            period=period.verify(raw, SC, EV),
            states=suite.freeze_states(raw, SC),
            cold=player.check_cold_plan(raw, SC, EV),
            archives=suite.archive_loads(raw),
            diagnostics=suite.check_diagnostics(raw, SC, EV),
        ),
    )


def compare_formal(raw, output):
    spec, plans, entries = timing.layout(SC)
    timing.match_inputs(raw, SC, entries)
    require(
        player.sha(raw / "formal/samples/samples-manifest.json")
        == player.sha(SC / "formal-samples.json"),
        "formal samples changed",
    )
    evidence = player.load(EV / "formal-evidence.json")
    require(
        evidence["m2"]["rawRoot"] == "m2full"
        and player.checked(REPO, evidence["m2"]["plan"]["path"]) == (SC / "m2-complete.json").resolve(),
        "incomplete M2 observations cannot qualify timing",
    )
    require(
        evidence["status"] == "READY_FOR_CODEX" and len(evidence["groups"]) == 1, "wrong release scope"
    )
    group = evidence["groups"][0]
    require(
        group["name"] == group["rawRoot"] == "formal" and not group["excludedRuns"],
        "missing or excluded formal results",
    )
    for desc, f in (
        (group["experiment"], spec),
        (group["productManifest"], SC / "tested-products.json"),
        (group["probeManifest"], EV.parent / "1.1.5-full/probe-builds-r9.json"),
        (evidence["summary"], EV / "formal-summary.json"),
        (evidence["m2Evidence"], EV / "m2-equivalence.json"),
        (evidence["acceptance"], EV.parent.parent / "1.1.5-acceptance.md"),
    ):
        require(player.checked(REPO, desc["path"]) == f.resolve(), "wrong formal evidence binding")
    require(
        [player.checked(REPO, d["path"]) for d in group["plans"]] == plans, "formal plan substitution"
    )
    errors = []
    review = full.verify_document(
        evidence,
        dict(formal=str(raw / "formal"), m2full=str(raw / "m2full")),
        str(output / "formal"),
        str(REPO),
        errors,
    )
    require(
        not errors and review and review["pass"] and review["m2"]["pass"],
        "formal replay failed " + str(errors[:4]),
    )
    # verify_document already recomputed this JSON from all raw frame and tick
    # samples. Use the byte-bound numbers for secondary diagnostics.
    report = player.load(EV / "formal-summary.json")["groups"]["formal"]
    check = timing.confirm(report, entries)
    phases = timing.details(raw / "formal", report)
    controls = instrument.collect(raw, SC)
    interference = instrument.evaluate(raw, SC, report, controls)
    return public_record(
        "secondary",
        dict(
            primary=report["primary"],
            thresholdReview=check,
            detail=phases,
            instrumentRuns=controls,
            additionalCalibration=interference,
        ),
    )


def fail_closed_equal(name, derived):
    expected = player.load(EV / (name + ".json"))
    require(
        player.normalized(expected) == player.normalized(derived),
        name + " differs from raw observations",
    )


def reserve_output(raw, out, repo):
    raw, out, repo = map(lambda p: Path(p).resolve(), (raw, out, repo))
    require(
        raw.is_dir() and (raw / "inventory-before.json").is_file(),
        "expected the final private campaign root",
    )
    require(
        not out.is_relative_to(raw) and not out.is_relative_to(repo),
        "output overlaps a protected input",
    )
    require(
        not out.exists() or (out.is_dir() and not any(out.iterdir())), "output must be new or empty"
    )
    out.mkdir(parents=True, exist_ok=True)
    return out


def validate_installation_verdict(main, installations):
    keys = {"client", "clientReceipts", "clientImport"}
    present = keys.intersection(installations)
    complete = present == keys and "pendingImport" not in installations
    pending = not present and installations.get("pendingImport", {}).get("status") == "BLOCKED"
    require(complete or pending, "missing or ambiguous client decision")
    require(
        (main["clientStatus"], main["localVerdict"]) ==
        (("PASS", "GO") if complete else ("BLOCKED", "BLOCKED")),
        "client decision disagrees with the evidence",
    )
    return complete


def replay(raw, out):
    main = player.load(EV / "release-index.json")
    require(main["schema"] == SCHEMA and main["localVerdict"] in ("GO", "BLOCKED"), "bad local index")
    require(required_files() <= set(main["files"]), "unbound evidence")
    validate_checksums(REPO, main["files"])
    manifest = delivery.verify_package(REPO, raw, SC, EV)
    require(manifest == main["package"], "archive binding changed")
    fail_closed_equal("review-checks", delivery.follow_up(raw, EV))
    fail_closed_equal("save-regression", period.offline(raw, SC))
    print("Verified the release ZIP, both DLL builds and validation logs.", flush=True)
    records = player_records(raw)
    verify_expected(main, records)
    fail_closed_equal("player-records", records)
    print("Verified process identities, raw trees, exclusions, guards and inventories.", flush=True)
    checks = qualification(raw, records)
    fail_closed_equal("qualification", checks)
    complete = validate_installation_verdict(main, checks["installations"])
    print("Verified saves, cold reads, faults, material balances and view controls.", flush=True)
    formal = compare_formal(raw, out)
    fail_closed_equal("formal-secondary", formal)
    paper = EV.parent.parent / "1.1.5-measurements.md"
    summary = player.load(EV / "formal-summary.json")["groups"]["formal"]
    require(
        tables.render(summary, formal) == paper.read_text(encoding="utf-8"),
        "the human-readable measurement tables no longer agree with the replay",
    )
    return dict(
        schema=SCHEMA,
        passed=complete,
        evidenceVerified=True,
        localVerdict=main["localVerdict"],
        performancePassed=True,
        package=manifest,
        counts=records["totals"],
        primary=formal["primary"],
        clientInstallVerified=complete,
        externalReleaseAuthorized=False,
    )


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--raw-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args(argv)
    raw = args.raw_root.resolve()
    try:
        out = reserve_output(raw, args.output, REPO)
    except (OSError, ValueError) as problem:
        print("Invalid inputs:", str(problem), file=sys.stderr)
        return 2
    try:
        result = replay(raw, out)
    except Exception as error:
        result = dict(schema=SCHEMA, passed=False, reason=type(error).__name__, error=str(error)[:750])
    text = json.dumps(result, indent=2, allow_nan=False, ensure_ascii=False)
    with (out / "verification.json").open("x", encoding="utf-8") as fp:
        fp.write(text + "\n")
    print(text)
    if result["passed"]:
        return 0
    return 3 if result.get("evidenceVerified") else 1


if __name__ == "__main__":
    sys.exit(main())
