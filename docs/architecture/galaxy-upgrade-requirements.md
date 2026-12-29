# Titan Worlds 1.3.0 · Designing a galaxy upgrade

**English** · [简体中文](galaxy-upgrade-requirements.zh-CN.md) · [Interaction study](galaxy-upgrade-walkthrough.html) · [Architecture review](galaxy-upgrade-review.md)

**Proposal 0.2 · For review · 2026-12-24**

Based on the 1.2.0 designer at `38da897` and the 1.3.0 working copy. This document describes the intended experience. The [prototype notes](galaxy-upgrade.md) describe the existing implementation. Keep real campaigns out of the experimental build.

### Three paths to review first

Open the [offline study](galaxy-upgrade-walkthrough.html). It starts with an analyzed 20-system sample. Choose **English** to switch languages, **Save** to start at step one or **Reset sample** to return to the initial scope.

1. **Inspect restrictions.** Compare #15, #17 and #7. Follow the incoming seed from #7 back to #12.
2. **Confirm identity.** Add a moon to III in #15. Require titanium, move the moon to IV, undo once and review the changes. Language and layout switches should retain both the draft and the selection.
3. **Take a failure path.** Try a changed source during review. In another run, simulate a lost receipt while awaiting restart and check that the final keep action stays unavailable. Reset and complete the normal path.

The study models one new 2× moon, a subset of themes and rotations, 14 minerals and one batch oil rule. Positions, hive slots and progress are illustrative. Refreshing the page clears its in-memory state. The study does not read saves, compute physical clearance or implement the complete 1.2.0 editor.

## 1. The first player task

> I want to add a moon with titanium to Seren III. The map already shows resources there. Can I still edit it? What happens to my factories and the nearby Dark Fog? How do I get back to my original game?

A successful first run should answer all three questions without exposing the player to format versions, scan queues, verification records or internal file names.

- **Which progress am I editing?** Always show the selected slot, save time, playtime and mode. The source is the saved moment. Later progress belongs to another save.
- **What will change?** Show the affected systems, parent bodies, before and after values, scan scope, exclusions and anything that still has to be calculated.
- **What is my way back?** Keep the original independently playable. Hold the copy outside normal play until it passes verification and the player explicitly keeps it.

Put **Upgrade a copy** next to the selected save in the load screen. Surface **Resume verification** at the main menu. The pause menu can show a read-only report only when it belongs to the loaded world. Keep regular new games, loads and compatibility diagnostics unchanged. Keep the independent process check, with the application identifying the correct verification task.

## 2. Relationship to 1.2.0

The 1.2.0 designer proposal is being reviewed in another working tree. Its D01–D10 task language and illustrative 20-system world inform this design. The proposed view has not shipped with `38da897`. That commit fixes the stale automatic theme label.

| Shared design | New game in 1.2.0 | Saved copy in 1.3.0 |
|---|---|---|
| Entry and goal | Edit the Master draft and start a new game | Bind an existing save and keep a verified copy |
| Navigation | Map, persistent body tree, orbit view and inspector | Same interactions plus travel evidence and per-command permissions |
| Automatic settings | Read resolved values from the current valid preview | Also show the original values. Preserving a result must leave the original player intent intact |
| Comparison | Consecutive valid drafts | Original save against the latest proposal. Keep edit history separately |
| History | 30 actions, undo, redo and repair | One undo for a batch. Locks and new requests invalidate prior authorization |
| Boundaries | Import profiles and start worlds | No seed changes, system-count changes, wholesale profile replacement or start-game action |

Share selection, projection, differences, controls and translations. Keep the save operation independent of the new-game authorization path. Match the 1.2.0 dark palette, cyan focus and gold home marker.

## 3. Five steps

