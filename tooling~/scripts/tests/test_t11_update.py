"""Drive the T11 promotion path with isolated capture and baseline stores."""

from __future__ import annotations

from collections.abc import Mapping

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from t11.comparator import Image, encode_png, read_baseline_index
from t11.update import Promotion, baseline_writer, load_registry, newest_manifests, promote_run

FIRST = "CapturesSurfaceA"
SECOND = "CapturesSurfaceB"
ENVIRONMENT = "6000.4.6f1-metal-linear-32x24-scale1"


class PromotionTests(unittest.TestCase):
    def setUp(self) -> None:
        fixture = tempfile.TemporaryDirectory()
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name)
        self.run_dir = self.root / "run"
        self.store = self.root / "store"
        self.artifacts = self.root / "artifacts"

    def capture(self, name: str, *, stamp: str = "run-1", seed: int = 0,
                changes: Mapping[str, object] | None = None, **overrides: object) -> Path:
        path = self.run_dir / stamp
        path.mkdir(parents=True, exist_ok=True)
        pixels = encode_png(Image(32, 24, bytes((20, 42 + seed, 100, 255)) * (32 * 24)))
        manifest = {
            "scenario": name, "capturedUtc": "2026-12-05T21:20:00Z", "complete": True,
            "resolution": {"width": 32, "height": 24}, "logicalScale": 1, "colorSpace": "Linear",
            "unityVersion": "6000.4.6f1", "graphicsApi": "Metal", "theme": "dark",
            "font": None, "png": f"{name}.png", "violations": [],
            "metrics": {"distinctColors": 2, "backgroundFraction": 0.62, "backgroundRgb": "#142A64", "pngBytes": len(pixels)},
            **(changes or {}), **overrides,
        }
        (path / f"{name}.png").write_bytes(pixels)
        entry = path / f"{name}.manifest.json"
        entry.write_text(json.dumps(manifest), encoding="utf-8")
        return entry

    def promote(self, *scenarios: str) -> tuple[list[Promotion], list[str]]:
        return promote_run(self.run_dir, self.store, self.artifacts, scenarios, (FIRST, SECOND))

    def test_manifest_order_and_newest_tie(self) -> None:
        first = self.capture(FIRST, stamp="a")
        latest = self.capture(FIRST, stamp="z")
        second = self.capture(SECOND)
        os.utime(first, ns=(1700000000000000000, 1700000000000000000))
        os.utime(latest, ns=(1700000000000000000, 1700000000000000000))
        matches = newest_manifests(self.run_dir, (SECOND, FIRST, "Missing"))
        self.assertEqual([item.file if item else None for item in matches], [second, latest, None])

    def test_pinned_and_variant_coverage(self) -> None:
        self.capture(FIRST)
        self.capture(SECOND)
        result, problems = self.promote(FIRST, SECOND)
        self.assertEqual(problems, [])
        self.assertEqual([item.verdict for item in result], ["new", "new"])
        index = read_baseline_index(self.store, ENVIRONMENT)
        assert index is not None
        self.assertTrue(index["environment"]["pinned"])
        self.assertEqual(tuple(index["scenarios"]), (FIRST, SECOND))
        self.capture("CapturesVariant", graphicsApi="Vulkan")
        result, problems = self.promote("CapturesVariant")
        self.assertEqual(problems, [])
        index = read_baseline_index(self.store, result[0].env_key)
        assert index is not None
        self.assertFalse(index["environment"]["pinned"])

    def test_repeat_preserves_capture_bytes_and_reports_drift(self) -> None:
        self.capture(FIRST)
        self.assertEqual(self.promote(FIRST)[1], [])
        path = self.store / ENVIRONMENT / "index.json"
        before = path.read_bytes()
        self.capture(FIRST, capturedUtc="later")
        repeat, problems = self.promote(FIRST)
        self.assertEqual(problems, [])
        self.assertEqual(repeat[0].verdict, "identical")
        self.assertEqual(path.read_bytes(), before)

        self.capture(FIRST, seed=9, capturedUtc="new")
        changed, problems = self.promote(FIRST)
        self.assertEqual(problems, [])
        self.assertEqual(changed[0].verdict, "changed")
        self.assertFalse(changed[0].gate)
        folder = changed[0].artifacts
        assert folder is not None
        self.assertTrue((folder / "report.json").is_file())
        self.assertEqual(json.loads(path.read_bytes())["scenarios"][FIRST]["capturedUtc"], "new")

    def test_invalid_capture_cannot_partially_write(self) -> None:
        self.capture(FIRST)
        cases = (
            ({"complete": False, "violations": ["bounds"]}, "capture incomplete"),
            ({"scenario": "../../wrong"}, "does not match"),
            ({"png": "../wrong.png"}, "beside its manifest"),
            ({"colorSpace": ""}, "colorSpace"),
            ({"logicalScale": 0}, "logicalScale"),
            ({"theme": ""}, "theme"),
        )
        for overrides, expected in cases:
            with self.subTest(expected=expected):
                self.capture(SECOND, changes=overrides)
                written, problems = self.promote(FIRST, SECOND)
                self.assertEqual(written, [])
                self.assertIn(expected, "\n".join(problems))
                self.assertFalse(self.store.exists())
        self.capture(SECOND).with_name(f"{SECOND}.png").write_bytes(b"invalid")
        self.assertIn("undecodable PNG", "\n".join(self.promote(FIRST, SECOND)[1]))
        self.assertFalse(self.store.exists())

    def test_concurrent_promotion_cannot_change_the_store(self) -> None:
        self.capture(FIRST)
        with baseline_writer(self.store):
            results, problems = self.promote(FIRST)
        self.assertEqual(results, [])
        self.assertIn("could not acquire the baseline writer lock", " ".join(problems))
        self.assertFalse(self.store.exists())
        self.assertEqual(self.promote(FIRST)[1], [])

    def test_index_commit_failure_restores_baseline_bytes(self) -> None:
        self.capture(FIRST)
        self.assertEqual(self.promote(FIRST)[1], [])
        directory = self.store / ENVIRONMENT
        before = {file.name: file.read_bytes() for file in directory.iterdir()}
        self.capture(FIRST, seed=160)
        original_replace = os.replace

        def fail_index(source: str | os.PathLike[str], destination: str | os.PathLike[str]) -> None:
            if Path(destination) == directory / "index.json":
                raise OSError("test index replacement failure")
            original_replace(source, destination)

        with patch("t11.update.os.replace", side_effect=fail_index):
            results, problems = self.promote(FIRST)
        self.assertEqual(results, [])
        self.assertIn("test index replacement failure", " ".join(problems))
        self.assertEqual({file.name: file.read_bytes() for file in directory.iterdir()}, before)
        self.assertEqual(self.promote(FIRST)[1], [])

    def test_refuses_semantically_mismatched_existing_baseline(self) -> None:
        self.capture(FIRST)
        self.assertEqual(self.promote(FIRST)[1], [])
        file = self.store / ENVIRONMENT / "index.json"
        before = file.read_bytes()
        self.capture(FIRST, theme="light", seed=9)
        result, problems = self.promote(FIRST)
        self.assertEqual(result, [])
        self.assertIn("refusing to promote across provenance", "\n".join(problems))
        self.assertEqual(file.read_bytes(), before)

    def test_malformed_store_cannot_be_extended(self) -> None:
        self.capture(FIRST)
        self.assertEqual(self.promote(FIRST)[1], [])
        self.capture(SECOND)
        path = self.store / ENVIRONMENT / "index.json"
        original = path.read_bytes()
        for field, value in (("logicalScale", True), ("pinned", 0), ("colorSpace", "Gamma"), ("graphicsApi", None)):
            with self.subTest(field=field):
                bad = json.loads(original)
                bad["environment"][field] = value
                path.write_text(json.dumps(bad), encoding="utf-8")
                before = path.read_bytes()
                results, problems = self.promote(SECOND)
                self.assertTrue(problems)
                self.assertEqual(results, [])
                self.assertEqual(path.read_bytes(), before)
                self.assertFalse((path.parent / f"{SECOND}.png").exists())

    def test_missing_or_substituted_png_aborts_the_whole_update(self) -> None:
        first = self.capture(FIRST).with_name(f"{FIRST}.png")
        self.capture(SECOND, png=first.name)
        written, problems = self.promote(FIRST, SECOND)
        self.assertEqual(written, [])
        self.assertIn("match the scenario", " ".join(problems))
        self.assertFalse(self.store.exists())
        second = self.capture(SECOND).with_name(f"{SECOND}.png")
        second.unlink()
        written, problems = self.promote(FIRST, SECOND)
        self.assertEqual(written, [])
        self.assertIn("regular file", " ".join(problems))
        self.assertFalse(self.store.exists())

    def test_wrong_png_size_cannot_be_promoted(self) -> None:
        self.capture(FIRST, metrics={"distinctColors": 2, "backgroundFraction": 0.1, "pngBytes": 1})
        written, problems = self.promote(FIRST)
        self.assertEqual(written, [])
        self.assertIn("pngBytes", " ".join(problems))
        self.assertFalse(self.store.exists())

    def test_cli_matches_registry_and_rejects_unknown_name(self) -> None:
        name = load_registry()[0][0]
        self.capture(name)
        command = [sys.executable, str(SCRIPTS / "t11/update.py"), "--run", str(self.run_dir), "--store", str(self.store),
                   "--artifacts", str(self.artifacts), "--scenarios"]
        invalid = subprocess.run([*command, "Unknown"], capture_output=True, text=True, timeout=10)
        self.assertEqual(invalid.returncode, 2, invalid.stderr)
        self.assertFalse(self.store.exists())
        valid = subprocess.run([*command, name], capture_output=True, text=True, timeout=10)
        self.assertEqual(valid.returncode, 0, valid.stderr)
        self.assertIn("wrote 1 baseline", valid.stdout)


if __name__ == "__main__":
    unittest.main()
