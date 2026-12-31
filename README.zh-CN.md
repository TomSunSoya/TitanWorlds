# Titan Worlds

[English](README.md) · **简体中文**

**1.3.1 性能候选版 · 银河再造** · [操作说明](docs/architecture/galaxy-upgrade.zh-CN.md) · [性能研究](docs/architecture/1.3.1-performance.md)

本次优化地形高度换算、矿簇布点和存档迁移核验。沿用现有 BepInEx 安装方式和存档格式，无需另外安装原生库。

- **找目的地。** 按 `V` 打开星图，按 `Ctrl+F` 选择「银河洞察」。比较已知矿藏、估算陆地面积和戴森光度，可定位天体或切换导航。
- **带着原版进度继续玩。** 在 DSP 29659 的「读取游戏 → 升级副本」选择纯净单机手动档，支持和平与黑雾。分析后可直接点「原样迁移」，也可改造符合条件的星系。保留原版 `.dsv`，仅新副本需要 Titan Worlds 和配套的 `.twmeta`。
- **规划改造。** 在「读取游戏」选择符合条件的手动存档，点「升级副本」。试用六套局部模板、自定义批量布局或导入共享设计。可保存方案并对比。
- **保留两份进度。** 重启 DSP 后从主菜单「银河升级」继续验证，确认后才生成可玩的新存档。

**仅使用一次性测试档，正式验收尚未完成。** 也支持单机简单、专家和大师扩展档，实际能力取决于布局和存档进度。旧插件不能读取升级副本。

[产品方案](docs/architecture/galaxy-upgrade-requirements.zh-CN.md) · [初始架构审查](docs/architecture/galaxy-upgrade-review.zh-CN.md)

在《戴森球计划》的新游戏星图中设计星系，自选 1×–5× 出生行星。开局前用「条件刷种」寻找世界，进入游戏后按 `Ctrl+F` 检索行星。

## 1.2.0 · 开局前设计星系

想在双星下看日出，或让出生星拥有四颗相邻的卫星？进入 **新游戏星图 → Titan Worlds → 大师 → 打开星图设计器**。在简单或专家模式下，点 **星系设计器** 即可用当前草稿直接进入大师模式，不会改写已保存的配置。

### 从官方模板开始

点 **官方模板**，预览 **双日凌空** 的 G 型与 K 型双星，或选择 **巨人摇篮**，从一颗 3 倍巨行星最内侧的卫星 **#103** 开局。两套模板都包含 20 个星系。点 **取消** 可返回原草稿。**确认替换整份草稿** 会更换种子和规则，清除逐系设计与撤销历史。想保留原设计，请先保存。

![巨人摇篮模板预览，第二轨巨行星和五颗卫星的局部图](docs/images/v1.2.0/template-zh.png)

### 管理主行星轨道

选中一颗恒星，在右侧 **主行星轨道** 点 **+ 新增轨道**，或直接点左侧天体树上方的 **+ 轨道**，即可在最外侧添加一颗岩质行星。点轨道行可管理对应的行星和卫星；可删除的继承行星或卫星也可直接在右侧属性栏删除，无需先手动固定布局。删除轨道前会列出一并移除的卫星，确认后可一次撤销。轨道间距自动计算，每系最多 16 条主轨道、32 个行星天体。

### 给行星加一颗有钛矿的卫星

1. 切到 **银河**，点选星点或按编号查找星系。金环标记出生系，菱形标记已编辑的星系。
2. 进入 **星系**，在左侧天体树选中主行星。在右侧 **卫星列表** 点 **+ 添加卫星**。母行星保持选中，可以连续添加，每颗行星最多 8 颗卫星。点列表里的卫星进入编辑，点 **← 返回母行星** 回到母体。首次增删天体时会固定本系继承的行星布局。
3. 选中新卫星，展开 **编辑矿脉种类**，把钛矿切到必出（`+`）。包括原油在内，每种资源都可以设为默认、必出或禁用（`×`）。具体矿点位置由游戏决定。
4. 用 **卫星局部** 或 **AU 比例** 核对母体和距离。点 **预览差异** 比较相邻两次有效结果。不满意可以撤销，也可以恢复单系默认设置。等最新预览就绪再开始游戏。

![四星系统中选中第三颗主行星，左侧天体树、中间星图与右侧属性同步显示](docs/images/v1.2.0/workspace-zh.png)

### 在同一银河内复制设计

