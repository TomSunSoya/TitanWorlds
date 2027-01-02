"""Build a disposable placement planner for historical Round-1 offline/Player comparisons.

Hard-fails when source anchors are missing, duplicated, or leave source unchanged.
Never stages artifacts into shipping distributions.
"""
from pathlib import Path
import argparse
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
SOURCE = ROOT / "src/GameIntegration/AreaVeinClusters.cs"

START_ANCHOR = "                float minSpacing = float.PositiveInfinity;"
END_ANCHOR = "                if (minSpacing == 0f) continue;"
TRY_PLACE_ANCHOR = "        private static bool TryPlace("
HISTORICAL_COMMIT = "ebf7eb5"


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
    if "if (uniformLimit)" not in old or "limitSq[j]" not in old:
        raise SystemExit("Expected the measured precomputed managed implementation block.")
    anchor_count = src.count(TRY_PLACE_ANCHOR)
    if anchor_count != 1:
        raise SystemExit(f"Expected exactly 1 unique TryPlace anchor (found {anchor_count}).")
    # Branch inside a private copy only. The ordinary build and existing package
    # never see a native import, even when the experiment fails.
    trial = src[:start] + """                float minSpacing = TryKernel(sites, siteCount, direction, uniformLimit ? null : limitSq, defaultLimitSq);
                if (minSpacing < 0)
                {
""" + "\n".join(("    " + line if line.strip() else "") for line in
               old.replace("float minSpacing =", "minSpacing =").splitlines()) + "\n                }\n" + src[end:]
    if trial == src:
        raise SystemExit("Source replacement produced no change.")
    boundary = """
        [System.Runtime.InteropServices.DllImport("tw_relief_probe", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern unsafe float tw_distance_precomputed(OccupiedSite* sites, uint count, float x, float y, float z,
            float* limitSq, float defaultLimitSq, int vector);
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
                float def = (2.1f * 14f) / 1000f;
                return tw_distance_precomputed(&sentinel, 1, 0, 0, 0, null, def * def, 1) == 14;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (BadImageFormatException) { return false; }
        }
        private static unsafe float TryKernel(OccupiedSite[] sites, int count, Vector3 d, float[] limitSq, float defaultLimitSq)
        {
            if (!UseKernel || count < 16 || count > sites.Length) return -1;
            fixed (OccupiedSite* p = sites)
            fixed (float* l = limitSq)
            {
                if (ProbeCalls++ == 0) Console.WriteLine("TRIAL first native placement call");
                return tw_distance_precomputed(p, (uint)count, d.x, d.y, d.z, l, defaultLimitSq, 1);
            }
        }

"""
    patched = trial.replace(TRY_PLACE_ANCHOR, boundary + TRY_PLACE_ANCHOR, 1)
    if patched == trial or "tw_distance_precomputed" not in patched:
        raise SystemExit("Boundary injection failed to modify source.")
    return patched


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    parser.add_argument("--source", type=Path, default=SOURCE,
                        help="Optional path to historical AreaVeinClusters.cs checkout.")
    args = parser.parse_args()
    work = HERE / "obj/NativeTrial"
    work.mkdir(exist_ok=True, parents=True)
    src = args.source.read_text(encoding="utf-8")
    patched = patch_source(src)
    (work / "AreaVeinClusters.cs").write_text(patched, encoding="utf-8")
    targets = work / "OnlyForBench.targets"
    targets.write_text("""<Project>
  <Target Name="NativeTrialSource" BeforeTargets="CoreCompile">
    <ItemGroup>
      <Compile Remove="@(Compile)" Condition="'%(Compile.Filename)%(Compile.Extension)' == 'AreaVeinClusters.cs'" />
      <Compile Include="$(MSBuildThisFileDirectory)AreaVeinClusters.cs" />
    </ItemGroup>
  </Target>
</Project>
""", encoding="utf-8")
    subprocess.run(["dotnet", "build", str(ROOT / "build/TitanWorlds.Build.csproj"),
                    "--nologo", "-c", "Release", "-p:AllowUnsafeBlocks=true",
                    f"-p:CustomAfterMicrosoftCommonTargets={targets}", f"-p:GameCopy={args.game.resolve()}",
                    f"-p:BaseIntermediateOutputPath={work / 'intermediate'}/",
                    f"-p:OutputPath={work / 'out'}/"], check=True)
    print("UNPACKAGED TEST ONLY", work / "out/TitanWorlds.dll")


if __name__ == "__main__":
    main()
