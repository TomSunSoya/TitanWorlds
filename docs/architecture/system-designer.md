# Master system designer · 1.2.0 development notes

**English** · [简体中文](system-designer.zh-CN.md)

Per-system editing applies to new Master worlds with the current natural layout. Save transaction safeguards also protect existing worlds. The branch was rebased on 1.1.6 (`e8677ba`). Version 1.2.0 remains in development. See the [current UI and feature checks](galaxy-designer-requirements.md#11-template-and-copy-verification).

## Official templates and same-galaxy copying

- The [guide and diagrams](galaxy-designer-templates.md) cover both complete v14 profiles. The [template reader](../../src/Configuration/DesignerTemplates.cs) parses a fresh draft from an embedded resource with the normal profile reader. Replacement clears history and detaches the previous file. Canceling preserves the draft, camera and selection.
- [Copying](../../src/Preview/DesignerCopy.cs) requires distinct outer hosts in the same galaxy and excludes wide layouts and edited destinations. For a fully inherited system, capture member count, sizes, body classes and moon families from the current preview. For an edited source, transfer only the edited parts. Rebuild local keys, retain locks and explicit overrides, clear reroll counters and regenerate with the destination host ID and native seed.
- [Trial state](../../src/Preview/DesignerTrial.cs) and [panel integration](../../src/UI/GalaxySetupPanel.Trials.cs) use a separate full preview queue. The temporary `Setup` has no registration for lobby export or game start. Recheck the original draft, profile revision, native combat and environment settings, resource multiplier, themes and compatibility before confirmation. Cancel, reselection, close and stale results discard the trial. Copying adds one undo entry. Both operations require a fresh ordinary preview before starting.

## Stars

- Native generation establishes positions and host identities. Before generating a host’s planets, `CentralMultiStarRuntime.PrepareGalactic` checks edits against the actual host and frozen native seed. An explicit primary A triggers deterministic sampling through the native generator. One legal candidate supplies all physical fields. Host ID, native seed, position, resource gradient and garrison parameters survive, including for single stars.
- Unedited hosts follow the template. Individual overrides allow one to four stars. Automatic companions follow system sampling. A specified slot’s source seed is independent of retries in other slots. If the requested star cannot fit, generation reports an error.
- Manual designs use profile v14 and inner Master contract v10. Edits are ordered by host ID and participate in both digests. Loading rechecks the native host, the candidate for A, members and boundaries. Legacy generation retains its original rules. Autodetected DSP 0.10.x builds need `StaticVerified`. Multiple stars and custom starting primaries additionally require the `CentralMultiStarPhysics` group.

## Interactive map

The current Master natural layout draws a rotatable map from a full preview snapshot. It copies names, native seeds and 3D positions before freeing native objects. Repeated clicks cycle through nearby projected points. The list also allows exact selection by number. Navigation leaves the galaxy unchanged. After an edit the old map stops accepting selections. Starting requires the latest valid preview. Designs bind the galaxy seed, system count, host ID and native seed. Existing designs lock seed searches and galaxy changes. History lasts for the editing session.

## Planets and moons

**Edit these planets** materializes the last successful preview as a tree. Planet edits leave the star count free unless explicitly set. Stars, planets and the entire system can be reset independently. History holds 30 steps. The preview queue coalesces rapid edits.

- Designers use durable local node keys. The compiler assigns game IDs at emission. Keep a rocky first orbit, a giant second orbit and its first moon at #103. Moons of the first planet emit later. With only two primaries the first planet cannot receive a moon.
- Each system permits 16 primary orbits and 32 bodies, with up to eight moons per parent. Check stellar envelopes, orbital spacing, Dyson clearance and Dark Fog clearance. A single compact primary includes its accretion disk. Explicit birth A also requires the opening flyby protection.
- Sizes run from 1× to 5× in half steps. Rocky parents must accommodate their moons. Size and group locks protect editing values. A local reroll uses the current distribution and the node’s own counter, leaving other sizes intact. Reordering can affect native IDs and seeds. Compare adjacent valid previews for changes in orbits, themes and seeds. Exact ore locations require surface generation.
- A local projection sets valid counts and capacities for an edited system. Contract validation reconstructs each slot, size, parent and seed from its tree. Matching the range alone is insufficient. A reset restores the original template. Unedited systems retain their rules, though the native galaxy-wide habitable planet count can affect themes.
- Compact v14 JSON accepts up to 524,288 characters. Earlier profiles keep their 16,384-character limit. Star and planet edits share a frozen galaxy identity. Cross-seed transplantation is unsupported. Earlier plugins cannot load v10 design saves.

## Per-body themes, rotation and ore types

**Optional fields.** `DesignBody` writes `theme`, `rotation`, `includeVeins` and `excludeVeins` only when set. Older v14 profiles and v10 contracts with only size or topology edits retain identical JSON and digests. Reject explicit defaults such as `"theme":0` and `"rotation":"Auto"`, duplicate or unknown keys and conflicting masks. `ContractFactory.VerifyDesign` and `HydrateDesignOverrides` rebuild runtime fields from `Edits` without duplicate serialization.

**Themes.** `ThemeCatalog` and `AstrophysicalThemePatches` allow all rocky themes on rocky planets and moons, and all gas and ice themes on giants. Temperature, distribution and uniqueness restrictions do not apply to those overrides. Home #103 excludes Waterworld, theme 16 and algorithm 7. In `UniverseGen.CreateGalaxy` the transpiler calls `P2Runtime.ApplyContractBirthIds` before `Assert.Positive(birthPlanetId)` to restore the contracted birth IDs. Changing roles clears incompatible themes, ore types and tidal or resonance choices.

**Rotation.** `PlanetRotationRules` supports `Auto`, `Normal`, `TidalLocked` (1:1), `TidalLocked2` (1:2), `TidalLocked4` (1:4), `LaySide` (absolute obliquity at least 70°) and `ClockwiseRotate` (retrograde). Rocky planets and moons support all seven. Moons synchronize against the parent’s solar year on any orbit. Giants allow automatic, normal, horizontal and retrograde rotation. Recompute `runtimeSystemRotation` while retaining `MultipleSatellites`. Orbit fitting and `ResizeRotation` on loading preserve the trait. `GalaxyValidator` checks flags, periods and obliquity.

**Ore types.** `DesignedVeinRules` provides default, required and forbidden states for all 14 `EVeinType` values, including crude oil at ID 7. The rules apply to non-giants. Unedited bodies keep native behavior.

1. In five `PlanetAlgorithm*.GenerateVeins` methods, call `ApplySpotOverrides` after the `RareVeins` loop and before the birth check. Adjust `veinSpot`, `veinCount` and `veinOpacity`, zero forbidden types and use a deterministic seed for missing required clusters.
2. In `AreaVeinClusters.AfterNative`, after `CompanionRareVeinEnricher.Append` and before area expansion, `EnsureIncluded` adds a cluster if a required type is still missing. Solids get up to seven nodes. Oil snaps to ground, follows native production multipliers and keeps normal oil semantics under infinite resources. The starting iron and copper clusters 1 and 2 survive exclusions. Exclusions suppress additional random clusters and apply to companion enrichment, area counts and template selection.

## Editor state and compatibility

The rules page keeps astrophysical settings and global birth size accessible when seed, count and search are locked. An edited birth tree shows the birth node’s size as read-only. Before opening the editor or restoring history, check unfinished inputs and the whole candidate profile. Invalid input leaves history intact. Geometry failures can still be repaired in the editor. Editing, undo and redo retain the loaded profile association. Capture the file revision when browsing and check it again before loading, overwriting, renaming, deleting or confirming a trial.

`NeedsCentralMultiStar` denotes multi-star topology. Explicit birth primary A needs flyby protection even in a galaxy of single stars. The load guard and compatibility report use `RequiresCentralPhysics` to express the combined dependency. Single outer stars, automatic birth primaries and planet-only edits add no flyby dependency on identity-verified DSP 0.10.x builds.

A black hole chosen as birth primary retains the native unipolar magnet veins from `PlanetAlgorithm.GenerateVeins`. The inspector explains this. Other custom primaries also explain flyby protection and the native resource rules of their star type.

## Wide systems and Nebula integration from 1.1.6

- Editing birth stars hides the usual hierarchical orbit card. For central natural layouts with `ISunProvider` registered or wide mode active, the rules page retains a separate spacing selector. The designer indicates wide mode. A host changed to a single star stays out of `WideHosts()` and uses `CentralDysonIntegration.ApplyDesignedSingle`. `SunProviderRun` alone manages surviving wide hosts, skipping `ApplySystem` and `ApplyDesignedSingle` for them.
- `HostWorldSync.FromSettings` carries `Edits` in lobby previews. `HostWorldSync.Import` preflights `Kind.Contract` through `P2Runtime.RequireAdoptable` and `Kind.Settings` through `P2Runtime.RequireAdoptableSettings`. Reject missing providers, missing central or flyby compatibility, unverified identity and residual patch blocks before pausing the host. Dense requests (at least 512 bodies) keep `setup.PreviewIsCurrent` false and lobby export at `Kind.None` until background analysis and main-thread authorization finish.
- Keep the unique five-argument `GalaxySetupHooks.GeneratePreview` signature for `ApiProbe`, `WideProbe` and `NebulaProbe`. The internal request-aware entry is `GeneratePreviewForRequest`.

## Dyson clearance for new designs

Only newly created manual designs add `dysonClearance = titanworlds-designer-dyson-1` to v10. Include it in the input fingerprint and contract digest. Unmarked v10 saves replay and resave unchanged. Existing layers keep their radii, including past overlaps. Unedited hosts use the original rules. Combat v10 worlds require a Dark Fog layout and astrophysical worlds require an ore screening marker.

One AU equals 40,000 game units. Let `D` be the distance from the star or barycenter to the first planet. Let `R` be the maximum of the planet’s radius and each moon’s orbital radius plus its own radius. Include deferred first-orbit moons that appear after #103. The family’s inner edge is `D − R`. The upper bound common to layers and sails is at most `floor(min(D − 2200, D − R − 1000))`. These bounds retain native avoidance and the orbit planner’s surface clearance.

- Multi-star systems also enforce the stellar envelope, energy cap and nominal radius limits. Save the inner edge of the complete family and verify it under the same version during reconstruction.
- Single stars keep the native maximum. Round the maximum of the native minimum, 4,000 and the stellar or accretion disk edge plus 1,000 up to the next multiple of 100. Leave room for valid orbits and reject combinations without an initial layer or sail orbit during preview. Initialize minimum, maximum and default radii from this galaxy’s contract. Keep native gravity and power and leave imported structures in place.

## Save transaction

Historical digests retain canonical number text. Try the original representation for each non-integer and confirm an exact read-back using the current runtime. If necessary, repeat with 17 significant digits. Abort if neither round-trips. Full previews and new worlds also check numbers while computing digests. Embed the contract tree directly in the sidecar to avoid an early lossy parse.

After writing the main save, use one read-only handle for length and full SHA-256. Before writing the sidecar, check pairing, structure, digests and build-plane version with the normal loader and independently verify the current world digest. P5 uses the virtual anchor reader. After atomic replacement read back the bytes before reporting success and clearing backups. Roll back the main save, sidecar and registered DSPModSave companions on failure. If autosave rotation leaves an orphan temporary sidecar, preserve a separate `.retained.*` recovery file on the next commit.

These checks cannot reconstruct values already lost from an older sidecar. Mismatched pairs and digests require a complete matching backup.

## Dense previews

Natural-layout panel previews with at least 512 actual bodies follow three stages. The threshold only selects the execution path. Input debounce stays at 250 ms. Vanilla and small previews, fast seed probes, game starts and loads keep their synchronous lifetimes.

1. On the Unity main thread freeze the descriptor, serialize native generation, check structure, stars and combat clearance, then copy planet data, gas arrays, theme query results and native relationship checks. Release the native galaxy, exit the generation context and clear temporary registration. Shared native generation must finish on the main thread in one frame.
2. `PreviewAnalysis` receives only this request’s detached managed contract and snapshot. The worker writes canonical text in system order, preserving field order and numeric read-back checks. Compute SHA-256 for the input header and for the contract header carrying the input fingerprint. Validate every body against the frozen world and build the display model. The general validation entry point still checks the contract structure independently. Construct full body error paths only on failure.
3. The panel polls completion with starting disabled. The main thread publishes the fingerprint and authorizes starting only for the current request, live descriptor and unchanged combat and environment settings. Input changes, request replacement, close and disposal cancel old work. Discard late successes and errors. A seed match receives a full preview. A target found while profiles are visible waits for the editor to reopen.

The overview list retains original system and body indices. Above ten rows, equal-height placeholders preserve scroll distance. Instantiate visible rows plus two on each side. Filtering, locating, zooming and scrolling reuse the preview. Explicit options can reuse their controls after completion. Refresh inherited rules, the first complete result and entry points for capturing a tree.

Temporary natural-layout previews still check build radii, freeze surface parameters and assign themes. Hosts without evolution flags can skip registration in runtime tables. Hosts with flags require registration because `HasDryGround` may generate a terrain copy via `PlanetData.GetUnloadedCopy` and look up surface rules by the original galaxy and body ID. This rule applies independently of the 512-body threshold. Native maps, fast searches, starts and loads retain their registrations.

Preview digests use UTF-8 blocks split on system boundaries. Each request can cache up to 256 precision-checked numbers and computes both digests in the original order. Never use this cache when writing a sidecar. Hash only the valid buffer length, clear and return buffers on success, error or cancellation, and keep verified numbers private to each request.

With `PreviewTiming` disabled, no phase timings are collected. Asynchronous requests track generation, application, background verification and suspension separately. Suspension includes scheduling and frame delays. `syncMs` excludes suspension. `totalMs` starts at the last edit. `frameMs` covers only the result application frame. Investigating stalls requires frame intervals across the whole preview.

## Parallel work with 1.1.5

The general save fixes in this branch were `ab9e3ba` and `8cce55a`. Version 1.1.5 ported them separately in `846be02` and added shared canonical text for digest calculation. Keep independent verification, v10 handling and per-system parsing. In `P2ContractJson` retain the order `veinScreening`, `designer`, `dysonClearance`. Compare both input and contract digests across the implementations. Include unmarked v10 and v9 controls.

## Verification limits

The [save and system rechecks](../release/1.2.0-recheck.md) and [earlier Player report](../release/1.2.0-player.md) describe earlier builds. They do not cover this redesigned UI, the templates or same-galaxy copying.

`--designer` runs native star generation with isolated assemblies in a desktop harness and uses controlled orbital fixtures for serialization and regeneration. Real acceptance still includes F, red giant and black hole starts, a single black hole, all singles with only host 17 quadruple, and the reverse override. Check opening flight, disk clearance, solar production, Dyson layers, combat compatibility, resources, factories and a cold load after removing the user profile. Follow the current stable-build policy for live tests.
