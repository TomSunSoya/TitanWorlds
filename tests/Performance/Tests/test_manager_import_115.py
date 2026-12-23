"""The local r2modman check must survive cleanup and reject a fallback install."""

import json
from pathlib import Path, PureWindowsPath
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
from acceptance115 import delivery


class ClientImportTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.raw = Path(tmp.name)
        self.logs = self.raw / "cli/logs"
        self.logs.mkdir(parents=True)
        (self.raw / "analysis").mkdir()
        (self.raw / "analysis/cli-ui.md").write_bytes(b"observations")
        self.run = self.raw / "cli/29151/Clean/rcc-cli-client"
        self.run.mkdir(parents=True)
        (self.raw / "cli/setup").mkdir()
        self.entries = {
            "sha256": "zip",
            "entries": {
                "BepInEx/plugins/TitanWorlds.dll": {"sha256": "mod"},
                "icon.png": {}, "README.md": {}, "manifest.json": {},
            },
        }
        self.installed = {k.split("/")[-1]: v for k, v in self.entries["entries"].items()}
        self.write(self.logs / "installed-files.json", self.installed)
        self.core = {f"{n}.dll": str(n) for n in range(12)}
        ref = {"BepInEx/core/" + k: v for k, v in self.core.items()}
        self.write(self.raw / "cli/setup/native-reference-29151.json", {**ref, "changelog.txt": "old"})
        self.single = (
            "- manifestVersion: 1\n  name: Unknown-TitanWorlds\n"
            "  dependencies:\n    - xiaoye97-BepInEx-5.4.17\n"
            "  versionNumber:\n    major: 1\n    minor: 1\n    patch: 5\n  enabled: true\n"
        )
        self.both = self.single + (
            "- manifestVersion: 1\n  name: xiaoye97-BepInEx\n"
            "  versionNumber:\n    major: 5\n    minor: 4\n    patch: 17\n  enabled: true\n"
        )
        (self.logs / "local-only.yml").write_bytes(self.single.encode())
        self.write(self.logs / "local-mm-manifest.json", dict(
            enabled=True, displayName="TitanWorlds", versionNumber=dict(major=1, minor=1, patch=5),
            dependencies=["xiaoye97-BepInEx-5.4.17"],
        ))
        (self.logs / "preflight-client-original.txt").write_bytes(
            b"Native integrity mismatch (1); first: changelog.txt"
        )
        text = self.logs / "bepinex-import-changelog.txt"
        text.write_bytes(b"new")
        self.write(self.logs / "changelog-check.json", dict(
            launched=False, path="changelog.txt", clientValue=delivery.sha(text), restoredTo="old",
            verifiedLoaderCacheMatch=True, productUntouched=True,
        ))
        profile = PureWindowsPath(
            "fixture/cli/manager/AppData/Roaming/r2modmanPlus-local/DysonSphereProgram/"
            "profiles/Default/BepInEx/core/BepInEx.Preloader.dll"
        )
        self.args = ["--doorstop-enable", "true", "--doorstop-target", f'"{profile}"']
        self.direct = dict(
            pid=1, product="1.1.5", client=False, final=dict(contract="old"),
            slots={"archive110": {"version": "1.1.0"},
                   "_lastexit_": {"version": "1.1.5", "contract": "old"}},
        )
        self.session = dict(self.direct, pid=2, client=True)

    @staticmethod
    def write(file, data):
        file.write_bytes(json.dumps(data).encode())

    def replay(self, mods=None, **overrides):
        path = self.logs / "mods-imported.yml"
        path.write_bytes((mods if mods is not None else self.both).encode())
        proof = dict(
            plugin="mod", loader=self.core, sourceSha="zip", manifest=delivery.sha(path),
            clientVersion="3.2.21", fallbackEmpty=True,
        )
        self.write(self.logs / "import-proof.json", {**proof, **overrides})
        self.write(self.run / "launch.json", dict(
            exe="fixture/cli/29151/game/DSPGAME.exe", args=self.args, pid=2, productSha256="mod",
        ))
        return delivery.verify_client_import(self.raw, self.entries, self.session, self.direct)

    def test_install_after_profile_cleanup(self):
        self.assertEqual(self.replay()["loaderCount"], 12)

    def test_pending_install_cannot_hide_a_partial_install_or_launch(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            logs = root / "cli/logs"
            logs.mkdir(parents=True)
            (root / "analysis").mkdir()
            (root / "analysis/cli-ui.md").write_bytes(b"Observed an empty profile")
            (logs / "empty-profile.yml").write_bytes(b"[]\n")
            for n in (1, 2):
                self.write(logs / f"manager-{n}.json", dict(
                    appDataRedirected=True, registeredHandlerUnchanged=True,
                    existingProfileTreeUnchanged=True, profileContentsHashed=True,
                    exitCode=0, version="3.2.21.0",
                ))
            result = delivery.pending_import(root, self.entries)
            self.assertEqual(result["status"], "BLOCKED")
            for leaf in ("logs/import-proof.json", "logs/installed-files.json",
                         "29151/Clean/test/launch.json", "setup/guard-receipts/example.json"):
                p = root / "cli" / leaf
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_bytes(b"{}")
                with self.assertRaises(ValueError):
                    delivery.pending_import(root, self.entries)
                p.unlink()
            (logs / "empty-profile.yml").write_bytes(b"- imported")
            with self.assertRaises(ValueError):
                delivery.pending_import(root, self.entries)
            (logs / "manager-1.json").unlink()
            with self.assertRaisesRegex(ValueError, "isolation"):
                delivery.pending_import(root, self.entries)

    def test_dependency_must_really_be_installed(self):
        for data in (self.single, self.both.replace("patch: 17", "patch: 18"),
                     self.both.replace("enabled: true", "enabled: false"), self.both + "- other\n"):
            with self.subTest(data=data), self.assertRaisesRegex(ValueError, "dependency"):
                self.replay(data)

    def test_product_and_loader_match_originals(self):
        for changes in (dict(sourceSha="old"), dict(plugin="other"), dict(fallbackEmpty=False),
                        dict(loader={**self.core, "0.dll": "wrong"})):
            with self.subTest(changes=changes), self.assertRaisesRegex(ValueError, "package"):
                self.replay(**changes)
        self.write(self.logs / "installed-files.json", {**self.installed, "icon.png": {"bytes": 4}})
        with self.assertRaisesRegex(ValueError, "package"):
            self.replay()

    def test_direct_and_client_processes_must_be_independent(self):
        self.direct["pid"] = 2
        with self.assertRaisesRegex(ValueError, "launch"):
            self.replay()
        self.direct["pid"] = 1
        self.args[3] = self.args[3].replace("fixture", "different")
        with self.assertRaisesRegex(ValueError, "launch"):
            self.replay()

    def test_mismatch_record_cannot_be_substituted(self):
        (self.logs / "bepinex-import-changelog.txt").write_bytes(b"different")
        with self.assertRaisesRegex(ValueError, "correction"):
            self.replay()
