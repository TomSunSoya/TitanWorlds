"""Produce the human-readable measurement appendix entirely from replayed records."""

from collections import defaultdict
from statistics import median

from mixed_ledger import require
from phase115 import PHASES
from .timing import BASE, PRIMARY, series


def _change(a, b, lower=False):
    require(a > 0 and b >= 0, "undefined comparison")
    return (a - b if lower else b - a) * 100 / a


def _distribution(pairs, get, lower=False):
    values = [get(a, b) for a, b in pairs]
    diffs = [_change(x, y, lower) for x, y in values]
    return median(x for x, _ in values), median(y for _, y in values), diffs


def _cell(pairs, key, lower=False, scale=1):
    def read(d):
        for field in key.split("."):
            d = d[field]
        return d / scale

    a, b, gaps = _distribution(pairs, lambda x, y: (read(x), read(y)), lower)
    return f"{a:.3f} → {b:.3f} ({median(gaps):+.2f}%)"


def _table(lines, title, names, rows):
    lines.extend(["", "## " + title, "", "| " + " | ".join(names) + " |", "| " + " | ".join(["---"] * len(names)) + " |"])
    for row in rows:
        require(len(row) == len(names), "incomplete table row")
        lines.append("| " + " | ".join(str(c) for c in row) + " |")


def _summary(groups, lines):
    throughput, cost, frames = [], [], []
    for name, pairs in groups.items():
        metrics = [(p["baseMadeMetrics"], p["candidateMetrics"]) for p in pairs]
        _, _, gains = _distribution(metrics, lambda a, b: (a["tps"], b["tps"]))
        throughput.append([
            name, len(metrics), _cell(metrics, "tps"), f"{sum(x > 0 for x in gains)} / {len(gains)}",
            f"{min(gains):+.2f}% 至 {max(gains):+.2f}%", _cell(metrics, "fps"),
        ])
        points = [(b["frac_over_100"] - a["frac_over_100"]) * 100 for a, b in metrics]
        frames.append([
            name, _cell(metrics, "frame_p95_ms", True), _cell(metrics, "frame_p99_ms", True),
            f"{median(a['frac_over_100'] for a, _ in metrics) * 100:.2f}% → "
            f"{median(b['frac_over_100'] for _, b in metrics) * 100:.2f}% ({median(points):+.2f} pp)",
        ])
        saved = [p for p in metrics if all(q.get("save_seconds") is not None for q in p)]
        saving = _cell(saved, "save_seconds", True) if saved else "—"
        cost.append([
            name, _cell(metrics, "load_seconds", True), saving,
            _cell(metrics, "peak_working_set_bytes", True, 1048576),
            _cell(metrics, "peak_private_bytes", True, 1048576),
        ])
    _table(lines, "吞吐与显示", ["组", "对数", "TPS", "TPS 上升", "配对 TPS 变化范围", "FPS"], throughput)
    _table(lines, "画面帧时间", ["组", "P95 毫秒", "P99 毫秒", "超过 100 毫秒的帧比例"], frames)
    _table(lines, "加载、保存和内存", ["组", "加载秒数", "保存秒数", "工作集峰值 MiB", "私有内存峰值 MiB"], cost)


def _stages(pairs, detail, lines):
    observations = [(detail[p["base"]], detail[p["candidate"]]) for p in pairs]
    names = {"active": "生产", "draining": "停供过渡", "starved": "缺料", "resume": "同时复产", "resumed": "恢复后"}
    rows = []
    for phase, start, end in PHASES:
        data = [(a["phases"][phase], b["phases"][phase]) for a, b in observations]
        rows.append([
            names[phase], f"{start}–{end - 1}", _cell(data, "tps"),
            _cell(data, "nativeMs.wall_ms.mean", True), _cell(data, "nativeMs.w_FactoryFacility.mean", True),
            _cell(data, "ownedFrames.p99", True),
        ])
    _table(lines, "主组按相同逻辑帧拆分", ["阶段", "逻辑帧", "TPS", "逻辑帧均值 ms", "设施阶段均值 ms", "画面 P99 ms"], rows)
    lines.extend([
        "",
        "固定 3,200 个逻辑帧的 TPS 为 " + _cell(observations, "equalTps") + "。"
        "跨阶段的帧时按逻辑帧数分摊。统计画面分位数时，每帧只归属一次，零逻辑帧也保留。"
        "这些分段用于解释完整窗口，正式成绩仍使用 140 秒窗口。",
    ])


