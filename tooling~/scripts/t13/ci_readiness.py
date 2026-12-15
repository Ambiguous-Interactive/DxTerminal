"""Run the unmodified T13 first-command workload on a freshly imported Windows project."""

from __future__ import annotations

import json
import os
from pathlib import Path
import re
import subprocess
import sys
from typing import Any

# The Windows embeddable interpreter does not add this directory to sys.path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
import player_readiness as readiness
from release_window import bundle


def validate_import(leg: dict[str, Any], head: str) -> None:
    expected: dict[str, Any] = {
        "git": {"revision": head, "dirty": False}, "complete": True, "failed": False,
        "artifactHashMatches": True, "editor": "unity-6", "editorVersion": "6000.5.2f1",
        "inputProfile": "legacy", "domainReloadEnabled": True, "selectedLegs": ["unity-6"],
        "requestedInputHandler": 0,
    }
    for key, value in expected.items():
        if leg.get(key) != value or type(leg.get(key)) is not type(value):
            raise ValueError(f"Unexpected T13 input {key}")
    identity = leg.get("packageIdentity", {})
    expected_package = json.loads((readiness.smoke.ROOT / "package.json").read_bytes())
    package = {"name": expected_package["name"], "version": expected_package["version"]}
    if (leg["git"]["dirty"] is not False or not re.fullmatch(r"[a-f0-9]{40}", head)
            or identity.get("source") != package or identity.get("artifact") != package
            or not re.fullmatch(r"[a-f0-9]{64}", str(leg.get("artifactSha256", "")))):
        raise ValueError("Import revision or package identity is inconsistent")
    phases = ["import", "settle", "tests", "playmode-tests"]
    handlers, settings = leg.get("effectiveInputHandlers", []), leg.get("effectiveDomainReloadSettings", [])
    if ([item.get("phase") for item in handlers] != phases
            or [item.get("phase") for item in settings] != phases
            or any(type(item.get("value")) is not int or item["value"] != 0 for item in handlers)
            or any(item.get("domainReloadEnabled") is not True for item in settings)):
        raise ValueError("Unexpected effective input handler or reload state")
    if (not leg.get("artifactSha256") or leg["artifactSha256"] != leg.get("expectedArtifactSha256")
            or leg.get("packageIdentity", {}).get("matches") is not True):
        raise ValueError("Package identity is unverified")
    if not leg.get("checks") or not all(item.get("ok") is True for item in leg["checks"]):
        raise ValueError("Incomplete import checks")
    for key in ("testResults", "playModeTestResults"):
        if not leg.get(key) or leg[key].get("passed") is not True or leg[key].get("result") != "Passed":
            raise ValueError(f"Missing {key} evidence")


def verify_log(path: Path) -> None:
    text = path.read_text(encoding="utf-8-sig", errors="replace")
    if not text.strip() or readiness.smoke.ERRORS.search(text) or "could not switch resolution" in text:
        raise ValueError(f"Invalid player or build log in {path.name}")


def canonical(value: Any) -> str:
    # Equality of Python numbers also accepts booleans and floats for integer counters.
    return json.dumps(value, allow_nan=False, sort_keys=True, separators=(",", ":"))


def check_execution(record: dict[str, Any], leg: dict[str, Any], output: Path) -> bool:
    if record.get("failure") is not None:
        raise ValueError("The build or execution reported an error")
    expected = {
        "executionPassed": True, "commandCount": 1000, "buildExit": 0,
        "inputProfile": leg["inputProfile"], "editorVersion": leg["editorVersion"],
        "artifactSha256": leg["artifactSha256"], "packageSourceRevision": leg["git"]["revision"],
        "harnessRevision": leg["git"]["revision"], "backend": "Mono", "stripping": "Low", "target": "StandaloneWindows64",
    }
    for key, value in expected.items():
        if record.get(key) != value or type(record.get(key)) is not type(value):
            raise ValueError(f"Unexpected measurement input {key}")
    readiness.smoke.checked_build_settings(output, "Mono", "Low")
    if ((output / "build-target.txt").read_text(encoding="utf-8-sig") != "StandaloneWindows64"
            or not (output / "build-result.txt").read_text(encoding="utf-8-sig").startswith("Succeeded errors=0 warnings=0 duration=")):
        raise ValueError("Build target or result differs")
    verify_log(output / "build.log")
    if {item.name for item in output.glob("run-*")} != {f"run-{n:02d}" for n in range(30)}:
        raise ValueError("Incomplete or extra player evidence")
    reports = []
    for index in range(30):
        folder = output / f"run-{index:02d}"
        owner = json.loads((folder / "owner.json").read_text(encoding="utf-8"))
        warm = 1000 if index == 0 else 0
        arguments = [str(output / "Player/Smoke.exe"), "-force-d3d11", "-force-d3d11-bitblt-model", "-popupwindow", "-screen-fullscreen", "0", "-screen-width", "960", "-screen-height", "720", "-logFile", str(folder / "player.log")]
        if (type(owner.get("exit")) is not int or owner["exit"] != 0
                or type(owner.get("warmSamples")) is not int or owner["warmSamples"] != warm
                or type(owner.get("pid")) is not int or not 0 < owner["pid"] < 2**32
                or not isinstance(owner.get("token"), str) or not re.fullmatch(r"[a-f0-9]{32}", owner["token"])
                or owner.get("arguments") != arguments):
            raise ValueError(f"Unfinished or unexpected player {index}")
        verify_log(folder / "player.log")
        reports.append(readiness.checked_report(
            folder / "report.json", leg["inputProfile"], leg["editorVersion"],
            owner["token"], owner["pid"], warm, 1000,
        ))
    if any(report["graphics"] != "Direct3D11" for report in reports):
        raise ValueError("Expected Direct3D 11 in every player")
    measured = readiness.summarize(reports, 1000)
    progress = json.loads((output / "progress.json").read_bytes())
    if canonical(progress) != canonical({"completed": 30, "owner": owner}):
        raise ValueError("Last player progress does not match the owner")
    if (canonical(record.get("reports")) != canonical(reports) or canonical(record.get("measurements")) != canonical(measured)
            or record.get("passed") is not measured["passed"] or measured.get("budgetMilliseconds") != 5.0):
        raise ValueError("Recorded samples or gates differ from the raw reports")
    return bool(measured["passed"])


def main() -> int:
    if os.name != "nt":
        raise ValueError("This workload needs a regular Windows player")
    manifest, editor, artifact, output = map(Path, sys.argv[1:])
    leg = json.loads(manifest.read_text(encoding="utf-8-sig"))
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True, timeout=20).strip()
    validate_import(leg, head)
    for key, path in (("project", manifest.parent / "project"), ("unity", editor), ("artifact", artifact)):
        if Path(leg[key]).resolve(strict=True) != path.resolve(strict=True):
            raise ValueError(f"Mismatched input {key}")
    record = readiness.run_leg(leg, output, None, 1200, 1000)
    if record.get("playerBinaryHashes"):
        filename = f"window-bundle-{os.environ['GITHUB_RUN_ID']}-{os.environ['GITHUB_RUN_ATTEMPT']}"
        bundle(output, Path(os.environ["RUNNER_TEMP"]) / filename, head)
    return 0 if check_execution(record, leg, output) else 3


if __name__ == "__main__":
    raise SystemExit(main())
