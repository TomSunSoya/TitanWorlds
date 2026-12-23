# Titan Worlds 1.1.5 phase 1 performance scenarios

These files describe the structured scenario inputs consumed by
`scripts/Run-Performance.ps1`. They contain no machine paths, saves, or game
binaries. Raw evidence lives outside the public checkout in the operator's
isolated root; the analyzer accepts that data without DSP installed.

## Builds and frozen product

- Main baseline: DSP 0.10.35.29659, Unity 2022.3.62f3c1, BepInEx 5.4.17.0.
- Cross-build regression: DSP 0.10.35.29151, same Unity/BepInEx.
- Frozen product: Titan Worlds 1.1.4 from the verified
  `dist/TitanWorlds.zip` (`cd851f...80b1f`), plugin DLL
  `1a4821bfcb2c50f45d9648ebc497aaa8616609b665bc5c55c8774c888a467a7e`.
- Native assembly SHA-256:
  - 29659: `35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c`
  - 29151: `ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c`
- The probe is a separate test-only plugin (`local.perf115.probe`); the
  production project never references it.

## Isolated root layout expected by `Run-Performance.ps1 -Root <root>`

```text
<root>/
  samples/samples-manifest.json      hashes for frozen save slots
  samples/<slot>/<slot>.dsv(+.twmeta)
  samples/TitanWorlds-1.1.4.dll      extracted from the verified ZIP
  setup/native-reference-<build>.json
  <build>/game/  <build>/profile/  <build>/user/
  build/probe<build>/TitanWorlds.PerformanceProbe.dll
  <build>/<scenario>/<runId>/        raw run evidence (never overwritten)
```

`-PreflightOnly` validates root paths, game/loader/product/probe hashes, frozen
sample hashes and sidecar main hash/size, and absence of a running DSPGAME.
Each real invocation holds the real user `options.xml` open read-only
(`FileShare.Read`) from before the first launch until at least `-TailSeconds`
(120 s default) after the last process exit, checking content hash, attributes,
write time and adjacent-run stability. Runs are sequential, one owned DSPGAME
at a time, with per-process timeout and an optional `-CancelFile`. Existing
run directories are never overwritten; `-Resume` skips completed PASS runs.
`requestedWorkers` writes the isolated options; for worker-scaling runs the plan
also sets `parallelThreadCount` and `autoThreadStrategy: 0` on `ParallelFramework`
because the legacy `LogicalFrameThreadsCount` node did not change the observed
`actualWorkersAtMenu` worker count in DSP 0.10.35. The driver now copies a
fresh `setup/options-template.xml` for every run and records
`options-readback.json`; `AutoThreadStrategy=1` with `ParallelThreadCount=15`
was required to keep measured workers at 15 inside windows (manual strategy 0
showed 13 inside windows in the smoke probe).

## Scenarios

| Id | Slot / origin | Purpose |
| --- | --- | --- |
| S0 | `stress-staged` (seed 24681357, 87 entities, 16 interstellar stations per loaded factory planet) | Light baseline, menu/load/exit, probe overhead |
| S1 | `fixed-dense` (seed 24681357, 16,870 entities, 11,014 belts, 1,616 assemblers recipes 1/3/5, 4 stations, active production) | Existing dense mixed factory baseline |
| S2 | `stress-midflight` (1,993,717 entities, 1,992,602 controlled single-input smelters, 1,024 reserved, 320 ships in transit) | Extremely dense smelting with deterministic feed plan |
| S2 phase experiment (r6) | `s2-production-phases.json`, `s2-phase-m1-plan.json`, `s2-phase-m2-plan.json` | Arm A continuous supply+clear control; Arm B pauses supply at tick 11520 while continuing clear-only at the same 160-tick cadence, then resumes at 12800. Fixed analysis segments: steady 10640–11440, transition_stop 11520–12000, depleted 12000–12800, transition_resume 12800–12960, recovered 12960–13760. Paired 2× M2 qualification plus 6 interleaved M1 runs (A1,B1,A2,B2,A3,B3). |
| S2 sync vs delayed resume (r7) | `s2-resume-sync-delayed.json`, `s2-resume-m1-plan.json`, `s2-resume-m2-plan.json` | Both arms pause supply at 11520 with clear-only cadence and resume at 12800. Arm S supplies all at 12800; Arm D supplies parity group `((planetId+assemblerId)&1)==0` at 12800 and the other group at 12830. Both traverse and record every controlled smelter at 12800 and 12830; 12830 performs no clear. Segments: steady 10640–11440, transition_stop 11520–12000, depleted 12000–12800, transition_resume 12800–12960, recovered 12960–13920 (full 960-tick stable comparison); M2 checkpoints 10560–13920 step 160. Two M2 runs plus 6 interleaved M1 processes in order S1,D1,D2,S2,S3,D3 with probe r7. |
| S3 small / big | Derived one-time fixture from frozen S0 copy: native blueprint modules `s3-gear` (214 objects: 10 smelters recipe 1 + 10 assemblers recipe 5 + 2 storage boxes + belts/sorters/power), `s3-copper` (133 objects: 10 smelters recipe 3 + 2 boxes + belts/sorters/power), `s3-circuit` (117 objects: 8 assemblers recipe 50 + 3 boxes: two single-item input boxes for iron/copper ingot feeding one mixed lane plus one output box + belts/sorters/power); 1x vs 4x module sets; two interstellar stations configured demand/supply with preloaded finite items/fuel. Frozen saves: `s3-small-v5` main `4e2272fc...c393bc` (557 entities, 506 on 103), `s3-big-v2` main `9e265731...24c1deb` (1949 entities, 1898 on 103) | Mixed recipe line, scaling, storage/material balance, remote logistics |
| S4 | Scene switches on a fixed world/tick plan: close surface, far view, remote planet while factories keep running, 103 -> 211 -> 103, starmap and pause | Separate rendering, travel, revisit and pause costs |

