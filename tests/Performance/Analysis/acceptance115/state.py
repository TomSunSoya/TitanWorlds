"""Cross-check production, power, and physical stock on the same native ticks."""

from collections import Counter
from pathlib import Path

from mixed_ledger import require, read_rows, recheck, RECIPES, SMELT_TICKS
from .player import plan_row, normalized, load, sha


def at_checkpoints(folder, detail=False):
    rows = read_rows(folder / ("m2-components.csv" if detail else "m2-checkpoints.csv"))
    rows = [
        {k: v for k, v in r.items() if k not in ("phase", "scan_ms")}
        for r in rows
        if r["kind"] == "checkpoint"
    ]
    require(rows, "empty checkpoint data")
    return sorted(
        rows, key=lambda r: (int(r["tick"]), int(r["planet_id"]), int(r.get("assembler_id", 0)))
    )


def activity_by_tick(rows):
    """Keep the load transient visible even when the eventual save barely produces."""
    totals, plants = {}, {}
    for row in rows:
        tick, planet = int(row["tick"]), int(row["planet_id"])
        present = plants.setdefault(tick, set())
        require(planet not in present, "duplicate planet at checkpoint")
        present.add(planet)
        require(0 <= int(row["active"]) <= int(row["assemblers"]), "invalid active count")
        values = totals.setdefault(tick, Counter())
        for metric in ("entities", "assemblers", "active", "cycles"):
            values[metric] += int(row[metric])
    require(len({frozenset(x) for x in plants.values()}) == 1, "incomplete factory coverage")
    return [dict(tick=tick, **totals[tick]) for tick in sorted(totals)]


def prototype_check(folder):
    data = load(folder / "inspect.json")
    recipes = {rec["ID"]: rec for rec in data["recipes"] if rec["ID"] in RECIPES}
    require(set(recipes) == set(RECIPES), "recipe coverage")
    for rid, (inputs, result) in RECIPES.items():
        r = recipes[rid]
        if rid in (1, 3):
            require(r["TimeSpend"] == SMELT_TICKS, "fixture smelting duration changed")
        require(
            list(zip(r["Items"], r["ItemCounts"])) == list(inputs)
            and list(zip(r["Results"], r["ResultCounts"])) == [result],
            "recipe drift",
        )
    return {
        str(k): {
            field: v[field]
            for field in ("ID", "TimeSpend", "Items", "ItemCounts", "Results", "ResultCounts")
        }
        for k, v in recipes.items()
    }


