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


def audit(source, copy, start, old_end, new_end, body, also_host=()):
    require(not source.samefile(copy), "use two separate files")
    old, a = read_pair(source)
    new, b = read_pair(copy)
    host = body // 100
    selected = {host, *also_host}
    require(len(a["stars"]) == len(b["stars"]) and all(1 < i <= len(a["stars"]) for i in selected),
            "bad host or changed star count")
    require(old[:6] == new[:6] and old[14:start] == new[14:start] and old[old_end:] == new[new_end:],
            "protected main file bytes changed")
    for key in ("schema", "generatorVersion", "layoutVersion", "profile", "input", "effectiveThemeIds",
                "birthStarId", "birthPlanetId", "birthLayout", "master", "central", "veinScreening",
                "hiveLayout", "dysonClearance", "assemblySha256", "gameVersion"):
        require(a.get(key) == b.get(key), f"global setting changed: {key}")
    require(b["schemaVersion"] in (11, 12), "unexpected upgrade format")
    require(selected <= {row["host"] for row in b["upgrades"]["hosts"]}, "selected rule missing")
    for key in ("designer", "upgrades"):
        def retained(doc):
            return [row for row in doc.get(key, {}).get("hosts", []) if row["host"] not in selected]
        require(retained(a) == retained(b), f"unselected {key} rule changed")
    for i in range(len(a["stars"])):
        if i + 1 in selected:
            continue
        require(a["stars"][i] == b["stars"][i], f"unselected host {i + 1} changed")
        if "galactic" in a or "galactic" in b:
            require(a["galactic"]["systems"][i] == b["galactic"]["systems"][i],
                    f"unselected stellar system {i + 1} changed")
    before, prev, flags = read_section(old, start, old_end, a)
    after, actual, next_flags = read_section(new, start, new_end, b)
    require(body in next_flags and all(pid in after for pid in next_flags if pid // 100 in selected),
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
    return dict(oldSchema=a["schemaVersion"], newSchema=b["schemaVersion"],
                tick=struct.unpack_from("<q", old, 37)[0], host=host, target=body,
                oldBytes=len(old), newBytes=len(new), protectedBytes=start - 8 + len(old) - old_end,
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
    print(json.dumps(audit(**vars(parser.parse_args())), sort_keys=True))
