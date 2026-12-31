"""Read-only independent check of an isolated Player migration.

Pass only the two already-observed scan intervals. Never infer them from byte
patterns. This check does not import the plugin or authorize a playable save.
"""
import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import re
import struct


def require(valid, detail):
    if not valid:
        raise ValueError(detail)


def no_duplicates(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"duplicate metadata field {key}")
        result[key] = value
    return result


def read_pair(path):
    require(path.suffix.lower() == ".dsv", "expected a disposable .dsv file")
    main = path.read_bytes()
    meta = json.loads(path.with_suffix(".dsv.twmeta").read_text(encoding="utf-8-sig"),
                      object_pairs_hook=no_duplicates)
    require(main[:6] == b"VFSAVE" and struct.unpack_from("<q", main, 6)[0] == len(main),
            "invalid main header")
    require(struct.unpack_from("<i", main, 14)[0] == 8 and
            struct.unpack_from("<iiii", main, 21) == (0, 10, 35, 29659), "unexpected save writer")
    require(meta["mainSaveBytes"] == len(main) and
            meta["mainSaveSha256"].lower() == hashlib.sha256(main).hexdigest(), "wrong main/sidecar pair")
    contract = meta["contract"]
    require(meta["contractSha256"] == contract["contractSha256"] and
            meta["inputFingerprint"] == contract["inputFingerprint"], "inconsistent digest fields")
    return main, contract


def read_section(main, begin, end, contract):
    require(53 < begin < end < len(main) and end - begin <= 256 * 1024**2, "bad interval")
    region = memoryview(main)[begin:end]
    offset = 0

    def take_int():
        nonlocal offset
        value, = struct.unpack_from("<i", region, offset)
        offset += 4
        return value

    ids = [(star["index"] + 1) * 100 + b["index"] + 1
           for star in contract["stars"] for b in star["bodies"]]
    known = set(ids)
    require(len(known) == len(ids) and ids == sorted(ids), "malformed body IDs")
    records, amounts, flags = {}, {}, {}
    require(take_int() == 1, "bad scanner revision")
    last = 0
    while (pid := take_int()) != -1:
        require(pid in known and pid > last, "unknown or duplicate scan")
        last = pid
        start = offset
        require(take_int() == 0, "bad record revision")
        require(all(map(math.isfinite, struct.unpack_from("<13f", region, offset))), "nonfinite scan")
        offset += 52
        groups = take_int()
        require(1 <= groups <= 65536, "invalid group count")
        total = Counter()
        for _ in range(groups - 1):
            rev, kind, _, _, _, count, amount = struct.unpack_from("<iifffiq", region, offset)
            require(rev == 0, "bad group revision")
            offset += 32
            if count > 0 and amount > 0:
                total[kind] += amount
        records[pid] = region[start:offset]
        amounts[pid] = total
    for pid in ids:
        require(take_int() == pid, "incomplete vegetation table")
        flags[pid] = take_int()
        require(flags[pid] in (0, 1), "invalid vegetation bit")
    require(take_int() == -1 and offset == len(region), "wrong end of scan section")
    return records, amounts, flags


