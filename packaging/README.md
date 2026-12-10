# Titan Worlds

在《戴森球计划》的新游戏星图中设计星系。1.0.1 的分栏面板可从 Simple 的种子亮点一键定位天体，在 Expert 调整九档尺寸权重，在 Master 切换恒星与全星系轨道视图，也可浏览配置并保留当前编辑。Master 可分别设计出生系和外围星系，并选择蓝巨星或红巨星伴星。黑雾沿用新游戏难度设置。

自然布局每系最多 16 条主轨道、32 个天体，每颗母星最多 8 颗卫星。新布局保留所有岩质尺寸抽样，将每个岩质行星家族的最大尺寸分给母星，出生卫星固定为 1×。旧存档和配置沿用原规则。游戏内的行星详情显示 1×–5× 尺寸徽标，悬停可查看实际半径。

## 安装与开局

1. 使用 Windows 版 DSP（完整验证基线 **0.10.35.29151** / Steam build **25955035**），支持同一 `0.10.*`（Unity `2022.*`）大版本系列更新；未完整验证的小版本更新会弹出一次兼容性提示并继续运行（风险由玩家自担）。
2. 在 r2modman 中选择 Dyson Sphere Program，安装 **TitanWorlds** 与依赖 **xiaoye97-BepInEx 5.4.17**，点击 **Start modded** 启动。
3. 在新游戏星图中打开 **Titan Worlds**，选择预设并查看逐系预览，再按原版流程开始游戏。保留原版布局即可生成普通世界。

## 存档与升级

退出游戏后，请将存档目录中的 `.dsv` 与同名 `.dsv.twmeta` 成对备份（包含需要保留的自动存档）。若同时安装了依赖 `DSPModSave` 的 Mod，还须把同一次保存对应的 `.moddsv` 一起备份与恢复。使用 `CompressSave` 解压扩展存档后得到的新 `.dsv` 哈希与原 `.twmeta` 不符，无法直接载入。升级时在同一配置中更新插件，确保只有一份 `TitanWorlds.dll`；建议先加载存档副本并另存，再重启游戏读回。恢复备份时请同时恢复来自同一次保存的全部配对文件。

DSPModSave 1.2.2 把子目录槽 `group/slot` 的伴随文件写为根目录中的 `group slot.moddsv`，读档时却查找 `group/slot.moddsv`。需要自动读回其他 Mod 数据时，请使用根目录槽名。

`1.0.0`（含原 `0.11.1` 修复）会在载入旧存档时将放大岩质天体的旧传送带对齐到铺设地基后的建造面，保存后写入新版副档；如需回退到更早的开发版，请恢复升级前备份的主副档。

扩展档依赖插件和匹配的副档。如果 DSP 跨大版本更新、补丁安装失败导致日志出现 `TW_PLUGIN_DISABLED`、插件被卸载、增删主题包改变了主题 ID 或顺序，或副档遗失，现有扩展档会拒绝载入；请退出并恢复受支持的游戏版本、主题包组合、插件和存档对。同一 `0.10.*` 大版本系列内的小版本更新可直接载入（仍建议先备份）。游玩中途修改资源倍率等创建参数时，会拒绝覆盖扩展存档以保护最后一份可载入的存档。早期 `gen-1` 中岩质主行星半径非 200 的存档需要其原版本。

## 兼容范围与实验功能

- LogisticsBotsTweaks 1.1.0 的充电功率倍率对本地窗口、全局控制面板、设置粘贴和蓝图完工均生效。例如倍率为 2 时，5× 岩星同星复制可保留 90 MW，复制到 1× 岩星时夹紧至 18 MW。
- 使用 UXAssist 载入已有的扩展和平档时，请关闭「和平存档转战斗」。UXAssist 1.6.4 的快速铺矿按原版半径预测覆盖，在放大岩星或小卫星上可能漏选位置或多算矿点；Titan Worlds 的手建与蓝图使用目标星球实际半径。
- 在 Master 面板选择出生系星数即可开局，读档会自动恢复中心多星。旧宽距移动世界需要 `EnableMovingStarSystems=true` 和和平模式。
- Simple 的流浪开局使用隐藏的静止恒星锚点。锚点没有宿主光伏与戴森发电。
- 当前支持范围为单机模式。其他星系生成器和 Nebula 联机组合尚未经兼容性验收。Titan Worlds 本身不依赖 `CommonAPI`、`LDBTool` 或 `DSPModSave`，但兼容由 BepInEx Preloader（如 `CommonAPI`）内存改写 `Assembly-CSharp` 的环境，`CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2` 已完成启动、投帆、保存与冷载验证。已适配 `BlueprintTweaks`、`LogisticsBotsTweaks` 与 `CheatEnabler 2.4.8`（含 `UXAssist 1.6.4` 常驻补丁、退出物流提示清理与 `AbnormalDisabler`）；开启 `BoostSolarPower` 会覆盖中心多星的分向光伏，全局风电覆盖按固定 500 m 半径生效，放大岩质天体建议用全局重整地表统一露矿与建造面，且因 `UXAssist` 使用 `DSPModSave`，备份与恢复须保留同一次保存的 `.dsv + .dsv.twmeta + .moddsv`。
- 扩展世界的卫星详情会为「轨道半径」和 AU 数值留出空间。母星名称过长时，鼠标悬停这一行即可查看全名。

