"""Publish the accepted ZIP to GitHub first, then to Thunderstore with tcli."""

import argparse
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
REPO = "TomSunSoya/TitanWorlds"
GH = f"https://github.com/{REPO}"
API = f"https://api.github.com/repos/{REPO}"
TS = "https://thunderstore.io"
PACKAGE = f"{TS}/api/experimental/package/{REPO}/"
LISTING = f"{TS}/c/dyson-sphere-program/p/{REPO}/"
ZIP = "TitanWorlds.zip"
DLL = "BepInEx/plugins/TitanWorlds.dll"
NEBULA_DLL = "BepInEx/plugins/TitanWorlds.Nebula.dll"
NATIVE_DLL = "BepInEx/plugins/TitanWorlds.Native.dll"
TOKEN = "TCLI_AUTH_TOKEN"
CATEGORIES = ["Environment", "Quality of Life", "Resources"]


class ReleaseError(Exception):
    pass


def require(ok, reason):
    if not ok:
        raise ReleaseError(reason)


def version_key(value):
    require(re.fullmatch(r"(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2}", value, re.ASCII),
            f"Invalid release version: {value}")
    return tuple(map(int, value.split(".")))


@dataclass(frozen=True)
class Package:
    version: str
    data: bytes
    images: list[str]
    notes: str

    @property
    def tag(self):
        return "v" + self.version

    @property
    def sha(self):
        return hashlib.sha256(self.data).hexdigest()


def release_notes(version):
    entries = []
    for name in ("CHANGELOG.md", "CHANGELOG.zh-CN.md"):
        text = (ROOT / name).read_text("utf-8")
        matches = re.findall(rf"^## {re.escape(version)}([ \t][^\n]*)?\n([\s\S]*?)(?=^## |\Z)",
                             text, re.M)
        require(len(matches) == 1 and matches[0][1].strip(),
                f"Expected one nonempty {version} entry in {name}")
        heading, body = matches[0]
        entries.append((heading.strip(), body.strip()))
    (en_heading, english), (zh_heading, chinese) = entries
    require(en_heading == zh_heading, f"Changelog headings differ for {version}")
    return f"### English\n\n{english}\n\n### 中文\n\n{chinese}\n"


def inspect_package(expected):
    data = (ROOT / "dist" / ZIP).read_bytes()
    inputs = {"manifest.json": "manifest.json", "README.md": "packaging/README.md",
              "icon.png": "icon.png"}
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        require(sorted(archive.namelist()) == sorted([*inputs, DLL, NEBULA_DLL, NATIVE_DLL]), "Unexpected ZIP contents")
        for entry, path in inputs.items():
            payload = archive.read(entry)
            require(payload and payload == (ROOT / path).read_bytes(), f"Stale or empty {entry}")
        dll = archive.read(DLL)
        built = ROOT / "dist/TitanWorlds/TitanWorlds.dll"
        require(dll and (not built.exists() or dll == built.read_bytes()), "Stale or empty DLL")
        hook = archive.read(NEBULA_DLL)
        built = ROOT / "dist/TitanWorlds/TitanWorlds.Nebula.dll"
        require(hook and (not built.exists() or hook == built.read_bytes()), "Stale or empty Nebula DLL")
        native = archive.read(NATIVE_DLL)
        built = ROOT / "dist/TitanWorlds/TitanWorlds.Native.dll"
        require(native and (not built.exists() or native == built.read_bytes()), "Stale or empty Native DLL")
        manifest = json.loads(archive.read("manifest.json"))
        readme = archive.read("README.md").decode("utf-8")

    version = manifest["version_number"]
    version_key(version)
    require(manifest["name"] == "TitanWorlds" and manifest["website_url"] == GH
            and manifest["dependencies"] == ["xiaoye97-BepInEx-5.4.17"], "Wrong manifest identity/dependencies")
    source = (ROOT / "src/Plugin/TitanWorldsPlugin.cs").read_text("utf-8")
    require(re.findall(r'^\s*public\s+const\s+string\s+PluginVersion\s*=\s*"([^"]+)"\s*;',
                       source, re.M) == [version], "Plugin version mismatch")
    images = re.findall(r"!\[[^\]]*\]\(([^)]+)\)", readme)
    pinned = rf"https://raw\.githubusercontent\.com/{REPO}/v[0-9]+\.[0-9]+\.[0-9]+/[\w./-]+"
    require(images and all(re.fullmatch(pinned, url) for url in images)
            and not re.search(r"<img\b", readme, re.I), "Use tag-pinned GitHub Markdown screenshots")
    package = Package(version, data, images, release_notes(version))
    require(not expected or package.sha == expected.lower(), "ZIP differs from the accepted SHA-256")
    return package


