"""Check matched diagnostic pairs, displays, generated worlds and archival cold loads."""

from collections import defaultdict
from statistics import median

from mixed_ledger import require
from .state import at_checkpoints, state_pair
from . import diagnostics as diag
from . import player as core
from .player import normalized, checked, load, sha


def freeze_states(root, sc):
    out = {}
    for label, name in [("checks", "state-complete.json"), ("flow", "split-plan.json")]:
        plan = load(sc / name)
        require(sha(root / label / "checks.json") == sha(sc / name), "state plan not original")
        expected = (12, 6) if sc.name in ("1.1.5-latest", "1.1.5-settlement") else (20, 8)
        require(len(plan["runs"]) == expected[label == "flow"], "missing state controls")
        pairs = defaultdict(list)
        active = plan["runs"]
        for p in active:
            d = checked(root / label, f"{p['build']}/{p['scenario']}/{p['runId']}")
            require(core.plan_row(d) == p, "raw state plan changed " + d.name)
            pairs[p["build"], p["scenario"], p["slot"]].append(d)
        out[label] = [state_pair(*pair) for pair in pairs.values()]
    return out


def check_branch_pair(first, second):
    raw = []
    previous = None
    for p in (first, second):
        launch = load(p / "launch.json")
        joint = tuple(
            launch[k]
            for k in ("sampleMainSha256", "sampleSidecarSha256", "probeSha256", "fixtureSpecSha256")
        )
        require(previous in (None, joint), "fault arms used different files")
        previous = joint
        report = load(p / "run-probe-report.json")
        require(report["status"] == "PASS", "branch failed")
        raw.append(report["measurements"])
        for audit in ("fixtureAudit", "featureAuditEnd"):
            state = raw[-1][audit]
            flags = {r["feature"]: r["stateKey"] for r in state["rows"]}
            require(
                not state["error"]
                and not state["residualBlocked"]
                and not state["foreignOwners"]
                and sorted(state["productFeatureOwners"]) == sorted(
                    "net.titanworlds.plugin.feature." + key.lower()
                    for key in core.installed_features(launch["productId"])
                )
                and flags["SingleInputSmelt"] == "active",
                "missing smelting or a foreign patch in a fault arm",
            )
    require(
        raw[0]["fixtureCopper"] == raw[1]["fixtureCopper"],
        "different per-machine status in fault trial",
    )
    require(raw[0]["fixtureChanges"] == raw[1]["fixtureChanges"], "inconsistent intervention")
    require(raw[0]["fixtureBoundary"] == raw[1]["fixtureBoundary"], "unequal timing")
    pre = []
    for detail in (False, True):
        a = at_checkpoints(first, detail)
        b = at_checkpoints(second, detail)
        require(a == b, "plant or machine difference in fault pair " + first.name)
        prefix = [r for r in a if int(r["tick"]) <= raw[0]["fixtureBoundary"]["start"]]
        require(prefix and len({r["tick"] for r in prefix}) == 3, "incomplete pre-fault state")
        pre.append(normalized(prefix))
    result = diag.fault(first, raw[0])
    other = diag.fault(second, raw[1])
    require(result == other, "material difference " + first.name)
    result.update(
        ids=[first.name, second.name],
        deviceRows=len(a),
        deviceHash=normalized(a),
        preState=pre,
        main=previous[0],
        sidecar=previous[1],
    )
    if "goalClock" in raw[0]:
        spans = [diag.goal_spans(d, m) for d, m in zip((first, second), raw)]
        require(
            spans[0]["firstFinished"] == spans[1]["firstFinished"] == result["inactiveTick"],
            "task transition mismatch",
        )
        result["clocks"] = spans
    return result


def historical_inputs(sc):
    before = load(sc / "diagnostic-plan-index.json")
    inputs = [x for x in before["groups"] if x["root"] != "fault1"]
    inputs += load(sc / "faults-split.json")["groups"]
    inputs += [load(sc / n) for n in ["goal-index.json", "outlet-index.json", "moreviews-index.json"]]
    return inputs


