"""Checks for isolated diagnostic cases, never used as evidence of a throughput gain."""

from collections import defaultdict
import math
from pathlib import Path
import statistics

import mixed_ledger as ledger
from mixed_ledger import read_rows, require


def distributions(values):
    values = sorted(values)
    require(values and all(math.isfinite(x) for x in values), "missing or invalid samples")
    return dict(
        n=len(values),
        mean=statistics.mean(values),
        median=statistics.median(values),
        p95=values[math.ceil(0.95 * len(values)) - 1],
        maximum=values[-1],
    )


def workers(folder, m):
    config = m["taskObservation"]
    require(
        (config["task"], config["following"]) == (1601, 1651), "unexpected facility or subsequent task"
    )
    require(config["barrier"] == bool(config["mask"] & 2), "incorrect phase mask")
    require(
        config["workers"] == 15 and (config["fromTick"], config["toTick"]) == (10560, 13120),
        "unexpected dispatch window or worker count",
    )
    scale = 1000.0 / config["frequency"]
    require(0 < scale < 1, "bad timer")
    ticks = defaultdict(dict)
    for row in read_rows(Path(folder) / "workers.csv"):
        t, k = int(row["tick"]), int(row["ordinal"])
        require(
            k not in ticks[t] and int(row["calls"]) == 1 and int(row["count"]) == 15,
            "duplicate worker slot",
        )
        enter, leave, following = (int(row[v]) for v in ("begin", "end", "next"))
        require(0 < enter <= leave <= following, "invalid dispatch clock")
        ticks[t][k] = (enter, leave, following)
    require(
        sorted(ticks) == list(range(10560, 13121))
        and config["complete"] == config["rows"] == len(ticks) * 15,
        "incomplete worker ticks",
    )
    samples = defaultdict(lambda: defaultdict(list))
    tails = [0] * 15
    for t, clocks in sorted(ticks.items()):
        require(set(clocks) == set(range(15)), "missing worker")
        first = min(p[0] for p in clocks.values())
        last = max(p[1] for p in clocks.values())
        starts = [p[0] for p in clocks.values()]
        ends = [p[1] for p in clocks.values()]
        next_starts = [p[2] for p in clocks.values()]
        if config["barrier"]:
            require(min(next_starts) >= last, "next phase before observed barrier")
        phases = ["all"]
        if 10720 <= t < 11520:
            phases.append("active")
        elif 12000 <= t < 12800:
            phases.append("starved")
        elif 12800 <= t < 12960:
            phases.append("resuming")
        elif t >= 12960:
            phases.append("resumed")
        tails[max(clocks, key=lambda k: clocks[k][1])] += 1
        for phase in phases:
            p = samples[phase]
            p["spanMs"].append((last - first) * scale)
            p["startSkewMs"].append((max(starts) - first) * scale)
            p["halfwayLateWorkers"].append(sum(2 * (x - first) > last - first for x in starts))
            p["overlapWithFollowingMs"].append(max(0, last - min(next_starts)) * scale)
            p["middleWorkerArrivalMs"].append((statistics.median(starts) - first) * scale)
            p["endSkewMs"].append((last - min(ends)) * scale)
            p["lastFinishToNextStartMs"].append((min(next_starts) - last) * scale)
            for enter, leave, following in clocks.values():
                p["callbackMs"].append((leave - enter) * scale)
                p["toSlowestFinishMs"].append((last - leave) * scale)
                p["dispatchGapMs"].append((following - leave) * scale)
    return dict(
        ticks=len(ticks),
        stamps=len(ticks) * 15,
        barrier=config["barrier"],
        mask=config["mask"],
        slowestByOrdinal=tails,
        phases={
            phase: {name: distributions(values) for name, values in cols.items()}
            for phase, cols in samples.items()
        },
    )


