"""Retain every preregistered pair and check the prospective five-pair extension rule."""

from collections import Counter, defaultdict
import math
from pathlib import Path
from statistics import median

from mixed_ledger import require
from phase115 import calibration, describe
from .player import load, record_time, sha, checked, normalized

# The initial protocol and order are frozen before timing. Follow-up plans
# can append balanced repeats of those arms, never revise the original set.
INITIAL = {
    "formal-plan.json": "4f34257494533f6987dde2566c7f2278bb289378053dbbbffb61791127b1b526",
    "experiment.json": "c39303d1e55e08b9c7adef603d753dfc98f1149531d10b2b22f7c188b10bcf0e",
    "formal-samples.json": "7a47aaf1989530bd4dd8a271a09af6002513db49ce93fa5eae469117523b25e6",
    "tested-products.json": "4190cfb7f364608b7d71a4703c4255d8224ec57a1f6ca8e43867e71e94329f45",
    "PROTOCOL.md": "0b94cfacfee97844ae4e48e53a54b8316319d3cf589460845fd151d546f3568d",
}
STABLE = {
    "formal-plan.json": "18bb941d59bd1c26dbe720e886dd3ccc4eda984421b060a95050a5d14071c0cc",
    "experiment.json": "13934563931cfb43001d3200a93e558e4ca22869ca11c0ec9b4ccfa73b2cfd23",
    "formal-samples.json": "acd3a33e14f7863fc9c04f64db9d7ee1bd7e8aa16c280e0fbfecb6d4b4236922",
    "tested-products.json": "422e798c3a1c33fcccba4db148c77d456c3e8004e4514a23c000808b45a4d64b",
    "PROTOCOL.md": "a67609f7714c7986f3d504d9e3c5524df380fe422e6026a86346903265399dea",
    "instrument-plan.json": "f14f58e76464541c8379b4c7a251d7d625ced586f0c05cf68e57a6013c5ceaa9",
    "m2-complete.json": "e8410793239b1099e7a04fb429807f6e7a69f35a4c26fe6c56034176d9434e18",
    "state-complete.json": "2e181278d0a569a659cafcf23caa92bf7497a79cbef97b3f9ffa85531a2171de",
    "split-plan.json": "ffcae3f239d52175cddc577b71371ba600b217c15e8c775c1676d0b8c4e53c07",
    "diagnostic-index.json": "fb44ad23986d32b1ec0d5494fd226df268d4eb471b639d54442650e55bd9bd5a",
    "resume.json": "701e362a4ca675dc137b695e04bab8960d0bb26ba02199dd2798bacb4b811390",
    "m2-resume.json": "bf8c37356c654d61b1c66ff59290a3af8138c104fe786f0dff6b895446ca80a0",
}
SETTLEMENT = {
    "cold-r10-products.json": "9428141d9664791c745dd06f939f2aebf0fc6534c621c5d376b6476f579df6e8",
    "diagnostic-index.json": "ffaf98001767620ce5a076ba2c0406643bf866e85f5b98378339a7145f185780",
    "diagnostic-products.json": "f406d3315b53177085b0c7d9815aac861cb118a58d52f741837cbd76b25b96b1",
    "experiment.json": "13934563931cfb43001d3200a93e558e4ca22869ca11c0ec9b4ccfa73b2cfd23",
    "formal-plan.json": "18bb941d59bd1c26dbe720e886dd3ccc4eda984421b060a95050a5d14071c0cc",
    "formal-samples.json": "acd3a33e14f7863fc9c04f64db9d7ee1bd7e8aa16c280e0fbfecb6d4b4236922",
    "goal-products.json": "86a8ddd385912390b3076a59bf0948e7415223f7956cdd5cb838beac5ddcee1c",
    "instrument-plan.json": "f14f58e76464541c8379b4c7a251d7d625ced586f0c05cf68e57a6013c5ceaa9",
    "m2-resume.json": "bf8c37356c654d61b1c66ff59290a3af8138c104fe786f0dff6b895446ca80a0",
    "noninteractive.json": "3776f295afe5b1c276bb03426e841def7d43499d671f6478e6b40b4c77a2e264",
    "outlet-products.json": "49d420adb604fe57516fb372c96b366d07acb1d1173ae616e2c585edeb98a145",
    "PROTOCOL.md": "db1cc8ba48c55727f766c82888ff430b831e192df972edf1223fe1ae2aa35d05",
    "samples-manifest.json": "19b4e1542b38232eece66d6711cf3c3843b0423531e5a3e85f49d6762c03a7b1",
    "split-plan.json": "ffcae3f239d52175cddc577b71371ba600b217c15e8c775c1676d0b8c4e53c07",
    "split-state-samples.json": "b26039fe914c8fad08f6b5d55dfa1ba6bef89cfb2d0e863bf6624ee625a0320c",
    "state-complete.json": "2e181278d0a569a659cafcf23caa92bf7497a79cbef97b3f9ffa85531a2171de",
    "state-samples.json": "ea8662127b2ef3624859960a75499bf76968153c8398a570db3bec9bea702511",
    "tested-products.json": "617ba92a9e60a2bebe2ff66aef07f236a0bd76e1a4e4f90fda85383e7f5570f2",
}
PRIMARY = "29659-S2-M1"
BASE = "baseline-1.1.4"
CANDIDATE = "candidate-1.1.5-rc3"


