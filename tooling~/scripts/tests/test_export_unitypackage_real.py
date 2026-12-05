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