def blocked_batches(states, observations, restore, cleared):
    """Check the machine snapshot independently of the inventory CSV."""
    waiting = []
    require(len(states) == len(observations), "missing outlet observations")
    for state, reading in zip(states, observations):
        rows = reading["machines"]
        held = sum(
            not x["replicating"]
            and x["time"] == ledger.SMELT_FINISH
            and x["produced"] == ledger.SMELT_BUFFER
            for x in rows
        )
        stock = state["locations"].get("waiting_output", {}).get(1002, 0)
        require(
            state["tick"] == reading["tick"] and held == stock
            and len({x["id"] for x in rows}) == len(rows) == 10,
            "copper outlet inventory and machine state disagree",
        )
        waiting.append((reading["tick"], held))
    before = next(r for r in observations if r["tick"] == restore)
    last = observations[-1]
    counts = {x["id"]: x["cycleCount"] for x in before["machines"]}
    delta = [x["cycleCount"] - counts[x["id"]] for x in last["machines"]]
    full = [t for t, held in waiting if held == 10 and t <= restore]
    delivered = last["downstream"] - (before["downstream"] - cleared)
    require(
        full and full[-1] == restore and delivered > 0
        and min(delta) >= 0 and max(delta) > 0 and waiting[-1][1] < 10,
        "no simultaneous saturation followed by delivery and settlement",
    )
    return dict(
        firstHeld=next(t for t, held in waiting if held),
        firstAllHeld=full[0],
        releasedCycles=sum(delta),
        machinesWithNewCycles=sum(n > 0 for n in delta),
        heldAtEnd=waiting[-1][1],
        delivered=delivered,
        observedHeldBatches=sum(n for _, n in waiting),
    )


