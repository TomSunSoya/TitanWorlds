# Titan Worlds

在《戴森球计划》的新游戏星图中设计星系。可自选 1×–5× 出生行星。1.1.2 可手动调整权重图刻度，优化大型存档读写、跨星系加载与密集工厂运行。开局前用「条件刷种」寻找合适的世界，进入游戏后在星图按 `Ctrl+F` 打开「天体检索」，定位行星或设为导航目标。星图中的尺寸徽标和多星徽标可帮你认出大型行星与中心多星系统。

Design a galaxy before landing in Dyson Sphere Program. Version 1.1.2 adds manual weight scales and improves large saves, interstellar travel and dense factory performance. Choose a 1×–5× birth world, then use the Seed Hunter to find a seed with the planets, moons or stellar companions you want. In game, open the starmap and press `Ctrl+F` to focus a planet or set a waypoint. Planet-size badges and gold multi-star badges identify worlds and systems at a glance.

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
  - **Simple**：一键预设（Vanilla-like、More planets、Large worlds 等）与随机种子控制。
  - **Expert**：自定义每系行星数、巨行星数、卫星容量与亲和度、岩质/巨行星 1×–5× 尺寸分布及权重。
  - **Master**：分别配置出生系与外围星系；支持 **1–4 颗中心多星**（二星、`2+1` 三星、`2+2` 四星层级），支持主序星、蓝巨星、红巨星、白矮星、中子星、黑洞伴星及按成员瞬时方向与通量计算的光伏发电。
  - **Profiles**：可浏览已保存的配置，确认加载后才会替换当前编辑内容。
- **1×–5× 天体尺寸扩展**
  - 岩质行星与卫星按 0.5× 步进抽样（半径 200–1,000 米）。出生行星默认 1×，新自然布局可单独指定为 1×–5×。巨行星支持 1×–5×（半径 800–4,000 米）。
  - 同步适配放大岩质星球的建造网格（最高 500 段）、地形压平、面积矿区、全球地基露矿高度、传送带建造面与 Gizmo 预览、物流配送器储能与充电上限、行星内物流机泊位渲染、采矿机范围、电磁弹射器遮挡及地面/太空黑雾战斗逻辑。
  - 放开气态/冰巨星轨道采集器纬度限制（可通过 `[Gameplay] AllowCollectorsOffEquator=false` 恢复原版赤道限制）。
- **天体物理规则与自然布局**
  - 每系最多支持 16 条主轨道、32 个天体、单母体最多 8 颗卫星；结合宿主恒星演化阶段分配主题权重、风能、地热与稀有矿脉。
- **可选黑雾与实验模式**
  - 所有现行模式均沿用原版黑雾难度设置，可选择开启或和平模式。
  - **流浪开局（虚拟锚点实验）**：隐藏出生恒星光源并保留原生星图导航与矿脉规则。
- **独立安全的存档契约**
  - 为自定义世界写入配对的 `.dsv.twmeta` 契约文件，带事务性保存与自动存档轮换保护（含 `DSPModSave` 的 `.moddsv` 回滚适配）。
  - 1.0.0–1.0.1 的存档及旧配置按原有 `layout-1` 至 `layout-3` 规则重放。Saves and profiles from earlier layouts replay with their original size rules.

**开局与探索 / Finding a world**

- 在 Simple、Expert 或 Master 中展开「条件刷种」。可以组合岩质尺寸、卫星数量、主题、潮汐锁定和恒星特征，并设置扫描上限。按 `Esc` 取消。In Simple, Expert or Master, expand **Seed Hunter**, combine filters and choose how many seeds to try. **Rare reserve** is available in expanded or Master galaxies with Astrophysical Rules enabled.
- 游戏中按 `V` 打开星图，再按 `Ctrl+F`。左下角的「天体检索」可按名称、尺寸或资源等条件筛选。资源可见性取决于宇宙探索等级。Open the starmap with `V` and press `Ctrl+F`. Use **Focus** to inspect a planet or **Nav** to toggle its waypoint. Resource searches respect Universe Exploration and can request a background scan of observed systems.

---

## 安装与版本兼容性 / Installation & Compatibility

1. 安装依赖 **xiaoye97-BepInEx 5.4.17**。
2. 通过 Thunderstore / r2modman 安装 **TitanWorlds**，使用 **Start modded** 启动游戏。
3. 在新游戏星图界面打开 **Titan Worlds** 面板配置并预览星系。

Install **TitanWorlds** and **xiaoye97-BepInEx 5.4.17** in r2modman, select **Start modded**, then open **Titan Worlds** on the new-game star map. Verified on Windows DSP **0.10.35.29151**. Other DSP `0.10.x` builds using Unity `2022.x` open with a one-time compatibility notice.

### 版本支持策略 / Version Support Policy

[1.1.2 验收记录](docs/release/1.1.2-acceptance.md)说明了加载和工厂优化的适用条件。[1.1.1 本地验收记录](docs/release/1.1.1-acceptance.md)列出了两版游戏的检查范围。29659 新增的环境伤害选项在中心多星系统尚未验证，建议保持默认关闭。

