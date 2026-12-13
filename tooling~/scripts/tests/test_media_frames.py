"""Contract for the frames used in documentation and store screenshots."""

from pathlib import Path
import struct
import sys
from tempfile import TemporaryDirectory
import unittest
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
    def test_device_evidence_checks_every_frame_and_its_source_size(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            names = ("selection", "expanded", "triage", "severity", "matches", "narrow")
            for seed, name in enumerate(names):
                (root / (name + ".png")).write_bytes(sample(20, 10, seed=seed))
            log = root / "devices.txt"
            log.write_text("start Check graphics=Direct3D11 screen=20x10 safe=20x10\n", encoding="utf-8")
            self.assertEqual(runner.verify_devices(root), 6)
            for seed, name in enumerate(names):
                frame = root / (name + ".png")
                with self.subTest(frame=name):
                    frame.unlink()
                    with self.assertRaisesRegex(ValueError, name):
                        runner.verify_devices(root)
                    for damaged in (sample(20, 10)[:-4], sample(12, 10), sample(20, 10, color=6)):
                        frame.write_bytes(damaged)
                        with self.assertRaisesRegex(ValueError, name):
                            runner.verify_devices(root)
                    frame.write_bytes(sample(20, 10, seed=seed))
            (root / "narrow.png").write_bytes((root / "matches.png").read_bytes())
            with self.assertRaisesRegex(ValueError, "narrow"):
                runner.verify_devices(root)
            for bad in ("", "start Check graphics=Null screen=20x10 ", "start Check graphics=Direct3D11 screen=0x1 "):
                log.write_text(bad, encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "devices.txt"):
                    runner.verify_devices(root)

    def test_action_review_needs_a_different_image_at_each_fixed_size(self) -> None:
        with TemporaryDirectory() as directory:
            before = Path(directory) / "before"
            after = Path(directory) / "after"
            before.mkdir()
            after.mkdir()
            for theme in ("dark", "classic"):
                for layout, size in (("wide", (1280, 720)), ("touch", (390, 844))):
                    name = f"{theme}-{layout}.png"
                    (before / name).write_bytes(sample(*size))
                    (after / name).write_bytes(sample(*size, seed=1))
            hashes = runner.compare_action_frames(before, after)
            self.assertEqual(len(hashes), 4)
            for name, (original, updated) in hashes.items():
                self.assertNotEqual(original, updated, name)
            last = "classic-touch.png"
            (after / last).write_bytes((before / last).read_bytes())
            with self.assertRaisesRegex(ValueError, last):
                runner.compare_action_frames(before, after)
            (after / last).write_bytes(sample(1280, 720))
            with self.assertRaisesRegex(ValueError, "390x844"):
                runner.compare_action_frames(before, after)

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
