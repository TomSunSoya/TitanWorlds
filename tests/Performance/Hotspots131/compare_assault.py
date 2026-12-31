"""Compare the independent fixed-tick traces. Keep same-version controls separate."""
import argparse
from collections import Counter
import csv
from datetime import datetime
import hashlib
import json
from pathlib import Path

from player_results import GAME, REFERENCE, ERROR, check, check_pair, digest, obj, read


COLUMNS = ("tick", "assaulting", "units", "beams", "entities", "mechaHp", "damaged", "currentHp", "maximumHp")
GROUPS = {"v06": ("fixed6-one-base", "fixed6-one-next", "fixed6-two-next", "fixed6-two-base"),
          "v14": ("fixed14-next", "fixed14-base", "fixed14-two-base", "fixed14-two-next")}


def parse_trace(text):
    reader = csv.reader(text.splitlines(), delimiter="\t")
    check(tuple(next(reader)) == COLUMNS, "Unexpected trace fields")
    rows = [tuple(int(v) for v in row) for row in reader]
    check(len(rows) == 7200 and all(len(row) == len(COLUMNS) and row[0] == 2650 + i
                                   for i, row in enumerate(rows)), "Incomplete or misaligned ticks")
    check(max(row[1] for row in rows) == 12 and any(row[3] for row in rows) and any(row[6] for row in rows),
          "No controlled assault, beam or damage")
    return rows


def compare(a, b):
    check(len(a) == len(b) and all(x[0] == y[0] for x, y in zip(a, b)), "Mismatched simulation window")
    changes = {}
    for i, field in enumerate(COLUMNS[1:], start=1):
        delta = [(x[0], abs(x[i] - y[i])) for x, y in zip(a, b) if x[i] != y[i]]
        if delta:
            changes[field] = dict(count=len(delta), first=delta[0][0], last=delta[-1][0],
                                  maximum_difference=max(diff for _, diff in delta))
    return changes


def series_hash(rows, column):
    return hashlib.sha256("".join(f"{x[0]}\t{x[column]}\n" for x in rows).encode()).hexdigest()


def hp_summary(a, b):
    # A disappearing target changes the maximum represented by the sum.
    # Equal totals do not prove that every individual target is identical.
    matched = Counter()
    streak = longest = 0
    for x, y in zip(a, b):
        if x[4] != y[4] or x[8] != y[8]:
            streak = 0
            continue
        delta = abs(x[7] - y[7])
        matched[delta] += 1
        streak = streak + 1 if delta else 0
        longest = max(longest, streak)
    count = sum(matched.values())
    return dict(equal_capacity_ticks=count, different_hp=count - matched[0],
                max_delta=max(matched, default=None), different_capacity_or_entity_count=len(a) - count,
                absolute_hp_delta_counts=dict(sorted(matched.items())), longest_different_run=longest)


def collect(root):
    check((root / "isolated.flag").is_file(), "Use an isolated test campaign")
    manifest = root / "manifests"
    products = obj(manifest / "products.json")
    check(products["base"]["core"].lower() == REFERENCE, "Wrong control")
    observer = read(manifest / "fixed-observer.sha256").strip()
    options = digest(root / "scripts/options-template.xml")
    report = dict(observer=observer, options=options, first=2650, last=9849, groups={})
    previous = None
    for slot, ids in GROUPS.items():
        traces, cases, pairs = {}, [], []
        held = None
        for name in ids:
            folder = root / "logs" / name
            arm = name.split("-")[-1]
            start, end, inp = (obj(folder / (x + ".json")) for x in ("launch", "exit", "input"))
            check(start["label"] == end["label"] == name and start["pid"] == end["pid"] and
                  start["action"] == "assault" and start["slot"] == inp["slot"] == slot and
                  end["exit"] == 0 and not end["timedOut"], "Unexpected launch or exit")
            began = datetime.fromisoformat(start["startUtc"])
            finished = datetime.fromisoformat(end["lastExitUtc"])
            check(began < finished and (previous is None or previous < began), "Overlapping or reordered players")
            previous = finished
            check(inp["arm"] == arm and inp["core"] == start["dll"] == products[arm]["core"] and
                  start["probe"] == inp["probe"] == observer and inp["options"].lower() == options and
                  start["assembly"].lower() == GAME and start["build"] == 27202173 and
                  inp["zip"] == products[arm]["zip"], "Identity check failed")
            if held is None:
                check_pair(root, inp)
                held = inp
            check(all(inp[k] == held[k] for k in ("main", "side", "writerBuild")), "Different initial states")
            log = read(folder / "probe.log")
            check(all(s in log for s in ("PASS input pair unchanged", "PASS 7200 consecutive ticks",
                  "PASS exact simulation tick 2590", "PASS exact simulation tick 10090",
                  "PASS loaded candidate " + inp["core"].lower(), "AFTER DISPATCH native attack orders=12")),
                  "Missing observation")
            check(read(folder / "status.txt").startswith("PASS") and
                  len(set(read(folder / "upload-guard.txt").splitlines())) == 16 and
                  not any(ERROR.search(read(folder / file)) for file in ("Player.log", "Bep.log")), "Player error")
            rows = parse_trace(read(folder / "fixed.tsv"))
            traces[name] = rows
            cases.append(dict(case=name, arm=arm, overlap=(folder / "interference.txt").exists(),
                              before=digest(folder / "before.txt"), after=digest(folder / "after.txt"),
                              trace=digest(folder / "fixed.tsv"), beam_observations=sum(row[3] for row in rows),
                              entity_loss=rows[0][4] - rows[-1][4],
                              entity_changes=[[y[0], y[4]] for x, y in zip(rows, rows[1:]) if x[4] != y[4]],
                              last_hp=[rows[-1][7], rows[-1][8]],
                              columns={key: series_hash(rows, i) for i, key in enumerate(COLUMNS[1:], 1)}))
        for i, a in enumerate(ids[:-1]):
            for b in ids[i + 1:]:
                pairs.append(dict(left=a, right=b, same_version=a.split("-")[-1] == b.split("-")[-1],
                                  hp=hp_summary(traces[a], traces[b]),
                                  differences=compare(traces[a], traces[b])))
        report["groups"][slot] = dict(main=held["main"], side=held["side"], cases=cases, comparisons=pairs,
                                      same_endpoints=len({(x["before"], x["after"]) for x in cases}) == 1)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    report = collect(args.root)
    with args.out.open("x", encoding="utf-8", newline="\n") as target:
        json.dump(report, target, indent=2)
        target.write("\n")
    for key, group in report["groups"].items():
        print(key, "equal endpoints", group["same_endpoints"])
        for pair in group["comparisons"]:
            print(pair["left"], pair["right"], {k: v["count"] for k, v in pair["differences"].items()})
