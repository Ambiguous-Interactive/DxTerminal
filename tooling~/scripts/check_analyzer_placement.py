"""Check Unity analyzer placement and npm distribution rules."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import tempfile

from release.validate_package_contents import pack, read_archive


REPO_ROOT = Path(__file__).resolve().parents[2]
ANALYZERS = Path("Runtime/Analyzers")
RUNTIME_ASMDEF = Path("Runtime/WallstopStudios.DxCommandTerminal.asmdef")
SHIPPED_PAYLOAD = "WallstopStudios.DxCommandTerminal.SourceGenerators.dll"
SKIP_NAMES = {"node_modules", "Library", "Temp", "obj", "bin"}


def read_object(path: Path) -> dict[str, object]:
    value = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(value, dict):
        raise ValueError(f"{path}: expected a JSON object")
    return value


def governing_asmdef(directory: Path, repo_root: Path) -> Path | None:
    for parent in (directory, *directory.parents):
        candidates = sorted(
            file for file in parent.iterdir() if file.suffix.lower() == ".asmdef"
        )
        if candidates:
            return candidates[0].relative_to(repo_root)
        if parent == repo_root:
            break
    return None


def stray_payloads(
    directory: Path, analyzer_directory: Path, payload_names: set[str]
) -> list[Path]:
    strays: list[Path] = []
    with os.scandir(directory) as entries:
        for entry in entries:
            if entry.name in SKIP_NAMES or entry.name.startswith(".") or entry.name.endswith("~"):
                continue
            path = Path(entry.path)
            if entry.is_dir(follow_symlinks=False):
                strays.extend(stray_payloads(path, analyzer_directory, payload_names))
            elif entry.name in payload_names and path.parent != analyzer_directory:
                strays.append(path)
    return strays


def check_placement(repo_root: Path) -> list[str]:
    analyzer_directory = repo_root / ANALYZERS
    payloads = sorted(path for path in analyzer_directory.iterdir() if path.name.endswith(".dll"))
    payload_names = {path.name for path in payloads}
    problems: list[str] = []
    if SHIPPED_PAYLOAD not in payload_names:
        problems.append(f"{ANALYZERS.as_posix()}: missing source generator {SHIPPED_PAYLOAD}")

    if payloads:
        asmdef = governing_asmdef(analyzer_directory, repo_root)
        if asmdef != RUNTIME_ASMDEF:
            governing_path = asmdef.as_posix() if asmdef is not None else "none"
            problems.append(
                f"{ANALYZERS.as_posix()}: expected governing asmdef "
                f"{RUNTIME_ASMDEF.as_posix()}, found {governing_path}"
            )
        elif read_object(repo_root / RUNTIME_ASMDEF).get("includePlatforms") == ["Editor"]:
            problems.append(f"{RUNTIME_ASMDEF.as_posix()}: analyzer payloads must reach runtime assemblies")

    files = read_object(repo_root / "package.json").get("files", [])
    if not isinstance(files, list) or not all(isinstance(entry, str) for entry in files):
        raise ValueError("package.json: expected files to be an array of strings")
    allowlist = set(files)
    for payload in payloads:
        relative = payload.relative_to(repo_root).as_posix()
        if not payload.is_file() or payload.stat().st_size == 0:
            problems.append(f"{relative}: expected a nonempty analyzer DLL")
        meta = payload.with_suffix(".dll.meta")
        if not meta.is_file():
            problems.append(f"{relative}.meta: missing analyzer metadata")
        else:
            metadata = meta.read_text(encoding="utf-8-sig")
            if (
                "PluginImporter:" not in metadata
                or "- RoslynAnalyzer" not in metadata
                or not re.search(r"guid:\s*[0-9a-f]{32}", metadata)
            ):
                problems.append(f"{relative}.meta: expected PluginImporter, RoslynAnalyzer label and GUID")

        internal = payload.name != SHIPPED_PAYLOAD
        for entry in (relative, relative + ".meta"):
            if ("!" + entry in allowlist) != internal:
                rule = "exclude the internal analyzer" if internal else "include the source generator"
                problems.append(f"package.json: {rule} entry {entry}")

    for stray in sorted(stray_payloads(repo_root, analyzer_directory, payload_names)):
        problems.append(f"{stray.relative_to(repo_root).as_posix()}: stray analyzer copy")
    if not problems:
        problems.extend(check_archive(repo_root, payload_names))
    return problems


def check_archive(repo_root: Path, payload_names: set[str]) -> list[str]:
    with tempfile.TemporaryDirectory(prefix="dxt-analyzer-pack-") as directory:
        archive = pack(repo_root, Path(directory), ignore_scripts=True)
        entries = read_archive(archive)
    problems: list[str] = []
    for name in sorted(payload_names):
        relative = (ANALYZERS / name).as_posix()
        for entry in (relative, relative + ".meta"):
            if name == SHIPPED_PAYLOAD:
                if entry not in entries:
                    problems.append(f"npm archive: missing {entry}")
            elif entry in entries:
                problems.append(f"npm archive: contains internal analyzer entry {entry}")
    return problems


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, default=REPO_ROOT)
    args = parser.parse_args()
    try:
        problems = check_placement(args.repo_root.resolve())
    except (OSError, ValueError, subprocess.CalledProcessError, tarfile.TarError) as error:
        problems = [str(error)]
    for problem in problems:
        print(f"[analyzer-placement] ERROR: {problem}", file=sys.stderr)
    if problems:
        return 1
    print("[analyzer-placement] Analyzer placement and package rules are valid.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
