"""Validate isolated paired Player evidence, then export a compact, path-free comparison."""
import argparse
import csv
from datetime import datetime
import hashlib
import json
import math
from pathlib import Path
import re
from statistics import median
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from save_origin import writer_build


GAME = "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c"
REFERENCE = "64c91ab4f234a64abc5b266f933b9454dd42ff7d94079de44806ac1b4197b6d7"
BIG = [103, 104, 105, 304, 314, 1501]
ERROR = re.compile(r"[A-Za-z]+Exception:|\[Error|\[Fatal|TW_GENERATION_FAILED|TW_UPGRADE_(?:REJECTED|[A-Z_]*FAILED)")
PLAN = re.compile(r"PLAN sample=(-?\d+) verify=([\d.]+) preview=([\d.]+) result=([a-f0-9]{64})")


def check(ok, message):
    if not ok:
        raise ValueError(message)


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace")


def obj(path):
    return json.loads(read(path))


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check_pair(root, config):
    folder = (root / "data/docs/Dyson Sphere Program/Save").resolve(strict=True)
    check(root.resolve() in folder.parents and re.fullmatch("[a-zA-Z0-9-]+", config["slot"]), "Unexpected fixture")
    main = folder / (config["slot"] + ".dsv")
    side = main.with_suffix(".dsv.twmeta")
    check(main.resolve(strict=True).parent == side.resolve(strict=True).parent == folder, "Linked fixture")
    check(int(writer_build(main, 29659)) == config["writerBuild"] == 29659, "VFSAVE writer mismatch")
    check(digest(main) == config["main"].lower() == obj(side)["mainSaveSha256"].lower() and
          digest(side) == config["side"].lower(), "Changed save pair")


def time_value(ms):
    value = float(ms)
    check(math.isfinite(value) and value > 0, "Invalid duration")
    return value


def scan(folder, qualify):
    rows = list(csv.DictReader(read(folder / "scans.tsv").splitlines(), delimiter="\t"))
    check(len(rows) > 1 and rows[0]["phase"] == "warmup", "Warmup missing")
    signatures = []
    times = []
    for i, row in enumerate(rows):
        if i:
            check(row["phase"] == ("qualification" if qualify else "measurement"), "Wrong scan phase")
        data = {k: int(row[k]) for k in ("seed", "planet", "algorithm", "theme", "radius", "bytes")}
        check(data["bytes"] > 0 and re.fullmatch("[a-f0-9]{64}", row["scanHash"]), "Missing scan data")
        data["scan"] = row["scanHash"]
        if qualify:
            check(re.fullmatch("[a-f0-9]{64}", row["rawHash"]), "Missing raw regeneration")
            data["raw"] = row["rawHash"]
        else:
            check(row["rawHash"] == "-", "Extra regeneration during timing")
        signatures.append(data)
        times.append(time_value(row["ms"]))
    check(signatures[0] == signatures[1], "Warmup result changed")
    bodies = signatures[1:]
    check(len(set(x["planet"] for x in bodies)) == len(bodies), "Duplicate body")
    if qualify:
        return bodies, {}, {}
    check(len(bodies) == 14 and [x["planet"] for x in bodies if x["radius"] == 1000] == BIG and
          [x["radius"] for x in bodies[:8]] == list(range(200, 1000, 100)), "Changed scan roster")
    values = times[1:]
    return bodies, dict(warmup=times[0], per_body=values), dict(
        total=sum(values), five_x=sum(values[-6:]), one_x=values[0])


def placement_times(log):
    # Use the built-in append stopwatch as a breakdown of the same six
    # calls. It is a subset of the scan and is never added to it.
    placements, times = [], []
    for line in log.splitlines():
        if "TW_AREA_VEINS " not in line:
            continue
        record = dict(item.split("=", 1) for item in line.split("TW_AREA_VEINS ", 1)[1].split())
        if float(record["scale"]) != 5:
            continue
        times.append(time_value(record.pop("appendMs")))
        placements.append(record)
    check([int(row["planet"]) for row in placements] == BIG, "Wrong 5x placement sample")
    return placements, times


