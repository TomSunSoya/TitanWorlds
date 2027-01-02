# Titan Worlds

**English** · [简体中文](https://github.com/TomSunSoya/TitanWorlds/blob/main/packaging/README.zh-CN.md)

**1.3.1 · Performance update** · Optimizes terrain height conversion, ore cluster placement (precomputed spacing limits, SoA layout, early spacing rejection and scoped base-height queries), 80-system migration previews (−45.6%) and contract checks. Bundles an optional Windows x64 `TitanWorlds.Native.dll` (ABI v4, AVX-512/AVX2/SSE2/Scalar with zero third-party runtime dependencies) covering ore cluster spacing, all 14 terrain `SimplexNoise` algorithms (`Algo1`–`Algo14`), 0-ULP batch `PlanetRawData.QueryHeight`, and a bounded deterministic Win32 thread pool (`auto` defaults to `min(4, max(1, logicalCores/2))`, override with `TW_NATIVE_THREADS=1|2|4|8|auto`). Optional overrides: `TW_NATIVE_BACKEND=auto|avx512|avx2|sse2|scalar|off`, `TW_NATIVE_VEIN_BACKEND`, `TW_NATIVE_TERRAIN_BACKEND`, `TW_NATIVE_HEIGHT_BACKEND`, `TW_NATIVE_DISABLE_VEIN=1`, `TW_NATIVE_DISABLE_TERRAIN=1`, `TW_NATIVE_DISABLE_HEIGHT=1`, `TW_NATIVE_EARLY_SPACING=0`. Automatically falls back to managed C# on non-Windows/non-x64, missing DLL, or unrecognized game code. Save formats and the multiplayer sync protocol (`1.3.1+sync5`) stay unchanged.

**1.3.0 · Galaxy Reforged** · Press `Ctrl+F` in the starmap and choose **Insights** to find resources and destinations. Try six local presets, batch planning, comparisons and restart verification on supported expanded Simple, Expert or Master single-player saves on DSP 29659. Use disposable saves only. Keep all originals and companions. Older plugins cannot read upgraded v11, v12 or v13 saves.

**Vanilla saves** · Select a clean manual save in **Load Game → Upgrade a copy**. Choose **Convert as-is** or edit eligible systems, then restart DSP and verify the separate copy. Peaceful and Dark Fog single-player worlds are supported. Keep the original file. Never remove a mod file to make a save look vanilla.

Design your galaxy, choose a 1×–5× birth world, and hunt for a seed before landing. After landing, find planets and set waypoints from the starmap. Master supports central binaries, triples and quadruples. Dark Fog follows the new-game difficulty settings.

## 1.2.0 · Design a star system before you land

Try a binary sunrise or build a family of moons around a giant. Open **New game → Titan Worlds → Master → Open galaxy designer**. In Simple or Expert, click **Designer** to open your current draft directly in Master. Your saved profile stays unchanged.

### Start with a template

Select **Templates** and preview **Twin Suns** for a G and K binary, or **Giant’s Cradle** to start on **#103**, the innermost of five moons orbiting a 3× giant. Both templates use 20 systems. **Cancel** returns to your draft. **Replace entire draft** changes the seed and rules, discards system edits and clears undo history. Save your draft first if you want to keep it.

![Twin Suns preview with both stars and the birth moon highlighted](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.2.0/docs/images/v1.2.0/template-en.png)

### Manage planet orbits

Select a star and open **Planet orbits** in the inspector, or click **+ Orbit** above the body tree. **+ Add orbit** adds a rocky planet to the outermost orbit. Select a row to manage the planet and its moons. Removable planets and moons can also be removed directly from the inspector without capturing first. **Remove** lists any moons that will be removed with the planet. You can undo the entire change in one step. The generator calculates the spacing. Each system supports up to 16 primary orbits and 32 bodies in total.

### Give a planet a moon with titanium

1. In **Galaxy**, select a system on the map or find it by number. The gold ring marks home. A diamond marks an edited system.
2. In **System**, choose a planet in the tree. Click **+ Moon** under **Moons**. The parent stays selected so you can add up to eight moons in a row. Click a moon in the list to edit it, then use **← Parent** to return. Adding or removing a body captures the inherited layout for this system.
3. Open **Edit vein types** on the moon and cycle titanium to include (`+`). Each ore type, including crude oil, can be left at its default, required or excluded (`×`). The game determines the deposit locations.
4. Check the orbit and parent in **Moons** or **AU scale**. **Changes** compares adjacent successful previews. Undo a change or reset a system if needed. Wait for the current preview before starting.

![A four-star system with planet III selected in the tree, diagram and inspector](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.2.0/docs/images/v1.2.0/workspace-en.png)

### Copy a design inside the same galaxy

Choose an outer system and open **Copy inherited layout** or **Copy system design** in its inspector. Compare **Before** and **After** and confirm the destination number. The destination keeps its own seed. A copied layout can have different terrain, automatic themes or deposits. One **Undo** reverses the copy.

Home, wide layouts and destinations with existing edits are excluded. [See exactly what gets copied](https://github.com/TomSunSoya/TitanWorlds/blob/v1.2.0/docs/architecture/galaxy-designer-templates.md).

You can choose one to four stars per system, including the birth primary. Rocky planets and moons support tidal locking and orbital resonance. The birth world retains its starter iron and copper even if you exclude extra deposits. Waterworld is unavailable there. Once in game, the starmap can follow an individual star in a multi-star system.

**Before upgrading**, back up the matching `.dsv`, `.dsv.twmeta` and any `.moddsv` together. The designer is for new Master games with the current natural layout. Existing saves keep their generation rules. Older plugins cannot load worlds created with designer edits. The plugin checks the DSP 0.10.x build before enabling custom designs. Multiple stars and a custom starting primary also require verified central star physics.

1.2.0 also lets a separate capacity mod raise the star limit through `TitanWorlds.Api.StarCapacity`. Without one, the limits remain 80 systems and 255 native stars, including any extra suns, and Vanilla-equivalent starts always keep the 80-system limit. Keep the required capacity and sun provider mods installed when loading a larger save. The Nebula bridge now uses sync protocol v5; update both host and clients to **1.2.0** together.

## Other features and compatibility

**1.1.7** fixes blueprint foundation placement on uneven terrain and preview errors near Dark Fog bases and ruins when using HarmonyX 2.6–2.11. The standard Thunderstore BepInEx 5.4.17 package is unaffected. Existing saves keep their format.

**1.1.6** added the public `CentralSystems` API, opt-in wide multi-star system support (`WideSystems` / `ISunProvider` with `.dsv.twmeta` `sunProvider` validation), and the optional `TitanWorlds.Nebula.dll` multiplayer sync bridge (see [CHANGELOG](https://github.com/TomSunSoya/TitanWorlds/blob/main/CHANGELOG.md)). Without Nebula, single-player behavior is unchanged (BepInEx logs once that the bridge is skipped for its missing dependency); with Nebula installed, both host and client must have Titan Worlds. Without a registered `ISunProvider` mod, single-star and compact multi-star worlds remain unchanged.

**1.1.5** targets single-input smelting in expanded worlds. If a method or layout differs, UXAssist is present, or another mod patches the relevant smelting or power methods, this group falls back to native updates. Existing saves keep their generation contract. Back up the main save and all companion files together, test a copy, and save to a new slot. Do not open saves written by 29659 in an older build. Check the compatibility panel for fallback reasons.

1.1.5 fixes a rare rounding error that could prevent an expanded save from loading. It checks the new metadata and attempts to restore the previous files if the write fails. Keep any `.retained.` files after an interrupted autosave. Prefer restoring all files from a single matching backup. The update cannot automatically repair an already damaged or mismatched pair.

While a background scan is running, expanded saves can write the completed planet data in one pass. The game still waits for the current scan and checks each planet. Idle scans, unrecognized code or conflicting patches keep native saving.

## More gameplay screenshots

[Interactive preview](https://tomsunsoya.github.io/TitanWorlds/) · Try the split-pane galaxy setup panel and planet badge workbench in your browser.

**Seed Hunter**

Simple · Large worlds · 20 systems · 5× birth size · Astrophysical Rules and Dark Fog enabled

Start the galaxy-wide hunt at `24681357` with rocky size ≥ 5×, **1:1 tidal** and **Exclude birth**. Seed `24681375` is the 18th candidate. The preview jumps to planet 203 in system 2.

![Seed Hunter and highlighted match](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/01-setup-birth5x-hunter.png)

**5× birth world**

Seed `24681357`, 20 systems, 5× birth size, Astrophysical Rules and Dark Fog on. From a fresh default setup, select **Expert → Large worlds**, enter the weights below, then return to **Simple**. On Mediterranean birth planet 103 (radius 1,000 m), the capsule sits flush with the pad at 1,001 m from the center.

| Size weights | 1× | 1.5× | 2× | 2.5× | 3× | 3.5× | 4× | 4.5× | 5× |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Rocky | 38 | 30 | 20 | 12 | 7 | 4 | 2 | 1 | 1 |
| Giant | 1000 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

![Space capsule and landing site on a 5× birth world](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/02-birth-5x-landing.png)

**Starmap Finder**

For both starmap shots, start with a fresh default setup and select **Master → Central triple**. Use seed `24681357`, 20 systems, 5× birth size, Astrophysical Rules and Dark Fog on. For both the starting and outer systems, set the nine rocky-size weights from 1× to 5× to `8, 6, 6, 6, 7, 5, 4, 3, 6`.

**Rocky** and **Size ≥ 4×** return 46 worlds. Select **Focus** on planet 310 to see its 5× badge on both the map and the detail panel.

![Matching 5× badges on the starmap and planet detail panel](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/03-starmap-finder.png)

**Central triple**

In the same Master galaxy, the gold 3★ and 2★ badges identify a triple and a binary system. Select the triple to see all three members in the detail panel.

![Central triple and gold 3★ and 2★ host badges](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/04-multistar-starmap.png)

## Install & explore

Install **TitanWorlds** and **xiaoye97-BepInEx 5.4.17** in r2modman and select **Start modded**. The plugin was tested on Windows DSP **0.10.35.29659**. Recognition and fallback for **0.10.35.29151** remain available without a new test run on that build. Other `0.10.x` / Unity `2022.x` builds show a compatibility notice.

On the new-game star map, open **Titan Worlds** and choose a preset. Birth world size defaults to 1× and goes up to 5× in half steps. In Simple, Expert or Master, expand **Seed Hunter** to combine size, moon, theme, rotation and star filters. The preview jumps to the match. Press `Esc` to stop a hunt. In game, press `V`, then `Ctrl+F`. Use **Focus** for details or **Nav** to toggle a waypoint. Resource searches follow Universe Exploration and can scan observed systems in the background.

Natural layouts support up to 16 primary orbits and 32 bodies per system, with up to 8 moons per parent. Master lets you design the birth and outer systems separately, including blue or red giant companions.

## Saves & compatibility

Back up each `.dsv` with its matching `.dsv.twmeta` and, for DSPModSave mods, the matching `.moddsv`. Keep your theme packs and their load order. Test an upgrade on a copy, save under a new name, quit, then reload. Use root-level slot names with DSPModSave 1.2.2. A CompressSave-decompressed copy has a different hash from its original sidecar. New `layout-4` worlds created in 1.1.1 or later with Astrophysical Rules enabled use the original terrain elevation to select oil and other deposits. Older saves keep their previous rules, including after a resave. Load worlds that use the new rule with 1.1.1 or later. Choose your birth size when creating the world.

If the log reports `TW_PLUGIN_DISABLED`, restore the supported game, plugin and theme set before opening an expanded save. Changing creation-time settings such as resource multiplier blocks overwriting the slot. Older wide-orbit saves need peaceful mode and `EnableMovingStarSystems=true`. Version 1.0.0 realigns legacy belts. Restore a pre-upgrade backup before reverting to an earlier development build. Early `gen-1` saves with rocky primaries of radius other than 200 m require the original plugin.

Compatibility testing covers CommonAPI 1.6.7, LDBTool 3.0.2, DSPModSave 1.2.2, BlueprintTweaks, LogisticsBotsTweaks 1.1.0, CheatEnabler 2.4.8 and UXAssist 1.6.4. With UXAssist, turn off peace-to-combat conversion for expanded peaceful saves and use manual or blueprint miner placement on resized rocky worlds. Other galaxy generators are incompatible. With Nebula installed, the bundled `TitanWorlds.Nebula.dll` bridge syncs host worlds and lobby previews when both sides have Titan Worlds. If the host changes the galaxy, check the refreshed preview and press Start again. Windows testing covers two local instances on one PC. Connections between separate machines remain unverified.

Titan Worlds is an independent community mod distributed under the MIT License. [Source and full documentation](https://github.com/TomSunSoya/TitanWorlds)