def _controls(secondary, lines):
    rows = []
    controls = secondary["thresholdReview"]["calibration"]
    for row in controls:
        label = f"29659-{row['scenario']}-{row['product']}"
        rows.append((label, row))
    rows += list(secondary["additionalCalibration"].items())
    require(len({n for n, _ in rows}) == len(rows) == 18, "missing observer control")
    table = []
    for label, item in sorted(rows):
        name = label.split("-", 2)
        table.append([
            "-".join(name[:2]), "1.1.4" if name[2] == BASE else "1.1.5",
            *(f"{item[k]['changePct']:+.2f}%" for k in ("tps", "frame_p95_ms", "frame_p99_ms")),
            "需排查" if item["investigate"] else "线内",
        ])
    _table(lines, "仪器检查", ["场景", "产品", "M1 相对 M0 的 TPS", "P95 增长", "P99 增长", "筛查"], table)
    lines.extend([
        "",
        "此表直接报告 M1 相对 M0 的变化。超过 3% 的 TPS 绝对变动或超过 5% 的 P95 增长触发检查。"
        "分批运行包含时段噪声，未从成绩中减去估计值。",
    ])


def _save_times(pairs, lines):
    rows = []
    for p in pairs:
        a = p["baseMadeMetrics"].get("save_seconds")
        b = p["candidateMetrics"].get("save_seconds")
        scheduled = p["scenario"] in ("S1", "S2", "S3") and p["mode"] == "M0"
        if not scheduled:
            require(a is None and b is None, "unexpected save timing")
            continue
        require(a and b and min(a, b) > 0, "missing paired save measurement")
        saving = _change(a, b, True)
        rows.append([
            p["pairId"], series(p), f"{a * 1000:.2f}", f"{b * 1000:.2f}",
            f"{(a - b) * 1000:+.2f}", f"{saving:+.2f}%", "是" if saving < -5 else "否",
        ])
    _table(lines, "完整另存耗时", [
        "序号", "组", "1.1.4 毫秒", "1.1.5 毫秒", "节省毫秒", "节省率", "单对慢逾 5%",
    ], rows)
    lines.extend(["", "每对都在计时窗口后另存。负值表示多花的时间。单对超过 5% 会触发整组补测，"
                  "最终按全部有效配对的中位数判断。"])


def _pairs(pairs, lines):
    rows = []
    for p in pairs:
        a, b = p["baseMadeMetrics"], p["candidateMetrics"]
        first = "1.1.4" if p["executionOrder"][0] == p["base"] else "1.1.5"
        rows.append([
            p["pairId"], series(p), first, f"{a['tps']:.3f} → {b['tps']:.3f}",
            f"{_change(a['tps'], b['tps']):+.3f}%",
            f"{_change(a['frame_p95_ms'], b['frame_p95_ms'], True):+.2f}%",
            f"{_change(a['frame_p99_ms'], b['frame_p99_ms'], True):+.2f}%",
            f"{_change(a['load_seconds'], b['load_seconds'], True):+.2f}%",
            f"{_change(a['save_seconds'], b['save_seconds'], True):+.2f}%" if a.get("save_seconds") else "—",
        ])
    _table(lines, "全部独立进程对", ["序号", "组", "先运行", "TPS", "TPS 增长", "P95 节省", "P99 节省", "加载节省", "保存节省"], rows)


def render(summary, secondary):
    pairs = sorted(summary["pairs"], key=lambda p: p["pairId"])
    groups = defaultdict(list)
    for p in pairs:
        require(
            len(p["executionOrder"]) == 2 and set(p["executionOrder"]) == {p["base"], p["candidate"]},
            "wrong order field",
        )
        groups[series(p)].append(p)
    lines = [
        "# 1.1.5 实机测量表",
        "",
        "[返回验收结论](1.1.5-acceptance.md) · [逐进程数值](evidence/1.1.5-rc3/formal-summary.json) · "
        "[逻辑帧、相位和仪器检查](evidence/1.1.5-rc3/formal-secondary.json)",
        "",
        "箭头两端分别是本地 1.1.4 与 1.1.5 的进程中位数。括号内先算同一对相对变化，再取中位数。"
        "吞吐和帧率用增长率，耗时和内存用节省率，正值代表改善。超过 100 毫秒的帧比例另报增加的百分点。"
        "横线表示该组没有安排另存。每个进程只计一次，初次与追加轮全数列出。",
        "",
        "主指标为 29659-S2-M1 完整窗口 TPS，配对中位提升 "
        f"**{summary['primary']['medianImprovementPct']:+.3f}%**。29151 仅作兼容回归。"
        "M0 记录端到端表现，M1 增加逻辑帧和资源计数。设施阶段跨度包含多线程等待。",
    ]
    _summary(groups, lines)
    _stages(groups[PRIMARY], secondary["detail"], lines)
    _controls(secondary, lines)
    _save_times(pairs, lines)
    _pairs(pairs, lines)
    return "\n".join(lines) + "\n"
