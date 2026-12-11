# Titan Worlds

在《戴森球计划》的新游戏星图中设计星系。1.0.1 的分栏面板支持从种子亮点一键定位天体、通过权重条调整尺寸分布，以及切换恒星与全星系轨道视图。游戏内的行星详情显示尺寸倍率，悬停可查看实际半径。新自然布局将每组岩质母星及其卫星中的最大尺寸分给母星，旧存档和配置沿用原规则。

Design galaxies on the Dyson Sphere Program new-game star map. In 1.0.1, the split-pane designer adds one-click seed highlights, visual size weights, and stellar and full-system orbit views. In-game planet details show the size multiplier and effective radius on hover. New natural layouts give each rocky primary the largest size in its family. Earlier saves and profiles retain their original rules.

---

## 核心特性 / Features

- **图形化星图设计器（Simple / Expert / Master / Profiles）**
  - **Simple**：一键预设（Vanilla-like、More planets、Giant worlds 等）与随机种子控制。
  - **Expert**：自定义每系行星数、巨行星数、卫星容量与亲和度、岩质/巨行星 1×–5× 尺寸分布及权重。
  - **Master**：分别配置出生系与外围星系；支持 **1–4 颗中心多星**（二星、`2+1` 三星、`2+2` 四星层级），支持主序星、蓝巨星、红巨星、白矮星、中子星、黑洞伴星及按成员瞬时方向与通量计算的光伏发电。
  - **Profiles**：可浏览已保存的配置，确认加载后才会替换当前编辑内容。
- **1×–5× 天体尺寸扩展**
  - 岩质行星与卫星按 0.5× 步进独立抽样（1× 半径 200 → 5× 半径 1,000，出生天体保持 1×）；巨行星支持 1×–5×（800 → 4,000）。
  - 同步适配放大岩质星球的建造网格（最高 500 段）、地形压平、面积矿区、全球地基露矿高度、传送带建造面与 Gizmo 预览、物流配送器储能与充电上限、行星内物流机泊位渲染、采矿机范围、电磁弹射器遮挡及地面/太空黑雾战斗逻辑。
  - 放开气态/冰巨星轨道采集器纬度限制（可通过 `[Gameplay] AllowCollectorsOffEquator=false` 恢复原版赤道限制）。
- **天体物理规则与自然布局**
  - 每系最多支持 16 条主轨道、32 个天体、单母体最多 8 颗卫星；结合宿主恒星演化阶段分配主题权重、风能、地热与稀有矿脉。
- **可选黑雾与实验模式**
  - 所有现行模式均沿用原版黑雾难度设置，可选择开启或和平模式。
  - **流浪开局（虚拟锚点实验）**：隐藏出生恒星光源并保留原生星图导航与矿脉规则。
- **独立安全的存档契约**
  - 为自定义世界写入配对的 `.dsv.twmeta` 契约文件，带事务性保存与自动存档轮换保护（含 `DSPModSave` 的 `.moddsv` 回滚适配）。

---

## 安装与版本兼容性 / Installation & Compatibility

1. 安装依赖 **xiaoye97-BepInEx 5.4.17**。
2. 通过 Thunderstore / r2modman 安装 **TitanWorlds**，使用 **Start modded** 启动游戏。
3. 在新游戏星图界面打开 **Titan Worlds** 面板配置并预览星系。

### 版本支持策略 / Version Support Policy

- **完整验证基线**：Windows 版 DSP **0.10.35.29151**（Steam build **25955035**，Unity `2022.3.62f3c1`）。
- **大版本系列放行**：同一 DSP **`0.10.*`** / Unity **`2022.*`** 大版本系列内的小版本更新或热修**不会拦截启动或读档**，插件会弹出一次兼容性提示并继续运行；在未验证版本上遇到的任何错误需由玩家自行承担，建议在更新游戏前先备份存档。
- **大版本更新**：当 DSP 升级至跨大版本（如 `0.11.*` / `1.0.*`）或更换 Unity 主版本，以及关键 Harmony 补丁安装失败时，插件会自动安全禁用以保护存档。

---

## 存档备份与第三方 Mod 兼容 / Saves & Mod Compatibility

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

公共 CI 会编译独立于游戏的模型、运行层级恒星系统等回归测试，并检查模组版本、图标和打包说明。完整插件构建、游戏内验收和 Thunderstore 发布仍使用下方的本地构建流程和单独的发布授权。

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
