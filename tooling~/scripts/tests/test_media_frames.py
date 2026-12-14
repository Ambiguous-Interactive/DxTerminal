"""Contract for the frames used in documentation and store screenshots."""

from pathlib import Path
import struct
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unity import media_frames as media, package_tests as runner


def sample(width: int, height: int, *, color: int = 2, seed: int = 0) -> bytes:
    def chunk(kind: bytes, payload: bytes) -> bytes:
        return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", zlib.crc32(kind + payload))

    pixels = (b"\0" + bytes((seed + i) % 256 for i in range(3 * width))) * height
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, color, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))


class FrameTests(unittest.TestCase):
    def test_identical_capture_for_two_states_needs_a_recapture(self) -> None:
        with TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "revision").write_text("a" * 40, encoding="ascii")
            source = root / "docs/s"
            source.mkdir(parents=True)
            data = sample(1600, 900)
            (source / "S1.png").write_bytes(data)
            (source / "S2.png").write_bytes(data)
            with self.assertRaisesRegex(ValueError, "S2.png.*S1.png"):
                media.verify(root, "docs", "a" * 40)

    def test_complete_matrix(self) -> None:
        frames = media.expected("all")
        self.assertEqual(len(frames), 111)
        self.assertEqual(len(media.expected("docs")), 33)
        self.assertEqual(len(media.expected("baseline")), 60)
        self.assertEqual(len(media.expected("store")), 18)
        for size in "sml":
            for state in ("S1", "S2", "S3", "S4", "S5", "S6", "E1", "E2", "E3", "E4"):
                self.assertEqual(frames[f"docs/{size}/{state}.png"], (1600, 900))
                self.assertEqual(frames[f"baseline/397x489/{size}/{state}.png"], (397, 489))
                self.assertEqual(frames[f"baseline/640x360/{size}/{state}.png"], (640, 360))
            self.assertEqual(frames[f"docs/{size}/Search.png"], (1600, 900))
            self.assertNotIn(f"baseline/397x489/{size}/Search.png", frames)
            for shot in range(1, 7):
                self.assertEqual(frames[f"store/{size}/{shot:02}.png"], (2400, 1300))
        with self.assertRaises(ValueError):
            media.expected("unknown")

    def test_rgb_png_required(self) -> None:
        data = sample(2, 2)
        self.assertEqual(media.pixels(data, (2, 2)), (b"\x00\x00\x01\x02\x03\x04\x05" * 2))
        for broken in (b"", data[:-1], data + b"x", data[:-9] + b"\xff" + data[-8:],
                       sample(2, 2, color=6), sample(2, 2, color=3), sample(1, 2)):
            with self.subTest(length=len(broken)), self.assertRaises(ValueError):
                media.pixels(broken, (2, 2))

    def test_a_missing_or_stale_set_cannot_be_published(self) -> None:
        with TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "revision").write_text("a" * 40, encoding="ascii")
            with self.assertRaisesRegex(ValueError, "revision"):
                media.verify(root, "all", "b" * 40)
            with self.assertRaisesRegex(ValueError, "missing .*S1.png"):
                media.verify(root, "docs", "a" * 40)

    def test_only_modern_graphics_runs_request_and_keep_verified_frames(self) -> None:
        with TemporaryDirectory() as folder:
            root, revision = Path(folder), "a" * 40
            self.assertIsNone(runner.request_media(root, "6000.5.2f1", False, revision))
            self.assertIsNone(runner.request_media(root, "2021.3.45f1", True, revision))
            self.assertFalse((root / ".artifacts").exists())
            path = runner.request_media(root, "6000.5.2f1", True, revision)
            assert path is not None
            self.assertEqual(path, root / ".artifacts/media" / revision)
            self.assertEqual((path.parent / "request").read_text().splitlines(), ["all", revision])
            out = root / "frames"
            with self.assertRaisesRegex(ValueError, "revision"):
                runner.retain_media(path, out, revision)
            self.assertFalse(out.exists())
            (path / "docs").mkdir(parents=True)
            (path / "revision").write_text(revision)
            (path / "docs/frame.png").write_bytes(sample(2, 2))
            (path / "other").write_text("unrelated")
            with patch.object(media, "expected", return_value={"docs/frame.png": (2, 2)}):
                self.assertEqual(runner.retain_media(path, out, revision), 1)
            self.assertEqual((out / "docs/frame.png").read_bytes(), sample(2, 2))
            self.assertEqual((out / "revision").read_text(), revision)
            self.assertFalse((out / "other").exists())