def latest_inputs(root, sc):
    inputs = []
    index = load(sc / "diagnostic-index.json")
    for rel, plan in index.items():
        name, filename = rel.split("/")
        if name in ("clean1", "clean2", "cli", "period", "worlds1"):
            continue
        rows = []
        if name == "diag1":
            filename = "automatic.json"
        for entry in plan["rows"]:
            if name == "diag1" and "-tour-" in entry["runId"]:
                continue
            row = dict(entry)
            ini = checked(root, row["fixtureFile"])
            require(sha(ini) == row["fixtureSha256"], "changed diagnostic input " + row["runId"])
            row.update(size=[row["width"], row["height"]], workers=row["requestedWorkers"],
                       specSha256=sha(ini), directive=ini.read_text(encoding="utf-8-sig").strip())
            rows.append(row)
        inputs.append(dict(root=name, plan=filename, runs=rows, rawSha256=load(sc / "noninteractive.json")["autoPlan"] if name == "diag1" else plan["sha256"]))
    return inputs


def check_diagnostics(root, sc, ev):
    latest = sc.name in ("1.1.5-latest", "1.1.5-settlement")
    inputs = latest_inputs(root, sc) if latest else historical_inputs(sc)
    out = dict(faults=[], threads=[], graphics=[], power=[], archives=[])
    branches = defaultdict(list)
    for g in inputs:
        name = g.get("root") or ("backlog" if "interruptionTicks" in g else "goals")
        plan = g.get("plan") or ("outlet.json" if name == "backlog" else "goal.json")
        base = checked(root, name)
        binding = {"goals": "goal", "backlog": "outlet"}.get(name, "diagnostic")
        require(
            sha(base / "products.json") == sha(sc / (binding + "-products.json"))
            and sha(base / "probe-builds.json") == sha(ev / (binding + "-builds.json")),
            "unregistered diagnostic instrument",
        )
        require(sha(base / plan) == g.get("rawSha256", g.get("planSha256")), "diagnostic plan mismatch")
        plan_rows = load(base / plan)["runs"]
        require(
            [r["runId"] for r in plan_rows] == [r["runId"] for r in g["runs"]], "wrong diagnosis order"
        )
        for spec, registered in zip(g["runs"], plan_rows):
            folder = checked(base, f"{spec['build']}/{spec['scenario']}/{spec['runId']}")
            require(
                registered == core.plan_row(folder)
                and all(
                    registered[k] == spec[k] for k in ("runId", "scenario", "build", "slot", "product")
                ),
                "diagnostic substitution",
            )
            fp = folder / "fixture-spec.ini"
            require(
                sha(fp) == spec.get("specSha256", spec.get("fixtureSpecSha256"))
                and fp.read_text(encoding="utf-8-sig").strip() == spec["directive"],
                "diagnostic spec mismatch",
            )
            report = load(folder / "run-probe-report.json")
            require(report["status"] == "PASS", "expected diagnostic failed")
            m = report["measurements"]
            case = spec["directive"].split("=")[1].split("|")[0]
            detail = dict(runId=folder.name, build=spec["build"], product=spec["product"])
            if case in ("control", "shortage", "blocked", "blackout", "proliferated"):
                branches[name, spec["build"], case].append(folder)
            elif case == "workers":
                out["threads"].append({**detail, **diag.workers(folder, m)})
            elif case in ("views", "travel"):
                info = {**detail, **diag.views(m), **diag.task_distributions(folder)}
                require((case == "travel") == ("travel" in info), "missing travel")
                info["runSettings"] = graphics_settings(folder, spec, info["views"])
                gpu = base / "logs" / ("gpu-" + folder.name + ".csv")
                if gpu.exists():
                    info["external"] = diag.graphics_samples(gpu, load(folder / "launch.json")["pid"])
                    info["gpuLogSha256"] = sha(gpu)
                out["graphics"].append(info)
            elif case in ("power-call", "power-consumer"):
                record = m["conflictReports"]
                end = m["featureAuditEnd"]
                states = {s["feature"]: s["stateKey"] for s in end["rows"]}
                require(
                    record["end"] - record["start"] >= 180
                    and len(end["productFeatureOwners"]) == (7 if latest else 6)
                    and {k for k, v in states.items() if v == "native"} == {"SingleInputSmelt"},
                    "incorrect conflict scope or duration",
                )
                require(
                    record["target"] == ("SetPCState" if case == "power-call" else "SetRequiredEnergy"),
                    "wrong target",
                )
                for lang in ("zh", "en"):
                    require(
                        "unverified-plugin" in record[lang]
                        and "local.perf115." not in record[lang]
                        and "- SingleInputSmelt | state=native | reason=plugin-conflict"
                        in record[lang],
                        "unsafe conflict report",
                    )
                out["power"].append(
                    {
                        **detail,
                        "target": record["target"],
                        "reports": normalized(record),
                        "states": states,
                        "ticks": record["end"] - record["start"],
                    }
                )
            elif case in ("archive", "single", "central"):
                out["archives"].append({**detail, **core.archive(folder, report)})
            else:
                raise ValueError("unrecognized diagnostic")
    for (root_name, b, case), folders in sorted(branches.items()):
        require(len(folders) == 2, "fault pair missing")
        a, both = sorted(folders, key=lambda d: load(d / "launch.json")["productVersion"])
        require(
            load(a / "launch.json")["productVersion"] == "1.1.4"
            and load(both / "launch.json")["productVersion"] == "1.1.5",
            "product pair missing",
        )
        result = check_branch_pair(a, both)
        require(
            result["mode"] == case and result["extended"] == (root_name == "backlog"),
            "mislabeled test arm",
        )
        if root_name == "goals":
            require(result["nativeGoalState"] and len(result["clocks"]) == 2, "no native goal record")
        if not result["qualified"]:
            require(
                root_name == "fault2" and case in ("blocked", "proliferated"),
                "failed final fault qualification",
            )
        out["faults"].append(dict(group=root_name, build=b, **result))
    for build in (("29659",) if latest else ("29659", "29151")):
        for label, cases in (
            ("goals", {"control", "proliferated"}),
            ("backlog", {"blocked", "control"}),
            ("fault2", {"control", "blocked", "shortage", "blackout", "proliferated"}),
        ):
            rows = [x for x in out["faults"] if x["build"] == build and x["group"] == label]
            require(
                {x["mode"] for x in rows} == cases and len(rows) == len(cases), "missing paired control"
            )
            for field in ("main", "sidecar", "preState", "start", "restore", "finish", "initial"):
                require(
                    all(r[field] == rows[0][field] for r in rows),
                    "unmatched pre-fault controls " + field,
                )
    require(
        tuple(len(out[k]) for k in ("faults", "threads", "power", "archives", "graphics"))
        == ((9, 2, 2, 5, 0) if latest else (18, 4, 4, 9, 45)),
        "diagnostic scope",
    )
    out["viewPairs"] = [] if latest else view_pairs(out["graphics"])
    return out


