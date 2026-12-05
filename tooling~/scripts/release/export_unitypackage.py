"""Export the npm package assets as a Unity-free, deterministic unitypackage."""

from __future__ import annotations

import argparse
import gzip
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import tarfile
import tempfile
import time
import zlib
from collections.abc import Sequence
from dataclasses import asdict, dataclass
from functools import lru_cache
from pathlib import Path, PurePosixPath
from typing import NoReturn

REPO_ROOT = Path(__file__).resolve().parents[3]
GUID = re.compile(rb"^guid:\s*([0-9a-fA-F]{32})\b", re.MULTILINE)
FOLDER_ASSET = re.compile(rb"^folderAsset:\s*yes\b", re.MULTILINE)
NPM = "npm.cmd" if os.name == "nt" else "npm"
NAME = "unitypackage-export"


@dataclass(frozen=True)
class PackList:
    name: str
    version: str
    files: tuple[str, ...]


@dataclass(frozen=True)
class Asset:
    path: str
    guid: str
    meta: bytes
    folder: bool


@dataclass(frozen=True)
class Collection:
    assets: tuple[Asset, ...]
    excluded_samples: int
    violations: tuple[str, ...]


@dataclass(frozen=True)
class Metadata:
    name: str
    version: str
    rootPrefix: str
    sha256: str
    assetCount: int
    folderCount: int
    fileCount: int
    excludedSampleCount: int


@dataclass(frozen=True)
class Export:
    buffer: bytes
    meta: Metadata


def compare_path(path: str) -> bytes:
    # Match the original exporter ordering for supplementary characters.
    return path.encode("utf-16-be")


def sha256(contents: bytes) -> str:
    return hashlib.sha256(contents).hexdigest()


def manifest(root: Path) -> dict[str, object]:
    result: object = json.loads((root / "package.json").read_bytes())
    if not isinstance(result, dict):
        raise ValueError("package.json must contain an object")
    return result


def identity(document: dict[str, object]) -> tuple[str, str]:
    name, version = document.get("name"), document.get("version")
    if not isinstance(name, str) or not name or not isinstance(version, str) or not version:
        raise ValueError("package name and version must be nonempty strings")
    return name, version


def checked_path(path: str) -> str:
    relative = PurePosixPath(path)
    if not relative.parts or relative.is_absolute() or ".." in relative.parts or "\\" in path or "\0" in path:
        raise ValueError(f"invalid packaged path: {path!r}")
    return path


def packaged_list(root: Path) -> PackList:
    # Re-query npm on a fresh export so an allowlist edit in the same process is visible.
    output = subprocess.check_output([NPM, "pack", "--dry-run", "--json"], cwd=root, timeout=120)
    parsed: object = json.loads(output)
    reports = list(parsed.values()) if isinstance(parsed, dict) else parsed
    if not isinstance(reports, list) or len(reports) != 1 or not isinstance(reports[0], dict):
        raise ValueError("npm pack --dry-run --json did not report exactly one package")
    report = reports[0]
    name, version = identity(report)
    files: object = report.get("files")
    if not isinstance(files, list):
        raise ValueError("npm pack report carries no file list")
    paths: list[str] = []
    for file in files:
        path: object = file.get("path") if isinstance(file, dict) else None
        if not isinstance(path, str):
            raise ValueError("npm pack report carries an invalid file path")
        paths.append(checked_path(path))
    return PackList(name, version, tuple(sorted(paths, key=compare_path)))


def collect_assets(root: Path, shipped_paths: Sequence[str]) -> Collection:
    shipped = set(shipped_paths)
    excluded = 0
    pending: list[tuple[str, str, bool]] = []
    violations: list[str] = []
    for path in shipped_paths:
        if path == "Samples~" or path.startswith("Samples~/"):
            excluded += 1
            continue
        if path.endswith(".meta"):
            target = path.removesuffix(".meta")
            if (root / target).is_dir():
                pending.append((target, path, True))
            elif target not in shipped:
                violations.append(f"orphan meta without its target file or folder: {path}")
        else:
            meta = f"{path}.meta"
            if meta not in shipped:
                violations.append(f"shipped file without meta: {path}")
            else:
                pending.append((path, meta, False))

    assets: list[Asset] = []
    owners: dict[str, str] = {}
    for path, meta_path, folder in sorted(pending, key=lambda item: compare_path(item[0])):
        try:
            metadata = (root / meta_path).read_bytes()
        except OSError as error:
            violations.append(f"unreadable meta for {path}: {error}")
            continue
        match = GUID.search(metadata)
        if match is None:
            violations.append(f"meta without a 32-hex guid: {meta_path}")
            continue
        guid = match[1].decode("ascii").lower()
        if folder and FOLDER_ASSET.search(metadata) is None:
            violations.append(f"folder meta without 'folderAsset: yes': {meta_path}")
        if guid in owners:
            violations.append(f"duplicate guid {guid} on both {owners[guid]} and {path}")
            continue
        owners[guid] = path
        assets.append(Asset(path, guid, metadata, folder))
    return Collection(tuple(assets), excluded, tuple(violations))


