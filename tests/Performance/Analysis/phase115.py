"""Secondary equal-tick and phase breakdowns for the preregistered 1.1.5 test.

The primary metric always uses the full time window, including all events.
"""

from collections import Counter, defaultdict
import math
from pathlib import Path
import re
from statistics import median

from mixed_ledger import read_rows, require
from perf115_validation_v2 import load_json


PHASES = (
    ("active", 10720, 11520),
    ("draining", 11520, 12000),
    ("starved", 12000, 12800),
    ("resume", 12800, 12960),
    ("resumed", 12960, 13920),
)
METRICS = ("wall_ms", "w_FactoryFacility", "w_FactoryPowerSystem", "m_Scenario")


def stats(values):
    values = sorted(values)
    if not values:
        return dict(count=0)
    require(all(math.isfinite(v) and v >= 0 for v in values), "invalid time")
    n = len(values)
    return dict(
        count=n,
        mean=sum(values) / n,
        p50=median(values),
        p95=values[math.ceil(n * 0.95) - 1],
        p99=values[math.ceil(n * 0.99) - 1],
        maximum=values[-1],
        above33=sum(t > 1000 / 30 for t in values) / n,
        above50=sum(t > 50 for t in values) / n,
        above100=sum(t > 100 for t in values) / n,
    )


def timeline(rows, start, end):
    """Return frame owners and apportioned durations indexed by exact game tick."""
    require(end > start, "no measured ticks")
    next_tick = start + 1
    frames = []
    times = defaultdict(float)
    for i, r in enumerate(rows):
        n, dt = int(r["ticks_in_frame"]), float(r["interval_ms"])
        require(int(r["frame_index"]) == i and n >= 0 and math.isfinite(dt) and dt > 0, "invalid frame")
        owner = min(next_tick, end)
        frames.append((i, owner, next_tick + n - 1 if n else owner, n, dt, r["event"]))
        if n == 0:
            # Consecutive zero-tick frames stay distinct. A trailing one is
            # assigned to the last real tick and never lost.
            times[owner] += dt
        else:
            for t in range(next_tick, next_tick + n):
                times[t] += dt / n
        next_tick += n
    require(next_tick == end + 1 and len(times) == end - start, "frame coverage")
    require(
        math.isclose(sum(times.values()), sum(f[4] for f in frames), abs_tol=1e-5), "lost frame time"
    )
    return frames, times


def _tick_stats(rows):
    return {k: stats(float(r[k]) for r in rows) for k in METRICS}


