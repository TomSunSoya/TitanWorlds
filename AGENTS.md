# Titan Worlds 发布约定 / Titan Worlds Release Conventions

适用于 `TomSunSoya/TitanWorlds` 的每个正式版本。**先公开发布 GitHub Release，验证通过后才允许用 Thunderstore CLI 上传同一个 ZIP。** 禁止网页上传、单独调用 `tcli publish` 跳过检查，或把旧版的授权沿用到新版本。

These apply to every official release of `TomSunSoya/TitanWorlds`. **Publish the GitHub Release first; only after it passes verification may the same ZIP be uploaded with the Thunderstore CLI.** Uploading through the web page, calling `tcli publish` on its own to skip the checks, or reusing the authorization of an older version for a new version is forbidden.

1. 在本仓库更新版本、中英文变更记录和打包说明。运行离线测试，用隔离 DSP 副本验收打包后的插件，记录最终 `dist/TitanWorlds.zip` 的 SHA-256。保护原安装、真实存档和密钥。
   Update the version, the bilingual changelog and the packaging notes in this repository. Run the offline tests, accept the packaged plugin in an isolated DSP copy, and record the SHA-256 of the final `dist/TitanWorlds.zip`. Protect the original installation, real saves and secrets.
2. 确认发布 PR 最新提交的 `Portable validation` 通过且 `Codex review` 零问题。获得本版发布授权后合并，核对合并后的 CI，使用干净的公开 `main` 提交。脚本不合并 PR。
   Confirm that `Portable validation` passes on the latest commit of the release PR and that `Codex review` reports zero issues. After the authorization for this release is obtained, merge, check the CI after the merge, and use a clean public `main` commit. The script does not merge PRs.
3. 统一入口为 [scripts/Publish-TitanWorlds.ps1](scripts/Publish-TitanWorlds.ps1)。默认仅离线检查，`-Verify` 只读复验。仅获授权后使用 `-Publish -ExpectedSha256 <验收时记录的哈希>`。禁止在发布阶段重新打包。
   The single entry point is [scripts/Publish-TitanWorlds.ps1](scripts/Publish-TitanWorlds.ps1). By default it only runs offline checks, and `-Verify` is a read-only re-verification. Use `-Publish -ExpectedSha256 <hash recorded at acceptance>` only after authorization. Repackaging during the publish stage is forbidden.
4. 脚本先推送注释标签并创建正式 GitHub Release，再匿名核对标签、提交、截图、附件大小、摘要和实际下载哈希。任一步失败都停止。通过后才可调用 `tcli`。令牌来自 `TCLI_AUTH_TOKEN`，禁止打印、写入文件或放进命令行参数。
   The script first pushes the annotated tag and creates the official GitHub Release, then anonymously verifies the tag, commit, screenshots, attachment size, digest and the actual download hash. Stop if any step fails. Only after they pass may `tcli` be called. The token comes from `TCLI_AUTH_TOKEN` and must never be printed, written to a file or put in command-line arguments.
5. 两站公开下载都与验收包一致，且 DSP 社区、分类和页面复验通过，才能报告发布完成。上传超时、失败或暂未可见时先用 `-Verify`，保留提交记录，禁止盲目重传或移动标签。详见[发布与恢复步骤](docs/release/thunderstore-cli.md)。
   Report the release as complete only when the public downloads of both sites match the accepted package and the DSP community, category and page re-verification pass. When an upload times out, fails or is not yet visible, run `-Verify` first, keep the commit records, and never blindly re-upload or move the tag. See the [release and recovery steps](docs/release/thunderstore-cli.md) for details.

修改发布逻辑时执行 `python -B -m unittest discover -s .github/scripts`。测试只用模拟服务，禁止用正式上传测试脚本。

When changing the release logic, run `python -B -m unittest discover -s .github/scripts`. The tests use only mock services; testing the script with an official upload is forbidden.

## 精简验收流程（默认执行，适用于后续所有版本）

**日常性能迭代以 20–40 分钟为预算，能提前结束就提前结束。** 同一问题的多次改码、重编译、换 DLL 和补测共用一次预算。下列专项清单和历史 NEXT.md 用于选取用例，不自动触发全量验收。

