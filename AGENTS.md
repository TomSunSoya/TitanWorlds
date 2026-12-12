# Titan Worlds 发布约定

适用于 `TomSunSoya/TitanWorlds` 的每个正式版本。**先公开发布 GitHub Release，验证通过后才允许用 Thunderstore CLI 上传同一个 ZIP。** 禁止网页上传、单独调用 `tcli publish` 跳过检查，或把旧版的授权沿用到新版本。

1. 在本仓库更新版本、中英文变更记录和打包说明。运行离线测试，用隔离 DSP 副本验收打包后的插件，记录最终 `dist/TitanWorlds.zip` 的 SHA-256。保护原安装、真实存档和密钥。
2. 确认发布 PR 最新提交的 `Portable validation` 通过且 `Codex review` 零问题。获得本版发布授权后合并，核对合并后的 CI，使用干净的公开 `main` 提交。脚本不合并 PR。
3. 统一入口为 [scripts/Publish-TitanWorlds.ps1](scripts/Publish-TitanWorlds.ps1)。默认仅离线检查，`-Verify` 只读复验。仅获授权后使用 `-Publish -ExpectedSha256 <验收时记录的哈希>`。禁止在发布阶段重新打包。
4. 脚本先推送注释标签并创建正式 GitHub Release，再匿名核对标签、提交、截图、附件大小、摘要和实际下载哈希。任一步失败都停止。通过后才可调用 `tcli`。令牌来自 `TCLI_AUTH_TOKEN`，禁止打印、写入文件或放进命令行参数。
5. 两站公开下载都与验收包一致，且 DSP 社区、分类和页面复验通过，才能报告发布完成。上传超时、失败或暂未可见时先用 `-Verify`，保留提交记录，禁止盲目重传或移动标签。详见[发布与恢复步骤](docs/release/thunderstore-cli.md)。

修改发布逻辑时执行 `python -B -m unittest discover -s .github/scripts`。测试只用模拟服务，禁止用正式上传测试脚本。
