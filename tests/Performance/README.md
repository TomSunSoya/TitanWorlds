# Titan Worlds 1.1.5 performance tooling

**English** · [简体中文](README.zh-CN.md)

The phase-1 experiments measured frozen 1.1.4. Full-version comparisons use
separate pinned product identities. These test tools stay outside the package.

See [test scenarios](Scenarios/README.md) ([简体中文](Scenarios/README.zh-CN.md)) and [S3 blueprints](Scenarios/blueprints/README.md).

## Final 1.1.5 verification

Use [the final protocol](Scenarios/1.1.5-rc2/PROTOCOL.md) and the
[acceptance page](../../docs/release/1.1.5-acceptance.md) for this candidate.
The local 1.1.4 baseline is compared with DLL `5cb076f1…b59a3`.
The [previous save-safe trial](../../docs/release/evidence/1.1.5-rc/superseded-index.json) failed to install an observer on Unity Mono. The loader now uses plain exception handlers and the measurement probe is unchanged.
The [withdrawn localized version](../../docs/release/evidence/1.1.5-final/superseded-index.json)
could commit an unreadable save on Mono at seed 4645. Replay checks both
versions of DSP against this exact orbital period, including the previous
counterexample and the original and overwritten save files. An earlier build
retained a Chinese menu button in an English game. Its
[separate process index](../../docs/release/evidence/1.1.5-recheck/superseded-index.json)
includes this failure and the discarded fixture attempts. No timing result
from a superseded product contributes to the verdict.

For a read-only replay, use Python 3.11 or later at the public repository root.
The operator supplies the private final campaign root, the two checked
deployment files under `dist` and a new or empty output directory outside
both inputs. The command never starts DSP or contacts a distribution service.

```powershell
python -B tests/Performance/Analysis/verify_115_player.py --raw-root <final-campaign> --output <separate-directory>
```

Run the replay from the 1.1.5 delivery checkout. It checks all 167 C# files
compiled by the project along with the project file and the two build and
packaging scripts against the archived input commit. Only these text inputs
are normalized to LF for checkout portability. The verifier also binds
the initial protocol and every extension. It compares
each launch with its preflight, exit, upload guard, raw files and real-file
inventory, then checks physical stock, scenario controls, both cold-load
paths and the input/output pairs from the interactive installation tests.
It recomputes full-window metrics and separate equal-tick statistics. Operator
observations of the screen and clipboard are recorded separately and cannot
be proved from a game log alone. A missing release index or evidence mismatch
returns a nonzero exit code. The output confers no authority to publish.

## Historical 1.1.5 power-fix recheck

The last pre-fix measurements belong to DLL 284f7b4a…72adb. Keep the old raw
trees and plan unchanged. The new inputs are under
[Scenarios/1.1.5-recheck](Scenarios/1.1.5-recheck/). The product manifest pins
the baseline and candidate separately. The unchanged r9 probe is bound to both
products and reads the version from the actually loaded assembly. Never assign
the new DLL to the old ID or reuse an old RunId. The M2 plan is the first
qualification step only. It does not schedule, launch or authorize anything.

For each fresh isolated root, use a sample manifest with the real writer build,
main SHA-256, sidecar SHA-256 and byte count. Use the supplied sample entries
only for byte-identical files. The loader checks the VFSAVE header before
staging and the hashes again after copying. Format 7 has two mode flags before
the version and format 8 has three. The contract may describe an older galaxy.
Only writers 29151 and 29659 are accepted, and a 29659 save must never be fed
to reader 29151. A newly saved cold-load source must match its run's build.
To inspect one main save offline, use
`python -B tests/Performance/Analysis/save_origin.py <sample.dsv> <reader-build>`.
Supply `-ProductManifest` with the new tested-products.json for both preflight
and any later authorized run. Retain the exact reviewed manifest in the
evidence set. The driver test mode uses a hidden TWPerfTestStub executable
and synthetic options; it never selects the real Player executable.

The verifier accepts `--m2-only --evidence <m2-equivalence.json> --raw-root
m2=<isolated-m2> --output <new-output>` for a completed S2 pair. The block
must reference committed plans and manifests, actual report fingerprints,
receipts, tree hashes, matching 56-field checkpoint rows and the two product
identities. This result cannot qualify a release. Only start formal timing
after M2 qualification and guard completion. The full replay compares both
product identities and the actual guard/timing order.

