# Titan Worlds 1.1.5 性能工具

[English](README.md) · **简体中文**

第一阶段实验使用冻结的 1.1.4。完整版本对照分别固定产品身份。测试工具不进入发行包。参见[性能场景](Scenarios/README.zh-CN.md)及 [S3 蓝图](Scenarios/blueprints/README.zh-CN.md)。

## 1.1.5 最终复验

本候选的[最终协议](Scenarios/1.1.5-rc2/PROTOCOL.md)及[验收页](../../docs/release/1.1.5-acceptance.md)记录了本地 1.1.4 基线与 DLL `5cb076f1…b59a3` 的对照。[此前的存档安全实验](../../docs/release/evidence/1.1.5-rc/superseded-index.json)在 Unity Mono 上安装观察补丁失败。加载器改用普通异常处理，测量探针不变。[已撤回的本地化候选](../../docs/release/evidence/1.1.5-final/superseded-index.json)在 Mono 下可能为种子 4645 提交不可读的存档。回放在两版 DSP 核对该轨道周期的精确值，覆盖旧反例、原档和覆盖后的档案。另一个旧构建在英文界面保留了中文按钮。[独立进程索引](../../docs/release/evidence/1.1.5-recheck/superseded-index.json)收录该失败及作废的夹具尝试。已替换产品的计时不参与判定。

只读回放在公开仓库根目录使用 Python 3.11 或更高版本。准备私有最终验收目录、`dist` 下两份已核验部署文件和位于两者之外的新目录或空目录。命令不启动 DSP，也不访问发布服务。

```powershell
python -B tests/Performance/Analysis/verify_115_player.py --raw-root <final-campaign> --output <separate-directory>
```

从 1.1.5 交付检出执行。按归档输入提交逐个核对项目编译的 167 个 C# 文件、项目文件和两个构建打包脚本。仅这些文本输入为跨平台检出统一为 LF。验证器绑定初始协议及全部扩展，逐次对照启动前检查、退出、上传保护、原始文件和真实文件清单，再检查实物库存、场景控制、两条冷载路径及交互安装测试的输入输出。分别重算全窗口和相同逻辑帧统计。屏幕与剪贴板观察单列，游戏日志无法单独证明。缺失发布索引或证据不符将返回非零退出码。回放结果不授予发布权限。

## 1.1.5 供电修复历史复验

修复前末次测量属于 DLL `284f7b4a…72adb`。保留旧目录及计划原样。新输入见 [Scenarios/1.1.5-recheck](Scenarios/1.1.5-recheck/)。产品清单分别固定基线与候选，二者均绑定原 r9 探针，从实际载入的程序集读取版本。禁止复用旧 ID 和 RunId。M2 计划只做首次资格验证，不排期、启动或授权。

新隔离根目录的样本清单须含实际写档构建、主副档 SHA-256 及字节数。只有字节完全相同的文件才能复用样本条目。加载器在准备前读取 VFSAVE 头，复制后复核哈希。格式 7 的版本前有两个模式标志，格式 8 有三个。契约可能描述更早的银河。仅接受 29151 和 29659 写档，禁止用 29151 读取 29659 写出的存档。新保存的冷载来源须匹配该次运行的构建。单档离线检查使用 `python -B tests/Performance/Analysis/save_origin.py <sample.dsv> <reader-build>`。预检与获授权的后续运行都用 `-ProductManifest` 指向新的 tested-products.json，证据保留经审查的清单原件。驱动测试只用隐藏的 TWPerfTestStub 和模拟配置，不选择真实 Player。

完成 S2 配对后可使用 `--m2-only --evidence <m2-equivalence.json> --raw-root m2=<isolated-m2> --output <new-output>`。证据必须引用已提交计划和清单、真实报告指纹、回执、目录树哈希、匹配的 56 字段检查点行及两份产品身份。M2 无法单独确认发布资格。通过等量校验且保护结束后才可正式计时。全量回放核对双方身份及保护和计时的真实顺序。

提前声明完整矩阵。为每对绑定场景、模式、输出窗口及构建，存档输出槽分开，输入及模拟设置保持一致。保存检查的 `scenarios` 和 `mode` 必须覆盖计划中含实际保存的组。每个适用配对均须具备必测指标。只有整组不适用才可设 `required: false` 并提供 `notApplicableReason`，部分缺失即失败。无保存的模拟夹具不能确认发布资格。分别记录 `originalPlanCoverage`、`validatedSubsets` 和 `releaseStatus`。显式排除项仅供诊断。回放通过后仍须独立审查。

## 目录

