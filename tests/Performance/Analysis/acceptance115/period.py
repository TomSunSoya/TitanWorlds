"""Independent checks of the 1.1.5 Mono save precision regression."""

import re
import struct

from mixed_ledger import require
from save_origin import writer_build
from .player import PERIOD, checked, load, normalized, plan_row, sha
from .timing import CANDIDATE


BITS = "408E366F291E5C62"


def offline(raw, sc):
    """Reconcile the actual Mono scan, every written case and the corruption test."""
    base = raw / "review/save"
    package = load(sc / "tested-products.json")["products"][CANDIDATE]
    prior = "e8a49568945b8983332e79822166a99692502746f657042394e80c7024568518"
    seeds = {1, 4645, *range(20, 5001, 20)}
    out = {}
    for build in ("29151", "29659"):
        logs = {}
        series = {}
        for key, plugin, marker in (
            ("redhook", "ea06dc02844481b93eb7caefc58aa4a52d34268382f3a1c45d0e3a03fcc3566d", "FAIL HarmonyLib.HarmonyException: IL Compile Error"),
            ("c3hooks", package["dllSha256"], "PASS hits=2 removed=all"),
        ):
            path = base / f"{key}-{build}.log"
            text = path.read_text(encoding="utf-8-sig")
            require(
                f"dll={plugin} harmony=2.5.5.0" in text
                and "HashFile installed" in text and marker in text
                and ("Load installed" in text) == (key == "c3hooks"),
                "failed reader-observer before/after control",
            )
            logs[key] = sha(path)
        for name in ("bef5000", "c3scan", "orig", "c3ok", "c3dmg"):
            path = base / f"{name}-{build}.log"
            text = path.read_text(encoding="utf-8-sig")
            expected = prior if name in ("bef5000", "orig") else package["dllSha256"]
            require(expected in text.splitlines()[0], "wrong Mono binary")
            logs[name] = sha(path)
            if name == "c3dmg":
                for scaled in ("False", "True"):
                    require(
                        text.count(f"PASS scaled={scaled} byteFlip=1 restored=3 read=True") == 1,
                        "missing post-write corruption test",
                    )
                continue
            if name in ("orig", "c3ok"):
                for version in (1, 2):
                    expect = f"envelope={version} case=known commit=True read="
                    require(expect + str(name == "c3ok") in text, "missing known period control")
                if name == "c3ok":
                    require(
                        text.rstrip().endswith("errors=0")
                        and text.count("case=writer commit=False read=True") == 2
                        and text.count("input=") >= 9,
                        "incomplete legacy or rollback checks",
                    )
                continue
            success = name == "c3scan"
            totals = re.findall(
                r"^completed worlds=(\d+) bodies=(\d+) unstable=(\d+) errors=(\d+) replayed=(\d+)$",
                text,
                re.MULTILINE,
            )
            require(len(totals) == 1, "unfinished Mono scan")
            fields = list(map(int, totals[0]))
            expected = [5000, 1163664, 0, 0, 252] if success else [5000, 1163664, 1, 1, 251]
            require(fields == expected, "incorrect Mono coverage")
            require(
                ("fixed seed=4645 planet=311 bits=" + BITS + " read/replay=OK" in text)
                if success
                else ("UNREADABLE seed=4645 ok=True" in text and "star=3 planet=11 bits=" + BITS in text),
                "missing seed regression",
            )
            folder = base / path.stem
            require(
                len(list(folder.glob("trial-*.dsv"))) == len(list(folder.glob("*.twmeta"))) == len(seeds),
                "unexpected mono save count",
            )
            files = {}
            contracts = {}
            for seed in sorted(seeds):
                main = folder / f"trial-{seed}-{seed}.dsv"
                side = main.with_suffix(".dsv.twmeta")
                doc = load(side)
                contract = doc["contract"]
                require(
                    doc["mainSaveSha256"] == sha(main)
                    and doc["mainSaveBytes"] == main.stat().st_size
                    and contract["input"]["seed"] == seed
                    and contract["schemaVersion"] == 9,
                    "unpaired Mono fixture",
                )
                contracts[seed] = [doc["inputFingerprint"], doc["contractSha256"]]
                files[seed] = [doc["mainSaveSha256"], sha(side)]
                if seed == 4645:
                    if success:
                        check_orbit(contract)
                    else:
                        value = contract["stars"][2]["bodies"][10]["orbitalPeriodSeconds"]
                        require(
                            struct.pack(">d", value).hex().upper() == "408E366F291E5C61",
                            "old rounding counterexample was lost",
                        )
            series[name] = dict(
                worlds=fields[0], bodies=fields[1], numericFailures=fields[2],
                unreadable=fields[3], replayed=fields[4], files=normalized(files),
                contracts=normalized(contracts), seed4645=contracts[4645],
            )
        require(series["bef5000"]["contracts"] == series["c3scan"]["contracts"], "fingerprint drift")
        out[build] = dict(scans=series, logs=logs, successfulPostWriteRollbacks=2)
    return out


