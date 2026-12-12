"""Verify the live package allowlist, artifact layout, and cached bytes."""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from release.export_unitypackage import REPO_ROOT, export_unitypackage
from release.unitypackage_artifact import list_artifact


class RealPackage(unittest.TestCase):
    def test_shipped_fonts_include_notices_and_family_licenses(self) -> None:
        artifact = list_artifact(export_unitypackage(REPO_ROOT, use_cache=True).buffer)
        prefix = f"{artifact.root}/Fonts/"
        fonts = {
            entry.pathname.removeprefix(prefix): entry.content
            for entry in artifact.assets
            if entry.content is not None and entry.pathname.startswith(prefix)
        }
        self.assertIn("Third-Party Notices.txt", set(fonts))
        notices = fonts["Third-Party Notices.txt"].decode("utf-8-sig")
        families = {name.split("/")[0] for name in fonts if name.endswith((".ttf", ".otf"))}
        self.assertTrue(families)
        paths = {line.strip() for line in notices.splitlines() if line.strip().endswith(".txt")}
        self.assertEqual({path.split("/")[0] for path in paths}, families)
        for path in sorted(paths):
            with self.subTest(path=path):
                self.assertIn(path, set(fonts))
                title = "UBUNTU FONT LICENCE" if path.endswith("/UFL.txt") else "SIL OPEN FONT LICENSE"
                self.assertIn(title, fonts[path].decode("utf-8-sig").upper())

    def test_archive_completeness_and_cache_bytes(self) -> None:
        export = export_unitypackage(REPO_ROOT, use_cache=True)
        repeated = export_unitypackage(REPO_ROOT, use_cache=True)
        self.assertTrue(export.buffer == repeated.buffer, "cache must return the same archive bytes")
        artifact = list_artifact(export.buffer)
        self.assertEqual(artifact.root, "Packages/com.wallstop-studios.dxcommandterminal")
        assert artifact.identity is not None
        self.assertEqual(artifact.identity.name, "com.wallstop-studios.dxcommandterminal")
        self.assertTrue(all("/Samples~/" not in item.pathname and "/Tests/" not in item.pathname
                            and not item.pathname.endswith(("/Samples~", "/Tests")) for item in artifact.assets))
        files = sum(not item.is_folder for item in artifact.assets)
        self.assertGreater(files, 350)
        self.assertGreater(len(artifact.assets) - files, 50)


if __name__ == "__main__":
    unittest.main()