| 路径 | 用途 |
| --- | --- |
| `Probe/` | 独立的 BepInEx/Harmony 探针 `local.perf115.probe`，针对每个隔离游戏构建编译，生产项目不引用。 |
| `Probe/Pure/ProbeCore.cs` | 与 .NET 模拟测试共享的无依赖统计、供料计划和失败分类。 |
| `Scenarios/` | 场景定义、S3 蓝图生成器、冻结蓝图及哈希、运行说明。 |
| `Analysis/perf115_analysis.py` | Python 3 标准库离线分析器，导入历史九进程、校验与汇总、比较并输出 Markdown/JSON，无需游戏。 |
| `Tests/test_analysis.py` | Python 模拟测试，覆盖统计、错误识别、状态隔离、汇总、比较和历史导入。 |
| `Tests/ProbeTests.csproj`、`ProbeTests.cs` | .NET 模拟测试，覆盖探针计算、供料和状态规则。 |
| `../../scripts/Run-Performance.ps1` | 计划驱动，支持纯预检、唯一 RunId、串行执行、超时、取消、配置只读保护、退出保护和无覆盖续跑，写入外部 `process-resources.csv`。用 `parallelThreadCount` 和 `autoThreadStrategy` 设置隔离线程池，在 `identity.json` 记录 `actualWorkersAtMenu`。 |

## 分析命令

```powershell
# 重算历史 1.1.1、1.1.3、第 2 版和原版九进程数据
python tests/Performance/Analysis/perf115_analysis.py history `
  --runs <historical-runs-dir> --output <out>/history.json --markdown <out>/history.md `
  --published <1.1.4-r1.json> --independent <independent.json>

# 校验一个或多个新运行目录
python tests/Performance/Analysis/perf115_analysis.py validate --run <run-dir> [--run ...]

# 按构建、场景、模式和配置汇总
python tests/Performance/Analysis/perf115_analysis.py aggregate --run <run-dir> ... --output <out>/aggregate.json

# 比较两组（探针开销、分辨率等）
python tests/Performance/Analysis/perf115_analysis.py compare --a <run-dir> ... --b <run-dir> ... --output <out>/compare.json

# 按第 5 版修正表生成脱敏报告，r4 原件只读
python tests/Performance/Analysis/phase1_report.py `
  --root <r4-raw-root> --excluded <r4-raw-root>/excluded-runs.json `
  --plan <r4-raw-root>/plans/b1c.json --plan <r4-raw-root>/plans/b3b-save.json `
  --plan <r4-raw-root>/plans/b3b2-cold.json `
  --legacy-revalidation <r2-legacy-revalidation.json> --historical <r2-history-verify.json> `
  --probe-builds <r4-raw-root>/probe-builds-b1.json `
  --probe-builds <r4-raw-root>/probe-builds-b3save.json `
  --probe-builds <r4-raw-root>/probe-builds.json `
  --corrections docs/release/evidence/1.1.5-phase1-r4-corrections.json `
  --include-b-analysis `
  --evidence-out docs/release/evidence/1.1.5-phase1-performance.json `
  --markdown-out <out>/summary.md

# 离线回归测试
python -m unittest discover -s tests/Performance/Tests
dotnet run --project tests/Performance/Tests/ProbeTests.csproj -c Release
pwsh -NoProfile -File tests/Performance/Tests/test_driver_safety.ps1

# 第 7 版对 r6 的补充分析，只读保留的 r6 目录
python tests/Performance/Analysis/s2_phase_r7_supplement.py --root <r6-root> --experiment tests/Performance/Scenarios/s2-production-phases.json --out r6-supplement.json --markdown-out r6-supplement.md

# 第 7 版同步与延迟分组恢复，使用已获授权的隔离 r7 运行结果
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m2-plan.json -PreflightOnly
if ($LASTEXITCODE) { throw 'M2 preflight failed' }
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m1-plan.json -PreflightOnly
if ($LASTEXITCODE) { throw 'M1 preflight failed' }
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m2-plan.json
if ($LASTEXITCODE) { throw 'M2 batch failed' }
python tests/Performance/Analysis/s2_resume_compare.py --root <isolated-root> --experiment tests/Performance/Scenarios/s2-resume-sync-delayed.json --m2-only --expect-probe-sha <sha256> --out m2-gate.json --markdown-out m2-gate.md
if ($LASTEXITCODE) { throw 'M2 material or phase validation failed' }
# 仅 M2 成功允许计时，formalConclusion 仍为 false
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-resume-m1-plan.json
if ($LASTEXITCODE) { throw 'M1 batch failed' }
python tests/Performance/Analysis/s2_resume_compare.py --root <r7-root> --experiment tests/Performance/Scenarios/s2-resume-sync-delayed.json --out r7-resume.json --markdown-out r7-resume.md --expect-probe-sha <sha256>