## 开源许可与声明

本项目按 **MIT License** 开源，源码见 [GitHub](https://github.com/TomSunSoya/TitanWorlds)。本项目为独立开源模组，与《戴森球计划》及 Youthcat Studio 无关，打包与源码均不包含任何游戏原生程序集或专有资产。

---

## English

Design galaxies on the new-game star map. In 1.0.1, use the split-pane designer to jump to seed highlights in Simple, adjust nine size weights in Expert, switch between stellar and full-system orbit views in Master, or browse profiles while keeping your edits. Master supports separate designs for the starting and outer systems, including blue and red giant companions. Dark Fog follows your new-game difficulty settings.

Natural layouts support up to 16 primary orbits, 32 bodies per system, and 8 moons per parent. New layouts keep every rocky size roll and give each rocky primary the largest size in its family. The birth moon stays at 1×. Earlier saves and profiles retain their original rules. In-game planet details show a 1×–5× size badge. Hover over it for the effective radius.

### Installation & Compatibility

- Fully verified on Windows DSP **0.10.35.29151** (Steam build **25955035**). Other builds within the same `0.10.*` (Unity `2022.*`) major series continue running with a one-time compatibility notice at your own risk; major DSP/Unity updates are gated.
- Install **TitanWorlds** via Thunderstore / r2modman together with **xiaoye97-BepInEx 5.4.17**, then click **Start modded**.
- Open **Titan Worlds** on the new-game star map, pick a preset or customize distributions, inspect the preview, and start normally.

### Saves & Upgrades

Back up each expanded save as a matching **.dsv + .dsv.twmeta** pair (plus its **.moddsv** from the same save if using `DSPModSave` mods) before updating. Test upgrades on a copy, save under a new name, quit, and reload it. Decompressed `.dsv` copies from `CompressSave` do not match the original `.twmeta` hash and cannot load directly. Expanded saves remain loadable across minor updates within the same `0.10.*` major series (back up first). If a major game update occurs, the plugin is disabled, or theme mods alter theme IDs or order, restore the supported major build, matching theme set, and plugin before opening an expanded save. Mid-game edits to creation-time settings (such as resource multiplier) block saving to preserve the last loadable slot.

Use a root-level save name when relying on `DSPModSave 1.2.2` to reload mod data. For a recursive slot such as `group/slot`, it writes `group slot.moddsv` in the save root and looks for `group/slot.moddsv` on load.

### Mod Compatibility

Titan Worlds does not require `CommonAPI`, `LDBTool`, or `DSPModSave`, and supports BepInEx preloaders such as `CommonAPI` (`CommonAPIPreloader`). Single-player compatibility is tested/adapted for `CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2`, `BlueprintTweaks`, `LogisticsBotsTweaks 1.1.0`, `CheatEnabler 2.4.8`, and `UXAssist 1.6.4` (including the exit tooltip cleanup fix); keep matching `.dsv + .dsv.twmeta + .moddsv` backups when `DSPModSave` mods are present. Keep UXAssist's peace-to-combat conversion off when loading an existing expanded peaceful world, and use manual placement or blueprints instead of UXAssist quick miner placement on resized rocky bodies. Nebula multiplayer is untested, and other galaxy-generation mods are incompatible.

### License & Disclaimer

Licensed under the **MIT License**. Source code: [GitHub](https://github.com/TomSunSoya/TitanWorlds). Titan Worlds is an independent open-source mod and is not affiliated with Youthcat Studio or Dyson Sphere Program; it redistributes no proprietary game assemblies or assets.
