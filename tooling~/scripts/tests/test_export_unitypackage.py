"""Exercise the Unity-free exporter on real npm fixture packages."""

from __future__ import annotations

import gzip
import io
import json
import subprocess
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from release.export_unitypackage import (
    PackList, artifact_cache_key, cache_directory, collect_assets, export_unitypackage, packaged_list,
    read_cached,
)

GUIDS = {"package.json": "a1" * 16, "README.md": "b2" * 16, "Runtime": "c3" * 16, "Runtime/Foo.cs": "d4" * 16}


class ExportTests(unittest.TestCase):
    def setUp(self) -> None:
        fixture = tempfile.TemporaryDirectory()
        self.addCleanup(fixture.cleanup)
        self.base = Path(fixture.name)
        self.root = self.fixture("package")

    def fixture(self, name: str) -> Path:
        root = self.base / name
        (root / "Runtime").mkdir(parents=True)
        (root / "Samples~").mkdir()
        (root / "Runtime/Analyzers").mkdir()
        (root / "package.json").write_text(json.dumps({
            "name": "test.pkg", "version": "0.1.0",
            "files": ["Runtime", "Runtime.meta", "README.md", "README.md.meta",
                      "package.json.meta", "Samples~", "!Runtime/Analyzers/"],
        }), encoding="utf-8")
        (root / "README.md").write_bytes(b"# test pkg\n")
        (root / "Runtime/Foo.cs").write_bytes(b"// foo\n")
        (root / "Samples~/Widget.cs").write_bytes(b"// sample\n")
        for asset, guid in GUIDS.items():
            self.meta(root, asset, guid, asset == "Runtime")
        return root

    def meta(self, root: Path, asset: str, guid: str, folder: bool = False) -> None:
        payload = f"fileFormatVersion: 2\r\nguid: {guid}\r\n"
        if folder:
            payload += "folderAsset: yes\r\n"
        (root / f"{asset}.meta").write_bytes(payload.encode())

    def test_npm_report_accepts_both_protocol_shapes(self) -> None:
        report = {"name": "test.pkg", "version": "0.1.0", "files": [{"path": "Runtime/Foo.cs"}, {"path": "README.md"}]}
        for payload in ([report], {"test.pkg": report}):
            with self.subTest(payload=payload), patch(
                "release.export_unitypackage.subprocess.check_output", return_value=json.dumps(payload).encode(),
            ):
                result = packaged_list(self.root)
                self.assertEqual(result, PackList("test.pkg", "0.1.0", ("README.md", "Runtime/Foo.cs")))

    def test_real_npm_archive_bytes_and_custom_prefix(self) -> None:
        result = export_unitypackage(self.root, "Assets/test.pkg/")
        self.assertEqual(result.meta.rootPrefix, "Assets/test.pkg")
        self.assertEqual(result.meta.excludedSampleCount, 1)
        self.assertEqual(result.meta.assetCount, len(GUIDS))
        self.assertEqual(result.buffer[4:8], bytes(4))
        self.assertEqual(result.buffer[9], 255)
        with tarfile.open(fileobj=io.BytesIO(result.buffer), mode="r:gz") as archive:
            self.assertEqual(
                {item.name.split("/", 1)[0] for item in archive}, set(GUIDS.values()),
            )
            for asset, guid in GUIDS.items():
                with self.subTest(asset=asset):
                    path = archive.extractfile(f"{guid}/pathname")
                    meta = archive.extractfile(f"{guid}/asset.meta")
                    assert path is not None and meta is not None
                    with path, meta:
                        self.assertEqual(path.read(), f"Assets/test.pkg/{asset}".encode())
                        self.assertEqual(meta.read(), (self.root / f"{asset}.meta").read_bytes())
                    self.assertEqual(archive.getmember(guid).mode, 0o755)
                    if asset == "Runtime":
                        self.assertNotIn(f"{guid}/asset", archive.getnames())
                    else:
                        self.assertEqual(archive.getmember(f"{guid}/asset").mode, 0o644)

    def test_independent_checkouts_have_identical_archives(self) -> None:
        first = export_unitypackage(self.root)
        second = export_unitypackage(self.fixture("second"))
        self.assertEqual(first.buffer, second.buffer)
        self.assertEqual(first.meta.rootPrefix, "Packages/test.pkg")

    def test_meta_failures(self) -> None:
        paths = ["package.json", "Runtime.meta", "Runtime/Foo.cs", "Runtime/Foo.cs.meta"]
        self.meta(self.root, "Runtime", GUIDS["Runtime"])
        self.meta(self.root, "Gone.cs", "abc")
        self.meta(self.root, "Runtime/Foo.cs", "abc")
        missing = collect_assets(self.root, [*paths, "Gone.cs.meta"])
        self.assertTrue(any("shipped file without meta: package.json" in message for message in missing.violations))
        self.assertTrue(any("folderAsset: yes" in message for message in missing.violations))
        self.assertTrue(any("orphan meta" in message for message in missing.violations))
        self.assertTrue(any("32-hex guid" in message for message in missing.violations))
        self.meta(self.root, "Runtime/Foo.cs", GUIDS["Runtime"])
        collision = collect_assets(self.root, paths)
        self.assertTrue(any("duplicate guid" in message for message in collision.violations))

    def test_implicit_npm_entry_points_invalidate_cached_archives(self) -> None:
        for index, field in enumerate(("main", "bin", "browser")):
            with self.subTest(field=field):
                root = self.fixture(f"entry-{field}")
                document = json.loads((root / "package.json").read_bytes())
                entry = root / "entry.js"
                entry.write_text("entry before\n")
                self.meta(root, "entry.js", f"{100 + index:032x}")
                document["files"].append("entry.js.meta")
                document[field] = {"test-cli": "entry.js"} if field == "bin" else "entry.js"
                (root / "package.json").write_bytes(json.dumps(document).encode())
                self.assertIn("entry.js", packaged_list(root).files)
                before = artifact_cache_key(root, "")
                cached = export_unitypackage(root, use_cache=True)
                entry.write_text("edited entry content\n")
                self.assertNotEqual(artifact_cache_key(root, ""), before)
                self.assertNotEqual(export_unitypackage(root, use_cache=True).buffer, cached.buffer)

    def test_removing_empty_folder_invalidates_cached_archive(self) -> None:
        folder = self.root / "Runtime/Empty"
        folder.mkdir()
        self.meta(self.root, "Runtime/Empty", "f" * 32, folder=True)
        cached = export_unitypackage(self.root, use_cache=True)
        self.assertEqual(cached.meta.folderCount, 2)
        folder.rmdir()
        with self.assertRaisesRegex(ValueError, "orphan meta"):
            export_unitypackage(self.root, use_cache=True)

    def test_cache_preserves_known_bytes_and_invalidates_inputs(self) -> None:
        result = export_unitypackage(self.root, use_cache=True)
        key = artifact_cache_key(self.root, "")
        assert key is not None
        entry = cache_directory(self.root) / f"{key}.unitypackage"
        self.assertEqual(entry.read_bytes(), result.buffer)
        with patch("release.export_unitypackage.packaged_list", side_effect=AssertionError("cache miss")):
            self.assertEqual(export_unitypackage(self.root, use_cache=True), result)
        entry.write_bytes(b"corrupted")
        self.assertIsNone(read_cached(self.root, key))
        self.assertEqual(export_unitypackage(self.root, use_cache=True), result)
        (self.root / "Runtime/Foo.cs").write_bytes(b"// newly edited\n")
        fresh = artifact_cache_key(self.root, "")
        self.assertNotEqual(key, fresh)
        after = export_unitypackage(self.root, use_cache=True)
        self.assertNotEqual(result.buffer, after.buffer)
        (self.root / "Runtime/Analyzers/Payload.dll").write_bytes(b"excluded")
        self.assertEqual(artifact_cache_key(self.root, ""), fresh)
        self.assertEqual(export_unitypackage(self.root, use_cache=True), after)
        self.assertEqual(list((self.root / "Runtime").rglob("*.tmp")), [])

    def test_cli_refuses_incomplete_package_before_writing(self) -> None:
        (self.root / "Runtime/Foo.cs.meta").unlink()
        output = self.base / "output.unitypackage"
        command = [sys.executable, str(SCRIPTS / "release/export_unitypackage.py"),
                   "--package-root", str(self.root), "--out", str(output)]
        bad = subprocess.run(command, capture_output=True, text=True, timeout=30)
        self.assertEqual(bad.returncode, 1, bad.stderr)
        self.assertIn("shipped file without meta: Runtime/Foo.cs", bad.stderr)
        self.assertFalse(output.exists())
        self.meta(self.root, "Runtime/Foo.cs", GUIDS["Runtime/Foo.cs"])
        good = subprocess.run([*command, "--json"], capture_output=True, text=True, timeout=30)
        self.assertEqual(good.returncode, 0, good.stderr)
        self.assertEqual(json.loads(good.stdout)["fileCount"], 3)
        self.assertTrue(gzip.decompress(output.read_bytes()).endswith(bytes(1024)))


if __name__ == "__main__":
    unittest.main()
