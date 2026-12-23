# Titan Worlds

在《戴森球计划》中设计星系，自选 1×–5× 出生行星，在开局前刷种寻找目标。进入游戏后用星图检索行星、设置导航。Master 可配置中心双星、三星或四星，黑雾沿用新游戏难度设置。

Design your galaxy, choose a 1×–5× birth world, and hunt for a seed before landing. After landing, find planets and set waypoints from the starmap. Master supports central binaries, triples and quadruples. Dark Fog follows the new-game difficulty settings.

**1.1.6** 集成公开 `CentralSystems` API、可选的宽距多星系统接口（`WideSystems` / `ISunProvider` 与 `.dsv.twmeta` 的 `sunProvider` 校验）以及随包附带的可选 `TitanWorlds.Nebula.dll` 联机同步桥接插件（详见 [CHANGELOG](https://github.com/TomSunSoya/TitanWorlds/blob/main/CHANGELOG.md)）。未安装 Nebula 时单机行为不变（BepInEx 仅记录一次因缺少依赖而跳过加载）；安装 Nebula 后，主机与客户端须同时安装 Titan Worlds。未注册 `ISunProvider` 模组时，单星与紧凑多星世界保持不变。

**1.1.6** adds the public `CentralSystems` API, opt-in wide multi-star system support (`WideSystems` / `ISunProvider` with `.dsv.twmeta` `sunProvider` validation), and the optional `TitanWorlds.Nebula.dll` multiplayer sync bridge (see [CHANGELOG](https://github.com/TomSunSoya/TitanWorlds/blob/main/CHANGELOG.md)). Without Nebula, single-player behavior is unchanged (BepInEx logs once that the bridge is skipped for its missing dependency); with Nebula installed, both host and client must have Titan Worlds. Without a registered `ISunProvider` mod, single-star and compact multi-star worlds remain unchanged.

**1.1.5** 优化扩展世界的单原料冶炼。游戏方法或布局不匹配、启用 UXAssist 或其他模组改写冶炼及供电依赖时，该组使用原版更新。普通世界及其他配方沿用原生行为。无需重开世界，旧存档沿用原有生成契约。升级前成套备份主档、副档和适用的 DSPModSave 文件，用副本试读并另存。请勿用旧版 DSP 打开 29659 写出的存档。菜单中的兼容性面板显示检测结果和回退原因。

**1.1.5** targets single-input smelting in expanded worlds. If a method or layout differs, UXAssist is present, or another mod patches the relevant smelting or power methods, this group falls back to native updates. Existing saves keep their generation contract. Back up the main save and all companion files together, test a copy, and save to a new slot. Do not open saves written by 29659 in an older build. Check the compatibility panel for fallback reasons.

1.1.5 修复了个别轨道周期保存后精度变化、导致扩展档无法读回的问题。保存时会检查新副档，失败则尝试恢复原文件。自动保存中断后若出现 `.retained.` 文件，请保留它，并优先从同一次备份恢复全部文件。已损坏或不配对的存档不会自动修复。

1.1.5 fixes a rare rounding error that could prevent an expanded save from loading. It checks the new metadata and attempts to restore the previous files if the write fails. Keep any `.retained.` files after an interrupted autosave. Prefer restoring all files from a single matching backup. The update cannot automatically repair an already damaged or mismatched pair.

后台扫描行星时，保存扩展世界可连续写出已完成的扫描数据，减少多次等待。游戏仍会先等当前扫描结束，再逐颗校验。扫描空闲、方法不匹配或其他模组改写相关方法时，沿用原版保存流程。

While a background scan is running, expanded saves can write the completed planet data in one pass. The game still waits for the current scan and checks each planet. Idle scans, unrecognized code or conflicting patches keep native saving.

## 实机预览 / Screenshots

在浏览器中操作分栏式星系设置面板，试用行星徽标工作台。 Try the split-pane galaxy setup UI and planet badge workbench in your browser. [交互预览 / Interactive preview](https://tomsunsoya.github.io/TitanWorlds/)

**条件刷种 / Seed Hunter**

Simple · 大型世界 / Large worlds · 20 星 / systems · 出生尺寸 / birth size 5× · 天体物理规则与黑雾开启 / Astrophysical Rules and Dark Fog on.

从种子 `24681357` 开始，在全银河筛选 5× 岩质行星与 1:1 潮汐锁定，勾选「排除出生星」。第 18 个种子 `24681375` 命中，预览自动标出第 2 星系的行星 203。 Start the galaxy-wide hunt at `24681357` with rocky size ≥ 5×, **1:1 tidal** and **Exclude birth**. Seed `24681375` is the 18th candidate. The preview jumps to planet 203 in system 2.

![条件刷种与命中目标 / Seed Hunter and highlighted match](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/01-setup-birth5x-hunter.png)

**5× 出生行星 / 5× birth world**

种子 `24681357`，20 个星系，出生 5×，天体物理规则与黑雾开启。从全新的默认设置进入 Expert，选择「大型世界」，输入下列权重，再切回 Simple。地中海出生行星 103 半径为 1,000 米，太空舱与着陆平台均距地心 1,001 米。

Seed `24681357`, 20 systems, 5× birth size, Astrophysical Rules and Dark Fog on. From a fresh default setup, select **Expert → Large worlds**, enter the weights below, then return to **Simple**. On Mediterranean birth planet 103 (radius 1,000 m), the capsule sits flush with the pad at 1,001 m from the center.

| 尺寸权重 / Size weights | 1× | 1.5× | 2× | 2.5× | 3× | 3.5× | 4× | 4.5× | 5× |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 岩质 / Rocky | 38 | 30 | 20 | 12 | 7 | 4 | 2 | 1 | 1 |
| 巨行星 / Giant | 1000 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

![5× 出生行星上的太空舱与着陆点 / Space capsule and landing site on a 5× birth world](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/02-birth-5x-landing.png)

**天体检索 / Starmap Finder**

复现两张星图时，从全新的默认设置进入 Master，选择「中心三星」。设种子 `24681357`、20 个星系、出生 5×，开启天体物理规则与黑雾。出生系和外围的岩质尺寸权重均按 1× 至 5×（每档 0.5×）设为 `8, 6, 6, 6, 7, 5, 4, 3, 6`。

For both starmap shots, start with a fresh default setup and select **Master → Central triple**. Use seed `24681357`, 20 systems, 5× birth size, Astrophysical Rules and Dark Fog on. For both the starting and outer systems, set the nine rocky-size weights from 1× to 5× to `8, 6, 6, 6, 7, 5, 4, 3, 6`.

岩质、尺寸 ≥ 4× 共命中 46 颗。定位「张宿五 - 10号星」（310），星图与详情均显示 5×。 **Rocky** and **Size ≥ 4×** return 46 worlds. Select **Focus** on planet 310 to see its 5× badge on both the map and the detail panel.

![星图与行星详情的 5× 徽标 / Matching 5× badges on the starmap and planet detail panel](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/03-starmap-finder.png)

**中心三星 / Central triple**

同一 Master 星图中，仙女座γ 显示 3★，四辅四显示 2★。选中仙女座γ 可见「中心 3 星」详情卡。 In the same Master galaxy, the gold badges mark 仙女座γ as a triple and 四辅四 as a binary. Select the triple to see its three-member detail card.

![中心三星及 3★、2★ 徽标 / Central triple and gold 3★ and 2★ host badges](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/04-multistar-starmap.png)

## 安装与探索 / Install & explore

1. 在 r2modman 中安装 **TitanWorlds** 和 **xiaoye97-BepInEx 5.4.17**，点击 **Start modded**。本版测试使用 Windows DSP **0.10.35.29659**。保留 **0.10.35.29151** 的历史识别和回退，本版未在旧构建上复测。其他 `0.10.x` / Unity `2022.x` 构建会显示兼容提示。
2. 在新游戏星图打开 **Titan Worlds**。选择预设后，按 0.5× 步进设置出生行星尺寸（默认 1×）。展开「条件刷种」，组合尺寸、卫星、主题、潮汐锁定与恒星条件。命中时预览会定位到目标，按 `Esc` 可中途取消。
3. 游戏中按 `V` 打开星图，再按 `Ctrl+F` 打开左下角的「天体检索」。点击「定位」查看行星详情，点击「导航」设置或取消航点。资源筛选遵循宇宙探索等级，可在后台扫描已观测星系。

Install **TitanWorlds** and **xiaoye97-BepInEx 5.4.17** in r2modman and select **Start modded**. This release is tested on Windows DSP **0.10.35.29659**. Recognition and fallback for **0.10.35.29151** remain available without a new test run on that build. Other `0.10.x` / Unity `2022.x` builds show a compatibility notice.

On the new-game star map, open **Titan Worlds** and choose a preset. Birth world size defaults to 1× and goes up to 5× in half steps. In Simple, Expert or Master, expand **Seed Hunter** to combine size, moon, theme, rotation and star filters. The preview jumps to the match. Press `Esc` to stop a hunt. In game, press `V`, then `Ctrl+F`. Use **Focus** for details or **Nav** to toggle a waypoint. Resource searches follow Universe Exploration and can scan observed systems in the background.

自然布局每系最多 16 条主轨道、32 个天体，每颗母星最多 8 颗卫星。Master 可分别设计出生系和外围星系，伴星可选蓝巨星或红巨星。Natural layouts support up to 16 primary orbits and 32 bodies per system, with up to 8 moons per parent. Master lets you design the birth and outer systems separately, including blue or red giant companions.

## 存档与兼容 / Saves & compatibility

- 升级前请成对备份同次保存的 `.dsv` 和 `.dsv.twmeta`。使用依赖 DSPModSave 的模组时，也须保存同次写入的 `.moddsv`。保留原主题包与加载顺序，先用存档副本试读。DSPModSave 1.2.2 建议用根目录存档名。CompressSave 解压所得的副本与原副档哈希不匹配。
- 从 1.1.1 起，新建且开启天体物理规则的 `layout-4` 世界会按地形压缩前的高度筛选原油等矿点。旧档沿用原有矿点规则，另存后也不会补矿。新规则写入 `.dsv.twmeta`，请使用 1.1.1 或更新版本读档。出生尺寸仅在开局时设置。
- 若日志出现 `TW_PLUGIN_DISABLED`，请先恢复受支持的游戏、插件和主题包，再打开扩展档。修改资源倍率等开局参数会阻止覆盖存档。1.0.0 会对齐旧传送带，回退早期开发版须恢复升级前备份。载入旧宽距多星档需要和平模式和 `EnableMovingStarSystems=true`。早期 `gen-1` 岩质主行星半径非 200 米的存档需要原版本插件。
- 已适配 CommonAPI 1.6.7、LDBTool 3.0.2、DSPModSave 1.2.2、BlueprintTweaks、LogisticsBotsTweaks 1.1.0、CheatEnabler 2.4.8 和 UXAssist 1.6.4。用 UXAssist 读扩展和平档时，请关闭「和平存档转战斗」。放大岩星上放矿机请用手动或蓝图。其他星系生成器不兼容。安装 Nebula 后，随包附带的 `TitanWorlds.Nebula.dll` 会同步主机世界与大厅预览（主机和客户端须同时安装 Titan Worlds；未在 Windows 原生联机中验收）。

Back up each `.dsv` with its matching `.dsv.twmeta` and, for DSPModSave mods, the matching `.moddsv`. Keep your theme packs and their load order. Test an upgrade on a copy, save under a new name, quit, then reload. Use root-level slot names with DSPModSave 1.2.2. A CompressSave-decompressed copy has a different hash from its original sidecar. New `layout-4` worlds created in 1.1.1 or later with Astrophysical Rules enabled use the original terrain elevation to select oil and other deposits. Older saves keep their previous rules, including after a resave. Load worlds that use the new rule with 1.1.1 or later.

If the log reports `TW_PLUGIN_DISABLED`, restore the supported game, plugin and theme set before opening an expanded save. Changing creation-time settings such as resource multiplier blocks overwriting the slot. Older wide-orbit saves need peaceful mode and `EnableMovingStarSystems=true`.

Compatibility testing covers the mod versions listed above. With UXAssist, turn off peace-to-combat conversion for expanded peaceful saves and use manual or blueprint miner placement on resized rocky worlds. Other galaxy generators are incompatible. With Nebula installed, the bundled `TitanWorlds.Nebula.dll` bridge syncs host worlds and lobby previews (both host and client must have Titan Worlds; native Windows multiplayer acceptance is pending).

以 MIT 许可开源。本模组由社区独立开发。 / Titan Worlds is an independent community mod distributed under the MIT License. [源码与完整说明 / Source and full documentation](https://github.com/TomSunSoya/TitanWorlds)
