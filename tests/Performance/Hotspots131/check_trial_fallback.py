"""Exercise a disposable trial's loader failures in fresh standalone Mono processes."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from xml.etree import ElementTree as ET


LAB = Path(__file__).resolve().parent
TRIAL = LAB / "obj/NativeTrial/out/TitanWorlds.dll"
STUB = r"""
#include <cstdio>
#define API extern "C" __declspec(dllexport)
API unsigned int tw_relief_abi() {
    std::puts("FALLBACK probe ABI");
    std::fflush(stdout);
    return ABI;
}
#ifdef SENTINEL
API float tw_distance_precomputed(const void*, unsigned int, float, float, float, const float*, float, int) {
    std::puts("FALLBACK bad sentinel");
    std::fflush(stdout);
    return -1;
}
#endif
"""


def run(game, plugin, expected, enable):
    proc = subprocess.run(
        [sys.executable, "-B", str(LAB / "run_mono.py"), str(game), str(plugin),
         "check", "--expected", expected],
        env={**os.environ, "TW_TRIAL": "sse2" if enable else "managed"},
        capture_output=True, text=True, timeout=120)
    if proc.returncode or proc.stderr not in ("", "\ufeff") or not proc.stdout.rstrip().splitlines()[-1].startswith("PASS "):
        raise RuntimeError(proc.stdout + proc.stderr)
    rows = proc.stdout.splitlines()
    return [row for row in rows if row.startswith("CHECK veins ")], [
        row for row in rows if row.startswith(("FALLBACK ", "TRIAL "))]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    parser.add_argument("--expected", required=True, help="verified trial SHA-256")
    args = parser.parse_args()
    if hashlib.sha256(TRIAL.read_bytes()).hexdigest() != args.expected.lower():
        raise ValueError("Unexpected trial.")
    gold, calls = run(args.game, TRIAL, args.expected, False)
    if len(gold) != 15 or calls:
        raise ValueError("Expected the managed control.")
    actual, calls = run(args.game, TRIAL, args.expected, True)
    if gold != actual or calls != ["TRIAL first native placement call"]:
        raise ValueError("Expected an active, equivalent native control.")
    for name, flags, messages in (
            ("missing", None, []),
            ("wrong-abi", ["-DABI=2", "-DSENTINEL"], ["FALLBACK probe ABI"]),
            ("missing-distance", ["-DABI=1"], ["FALLBACK probe ABI"]),
            ("wrong-sentinel", ["-DABI=1", "-DSENTINEL"],
             ["FALLBACK probe ABI", "FALLBACK bad sentinel"])):
        # The host needs a working module for its own kernel differentials.
        # Scope Mono's mapping strictly to the copied trial assembly.
        with tempfile.TemporaryDirectory(dir=LAB / "obj") as tmp:
            root = Path(tmp)
            plugin = root / TRIAL.name
            shutil.copyfile(TRIAL, plugin)
            stub = root / "fault.dll"
            if flags:
                subprocess.run(["g++", "-std=c++17", "-x", "c++", "-", "-shared", "-static",
                                *flags, "-o", str(stub)], input=STUB, text=True, check=True)
            config = ET.Element("configuration")
            ET.SubElement(config, "dllmap", dll="tw_relief_probe", target=str(stub))
            ET.ElementTree(config).write(str(plugin) + ".config", encoding="utf-8")
            actual, calls = run(args.game, plugin, args.expected, True)
            if gold != actual or calls != messages:
                raise ValueError(f"Fallback failed or was not exercised: {name} {calls}")
            print(f"PASS {name} 15/15 managed placement results and query counts")


if __name__ == "__main__":
    main()
