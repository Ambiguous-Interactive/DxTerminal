"""Validate capture evidence and compare pinned baselines without a Unity Editor."""

from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from t11.capture_evidence import inspect_run, manifest_problems, recent_manifests
from t11.comparator import Image, encode_png, environment_key, provenance_of

SCENARIO = "CapturesTerminalSmallSurface"
NEGATIVE = "BlankRenderFailsBounds"
DIRECTORY = "2026-09-21T20-00-00-000Z"
ENVIRONMENT = {
    "unityVersion": "6000.5.2f1", "graphicsApi": "Direct3D12", "colorSpace": "Linear",
    "resolution": {"width": 4, "height": 4}, "logicalScale": 1,
}


def image(shade: int) -> bytes:
    return encode_png(Image(4, 4, bytes((shade, shade, shade, 255)) * 16))


def manifest(name: str, **overrides: object) -> dict[str, object]:
    return {
        **ENVIRONMENT, "scenario": name, "capturedUtc": "2026-09-21T20:00:00.000Z",
        "complete": True, "theme": "dark-theme", "font": None, "png": f"{name}.png",
        "metrics": {"distinctColors": 12, "backgroundFraction": 0.62, "pngBytes": len(image(0))},
        "violations": [], **overrides,
    }


class CaptureEvidence(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.repo = Path(directory.name)
        self.capture_root = self.repo / ".artifacts/t4"
        artifact = manifest(SCENARIO)
        self.baseline = self.repo / "Tests/Runtime/Capture/Baselines~" / environment_key(provenance_of(artifact))

    def capture(
        self, name: str = SCENARIO, directory: str = DIRECTORY, *, pixels: bytes | None = None, **overrides: object,
    ) -> Path:
        room = self.capture_root / directory
        room.mkdir(parents=True, exist_ok=True)
        path = room / f"{name}.manifest.json"
        path.write_text(json.dumps(manifest(name, **overrides)), encoding="utf-8")
        path.with_name(f"{name}.png").write_bytes(pixels if pixels is not None else image(0))
        return path

    def store(self, entry: object = None, **extra_env: object) -> None:
        self.baseline.mkdir(parents=True, exist_ok=True)
        (self.baseline / f"{SCENARIO}.png").write_bytes(image(0))
        index = {
            "version": 1, "environment": {**ENVIRONMENT, **extra_env},
            "scenarios": {SCENARIO: {"theme": "dark-theme", "font": None, "png": f"{SCENARIO}.png"}} if entry is None else entry,
        }
        (self.baseline / "index.json").write_text(json.dumps(index), encoding="utf-8")

    def test_manifest_requires_current_complete_or_deliberately_incomplete_evidence(self) -> None:
        self.assertEqual(manifest_problems(manifest(SCENARIO), expect_complete=True), [])
        self.assertEqual(
            manifest_problems(manifest(NEGATIVE), expect_complete=False),
            ["expected an incomplete manifest (negative control must fail bounds)"],
        )
        for changes, fragment in (
            ({"violations": "not an array", "complete": False}, "violations must be an array"),
            ({"violations": ["blank"]}, "complete manifest must have no violations"),
            ({"complete": False, "violations": ["blank"]}, "capture incomplete: blank"),
            ({"resolution": {"width": True, "height": 4}}, "resolution must record"),
            ({"png": "../old.png"}, "beside its manifest"),
            ({"metrics": {"distinctColors": 10**400, "backgroundFraction": 0.1, "pngBytes": 1}}, "metrics must record"),
        ):
            with self.subTest(changes=changes):
                self.assertTrue(any(fragment in issue for issue in manifest_problems(manifest(SCENARIO, **changes), expect_complete=True)))
        self.assertEqual(
            manifest_problems(manifest(NEGATIVE, complete=False, violations=["blank"]), expect_complete=False), [],
        )

    def test_collection_prefers_current_run_timestamp_before_file_mtime(self) -> None:
        previous = self.capture(directory="2026-09-21T19-59-59-999Z")
        first = self.capture()
        newest = self.capture(directory="2026-09-21T20-00-01-000Z")
        malformed = self.capture(directory="2026-02-30T20-00-00-000Z")
        other = self.capture(NEGATIVE, complete=False, violations=["blank"])
        for file, offset in ((previous, 60), (first, 1), (newest, 3), (malformed, 99), (other, 2)):
            os.utime(file, (offset, offset))
        self.assertEqual(recent_manifests(self.capture_root, 1790020800000), [other, newest])
        self.assertEqual(recent_manifests(self.capture_root / "missing", 0), [])

    def test_validated_reports_portable_messages_and_pending_baselines(self) -> None:
        self.capture()
        self.capture(NEGATIVE, complete=False, violations=["blank"])
        report = inspect_run(self.repo, 0, [SCENARIO, NEGATIVE, "NeverCaptured"])
        self.assertEqual(set(report["validated"]), {SCENARIO, NEGATIVE})
        self.assertEqual(report["problems"], ["no valid manifest captured for NeverCaptured"])
        self.assertTrue(any("No T11 baseline store" in message for message in report["messages"]))
        self.store({})
        report = inspect_run(self.repo, 0, [SCENARIO, NEGATIVE])
        self.assertEqual(report["problems"], [])
        self.assertTrue(any("pending baseline" in message for message in report["messages"]))

    def test_pixels_provenance_and_bare_index_filename(self) -> None:
        self.store()
        self.capture()
        identical = inspect_run(self.repo, 0, [SCENARIO])
        self.assertTrue(any("baseline ok" in line and "byte-identical" in line for line in identical["messages"]))
        self.capture(pixels=image(200))
        changed = inspect_run(self.repo, 0, [SCENARIO])
        self.assertIn("pixels differ from the baseline", changed["problems"][0])
        artifact = Path(changed["problems"][0].split("review artifacts at ", 1)[1])
        self.assertEqual({entry.name for entry in artifact.iterdir()}, {"baseline.png", "actual.png", "diff.png", "overlay.png", "report.json"})
        self.capture(theme="contrast")
        wrong_theme = inspect_run(self.repo, 0, [SCENARIO])
        self.assertIn("baseline provenance mismatch", wrong_theme["problems"][0])
        self.store({SCENARIO: {"png": "../other.png"}})
        invalid_index = inspect_run(self.repo, 0, [SCENARIO])
        self.assertIn("baseline index png must be the bare filename", invalid_index["problems"][0])
        self.store({SCENARIO: None})
        null_entry = inspect_run(self.repo, 0, [SCENARIO])
        self.assertIn("baseline index entry", null_entry["problems"][0])

    def test_cli_retains_bad_files_in_evidence_report(self) -> None:
        bad = self.capture()
        bad.write_bytes(b"invalid JSON")
        command = [
            sys.executable, str(SCRIPTS / "t11/capture_evidence.py"),
            "--repo-root", str(self.repo), "--since-ms", "0", "--", SCENARIO,
        ]
        result = subprocess.run(command, check=True, stdout=subprocess.PIPE, text=True)
        report = json.loads(result.stdout)
        self.assertEqual(report["validated"], [])
        self.assertIn("unreadable", report["problems"][0])
        self.assertEqual(report["problems"][1], f"no valid manifest captured for {SCENARIO}")


if __name__ == "__main__":
    unittest.main()
