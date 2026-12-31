# 1.3.1 · Reproducing the hotspot study

Use the [study protocol](../../../docs/architecture/1.3.1-performance.md). These tests run locally on Windows x64. Nothing in this folder is included in either shipping project. The native probe is built for the benchmark only. No game DLLs, player data or native binaries are distributed.

## Recalculate the report without DSP

Use Python 3.11 or later at the repository root. This path only reads the committed JSON and synthetic test fixtures. It verifies the paired order, exclusions, medians, smelting balance, save lengths, sampled progress and reported combat variation. It cannot independently replay a game session.

```console
python -B tests/Performance/Hotspots131/verify_evidence.py
python -B -m unittest discover -s tests/Performance/Hotspots131
```

## Offline Mono

Use a verified isolated DSP 0.10.35.29659 reference with BepInEx 5.4.17.0, .NET SDK 10, Python 3.11+ x64 and a MinGW-w64 GCC compiler. Pass absolute paths to the game copy and the **extracted** 1.3.0 core. Run at the repository root. Use a new empty output directory for each comparison. Keep the same benchmark binaries for both arms.

```powershell
$lab = 'tests/Performance/Hotspots131'
$bin = "$lab/bin/Release/netstandard2.1"
$expected = '64c91ab4f234a64abc5b266f933b9454dd42ff7d94079de44806ac1b4197b6d7'
dotnet build "$lab/Hotspots.csproj" -c Release "-p:GameCopy=$game" "-p:TestPlugin=$reference"
if ($LASTEXITCODE) { throw 'Build failed' }
g++ -std=c++17 -shared -static -O3 -ffp-contract=off -fno-fast-math -Wall -Wextra -Werror -o "$bin/tw_relief_probe.dll" "$lab/relief.cpp"
if ($LASTEXITCODE) { throw 'Probe build failed' }
$probe = (Get-FileHash "$bin/tw_relief_probe.dll").Hash
python -B "$lab/check_distance_edges.py" --expected $probe
if ($LASTEXITCODE) { throw 'Spacing boundary mismatch' }
python -B "$lab/run_mono.py" $game $reference check --expected $expected
if ($LASTEXITCODE) { throw 'Difference detected' }
& "$lab/Measure.ps1" -GameCopy $game -Plugin $reference -ExpectedSha256 $expected -Name baseline -Output $out
python -B "$lab/summarize.py" $out --out "$out/baseline.json"
```

Repeat the last check and measurement commands with the candidate plugin and its verified hash, naming the log `candidate-kernels.log`. Run `python -B "$lab/summarize.py" $out --candidate candidate --out "$out/comparison.json"`. A non-zero exit is a failure. Preserve both stdout and stderr for failed attempts. Measure in an idle window. The preflight blocks concurrent Estuary and DSP processes.

- The height cases cover every possible input height at 45 scale/shore settings plus SIMD tails. Another 15 complete input sets cover recessed liquid. Timed arrays include small negative controls, 200 and 320 precision, one initial copy per call, full table construction, pinning and interop. The C++ scalar and AVX2 test covers the ordinary shoreline. It does not approximate the recessed path. A wrong ABI must refuse before writing. The CPU fallback is scalar. Build without fast math or fused multiply-add.
- Distance checks compare the original-style list, packed C#, native scalar and SSE2. Arrays are already packed for the native and packed C# arms. Each direction pins the site buffer and crosses the ABI once. Six site counts include a short tail and extra oil sites beyond 512 centers. This measures a lower bound on integration cost. A valid candidate consumes an additional random angle, so directions cannot be moved into a speculative batch. A separate untimed test places the closest site at the exact rejection boundary and one float on either side. It checks all lanes, tails and a site outside the declared length against a stepwise binary32 calculation.
- The actual placement planner runs at five radii and three seeds with 28 templates of 18 nodes and a synthetic terrain predicate. Check the exact node bit stream and terrain query count across plugins. Each case records two warmups outside the seven timed rounds. The synthetic JSON cases compare two ordered materializations of a star tree, including an explicit one-ULP mismatch.
- For optional historical-file measurements add `-Pairs @($asIs, $custom)` to both calls to Measure.ps1. Use **v13 copies of the same source**, in the same order for each arm. Each path must be in a disposable tree with `isolated.flag`. The runner uses the existing standalone Mono `--optimize=-float32` fixture convention for this mode only. File verification, plan selection and setup are outside the timer. The timed operation is the production plan verifier on a detached synthetic protection index, so it is not a live import.

## Optional full placement trial

The distance microbenchmark starts from packed inputs. Test the additional cost of integration with the real placement loop separately. The builder substitutes a single source in a private MSBuild intermediate directory. It checks the source shape, leaves the shipping project alone and never stages the result in a ZIP. Use the same benchmark host, probe and paths as above.

```powershell
python -B "$lab/build_native_trial.py" $game
if ($LASTEXITCODE) { throw 'Trial build failed' }
$trial = (Resolve-Path "$lab/obj/NativeTrial/out/TitanWorlds.dll").Path
$sha = (Get-FileHash $trial).Hash
python -B "$lab/check_trial_fallback.py" $game --expected $sha
if ($LASTEXITCODE) { throw 'Trial routing or output differs' }
$oldTrial = $env:TW_TRIAL
try {
    $env:TW_TRIAL = 'sse2'
    & "$lab/Measure.ps1" -GameCopy $game -Plugin $trial -ExpectedSha256 $sha -Name trial -Output $out
    python -B "$lab/summarize.py" $out --candidate trial --native-trial --out "$out/comparison-trial.json"
    if ($LASTEXITCODE) { throw 'Trial evidence mismatch' }
} finally {
    $env:TW_TRIAL = $oldTrial
}
```