def graphics_settings(folder, spec, views):
    run = core.plan_row(folder)
    ident = load(folder / "identity.json")
    require(
        run["runId"] == ident["runId"] == spec["runId"]
        and run["product"] == spec["product"]
        and run["build"] == spec["build"]
        and run["scenario"] == spec["scenario"]
        and run["slot"] == spec["slot"],
        "wrong diagnostic",
    )
    width, height = spec["size"]
    require(
        [run["width"], run["height"]] == [ident["screenWidth"], ident["screenHeight"]] == spec["size"]
        and all(v["screenWidth"] == width and v["screenHeight"] == height for v in views),
        "view resolution mismatch",
    )
    require(
        run["requestedWorkers"] == spec["workers"] == ident["actualWorkers"] == 15,
        "unexpected view workers",
    )
    return dict(
        width=width,
        height=height,
        workers=ident["actualWorkers"],
        vsync=ident["vsync"],
        targetFrameRate=ident["targetFrameRate"],
        fullScreen=ident["fullScreen"],
        requestedDisplayMode=run["displayMode"],
        slot=run["slot"],
        scene=run["scenario"],
    )


def view_pairs(records):
    """Keep the first near/far/map observation, then append each preregistered pair."""
    cases = defaultdict(list)
    by_id = {r["runId"]: r for r in records}
    require(len(by_id) == len(records), "duplicate diagnostic")
    for scene in ("s0", "s1"):
        for h in (1080, 2160):
            label = f"{scene}-{h}"
            for n in ["", 2, 3, 4, 5]:
                base = f"rcc-worlds1-view{n}-{label}-"
                left, right = by_id[base + "b"], by_id[base + "c"]
                require(
                    left["product"] == "baseline-1.1.4" and right["product"] == "candidate-1.1.5-rc3",
                    "wrong display product pair",
                )
                require(
                    left["runSettings"] == right["runSettings"]
                    and left["runSettings"]["scene"].lower() == scene
                    and left["runSettings"]["height"] == h,
                    "display settings differ",
                )
                cases[label].append((left, right))
    out = {}
    for label, pairs in cases.items():
        out[label] = {}
        for i, view in enumerate(("near", "far", "afterMap")):
            rows = {}
            for field in ("fps", "tps", "p50Ms", "p95Ms", "p99Ms"):

                def value(rec):
                    v = rec["views"][i]
                    if field == "fps":
                        return v["frames"] / v["seconds"]
                    if field == "tps":
                        return v["ticks"] / v["seconds"]
                    return v[field]

                orig = [value(a) for a, b in pairs]
                final = [value(b) for a, b in pairs]
                require(min(orig + final) > 0, "invalid interval")
                delta = [(b / a - 1) * 100 for a, b in zip(orig, final)]
                rows[field] = dict(
                    baseline=median(orig),
                    candidate=median(final),
                    changePct=median(delta),
                    minimum=min(delta),
                    maximum=max(delta),
                    pairs=delta,
                    increases=sum(x > 0 for x in delta),
                    decreases=sum(x < 0 for x in delta),
                    adverse5=sum((x if field.endswith("Ms") else -x) >= 5 for x in delta),
                )
            out[label][view] = rows
    return out


