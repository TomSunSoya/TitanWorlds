"""Run the standalone DSP 29659 Mono benchmark for Plan B-v2 (P1, P2, P3). Never launches DSP."""
import argparse
import ctypes as c
import hashlib
import os
from pathlib import Path
import statistics
import subprocess
import sys


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def require(cond, msg):
    if not cond:
        raise SystemExit(msg)


def summarize_rows(text):
    groups = {}
    for line in text.splitlines():
        if not line.startswith("ROW "):
            continue
        _, name, arm, _rnd, _rep, ms = line.split()
        groups.setdefault(name, {}).setdefault(arm, []).append(float(ms))
    if not groups:
        return
    print("\n=== MEDIANS (7 rounds, ms) ===")
    for name, arms in groups.items():
        parts = [f"{arm}={statistics.median(vals):.4f}" for arm, vals in arms.items()]
        print(f"  {name:22s} " + "  ".join(parts))


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("game", type=Path)
    ap.add_argument("plugin", type=Path)
    ap.add_argument("native_dll", type=Path)
    ap.add_argument("mode", choices=("check", "measure", "verify-zip"))
    ap.add_argument("--expected-plugin", default="5e2d8be3345e8013589e66cb9a8e1b1619ad1b69ce5c7d363180c6f4566194b6")
    ap.add_argument("--expected-native", default="", help="optional expected SHA-256 of TitanWorlds.Native.dll")
    args = ap.parse_args()
    require(os.name == "nt" and c.sizeof(c.c_void_p) == 8, "Use 64-bit Windows Python.")
    game = args.game.resolve(strict=True)
    managed = game / "DSPGAME_Data" / "Managed"
    core = game / "BepInEx" / "core"
    mono = game / "MonoBleedingEdge"
    runtime = mono / "EmbedRuntime" / "mono-2.0-bdwgc.dll"
    plugin = args.plugin.resolve(strict=True)
    native_dll = args.native_dll.resolve(strict=True)
    here = Path(__file__).resolve().parent
    host_dir = here / "bin" / "NativeB"
    host = host_dir / "TitanWorlds.ValidationTests.dll"
    probe_dir = here / "bin" / "Hotspots"
    if not (probe_dir / "tw_relief_probe.dll").is_file():
        probe_dir = here / "bin" / "Release" / "netstandard2.1"
    probe_dll = probe_dir / "tw_relief_probe.dll"

    require(sha(managed / "Assembly-CSharp.dll") == "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c", "Unexpected DSP")
    require(sha(core / "0Harmony.dll") == "7bd2bd6f87c1758047def40f2f0f024c877456ce7c01d68031358ee0c615d850", "Unexpected HarmonyX")
    require(sha(runtime) == "6f9713406d52d55a669db35fe8730e816e424cb60de3a4fd903d569de6721475", "Unexpected Mono")
    require(sha(plugin) == args.expected_plugin.lower(), f"Unexpected plugin sha={sha(plugin)}")
    require(host.is_file(), f"Missing host: {host}")
    require(probe_dll.is_file(), f"Missing probe dll: {probe_dll}")
    if args.mode == "measure":
        procs = subprocess.check_output(["tasklist", "/NH", "/FO", "CSV"]).lower()
        require(b'"dspgame.exe"' not in procs and b'"estuary.exe"' not in procs, "Competing DSP/Estuary running.")

    native_sha = sha(native_dll)
    if args.expected_native:
        require(native_sha == args.expected_native.lower(), f"Unexpected native sha={native_sha}")
    print(f"PLUGIN {sha(plugin)} NATIVE {native_sha} HOST {sha(host)}", flush=True)
    # Prepend explicit directories to process PATH so Mono's plain LoadLibraryW resolves
    # the exact requested TitanWorlds.Native.dll and tw_relief_probe.dll (never stale copies).
    prev_path = os.environ.get("PATH", "")
    os.environ["PATH"] = os.pathsep.join([str(native_dll.parent), str(probe_dir), prev_path])
    with os.add_dll_directory(str(runtime.parent)), os.add_dll_directory(str(native_dll.parent)), os.add_dll_directory(str(probe_dir)):
        lib = c.CDLL(str(runtime))
        ptr, string = c.c_void_p, c.c_char_p

        def call(name, result, signature, *values):
            fn = getattr(lib, name)
            fn.restype = result
            fn.argtypes = signature
            return fn(*values)

        paths = os.pathsep.join(map(str, (managed, core, plugin.parent, host_dir)))
        call("mono_set_dirs", None, [string, string], str(managed).encode(), str(mono / "etc").encode())
        call("mono_set_assemblies_path", None, [string], paths.encode())
        call("mono_config_parse", None, [string], None)
        domain = call("mono_jit_init_version", ptr, [string, string], b"TW.NativeB", b"v4.0.30319")
        require(domain, "Mono failed to initialize.")
        try:
            assembly = call("mono_domain_assembly_open", ptr, [ptr, string], domain, str(host).encode())
            require(assembly, "Could not load NativeB assembly.")
            values = [str(host), args.mode, str(plugin), str(native_dll), native_sha]
            argv = (string * len(values))(*(v.encode() for v in values))
            rc = call("mono_jit_exec", c.c_int, [ptr, ptr, c.c_int, c.POINTER(string)],
                      domain, assembly, len(values), argv)
            return rc
        finally:
            call("mono_jit_cleanup", None, [ptr], domain)


if __name__ == "__main__":
    sys.exit(main())