def check_orbit(contract):
    stars = contract["stars"]
    require(
        contract["schemaVersion"] == 9
        and contract["generatorVersion"] == "titanworlds-layout-4-astro"
        and contract["galactic"]["maximum"] == 1
        and contract["input"]["seed"] == 4645
        and not contract["input"]["isPeaceMode"]
        and not contract["input"]["isSandboxMode"]
        and len(stars) == 20
        and sum(len(s["bodies"]) for s in stars) == 232,
        "different 4645 world",
    )
    star = stars[2]
    body = star["bodies"][10]
    bits = struct.pack(">d", body["orbitalPeriodSeconds"]).hex().upper()
    require(
        star["index"] == 2 and body["index"] == 10 and body["isMoon"] and bits == BITS,
        "wrong saved period for planet 311",
    )


def check_pair(path, record, build):
    side = path.with_suffix(".dsv.twmeta")
    doc = load(side)
    check_orbit(doc["contract"])
    require(
        doc["mainSaveSha256"] == record["mainHash"] == sha(path)
        and doc["mainSaveBytes"] == path.stat().st_size
        and sha(side) == record["sideHash"]
        and writer_build(path, build) == build
        and doc["pluginVersion"] == "1.1.5"
        and doc["inputFingerprint"] == doc["contract"]["inputFingerprint"]
        and doc["contractSha256"] == doc["contract"]["contractSha256"] == record["contract"],
        "mismatched precision pair",
    )
    require(
        record["planet"] == 311
        and record["seed"] == 4645
        and record["stored"] == record["live"] == BITS,
        "live and saved period mismatch",
    )
    return doc["contract"]


def collect(root, sc, phase):
    registration = load(sc / ("period-" + phase + ".json"))
    path = root / (phase + ".json")
    require(sha(path) == registration["sha256"], "changed precision plan")
    runs = load(path)["runs"]
    latest = sc.name == "1.1.5-latest"
    prefix = "stb" if latest else "rcc"
    require([r["build"] for r in runs] == (["29659"] if latest else ["29151", "29659"]), "wrong precision builds")
    out = {}
    for spec, arm in zip(registration["runs"], runs, strict=True):
        b, rid = arm["build"], arm["runId"]
        directory = checked(root, f"{b}/{arm['scenario']}/{rid}")
        fixture = directory / "fixture-spec.ini"
        require(
            arm == plan_row(directory)
            and rid == f"{prefix}-period-{b}-{phase}"
            and arm["product"] == ("candidate-1.1.5-latest" if latest else CANDIDATE)
            and arm["mode"] == "FIX"
            and arm["scenario"] == ("New" if phase == "new" else "Archive")
            and load(directory / "launch.json")["probeSha256"] == PERIOD
            and {k: v for k, v in arm.items() if k != "fixtureSpec"}
            == {k: v for k, v in spec.items() if k not in ("directive", "fixtureSpecSha256")}
            and sha(fixture) == spec["fixtureSpecSha256"]
            and fixture.read_text(encoding="utf-8-sig").strip() == spec["directive"],
            "wrong precision control",
        )
        report = load(directory / "run-probe-report.json")
        require(report["status"] == "PASS", "precision control failed")
        out[b] = (arm, directory, report["measurements"])
    return out


def verify(raw, sc, ev):
    root = raw / "period"
    require(
        sha(root / "probe-builds.json") == sha(ev / "period-builds.json")
        and sha(root / "products.json") == sha(sc / "period-products.json"),
        "period instrument registration",
    )
    create, cold = (collect(root, sc, mode) for mode in ("new", "cold"))
    results = {}
    for build, (source, directory, initial) in create.items():
        target, after, restored = cold[build]
        slot = "period" + build
        require(
            target["slot"] == source["saveSlot"] == slot
            and target["slotSourceRun"] == source["runId"]
            and target["slotSourceScenario"] == "New"
            and load(directory / "launch.json")["pid"] != load(after / "launch.json")["pid"],
            "not an independent read of the overwritten file",
        )
        before, written = initial["firstPeriod"], initial["overwrittenPeriod"]
        loaded = restored["coldPeriod"]
        first = check_pair(directory / "initial.dsv", before, build)
        final = directory / "saved" / (slot + ".dsv")
        require(
            first == check_pair(final, written, build) == check_pair(final, loaded, build)
            and before["mainHash"] != written["mainHash"]
            and written["mainHash"] == target["expectedSavedSha"]
            and written["tick"] >= before["tick"] + 120,
            "overwrite did not advance or altered the contract",
        )
        create_run = initial["archiveRuntime"]
        cold_run = restored["archiveRuntime"]
        require(
            create_run["geometry"] == cold_run["geometry"]
            and re.fullmatch(r"[0-9a-f]{64}", cold_run["geometry"])
            and create_run["stars"] == cold_run["stars"] == 20
            and create_run["bodies"] == cold_run["bodies"] == 232
            and cold_run["end"] - cold_run["tick"] >= 300
            and restored["archiveInput"]["archiveAction"] == "read"
            and initial["generation"]["members"] == 1
            and initial["generation"]["queueSeconds"] > 0,
            "preview or restored world mismatch",
        )
        results[build] = dict(
            initial=before, overwrite=written, cold=loaded, geometry=cold_run["geometry"],
            continued=cold_run["end"] - cold_run["tick"],
        )
    return results
