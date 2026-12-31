# Titan Worlds 1.3.0 · Galaxy Reforged

**English** · [简体中文](galaxy-upgrade.zh-CN.md) · [Product tasks](galaxy-upgrade-requirements.md) · [Early study](galaxy-upgrade-walkthrough.html) · [Review baseline](galaxy-upgrade-review.md) · [Iteration record](../release/1.3.0-upgrade-iteration-6.md)

**Development testing only. Keep personal saves out of this build.** Isolated Player checks cover selected imports, copies, cold verification, landings and resaves. The interactive study uses fictional data. Release acceptance and manual UI checks are pending.

## Find a destination first

Open the starmap with `V`, press `Ctrl+F` and select **Insights**. Rotate the map, rank systems, focus a body or toggle a waypoint. Opening insights will not request new scans. To fill gaps, use **Scan observed** in the finder and refresh the survey.

| Goal | Ranking |
|---|---|
| Minerals | **All amounts** shows known amounts, the subset in factory-free systems and the number of surveyed deposits by world for 14 mineral types. Select a mineral to find the richest surveyed body per system. **Prefer nearby** divides the total by one plus the distance in light-years. Oil uses the stored raw quantity. |
| Industry | Largest estimated land area on a surveyed rocky body, in units of a dry 1× world. The estimate multiplies the land fraction by the squared radius multiplier. Terrain and construction can constrain the usable area. |
| Dyson | Highest Dyson luminosity with stellar light as fallback. Check actual orbit clearance separately. |
| Logistics | Mean straight-line distance to at least two systems with factories, counting each system once. Travel times and throughput are outside this estimate. |
| Scenery and factories | Scenery gives each extra sun four points and each moon one. Factories counts worlds with a factory, including inactive factories. |
| Dark Fog and eligibility | Available with a complete dependency report. Rank by hive, relay, base, seed and combat indicators. Few signals cannot guarantee safety. Editable systems appear ahead of limited systems. |

The survey respects exploration technology. Unobserved, pending and confirmed zero are separate. Quantities reflect the last snapshot. A shortlist is shared within this process for the same layout. Each migration checks its own saved progress independently.

## Eligible saves and edits

The saved generator determines eligibility. Existing progress and active dependencies can restrict any system further.

| Source | Available edits | Preserved |
|---|---|---|
| Clean vanilla, peaceful or Dark Fog | Convert as-is, or rebuild eligible systems with custom stars, planets, moons and resources | Native host IDs and positions, birth system, protected progress and unselected systems |
| Expanded Simple or Expert, natural layouts 1–4 | Planets, moons, themes, rotation, minerals and batch rules | Native single stars, separate birth layout and original generator |
| Stationary galaxy-wide Master, natural layouts 1–4 | The same edits plus eligible stellar groups | Home, unselected hosts, restricted geometry and hive orbits |
| Earlier fixed multiplier layouts, including gen-4, gen-5, astro-1 and Master varied surface | Minerals, rotation and batch mineral rules | Stars, counts, order, radii, themes, orbits and Dyson clearance |

Layout 1 keeps all moons at 1×. In layout 2, a system with an existing moon larger than its rocky parent stays protected. Other hosts can still be edited. Older fixed-radius worlds, virtual anchors, moving hierarchies, wide systems and multiplayer are unsupported.

### Importing a clean vanilla world

[Verification on peaceful and Dark Fog saves](../release/1.3.0-vanilla-import.md)

Use the original game to create a fresh manual save. A missing sidecar alone does not identify a vanilla save. Never remove a companion or metadata file. The converter checks the writer, native descriptor, world algorithm and absence of mod files. It cannot prove the complete history of a file made with third-party plugins.

After analysis, choose **Convert as-is** with no edits. To customize, use **Edit system** or **Quick design**, then review the changes. Each newly selected native system is regenerated in full. Even a mineral-only edit can move planets and change themes or deposits on that host. The birth system and systems with visits, active dependencies, factories, Dyson spheres, names, pins or occupied hives stay protected. You can convert first and edit the copy later.

