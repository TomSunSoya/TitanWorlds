import json
import re
import struct
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


class PackageInputTests(unittest.TestCase):
    def test_manifest_matches_plugin_version(self):
        manifest = json.loads((ROOT / "manifest.json").read_text(encoding="utf-8"))
        source = (ROOT / "src/Plugin/TitanWorldsPlugin.cs").read_text(encoding="utf-8")
        version = manifest["version_number"]
        self.assertRegex(version, r"^[0-9]+\.[0-9]+\.[0-9]+$")
        declared = re.findall(r'^\s*public\s+const\s+string\s+PluginVersion\s*=\s*"([^"]+)"\s*;',
                              source, re.MULTILINE)
        self.assertEqual(declared, [version])

    def test_package_icon_and_readme(self):
        with (ROOT / "icon.png").open("rb") as icon:
            header = icon.read(24)
        self.assertEqual(header[:16], b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR")
        self.assertEqual(struct.unpack(">II", header[16:]), (256, 256))
        self.assertTrue((ROOT / "packaging/README.md").read_text(encoding="utf-8").strip())
