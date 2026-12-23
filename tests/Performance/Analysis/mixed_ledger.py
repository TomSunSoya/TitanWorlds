"""Independent physical item balance for the two-planet S3 acceptance fixture.

Works on real checkpoint CSVs. No game process, absolute paths, or simulated
frame timings. The four recipes must be checked against the loaded prototypes.
"""

from collections import Counter, defaultdict
import csv
import hashlib
import json
from pathlib import Path

# recipe: (ordered inputs, one output)
RECIPES = {
    1: (((1001, 1),), (1101, 1)),
    3: (((1002, 1),), (1104, 1)),
    5: (((1101, 1),), (1201, 1)),
    50: (((1101, 2), (1104, 1)), (1301, 2)),
}
ITEMS = (1001, 1002, 1101, 1104, 1201, 1301)

# The split-lane fixture uses ordinary iron and copper smelting, one ingot
# per 60 ticks. See the native SmeltBatchWaitingForOutput regression.
SMELT_TICKS = 60
SMELT_FINISH = SMELT_TICKS * 10000
SMELT_BUFFER = 100


def require(condition, message):
    if not condition:
        raise ValueError(message)


def counts(raw):
    items = Counter()
    for entry in raw.split(";"):
        if not entry:
            continue
        k, v = map(int, entry.split(":"))
        require(k > 0 and v >= 0 and k not in items, "invalid item entry")
        items[k] = v
    return items


def slots(raw, width):
    items, seen = Counter(), set()
    for entry in raw.split(";"):
        if not entry:
            continue
        cols = list(map(int, entry.split(":")))
        require(len(cols) == width, "bad physical storage record")
        owner, index, item, n = cols[:4]
        key = (owner, index)
        require(owner > 0 and index >= 0 and key not in seen, "duplicate storage slot")
        seen.add(key)
        require(n >= 0 and (not n or item > 0), "bad physical cargo count")
        if n:
            items[item] += n
    return items


def snapshot(rows, details):
    """Reconstruct the amount present, including ingredients already in process."""
    inventories = defaultdict(Counter)
    active, cycles, made, used, extra = (Counter() for _ in range(5))
    by_planet, rows_seen, entities = {}, set(), set()
    machines = Counter()
    for row in rows:
        pid = int(row["planet_id"])
        require(pid > 0 and pid not in rows_seen, "non-unique planet")
        rows_seen.add(pid)
        require(
            "skipped" not in row["inventory_notes"] and "error:" not in row["inventory_notes"],
            "incomplete inventory",
        )
        box = slots(row["box_slot_detail"], 5)
        station = slots(row["station_slot_detail"], 7)
        # The r9 station_storage column combines BOTH types of inventory.
        require(
            box == counts(row["box_storage"]) and box + station == counts(row["station_storage"]),
            "slot totals disagree with storage columns",
        )
        inventories["box"].update(box)
        inventories["station"].update(station)
        by_planet[pid] = station[1001]
        # Orders are not physical stock. Loaded ships and drones are.
        for col in ("belt_items", "inserter_items", "station_in_transit_items"):
            inventories[col].update(counts(row[col]))
    for m in details:
        pid = int(m["planet_id"])
        k = (pid, int(m["entity_id"]))
        require(pid in rows_seen and k not in entities, "unmatched or duplicate component")
        entities.add(k)
        machines[pid] += 1
        recipe = int(m["recipe_id"])
        require(recipe in RECIPES, "fixture recipe drift")
        ins, (product, n) = RECIPES[recipe]
        running, done, bonus = int(m["replicating"]), int(m["cycle_count"]), int(m["extra_cycle_count"])
        require(running in (0, 1) and min(done, bonus) >= 0, "invalid machine state")
        active[recipe] += running
        cycles[recipe] += done
        extra[recipe] += bonus
        incoming = list(map(int, m["served_all"].split(",")))
        outgoing = list(map(int, m["produced_all"].split(",")))
        require(
            len(ins) == len(incoming) and len(outgoing) == 1 and min(incoming + outgoing) >= 0,
            "unexpected recipe buffers",
        )
        # InternalUpdate clears replicating when it cannot credit a finished
        # batch. Its input has already left served, but cycleCount has not
        # advanced. Count it once until space opens, never as a running machine.
        waiting = not running and int(m["time"]) != 0
        if waiting:
            require(
                recipe in (1, 3) and int(m["time"]) == SMELT_FINISH
                and outgoing == [SMELT_BUFFER],
                "unrecognized inactive batch in the mixed fixture",
            )
        for (item, quantity), served in zip(ins, incoming):
            inventories["served"][item] += served
            inventories["in_process"][item] += quantity * running
            if waiting:
                inventories["waiting_output"][item] += quantity
            used[item] += quantity * done
        inventories["produced"][product] += outgoing[0]
        made[product] += (done + bonus) * n
    for row in rows:
        require(machines[int(row["planet_id"])] == int(row["assemblers"]), "missing component detail")
    require(sum(active.values()) == sum(int(r["active"]) for r in rows), "active count mismatch")
    require(sum(cycles.values()) == sum(int(r["cycles"]) for r in rows), "cycle count mismatch")
    inventory = sum(inventories.values(), Counter())
    # Counter +/- discard negative values, so use scalar arithmetic for residuals.
    residual = {k: inventory[k] - made[k] + used[k] for k in ITEMS}
    return dict(
        active=dict(active),
        cycles=dict(cycles),
        bonus=dict(extra),
        totalActive=sum(active.values()),
        stationOre=by_planet,
        oreInTransit=inventories["station_in_transit_items"][1001],
        inventory={k: inventory[k] for k in ITEMS},
        locations=dict(inventories),
        made=dict(made),
        used=dict(used),
        balance=residual,
    )


