# Titan Worlds 正式发布与复验

[English](thunderstore-cli.md) · **简体中文**

发布目标为 [GitHub Releases](https://github.com/TomSunSoya/TitanWorlds/releases) 和 [Thunderstore 的 DSP 社区](https://thunderstore.io/c/dyson-sphere-program/p/TomSunSoya/TitanWorlds/)。每版只接受一份已验收的 `dist/TitanWorlds.zip`。先在 GitHub 公开发布，匿名下载校验成功后才允许使用 `tcli` 上传。没有跳过 GitHub 的开关或网页上传步骤。

## 准备候选包

在 `TomSunSoya/TitanWorlds` 公开检出根目录操作。使用 PowerShell 7.2+ 和 Python 3.11+ 的标准库。正式发布另需可推送标签的 Git、已登录的 GitHub CLI 和 Thunderstore CLI。1.1.1 实测使用 tcli 0.2.4。

1. 同步 `manifest.json` 和 `src/Plugin/TitanWorldsPlugin.cs`。更新根目录及 `packaging/` 的两版 README。在 `CHANGELOG.md` 和 `CHANGELOG.zh-CN.md` 使用相同的 `## X.Y.Z (日期)` 标题，各自填写非空的英文和中文说明。脚本将按英文、中文顺序生成 GitHub 发行说明。截图使用本仓库固定版本标签的 Raw GitHub Markdown 链接，未变化的图片可复用旧标签。
2. 按 [README 的构建步骤](../../README.zh-CN.md)执行离线测试和打包，使用隔离游戏副本验收 ZIP 内的 DLL。最终包只含 `manifest.json`、`README.md`、`icon.png` 和 `BepInEx/plugins/TitanWorlds.dll`。执行下方命令并将 SHA-256 记入验收记录。包变更后重新验收。
3. 核对 PR 最新提交的 `Portable validation`、`Codex review` 和 `Maintainer approval`，确认 [Codex 检查](../../CONTRIBUTING.zh-CN.md) 通过且无未解决问题，外部 PR 还须获得仓库所有者批准。提交候选包、变更记录、截图和验收范围给维护者。合并、打标签、公开发布均需本版授权。

```powershell
python -B -m unittest discover -s .github/scripts
./scripts/Publish-TitanWorlds.ps1
```

无参数模式只检查本地文件、版本、依赖、打包输入与哈希。无需令牌，不联网，不重建 ZIP。

## 正式发布

获授权后合并 PR，确认合并提交的 CI 通过。新版本在干净的合并提交上执行，脚本自行核对远端 `main`。首次安装可使用 `dotnet tool install --global tcli`。使用团队 TomSunSoya 的服务账号令牌。脚本先使用进程级 `TCLI_AUTH_TOKEN`，再尝试 Windows 用户级环境变量。已配置时无需再输入。禁止向聊天、命令行参数、TOML 或日志粘贴令牌。

```powershell
git fetch origin main --tags
git switch --detach origin/main
$accepted = Read-Host '粘贴验收记录里的 ZIP SHA-256'
./scripts/Publish-TitanWorlds.ps1 -Publish -ExpectedSha256 $accepted
```

脚本不合并 PR。不要在发布时从当前磁盘临时计算哈希代替验收记录。脚本按下面的顺序执行。

1. 比对验收哈希，固定一份字节相同的临时 ZIP。核对公开仓库、合并提交与版本，创建并推送注释标签 `vX.Y.Z`，检查截图。现有标签必须指向预期提交，绝不覆盖。
2. 用 `gh release create --verify-tag --latest` 发布正式版本并附上 ZIP。若已发布，复用原 Release。匿名校验正式状态、发布地址、标签对应提交、附件名、大小和 GitHub SHA-256，再实际下载附件核对大小和 SHA-256。失败时不访问 Thunderstore 发布接口。
3. 查询 Thunderstore 当前版本和指定版本。版本已存在则只复验。新版本使用临时 TOML，固定团队、包名、版本、`dyson-sphere-program` 和 `environment`、`quality-of-life`、`resources`。脚本执行 `tcli publish --repository https://thunderstore.io --config-path … --file …`。tcli 0.2.4 的 `--file` 与 `--package-version` 互斥。不要使用 CLI 默认示例分类。
4. 轮询公开 API，确认目标版本已启用且为最新，核对社区和分类，重新下载 ZIP 并检查页面版本与中文显示。脚本还会核对两站的发布时间顺序。全部通过后写入本地 `dist/release/vX.Y.Z/distribution-proof.json`，包含提交、链接、发布时间、大小和哈希。CLI 返回成功本身不足以宣布上线。

## 只读复验与故障恢复

```powershell
./scripts/Publish-TitanWorlds.ps1 -Verify
```

`-Verify` 不推送、不上传、不需要令牌。它用当前包重新核对两站，并在成功后刷新本地验证记录。也可以传入 `-ExpectedSha256` 锁定验收包。此检查针对当前应上线的最新版本。

- GitHub 发布前出错时修正原因，在相同提交上继续。发现冲突标签、草稿、预发布或附件不符时先核实，禁止强推或覆盖。
- GitHub 已发布但尚未提交 Thunderstore 时，保留原 ZIP。在原发布提交上重新执行已授权的发布命令，脚本会重新下载并验证 GitHub 附件。若 `main` 已前进，先更新远端引用并检出该版本的标签提交。
- 调用 `tcli` 前，脚本会独占创建 `dist/release/vX.Y.Z/thunderstore.attempt`。异常退出、超时、索引延迟或页面异常都要先运行 `-Verify`。记录只在当前检出中有效，禁止清空目录、换检出并行上传或盲目重试。只有维护者查明服务端未收到且没有待处理提交后，才可归档该次尝试记录并重新执行已授权命令。
- 两边哈希不一致时停止，保留日志和原始验收包。确认已公开的包有误时使用新版本修复，不覆盖已发版本。
