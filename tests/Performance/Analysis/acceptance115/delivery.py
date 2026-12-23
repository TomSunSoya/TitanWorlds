"""Cross-check the installed files against the local release and original offline test logs."""

import hashlib
import json
from pathlib import PureWindowsPath
import re
from zipfile import ZipFile

from mixed_ledger import require
from .player import checked, load, normalized, sha
from .timing import CANDIDATE


BUILD_FILES = (
    "build/TitanWorlds.Build.csproj",
    "scripts/Build-TitanWorlds.ps1",
    "scripts/Package-TitanWorlds.ps1",
)
SOURCE_HASH = "0c8fcf8f3efffffc106cd0ef8012a2cdc75b00a4cf634ab614fcfef73f71504b"


def compiled_files(repo):
    """Match the project's src/**/*.cs wildcard, including untracked additions.

    Normalize only checkout line endings here. Package entries, assemblies
    and measurement inputs remain byte-for-byte comparisons.
    """
    paths = set(BUILD_FILES)
    paths.update(
        p.relative_to(repo).as_posix()
        for p in (repo / "src").rglob("*")
        if p.suffix.lower() == ".cs" and p.is_file()
    )
    return {
        name: hashlib.sha256(checked(repo, name).read_bytes().replace(b"\r\n", b"\n")).hexdigest()
        for name in sorted(paths)
    }


def check_source(repo, sc, ev):
    proof = load(ev / "compiled-inputs.json")
    product = load(sc / "tested-products.json")["products"][CANDIDATE]
    actual = compiled_files(repo)
    require(
        proof["sourceCommit"] == product["sourceCommit"]
        and proof["lineEndings"] == "LF"
        and proof["count"] == len(actual)
        and normalized(proof["files"]) == proof["sourceSha256"] == SOURCE_HASH,
        "changed source inventory",
    )
    require(proof["files"] == actual, "source differs from the tested build")
    return actual


def verify_package(repo, raw, sc, ev):
    check_source(repo, sc, ev)
    binding = load(sc / "tested-products.json")["products"][CANDIDATE]
    offline = load(ev / "independent-local.json")
    recorded = offline["release"]
    require(offline["inputsCommit"] == binding["sourceCommit"], "build mismatch")
    package = repo / "dist/TitanWorlds.zip"
    require(
        sha(package) == binding["zipSha256"] == recorded["sha256"]
        and package.stat().st_size == recorded["bytes"],
        "candidate ZIP changed",
    )
    names = {
        "BepInEx/plugins/TitanWorlds.dll": "dist/TitanWorlds/TitanWorlds.dll",
        "manifest.json": "manifest.json",
        "README.md": "packaging/README.md",
        "icon.png": "icon.png",
    }
    with ZipFile(package) as z:
        require(sorted(z.namelist()) == sorted(names), "wrong archive contents")
        for name, file in names.items():
            data = z.read(name)
            want = recorded["entries"][name]
            require(
                len(data) == want["bytes"]
                and hashlib.sha256(data).hexdigest() == want["sha256"]
                and (repo / file).read_bytes() == data,
                "archive entry changed " + name,
            )
        manifest = json.loads(z.read("manifest.json").decode("utf-8-sig"))
        require(
            manifest["version_number"] == binding["version"] == "1.1.5"
            and manifest["dependencies"] == ["xiaoye97-BepInEx-5.4.17"],
            "incorrect manifest",
        )
        icon = z.read("icon.png")
        require(
            icon[:8] == b"\x89PNG\r\n\x1a\n" and icon[16:24] == b"\x00\x00\x01\x00" * 2,
            "incorrect icon",
        )
    require(
        sha(repo / names["BepInEx/plugins/TitanWorlds.dll"]) == binding["dllSha256"], "wrong deployment"
    )
    for name, digest in offline["logs"].items():
        require(sha(checked(raw, name)) == digest, "offline log changed " + name)
    require(set(offline["builds"]) == {"29151", "29659"}, "missing validation build")
    for build, checks in offline["builds"].items():
        require(
            checks["independentDll"] == binding["dllSha256"]
            and checks["releaseCompatExit"] == dict(core=0, withPlugins=0)
            and checks["powerCases"] == 4,
            "offline binding or compatibility failure",
        )
        require(len(checks["validation"]) == 15, "missing validation suite")
        for group, count in checks["validation"].items():
            name = f"revalidation/{build}-{group}.log"
            require(
                name in offline["logs"]
                and count > 0
                and f"Validation tests: {count} passed, 0 failed."
                in checked(raw, name).read_text(encoding="utf-8-sig", errors="replace"),
                "test total mismatch " + name,
            )
    return dict(
        version=binding["version"],
        dll=binding["dllSha256"],
        zip=binding["zipSha256"],
        bytes=recorded["bytes"],
        sourceSha256=SOURCE_HASH,
        originalLogs=len(offline["logs"]),
        netPublish=False,
    )