def series(row):
    return "-".join(row[k] for k in ("build", "scenario", "mode"))


def check_window_extension(sc):
    for source, amended, bound in (
        ("m2-plan.json", "m2-complete.json", "f35886a53c8f2f31410e8bdd337cf1d30ec0c32df8bc0c49be3fbb6943faac52"),
        ("state-plan.json", "state-complete.json", "0717ba482d6e81f68ec12830dc52e074a73f98f9608f4676e0fbd3bf2fe2ac57"),
    ):
        require(sha(sc / amended) == bound, "changed correctness repeat")
        old = load(sc / source)
        for row in old["runs"]:
            if row["scenario"] != "S2":
                continue
            require(
                row["mode"] == "M2" and row["warmupSeconds"] == 10 and row["windowSeconds"] == 140,
                "only original M2 controls may be extended",
            )
            row.update(warmupSeconds=12, windowSeconds=180)
            if source == "m2-plan.json":
                row["runId"] = row["runId"].replace("-m2-", "-m2full-")
        require(old == load(sc / amended), "substitution in extended M2 controls")


def match_inputs(raw, sc, entries):
    """Bind each measured world to an equal-tick test on both product DLLs."""
    if sc.name not in ("1.1.5-latest", "1.1.5-settlement"):
        check_window_extension(sc)
    formal = load(sc / "formal-samples.json")
    qualified = set()
    for batch, plan, manifest in (
        ("checks", "state-complete.json", "state-samples.json"),
        ("flow", "split-plan.json", "split-state-samples.json"),
    ):
        samples = load(sc / manifest)
        require(
            samples == load(raw / batch / "samples/samples-manifest.json"),
            "state sample manifest drift",
        )
        controls = load(sc / plan)["runs"]
        for arm in controls:
            slot = arm["slot"]
            if slot not in formal:
                continue
            require(arm["mode"] == "M2" and samples[slot] == formal[slot], "unmatched sample identity")
            qualified.add((arm["scenario"], arm["build"], slot, arm["product"]))
    for arm in entries:
        key = (arm["scenario"], arm["build"], arm["slot"], arm["product"])
        require(key in qualified, "missing M2 qualification for " + arm["runId"])


