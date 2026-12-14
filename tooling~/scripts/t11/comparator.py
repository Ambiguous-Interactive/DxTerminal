"""Compare capture pixels, provenance, and baseline indexes."""

from __future__ import annotations

import json
import re
import struct
import zlib
from collections.abc import Mapping
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import TypedDict

if __package__:
    from .check import (
        BASELINE_STORE_VERSION, PNG_SIGNATURE, check_entry, check_environment,
        is_positive_integer, is_positive_number, png_payload, read_index, scale_key,
    )
else:
    from check import (
        BASELINE_STORE_VERSION, PNG_SIGNATURE, check_entry, check_environment,
        is_positive_integer, is_positive_number, png_payload, read_index, scale_key,
    )

PIXEL_TOLERANCE = 1
MAX_VIOLATION_FRACTION = 0.001
SAMPLE_LIMIT = 8
MAX_RAW_PNG_BYTES = 256 * 1024 * 1024


@dataclass(frozen=True)
class Image:
    width: int
    height: int
    data: bytes


@dataclass(frozen=True)
class Dimensions:
    width: int
    height: int


@dataclass(frozen=True)
class Mismatch:
    baseline: Dimensions
    actual: Dimensions


@dataclass(frozen=True)
class PixelSample:
    x: int
    y: int
    baseline: tuple[int, ...]
    actual: tuple[int, ...]


@dataclass
class Comparison:
    tolerance: int = PIXEL_TOLERANCE
    identical: bool = False
    passed: bool = False
    width: int = 0
    height: int = 0
    totalPixels: int = 0
    violationCount: int = 0
    violationFraction: float = 0
    maxChannelDelta: int = 0
    dimensionMismatch: Mismatch | None = None
    samples: list[PixelSample] = field(default_factory=list)

    def serialized(self) -> dict[str, object]:
        data = asdict(self)
        data["pass"] = data.pop("passed")
        return data


@dataclass(frozen=True)
class Outcome:
    passed: bool
    problems: tuple[str, ...]
    result: Comparison | None

    def serialized(self) -> dict[str, object]:
        return {"pass": self.passed, "problems": self.problems,
                "result": self.result.serialized() if self.result else None}


class Index(TypedDict):
    version: int
    environment: dict[str, object]
    scenarios: dict[str, object]


def paeth(left: int, up: int, diagonal: int) -> int:
    predictor = left + up - diagonal
    a, b, c = abs(predictor - left), abs(predictor - up), abs(predictor - diagonal)
    return left if a <= b and a <= c else up if b <= c else diagonal


