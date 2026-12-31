# Titan Worlds

**English** · [简体中文](README.zh-CN.md)

**1.3.1 performance candidate · Galaxy Reforged** · [Guide](docs/architecture/galaxy-upgrade.md) · [Performance study](docs/architecture/1.3.1-performance.md)

This update targets terrain height conversion, ore cluster placement and save migration checks. It uses the existing BepInEx installation and save formats. No additional native library is required.

- **Find a destination.** Open the starmap with `V`, press `Ctrl+F` and choose **Insights**. Compare known resources, estimated land area and Dyson luminosity, then focus a planet or set a waypoint.
- **Bring a vanilla save.** On DSP 29659, select a clean single-player manual save in **Load Game → Upgrade a copy**. Both peaceful and Dark Fog worlds work. After analysis choose **Convert as-is**, or customize eligible systems. Keep the original `.dsv`. Only the new copy requires Titan Worlds and its matching `.twmeta`.
- **Plan a change.** In Load Game choose **Upgrade a copy** on a supported manual save. Try six local presets, customize a batch or paste a shared layout. Save and compare drafts before committing.
- **Keep both worlds.** After restarting DSP, resume verification in **Galaxy upgrade** at the main menu. Only the final confirmation adds a playable slot.

**Use disposable test saves only. Release acceptance is pending.** Existing expanded Simple, Expert and Master single-player saves are also supported subject to layout and progress checks. Older plugins cannot read upgraded copies.

[Product tasks](docs/architecture/galaxy-upgrade-requirements.md) · [Initial architecture review](docs/architecture/galaxy-upgrade-review.md)

Design a galaxy in Dyson Sphere Program. Choose a 1×–5× birth world, search seeds before landing and press `Ctrl+F` to find planets in game.

## 1.2.0 · Design a star system before you land

Try a binary sunrise or build a family of moons around a giant. Open **New game → Titan Worlds → Master → Open galaxy designer**. In Simple or Expert, click **Designer** to open your current draft directly in Master. Your saved profile stays unchanged.

### Start with a template

Select **Templates** and preview **Twin Suns** for a G and K binary, or **Giant’s Cradle** to start on **#103**, the innermost of five moons orbiting a 3× giant. Both templates use 20 systems. **Cancel** returns to your draft. **Replace entire draft** changes the seed and rules, discards system edits and clears undo history. Save your draft first if you want to keep it.

![Twin Suns preview with both stars and the birth moon highlighted](docs/images/v1.2.0/template-en.png)

### Manage planet orbits

Select a star and open **Planet orbits** in the inspector, or click **+ Orbit** above the body tree. **+ Add orbit** adds a rocky planet to the outermost orbit. Select a row to manage the planet and its moons. Removable planets and moons can also be removed directly from the inspector without capturing first. **Remove** lists any moons that will be removed with the planet. You can undo the entire change in one step. The generator calculates the spacing. Each system supports up to 16 primary orbits and 32 bodies in total.

### Give a planet a moon with titanium

1. In **Galaxy**, select a system on the map or find it by number. The gold ring marks home. A diamond marks an edited system.
2. In **System**, choose a planet in the tree. Click **+ Moon** under **Moons**. The parent stays selected so you can add up to eight moons in a row. Click a moon in the list to edit it, then use **← Parent** to return. Adding or removing a body captures the inherited layout for this system.
3. Open **Edit vein types** on the moon and cycle titanium to include (`+`). Each ore type, including crude oil, can be left at its default, required or excluded (`×`). The game determines the deposit locations.
4. Check the orbit and parent in **Moons** or **AU scale**. **Changes** compares adjacent successful previews. Undo a change or reset a system if needed. Wait for the current preview before starting.

![A four-star system with planet III selected in the tree, diagram and inspector](docs/images/v1.2.0/workspace-en.png)

### Copy a design inside the same galaxy

Choose an outer system and open **Copy inherited layout** or **Copy system design** in its inspector. Compare **Before** and **After** and confirm the destination number. The destination keeps its own seed. A copied layout can have different terrain, automatic themes or deposits. One **Undo** reverses the copy.

