# Contributing to Titan Worlds

**English** · [简体中文](CONTRIBUTING.zh-CN.md)

Thank you for contributing to Titan Worlds! Issues and pull requests (PRs) are welcome in Chinese or English.

## Before you start

- Read [README.md](README.md) for features, compatibility and build instructions, and [AGENTS.md](AGENTS.md) for development, regression and release conventions.
- Search [existing issues](https://github.com/TomSunSoya/TitanWorlds/issues) and [PRs](https://github.com/TomSunSoya/TitanWorlds/pulls) first to avoid duplicate work. Bug fixes, tests, translations, documentation and performance improvements are welcome.
- For new gameplay mechanics, multiplayer support, public APIs, save formats or large architectural changes, please discuss the design, compatibility and test plan in an issue or an existing discussion before substantial implementation.
- Maintainers decide whether to merge contributions based on project direction, compatibility, quality and maintenance cost. Opening a PR does not guarantee acceptance or release.

## Documentation and translation

English uses the default filename. Simplified Chinese uses `*.zh-CN.md` in the same directory. Keep instructions, examples and links in sync. Preserve original acceptance evidence and test fixtures. See the [UI design](docs/architecture/ui-redesign-requirements.md), [smelting and saves](docs/architecture/1.1.5-performance.md), [performance tooling](tests/Performance/README.md) and [release guide](docs/release/thunderstore-cli.md).

## Development environment

Public CI uses the .NET 10 SDK and Python 3. Building the full plugin also requires PowerShell, a local copy of DSP and the `BepInEx/core` directory from BepInEx 5.4.17. See the build instructions and supported DSP builds in the README.

Fork the repository and create a branch from the latest `main`. Use descriptive branch names such as `feat/...`, `bugfix/...` or `dev/...`.

```powershell
git switch main
git pull --ff-only https://github.com/TomSunSoya/TitanWorlds.git main
git switch -c bugfix/your-change
```

Run the public CI tests independently; they do not require DSP game assemblies:

```sh
dotnet run --project tests/Portable --configuration Release
python3 -m unittest discover -s .github/scripts
```

For changes affecting gameplay, build the plugin and Validation project as described in the README, then verify in isolated game copies, document folders and test saves. Do not modify or commit original game assemblies, proprietary game assets, real saves, release tokens or other sensitive data.

## Code and compatibility

- Keep the existing C# 9, `netstandard2.1` plugin target and project structure. Follow [.editorconfig](.editorconfig) and the surrounding code style; avoid unrelated rearrangement or reformatting.
- Keep independently testable models and generation logic separate from DSP/Harmony integration where practical. For changes to native game methods, patch order or performance fast paths, explain the affected game builds and compatibility boundaries.
- Preserve older saves, deterministic generation, versioned generation contracts and save/sidecar pairing. Explain the migration and backward-compatibility strategy for new formats or behavior; do not silently change existing worlds.
- Where practical, add a regression test that reproduces the original defect. For performance changes, provide reproducible comparison conditions and measured results while preserving simulation semantics. Explicitly identify unverified game versions or mod combinations.
- AI-assisted development is subject to the same quality requirements. Contributors should understand what they submit, verify its provenance and accurately report the tests they actually ran.

## Submitting and reviewing a PR

1. Keep each PR focused, use meaningful commit messages, and include relevant tests with the change.
2. Open a PR against `main` and use the [PR template](.github/PULL_REQUEST_TEMPLATE.md) to describe the purpose, changes, actual test results, unverified areas and compatibility impact. Link related issues when applicable.
3. The latest commit must pass `Portable validation` and `Codex review`. Codex must finish reviewing that commit with no unresolved findings. If the summary still lists findings, the gate also requires a clean review receipt from the official Codex app for that commit, newer than any Codex review submitted on the same commit. Resolving threads alone cannot satisfy this check. Address review feedback and recheck after updating the commit. Passing public CI does not establish full in-game acceptance.
4. External PRs also need TomSunSoya to select **Approve** on the latest commit for `Maintainer approval` to pass. New commits require fresh approval. Comments and approvals from other accounts do not count.
5. Official releases are separately authorized and published by maintainers. Ordinary contributions do not require changing the release version, creating release tags or uploading to Thunderstore.

## License

Titan Worlds uses the [MIT License](LICENSE). Submit only code, documentation and other material you are entitled to contribute under that license. Identify third-party content and preserve its applicable copyright and license notices.
