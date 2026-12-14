"""Validate T04 capture evidence and compare available T11 baselines."""

from __future__ import annotations

import argparse
import json
import math
import re
import sys
import zlib
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import TypeGuard, TypedDict

if __package__:
    from .check import REGISTRY, SCENARIO, is_positive_integer, is_positive_number, png_dimensions, reject_json_constant
    from .comparator import (
        Index, compare_scenario, emit_comparison_artifacts, environment_key, provenance_of, read_baseline_index,
    )
else:
    from check import REGISTRY, SCENARIO, is_positive_integer, is_positive_number, png_dimensions, reject_json_constant
    from comparator import (
        Index, compare_scenario, emit_comparison_artifacts, environment_key, provenance_of, read_baseline_index,
    )

RUN_DIRECTORY = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}-[0-9]{2}-[0-9]{2}-[0-9]{3}Z")
MANIFEST_SUFFIX = ".manifest.json"


@dataclass(frozen=True)
class Capture:
    scenario: str
    manifest: dict[str, object]
    png: bytes


class Evidence(TypedDict):
    validated: list[str]
    messages: list[str]
    problems: list[str]


def finite_number(value: object) -> TypeGuard[int | float]:
    if type(value) is int:
        return abs(value) <= sys.float_info.max
    return type(value) is float and math.isfinite(value)


def manifest_problems(manifest: object, *, expect_complete: bool) -> list[str]:
    if not isinstance(manifest, dict):
        return ["manifest is not a JSON object"]
    problems: list[str] = []
    for field in ("scenario", "capturedUtc", "unityVersion", "graphicsApi", "colorSpace", "png"):
        if not isinstance(value := manifest.get(field), str) or not value.strip():
            problems.append(f"missing {field}")
    for field in ("theme", "font"):
        value = manifest.get(field)
        if field not in manifest or (value is not None and (not isinstance(value, str) or not value.strip())):
            problems.append(f"{field} must be a non-empty string or null")
    if not is_positive_number(manifest.get("logicalScale")):
        problems.append("logicalScale must be a finite positive number")
    scenario = manifest.get("scenario")
    if isinstance(scenario, str) and scenario and not SCENARIO.fullmatch(scenario):
        problems.append(f"invalid scenario name: {scenario}")
    png = manifest.get("png")
    if isinstance(png, str) and png and (png in (".", "..") or any(ch in png for ch in ("/", "\\", ":", "\0"))):
        problems.append("png must name a file beside its manifest")
    elif isinstance(png, str) and isinstance(scenario, str) and png != f"{scenario}.png":
        problems.append("png must match the scenario name")
    resolution = manifest.get("resolution")
    if not isinstance(resolution, dict) or not all(is_positive_integer(resolution.get(field)) for field in ("width", "height")):
        problems.append("resolution must record positive integer width/height")
    metrics = manifest.get("metrics")
    if not isinstance(metrics, dict):
        problems.append("metrics must record distinctColors, backgroundFraction, and pngBytes")
    else:
        colors, fraction = metrics.get("distinctColors"), metrics.get("backgroundFraction")
        if (not finite_number(colors) or not is_positive_integer(colors)
                or not finite_number(fraction) or not 0 <= fraction <= 1
                or not is_positive_integer(metrics.get("pngBytes"))):
            problems.append("metrics must record distinctColors, backgroundFraction, and pngBytes")
    violations = manifest.get("violations")
    complete = manifest.get("complete") is True
    if not isinstance(manifest.get("complete"), bool):
        problems.append("complete must be a boolean")
    if not isinstance(violations, list) or any(not isinstance(value, str) or not value.strip() for value in violations):
        problems.append("violations must be an array of messages")
    elif not complete and not violations:
        problems.append("incomplete capture must record the failed bounds")
    if complete and isinstance(violations, list) and violations:
        problems.append("complete manifest must have no violations")
    if expect_complete and not complete:
        reason = "; ".join(map(str, violations)) if isinstance(violations, list) else ""
        problems.append(f"capture incomplete: {reason or 'unknown'}")
    elif not expect_complete and complete:
        problems.append("expected an incomplete manifest (negative control must fail bounds)")
    return problems


def read_capture_png(manifest: Path, scenario: str) -> bytes:
    """Read the sibling PNG after validating the scenario and manifest filenames."""
    path = manifest.with_name(f"{scenario}.png")
    if path.is_symlink() or not path.is_file():
        raise ValueError(f"{path.name} must be a regular file beside its manifest")
    return path.read_bytes()


def is_recent_run(directory: Path, since_ms: int) -> bool:
    if directory.is_symlink() or not directory.is_dir() or not RUN_DIRECTORY.fullmatch(directory.name):
        return False
    try:
        started = datetime.strptime(directory.name, "%Y-%m-%dT%H-%M-%S-%fZ").replace(tzinfo=timezone.utc)
    except ValueError:
        return False
    return round(started.timestamp() * 1_000) >= since_ms


