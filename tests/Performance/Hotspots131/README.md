# 1.3.1 · Reproducing the hotspot study

Use the [study protocol](../../../docs/architecture/1.3.1-performance.md). These tests run locally on Windows x64. Nothing in this folder is included in either shipping project. The native probe is built for the benchmark only. No game DLLs, player data or native binaries are distributed.

## Offline Mono

Use a verified isolated DSP 0.10.35.29659 reference with BepInEx 5.4.17.0, .NET SDK 10, Python 3 x64 and a MinGW-w64 GCC compiler. Pass absolute paths to the game copy and the **extracted** 1.3.0 core. Run at the repository root. Use a new empty output directory for each comparison. Keep the same benchmark binaries for both arms.

```powershell
$lab = 'tests/Performance/Hotspots131'
$bin = "$lab/bin/Release/netstandard2.1"
$expected = '64c91ab4f234a64abc5b266f933b9454dd42ff7d94079de44806ac1b4197b6d7'
dotnet build "$lab/Hotspots.csproj" -c Release "-p:GameCopy=$game" "-p:TestPlugin=$reference"
if ($LASTEXITCODE) { throw 'Build failed' }
g++ -std=c++17 -shared -static -O3 -ffp-contract=off -fno-fast-math -Wall -Wextra -Werror -o "$bin/tw_relief_probe.dll" "$lab/relief.cpp"
if ($LASTEXITCODE) { throw 'Probe build failed' }
python -B "$lab/run_mono.py" $game $reference check --expected $expected
if ($LASTEXITCODE) { throw 'Difference detected' }
& "$lab/Measure.ps1" -GameCopy $game -Plugin $reference -ExpectedSha256 $expected -Name baseline -Output $out
python -B "$lab/summarize.py" $out --out "$out/baseline.json"
```

Repeat the last check and measurement commands with the candidate plugin and its verified hash, naming the log `candidate-kernels.log`. Run `python -B "$lab/summarize.py" $out --candidate candidate --out "$out/comparison.json"`. A non-zero exit is a failure. Preserve both stdout and stderr for failed attempts. Measure in an idle window. The preflight blocks concurrent Estuary and DSP processes.

- The height cases cover every possible input height at 45 scale/shore settings plus SIMD tails. Another 15 complete input sets cover recessed liquid. Timed arrays include small negative controls, 200 and 320 precision, one initial copy per call, full table construction, pinning and interop. The C++ scalar and AVX2 test covers the ordinary shoreline. It does not approximate the recessed path. A wrong ABI must refuse before writing. The CPU fallback is scalar. Build without fast math or fused multiply-add.
- Distance checks compare the original-style list, packed C#, native scalar and SSE2. Arrays are already packed for the native and packed C# arms. Each direction pins the site buffer and crosses the ABI once. Six site counts include a short tail and extra oil sites beyond 512 centers. This measures a lower bound on integration cost. A valid candidate consumes an additional random angle, so directions cannot be moved into a speculative batch.
- The actual placement planner runs at five radii and three seeds with 28 templates of 18 nodes and a synthetic terrain predicate. Check the exact node bit stream and terrain query count across plugins. Each case records two warmups outside the seven timed rounds. The synthetic JSON cases compare two ordered materializations of a star tree, including an explicit one-ULP mismatch.
- For optional historical-file measurements add `-Pairs @($asIs, $custom)` to both calls to Measure.ps1. Use **v13 copies of the same source**, in the same order for each arm. Each path must be in a disposable tree with `isolated.flag`. The runner uses the existing standalone Mono `--optimize=-float32` fixture convention for this mode only. File verification, plan selection and setup are outside the timer. The timed operation is the production plan verifier on a detached synthetic protection index, so it is not a live import.

## Isolated Player protocol

[ScanObservation.cs](Player/ScanObservation.cs) is a separate observation component for a guarded `TitanWorlds.ValidationTests` test host. It is excluded from the standalone project. A private import must drain first. Clone the world, build a detached replay using `MigrationGeneration.Generate`, iterate `ScanObservation.Run` on the main thread, then release the replay in a finally block. Have the host record the actual input pair, product hash, runtime identity, exit and guard checks separately. Do not use real player files.

1. Validate identical inputs and full raw output hashes in independent processes before timing. The first selected planet is also a separate warmup. The primary workload uses seed 20, layout 4, 20 systems / 240 bodies, astrophysics and combat. Secondary fixtures use seed 4645 and a distinct 80-system / 2,560-body layout. Include the full generation, completed scan and exported bytes in the measured time. Capture native terrain and appended vein stages separately. Compare arrays only outside the measured interval.
2. Use three process pairs in baseline/candidate, candidate/baseline, baseline/candidate order for the primary scan and same-input large-save and factory comparisons. Record all observations, including delays and adverse changes. The unit of comparison is the process pair. Planned repeats cannot be replaced with more favorable runs. Any collision with a second game, profiler or Estuary measurement invalidates the timing window. Negative controls, qualification runs and diagnostics do not enter the timed median.
3. Check all 90 planetary factories in the 160,862,300-byte 29659 input at tick 62,018. Use a separate seeded smelting fixture for high entity count. Bound its feed and drain, compare machine state and power at identical ticks and inspect any differences before interpreting speed. Include unselected systems, interrupted save rotation, v9/v10/v11/v12/v13 reads, resave/reload, remote cargo, a 20-system Nebula loopback pair and refusal of upgraded multiplayer worlds.
4. Interactive acceptance is separate. No synthetic input, public rooms, cloud uploads or edits of real saves. Restore the original settings attributes only after continuous exit protection. Keep the test host and probes outside the shipping ZIP.