def check_history(path, source, copy, tick, selected, a, b, amounts):
    """Validate display-only history independently of private receipt checks."""
    match = re.fullmatch(r"TW-Check-([a-f0-9]{32})\.twresult", path.name)
    require(match and 32 < path.stat().st_size < 4096, "bad history identity")
    raw = path.read_bytes()
    payload = raw[:-32]
    require(hashlib.sha256(payload).digest() == raw[-32:], "history checksum mismatch")
    require(payload[:5] == b"THR1 " and payload[5:37].decode("ascii") == match[1], "history id mismatch")
    offset = 37

    def take(fmt):
        nonlocal offset
        result = struct.unpack_from("<" + fmt, payload, offset)
        offset += struct.calcsize("<" + fmt)
        return result

    def string():
        length, = take("H")
        return take(f"{length}s")[0].decode("utf-8")

    name, label = string(), string()
    require(name == source.stem and len(label) <= 16 and label.strip() == label and
            all(c.isalnum() or c in "-_ " for c in label), "unexpected copy label")
    expected = label + "-" + match[1][-15:] if label else match[1]
    require(copy.stem == "TW-Upgraded-" + expected, "wrong named destination")
    saved, count = take("qH")
    if not selected:
        require(count == 65535 and b.get("schemaVersion") == 13, "invalid as-is history")
        count = 0
    require(saved == tick and count == len(selected) and list(take(f"{count}H")) == sorted(selected),
            "wrong historical selection or saved tick")
    before, after, moons_before, moons_after, known = take("5i")
    coverage = take("14i")
    old_bodies = [n for i in selected for n in a["stars"][i - 1]["bodies"]]
    new_bodies = [n for i in selected for n in b["stars"][i - 1]["bodies"]]
    require((before, after, moons_before, moons_after) == (
        len(old_bodies), len(new_bodies), sum(n["isMoon"] for n in old_bodies),
        sum(n["isMoon"] for n in new_bodies)), "history totals differ from the layouts")
    # The source survey can be narrower than the saved scan table. The
    # independent check cannot infer a player's observation level from a scan.
    require(-1 <= known <= sum(not n["gas"] for n in old_bodies), "impossible observation count")
    for i, reported in enumerate(coverage, 1):
        available = sum(v[i] > 0 for k, v in amounts.items() if k // 100 in selected)
        require(0 <= reported <= min(max(0, known), available), "invalid mineral coverage")
    require(offset == len(payload), "unexpected history suffix")
    return dict(before=before, after=after, moonsBefore=moons_before, moonsAfter=moons_after,
                known=known, mineralCoverage=coverage)


def check_rules(contract, selected, actual):
    edits = {h["host"]: h for h in contract["designer"]["hosts"]}
    verified = 0
    for host in selected:
        star = contract["stars"][host - 1]
        edit = edits[host]
        require(edit["nativeSeed"] == star["seed"], "template replaced a native seed")
        rows = edit["planets"]["bodies"]
        order = []
        for root in (row for row in rows if row["parent"] == 0):
            order.append(root)
            order.extend(row for row in rows if row["parent"] == root["key"])
        require(len(order) == len(star["bodies"]) == len(rows), "incomplete edited layout")
        for i, (rule, body) in enumerate(zip(order, star["bodies"])):
            pid = host * 100 + i + 1
            require(rule["giant"] == body["gas"] and bool(rule["parent"]) == body["isMoon"],
                    "body role differs from plan")
            if rule["parent"]:
                require(order[body["parentIndex"]]["key"] == rule["parent"], "wrong moon parent")
            present = sum(1 << mineral for mineral, value in actual[pid].items() if value > 0 and 1 <= mineral <= 14)
            require(not (rule.get("excludeVeins", 0) & present) and
                    not (rule.get("includeVeins", 0) & ~present), "mineral rule differs from recorded scan")
            verified += 1
    return verified


def vanilla_reference(source, reference, scan_start):
    """Require a separately paired as-is copy of the exact vanilla input."""
    require(not source.with_suffix(".dsv.twmeta").exists() and not source.with_suffix(".moddsv").exists(),
            "unexpected vanilla companion")
    original = source.read_bytes()
    converted, world = read_pair(reference)
    require(world["schemaVersion"] == 13 and not world["upgrades"]["hosts"] and
            not world["designer"]["hosts"] and len(original) == len(converted), "expected an as-is reference")
    # Follow VFSAVE 8's preview and the two account records without decoding personal data.
    image, = struct.unpack_from("<i", original, 53)
    require(image >= 0, "negative preview length")
    pos = 57 + image

    def skip_string():
        nonlocal pos
        length = 0
        for shift in (0, 7, 14):
            require(pos < scan_start, "invalid metadata offset")
            byte = original[pos]
            pos += 1
            length |= (byte & 127) << shift
            if byte < 128:
                require(length <= 65536, "oversized text field")
                pos += length
                return
        raise ValueError("invalid string prefix")

    for first in (True, False):
        require(struct.unpack_from("<i", original, pos)[0] == 0, "invalid account version")
        pos += 16
        skip_string()
        if first:
            require(struct.unpack_from("<ii", original, pos + 8) == (13, 23), "invalid game data")
            pos += 16
    skip_string()
    require(struct.unpack_from("<i", original, pos)[0] == 11, "invalid descriptor")
    pos += 28
    require(pos + 4 < scan_start and struct.unpack_from("<i", original, pos)[0] == 20200403 and
            struct.unpack_from("<i", converted, pos)[0] == 20260401 and
            original[:pos] == converted[:pos] and original[pos + 4:] == converted[pos + 4:],
            "as-is reference differs outside the algorithm marker")
    return converted, world


def audit(source, copy, start, old_end, new_end, body, also_host=(), history=None, vanilla_as_is=None):
    require(not source.samefile(copy), "use two separate files")
    new, b = read_pair(copy)
    if vanilla_as_is:
        old, a = vanilla_reference(source, vanilla_as_is, start)
        require(b["schemaVersion"] == 13, "vanilla imports require v13")
    else:
        old, a = read_pair(source)
    host = body // 100
    selected = {host, *also_host}
    if body == 0:
        require(vanilla_as_is and not also_host and old == new and a == b, "invalid as-is copy")
        selected = set()
    require(len(a["stars"]) == len(b["stars"]) and all(1 < i <= len(a["stars"]) for i in selected),
            "bad host or changed star count")
    require(old[:6] == new[:6] and old[14:start] == new[14:start] and old[old_end:] == new[new_end:],
            "protected main file bytes changed")
    for key in ("schema", "generatorVersion", "layoutVersion", "profile", "input", "effectiveThemeIds",
                "birthStarId", "birthPlanetId", "birthLayout", "master", "central", "veinScreening",
                "hiveLayout", "dysonClearance", "assemblySha256", "gameVersion"):
        require(a.get(key) == b.get(key), f"global setting changed: {key}")
    require(b["schemaVersion"] in (11, 12, 13) and
            (b["schemaVersion"] == 13) == (a["schemaVersion"] == 13), "unexpected upgrade format")
    require(selected <= {row["host"] for row in b["upgrades"]["hosts"]}, "selected rule missing")
    for key in ("designer", "upgrades"):
        def retained(doc):
            return [row for row in doc.get(key, {}).get("hosts", []) if row["host"] not in selected]
        require(retained(a) == retained(b), f"unselected {key} rule changed")
    for i in range(len(a["stars"])):
        require(a["stars"][i]["seed"] == b["stars"][i]["seed"], "star seed changed")
        if i + 1 in selected:
            continue
        require(a["stars"][i] == b["stars"][i], f"unselected host {i + 1} changed")
        if "galactic" in a or "galactic" in b:
            require(a["galactic"]["systems"][i] == b["galactic"]["systems"][i],
                    f"unselected stellar system {i + 1} changed")
    before, prev, flags = read_section(old, start, old_end, a)
    after, actual, next_flags = read_section(new, start, new_end, b)
    require((not selected or body in next_flags) and all(pid in after for pid in next_flags if pid // 100 in selected),
            "missing target scan")
    changed = sorted(pid for pid in set(before) | set(after) if before.get(pid) != after.get(pid))
    require(all(pid // 100 in selected for pid in changed), "unselected scan changed")
    if all(flags.values()):
        require(all(next_flags.values()), "global vegetation activation lost")
    else:
        require({pid for pid in flags if flags[pid]} == {pid for pid in next_flags if next_flags[pid]} and
                not any(flags[pid] for pid in flags if pid // 100 in selected), "vegetation progress changed")
    src_mod, dst_mod = source.with_suffix(".moddsv"), copy.with_suffix(".moddsv")
    require(src_mod.exists() == dst_mod.exists() and
            (not src_mod.exists() or src_mod.read_bytes() == dst_mod.read_bytes()), "mod companion mismatch")
    tick = struct.unpack_from("<q", old, 37)[0]
    details = check_history(history, source, copy, tick, selected, a, b, prev) if history else None
    protected = start - 8 + len(old) - old_end
    if vanilla_as_is:
        protected = protected - 4 if selected else len(old) - 4
    return dict(oldSchema="vanilla" if vanilla_as_is else a["schemaVersion"], newSchema=b["schemaVersion"], history=details,
                tick=tick, host=host, target=body, checkedRules=check_rules(b, selected, actual),
                oldBytes=len(old), newBytes=len(new), protectedBytes=protected,
                selected=sorted(selected), unchangedOutsideHost=sum(pid // 100 not in selected for pid in before),
                changedScans=changed,
                oldMinerals=prev.get(body), newMinerals=actual.get(body), companion=src_mod.exists())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("copy", type=Path)
    for field in ("start", "old_end", "new_end", "body"):
        parser.add_argument(field, type=int)
    parser.add_argument("--also-host", type=int, action="append", default=[],
                        help="another explicitly selected host in a batch (repeatable)")
    parser.add_argument("--vanilla-as-is", type=Path,
                        help="paired as-is copy of this vanilla source (use the copy itself and body 0 for as-is)")
    parser.add_argument("--history", type=Path, help="corresponding isolated .twresult display record, if available")
    print(json.dumps(audit(**vars(parser.parse_args())), sort_keys=True))
