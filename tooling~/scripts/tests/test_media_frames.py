"""Contract for the frames used in documentation and store screenshots."""

from pathlib import Path
import struct
import sys
from tempfile import TemporaryDirectory
import unittest
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unity import media_frames as media


def sample(width: int, height: int, *, color: int = 2) -> bytes:
    def chunk(kind: bytes, payload: bytes) -> bytes:
        return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", zlib.crc32(kind + payload))

    pixels = (b"\0" + bytes(range(3 * width))) * height
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, color, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))


class FrameTests(unittest.TestCase):
    def test_complete_matrix(self) -> None:
        frames = media.expected("all")
        self.assertEqual(len(frames), 108)
        self.assertEqual(len(media.expected("docs")), 30)
        self.assertEqual(len(media.expected("baseline")), 60)
        self.assertEqual(len(media.expected("store")), 18)
        for size in "sml":
            for state in ("S1", "S2", "S3", "S4", "S5", "S6", "E1", "E2", "E3", "E4"):
                self.assertEqual(frames[f"docs/{size}/{state}.png"], (1600, 900))
                self.assertEqual(frames[f"baseline/397x489/{size}/{state}.png"], (397, 489))
                self.assertEqual(frames[f"baseline/640x360/{size}/{state}.png"], (640, 360))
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
