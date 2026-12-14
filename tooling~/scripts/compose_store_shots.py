"""Stack a Store Media caption band and an unmodified Unity capture losslessly."""

from pathlib import Path
import struct
import zlib

from unity import media_frames as frames

BANDS = Path(__file__).resolve().parents[1] / "store-bands"
WIDTH = 2400
HEIGHT = 1300
CAPTION = 300


def restart(scanline: bytes) -> bytes:
    """Reconstruct the first RGB row with filter None before its preceding row changes."""
    kind = scanline[0]
    row = bytearray(scanline)
    row[0] = 0
    # The source image had a zero previous row. Up is zero and Paeth picks left.
    if kind in (1, 3, 4):
        divisor = 2 if kind == 3 else 1
        for channel in range(4, len(row)):
            row[channel] = (row[channel] + row[channel - 3] // divisor) & 255
    return bytes(row)


def _chunk(kind: bytes, data: bytes) -> bytes:
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


def compose(shot: Path) -> bytes:
    """Return a 24-bit RGB store PNG with the shipped UI at its original resolution."""
    if shot.stem not in frames.SHOTS:
        raise ValueError(f"Unknown store screenshot {shot.name}")
    band = frames.pixels((BANDS / shot.name).read_bytes(), (WIDTH, CAPTION))
    game = frames.pixels(shot.read_bytes(), (WIDTH, HEIGHT))
    stride = 1 + WIDTH * 3
    rows = band + restart(game[:stride]) + game[stride:]
    header = struct.pack(">IIBBBBB", WIDTH, HEIGHT + CAPTION, 8, 2, 0, 0, 0)
    return (frames.SIGNATURE + _chunk(b"IHDR", header)
            + _chunk(b"IDAT", zlib.compress(rows)) + _chunk(b"IEND", b""))