def decode_png(contents: bytes) -> Image:
    try:
        payload = png_payload(contents)
        width, height, channels = payload.width, payload.height, payload.channels
        stride = width * channels
        expected = (stride + 1) * height
        if expected > MAX_RAW_PNG_BYTES or width * height * 4 > MAX_RAW_PNG_BYTES:
            raise ValueError("image exceeds the decoded size limit")
        inflater = zlib.decompressobj()
        raw = inflater.decompress(payload.compressed, expected + 1)
        if len(raw) != expected or not inflater.eof or inflater.unused_data:
            raise ValueError("decompressed pixel data does not match the image dimensions")
        data = bytearray(width * height * 4)
        previous = bytearray(stride)
        for y in range(height):
            start = y * (stride + 1)
            mode = raw[start]
            row = bytearray(raw[start + 1:start + 1 + stride])
            if mode == 1:
                for x in range(channels, stride):
                    row[x] = (row[x] + row[x - channels]) & 255
            elif mode == 2:
                for x in range(stride):
                    row[x] = (row[x] + previous[x]) & 255
            elif mode == 3:
                for x in range(stride):
                    left = row[x - channels] if x >= channels else 0
                    row[x] = (row[x] + (left + previous[x]) // 2) & 255
            elif mode == 4:
                for x in range(stride):
                    left = row[x - channels] if x >= channels else 0
                    diagonal = previous[x - channels] if x >= channels else 0
                    row[x] = (row[x] + paeth(left, previous[x], diagonal)) & 255
            elif mode:
                raise ValueError(f"unknown row filter {mode}")

            target = y * width * 4
            end = target + width * 4
            if channels == 4:
                data[target:end] = row
            elif channels == 3:
                for channel in range(3):
                    data[target + channel:end:4] = row[channel::3]
                data[target + 3:end:4] = b"\xff" * width
            else:
                gray = row[::channels]
                for channel in range(3):
                    data[target + channel:end:4] = gray
                data[target + 3:end:4] = row[1::2] if channels == 2 else b"\xff" * width
            previous = row
        return Image(width, height, bytes(data))
    except (ValueError, zlib.error) as error:
        raise ValueError(f"undecodable PNG: {error}") from None


def png_chunk(kind: bytes, payload: bytes) -> bytes:
    return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", zlib.crc32(kind + payload))


def encode_png(image: Image) -> bytes:
    if image.width < 1 or image.height < 1:
        raise ValueError("encode_png needs positive integer dimensions")
    stride = image.width * 4
    if len(image.data) != stride * image.height:
        raise ValueError("encode_png data must be a width*height*4 byte RGBA buffer")
    filtered = b"".join(b"\0" + image.data[start:start + stride] for start in range(0, len(image.data), stride))
    header = struct.pack(">IIBBBBB", image.width, image.height, 8, 6, 0, 0, 0)
    return (
        PNG_SIGNATURE + png_chunk(b"IHDR", header) +
        png_chunk(b"IDAT", zlib.compress(filtered, level=9)) + png_chunk(b"IEND", b"")
    )


def compare_images(
    baseline: Image, actual: Image, tolerance: int = PIXEL_TOLERANCE,
    max_violation_fraction: float = MAX_VIOLATION_FRACTION,
) -> Comparison:
    result = Comparison(tolerance)
    if (baseline.width, baseline.height) != (actual.width, actual.height):
        result.dimensionMismatch = Mismatch(Dimensions(baseline.width, baseline.height), Dimensions(actual.width, actual.height))
        return result
    result.width, result.height = baseline.width, baseline.height
    result.totalPixels = baseline.width * baseline.height
    before, after = baseline.data, actual.data
    if before == after:
        result.identical = result.passed = True
        return result
    for offset in range(0, len(before), 4):
        left, right = before[offset:offset + 4], after[offset:offset + 4]
        if left == right:
            continue
        delta = max(abs(a - b) for a, b in zip(left, right, strict=True))
        result.maxChannelDelta = max(result.maxChannelDelta, delta)
        if delta > tolerance:
            result.violationCount += 1
            if len(result.samples) < SAMPLE_LIMIT:
                y, x = divmod(offset // 4, result.width)
                result.samples.append(PixelSample(x, y, tuple(left), tuple(right)))
    result.violationFraction = result.violationCount / result.totalPixels
    result.passed = result.violationFraction <= max_violation_fraction
    return result


def difference_images(baseline: Image, actual: Image, result: Comparison) -> tuple[Image, Image]:
    if result.dimensionMismatch is not None:
        return Image(1, 1, bytes((20, 20, 20, 20))), Image(1, 1, baseline.data[:4])
    difference = bytearray((20,)) * len(baseline.data)
    dim = bytes(int(value * 0.12) for value in range(256))
    overlay = bytearray(baseline.data.translate(dim))
    overlay[3::4] = b"\xff" * result.totalPixels
    for offset in range(0, len(difference), 4):
        before, after = baseline.data[offset:offset + 4], actual.data[offset:offset + 4]
        if before == after:
            continue
        delta = max(abs(a - b) for a, b in zip(before, after, strict=True))
        if delta > result.tolerance:
            difference[offset:offset + 4] = b"\xff\x14\x14\xff"
            overlay[offset:offset + 4] = b"\xff\x00\x00\xff"
        else:
            difference[offset:offset + 4] = b"\xb4\xb4\x14\xff"
    return Image(result.width, result.height, bytes(difference)), Image(result.width, result.height, bytes(overlay))


def provenance_of(manifest: Mapping[str, object]) -> dict[str, object]:
    dimensions = manifest.get("resolution")
    resolution = dimensions if isinstance(dimensions, dict) else {}
    return {
        "unityVersion": manifest.get("unityVersion"), "graphicsApi": manifest.get("graphicsApi"),
        "colorSpace": manifest.get("colorSpace"), "width": resolution.get("width"), "height": resolution.get("height"),
        "logicalScale": manifest.get("logicalScale"),
        **{key: manifest[key] for key in ("theme", "font") if key in manifest},
    }


def environment_key(provenance: Mapping[str, object]) -> str:
    for key in ("unityVersion", "graphicsApi", "colorSpace"):
        value = provenance.get(key)
        if not isinstance(value, str) or not value.strip():
            raise ValueError(f"environment {key} must be a non-empty string")
    scale = provenance.get("logicalScale")
    if not is_positive_number(scale):
        raise ValueError(f"environment logicalScale must be a finite positive number, got {scale}")
    width, height = provenance.get("width"), provenance.get("height")
    if not is_positive_integer(width) or not is_positive_integer(height):
        raise ValueError("environment resolution must record integer width/height")
    raw = (
        f'{provenance.get("unityVersion")}-{provenance.get("graphicsApi")}-{provenance.get("colorSpace")}-'
        f"{int(width)}x{int(height)}-scale{scale_key(scale)}"
    )
    key = re.sub(r"[^a-z0-9.]+", "-", raw.lower()).strip("-")
    if not key:
        raise ValueError("environment key collapsed to an empty string")
    return key


def json_value(value: object) -> str:
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"))


def valid_field(key: str, metadata: Mapping[str, object]) -> bool:
    value = metadata.get(key)
    if key in ("width", "height"):
        return is_positive_integer(value)
    if key == "logicalScale":
        return is_positive_number(value)
    if key in ("theme", "font") and key in metadata and value is None:
        return True
    return isinstance(value, str) and bool(value.strip())


def compare_scenario(
    before: bytes, after: bytes, expected: Mapping[str, object], actual: Mapping[str, object],
) -> Outcome:
    fields = ("unityVersion", "graphicsApi", "colorSpace", "theme", "font", "width", "height", "logicalScale")
    problems: list[str] = []
    for key in fields:
        for role, metadata in (("baseline", expected), ("actual", actual)):
            if not valid_field(key, metadata):
                problems.append(f"{key}: missing or invalid {role} value")
        if expected.get(key) != actual.get(key):
            problems.append(f"{key}: baseline {json_value(expected.get(key))} vs actual {json_value(actual.get(key))}")
    if problems:
        return Outcome(False, tuple(problems), None)
    baseline = decode_png(before)
    candidate = baseline if before == after else decode_png(after)
    for role, image in (("baseline", baseline), ("actual", candidate)):
        if (image.width, image.height) != (expected["width"], expected["height"]):
            problems.append(f"{role} PNG dimensions do not match the recorded resolution")
    if problems:
        return Outcome(False, tuple(problems), None)
    result = compare_images(baseline, candidate)
    if result.passed:
        return Outcome(True, (), result)
    if result.dimensionMismatch:
        mismatch = result.dimensionMismatch
        problem = (
            f"dimensions: baseline {mismatch.baseline.width}x{mismatch.baseline.height} vs actual "
            f"{mismatch.actual.width}x{mismatch.actual.height}"
        )
    else:
        samples = " ".join(f"({item.x},{item.y})" for item in result.samples)
        problem = (
            f"{result.violationCount}/{result.totalPixels} pixels ({result.violationFraction * 100:.4f}%) exceed "
            f"the {result.tolerance}-byte channel tolerance (max delta {result.maxChannelDelta}); first at {samples}"
        )
    return Outcome(False, (problem,), result)


def read_baseline_index(store: Path, env_key: str) -> Index | None:
    file = store / env_key / "index.json"
    try:
        environment, scenarios = read_index(file)
    except FileNotFoundError:
        return None
    problems: list[str] = []
    dimensions = check_environment(environment, env_key, problems)
    for name, entry in scenarios.items():
        check_entry(file.parent, name, entry, dimensions, problems)
    if problems:
        raise ValueError(f"baseline index {file} is malformed: " + "; ".join(problems))
    return Index(version=BASELINE_STORE_VERSION, environment=environment, scenarios=scenarios)


def baseline_index_bytes(index: Index) -> bytes:
    stable = Index(version=BASELINE_STORE_VERSION, environment=index["environment"],
                   scenarios=dict(sorted(index["scenarios"].items())))
    return (json.dumps(stable, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def emit_comparison_artifacts(directory: Path, before: bytes, after: bytes, outcome: Outcome) -> Path:
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "baseline.png").write_bytes(before)
    (directory / "actual.png").write_bytes(after)
    if outcome.result is not None and outcome.result.dimensionMismatch is None:
        diff, overlay = difference_images(decode_png(before), decode_png(after), outcome.result)
        (directory / "diff.png").write_bytes(encode_png(diff))
        (directory / "overlay.png").write_bytes(encode_png(overlay))
    (directory / "report.json").write_bytes((json.dumps(outcome.serialized(), indent=2) + "\n").encode("utf-8"))
    return directory
