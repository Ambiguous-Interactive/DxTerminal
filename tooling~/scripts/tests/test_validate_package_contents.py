"""Run the validator against real npm archives from a scratch Git worktree."""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "release" / "validate_package_contents.py"
FONT_GUID = "0123456789abcdef0123456789abcdef"
UNSHIPPED_GUID = "abcdef0123456789abcdef0123456789"


class PackageValidationTests(unittest.TestCase):
    def setUp(self) -> None:
        workspace = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="dxt package & ")))
        self.root = workspace / "repo"
        self.temp = workspace / "pack temp & files"
        self.temp.mkdir()
        self.script = self.root / "tooling~" / "scripts" / "release" / SCRIPT.name
        self.script.parent.mkdir(parents=True)
        shutil.copyfile(SCRIPT, self.script)
        self.git("init", "-q")
        self.git("config", "core.quotePath", "true")
        self.git("config", "core.autocrlf", "false")

        self.files = [
            "README.md", "README.md.meta", "LICENSE", "LICENSE.meta",
            "CHANGELOG.md", "CHANGELOG.md.meta", "package.json.meta",
            "Runtime", "Runtime.meta", "Editor", "Editor.meta",
            "Fonts", "Fonts.meta", "Packs", "Packs.meta",
            "!Runtime/Internal.dll", "!Runtime/Internal.dll.meta",
        ]
        self.write_manifest()
        for entry in ("README.md", "LICENSE", "CHANGELOG.md", "Runtime/café.txt"):
            self.write(entry, "fixture\n")
        for assembly in (
            "Runtime/WallstopStudios.DxCommandTerminal.asmdef",
            "Editor/WallstopStudios.DxCommandTerminal.Editor.asmdef",
        ):
            self.write(assembly, json.dumps({"name": Path(assembly).stem}))
        for entry in (
            "README.md", "LICENSE", "CHANGELOG.md", "package.json", "Runtime", "Editor",
            "Fonts", "Packs", "Runtime/Internal.dll", "Packs/FontPack.asset",
            "Runtime/café.txt", "Runtime/WallstopStudios.DxCommandTerminal.asmdef",
            "Editor/WallstopStudios.DxCommandTerminal.Editor.asmdef",
        ):
            self.write(f"{entry}.meta", "fileFormatVersion: 2\n")
        self.write("Runtime/Internal.dll", "internal payload\n")
        self.write("Fonts/Referenced.ttf", "font fixture\n")
        self.write("Fonts/Referenced.ttf.meta", f"guid: {FONT_GUID}\n")
        self.write("Packs/FontPack.asset", f"reference: {{guid: {FONT_GUID}}}\n")
        self.git("add", ".")

    def write_manifest(self) -> None:
        self.write("package.json", json.dumps({
            "name": "dxt-package-validator-fixture",
            "version": "1.0.0",
            "files": self.files,
        }))

    def git(self, *args: str) -> None:
        subprocess.run(["git", *args], cwd=self.root, capture_output=True, check=True)

    def write(self, entry: str, text: str) -> None:
        file = self.root / entry
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(text, encoding="utf-8")

    def validate(self) -> subprocess.CompletedProcess[str]:
        result = subprocess.run(
            [sys.executable, str(self.script)],
            cwd=self.temp,
            env={
                **os.environ,
                "TEMP": str(self.temp),
                "TMP": str(self.temp),
                "TMPDIR": str(self.temp),
                "PYTHONIOENCODING": "utf-8",
            },
            capture_output=True, encoding="utf-8", check=False,
        )
        self.assertEqual(0, len(list(self.temp.glob("dxt-pack-*"))), result.stderr)
        return result

    def test_accepts_tracked_unicode_paths_and_cleans_up_archive(self) -> None:
        result = self.validate()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("22 entries checked; all content checks passed", result.stdout)

    def test_reports_distinct_tracking_and_metadata_failures(self) -> None:
        (self.root / "Runtime" / "café.txt.meta").unlink()
        self.write("Runtime/extra.txt", "untracked\n")
        result = self.validate()
        self.assertEqual(1, result.returncode, result.stdout)
        for message in (
            "tracked file missing from tarball: Runtime/café.txt.meta",
            "untracked or unallowed file shipped in tarball: Runtime/extra.txt",
            "shipped file without meta: Runtime/café.txt",
            "shipped file without meta: Runtime/extra.txt",
        ):
            with self.subTest(message=message):
                self.assertIn(message, result.stderr)

    def test_rejects_an_excluded_source_file(self) -> None:
        source = "Runtime/Excluded.cs"
        self.write(source, "internal class Excluded {}\n")
        self.git("add", source)
        self.files.append(f"!{source}")
        self.write_manifest()

        result = self.validate()
        self.assertEqual(1, result.returncode, result.stdout)
        self.assertIn(f"internal-only exclusion covers a non-payload file: {source}", result.stderr)
        self.assertIn("1 problem(s) found", result.stdout)

    def test_reports_an_unused_font_and_an_unresolved_pack_reference(self) -> None:
        self.write("Packs/FontPack.asset", f"reference: {{guid: {UNSHIPPED_GUID}}}\n")

        result = self.validate()
        self.assertEqual(1, result.returncode, result.stdout)
        self.assertIn("shipped font not referenced by any asset pack (payload bloat): Fonts/Referenced.ttf", result.stderr)
        self.assertIn(f"asset pack references an asset missing from the tarball (guid {UNSHIPPED_GUID})", result.stderr)
        self.assertIn("2 problem(s) found", result.stdout)


if __name__ == "__main__":
    unittest.main()
