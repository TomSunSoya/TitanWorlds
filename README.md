# Titan Worlds

在《戴森球计划》的新游戏星图中设计星系，自选 1×–5× 出生行星。开局前用「条件刷种」寻找世界，进入游戏后按 `Ctrl+F` 检索行星。

Design a galaxy in Dyson Sphere Program. Choose a 1×–5× birth world, search seeds before landing and press `Ctrl+F` to find planets in game.

**1.1.6** 新增公开 `CentralSystems` API、可选的宽距多星系统（`WideSystems` / `ISunProvider`）以及随包附带的可选 `TitanWorlds.Nebula.dll` 联机同步桥接插件；保留 1.1.5 的单原料冶炼优化、保存扫描等待优化、轨道周期精度保护与「兼容性」面板。

**1.1.6** adds the public `CentralSystems` API, opt-in wide multi-star systems (`WideSystems` / `ISunProvider`), and the optional `TitanWorlds.Nebula.dll` multiplayer sync bridge, building on 1.1.5's smelting, save-lock, orbital-period precision and **Compatibility** panel improvements.

升级时先成套备份 `.dsv`、`.dsv.twmeta` 和可能存在的 `.moddsv`。1.1.5 修复了少数轨道周期保存精度不足导致的拒读，并在提交前检查副档能否读回。已损坏的文件仍需从同一次备份恢复。若自动存档轮换中断，请保留带 `.retained.` 的文件。

Back up the matching `.dsv`, `.dsv.twmeta` and any `.moddsv` before upgrading. Version 1.1.5 preserves precise orbital periods and checks that the new metadata can be read before committing the save. Already damaged files require a matching backup. Keep any `.retained.` files after interrupted autosaves.