def layout(sc):
    latest = sc.name in ("1.1.5-latest", "1.1.5-settlement")
    initial = SETTLEMENT if sc.name == "1.1.5-settlement" else STABLE if latest else INITIAL
    for name, digest in initial.items():
        require(sha(sc / name) == digest, "changed initial registration " + name)
    experiment = load(sc / "experiment.json")
    files = [sc / "formal-plan.json"]
    path = sc / "experiment.json"
    for n in range(1, 4):
        spec = sc / f"experiment-more{n}.json"
        plan = sc / f"formal-plan-more{n}.json"
        if not spec.exists() and not plan.exists():
            continue
        require(len(files) == n and spec.is_file() and plan.is_file(), "missing extension documents")
        later = load(spec)
        prefix = len(experiment["pairs"])
        require(
            len(later["pairs"]) > prefix and dict(later, pairs=later["pairs"][:prefix]) == experiment,
            "registration rewritten by extension",
        )
        require(
            len(load(plan)["runs"]) == 2 * (len(later["pairs"]) - prefix), "extension length mismatch"
        )
        files.append(plan)
        path, experiment = spec, later
    entries = [r for plan in files for r in load(plan)["runs"]]
    require(
        [x["runId"] for x in entries] == [rid for pair in experiment["pairs"] for rid in pair["order"]],
        "plan order differs from registered experiment",
    )
    check_orders(experiment["pairs"], entries, latest=latest)
    return path, files, entries


def check_orders(pairs, entries, *, latest=False):
    count = 23 if latest else 35
    candidate = "candidate-1.1.5-latest" if latest else CANDIDATE
    require(len(pairs) >= count, "missing initial pair")
    prior = {}
    templates = {}
    counts = Counter()
    by_id = {x["runId"]: x for x in entries}
    require(len(entries) == len(by_id) == 2 * len(pairs), "duplicate formal entry")
    for i, p in enumerate(pairs, 1):
        key = series(p)
        counts[key] += 1
        n = counts[key]
        expected = [p["base"], p["candidate"]]
        require(
            p["pairId"] == i and p["order"] == (expected if n % 2 else expected[::-1]),
            "unbalanced execution order",
        )
        require(len(set(expected)) == 2, "one run used as both products")
        require(
            (p["kind"] == "primary") == (key == PRIMARY) and p["window"] == "measure",
            "primary group changed",
        )
        for rid, product in zip(expected, (BASE, candidate)):
            item = by_id[rid]
            require(item["product"] == product and series(item) == key, "wrong product or group")
            template = {k: v for k, v in item.items() if k not in ("runId", "product", "saveSlot")}
            require(templates.setdefault(key, template) == template, "arm configuration changed")
            require(i <= count or key in prior, "extension introduces new group")
        if i == count:
            prior = counts.copy()
    require(
        len(counts) == (7 if latest else 11) and all(counts[k] in (prior[k], 5) for k in counts), "incomplete extension"
    )


def spread(a):
    require(a and min(a) > 0, "invalid reference sample")
    return 100 * (max(a) - min(a)) / median(a)


def growth(a, b):
    require(len(a) == len(b) and a, "unpaired values")
    values = [100 * (y - x) / x if x else None for x, y in zip(a, b)]
    return dict(
        baseline=median(a),
        candidate=median(b),
        changePct=median(values) if None not in values else None,
        differences=[y - x for x, y in zip(a, b)],
        pairs=values,
    )


