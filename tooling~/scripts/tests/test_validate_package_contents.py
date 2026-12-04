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

        self.write("package.json", json.dumps({
            "name": "dxt-package-validator-fixture",
            "version": "1.0.0",
            "files": [
                "README.md", "README.md.meta", "LICENSE", "LICENSE.meta",
                "CHANGELOG.md", "CHANGELOG.md.meta",
                "package.json.meta", "Runtime", "Runtime.meta", "Editor", "Editor.meta",
            ],
        }))
        for entry in ("README.md", "LICENSE", "CHANGELOG.md", "Runtime/café.txt"):
            self.write(entry, "fixture\n")
        for assembly in (
            "Runtime/WallstopStudios.DxCommandTerminal.asmdef",
            "Editor/WallstopStudios.DxCommandTerminal.Editor.asmdef",
        ):
            self.write(assembly, json.dumps({"name": Path(assembly).stem}))
        for entry in (
            "README.md", "LICENSE", "CHANGELOG.md", "package.json", "Runtime", "Editor",
            "Runtime/café.txt", "Runtime/WallstopStudios.DxCommandTerminal.asmdef",
            "Editor/WallstopStudios.DxCommandTerminal.Editor.asmdef",
        ):
            self.write(f"{entry}.meta", "fileFormatVersion: 2\n")
        self.git("add", ".")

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
        self.assertIn("16 entries checked; all content checks passed", result.stdout)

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


if __name__ == "__main__":
    unittest.main()
