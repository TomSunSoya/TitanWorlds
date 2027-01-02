# Changelog

**English** · [简体中文](CHANGELOG.zh-CN.md)

## 1.3.1

- Reuse the exact centimetre transform within each large terrain array, precompute ore cluster spacing limits with reusable scratch buffers and a scoped base-height query, and inline terrain noise wrappers.
- Replace repeated JSON text comparisons with zero-alloc canonical/exact-bit checks, add lazy duplicate-key hashing and a per-write storage number cache, deep-clone contracts directly during migration preparation, hoist generic argument lookup in `MethodFingerprint.Decode`, route `CentralMultiStarRuntime.TryGet` through the published lock-free snapshot, and encode sidecar UTF-8 bytes once per commit. Full file hashing, independent read-back and rollback remain in place.
- Bundled optional Windows x64 `BepInEx/plugins/TitanWorlds.Native.dll` (ABI v4, zero third-party runtime dependencies, per-kernel AVX-512/AVX2/SSE2/Scalar dispatch with automatic managed C# fallback and isolated baseline/dispatcher TUs):
  - SoA ore cluster spacing (`tw_vein_min_dist_sq_pre`, AVX2 default in `auto`, AVX-512 opt-in) with uniform/per-site squared limits, early spacing rejection (`TW_NATIVE_EARLY_SPACING`), and exact managed NaN fallback.
  - 0-ULP batch `SimplexNoise` for all 14 terrain algorithms (`Algo1`–`Algo14`, `tw_simplex3_eval_soa` / `tw_simplex3_eval_vec3_exact`, AVX-512 default in `auto` when supported), gated by `FeatureId.NativeTerrainNoise` method/layout fingerprints, `.cctor` / static table checks, and `OptionalPatchGroups` conflict rollback, preserving `ScaledTerrainReliefPatches` sampling/relief composition and probing runtime `mul; conv.r8` widening (`DetectWidenBeforeRadiusMul`).
  - 0-ULP batch `PlanetRawData.QueryHeight` (`tw_query_height_batch`, AVX-512 default in `auto`), gated by `FeatureId.NativeQueryHeight` and foreign-hook purity checks, probing UnityPlayer Mono ECMA-335 `double` stack promotion (`DetectQueryHeightWidenFp`) for exact bit-for-bit parity.
  - Bounded deterministic Win32 thread pool (`tw_pool.cpp`, `KERNEL32.dll` only, max 8 threads / 7 workers, MXCSR propagation/restoration, strict join barriers, concurrent-caller auto-yield, `ProcessExit`/`OnDestroy` shutdown). Defaults to `TW_NATIVE_THREADS=auto` (`min(4, max(1, logicalCores/2))`); set `TW_NATIVE_THREADS=1` for strict single-thread execution.
  - Environment overrides: `TW_NATIVE_BACKEND`, `TW_NATIVE_VEIN_BACKEND`, `TW_NATIVE_TERRAIN_BACKEND`, `TW_NATIVE_HEIGHT_BACKEND`, `TW_NATIVE_DISABLE_VEIN`, `TW_NATIVE_DISABLE_TERRAIN`, `TW_NATIVE_DISABLE_HEIGHT`, `TW_NATIVE_EARLY_SPACING`, `TW_NATIVE_THREADS`.
- Added hardened native bounds checks eliminating `SimplexNoise` fastfloor/ijk int32 UB, deterministic feature-profile regeneration covering all 19 baselines, and deep-copy cloning for `GalacticSystemContract`.
- Added sanitized `Native acceleration` and `Native height query` rows to the Compatibility panel and copyable diagnostic summary.
- Save formats and sync protocol `1.3.1+sync5` stay unchanged. Final verified benchmark numbers are published in `docs/release/1.3.1-performance.md`.

## 1.3.0

- Import clean vanilla DSP 29659 manual saves in peaceful or Dark Fog mode. Keep the native galaxy as-is or redesign eligible systems, including planets, moons and compact multiple stars. Verify the v13 copy after a restart. The original stays independent.
- Added **Galaxy insights** to the starmap finder. Compare known minerals, land estimates, Dyson light, logistics distances, scenery and factories. Explore the map, rank systems, set waypoints and shortlist hosts.
- Added [Galaxy upgrade](docs/architecture/galaxy-upgrade.md) for eligible expanded Simple, Expert and Master single-player saves. Edit stars, planets and moons where permitted. Older fixed multiplier worlds retain their structure and allow mineral and rotation edits.
- Reject incomplete star, planet, combat, vein and ship data before migration can omit a dependency or a progress record.
- Distinguished remote scans from visits. Protect existing construction, logistics and Dark Fog dependencies. Inspect links and all eight frozen hive orbits on restricted hosts.
- Added six local presets and custom regeneration. Set ranges for planet counts and sizes, giant frequency, stellar groups, theme and rotation probabilities under the saved generator.
- Added named plans, local autosaves, A/B comparison, shared layouts, 30 steps of undo and redo, per-system reviews and post-restart mineral coverage.
- Keep the original and name the verified copy. Carry an empty DSPModSave 1.2.2 file or a single UXAssist v2 record. Use Titan Worlds alone for migration. Older readers reject upgraded v11, v12 and v13 saves.
- [Migration tests](docs/release/1.3.0-upgrade-iteration-5.md) · [Planning tests](docs/release/1.3.0-upgrade-iteration-6.md). Release acceptance is pending.

## 1.2.0

- **Configuration loading.** Local imports and Nebula clients reject profiles with too many top-level fields early. Duplicate checks preserve field order and the existing size allowance for large designs.
- **Nebula lobby previews.** Fixed a client error when the host’s system count falls outside the native slider range, including 20-system galaxies. If the host changes the galaxy, review the refreshed preview before pressing Start again. Failure dialogs now show the diagnostic location relative to the game folder.

- **Try two official templates.** Preview Twin Suns or Giant’s Cradle without changing your draft. Confirming replaces the whole draft and clears undo history. Your saved profiles stay intact.
- **Copy a system within a galaxy.** Compare an unedited destination before and after copying. The target keeps its native identity and generates its own orbits and terrain. Undo the copy in one step. Home and wide layouts are excluded.
- **Read crowded maps.** The designer shows the body tree, orbit chart and inspector together. Selected labels look for open space and route their connector between nearby moons. A failed preview explains how to recover without starting the wrong world.
- **Design individual systems before launch.** Open the galaxy designer in Master, rotate the map or select a system by number, and choose one to four stars. Set the primary and companions separately, including the starting star.
- **Edit planets and moons.** Resize, add, remove and reorder bodies, change a moon’s parent, lock sizes or reroll a group. Undo, redo, reset a system and compare the latest preview with the previous one.
- **Choose what a world contains.** Set an eligible theme and rotation per body. On rocky bodies, choose tidal locking or resonance and set each vein type to default, include or exclude, including crude oil. Starter iron and copper stay available. After switching a planet between rocky and giant, the automatic theme label now waits for the new preview and updates in place.
- **Follow individual stars.** The starmap labels members A–D. Double-click a member in the detail card or use its magnifier to keep the camera on that moving star. Clouds on enlarged rocky planets now scale with the planet.
- **Preview dense galaxies.** The designer checks large snapshots in the background, renders nearby list rows and ignores outdated results after edits or closing the panel. Global rules and profiles remain available after edits.
- **Protect new and existing worlds.** Edited systems reserve room for Dyson layers and sails around the innermost planet and its moons. Fixed orbital period rounding and interrupted autosave rotation. The plugin verifies the save pair and written bytes before committing a save. Existing saves retain their original rules.
- **Rendering and profiles.** Guard a late rendering callback during loading on build 29659. Handle negative cloud style indices and release GPU buffers on renderer reuse or failed initialization. Detect external profile edits before overwriting a file or confirming a preview.
- **Star capacity and Nebula sync.** Added `TitanWorlds.Api.StarCapacity` for mods that expand the game's star tables. Thanks to [sp00ktober](https://github.com/sp00ktober) for [#17](https://github.com/TomSunSoya/TitanWorlds/pull/17) and [#27](https://github.com/TomSunSoya/TitanWorlds/pull/27). Titan Worlds alone still allows up to 80 systems and 255 native stars, and Vanilla-equivalent starts remain capped at 80 systems even with a capacity mod. When extra stars exceed capacity, the birth system and hosts with stellar designs keep their counts while automatic hosts share the available space; only worlds needing adjustment record the distribution rule, and existing saves keep their original counts. Loading a save or joining a host checks capacity and sun mappings before calling the sun provider or reading design data, so keep required capacity and sun provider mods installed. Designer profile size limits scale with host count using a strict per-host upper bound. The Nebula bridge now uses sync protocol v5, applies the host's star budget in lobby previews and rejects invalid settings; update the host and all clients to 1.2.0 together.
- **Compatibility.** Back up the main save and its companion files together. Older plugins cannot load newly designed worlds. Live Nebula and MultiSun sessions and a formal performance comparison with 1.1.6 remain unverified.

## 1.1.7 (2026-12-25)

- Fixed a HarmonyX 2.6–2.11 issue that could make blueprint pastes apply the wrong foundation changes on uneven ground or show incorrect build previews near Dark Fog bases and ruins. Thanks to [sp00ktober](https://github.com/sp00ktober) for [#22](https://github.com/TomSunSoya/TitanWorlds/pull/22).
- Titan Worlds now preserves affected control flow when patching game methods. If cleanup after a failed patch cannot be verified, restart the game before entering an expanded world.
- The workaround stays off on HarmonyX 2.5.5 (included with the Thunderstore BepInEx 5.4.17 package) and 2.12 or later. Save formats and galaxy generation rules are unchanged.

## 1.1.6 (2026-12-23)

- Thanks to [sp00ktober](https://github.com/sp00ktober) for [#9](https://github.com/TomSunSoya/TitanWorlds/pull/9), [#10](https://github.com/TomSunSoya/TitanWorlds/pull/10), [#11](https://github.com/TomSunSoya/TitanWorlds/pull/11), and the regression case from [#13](https://github.com/TomSunSoya/TitanWorlds/pull/13) (the rounding fix itself was superseded by `ToStorageJson` in 1.1.5).
- Added the public `TitanWorlds.Api.CentralSystems` API ([#9](https://github.com/TomSunSoya/TitanWorlds/pull/9)) so companion mods such as MultiSun can turn central multi-star members into real galaxy stars and take over or release their member presentation, starmap markers, system card, finder row and shared Dyson sphere.
- Added opt-in wide multi-star systems ([#10](https://github.com/TomSunSoya/TitanWorlds/pull/10), `TitanWorlds.Api.WideSystems` / `ISunProvider`). The option is shown only when a provider mod registers. The `.dsv.twmeta` sidecar records a `sunProvider` block outside the contract hashes and checks provider identity, revision, star slots and member records across new games, loads, saves (including 1.1.5's parallel `PreparedContract` transaction) and joins. Without a registered provider, single-star and compact multi-star worlds are unchanged.
- Shipped the optional Nebula multiplayer bridge as `BepInEx/plugins/TitanWorlds.Nebula.dll` alongside `TitanWorlds.dll` ([#11](https://github.com/TomSunSoya/TitanWorlds/pull/11)). It syncs frozen contracts (using `ToStorageJson` for exact Mono double round-trips) and lobby previews, and enforces 1.1.5 compatibility checks and `sunProvider` validation. Fixed a Windows PowerShell splatting bug when passing `-NebulaApi` to `Build-TitanWorlds.ps1`. Without Nebula, single-player behavior is unchanged (BepInEx logs once that the bridge is skipped for its missing dependency). With Nebula installed, both host and client must have Titan Worlds.
- **Verification scope**: packaging and offline regression suites passed on Windows DSP `0.10.35.29659` (BepInEx 5.4.17.0, `NebulaAPI.dll` 2.1.0). The contributor's in-game probes (`ApiProbe`, `WideProbe`, `NebulaProbe`) ran on DSP 29659 under Wine on macOS; native Windows in-game acceptance is pending maintainer verification before release. Back up matching `.dsv`, `.dsv.twmeta` and any `.moddsv` files before upgrading.

## 1.1.5 (2026-12-23)

- Fixed a rounding issue with some orbital periods that could prevent expanded saves from loading. Titan Worlds now checks the sidecar and attempts to restore the original files if a write fails. Keep any `.retained.` files after an interrupted autosave rotation. Already damaged saves require a matching backup.
- Expanded saves wait less often for planet scans. Large saves can hash the main file while validating the sidecar. Full SHA-256 pairing checks remain in place.
- Optimized single-input smelting in expanded worlds while preserving production cycles, material use, power and statistics timing. UXAssist or conflicting smelting or power patches cause this feature to fall back to the base game.
- Added a Compatibility panel to the main menu, pause menu and galaxy setup. Check feature status, see fallback reasons and copy a diagnostic summary.
- Tested on Windows DSP 0.10.35.29659. Existing worlds keep their generation rules. Back up the matching `.dsv`, `.dsv.twmeta` and any `.moddsv` before upgrading. Load a copy and save to a new slot. Avoid writing a 29659 save with an older DSP build.

## 1.1.4 (2026-12-21)

- Thanks to [sp00ktober](https://github.com/sp00ktober) for adding English alongside the original Chinese in the installation notes, 5× equatorial blueprint guide, UI design, contributor instructions and release test reports in [#8](https://github.com/TomSunSoya/TitanWorlds/pull/8).
- This release updates documentation and version identifiers only. Gameplay, galaxy generation, save formats and supported DSP builds are unchanged from 1.1.3. You can continue playing existing worlds.

## 1.1.3 (2026-12-13)

- Support DSP 0.10.35.29659 alongside 0.10.35.29151. Restore loading, system modeling, first-landing, smelting and minimap optimizations on the newer build.
- Environmental damage in central multiple-star systems follows each moving star's position, type, spectrum and radius. Flight drag, sinking, compact-star boundaries and wreckage attraction use the member's frame. Empty space at the barycenter does not inflict stellar damage.
- Preserve both native environment options and invalidate stale previews. When blueprints retain vegetation, plants on affected adjacent terrain follow the changed height.
- Back up each save and its sidecar before upgrading. Keep the older pair for rollback because 29659 writes a newer game save format.

## 1.1.2 (2026-12-13)

- Editing a weight now leaves the other bars at their existing heights. Use − / + to change each chart's scale. Orange bars retain values above the displayed scale.
- Large saves on Windows use the system SHA-256 provider when available. Full save and sidecar verification remains in place, with a managed fallback.
- On DSP 0.10.35.29151, expanded worlds avoid redundant factory and minimap drawing during loading. When entering a system at low frame rates, spare time within a small per-frame budget advances additional surface mesh steps.
- Reduce first-landing stalls on fully paved factory planets when terrain is already level, vegetation is absent and all veins are buried.
- On the verified 29151 build, speed up single-input smelting and the proliferator goal check. Large minimaps keep drawing without uploading identical data every frame.
- With UXAssist installed, smelters keep using its update path so in-game buffer settings still take effect.

## 1.1.1 (2026-12-12)

- At Universe Exploration level 3, Finder checks each planet’s distance from the player against the 6 LY resource observation boundary used by planet details.
- Renaming a planet or star updates the open Finder on the next frame and preserves the current search and filters.
- Finder sorts by the luminosity shown in star details and includes every member of a central multi-star system.
- Setup markers, button bevels, and badges in planet details and the starmap use 4× sampling for smoother edges at high resolutions.
- Drag bars vertically to adjust body count and size weights, or enter exact values beneath the bars.
- Fixed white circular patches on the minimap and starmap globes of 4.5× and 5× planets. The heightmap camera now clears peaks and raised foundations during initial modeling and when landing or paving triggers a new capture.
- On enlarged planets, Shift-drag foundation lines respect Dark Fog bases and fill base pits. A 10×10 brush also checks cells at its corners. Small brushes and blueprints level the painted cells. Leveling the surrounding terrain no longer buries deposits outside the blueprint.
- New `layout-4` worlds created in 1.1.1 with Astrophysical Rules enabled use the original terrain elevation to select oil and other deposits. Older saves keep their previous rules, including after a resave. Load worlds that use the new rule with 1.1.1 or later.
- In `layout-4` worlds, vessels avoid moving enlarged planets and fly around them to reach far-side docks. Vessels leaving a close moon now clear the departure port before following the rotation of the parent planet.

## 1.1.0 (2026-12-11)

- **Optional birth world size.** New natural layouts (`layout-4` / profile v13) let you choose 1×–5× in half steps, with 1× as the default. At 4.5× or 5× the starting giant scales to an allowed tier of at least 1.5× when available. The space capsule sits flush with its landing pad, starter iron and copper stay within walking distance as the radius increases, and new vein clusters keep clear of spawn. The prologue Dark Fog camera clears the horizon, coastal vegetation follows the shoreline, and Dark Fog relay co-landing checks project onto the resized surface. All three legacy layouts (`layout-1` through `layout-3`) replay their saved generation rules, including worlds created in 1.0.0–1.0.1.
- **Pre-game Seed Hunter.** Combine rocky size, moon count, theme, planetary singularity, host or companion star, and eligible rare-reserve filters in Simple, Expert or Master. `FastProbe` checks seeds across frames and reports live progress. Press `Esc` to cancel. On a match, the full galaxy preview opens at the matching planet or system.
- **In-game Starmap Finder.** Press `Ctrl+F` on the starmap to open the bottom-left drawer. **Focus** opens planet details and **Nav** toggles the navigation waypoint. Resource data follows `universeObserveLevel`. Observed systems can scan in the background without loading a factory. Hover, scrolling, dragging and hotkeys stay within the drawer during use. With UXAssist 1.6.4, the expanded panels had zero overlap at 1280×800, 1920×1080 and 3840×2160.
- **Starmap badges.** Planet labels show their 1×–5× size tier. Gold 2★–4★ host badges identify central multi-star systems. Each badge is a separate child element that resets when the game recycles its label, preserving player renames, UXAssist 1.6.4 label text and Virtual Anchor names.

## 1.0.1 (2026-12-10)

### Highlights

- **Redesigned Galaxy Setup (Simple / Expert / Master / Profiles).** A DSP-style holographic split pane keeps setup controls alongside the preview. In Simple, click a seed highlight to locate a world or choose among tied worlds. Expert has nine-tier visual weight bars, and Master offers stellar and full-system orbit scales. Invalid fields show inline feedback while the last valid preview stays visible. Browsing profiles preserves current edits, and replacing an edited preset or loading a profile prompts for confirmation. System details group moons by parent, preview tabs sit above the filters, and buttons display their final tint as soon as the panel opens or refreshes.
- **In-game planet size badge.** Planet details (`UIPlanetDetail`) show a 1×–5× multiplier pill, with a blue-violet tier for 4×–5×. Hover to see the effective radius and, when the name field is constrained, the full planet name. The pill hides during renaming so `overrideName` contains only the player's text.
- **Parent–moon size ordering (`layout-3` / profile v12).** New natural layouts keep every rocky size draw and give each rocky primary the largest size in its family. When a moon outgrows a 1× giant, it swaps sizes with an eligible moon of a larger giant or with a rocky primary, if available. The birth moon stays at 1×. Saves and profiles from 1.0.0 (`layout-2`) and earlier replay their original size rules.

## 1.0.0 (2026-12-05)

Initial public open-source release under the MIT License.

### Highlights

- **Galaxy Designer UI (Simple / Expert / Master)**: In-game new-game star map panel with presets, seeded previews, distribution controls, and separate starting vs. outer system design.
- **1×–5× Planetary Scale Expansion**: Independent per-body 1×–5× size rolls for rocky planets, rocky moons, gas giants, and ice giants (birth world stays 1×), with up to 16 primary orbits, 32 bodies per system, and 8 moons per parent.
- **Scaled Building, Terrain & Logistics**: Adapted up-to-500-segment build grids, flattened terrain, area vein clusters, scaled whole-planet foundation ore alignment, scaled belt & Gizmo preview plane, zero-cost identical reform skipping, scaled dispenser energy/charge limits, local drone docking shader compensation, miner footprints, spraycoater geometry, and finite-segment ejector obstruction checks.
- **Central Multi-Star Systems & Astrophysics**: Master mode 1–4 star hierarchical systems with blue/red giant, white dwarf, neutron star, and black hole companions, moving-member physics & starmap rendering, per-member directional solar power, and astrophysical theme/mineral weighting.
- **Dark Fog & Combat on Expanded Planets**: Full support for Dark Fog across Simple, Expert, Master, and virtual-anchor worlds, including scaled ground combat, turret horizon checks, spatial-indexed Lancer facility targeting, fleet orbit clearance, and projectile/drop ground heights.
- **Save Integrity & Mod Compatibility**: Paired `.dsv.twmeta` save contracts with transactional rollback, autosave rotation checks, `DSPModSave` companion rollback, `CommonAPI` preloader compatibility, and adaptations for `BlueprintTweaks`, `LogisticsBotsTweaks`, `CheatEnabler`, and `UXAssist` (including exit tooltip cleanup and moon orbit detail layout).
- **Major-Version Compatibility Policy**: Fully verified on DSP `0.10.35.29151` (Unity `2022.3.62f3c1`) and adapted for `0.10.35.29642` (`PlayerMove_Sail.GameTick` dual star hard-limit shape); minor/patch updates within the `0.10.*` / Unity `2022.*` series run with a one-time notice at the player's own risk, and existing expanded/virtual-anchor saves load across minor updates.
