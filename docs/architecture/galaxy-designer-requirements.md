# Titan Worlds 1.2.0 · Galaxy designer requirements

**English** · [简体中文](galaxy-designer-requirements.zh-CN.md)

**Requirements v0.2 · In development · Latest checks in section 14**

The baseline is `38da897` on `feat/1.2.0-system-designer`. This document tracks the requirements and initial implementation. Keep 1.1.6 as the public stable release while 1.2.0 is on hold.

[Offline walkthrough](galaxy-designer-walkthrough.html#en) · [Galaxy view](../images/galaxy-designer-plan/galaxy-en.png) · [System view](../images/galaxy-designer-plan/system-en.png) · [Compact view](../images/galaxy-designer-plan/reparent-en.png)

## 1. What should players be able to do?

Find a system, pick a planet and give it a moon with titanium. From one screen, see what the moon orbits, which settings you chose and what the game generated. If you move it to the wrong planet, undo once and keep the same moon selected.

![Wide concept showing Seren III-1 selected in the tree, orbital diagram and inspector](../images/galaxy-designer-plan/system-en.png)

*Figure 1 · The tree locates III-1, the canvas highlights III’s orbit and moon inset, and the inspector confirms 2× and Include titanium. Names, distances and resources are illustrative.*

**Build 1.2.0 around this task.** Give the designer a top-level shortcut into the existing Master draft. Use the galaxy view to find a place and the system view to edit bodies. Aim to demonstrate this workflow in a minute. Acceptance uses the actions and data checks in section 8, independently of demo length.

| Decision | Recommendation |
|---|---|
| Entry | Put a designer shortcut alongside the existing controls. Open the current system, defaulting to the birth system on first entry. Keep the Master rules entry. |
| Map and tables | Show the tree, orbital view and inspector together where space permits. Selecting a body retains the view. Keep an expandable table for precise readings. |
| Drag controls | Drag empty space to adjust the view. Use explicit commands to change order, parent and size. The generator determines legal orbits. |
| Scope | P0 covers editing, feedback, recovery and round-tripping the whole profile. P1 pilots two reproducible examples. Review system transfers separately for compatibility. |
| Timing | Review the requirements and example interactions before changing the plugin. Advance on verifiable player tasks with no daily release target. |

### What we can observe today

- The [stars screen](../images/v1.2.0/galaxy-designer-en.png) shows the current birth system #1 and a separate `#15` button. That button jumps to an edited system. Label the current location and edited shortcuts separately. The gold birth ring, selection outline and edit mark must coexist.
- On the [planet screen](../images/v1.2.0/planet-editor-zh.png), properties precede the body list and the galaxy still dominates the right side. Picking another moon involves moving between the list and the properties. Keep the tree visible and use the main canvas for the selected system.
- The [Master chart](../../src/UI/OrbitChart.cs) already draws stellar tracks and some boundaries. The [galaxy map](../../src/UI/DesignerStarMap.cs) already supports rotation and cycling through overlaps. Reuse their projections, data and visual language. Planets, moons, hit testing and shared selection still need integration.
- The [automatic theme recheck](../release/1.2.0-acceptance.md) found a rocky planet labeled with the previous gas giant theme even though all 36 probe assertions passed. `38da897` fixed that case. Check **visible text, selected identity and preview data** together.
- These observations come from the current code and screenshots. First-time usability remains a hypothesis. Developer checks cannot establish player preferences.

## 2. A complete editing task

**Give the third primary in an outer system a titanium moon.** Use a controlled example with a 3× rocky planet, a free moon slot and spare system capacity. The example illustrates interactions. It makes no promise about what a public seed generates.

| Step | Player action | Required feedback |
|---|---|---|
| 1 | Choose Galaxy designer in the Titan Worlds panel. | Show which draft is open, including seed, system count, current system and compatibility. Open a valid Simple or Expert draft directly in Master without writing to disk. |
| 2 | Open Galaxy, select #15 on the map or by number. | Header, list and selection ring agree on #15. Choose Enter system or double-click an unambiguous star. |
| 3 | Select III in the tree or diagram. | Highlight both. Show type, size, theme and parent or moon count. For inherited layouts, offer “Inherited · Edit these planets”. |
| 4 | Choose + Moon on III. | Keep III selected and immediately list the new moon in the inspector. Select its row to edit it. Wait for the preview before showing orbital distances. |
| 5 | Set 2× and choose Include for titanium under Vein types. | Show the choice in the inspector and mark the override in the tree. Explain that the type is guaranteed and the game places deposits on scan or landing. |
| 6 | After the result arrives, choose Change parent. | Highlight eligible targets in both views. Disable a rocky 1× target with “This 2× moon is larger than its 1× parent.” |
| 7 | Choose eligible IV, confirm the move from III and undo it. | Expand the new parent and decrement the old count. One undo returns the same selected moon to III with 2× size and titanium intact. |
| 8 | Compare results, save as a profile and return. | Report save state and current preview state independently. Saving a profile never launches a game. |

Also support changing only the birth stars while leaving planets automatic, and editing planets while inheriting the star count. Players can still use Simple presets, Seed Hunter and the original start path without opening the designer.

## 3. Workspace and controls

### Try moving a moon

Open [galaxy-designer-walkthrough.html](galaxy-designer-walkthrough.html#en) from the same local directory. Choose English or 简体中文. If the repository viewer shows the source, download the single file and open it locally. No dependencies are required.

- **Edited example.** Choose Change parent and compare I with IV. Try I, then select IV in the tree, diagram or inspector. Confirm the move and undo it. Check that selection, 2× size and the titanium rule agree. Repeat in Compact view.
- **Start walkthrough.** Choose Galaxy designer → Galaxy → list page 2 → #15 → Enter system. Select III, choose Edit these planets and add a moon. Follow section 2. Stars #15 and #16 deliberately overlap for testing.
- **Example scope.** Of 20 fictional systems only #15 has one editable moon. Try rotate, zoom, pan, filter, selection, a sample vein rule, reparenting and history. Temporary saves stay in memory and reset with the example. Stellar properties, all vein types, complete differences, compatibility, file saves and real starts remain future work. This example does not compute real orbit viability or access the game or saves.

![Compact reparenting concept showing II and IV as candidates in the tree, diagram and list while I is too small](../images/galaxy-designer-plan/reparent-en.png)

*Figure 2 · The current moon and parent stay visible while the inspector lists possible parents. I at 1× is too small for a 2× moon. Nothing moves before confirmation.*

### Areas in the proposed product

| Area | Always within reach | On demand |
|---|---|---|
| Header | Rules, current path, undo/redo, profiles and close | Unsaved indicator, discard and overwrite confirmations. Collapse unrelated mode controls while designing. |
| Left | Galaxy search and list at galaxy level. Stellar members and body tree at system level. Use text, outline and row fill for selection. | All, Home and Edited filters, exact number lookup and full names for truncated labels. |
| Center | Galaxy/System switch, selectable diagram, scale, Focus and Fit | Local moon view, exact orbit table, boundary overlays and navigable differences. |
| Right | Object type, address, parent, inherited or edited status and main action | Theme filter, rotation explanations, vein list, locks, reroll, reset and a separate destructive action area. |
| Footer | Preview state, locate error, edited count, save profile and start | Expand reasons and affected objects. The footer stays fixed as tree, properties and details scroll. |

**Sizing proposal.** Use logical panel width on the Canvas. Start with the existing 1480 × 920 cap. At width 1480, reserve 32 units for outer margins and 24 for two gaps. Allocate 280 / 760 / 384 to the three panes. At 1180 use 232 / 556 / 336. Give spare space to the map and scroll side panels independently. If the scaled viewport cannot fit the minimum layout, retain the tree and diagram and open properties in a collapsible right drawer. Keep selection path, Back and Locate error visible. Avoid shrinking the text further to fit.

### Visual direction · Graphite and amber

Use matte charcoal panels, warm ivory type and restrained amber highlights. Sparse stars and fine index marks keep orbits and values prominent. Rocky planets show landforms, giants have bands and rings, and moons show craters. Reserve local halos for stars. Retain the typography and control sizing conventions of [DspTheme](../../src/UI/DspTheme.cs) and scope the palette to the designer.

| Role | Example colors | Visible cues |
|---|---|---|
| Surfaces and text | Frame `#161614`, panel `#20201E`, text `#F3EEE3` | Thin dividers and clipped corners separate areas. Indent moons and show their connectors and addresses. |
| Selection and primary action | Amber `#FFB261` | Use corner brackets on the map, a vertical bar on the tree row and an underline on the active tab. Highlight one main action per view. |
| Home, edits and eligible parents | Pale gold `#F2D389`, sage `#B7D39B` | Mark home with a ring and edits with a diamond. Eligible parents have a dashed ring, check mark and “Available” label. |
| Warnings and deletion | Warm yellow `#F2C77E`, brick background `#412927` with pale red text `#FFA093` | Pair an ineligible target with a warning triangle and reason. Label destructive actions explicitly and ask for confirmation. |

Target 16–18 logical units for body text, at least 32 for primary button height and 24 for star hit diameter. Aim for 4.5∶1 contrast for ordinary text and 3∶1 for key lines against adjacent surfaces. Keep home, edits, selection and available parents distinguishable in grayscale.

**Input.** The wheel affects only the map or list under the pointer. Releasing a drag never selects a body. A double-click cannot apply an edit twice. Escape dismisses the active field, picker or confirmation first, then exits local focus and navigates back before following the existing close flow. Consume each event once, without passing it through to the native UI.

## 4. P0 requirements and limits

| ID | Player need | Required behavior |
|---|---|---|
| D01 Entry and return | Find the designer without opening advanced options. | Add a shortcut to a Master editing view. Keep the three existing generation modes. Enter directly from an eligible Master draft. Open valid Simple and Expert drafts directly in Master. Preserve the current seed, count, sizes and weights. Explain restrictions for Rogue, legacy layouts, an active hunt or unsupported builds. Wait for the first valid preview. Allow repair of existing designs after geometry failures. Returning to rules retains edits and history. Confirm before discarding edits on mode changes. |
| D02 Galaxy navigation | Find a particular system quickly. | Rotate by dragging, zoom around the pointer, pan, return Home and Fit. Cycle overlapping hits by screen distance and stable host number with a position/count hint. Keep exact list selection and original host IDs through filtering. Restore camera, filters and list position on return. |
| D03 Selection | Know which object will change. | Selecting a tree row, marker or exact reading selects the same object everywhere and expands ancestors. Show the parent of a selected moon and member data for the selected A–D slot. Browsing creates no overrides, history entries, generation calls or profile changes. |
| D04 Orbital view | Understand relationships and distances. | Default to evenly spaced orbits. Offer AU scale, zoom and reset. Support single stars and 2–4 members, all primaries, local moon views and readings. Show name, type, size and distance origin on hover and in the inspector so the same information is available without hover. See section 5. |
| D05 Stars | Edit the primary or individual companions. | Keep 1–4 members, inherited or explicit A, automatic companions and valid star types. Show resolved mass, temperature, luminosity and limits. Before shrinking the roster, list lost slots. Explain flyby protection and resources for a custom birth primary. Keep templates, wide-provider status and applicable hierarchical orbit controls on the rules page. |
| D06 Body tree | Change structure safely. | Browsing leaves inherited layouts intact. Capture the latest valid layout on the first edit. From a star, add, select or remove planet orbits. Adding a moon keeps the parent selected. Use the moon list to switch to a moon and return to its parent. Preserve add/remove, reorder, reparent, size, role, size lock, group lock and local reroll. Show source, destination and disabled reasons when moving moons. One confirmed move creates one history entry. List dependent moons before deleting their parent. |
| D07 Properties | Separate player choices from generated results. | Filter themes by role and distinguish Auto from explicit choices. Retain seven rotation options for rocky bodies. Giants allow Auto, Normal, Horizontal and Retrograde. For rocky bodies show Default, Include and Exclude with text and counts for 14 vein types including oil. Before a role switch, explain the exact theme, rotation and vein settings that will clear. Cancelling changes nothing. |
| D08 Recovery | Recover from an edit or invalid input. | Reuse the 30-step session history. View changes do not enter it. Distinguish reset stars, reset planets, reset system and clear all system edits. Confirm the affected scope. Invalid input must not bypass validation or pop history on a failed undo/redo. Allow repairs or undo after a geometry-only failure. |
| D09 Preview and changes | Understand the consequences. | Show the latest state and affected count. Expand to systems, members, additions/removals, size or type, parent or orbit, theme, rotation, veins and seed changes. Compare adjacent valid previews. Jump to surviving objects. Report removed items and reset layouts by scope without jumping to a new occupant of a reused ID. |
| D10 Save and start | Preserve profiles and start the intended world. | Reuse profile save, save as, revision conflict checks and full JSON import/export. Confirm whole-draft replacement without overwriting a file automatically. Distinguish saved, validated and allowed to start. Start only from the latest authorized frozen settings. |

**Game rules to preserve**

- Each system has 1–16 primary planets, at most 32 planets and moons in total and at most eight moons per primary. Moons orbit primaries only and cannot outgrow a rocky parent. Sizes run from 1× to 5× in 0.5× steps. Explain size locks and group locks separately. Neither guarantees terrain, orbits or veins.
- Keep the first birth orbit rocky, the second a giant and its first moon the birth world 103. Forbid deleting or moving 103. With only two primary planets, explain “Add a third primary before adding moons to the first orbit.” Exclude Waterworld for the birth world. Excluding iron or copper there affects extra random clusters only.
- Lock seed changes, system count and hunting while system edits exist. Keep astrophysics on the rules page. When a birth tree owns the size, the global field becomes read-only with a shortcut to 103.
- Other hosts still follow the original settings. Galaxy-wide habitability accounting can affect actual themes elsewhere. Show those differences honestly.

### Onboarding and error copy

Show one dismissible hint on first entry. “Select a star to manage orbits, or a planet to manage moons. The gold ring marks home.” Leave all stars clickable. Dismissal lasts for the session. Offer a short explanation and pinnable detail for unfamiliar choices. Surface essential limits without requiring hover.

| Trigger | Suggested message and next action |
|---|---|
| Inspect 1:1 tidal lock | “The same face stays toward the star. Moons use the parent planet’s year.” Include the source and units when a period is available. |
| Lock size or group | “Fix size prevents resizing and rerolling. Lock group also protects the primary and its direct moons. Orbits, themes and terrain can still change.” |
| Convert a giant with an incompatible theme to rocky | “The specified giant theme will clear. The preview will resolve a rocky theme.” Show the object path, Cancel and Continue. Skip an empty confirmation if nothing will clear. |
| External profile change | “Another program changed this profile. You still have your draft.” Offer Cancel, Save as and a way to inspect the file again. Never overwrite automatically. |
| Design will not fit | Show the known location and original reason. Provide Locate system or Back to rules and available undo. Do not invent a minimum radius if the result supplies none. |

## 5. Drawing trustworthy orbits

**Default to a structural diagram.** Keep “Schematic · icons enlarged” visible. Order primaries by orbit. For usable radius R, inner stellar region r and N primary planets, draw ring i at `r + (R − r) × i / N` with i starting at 1. Reduce persistent labels in crowded areas but retain the selected path and focus action. Use stable illustrative angles to separate markers within one snapshot. Express theme through color and pattern and distinguish rocky bodies, giants and stars by silhouette. Separate marker size from physical radius.

**Compare distances only within one frame of reference.** Use `OrbitRadius` relative to the star or barycenter for primaries and relative to the parent for moons. Compute each scale as `usable radius / largest valid distance in scope` and show a scale bar. Label the local moon inset “From parent · independent scale”. Missing, zero or nonfinite distances are unknown. Retain tree access. Fall back to schematic when the scale is undefined.

- [OrbitPreview](../../src/Preview/GalaxyPreview.cs) exposes radius, inclination, period, parent, type, theme and size data. It lacks the full initial phase and orbital orientation of every planet. Use reference circles. Planet markers do not claim to show physical positions at a particular time. Only the current preview supplies readings. Picking or dragging never writes an orbital radius.
- Reuse X–Z stellar samples and initial phases from [RenderOrbitChart](../../src/UI/GalaxySetupPanel.Master.cs) where available. Distinguish stellar and full-system extents. Draw critical, innermost and Dyson radii only when the data and scale support those boundaries. Show member rooms for wide systems and omit the shared Dyson band. Explain missing data without promising buildability or collision clearance.
- Drawing and picking use the same projection. Reproject after zoom, pan or resize. Markers take priority over paths. Cycle overlaps and keep equivalent tree navigation. Refresh expensive stellar samples only on a new valid result or host change.

## 6. State, identity and recovery

**One draft and one current selection.** The panel owns the current host, member slot or body. Preserve seed, system count, host ID and native seed as galaxy identity. Address an inherited body by ID only within its preview. Within an explicit tree, use the host and node `Key`, then map through `EmissionOrder` to the newest result. Never infer identity from the current row or an old DSP ID. Map the initial capture by capture order, including deferred first-orbit moons in the birth system.

Retain surviving nodes through reparenting, reorder and undo. On deletion, fall back from moon to parent or from primary to an adjacent primary or system. If a star slot disappears, return to A. Invalidate old associations after tree replacement, reset, profile load or galaxy change, even when a new node reuses a key. Keep camera, selection, expansion, scroll and hints local to the session.

| State | Display and permitted actions | Start |
|---|---|---|
| Waiting for first result | Show progress text. Allow rules edits. Capture requires a result. | Disabled |
| Pending or computing | Show explicit choices immediately. Mark the last good map as Previous preview. Disable stale picks, copying and stale readings. Automatic themes show only Auto. Keep the existing draft tree editable. | Disabled |
| Invalid input or draft | Explain the reason and action near the field. Reject structural violations without changing the draft. Preserve invalid rule text and link directly to it. | Disabled |
| Generation failed | Retain edits and repair actions. Locate the affected host when known or show a global reason. Retry through the existing queue. | Disabled |
| Current valid result | Update tree, map, inspector, changes and automatic theme together. Explain any remaining compatibility or start refusal. | Only after existing start checks |
| Profiles, confirmation or lobby | Block click-through. Browsing profiles does not replace the draft. Preserve edits on conflict. Use the existing host flow in a lobby. | Disabled in the panel |
| Close or obsolete completion | Cancel pending actions and release view bindings. No write-back or start after close. Reopening accepts only fresh requests. | Disabled |

After A → B → C, only the current C request may publish. Late success, failure or cancellation of A/B must never change C’s selection, labels, differences or start permission. Preserve the 250 ms quiet interval and 512-body threshold. Native creation, theme lookup, snapshot copying, release, environment checks and authorization stay on the main thread. Background workers receive detached managed data only. Keep the separate start, load and fast hunt lifecycles.

## 7. Examples, sharing and deferred work

| Scope | Approach | Condition for release consideration |
|---|---|---|
| P0 Whole profile | Make Profiles and Save profile easy to find. Retain existing JSON copy, import and save as. Show seed, system count, edited count, replacement scope and old-plugin warning. | Cancelling preserves the draft. Respect external changes, preserve fields on round-trip and leave old profiles at their original version. |
| P1 Two examples | “Twin Suns” demonstrates a binary home system. “Giant’s Cradle” demonstrates a giant with multiple moons. Supply a verified seed, complete profile, purpose and preview for each. Preserve the draft while browsing. Confirm full replacement before adoption. | Check preview, real start and cold load in a new process before labeling either usable. Until then, treat them as concepts and publish no unverified seed or result. |
| P1 Copy within one galaxy | First test copying design choices between outer hosts in memory. Exclude birth, wide systems and destinations with existing edits from this pilot. Rebind destination identity, revalidate structure, space and dependencies, preview the difference, confirm once and support one-step undo. | Schedule only after feasibility review. Do not commit on failure, cancellation, external profile changes or stale results. Never copy source DSP IDs, resolved orbits, derived seeds or terrain. |
| P2 Portable system files and cross-seed sharing | Separately design portable fields, versions, size and legality checks, destination conflicts and migration. Consider quadruple, industrial, black hole and tidal examples as testing permits. | No commitment in this iteration. A v14 profile is bound to its galaxy and cannot serve as a portable single-system file. |

Exclude editing existing saves, dragging real orbits, arbitrary stellar mass or deposit coordinates, live 3D physics simulation and new multiplayer protocols. Preserve the 1.1.6 public API, legacy saves, virtual anchors and per-feature fallback. Add no UI state to profiles, contracts, saves or sidecars and introduce no new data version.

## 8. Acceptance tasks

These are **proposed criteria**, not observed results. First record applicable paths on `38da897`. Compare on the same machine and settings. Count a button, tab or list choice as one action, a double-click as two. Track scroll and drag gestures separately from computation waits. A single reviewer can execute the checks.

| ID | Setup and action | Pass condition |
|---|---|---|
| T01 · D01 | Open from valid Master, Simple and Expert drafts. | One click in each mode, with no confirmation. Keep draft settings and leave the saved profile unchanged. Explain Rogue and legacy limitations. |
| T02 · D02–03 | Start with #15 visible among 20 systems. Enter via map and list. Return after overlap cycling, filtering and panning. | At most two actions for an unambiguous system. Every overlapping target is reachable. Twenty navigation actions produce zero generations, zero history entries and identical serialized settings. |
| T03 · D03–06 | With the layout already editable and III visible, select it from another primary and add a moon. | At most two actions without scrolling past properties. Keep III selected through repeated additions. Check the moon list, select a moon and return to III. Verify that undo and redo preserve the parent selection. No invented values before then. |
| T04 · D06–08 | For a 2× moon try a rocky 1× parent, a parent with eight moons and eligible IV. Confirm, undo and redo. | Explain illegal destinations without changing history or draft. A visible legal destination takes at most three actions, then one action per undo or redo. Keep key and overrides. Confirm group deletion with impact and cancel without loss. |
| T05 · D06–07 | Start with two birth primaries, add a third, try first-orbit moons, moving 103, Waterworld and iron/copper exclusions. | Apply section 4. Deferred first-orbit moons preserve 103. Explain and reject a 17th primary, 33rd body or ninth direct moon. |
| T06 · D07–09 | Using the recorded 20-system seed-20 configuration when available, repeat rocky → giant → rocky on primary 3 of #15. Also test explicit theme, reroll and group lock. | Never show an obsolete theme while pending. Compare the visible title, theme, selected key and new result. Check “橙晶荒漠” only with the same fixture. A matching seed alone is insufficient. |
| T07 · D08–10 | Interleave A/B/C, close before completion, redo with bad rules, undo after generation failure and perform 31 edits. | No stale display, premature start or wrong field. History caps at 30. Recovery works. Conflicts and cancellation cannot overwrite the original profile. |
| T08 · D04 | Try single, binary, quadruple, existing wide fixtures, unknown distance and local moon focus. Change view and scale. | Match validated readings, units and origins. Omit unknown boundaries. Projected marker center and hit point agree within one logical unit. No galaxy regeneration. |
| T09 · D01–10 | Test 1280×800, 1920×1080 and 3840×2160 in Simplified Chinese and English. Include long names, 32 bodies, eight moons, four stars and confirmation dialogs. | All six combinations keep selection, Back, Locate error, Save and Start accessible. No overlap, scroll leakage or click-through. Record entry, selection, error and recovery. |
| T10 · D02–09 | Test 80×32, the 511/512 boundary, rapid edits, changing lists and closing. | Browsing triggers no generation. Avoid permanent controls for all 2,560 bodies. Record requests, valid results, live rows, allocations, peak frame gap and time to ready. Include the quiet interval and five frames after ready. |
| T11 · D05–10 | Edit only stars, only planets, both, then abandon for Simple. Round-trip profiles, save as and cold-load. | Compare both canonical digests, hosts, members, 103, parents, size, theme and file pairing. Browsing adds no design markers. A vanilla start after discard creates no custom sidecar. Preserve v9, unmarked v10 and marked v10 behavior. |
| T12 · D10 | Unsupported build, central physics mismatch, birth flyby dependency, profiles and Nebula lobby. | Never bypass compatibility or start checks. Planet-only single stars acquire no new multi-star dependency. Do not export stale previews to the lobby. Mark real multiplayer BLOCKED when external plugins are missing. |

**Separate the evidence.** Use controlled offline snapshots for trees, projection, commands, identity and digests. Mockups help review layout. The owner checks real interactions, legibility and input conflicts manually. Live tests require explicit authorization, the latest stable Steam public build at test time, an isolated copy, disposable saves, before/after inventories of real files and at least 120 seconds of protection after the last exit. No desktop, browser, keyboard or mouse automation. Testing grants no release authorization.

**Performance.** Verify identical inputs, both digests and equal work before one paired same-machine screening using the [preview comparison method](../release/1.2.0-preview-performance.md). Separate first use from warm runs. Investigate an increase in the median per-request peak frame gap above `max(3 ms, baseline × 10%)` or in median time to ready above 10%. Stop a clearly regressing approach. A single pair is screening only. Share one 20–40 minute routine performance budget per issue including startup, loading, protection and cleanup. Do not reset between batches.

## 9. Delivery sequence and review points

| Stage | Output and source entry points | Condition for moving on |
|---|---|---|
| M0 Requirements | This proposal, its Chinese edition and wide/compact illustrations of the same task. Review the choices in section 1. | Agree on entry, initial view, read-only vs editing behavior and P0/P1 scope. |
| M1 Interaction prototype | Use isolated sample data to walk through D01–D04, D06 and D08 including recovery. Check space for long bilingual labels. | Demonstrate T01–T04 step by step and identify confusing controls and unnecessary backtracking. No game, profiles directory or saves. |
| M2 Selection and projection | Add independent selection, projection and picking checks under [Preview](../../src/Preview) and tests. Reuse [DesignerMap](../../src/Preview/DesignerMap.cs), [GalaxyPreview](../../src/Preview/GalaxyPreview.cs) and [PlanetTree](../../src/Models/PlanetTree.cs). | T02, T03, T05 and T08 pass offline. Establish identity and scale before wiring Unity. |
| M3 UI integration | [Panel](../../src/UI/GalaxySetupPanel.cs), [stars](../../src/UI/GalaxySetupPanel.Designer.cs), [planets](../../src/UI/GalaxySetupPanel.PlanetDesigner.cs), [lists](../../src/UI/PreviewList.cs) and [controls](../../src/UI/SetupControls.cs). Start read-only and move commands incrementally. | One draft and history. Retain the original entry until functional parity. Keep one generation and persistence implementation. |
| M4 Recovery and regression | [Queue](../../src/Preview/PreviewRequests.cs), [changes](../../src/Preview/DesignerChanges.cs), [profiles](../../src/Configuration/UserProfileJson.cs) and [tests](../../tests/Validation). Build and select affected `--designer`, `--ui-redesign`, `--preview-performance`, `--natural-layout` and default cases. | Record offline, live and owner evidence separately for T01–T12. Evaluate P1 independently and defer optional examples first if necessary. |
| M5 Release preparation | After explicit release acceptance authorization, update bilingual docs, real screenshots and the candidate ZIP. Keep the [current report](../release/1.2.0-acceptance.md) tied to its original packages, gaps and limitations. | Verify new bytes. Mark missing requirements NOT_RUN/BLOCKED. Apply the [repository rules](../../AGENTS.md) for current-head checks, owner sign-off, merge and publication. |

**Degradation and recovery.** Land read-only maps and equivalent selection before editing. Keep the tree and readings when projection data is unavailable. Block a write and require a refresh when identity cannot be established. Existing entry points and new views share commands. A wrong world start, wrong-body edit, changed legacy digest or repeatable material regression stops the approach. Restore the validated entry and draft path without weakening checks or hiding warnings.

**Evidence format.** Record commit, package hash when applicable, seed and complete configuration identity, resolution, language, initial selection, action count, waits, expected and observed objects, verdict and evidence location for each task. One task can have offline PASS, Player NOT_RUN and manual review pending. No prototype action counts as a live game pass.

## 10. Initial plugin implementation and offline checks

**2026-12-24 · M2 and M3 have local implementations. M4 has completed its first offline pass.** This worktree is based on `38da897`. The changes are unreleased. Figures in sections 1 and 3 are still concept illustrations. They do not establish Unity layout or input behavior.

Open Designer from the Titan Worlds new-game header or from the existing Master rules entry. Both lead to one workspace. The left pane holds the system list or body tree. The center offers the galaxy, system, stellar tracks and local moon view. The inspector uses the star and planet editing commands. Saving a profile still uses the original profile page. The read-only birth size in the rules view now links to 103.

- [Selection and identity](../../src/Preview/DesignerSelection.cs) map stable keys to emitted order. Inherited body IDs expire with the snapshot. Reparenting lists destinations and reasons, then rechecks on confirmation.
- [Projection and picking](../../src/Preview/DesignerProjection.cs) and [workspace state](../../src/Preview/DesignerWorkspace.cs) share coordinates, history and selection rules. Pan and zoom do not generate a galaxy. [Controls](../../src/UI/DesignerWindow.cs) and [map rendering](../../src/UI/DesignerStarMap.cs) consume available managed data.
- [Panel integration](../../src/UI/GalaxySetupPanel.Workspace.cs) retains preview, confirmation, profile, start and compatibility checks. Angles and marker sizes are illustrative. The moon inset has a separate scale. Section 11 covers the subsequent P1 implementation.

### Build and evidence scope

The build used isolated DSP 0.10.35.29659 references (Steam public 27202173) and BepInEx 5.4.17.0. No game was started. Main DLL SHA-256 `fde4bf20337f35c933d9032c298c6f0ade5b9e2519e2692d2ff14562ec355399` matched the DLL in the Validation run directory. The original `dist/TitanWorlds.zip` remains separate and does not include these changes.

| Offline suite | Passed | Scope |
|---|---:|---|
| `--designer` | 36 | [Workspace tests](../../tests/Validation/DesignerWorkspaceTests.cs) and [designer regressions](../../tests/Validation/DesignerTests.cs) cover 512 layout captures, deferred moons, reused IDs, moves and history, three logical widths, orbital scales, error location, panel wiring and both contract digests. |
| `--ui-redesign` / `--preview-performance` / `--natural-layout` | 49 / 13 / 43 | Hunt cancellation and start eligibility, stale requests, lists and natural layout. No live Player frame measurement. |
| `--galactic-central` / `--astrophysical` / `--central-multi-star` / `--surface-feedback` | 97 / 21 / 66 / 160 | Affected integration paths on this build. |
| Default | 583 | Five skips. Two desktop CLR decoding limits each appeared twice. The external CheatEnabler/UXAssist combination was unavailable. |
| Portable / Python script tests | 41 / 22 | Initial Portable compilation retained the existing `WideSystems._provider` CS0649 warning. |

The nine Validation modes recorded 1,068 passes, zero failures and five skips. Modes may share cases. The two supporting suites are separate.

**NOT_RUN.** T01–T12 in-game interactions, bilingual visual checks at three resolutions, frame gaps, real starts and save replay remain outstanding. First walk through section 2 manually, checking parent highlights, wheel routing, error location, automatic themes and confirmation overlays. Follow up with old profiles, multiplayer and save replay. Check the old probe’s assumptions about button labels and internal fields before reuse. Historical ZIP results do not qualify this DLL.

## 11. Template and copy verification

**2026-12-24 · Local development build based on `38da897`.** [Try the templates or copy a system](galaxy-designer-templates.md). The [architecture notes](system-designer.md) describe the preview boundary. The ZIP and release evidence for earlier builds are unchanged.

### Review and fixes

- Pair the full host census, galaxy seed, native identities and explicit body order, size, parent, role, theme and birth ID before enabling editing from a result. Drop stale readings on retry. Derive boundary highlighting from the displayed scale and view. During a moon transfer, hit testing gives eligible parents priority over overlapping disabled objects.
- The changes panel distinguishes member slots, locks and explicit theme or rotation choices even when a generated value happens to match. A copied tree replaces the destination’s former bodies. Reused game IDs do not establish continuity.
- Capture a file revision when browsing or saving and recheck it before loading, replacing, renaming, deleting or applying a trial. The two built-in profiles are fixed v14 JSON resources. Trials reuse full preview validation with an independent queue. A successful trial grants no start or lobby export. Confirming runs the usual preview again.
- For an inherited outer source, capture only count, classes, sizes and families. For manual sources transfer the explicitly edited parts. Rebind the destination and reset reroll counters. Confirming creates one history entry. The original draft and profile survive dismissal, external conflicts and stale results.

### Reproduction and results

The isolated 29659 build produced `build/bin/DesignerOffline/TitanWorlds.dll` (1,276,928 bytes, SHA-256 `cb2cc502c49553d76e30ca594ed9b2b3ac2708999f445a463f77f3cfe7708577`). Validation used the same DLL bytes. The [workspace tests](../../tests/Validation/DesignerWorkspaceTests.cs) exercise selection, projection, file conflicts and panel bindings. The [trial tests](../../tests/Validation/DesignerTrialTests.cs) exercise both templates in peace and combat, v14 parsing and v10 replay, star-only, planet-only, combined and inherited copying, cancellation, deferred results and one-step undo/redo.

| Offline group | Passed | Skipped |
| --- | ---: | ---: |
| `--designer` | 49 | 0 |
| `--ui-redesign`, `--preview-performance`, `--natural-layout` | 49 + 13 + 43 | 0 |
| `--galactic-central`, `--astrophysical`, `--central-multi-star`, `--surface-feedback` | 97 + 21 + 66 + 160 | 0 |
| Default | 583 | 5 |
| **Validation across nine invocations** | **1,081** | **5** |
| Portable and release script unit tests, separate | 41 + 22 | 0 |

There were zero failures. Totals count passes across modes and may include shared cases. The desktop runtime could not decode two method profiles for `ModelingAdvance` and `GalaxySaveLock` in two runs each. The external CheatEnabler/UXAssist combination was unavailable.

The controlled 80 × 32 case copied #79 to #80. It retained 2,560 bodies, changed only #80 and matched both digest calculations after deferred verification. Template fixtures used the original 29659 star generator with controlled planet orbits and themes. Their birth host seeds were `1001027804` for galaxy 20 and `766308778` for galaxy 4645. These numbers identify the offline fixtures.

**NOT_RUN** includes the new in-game controls, language and resolution checks, actual terrain, frame pacing, live multiplayer, both template starts and cold loads, and a Player save and reload after copying. The next interactive checks should compare both charts with their generated systems, test cancellation and undo, verify profile isolation, then compare new-game and cold-load identities. Release acceptance remains open.

## 12. Follow-up after the isolated Player review

**2026-12-25.** The local Player report for the section 11 build recorded 812 successful assertions in 19 final processes. Both templates and the 80 × 32 copy retained the input fingerprint, contract digest and birth ID across cold loads. All three cold loads logged a null reference between `GameData.Destroy()` and the first load frame. Earlier builds have the same stack. The first options guard ended after about 79 seconds. The later 125-second hold and unchanged file manifests do not establish uninterrupted protection for that first interval.

- The [teardown guard](../../src/GameIntegration/GameMainTeardownPatch.cs) targets the audited 29659 assembly. Its prefix skips the sector post-render callback only when runtime identity also matches and `GameMain.data` is absent. The [offline test](../../tests/Validation/GameMainTeardownTests.cs) checks disposal and the player access at IL offset 0x15. Verify all three cold loads again, including normal combat overlays, health bars and blueprint rendering after loading.
- Opaque backdrops intercept pointer events. The template header explains replacement. [Chart captions](../../src/Preview/DesignerLabelLayout.cs) prioritize selection, hover and parent, avoid markers and the moon inset, and reduce detail in crowded views. Switching modes explains whether expanded generation and sidecars stay enabled.
- Run [the exit timer](../../scripts/Wait-DspExitProtection.ps1) with `-OptionsPath` before restoring the original attributes. It observes the read-only flag, restarts timing if DSP returns and never writes the file. A disposable fixture passed the writable-file rejection and a 120.43-second hold.

The new offline DLL has SHA-256 `67667a003ecfab799386bfde1bfb50da18536ecd858d029be6ae1e423861b6f7`. Across 12 Validation modes, 1,182 checks passed, zero failed and eight were skipped. These include the nine modes above plus `--review-fixes`, `--compatibility` and `--p5-focused`. Skips repeat the desktop decoder and missing external plugin limitations. Portable passed 41 and script tests passed 22 separately. **Player checks for the new DLL remain NOT_RUN.** Recheck the two languages at all three resolutions, input blocking, the 511/512 threshold, undo after a generation failure, and both vanilla and expanded Simple-mode starts.

## 13. Player results and follow-up UI changes

**2026-12-25.** Subsequent isolated tests of the section 12 DLL passed 445 assertions across nine processes. On three cold loads the renderer encountered the empty world once per process without an exception. Combat status rendering resumed. During a four-frame blueprint flag test, health bar rendering paused and then resumed. Both languages ran at all three target resolutions. The 511/512 boundary, undo after rejecting an unavailable theme, and vanilla and expanded starts after discarding a design passed. The final protection interval was 120.35 seconds and the two real file manifests matched.

The next build, `c2501fb12a32838db860d21d12bfcbad637bbb2460d547925031d6de8eece9e5`, moves a crowded selection label outward and connects it to the selected marker. The failure message gives the cause once and suggests recovery. The template prompt distinguishes zero, one and multiple edits. Twelve offline Validation modes recorded 1,184 passes, zero failures and eight repeated environment skips. The nine processes above tested the previous DLL.

After collecting evidence and releasing protection, run [the cleanup script](../../scripts/Clear-IsolatedDspRuntime.ps1) with `-BatchName` and the exact batch folder name under `../.local/runs`. Inspect the dry run before adding `-Apply`. It checks runtime copies against the clean base and unlinks verified junctions without traversing them. It keeps saves, configuration, logs, images and probes. Never use it on a running game.

## 14. Local 1.2.0 candidate for owner testing

A later English 1920 × 1080 Player run of the `c2501fb1…` DLL in section 13 passed 83 assertions in one process. The crowded label was visible, but its connector passed close to a moon. The run also covered the replacement warning for zero, one and two edits and undo after an invalid theme. The tested DLL predates both the cloud resource fix and the updated connector routing.

**2026-12-25 · Offline checks passed. Player verification of this ZIP is pending.** The current local ZIP is 615,570 bytes. Its SHA-256 is `f70ede4497f81967254f5d06bd6b6dffc97629c705cb14145f18fae84ded53b0`. The two packaged DLLs match the offline build. The main DLL has SHA-256 `9ea9eeaea95ccade1dfc4c8eb0149aab87edbe90508371955a7eb0f1a3267820`. Twelve Validation modes recorded 1,187 passes, zero failures and eight repeated environment skips. Portable passed 41 tests and the release scripts passed 22. The existing CS0649 warning in Portable concerns the optional wide-system provider.

- The [connector regression](../../tests/Validation/DesignerWorkspaceTests.cs) checks the path between moon markers in a four-star system with 32 bodies across three chart widths and 32 rotations. When no route clears every marker, the layout keeps the best available route.
- For manual verification, rotate and zoom a dense system and check hit targets. Visit an enlarged rocky world, cross its cloud layer, leave and return, then reload the save in a new process. A visual check alone cannot prove GPU buffer release.
- The [English](../images/v1.2.0/workspace-en.png) and [Chinese](../images/v1.2.0/workspace-zh.png) guide images come from earlier 1.2.0 Player sessions. They illustrate the controls. The older acceptance report and those images do not establish release acceptance of this ZIP.
