# Changelog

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
