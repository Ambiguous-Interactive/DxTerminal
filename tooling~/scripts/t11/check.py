"""Verify T11 baseline provenance, coverage, and PNG integrity without Unity."""

from __future__ import annotations

import argparse
import json
import math
import re
import struct
import sys
import zlib
from collections.abc import Sequence
from dataclasses import dataclass
from decimal import Decimal
from pathlib import Path
from typing import NoReturn, TypeGuard

DEFAULT_STORE = Path(__file__).resolve().parents[3] / "Tests/Runtime/Capture/Baselines~"
REGISTRY = Path(__file__).with_name("scenario-registry.json")
BASELINE_STORE_VERSION = 1
SCENARIO = re.compile(r"[A-Za-z][A-Za-z0-9]*(?:-[A-Za-z0-9]+)*")
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
PNG_CHANNELS = {0: 1, 2: 3, 4: 2, 6: 4}
INFLATE_BLOCK_BYTES = 64 * 1024


@dataclass(frozen=True)
class PngPayload:
    width: int
    height: int
    channels: int
    compressed: bytes


def png_payload(data: bytes, *, opaque_rgb: bool = False) -> PngPayload:
    if not data.startswith(PNG_SIGNATURE):
        raise ValueError("bad signature")

    offset = len(PNG_SIGNATURE)
    dimensions: tuple[int, int] | None = None
    channels = 0
    compressed: list[bytes] = []
    previous_kind = b""
    seen_palette = False
    while offset + 8 <= len(data):
        length, kind = struct.unpack_from(">I4s", data, offset)
        end = offset + 8 + length
        label = kind.decode("latin1")
        if end + 4 > len(data):
            raise ValueError(f"truncated {label} chunk")
        if zlib.crc32(data[offset + 4 : end]) != struct.unpack_from(">I", data, end)[0]:
            raise ValueError(f"CRC mismatch in {label} chunk")
        payload = data[offset + 8 : end]
        if kind == b"IHDR":
            if offset != len(PNG_SIGNATURE):
                raise ValueError("IHDR must appear exactly once, first")
            if len(payload) != 13:
                raise ValueError("IHDR payload must be 13 bytes")
            width, height, depth, color_type, compression, filter_method, interlace = struct.unpack_from(
                ">IIBBBBB", payload
            )
            if width == 0 or height == 0:
                raise ValueError("empty image")
            if depth != 8:
                raise ValueError(f"unsupported bit depth {depth}")
            if compression != 0:
                raise ValueError(f"unsupported compression method {compression}")
            if filter_method != 0:
                raise ValueError(f"unsupported filter method {filter_method}")
            if interlace != 0:
                raise ValueError("interlaced images are unsupported")
            if color_type not in PNG_CHANNELS:
                raise ValueError(f"unsupported color type {color_type}")
            dimensions = width, height
            channels = PNG_CHANNELS[color_type]
            if opaque_rgb and channels != 3:
                raise ValueError("expected 24-bit RGB")
        elif opaque_rgb and kind in (b"tRNS", b"PLTE"):
            raise ValueError("unexpected transparency or palette in an RGB capture")
        elif kind == b"PLTE":
            if dimensions is None or compressed or seen_palette:
                raise ValueError("PLTE may appear once between IHDR and IDAT")
            if channels < 3 or not 3 <= length <= 256 * 3 or length % 3:
                raise ValueError("invalid PLTE for the PNG color type or payload length")
            seen_palette = True
        elif kind == b"IDAT":
            if compressed and previous_kind != b"IDAT":
                raise ValueError("IDAT chunks must be consecutive")
            compressed.append(payload)
        elif kind == b"IEND":
            if payload or end + 4 != len(data):
                raise ValueError("IEND must be empty and last")
            break
        elif kind[:1].isupper():
            raise ValueError(f"unsupported critical chunk {label}")
        previous_kind = kind
        offset = end + 4
    else:
        raise ValueError("missing IEND")

    if dimensions is None:
        raise ValueError("missing IHDR")
    if not compressed:
        raise ValueError("missing IDAT")

    width, height = dimensions
    return PngPayload(width, height, channels, b"".join(compressed))


def png_dimensions(data: bytes) -> tuple[int, int]:
    payload = png_payload(data)
    check_png_rows(payload.compressed, payload.width * payload.channels + 1, payload.height)
    return payload.width, payload.height


