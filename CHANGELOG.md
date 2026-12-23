# Changelog

## 1.1.6 (2026-12-23)

### 中文

- 感谢 [sp00ktober](https://github.com/sp00ktober) 贡献 [#9](https://github.com/TomSunSoya/TitanWorlds/pull/9)、[#10](https://github.com/TomSunSoya/TitanWorlds/pull/10)、[#11](https://github.com/TomSunSoya/TitanWorlds/pull/11) 和 [#13](https://github.com/TomSunSoya/TitanWorlds/pull/13) 中的回归用例（#13 的浮点往返修复已由 1.1.5 的 `ToStorageJson` 方案覆盖）。
- 新增公开 API `TitanWorlds.Api.CentralSystems`（[#9](https://github.com/TomSunSoya/TitanWorlds/pull/9)）：允许 MultiSun 等附属模组将中心多星成员转换为真实恒星，并按星系接管/释放成员表现、星图标记、系统卡片、检索条目及共享戴森球。
- 新增可选的宽距多星系统（[#10](https://github.com/TomSunSoya/TitanWorlds/pull/10)，`TitanWorlds.Api.WideSystems` / `ISunProvider`）：仅在有提供方模组注册时开放选项。`.dsv.twmeta` 会在契约哈希之外记录 `sunProvider` 映射，并在开局、读档、保存（含 1.1.5 并行 `PreparedContract` 事务）及联机加入时核验提供方、修订号、星槽与成员记录。未注册提供方时，单星与紧凑多星世界保持不变。
- 新增可选的 Nebula 联机同步桥接插件 `BepInEx/plugins/TitanWorlds.Nebula.dll`（[#11](https://github.com/TomSunSoya/TitanWorlds/pull/11)）：在主机运行世界或大厅预览时同步冻结契约与大厅设置，并使用 `ToStorageJson` 保留 Mono 双精度位型，接入 1.1.5 的兼容性门禁与 `sunProvider` 校验。修复 Windows PowerShell 下 `Build-TitanWorlds.ps1` 传递 `-NebulaApi` 时的参数拆分问题。未安装 Nebula 时单机行为不变（BepInEx 仅记录一次因缺少依赖而跳过加载）；安装 Nebula 后，主机与客户端须同时安装 Titan Worlds。
- **验证范围说明**：本版已在 Windows DSP `0.10.35.29659`（BepInEx 5.4.17.0、`NebulaAPI.dll` 2.1.0）上完成打包及离线回归测试。贡献者的实机探针（`ApiProbe`、`WideProbe`、`NebulaProbe`）在 macOS Wine 的 DSP 29659 上运行；Windows 原生实机验收待发布前由维护者确认。升级前请成套备份 `.dsv`、`.dsv.twmeta` 和适用的 `.moddsv`。

### English

- Thanks to [sp00ktober](https://github.com/sp00ktober) for [#9](https://github.com/TomSunSoya/TitanWorlds/pull/9), [#10](https://github.com/TomSunSoya/TitanWorlds/pull/10), [#11](https://github.com/TomSunSoya/TitanWorlds/pull/11), and the regression case from [#13](https://github.com/TomSunSoya/TitanWorlds/pull/13) (the rounding fix itself was superseded by `ToStorageJson` in 1.1.5).
- Added the public `TitanWorlds.Api.CentralSystems` API ([#9](https://github.com/TomSunSoya/TitanWorlds/pull/9)) so companion mods such as MultiSun can turn central multi-star members into real galaxy stars and take over or release their member presentation, starmap markers, system card, finder row and shared Dyson sphere.
- Added opt-in wide multi-star systems ([#10](https://github.com/TomSunSoya/TitanWorlds/pull/10), `TitanWorlds.Api.WideSystems` / `ISunProvider`). The option is shown only when a provider mod registers. The `.dsv.twmeta` sidecar records a `sunProvider` block outside the contract hashes and checks provider identity, revision, star slots and member records across new games, loads, saves (including 1.1.5's parallel `PreparedContract` transaction) and joins. Without a registered provider, single-star and compact multi-star worlds are unchanged.
- Shipped the optional Nebula multiplayer bridge as `BepInEx/plugins/TitanWorlds.Nebula.dll` alongside `TitanWorlds.dll` ([#11](https://github.com/TomSunSoya/TitanWorlds/pull/11)). It syncs frozen contracts (using `ToStorageJson` for exact Mono double round-trips) and lobby previews, and enforces 1.1.5 compatibility checks and `sunProvider` validation. Fixed a Windows PowerShell splatting bug when passing `-NebulaApi` to `Build-TitanWorlds.ps1`. Without Nebula, single-player behavior is unchanged (BepInEx logs once that the bridge is skipped for its missing dependency). With Nebula installed, both host and client must have Titan Worlds.
- **Verification scope**: packaging and offline regression suites passed on Windows DSP `0.10.35.29659` (BepInEx 5.4.17.0, `NebulaAPI.dll` 2.1.0). The contributor's in-game probes (`ApiProbe`, `WideProbe`, `NebulaProbe`) ran on DSP 29659 under Wine on macOS; native Windows in-game acceptance is pending maintainer verification before release. Back up matching `.dsv`, `.dsv.twmeta` and any `.moddsv` files before upgrading.

## 1.1.5 (2026-12-23)

### 中文

- 修复少数轨道周期在保存时发生舍入、导致扩展存档无法读回的问题。保存时校验副档，写入失败时尝试恢复原文件。自动存档轮换中断后请保留 `.retained.` 文件。已损坏的存档需要从同一次备份成套恢复。
- 保存扩展世界时减少重复等待行星扫描，并行处理大档的主档摘要和副档校验。保留完整的 SHA-256 配对检查。
- 优化扩展世界的单原料冶炼，保留原有生产周期、物料、电力和统计时序。若检测到 UXAssist 或冶炼、供电补丁冲突，该组回退到原版逻辑。
- 新增「兼容性」面板，可在主菜单、暂停菜单和新游戏设置中查看优化状态、回退原因并复制诊断摘要。
- 本次在 Windows DSP 0.10.35.29659 上验证。现有世界沿用原生成规则，无需重开。升级前请成套备份 `.dsv`、`.dsv.twmeta` 和适用的 `.moddsv`，用副本试读并另存。不要用旧版 DSP 回写 29659 的存档。

### English

- Fixed a rounding issue with some orbital periods that could prevent expanded saves from loading. Titan Worlds now checks the sidecar and attempts to restore the original files if a write fails. Keep any `.retained.` files after an interrupted autosave rotation. Already damaged saves require a matching backup.
- Expanded saves wait less often for planet scans. Large saves can hash the main file while validating the sidecar. Full SHA-256 pairing checks remain in place.
- Optimized single-input smelting in expanded worlds while preserving production cycles, material use, power and statistics timing. UXAssist or conflicting smelting or power patches cause this feature to fall back to the base game.
- Added a Compatibility panel to the main menu, pause menu and galaxy setup. Check feature status, see fallback reasons and copy a diagnostic summary.
- Tested on Windows DSP 0.10.35.29659. Existing worlds keep their generation rules. Back up the matching `.dsv`, `.dsv.twmeta` and any `.moddsv` before upgrading. Load a copy and save to a new slot. Avoid writing a 29659 save with an older DSP build.

## 1.1.4 (2026-12-21)

### 中文

- 感谢 [sp00ktober](https://github.com/sp00ktober) 在 [#8](https://github.com/TomSunSoya/TitanWorlds/pull/8) 中为安装说明、5× 赤道蓝图指南、界面设计文档、开发规范和历次验收记录补充英文，保留原有中文。
- 本次更新仅涉及文档和版本标识。游戏功能、星系生成规则、存档格式和支持的 DSP 版本与 1.1.3 相同。现有世界可继续使用。

### English

- Thanks to [sp00ktober](https://github.com/sp00ktober) for adding English alongside the original Chinese in the installation notes, 5× equatorial blueprint guide, UI design, contributor instructions and release test reports in [#8](https://github.com/TomSunSoya/TitanWorlds/pull/8).
- This release updates documentation and version identifiers only. Gameplay, galaxy generation, save formats and supported DSP builds are unchanged from 1.1.3. You can continue playing existing worlds.

## 1.1.3 (2026-12-13)

### 中文

- 适配 DSP 0.10.35.29659，恢复大档加载、跨星系建模、首次落地、单原料冶炼和小地图优化。保留对 0.10.35.29151 的支持。
- 开启环境伤害时，中心多星按各成员的实际位置、星体类型、光谱和半径判定伤害。飞行阻尼、下沉、致密星边界和残骸吸引跟随移动成员。空的系统重心不再被当作恒星。
- 新游戏的两个环境选项独立保留，变更后会刷新预览。蓝图开启保留植被时，受地形影响的邻格植被会跟随新高度。
- 升级前请备份主档和副档。29659 使用新版游戏存档格式，请保留旧版备份以便回退。

### English

- Support DSP 0.10.35.29659 alongside 0.10.35.29151. Restore loading, system modeling, first-landing, smelting and minimap optimizations on the newer build.
- Environmental damage in central multiple-star systems follows each moving star's position, type, spectrum and radius. Flight drag, sinking, compact-star boundaries and wreckage attraction use the member's frame. Empty space at the barycenter does not inflict stellar damage.
- Preserve both native environment options and invalidate stale previews. When blueprints retain vegetation, plants on affected adjacent terrain follow the changed height.
- Back up each save and its sidecar before upgrading. Keep the older pair for rollback because 29659 writes a newer game save format.

## 1.1.2 (2026-12-13)

### 中文

- 权重图不再跟随最大权重自动缩放。调整一档时其余柱高保持不变。用「− / +」单独切换每组满格刻度，橙色柱表示数值超过当前刻度。
- Windows 上的大型存档优先使用系统 SHA-256，仍完整校验主档与副档。系统接口不可用时回退到原有实现。
- DSP 0.10.35.29151 的扩展世界在读档等待期间减少重复的工厂和小地图绘制。低帧率跨星系时，在时间预算内推进更多地表网格建模步骤。
- 缩短首次抵达全铺地基大型工厂的停顿。只有整球地形已达目标高度、没有植被且矿点均已埋藏时，才省去重复压平。
- 加快单原料冶炼的运行中更新与增产目标检查。大型小地图的数据未变化时，保留绘制并复用已上传的数据。这些优化仅在已核验的 DSP 29151 上启用。
- 检测到 UXAssist 时保留其冶炼更新逻辑，支持进档后调整建筑缓存。

### English

- Editing a weight now leaves the other bars at their existing heights. Use − / + to change each chart's scale. Orange bars retain values above the displayed scale.
- Large saves on Windows use the system SHA-256 provider when available. Full save and sidecar verification remains in place, with a managed fallback.
- On DSP 0.10.35.29151, expanded worlds avoid redundant factory and minimap drawing during loading. When entering a system at low frame rates, spare time within a small per-frame budget advances additional surface mesh steps.
- Reduce first-landing stalls on fully paved factory planets when terrain is already level, vegetation is absent and all veins are buried.
- On the verified 29151 build, speed up single-input smelting and the proliferator goal check. Large minimaps keep drawing without uploading identical data every frame.
- With UXAssist installed, smelters keep using its update path so in-game buffer settings still take effect.

## 1.1.1 (2026-12-12)

### 中文

- 宇宙探索 3 级时，天体检索按每颗行星与玩家的距离判断 6 光年资源观测范围，与原版行星详情一致。
- 天体检索打开时，重命名行星或恒星会在下一帧更新结果，并保留当前搜索词和筛选条件。
- 光度排序采用恒星详情显示的数值，中心多星系统计入所有成员的光度。
- 设置界面的圆形标记、按钮斜角，以及行星详情和星图中的徽标采用 4 倍采样抗锯齿，高分辨率下的轮廓更平滑。
- 天体数量和尺寸权重可直接上下拖动条形图调整，也可在条形图下方输入精确数值。
- 修复 4.5× 和 5× 行星的小地图和星图球体上出现的白色圆斑。首次生成、着陆和铺设地基时，高度图相机的裁剪范围均覆盖山峰及抬高的地基。
- 放大行星上，Shift 拖动地基线会避开黑雾基地，并正确填平基地坑。10×10 笔刷擦过保护圈边缘时也会逐格检查。小笔刷和蓝图地基压平覆盖格子，蓝图不会因压平周边地形而误埋相邻格子的矿。
- 1.1.1 新建且开启天体物理规则的 `layout-4` 世界会按地形压缩前的高度筛选原油等矿点。旧档沿用原有矿点规则，另存后也不会补矿。新规则写入 `.dsv.twmeta`，请使用 1.1.1 或更新版本读档。
- 在 `layout-4` 世界，星际物流船避让移动的大型行星，绕过地平线前往背面停靠点。从近月离港时会先离开卫星，再逐渐跟随母星自转。

### English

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

### 中文

- **自选出生行星尺寸。** 新自然布局（`layout-4` / 配置 v13）支持 1×–5×，默认 1×。选 4.5× 或 5× 时，出生母巨星会自动取至少 1.5× 的允许档位。若巨星锁定为 1×，则沿用该设定。太空舱与着陆平台对齐，起始铁铜矿按半径调整角距离，保持在步行可及范围内，新增矿簇避开出生点。修正了序章黑雾镜头的地平线遮挡、海岸植被分布，以及黑雾中继站协同着陆的地表投影。`layout-1` 至 `layout-3` 的存档与配置均按原规则重放，涵盖 1.0.0–1.0.1。
- **开局前条件刷种。** Simple、Expert 和 Master 使用 `FastProbe` 分帧扫描。可组合岩质尺寸、卫星数量、主题、自转与潮汐锁定、恒星或伴星类型，以及可用的保底稀矿条件。界面实时显示进度，按 `Esc` 取消。命中后，完整星系预览自动跳转到目标。
- **游戏内天体检索。** 在星图中按 `Ctrl+F` 打开左下角抽屉。「定位」打开行星详情，「导航」切换目标航点。资源查询遵循宇宙探索等级（`universeObserveLevel`），可触发已观测星系的后台扫描，全程无需加载工厂。抽屉独立处理悬停、滚动、拖动与快捷键。与 UXAssist 1.6.4 同时展开时，两个面板在 1280×800、1920×1080 和 3840×2160 均无重叠。
- **星图徽标。** 行星名称旁显示 1×–5× 尺寸，中心多星系统旁显示金色 2★–4★ 数量标识。徽标是独立子元素，随星图标签回收和复用，保留玩家重命名、UXAssist 1.6.4 添加的文字及虚拟锚点名称。

### English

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