def state_pair(base, candidate):
    a, b = map(Path, (base, candidate))
    plans = [plan_row(x) for x in (a, b)]
    records = [load(x / "run-probe-report.json") for x in (a, b)]
    ls = [load(x / "launch.json") for x in (a, b)]
    for key in (
        "scenario",
        "slot",
        "build",
        "mode",
        "checkPlan",
        "cameraPreset",
        "checkIntervalTicks",
        "windowSeconds",
    ):
        require(plans[0][key] == plans[1][key], "different state setups " + key)
    for key in ("probeSha256", "sampleMainSha256", "sampleSidecarSha256"):
        require(ls[0][key] == ls[1][key], "input or instrument mismatch")
    require([arm["productVersion"] for arm in ls] == ["1.1.4", "1.1.5"], "swapped arms")
    require(
        plans[0]["mode"] == "M2" and all(r["status"] == "PASS" for r in records), "invalid state pair"
    )
    first, second = at_checkpoints(a), at_checkpoints(b)
    if first != second:
        changes = Counter(k for one, two in zip(first, second) for k in one if one[k] != two[k])
        raise ValueError(
            f"{a.name}: different measured state ({len(first)}/{len(second)}): {dict(changes)}"
        )
    p = plans[0]
    ticks = sorted({int(x["tick"]) for x in first})
    stats = dict(
        ticks=ticks,
        activityByTick=activity_by_tick(first),
        windows=[
            {k: rec["windows"][0][k] for k in ("startTick", "endTick")} for rec in records
        ],
        rows=len(first),
        columns=len(first[0]),
        rowsDigest=normalized(first),
        ids=[a.name, b.name],
        slot=p["slot"],
        build=p["build"],
        scenario=p["scenario"],
    )
    for rec in records:
        m = rec["measurements"]
        start, end = [m[k]["target2402"] for k in ("goal.afterLoad", "goal.afterFinalize")]
        require(start == end, "unexpected goal change")
    require(
        records[0]["measurements"]["goal.afterLoad"] == records[1]["measurements"]["goal.afterLoad"],
        "goal state drift",
    )
    if p.get("componentDetail"):
        x, y = at_checkpoints(a, True), at_checkpoints(b, True)
        require(x == y, "per-component divergence")
        stats.update(componentRows=len(x), componentDigest=normalized(x))
    if p["scenario"] in ("S3", "S4"):
        if p["scenario"] == "S3":
            require(prototype_check(a) == prototype_check(b), "different recipes")
            stats["recipes"] = prototype_check(a)
        ledger, digest = recheck(a)
        require(digest == recheck(b)[1], "ledger mismatch")
        t0, t1 = ledger[0], ledger[-1]
        require(set(t0["cycles"]) == set(RECIPES), "missing recipe")
        increments = {k: t1["cycles"][k] - t0["cycles"][k] for k in t0["cycles"]}
        if p["slot"] == "mix2-29659":
            require(
                increments[50] == 0 and all(increments[k] > 0 for k in (1, 3, 5)),
                "expected original small shared-lane stall",
            )
            stats["loadQualification"] = "REJECTED: circuit input jam; equality only"
        else:
            require(all(v > 0 for v in increments.values()), "inactive recipe")
        big = p["slot"].startswith(("mix8-", "flow8-"))
        active = [s["totalActive"] for s in ledger]
        if big:
            require(sum(n > 44 for n in active) >= 2, "insufficient active machines")
        if p["slot"].startswith("flow") and p["scenario"] == "S3":
            require(
                all(
                    all(u["cycles"][k] < v["cycles"][k] for k in RECIPES)
                    for u, v in zip(ledger, ledger[1:])
                ),
                "a recipe did not advance in one interval",
            )
            stats["loadQualification"] = "independent feeder lanes"
        if (p["slot"] == "mix8-29659" or p["slot"].startswith("flow")) and p["scenario"] == "S3":
            require(
                t1["tick"] - t0["tick"] >= 7200 and records[0]["windows"][0]["seconds"] >= 120,
                "short long run",
            )
            require(
                t1["stationOre"][103] > t0["stationOre"][103]
                and t1["stationOre"][211] < t0["stationOre"][211]
                and max(s["oreInTransit"] for s in ledger) > 0,
                "no real arrival",
            )
        require(
            all(
                s["stationOre"][103] + s["stationOre"][211] + s["oreInTransit"] == 5000 for s in ledger
            ),
            "interstellar stock changed",
        )
        stats.update(
            flowHash=digest,
            balance=t0["balance"],
            active=active,
            increments=increments,
            actualCargo=[
                [s["stationOre"][211], s["oreInTransit"], s["stationOre"][103]] for s in ledger
            ],
        )
    if p.get("saveAndFingerprint"):
        saved = []
        for folder, rec in zip([a, b], records):
            s = rec["measurements"]["save"]
            mf = folder / "saved" / (s["slot"] + ".dsv")
            side = mf.with_suffix(".dsv.twmeta")
            require(
                s["success"] and s["sidecarMatches"] and s["sidecarContractValid"] and s["seconds"] > 0,
                "failed save transaction",
            )
            require(
                sha(mf) == s["mainSha256"]
                and sha(side) == s["sidecarSha256"]
                and load(side)["mainSaveSha256"] == s["mainSha256"]
                and mf.stat().st_size == s["mainBytes"],
                "unpaired file after save",
            )
            saved.append(
                {
                    k: s[k]
                    for k in (
                        "seconds",
                        "entities",
                        "cycles",
                        "tick",
                        "mainBytes",
                        "mainSha256",
                        "sidecarSha256",
                        "contractSha256",
                        "structureFingerprint",
                        "connectionsFingerprint",
                    )
                }
            )
        for k in ("contractSha256", "structureFingerprint", "connectionsFingerprint", "entities"):
            require(saved[0][k] == saved[1][k], "different save structure " + k)
        stats["saves"] = saved
    return stats