For new full experiments predeclare the complete matrix. Bind the exact
scenario, mode, output window and build to each pair. Use distinct output
slots for paired saves, keeping the input and all simulation settings fixed.
Set the save check's `scenarios` and `mode` selectors to the planned save
groups and include real saves in those groups. A required metric must exist
for every applicable pair. Only a wholly inapplicable group can use
`required: false` with an explicit `notApplicableReason`; a partially missing
group fails. A synthetic fixture without saves cannot qualify a release.
`originalPlanCoverage`, `validatedSubsets` and `releaseStatus` are separate.
Explicit exclusions are retained for diagnosis without certifying completion.
A successful replay still requires independent review.

## Layout

| Path | Role |
| --- | --- |
| `Probe/` | Separate BepInEx/Harmony probe project (`local.perf115.probe`), compiled per game build against an isolated game copy. Never referenced by the production project. |
| `Probe/Pure/ProbeCore.cs` | Dependency-free statistics, feed schedule, and failure-classification helpers shared with the synthetic .NET test project. |
| `Scenarios/` | Scenario definitions, S3 blueprint generator source, frozen S3 blueprint files with hashes, and runner documentation. |
| `Analysis/perf115_analysis.py` | Python 3 standard-library offline analyzer: historical 9-process import, run/group validation, aggregation, comparison, Markdown/JSON output. Does not need DSP or game files. |
| `Tests/test_analysis.py` | Synthetic Python tests for statistics, failure detection, state isolation, aggregation, comparison, and historical import. |
| `Tests/ProbeTests.csproj`, `ProbeTests.cs` | Synthetic .NET tests for probe math, feed schedule, and state rules. |
| `../../scripts/Run-Performance.ps1` | Structured plan driver: preflight only, unique RunId, sequential order, timeout, cancel, read-only options guard, tail protection, resume without overwriting raw results; writes external `process-resources.csv` samples; optional `parallelThreadCount`/`autoThreadStrategy` plan keys configure the isolated `ParallelFramework` worker count (probe `identity.json` records `actualWorkersAtMenu`). |

## Analysis commands

```powershell
# Recompute the historical 1.1.1/1.1.3/revision-2/native nine-process data
python tests/Performance/Analysis/perf115_analysis.py history `
  --runs <historical-runs-dir> --output <out>/history.json --markdown <out>/history.md `
  --published <1.1.4-r1.json> --independent <independent.json>

# Validate one or more new run directories
python tests/Performance/Analysis/perf115_analysis.py validate --run <run-dir> [--run ...]

# Aggregate by build x scenario x mode x configuration
python tests/Performance/Analysis/perf115_analysis.py aggregate --run <run-dir> ... --output <out>/aggregate.json

# Compare two arm sets (probe overhead, resolution, etc.)
python tests/Performance/Analysis/perf115_analysis.py compare --a <run-dir> ... --b <run-dir> ... --output <out>/compare.json

# Sanitized report with revision-5 correction mapping (r4 raw originals read-only)
python tests/Performance/Analysis/phase1_report.py `
  --root <r4-raw-root> --excluded <r4-raw-root>/excluded-runs.json `
  --plan <r4-raw-root>/plans/b1c.json --plan <r4-raw-root>/plans/b3b-save.json `
  --plan <r4-raw-root>/plans/b3b2-cold.json `
  --legacy-revalidation <r2-legacy-revalidation.json> --historical <r2-history-verify.json> `
  --probe-builds <r4-raw-root>/probe-builds-b1.json `
  --probe-builds <r4-raw-root>/probe-builds-b3save.json `
  --probe-builds <r4-raw-root>/probe-builds.json `
  --corrections docs/release/evidence/1.1.5-phase1-r4-corrections.json `
  --include-b-analysis `
  --evidence-out docs/release/evidence/1.1.5-phase1-performance.json `
  --markdown-out <out>/summary.md

# Offline regression tests
python -m unittest discover -s tests/Performance/Tests
dotnet run --project tests/Performance/Tests/ProbeTests.csproj -c Release
pwsh -NoProfile -File tests/Performance/Tests/test_driver_safety.ps1

