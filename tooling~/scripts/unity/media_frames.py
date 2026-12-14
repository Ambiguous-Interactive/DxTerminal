"""Validate the complete set of publication frames before updating any image."""

import hashlib
from pathlib import Path
import struct
import sys
import zlib

if not __package__:
    # package_tests.py also runs directly on the licensed runner.
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from t11.comparator import decode_png

STATES = ("S1", "S2", "S3", "S4", "S5", "S6", "E1", "E2", "E3", "E4")
SHOTS = ("01", "02", "03", "04", "05", "06")
SIZES = ("s", "m", "l")
SETS = ("baseline", "docs", "store", "all")
SIGNATURE = b"\x89PNG\r\n\x1a\n"


def expected(selection: str) -> dict[str, tuple[int, int]]:
    if selection not in SETS:
        raise ValueError(f"Unknown capture set {selection}")
    frames = {}
    for size in SIZES:
        for state in STATES:
            if selection in ("all", "docs"):
                frames[f"docs/{size}/{state}.png"] = (1600, 900)
            if selection in ("all", "baseline"):
                for width, height in ((397, 489), (640, 360)):
                    frames[f"baseline/{width}x{height}/{size}/{state}.png"] = (width, height)
        if selection in ("all", "store"):
            for index in SHOTS:
                frames[f"store/{size}/{index}.png"] = (2400, 1300)
    return frames


def pixels(data: bytes, dimensions: tuple[int, int]) -> bytes:
    """Read filtered scanlines of a non-interlaced 8-bit RGB PNG, checking every chunk."""
    if not data.startswith(SIGNATURE):
        raise ValueError("Invalid PNG signature")
    width, height = dimensions
    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    compressed = bytearray()
    pos = len(SIGNATURE)
    while pos + 12 <= len(data):
        length, kind = struct.unpack_from(">I4s", data, pos)
        end = pos + 8 + length
        if end + 4 > len(data) or zlib.crc32(data[pos + 4:end]) != struct.unpack_from(">I", data, end)[0]:
            raise ValueError("Truncated PNG or invalid checksum")
        payload = data[pos + 8:end]
        if pos == len(SIGNATURE):
            if kind != b"IHDR" or payload != header:
                raise ValueError(f"Expected {width}x{height} non-interlaced 24-bit RGB PNG")
        elif kind == b"IDAT":
            compressed.extend(payload)
        elif kind == b"IEND":
            if length or end + 4 != len(data) or not compressed:
                raise ValueError("Empty PNG or invalid ending")
            break
        elif kind == b"tRNS" or (kind[0] & 32) == 0:
            raise ValueError(f"Unexpected PNG chunk {kind!r}")
        pos = end + 4
    else:
        raise ValueError("Missing PNG end")
    stride = 3 * width + 1
    decoder = zlib.decompressobj()
    try:
        rows = decoder.decompress(compressed, height * stride + 1)
    except zlib.error as error:
        raise ValueError("Invalid PNG image data") from error
    if len(rows) != height * stride or not decoder.eof or decoder.unused_data or max(rows[::stride]) > 4:
        raise ValueError("Malformed PNG scanlines")
    return rows


def verify(root: Path, selection: str, revision: str) -> list[Path]:
    record = root / "revision"
    if not record.is_file() or record.read_text(encoding="ascii").strip() != revision:
        raise ValueError(f"Capture revision must match {revision}")
    paths = []
    seen: dict[bytes, str] = {}
    for name, dimensions in expected(selection).items():
        path = root / name
        if not path.is_file():
            raise ValueError(f"Capture missing {name}")
        try:
            data = path.read_bytes()
            pixels(data, dimensions)
            digest = hashlib.sha256(decode_png(data).data).digest()
        except ValueError as error:
            raise ValueError(f"{name}: {error}") from error
        if digest in seen:
            raise ValueError(f"{name} duplicates {seen[digest]}. Recapture both states.")
        seen[digest] = name
        paths.append(path)
    return paths
