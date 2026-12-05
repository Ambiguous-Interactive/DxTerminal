"""Validate the actual npm archive against the tracked Unity package."""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import tarfile
import tempfile
from collections.abc import Iterator
from pathlib import Path, PurePosixPath

REPO_ROOT = Path(__file__).resolve().parents[3]
REQUIRED_FILES = (
    "README.md",
    "README.md.meta",
    "LICENSE",
    "LICENSE.meta",
    "CHANGELOG.md",
    "CHANGELOG.md.meta",
    "package.json.meta",
    "Runtime/WallstopStudios.DxCommandTerminal.asmdef",
    "Runtime/WallstopStudios.DxCommandTerminal.asmdef.meta",
    "Editor/WallstopStudios.DxCommandTerminal.Editor.asmdef",
    "Editor/WallstopStudios.DxCommandTerminal.Editor.asmdef.meta",
)

FORBIDDEN_EXACT = {
    "AGENTS.md",
    "CLAUDE.md",
    "doc.md",
    ".cursorrules",
    ".editorconfig",
    ".gitattributes",
    ".gitignore",
    ".dockerignore",
    ".pre-commit-config.yaml",
    ".env.example",
    "package-lock.json",
    ".DS_Store",
    "Tests.meta",
}

FORBIDDEN_PREFIXES = (
    "tooling~/",
    "node_modules/",
    "scripts/",
    ".git/",
    ".github/",
    ".llm/",
    ".devcontainer/",
    ".artifacts/",
    "progress/",
    ".env/",
    ".vscode/",
    ".codex/",
    ".cursor/",
    ".copilot/",
    ".nanocoder/",
    "Media/",
    "Tests/",
)

ASMDEFS = tuple(name for name in REQUIRED_FILES if name.endswith(".asmdef"))
GUID = re.compile(r"guid: ([0-9a-f]{32})")
PACK_ASSET = re.compile(r"Packs/.*\.asset")
FONT = re.compile(r"Fonts/.*\.(ttf|otf)")


def report(message: str) -> None:
    print(f"[package-validate] ERROR: {repr(message)[1:-1]}", file=sys.stderr)


def read_object(text: str) -> dict[str, object]:
    document: object = json.loads(text)
    if not isinstance(document, dict):
        raise ValueError("expected a JSON object")
    return document


def pack(root: Path, destination: Path, *, ignore_scripts: bool = False) -> Path:
    # Pass paths outside argv so Windows' npm.cmd receives only fixed arguments.
    environment = {
        key: value for key, value in os.environ.items()
        if key.lower() != "npm_config_pack_destination"
    }
    environment["npm_config_pack_destination"] = str(destination)
    npm = "npm.cmd" if os.name == "nt" else "npm"
    command = [npm, "pack", "--loglevel=error"]
    if ignore_scripts:
        command.append("--ignore-scripts")
    subprocess.run(
        command,
        cwd=root, env=environment, stdout=subprocess.DEVNULL, check=True,
    )
    archives = list(destination.glob("*.tgz"))
    if len(archives) != 1:
        raise ValueError(f"npm pack produced {len(archives)} tarballs, expected one")
    return archives[0]


def read_archive(archive: Path) -> dict[str, str | None]:
    entries: dict[str, str | None] = {}
    with tarfile.open(archive, "r:gz") as tarball:
        for member in tarball:
            name = member.name
            if name == "package" and member.isdir():
                continue
            entry = name.removeprefix("package/")
            if entry == name or any(part in {"", ".", ".."} for part in entry.split("/")):
                raise ValueError(f"invalid archive path: {name}")
            if member.isdir():
                continue
            if not member.isfile() or entry in entries:
                raise ValueError(f"invalid or duplicate archive member: {name}")
            content = None
            if (
                entry == "package.json" or entry in ASMDEFS
                or entry.endswith(".meta") or PACK_ASSET.fullmatch(entry)
            ):
                stream = tarball.extractfile(member)
                if stream is None:
                    raise ValueError(f"cannot read archive member: {name}")
                with stream:
                    content = stream.read().decode("utf-8", errors="replace")
            entries[entry] = content
    return entries


def tracked_files(root: Path) -> set[str]:
    listing = subprocess.check_output(["git", "ls-files", "-z"], cwd=root)
    return {os.fsdecode(path) for path in listing.split(b"\0") if path}


def allowlist_problems(
    entries: dict[str, str | None], allowlist: object, root: Path
) -> Iterator[str]:
    if not isinstance(allowlist, list) or not allowlist:
        yield "package.json must declare an npm files allowlist"
        return
    if not all(isinstance(pattern, str) for pattern in allowlist):
        yield "npm files allowlist must contain only strings"
        return
    includes = [pattern for pattern in allowlist if not pattern.startswith("!")]
    excludes = [pattern[1:] for pattern in allowlist if pattern.startswith("!")]
    if not includes:
        yield "npm files allowlist has no include patterns"

    def matches(entry: str, roots: list[str]) -> bool:
        return any(entry == prefix or entry.startswith(f"{prefix}/") for prefix in roots)

    expected = {"package.json"}
    for entry in sorted(tracked_files(root)):
        if not matches(entry, includes):
            continue
        if not matches(entry, excludes):
            expected.add(entry)
        elif not (
            entry.endswith((".dll", ".dll.meta"))
            or any(part.endswith("~") for part in entry.split("/"))
        ):
            yield f"internal-only exclusion covers a non-payload file: {entry}"
    for missing in sorted(expected - entries.keys()):
        yield f"tracked file missing from tarball: {missing}"
    for extra in sorted(entries.keys() - expected):
        yield f"untracked or unallowed file shipped in tarball: {extra}"


