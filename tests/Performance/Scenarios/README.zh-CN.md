# Titan Worlds 1.1.5 第一阶段性能场景

[English](README.md) · **简体中文**

`scripts/Run-Performance.ps1` 从这些文件读取结构化场景。仓库不含本机路径、存档或游戏二进制。原始证据保存在公开仓库之外的隔离根目录，未安装 DSP 也可以运行分析器。

## 历史构建与冻结产品

- 主基线为 DSP 0.10.35.29659、Unity 2022.3.62f3c1、BepInEx 5.4.17.0。跨构建回归使用相同 Unity 和 BepInEx 的 0.10.35.29151。
- 冻结产品为已核验的 `dist/TitanWorlds.zip`（`cd851f...80b1f`）中的 Titan Worlds 1.1.4，插件 SHA-256 为 `1a4821bfcb2c50f45d9648ebc497aaa8616609b665bc5c55c8774c888a467a7e`。
- 原版程序集 SHA-256
  - 29659: `35475698c4f8212fb67e2345f1c4427c3e6953be0ab3d049cd5af61fca6df67c`
  - 29151: `ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c`
- 探针 `local.perf115.probe` 为独立测试插件，生产项目没有引用它。

## `Run-Performance.ps1 -Root <root>` 所需的隔离目录结构

```text
<root>/
  samples/samples-manifest.json      冻结存档槽哈希
  samples/<slot>/<slot>.dsv(+.twmeta)
  samples/TitanWorlds-1.1.4.dll      来自已核验的 ZIP
  setup/native-reference-<build>.json
  <build>/game/  <build>/profile/  <build>/user/
  build/probe<build>/TitanWorlds.PerformanceProbe.dll
  <build>/<scenario>/<runId>/        原始证据，禁止覆盖
```

`-PreflightOnly` 检查根路径，游戏、加载器、产品、探针和冻结样本的哈希，副档记录的主档哈希与长度，以及是否有 DSPGAME 正在运行。每次实测从首次启动前到末个进程退出后至少 `-TailSeconds` 秒（默认 120 秒），以 `FileShare.Read` 只读持有真实用户的 `options.xml`，检查内容哈希、属性、写入时间和相邻运行间的稳定性。一次只启动一个受管进程，支持逐进程超时和可选的 `-CancelFile`。不覆盖运行目录，`-Resume` 会跳过已通过项。

`requestedWorkers` 写入隔离配置。旧版 `LogicalFrameThreadsCount` 在 DSP 0.10.35 没有改变 `actualWorkersAtMenu`，因此线程扩展测试还设置了 `ParallelFramework` 的 `parallelThreadCount` 和 `autoThreadStrategy: 0`。驱动每次从 `setup/options-template.xml` 复制新配置并记录 `options-readback.json`。冒烟测试中手动策略 0 在窗口内只有 13 个工作线程，需 `AutoThreadStrategy=1` 和 `ParallelThreadCount=15` 才能保持 15 个。

## 场景