def get(url, *, missing_ok=False, fresh=False):
    """Only a confirmed 404 may mean that a release or version does not exist."""
    target = url + ("?check=" + str(time.time_ns()) if fresh else "")
    request = Request(target, headers={"User-Agent": "TitanWorlds-release", "Cache-Control": "no-cache"})
    try:
        with urlopen(request, timeout=45) as response:
            require(response.status == 200 and response.url.startswith("https://"), f"Invalid response: {url}")
            return response.read()
    except HTTPError as exc:
        if exc.code == 404 and missing_ok and exc.url == target:
            return None
        raise ReleaseError(f"HTTP {exc.code} for {url}") from exc


def metadata(url, *, missing_ok=False):
    raw = get(url, missing_ok=missing_ok, fresh=True)
    if raw is None:
        return None
    result = json.loads(raw)
    require(isinstance(result, dict) and result, f"Invalid metadata from {url}")
    return result


def command(*args, stdin=None):
    env = os.environ.copy()
    env.pop(TOKEN, None)
    return subprocess.run(args, cwd=ROOT, env=env, input=stdin, stdout=subprocess.PIPE,
                          check=True).stdout.decode("utf-8").strip()


def release_commit(tag, create):
    """Only publish the clean, merged public main. Never update an existing tag."""
    for option in ([], ["--push"]):
        remote = command("git", "remote", "get-url", *option, "--all", "origin")
        require(remote in (GH, GH + ".git", f"git@github.com:{REPO}.git"), "Wrong origin")
    require(not command("git", "status", "--porcelain"), "Release checkout has local changes")
    ref = "refs/tags/" + tag
    refs = command("git", "ls-remote", "origin", "refs/heads/main", ref, ref + "^{}")
    remote = {name: sha for sha, name in (line.split() for line in refs.splitlines())}
    head = command("git", "rev-parse", "HEAD")
    main = remote["refs/heads/main"]
    if create and ref not in remote:
        require(head == main, "Check out the merged origin/main commit first")
    elif head != main:
        # A retry can happen after main has advanced. Never retag the new tip.
        command("git", "merge-base", "--is-ancestor", head, main)
    if ref in remote:
        require(remote.get(ref + "^{}") == head, "Remote tag is lightweight or points elsewhere")
    else:
        require(create, "Published release has no remote tag")
        if command("git", "tag", "--list", tag):
            require(command("git", "cat-file", "-t", ref) == "tag" and
                    command("git", "rev-parse", ref + "^{}") == head, "Conflicting local tag")
        else:
            command("git", "tag", "-a", tag, head, "-m", "Titan Worlds " + tag)
        command("git", "push", "--no-follow-tags", "origin", ref + ":" + ref)
    return head


def verify_zip(url, package):
    data = get(url)
    require(len(data) == len(package.data) and hashlib.sha256(data).hexdigest() == package.sha,
            f"Public ZIP size or SHA-256 mismatch: {url}")


