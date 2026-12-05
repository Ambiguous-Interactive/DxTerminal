"""Verify the cache lookup and its Actions output."""

import contextlib
import io
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
import npm_cache_directory


class NpmCacheDirectoryTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.output = self.root / "step output"
        self.cache = self.root / "caf\u00e9 cache=local"
        self.output.write_bytes(b"prior=preserved\n")

    def test_reads_configured_path_from_real_npm(self) -> None:
        env = {key: value for key, value in os.environ.items() if key.lower() != "npm_config_cache"}
        result = subprocess.run(
            [sys.executable, str(SCRIPTS / "npm_cache_directory.py")],
            cwd=self.root,
            env={**env, "NPM_CONFIG_CACHE": str(self.cache), "GITHUB_OUTPUT": str(self.output)},
            capture_output=True,
            timeout=45,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.output.read_bytes(), f"prior=preserved\ndir={self.cache}\n".encode("utf-8"))

    def test_fails_without_writing_when_npm_cannot_supply_a_path(self) -> None:
        for status, stdout, message in (
            (17, f"{self.cache}\n", "status 17"),
            (0, "", "one absolute cache path"),
            (0, "relative/path\n", "one absolute cache path"),
            (0, f"{self.cache}\nextra=value\n", "one absolute cache path"),
            (0, f"{self.cache}\0\n", "one absolute cache path"),
        ):
            with self.subTest(status=status, stdout=stdout):
                result = subprocess.CompletedProcess("npm", status, stdout)
                with (
                    patch.dict(os.environ, {"GITHUB_OUTPUT": str(self.output)}),
                    patch.object(npm_cache_directory.shutil, "which", return_value="npm"),
                    patch.object(npm_cache_directory.subprocess, "run", return_value=result),
                    contextlib.redirect_stderr(io.StringIO()) as stderr,
                ):
                    self.assertEqual(npm_cache_directory.main(), 1)
                self.assertIn(message, stderr.getvalue())
                self.assertEqual(self.output.read_bytes(), b"prior=preserved\n")


if __name__ == "__main__":
    unittest.main()