def describe(folder):
    folder = Path(folder)
    rep = load_json(folder / "run-probe-report.json")
    require(rep["status"] == "PASS" and len(rep["windows"]) == 1, "incomplete performance run")
    win = rep["windows"][0]
    start, end = win["startTick"], win["endTick"]
    require(win["name"] == "measure", "unexpected measured window")
    frames, times = timeline(read_rows(folder / "measure.frames.csv"), start, end)
    feeds = {f[0] for f in frames if "feed" in f[-1].split(";")}
    adjacent = {i + k for i in feeds for k in (-1, 1) if 0 <= i + k < len(frames)} - feeds
    scanned = {f[0] for f in frames if "check" in f[-1].split(";")}
    other = set(range(len(frames))) - feeds - adjacent - scanned
    result = dict(
        start=start,
        end=end,
        frames=len(frames),
        ticks=end - start,
        seconds=sum(times.values()) / 1000,
        ticksPerFrame=dict(Counter(f[3] for f in frames)),
        timingMs=stats(f[4] for f in frames),
        feedFrames=stats(frames[i][4] for i in feeds),
        adjacentFrames=stats(frames[i][4] for i in adjacent),
        scanFrames=stats(frames[i][4] for i in scanned),
        sensitivityOnly=stats(frames[i][4] for i in other),
        gc=[win["gc0"], win["gc1"], win["gc2"]],
    )
    info = rep["measurements"]
    result["load"] = {
        k: v
        for k, v in info["load"].items()
        if k.endswith("Seconds")
        or k in ("managedBytes", "gc0", "gc1", "gc2", "framesToReady", "seconds")
    }
    if "save" in info:
        result["save"] = {
            k: info["save"][k]
            for k in ("seconds", "mainBytes", "entities", "tick", "mainSha256", "sidecarSha256")
        }
    result["syncStageMs"] = list(
        map(
            float,
            re.findall(
                r"step 8 complete : create rendering batch and sync buffers, time cost: ([\d.]+) ms",
                (folder / "Player.log").read_text(encoding="utf-8-sig", errors="replace"),
            ),
        )
    )
    require(
        math.isclose(win["tps"], result["ticks"] / result["seconds"], rel_tol=1e-6), "bad throughput"
    )
    require(math.isclose(win["fps"], len(frames) / result["seconds"], rel_tol=1e-6), "bad fps")
    ticks = {}
    if rep["mode"] == "M1":
        tick_rows = read_rows(folder / "measure.ticks.csv")
        require(
            [int(r["tick"]) for r in tick_rows] == list(range(start + 1, end + 1)), "tick trace gap"
        )
        ticks = {int(r["tick"]): r for r in tick_rows}
        result["nativeMs"] = _tick_stats(tick_rows)
        result["phase2Ms"] = _tick_stats([r for t, r in ticks.items() if t % 30 == 2])
        result["otherTickMs"] = _tick_stats([r for t, r in ticks.items() if t % 30 != 2])
        result["facilityOver25PerThousand"] = (
            1000 * sum(float(r["w_FactoryFacility"]) > 25 for r in tick_rows) / len(ticks)
        )
        result["worstFacilityTicks"] = [
            dict(tick=int(r["tick"]), event=r["event"], **{k: float(r[k]) for k in METRICS})
            for r in sorted(tick_rows, key=lambda r: float(r["w_FactoryFacility"]), reverse=True)[:5]
        ]
    if rep["scenario"] == "S2":
        require(start < 10720 and end >= 13919, "incomplete matched S2 interval")
        aligned = sum(times[t] for t in range(10720, 13920))
        result.update(equalWallMs=aligned, equalTps=3200000 / aligned, phases={})
        if ticks:
            result["tick10800Ms"] = {k: float(ticks[10800][k]) for k in METRICS}
        feed = rep["feedSummary"]["records"]
        common = [r for r in feed if r["phase"] != "prime" and 10720 <= r["tick"] < 13920]
        require(
            [r["tick"] for r in common] == sorted(list(range(10720, 13920, 160)) + [12830]),
            "missing treatment",
        )
        result["feed"] = [
            {k: r[k] for k in ("tick", "provided", "active", "supplyMode", "clearEnabled")}
            for r in common
        ]
        for phase, lo, hi in PHASES:
            duration = sum(times[t] for t in range(lo, hi))
            unique = [f for f in frames if lo <= f[1] < hi]
            inside = [f for f in unique if f[2] < hi and (f[3] == 0 or f[1] + f[3] - 1 == f[2])]
            part = dict(
                seconds=duration / 1000,
                tps=(hi - lo) * 1000 / duration,
                ownedFrames=stats(f[4] for f in unique),
                wholeFrames=stats(f[4] for f in inside),
                zeroTickFrames=sum(f[3] == 0 for f in unique),
            )
            if ticks:
                part["nativeMs"] = _tick_stats([ticks[t] for t in range(lo, hi)])
            result["phases"][phase] = part
        require(
            sum(a["ownedFrames"]["count"] for a in result["phases"].values())
            == sum(10720 <= f[1] < 13920 for f in frames),
            "double counted frames",
        )
        require(
            math.isclose(sum(a["seconds"] for a in result["phases"].values()), aligned / 1000),
            "lost cross-phase duration",
        )
    return result


def calibration(processes):
    groups = defaultdict(lambda: defaultdict(list))
    for rec in processes:
        if rec["build"] == "29659" and rec["scenario"] in ("S2", "S3"):
            groups[rec["scenario"], rec["productId"]][rec["mode"]].append(rec["metrics"])
    out = []
    for (scenario, product), modes in sorted(groups.items()):
        require(len(modes["M0"]) >= 3 and len(modes["M1"]) >= 4, "missing paired instrument groups")
        row = dict(scenario=scenario, product=product)
        for key in ("tps", "frame_p95_ms", "frame_p99_ms"):
            a = median(p[key] for p in modes["M0"])
            b = median(p[key] for p in modes["M1"])
            row[key] = dict(m0=a, m1=b, changePct=100 * (b - a) / a)
        row["investigate"] = abs(row["tps"]["changePct"]) > 3 or row["frame_p95_ms"]["changePct"] > 5
        out.append(row)
    return out