def review_thresholds(pair_results):
    by = defaultdict(list)
    for pair in pair_results:
        by[series(pair)].append(pair)
    reasons = defaultdict(list)
    groups = {}
    for key, pairs in by.items():
        require(3 <= len(pairs) <= 5, "wrong pair count")
        group = {}
        fields = [
            "tps",
            "fps",
            "frame_p95_ms",
            "frame_p99_ms",
            "load_seconds",
            "peak_working_set_bytes",
            "peak_private_bytes",
            "gc0",
            "gc1",
            "gc2",
            "frac_over_33",
            "frac_over_50",
            "frac_over_100",
        ]
        if pairs[0]["scenario"] in ("S1", "S2", "S3") and pairs[0]["mode"] == "M0":
            fields.append("save_seconds")
        for name in fields:
            a = [p["baseMadeMetrics"][name] for p in pairs]
            b = [p["candidateMetrics"][name] for p in pairs]
            require(all(math.isfinite(x) and x >= 0 for x in a + b), "bad metric " + name)
            if name.startswith("frac_"):
                require(max(a + b) <= 1, "bad frame fraction")
                delta = [(y - x) * 100 for x, y in zip(a, b)]
                group[name] = dict(
                    baseline=median(a),
                    candidate=median(b),
                    changePoints=median(delta),
                    pairsPoints=delta,
                )
                continue
            if name.startswith("gc"):
                group[name] = dict(baseline=a, candidate=b, absolute=[y - x for x, y in zip(a, b)])
                continue
            require(min(a + b) > 0, "non-positive metric " + name)
            metric = growth(a, b)
            deltas = metric["pairs"]
            metric.update(
                minimum=min(deltas),
                maximum=max(deltas),
                increases=sum(x > 0 for x in deltas),
                decreases=sum(x < 0 for x in deltas),
                baseSpreadPct=spread(a),
                candidateSpreadPct=spread(b),
            )
            if name == "tps" and key == PRIMARY:
                if min(deltas) <= 0:
                    reasons[key].append("mixed direction")
                if median(deltas) < 6:
                    reasons[key].append("under 6%")
                if median(deltas) <= max(spread(a), spread(b)):
                    reasons[key].append("repeat spread")
            if name != "fps":
                lower = name == "tps"
                limit = 3 if lower else 5
                penalty = [-v if lower else v for v in deltas]
                metric["flagged"] = [p["pairId"] for p, v in zip(pairs, penalty) if v > limit]
                metric["withinLimit"] = median(penalty) <= limit
                if (median(penalty) >= (2.4 if lower else 4.0) or len(metric["flagged"]) >= 2
                        or (name == "save_seconds" and metric["flagged"])):
                    reasons[key].append(name)
            group[name] = metric
        groups[key] = dict(n=len(pairs), metrics=group)
    return dict(
        groups=groups, reasons=dict(reasons), extend=sorted(k for k in reasons if len(by[k]) < 5)
    )


def check_first_round(ordered):
    """An extension must reproduce the complete initial results on replay."""
    evidence = Path(__file__).resolve().parents[4] / "docs/release/evidence/1.1.5-rc3/first-round.json"
    original = load(evidence) if evidence.is_file() else {}
    require(len(ordered) >= 35 and normalized(ordered[:35]) == original.get("pairSha256"),
            "results differ from the original 35 pairs")
    check = review_thresholds(ordered[:35])
    saves = {k: v["metrics"]["save_seconds"] for k, v in check["groups"].items()
             if "save_seconds" in v["metrics"]}
    require(original["mandatory"] == check["extend"] and original["reasons"] == check["reasons"]
            and original["saveGroups"] == saves, "incorrect initial review or save figures")
    return check


def confirm(summary, entries):
    require(
        summary["pass"] and summary["planCoverage"]["complete"] and not summary["excludedRunIds"],
        "formal matrix did not pass",
    )
    ids = [r["runId"] for r in sorted(summary["processes"], key=lambda p: record_time(p["startedUtc"]))]
    require([e["runId"] for e in entries] == ids, "not measured in registered order")
    ordered = sorted(summary["pairs"], key=lambda p: p["pairId"])
    original = check_first_round(ordered)
    current = review_thresholds(ordered)
    require(not current["extend"], "supplemental pairs required")
    require(set(original["extend"]) <= {series(p) for p in ordered[35:]}, "missing planned replication")
    primary = current["groups"][PRIMARY]
    tps = primary["metrics"]["tps"]
    require(
        tps["changePct"] >= 5
        and tps["increases"] * 3 >= primary["n"] * 2
        and tps["changePct"] > max(tps["baseSpreadPct"], tps["candidateSpreadPct"]),
        "unstable primary effect",
    )
    require(
        math.isclose(tps["changePct"], summary["primary"]["medianImprovementPct"]),
        "wrong primary value",
    )
    for group in current["groups"].values():
        require(
            all(a.get("withinLimit", True) for a in group["metrics"].values()), "sustained regression"
        )
    return dict(
        initialReasons=original["reasons"],
        final=current["groups"],
        calibration=calibration(summary["processes"]),
    )


def details(formal, summary):
    data = {}
    for r in summary["processes"]:
        folder = checked(formal, r["relPath"])
        d = describe(folder)
        m = r["metrics"]
        require(
            d["ticks"] == m["ticks"]
            and d["frames"] == m["frames"]
            and math.isclose(d["seconds"], m["seconds"], rel_tol=1e-6),
            "inconsistent raw time",
        )
        data[r["runId"]] = d
    return data