# 第 6 版 S2 生产与暂停供料配对实验
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-phase-m2-plan.json -PreflightOnly
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-phase-m2-plan.json
./scripts/Run-Performance.ps1 -Root <isolated-root> -Plan tests/Performance/Scenarios/s2-phase-m1-plan.json
python tests/Performance/Analysis/s2_phase_compare.py --root <isolated-root> `
  --experiment tests/Performance/Scenarios/s2-production-phases.json `
  --expect-probe-sha <r6-probe-dll-sha256> `
  --out <out>/s2-phase-analysis.json --markdown-out <out>/s2-phase-analysis.md

# 第 7 版对冻结的第 6 版原始数据做补充重算
# 保留 r6 原始 JSON 和 Markdown，比较全窗口及排除供料邻帧的敏感性，
# 核对 P99、均值、最大值、阈值、尖峰帧映射和 M2 守恒
python tests/Performance/Analysis/s2_phase_r7_supplement.py `
  --root <r6-isolated-root> --experiment tests/Performance/Scenarios/s2-production-phases.json `
  --probe-sha 1788174da63a29c77f57ef38e40305f11332008acfbbc64deffc9a2f458b28f7 `
  --out <out>/r6-supplement.json --markdown-out <out>/r6-supplement.md
```

`phase1_report.py` 接受 `--corrections <json>`，应用已说明的排除原因修正，对照原始摘要检查 M2 检查点哈希，在脱敏证据中保留修正说明及无损核验范围。禁止修改原始 r4 目录。

第 5 版驱动安全测试模拟首次成功后第二次异常、运行间或进程内取消、进程仍存活时 `WaitForExit` 失败、延迟自然退出、退出记录写入失败、唯一保护回执写入前失败和之后末份回执写入失败。最后一种须保留批次错误。进程存活时禁止用当前时间代替退出时间，停止队列并保留 `batch.lock` 和配置只读保护，确认真实退出后再保护 120 秒。

分析器要求窗口时长为正，CSV 列准确，画面帧和逻辑帧连续一致，数量与增量匹配。核实隔离身份、产品与构建哈希、探针未触发功能回退或修改受保护方法、卸载无残留。同组身份必须一致，拒绝重复 RunId。核对预热边界、供料计划及上限、主副档哈希与长度、同帧冷载资格及逐行状态。一个进程内的窗口不能计作独立进程。P50 取中位数，偶数时取中间两值平均。P95/P99 取排序后第 ceil(p×N) 个样本。FPS 和 TPS 均按同一窗口内的计数除以实际秒数。

第 5 版严格规则适用于 `perf115-probe-1.1.0-r5`，保留的 r4 原始运行仍按 `perf115-probe-1.1.0-r4` 读取。

- 批次 PASS 要求预期 ID 集合非空且 `validRunIds == expectedRunIds`。计划内排除、目录缺失或为空、计划冲突、未申报运行及无对应项的排除均返回非零。允许有理由的计划外历史排除。
- 同帧冷载要求 saved、expected、ready、cold 及各行星 `Tick` 相同，行星集合非空、完整且唯一。要求 `sameTickCompared=true`、`sameTickStateMatches=true`，摘要非空且 expected、ready、continued 行完整。逐行重算实体、结构和连接指纹、库存、带、分拣器、设备缓存及周期延续量，精确比较 64 位 `TickCheckFingerprint`。独立 `cold-load-fingerprint.json` 须与报告一致。r5 冻结必须启用、生效，首尾跳过帧均完成从 `savedTick` 到 `savedTick+1` 的补偿。
- 普通 +1 帧观察在计划中标为 `coldLoadObservation=native-first-frame`，不冻结或补偿，记录加载后第一逻辑帧及随后的供电和寄存器瞬态。按 `native-first-frame-observation` 单列，不计入同帧通过。ready 只比静态计数和结构指纹，动态字段及 `expectedFingerprint` 各自对照行集。首帧行必须匹配首个逻辑帧并重算实体、供电和寄存器合计，冻结原始及补偿帧为空。同帧模式记录冻结生效、跳过及补偿数量、原始与补偿后帧。
- 启动、进程退出、保护回执按 RunId、PID、起止时间、相邻批次和配置状态串联，必填字段逐项比对。拒绝 `guard.error`、`cancelled`、保护失败及时间矛盾。身份须对应 RunId、构建、模式、场景、PID 和启动时间。`guardAudit` 列出全部启动，即使缺退出行也按 batchId 和路径关联回执，使错误和取消可见。退出记录须对应目录、启动和进程退出回执。未知退出、重复 PID、缺回执和计数不符均失败。历史缺失只标记，不重建。
- M2 逐项对照 `m2-checkpoints.csv`，两处均用严格十进制整数，核对 `scanMs` 有限值和零值约定。按扫描、行星、帧、阶段、种类、设备及实体关联 `m2-components.csv`。核对保存行结构与 `saved-fingerprint.json`。重算配方、活动、周期、时间、能量、非空的 1–8 槽数组、缓存及 `TickCheckFingerprint`，重算箱站槽位、订单和容量。检查报告与 CSV 的 `scan_ms` 约定、模式、资源可用性和覆盖、托管及 GC 对照、`process-resources.csv` 表头与值、计数间隙、线程边界启用数和样本数、额外长窗口与退出保护。计划和探针配置均拒绝 S2 的 `componentDetail`。

## 探针配置与输出

每次运行写入 `probe-config.ini`、`upload-guard.txt`，FIX 另有 `fixture-spec.ini` 和 `fixtures/`。读档前核实 16 个上传拦截桩生效、产品路径及哈希和版本、DSP 程序集磁盘哈希和 MVID、Unity/BepInEx 版本、隔离文档目录、帧缓冲大小、静音与禁止上传标志。

- `identity.json` 和 `run-probe-report.json` 记录状态、阶段、断言、测量、窗口、feedSummary、检查点与探针版本。FIX 可按需生成 `prefabs.json` 和 `inspect.json`。
- M0 仅含 `<window>.frames.csv` 和窗口摘要。
- M1 增加 `<window>.ticks.csv` 中的 wall_ms、15 项主线程及工作线程原生任务跨度和事件列，以及间隔至少 0.5 秒的 `<window>.resources.csv`。
- M2 再增加 `m2-scans.csv`（每检查点一次）、`m2-checkpoints.csv`（按 scan_id 引用扫描，含原始功率和乘 60 的 `*_w`、box_slots、全物品库存及设备缓存）、小规模的 `m2-components.csv`、保存时的 `saved-fingerprint.json` 和 `saved/`（保留检查点行）、冷载时的 `cold-load-fingerprint.json`（副档、哈希、字节和 ready 与继续状态）。
- 第 2 版使用统一探针 `perf115-probe-1.1.0-r2`，该轮两构建的 DLL 哈希相同。`diagnosticSmeltConflict=1` 模拟外部 owner，使 `GameLogic::_assembler_parallel` 的 `SingleInputSmelt` 回退。`disableNativeCounters=1`、`disableMetricRead=1`、`disableResources=1` 用于区分 M1 开销，基线省略这些键。驱动从 `setup/options-template.xml` 重建配置，写回并核实 `ParallelFramework` 的 `ParallelThreadCount` 和 `AutoThreadStrategy`（第 2 轮策略 1 的实测线程数符合请求）。探针在菜单、读档后和各窗口首中尾记录实际线程。禁用项以 false 或空白加原因表示。进程工作集与私有内存不可用时留空并带可用性标志，真实零值、托管与 GC 数据保留。
- 驱动约每 0.5 秒从外部采集 `process-resources.csv` 的 offset_ms、cpu_ms_total、working_set_bytes、private_bytes 和 peak_working_set_bytes，补充探针的托管、GC 和 CPU 样本。
- 探针只挂接 `GameLogic.LogicFrame` 和存读计时方法。受保护的产品冲突方法只审计。退出前移除观察器并记录 `TW_PERF_OBSERVERS_REMOVED`。

计时统一用单调 `System.Diagnostics.Stopwatch`，频率写入身份。原生任务使用单独核实的 `PerformanceCounter.Frequency`，本轮为 10 MHz。在原生返回边界记录逻辑帧耗时，后续供料、检查点、哈希、统计和写文件另记。样本预分配，窗口后写出，溢出即作废。M0 关闭 `PerformanceMonitor.CpuProfilerOn` 和 `DeepProfiler.watchEnabled`，M1/M2 打开以取得原生计数。

## 编译探针（第 7 版统一入口）

`perf115-probe-1.1.0-r7` 在 r6 基础上加入分组恢复。可选 `feedSplitTick` 是晚于 `feedResumeTick` 且避开供料周期的 64 位帧号，另有 `feedDelayedResume`。两组都在拆分帧遍历并记录全部受控熔炉，不清空产物。延迟模式按 `(planetId + assemblerId) % 2` 分组。恢复时只供偶数组并清空所有产物，拆分帧只供奇数组。S 在恢复时全部供料，仍进行同样的拆分遍历。记录增加 `supplyMode`、`supply-early+clear`、`supply-delayed-only`、`traverse-only`，逐组记录影响、活动、供料、清空、提供量、输出、周期及库存。M2 有两组各十桶的进度直方图，M1 留空。保留 r4/r5/r6 计划、报告和严格校验。参见 [r7 实机结果](../../docs/release/1.1.5-phase1-r7-player.md)中的冻结探针、实际批次顺序、库存与帧权重。Unity 在 `identity.json` 记录全屏模式，驱动在 `launch.json` 和 `options-readback.json` 记录线程策略。分析器逐项核对计划。无逻辑帧的画面帧延迟和时间归入下一逻辑帧，窗口末尾则归入末帧。

`Analysis/s2_resume_compare.py` 按实验组及 M1 进程核对分组周期、供料、清空及库存（每组设备数乘 16，共 31,881,632 个周期），检查 M2 拆分和稳定期直方图、检查点在制品进度。区分计时区间 `[12960,13920)` 与物料区间 `(12960,13920]`。S/D 的 M2 和 M1 均须有 2402 目标快照。无效 M1 不进入配对和峰值判断。分别报告 `INTERVENTION_NOT_ESTABLISHED`、干预成立但峰未拆分及峰已拆分。

`perf115-probe-1.1.0-r6` 保留 r5，增加 `feedStopTick`、`feedResumeTick`、`feedClearDuringPause` 及供料和清空动作数。S2 暂停时每 160 帧只清空。记录 `action`、`supplyEnabled`、`clearEnabled`、`suppliedAssemblers`、`suppliedChanged`、`clearedAssemblers`、`clearedNonZero`。目标快照含 `target2402`，收尾后也采集。r4/r5 原规范签名及严格验证保持不变，r4 的 21 次证据可逐字节再现。配对分析器为 `Analysis/s2_phase_compare.py`。

r7 S/D 使用冻结探针。后续冷载用 r8，在 ready 快照后安排一次性捕获，下一次 `GameLogic.LogicFrame` 结束后、探针供料前扫描，不改变时间。要求 `firstLogicTick == readyTick + 1`，全部行匹配，r8 还须提供后置补丁捕获证据。更晚的帧即使两文件一致也不合格。

`perf115-probe-1.1.0-r5` 在 `freeze` 中记录 enabled、mode、engaged、skippedFrames、compensatedTicks 和原始与补偿帧。`coldLoadObservation=native-first-frame` 无冻结，捕获首逻辑帧和供电、寄存器瞬态。连接可能在一帧后变化，ready 只比静态结构。同帧运行按共享 `PerfStateRules` 判定 `sameTickCompared` 和 `sameTickStateMatches`，含 `TickCheckFingerprint`，之后离线复查。窗口、保存和冷载后将供料阶段重置为 `outside`，配置拒绝 S2 组件明细。r4 源码与运行仍属有效的第 4 版历史。

先提交探针源码，再用 `build_probe.ps1` 从干净工作区编译。脚本注入真实提交、确定性源码树 SHA-256（`probe-source-tree-v1`，相对路径使用斜线并排序，路径用 UTF-8 加 LF，文件内容统一 LF）、SDK 版本、依赖哈希和去路径构建参数。直接运行缺少这些属性的 `dotnet build` 会报错。

```powershell
tests/Performance/Probe/build_probe.ps1 `
  -GameCopy <clean-isolated-game-copy> -BuildId 29659 `
  -ProductDll <isolated-root>/samples/TitanWorlds-1.1.4.dll `
  -Output <isolated-root>/build/probe29659 `
  -ManifestPath <isolated-root>/probe-builds.json -BuildLabel primary
# 以 -BuildLabel rebuild 重建并比对 DLL SHA-256，29151 同样操作。
```

驱动读取 `<root>/probe-builds.json`，按清单中的独立重建标签核实探针哈希，在 `launch.json` 传递清单 SHA。计划签名和验证共享 `perf115_analysis.py` 的 `plan-signature` 和 `validate`，默认严格，历史证据需显式 `--allow-legacy`。

历史方案对 29151 和 29659 每个隔离副本各编译一次。必须显式指定 `GameCopy`。引用为 `Private=false`，输出不带游戏或产品程序集。诊断探针从相同源码启用可选诊断键，单独输出。基线使用冻结核心，每次运行在 `launch.json` 记录准确的探针 SHA-256。