def fault(folder, m):
    bound = m["fixtureBoundary"]
    origin, start, restore, finish = (bound[k] for k in ("origin", "start", "restore", "finish"))
    extended = bound.get("longOutlet", False)
    expected_ticks = (600, 32400, 3600) if extended else (600, 3000, 1800)
    require(
        (start - origin, restore - start, finish - restore) == expected_ticks, "wrong fault boundaries"
    )
    mode = bound["mode"]
    changes = m["fixtureChanges"]
    if extended:
        require(mode in ("blocked", "control") and len(changes) >= 2, "bad outlet case")
        require(
            all(
                e["tick"] == origin + 300
                and e["amount"] == 9600
                and e["boxes"] == 8
                and e["item"] == 1001 + i
                for i, e in enumerate(changes[:2])
            ),
            "unexpected initial ore stock",
        )
        changes = changes[2:]
    observations = m["fixtureCopper"]
    ticklist = [g["tick"] for g in observations]
    expected = set(range(start - 300, finish + 1, 150)) | {start + 1, restore + 1}
    require(sorted(set(ticklist)) == ticklist and set(ticklist) >= expected, "bad observation coverage")
    states, fingerprint = ledger.recheck(folder)
    require(ticklist == [g["tick"] for g in states], "fault snapshots are off the native clock")
    require(all(len(g["machines"]) == 10 for g in observations), "unobserved copper smelters")
    require(
        all(x["recipeId"] == 3 for g in observations for x in g["machines"]), "wrong affected recipe"
    )
    if mode in ("shortage", "blackout", "blocked"):
        require([e["tick"] for e in changes] == [start, restore], "fault did not restore on schedule")
        first, last = changes
        require(
            first["item"] == last["item"] == dict(shortage=1002, blocked=1104, blackout=1803)[mode],
            "wrong intervention item",
        )
        require(
            first["amount"] == -last["amount"]
            and (first["amount"] > 0 if mode == "blocked" else first["amount"] < 0),
            "counterpart does not restore initial amount",
        )
        if mode == "blackout":
            require(first["joules"] + last["joules"] == 0, "part-burned rod energy lost")
    elif mode == "proliferated":
        require(
            len(changes) == 1
            and changes[0]["amount"] == 0
            and changes[0]["tick"] == start
            and changes[0]["inc"] == changes[0]["returned"] * 4 > 0,
            "wrong spray intervention",
        )
    else:
        require(mode == "control" and not changes, "unexpected interventions")

    def count(row):
        return sum(x["cycleCount"] for x in row["machines"])

    def item(row, key):
        return sum(x[key] for x in row["machines"])

    def interval(lo, hi):
        block = [x for x in observations if lo <= x["tick"] <= hi]
        require(block and block[0]["tick"] == lo and block[-1]["tick"] == hi, "boundary gap")
        return block

    pre = interval(start - 300, start)
    late = interval(restore - 600, restore)
    post = interval(finish - 600, finish)

    def produced(block):
        return count(block[-1]) - count(block[0])

    require(produced(pre) > 0, "target was not initially producing")
    require(produced(post) > 0 and all(g["energyServed"] > 0 for g in post), "no powered recovery")
    if mode == "shortage":
        require(
            all(
                g["upstream"] == 0
                and item(g, "served") == 0
                and item(g, "produced") == 0
                and item(g, "need") > 0
                and g["energyServed"] > 0
                for g in late
            ),
            "insufficient evidence of starvation",
        )
    if mode == "blocked":
        require(
            all(g["upstream"] > 0 and g["energyServed"] > 0 and g["downstream"] == 3000 for g in late),
            "missing full outlet or simultaneous starvation",
        )
        if extended:
            require(
                all(all(a["produced"] == 100 for a in g["machines"]) for g in late),
                "not all copper machine buffers saturated",
            )
            require(
                post[-1]["downstream"] > post[0]["downstream"], "no downstream delivery on recovery"
            )
        else:
            # Preserve the failed short attempt; do not use it to certify a stop.
            require(produced(late) > 0, "unexpected short-hold result")
    if mode == "blackout":
        require(
            all(
                g["energyCapacity"] == 0
                and g["energyServed"] == 0
                and g["energyRequired"] > 0
                and g["upstream"] > 0
                for g in late
            ),
            "not an isolated outage",
        )
    if mode in ("shortage", "blackout") or (mode == "blocked" and extended):
        require(produced(late) == 0, "target did not stop in terminal fault window")
    else:
        require(produced(late) > 0, "healthy control production stopped")
    goal = [g["tick"] for g in observations if not (g.get("goal2402") or {}).get("live", False)]
    stages = m.get("goalState")
    if stages:
        expected = "Completed" if mode == "proliferated" else "Enabled"
        require(
            stages["stage"] == expected
            and observations[-1]["goal2402"]["state"] == expected
            and all(
                g["goal2402"]["state"] == ("Enabled" if g["goal2402"]["live"] else "Completed")
                and g["goal2402"]["targetValue"] == 1
                and g["goal2402"]["currentValue"] == int(not g["goal2402"]["live"])
                for g in observations
            ),
            "wrong terminal native goal state",
        )
        if mode == "proliferated":
            require(stages["currentValue"] == stages["targetValue"] == 1, "goal target")
            require(
                goal
                and next(g for g in observations if g["tick"] == goal[0])["goal2402"]["state"]
                == "Completed",
                "no complete transition",
            )
    require(observations[0]["goal2402"]["live"], "goal already complete on entry")
    if mode == "proliferated":
        require(
            goal
            and goal[0] > start
            and any(item(g, "inc") > 0 or item(g, "extraSpeed") > 0 for g in observations),
            "natural spray completion not observed",
        )
    else:
        require(not goal, "goal changed without sprayed input")
    return dict(
        mode=mode,
        extended=extended,
        qualified=(mode != "blocked" or extended) and (mode != "proliferated" or bool(stages)),
        start=start,
        restore=restore,
        finish=finish,
        checks=len(states),
        ledgerHash=fingerprint,
        initial=states[0]["balance"],
        beforeCycles=produced(pre),
        faultCycles=produced(late),
        afterCycles=produced(post),
        peakActive=max(s["totalActive"] for s in states),
        inactiveTick=goal[0] if goal else None,
        completedTick=goal[0] if goal and stages else None,
        nativeGoalState=stages,
        peakExtraCycles=max(item(g, "extraCycleCount") for g in observations),
        lateBuffer=sum(x["produced"] for x in late[-1]["machines"]),
        latePower=late[-1]["energyServed"],
        lateOre=late[-1]["upstream"],
        outlet=(
            blocked_batches(states, observations, restore, -changes[-1]["amount"])
            if mode == "blocked" and extended else None
        ),
        intervention=m["fixtureChanges"],
    )


