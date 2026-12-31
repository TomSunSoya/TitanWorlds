# 1.3.0 galaxy upgrade · Architecture review

**English** · [简体中文](galaxy-upgrade-review.zh-CN.md) · [Product tasks U01–U12](galaxy-upgrade-requirements.md) · [Interaction study](galaxy-upgrade-walkthrough.html) · [Reproduction](../../tests/UpgradeReview/README.md)

> Historical review of the initial prototype. Code links refer to the corresponding current implementations. See [iteration 1 evidence](../release/1.3.0-upgrade-iteration-1.md) for current fixes and open checks.

**2026-12-24 · Hold release acceptance.** Retain the current migration work as an engineering prototype. Address isolation, failure containment, recovery and the scope of approved changes before exposing it to long-running saves. This review does not certify fixes.

## Scope and evidence

The `feat/1.3.0-galaxy-upgrade` working tree moved from `bc9541b` to the local 1.2.0 designer at `38da897`. The migration implementation remains a working-tree delta. The 1.2.0 design proposal in progress was a reference and was not copied into this tree.

The findings distinguish **observations** from synthetic fixtures, **code paths** visible in the implementation and **open questions** requiring Player. No game, personal saves, browser or desktop automation were used. Retain ordinary v9/v10 replay, canonical numbers and exact storage, full file pairing, birth system and built-world protection, and refusal of unknown dependencies. Any future storage or legacy-contract change needs a separate scope decision.

<a id="evidence"></a>
## 1. Characterization results

[UpgradeReview.cs](../../tests/UpgradeReview/UpgradeReview.cs) runs the actual working-tree methods in a separate offline harness. An accepted method call alone does not establish UI reachability, end-to-end migration or a successful game load.

| Case | Observation | Interpretation |
|---|---|---|
| C01 | An old horizontal-rotation target passed `Verify` after changing the draft to retrograde | The method does not establish current intent. The runner has a separate two-digest check |
| C02 | Excluding oil across 19 outer hosts changed 197 mineral rules and pinned 216 automatic themes, including 19 giants | Unrequested changes to theme policy. Counts belong to the 20-host fixture |
| C03 | Moving the second planet earlier changed index 1 from key 2 to key 3. Key 2 moved to index 0 | The old position now points to its moon |
| C04 | A seed referencing a missing hive left the origin Busy and the destination Unsupported | Keep the reverse dependency check and explain both endpoints |
| C05–C06 | An intact candidate refused verification in the same process. With just the verification record absent, `Pending=false` and the pair still parsed as v11 | Missing evidence changes classification |
| C07–C09 | A truncated record raised `EndOfStreamException`. One intact job recovered once and then returned zero. With the bad item first, the second valid job remained hidden | Recovery needs an independent failure boundary for each job |
| C10 | Both original file hashes remained identical | Positive control for the fixture. Power loss and Steam sync remain untested |
| C11 | Swapping stable keys of two same-size rocky planets with opposite titanium choices passed `Select` on a limited host | The current UI hides reordering here. The domain layer still accepts it |
| C12 | Selected-host invalidation left an unselected scan byte-identical | Keep this check and add actual post-load semantics |

## 2. Findings

### P0-1 · Pending identity can disappear and failed verification does not veto the original load