The [1.1.2 test report](docs/release/1.1.2-acceptance.md) covers the loading and factory optimizations. The [1.1.1 test report](docs/release/1.1.1-acceptance.md) describes coverage on both builds. Leave environmental damage off in central multi-star systems on build 29659 until that combination has been verified.

- **完整验证基线**：Windows 版 DSP **0.10.35.29151**（Steam build **25955035**，Unity `2022.3.62f3c1`）。
- **大版本系列放行**：同一 DSP **`0.10.*`** / Unity **`2022.*`** 大版本系列内的小版本更新或热修**不会拦截启动或读档**，插件会弹出一次兼容性提示并继续运行；在未验证版本上遇到的任何错误需由玩家自行承担，建议在更新游戏前先备份存档。
- **大版本更新**：当 DSP 升级至跨大版本（如 `0.11.*` / `1.0.*`）或更换 Unity 主版本，以及关键 Harmony 补丁安装失败时，插件会自动安全禁用以保护存档。

---

## 存档备份与第三方 Mod 兼容 / Saves & Mod Compatibility

- 从 1.1.1 起，新建且开启天体物理规则的 `layout-4` 世界会按地形压缩前的高度筛选原油等矿点。旧档沿用原有矿点规则，另存后也不会补矿。新规则写入 `.dsv.twmeta`，请使用 1.1.1 或更新版本读档。
- New `layout-4` worlds created in 1.1.1 or later with Astrophysical Rules enabled use the original terrain elevation to select oil and other deposits. Older saves keep their previous rules, including after a resave. Load worlds that use the new rule with 1.1.1 or later.
- 备份扩展存档时，请将 `.dsv` 与同名 `.dsv.twmeta` 成对备份（若使用依赖 `DSPModSave` 的 Mod，还需一并备份 `.moddsv`）。
- 若使用 `DSPModSave 1.2.2`，请使用根目录存档槽名，避免子目录槽名因该版本路径行为差异导致无法读回其他 Mod 数据。
- **单机兼容性**：
  - 兼容 BepInEx Preloader（已实机验证 `CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2`）。
  - 已针对 `BlueprintTweaks`、`LogisticsBotsTweaks 1.1.0`、`CheatEnabler 2.4.8` 与 `UXAssist 1.6.4` 做过补丁适配与实机/字节码回归（含退出时物流提示对象清理）。
  - 使用 `UXAssist` 载入已有扩展和平存档时，请关闭「和平存档转战斗」。在放大岩星或小卫星上建议用原版手动或蓝图放矿机，不要使用 `UXAssist` 的快速铺矿估算。
- **暂不支持 / 不兼容**：
  - 未验证 `Nebula` 多人联机。
  - 与其他星系生成类 Mod（如 Galactic Scale 2、MultiStarSystems、WanderingPlanetIII）不兼容。

---

## 附带蓝图 / Included Blueprints

[assets/blueprints/5x-equatorial/](assets/blueprints/5x-equatorial/README.md) 包含 3 份面向 5× 岩质天体赤道 500 段网格的原版可用大型工厂蓝图（铁齿轮双线 / 384 炉铜锭 / 1152 台铁齿轮阵列）。

---

## 从源码构建与测试 / Building & Testing from Source

合入 `main` 前，GitHub 要求 PR 的最新提交同时通过 `Codex review` 和 `Portable validation`。Codex 必须完成审查且结果为零问题。提交更新后，如果 Codex 尚未审查最新提交，可在 PR 评论中发送 `@codex review`。维护者也可以在 Actions 的 **Sync Codex review** 页面输入 PR 编号，重新同步已有审查结果。

公共 CI 会编译独立于游戏的模型、运行层级恒星系统等回归测试，并检查模组版本、图标和打包说明。完整插件构建和游戏内验收在本地完成。正式发布需单独授权，先验证 GitHub Release 公开附件，再用 Thunderstore CLI 上传同一份 ZIP。详见[发布与复验指南](docs/release/thunderstore-cli.md)。

要求：.NET SDK（支持 `netstandard2.1` 插件编译与 `net10.0` 验证测试运行器）、一份本地 DSP 游戏目录以及 `xiaoye97-BepInEx 5.4.17` 的 `BepInEx/core` 目录。

```powershell
# 1. 编译插件并打包为 Thunderstore ZIP（输出到 dist/TitanWorlds.zip）
./scripts/Package-TitanWorlds.ps1 -GameCopy "<path-to-dsp-copy>" -BepInExCore "<path-to-bepinex-5.4.17-core>"

# 2. 编译并运行离线回归测试
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release -p:GameCopy="<path-to-dsp-copy>" -p:BepInExCore="<path-to-bepinex-5.4.17-core>"
dotnet tests/Validation/bin/Release/net10.0/TitanWorlds.ValidationTests.dll
```

---

## 开源许可与免责声明 / License & Disclaimer

- 本项目基于 [MIT License](LICENSE) 开源。
- Titan Worlds 为独立的第三方开源模组，与《戴森球计划》（Dyson Sphere Program）及 Youthcat Studio 无任何隶属或官方合作关系。本仓库与发行包均不包含任何游戏原生程序集或专有资产。