def dense(folder, qualify):
    rows = [row.split("\t") for row in read(folder / "dense.tsv").splitlines()]
    check(len(rows) == 13 and all(len(row) == 16 and int(row[0]) == i and
          int(row[1]) == int(rows[0][1]) + 120 * i for i, row in enumerate(rows)), "Wrong production ticks")
    data = [[int(x) for x in row[:-1]] + row[-1:] for row in rows]
    check(all(row[2] == data[0][2] >= 9216 and row[8] == row[9] > 0 for row in data), "Power or factory")
    check(data[-1][11] > data[0][11] and data[-1][12] > data[0][12], "No smelting progress")
    times = {} if qualify else dict(elapsed=time_value(re.search(
        r"DENSE_MS ([\d.]+)", read(folder / "probe.log"))[1]))
    return dict(sha256=digest(folder / "dense.tsv"), snapshots=data), {}, times


def migration(log):
    rows = PLAN.findall(log)
    check([int(r[0]) for r in rows] == [-1, 0, 1, 2, 3] and len({r[3] for r in rows}) == 1,
          "Migration samples or contract changed")
    samples = dict(verify=[time_value(r[1]) for r in rows], preview=[time_value(r[2]) for r in rows])
    return rows[0][3], samples, {key: median(values[1:]) for key, values in samples.items()}


def capture(root, label, arm, action, qualify=False):
    check(re.fullmatch("[a-z0-9-]+", label), "Invalid case name")
    folder, man = root / "logs" / label, root / "manifests"
    launch = obj(folder / "launch.json")
    inp, end = obj(folder / "input.json"), obj(folder / "exit.json")
    log = read(folder / "probe.log")
    check(launch["label"] == label == end["label"] and launch["action"] == action and
          launch["pid"] == end["pid"] and not end["timedOut"] and end["exit"] == 0, "Bad exit " + label)
    start = datetime.fromisoformat(launch["startUtc"].replace("Z", "+00:00"))
    finish = datetime.fromisoformat(end["lastExitUtc"].replace("Z", "+00:00"))
    check(start < finish and start.utcoffset() == finish.utcoffset() and start.utcoffset().total_seconds() == 0
          and launch["build"] == 27202173 and launch["assembly"].lower() == GAME,
          "Wrong game or timestamps " + label)
    check(inp["arm"] == arm and launch["slot"] == inp["slot"] and
          inp["probe"] == launch["probe"] and inp["core"] == launch["dll"], "Run binding " + label)
    trial = arm in {"managed", "sse2"}
    if trial:
        plan = obj(man / "native-plan.json")
        check(inp["core"] == plan["plugin"] and inp["zip"] == "TRIAL-NO-ZIP" and
              digest(root / "probe/Interop/tw_relief_probe.dll") == plan["module"].lower(), "Wrong trial build")
        calls = int(read(folder / "kernel-count.txt"))
        check((calls > 0 if arm == "sse2" else calls == 0), "Trial branch mismatch")
    else:
        prod = obj(man / "products.json")[arm]
        check(inp["core"] == prod["core"] and inp["zip"] == prod["zip"], "Unexpected product")
    host = "trial-observer.sha256" if trial else "observer.sha256"
    check(inp["probe"] == read(man / host).strip(), "Observer mismatch")
    check(inp["options"].lower() == digest(root / "scripts/options-template.xml"), "Settings drift")
    check(read(folder / "status.txt").startswith("PASS") and
          len(set(read(folder / "upload-guard.txt").splitlines())) == 16, "Unqualified case " + label)
    check("PASS loaded candidate " + inp["core"].lower() in log and
          "PASS DSP 0.10.35.29659 Unity 2022.3.62f3c1 MVID a3d02def-bb21-4a0a-8d49-f164919b9105" in log and
          "PASS source hashes exactly unchanged" in log, "Missing runtime verification " + label)
    check(all(not ERROR.search(read(folder / f)) for f in ("Player.log", "Bep.log")), "Player error " + label)
    overlap = (folder / "interference.txt").exists()
    check(qualify or not overlap, "Competing benchmark " + label)
    records = obj(man / "inputs.json")
    if (man / "dense-input.json").exists():
        records.append(obj(man / "dense-input.json"))
    match = [r for r in records if r["slot"] == inp["slot"]]
    check(len(match) == 1 and inp["writerBuild"] == 29659 and all(
        match[0][k] == inp[k] for k in ("writerBuild", "main", "side")), "Unverified input")
    check(f'INPUT {inp["main"].lower()} {inp["side"].lower()}' in log, "Observed pair differs")
    if action in ("quality", "scan"):
        signature, samples, metrics = scan(folder, qualify)
        if not qualify:
            placements, times = placement_times(read(folder / "Player.log"))
            samples["append_per_body"] = times
            metrics["append_five_x"] = sum(times)
    elif action == "dense":
        signature, samples, metrics = dense(folder, qualify)
    elif action == "upgrade-profile":
        check("systems=80 bodies=2560 layout=" + match[0]["contract"] in log, "Wrong migration case")
        signature, samples, metrics = migration(log)
        check(signature != match[0]["contract"], "No migration change")
    else:
        raise ValueError(action)
    info = dict(case=label, arm=arm, start=start.isoformat(timespec="microseconds"),
                finish=finish.isoformat(timespec="microseconds"))
    if trial:
        info["native_calls"] = calls
    if action == "scan" and not qualify:
        info["placements"] = placements
    if qualify:
        info["excluded_from_timing"] = True
        info["overlap"] = overlap
    else:
        info.update(samples_ms=samples, metrics_ms=metrics)
    return inp, signature, info