def github(package, upload):
    tag = package.tag
    url = f"{API}/releases/tags/{tag}"
    release = metadata(url, missing_ok=True)
    require(release or upload, f"GitHub Release {tag} is not public")
    if upload:
        latest = metadata(f"{API}/releases/latest")
        previous = version_key(latest["tag_name"].removeprefix("v"))
        target = version_key(package.version)
        require(previous < target or (previous == target and release is not None),
                "GitHub already has this version or a newer stable release")
    head = release_commit(tag, release is None) if upload else None
    for image in package.images:
        require(get(image).startswith((b"\x89PNG\r\n\x1a\n", b"\xff\xd8\xff", b"RIFF", b"GIF8")),
                f"Invalid screenshot: {image}")
    if release is None:
        command("gh", "release", "create", tag, str(upload), "--repo", f"github.com/{REPO}", "--verify-tag",
                "--latest", "--title", "Titan Worlds " + tag, "--notes-file", "-",
                stdin=package.notes.encode("utf-8"))
        release = metadata(url)

    page = f"{GH}/releases/tag/{tag}"
    require(release["tag_name"] == tag and release["html_url"] == page and release["published_at"]
            and release["draft"] is False and release["prerelease"] is False,
            "Expected a public, stable GitHub Release")
    commit = metadata(f"{API}/commits/{tag}")["sha"]
    require(re.fullmatch("[0-9a-f]{40}", commit) and (not head or head == commit), "GitHub tag mismatch")
    assets = [asset for asset in release["assets"] if asset["name"] == ZIP]
    download = f"{GH}/releases/download/{tag}/{ZIP}"
    require(len(assets) == 1 and assets[0]["browser_download_url"] == download
            and assets[0]["state"] == "uploaded" and assets[0]["size"] == len(package.data)
            and assets[0]["digest"] == "sha256:" + package.sha, "Wrong GitHub asset")
    verify_zip(download, package)
    print(f"GitHub verified: {page} ({commit})", flush=True)
    return dict(url=page, commit=commit, publishedAt=release["published_at"], download=download)


def token():
    value = os.environ.get(TOKEN, "").strip()
    if not value and os.name == "nt":
        import winreg
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment") as key:
                value = winreg.QueryValueEx(key, TOKEN)[0].strip()
        except FileNotFoundError:
            pass
    require(value, f"Set {TOKEN} in the process or Windows user environment")
    return value


