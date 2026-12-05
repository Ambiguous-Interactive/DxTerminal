"""Exercise the T11 gate with scratch baseline stores."""

from __future__ import annotations

import contextlib
import io
import json
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path
from typing import TypedDict
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from t11 import check


class Entry(TypedDict):
    png: str
    capturedUtc: str
    theme: str | None
    font: str | None
    metrics: dict[str, int]


CANON = ("SurfaceA", "SurfaceB")
VARIANTS = ("SurfaceC",)
WIDTH, HEIGHT = 3, 2
COLOR_TYPE = 6
RGBA_CHANNELS = 4


def png_chunk(kind: bytes, payload: bytes) -> bytes:
    return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", zlib.crc32(kind + payload))


def png_bytes(
    *, row_filter: int = 0, width: int = WIDTH, compressed: bytes | None = None,
    compression_method: int = 0, filter_method: int = 0, header_suffix: bytes = b"",
    before_idat: bytes = b"", after_idat: bytes = b"",
) -> bytes:
    header = struct.pack(">IIBBBBB", width, HEIGHT, 8, COLOR_TYPE, compression_method, filter_method, 0)
    if compressed is None:
        row = bytes([row_filter]) + bytes(width * RGBA_CHANNELS)
        compressed = zlib.compress(row * HEIGHT)
    return (
        b"\x89PNG\r\n\x1a\n"
        + png_chunk(b"IHDR", header + header_suffix)
        + before_idat
        + png_chunk(b"IDAT", compressed)
        + after_idat
        + png_chunk(b"IEND", b"")
    )


class BaselineStoreTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory(prefix="dx-t11-")
        self.addCleanup(temporary.cleanup)
        self.store = Path(temporary.name) / "Baselines~"
        self.store.mkdir()
        self.environment = {
            "unityVersion": "6000.4.6f1",
            "graphicsApi": "Direct3D 11",
            "colorSpace": "Linear",
            "resolution": {"width": WIDTH, "height": HEIGHT},
            "logicalScale": 1,
        }

    def write_environment(
        self, names: tuple[str, ...], *, pinned: bool = True, scale: int | float = 1,
        scale_suffix: str = "1", key: str | None = None, version: object = 1,
    ) -> tuple[Path, dict[str, Entry]]:
        if key is None:
            key = f"6000.4.6f1-direct3d-11-linear-{WIDTH}x{HEIGHT}-scale{scale_suffix}"
        directory = self.store / key
        directory.mkdir(exist_ok=True)
        entries: dict[str, Entry] = {}
        for name in names:
            data = png_bytes()
            (directory / f"{name}.png").write_bytes(data)
            entries[name] = {
                "png": f"{name}.png",
                "capturedUtc": "2026-09-22T04:00:00Z",
                "theme": "dark-theme",
                "font": None,
                "metrics": {"pngBytes": len(data)},
            }
        self.write_index(directory, entries, pinned=pinned, scale=scale, version=version)
        return directory, entries

    def write_index(
        self, directory: Path, entries: dict[str, Entry], *,
        pinned: bool = True, scale: int | float = 1, version: object = 1,
    ) -> None:
        environment = {**self.environment, "logicalScale": scale}
        if not pinned:
            environment["pinned"] = False
        (directory / "index.json").write_text(json.dumps({
            "version": version, "environment": environment, "scenarios": entries,
        }), encoding="utf-8")

    def check_store(self) -> list[str]:
        with contextlib.redirect_stdout(io.StringIO()):
            return check.check_baseline_store(self.store, CANON, VARIANTS)

    def check_environment(self, directory: Path) -> list[str]:
        return check.check_baseline_environment(directory, CANON, VARIANTS).problems

    def test_approves_pinned_and_variant_coverage(self) -> None:
        self.write_environment(CANON)
        self.write_environment(VARIANTS, pinned=False, scale=1.25, scale_suffix="1.25")
        self.assertEqual(self.check_store(), [])

    def test_approves_variant_coverage_inside_pinned_environment(self) -> None:
        self.write_environment(CANON + VARIANTS, scale=1.0)
        self.assertEqual(self.check_store(), [])

    def test_rejects_missing_or_empty_store(self) -> None:
        self.assertEqual(self.check_store(), ["baseline store holds no environment directories"])
        self.store.rmdir()
        self.assertEqual(self.check_store(), [f"baseline store is missing at {self.store}"])

    def test_rejects_renamed_environment(self) -> None:
        directory, _ = self.write_environment(CANON + VARIANTS, key="renamed-env")
        self.assertIn("directory name renamed-env does not match its environment", self.check_environment(directory)[0])

    def test_rejects_unsupported_or_missing_index(self) -> None:
        for version in (True, 2, None):
            with self.subTest(version=version):
                directory, _ = self.write_environment(CANON, version=version)
                self.assertIn("unsupported version", self.check_environment(directory)[0])
        (directory / "index.json").unlink()
        self.assertEqual(self.check_environment(directory), ["missing index.json"])

    def test_rejects_non_json_constants_in_index(self) -> None:
        directory, _ = self.write_environment(CANON)
        index = directory / "index.json"
        text = index.read_text(encoding="utf-8")
        for constant in ("NaN", "Infinity", "-Infinity"):
            with self.subTest(constant=constant):
                index.write_text(f'{text[:-1]}, "extra": {constant}}}', encoding="utf-8")
                self.assertEqual(self.check_environment(directory), [
                    f"index.json is unreadable (invalid JSON numeric constant {constant})",
                ])

    def test_reports_per_environment_coverage(self) -> None:
        directory, _ = self.write_environment(("SurfaceA", "Stray"))
        self.assertEqual(self.check_environment(directory), [
            "missing baseline scenario SurfaceB", "unexpected baseline scenario Stray",
        ])
        self.write_environment((), pinned=False)
        self.assertEqual(self.check_environment(directory), ["variant environment holds no baseline scenarios"])

    def test_reports_store_coverage_without_pinned_canon(self) -> None:
        self.write_environment(("SurfaceA",), pinned=False)
        self.assertEqual(self.check_store(), [
            "no pinned environment covers the pinned scenario canon",
            "no environment baselines scenario SurfaceB",
            "no environment baselines scenario SurfaceC",
        ])

    def test_rejects_renamed_or_missing_png(self) -> None:
        directory, entries = self.write_environment(CANON)
        entries["SurfaceB"]["png"] = "../ghost.png"
        self.write_index(directory, entries)
        self.assertEqual(self.check_environment(directory), ["SurfaceB: png must be the bare filename SurfaceB.png"])
        entries["SurfaceB"]["png"] = "SurfaceB.png"
        self.write_index(directory, entries)
        (directory / "SurfaceB.png").unlink()
        self.assertEqual(self.check_environment(directory), ["SurfaceB: missing PNG SurfaceB.png"])

    def test_rejects_png_dimension_and_size_drift(self) -> None:
        directory, entries = self.write_environment(CANON)
        (directory / "SurfaceB.png").write_bytes(png_bytes(width=4))
        entries["SurfaceB"]["metrics"]["pngBytes"] = 1
        self.write_index(directory, entries)
        problems = self.check_environment(directory)
        self.assertEqual(len(problems), 2)
        self.assertIn("PNG is 4x2 but the environment records 3x2", problems[0])
        self.assertIn("index records 1 png bytes", problems[1])

    def test_rejects_png_damage_with_matching_byte_counts(self) -> None:
        directory, entries = self.write_environment(CANON)
        valid = png_bytes()
        signature, chunks = valid[:8], valid[8:]
        cases = (
            (b"junk", "bad signature"),
            (signature + png_chunk(b"tEXt", b"") + chunks, "IHDR must appear exactly once, first"),
            (signature + png_chunk(b"TEST", b"") + chunks, "unsupported critical chunk TEST"),
            (valid + b"tail", "IEND must be empty and last"),
            (png_bytes()[:-1], "truncated IEND chunk"),
            (png_bytes()[:-1] + b"\x00", "CRC mismatch"),
            (png_bytes(compressed=b"not deflate"), "undecodable PNG"),
            (png_bytes(compressed=zlib.compress(b"\x00")), "pixel data does not match"),
            (png_bytes(compressed=zlib.compress(bytes((1 + WIDTH * RGBA_CHANNELS) * HEIGHT + 1))),
             "pixel data does not match"),
            (png_bytes(row_filter=5), "unknown row filter 5"),
            (png_bytes(compression_method=1), "unsupported compression method 1"),
            (png_bytes(filter_method=1), "unsupported filter method 1"),
            (png_bytes(header_suffix=b"\x00"), "IHDR payload must be 13 bytes"),
        )
        for data, diagnostic in cases:
            with self.subTest(diagnostic=diagnostic):
                (directory / "SurfaceB.png").write_bytes(data)
                entries["SurfaceB"]["metrics"]["pngBytes"] = len(data)
                self.write_index(directory, entries)
                self.assertTrue(any(diagnostic in problem for problem in self.check_environment(directory)), diagnostic)

    def test_checks_optional_palette(self) -> None:
        palette = png_chunk(b"PLTE", b"\x12\x34\x56")
        self.assertEqual(check.png_dimensions(png_bytes(before_idat=palette)), (WIDTH, HEIGHT))
        invalid = (
            png_bytes(before_idat=png_chunk(b"PLTE", b"\x12")),
            png_bytes(before_idat=palette + palette),
            png_bytes(after_idat=palette),
        )
        for data in invalid:
            with self.subTest(data=data):
                with self.assertRaisesRegex(ValueError, "PLTE"):
                    check.png_dimensions(data)

    def test_inflates_in_bounded_blocks_and_checks_filters_across_blocks(self) -> None:
        inflater = zlib.decompressobj()

        class BoundedInflater:
            def __getattr__(self, name: str) -> object:
                return getattr(inflater, name)

            def decompress(self, data: bytes, max_length: int) -> bytes:
                if not 0 < max_length <= 7:
                    raise AssertionError(f"inflation requested {max_length} bytes")
                return inflater.decompress(data, max_length)

        row = bytes(1 + WIDTH * RGBA_CHANNELS)
        data = png_bytes(compressed=zlib.compress(row + b"\x05" + row[1:]))
        with patch.object(check, "INFLATE_BLOCK_BYTES", 7):
            with patch.object(check.zlib, "decompressobj", return_value=BoundedInflater()):
                with self.assertRaisesRegex(ValueError, "unknown row filter 5"):
                    check.png_dimensions(data)

    def test_main_uses_registry_and_reports_failure(self) -> None:
        registry: dict[str, list[str]] = json.loads(check.REGISTRY.read_text(encoding="utf-8"))
        self.write_environment(tuple(registry["canon"] + registry["variant"]))
        with contextlib.redirect_stdout(io.StringIO()) as stdout:
            self.assertEqual(check.main(["--store", str(self.store)]), 0)
        self.assertIn("T11 store approved.", stdout.getvalue())
        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            self.assertEqual(check.main(["--store", str(self.store / "missing")]), 1)
        self.assertIn("baseline store is missing", stderr.getvalue())


if __name__ == "__main__":
    unittest.main()