The [v13 reader](../../src/Migration/VanillaHeader.cs) locates the native descriptor structurally. Only the copy receives the Titan Worlds algorithm marker. The game still draws native systems in order, including the native contribution of edited hosts to later habitable counts. [Replay](../../src/Migration/VanillaWorld.cs) checks every retained system, including its original hive slot order. Keep the output main file and sidecar together. Only the original can still be opened without Titan Worlds.

**Companions.** Use Titan Worlds alone for migration. The selection screen describes active plugin blockers. Keep all companion files. Avoid loading a save without its required items, buildings or other mod data. A DSPModSave 1.2.2 container may be empty or have one UXAssist v2 record. Tests used both the 1.6.4 and 1.6.5 serializers. Confirm the same-name files came from one save. The companion contains no original main file digest. Unknown or mixed records, unexpected changes and conflicting destinations block the operation. The original mods still manage their data on subsequent normal saves.

## Quick design

Analyze a manual slot in **Load Game → Upgrade a copy**, then choose **Quick design**. Start with the current system, a shortlist, a custom selection or all systems. Templates skip previous designs, systems already edited in the draft and protected systems. Select **Plan #** from the saved survey to start with a suggested preset.

| Preset | Effect |
|---|---|
| Industrial worlds | Enlarge the biggest rocky primaries to a minimum size and add missing primaries. |
| Mining district | Require one mineral on up to N of the largest rocky bodies per system. |
| Dyson heart | Choose the primary star in an eligible Master system and set a rocky primary to a 1:1 tidal lock. Review the actual orbit checks. |
| Moon garden | Add moons to one giant. If no giant has enough free slots, try adding a new one. |
| Twin suns | Turn eligible single-star Master systems into binaries. Select both stars. |
| Resource coverage | Distribute the required minerals over rocky bodies in each target system. |

**Custom generation** replaces planetary layouts under their original generation rules. Set ranges for primary planets, moons and rocky sizes, plus probabilities for giants, themes and rotation. Eligible Master hosts can also change binary and triple probabilities. Percentages apply per draw. Inspect the actual counts before accepting. The variation control produces another deterministic design. Each host retains its seed and the same draw when other hosts leave the batch. The total system count, generator and birth system remain unchanged. Old body numbers can refer to new worlds.

**Shared layout** copies the current design or imports it from the clipboard. Only body choices and explicit star choices travel. The source name, host ID, world seed and lock state stay local. Terrain and deposits can differ with the target seed.

**Plans** keeps an automatic draft after edits settle and allows multiple named snapshots with notes. Reanalyze the same save, select A and B to compare, or restore a draft. Restore replaces the current draft and supports undo. All source files must still match. The current protection evidence is checked again. Drafts live under `TitanWorlds/UpgradePlans` in the BepInEx configuration directory, outside the normal load list.

## Workflow

1. **Select.** Use a manual, root-level slot in verified DSP 0.10.35.29659. A clean vanilla save has only a `.dsv`. A Titan Worlds save must retain its matching `.dsv.twmeta`. The main save must be VFSAVE 8 written by that build. For an older game writer, first save a new manual copy in the supported environment.
2. **Analyze.** In Load Game select a slot and choose **Upgrade a copy**. Check the name and time. The main menu also offers **Galaxy upgrade**. Confirming **Analyze this save** invokes a one-shot native import intended to return to the menu before simulation. The saved tick defines the source. The pause menu offers a separate read-only **Compatibility → System report** for the current paused world. It cannot authorize a migration.
3. **Scope.** Filter by ID, name, status or changed systems. Drag the map to rotate and select a system. An automatic scan is independent of a visit. Absence of a travel record does not prove a player never saw a system. Remote resource information may change. Inspect occupied slots and links for relays, seeds and assaults. Manual locks travel with saved drafts and do not change the original.
4. **Design.** Select from the tree or orbit schematic. Moons use a separate local scale. The selection follows a stable node across a move or parent change. The original resolved theme is displayed separately from automatic and explicit choices. Rocky bodies have three states for each of 14 minerals. Undo and redo retain the selected host and body before and after each of the last 30 actions, even after browsing other systems.
5. **Batch.** Start with the current host. Explicitly select further hosts or all systems. Review the exact targets and exclusions. Already edited hosts, protected objects, giants, locked bodies and explicit settings for that resource are skipped. Applying a batch changes the draft and is reversible in one step.
6. **Compare.** Review changes per system against the original, including themes, additions, removals, parents, orbits, seed changes and scan scope. Jump back to repair a body and review again. A mineral change can alter the amounts and locations of other deposits on that body. Quantities remain unknown until scanning. A stale source, changed environment or expired plan cannot be committed directly.
7. **Create and verify.** Optionally give the copy a label of up to 16 letters, digits, spaces, hyphens or underscores. Cancel before sealing to keep editing. Leave private files in place. After restarting DSP, select **Galaxy upgrade → Resume verification** using the original name, target, playtime and date. Review the affected systems and surveyed mineral coverage. **Keep verified copy** confirms a new `TW-Upgraded-…` slot. History lists both names at creation. The two saves progress independently. To go back, use the original. Version 1.2.0 cannot read the new copy.