def file_problems(entries: dict[str, str | None]) -> Iterator[str]:
    directories = {
        parent.as_posix()
        for entry in entries
        for parent in PurePosixPath(entry).parents
        if parent != PurePosixPath(".")
    }
    for required in REQUIRED_FILES:
        if required not in entries:
            yield f"required file missing from tarball: {required}"
    for directory in sorted(directories):
        if directory != "Samples~" and not directory.startswith("Samples~/"):
            if f"{directory}.meta" not in entries:
                yield f"shipped directory without its folder meta: {directory}"

    for entry in entries:
        if entry in FORBIDDEN_EXACT:
            yield f"non-shippable file in tarball: {entry}"
        elif entry.startswith(FORBIDDEN_PREFIXES):
            yield f"non-shippable path in tarball: {entry}"
        if entry.endswith(".dll") and not entry.startswith("Runtime/Analyzers/"):
            yield f"precompiled DLL outside the analyzer payload (#22): {entry}"
        if entry.endswith(".meta"):
            target = entry.removesuffix(".meta")
            if target not in entries and target not in directories:
                yield f"orphan meta in tarball: {entry}"
        elif entry != "package.json" and not entry.startswith("Samples~/"):
            if f"{entry}.meta" not in entries:
                yield f"shipped file without meta: {entry}"

    for asmdef in ASMDEFS:
        try:
            document = read_object(entries.get(asmdef) or "")
        except ValueError as error:
            yield f"asmdef is not valid JSON: {asmdef} ({error})"
            continue
        name = document.get("name")
        if not isinstance(name, str) or not name:
            yield f"asmdef missing a name: {asmdef}"


def sample_problems(entries: dict[str, str | None], samples: object) -> Iterator[str]:
    sample_entries = [entry for entry in entries if entry.startswith("Samples~/")]
    declarations = samples if isinstance(samples, list) else []
    if sample_entries and not declarations:
        yield "Samples~/ content ships without a package.json samples declaration"

    covered: set[str] = set()
    for sample in declarations:
        if not isinstance(sample, dict):
            yield f"sample entry is not an object: {sample!r}"
            continue
        path = sample.get("path")
        name = sample.get("displayName")
        if not isinstance(path, str) or not path.startswith("Samples~/"):
            yield f"sample path must live under Samples~/: {path}"
        if not isinstance(name, str) or not name:
            yield f"sample is missing a displayName: {path}"
        files = [entry for entry in sample_entries if entry.startswith(f"{path}/")]
        covered.update(files)
        if not files:
            yield f"declared sample missing from tarball: {path}"
        if not any(entry.endswith(".asmdef") for entry in files):
            yield f"declared sample ships without an .asmdef: {path}"
    for entry in sample_entries:
        if entry not in covered:
            yield f"shipped sample file outside every declared sample: {entry}"


def asset_problems(entries: dict[str, str | None]) -> Iterator[str]:
    meta_guids: dict[str, str] = {}
    references: set[str] = set()
    for entry, text in entries.items():
        if text is None:
            continue
        if entry.endswith(".meta"):
            match = GUID.search(text)
            if match is not None:
                meta_guids[entry] = match[1]
        elif PACK_ASSET.fullmatch(entry):
            references.update(GUID.findall(text))

    for entry in entries:
        meta = f"{entry}.meta"
        if FONT.fullmatch(entry) and meta in entries and meta_guids.get(meta) not in references:
            yield f"shipped font not referenced by any asset pack (payload bloat): {entry}"
    for guid in sorted(references - set(meta_guids.values())):
        yield f"asset pack references an asset missing from the tarball (guid {guid})"


def validate(root: Path) -> int:
    manifest = read_object((root / "package.json").read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory(prefix="dxt-pack-") as directory:
        archive = pack(root, Path(directory))
        entries = read_archive(archive)
    shipped = read_object(entries.get("package.json") or "")
    expected = (manifest.get("name"), manifest.get("version"))
    actual = (shipped.get("name"), shipped.get("version"))
    problems = 0
    if expected != actual:
        report(f"shipped manifest identity mismatch: expected {expected[0]}@{expected[1]}, got {actual[0]}@{actual[1]}")
        problems += 1
    for checks in (
        allowlist_problems(entries, manifest.get("files"), root),
        file_problems(entries),
        sample_problems(entries, manifest.get("samples")),
        asset_problems(entries),
    ):
        for problem in checks:
            report(problem)
            problems += 1
    verdict = f"{problems} problem(s) found" if problems else "all content checks passed"
    print(f"[package-validate] {archive.name}\n[package-validate] {len(entries)} entries checked; {verdict}")
    return int(bool(problems))


def main() -> int:
    try:
        return validate(REPO_ROOT)
    except (OSError, ValueError, tarfile.TarError, subprocess.CalledProcessError) as error:
        report(str(error))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
