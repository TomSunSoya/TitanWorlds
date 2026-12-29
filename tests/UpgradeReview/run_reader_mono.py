"""Run the 29659 reader checks in a standalone Windows Mono process, without Unity."""

import argparse
import ctypes as c
import hashlib
import os
from pathlib import Path


def verify(path, expected):
    if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
        raise SystemExit(f"Unexpected reference bytes: {path.name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_copy", type=Path, help="isolated DSP 29659 with BepInEx 5.4.17.0")
    args = parser.parse_args()
    if os.name != "nt" or c.sizeof(c.c_void_p) != 8:
        parser.error("Use 64-bit Windows Python.")
    repo = Path(__file__).resolve().parents[2]
    game = args.game_copy.resolve(strict=True)
    managed = game / "DSPGAME_Data" / "Managed"
    core = game / "BepInEx" / "core"
    mono = game / "MonoBleedingEdge"
    runtime = mono / "EmbedRuntime" / "mono-2.0-bdwgc.dll"
    plugin = repo / "dist" / "TitanWorlds" / "TitanWorlds.dll"
    host = repo / "tests/Validation/bin/Release/net10.0/ReleaseCompat/TitanWorlds.ValidationTests.exe"
    if not plugin.is_file() or not host.is_file():
        parser.error("Build the Release plugin and Validation host first.")
    verify(managed / "Assembly-CSharp.dll", "35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c")
    verify(core / "0Harmony.dll", "7bd2bd6f87c1758047def40f2f0f024c877456ce7c01d68031358ee0c615d850")
    verify(runtime, "6f9713406d52d55a669db35fe8730e816e424cb60de3a4fd903d569de6721475")
    print("TitanWorlds.dll SHA-256", hashlib.sha256(plugin.read_bytes()).hexdigest(), flush=True)
    with os.add_dll_directory(str(runtime.parent)):
        lib = c.CDLL(str(runtime))
        ptr, string = c.c_void_p, c.c_char_p

        def call(name, result, signature, *values):
            function = getattr(lib, name)
            function.restype = result
            function.argtypes = signature
            return function(*values)

        paths = os.pathsep.join(map(str, (managed, core, plugin.parent)))
        call("mono_set_dirs", None, [string, string], str(managed).encode(), str(mono / "etc").encode())
        call("mono_set_assemblies_path", None, [string], paths.encode())
        call("mono_config_parse", None, [string], None)
        domain = call("mono_jit_init_version", ptr, [string, string], b"TW.UpgradeChecks", b"v4.0.30319")
        if not domain:
            raise SystemExit("Could not initialize standalone Mono.")
        try:
            assembly = call("mono_domain_assembly_open", ptr, [ptr, string], domain, str(host).encode())
            if not assembly:
                raise SystemExit("Could not load the managed test host.")
            inputs = [managed / "Assembly-CSharp.dll", core / "0Harmony.dll", plugin, host]
            argv = (string * 6)(str(host).encode(), b"--upgrade-reader", *(str(p).encode() for p in inputs))
            return call("mono_jit_exec", c.c_int, [ptr, ptr, c.c_int, c.POINTER(string)],
                        domain, assembly, len(argv), argv)
        finally:
            call("mono_jit_cleanup", None, [ptr], domain)


if __name__ == "__main__":
    raise SystemExit(main())
