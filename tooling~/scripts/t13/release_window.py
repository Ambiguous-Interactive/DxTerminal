"""Test the exact same standalone build in a hosted Windows desktop after seat cleanup."""
from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess
import sys
from uuid import uuid4
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import player_readiness as readiness
from player_readiness import smoke

PROFILE = "legacy"
VERSION = "6000.5.2f1"
MODE = ["-force-d3d11", "-force-d3d11-bitblt-model", "-popupwindow", "-screen-fullscreen", "0", "-screen-width", "960", "-screen-height", "720"]


def check(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def write(file: Path, data: object) -> None:
    file.write_text(json.dumps(data, indent=2, allow_nan=False), encoding="utf-8")


def files(folder: Path) -> dict[str, str]:
    return {path.relative_to(folder).as_posix(): smoke.sha256(path) for path in folder.rglob("*") if path.is_file()}


def bundle(trial: Path, target: Path, revision: str) -> None:
    check(os.getenv("GITHUB_SHA") == revision, "Build revision differs")
    data = json.loads((trial / "manifest.json").read_bytes())
    expected = {"buildExit": 0, "target": "StandaloneWindows64", "stripping": "Low", "backend": "Mono", "editorVersion": VERSION,
                "commandCount": 1000, "inputProfile": PROFILE, "packageSourceRevision": revision, "harnessRevision": revision}
    for key, value in expected.items():
        check(type(value) is type(data[key]) and data[key] == value, f"Unexpected build {key}")
    original = {Path(k).as_posix(): v for k, v in data["playerBinaryHashes"].items()}
    before = files(trial / "Player")
    check("Smoke.exe" in before and "UnityPlayer.dll" in before and original == {"Player/" + k: v for k, v in before.items()}, "Build files changed")
    target.mkdir()
    archive = target / "windows.zip"
    with zipfile.ZipFile(archive, "x", zipfile.ZIP_DEFLATED, compresslevel=4) as payload:
        for name in sorted(before):
            payload.write(trial / "Player" / name, name)
    write(target / "build.json", {"sha": revision, "version": VERSION, "files": before, "digest": smoke.sha256(archive), "settings": expected})


def restore(source: Path, folder: Path, revision: str) -> dict[str, str]:
    data = json.loads((source / "build.json").read_bytes())
    archive = source / "windows.zip"
    check(data["sha"] == revision and data["version"] == VERSION, "Unknown Windows player")
    check(smoke.sha256(archive) == data["digest"], "Transfer digest differs")
    folder.mkdir()
    with zipfile.ZipFile(archive) as payload:
        check(sorted(payload.namelist()) == sorted(data["files"]), "Unexpected player file list")
        for name in payload.namelist():
            check(not any(c in name for c in ":\\") and ".." not in Path(name).parts and
                  (folder / name).resolve().is_relative_to(folder.resolve()), "Unsafe player path")
            check(smoke.sha256(Path(payload.extract(name, folder))) == data["files"][name], "Player file differs")
    check("Smoke.exe" in data["files"] and "UnityPlayer.dll" in data["files"] and files(folder) == data["files"], "Incomplete player")
    return data["files"]


def probe(game: Path, out: Path) -> bool:
    reports = []
    for i in range(readiness.SAMPLES):
        trial = out / f"run-{i:02d}"
        trial.mkdir()
        key = uuid4().hex
        warm = readiness.WARM_SAMPLES if not i else 0
        path, log = trial / "report.json", trial / "player.log"
        owner = {"token": key, "warmSamples": warm, "arguments": [str(game / "Smoke.exe"), *MODE, "-logFile", str(log)]}
        env = {k: v for k, v in os.environ.items() if k.upper() in ("SYSTEMROOT", "PATH", "WINDIR", "TEMP", "TMP", "APPDATA", "LOCALAPPDATA", "USERPROFILE")}
        env.update(DX_T13_PLAYER_REPORT=str(path), DX_T13_RUN_TOKEN=key, DX_T13_WARM_SAMPLES=str(warm), DX_T13_INPUT_PROFILE=PROFILE)
        with smoke.owned_process(subprocess.Popen(owner["arguments"], env=env, cwd=game)) as player:
            owner["pid"] = player.pid
            write(trial / "owner.json", owner)
            owner["exit"] = player.wait(timeout=90)
        write(trial / "owner.json", owner)
        check(owner["exit"] == 0, "Hosted player failed")
        report = readiness.checked_report(path, PROFILE, VERSION, key, player.pid, warm)
        check(report["graphics"] == "Direct3D11", "Hosted trial needs Direct3D 11")
        text = log.read_text(encoding="utf-8-sig", errors="replace")
        check(bool(text.strip()) and not smoke.ERRORS.search(text) and "could not switch resolution" not in text, "Invalid player log")
        reports.append(report)
        print("Finished hosted process", i, flush=True)
    measured = readiness.summarize(reports)
    write(out / "measurement.json", measured)
    return bool(measured["passed"])


def main() -> int:
    check(os.name == "nt" and os.environ["RUNNER_ENVIRONMENT"] == "github-hosted", "Expected a hosted Windows session")
    root = Path(os.environ["RUNNER_TEMP"])
    out, game = root / "window-results", root / "window-player"
    out.mkdir()
    source = root / "window-hosted"
    revision = os.environ["GITHUB_SHA"]
    expected = restore(source, game, revision)
    (out / "build.json").write_bytes((source / "build.json").read_bytes())
    result = probe(game, out)
    check(expected == files(game), "Window player files changed")
    return 0 if result else 3


if __name__ == "__main__":
    raise SystemExit(main())