1. **先定范围。** 开始前列出改动、主要风险、要验证的指标、预计进程数和总耗时。计入启动、读档和退出保护。只测 Steam public 最新稳定版 DSP，旧档也在该版验证。
2. **日常只做针对性检查。** 纯文档改动只核对差异。代码改动先构建，跑受影响的离线用例。改存档时验证主副档、失败回滚和一次新进程读回。改生产时按相同逻辑帧核对产耗、库存与电力。性能修改先过正确性，再用一个代表性存档做一对同机、同设置的新旧插件对照。单对只作筛查。
3. **按异常补测。** 只有失败、临界或结果矛盾时才追加相关用例。明确退化就停止该方案，禁止靠重复取样稀释。保留已通过且未受影响的证据，注明构建、哈希与范围，不把旧包数据写成新包实测。
4. **到时收尾。** 预计会超过 40 分钟就不再开下一批，汇报已知结论、未测项和继续所需时间，等用户明确同意再延长。不得换批次、重启会话或拆分任务来重置预算。
5. **发布前集中验收一次。** 仅在用户明确进入发布验收且最终包已冻结后执行完整矩阵，包括历史档升级、兼容回退、干净安装和正式性能对照。修复后按影响范围补验。缺失的必要验证标为 NOT_RUN 或 BLOCKED，不得宣称整版通过。测试授权不包含发布。

保持隔离副本、一次性存档、真实文件清单和末次退出后至少 120 秒保护。未经授权不启动游戏。用户要求停止时立即停止本轮测试并完成保护，不自动恢复。禁止自动操作桌面、浏览器或模拟键鼠，不能用脚本绕过。需要界面的项目留给用户手动验收。

## 同系列兼容与独立回退 / Compatibility and fallback

- 保留 29151、29659 的完整身份记录（磁盘 SHA-256、内存 MVID、Unity 与运行时版本）和精确 `ExactBuildMatched` 语义。已知哈希配错另一已知 MVID、Unity 补丁或运行时版本时分类为矛盾并拒绝自动检测；跨大版本仍禁用。
- 七项性能优化（读档等待绘制、跨星系建模、小地图重复上传、首次落地模型上传、已铺平地表定位、单原料冶炼、增产目标判断）与中心多星物理组分别核验。以 `src/Compatibility/MethodFingerprint.cs` 对实际加载的方法体（替换元数据为完整签名、分支为指令位置，包含常量、调用顺序、局部类型、异常区与读写方式）和关键字段布局计算摘要；`VerifiedFeatureProfiles.cs` 由 `tests/Tools/MethodProfileGenerator` 从两版原始程序集离线生成，只包含摘要与元数据，不分发原始指令。只能整组匹配一个已验证基线，禁止跨基线拼接局部通过。
- 自动检测通过的未验收构建可独立启用匹配组；增产目标判断保持原版。中心多星按 `legacy-flight` / `environment-damage` 变体成组识别；未验证时在新建/读档实例化前拦截依赖中心多星的世界，普通单星、旧档和虚拟锚点保持不变。不要将旧多星档改成单星或以重心替代成员。
- 可选补丁使用独立 Harmony owner（`OptionalPatchGroups.cs`）。只承认明确登记的本插件 owner，不能按前缀忽略其他插件；安装前后核验匹配/改写数与目标补丁，失败只回滚本组并核验无残留；读档前复查冲突与依赖摘要；重置、卸载和核心清理按逆序执行，无法证实清理时阻止进入扩展世界。热路径只读已发布世界状态，不做反射、哈希或逐帧日志。
- 不新增存档字段，不改生成契约、星系布局、矿点、出生星或旧档迁移；保留主副档全量 SHA-256、事务与回滚。`GalaxySetupPanel`、主菜单与暂停菜单共用只读兼容性报告与本地诊断摘要复制，摘要不得包含用户名、存档名、种子、完整路径或配置内容。
- 日常修改兼容规则时先跑最新稳定版的 Compat 定向测试。发布验收再跑 Validation 默认组及 `--review-fixes`、`--p5-focused`、`--central-multi-star <候选 DLL SHA-256>`、`--ui-redesign`，以及 `ReleasePluginCompatibility` 三参数和四参数模式。`--compatibility` 只跑本轮专项。保留无有效证据零补丁、匹配零/多次、部分安装失败、卸载失败、二次安装、第三方冲突和跨基线对照。测试注入不进入发行版。

