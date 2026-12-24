# 贡献指南 / Contributing to Titan Worlds

感谢你参与 Titan Worlds！欢迎使用中文或英文提交 Issue 和 Pull Request（PR）。
Thank you for contributing to Titan Worlds! Issues and pull requests (PRs) are welcome in Chinese or English.

## 开始之前 / Before you start

- 阅读 [README.md](README.md) 中的功能、兼容性和源码构建说明，以及 [AGENTS.md](AGENTS.md) 中的开发、回归和发布约定。
  Read [README.md](README.md) for features, compatibility and build instructions, and [AGENTS.md](AGENTS.md) for development, regression and release conventions.
- 先搜索 [现有 Issue](https://github.com/TomSunSoya/TitanWorlds/issues) 和 [PR](https://github.com/TomSunSoya/TitanWorlds/pulls)，避免重复工作。缺陷修复、测试、翻译、文档和性能优化均欢迎。
  Search [existing issues](https://github.com/TomSunSoya/TitanWorlds/issues) and [PRs](https://github.com/TomSunSoya/TitanWorlds/pulls) first to avoid duplicate work. Bug fixes, tests, translations, documentation and performance improvements are welcome.
- 对新的游戏机制、多人联机支持、公共 API、存档格式或大范围架构变更，建议先开 Issue 或在已有讨论中说明设计、兼容性和测试方案，以便确认范围。
  For new gameplay mechanics, multiplayer support, public APIs, save formats or large architectural changes, please discuss the design, compatibility and test plan in an issue or an existing discussion before substantial implementation.
- 社区贡献由维护者根据项目方向、兼容性、质量和维护成本决定是否合并；提交 PR 不代表承诺接纳或发布。
  Maintainers decide whether to merge contributions based on project direction, compatibility, quality and maintenance cost. Opening a PR does not guarantee acceptance or release.

## 开发环境 / Development environment

公共 CI 使用 .NET 10 SDK 和 Python 3。完整插件编译还需要 PowerShell、本地 DSP 游戏副本和 BepInEx 5.4.17 的 `BepInEx/core` 目录；请参考 README 的构建说明及受支持的 DSP 版本。
Public CI uses the .NET 10 SDK and Python 3. Building the full plugin also requires PowerShell, a local copy of DSP and the `BepInEx/core` directory from BepInEx 5.4.17. See the build instructions and supported DSP builds in the README.

Fork 仓库，从最新的 `main` 创建分支。为功能、修复、文档分别使用例如 `feat/...`、`fix/...`、`docs/...` 的清晰名称。
Fork the repository and create a branch from the latest `main`. Use descriptive branch names such as `feat/...`, `fix/...` or `docs/...`.

```powershell
git switch main
git pull --ff-only https://github.com/TomSunSoya/TitanWorlds.git main
git switch -c fix/your-change
```

单独运行公共 CI 的测试，无需 DSP 游戏程序集：
Run the public CI tests independently; they do not require DSP game assemblies:

```sh
dotnet run --project tests/Portable --configuration Release
python3 -m unittest discover -s .github/scripts
```

涉及游戏行为的改动应根据 README 编译插件和 Validation 项目，并使用隔离的游戏副本、文档目录和测试存档实机验证。禁止修改或提交原始游戏程序集、专有游戏资产、真实存档、发布令牌或其他敏感数据。
For changes affecting gameplay, build the plugin and Validation project as described in the README, then verify in isolated game copies, document folders and test saves. Do not modify or commit original game assemblies, proprietary game assets, real saves, release tokens or other sensitive data.

## 代码及兼容性 / Code and compatibility

- 保持现有 C# 9、`netstandard2.1` 插件目标和项目结构。遵守 [.editorconfig](.editorconfig)，遵循邻近代码风格；不要在功能改动中顺带重排或格式化无关代码。
  Keep the existing C# 9, `netstandard2.1` plugin target and project structure. Follow [.editorconfig](.editorconfig) and the surrounding code style; avoid unrelated rearrangement or reformatting.
- 尽量将可独立测试的模型和生成逻辑与 DSP/Harmony 集成分开。涉及原版方法、补丁顺序或性能快路径时，说明受影响的游戏构建和兼容性边界。
  Keep independently testable models and generation logic separate from DSP/Harmony integration where practical. For changes to native game methods, patch order or performance fast paths, explain the affected game builds and compatibility boundaries.
- 保护旧存档、确定性生成、版本化生成契约以及主档与副档配对。新增格式或行为时，应明确迁移和旧档兼容策略，不要静默改变已有世界。
  Preserve older saves, deterministic generation, versioned generation contracts and save/sidecar pairing. Explain the migration and backward-compatibility strategy for new formats or behavior; do not silently change existing worlds.
- 修复缺陷时尽量增加能复现原问题的回归测试。性能改动应报告可复现的对照条件与实测结果，并保持原有模拟语义。未验证的游戏版本或 Mod 组合应明确标注。
  Where practical, add a regression test that reproduces the original defect. For performance changes, provide reproducible comparison conditions and measured results while preserving simulation semantics. Explicitly identify unverified game versions or mod combinations.
- AI 辅助开发同样需要满足这些质量要求。贡献者应理解提交内容、核实来源并如实报告实际执行的测试。
  AI-assisted development is subject to the same quality requirements. Contributors should understand what they submit, verify its provenance and accurately report the tests they actually ran.

## 提交与审核 / Submitting and reviewing a PR

1. 保持每个 PR 的范围明确，使用有意义的提交说明，并将相关测试随改动一起提交。
   Keep each PR focused, use meaningful commit messages, and include relevant tests with the change.
2. 向 `main` 发起 PR，使用 [PR 模板](.github/PULL_REQUEST_TEMPLATE.md) 说明目的、改动、实际测试结果、尚未验证的范围及兼容性影响；如有相关 Issue，请附链接。
   Open a PR against `main` and use the [PR template](.github/PULL_REQUEST_TEMPLATE.md) to describe the purpose, changes, actual test results, unverified areas and compatibility impact. Link related issues when applicable.
3. 最新提交必须通过 `Portable validation` 和 `Codex review`（审查完成且零问题）。根据审核反馈更新代码；更新提交后需重新检查。公共 CI 通过不代表完整游戏环境已验收。
   The latest commit must pass `Portable validation` and `Codex review` (completed with zero findings). Address review feedback and recheck after updating the commit. Passing public CI does not establish full in-game acceptance.
4. 外部 PR 还需 TomSunSoya 在最新提交上选择 **Approve**，才能通过 `Maintainer approval`。推送新提交后需重新批准。普通评论和其他账号的批准均不计入。
   External PRs also need TomSunSoya to select **Approve** on the latest commit for `Maintainer approval` to pass. New commits require fresh approval. Comments and approvals from other accounts do not count.
5. 正式版本由维护者另行授权和发布。普通贡献无需自行修改发行版本号、创建发布标签或上传 Thunderstore。
   Official releases are separately authorized and published by maintainers. Ordinary contributions do not require changing the release version, creating release tags or uploading to Thunderstore.

## 许可证 / License

Titan Worlds 使用 [MIT License](LICENSE)。请仅提交你有权按该许可证贡献的代码、文档和其他材料；包含第三方内容时注明来源，并保留其适用的版权和许可声明。
Titan Worlds uses the [MIT License](LICENSE). Submit only code, documentation and other material you are entitled to contribute under that license. Identify third-party content and preserve its applicable copyright and license notices.