def archive_loads(root, *, latest=False):
    results = {}
    cases = [("archive1", "upgrade", 5)] if latest else [("worlds1", "create-worlds", 4), ("archive1", "upgrade", 5)]
    for name, original, count in cases:
        base = root / name
        initial = load(base / (original + ".json"))["runs"]
        cold = load(base / "cold.json")["runs"]
        require(len(cold) == len(initial) == count, "missing legacy load pair")
        origins = {e["runId"]: e for e in initial}
        require(set(origins) == {e["slotSourceRun"] for e in cold}, "missing legacy source")
        for end in cold:
            start = origins[end["slotSourceRun"]]
            require(
                start["runId"] + "-cold" == end["runId"]
                and start["product"] == end["product"] == ("candidate-1.1.5-latest" if latest else "candidate-1.1.5-rc3")
                and start["build"] == end["build"]
                and start["scenario"] == end["slotSourceScenario"]
                and start["saveSlot"] == end["slot"]
                and end["scenario"] == "Archive",
                "wrong legacy chain",
            )
            readings = []
            for e in (start, end):
                d = checked(base, f"{e['build']}/{e['scenario']}/{e['runId']}")
                require(core.plan_row(d) == e, "archive plan changed")
                report = load(d / "run-probe-report.json")
                require(report["status"] == "PASS", "archive load failed")
                readings.append(core.archive(d, report))
            a, b = readings
            require(
                a["geometry"] == b["geometry"]
                and a["bodies"] == b["bodies"]
                and a["stars"] == b["stars"]
                and a["out"]["contract"] == b["in"]["archiveContract"]
                and a["out"]["a"] == b["in"]["archiveHash"]
                and a["out"]["b"] == b["in"]["archiveSideHash"],
                "cold legacy metadata mismatch",
            )
            results[start["runId"]] = dict(
                source=start["runId"], cold=end["runId"], build=end["build"], **b
            )
    require(len(results) == (5 if latest else 9), "duplicate cold load")
    return results