## 1.1.5 性能优化与验收 / Performance and verification

1.1.5 的[验收记录](docs/release/1.1.5-acceptance.md)涵盖 Windows 29659 的交互测试和定向非交互筛查。未做正式多轮性能对照。测试文件中的 baseline-1.1.4 是开发期对照，公开 1.1.4 为文档更新。

See the [1.1.5 test report](docs/release/1.1.5-acceptance.md) for interactive checks and targeted screening on Windows build 29659. The full multi-run benchmark was waived. The internal baseline-1.1.4 differs from the public documentation release.

- 2026-12-21 起只测 Steam public 最新稳定版。每轮核对已装、目标构建、原版程序集和隔离副本。新旧插件对照与历史档升级都使用这一构建。以下旧计划中的双版本要求由此取代，保留旧档、历史方法摘要和失配回退。
- 保存时的行星扫描锁由独立组 `GalaxySaveLock` 管理。只允许在本线程已准备的扩展世界事务中、扫描忙且当前银河与契约匹配时进入。使用原版锁，原版逐颗校验、读写和最终释放都不可省略。新组的初始基线仅来自 29659，其他构建按功能摘要和身份规则判定。桌面 CLR 不能读取扫描线程队列类型，使用游戏 Mono 和真实 Player 补足。

- 当前状态见 [1.1.5 验收](docs/release/1.1.5-acceptance.md)。候选 a1cd657 有供电冲突缺口，2ed5ad7 在英文实机上会保留中文入口，172bf8e 的 Mono 保存精度未通过，846be02 的元数据读取入口无法被 HarmonyX 2.5.5 观察。更换 DLL 时核对身份，只补测受影响的正确性和性能项目。不得在用户游戏期间运行 Player。
- 保存数值在最新稳定版 DSP 的 Mono 上往返核对。回归种子 4645，20 星系，大师模式单星上限 1，天体物理与战斗开启。天体 311 的轨道周期双精度位模式应为 `408E366F291E5C62`。保留原始契约摘要格式，事务通过读档解析和落盘字节校验后才能清理备份。
- 单原料冶炼组在两种工作循环共 11 处改写。安装前与读档前核对目标、UpdateNeeds、InternalUpdate、SetPCState、SetRequiredEnergy 和消费者布局。任一冲突整组回退，非扩展世界及非目标配方走原生路径。热路径从同一世界快照读取资格与触发状态。变更后按影响范围选取最新稳定版原生差分、布局失配和前装/后装 owner 回归。
- 新样本须核对主档 VFSAVE 写档版本、样本清单 writerBuild 和主副档哈希，禁止用世界契约代替写档来源。实机先完成等量校验再计时；发布验收缺少必要保存对照或其他必测项时，不得签字。版本性能与存档保护边界见 [架构说明](docs/architecture/1.1.5-performance.md)。
- 1 MiB 及以上的 P2 主档可与契约验证并行读取。后台只读已打开的主档。异常路径也需等待摘要任务退出再释放句柄、回滚和轮换。完整副档重新解析后须与本次已读回的契约逐项相同，包含浮点位型。不得跨事务缓存结果。

## 大档与加载性能回归 / Large Save and Loading Performance Regression

- 大档快路径仍需完整 SHA-256，禁止改成抽样、跳过配对或信任旧缓存。原生提供程序失败后从同一文件句柄开头重算，读写错误交给原有事务处理。运行 Portable 和 Validation 的 `--p5-focused`，覆盖跨块数据、文件损坏和回滚。
  The large-save fast path still needs the full SHA-256; changing it to sampling, skipping pairing or trusting an old cache is forbidden. When the native provider fails, recompute from the start of the same file handle and leave read and write errors to the existing transaction handling. Run `--p5-focused` of Portable and Validation, covering cross-chunk data, file corruption and rollback.
