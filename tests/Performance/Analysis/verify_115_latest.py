"""Offline replay of the 29659-only candidate. Does not start a Player or change input files."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import re
from statistics import median
from zipfile import ZipFile

from acceptance115 import delivery, instrument, manual, period, player, state, suite, timing
from acceptance115.player import checked, load, normalized, sha, record_time
from mixed_ledger import require
import perf115_full_compare as compare
import verify_115_full as full
from save_origin import writer_build

REPO = Path(__file__).resolve().parents[3]
SC = REPO / "tests/Performance/Scenarios/1.1.5-settlement"
EV = REPO / "docs/release/evidence/1.1.5-settlement"
REPORT = REPO / "docs/release/1.1.5-acceptance.md"
ZIP = "1e39685eb52b728c549ef9f2d9ae49a987b6bd7174fe99f0464b817b66a2f40c"
DLL = "dc73275788cb54ee74bf7f8e8cd1e8fef295374df70033fdd73f97018d1f856e"
CAND = "candidate-1.1.5-latest"
SOURCE = "f9d35c86430a7874cb4f9f52925e99a3aa841aaba79ac56957edf575d1552d2d"
BATCH = "3776f295afe5b1c276bb03426e841def7d43499d671f6478e6b40b4c77a2e264"
MANUAL = ["fresh-client-install", "zh-en-game-ui", "2x-birth-continue", "menu-save-restart", "interactive-downgrade",
          "single-and-quad-new-game-buttons", "starmap-and-travel", "desktop-presentation"]


def package():
    require(normalized(delivery.compiled_files(REPO)) == SOURCE, "source inventory drift")
    build = load(EV / "independent-local.json")
    entries = build["release"]
    path = REPO / "dist/TitanWorlds.zip"
    require(sha(path) == ZIP == entries["sha256"] == build["rebuild"]["zip"]
            and path.stat().st_size == entries["bytes"] and not build["network"], "wrong package")
    require(sha(REPO / "dist/TitanWorlds/TitanWorlds.dll") == DLL == build["rebuild"]["dll"] == build["dll"],
            "wrong plugin DLL")
    with ZipFile(path) as z:
        files = {"README.md": "packaging/README.md", "manifest.json": "manifest.json",
                 "icon.png": "icon.png", "BepInEx/plugins/TitanWorlds.dll": "dist/TitanWorlds/TitanWorlds.dll"}
        require(len(z.namelist()) == 4 and set(files) == set(z.namelist()) == set(entries["entries"]), "ZIP entries")
        for key, source in files.items():
            data = z.read(key)
            require(data == (REPO / source).read_bytes() and entries["entries"][key] ==
                    {"sha256": hashlib.sha256(data).hexdigest(), "bytes": len(data)}, "different ZIP content")
    return entries


def read_groups(raw, *, prereview=False):
    """Require exactly the planned automatic work and the recorded installation sessions."""
    require(sha(SC / "noninteractive.json") == BATCH, "changed batch configuration")
    registration = load(SC / "noninteractive.json")
    require(sha(REPO / "tests/Performance/AudioFixture/NullAudio.cs") == registration["source"], "audio source")
    require(not registration["retained"], "unexpected exclusions")
    products = load(SC / "tested-products.json")["products"]
    manifest = player.manifest(raw, products, {})
    expected = {
        "m2next": ["m2-resume"], "checks": ["state-complete"],
        "flow": ["split-plan"], "read10": ["cold"], "archive1": ["upgrade", "cold"],
        "diag1": ["automatic"], "fault2": ["faults"], "goals": ["goal"], "backlog": ["outlet"],
    }
    if not prereview:
        _, plans, _ = timing.layout(SC)
        expected.update(calibration=["instrument-plan"], formal=[p.stem for p in plans])
    require(set(expected) == {g["root"] for g in manifest["roots"]}, "missing or extra batch")
    ordered = []
    ids = set()
    registered = load(SC / "diagnostic-index.json")
    triggers = []
    for group in manifest["roots"]:
        name = group["root"]
        root = raw / name
        require(len(group["batches"]) == len(expected[name]), "number of batches " + name)
        automatic = name in registration["groups"]
        if automatic:
            digests = registration["groups"][name]
            require(group["source"] == [digests[k] for k in ("products", "probe", "samples")],
                    "environment drift " + name)
        for batch, label in zip(group["batches"], expected[name]):
            ordered.append((batch["start"], batch["end"]))
            path = root / (label + ".json")
            if name in ("formal", "calibration", "m2next"):
                path = SC / path.name
            elif name in ("checks", "flow"):
                require(sha(root / "checks.json") == sha(SC / path.name), "state inputs")
                path = SC / path.name
            elif name == "read10":
                require(sha(path) == sha(SC / "cold-r10-plan.json"), "cold manifest")
            elif label == "cold":
                require(sha(path) == load(SC / (name + "-cold.json"))["sha256"], "archival cold plan")
            elif name == "diag1":
                require(sha(path) == registration["autoPlan"], "diagnostic plan")
                original = registered["diag1/automatic.json"]["rows"]
                require([e["runId"] for e in original if "-tour-" not in e["runId"]] ==
                        [e["runId"] for e in load(path)["runs"]], "wrong diagnostic selection")
            else:
                require(sha(path) == registered[name + "/" + path.name]["sha256"], "changed run list " + label)
            for run, arm in zip(batch["runs"], load(path)["runs"], strict=True):
                rid = run["runId"]
                require(rid not in ids and run["build"] == "29659" and run["status"] == "PASS"
                        and run["planSha256"] == sha(path) and rid == arm["runId"], "substituted process " + rid)
                ids.add(rid)
                d = checked(root, run["path"])
                require(player.plan_row(d) == arm, "plan drift " + rid)
                if not run["logChecks"]["unloaded"]:
                    # In batch mode Unity does not mirror the loader log. Its last
                    # line can be lost on quit. Do not infer a full unload marker.
                    loader = (d / "BepInEx-LogOutput.log").read_text(encoding="utf-8-sig")
                    features = player.installed_features(run["product"])
                    require(automatic and loader.count("TW_PERF_OBSERVERS_REMOVED") == 1
                            and loader.count("TW_PERF_END PASS") == 1
                            and set(run["logChecks"]["uninstalled"]) == features
                            and loader.count("TW_FEATURE_UNINSTALLED feature=") == len(features)
                            and "Peak Allocated memory" in (d / "Player.log").read_text(encoding="utf-8-sig", errors="replace"),
                            "incomplete teardown evidence " + rid)
                require(automatic, "unexpected interactive entry")
                log = (d / "Player.log").read_text(encoding="utf-8-sig", errors="replace")
                launch = load(d / "launch.json")
                require(launch["args"].count("-batchmode") == 1 and "-nosound" in launch["args"]
                        and "Patching [Assembly-CSharp] with [NullAudio]" in log
                        and (d / "audio-fixture.txt").read_text().strip() == run["gameMvid"].lower() + " null-source-only",
                        "different audio or display conditions " + rid)
                ident = load(d / "identity.json")
                require(ident["actualWorkers"] == 15 and ident["screenWidth"] == arm["width"]
                        and ident["screenHeight"] == arm["height"], "resolution or worker drift " + rid)
                if arm["product"] == CAND:
                    loader_log = (d / "BepInEx-LogOutput.log").read_text(encoding="utf-8-sig", errors="replace")
                    require("TW_SMELT_PLAIN_COMPLETION enabled=True" in loader_log, "completion branch not authorized " + rid)
                if arm.get("saveAndFingerprint") and arm["product"] == CAND:
                    m = load(d / "run-probe-report.json")["measurements"]
                    status = m["features.afterSave"]["GalaxySaveLock"].split("|")[0]
                    require(status in ("enabled", "active"), "save feature not installed")
                    if status == "active":
                        triggers.append(rid)
    ordered.sort()
    require(all(record_time(a[1]) <= record_time(b[0]) for a, b in zip(ordered, ordered[1:])), "batch overlap")
    require(len(manifest["inventory"]["comparisons"]) >= len(ordered) + 1, "incomplete inventories")
    if not prereview:
        require(any("-s1-m0-" in rid for rid in triggers), "no formal S1 scan-lock trigger")
    return dict(totals=manifest["totals"], active=triggers, evidence=normalized(manifest),
                groups={g["root"]: [dict(guard=b["guardReceipt"], tail=b["tail"],
                         runs=[dict(id=r["runId"], sha=r["tree"]["sha256"], assertions=r.get("assertions"))
                               for r in b["runs"]]) for b in g["batches"]] for g in manifest["roots"]},
                inventory=manifest["inventory"], incomplete={})


def offline(raw):
    suite_log = (raw / "latest/summary.log").read_text(encoding="utf-8-sig")
    counts = dict((name, int(value)) for name, value in re.findall(
        r"^29659 (\S+) 0 Validation tests: (\d+) passed, 0 failed\.", suite_log, re.M))
    require(len(counts) == 15 and counts["default"] == 496 and counts["compatibility"] == 29
            and all(value > 0 for value in counts.values()), "incomplete validation suites")
    for marker in ("harmony3", "harmony4", "ci", "portable", "probe", "perf"):
        require(re.search(r"^(29659 )?" + marker + " 0 ", suite_log, re.M), "offline check " + marker)
    logs = {}
    for path in sorted((raw / "latest").glob("*.log")):
        logs[path.name] = sha(path)
    for name, markers in {
        "latest/29659-save-readback.log": ["7 passed, 0 failed"],
        "latest/29659-mono.log": ["PASS GalaxySaveLock native bytes", "feature=GalaxySaveLock patches=1"],
        "logs/stbscan-29659.log": [DLL, "completed worlds=5000 bodies=1163664 unstable=0 errors=0 replayed=252"],
        "logs/stbdamage-29659.log": [DLL, "PASS scaled=True byteFlip=1 restored=3", "PASS scaled=False byteFlip=1 restored=3"],
        "logs/stbhooks-29659.log": [DLL, "PASS hits=2 removed=all"],
        "logs/stable-driver.log": ["driver safety PASS"],
        "logs/release-check.log": [ZIP, "Offline checks passed."],
        "logs/build-independent.log": [DLL, ZIP],
        "logs/build-delivery.log": [DLL, ZIP],
    }.items():
        content = (raw / name).read_text(encoding="utf-8-sig", errors="replace")
        require(all(marker in content for marker in markers), "offline log " + name)
        logs[name] = sha(raw / name)
    cases = {}
    for main in sorted((raw / "cases/stbscan-29659").glob("trial-*.dsv")):
        side = main.with_suffix(".dsv.twmeta")
        data = load(side)
        require(data["mainSaveSha256"] == sha(main) and data["mainSaveBytes"] == main.stat().st_size
                and data["contractSha256"] == data["contract"]["contractSha256"], "offline test pair")
        seed = int(data["contract"]["input"]["seed"])
        if seed == 4645:
            period.check_orbit(data["contract"])
        cases[seed] = sha(side)
    require(len(cases) == 252 and 4645 in cases, "wrong number of round trips")
    return dict(suites=counts, logs=logs, archiveDigest=normalized(cases), archiveCount=len(cases))


def prerequisites(raw):
    entries = package()
    path, plans, rows = timing.layout(SC)
    timing.match_inputs(raw, SC, rows)
    m2 = load(EV / "m2-equivalence.json")
    errors = []
    block = full._verify_m2_block(m2, {"m2next": str(raw / "m2next")}, str(REPO), errors, [])
    require(not errors and block["pass"], "M2 failed " + str(errors[:2]))
    states = suite.freeze_states(raw, SC)
    cold = player.check_cold_plan(raw, SC, EV)
    archives = suite.archive_loads(raw, latest=True)
    diag = suite.check_diagnostics(raw, SC, EV)
    return dict(package=entries, offline=offline(raw), checkpointEquality=m2["checkpointEquality"], states=states, cold=cold,
                archives=archives, diagnostics=diag)

def pair_review(raw):
    experiment, plans, entries = timing.layout(SC)
    result = compare.analyze(str(raw / "formal"), [load(p) for p in plans], load(experiment),
                             str(SC / "tested-products.json"),
                             probe_manifest=str(raw / "formal/probe-builds.json"))
    require(result["planCoverage"]["complete"] and not result["excludedRunIds"], "coverage")
    order = [arm["runId"] for arm in sorted(result["processes"], key=lambda x: record_time(x["startedUtc"]))]
    require(order == [e["runId"] for e in entries], "registered order")
    pairs = sorted(result["pairs"], key=lambda p: p["pairId"])
    require(len(pairs) * 2 == len(entries), "missing pair")
    initial = timing.review_thresholds(pairs[:23])
    required = sorted(set(initial["extend"]) | {"29659-S1-M0", "29659-S4-M0"})
    required = sorted(set(required) | {"29659-S2-M0", "29659-S2-M1"})
    first = dict(pairSha256=normalized(pairs[:23]), reasons=initial["reasons"], mandatory=required,
                 measurementOrder=order[:46], groups=initial["groups"])
    return result, pairs, first


def review_controls(raw, summary):
    """Compare fixed settings. Report adaptive clocks sampled before load separately."""
    controls = instrument.collect(raw, SC)
    mismatch = []
    selected = instrument.plan(SC)
    original = instrument.check_plan(load(SC / "formal-plan.json")["runs"], selected, latest=True)
    by_id = {r["runId"]: r for r in summary["processes"]}
    arms = {}
    for arm, probe in zip(original, selected, strict=True):
        process = by_id[arm["runId"]]
        a = instrument.settings(checked(raw / "formal", process["relPath"]))
        b = controls[probe["runId"]]["settings"]
        keys = {k for k in a if a[k] != b[k]}
        if keys:
            require(keys <= {"fixedDeltaTime", "maximumDeltaTime"}, "instrument settings differ")
            mismatch.append(dict(run=arm["runId"], control=probe["runId"],
                                 menuValues={key: [a[key], b[key]] for key in sorted(keys)}))
        group = "-".join(arm[k] for k in ("build", "scenario", "product"))
        arms.setdefault(group, []).append((process["metrics"], controls[probe["runId"]]["metrics"]))
    require(len(arms) == 6 and all(len(g) == 3 for g in arms.values()), "instrument scope")
    if not mismatch:
        return instrument.evaluate(raw, SC, summary, controls), []
    return {k: instrument.compare(*zip(*rows)) for k, rows in arms.items()}, mismatch


def final_results(raw):
    summary, pairs, first = pair_review(raw)
    require(first == load(EV / "first-round.json"), "recomputed initial results changed")
    require(sorted(set(timing.series(p) for p in pairs[23:])) == first["mandatory"], "missing or extra extension")
    current = timing.review_thresholds(pairs)
    require(not current["extend"], "further pairs required")
    primary = current["groups"][timing.PRIMARY]
    tps = primary["metrics"]["tps"]
    require(math.isclose(tps["changePct"], summary["primary"]["medianImprovementPct"]), "inconsistent TPS")
    instrument_checks, mismatch = review_controls(raw, summary)
    main_checks = timing.calibration(summary["processes"])
    require(len(main_checks) == 4, "missing main controls")
    noise = max([tps["baseSpreadPct"], tps["candidateSpreadPct"]] +
                [abs(r["tps"]["changePct"]) for r in main_checks if r["scenario"] == "S2"])
    issues = [f"{key} {name}" for key, group in current["groups"].items()
              for name, values in group["metrics"].items() if not values.get("withinLimit", True)]
    qualified = (summary["pass"] and not issues and tps["changePct"] >= 5
                 and tps["increases"] * 3 >= 2 * primary["n"] and tps["changePct"] > noise)
    return dict(performancePassed=bool(qualified), issues=issues, errors=summary["errors"], menuClockMismatch=mismatch,
                pairDigest=normalized(pairs), groups=current["groups"], controls=instrument_checks,
                primaryNoisePct=noise, mainControls=main_checks,
                measured=[dict(id=r["runId"], product=r["productId"], mode=r["mode"],
                               scene=r["scenario"], metrics=r["metrics"]) for r in summary["processes"]])


def collect(raw):
    details = prerequisites(raw)
    prerecord = read_groups(raw)
    results = final_results(raw)
    return dict(status="BLOCKED" if results["performancePassed"] else "NO-GO",
                remainingManual=MANUAL, source=SOURCE, session=prerecord, checks=details, comparison=results)


def verify(raw, destination):
    raw = raw.resolve(strict=True)
    destination = destination.resolve()
    require(not destination.exists() and not destination.is_relative_to(raw)
            and not destination.is_relative_to(REPO), "choose a fresh output outside the evidence and checkout")
    destination.mkdir(parents=True)
    try:
        index = load(EV / "release-index.json")
        require(index["source"] == SOURCE and index["zip"] == ZIP, "wrong release")
        files = {p.relative_to(REPO).as_posix(): sha(p) for p in (*SC.glob("*"), *EV.glob("*"), REPORT)
                 if p.is_file() and p.name != "release-index.json"}
        require(files == index["files"], "changed registration, report or bound evidence")
        actual = collect(raw)
        require(normalized(actual) == index["resultDigest"], "independent replay differs from evidence")
        out = dict(evidenceVerified=True, localVerdict=actual["status"],
                   performancePassed=actual["comparison"]["performancePassed"],
                   clientInstallVerified=False, remainingManual=MANUAL,
                   accepted=actual["session"]["totals"]["qualified"],
                   interrupted=len(actual["session"]["incomplete"]))
        code = 3 if out["performancePassed"] else 2
    except Exception as exc:
        out = dict(evidenceVerified=False, reason=type(exc).__name__, message=str(exc)[:260])
        code = 1
    (destination / "verification.json").write_text(json.dumps(out, indent=2), encoding="utf-8")
    print(json.dumps(out))
    return code


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--raw-root", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    raise SystemExit(verify(args.raw_root, args.output))
