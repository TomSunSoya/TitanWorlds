"""Bind the one interrupted M2 control to its original receipt and replacement pair."""

from pathlib import Path

from mixed_ledger import require
from perf115_validation_v2 import load_json as load, sha_file as sha

REPO = Path(__file__).resolve().parents[4]
SC = REPO / "tests/Performance/Scenarios/1.1.5-rc2"
NOTE = REPO / "docs/release/evidence/1.1.5-rc2/state-interruption.json"
NOTE_SHA = "35b14395d7e70c5cdd6696e30ccb8287d2b5169536c55356e9287a0210ba87a4"


def interruption():
    require(sha(NOTE) == NOTE_SHA, "changed interruption record")
    return load(NOTE)


def controls(sc):
    note = interruption()
    original = sc / "state-complete.json"
    repeat = sc / "state-resume.json"
    require(
        sha(original) == note["originalPlan"]["sha256"]
        and sha(repeat) == note["replacementPlan"]["sha256"],
        "changed original or replacement plan",
    )
    before = load(original)["runs"]
    after = load(repeat)["runs"]
    require(
        len(before) == 20
        and [r["runId"] for r in before[-2:]] == [note["cancelled"], note["notLaunched"]]
        and [r["runId"] for r in after] == note["replacements"]
        and after == [dict(row, runId=row["runId"] + "-resume") for row in before[-2:]],
        "both interrupted control arms must be repeated unchanged",
    )
    return before[:-2] + after


def check_interruption(root, receipts, launches):
    """No general exemption for cancellations, even within the same directory."""
    note = interruption()
    rows = controls(SC)
    raw = root.parent
    require(
        sha(raw / "resumed/STOP-20261220-070349") == note["stop"]
        and sha(raw / "inventory-checks-stop.json") == note["before"]
        and sha(raw / "resumed/inventory-before.json")
        == sha(raw / "inventory-resume-before.json") == note["resume"] == note["before"],
        "interruption inventories or stop signal changed",
    )
    require(len(receipts) == 2, "missing or additional state batch")
    ordered = sorted(receipts, key=lambda p: load(p)["guardBatchStartUtc"])
    previous, repeat = map(load, ordered)
    original_ids = [r["runId"] for r in rows[:-2]] + [note["cancelled"]]
    require(
        sha(ordered[0]) == note["guardReceipt"]
        and previous["cancelled"] is True and previous["processedRuns"] == 19
        and [e["runId"] for e in previous["exits"]] == original_ids
        and previous["lastProcessExitUtc"] == note["exitUtc"]
        and previous["guardBatchEndUtc"] == note["guardEndUtc"]
        and previous["minPostExitGuardSeconds"] == note["guardSeconds"] >= 120
        and repeat["previousBatchEndUtc"] == previous["guardBatchEndUtc"]
        and repeat["cancelled"] is False and repeat["processedRuns"] == 2
        and [e["runId"] for e in repeat["exits"]] == note["replacements"]
        and set(launches) == set(original_ids + note["replacements"]),
        "incomplete or altered interrupted batch",
    )
    for name, folder in launches.items():
        key = "originalPlan" if name in original_ids else "replacementPlan"
        require(
            sha(folder / "plan-entry-source.json") == note[key]["sha256"]
            == load(folder / "launch.json")["planSha256"],
            "state launch used a different plan",
        )
    return previous["batchId"], note


def exclude_interrupted(note, rec, folder, event, end, probe_digest):
    report = load(folder / "run-probe-report.json")
    ident = load(folder / "identity.json")
    require(
        rec["tree"] == note["tree"]
        and rec["runId"] == report["runId"] == ident["runId"] == note["cancelled"]
        and rec["probe"] == ident["probeAssemblySha256"] == probe_digest
        and rec["productSha256"] == ident["productSha256"]
        and event["exitCode"] == end["exitCode"] == -1
        and event["cancelled"] is end["cancelled"] is True
        and event["timedOut"] is end["timedOut"] is False
        and event["exitedUtc"] == note["exitUtc"]
        and report["status"] == "RUNNING" and report["uploadGuardPassed"] is True
        and not end["savedArtifacts"] and not list((folder / "saved").glob("*")),
        "unrecognized cancellation or unexpected output",
    )
    rec.update(status="EXCLUDED", reason=note["reason"], cancelled=True)


def check_completed_control(guard, errors):
    # The generic verifier reports the last process's failure on every other
    # member of its batch. Require its entire diagnostic list, in order, after
    # binding the original receipt. No errors are permitted on the repeat.
    event = guard["exits"][-1]
    rid = event["runId"]
    require(
        rid == interruption()["cancelled"]
        and errors == [
            "guard receipt error recorded: " + guard["error"],
            "guard receipt cancelled true",
            f"guard receipt exit {rid} exitCode -1 != 0",
            f"guard receipt exit {rid} timed out/cancelled",
            f"guard receipt exit {rid} error recorded: " + event["error"],
        ],
        "additional state or guard errors on a completed control",
    )