- `LoadingPerformance` 的 29151/29659 精确记录必须继续通过；自动检测通过的方法/布局匹配组按独立 owner 安装，未匹配项回退原版。修改检测字段或变换后需在隔离 Player 核对加载阶段、模型生命周期、首帧与画面；如实测不可用须在验收记录明确列为 NOT_RUN/BLOCKED。保留原生就绪与取消流程，不调整接缝分组大小。
  Preserve the known 29151 and 29659 identities. Enable each group only after verifying its method and layout profile. Check loading, model lifecycle and the first rendered frame in an isolated Player when changing these checks. Record missing evidence explicitly.
- 性能对照以[1.1.1 审计](docs/release/1.1.1-performance.md)为基线。用独立副本交替载入相同主副档，检查首帧、恢复绘制、实体与碰撞体、跨星系切换和新进程读回。分别记录原生写入和包含副档配对的完整耗时。
  Use the [1.1.1 audit](docs/release/1.1.1-performance.md) as the baseline for performance comparison. Load the same main save and sidecar alternately in separate copies, and check the first frame, resumed drawing, entities and colliders, cross-system switching and the read-back in a new process. Record the native write and the full time including sidecar pairing separately.
- [密集工厂复验](docs/release/1.1.2-pre-dense-factory.md)使用上一轮加载优化版作对照。修改首次贴地、冶炼或小地图时，检查裸矿和植被回退、同逻辑帧产耗与耗电、目标达成条件、真实 GPU 缓冲回读及同槽复用。不要以少算生产周期、降低检查频率或隐藏地图换取帧率。
  The [dense factory re-verification](docs/release/1.1.2-pre-dense-factory.md) uses the previous loading-optimized build as the comparison. When changing first paving, smelting or the minimap, check the bare-ore and vegetation fallback, production and power consumption within the same logic frame, the goal completion conditions, real GPU buffer read-back and reuse of the same slot. Do not gain frame rate by computing fewer production cycles, lowering the check frequency or hiding the map.

## 权重图回归 / Weight Chart Regression

刻度仅是编辑器显示状态，按权重组独立保留。不要用当前最高柱动态更新拖动刻度，不要将刻度写入配置或生成契约。调整权重控件后运行 `--ui-redesign`、`--natural-layout` 和[低权重实机用例](docs/release/1.1.2-pre-weight-scale.md)。

The scale is only an editor display state and is kept independently per weight group. Do not update the drag scale dynamically from the current highest bar, and do not write the scale into the configuration or the generation contract. After adjusting the weight controls, run `--ui-redesign`, `--natural-layout` and the [low-weight in-game case](docs/release/1.1.2-pre-weight-scale.md).

## 29659 环境伤害 / 29659 Environmental Damage

参见 [1.1.3 本地验收](docs/release/1.1.3-acceptance.md)。保留原生 `isEnvDamageMode` 与 `isDamageEnvMode` 的独立含义，均不写入星系生成契约。多星判定使用当前逻辑帧的真实成员位置、半径与相对速度，伤害来源仍采用系统宿主编号。空重心应无伤，成员覆盖重心时按成员结算。回归需包含无敌、低能量阈值、致密星、气巨星、关闭环境伤害和新进程读档。修改地基逻辑时另测 29659 的保留植被、邻格、花盆和矿点。

See the [1.1.3 local acceptance](docs/release/1.1.3-acceptance.md). Keep the separate meanings of the native `isEnvDamageMode` and `isDamageEnvMode`, and write neither into the galaxy generation contract. The multi-star decision uses the real member positions, radii and relative velocities of the current logic frame, and the damage source still uses the system host ID. An empty barycenter should inflict no damage, and when a member covers the barycenter the damage is settled per member. The regression must include invincibility, the low-energy threshold, compact stars, gas giants, environmental damage turned off, and loading a save in a new process. When changing the foundation logic, also test the retained vegetation, adjacent cells, flower pots and ore points of 29659.
