"""Validate the complete set of publication frames before updating any image."""

from collections.abc import Iterator
import hashlib
from pathlib import Path
import sys
import zlib

if not __package__:
    # package_tests.py also runs directly on the licensed runner.
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from t11.check import PNG_SIGNATURE as SIGNATURE, png_payload
from t11.comparator import decode_png

STATES = ("S1", "S2", "S3", "S4", "S5", "S6", "E1", "E2", "E3", "E4")
SHOTS = ("01", "02", "03", "04", "05", "06")
SIZES = ("s", "m", "l")
SETS = ("baseline", "docs", "store", "all")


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
        if selection in ("all", "docs"):
            frames[f"docs/{size}/Search.png"] = (1600, 900)
        if selection in ("all", "store"):
            for index in SHOTS:
                frames[f"store/{size}/{index}.png"] = (2400, 1300)
    return frames


def pixels(data: bytes, dimensions: tuple[int, int]) -> bytes:
    """Read filtered scanlines of a non-interlaced 8-bit RGB PNG, checking every chunk."""
    payload = png_payload(data, opaque_rgb=True)
    width, height = dimensions
    if (payload.width, payload.height) != dimensions:
        raise ValueError(f"Expected {width}x{height} non-interlaced 24-bit RGB PNG")
    stride = 3 * width + 1
    decoder = zlib.decompressobj()
    try:
        rows = decoder.decompress(payload.compressed, height * stride + 1)
    except zlib.error as error:
        raise ValueError("Invalid PNG image data") from error
    if len(rows) != height * stride or not decoder.eof or decoder.unused_data or max(rows[::stride]) > 4:
        raise ValueError("Malformed PNG scanlines")
    return rows


def verify(root: Path, selection: str, revision: str) -> list[Path]:
    return [path for path, _ in verified_frames(root, selection, revision)]


def verified_frames(root: Path, selection: str, revision: str) -> Iterator[tuple[Path, bytes]]:
    """Yield checked bytes so a concurrent capture cannot replace them before staging."""
    record = root / "revision"
    if not record.is_file() or record.read_text(encoding="ascii").strip() != revision:
        raise ValueError(f"Capture revision must match {revision}")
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
        yield path, data