def recent_manifests(root: Path, since_ms: int) -> list[Path]:
    if not root.exists():
        return []
    newest: dict[str, tuple[int, Path]] = {}
    for directory in sorted(root.iterdir()):
        if not is_recent_run(directory, since_ms):
            continue
        for path in sorted(directory.glob(f"*{MANIFEST_SUFFIX}")):
            if path.is_symlink() or not path.is_file():
                continue
            scenario = path.name.removesuffix(MANIFEST_SUFFIX)
            stamp = path.stat().st_mtime_ns
            if scenario not in newest or stamp >= newest[scenario][0]:
                newest[scenario] = (stamp, path)
    return [path for _, path in sorted(newest.values())]


def compare_baselines(
    repo: Path, captures: Sequence[Capture], messages: list[str], problems: list[str],
) -> None:
    if not captures:
        return
    store = repo / "Tests/Runtime/Capture/Baselines~"
    if not store.exists():
        messages.append("No T11 baseline store yet; run npm run t11:update to seed one.")
        return
    stamp = datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")
    artifacts = repo / ".artifacts/t11" / ("t4-" + stamp.replace(":", "-").replace(".", "-"))
    indexes: dict[str, Index | None] = {}
    compared = pending = 0
    for capture in captures:
        name = capture.scenario
        provenance = provenance_of(capture.manifest)
        try:
            key = environment_key(provenance)
            if key not in indexes:
                indexes[key] = read_baseline_index(store, key)
            index = indexes[key]
            if index is None or name not in index["scenarios"]:
                pending += 1
                messages.append(f"  pending baseline {name} ({key}); run npm run t11:update")
                continue
            entry = index["scenarios"][name]
            if not isinstance(entry, dict):
                raise ValueError(f"baseline index entry for {name} is corrupt")
            png = entry.get("png")
            if not isinstance(png, str) or png != f"{name}.png":
                raise ValueError(f"baseline index png must be the bare filename {name}.png")
            before = (store / key / png).read_bytes()
            after = capture.png
            expected = provenance_of({**index["environment"], "theme": entry.get("theme"), "font": entry.get("font")})
            result = compare_scenario(before, after, expected, provenance)
            comparison_dir = artifacts / name
            if not result.passed:
                emit_comparison_artifacts(comparison_dir, before, after, result)
        except (OSError, ValueError) as error:
            problems.append(f"{name}: baseline compare failed ({error})")
            continue
        compared += 1
        if result.passed:
            detail = "byte-identical" if result.result is not None and result.result.identical else "within tolerance"
            messages.append(f"  baseline ok {name} ({detail})")
        else:
            category = "baseline provenance mismatch" if result.result is None else "pixels differ from the baseline"
            detail = "; ".join(result.problems)
            problems.append(f"{name}: {category} ({detail}); review artifacts at {comparison_dir}")
    if compared or pending:
        messages.append(f"T11 baseline compare: {compared} compared, {pending} pending.")


def inspect_run(repo: Path, since_ms: int, requested: Sequence[str]) -> Evidence:
    registry = json.loads(REGISTRY.read_bytes())
    baseline_scenarios = set(registry["canon"] + registry["variant"])
    negative_scenarios = set(registry["incomplete"])
    report = Evidence(validated=[], messages=[], problems=[])
    captures: list[Capture] = []
    for path in recent_manifests(repo / ".artifacts/t4", since_ms):
        try:
            manifest: object = json.loads(path.read_bytes(), parse_constant=reject_json_constant)
        except (OSError, ValueError) as error:
            report["problems"].append(f"{path}: unreadable ({error})")
            continue
        scenario = path.name.removesuffix(MANIFEST_SUFFIX)
        problems = manifest_problems(manifest, expect_complete=scenario not in negative_scenarios)
        if isinstance(manifest, dict) and manifest.get("scenario") != scenario:
            problems.append("manifest scenario disagrees with its filename")
        if problems:
            report["problems"].append(f"{path}: " + "; ".join(problems))
            continue
        assert isinstance(manifest, dict)
        resolution = manifest["resolution"]
        width, height = int(resolution["width"]), int(resolution["height"])
        try:
            data = read_capture_png(path, scenario)
            if len(data) != manifest["metrics"]["pngBytes"]:
                raise ValueError("pngBytes does not match the file")
            if png_dimensions(data) != (width, height):
                raise ValueError("PNG dimensions do not match capture resolution")
        except (OSError, ValueError, OverflowError, zlib.error) as error:
            report["problems"].append(f"{path}: invalid PNG ({error})")
            continue
        report["validated"].append(scenario)
        report["messages"].append(f"  ok {scenario} ({width}x{height})")
        if scenario in baseline_scenarios:
            captures.append(Capture(scenario, manifest, data))

    validated = set(report["validated"])
    report["problems"].extend(f"no valid manifest captured for {scenario}" for scenario in requested if scenario not in validated)
    compare_baselines(repo, captures, report["messages"], report["problems"])
    return report


def main(args: Sequence[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--repo-root", type=Path, required=True)
    parser.add_argument("--since-ms", type=int, required=True)
    parser.add_argument("scenarios", nargs="+")
    options = parser.parse_args(args)
    try:
        report = inspect_run(options.repo_root, options.since_ms, options.scenarios)
    except (OSError, ValueError) as error:
        print(f"[capture-evidence] {error}", file=sys.stderr)
        return 1
    print(json.dumps(report))
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
