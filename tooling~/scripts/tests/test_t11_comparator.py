"""Pin the T11 pixel gate and evidence output without Unity."""

from __future__ import annotations

import json
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from t11.comparator import (
    PNG_SIGNATURE, Image, compare_images, compare_scenario, decode_png, difference_images,
    emit_comparison_artifacts, encode_png, environment_key, png_chunk, provenance_of,
)


def png(width: int, height: int, color: int, rows: bytes, *, depth: int = 8) -> bytes:
    header = struct.pack(">IIBBBBB", width, height, depth, color, 0, 0, 0)
    return PNG_SIGNATURE + png_chunk(b"IHDR", header) + png_chunk(b"IDAT", zlib.compress(rows)) + png_chunk(b"IEND", b"")


class ComparatorTests(unittest.TestCase):
    def test_codec_round_trip_and_supported_layouts(self) -> None:
        rgba = Image(2, 1, bytes((2, 5, 10, 255, 42, 45, 50, 19)))
        self.assertEqual(decode_png(encode_png(rgba)), rgba)
        for color, row, pixel in (
            (0, b"\x00\x17", b"\x17\x17\x17\xff"),
            (2, b"\x00\x17\x18\x19", b"\x17\x18\x19\xff"),
            (4, b"\x00\x17\x30", b"\x17\x17\x17\x30"),
            (6, b"\x00\x17\x18\x19\x30", b"\x17\x18\x19\x30"),
        ):
            with self.subTest(color=color):
                self.assertEqual(decode_png(png(1, 1, color, row)).data, pixel)

    def test_all_png_row_filters(self) -> None:
        expected = bytes((20, 20, 20, 255, 40, 40, 40, 255, 60, 60, 60, 255, 80, 80, 80, 255))
        for filter_mode, second in ((0, (60, 80)), (1, (60, 20)), (2, (40, 40)), (3, (50, 30)), (4, (40, 20))):
            with self.subTest(mode=filter_mode):
                data = bytes((0, 20, 40, filter_mode, *second))
                self.assertEqual(decode_png(png(2, 2, 0, data)).data, expected)

    def test_damage_fails_closed(self) -> None:
        valid = png(1, 1, 0, b"\0\x05")
        for damaged in (
            b"", valid[:-1], valid[:31] + bytes((valid[31] ^ 1,)) + valid[32:],
            png(1, 1, 3, b"\0\x05"), png(1, 1, 0, b"\0\x05", depth=4),
            png(1, 1, 0, b"\x05\x05"), png(1, 2, 0, b"\0\x05"), valid + b"junk",
        ):
            with self.subTest(damaged=damaged[:16]):
                with self.assertRaisesRegex(ValueError, "undecodable PNG"):
                    decode_png(damaged)

    def test_tolerance_and_exact_threshold(self) -> None:
        pixel = b"\x40\x60\x80\xff"
        source = Image(1000, 1, pixel * 1000)
        self.assertTrue(compare_images(source, source).identical)
        for changed, expected in ((1, True), (2, False), (30, False)):
            data = b"\x42" + pixel[1:]
            comparison = compare_images(source, Image(1000, 1, data * changed + pixel * (1000 - changed)))
            self.assertEqual(comparison.passed, expected)
            self.assertEqual(comparison.violationCount, changed)
            self.assertEqual(comparison.maxChannelDelta, 2)
            self.assertEqual(len(comparison.samples), min(8, changed))
            self.assertEqual(comparison.samples[0].x, 0)
        tolerated = compare_images(source, Image(1000, 1, (b"\x41" + pixel[1:]) * 1000))
        self.assertEqual(tolerated.violationCount, 0)
        mismatch = compare_images(source, Image(500, 2, pixel * 1000))
        self.assertFalse(mismatch.passed)
        self.assertIsNotNone(mismatch.dimensionMismatch)

    def test_review_artifacts_distinguish_violations_from_tolerance(self) -> None:
        baseline = Image(3, 1, bytes((50, 50, 50, 255)) * 3)
        actual = Image(3, 1, bytes((54, 50, 50, 255, 51, 50, 50, 255, 50, 50, 50, 255)))
        comparison = compare_images(baseline, actual)
        difference, overlay = difference_images(baseline, actual, comparison)
        self.assertEqual(difference.data, b"\xff\x14\x14\xff\xb4\xb4\x14\xff" + bytes((20,)) * 4)
        self.assertEqual(overlay.data, b"\xff\0\0\xff" + b"\x06\x06\x06\xff" * 2)
        custom = compare_images(baseline, actual, tolerance=4)
        self.assertTrue(custom.passed)
        with tempfile.TemporaryDirectory() as folder:
            written = Path(folder)
            metadata = {
                "unityVersion": "6000.5.2f1", "graphicsApi": "Metal", "colorSpace": "Linear",
                "theme": "dark", "font": None, "width": 3, "height": 1, "logicalScale": 1,
            }
            outcome = compare_scenario(encode_png(baseline), encode_png(actual), metadata, metadata)
            emit_comparison_artifacts(written, encode_png(baseline), encode_png(actual), outcome)
            self.assertEqual({entry.name for entry in written.iterdir()},
                             {"baseline.png", "actual.png", "diff.png", "overlay.png", "report.json"})
            self.assertFalse(json.loads((written / "report.json").read_bytes())["pass"])

    def test_identical_pixels_cannot_hide_invalid_provenance(self) -> None:
        valid: dict[str, object] = {
            "unityVersion": "6000.5.2f1", "graphicsApi": "Metal", "colorSpace": "Linear",
            "theme": "dark", "font": None, "width": 1, "height": 1, "logicalScale": 1,
        }
        pixels = encode_png(Image(1, 1, bytes(4)))
        self.assertTrue(compare_scenario(pixels, pixels, valid, {**valid, "logicalScale": 1.0}).passed)
        for field in valid:
            incomplete = dict(valid)
            del incomplete[field]
            with self.subTest(missing=field):
                self.assertFalse(compare_scenario(pixels, pixels, incomplete, incomplete).passed)
        for field, value in (("width", True), ("height", True), ("logicalScale", True), ("unityVersion", ""),
                             ("colorSpace", " "), ("graphicsApi", 12), ("theme", []), ("font", False)):
            broken = {**valid, field: value}
            with self.subTest(field=field, value=value):
                self.assertFalse(compare_scenario(pixels, pixels, broken, broken).passed)
                self.assertFalse(compare_scenario(pixels, pixels, valid, broken).passed)
        for field in ("unityVersion", "colorSpace", "graphicsApi"):
            with self.subTest(key=field), self.assertRaisesRegex(ValueError, field):
                environment_key({**valid, field: ""})
        wrong = {**valid, "height": 2}
        outcome = compare_scenario(pixels, pixels, wrong, wrong)
        self.assertFalse(outcome.passed)
        self.assertIsNone(outcome.result)

    def test_every_provenance_field_must_match_before_decode(self) -> None:
        manifest = {
            "unityVersion": "6000.4.6f1", "graphicsApi": "Direct3D 11", "colorSpace": "Gamma",
            "resolution": {"width": 32, "height": 24}, "logicalScale": 1.5, "theme": "dark", "font": None,
        }
        expected = provenance_of(manifest)
        self.assertEqual(environment_key(expected), "6000.4.6f1-direct3d-11-gamma-32x24-scale1.5")
        for key in expected:
            with self.subTest(key=key):
                outcome = compare_scenario(b"junk", b"bad", expected, {**expected, key: "different"})
                self.assertFalse(outcome.passed)
                self.assertIsNone(outcome.result)
                self.assertTrue(outcome.problems[0].startswith(f"{key}:"))
        for scale in (0, float("nan"), "bad"):
            with self.subTest(scale=scale), self.assertRaisesRegex(ValueError, "logicalScale"):
                environment_key({**expected, "logicalScale": scale})


if __name__ == "__main__":
    unittest.main()
