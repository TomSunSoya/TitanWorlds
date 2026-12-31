"""Recompute the published 1.3.1 measurements without opening DSP or private files."""
from datetime import datetime
import json
import math
from pathlib import Path
from statistics import median


ROOT = Path(__file__).resolve().parents[3] / "docs/release/evidence/1.3.1"


def require(valid, message):
    if not valid:
        raise ValueError(message)


def read(name):
    return json.loads((ROOT / (name + ".json")).read_text(encoding="utf-8"))


def recalculate(group, arm):
    if group == "large-formal":
        require(arm["tick"] == 62018 and arm["factories"] == 90 and arm["entities"] == 215,
                "Different large fixture")
        return {k: arm["phases"][k] for k in ("native_write_ms", "paired_ms", "playable_ms")}
    raw = arm["samples_ms"]
    if group == "dense":
        return arm["metrics_ms"]
    if group == "migration":
        require(all(len(raw[k]) == 5 for k in ("verify", "preview")), "Missing preview sample")
        return {k: median(raw[k][1:]) for k in ("verify", "preview")}
    times, inner = raw["per_body"], raw["append_per_body"]
    require(len(times) == 14 and len(inner) == 6 and all(0 < a < b for a, b in zip(inner, times[-6:])),
            "Unexpected body roster or subphase")
    return dict(total=sum(times), five_x=sum(times[-6:]), one_x=times[0], append_five_x=sum(inner))


def summarize(group, report, names):
    rows = report["pairs"]
    require(len(rows) == len(report["paired_percent"]) == 3, "Incomplete paired series")
    expected = ["managed", "sse2"] if group == "native" else ["base", "next"]
    changes = []
    last = None
    for i, pair in enumerate(rows):
        require([x["arm"] for x in pair] == expected, "Wrong comparison")
        for arm in reversed(pair) if i == 1 else pair:
            start = datetime.fromisoformat(arm["start"])
            finish = datetime.fromisoformat(arm["end" if group == "large-formal" else "finish"])
            require((last is None or last < start) and start < finish, "Wrong AB/BA/AB order")
            last = finish
            require(arm["case"] not in names and not arm.get("overlap"), "Duplicate or contended case")
            names.add(arm["case"])
            if group == "native":
                require(arm["native_calls"] == (0 if arm["arm"] == "managed" else 32697), "Wrong native route")
        a, b = (recalculate(group, arm) for arm in pair)
        delta = {k: 100 * (b[k] / a[k] - 1) for k in a}
        require(all(math.isclose(x, report["paired_percent"][i][k], abs_tol=1e-8)
                    for k, x in delta.items()), "Incorrect pair calculation")
        changes.append(delta)
    numbers = {k: median(row[k] for row in changes) for k in changes[0]}
    require(all(math.isclose(x, report["median_percent"][k], abs_tol=1e-8)
                for k, x in numbers.items()), "Incorrect median")
    return numbers


def main():
    campaign = read("campaign")
    products = campaign["products"]
    reference, mono = read("baseline"), read("mono")
    require(reference["plugin"] == products["base"].lower() and
            mono["harness"] == reference["harness"] and mono["probe"] == reference["probe"], "Mono baseline")
    for name, product in (("managed", "next"), ("trial", "trial")):
        data = mono[name]
        require(data["plugin"] == products[product].lower() and data["native_placement"] == (name == "trial"),
                "Mismatched placement implementation")
        require(data["series"].keys() == reference["series"].keys() and
                all(len(row) == 7 for row in data["series"].values()), "Incomplete Mono series")
    key = "build-5-4645/product"
    print("Mono placement ms", *(round(median(s), 4) for s in
          (reference["series"][key]["ms"], mono["managed"]["series"][key], mono["trial"]["series"][key])))
    reports = {g: read(g) for g in ("scans", "native", "migration", "dense", "large-formal")}
    require(reports["native"]["module_sha256"] == mono["probe"], "Wrong native module")
    for key in ("identical_output", "placement_workload"):
        require(reports["scans"][key] == reports["native"][key], "Changed scan results")
    check_ids = [x["planet"] for x in reports["scans"]["identical_output"] if x["radius"] == 1000]
    require(check_ids == [103, 104, 105, 304, 314, 1501], "Unexpected 5x roster")
    names = set()
    for group, values in reports.items():
        rates = summarize(group, values, names)
        print(group, " ".join(f"{k}={v:+.3f}%" for k, v in rates.items()))
    require(names == set(campaign["formal"]) and not names.intersection(
        campaign["concurrent_workload_excluded_from_timing"]), "Exclusion ledger mismatch")
    large = reports["large-formal"]
    require(len({r["workload"] for pair in large["pairs"] for r in pair} |
                {r["workload"] for r in large["qualification"]}) == 1 and
            len({r["workload"] for r in large["restart"]}) == 1, "Unequal saved or reloaded work")
    progress = read("large-progress")
    readings = progress["inputs"]
    require(len(readings) == 6 and len({(x["saved_progress"], x["scan_sha256"]) for x in readings}) == 1,
            "Saved progress differs")
    for pair in large["pairs"]:
        for item in pair:
            require(item["output"]["bytes"] == 57 + progress["preview_bytes"][item["case"]] +
                    progress["payload_bytes"], "Saved length mismatch")
    snapshots = reports["dense"]["identical_output"]["snapshots"]
    require([s[1] for s in snapshots] == list(range(1934, 3375, 120)) and
            all(s[8] == s[9] > 0 for s in snapshots), "Tick or power mismatch")
    first, end = snapshots[0], snapshots[-1]
    feed, made = first[4] + end[11] - end[4], end[12] + end[5] - first[5]
    require((feed, made) == (221184, 211968), "Inventory balance")
    for test in ("long", "flight"):
        cases = [c for schema in ("10", "11") for c in read(test + schema)["cases"]]
        require(len(cases) == 4 and all(c["snapshots"] == cases[0]["snapshots"] and
                c["events"] == cases[0]["events"] for c in cases), "Different workload " + test)
    print(f"{len(names)} timed processes. Dense input {feed}, output {made}.")
    battle = read("assault-fixed")
    for label, group in battle["groups"].items():
        require(len(group["cases"]) == 4 and group["same_endpoints"], "Missing battle endpoints")
        print(label, "max HP delta at equal capacity and entity count",
              max(p["hp"]["max_delta"] for p in group["comparisons"]))
    print("Recalculated recorded values only. Combat varies between runs.")


if __name__ == "__main__":
    main()