**Observed C05–C06 plus code inspection.** [Pending and VerifyCold](../../src/Migration/UpgradeVault.cs#L60) use a name prefix and a separate file. [ResolveLoad](../../src/GameIntegration/P2Runtime.cs#L371) blocks only a recognized pending save outside an observed session. [End](../../src/Migration/MigrationSession.cs#L95) checks the process and progress after the native load and catches failures as notices. The [load finalizer and save prefix](../../src/GameIntegration/SaveMetadataPatches.cs#L34) do not convert that failure into a rejected world. The save guard checks the destination name. Whether gameplay can advance or save under another name requires Player evidence.

**Change.** Keep candidates physically outside the normal load, continue, autosave and sync namespaces. Bind verification to a specific job and immutable files. Missing evidence must isolate the candidate. Only a special read-back context may open it. Suppress ticks, Save As, exit saves, rotation and lobby use until acceptance. If containment cannot be proved, withhold writing. An accepted v11 slot must load independently of old temporary records. Define an explicit compatibility policy for historical ambiguous copies.

**Exit.** U07–U09 cover absent, truncated and renamed artifacts, same-process attempts, mismatched state and failed hook cleanup. Verify containment beyond button state.

### P0-2 · Approved scope, automatic settings and stable identity diverge

**Observed C01, C02 and C11.** [Current and ProposeMineral](../../src/Migration/MigrationPlan.cs#L36) turn resolved themes into explicit choices before filtering giant and manually edited bodies. [SameStructure and CheckEdit](../../src/Migration/MigrationPlan.cs#L86) compare physical shape without checking key ordering. [Verify](../../src/Migration/MigrationPlan.cs#L192) validates the submitted edit and requires a nonempty result for a changed host. It does not establish equality between approved operations and actual differences. [Run](../../src/Migration/MigrationSession.cs#L186) also compares two digests. A repeatable candidate can still include collateral changes.

**Change.** Separate source facts, user intent and computed results. A resource action may change only the chosen resource on authorized keys. Preserve both the source theme and its automatic/manual meaning. Block the operation if both cannot be represented. For a limited host compare keys, parents, ordering, native identity, seeds, geometry, stellar members and all eight slots. Reject unapproved differences.

**Exit.** U03–U06. The C02 fixture permits the 197 oil edits and disclosed rescans with zero implicit theme pins. C11 must fail in the domain layer. Repeating an earlier setting still requires current authorization.

### P0-3 · Native file splice lacks real-world replay evidence

**Code path and open question.** [ScanSection](../../src/Migration/ScanSection.cs#L19) assumes the verified 29659 layout, a 60-byte record header, 32 bytes per group and a 256 MiB section limit. [Splice](../../src/Migration/MigrationFiles.cs#L131) replaces the total length and observed scan interval. [VerifyImport](../../src/Migration/ScanRebuilder.cs#L52) reads the block on a detached galaxy. The [synthetic file](../../tests/Validation/GalaxyUpgradeTests.cs#L141) lacks the complete playable object graph. Preserved suffix bytes cannot establish that every reference still has the same meaning after ID reuse.

**Change.** Keep exact build and measured stream boundaries. Reject unknown segments. Require full consumption, no duplicate IDs and native target parsing. Demonstrate a one-resource, fixed-ID edit first. Check role replacement, parent changes, addition, removal and combat separately. If splicing cannot be proven, evaluate a controlled native writer with explicit checks for callbacks, upload and save side effects.

**Exit.** U02, U07 and U10 require writer provenance, cold loads, real landing deposits, resave and a second cold load. `NOT_RUN`. There is no observation of damage to a real file.

### P1-1 · Recovery and promotion have separate failure windows

**Observed C07–C09 plus code inspection.** [Recover](../../src/Migration/UpgradeVault.cs#L149) reads records in a loop. [Arm](../../src/Migration/MigrationReader.cs#L33) catches outside the loop. An invalid first record can starve later tasks. `PublishVerified` releases the reads from `VerifyCold` before copying metadata and moving the main. Concurrent replacement and interruption after the final move need tests.

**Change.** Isolate jobs. Return independent recovered, quarantined and retryable results. Journal only controlled task IDs, phases, file identities, lengths and digests. Never accept arbitrary journal paths. At promotion use platform-appropriate sharing, verify candidate identity across same-volume operations, flush and read back before cleanup. Two renames do not make a multi-file transaction atomic.

### P1-2 · Static session state can outlive the active world

[MigrationSession](../../src/Migration/MigrationSession.cs#L19) stores the observer, source, draft and verification state globally. An unarmed load returns early from `Begin`. [Close](../../src/UI/GalaxyUpgradePanel.cs#L97) discards a local unfinished edit while retaining the plan. An A report could be shown after loading B. This does not prove a write to the wrong world.

Bind pause reports to the active load identity. Retain older jobs separately in the main menu. Test A → B, same-name replacement, nested imports, cancellation, unload and reentry. Define separate semantics for closing, navigating back and changing source.

### P1-3 · Selection and comparison use different identities

**Observed C03 plus code inspection.** [Change](../../src/Migration/UpgradeEditor.cs#L76) clamps a positional index after edits. Group removal and plan clearing lack complete impact lists and undo. [Confirm](../../src/UI/GalaxyUpgradePanel.Review.cs#L88) lists target values without full before/after information. Rebuilding the whole panel raises focus and allocation questions.

Use [PlanetTree](../../src/Models/PlanetTree.cs#L210) keys and emission order, [DesignerChanges](../../src/Preview/DesignerChanges.cs#L13) and the current-preview rule in [AutoThemeId](../../src/UI/GalaxySetupPanel.PlanetDesigner.cs#L19). Include galaxy identity and tree generation. Do not select a replacement body after deletion. Refresh authorization after undo and always compare with the frozen source.

### P1-4 · Main-thread work and cancellation need budgets

[PreviewChanges and Run](../../src/Migration/MigrationSession.cs#L158) both invoke [BuildAndReplay](../../src/Migration/MigrationGeneration.cs#L69), potentially generating four galaxies for one review and write. Yielding between bodies does not bound a single generation, encoding pass, file hash or commit. The section limit excludes extra buffers and native objects. No timing or memory claim is supported.

Invalidate stale previews and avoid recomputation on navigation. Keep native creation, theme lookup, copying, disposal, environment checks and authorization on the main thread. Only detached managed data may go to background workers. Retain full hashes, join workers before closing files and avoid cross-transaction caching. Measure each phase, worst frame gap, peak managed and native memory and cancellation latency.

### P1-5 · Explain why Dark Fog blocks an operation

[SavedGalaxyAnalyzer](../../src/Migration/SavedGalaxyAnalyzer.cs#L134) and [CombatReferences](../../src/Migration/CombatReferences.cs#L10) inspect remote links. [GalaxyDependencyIndex](../../src/Migration/GalaxyDependencyIndex.cs#L35) aggregates reasons and counts, losing the details needed to explain endpoints. Real frequencies of empty hives, recycled slots and other ambiguous references are unknown.

Retain typed edges with source, destination, phase, prohibited operation and evidence strength. Unknown scope stops the plan. Localizable risks protect both endpoints. Show every reason. Require identical slot geometry and correct occupancy. A `preserved` marker is insufficient evidence by itself. A planet with no factory can still be a relay or seed target.

## 3. Proposed responsibilities

| Component | Owns | Rejects |
|---|---|---|
| Load observer | One scoped native read, build, methods, fields and hook cleanup | Foreign owners, ambiguous offsets, mismatched scope and residue |
| Source snapshot | Full pair hashes, lengths, writer, build plane, tick and dependency snapshot | Same-name replacement and unsupported companions |
| Policy | Per-host allowed commands with evidence, rechecked during execution | Unknown references, reused protected IDs and forbidden geometry |
| Editor | One draft, 30 commands, stable selection and inverse actions | History for navigation, invalid commands and stale keys |
| Preview | Current result and exact difference set | Stale replies, orphan keys and collateral changes |
| Writer | Private target scans, preserved bytes and verified pairing | Visibility before acceptance or disposal while a worker runs |
| Verifier | Durable recovery and a fresh native read | Same process, mismatched progress and shared failure fate |
| View | Status, next action, reasons and intent | Direct file authorization or simulation control |

Bind a source to both full hashes, lengths, writer and tick. Bind a body to that source, host ID, native seed, tree generation and key or stellar slot. Carry both mappings through generation. Issue a distinct revision for every scope, edit, lock, undo and redo. Bind a preview to the revision, approved field set, dependencies and feature evidence. Immediately before execution verify the source again, both target digests and the complete approved impact. Disclose derived rescans separately. Do not silently narrow the user's plan.

## 4. Recovery and sequence

| Persisted phase | Required behavior after interruption |
|---|---|
| Draft or stale preview | Invalidate approval. No writes from UI state alone |
| Scanning | Cancel, release owned objects and hide partial data |
| Sealing | Complete or isolate the specific job using durable records and both hashes |
| Awaiting restart | Offer only the dedicated verifier, never a playable slot |
| Reading back | Recheck from the start after interruption. Quarantine differences |
| Ready to retain | Recheck the exact verified pair and a free destination |
| Naming or cleanup | Establish ownership and equality before retry. Preserve unrelated slots. Allow cleanup after a completed move |
| Complete | Load independently of the migration session |

**A.** Prove isolation and recovery with P0-1, P1-1 and P1-2. Convert C05–C10 into expected safety assertions.
**B.** Fix the change boundary and identity with P0-2 and P1-3. Promote C01–C03 and C11 to regression cases.
**C.** Prove the single-system baseline for P0-3 with a real disposable save. Keep C12 as a prerequisite.
**D.** Check eight occupied-host slots, live dependencies, later evolution, large saves and latency under P1-4 and P1-5.
**E.** Start release acceptance only after explicit authorization and package freeze. Keep unproven capabilities disabled.

The work in this review is limited to the product design, interactive study, source inspection and synthetic reproduction. Runtime behavior, save fields and patches were not changed during review. See the [offline record](../release/1.3.0-upgrade-offline.md) for evidence boundaries.