The S3 blueprints are generated by
`tests/Performance/Scenarios/S3BlueprintGenerator.cs` with actual 29659
prototype IDs verified in-game (items 1001/1002 iron/copper ore, 1101/1104
iron/copper ingot, 1201 gear, 1301 circuit board; recipes 1/3/5/50; buildings
2302 smelter, 2304 assembler Mk.II, 2003 belt Mk.III, 2013 sorter Mk.III,
2101 small storage, 2201 Tesla tower, 2210 artificial star, 2104 interstellar
station, 2212 satellite substation). No cargo monitor spawner/consumer is used.
Preloaded input stock and fuel are fixture setup only; production devices are
never rewritten during steady-state sampling.

## Probe modes

- **M0**: minimal measurement. LogicFrame is not patched unless a deterministic
  feed plan is required. Frame intervals at adjacent completed-frame boundaries
  and logical tick deltas only. CPU profiler and native task counters forced off.
- **M1**: M0 plus per-tick native task counter spans (main and worker arrays),
  per-tick wall time, process resource samples at >=0.5 s, and load/save method
  timing. Native counter frequency is recorded separately.
- **M2**: correctness mode. Adds checkpoint scans (all loaded planet factories;
  detailed assembler rows when small enough), checkpoint CSV with box/station
  storage, power and assembly sums, save/sidecar verification and cold-load
  fingerprint verification. Not reported as real frame rate.
- **Diagnostic options (separate groups only)**: optional `probe-config.ini`
  keys `diagnosticSmeltConflict=1` (probe-owned no-op prefix on
  `GameLogic::_assembler_parallel` to force the product `SingleInputSmelt`
  group to fall back to native), `disableNativeCounters=1`,
  `disableMetricRead=1`, `disableResources=1`. These keys are accepted only
  by the separately compiled diagnostic probe binary; baseline runs use the
  frozen core binary and the analyzer allows the single-variable diagnostic
  exceptions only when the corresponding config flag is set.

## Commands

```powershell
# preflight only (no DSP start)
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan <plan.json> -PreflightOnly

# run a plan sequentially with 120 s options guard tail
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan <plan.json>

# resume a plan without overwriting any existing run directory
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan <plan.json> -Resume

# offline historical nine-process recompute and synthetic tests
python tests/Performance/Analysis/perf115_analysis.py history --runs <tour-runs-dir> --output history.json
python -m unittest discover -s tests/Performance/Tests
dotnet run --project tests/Performance/Tests/ProbeTests.csproj -c Release
```

## Probe build

```powershell
dotnet build tests/Performance/Probe/TitanWorlds.PerformanceProbe.csproj -c Release `
  -p:GameCopy=<isolated-game-copy> -p:OutputPath=<isolated-root>/build/probe29659/
```

No game or product DLL is copied into the output directory (`Private=false`).