def audited_series(planet_rows, detail_rows, changes=()):
    groups, components = defaultdict(list), defaultdict(list)
    for row in planet_rows:
        require(row["kind"] == "checkpoint", "non-checkpoint in inventory series")
        groups[int(row["scan_id"])].append(row)
    for machine in detail_rows:
        # Saving is an independent scan with id 0 and its own fingerprint.
        if machine["kind"] == "save" and int(machine["scan_id"]) == 0:
            continue
        require(machine["kind"] == "checkpoint", "unexpected scan")
        components[int(machine["scan_id"])].append(machine)
    require(groups and set(groups) == set(components), "missing component scans")
    states = []
    for sid, rows in sorted(groups.items()):
        tick = int(rows[0]["tick"])
        require(not states or tick > states[-1]["tick"], "non-increasing sample ticks")
        require(all(int(r["tick"]) == tick for r in rows + components[sid]), "mixed tick scan")
        state = snapshot(rows, components[sid])
        state.update(tick=tick, scan=sid)
        for event in changes:
            # FIX changes are made after observing the end of this tick.
            if int(event["tick"]) < tick and event["item"] in ITEMS:
                state["balance"][event["item"]] -= int(event["amount"])
        if states:
            expected = states[0]["balance"]
            for k, amount in state["balance"].items():
                require(
                    amount == expected[k],
                    f"nonzero material residual at {tick}, item {k}: {amount - expected[k]}",
                )
            require(set(state["stationOre"]) == set(states[0]["stationOre"]), "planet set changed")
            for r, c in state["cycles"].items():
                require(c >= states[-1]["cycles"][r], "cycle counter regressed")
        states.append(state)
    return states


def read_rows(path):
    with Path(path).open(encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


def recheck(directory):
    root = Path(directory)
    report = json.loads((root / "run-probe-report.json").read_text(encoding="utf-8-sig"))
    require(
        report["status"] == "PASS" and report["observersRemoved"] and report["uploadGuardPassed"],
        "invalid probe state",
    )
    m = report["measurements"]
    rows = read_rows(root / "m2-checkpoints.csv")
    machines = read_rows(root / "m2-components.csv")
    ledger = audited_series(rows, machines, m.get("fixtureChanges", ()))
    payload = json.dumps(ledger, sort_keys=True, separators=(",", ":")).encode()
    return ledger, hashlib.sha256(payload).hexdigest()
