# Titan Worlds 发布约定

适用于 `TomSunSoya/TitanWorlds` 的每个正式版本。**先公开发布 GitHub Release，验证通过后才允许用 Thunderstore CLI 上传同一个 ZIP。** 禁止网页上传、单独调用 `tcli publish` 跳过检查，或把旧版的授权沿用到新版本。

1. 在本仓库更新版本、中英文变更记录和打包说明。运行离线测试，用隔离 DSP 副本验收打包后的插件，记录最终 `dist/TitanWorlds.zip` 的 SHA-256。保护原安装、真实存档和密钥。
2. 确认发布 PR 最新提交的 `Portable validation` 通过且 `Codex review` 零问题。获得本版发布授权后合并，核对合并后的 CI，使用干净的公开 `main` 提交。脚本不合并 PR。
3. 统一入口为 [scripts/Publish-TitanWorlds.ps1](scripts/Publish-TitanWorlds.ps1)。默认仅离线检查，`-Verify` 只读复验。仅获授权后使用 `-Publish -ExpectedSha256 <验收时记录的哈希>`。禁止在发布阶段重新打包。
4. 脚本先推送注释标签并创建正式 GitHub Release，再匿名核对标签、提交、截图、附件大小、摘要和实际下载哈希。任一步失败都停止。通过后才可调用 `tcli`。令牌来自 `TCLI_AUTH_TOKEN`，禁止打印、写入文件或放进命令行参数。
5. 两站公开下载都与验收包一致，且 DSP 社区、分类和页面复验通过，才能报告发布完成。上传超时、失败或暂未可见时先用 `-Verify`，保留提交记录，禁止盲目重传或移动标签。详见[发布与恢复步骤](docs/release/thunderstore-cli.md)。

修改发布逻辑时执行 `python -B -m unittest discover -s .github/scripts`。测试只用模拟服务，禁止用正式上传测试脚本。

## 大档与加载性能回归

- 大档快路径仍需完整 SHA-256，禁止改成抽样、跳过配对或信任旧缓存。原生提供程序失败后从同一文件句柄开头重算，读写错误交给原有事务处理。运行 Portable 和 Validation 的 `--p5-focused`，覆盖跨块数据、文件损坏和回滚。
- `LoadingPerformance` 适用于精确匹配的 DSP 29659 与 29151 扩展世界。按同一版的磁盘 SHA-256、内存 MVID、Unity 与运行时版本成组核对，不接受跨版组合。增加支持的版本前需核对加载阶段、模型生命周期和实机画面。保留原生就绪与取消流程，不调整接缝分组大小。
- 性能对照以[1.1.1 审计](docs/release/1.1.1-performance.md)为基线。用独立副本交替载入相同主副档，检查首帧、恢复绘制、实体与碰撞体、跨星系切换和新进程读回。分别记录原生写入和包含副档配对的完整耗时。
- [密集工厂复验](docs/release/1.1.2-pre-dense-factory.md)使用上一轮加载优化版作对照。修改首次贴地、冶炼或小地图时，检查裸矿和植被回退、同逻辑帧产耗与耗电、目标达成条件、真实 GPU 缓冲回读及同槽复用。不要以少算生产周期、降低检查频率或隐藏地图换取帧率。

## 权重图回归

刻度仅是编辑器显示状态，按权重组独立保留。不要用当前最高柱动态更新拖动刻度，不要将刻度写入配置或生成契约。调整权重控件后运行 `--ui-redesign`、`--natural-layout` 和[低权重实机用例](docs/release/1.1.2-pre-weight-scale.md)。

## 29659 环境伤害

参见 [1.1.3 本地验收](docs/release/1.1.3-acceptance.md)。保留原生 `isEnvDamageMode` 与 `isDamageEnvMode` 的独立含义，均不写入星系生成契约。多星判定使用当前逻辑帧的真实成员位置、半径与相对速度，伤害来源仍采用系统宿主编号。空重心应无伤，成员覆盖重心时按成员结算。回归需包含无敌、低能量阈值、致密星、气巨星、关闭环境伤害和新进程读档。修改地基逻辑时另测 29659 的保留植被、邻格、花盆和矿点。