Home, wide layouts and destinations with existing edits are excluded. [See exactly what gets copied](docs/architecture/galaxy-designer-templates.md).

You can choose one to four stars per system, including the birth primary. Rocky planets and moons support tidal locking and orbital resonance. The birth world retains its starter iron and copper even if you exclude extra deposits. Waterworld is unavailable there. Once in game, the starmap can follow an individual star in a multi-star system.

**Before upgrading**, back up the matching `.dsv`, `.dsv.twmeta` and any `.moddsv` together. The designer is for new Master games with the current natural layout. Existing saves keep their generation rules. Older plugins cannot load worlds created with designer edits. The plugin checks the DSP 0.10.x build before enabling custom designs. Multiple stars and a custom starting primary also require verified central star physics.

1.2.0 also adds `TitanWorlds.Api.StarCapacity` so a separate capacity mod can raise the star limit. Without one, the limits remain 80 systems and 255 native stars, including any extra suns, and Vanilla-equivalent starts always stay capped at 80 systems. Keep the required capacity and sun provider mods installed when loading a larger save. The Nebula bridge now uses sync protocol v5; update both host and clients to **1.2.0** together.

[Designer details](docs/architecture/system-designer.md) · [Preview benchmarks](docs/release/1.2.0-preview-performance.md) · [Save tests](docs/release/1.2.0-recheck.md) · [Earlier build tests](docs/release/1.2.0-acceptance.md)

## Other features and compatibility

**1.1.7** fixes blueprint foundation placement on uneven terrain and preview errors near Dark Fog bases and ruins when using HarmonyX 2.6–2.11. The standard Thunderstore BepInEx 5.4.17 package is unaffected. Existing saves keep their format.

**1.1.6** added the public `CentralSystems` API, opt-in wide multi-star systems (`WideSystems` / `ISunProvider`), and the optional `TitanWorlds.Nebula.dll` multiplayer sync bridge, building on 1.1.5's smelting, save-lock, orbital-period precision and **Compatibility** panel improvements.

Version 1.1.5 preserves precise orbital periods and checks that the new metadata can be read before committing the save. Already damaged files require a matching backup. Keep any `.retained.` files after interrupted autosaves.

[Contributing](CONTRIBUTING.md) · [Changelog](CHANGELOG.md)

