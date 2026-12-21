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

## 大档与加载性能回归 / Large Save and Loading Performance Regression

- 大档快路径仍需完整 SHA-256，禁止改成抽样、跳过配对或信任旧缓存。原生提供程序失败后从同一文件句柄开头重算，读写错误交给原有事务处理。运行 Portable 和 Validation 的 `--p5-focused`，覆盖跨块数据、文件损坏和回滚。
  The large-save fast path still needs the full SHA-256; changing it to sampling, skipping pairing or trusting an old cache is forbidden. When the native provider fails, recompute from the start of the same file handle and leave read and write errors to the existing transaction handling. Run `--p5-focused` of Portable and Validation, covering cross-chunk data, file corruption and rollback.
- `LoadingPerformance` 适用于精确匹配的 DSP 29659 与 29151 扩展世界。按同一版的磁盘 SHA-256、内存 MVID、Unity 与运行时版本成组核对，不接受跨版组合。增加支持的版本前需核对加载阶段、模型生命周期和实机画面。保留原生就绪与取消流程，不调整接缝分组大小。
  `LoadingPerformance` applies to the expanded worlds of exactly matching DSP 29659 and 29151. Check the on-disk SHA-256, in-memory MVID and the Unity and runtime versions together as a set of the same version; combinations across versions are not accepted. Before adding a supported version, check the loading stages, model lifecycle and real in-game visuals. Keep the native ready and cancel flows and do not change the seam group size.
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