| Step | Player action | Outcome and exit |
|---|---|---|
| 1 · Save | Select the exact manual save and analyze it | Check writer, pair, dependencies and disk space before entering any playable world. Explain exclusions. Normal loading remains available |
| 2 · Scope | Select from the map or list | Name five exclusive eligibility states and explain scan status separately. Zero eligible hosts should lead to a useful reason and a different source |
| 3 · Design | Apply one explicit rule or work on a system | Only the draft changes. Keep focus and undo history. Navigation does not generate a galaxy |
| 4 · Review | Compare the proposal against the source | Show player instructions, computed values, collateral changes, preserved objects and rescan cost. Block stale, empty, unsupported and unapproved changes |
| 5 · Verify | Create an isolated copy, restart manually, resume and confirm | Block normal play, Save As, autosaves, exit rotation and multiplayer for pending tasks. Show both slots after publication |

**Technical dependency.** DSP creates the galaxy before importing travel history, scans, factories and combat. A trustworthy analysis requires a controlled full load. Demonstrate containment before the first simulation tick and any save side effects. Until then, display verifiable file-level information only. A missing dependency list cannot imply permission to edit. The study only changes in-memory examples.

### Walkthrough

1. In the sample Voyage save, inspect #15 Seren. All four bodies have scans and there is no recorded visit. Explain that remotely viewed resources may change. Lock and unlock the host.
2. Select rocky planet III at 3×. Add a 2× moon. The new moon becomes the selection. Set titanium to Required. Show the actual amount as pending until a real scan.
3. Try to move it to planet I. A 2× moon exceeds its 1× parent. Keep the draft. Choose IV, confirm and undo once. The same moon, size and titanium rule must be selected under III.
4. Inspect #17 Delta. Show two occupied slots among eight retained orbits. Structure is locked. Offer only a verifiable local property change. For a seed in flight, show both endpoints with no override.
5. Review only changed hosts, edit and compare again against the same original. Create a separate candidate, simulate a restart, verify and explicitly keep it. Show both names.

### Quick rule

Offer a named, specific operation such as excluding crude oil on eligible rocky bodies. Default to the current system. Require an explicit scope expansion and list all changes and exclusions before applying. Do not create a new file simply to advance the version number.