Thanks to [sp00ktober](https://github.com/sp00ktober) for the English documentation ([#8](https://github.com/TomSunSoya/TitanWorlds/pull/8)) and contributing the multi-star API, wide systems, Nebula sync bridge, rounding regression test, star capacity API, HarmonyX control-flow fix, and designer capacity integration ([#9](https://github.com/TomSunSoya/TitanWorlds/pull/9), [#10](https://github.com/TomSunSoya/TitanWorlds/pull/10), [#11](https://github.com/TomSunSoya/TitanWorlds/pull/11), [#13](https://github.com/TomSunSoya/TitanWorlds/pull/13), [#17](https://github.com/TomSunSoya/TitanWorlds/pull/17), [#22](https://github.com/TomSunSoya/TitanWorlds/pull/22), [#27](https://github.com/TomSunSoya/TitanWorlds/pull/27)).

## Screenshots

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

---

## Features

- **Graphical galaxy designer (Simple / Expert / Master / Profiles)**
  - **Simple**: one-click presets (Vanilla-like, More planets, Large worlds and others) and random seed control.
  - **Expert**: customize planets per system, giants, moon capacity and affinity, and the 1x-5x size distributions and weights of rocky planets and giants.
  - **Master**: configure the birth system and the outer systems separately; supports **1-4 central stars** (binary, `2+1` triple and `2+2` quadruple hierarchies), main-sequence stars, blue giants, red giants, white dwarfs, neutron stars, black hole companions, and photovoltaic power computed from each member's instantaneous direction and flux.
  - **Profiles**: browse saved profiles; the current edits are replaced only after you confirm loading.
- **1x-5x body size expansion**
  - Rocky planets and moons are sampled in 0.5x steps (radius 200-1,000 m). The birth planet defaults to 1x, and the new natural layout can set it to 1x-5x. Giants support 1x-5x (radius 800-4,000 m).
  - Adapted in step: the build grid of enlarged rocky planets (up to 500 segments), terrain flattening, area vein clusters, exposed-ore height of whole-planet foundations, belt build plane and Gizmo preview, dispenser energy storage and charge limits, in-planet logistics drone docking rendering, miner range, EM rail ejector obstruction, and ground and space Dark Fog combat logic.
  - Lifts the latitude limit of orbital collectors on gas and ice giants (the vanilla equatorial restriction can be restored with `[Gameplay] AllowCollectorsOffEquator=false`).
- **Astrophysical rules and natural layout**
  - Each system supports up to 16 primary orbits and 32 bodies, with up to 8 moons per parent; theme weights, wind power, geothermal power and rare veins are allocated according to the evolutionary stage of the host star.
- **Optional Dark Fog and experimental mode**
  - All current modes keep the vanilla Dark Fog difficulty settings, and Dark Fog can be enabled or set to peaceful mode.
  - **Rogue start (virtual anchor experiment)**: hides the light source of the birth star and keeps the native starmap navigation and vein rules.
- **Independent and safe save contract**
  - Writes a paired `.dsv.twmeta` contract file for custom worlds, with transactional saving and autosave rotation protection (including rollback support for the `.moddsv` of `DSPModSave`).
  - Saves and profiles from 1.0.0–1.0.1 retain their original `layout-1` through `layout-3` rules.

**Finding a world**

- Expand **Seed Hunter** in Simple, Expert or Master. Filter by rocky size, moon count, theme, tidal locking or star traits. Set a search limit and press `Esc` to cancel. Expanded or Master galaxies with Astrophysical Rules enabled also support **Rare reserve**.
- Open the starmap with `V` and press `Ctrl+F`. Use **Focus** to inspect a planet or **Nav** to toggle its waypoint. Resource searches respect Universe Exploration and can request a background scan of observed systems. Filter by name, size or resources in **Starmap Finder**.

---

## Installation & Compatibility

Install **TitanWorlds** and **xiaoye97-BepInEx 5.4.17** in r2modman, select **Start modded**, then open **Titan Worlds** on the new-game star map. Other DSP `0.10.x` builds using Unity `2022.x` show a compatibility notice.

**Installing a local ZIP?** Use **Settings → Profile → Import local mod** in r2modman. Check **Installed** for both TitanWorlds and **BepInEx 5.4.17** by **xiaoye97**. If the loader is missing, install it from **Online** before starting DSP. Local imports can show the author as Unknown in r2modman 3.2.21. Keep only one copy of Titan Worlds enabled when upgrading.

### Version Support Policy

The [1.1.5 test report](docs/release/1.1.5-acceptance.md) covers installation, saves and compatibility checks. Environmental damage settings, moving-star damage and generation rules for existing worlds are unchanged.

- **Plugin tested** on Windows DSP **0.10.35.29659** (Steam build **27202173**). Recognition and fallback for 29151 remain in place. See the [earlier results](docs/release/1.1.3-acceptance.md) for that build.
- **Compatibility checks** compare methods and field layouts on DSP `0.10.*` with Unity `2022.*`. Each optimization can fall back independently. If the plugin cannot verify central multi-star physics, it blocks creation or loading of worlds that depend on it. Back up your saves before upgrading.

- **Major updates**: when DSP moves to a different major version (such as `0.11.*` / `1.0.*`), the Unity major version changes, or a key Harmony patch fails to install, the plugin disables itself safely to protect saves.

---

## Saves & Mod Compatibility

- New `layout-4` worlds created in 1.1.1 or later with Astrophysical Rules enabled use the original terrain elevation to select oil and other deposits. Older saves keep their previous rules, including after a resave. Load worlds that use the new rule with 1.1.1 or later.
- When backing up an expanded save, back up the `.dsv` together with the `.dsv.twmeta` of the same name (and also the `.moddsv` if you use mods that depend on `DSPModSave`).
- With `DSPModSave 1.2.2`, use root-level slot names, to avoid subdirectory slot names failing to read back other mods' data because of that version's path behavior.
- **Single-player compatibility**:
  - Compatible with the BepInEx Preloader (verified in game with `CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2`).
  - Patched for and regression-tested in game and at bytecode level against `BlueprintTweaks`, `LogisticsBotsTweaks 1.1.0`, `CheatEnabler 2.4.8` and `UXAssist 1.6.4` (including cleanup of logistics tip objects on exit).
  - When loading an existing expanded peaceful save with `UXAssist`, turn off "peaceful save to combat". On enlarged rocky planets or small moons, place miners with the vanilla manual placement or blueprints, and do not use the quick vein-laying estimate of `UXAssist`.
- **Not supported / incompatible**:
  - With `Nebula` installed, a Titan Worlds client cannot join a host without Titan Worlds (Nebula refuses a client with a mod the host lacks). Without `Nebula` nothing changes; BepInEx logs once that Titan Worlds Nebula is skipped for its missing dependency. If the host changes the galaxy, wait for the host to finish starting, check the refreshed preview and press Start again. Windows testing covers a host and client on the same PC. Connections between separate machines remain unverified.
  - Incompatible with other galaxy-generating mods (such as Galactic Scale 2, MultiStarSystems and WanderingPlanetIII).

---

## Included Blueprints

[assets/blueprints/5x-equatorial/](assets/blueprints/5x-equatorial/README.md) contains 3 vanilla-usable large factory blueprints for the 500-segment equatorial grid of 5x rocky bodies (iron gear dual line / 384-smelter copper ingot / 1152-assembler iron gear array).

---

## Building & Testing from Source

The latest commit must pass `Portable validation` and pass the [`Codex review` check](CONTRIBUTING.md) before merging into `main`. Comment `@codex review` on the PR to request another review. Maintainers can enter the PR number in **Sync Codex review** in Actions to refresh an existing result.

The third check, `Maintainer approval`, requires TomSunSoya to approve the latest commit of every external PR. Only PRs opened by TomSunSoya are exempt from manual approval. Run **Sync maintainer approval** in Actions to refresh a stale status.

Public CI compiles the game-independent model, runs regression tests such as the hierarchical star system, and checks the mod version, icon and packaging notes. The full plugin build and in-game acceptance are done locally. An official release needs separate authorization: verify the public GitHub Release attachment first, then upload the same ZIP with the Thunderstore CLI. See the [release and re-verification guide](docs/release/thunderstore-cli.md) for details.

Requirements: the .NET SDK (supporting `netstandard2.1` plugin compilation and the `net10.0` validation test runner), a local DSP game directory, and the `BepInEx/core` directory of `xiaoye97-BepInEx 5.4.17`.

```powershell
# 1. Build the plugin and write the Thunderstore package to dist/TitanWorlds.zip
./scripts/Package-TitanWorlds.ps1 -GameCopy "<path-to-dsp-copy>" -BepInExCore "<path-to-bepinex-5.4.17-core>" -NebulaApi "<path-to-NebulaAPI.dll>"

# 2. Build and run offline regression tests
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release -p:GameCopy="<path-to-dsp-copy>" -p:BepInExCore="<path-to-bepinex-5.4.17-core>"
dotnet tests/Validation/bin/Release/net10.0/TitanWorlds.ValidationTests.dll
```

`build/TitanWorlds.Build.csproj` builds only the core plugin by default and needs no NebulaAPI.dll. To also build the Nebula bridge plugin, add `-p:BuildNebulaHook=true` (optionally with `-p:NebulaApi=<path to NebulaAPI.dll>`); `Package-TitanWorlds.ps1` turns it on.

---

## License & Disclaimer

- This project is open source under the [MIT License](LICENSE).
- Titan Worlds is an independent third-party open-source mod with no affiliation or official partnership with Dyson Sphere Program or Youthcat Studio. Neither this repository nor the release package contains any native game assemblies or proprietary assets.