# Revision-7 r6 supplementary analysis (read-only over retained r6 root)
python tests/Performance/Analysis/s2_phase_r7_supplement.py --root <r6-root> --experiment tests/Performance/Scenarios/s2-production-phases.json --out r6-supplement.json --markdown-out r6-supplement.md

# Revision-7 synchronized vs delayed group resume (r7 probe; after authorized isolated runs)
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m2-plan.json -PreflightOnly
if ($LASTEXITCODE) { throw 'M2 preflight failed' }
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m1-plan.json -PreflightOnly
if ($LASTEXITCODE) { throw 'M1 preflight failed' }
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m2-plan.json
if ($LASTEXITCODE) { throw 'M2 batch failed' }
python tests/Performance/Analysis/s2_resume_compare.py --root <isolated-root> --experiment tests/Performance/Scenarios/s2-resume-sync-delayed.json --m2-only --expect-probe-sha <sha256> --out m2-gate.json --markdown-out m2-gate.md
if ($LASTEXITCODE) { throw 'M2 material or phase validation failed' }
# M2-only success permits timing but always leaves formalConclusion false.
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m1-plan.json
if ($LASTEXITCODE) { throw 'M1 batch failed' }
python tests/Performance/Analysis/s2_resume_compare.py --root <r7-root> --experiment tests/Performance/Scenarios/s2-resume-sync-delayed.json --out r7-resume.json --markdown-out r7-resume.md --expect-probe-sha <sha256>

# Revision-6 S2 production / supply-pause paired experiment
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-phase-m2-plan.json -PreflightOnly
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-phase-m2-plan.json
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-phase-m1-plan.json
python tests/Performance/Analysis/s2_phase_compare.py --root <isolated-root> `
  --experiment tests/Performance/Scenarios/s2-production-phases.json `
  --expect-probe-sha <r6-probe-dll-sha256> `
  --out <out>/s2-phase-analysis.json --markdown-out <out>/s2-phase-analysis.md

# Revision-7 supplementary recomputation over frozen revision-6 raw data
# (keeps original r6 evidence JSON/Markdown untouched; full/ex-feed-neighbor
# sensitivity, P99/mean/max/thresholds, spike frame mapping and M2 conservation)
python tests/Performance/Analysis/s2_phase_r7_supplement.py `
  --root <r6-isolated-root> --experiment tests/Performance/Scenarios/s2-production-phases.json `
  --probe-sha 1788174da63a29c77f57ef38e40305f11332008acfbbc64deffc9a2f458b28f7 `
  --out <out>/r6-supplement.json --markdown-out <out>/r6-supplement.md