选中外围星系，在属性栏点 **复制继承布局** 或 **复制本系设计**。切换 **复制前** 和 **复制后** 对比星图，核对目标编号后确认。目标保留自己的原生种子，自动主题、地形和矿点可能不同。点一次 **撤销** 即可恢复。

出生系、宽距布局和已编辑的目标不支持复制。[查看各类设计的复制范围](docs/architecture/galaxy-designer-templates.zh-CN.md)。

每个星系可设 1–4 颗恒星，出生主星也能单独指定。岩质行星和卫星支持潮汐锁定与轨道共振。出生星不能选海洋世界，禁用额外铁矿和铜矿也会保留开局矿簇。进入游戏后，可在星图中单独追踪多星系的某颗恒星。

**升级前请成套备份**同一次保存的 `.dsv`、`.dsv.twmeta` 及可能存在的 `.moddsv`。设计器用于新建的大师模式自然布局世界。旧档沿用原有生成规则，旧版插件无法读取用新设计器修改过的世界。手工设计要求 DSP 0.10.x 构建通过身份核验，多星和自定义出生主星还需通过中心多星物理兼容性检查。

1.2.0 同时新增 `TitanWorlds.Api.StarCapacity` 接口，供独立扩容模组提高恒星上限。未安装扩容模组时，仍最多生成 80 个星系，原生恒星对象总数上限为 255（含追加的恒星），「原版等价」开局始终最多 80 个星系。读取扩容存档时请保留所需的扩容与恒星提供模组。Nebula 桥接插件升级到同步协议 v5，联机时请将主机和所有客户端同步更新到 **1.2.0**。

[设计器说明](docs/architecture/system-designer.zh-CN.md) · [预览性能](docs/release/1.2.0-preview-performance.md) · [存档复验](docs/release/1.2.0-recheck.md) · [早期构建验收](docs/release/1.2.0-acceptance.md)

## 其他功能与兼容性

**1.1.7** 修复了使用 HarmonyX 2.6–2.11 时，在起伏地形上粘贴蓝图可能铺错地基、黑雾基地和废墟附近建造预览可能出错的问题。Thunderstore 标准依赖 BepInEx 5.4.17 不受影响。存档格式保持不变。

**1.1.6** 新增公开 `CentralSystems` API、可选的宽距多星系统（`WideSystems` / `ISunProvider`）以及随包附带的可选 `TitanWorlds.Nebula.dll` 联机同步桥接插件；保留 1.1.5 的单原料冶炼优化、保存扫描等待优化、轨道周期精度保护与「兼容性」面板。

1.1.5 修复了少数轨道周期保存精度不足导致的拒读，并在提交前检查副档能否读回。已损坏的文件仍需从同一次备份恢复。若自动存档轮换中断，请保留带 `.retained.` 的文件。

[贡献指南](CONTRIBUTING.zh-CN.md) · [更新日志](CHANGELOG.zh-CN.md)