Supply the same optional `-Pairs` argument used for the baseline. The full trial is x64 only. It uses a C ABI, a 16-byte site record, a pinned contiguous array, an explicitly bounded count and a scalar tail. Keep the order of terrain queries, random draws and candidate scoring intact. In the guarded Player compare the **same trial assembly** with `TW_TRIAL=managed` and `TW_TRIAL=sse2` in separate processes. Verify the private `AreaVeinClusters.ProbeCalls` counter after scanning (zero vs positive). Compare raw data to both ordinary packages before timing. This diagnostic DLL never belongs in a plugin distribution.

## Isolated Player protocol

[ScanObservation.cs](Player/ScanObservation.cs) is a separate observation component for a guarded `TitanWorlds.ValidationTests` test host. It is excluded from the standalone project. A private import must drain first. Clone the world, build a detached replay using `MigrationGeneration.Generate`, iterate `ScanObservation.Run` on the main thread, then release the replay in a finally block. Have the host record the actual input pair, product hash, runtime identity, exit and guard checks separately. Do not use real player files.

1. Validate identical inputs and full raw output hashes in independent processes before timing. The first selected planet is also a separate warmup. The primary workload uses seed 20, layout 4, 20 systems / 240 bodies, astrophysics and combat. Secondary fixtures use seed 4645 and a distinct 80-system / 2,560-body layout. Include the full generation, completed scan and exported bytes in the measured time. Capture native terrain and appended vein stages separately. Compare arrays only outside the measured interval.
2. Use three process pairs in baseline/candidate, candidate/baseline, baseline/candidate order for the primary scan and same-input large-save and factory comparisons. Record all observations, including delays and adverse changes. The unit of comparison is the process pair. Planned repeats cannot be replaced with more favorable runs. Any collision with a second game, profiler or Estuary measurement invalidates the timing window. Negative controls, qualification runs and diagnostics do not enter the timed median.
3. Check all 90 planetary factories in the 160,862,300-byte 29659 input at tick 62,018. Use a separate seeded smelting fixture for high entity count. Bound its feed and drain, compare machine state and power at identical ticks and inspect any differences before interpreting speed. Include unselected systems, interrupted save rotation, v9/v10/v11/v12/v13 reads, resave/reload, remote cargo, a 20-system Nebula loopback pair and refusal of upgraded multiplayer worlds.
4. Interactive acceptance is separate. No synthetic input, public rooms, cloud uploads or edits of real saves. Restore the original settings attributes only after continuous exit protection. Keep the test host and probes outside the shipping ZIP.

## Recheck Player measurements

The [case order](PLAYER.md) is fixed. For the archived local test directory `$run`, the following commands run without starting DSP. The output path must be new.

```powershell
python -B -m unittest discover -s "$lab"
python -B "$lab/player_results.py" $run scan sc1-base:sc1-next sc2-base:sc2-next sc3-batch-base:sc3-batch-next --qualification q0-active:q1-active --out "$out/scans.json"
python -B "$lab/verify_save_payload.py" $run
```

Supply each pair in control/candidate order. The tool checks AB, BA, AB process chronology, the save writer in the actual VFSAVE header, full input hashes, observer and game identities, settings, guard receipts and log status. It rejects competing runs and verifies that the measured output matches the qualification output. `dense` requires 13 equal tick snapshots with production progress and full power. `upgrade-profile` uses the median of the four post-warmup previews and separate verification times, with all five results required to agree. For `scan --trial`, the two arms are `managed` and `sse2`. Each needs its own routing proof in `kernel-count.txt`. Qualification timings are never included. The final change is the median of the three individual percentage changes.

The [large-save measurements](../../../docs/release/evidence/1.3.1/large-formal.json) include six new manual saves. The last command checks the VFSAVE writer, both complete hashes, size, sidecar linkage and contract before comparing the protected header fields and every byte following the length-prefixed PNG across the six outputs. The save timestamp and game-generated preview may vary. This comparison is diagnostic only. Production always verifies the entire main file, including its preview, against the paired metadata.

The public [baseline](../../../docs/release/evidence/1.3.1/baseline.json), [Mono rounds](../../../docs/release/evidence/1.3.1/mono.json) and [scan receipts](../../../docs/release/evidence/1.3.1/scans.json) contain numerical samples, hashes and synthetic identities only. The guarded host, commercial game files and disposable save pairs stay local. The offline kernel study can be reproduced without those saves.

## Dark Fog timing of damage

This separate functional diagnostic follows differences in the beam count in the initial assault sample. It does not enter any performance metric. Link [AssaultObservation.cs](Player/AssaultObservation.cs) only into the isolated test host. Use the same 29659 v13 Dark Fog pairs at tick 2,290 for each version. Record the ordinary state at 2,590. Pass the observer a synchronous dispatch of eight units of the first formation and four of the second from the same ground base toward the same occupied factory. Call `Step` from `FixedUpdate` with the first tick set to 2,650 and the duration to 7,200 ticks. The observer rejects a missing tick. Write the TSV once outside the interval, record the state again at 10,090 and quit without saving.

The original transport and combat probes use the same snapshot format. It does not include the per-tick HP totals. Compare those separately. Run the as-is copy in base, next, next, base order. Run the customized copy in next, base, base, next order. Keep within-version comparisons and every cross-version pairing. A change in the sum of maximum HP or entity count can change which targets contribute to a total. Equal counts and capacities cannot establish individual identity.

```powershell
python -B "$lab/compare_assault.py" $run --out "$out/assault-fixed.json"
```

The script validates completeness and reports differences even when a trace has the expected endpoints. Review the columns and their first and last affected ticks before drawing conclusions.
