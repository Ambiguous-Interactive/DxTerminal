"""Promote reviewed captures into the T11 baseline store."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import stat
import sys
import tempfile
from collections.abc import Generator, Sequence
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Literal, TypedDict

if __package__:
    from .capture_evidence import manifest_problems, read_capture_png
    from .check import DEFAULT_STORE, REGISTRY, SCENARIO, reject_json_constant
    from .comparator import (
        BASELINE_STORE_VERSION, Index, Outcome, compare_scenario, decode_png, emit_comparison_artifacts,
        baseline_index_bytes, environment_key, provenance_of, read_baseline_index,
    )
else:
    from capture_evidence import manifest_problems, read_capture_png
    from check import DEFAULT_STORE, REGISTRY, SCENARIO, reject_json_constant
    from comparator import (
        BASELINE_STORE_VERSION, Index, Outcome, compare_scenario, decode_png, emit_comparison_artifacts,
        baseline_index_bytes, environment_key, provenance_of, read_baseline_index,
    )

DEFAULT_ARTIFACTS = Path(__file__).resolve().parents[3] / ".artifacts/t11"
MANIFEST_SUFFIX = ".manifest.json"


@dataclass(frozen=True)
class Candidate:
    scenario: str
    file: Path
    mtime_ns: int


class CaptureMetrics(TypedDict):
    distinctColors: int
    backgroundFraction: float
    backgroundRgb: object


@dataclass(frozen=True)
class Capture:
    source: Candidate
    env_key: str
    identity: dict[str, object]
    captured: str
    png: bytes
    metrics: CaptureMetrics


@dataclass(frozen=True)
class Promotion:
    scenario: str
    env_key: str
    verdict: Literal["new", "identical", "changed"]
    gate: bool | None = None
    artifacts: Path | None = None


@dataclass(frozen=True)
class Staged:
    capture: Capture
    result: Promotion
    previous: bytes | None
    comparison: Outcome | None


def load_registry() -> tuple[tuple[str, ...], tuple[str, ...]]:
    registry = json.loads(REGISTRY.read_bytes())
    canon = tuple(registry["canon"])
    return canon, canon + tuple(registry["variant"])


def verify_scenario(name: str) -> None:
    if not SCENARIO.fullmatch(name):
        raise ValueError(f"Invalid scenario name(s): {name}")


def newest_manifests(root: Path, scenario_names: Sequence[str]) -> list[Candidate | None]:
    if not root.is_dir():
        raise ValueError(f"run directory does not exist: {root}")
    requested = set(scenario_names)
    records: dict[str, Candidate] = {}
    for directory, _, filenames in os.walk(root):
        for filename in filenames:
            if not filename.endswith(MANIFEST_SUFFIX):
                continue
            scenario = filename.removesuffix(MANIFEST_SUFFIX)
            if scenario not in requested:
                continue
            entry = Path(directory) / filename
            if entry.is_symlink() or not entry.is_file():
                continue
            candidate = Candidate(scenario, entry, entry.stat().st_mtime_ns)
            previous = records.get(scenario)
            if previous is None or (previous.mtime_ns, str(previous.file)) < (candidate.mtime_ns, str(candidate.file)):
                records[scenario] = candidate
    return [records.get(name) for name in scenario_names]


def capture_data(candidate: Candidate) -> Capture:
    raw: object = json.loads(candidate.file.read_bytes(), parse_constant=reject_json_constant)
    if not isinstance(raw, dict):
        raise ValueError("manifest is not a JSON object")
    if raw.get("scenario") != candidate.scenario:
        raise ValueError(f"manifest scenario {raw.get('scenario')!r} does not match its filename ({candidate.scenario})")
    problems = manifest_problems(raw, expect_complete=True)
    if raw.get("theme") is None:
        problems.append("theme must be a non-empty string")
    if problems:
        raise ValueError("; ".join(problems))

    identity = provenance_of(raw)
    width, height = identity["width"], identity["height"]
    metrics = raw["metrics"]
    distinct, fraction = metrics["distinctColors"], metrics["backgroundFraction"]
    png = read_capture_png(candidate.file, candidate.scenario)
    decoded = decode_png(png)
    if (decoded.width, decoded.height) != (width, height):
        raise ValueError("PNG dimensions do not match capture resolution")
    if metrics["pngBytes"] != len(png):
        raise ValueError("metrics.pngBytes does not match the file")
    normalized = CaptureMetrics(
        distinctColors=int(distinct), backgroundFraction=float(fraction),
        backgroundRgb=metrics.get("backgroundRgb"),
    )
    return Capture(candidate, environment_key(identity), identity, raw["capturedUtc"], png, normalized)


def new_index(capture: Capture, pinned: bool) -> Index:
    identity = capture.identity
    return Index(version=BASELINE_STORE_VERSION, environment={
        "unityVersion": identity["unityVersion"], "graphicsApi": identity["graphicsApi"],
        "colorSpace": identity["colorSpace"], "resolution": {"width": identity["width"], "height": identity["height"]},
        "logicalScale": identity["logicalScale"], "pinned": pinned,
    }, scenarios={})


def stage(capture: Capture, store: Path, index: Index) -> Staged:
    scenario, key = capture.source.scenario, capture.env_key
    baseline_path = store / key / f"{scenario}.png"
    if scenario not in index["scenarios"] or not baseline_path.exists():
        return Staged(capture, Promotion(scenario, key, "new"), None, None)
    entry = index["scenarios"][scenario]
    if not isinstance(entry, dict):
        raise ValueError(f"baseline index entry is corrupt ({entry!r})")
    prior = baseline_path.read_bytes()
    expected = provenance_of({**index["environment"], "theme": entry.get("theme"), "font": entry.get("font")})
    comparison = compare_scenario(prior, capture.png, expected, capture.identity)
    if comparison.result is None:
        raise ValueError("refusing to promote across provenance: " + "; ".join(comparison.problems))
    if comparison.result.identical:
        return Staged(capture, Promotion(scenario, key, "identical", comparison.passed), None, None)
    return Staged(capture, Promotion(scenario, key, "changed", comparison.passed), prior, comparison)


@contextmanager
def baseline_writer(store: Path) -> Generator[Path, None, None]:
    state = store.parent / ".artifacts" / "t11"
    state.mkdir(parents=True, exist_ok=True)
    lock_id = hashlib.sha256(os.fsencode(os.path.normcase(store.resolve()))).hexdigest()
    with (state / f"{lock_id}.lock").open("a+b") as handle:
        handle.seek(0)
        try:
            if sys.platform == "win32":
                import msvcrt

                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl

                fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as error:
            raise OSError(f"could not acquire the baseline writer lock for {store}: {error}") from error
        yield state


def write_changes(changes: dict[Path, bytes], state: Path) -> None:
    if not changes:
        return
    # Stage outside the baseline tree so a concurrent evidence walk sees only candidate baselines.
    temporary = Path(tempfile.mkdtemp(prefix="baseline-update-", dir=state))
    backups: dict[Path, Path] = {}
    staged: list[tuple[Path, Path]] = []
    committed: list[Path] = []
    created: list[Path] = []
    preserve = False
    try:
        for number, (target, data) in enumerate(changes.items()):
            before, after = temporary / f"{number}.old", temporary / f"{number}.new"
            after.write_bytes(data)
            if target.exists():
                shutil.copy2(target, before)
                after.chmod(stat.S_IMODE(before.stat().st_mode))
                backups[target] = before
            staged.append((after, target))
        for after, target in staged:
            missing: list[Path] = []
            parent = target.parent
            while not parent.exists():
                missing.append(parent)
                parent = parent.parent
            for directory in reversed(missing):
                directory.mkdir()
                created.append(directory)
            os.replace(after, target)
            committed.append(target)
    except (OSError, KeyboardInterrupt) as error:
        rollback_errors: list[str] = []
        for target in reversed(committed):
            try:
                if backup := backups.get(target):
                    os.replace(backup, target)
                else:
                    target.unlink()
            except OSError as rollback_error:
                rollback_errors.append(str(rollback_error))
        for directory in reversed(created):
            try:
                directory.rmdir()
            except OSError as rollback_error:
                rollback_errors.append(str(rollback_error))
        if rollback_errors:
            preserve = True
            raise OSError(f"{error}. Rollback needs attention at {temporary}: " + "; ".join(rollback_errors)) from error
        raise
    finally:
        if not preserve:
            shutil.rmtree(temporary, ignore_errors=True)


def promote_run(
    run: Path, store: Path, artifacts: Path, scenarios: Sequence[str], pinned: Sequence[str],
) -> tuple[list[Promotion], list[str]]:
    try:
        with baseline_writer(store) as state:
            return promote_locked(run, store, artifacts, scenarios, pinned, state)
    except OSError as error:
        return [], [str(error)]


def promote_locked(
    run: Path, store: Path, artifacts: Path, scenarios: Sequence[str], pinned: Sequence[str], state: Path,
) -> tuple[list[Promotion], list[str]]:
    problems: list[str] = []
    indexes: dict[str, Index] = {}
    by_environment: dict[str, list[Capture]] = {}
    try:
        for scenario in scenarios:
            verify_scenario(scenario)
        candidates = newest_manifests(run, scenarios)
    except (OSError, ValueError) as error:
        return [], [str(error)]
    for name, candidate in zip(scenarios, candidates, strict=True):
        if candidate is None:
            problems.append(f"no capture found for scenario {name}")
            continue
        try:
            capture = capture_data(candidate)
            by_environment.setdefault(capture.env_key, []).append(capture)
        except (OSError, ValueError, TypeError) as error:
            problems.append(f"{candidate.file}: {error}")

    staged: list[Staged] = []
    for key, captures in sorted(by_environment.items()):
        try:
            coverage = {capture.source.scenario for capture in captures}
            index = read_baseline_index(store, key) or new_index(captures[0], bool(pinned) and set(pinned) <= coverage)
            indexes[key] = index
        except (OSError, ValueError) as error:
            problems.append(f"{key}: {error}")
            continue
        for capture in captures:
            try:
                staged.append(stage(capture, store, index))
            except (OSError, ValueError) as error:
                problems.append(f"{capture.source.scenario}: {error}")

    if problems:
        return [], problems
    stamp = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H-%M-%S-%fZ")
    written: list[Promotion] = []
    changed_indexes: set[str] = set()
    changes: dict[Path, bytes] = {}
    for item in staged:
        capture = item.capture
        result = item.result
        if result.verdict == "identical":
            written.append(result)
            continue
        if item.previous is not None and item.comparison is not None:
            destination = artifacts / f"update-{stamp}" / result.scenario
            destination = emit_comparison_artifacts(destination, item.previous, capture.png, item.comparison)
            result = Promotion(result.scenario, result.env_key, result.verdict, result.gate, destination)
        folder = store / result.env_key
        png = f"{result.scenario}.png"
        changes[folder / png] = capture.png
        indexes[result.env_key]["scenarios"][result.scenario] = {
            "png": png, "theme": capture.identity["theme"], "font": capture.identity["font"],
            "capturedUtc": capture.captured, "metrics": {**capture.metrics, "pngBytes": len(capture.png)},
        }
        changed_indexes.add(result.env_key)
        written.append(result)
    for key in sorted(changed_indexes):
        changes[store / key / "index.json"] = baseline_index_bytes(indexes[key])
    write_changes(changes, state)
    return written, []


def main(argv: Sequence[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--run", type=Path, required=True)
    parser.add_argument("--store", type=Path, default=DEFAULT_STORE)
    parser.add_argument("--artifacts", type=Path, default=DEFAULT_ARTIFACTS)
    parser.add_argument("--scenarios")
    args = parser.parse_args(argv)
    canon, known = load_registry()
    names = known
    if args.scenarios is not None:
        names = tuple(dict.fromkeys(item.strip() for item in args.scenarios.split(",") if item.strip()))
        if not names:
            parser.error("--scenarios lists at least one scenario name")
        invalid = set(names).difference(known)
        if invalid:
            parser.error(f"Unknown baseline scenario(s): {', '.join(sorted(invalid))}. Known list: {', '.join(known)}")
    try:
        written, problems = promote_run(args.run.resolve(), args.store.resolve(), args.artifacts.resolve(), names, canon)
    except (OSError, ValueError) as error:
        print(f"t11:update failed: {error}", file=sys.stderr)
        return 1
    for item in written:
        status = " [gate: pass]" if item.gate else " [gate: FAIL]" if item.gate is not None else ""
        suffix = f" (artifacts: {item.artifacts})" if item.artifacts is not None else ""
        print(f"  {item.verdict:<9} {item.scenario} -> {item.env_key}{status}{suffix}")
    if problems:
        print("T11 update rejected (nothing written):\n  - " + "\n  - ".join(problems), file=sys.stderr)
        return 1
    print(f"T11 update wrote {len(written)} baseline(s). Review the verdicts and the committed PNGs before landing.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