```

`phase1_report.py` also accepts `--corrections <json>`: it applies documented
excluded-reason overrides, verifies expected M2 checkpoint hashes against raw
digests, and carries the correction notes/non-destructive-check qualification
into the sanitized evidence. Raw r4 directories are never edited.

Revision-5 driver safety tests simulate first-success/second-exception,
cancellation between runs and during an owned run, `WaitForExit` failure with a
still-alive owned process, delayed natural exit, process-exited write failure,
guard-receipt write failure before the unique receipt, and last-guard-receipt
write failure after the unique receipt (which must persist the batch error).
While a process is still alive the driver never records the current time as an
exit; it stops the queue, retains `batch.lock` and the read-only options guard
until the owned process is confirmed exited, then enforces the 120 s tail from
that real exit time.

The analyzer enforces: positive window duration, exact CSV columns, frame/tick
consistency and continuity, frame count/tick delta agreement, isolated identity
and frozen product/build hashes, no probe-caused feature fallback or protected
method patch, no residual patches, no mixed identities in a group, duplicate
RunId rejection, warmup boundary, feed schedule and bounds, save/sidecar hash
and length agreement, cold-load same-tick qualification and row-by-row state
agreement, and process-count semantics where windows are never counted as
independent processes. P50 uses the usual median (even count averages the
middle two); P95/P99 use the sorted ceil(p*N)-th sample. FPS and TPS are
measured as count divided by the same window wall-clock seconds, not the
reciprocal of median durations.

Revision-5 strict rules (probe version `perf115-probe-1.1.0-r5`; retained r4
raw runs are still accepted as `perf115-probe-1.1.0-r4`):

- Batch PASS requires a non-empty expected ID set and `validRunIds == expectedRunIds`.
  Planned exclusions, missing or empty directories, conflicting plans, undeclared
  extra runs and dangling exclusions fail with a nonzero exit; out-of-plan
  historical exclusions with a reason are allowed.
- Cold load requires saved/expected/ready/cold ticks equal and per-planet `Tick`
  equality, non-empty complete unique planet sets, `sameTickCompared=true` and
  `sameTickStateMatches=true`, plus strict non-null summary fields, complete
  expected/ready/continued row schemas, recalculation of entities,
  structure/connection fingerprints, inventory/belts/inserters/device buffers
  (including exact 64-bit `TickCheckFingerprint` comparison) and cycle
  continuation arithmetic from rows. The independent `cold-load-fingerprint.json`
  must equal the report summary. Same-tick r5 freeze metadata must be enabled,
  engaged and compensated from `savedTick` to `savedTick+1` for both first and
  last skipped frames; otherwise the run is rejected.
- A `+1` frame ordinary observation is explicitly named
  `coldLoadObservation=native-first-frame` in the plan; the probe performs no
  freeze/compensation, records the first logic frame after load, and repopulates
  power/register transient fields after that frame. It is reported as
  `native-first-frame-observation`, never as same-tick acceptance. In this mode
  the at-ready comparison is limited to static structure fields (counts,
  structure fingerprint); dynamic fields/fingerprints and `expectedFingerprint`
  are checked against their own row sets, while native first-frame rows must
  match the first logic tick and recompute entities/power/register aggregates,
  with frozen raw/compensated ticks null. Same-tick runs record freeze
  engaged/skipped/compensated ticks and both raw/compensated ticks.
- Guard validation chains launch -> process-exited -> guard receipt (RunId, PID,
  start/exit times, batch adjacency, options/state) with required non-empty
  strict fields and unconditional comparisons, and rejects `guard.error`,
  `cancelled`, protection failures and time inconsistencies. Identity records
  must match RunId/build/mode/scenario/PID/start time. `guardAudit` lists every
  launch, attaches receipts by batchId/path even when an exit row is missing so
  batch errors/cancellation remain visible, and reconciles receipt exits with
  run directories, launches and process-exited receipts (unknown/ghost exits,
  duplicate PIDs, missing receipts or count mismatches fail the chain).
  Historically missing receipts are marked and never reconstructed.
- M2 validation cross-checks every report checkpoint against
  `m2-checkpoints.csv` (strict base-10 integers in both CSV and report;
  `scanMs` finite/zero convention), associates `m2-components.csv` rows by
  scan/planet/tick/phase/kind/assembler and entity bindings, validates save rows
  against the complete row schema and `saved-fingerprint.json`, and recomputes
  recipes, active/cycles/time/energy, first-slot arrays (1-8 slots, non-empty),
  aggregator buffers and `TickCheckFingerprint`. Inventory slot counts and
  box/station slot-detail aggregates, station orders and capacities are
  recomputed; report/CSV `scan_ms` conventions are checked. Mode flags, resource
  CSV values/availability/coverage/report managed+GC cross-checks, exact
  `process-resources.csv` header/values, per-row counter gaps, worker-boundary
  enabled counts/sample counts, extra observation long windows and the guard tail
  are checked for every strict run. `componentDetail` is rejected for S2 at plan
  and probe-config validation rather than silently producing no detail file.

## Probe configuration and outputs

A run directory receives `probe-config.ini`, `upload-guard.txt` and (for FIX
runs) `fixture-spec.ini`/`fixtures/`. The probe verifies 16 preloaded upload
stubs active, loaded product path/SHA-256/version, DSP assembly disk hash/MVID,
Unity/BepInEx versions, isolated document folder, framebuffer size and
mute/upload-ban flags before loading. It writes:

- `identity.json`, `run-probe-report.json` (status, stage, assertions,
  measurements, windows, feedSummary, checkpoints, probe version), and for FIX
  runs `prefabs.json`/`inspect.json` when requested.
- M0: `<window>.frames.csv` only plus window summary.
- M1: `<window>.frames.csv`, `<window>.ticks.csv` (wall_ms, 15 named main/worker
  native task spans, event column), `<window>.resources.csv` at >=0.5 s.
- M2: M1 window files plus `m2-scans.csv` (one unique scan event per checkpoint),
  `m2-checkpoints.csv` (planet rows referencing `scan_id`, raw power and `*_w` =
  raw x 60 columns, `box_slots` and all-item box storage / assembler buffer sums),
  `m2-components.csv` (when small enough), `saved-fingerprint.json`/`saved/`
  artifacts when saving (never clearing checkpoint rows), and
  `cold-load-fingerprint.json` when verifying cold load (sidecar/sha/bytes plus
  at-ready vs continued state).
- Revision 2 uses one unified probe source (`perf115-probe-1.1.0-r2`) built for
  both game builds (same DLL hash in this round) with config switches:
  `diagnosticSmeltConflict=1` simulates a foreign Harmony owner on
  `GameLogic::_assembler_parallel` so the product `SingleInputSmelt` group falls
  back to native; `disableNativeCounters=1`, `disableMetricRead=1`,
  `disableResources=1` triangulate M1 overhead. Baseline plans omit these keys.
  The driver writes every run's options from `setup/options-template.xml`,
  explicitly sets and reads back `ParallelFramework` `ParallelThreadCount` and
  `AutoThreadStrategy` (1, with actual worker captures matching requested in
  round 2), and the probe records actual workers at menu, after load and at each
  window start/mid/end. Disabled counters/metrics/resources are recorded as
  false/blank with reasons; unavailable Process working-set/private fields are
  blank with availability flags while real zero values and managed/GC samples
  remain.
- The driver also samples the owned process externally every ~0.5 s into
  `process-resources.csv` (`offset_ms,cpu_ms_total,working_set_bytes,
  private_bytes,peak_working_set_bytes`); this supplements the probe's own
  `resources.csv` managed/GC/CPU samples.
- Probe patches are limited to `GameLogic.LogicFrame` and load/save timing
  methods; protected product conflict methods are audited and never patched.
  Observers are removed before quit and logged as `TW_PERF_OBSERVERS_REMOVED`.

All timings use the monotonic `System.Diagnostics.Stopwatch` (frequency printed
in identity); native task counters use `PerformanceCounter.Frequency` (10 MHz
in these runs, verified separately from Stopwatch). Logic-frame wall time is
captured at the native return boundary before feed, checkpoint, hashing, stats
or file output; those extra tasks are recorded separately. Samples are stored
in preallocated per-run buffers and written after the window; overflow is
explicit and invalidates the run. M0 disables `PerformanceMonitor.CpuProfilerOn`
and `DeepProfiler.watchEnabled`; M1/M2 enable them for native counters.

## Probe build (revision-7 single entry)

Probe version `perf115-probe-1.1.0-r7` adds the revision-7 split-resume mode on
top of r6: optional plan/probe keys `feedSplitTick` (64-bit logical tick after
`feedResumeTick`, never coinciding with the feed cadence) and
`feedDelayedResume`. Both arms traverse and record every controlled smelter at
the split tick with no clear. With delayed resume, the fixed parity groups
`(planetId + assemblerId) % 2 == 0` (early) and `== 1` (delayed) are split: at
the resume tick only the early group is supplied while all output is cleared;
at the split tick only the delayed group is supplied and output is not cleared.
Arm S supplies all at resume and passes through the same split traversal. Feed
records add `supplyMode`, actions such as `supply-early+clear` /
`supply-delayed-only` / `traverse-only`, per-group affected/active/supplied/
cleared/provided/output/cycles/served/produced-stock/needs-stock fields, and
M2-only 10-bucket time-progress histograms for both groups (empty strings in
M1). Old r4/r5/r6 plans, reports and strict validation remain unchanged;
See the [r7 Player results](../../docs/release/1.1.5-phase1-r7-player.md)
for the frozen probe, actual batch order, inventory checks and frame weighting.
Unity reports fullscreen mode in `identity.json`. The driver records the thread
strategy in `launch.json` and `options-readback.json`. The analyzer verifies
these against the plan. Zero-tick frames contribute both latency and elapsed
time to the next tick, or to the final tick if they trail the recorded window.

`Analysis/s2_resume_compare.py` validates and analyzes the r7 experiment.
it checks per-arm and per-M1-process group cycle/provided/cleared/inventory
equivalence (`16 * group devices`, total `31,881,632` cycles), validates M2
split/stable progress histograms and checkpoint WIP progression, documents the
`[12960,13920)` timing vs `(12960,13920]` material boundary, requires 2402 goal
snapshots on S/D M2 and M1 runs, excludes any invalid M1 process from pairing
or peak conclusions, and separates `INTERVENTION_NOT_ESTABLISHED` from
established-without-split and established-with-peak-split results.

Probe version `perf115-probe-1.1.0-r6` retains the revision-5 behavior and adds
absolute feed stop/resume ticks (`feedStopTick`, `feedResumeTick`,
`feedClearDuringPause`) with explicit supply/clear action counts. During the S2 pause arm, clear-only events keep the same
160-tick cadence without supplying
input. Feed records include `action`, `supplyEnabled`, `clearEnabled`,
`suppliedAssemblers`, `suppliedChanged`, `clearedAssemblers`, `clearedNonZero`;
goal snapshots carry `target2402` and are also captured after finalize. Legacy
r4/r5 plans and reports keep their original canonical signatures and strict
validation (r4 21-run evidence regenerates byte-identically). The paired r6
analyzer is `Analysis/s2_phase_compare.py`.

The r7 S/D runs use their frozen probe. For subsequent cold-load tests, r8
arms a one-shot capture after the ready snapshot. It scans at the end of the
next `GameLogic.LogicFrame`, before any probe feed, without changing time.
Strict validation requires `firstLogicTick == readyTick + 1`, a matching
tick on every row and, for r8, proof of the postfix capture. A later tick
is a delayed observation and cannot qualify even if both files agree.

Probe version `perf115-probe-1.1.0-r5` records cold-load freeze provenance
(`freeze`: enabled/mode/engaged/skippedFrames/compensatedTicks/raw+compensated
ticks) and supports `coldLoadObservation=native-first-frame` (no freeze,
captures the first logic frame after ready and its power/register transient
fields; ready comparison is static-structure only because connections can
change after one tick). Same-tick runs assert `sameTickCompared` and
`sameTickStateMatches` (including `TickCheckFingerprint`) in the probe, use the
shared `PerfStateRules` qualification helpers, and are re-validated offline.
The probe resets the feed phase label to `outside` after windows/save/cold
stages and rejects S2 component detail in config. The r4 probe source/runs
remain valid revision-4 history.

Commit the probe source first, then build from a clean tree with `build_probe.ps1`.
It injects the real commit, a deterministic source-tree SHA-256 (`probe-source-tree-v1`:
sorted relative paths with `/`, UTF-8 path + LF, and file bytes with CRLF/CR normalized to LF),
the SDK version, dependency hashes and path-free build arguments; direct `dotnet build`
without those properties fails visibly.

```powershell
tests/Performance/Probe/build_probe.ps1 `
  -GameCopy <clean-isolated-game-copy> -BuildId 29659 `
  -ProductDll <isolated-root>/samples/TitanWorlds-1.1.4.dll `
  -Output <isolated-root>/build/probe29659 `
  -ManifestPath <isolated-root>/probe-builds.json -BuildLabel primary
# repeat with -BuildLabel rebuild and compare DLL SHA-256; do the same for 29151.
```

The driver requires `<root>/probe-builds.json`, verifies the staged probe hash against
the manifest's independent rebuild labels, and passes the manifest SHA in `launch.json`.
Validator/plan signatures are shared through `perf115_analysis.py` (`plan-signature`,
`validate`, strict default; historical evidence requires explicit `--allow-legacy`).

Build once per isolated game copy (29151 and 29659). The project refuses to
build without an explicit `GameCopy`; references are `Private=false`, so no
game or product assembly is copied into the probe output. The diagnostic probe
binary is produced from the same source with the optional diagnostic keys and
is kept under a separate output directory; baseline runs stay on the frozen
core binary and every run's `launch.json` records the exact probe SHA-256.