def check_png_rows(compressed: bytes, stride: int, height: int) -> None:
    expected = stride * height
    decoded = 0
    inflater = zlib.decompressobj()
    while not inflater.eof:
        block = inflater.decompress(compressed, min(INFLATE_BLOCK_BYTES, expected - decoded + 1))
        first_filter = (-decoded) % stride
        decoded += len(block)
        if expected < decoded or (not block and not inflater.eof):
            break
        # The next filter byte can fall anywhere inside an inflation block.
        for row_filter in block[first_filter::stride]:
            if row_filter > 4:
                raise ValueError(f"unknown row filter {row_filter}")
        compressed = inflater.unconsumed_tail
    if not inflater.eof or decoded != expected:
        raise ValueError("decompressed pixel data does not match the image dimensions")


@dataclass
class EnvironmentCheck:
    scenarios: list[str]
    problems: list[str]
    pinned: bool


def is_positive_integer(value: object) -> TypeGuard[int | float]:
    if type(value) is int:
        return value > 0
    return type(value) is float and value.is_integer() and value > 0


def is_positive_number(value: object) -> TypeGuard[int | float]:
    if type(value) is int:
        return 0 < value <= sys.float_info.max
    return type(value) is float and math.isfinite(value) and value > 0


def scale_key(scale: int | float) -> str:
    # Match the number formatting used by the Node baseline writer.
    shortest = repr(float(scale))
    if 1e-6 <= scale < 1e21:
        return format(Decimal(shortest).normalize(), "f")
    significand, exponent = shortest.split("e")
    return f"{significand}e{int(exponent):+}"


def check_environment(
    environment: dict[str, object], key: str, problems: list[str]
) -> tuple[int, int] | None:
    if "pinned" in environment and not isinstance(environment["pinned"], bool):
        problems.append("environment.pinned must be a boolean")
    key_parts: list[str] = []
    for field in ("unityVersion", "graphicsApi", "colorSpace"):
        value = environment.get(field)
        if isinstance(value, str) and value.strip():
            key_parts.append(value)
        else:
            problems.append(f"environment.{field} must be a non-empty string")

    resolution = environment.get("resolution")
    width = resolution.get("width") if isinstance(resolution, dict) else None
    height = resolution.get("height") if isinstance(resolution, dict) else None
    dimensions = None
    if is_positive_integer(width) and is_positive_integer(height):
        dimensions = int(width), int(height)
    else:
        problems.append("environment.resolution must record positive integer width/height")

    scale = environment.get("logicalScale")
    if not is_positive_number(scale):
        problems.append("environment.logicalScale must be a positive finite number")
    elif dimensions is not None and len(key_parts) == 3:
        key_parts.extend((f"{dimensions[0]}x{dimensions[1]}", f"scale{scale_key(scale)}"))
        expected_key = re.sub(r"[^a-z0-9.]+", "-", "-".join(key_parts).lower()).strip("-")
        if key != expected_key:
            problems.append(f"directory name {key} does not match its environment ({expected_key})")
    return dimensions


def check_entry(
    directory: Path, name: str, entry: object, dimensions: tuple[int, int] | None,
    problems: list[str],
) -> bool:
    if not SCENARIO.fullmatch(name):
        problems.append(f"invalid scenario name: {name}")
        return False
    if not isinstance(entry, dict):
        problems.append(f"{name}: entry is not an object")
        return False
    for field in ("png", "capturedUtc"):
        value = entry.get(field)
        if not isinstance(value, str) or not value:
            problems.append(f"{name}: missing {field}")
    for field in ("theme", "font"):
        value = entry.get(field)
        if field not in entry or (value is not None and (not isinstance(value, str) or not value.strip())):
            problems.append(f"{name}: {field} must be a non-empty string or null")

    filename = f"{name}.png"
    if entry.get("png") != filename:
        problems.append(f"{name}: png must be the bare filename {filename}")
        return False
    metrics = entry.get("metrics")
    byte_count = metrics.get("pngBytes") if isinstance(metrics, dict) else None
    if not is_positive_integer(byte_count):
        problems.append(f"{name}: metrics.pngBytes must be a positive integer")
        return False

    try:
        data = (directory / filename).read_bytes()
    except FileNotFoundError:
        problems.append(f"{name}: missing PNG {filename}")
        return False
    except OSError as error:
        problems.append(f"{name}: unreadable PNG {filename} ({error})")
        return False

    try:
        width, height = png_dimensions(data)
    except (ValueError, zlib.error, OverflowError) as error:
        problems.append(f"{name}: undecodable PNG: {error}")
        return False

    if dimensions is not None and (width, height) != dimensions:
        problems.append(
            f"{name}: PNG is {width}x{height} but the environment records {dimensions[0]}x{dimensions[1]}"
        )
    if byte_count != len(data):
        problems.append(f"{name}: index records {byte_count} png bytes but the file holds {len(data)}")
    return True


