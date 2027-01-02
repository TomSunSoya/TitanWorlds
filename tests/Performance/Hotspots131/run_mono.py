"""Run the standalone 29659 Mono benchmark. Never launches DSP or loads a game save."""
import argparse
import ctypes as c
import hashlib
import os
from pathlib import Path
import subprocess
import sys


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def require(cond, msg):
    if not cond:
        raise SystemExit(msg)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("game", type=Path)
    ap.add_argument("plugin", type=Path)
    ap.add_argument("mode", choices=("measure", "check"))
    ap.add_argument("--expected", required=True, help="full reviewed plugin SHA-256")
    ap.add_argument("--fixture-pair", nargs=2, action="append", default=[],
                    metavar=("AS_IS", "CUSTOM"), help="two v13 copies in an isolated test root")
    args = ap.parse_args()
    require(os.name == "nt" and c.sizeof(c.c_void_p) == 8, "Use 64-bit Windows Python.")
    game = args.game.resolve(strict=True)
    managed = game / "DSPGAME_Data" / "Managed"
    core = game / "BepInEx" / "core"
    mono = game / "MonoBleedingEdge"
    runtime = mono / "EmbedRuntime" / "mono-2.0-bdwgc.dll"
    here = Path(__file__).resolve().parent
    host_dir = here / "bin" / "Hotspots"
    if not (host_dir / "TitanWorlds.ValidationTests.dll").is_file():
        host_dir = here / "bin" / "Release" / "netstandard2.1"
    host = host_dir / "TitanWorlds.ValidationTests.dll"
    native = host_dir / "tw_relief_probe.dll"
    if not native.is_file():
        native = here / "bin" / "Release" / "netstandard2.1" / "tw_relief_probe.dll"
    probe_dir = native.parent
    plugin = args.plugin.resolve(strict=True)
    require(sha(managed / "Assembly-CSharp.dll") == "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c", "Unexpected DSP")
    require(sha(core / "0Harmony.dll") == "7bd2bd6f87c1758047def40f2f0f024c877456ce7c01d68031358ee0c615d850", "Unexpected HarmonyX")
    require(sha(runtime) == "6f9713406d52d55a669db35fe8730e816e424cb60de3a4fd903d569de6721475", "Unexpected Mono")
    require(sha(plugin) == args.expected.lower(), "Unexpected plug-in")
    if args.mode == "measure":
        processes = subprocess.check_output(["tasklist", "/NH", "/FO", "CSV"]).lower()
        require(b'"dspgame.exe"' not in processes and b'"estuary.exe"' not in processes,
                "A game or competing benchmark is running.")
    print(f"PLUGIN {sha(plugin)} HOST {sha(host)} PROBE {sha(native)}", flush=True)
    with os.add_dll_directory(str(runtime.parent)), os.add_dll_directory(str(host_dir)), os.add_dll_directory(str(probe_dir)):
        lib = c.CDLL(str(runtime))
        ptr, string = c.c_void_p, c.c_char_p

        def call(name, result, signature, *values):
            fn = getattr(lib, name)
            fn.restype = result
            fn.argtypes = signature
            return fn(*values)

        paths = os.pathsep.join(map(str, (managed, core, plugin.parent, host_dir)))
        if args.fixture_pair:
            # Match tests/UpgradeReview/run_reader_mono.py only for historical
            # paired files. Do not use this mode for kernels or Player tests.
            print("FIXTURES --optimize=-float32", flush=True)
            options = (string * 1)(b"--optimize=-float32")
            call("mono_jit_parse_options", None, [c.c_int, c.POINTER(string)], 1, options)
        call("mono_set_dirs", None, [string, string], str(managed).encode(), str(mono / "etc").encode())
        call("mono_set_assemblies_path", None, [string], paths.encode())
        call("mono_config_parse", None, [string], None)
        domain = call("mono_jit_init_version", ptr, [string, string], b"TW.Bench", b"v4.0.30319")
        require(domain, "Mono failed to initialize.")
        try:
            assembly = call("mono_domain_assembly_open", ptr, [ptr, string], domain, str(host).encode())
            require(assembly, "Could not load benchmark assembly.")
            values = [str(host), args.mode, str(plugin)]
            for pair in args.fixture_pair:
                for item in pair:
                    path = Path(item).resolve(strict=True)
                    require(any((parent / "isolated.flag").is_file() for parent in path.parents),
                            "Use disposable save copies only")
                    values.append(str(path))
            argv = (string * len(values))(*(v.encode() for v in values))
            return call("mono_jit_exec", c.c_int, [ptr, ptr, c.c_int, c.POINTER(string)],
                        domain, assembly, len(values), argv)
        finally:
            call("mono_jit_cleanup", None, [ptr], domain)


if __name__ == "__main__":
    sys.exit(main())