## Design boundaries

- [Private import](../../src/Migration/MigrationReader.cs) uses an independent Harmony owner and checks identity, method and field digests and other owners. It binds one request to one file and native scan interval. Even successful analysis is reported as a non-playable result to `GameMain.Start`. Guards block `GameMain.Begin`, manual saves, autosaves and last-exit saves through the menu handoff. The reader checks hook ownership and methods again before releasing the session. Authorization waits for teardown, menu return and patch removal. The iteration record lists the exercised Player paths.
- [Dependency analysis](../../src/Migration/SavedGalaxyAnalyzer.cs) protects home, visited, factory, Dyson and other persistent dependencies. Empty orbit slots alone are eligible. If a seed target is missing or its arrival count disagrees with the source records, the target host and all senders to that slot are isolated. A limited host must retain members, body keys, parent keys, ordering, size and all eight frozen combat orbits. Incompatible historical mineral screening is refused.
- [Editor history](../../src/Migration/UpgradeEditor.cs) uses stable node keys. [Plan verification](../../src/Migration/MigrationCommands.cs) binds revisions, intent and dependencies. The resolved theme stays in the body contract without turning an automatic choice into an explicit one. Existing Master upgrades retain v11. Other supported expanded layouts use v12 while preserving the source generator. Vanilla imports use v13. Unedited saves retain their original schemas. Upgraded worlds remain excluded from multiplayer.
- [Scan reconstruction](../../src/Migration/ScanSection.cs) handles the entire scan and vegetation tables. New games activate vegetation collection across the galaxy. Keep this default for new IDs, and protect partial activation and actual terrain progress. Temporary scan hooks read the source resource settings for the detached copy. Rebuild affected systems one body at a time, release copies and verify the block through the native reader. Before writing, compare every unselected scan byte and vegetation flag with the locked source. Each body in a selected host requires a scan. Earlier upgrades grant no permission to change a host again. Retain full SHA-256 and compare all bytes outside total length, the observed scan interval and the one-time vanilla algorithm marker. For planets with factories, use runtime resource queries and the factory pool. Regenerated scratch terrain can differ.
- [Private tasks](../../src/Migration/UpgradeVault.cs) use `TitanWorlds/UpgradeJobs` under the BepInEx config directory. The private `.twcopy` payload has a wrapped sidecar. Missing records isolate the job. Legacy `TW-Check-<GUID>` slots from the old prototype remain quarantined. Recovery checks the destination and all remaining private files against the receipt before cleanup. Conflicting files or mod companions leave the task isolated. The receipt is removed last. Only the final confirmation stages verified bytes in the destination directory and exposes the main last.
- [SaveTransaction](../../src/Persistence/SaveTransaction.cs) retains the existing pairing, disk checks and rollback. A progress digest supplements byte checks. In case of failure retain the source and task files. Never overwrite the original to recover a copy.

## Open checks

Manual UI checks, concurrency, large-save performance, long-running AI and power-loss recovery still require independent acceptance. The pause report requires a compatible paused world. Release acceptance needs separate authorization.
