"""Build a disposable placement planner for offline and isolated Player comparisons."""
from pathlib import Path
import argparse
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
SOURCE = ROOT / "src/GameIntegration/AreaVeinClusters.cs"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    args = parser.parse_args()
    work = HERE / "obj/NativeTrial"
    work.mkdir(exist_ok=True, parents=True)
    src = SOURCE.read_text(encoding="utf-8")
    start = src.index("                float minSpacing = float.PositiveInfinity;")
    end = src.index("                if (minSpacing == 0f) continue;", start)
    old = src[start:end]
    if "if (uniformLimit)" not in old or "limitSq[j]" not in old:
        raise SystemExit("Expected the measured precomputed managed implementation.")
    # Branch inside a private copy only. The ordinary build and existing package
    # never see a native import, even when the experiment fails.
    trial = src[:start] + """                float minSpacing = TryKernel(sites, siteCount, direction, uniformLimit ? null : limitSq, defaultLimitSq);
                if (minSpacing < 0)
                {
""" + "\n".join(("    " + line if line.strip() else "") for line in
               old.replace("float minSpacing =", "minSpacing =").splitlines()) + "\n                }\n" + src[end:]
    anchor = "        private static bool TryPlace("
    if trial.count(anchor) != 1:
        raise SystemExit("Expected a unique placement function.")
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
    (work / "AreaVeinClusters.cs").write_text(trial.replace(anchor, boundary + anchor), encoding="utf-8")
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