def summarize(root, action, pairs, qualification=None, trial=False):
    check((root / "isolated.flag").is_file(), "Expected an isolated test campaign")
    check(action == "scan" or not trial, "Use the native experiment on placement only")
    check(len(pairs) == 3, "Three pairs required")
    check(bool(qualification) == (action in ("scan", "dense")), "Check qualification requirement")
    arms = ("managed", "sse2") if trial else ("base", "next")
    configs, output, receipts, changes, qualified = {}, None, [], [], []
    workload = None
    previous = ""
    for i, pair in enumerate(([qualification] if qualification else []) + pairs):
        q = i == 0 and bool(qualification)
        j = i - int(bool(qualification))
        names = pair.split(":")
        check(len(names) == 2, "Specify control:experiment")
        cases = []
        for name, arm in zip(names, arms):
            mode = "quality" if q and action == "scan" else action
            cfg, sig, row = capture(root, name, arm, mode, q)
            check(configs.setdefault(arm, cfg) == cfg, "Arm input changed")
            if output is None:
                output = sig
            expected = output
            if action == "scan" and not q:
                expected = [{k: v for k, v in x.items() if k != "raw"} for x in output]
            check(sig == expected, "Output mismatch " + name)
            if action == "scan" and not q:
                placements = row.pop("placements")
                if workload is None:
                    workload = placements
                check(workload == placements, "Changed placement workload " + name)
            cases.append(row)
        a, b = cases
        for key in ("slot", "writerBuild", "main", "side", "probe", "options"):
            check(configs[arms[0]][key] == configs[arms[1]][key], "Changed " + key)
        if i == 0:
            check_pair(root, configs[arms[0]])
        for case in reversed(cases) if j == 1 else cases:
            check(previous < case["start"], "Case overlap, duplicate or wrong AB/BA/AB order")
            previous = case["finish"]
        if q:
            qualified = cases
            continue
        receipts.append(cases)
        changes.append({key: 100.0 * (b["metrics_ms"][key] / value - 1)
                        for key, value in a["metrics_ms"].items()})
    if not trial:
        check(configs["base"]["core"].lower() == REFERENCE, "Wrong baseline")
        check(configs["base"]["core"] != configs["next"]["core"], "Identical builds")
        for arm in arms:
            check(digest(root / "products" / (arm + ".zip")) == configs[arm]["zip"].lower(),
                  "Package changed " + arm)
    result = dict(action=action, inputs=configs, identical_output=output, qualification=qualified,
                  pairs=receipts, paired_percent=changes,
                  median_percent={key: median(x[key] for x in changes) for key in changes[0]})
    if workload is not None:
        result["placement_workload"] = workload
    if trial:
        result["module_sha256"] = obj(root / "manifests/native-plan.json")["module"].lower()
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("action", choices=["scan", "dense", "upgrade-profile"])
    parser.add_argument("pairs", nargs=3, metavar="CONTROL:EXPERIMENT")
    parser.add_argument("--qualification", help="required before scans or dense factory timing")
    parser.add_argument("--trial", action="store_true")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    report = summarize(args.root, args.action, args.pairs, args.qualification, args.trial)
    with args.out.open("x", encoding="utf-8", newline="\n") as dest:
        json.dump(report, dest, indent=2, allow_nan=False)
        dest.write("\n")
    print(report["median_percent"])


if __name__ == "__main__":
    main()
