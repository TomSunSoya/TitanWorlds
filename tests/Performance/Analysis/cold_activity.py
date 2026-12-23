"""Read the diagnostic observer's native first-frame machine snapshots."""

from collections import Counter
from hashlib import sha256
from pathlib import Path
from struct import Struct

from mixed_ledger import counts, require, RECIPES


# Planet, pool index, entity, recipe, normal cycles, bonus cycles, running.
_RECORD = Struct("<7i")


def _machines(path, expected_hash):
    digest = sha256()
    with path.open("rb") as stream:
        for buf in iter(lambda: stream.read(_RECORD.size * 4096), b""):
            require(len(buf) % _RECORD.size == 0, "truncated activity record")
            digest.update(buf)
            yield from _RECORD.iter_unpack(buf)
    require(digest.hexdigest() == expected_hash, "activity digest mismatch")


def check_native_activity(directory, first, ready, current, saved_has_events):
    evidence = first.get("activity")
    require(isinstance(evidence, dict), "missing native machine evidence")
    root = Path(directory)
    previous = _machines(root / "ready-activity.bin", evidence["readyActivity"])
    after = _machines(root / "first-activity.bin", evidence["firstActivity"])
    require(set(ready) == set(current) and ready, "activity planet set")
    # Replay event counts independently. Time within a cycle may change on a
    # tick with no start/finish. It is deliberately absent from these records.
    expected = {pid: (Counter(), Counter()) for pid in ready}
    totals = {pid: [0, 0, 0, 0, 0] for pid in ready}
    last = (0, 0)
    no_transition = True
    for a, b in zip(previous, after, strict=True):
        pid, machine, entity, recipe, old_cycles, old_bonus, old_active = a
        cycles, bonus, active = b[4:]
        require(
            pid in ready and machine > 0 and entity > 0 and last < (pid, machine),
            "invalid machine order",
        )
        last = (pid, machine)
        require(b[:4] == a[:4], "machine identity changed on first tick")
        require(old_active in (0, 1) and active in (0, 1), "invalid running bit")
        row = totals[pid]
        row[0] += 1
        row[1] += old_cycles
        row[2] += cycles
        row[3] += old_active
        row[4] += active
        if a == b:
            continue
        no_transition = False
        complete, extra = cycles - old_cycles, bonus - old_bonus
        started = complete + active - old_active
        require(
            complete in (0, 1) and extra in (0, 1) and started in (0, 1),
            "invalid first tick transition",
        )
        require(recipe in RECIPES, "unexpected active recipe on first tick")
        inputs, (item, amount) = RECIPES[recipe]
        products, consumed = expected[pid]
        products[item] += amount * (complete + extra)
        for material, n in inputs:
            consumed[material] += started * n
    for pid, (machines, old_cycles, cycles, before, active) in totals.items():
        aa, bb = ready[pid]["ints"], current[pid]["ints"]
        require(
            machines == aa["Assemblers"] == bb["Assemblers"]
            and old_cycles == aa["Cycles"]
            and cycles == bb["Cycles"]
            and before == aa["Active"]
            and active == bb["Active"],
            "activity snapshot disagrees with cold rows",
        )
        for key, want in zip(("productregister", "consumeregister"), expected[pid]):
            actual = counts(current[pid]["low"][key])
            # Generators can also appear in registers. Compare the actual
            # materials processed by the four fixed recipes, never fuel.
            for item in (1001, 1002, 1101, 1104, 1201, 1301):
                require(want[item] == actual[item], f"first tick {key} mismatch for {item}")
    now = first["firstLogicTick"]
    later = evidence["laterRegisterTick"]
    require(type(later) is int, "later register tick missing")
    if later != -1:
        require(
            now < later <= now + 300
            and evidence["laterPlanet"] in current
            and evidence["laterItem"] in (1001, 1002, 1101, 1104, 1201, 1301)
            and (evidence["laterProduct"] > 0 or evidence["laterConsumption"] > 0),
            "invalid subsequent register observation",
        )
    if first["registerNonEmptyPlanets"] == 0:
        require(no_transition, "no registers despite a production transition")
        if saved_has_events:
            require(later > now, "no later register event to confirm recovery")
    return no_transition