def resolve_root_prefix(prefix: str, name: str) -> str:
    return prefix.rstrip("/") if prefix else f"Packages/{name}"


def build_tar(root: Path, assets: Sequence[Asset], prefix: str) -> bytes:
    output = io.BytesIO()
    with tarfile.open(fileobj=output, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        def add(name: str, contents: bytes, *, folder: bool = False) -> None:
            info = tarfile.TarInfo(name)
            info.type = tarfile.DIRTYPE if folder else tarfile.REGTYPE
            info.mode = 0o755 if folder else 0o644
            info.size = len(contents)
            archive.addfile(info, None if folder else io.BytesIO(contents))

        for asset in assets:
            add(asset.guid, b"", folder=True)
            add(f"{asset.guid}/asset.meta", asset.meta)
            if not asset.folder:
                add(f"{asset.guid}/asset", (root / asset.path).read_bytes())
            add(f"{asset.guid}/pathname", f"{prefix}/{asset.path}".encode("utf-8"))
    return output.getvalue()


def deterministic_gzip(contents: bytes) -> bytes:
    result = gzip.compress(contents, compresslevel=6, mtime=0)
    return result[:9] + b"\xff" + result[10:]


def allowlist_paths(root: Path, files: list[str]) -> list[str] | None:
    omitted = {entry[1:] for entry in files if entry.startswith("!") and not entry.endswith("/")}
    omitted_dirs = tuple(entry[1:] for entry in files if entry.startswith("!") and entry.endswith("/"))
    paths: set[str] = set()
    for entry in files:
        if entry.startswith("!"):
            continue
        if any(character in entry for character in "*?[]{}"):
            return None
        path = root / checked_path(entry)
        if path.is_file():
            paths.add(entry)
        elif path.is_dir():
            for directory, subdirectories, names in os.walk(path):
                current = Path(directory)
                subdirectories[:] = [name for name in subdirectories if not (current / name).is_symlink()]
                paths.update(
                    (current / name).relative_to(root).as_posix()
                    for name in names if not (current / name).is_symlink()
                )
    return sorted((path for path in paths if path not in omitted and not path.startswith(omitted_dirs)), key=compare_path)


def required_npm_entries(document: dict[str, object]) -> list[str] | None:
    if document.get("bundleDependencies") or document.get("bundledDependencies"):
        # Bundled dependencies can extend the walk into node_modules.
        return None
    entries = [document.get("main"), document.get("browser")]
    bins = document.get("bin")
    entries.extend(bins.values() if isinstance(bins, dict) else (bins,))
    paths: list[str] = []
    for entry in entries:
        if entry is None:
            continue
        if not isinstance(entry, str):
            return None
        if entry:
            paths.append(PurePosixPath(checked_path(entry)).as_posix())
    return paths


@lru_cache(maxsize=4)
def npm_version() -> bytes:
    return subprocess.check_output([NPM, "--version"], timeout=15).strip()


def artifact_cache_key(root: Path, prefix: str) -> str | None:
    try:
        document = manifest(root)
        files = document.get("files")
        if not isinstance(files, list):
            return None
        entries: list[str] = []
        for item in files:
            if not isinstance(item, str):
                return None
            entries.append(item)
        paths = allowlist_paths(root, entries)
        required = required_npm_entries(document)
        forced = allowlist_paths(root, required) if required is not None else None
        if paths is None or forced is None:
            return None
        hashed = hashlib.sha256((root / "package.json").read_bytes())
        hashed.update(Path(__file__).read_bytes())
        hashed.update(sys.version.encode("utf-8"))
        hashed.update(zlib.ZLIB_RUNTIME_VERSION.encode("ascii"))
        hashed.update(npm_version())
        hashed.update(prefix.encode("utf-8"))
        for config in (".npmignore", ".gitignore", ".npmrc"):
            file = root / config
            hashed.update(config.encode("ascii") + b"\0")
            if file.is_file():
                hashed.update(file.read_bytes())
        auto_included = [
            path.name for path in root.iterdir()
            if path.is_file() and re.match(r"(?:readme|licen[cs]e|copying)(?:\.|$)", path.name, re.I)
        ]
        for path in sorted(set(paths) | set(forced) | set(auto_included), key=compare_path):
            info = (root / path).stat()
            if path.endswith(".meta"):
                folder_exists = (root / path.removesuffix(".meta")).is_dir()
                hashed.update(bytes((int(folder_exists),)))
            hashed.update(f"{path}\0{info.st_size}\0{info.st_mtime_ns}\0{info.st_ctime_ns}\0{info.st_ino}\0".encode("utf-8"))
        return hashed.hexdigest()
    except (OSError, ValueError, subprocess.SubprocessError):
        return None


def cache_directory(root: Path) -> Path:
    return root / ".artifacts/export-cache"


def read_cached(root: Path, key: str) -> Export | None:
    directory = cache_directory(root)
    try:
        contents = (directory / f"{key}.unitypackage").read_bytes()
        raw: object = json.loads((directory / f"{key}.json").read_bytes())
        if not isinstance(raw, dict):
            return None
        metadata = Metadata(**raw)
        if not all(isinstance(item, str) for item in (metadata.name, metadata.version, metadata.rootPrefix, metadata.sha256)):
            return None
        if not all(type(item) is int for item in (metadata.assetCount, metadata.folderCount, metadata.fileCount, metadata.excludedSampleCount)):
            return None
        return Export(contents, metadata) if sha256(contents) == metadata.sha256 else None
    except (OSError, ValueError, TypeError):
        return None


def prune_cache(directory: Path, keep: str) -> None:
    entries: list[tuple[float, Path]] = []
    for path in directory.iterdir():
        try:
            if path.suffix == ".tmp":
                if time.time() - path.stat().st_mtime > 3600:
                    path.unlink(missing_ok=True)
            elif path.suffix == ".unitypackage" and path.stem != keep:
                entries.append((path.stat().st_mtime, path))
        except OSError:
            continue
    for _, path in sorted(entries, reverse=True)[3:]:
        path.unlink(missing_ok=True)
        path.with_suffix(".json").unlink(missing_ok=True)


def write_cache(root: Path, key: str, result: Export) -> None:
    directory = cache_directory(root)
    try:
        directory.mkdir(parents=True, exist_ok=True)
        for name, contents in (
            (f"{key}.unitypackage", result.buffer),
            (f"{key}.json", (json.dumps(asdict(result.meta)) + "\n").encode("utf-8")),
        ):
            with tempfile.NamedTemporaryFile("wb", dir=directory, suffix=".tmp", delete=False) as stream:
                staged = Path(stream.name)
                try:
                    stream.write(contents)
                    stream.close()
                    staged.replace(directory / name)
                finally:
                    staged.unlink(missing_ok=True)
        prune_cache(directory, key)
    except OSError:
        pass


def export_unitypackage(root: Path, prefix: str = "", *, use_cache: bool = False) -> Export:
    key = artifact_cache_key(root, prefix) if use_cache else None
    if key is not None and (cached := read_cached(root, key)) is not None:
        return cached
    package = packaged_list(root)
    collected = collect_assets(root, package.files)
    if collected.violations:
        raise ValueError("package content violates the export invariants:\n  - " + "\n  - ".join(collected.violations))
    if not collected.assets:
        raise ValueError("no assets discovered; refusing to emit an empty package")
    resolved = resolve_root_prefix(prefix, package.name)
    stream = deterministic_gzip(build_tar(root, collected.assets, resolved))
    asset_count = len(collected.assets)
    folders = sum(asset.folder for asset in collected.assets)
    result = Export(stream, Metadata(
        package.name, package.version, resolved, sha256(stream), asset_count, folders,
        asset_count - folders, collected.excluded_samples,
    ))
    if key is not None:
        write_cache(root, key, result)
    return result


class Parser(argparse.ArgumentParser):
    def error(self, message: str) -> NoReturn:
        raise ValueError(message)


def main(args: Sequence[str]) -> int:
    parser = Parser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--package-root", type=Path, default=REPO_ROOT)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--root-prefix", default="")
    parser.add_argument("--cache", action="store_true")
    parser.add_argument("--json", action="store_true")
    try:
        options = parser.parse_args(args)
        root: Path = options.package_root.resolve()
        result = export_unitypackage(root, options.root_prefix, use_cache=options.cache)
        meta = result.meta
        out: Path = options.out or Path(f"{meta.name}-{meta.version}.unitypackage")
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_bytes(result.buffer)
        if options.json:
            print(json.dumps(asdict(meta)))
        else:
            print(f"[{NAME}] {out.name}\n[{NAME}] {meta.name}@{meta.version}")
            print(f"[{NAME}] {meta.assetCount} assets ({meta.fileCount} files, {meta.folderCount} folders); "
                  f"{meta.excludedSampleCount} Samples~/ entries excluded")
            print(f"[{NAME}] import root: {meta.rootPrefix}")
            print(f"[{NAME}] {len(result.buffer) / 1024**2:.2f} MB")
        return 0
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f"[{NAME}] ERROR: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