def submit(package, upload, attempt):
    cli = Path.home() / ".dotnet/tools" / ("tcli.exe" if os.name == "nt" else "tcli")
    if not cli.is_file():
        cli = shutil.which("tcli")
    require(cli, "Install tcli with dotnet tool install --global tcli")
    config = upload.with_name("thunderstore.toml")
    config.write_text(f'''[config]
schemaVersion = "0.0.1"

[package]
namespace = "TomSunSoya"
name = "TitanWorlds"
versionNumber = "{package.version}"

[publish]
repository = "{TS}"
communities = ["dyson-sphere-program"]

[publish.categories]
dyson-sphere-program = ["environment", "quality-of-life", "resources"]
''', encoding="utf-8")
    require(upload.read_bytes() == package.data, "Staged package changed")
    env = dict(os.environ, TCLI_AUTH_TOKEN=token())
    for key in ("GH_TOKEN", "GITHUB_TOKEN", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN"):
        env.pop(key, None)
    # A timeout or nonzero exit can still mean that the server accepted the ZIP.
    with attempt.open("x", encoding="utf-8") as marker:
        marker.write(package.sha + "\n")
    try:
        process = subprocess.Popen([str(cli), "publish", "--repository", TS, "--config-path", str(config),
                                    "--file", str(upload)], cwd=upload.parent, env=env,
                                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError:  # No process started, so there was no possible submission.
        attempt.unlink()
        raise
    with process:
        try:
            result = process.wait(timeout=600)
        except subprocess.TimeoutExpired:
            process.kill()
            raise ReleaseError("tcli timed out. Use -Verify before any retry.") from None
    require(result == 0, f"tcli exited {result}. Verify publicly before any retry.")


def thunderstore(package, upload, evidence):
    version = package.version
    endpoint = PACKAGE + version + "/"
    attempt = evidence / "thunderstore.attempt"
    listing = metadata(PACKAGE)
    latest = listing["latest"]["version_number"]
    require(listing["full_name"] == "TomSunSoya-TitanWorlds" and version_key(latest) <= version_key(version),
            "Wrong Thunderstore package or a newer version is live")
    item = metadata(endpoint, missing_ok=True)
    if item is None and latest != version:
        require(upload, "Thunderstore version is not public")
        require(not attempt.exists() and not (evidence / "distribution-proof.json").exists(),
                "Previous submission recorded. Use -Verify. Do not resubmit while pending.")
        submit(package, upload, attempt)
        print("tcli submitted. Waiting for the public listing.", flush=True)
        for _ in range(12):
            time.sleep(5)
            listing = metadata(PACKAGE)
            if listing["latest"]["version_number"] == version:
                item = metadata(endpoint, missing_ok=True)
                if item is not None:
                    break

    download = f"{TS}/package/download/{REPO}/{version}/"
    require(item and item["version_number"] == version and item["is_active"] is True
            and item["full_name"] == f"TomSunSoya-TitanWorlds-{version}"
            and item["download_url"] == download and listing["latest"]["full_name"] == item["full_name"]
            and listing["latest"]["version_number"] == version, "Version not yet confirmed. Use -Verify.")
    require(any(c["community"] == "dyson-sphere-program" and sorted(c["categories"]) == CATEGORIES
                for c in listing["community_listings"]), "Wrong DSP community or categories")
    verify_zip(download, package)
    page = get(LISTING, fresh=True).decode("utf-8")
    require(item["full_name"] in page and "\ufffd" not in page and re.search(r"[\u4e00-\u9fff]", page),
            "Check Thunderstore listing version and Chinese text")
    print(f"Thunderstore verified: {LISTING}")
    return dict(url=LISTING, publishedAt=item["date_created"], download=download, categories=CATEGORIES)


def run(publish=False, verify=False, expected=None):
    require(not publish or (expected and not verify), "Publishing requires the accepted -ExpectedSha256")
    package = inspect_package(expected)
    print(f"TitanWorlds {package.version} | {len(package.data)} bytes | SHA-256 {package.sha}", flush=True)
    if not publish and not verify:
        print("Offline checks passed. No network calls or uploads.")
        return

    evidence = ROOT / "dist/release" / package.tag
    with tempfile.TemporaryDirectory() as folder:
        upload = None
        if publish:
            # Both CLIs get the same snapshot, even if another build replaces dist/TitanWorlds.zip.
            upload = Path(folder) / ZIP
            upload.write_bytes(package.data)
        gh = github(package, upload)
        evidence.mkdir(parents=True, exist_ok=True)
        ts = thunderstore(package, upload, evidence)
    require(datetime.fromisoformat(gh["publishedAt"]) <= datetime.fromisoformat(ts["publishedAt"]),
            "Thunderstore predates the public GitHub Release. Check the release history.")
    proof = dict(version=package.version, sha256=package.sha, size=len(package.data),
                 github=gh, thunderstore=ts)
    path = evidence / "distribution-proof.json"
    path.write_text(json.dumps(proof, indent=2) + "\n", encoding="utf-8")
    print(f"Verified both public downloads. Proof: {path}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--verify", action="store_true", help="Check both public downloads without publishing")
    mode.add_argument("--publish", action="store_true", help="Publish an explicitly authorized release")
    parser.add_argument("--expected-sha256", dest="expected", help="Previously accepted package SHA-256")
    try:
        run(**vars(parser.parse_args()))
    except (ReleaseError, OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError,
            zipfile.BadZipFile) as exc:
        sys.exit(f"Release stopped: {exc}")
