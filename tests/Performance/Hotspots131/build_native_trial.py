"""Build a disposable placement planner for historical Round-1 offline/Player comparisons.

Hard-fails when source anchors are missing, duplicated, or leave source unchanged.
Never stages artifacts into shipping distributions.
"""
from pathlib import Path
import argparse
import io
import zipfile
import hashlib
import tempfile
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
SOURCE = "src/GameIntegration/AreaVeinClusters.cs"

START_ANCHOR = "                float minSpacing = float.PositiveInfinity;"
END_ANCHOR = "                if (minSpacing == 0f) continue;"
TRY_PLACE_ANCHOR = "        private static bool TryPlace("
HISTORICAL_COMMIT = "ebf7eb5b0cfc3d3bcbbb9e38de05a390c1005142"


def patch_source(src: str) -> str:
    start_count = src.count(START_ANCHOR)
    if start_count != 1:
        raise SystemExit(
            f"Expected exactly 1 start anchor in AreaVeinClusters.cs (found {start_count}). "
            f"This script targets historical Round-1 OccupiedSite source ({HISTORICAL_COMMIT}); "
            "current source already uses precomputed SoA/NativeAccel."
        )
    start = src.index(START_ANCHOR)
    end_count = src.count(END_ANCHOR, start)
    if end_count != 1:
        raise SystemExit(f"Expected exactly 1 end anchor after start (found {end_count}).")
    end = src.index(END_ANCHOR, start)
    old = src[start:end]
    if "for (int j = 0; j < siteCount; j++)" not in old:
        raise SystemExit("Expected the original contiguous AoS loop.")
    if src.count(TRY_PLACE_ANCHOR) != 1:
        raise SystemExit("Expected one placement function.")
    # Branch inside a private copy only. The ordinary build and existing package
    # never see a native import, even when the experiment fails.
    trial = src[:start] + """                float minSpacing = TryKernel(sites, siteCount, direction, template.Extent, radius);
                if (minSpacing < 0)
                {
""" + "\n".join(("    " + line if line.strip() else "") for line in
               old.replace("float minSpacing =", "minSpacing =").splitlines()) + "\n                }\n" + src[end:]
    anchor = "        private static bool TryPlace("
    if trial.count(anchor) != 1:
        raise SystemExit("Expected a unique placement function.")
    boundary = """
        [System.Runtime.InteropServices.DllImport("tw_relief_probe", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern unsafe float tw_distance(OccupiedSite* sites, uint count, float x, float y, float z,
            float extent, float radius, int vector);
        [System.Runtime.InteropServices.DllImport("tw_relief_probe", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern uint tw_relief_abi();
        private static readonly bool UseKernel = Available();
        internal static int ProbeCalls;
        private static unsafe bool Available()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("TW_TRIAL") != "sse2" || sizeof(OccupiedSite) != 16 ||
                    tw_relief_abi() != 1) return false;
                var sentinel = new OccupiedSite(new Vector3(1, 2, 3), 0);
                return tw_distance(&sentinel, 1, 0, 0, 0, 0, 1000, 1) == 14;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (BadImageFormatException) { return false; }
        }
        private static unsafe float TryKernel(OccupiedSite[] sites, int count, Vector3 d, float extent, float radius)
        {
            if (!UseKernel || count < 16 || count > sites.Length) return -1;
            fixed (OccupiedSite* p = sites)
            {
                if (ProbeCalls++ == 0) Console.WriteLine("TRIAL first native placement call");
                return tw_distance(p, (uint)count, d.x, d.y, d.z, extent, radius, 1);
            }
        }

"""
    patched = trial.replace(TRY_PLACE_ANCHOR, boundary + TRY_PLACE_ANCHOR, 1)
    if patched == trial or patched.count("tw_distance(") != 3 or patched.count("TryKernel(") != 2:
        raise SystemExit("Boundary injection failed to modify source.")
    return patched


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    args = parser.parse_args()
    work = HERE / "obj/NativeTrial"
    work.mkdir(exist_ok=True, parents=True)
    # The entire source and project must match the historical layout. Never
    # combine a retired injection with the current shipping sources.
    snapshot = subprocess.check_output(["git", "archive", "--format=zip", HISTORICAL_COMMIT, "src", "build"], cwd=ROOT)
    with tempfile.TemporaryDirectory(dir=work) as temp:
        tree = Path(temp)
        with zipfile.ZipFile(io.BytesIO(snapshot)) as archive:
            archive.extractall(tree)
        source = tree / SOURCE
        original = source.read_text(encoding="utf-8")
        source.write_text(patch_source(original), encoding="utf-8")
        subprocess.run(["dotnet", "build", str(tree / "build/TitanWorlds.Build.csproj"),
                        "--nologo", "-c", "Release", "-p:AllowUnsafeBlocks=true",
                        f"-p:GameCopy={args.game.resolve()}", f"-p:OutputPath={work / 'out'}/"], check=True)
        binary = (work / "out/TitanWorlds.dll").read_bytes()
        if b"TryKernel" not in binary or b"tw_distance" not in binary:
            raise SystemExit("The historical trial was not compiled.")
        print("Historical", HISTORICAL_COMMIT, "rebuilt SHA256", hashlib.sha256(binary).hexdigest())
    print("UNPACKAGED TEST ONLY", work / "out/TitanWorlds.dll")


if __name__ == "__main__":
    main()