感谢 [sp00ktober](https://github.com/sp00ktober) 为项目文档补充英文（[#8](https://github.com/TomSunSoya/TitanWorlds/pull/8)）以及贡献多星 API、宽距多星、Nebula 同步桥接与浮点往返回归用例（[#9](https://github.com/TomSunSoya/TitanWorlds/pull/9)、[#10](https://github.com/TomSunSoya/TitanWorlds/pull/10)、[#11](https://github.com/TomSunSoya/TitanWorlds/pull/11)、[#13](https://github.com/TomSunSoya/TitanWorlds/pull/13)）。 Thanks to [sp00ktober](https://github.com/sp00ktober) for the English documentation ([#8](https://github.com/TomSunSoya/TitanWorlds/pull/8)) and contributing the multi-star API, wide systems, Nebula sync bridge, and rounding regression test ([#9](https://github.com/TomSunSoya/TitanWorlds/pull/9), [#10](https://github.com/TomSunSoya/TitanWorlds/pull/10), [#11](https://github.com/TomSunSoya/TitanWorlds/pull/11), [#13](https://github.com/TomSunSoya/TitanWorlds/pull/13)).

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

---

## 核心特性 / Features

- **图形化星图设计器（Simple / Expert / Master / Profiles）**
  **Graphical galaxy designer (Simple / Expert / Master / Profiles)**
  - **Simple**：一键预设（Vanilla-like、More planets、Large worlds 等）与随机种子控制。
    **Simple**: one-click presets (Vanilla-like, More planets, Large worlds and others) and random seed control.
  - **Expert**：自定义每系行星数、巨行星数、卫星容量与亲和度、岩质/巨行星 1×–5× 尺寸分布及权重。
    **Expert**: customize planets per system, giants, moon capacity and affinity, and the 1x-5x size distributions and weights of rocky planets and giants.
  - **Master**：分别配置出生系与外围星系；支持 **1–4 颗中心多星**（二星、`2+1` 三星、`2+2` 四星层级），支持主序星、蓝巨星、红巨星、白矮星、中子星、黑洞伴星及按成员瞬时方向与通量计算的光伏发电。
    **Master**: configure the birth system and the outer systems separately; supports **1-4 central stars** (binary, `2+1` triple and `2+2` quadruple hierarchies), main-sequence stars, blue giants, red giants, white dwarfs, neutron stars, black hole companions, and photovoltaic power computed from each member's instantaneous direction and flux.
  - **Profiles**：可浏览已保存的配置，确认加载后才会替换当前编辑内容。
    **Profiles**: browse saved profiles; the current edits are replaced only after you confirm loading.
- **1×–5× 天体尺寸扩展**
  **1x-5x body size expansion**
  - 岩质行星与卫星按 0.5× 步进抽样（半径 200–1,000 米）。出生行星默认 1×，新自然布局可单独指定为 1×–5×。巨行星支持 1×–5×（半径 800–4,000 米）。
    Rocky planets and moons are sampled in 0.5x steps (radius 200-1,000 m). The birth planet defaults to 1x, and the new natural layout can set it to 1x-5x. Giants support 1x-5x (radius 800-4,000 m).
  - 同步适配放大岩质星球的建造网格（最高 500 段）、地形压平、面积矿区、全球地基露矿高度、传送带建造面与 Gizmo 预览、物流配送器储能与充电上限、行星内物流机泊位渲染、采矿机范围、电磁弹射器遮挡及地面/太空黑雾战斗逻辑。
    Adapted in step: the build grid of enlarged rocky planets (up to 500 segments), terrain flattening, area vein clusters, exposed-ore height of whole-planet foundations, belt build plane and Gizmo preview, dispenser energy storage and charge limits, in-planet logistics drone docking rendering, miner range, EM rail ejector obstruction, and ground and space Dark Fog combat logic.
  - 放开气态/冰巨星轨道采集器纬度限制（可通过 `[Gameplay] AllowCollectorsOffEquator=false` 恢复原版赤道限制）。
    Lifts the latitude limit of orbital collectors on gas and ice giants (the vanilla equatorial restriction can be restored with `[Gameplay] AllowCollectorsOffEquator=false`).
- **天体物理规则与自然布局**
  **Astrophysical rules and natural layout**
  - 每系最多支持 16 条主轨道、32 个天体、单母体最多 8 颗卫星；结合宿主恒星演化阶段分配主题权重、风能、地热与稀有矿脉。
    Each system supports up to 16 primary orbits and 32 bodies, with up to 8 moons per parent; theme weights, wind power, geothermal power and rare veins are allocated according to the evolutionary stage of the host star.
- **可选黑雾与实验模式**
  **Optional Dark Fog and experimental mode**
  - 所有现行模式均沿用原版黑雾难度设置，可选择开启或和平模式。
    All current modes keep the vanilla Dark Fog difficulty settings, and Dark Fog can be enabled or set to peaceful mode.
  - **流浪开局（虚拟锚点实验）**：隐藏出生恒星光源并保留原生星图导航与矿脉规则。
    **Rogue start (virtual anchor experiment)**: hides the light source of the birth star and keeps the native starmap navigation and vein rules.
- **独立安全的存档契约**
  **Independent and safe save contract**
  - 为自定义世界写入配对的 `.dsv.twmeta` 契约文件，带事务性保存与自动存档轮换保护（含 `DSPModSave` 的 `.moddsv` 回滚适配）。
    Writes a paired `.dsv.twmeta` contract file for custom worlds, with transactional saving and autosave rotation protection (including rollback support for the `.moddsv` of `DSPModSave`).
  - 1.0.0–1.0.1 的存档及旧配置按原有 `layout-1` 至 `layout-3` 规则重放。Saves and profiles from earlier layouts replay with their original size rules.

**开局与探索 / Finding a world**

- 在 Simple、Expert 或 Master 中展开「条件刷种」。可以组合岩质尺寸、卫星数量、主题、潮汐锁定和恒星特征，并设置扫描上限。按 `Esc` 取消。In Simple, Expert or Master, expand **Seed Hunter**, combine filters and choose how many seeds to try. **Rare reserve** is available in expanded or Master galaxies with Astrophysical Rules enabled.
- 游戏中按 `V` 打开星图，再按 `Ctrl+F`。左下角的「天体检索」可按名称、尺寸或资源等条件筛选。资源可见性取决于宇宙探索等级。Open the starmap with `V` and press `Ctrl+F`. Use **Focus** to inspect a planet or **Nav** to toggle its waypoint. Resource searches respect Universe Exploration and can request a background scan of observed systems.

---

## 安装与版本兼容性 / Installation & Compatibility

1. 安装依赖 **xiaoye97-BepInEx 5.4.17**。
2. 通过 Thunderstore / r2modman 安装 **TitanWorlds**，使用 **Start modded** 启动游戏。
3. 在新游戏星图界面打开 **Titan Worlds** 面板配置并预览星系。

Install **TitanWorlds** and **xiaoye97-BepInEx 5.4.17** in r2modman, select **Start modded**, then open **Titan Worlds** on the new-game star map. Other DSP `0.10.x` builds using Unity `2022.x` show a compatibility notice.

**从本地 ZIP 安装**时，在 r2modman 中选择 **Settings → Profile → Import local mod**。在 **Installed** 核对 TitanWorlds 和 **xiaoye97** 的 **BepInEx 5.4.17** 都已安装。若只看到模组，请先从 **Online** 补装该依赖。3.2.21 的本地导入可能显示作者为 Unknown。升级已有配置时，确保只启用一份 Titan Worlds。

**Installing a local ZIP?** Use **Settings → Profile → Import local mod** in r2modman. Check **Installed** for both TitanWorlds and **BepInEx 5.4.17** by **xiaoye97**. If the loader is missing, install it from **Online** before starting DSP. Local imports can show the author as Unknown in r2modman 3.2.21. Keep only one copy of Titan Worlds enabled when upgrading.

### 版本支持策略 / Version Support Policy

[1.1.5 验收记录](docs/release/1.1.5-acceptance.md)列出了本版安装、存读和兼容性检查的范围。原版环境伤害开关、中心多星伤害判定以及旧世界生成规则保持不变。

The [1.1.5 test report](docs/release/1.1.5-acceptance.md) covers installation, saves and compatibility checks. Environmental damage settings, moving-star damage and generation rules for existing worlds are unchanged.

- **本次验证**使用 Windows DSP **0.10.35.29659**（Steam build **27202173**）。保留 29151 的识别和回退，详见[历史验证](docs/release/1.1.3-acceptance.md)，本轮未复测旧构建。
  **Tested for this release** on Windows DSP **0.10.35.29659** (Steam build **27202173**). Recognition and fallback for 29151 remain in place. See the [earlier results](docs/release/1.1.3-acceptance.md) for that build.
- **同系列检测**会核对 DSP `0.10.*` 和 Unity `2022.*` 的方法和字段布局。各项优化独立启用或回退。若无法核实中心多星物理行为，插件会阻止创建或加载依赖该行为的世界。升级前请备份存档。
  **Compatibility checks** compare methods and field layouts on DSP `0.10.*` with Unity `2022.*`. Each optimization can fall back independently. If the plugin cannot verify central multi-star physics, it blocks creation or loading of worlds that depend on it. Back up your saves before upgrading.

- **大版本更新**：当 DSP 升级至跨大版本（如 `0.11.*` / `1.0.*`）或更换 Unity 主版本，以及关键 Harmony 补丁安装失败时，插件会自动安全禁用以保护存档。
  **Major updates**: when DSP moves to a different major version (such as `0.11.*` / `1.0.*`), the Unity major version changes, or a key Harmony patch fails to install, the plugin disables itself safely to protect saves.

---

## 存档备份与第三方 Mod 兼容 / Saves & Mod Compatibility

- 从 1.1.1 起，新建且开启天体物理规则的 `layout-4` 世界会按地形压缩前的高度筛选原油等矿点。旧档沿用原有矿点规则，另存后也不会补矿。新规则写入 `.dsv.twmeta`，请使用 1.1.1 或更新版本读档。
- New `layout-4` worlds created in 1.1.1 or later with Astrophysical Rules enabled use the original terrain elevation to select oil and other deposits. Older saves keep their previous rules, including after a resave. Load worlds that use the new rule with 1.1.1 or later.
- 备份扩展存档时，请将 `.dsv` 与同名 `.dsv.twmeta` 成对备份（若使用依赖 `DSPModSave` 的 Mod，还需一并备份 `.moddsv`）。
  When backing up an expanded save, back up the `.dsv` together with the `.dsv.twmeta` of the same name (and also the `.moddsv` if you use mods that depend on `DSPModSave`).
- 若使用 `DSPModSave 1.2.2`，请使用根目录存档槽名，避免子目录槽名因该版本路径行为差异导致无法读回其他 Mod 数据。
  With `DSPModSave 1.2.2`, use root-level slot names, to avoid subdirectory slot names failing to read back other mods' data because of that version's path behavior.
- **单机兼容性**：
  **Single-player compatibility**:
  - 兼容 BepInEx Preloader（已实机验证 `CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2`）。
    Compatible with the BepInEx Preloader (verified in game with `CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2`).
  - 已针对 `BlueprintTweaks`、`LogisticsBotsTweaks 1.1.0`、`CheatEnabler 2.4.8` 与 `UXAssist 1.6.4` 做过补丁适配与实机/字节码回归（含退出时物流提示对象清理）。
    Patched for and regression-tested in game and at bytecode level against `BlueprintTweaks`, `LogisticsBotsTweaks 1.1.0`, `CheatEnabler 2.4.8` and `UXAssist 1.6.4` (including cleanup of logistics tip objects on exit).
  - 使用 `UXAssist` 载入已有扩展和平存档时，请关闭「和平存档转战斗」。在放大岩星或小卫星上建议用原版手动或蓝图放矿机，不要使用 `UXAssist` 的快速铺矿估算。
    When loading an existing expanded peaceful save with `UXAssist`, turn off "peaceful save to combat". On enlarged rocky planets or small moons, place miners with the vanilla manual placement or blueprints, and do not use the quick vein-laying estimate of `UXAssist`.
- **暂不支持 / 不兼容**：
  **Not supported / incompatible**:
  - 安装 `Nebula` 后，未安装本 Mod 的主机无法被本 Mod 的客户端加入（`Nebula` 会拒绝缺少 Mod 的一方）。未安装 `Nebula` 时本 Mod 的行为不变，BepInEx 只会记录一次 Titan Worlds Nebula 因缺少依赖而未加载。`TitanWorlds.Nebula.dll` 的原生 Windows 联机验收尚待维护者确认。
    With `Nebula` installed, a Titan Worlds client cannot join a host without Titan Worlds (Nebula refuses a client with a mod the host lacks). Without `Nebula` nothing changes; BepInEx logs once that Titan Worlds Nebula is skipped for its missing dependency. Native Windows multiplayer acceptance of `TitanWorlds.Nebula.dll` is pending maintainer verification.
  - 与其他星系生成类 Mod（如 Galactic Scale 2、MultiStarSystems、WanderingPlanetIII）不兼容。
    Incompatible with other galaxy-generating mods (such as Galactic Scale 2, MultiStarSystems and WanderingPlanetIII).

---

## 附带蓝图 / Included Blueprints

[assets/blueprints/5x-equatorial/](assets/blueprints/5x-equatorial/README.md) 包含 3 份面向 5× 岩质天体赤道 500 段网格的原版可用大型工厂蓝图（铁齿轮双线 / 384 炉铜锭 / 1152 台铁齿轮阵列）。

[assets/blueprints/5x-equatorial/](assets/blueprints/5x-equatorial/README.md) contains 3 vanilla-usable large factory blueprints for the 500-segment equatorial grid of 5x rocky bodies (iron gear dual line / 384-smelter copper ingot / 1152-assembler iron gear array).

---

## 从源码构建与测试 / Building & Testing from Source

合入 `main` 前，GitHub 要求 PR 的最新提交同时通过 `Codex review` 和 `Portable validation`。Codex 必须完成审查且结果为零问题。提交更新后，如果 Codex 尚未审查最新提交，可在 PR 评论中发送 `@codex review`。维护者也可以在 Actions 的 **Sync Codex review** 页面输入 PR 编号，重新同步已有审查结果。

Before merging into `main`, GitHub requires the latest commit of the PR to pass both `Codex review` and `Portable validation`. Codex must finish the review with zero issues. After pushing an update, if Codex has not yet reviewed the latest commit, send `@codex review` in a PR comment. Maintainers can also enter the PR number on the **Sync Codex review** page in Actions to resync an existing review result.

第三项检查 `Maintainer approval` 要求 TomSunSoya 批准外部 PR 的最新提交。只有 TomSunSoya 本人发起的 PR 免除此项人工批准。若审批状态未更新，可在 Actions 手动运行 **Sync maintainer approval**。

The third check, `Maintainer approval`, requires TomSunSoya to approve the latest commit of every external PR. Only PRs opened by TomSunSoya are exempt from manual approval. Run **Sync maintainer approval** in Actions to refresh a stale status.

公共 CI 会编译独立于游戏的模型、运行层级恒星系统等回归测试，并检查模组版本、图标和打包说明。完整插件构建和游戏内验收在本地完成。正式发布需单独授权，先验证 GitHub Release 公开附件，再用 Thunderstore CLI 上传同一份 ZIP。详见[发布与复验指南](docs/release/thunderstore-cli.md)。

Public CI compiles the game-independent model, runs regression tests such as the hierarchical star system, and checks the mod version, icon and packaging notes. The full plugin build and in-game acceptance are done locally. An official release needs separate authorization: verify the public GitHub Release attachment first, then upload the same ZIP with the Thunderstore CLI. See the [release and re-verification guide](docs/release/thunderstore-cli.md) for details.

要求：.NET SDK（支持 `netstandard2.1` 插件编译与 `net10.0` 验证测试运行器）、一份本地 DSP 游戏目录以及 `xiaoye97-BepInEx 5.4.17` 的 `BepInEx/core` 目录。

Requirements: the .NET SDK (supporting `netstandard2.1` plugin compilation and the `net10.0` validation test runner), a local DSP game directory, and the `BepInEx/core` directory of `xiaoye97-BepInEx 5.4.17`.

```powershell
# 1. 编译插件并打包为 Thunderstore ZIP（输出到 dist/TitanWorlds.zip）
./scripts/Package-TitanWorlds.ps1 -GameCopy "<path-to-dsp-copy>" -BepInExCore "<path-to-bepinex-5.4.17-core>" -NebulaApi "<path-to-NebulaAPI.dll>"

# 2. 编译并运行离线回归测试
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release -p:GameCopy="<path-to-dsp-copy>" -p:BepInExCore="<path-to-bepinex-5.4.17-core>"
dotnet tests/Validation/bin/Release/net10.0/TitanWorlds.ValidationTests.dll
```

The comments in the commands above read: 1. build the plugin and package it as a Thunderstore ZIP (output to `dist/TitanWorlds.zip`); 2. build and run the offline regression tests.

`build/TitanWorlds.Build.csproj` 默认只编译核心插件，不需要 NebulaAPI.dll。要同时编译 Nebula 桥接插件，加 `-p:BuildNebulaHook=true`（可用 `-p:NebulaApi=<NebulaAPI.dll 路径>` 指定）；`Package-TitanWorlds.ps1` 已自动启用。

`build/TitanWorlds.Build.csproj` builds only the core plugin by default and needs no NebulaAPI.dll. To also build the Nebula bridge plugin, add `-p:BuildNebulaHook=true` (optionally with `-p:NebulaApi=<path to NebulaAPI.dll>`); `Package-TitanWorlds.ps1` turns it on.

---

## 开源许可与免责声明 / License & Disclaimer

- 本项目基于 [MIT License](LICENSE) 开源。
  This project is open source under the [MIT License](LICENSE).
- Titan Worlds 为独立的第三方开源模组，与《戴森球计划》（Dyson Sphere Program）及 Youthcat Studio 无任何隶属或官方合作关系。本仓库与发行包均不包含任何游戏原生程序集或专有资产。
  Titan Worlds is an independent third-party open-source mod with no affiliation or official partnership with Dyson Sphere Program or Youthcat Studio. Neither this repository nor the release package contains any native game assemblies or proprietary assets.