def reject_json_constant(value: str) -> NoReturn:
    raise ValueError(f"invalid JSON numeric constant {value}")


def read_index(path: Path) -> tuple[dict[str, object], dict[str, object]]:
    index: object = json.loads(path.read_text(encoding="utf-8"), parse_constant=reject_json_constant)
    if not isinstance(index, dict):
        raise ValueError("index must be a JSON object")
    version = index.get("version")
    if type(version) is not int or version != BASELINE_STORE_VERSION:
        raise ValueError(f"unsupported version {version!r}")
    environment = index.get("environment")
    if not isinstance(environment, dict):
        raise ValueError("missing environment block")
    scenarios = index.get("scenarios")
    if not isinstance(scenarios, dict):
        raise ValueError("missing scenarios block")
    return environment, scenarios


def check_baseline_environment(
    directory: Path, canon: Sequence[str], variants: Sequence[str],
) -> EnvironmentCheck:
    try:
        environment, scenarios = read_index(directory / "index.json")
    except FileNotFoundError:
        return EnvironmentCheck([], ["missing index.json"], True)
    except (OSError, ValueError) as error:
        return EnvironmentCheck([], [f"index.json is unreadable ({error})"], True)

    problems: list[str] = []
    dimensions = check_environment(environment, directory.name, problems)
    pinned = environment.get("pinned") is not False
    if pinned:
        problems.extend(f"missing baseline scenario {name}" for name in canon if name not in scenarios)
    elif not scenarios:
        problems.append("variant environment holds no baseline scenarios")

    known = set(canon).union(variants)
    problems.extend(f"unexpected baseline scenario {name}" for name in scenarios if name not in known)
    checked = [
        name for name in sorted(scenarios.keys() & known)
        if check_entry(directory, name, scenarios[name], dimensions, problems)
    ]
    return EnvironmentCheck(checked, problems, pinned)


def check_baseline_store(store: Path, canon: Sequence[str], variants: Sequence[str]) -> list[str]:
    try:
        directories = sorted(entry for entry in store.iterdir() if not entry.is_symlink() and entry.is_dir())
    except FileNotFoundError:
        return [f"baseline store is missing at {store}"]
    except OSError as error:
        return [f"baseline store is unreadable at {store} ({error})"]
    if not directories:
        return ["baseline store holds no environment directories"]

    problems: list[str] = []
    baselined: set[str] = set()
    checked_count = 0
    pinned_coverage = False
    for directory in directories:
        result = check_baseline_environment(directory, canon, variants)
        problems.extend(f"{directory.name}: {problem}" for problem in result.problems)
        checked_count += len(result.scenarios)
        baselined.update(result.scenarios)
        if result.pinned and set(canon).issubset(result.scenarios):
            pinned_coverage = True

    if not pinned_coverage:
        problems.append("no pinned environment covers the pinned scenario canon")
    for name in (*canon, *variants):
        if name not in baselined:
            problems.append(f"no environment baselines scenario {name}")

    print(f"T11 store: {len(directories)} environment(s), {checked_count} baseline PNG(s) checked.")
    return problems


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--store", type=Path, default=DEFAULT_STORE)
    args = parser.parse_args(argv)
    registry: dict[str, list[str]] = json.loads(
        REGISTRY.read_text(encoding="utf-8"), parse_constant=reject_json_constant
    )
    problems = check_baseline_store(args.store.resolve(), registry["canon"], registry["variant"])
    if problems:
        print("T11 store rejected:\n  - " + "\n  - ".join(problems), file=sys.stderr)
        return 1
    print("T11 store approved.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