| 编号 | 存档与来源 | 目的 |
| --- | --- | --- |
| S0 | `stress-staged`，种子 24681357，87 个实体，每颗已加载工厂的行星有 16 座星际站 | 轻量基线、菜单、读档、退出与探针开销 |
| S1 | `fixed-dense`，种子 24681357，16,870 个实体、11,014 条带、1,616 台设备使用配方 1/3/5、4 座站，生产中 | 密集混合工厂基线 |
| S2 | `stress-midflight`，1,993,717 个实体、1,992,602 台受控单原料熔炉、预留 1,024 台、320 艘在途船 | 极密冶炼及确定性供料 |
| S2 分阶段实验 r6 | `s2-production-phases.json`、`s2-phase-m1-plan.json`、`s2-phase-m2-plan.json` | A 持续供料并清空产物。B 在 11520 暂停供料，每 160 帧清空一次，12800 恢复。稳态 10640–11440，停料过渡 11520–12000，耗尽 12000–12800，恢复过渡 12800–12960，稳定恢复 12960–13760。两次 M2 后交错运行 A1,B1,A2,B2,A3,B3 六次 M1。 |
| S2 同步与延迟恢复 r7 | `s2-resume-sync-delayed.json`、`s2-resume-m1-plan.json`、`s2-resume-m2-plan.json` | 两组均在 11520 停料并保持清空。S 在 12800 全部恢复。D 在 12800 为 `((planetId+assemblerId)&1)==0` 组供料，12830 恢复另一组。两次均遍历记录全部受控熔炉，12830 不清空。前四段同 r6，稳定恢复为 12960–13920，共 960 帧。M2 从 10560 至 13920 每 160 帧检查一次。两次 M2 后按 S1,D1,D2,S2,S3,D3 运行六个 M1 进程。 |
| S3 小型和大型 | 在冻结 S0 的一次性副本上分别部署 1 套和 4 套[蓝图模块](blueprints/README.zh-CN.md)。齿轮线 214 个对象，10 炉配方 1 和 10 台配方 5。铜锭线 133 个对象，10 炉配方 3。电路线 117 个对象，8 台配方 50，两个单料箱供应混带，另有成品箱。两座星际站设为供需并预装有限物品和燃料。`s3-small-v5` 主档 `4e2272fc...c393bc` 共 557 个实体，103 上有 506 个。`s3-big-v2` 主档 `9e265731...24c1deb` 共 1949 个，103 上有 1898 个。 | 混合配方、规模、物料平衡、仓储及远程物流 |
| S4 | 固定世界和逻辑帧，近地、远景、工厂运行中远行、103 → 211 → 103、星图与暂停 | 分离渲染、旅行、重访及暂停开销 |

`tests/Performance/Scenarios/S3BlueprintGenerator.cs` 使用 29659 实机核验的原型。物品 1001/1002 为铁矿和铜矿，1101/1104 为铁锭和铜锭，1201 为齿轮，1301 为电路板。配方为 1/3/5/50。建筑包括 2302 熔炉、2304 二级制造台、2003 三级带、2013 三级分拣器、2101 小仓储、2201 电塔、2210 人造恒星、2104 星际站和 2212 卫星配电站。禁用监测器生成或销毁货物。只在准备夹具时预装原料和燃料，稳态采样中不改写设备。

## 探针模式

- **M0** 只记录相邻完整帧间隔及逻辑帧增量。除确定性供料外不补丁 LogicFrame，关闭 CPU 分析及原生计数器。
- **M1** 增加每逻辑帧的主线程、工作线程原生任务跨度和墙钟时间、间隔至少 0.5 秒的进程资源采样及读写档耗时。独立记录计数器频率。
- **M2** 增加所有已加载工厂的检查点扫描，小规模时记录设备明细。CSV 包括箱站库存、供电与生产汇总，同时核验主副档和冷载指纹。不得将该模式当作真实帧率。
- **独立诊断组** 仅专门编译的诊断探针接受 `probe-config.ini` 中的 `diagnosticSmeltConflict=1`、`disableNativeCounters=1`、`disableMetricRead=1`、`disableResources=1`。第一项以探针自己的空前缀挂接 `GameLogic::_assembler_parallel`，使 `SingleInputSmelt` 回退。基线使用冻结核心，分析器仅对已启用的对应选项允许单变量例外。

## 命令

```powershell
# 只做预检，不启动 DSP
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan <plan.json> -PreflightOnly

# 依次执行计划，退出后保护配置 120 秒
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan <plan.json>

# 续跑并保留已有运行目录
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan <plan.json> -Resume

# 离线重算历史九进程并运行模拟测试
python tests/Performance/Analysis/perf115_analysis.py history --runs <tour-runs-dir> --output history.json
python -m unittest discover -s tests/Performance/Tests
dotnet run --project tests/Performance/Tests/ProbeTests.csproj -c Release
```

## 编译探针

```powershell
dotnet build tests/Performance/Probe/TitanWorlds.PerformanceProbe.csproj -c Release `
  -p:GameCopy=<isolated-game-copy> -p:OutputPath=<isolated-root>/build/probe29659/
```

引用使用 `Private=false`，不会向输出目录复制游戏或产品 DLL。