def blocked_output_tests(raw):
    """Keep the failing input and the new runs separate from the frozen build logs."""
    logs = {}
    original = checked(raw, "review/paid1/red-ledger.log")
    text = original.read_text(encoding="utf-8-sig", errors="replace")
    require(
        "test_paid_batch_waits_for_output_then_settles_once" in text
        and "nonzero material residual at 120, item 1002: 1" in text
        and "FAILED (errors=1)" in text,
        "missing original blocked-batch counterexample",
    )
    for build in ("29151", "29659"):
        for name, count in (("default", 495), ("copper", 28)):
            path = checked(raw, f"review/paid2/{build}-{name}.log")
            text = path.read_text(encoding="utf-8-sig", errors="replace")
            require(
                "PASS a full iron or copper outlet retains one paid batch" in text
                and text.rstrip().endswith(f"Validation tests: {count} passed, 0 failed."),
                "missing native blocked-batch test",
            )
            logs[path.name] = dict(passed=count, sha256=sha(path))
    suite = checked(raw, "review/paid2/python.log")
    require(
        re.search(r"Ran 148 tests in [\d.]+s\s+OK\s*$", suite.read_text(encoding="utf-8-sig")),
        "missing ledger regression run",
    )
    return dict(counterexample=sha(original), validation=logs, python=dict(passed=148, sha256=sha(suite)))


def manager_receipts(raw, *, latest=False):
    summaries = []
    for path in sorted((raw / "cli/logs").glob("manager-*.json")):
        log = load(path)
        require(
            log["appDataRedirected"]
            and log["registeredHandlerUnchanged"]
            and log["existingProfileTreeUnchanged"]
            and log["profileContentsHashed"]
            and log["exitCode"] == 0
            and log["version"] == "3.2.21.0",
            "client isolation failure",
        )
        summaries.append({"name": path.name, "sha256": sha(path), "version": log["version"]})
        if latest:
            require(path.name == f"manager-{log['pid']}.json"
                    and log["sourceSha"] == "2BB1FC47E3A7D41B3876D8CC6F9C3DA7315AD0632C42F093F931506D66FAFE14",
                    "unexpected manager binary or receipt")
    # The stable import ran from first launch to both packages in one session.
    require(len(summaries) == (1 if latest else 2), "missing setup or import isolation check")
    return summaries


def pending_import(raw, release):
    """Prove only that a fresh isolated profile was opened and left empty.

    This cannot qualify the package or stand in for the client launch.
    """
    base = raw / "cli"
    logs = base / "logs"
    receipts = manager_receipts(raw)
    empty = checked(logs, "empty-profile.yml")
    require(
        empty.read_text(encoding="utf-8-sig").strip() == "[]"
        and not list(base.glob("*/*/*/launch.json"))
        and not list((base / "setup/guard-receipts").glob("*.json"))
        and not any((logs / name).exists() for name in (
            "import-proof.json", "installed-files.json", "local-only.yml", "mods-imported.yml",
            "local-mm-manifest.json", "changelog-check.json",
        )),
        "a missing, partial or attempted client launch cannot be recorded as an empty profile",
    )
    return dict(
        status="BLOCKED", reason="awaiting-install-confirmation",
        zip=release["sha256"], dll=release["entries"]["BepInEx/plugins/TitanWorlds.dll"]["sha256"],
        receipts=receipts, emptyProfileSha256=sha(empty),
        observations=sha(checked(raw, "analysis/cli-ui.md")),
    )


