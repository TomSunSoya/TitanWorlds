"""Offline tests for the maintainer CLI. No credentials, Git remotes or live uploads."""

import hashlib
import io
import json
import subprocess
import sys
import tempfile
import unittest
import zipfile
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import Mock, patch
from urllib.error import HTTPError

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))
import publish_titanworlds as release

VERSION = "2.0.0"
TAG = "v" + VERSION
HEAD = "a" * 40
IMAGE = f"https://raw.githubusercontent.com/{release.REPO}/v1.1.1/image.png"
ASSET = f"{release.GH}/releases/download/{TAG}/{release.ZIP}"
DOWNLOAD = f"{release.TS}/package/download/{release.REPO}/{VERSION}/"
ENDPOINT = f"{release.PACKAGE}{VERSION}/"
GITHUB = f"{release.API}/releases/tags/{TAG}"


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.enterContext(patch.object(release, "ROOT", root))
        self.enterContext(redirect_stdout(io.StringIO()))
        self.command = self.enterContext(patch.object(release, "command"))
        self.api = self.enterContext(patch.object(release, "get", side_effect=self.get))
        self.token = self.enterContext(patch.object(release, "token", return_value="fake-token"))
        self.spawn = self.enterContext(patch.object(subprocess, "Popen", side_effect=self.tcli))
        self.enterContext(patch.object(release.shutil, "which", return_value="tcli"))
        self.enterContext(patch.object(release.time, "sleep"))
        self.path = root / "dist" / release.ZIP
        self.path.parent.mkdir()
        self.evidence = root / "dist/release" / TAG
        files = {
            "manifest.json": json.dumps(dict(version_number=VERSION, name="TitanWorlds",
                                             website_url=release.GH, dependencies=["xiaoye97-BepInEx-5.4.17"])),
            "packaging/README.md": f"![test]({IMAGE})",
            "icon.png": "icon",
            "src/Plugin/TitanWorldsPlugin.cs": f'public const string PluginVersion = "{VERSION}";',
            "CHANGELOG.md": f"## {VERSION} (2026-12-12)\nUpdate\n## 1.0.0\nold",
            "CHANGELOG.zh-CN.md": f"## {VERSION} (2026-12-12)\n更新\n## 1.0.0\n旧版",
        }
        for name, text in files.items():
            (root / name).parent.mkdir(parents=True, exist_ok=True)
            (root / name).write_text(text, encoding="utf-8")
        with zipfile.ZipFile(self.path, "w") as archive:
            for name in ("manifest.json", "icon.png", "packaging/README.md"):
                archive.write(root / name, Path(name).name)
            archive.writestr(release.DLL, b"dll")
            archive.writestr(release.NEBULA_DLL, b"hook")
            archive.writestr(release.NATIVE_DLL, b"native")
        self.data = self.path.read_bytes()
        self.sha = hashlib.sha256(self.data).hexdigest()
        self.events = []
        self.public = False
        self.live = False
        self.asset = dict(name=release.ZIP, browser_download_url=ASSET, state="uploaded",
                          size=len(self.data), digest="sha256:" + self.sha)
        self.gh = dict(tag_name=TAG, html_url=f"{release.GH}/releases/tag/{TAG}", draft=False,
                       prerelease=False, published_at="2026-12-12T01:00:00Z", assets=[self.asset])
        self.item = dict(version_number=VERSION, full_name="TomSunSoya-TitanWorlds-" + VERSION,
                         download_url=DOWNLOAD, date_created="2026-12-12T02:00:00Z", is_active=True)
        self.responses = {ASSET: self.data, DOWNLOAD: self.data, IMAGE: b"\x89PNG\r\n\x1a\n",
                          release.LISTING: (self.item["full_name"] + " 中文").encode()}
        self.command.side_effect = self.cli

    def get(self, url, *, missing_ok=False, fresh=False):
        self.events.append(url)
        if url in self.responses:
            return self.responses[url]
        if url == GITHUB:
            if not self.public:
                self.assertTrue(missing_ok)
                return None
            return json.dumps(self.gh).encode()
        if url == ENDPOINT:
            self.assertTrue(missing_ok)
            return json.dumps(self.item).encode() if self.live else None
        if url == release.PACKAGE:
            return json.dumps(dict(full_name="TomSunSoya-TitanWorlds",
                                   latest=self.item if self.live else dict(version_number="1.1.1"),
                                   community_listings=[dict(community="dyson-sphere-program",
                                                            categories=release.CATEGORIES)])).encode()
        if url == release.API + "/releases/latest":
            return b'{"tag_name":"v1.1.1"}'
        if url == release.API + "/commits/" + TAG:
            return json.dumps({"sha": HEAD}).encode()
        self.fail(url)

    def cli(self, *args, stdin=None):
        self.events.append(" ".join(args[:3]))
        if args[0] == "gh":
            self.assertEqual(args[1:4], ("release", "create", TAG))
            self.assertIn("--verify-tag", args)
            self.assertIn("--latest", args)
            self.assertEqual(Path(args[4]).read_bytes(), self.data)
            self.assertNotIn(b"old", stdin)
            self.public = True
            return ""
        if args[1] == "ls-remote":
            refs = f"{HEAD}\trefs/heads/main"
            if self.public:
                refs += f"\nb\trefs/tags/{TAG}\n{HEAD}\trefs/tags/{TAG}^{{}}"
            return refs
        return {"remote": release.GH, "status": "", "rev-parse": HEAD, "tag": "", "push": ""}[args[1]]

    def tcli(self, args, **kwargs):
        self.events.append("tcli")
        self.assertEqual(args[1:5], ["publish", "--repository", release.TS, "--config-path"])
        config = Path(args[5]).read_text("utf-8")
        self.assertIn(f'versionNumber = "{VERSION}"', config)
        self.assertIn('dyson-sphere-program = ["environment", "quality-of-life", "resources"]', config)
        self.assertEqual(args[6:], ["--file", str(Path(args[5]).with_name(release.ZIP))])
        self.assertEqual(Path(args[7]).read_bytes(), self.data)
        self.assertNotIn("fake-token", config + str(args))
        self.assertEqual(kwargs["env"][release.TOKEN], "fake-token")
        self.live = True
        child = Mock()
        child.__enter__ = Mock()
        child.__exit__ = Mock(return_value=False)
        child.wait.return_value = 0
        return child

    def publish(self):
        release.run(publish=True, expected=self.sha)

    def test_release_notes_use_both_files_for_one_version_english_first(self):
        self.assertEqual(release.inspect_package(self.sha).notes,
                         "### English\n\nUpdate\n\n### 中文\n\n更新\n")
        for name in ("CHANGELOG.md", "CHANGELOG.zh-CN.md"):
            path = release.ROOT / name
            original = path.read_text("utf-8")
            for bad in (original.replace(VERSION, "9.9.9"), original + "\n" + original,
                        original.replace("2026-12-12", "2026-12-13"),
                        f"## {VERSION} (2026-12-12)\n\n## 1.0.0\nold"):
                path.write_text(bad, encoding="utf-8")
                with self.subTest(name=name, bad=bad), self.assertRaises(release.ReleaseError):
                    release.run(publish=True, expected=self.sha)
            path.write_text(original, encoding="utf-8")
        self.api.assert_not_called()
        self.command.assert_not_called()

    def test_offline_default_and_unaccepted_zip_never_touch_network(self):
        release.run()
        for expected in (None, "0" * 64):
            with self.assertRaises(release.ReleaseError):
                release.run(publish=True, expected=expected)
        with zipfile.ZipFile(self.path, "a") as archive:
            archive.writestr("extra.dll", b"extra")
        with self.assertRaises(release.ReleaseError):
            release.run()
        self.api.assert_not_called()
        self.command.assert_not_called()
        self.token.assert_not_called()

    def test_publish_order_and_idempotent_resume(self):
        self.publish()
        steps = ["git push --no-follow-tags", "gh release create", ASSET, release.PACKAGE,
                 "tcli", DOWNLOAD, release.LISTING]
        positions = [self.events.index(step) for step in steps]
        self.assertEqual(positions, sorted(positions))
        self.publish()
        self.spawn.assert_called_once()
        self.assertEqual(self.events.count("gh release create"), 1)
        proof = json.loads((self.evidence / "distribution-proof.json").read_text())
        self.assertEqual(proof["sha256"], self.sha)
        self.assertEqual(proof["github"]["commit"], HEAD)

    def test_verify_never_invokes_cli_or_reads_token(self):
        with self.assertRaises(release.ReleaseError):
            release.run(verify=True)
        self.public = True
        with self.assertRaises(release.ReleaseError):
            release.run(verify=True)
        self.live = True
        release.run(verify=True)
        self.command.assert_not_called()
        self.spawn.assert_not_called()
        self.token.assert_not_called()

    def test_invalid_github_cannot_reach_thunderstore(self):
        self.public = True
        for obj, delta in [(self.gh, {"draft": True}), (self.gh, {"prerelease": True}),
                           (self.gh, {"tag_name": "v1.1.0"}), (self.gh, {"assets": []}),
                           (self.asset, {"digest": "sha256:bad"}), (self.responses, {IMAGE: b"error"}),
                           (self.responses, {ASSET: b"x" * len(self.data)})]:
            with self.subTest(delta=list(delta)), patch.dict(obj, delta), self.assertRaises(release.ReleaseError):
                self.publish()
        self.assertNotIn(release.PACKAGE, self.events)
        self.token.assert_not_called()
        self.spawn.assert_not_called()

    def test_pending_or_failed_cli_never_auto_resubmits(self):
        self.public = True
        self.spawn.side_effect = None
        self.spawn.return_value.wait.return_value = 1
        with self.assertRaisesRegex(release.ReleaseError, "tcli exited"):
            self.publish()
        with self.assertRaisesRegex(release.ReleaseError, "Previous submission"):
            self.publish()
        self.spawn.assert_called_once()
        self.live = True
        release.run(verify=True)
        self.spawn.assert_called_once()

    def test_cli_start_failure_allows_retry_but_timeout_does_not(self):
        self.public = True
        self.spawn.side_effect = OSError("cannot launch")
        with self.assertRaises(OSError):
            self.publish()
        self.assertFalse((self.evidence / "thunderstore.attempt").exists())
        self.spawn.side_effect = None
        self.spawn.return_value.wait.side_effect = subprocess.TimeoutExpired("tcli", 600)
        with self.assertRaisesRegex(release.ReleaseError, "timed out"):
            self.publish()
        self.spawn.return_value.kill.assert_called_once()
        with self.assertRaisesRegex(release.ReleaseError, "Previous submission"):
            self.publish()
        self.assertEqual(self.spawn.call_count, 2)

    def test_stale_index_does_not_trigger_a_second_submission(self):
        self.public = True
        self.spawn.side_effect = None
        self.spawn.return_value.wait.return_value = 0
        with self.assertRaisesRegex(release.ReleaseError, "not yet confirmed"):
            self.publish()
        with self.assertRaisesRegex(release.ReleaseError, "Previous submission"):
            self.publish()
        self.spawn.assert_called_once()

    def test_reject_downgrade_before_tagging(self):
        self.responses[release.API + "/releases/latest"] = b'{"tag_name":"v2.0.1"}'
        with self.assertRaisesRegex(release.ReleaseError, "newer stable release"):
            self.publish()
        self.command.assert_not_called()
        self.spawn.assert_not_called()

    def test_reject_reversed_publication_times(self):
        self.public = self.live = True
        self.item["date_created"] = "2026-12-12T00:00:00Z"
        with self.assertRaisesRegex(release.ReleaseError, "predates"):
            release.run(verify=True)
        self.assertFalse((self.evidence / "distribution-proof.json").exists())

    def test_bad_public_download_is_never_replaced(self):
        self.public = self.live = True
        self.responses[DOWNLOAD] = b"different"
        with self.assertRaisesRegex(release.ReleaseError, "SHA-256"):
            self.publish()
        self.assertFalse((self.evidence / "distribution-proof.json").exists())
        self.spawn.assert_not_called()

    def test_existing_tag_can_resume_after_main_advances_but_not_move(self):
        main = "b" * 40
        ref = f"refs/tags/{TAG}"
        refs = f"{main}\trefs/heads/main\nc\t{ref}\n{HEAD}\t{ref}^{{}}"
        self.command.side_effect = [release.GH, release.GH, "", refs, HEAD, ""]
        self.assertEqual(release.release_commit(TAG, create=False), HEAD)
        self.command.assert_called_with("git", "merge-base", "--is-ancestor", HEAD, main)
        self.command.side_effect = [release.GH, release.GH, "", refs, main]
        with self.assertRaisesRegex(release.ReleaseError, "points elsewhere"):
            release.release_commit(TAG, create=True)


class ResponseTests(unittest.TestCase):
    def test_only_direct_404_allows_creation(self):
        for status, url in [(403, GITHUB), (500, GITHUB), (404, GITHUB + "/redirect"), (404, GITHUB)]:
            error = HTTPError(url, status, "error", {}, None)
            with self.subTest(status=status, url=url), patch.object(release, "urlopen", side_effect=error):
                if status == 404 and url == GITHUB:
                    self.assertIsNone(release.get(GITHUB, missing_ok=True))
                else:
                    with self.assertRaises(release.ReleaseError):
                        release.get(GITHUB, missing_ok=True)
