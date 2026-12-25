# 贡献指南

[English](CONTRIBUTING.md) · **简体中文**

感谢你参与 Titan Worlds！欢迎使用中文或英文提交 Issue 和 Pull Request（PR）。

## 开始之前

- 阅读 [项目说明](README.zh-CN.md) 中的功能、兼容性和源码构建说明，以及 [开发约定](AGENTS.zh-CN.md) 中的开发、回归和发布约定。
- 先搜索 [现有 Issue](https://github.com/TomSunSoya/TitanWorlds/issues) 和 [PR](https://github.com/TomSunSoya/TitanWorlds/pulls)，避免重复工作。缺陷修复、测试、翻译、文档和性能优化均欢迎。
- 对新的游戏机制、多人联机支持、公共 API、存档格式或大范围架构变更，建议先开 Issue 或在已有讨论中说明设计、兼容性和测试方案，以便确认范围。
- 社区贡献由维护者根据项目方向、兼容性、质量和维护成本决定是否合并；提交 PR 不代表承诺接纳或发布。

## 文档与翻译

英文使用默认文件名，简体中文使用同目录下的 `*.zh-CN.md`。修改指南时同步两版的操作步骤、示例和链接，保留原始验收记录和测试夹具。参见[界面设计](docs/architecture/ui-redesign-requirements.zh-CN.md)、[冶炼与存档](docs/architecture/1.1.5-performance.zh-CN.md)、[性能工具](tests/Performance/README.zh-CN.md)和[发布指南](docs/release/thunderstore-cli.zh-CN.md)。

## 开发环境

公共 CI 使用 .NET 10 SDK 和 Python 3。完整插件编译还需要 PowerShell、本地 DSP 游戏副本和 BepInEx 5.4.17 的 `BepInEx/core` 目录；请参考 README 的构建说明及受支持的 DSP 版本。

Fork 仓库，从最新的 `main` 创建分支。为功能、修复、文档分别使用例如 `feat/...`、`bugfix/...`、`dev/...` 的清晰名称。

```powershell
git switch main
git pull --ff-only https://github.com/TomSunSoya/TitanWorlds.git main
git switch -c bugfix/your-change
```

单独运行公共 CI 的测试，无需 DSP 游戏程序集：

```sh
dotnet run --project tests/Portable --configuration Release
python3 -m unittest discover -s .github/scripts
```

涉及游戏行为的改动应根据 README 编译插件和 Validation 项目，并使用隔离的游戏副本、文档目录和测试存档实机验证。禁止修改或提交原始游戏程序集、专有游戏资产、真实存档、发布令牌或其他敏感数据。

## 代码及兼容性

- 保持现有 C# 9、`netstandard2.1` 插件目标和项目结构。遵守 [.editorconfig](.editorconfig)，遵循邻近代码风格；不要在功能改动中顺带重排或格式化无关代码。
- 尽量将可独立测试的模型和生成逻辑与 DSP/Harmony 集成分开。涉及原版方法、补丁顺序或性能快路径时，说明受影响的游戏构建和兼容性边界。
- 保护旧存档、确定性生成、版本化生成契约以及主档与副档配对。新增格式或行为时，应明确迁移和旧档兼容策略，不要静默改变已有世界。
- 修复缺陷时尽量增加能复现原问题的回归测试。性能改动应报告可复现的对照条件与实测结果，并保持原有模拟语义。未验证的游戏版本或 Mod 组合应明确标注。
- AI 辅助开发同样需要满足这些质量要求。贡献者应理解提交内容、核实来源并如实报告实际执行的测试。

## 提交与审核

1. 保持每个 PR 的范围明确，使用有意义的提交说明，并将相关测试随改动一起提交。
2. 向 `main` 发起 PR（可在创建链接中加上 `template=zh-CN.md` 参数），使用 [PR 模板](.github/PULL_REQUEST_TEMPLATE/zh-CN.md) 说明目的、改动、实际测试结果、尚未验证的范围及兼容性影响；如有相关 Issue，请附链接。
3. 最新提交必须通过 `Portable validation` 和 `Codex review`。Codex 必须完成对该提交的审核，且没有未解决的问题。如果摘要仍记录着问题，还须有 Codex 官方应用针对该提交发出的无重大问题回执，回执时间须晚于同一提交上所有 Codex 正式评审。仅标记讨论已解决不能通过检查。根据审核反馈更新代码；更新提交后需重新检查。公共 CI 通过不代表完整游戏环境已验收。
4. 外部 PR 还需 TomSunSoya 在最新提交上选择 **Approve**，才能通过 `Maintainer approval`。推送新提交后需重新批准。普通评论和其他账号的批准均不计入。
5. 正式版本由维护者另行授权和发布。普通贡献无需自行修改发行版本号、创建发布标签或上传 Thunderstore。

## 许可证

Titan Worlds 使用 [MIT License](LICENSE)。请仅提交你有权按该许可证贡献的代码、文档和其他材料；包含第三方内容时注明来源，并保留其适用的版权和许可声明。