def verify_client_import(raw, entries, session, direct, *, latest=False):
    """Replay the 3.2.21 local import from receipts retained after profile cleanup."""
    logs = checked(raw, "cli/logs")
    proof = load(logs / "import-proof.json")
    installed = load(logs / "installed-files.json")
    build, rid, slot = ("29659", "stb-cli-client", "archive113") if latest else ("29151", "rcc-cli-client", "archive110")
    launch = load(checked(raw, f"cli/{build}/Clean/{rid}/launch.json"))
    reference = load(checked(raw, f"cli/setup/native-reference-{build}.json"))
    core = {
        path.split("/")[-1]: digest
        for path, digest in reference.items()
        if path.startswith("BepInEx/core/") and path.endswith(".dll")
    }
    expected = {path.split("/")[-1]: record for path, record in entries["entries"].items()}
    require(
        len(expected) == 4 and installed == expected
        and proof["sourceSha"] == entries["sha256"]
        and proof["plugin"] == installed["TitanWorlds.dll"]["sha256"] == launch["productSha256"]
        and proof["clientVersion"] == "3.2.21" and proof["fallbackEmpty"] is True
        and len(core) == 12 and core == proof["loader"],
        "client package or dependency changed",
    )
    args = launch["args"]
    game = PureWindowsPath(launch["exe"])
    target = game.parents[2] / (
        "manager/AppData/Roaming/r2modmanPlus-local/DysonSphereProgram/"
        "profiles/Default/BepInEx/core/BepInEx.Preloader.dll"
    )
    require(
        game.parts[-4:] == ("cli", build, "game", "DSPGAME.exe")
        and args[:4] == ["--doorstop-enable", "true", "--doorstop-target", f'"{target}"']
        and sum(s.startswith("--doorstop-") for s in args) == 2
        and session["client"] and not direct["client"]
        and launch["pid"] == session["pid"] != direct["pid"]
        and session["product"] == direct["product"] == "1.1.5"
        and session["slots"][slot] == direct["slots"][slot]
        and (direct["actions"].count(("Load", "20", "300", session["final"]["snapshot"])) == 2
             if latest else session["final"] == direct["final"])
        and session["slots"]["_lastexit_"]["contract"] == session["final"]["contract"]
        and session["slots"]["_lastexit_"]["version"] == "1.1.5",
        "wrong client launch or archive",
    )
    local = load(logs / "local-mm-manifest.json")
    single = (logs / "local-only.yml").read_text(encoding="utf-8-sig")
    both = (logs / "mods-imported.yml").read_text(encoding="utf-8-sig")
    # Compare this client's two literal exports. Do not interpret arbitrary YAML.
    require(
        local["enabled"] is True and local["displayName"] == "TitanWorlds"
        and local["versionNumber"] == dict(major=1, minor=1, patch=5)
        and local["dependencies"] == ["xiaoye97-BepInEx-5.4.17"]
        and proof["manifest"] == sha(logs / "mods-imported.yml")
        and single.startswith("- manifestVersion: 1\n  name: Unknown-TitanWorlds\n")
        and "  dependencies:\n    - xiaoye97-BepInEx-5.4.17\n" in single
        and "  versionNumber:\n    major: 1\n    minor: 1\n    patch: 5\n  enabled: true\n" in single
        and both.startswith(single + "- manifestVersion: 1\n  name: xiaoye97-BepInEx\n")
        and "  versionNumber:\n    major: 5\n    minor: 4\n    patch: 17\n  enabled: true\n" in both[len(single):]
        and len(re.findall(r"^- ", both, re.M)) == 2,
        "missing or incorrect r2modman dependency",
    )
    change = load(logs / "changelog-check.json")
    old_reason = "Native integrity mismatch (1); first: changelog.txt"
    if latest:
        require((logs / "empty-profile.yml").read_text(encoding="utf-8-sig").strip() == "[]",
                "manager profile was not empty")
        require(change["runId"] == rid and change["isolatedExtraOnly"] and "changelog.txt" not in reference
                and change["clientValue"] == "3d9d019c3d99372d7dccb59e2e13de9a2fd085b11d2b5394e1d7ecb9cb3ef673",
                "unexpected extra manager file")
        old_reason = "Native integrity mismatch (1); first: unexpected-extra-native-file"
    require(
        change["launched"] is False and change["path"] == "changelog.txt"
        and change["clientValue"] == sha(logs / "bepinex-import-changelog.txt")
        and (latest or change["restoredTo"] == reference["changelog.txt"] != change["clientValue"])
        and change["verifiedLoaderCacheMatch"] is True and change["productUntouched"] is True
        and old_reason in (logs / "preflight-client-original.txt").read_text(encoding="utf-8-sig"),
        "unverified client text-file correction",
    )
    names = ("import-proof.json", "installed-files.json", "local-mm-manifest.json",
             "local-only.yml", "mods-imported.yml", "changelog-check.json",
             "preflight-client-original.txt", "bepinex-import-changelog.txt")
    if latest:
        names += ("empty-profile.yml",)
    return dict(
        installed=installed, loaderCount=len(core), loaderFingerprint=normalized(core),
        client="3.2.21", dependency="xiaoye97-BepInEx-5.4.17", directSteamLaunch=False,
        observations=sha(checked(raw, "analysis/cli-ui.md")),
        receipts={name: sha(checked(logs, name)) for name in names},
    )


