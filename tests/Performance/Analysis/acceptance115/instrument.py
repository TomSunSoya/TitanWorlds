"""Measure observer effects without adding diagnostic arms to the performance verdict."""

from collections import defaultdict
import math
from statistics import median

from mixed_ledger import require
import perf115_full_compare as full_compare
from phase115 import describe
from . import player, timing


def check_plan(formal, controls, *, latest=False):
    rows = [
        r
        for r in formal
        if r["mode"] == "M0"
        and (r["build"] != "29659" or r["scenario"] not in ("S2", "S3"))
    ]
    require(len(controls) == len(rows) == (18 if latest else 42), "wrong number of instrument controls")
    for m0, m1 in zip(rows, controls):
        name = m0["runId"].replace("rcb", "dia", 1).replace("rcc", "dic", 1).replace("stb", "sti", 1).replace("-m0-", "-m1-")
        require(m1 == dict(m0, mode="M1", runId=name), "instrument control mismatch")
    return rows


def plan(sc):
    path = sc / "instrument-plan.json"
    if sc.name in ("1.1.5-latest", "1.1.5-settlement"):
        require(player.sha(path) == (timing.SETTLEMENT if sc.name == "1.1.5-settlement" else timing.STABLE)[path.name], "changed stable control plan")
        controls = player.load(path)["runs"]
        check_plan(player.load(sc / "formal-plan.json")["runs"], controls, latest=True)
        return controls
    require(
        player.sha(path) == "1faf0f83b030a5aa16aa96959a3d879d990c298f8068f14b06de67e35b97d7ff"
        and player.sha(sc / "INSTRUMENT.md")
        == "895d140496fae24b083790fca7ec40efd91b3be5c8bfed418d00a02debf1464d",
        "changed instrument registration",
    )
    controls = player.load(path)["runs"]
    check_plan(player.load(sc / "formal-plan.json")["runs"], controls)
    return controls


def historical_plan(sc):
    path = sc / "instrument-plan.json"
    require(
        player.sha(path) == "58fa13dd953d08c0b838cb17006fad2be7a3f4ed993c89471122fdffb8760060"
        and player.sha(sc / "INSTRUMENT.md")
        == "895d140496fae24b083790fca7ec40efd91b3be5c8bfed418d00a02debf1464d",
        "changed instrument registration",
    )
    controls = player.load(path)["runs"]
    check_plan(player.load(sc / "formal-plan.json")["runs"], controls)
    return controls


def replacements(controls, extra):
    expected = [
        dict(r, runId=r["runId"] + "-repeat", saveSlot=r["saveSlot"] + "r")
        for r in controls if r["runId"] in player.REPEAT_CONTROLS
    ]
    require(len(expected) == 4 and expected == extra, "missing or changed repeat control")
    mapping = {r["runId"].removesuffix("-repeat"): r for r in extra}
    return [mapping.get(r["runId"], r) for r in controls]


def repeats(sc):
    path = sc / "instrument-repeat.json"
    require(
        player.sha(path) == "b1dda60756eb0bdda19bdd972acb6f6c267a5915d08f881fb3985dd54a2e863b"
        and player.sha(sc / "INSTRUMENT-REPEAT.md")
        == "a62ca7260e854d187e65aa54c193c9c9fbeac152a3c9383aef74023ae088f385",
        "changed control repeat registration",
    )
    return player.load(path)["runs"]


def settings(folder):
    ident = player.load(folder / "identity.json")
    require(
        ident["actualWorkers"] == ident["requestedWorkers"] == 15
        and ident["screenWidth"] == 3840
        and ident["screenHeight"] == 2160
        and ident["fullScreen"] is True
        and ident["probeAssemblySha256"] == player.R9,
        "incorrect timing environment " + folder.name,
    )
    return dict(
        options=player.sha(folder / "options-used.xml"),
        **{
            k: ident[k]
            for k in (
                "cpu", "gpu", "logicalCores", "screenWidth", "screenHeight", "fullScreen",
                "actualWorkers", "vsync", "fixedDeltaTime", "maximumDeltaTime", "timeScale",
                "targetFrameRate", "unityVersion", "gameVersion", "harmonyVersion",
            )
        },
    )


def collect(raw, sc):
    controls = plan(sc)
    base = raw / "calibration"
    timing.match_inputs(raw, sc, controls)
    require(
        player.sha(base / "samples/samples-manifest.json") == player.sha(sc / "formal-samples.json"),
        "instrument sample mismatch",
    )
    ids = [c["runId"] for c in controls]
    launches = [player.load(p) for p in base.glob("*/*/*/launch.json")]
    actual = sorted(launches, key=lambda r: player.record_time(r["startedUtc"]))
    require([r["planRunId"] for r in actual] == ids, "instrument run order")
    for launch in actual:
        require(launch["planSha256"] == player.sha(sc / "instrument-plan.json"), "control plan file mismatch")
    out = {}
    for c in controls:
        rid = c["runId"]
        folder = player.checked(base, f"{c['build']}/{c['scenario']}/{rid}")
        require(player.plan_row(folder) == c, "unregistered instrument control " + rid)
        report = player.load(folder / "run-probe-report.json")
        errors = []
        metrics = full_compare._process_summary(str(folder), report, "measure", errors)
        require(not errors, "invalid instrument series " + str(errors[:2]))
        detail = describe(folder)
        require(
            metrics["ticks"] == detail["ticks"]
            and metrics["frames"] == detail["frames"]
            and math.isclose(metrics["seconds"], detail["seconds"], rel_tol=1e-6),
            "invalid instrument window",
        )
        out[rid] = dict(settings=settings(folder), metrics=metrics, detail=detail)
    return out


def compare(first, second):
    require(len(first) == len(second) == 3, "incomplete M0/M1 control")
    out = {}
    for field in ("tps", "frame_p95_ms", "frame_p99_ms"):
        a, b = ([row[field] for row in rows] for rows in (first, second))
        require(all(math.isfinite(x) and x > 0 for x in a + b), "invalid control measurement")
        out[field] = dict(m0=a, m1=b, changePct=100 * (median(b) - median(a)) / median(a))
    out["investigate"] = abs(out["tps"]["changePct"]) > 3 or out["frame_p95_ms"]["changePct"] > 5
    return out


def evaluate(raw, sc, summary, controls):
    by_id = {r["runId"]: r for r in summary["processes"]}
    group = defaultdict(list)
    samples = player.load(sc / "formal-plan.json")["runs"]
    m1 = plan(sc)
    require(set(controls) == {r["runId"] for r in m1}, "ineligible instrument control")
    for a, b in zip(check_plan(samples, m1, latest=sc.name in ("1.1.5-latest", "1.1.5-settlement")), m1):
        baseline = by_id[a["runId"]]
        test = controls[b["runId"]]
        require(
            settings(player.checked(raw / "formal", baseline["relPath"])) == test["settings"],
            "different settings across instrument modes",
        )
        key = "-".join(a[k] for k in ("build", "scenario", "product"))
        group[key].append((baseline["metrics"], test["metrics"]))
    require(len(group) == (6 if sc.name in ("1.1.5-latest", "1.1.5-settlement") else 14), "missing instrument comparison")
    return {key: compare(*zip(*rows)) for key, rows in group.items()}
