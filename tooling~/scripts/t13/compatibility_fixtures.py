"""Run the licensed editor compatibility fixtures against the current release artifact."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from collections.abc import Callable, Sequence
from dataclasses import asdict, dataclass, replace
from pathlib import Path
from typing import TypedDict

SCRIPTS = Path(__file__).resolve().parents[1]
if __package__ in ("", None):
    sys.path.insert(0, str(SCRIPTS))

from release.export_unitypackage import export_unitypackage
from release.import_drill import (
    SETTLE_PHASE_ENV, Check, UnityRunner, import_unity_args, probe_editor_version,
    run_unity_process, scaffold_project, scan_log_for_errors, settle_unity_args, validate_imported_project,
)
from release.unitypackage_artifact import Artifact, Identity, json_object, list_artifact
from t13.fixture_configuration import (
    INPUT_HANDLERS, Leg, Matrix, TestResults, apply_project_settings, copy_fixture_files,
    load_matrix, parse_test_results, read_domain_settings, read_input_handler,
)
from unity.package_tests import fixture_dependencies

ROOT = SCRIPTS.parents[1]
FIXTURES = SCRIPTS.parent / "compat/fixtures"
MATRIX = SCRIPTS.parent / "compat/matrix.json"
TEST_FILTER = "DxCommandTerminal.T13.Compatibility.Tests"


@dataclass(frozen=True)
class Options:
    artifact: Path
    matrix: Path = MATRIX
    fixture_root: Path = FIXTURES
    output: Path | None = None
    only: str = ""
    unity: str = ""
    editors: dict[str, str] | None = None
    keep: bool = False
    timeout_minutes: int = 20


@dataclass(frozen=True)
class Runtime:
    run: UnityRunner = run_unity_process
    probe: Callable[[str], str] = probe_editor_version
    validate: Callable[[Path, Artifact], tuple[list[str], list[Check]]] = validate_imported_project


class GitState(TypedDict):
    revision: str
    dirty: bool | None


class IdentityInfo(TypedDict):
    artifact: dict[str, object] | None
    source: dict[str, object]
    matches: bool | None


class MatrixInfo(TypedDict):
    fixtureRevision: str
    coverage: tuple[str, ...]
    matrixSha256: str
    git: GitState
    requestedLegs: list[str]
    selectedLegs: list[str]
    artifact: str
    artifactSha256: str
    expectedArtifactSha256: str
    artifactHashMatches: bool
    packageIdentity: IdentityInfo


class PhaseInfo(TypedDict):
    name: str
    exitCode: int | None
    signal: str | None
    timedOut: bool
    log: str
    logErrors: list[str]


class EffectiveInput(TypedDict):
    phase: str
    value: int


class EffectiveDomain(TypedDict):
    phase: str
    enabled: int
    options: int
    domainReloadEnabled: bool


class LegReport(MatrixInfo):
    requestedFamily: str
    editor: str
    editorVersion: str
    unity: str
    inputProfile: str
    requestedInputHandler: int
    effectiveInputHandlers: list[EffectiveInput]
    effectiveDomainReloadSettings: list[EffectiveDomain]
    domainReloadEnabled: bool
    project: str
    fixtureHashes: dict[str, str]
    editorDevToolHashes: dict[str, str]
    phases: list[PhaseInfo]
    checks: list[Check]
    testResults: TestResults | None
    playModeTestResults: TestResults | None
    failed: bool
    failure: str | None
    complete: bool


class MatrixReport(MatrixInfo):
    failed: bool
    legs: list[LegReport]
    complete: bool


@dataclass(frozen=True)
class Phase:
    name: str
    args: list[str]
    log: Path
    env: dict[str, str] | None = None
    results: Path | None = None


def parse_args(argv: Sequence[str]) -> Options:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--artifact", required=True, type=Path)
    parser.add_argument("--matrix", type=Path, default=MATRIX)
    parser.add_argument("--fixture-root", type=Path, default=FIXTURES)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--only", default="")
    parser.add_argument("--unity", default="")
    parser.add_argument("--keep", action="store_true")
    parser.add_argument("--timeout-minutes", type=int, default=20)
    # The matrix supplies editor IDs, including custom profiles. Keep their
    # existing --unity-<id> spelling without eagerly reading a matrix at --help.
    editors: dict[str, str] = {}
    normal: list[str] = []
    args = iter(argv)
    for arg in args:
        if not arg.startswith("--unity-"):
            normal.append(arg)
            continue
        name, separator, value = arg[2:].partition("=")
        if not separator:
            value = next(args, "")
        if not value or value.startswith("--"):
            parser.error(f"missing value for --{name}")
        editors[name] = value
    parsed = parser.parse_args(normal)
    if parsed.timeout_minutes < 1:
        parser.error("--timeout-minutes must be a positive integer")
    return Options(
        parsed.artifact.absolute(), parsed.matrix.absolute(), parsed.fixture_root.absolute(),
        parsed.out.absolute() if parsed.out is not None else None, parsed.only, parsed.unity,
        editors, parsed.keep, parsed.timeout_minutes,
    )


def resolve_legs(options: Options, matrix: Matrix) -> list[Leg]:
    editors = options.editors or {}
    if options.only:
        only = next((leg for leg in matrix.editors if leg.id == options.only), None)
        if only is None:
            raise ValueError(f"unknown --only editor: {options.only}")
        if not options.unity and only.id not in editors:
            raise ValueError(f"missing --unity or --{only.id} for {only.id}")
        return [only]
    for leg in matrix.editors:
        if leg.id not in editors:
            raise ValueError(f"missing --{leg.id} for matrix leg {leg.id}")
    return list(matrix.editors)


def require_fresh(directory: Path) -> None:
    try:
        directory.mkdir(parents=True)
    except FileExistsError as error:
        raise ValueError(f"compatibility report directory must be fresh: {directory}") from error


def git_state() -> GitState:
    try:
        revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True, timeout=30).strip()
        status = subprocess.check_output(["git", "status", "--porcelain"], cwd=ROOT, timeout=30)
        return GitState(revision=revision, dirty=bool(status))
    except (OSError, subprocess.SubprocessError):
        return GitState(revision="(unavailable)", dirty=None)


def package_identity(actual: Identity | None) -> IdentityInfo:
    manifest = json_object((ROOT / "package.json").read_bytes())
    source = {"name": manifest.get("name"), "version": manifest.get("version")}
    received = asdict(actual) if actual is not None else None
    return IdentityInfo(artifact=received, source=source, matches=received == source if received is not None else None)


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def fixture_hashes(fixture_root: Path) -> dict[str, str]:
    assets = fixture_root / "Assets"
    if not assets.is_dir():
        raise ValueError(f"fixture root has no Assets directory: {fixture_root}")
    return {
        file.relative_to(fixture_root).as_posix(): sha256(file.read_bytes())
        for file in sorted(assets.rglob("*")) if file.is_file() and not file.is_symlink()
    }


def install_editor_tools(project: Path) -> dict[str, str]:
    hashes: dict[str, str] = {}
    for name in ("DxTerminalStateCapture", "DxTerminalTestRunReporter"):
        target = f"Assets/Editor/{name}.cs"
        source = (SCRIPTS / "mcp" / f"{name}.cs.txt").read_bytes()
        (project / target).write_bytes(source)
        hashes[target] = sha256(source)
    return hashes


def write_manifest(path: Path, manifest: LegReport | MatrixReport) -> None:
    manifest["complete"] = True
    # The report directory is fresh and outside the Unity project and npm input trees.
    fd, name = tempfile.mkstemp(dir=path.parent, prefix=f".{path.name}.", suffix=".tmp")
    staged = Path(name)
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write((json.dumps(manifest, indent=2, ensure_ascii=False) + "\n").encode())
        staged.replace(path)
    finally:
        staged.unlink(missing_ok=True)


def unity_test_args(project: Path, result: Path, log: Path, platform: str) -> list[str]:
    return [
        "-batchmode", "-nographics", "-projectPath", str(project), "-runTests",
        "-testPlatform", platform, "-testFilter", TEST_FILTER, "-testResults", str(result), "-logFile", str(log),
    ]


def unity_phases(directory: Path, project: Path, options: Options, leg: Leg) -> tuple[Phase, ...]:
    logs = directory / "logs"
    logs.mkdir()
    profile = leg.profile
    env = {
        "DX_T13_INPUT_PROFILE": profile.input_profile,
        "DX_T13_DOMAIN_RELOAD_ENABLED": "1" if profile.domain_reload_enabled else "0",
        "DX_T13_PERSISTENCE_FILE": str(directory / "fixture-persistence.json"),
    }
    imported = logs / "import.log"
    settled = logs / "settle.log"
    # Unity 6 can start a second import worker during shutdown or the Play Mode domain reload.
    worker_limit = ("-desiredWorkerCount", "1", "-standbyWorkerCount", "1") if leg.family.startswith("6000.") else ()
    settle_args = [*settle_unity_args(project, settled), *worker_limit]
    phases = [
        Phase("import", import_unity_args(project, options.artifact, imported), imported),
        Phase("settle", settle_args, settled, SETTLE_PHASE_ENV),
    ]
    for name, platform, file in (
        ("tests", "editmode", "results.xml"), ("playmode-tests", "playmode", "playmode-results.xml"),
    ):
        result, log = directory / file, logs / f"{name}.log"
        args = unity_test_args(project, result, log, platform)
        if platform == "playmode" and profile.domain_reload_enabled:
            args.extend(worker_limit)
        phases.append(Phase(name, args, log, env, result))
    return tuple(phases)


def record_profile(manifest: LegReport, project: Path, phase: str, *, verify: bool) -> None:
    handler = read_input_handler(project)
    manifest["effectiveInputHandlers"].append(EffectiveInput(phase=phase, value=handler))
    expected_input = manifest["requestedInputHandler"]
    if verify and handler != expected_input:
        raise ValueError(f"activeInputHandler is {handler}, expected {expected_input} ({manifest['inputProfile']})")
    domain = read_domain_settings(project)
    manifest["effectiveDomainReloadSettings"].append(EffectiveDomain(phase=phase, **domain))
    expected_reload = manifest["domainReloadEnabled"]
    if verify and domain["domainReloadEnabled"] != expected_reload:
        raise ValueError(f"domain reload is {domain['domainReloadEnabled']}, expected {expected_reload}")


def run_leg_phases(
    options: Options, leg: Leg, runtime: Runtime, project: Path, artifact: Artifact, manifest: LegReport,
) -> str | None:
    for phase in unity_phases(project.parent, project, options, leg):
        name = phase.name
        run = runtime.run(manifest["unity"], phase.args, options.timeout_minutes * 60, phase.env)
        log_errors = scan_log_for_errors(phase.log)
        manifest["phases"].append(PhaseInfo(
            name=name, exitCode=run.code, signal=run.signal, timedOut=run.timed_out,
            log=str(phase.log), logErrors=log_errors,
        ))
        if run.timed_out:
            return f"{name} timed out"
        if run.spawn_error is not None:
            return f"{name} could not launch Unity: {run.spawn_error}"
        if run.signal is not None:
            return f"{name} was killed by {run.signal}"
        if run.code != 0:
            return f"{name} exited {run.code}"
        if log_errors:
            return f"{name} log validation failed:\n  - " + "\n  - ".join(log_errors)

        if name == "import":
            try:
                copy_fixture_files(options.fixture_root, project)
                apply_project_settings(project, leg.profile)
                record_profile(manifest, project, name, verify=False)
            except (OSError, ValueError) as error:
                return f"fixture or project profile setup failed: {error}"
            continue
        if name == "settle":
            failures, checks = runtime.validate(project, artifact)
            manifest["checks"] = checks
            if failures:
                return "import validation failed:\n  - " + "\n  - ".join(failures)
        if phase.results is not None:
            result = parse_test_results(phase.results)
            if name == "tests":
                manifest["testResults"] = result
            else:
                manifest["playModeTestResults"] = result
            if not result["passed"]:
                return f"{name} compatibility tests did not pass: {result['reason'] or result['result']}"
        try:
            record_profile(manifest, project, name, verify=True)
        except (OSError, ValueError) as error:
            return f"{name} project profile verification failed: {error}"
    return None


def run_leg(
    options: Options, runtime: Runtime, leg: Leg, artifact: Artifact, info: MatrixInfo, hashes: dict[str, str],
) -> LegReport:
    assert options.output is not None
    directory = options.output / leg.id
    require_fresh(directory)
    project = directory / "project"
    unity = (options.editors or {}).get(leg.id, options.unity)
    version = runtime.probe(unity)
    profile = leg.profile
    manifest = LegReport(
        **info, requestedFamily=leg.family, editor=leg.id, editorVersion=version, unity=unity,
        inputProfile=profile.input_profile, requestedInputHandler=INPUT_HANDLERS[profile.input_profile],
        effectiveInputHandlers=[], effectiveDomainReloadSettings=[], domainReloadEnabled=profile.domain_reload_enabled,
        project=str(project), fixtureHashes=hashes, editorDevToolHashes={}, phases=[], checks=[],
        testResults=None, playModeTestResults=None, failed=True, failure=None, complete=False,
    )
    if not info["artifactHashMatches"]:
        manifest["failure"] = f"artifact hash does not match the current checkout: {info['artifactSha256']} != {info['expectedArtifactSha256']}"
    elif info["packageIdentity"]["matches"] is not True:
        manifest["failure"] = f"artifact package identity does not match the checkout: {json.dumps(info['packageIdentity'])}"
    elif not leg.matches(version):
        manifest["failure"] = f"Unity {version} does not match {leg.family} ({leg.pattern.pattern})"
    else:
        try:
            available = fixture_dependencies(version)
            dependencies = {name: available[name] for name in (*artifact.dependencies, "com.unity.test-framework")}
            scaffold_project(project, version, dependencies)
            manifest["editorDevToolHashes"] = install_editor_tools(project)
        except (OSError, ValueError, KeyError) as error:
            manifest["failure"] = f"fixture scaffold failed: {error}"
        else:
            manifest["failure"] = run_leg_phases(options, leg, runtime, project, artifact, manifest)
    manifest["failed"] = manifest["failure"] is not None
    write_manifest(directory / "manifest.json", manifest)
    if not manifest["failed"] and not options.keep:
        shutil.rmtree(project)
    return manifest


def run_matrix(
    options: Options, matrix: Matrix, *, runtime: Runtime = Runtime(), expected_digest: str | None = None,
) -> MatrixReport:
    output = options.output or (ROOT / ".artifacts/t13" / f"{time.time_ns() // 1_000_000}-{os.getpid()}")
    options = replace(options, output=output)
    require_fresh(output)
    requested = [options.only] if options.only else [leg.id for leg in matrix.editors]
    legs = resolve_legs(options, matrix)
    expected = expected_digest or sha256(export_unitypackage(ROOT, use_cache=True).buffer)
    data = options.artifact.read_bytes()
    artifact = list_artifact(data)
    digest = sha256(data)
    info = MatrixInfo(
        fixtureRevision=matrix.revision, coverage=matrix.coverage, matrixSha256=matrix.digest, git=git_state(),
        requestedLegs=requested, selectedLegs=[leg.id for leg in legs], artifact=str(options.artifact),
        artifactSha256=digest, expectedArtifactSha256=expected, artifactHashMatches=digest == expected,
        packageIdentity=package_identity(artifact.identity),
    )
    hashes = fixture_hashes(options.fixture_root)
    reports = [run_leg(options, runtime, leg, artifact, info, hashes) for leg in legs]
    report = MatrixReport(**info, failed=any(leg["failed"] for leg in reports), legs=reports, complete=False)
    write_manifest(output / "matrix-manifest.json", report)
    return report


def main(argv: Sequence[str]) -> int:
    try:
        options = parse_args(argv)
        report = run_matrix(options, load_matrix(options.matrix))
    except (OSError, ValueError, EOFError, re.error, subprocess.SubprocessError) as error:
        print(f"[t13] ERROR: {error}", file=sys.stderr)
        return 1
    for leg in report["legs"]:
        status = "FAILED" if leg["failed"] else "PASSED"
        print(f"[t13] {leg['editor']}: {status} ({leg['editorVersion']})")
    return int(report["failed"])


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
