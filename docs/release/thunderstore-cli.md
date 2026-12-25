# Titan Worlds Official Release and Re-verification

**English** · [简体中文](thunderstore-cli.zh-CN.md)

The release targets are [GitHub Releases](https://github.com/TomSunSoya/TitanWorlds/releases) and the [DSP community on Thunderstore](https://thunderstore.io/c/dyson-sphere-program/p/TomSunSoya/TitanWorlds/). Each version accepts only one accepted `dist/TitanWorlds.zip`. Publish on GitHub first, and only after the anonymous download verification succeeds may `tcli` be used to upload. There is no switch to skip GitHub and no web upload step.

## Preparing the Candidate Package

Work in the root of the public checkout of `TomSunSoya/TitanWorlds`. Use PowerShell 7.2+ and the standard library of Python 3.11+. An official release also needs Git that can push tags, a logged-in GitHub CLI and the Thunderstore CLI. The 1.1.1 test used tcli 0.2.4.

1. Synchronize `manifest.json` and `src/Plugin/TitanWorldsPlugin.cs`. Update both languages of the root and package READMEs. Add matching `## X.Y.Z (date)` headings with nonempty entries to `CHANGELOG.md` and `CHANGELOG.zh-CN.md`. The script combines the English and Chinese entries in that order for GitHub Releases. Pin Markdown screenshots to this repository’s raw version-tag URLs. Unchanged images can use older tags.
2. Run the offline tests and packaging per the [build steps in the README](../../README.md), and accept the DLL inside the ZIP using an isolated game copy. The final package contains only `manifest.json`, `README.md`, `icon.png` and `BepInEx/plugins/TitanWorlds.dll`. Run the commands below and record the SHA-256 in the acceptance record. Re-accept after any change to the package.
3. Check `Portable validation`, `Codex review` and `Maintainer approval` on the latest PR commit. Confirm the [Codex check](../../CONTRIBUTING.md) passed with no unresolved findings and verify owner approval for external PRs. Submit the candidate package, the changelog, the screenshots and the acceptance scope to the maintainer. Merging, tagging and publishing all require authorization for this version.

```powershell
python -B -m unittest discover -s .github/scripts
./scripts/Publish-TitanWorlds.ps1
```

The no-argument mode only checks local files, version, dependencies, packaging inputs and hashes. It needs no token, does not go online and does not rebuild the ZIP.

## Official Release

After authorization, merge the PR and confirm that the CI of the merge commit passes. Run a new version on a clean merge commit; the script checks the remote `main` itself. For a first install, `dotnet tool install --global tcli` can be used. Use the service-account token of the team TomSunSoya. The script first uses the process-level `TCLI_AUTH_TOKEN` and then tries the Windows user-level environment variable. When it is configured, no further input is needed. Never paste the token into chat, command-line arguments, TOML or logs.

```powershell
git fetch origin main --tags
git switch --detach origin/main
$accepted = Read-Host 'Paste the accepted ZIP SHA-256'
./scripts/Publish-TitanWorlds.ps1 -Publish -ExpectedSha256 $accepted
```

The script does not merge PRs. Do not compute a hash from the current disk during release in place of the acceptance record. The prompt text in the code above reads "Paste the ZIP SHA-256 from the acceptance record". The script runs in the order below.

1. Compare the accepted hash and pin a temporary ZIP with identical bytes. Check the public repository, the merge commit and the version, create and push the annotated tag `vX.Y.Z`, and check the screenshots. An existing tag must point to the expected commit and is never overwritten.
2. Publish the official release with `gh release create --verify-tag --latest` and attach the ZIP. If it is already published, reuse the existing Release. Anonymously verify the official status, the release URL, the commit the tag points to, the attachment name, size and the GitHub SHA-256, then actually download the attachment and verify its size and SHA-256. On failure, the Thunderstore publish interface is not accessed.
3. Query the current version and the specified version on Thunderstore. If the version already exists, only re-verify. For a new version, a temporary TOML fixes the team, the package name, the version, `dyson-sphere-program` and `environment`, `quality-of-life`, `resources`. The script runs `tcli publish --repository https://thunderstore.io --config-path … --file …`. In tcli 0.2.4, `--file` and `--package-version` are mutually exclusive. Do not use the default example categories of the CLI.
4. Poll the public API to confirm that the target version is enabled and is the latest, check the community and categories, download the ZIP again and check the page version and the Chinese display. The script also checks the publish time order of the two sites. After everything passes, it writes `dist/release/vX.Y.Z/distribution-proof.json` locally, containing the commit, links, publish time, size and hashes. A success return from the CLI alone is not enough to declare the release live.

## Read-Only Re-verification and Failure Recovery

```powershell
./scripts/Publish-TitanWorlds.ps1 -Verify
```

`-Verify` does not push or upload and needs no token. It re-checks both sites with the current package and refreshes the local verification record after success. `-ExpectedSha256` can also be passed to pin the accepted package. This check targets the latest version that should currently be live.

- If an error occurs before the GitHub release, fix the cause and continue on the same commit. When a conflicting tag, a draft, a prerelease or a mismatched attachment is found, verify first, and never force-push or overwrite.
- When GitHub is already published but nothing has been submitted to Thunderstore, keep the original ZIP. Rerun the authorized publish command on the original release commit, and the script downloads and verifies the GitHub attachment again. If `main` has moved on, first update the remote refs and check out the tag commit of that version.
- Before calling `tcli`, the script exclusively creates `dist/release/vX.Y.Z/thunderstore.attempt`. After an abnormal exit, timeout, index delay or page anomaly, always run `-Verify` first. The record is valid only in the current checkout, and clearing the directory, switching checkouts to upload in parallel or retrying blindly is forbidden. Only after the maintainer has established that the server received nothing and no submission is pending may that attempt record be archived and the authorized command run again.
- Stop when the hashes on the two sites disagree, and keep the logs and the original accepted package. When a package already public is confirmed to be wrong, fix it with a new version and do not overwrite a released version.