def views(m):
    entries = m["trip"]
    end = [a for a in entries if a["kind"] == "view"]
    require([e["preset"] for e in end] == ["surface", "far", "surface"], "incomplete camera sequence")
    require(all(v["frames"] > 0 and v["ticks"] > 0 and v["seconds"] >= 10 for v in end), "empty view")
    require(end[0]["cameraPosition"] != end[1]["cameraPosition"], "camera distance unchanged")
    for e in end:
        if e["validGpuFrames"]:
            require(e["frameTiming"] and e["gpuP50Ms"] > 0, "invalid GPU time claim")
    pause, resume, sky = (
        next(x for x in entries if x["kind"] == k) for k in ("pause", "resume", "starmap")
    )
    require(
        pause["start"] == pause["end"]
        and pause["seconds"] >= 2
        and pause["frames"] > 0
        and resume["end"] > resume["start"]
        and sky["visibleSeconds"] >= 3,
        "pause/map sequence",
    )
    data = dict(views=end, pause=pause, resume=resume, starmap=sky)
    if any(x["kind"] == "travel" for x in entries):
        legs = [x for x in entries if x["kind"] == "travel"]
        remote = next(x for x in entries if x["kind"] == "remote")
        revisit = next(x for x in entries if x["kind"] == "revisit")
        require([a["planet"] for a in legs] == [211, 103], "travel direction")
        require(
            all(
                a["landed"] >= a["visible"] >= 0
                and a["arrivalTick"] > a["firstTick"]
                and a["ready"] >= 0
                for a in legs
            ),
            "partial travel",
        )
        require(
            revisit["cycles"] > remote["lastCycles"] > remote["firstCycles"] > remote["departureCycles"]
            and remote["end"] >= remote["start"] + 900,
            "remote work did not continue",
        )
        displays = [m["display." + s] for s in ("origin", "arrival-211", "arrival-103")]
        require(
            all(
                x["gpuMatches"]
                and x["bytes"] > 0
                and x["terrain"] > 0
                and x["badModels"] == x["badCollisions"] == x["broken"] == 0
                for x in displays
            ),
            "broken display",
        )
        require(
            displays[0]["machines"] >= 304 and displays[0]["entities"] == displays[2]["entities"],
            "wrong display coverage",
        )
        data.update(travel=legs, remote=remote, revisit=revisit, display=displays)
    return data


def goal_spans(folder, m):
    clock = m["goalClock"]
    boundary = m["fixtureBoundary"]
    require(
        clock["firstObserved"] == boundary["start"] - 300
        and clock["finish"] == boundary["finish"]
        and clock["steps"] == 5101,
        "goal clock differs from machine checkpoints",
    )
    rows = read_rows(folder / "goal-spans.csv")
    require(
        [int(r["tick"]) for r in rows] == list(range(clock["firstObserved"], clock["finish"] + 1)),
        "goal sample gap",
    )
    require(len(rows) == clock["steps"] and clock["frequency"] > 0, "goal counter frequency")
    valid, by_state = 0, defaultdict(list)
    first_done = transition_ms = None
    # In the older diagnostic, the active determinator disappears. Only the
    # later goal build reads the persisted stage and can certify completion.
    states = {g["tick"]: int((g["goal2402"] or {}).get("live", False)) for g in m["fixtureCopper"]}
    for row in rows:
        t, b, e, live = map(int, (row["tick"], row["begin"], row["end"], row["live"]))
        require(live in (0, 1) and states.get(t, live) == live, "invalid live bit")
        if not live and not first_done:
            first_done = t
        if first_done:
            require(not live, "goal unexpectedly reactivated")
        if b > 0 and e >= b:
            valid += 1
            if t == first_done:
                transition_ms = (e - b) * 1000.0 / clock["frequency"]
                continue
            phase = ("active" if live else "finished") + ("-phase2" if t % 30 == 2 else "-other")
            by_state[phase].append((e - b) * 1000.0 / clock["frequency"])
    require(valid == clock["valid"] == len(rows), "native span coverage differs")
    return dict(
        valid=valid,
        samples=len(rows),
        firstFinished=first_done,
        transitionMs=transition_ms,
        phase=first_done % 30 if first_done else None,
        scenarioMs={key: distributions(values) for key, values in by_state.items()},
    )


def graphics_samples(path, pid):
    lines = read_rows(path)
    require(lines and all(int(r["pid"]) == pid for r in lines), "unbound GPU samples")
    values = {}
    for k in ("dedicated_bytes", "shared_bytes", "committed_bytes", "max_3d_engine_percent"):
        series = [int(row[k]) for row in lines if row.get(k)]
        require(all(x >= 0 for x in series), "invalid process GPU value")
        if series:
            values[k] = distributions(series)
    return dict(samples=len(lines), counters=values)


def task_distributions(folder):
    """Per-frame samples of load events and observations, no all-frame exclusion."""
    player = (Path(folder) / "Player.log").read_text(encoding="utf-8-sig", errors="replace")
    import re

    stage8 = re.findall(
        r"step 8 complete : create rendering batch and sync buffers, time cost: ([\d.]+) ms", player
    )
    resources = read_rows(Path(folder) / "process-resources.csv")
    return dict(finalBatchAndSyncMs=list(map(float, stage8)), resourceSamples=len(resources))