Skip locked bodies, giants, protected hosts, edited systems and bodies with explicit rules for this resource. Bind the decision to the exact stable keys. A filter change cannot broaden the approved set. Cancel leaves the draft untouched. One undo restores the entire batch. Block any unapproved field difference. In the [C02 prototype review](galaxy-upgrade-review.md#evidence), 197 oil changes also turned 216 automatic themes into explicit choices. [Iteration 5](../release/1.3.0-upgrade-iteration-5.md) recorded the same 197 changes with all automatic themes preserved.

## 4. Protection model

| State | Evidence and player options |
|---|---|
| Editable ○ | No known protected dependency. An automatic scan alone does not exclude a host. A full validation is still required |
| Limited ◇ | Existing space hives or identities to preserve. Freeze stars, body identity, parent, geometry and all eight combat slots. Validate each local change |
| Protected ▣ | Birth, current location, travel history, factory, construction, surface, Dyson or logistics dependency. Only manual locks can be removed directly |
| In transit ↔ | Relay search, marker, seed, assault, fleet or active flight. Explain both ends. Wait for natural progress and analyze a later save |
| Unresolved ? | Contradictory references or missing evidence. Isolate known affected hosts, block the whole operation when the scope is unknown |

Every host contributes once to the summary. Show all reasons. Resolve unknowns first, then hard protections and temporary dependencies. Use words and shapes alongside color. An edit marker cannot hide a restriction. A missing travel record means **no recorded visit**. It does not prove that the player has never seen the system.

## 5. Layout and interaction

Use the 1.2.0 design target of 1480 × 920 logical units. With 16-unit outer margins and 12-unit gutters, allocate 280 / 760 / 384 to the tree, diagram and inspector. At 1180 use 232 / 556 / 336. At smaller widths use an inspector drawer or layered views. Keep a readable font and an accessible action bar. The study uses responsive CSS as a separate approximation.

- **Selection.** Show the source, system, parent path and rule origin. Both diagram and list select by identity. Exact IDs disambiguate overlaps. Follow stable keys through reorder and undo. On deletion choose the parent or an adjacent item. A recycled number must not receive the old selection.
- **Diagram.** Distinguish schematic spacing from measurements. Moon distances are relative to the parent. Label occupied slots explicitly. When geometry is unavailable, use a data list without implying clearance.
- **Editing.** Show the available choices. Show three mineral states and the current result. Confirm destructive edits and list affected objects. Cancellation restores focus.
- **Comparison.** Group by system. Show the original, proposal, resolved outcome and reason. Deleted objects can be viewed only on the original. Virtualize the long list and preserve scroll position when returning from repair.
- **Accessibility.** Visible targets should take at most two choices for common actions. Preserve keyboard focus. Provide list alternatives, disabled reasons, bilingual text and long-name handling. Escape closes one layer at a time, beginning with a picker or confirmation.

## 6. Failure and recovery

| Condition | Required response |
|---|---|
| Source changed | Expire authorization. Reanalyze. Keep the old plan for reference only |
| Illegal parent | Explain the conflicting dimensions and offer a valid parent or undo |
| Rescanning | Show the host and completed bodies. Accept cancellation before commit |
| Disk full | Keep the draft. Revalidate the original and environment before retrying |
| Copy sealed | Resume the exact task after restart. No need to remember a temporary name |
| Missing receipt | Isolate this copy. Let other independent tasks recover |
| Different hive progress | Stop. Show which check failed and offer the original |
| Verified | Confirm a free destination. Present the original and new save separately |

In the short commit window, closing the panel should leave the transaction controller responsible for completion or rollback. Keep stage, reason code, counts and next action in diagnostics. Exclude paths, personal information and settings. Recovery after interruption must be independently testable.

## 7. Single-person acceptance tasks

Record steps, wrong choices, backtracking and requests for help on the first attempt. Repeat against a stable fixture. The targets below are proposed criteria. Neither user research nor Player acceptance has been completed.

| ID | Task and evidence |
|---|---|
| U01 | Change from save A to a same-name B at another time. A late A response cannot overwrite B or authorize any write |
| U02 | In a fully scanned world compare #15 and home. Only #15 is eligible. Counts sum to system count |
| U03 | Add a titanium moon, reparent and undo. Tree, diagram and inspector show one key. Invalid targets change nothing |
| U04 | Inspect #17, both seed endpoints and a relay destination. Two hives, eight retained orbits, no structural command |
| U05 | A batch including locks, giants and prior overrides previews its exact changes. Cancel is harmless. One undo restores everything |
| U06 | Change A, B and A again. Compare with the original, including removals and reused IDs. A stale preview cannot write |
| U07 | Close during scanning and during commit. Verify clean cancellation in the first case and recovery in the second. Hash the original |
| U08 | Try the candidate in the same process and then in a fresh session. Block ordinary loads, autosave, last exit and lobby adoption until verification |
| U09 | Truncate one task record and leave a valid sibling. The valid one recovers independently. Never overwrite a colliding destination |
| U10 | Land and compare real minerals, check protected progress at matching ticks, preserve eight slots and dynamic references, advance AI and logistics, save and cold-load again |
| U11 | Check 20 and 80 hosts, 32 bodies, bilingual long names and compact layouts. Inspect actual text, focus and data together |
| U12 | Ordinary load, ordinary resave, new game, zero eligible hosts and no environment evidence. Old formats stay intact and ineligible attempts cannot write |

## 8. Sequence

1. Prove isolation and per-task recovery first. Keep only the study and read-only diagnostics available until then.
2. Integrate the reviewed 1.2.0 tree, selection and preview interfaces. Check U01–U06 and U11.
3. Start with a disposable solo peace save and one resource on one system. Then demonstrate occupied orbits, batches and topology changes separately.
4. Keep game trials and release acceptance separately authorized. Actual UI, landing, simulation and large-world checks are `NOT_RUN`. No release date is proposed.

Reviewers should be able to find the entry, explain a Dark Fog restriction and identify the playable save after restart without consulting developer instructions. Rework any step that still requires guessing.
