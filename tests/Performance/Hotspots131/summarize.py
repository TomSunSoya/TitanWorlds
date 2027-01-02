"""Check every input and result, retain raw rows and report per-batch medians."""
import argparse
import hashlib
import json
import math
from collections import defaultdict
from pathlib import Path
from statistics import median

BASELINE = "64c91ab4f234a64abc5b266f933b9454dd42ff7d94079de44806ac1b4197b6d7"


def check(ok, detail):
    if not ok:
        raise ValueError(detail)


def read_folder(folder, prefix, *, native_trial=False):
    checks = []
    samples = defaultdict(dict)
    identity = None
    for suffix in ("kernels", "pairs"):
        path = folder / f"{prefix}-{suffix}.log"
        if suffix == "pairs" and not path.exists():
            continue
        receipt = json.loads(path.with_suffix(".run.json").read_text(encoding="utf-8-sig"))
        check(receipt["exit"] == 0 and not receipt["overlap"] and path.with_suffix(".err").read_bytes() in (b"", b"\xef\xbb\xbf"),
              "failed or contaminated run")
        check(receipt["sha"].lower() == hashlib.sha256(path.read_bytes()).hexdigest(), "changed log")
        lines = path.read_text(encoding="utf-8-sig").splitlines()
        check(lines[-1].startswith("PASS ") and all("Exception" not in r for r in lines), f"incomplete {path.name}")
        if suffix == "kernels":
            check(lines.count("TRIAL first native placement call") == int(native_trial),
                  "placement trial route differs from requested mode")
        header = next(x for x in lines if x.startswith("PLUGIN ")).split()
        check(len(header) == 6 and header[2] == "HOST" and header[4] == "PROBE", "bad identity")
        check(not identity or header == identity, "assemblies changed between modes")
        identity = header
        check(any(x.startswith("MODE measure WORD_SIZE 8 ") for x in lines), "not a timed Mono run")
        check(any(x.startswith("FIXTURES ") for x in lines) == (suffix == "pairs"), "mixed precision modes")
        for row in lines:
            if row.startswith(("CHECK ", "MODE ", "FIXTURES ")):
                checks.append(row)
            if not row.startswith("ROW "):
                continue
            _, case, arm, iteration, repeats, ms, alloc = row.split()
            key = f"{case}/{arm}"
            index = int(iteration)
            check(index not in samples[key], f"duplicate {key} {index}")
            check(math.isfinite(float(ms)) and float(ms) >= 0 and math.isfinite(float(alloc)) and
                  float(alloc) >= 0 and int(repeats) > 0, "bad timing")
            samples[key][index] = [int(repeats), float(ms), float(alloc)]
    check(sum(x.startswith("CHECK veins ") for x in checks) == 15, "missing placements")
    check(sum(x.startswith("CHECK spacing ") for x in checks) == 6, "missing spacing")
    check("CHECK relief 45x65539" in checks and "CHECK recessed 15x65536" in checks and
          "CHECK compare 80" in checks, "missing checks")
    check(all(set(v) == set(range(7)) for v in samples.values()), "expected seven rounds per arm")
    expected = {f"spacing-{n}/{a}" for n in [3, 28, 127, 256, 512, 525]
                for a in ["list", "packed", "cpp", "simd", "pre-aos", "pre-soa", "pre-simd"]}
    expected.update(f"spacing-uniform-128/{a}" for a in ["packed", "pre-u-aos", "pre-u-simd"])
    expected.update(f"height-{n}/{a}" for n in [32, 4096, 161604, 412164]
                    for a in ["product", "table", "cpp", "simd", "recessed", "insetTable"])
    expected.update(f"build-{scale}-{seed}/product" for scale in [1, 1.5, 2, 3, 5] for seed in [20, 4645, 12345678])
    expected.update(f"compare-{n}/{a}" for n in [20, 80] for a in ["storage", "exact"])
    for row in checks:
        if row.startswith("CHECK verify "):
            index = row.split()[2]
            expected.update(f"verify-{index}-{kind}/product" for kind in ["asis", "edit"])
    check(set(samples) == expected, f"incomplete rows: {set(samples) ^ expected}")
    # A few embedded Mono versions expose the API but return zero even
    # when constructing two complete JSON trees. Do not claim zero allocation.
    allocations_visible = any(v[2] > 0 for key, case in samples.items()
                              if key.startswith("compare-") for v in case.values())
    return dict(plugin=identity[1], harness=identity[3], probe=identity[5], checks=checks,
                native_placement=native_trial,
                allocations_visible=allocations_visible,
                series={k: dict(repeat=[v[i][0] for i in range(7)],
                                ms=[v[i][1] for i in range(7)], alloc=[v[i][2] for i in range(7)],
                                median_ms=median(a[1] for a in v.values()),
                                median_alloc=median(a[2] for a in v.values()) if allocations_visible else None)
                        for k, v in sorted(samples.items())})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--candidate", help="additional log prefix")
    parser.add_argument("--native-trial", action="store_true", help="require observed native placement calls")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.native_trial and not args.candidate:
        parser.error("--native-trial requires --candidate")
    base = read_folder(args.folder, "baseline")
    check(base["plugin"] == BASELINE, "not the reviewed baseline")
    report = dict(baseline=base)
    if args.candidate:
        after = read_folder(args.folder, args.candidate, native_trial=args.native_trial)
        for key in ("checks", "harness", "probe"):
            check(base[key] == after[key], f"changed {key}")
        check(base["series"].keys() == after["series"].keys(), "missing cases")
        report["candidate"] = after
        for name, reference in base["series"].items():
            result = after["series"][name]
            check(result["repeat"] == reference["repeat"], "repetition count differs")
            if name.endswith(("/product", "/recessed")):
                allocations = "allocation counter unavailable"
                if base["allocations_visible"] and after["allocations_visible"]:
                    allocations = f"{reference['median_alloc']:.0f} -> {result['median_alloc']:.0f} bytes"
                print(f"{name} {reference['median_ms']:.5f} -> {result['median_ms']:.5f} ms", allocations)
    else:
        for name, result in base["series"].items():
            allocation = (f"{result['median_alloc']:.0f} bytes" if base["allocations_visible"]
                          else "allocation counter unavailable")
            print(f"{name} {result['median_ms']:.6f} ms {allocation}")
    args.out.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