感谢 [sp00ktober](https://github.com/sp00ktober) 为项目文档补充英文（[#8](https://github.com/TomSunSoya/TitanWorlds/pull/8)）以及贡献多星 API、宽距多星、Nebula 同步桥接、浮点往返回归用例、恒星容量 API、HarmonyX 跳转修复与设计器容量整合（[#9](https://github.com/TomSunSoya/TitanWorlds/pull/9)、[#10](https://github.com/TomSunSoya/TitanWorlds/pull/10)、[#11](https://github.com/TomSunSoya/TitanWorlds/pull/11)、[#13](https://github.com/TomSunSoya/TitanWorlds/pull/13)、[#17](https://github.com/TomSunSoya/TitanWorlds/pull/17)、[#22](https://github.com/TomSunSoya/TitanWorlds/pull/22)、[#27](https://github.com/TomSunSoya/TitanWorlds/pull/27)）。

## 实机预览

[交互预览](https://tomsunsoya.github.io/TitanWorlds/) · 在浏览器中试用分栏式星系设置面板和行星徽标工作台。

**条件刷种**

Simple · 大型世界 · 20 个星系 · 出生尺寸 5× · 天体物理规则与黑雾开启

从种子 `24681357` 开始，在全银河筛选 5× 岩质行星与 1:1 潮汐锁定，勾选「排除出生星」。第 18 个种子 `24681375` 命中，预览自动标出第 2 星系的行星 203。

![条件刷种与命中目标](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/01-setup-birth5x-hunter.png)

**5× 出生行星**

种子 `24681357`，20 个星系，出生 5×，天体物理规则与黑雾开启。从全新的默认设置进入 Expert，选择「大型世界」，输入下列权重，再切回 Simple。地中海出生行星 103 半径为 1,000 米，太空舱与着陆平台均距地心 1,001 米。

| 尺寸权重 | 1× | 1.5× | 2× | 2.5× | 3× | 3.5× | 4× | 4.5× | 5× |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 岩质 | 38 | 30 | 20 | 12 | 7 | 4 | 2 | 1 | 1 |
| 巨行星 | 1000 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

![5× 出生行星上的太空舱与着陆点](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/02-birth-5x-landing.png)

**天体检索**

复现两张星图时，从全新的默认设置进入 Master，选择「中心三星」。设种子 `24681357`、20 个星系、出生 5×，开启天体物理规则与黑雾。出生系和外围的岩质尺寸权重均按 1× 至 5×（每档 0.5×）设为 `8, 6, 6, 6, 7, 5, 4, 3, 6`。

岩质、尺寸 ≥ 4× 共命中 46 颗。定位「张宿五 - 10号星」（310），星图与详情均显示 5×。

![星图与行星详情的 5× 徽标](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/03-starmap-finder.png)

**中心三星**

同一 Master 星图中，仙女座γ 显示 3★，四辅四显示 2★。选中仙女座γ 可见「中心 3 星」详情卡。

![中心三星及 3★、2★ 徽标](https://raw.githubusercontent.com/TomSunSoya/TitanWorlds/v1.1.0/docs/images/v1.1.0/04-multistar-starmap.png)

---

## 核心特性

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
  - 1.0.0–1.0.1 的存档及旧配置按原有 `layout-1` 至 `layout-3` 规则重放。

**开局与探索**

- 在 Simple、Expert 或 Master 中展开「条件刷种」。可以组合岩质尺寸、卫星数量、主题、潮汐锁定和恒星特征，并设置扫描上限。按 `Esc` 取消。 在开启天体物理规则的扩展或 Master 星系中，还可筛选稀有矿物储量。
- 游戏中按 `V` 打开星图，再按 `Ctrl+F`。左下角的「天体检索」可按名称、尺寸或资源等条件筛选。资源可见性取决于宇宙探索等级。 可定位天体、切换导航，也可请求后台扫描已观测星系。

---

## 安装与版本兼容性

1. 安装依赖 **xiaoye97-BepInEx 5.4.17**。
2. 通过 Thunderstore / r2modman 安装 **TitanWorlds**，使用 **Start modded** 启动游戏。
3. 在新游戏星图界面打开 **Titan Worlds** 面板配置并预览星系。

**从本地 ZIP 安装**时，在 r2modman 中选择 **Settings → Profile → Import local mod**。在 **Installed** 核对 TitanWorlds 和 **xiaoye97** 的 **BepInEx 5.4.17** 都已安装。若只看到模组，请先从 **Online** 补装该依赖。3.2.21 的本地导入可能显示作者为 Unknown。升级已有配置时，确保只启用一份 Titan Worlds。

### 版本支持策略

[1.1.5 验收记录](docs/release/1.1.5-acceptance.md)列出了该版本安装、存读和兼容性检查的范围。原版环境伤害开关、中心多星伤害判定以及旧世界生成规则保持不变。

- **本次验证**使用 Windows DSP **0.10.35.29659**（Steam build **27202173**）。保留 29151 的识别和回退，详见[历史验证](docs/release/1.1.3-acceptance.md)，本轮未复测旧构建。
- **同系列检测**会核对 DSP `0.10.*` 和 Unity `2022.*` 的方法和字段布局。各项优化独立启用或回退。若无法核实中心多星物理行为，插件会阻止创建或加载依赖该行为的世界。升级前请备份存档。

- **大版本更新**：当 DSP 升级至跨大版本（如 `0.11.*` / `1.0.*`）或更换 Unity 主版本，以及关键 Harmony 补丁安装失败时，插件会自动安全禁用以保护存档。

---

## 存档备份与第三方 Mod 兼容

- 从 1.1.1 起，新建且开启天体物理规则的 `layout-4` 世界会按地形压缩前的高度筛选原油等矿点。旧档沿用原有矿点规则，另存后也不会补矿。新规则写入 `.dsv.twmeta`，请使用 1.1.1 或更新版本读档。
- 备份扩展存档时，请将 `.dsv` 与同名 `.dsv.twmeta` 成对备份（若使用依赖 `DSPModSave` 的 Mod，还需一并备份 `.moddsv`）。
- 若使用 `DSPModSave 1.2.2`，请使用根目录存档槽名，避免子目录槽名因该版本路径行为差异导致无法读回其他 Mod 数据。
- **单机兼容性**：
  - 兼容 BepInEx Preloader（已实机验证 `CommonAPI 1.6.7 + LDBTool 3.0.2 + DSPModSave 1.2.2`）。
  - 已针对 `BlueprintTweaks`、`LogisticsBotsTweaks 1.1.0`、`CheatEnabler 2.4.8` 与 `UXAssist 1.6.4` 做过补丁适配与实机/字节码回归（含退出时物流提示对象清理）。
  - 使用 `UXAssist` 载入已有扩展和平存档时，请关闭「和平存档转战斗」。在放大岩星或小卫星上建议用原版手动或蓝图放矿机，不要使用 `UXAssist` 的快速铺矿估算。
- **暂不支持 / 不兼容**：
  - 安装 `Nebula` 后，未安装本 Mod 的主机无法被本 Mod 的客户端加入（`Nebula` 会拒绝缺少 Mod 的一方）。未安装 `Nebula` 时本 Mod 的行为不变，BepInEx 只会记录一次 Titan Worlds Nebula 因缺少依赖而未加载。如果主机更改了银河，请等主机开局完成，核对更新后的预览，再次点击开始。Windows 已验证同机主客端，跨设备联机仍待验证。
  - 与其他星系生成类 Mod（如 Galactic Scale 2、MultiStarSystems、WanderingPlanetIII）不兼容。

---

## 附带蓝图

[assets/blueprints/5x-equatorial/](assets/blueprints/5x-equatorial/README.zh-CN.md) 包含 3 份面向 5× 岩质天体赤道 500 段网格的原版可用大型工厂蓝图（铁齿轮双线 / 384 炉铜锭 / 1152 台铁齿轮阵列）。

---

## 从源码构建与测试

合入 `main` 前，最新提交须通过 [`Codex review` 检查](CONTRIBUTING.zh-CN.md) 和 `Portable validation`。可在 PR 评论中发送 `@codex review` 请求复审。维护者可在 Actions 的 **Sync Codex review** 中输入 PR 编号，同步已有审查结果。

第三项检查 `Maintainer approval` 要求 TomSunSoya 批准外部 PR 的最新提交。只有 TomSunSoya 本人发起的 PR 免除此项人工批准。若审批状态未更新，可在 Actions 手动运行 **Sync maintainer approval**。

公共 CI 会编译独立于游戏的模型、运行层级恒星系统等回归测试，并检查模组版本、图标和打包说明。完整插件构建和游戏内验收在本地完成。正式发布需单独授权，先验证 GitHub Release 公开附件，再用 Thunderstore CLI 上传同一份 ZIP。详见[发布与复验指南](docs/release/thunderstore-cli.zh-CN.md)。

要求：.NET SDK（支持 `netstandard2.1` 插件编译与 `net10.0` 验证测试运行器）、一份本地 DSP 游戏目录以及 `xiaoye97-BepInEx 5.4.17` 的 `BepInEx/core` 目录。

```powershell
# 1. 编译插件并打包为 Thunderstore ZIP（输出到 dist/TitanWorlds.zip）
./scripts/Package-TitanWorlds.ps1 -GameCopy "<path-to-dsp-copy>" -BepInExCore "<path-to-bepinex-5.4.17-core>" -NebulaApi "<path-to-NebulaAPI.dll>"

# 2. 编译并运行离线回归测试
dotnet build tests/Validation/TitanWorlds.ValidationTests.csproj -c Release -p:GameCopy="<path-to-dsp-copy>" -p:BepInExCore="<path-to-bepinex-5.4.17-core>"
dotnet tests/Validation/bin/Release/net10.0/TitanWorlds.ValidationTests.dll
```

`build/TitanWorlds.Build.csproj` 默认只编译核心插件，不需要 NebulaAPI.dll。要同时编译 Nebula 桥接插件，加 `-p:BuildNebulaHook=true`（可用 `-p:NebulaApi=<NebulaAPI.dll 路径>` 指定）；`Package-TitanWorlds.ps1` 已自动启用。

---

## 开源许可与免责声明

- 本项目基于 [MIT License](LICENSE) 开源。
- Titan Worlds 为独立的第三方开源模组，与《戴森球计划》（Dyson Sphere Program）及 Youthcat Studio 无任何隶属或官方合作关系。本仓库与发行包均不包含任何游戏原生程序集或专有资产。