HISTORY = {
    "r4": "1.1.5-phase1-performance.json",
    "r6": "1.1.5-phase1-r7-r6-supplement.json",
    "r7": "1.1.5-phase1-r7-player.json",
}


def validate_historical_refusal(previous):
    coverage = previous["originalPlanCoverage"]["formal"]
    require(
        previous["pass"] is False
        and previous["releaseStatus"] == "BLOCKED"
        and previous["m2"]["pass"] is True
        and coverage["planned"] == 24
        and coverage["validated"] == 22
        and not coverage["complete"]
        and "formal: M2 qualification must precede timing" in previous["errors"]
        and "release: required save_seconds comparison missing" in previous["errors"],
        "the superseded campaign must fail for the original omissions",
    )
    return coverage


def follow_up(raw, ev):
    """Verify the review reruns separately from the original 47 build logs."""
    review = raw / "review"
    checked_history = {}
    for name, evidence in HISTORY.items():
        digest = sha(review / "history" / (name + ".json"))
        require(digest == sha(ev.parent / evidence), "historic replay differs: " + name)
        checked_history[name] = digest
    old = review / "previous/verification.json"
    coverage = validate_historical_refusal(load(old))
    logs = {}
    for name, marker in {
        "python": r"Ran (\d+) tests in [\d.]+s\s+OK\s*$",
        "ci": r"Ran (16) tests in [\d.]+s\s+OK\s*$",
        "probe": r"ProbeTests passed=(84) failed=0\s*$",
        "portable": r"(23) portable regression tests passed\.\s*$",
        "driver": r"driver safety PASS",
        "package": r"Offline checks passed\. No network calls or uploads\.",
    }.items():
        path = review / "offline" / (name + ".log")
        result = re.search(marker, path.read_text(encoding="utf-8-sig", errors="replace"))
        require(result is not None, "missing offline result " + name)
        count = int(result[1]) if result.groups() else 1
        require(name != "python" or count >= 123, "incomplete performance test suite")
        logs[name] = dict(passed=count, sha256=sha(path))
    return dict(
        history=checked_history,
        previous=dict(status="BLOCKED", coverage=coverage, sha256=sha(old)),
        offline=logs,
    )
