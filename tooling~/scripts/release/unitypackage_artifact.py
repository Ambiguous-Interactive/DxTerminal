"""Model and validate the ustar payload emitted by the Unity package exporter."""

from __future__ import annotations

import gzip
import json
import re
from dataclasses import dataclass
from pathlib import PureWindowsPath

from unity.package_tests import fixture_dependencies

BLOCK_SIZE = 512
GUID = re.compile(r"[0-9a-f]{32}")
GUID_LINE = re.compile(r"^guid:\s*([0-9a-fA-F]{32})\b", re.MULTILINE)
ASSEMBLY_PROVIDERS = {
    "Unity.InputSystem": "com.unity.inputsystem",
    "UnityEngine.TestRunner": "com.unity.test-framework",
    "UnityEditor.TestRunner": "com.unity.test-framework",
}


@dataclass(frozen=True)
class Identity:
    name: str
    version: str


@dataclass(frozen=True)
class Asset:
    guid: str
    pathname: str
    meta: str
    content: bytes | None

    @property
    def is_folder(self) -> bool:
        return self.content is None


@dataclass(frozen=True)
class Artifact:
    root: str
    assets: tuple[Asset, ...]
    identity: Identity | None
    dependencies: dict[str, str]


def text(data: bytes) -> str:
    return data.decode("utf-8", errors="replace")


def tar_field(data: bytes) -> str:
    return text(data.split(b"\0", 1)[0])


def archive_members(buffer: bytes) -> dict[str, bytes]:
    tar = gzip.decompress(buffer)
    entries: dict[str, bytes] = {}
    names: set[str] = set()
    offset = 0
    while offset + BLOCK_SIZE <= len(tar):
        header = tar[offset:offset + BLOCK_SIZE]
        if not any(header):
            break
        name = tar_field(header[:100])
        size_field = tar_field(header[124:136]).strip()
        if size_field and not re.fullmatch(r"[0-7]{1,11}", size_field):
            raise ValueError(f"malformed tar size field at entry {name}")
        size = int(size_field or "0", 8)
        kind = header[156:157]
        if kind not in (b"0", b"5"):
            raise ValueError(f"unsupported tar entry type ({kind!r}) at entry {name}")
        checksum = tar_field(header[148:156]).strip()
        checksum_expected = sum(header[:148]) + 8 * ord(" ") + sum(header[156:])
        if not re.fullmatch(r"[0-7]+", checksum) or int(checksum, 8) != checksum_expected:
            raise ValueError(f"invalid tar checksum at entry {name}")
        prefix = tar_field(header[345:500])
        full_name = (f"{prefix}/{name}" if prefix else name).removesuffix("/")
        start = offset + BLOCK_SIZE
        end = start + size
        offset = (end + BLOCK_SIZE - 1) // BLOCK_SIZE * BLOCK_SIZE
        if offset > len(tar):
            raise ValueError(f"truncated tar entry {full_name}")
        if full_name in names:
            raise ValueError(f"duplicate tar entry {full_name}")
        names.add(full_name)
        if kind == b"5":
            if not GUID.fullmatch(full_name) or size:
                raise ValueError(f"unexpected archive entry: {full_name}")
        else:
            entries[full_name] = tar[start:end]
    if any(tar[offset:]):
        raise ValueError(f"trailing garbage after the last tar entry (byte {offset})")
    return entries


def meta_guid(meta: str) -> str | None:
    match = GUID_LINE.search(meta)
    return match[1].lower() if match else None


def meta_labels(meta: str) -> set[str]:
    lines = iter(meta.splitlines())
    for line in lines:
        match = re.fullmatch(r"labels:\s*(.*)", line)
        if match is None:
            continue
        if match[1]:
            return {match[1].strip()}
        labels: set[str] = set()
        for item in lines:
            parsed = re.fullmatch(r"\s*-\s*(\S.*)", item)
            if not parsed:
                break
            labels.add(parsed[1].strip())
        return labels
    return set()


def json_object(data: bytes) -> dict[str, object]:
    loaded: object = json.loads(text(data))
    if not isinstance(loaded, dict):
        raise ValueError("expected a JSON object")
    return loaded


def read_identity(root: str, assets: list[Asset]) -> Identity | None:
    for asset in assets:
        if asset.pathname != f"{root}/package.json" or asset.content is None:
            continue
        try:
            source = json_object(asset.content)
        except ValueError:
            return None
        name, version = source.get("name"), source.get("version")
        if isinstance(name, str) and isinstance(version, str):
            return Identity(name, version)
    return None


def scratch_dependencies(assets: list[Asset]) -> dict[str, str]:
    asmdefs: list[dict[str, object]] = []
    problems: list[str] = []
    for asset in assets:
        if asset.pathname.endswith(".asmdef"):
            try:
                asmdefs.append(json_object(asset.content or b""))
            except ValueError:
                problems.append(f"unreadable asmdef: {asset.pathname}")
    names = {name for asmdef in asmdefs if isinstance(name := asmdef.get("name"), str)}
    needed: dict[str, str] = {}
    defaults = fixture_dependencies("2021.3")
    for asmdef in asmdefs:
        name = asmdef.get("name", "?")
        references = asmdef.get("references", [])
        if not isinstance(references, list):
            problems.append(f"asmdef {name} has malformed references")
            continue
        for reference in references:
            if isinstance(reference, str) and reference in names:
                continue
            provider = ASSEMBLY_PROVIDERS.get(reference) if isinstance(reference, str) else None
            if provider is None:
                problems.append(f"asmdef {name} references unknown assembly {reference}")
            else:
                needed[provider] = defaults[provider]
        constraints = asmdef.get("defineConstraints", [])
        if not isinstance(constraints, list):
            problems.append(f"asmdef {name} has malformed defineConstraints")
        elif "UNITY_INCLUDE_TESTS" in constraints:
            needed["com.unity.test-framework"] = defaults["com.unity.test-framework"]
    if problems:
        raise ValueError("artifact asmdef dependencies cannot be satisfied:\n  - " + "\n  - ".join(problems))
    return needed


def list_artifact(buffer: bytes) -> Artifact:
    by_guid: dict[str, dict[str, bytes]] = {}
    owner: dict[str, str] = {}
    problems: list[str] = []
    for name, data in archive_members(buffer).items():
        guid, _, member = name.partition("/")
        if not GUID.fullmatch(guid) or not member or "/" in member:
            problems.append(f"unexpected archive entry: {name}")
            continue
        if member not in ("asset", "asset.meta", "pathname"):
            problems.append(f"unexpected member {member} in {guid}")
            continue
        by_guid.setdefault(guid, {})[member] = data

    assets: list[Asset] = []
    for guid, parts in by_guid.items():
        pathname = text(parts.get("pathname", b"")).strip()
        meta = text(parts.get("asset.meta", b""))
        if not pathname:
            problems.append(f"guid {guid} has no pathname")
            continue
        if not meta:
            problems.append(f"guid {guid} has no asset.meta")
            continue
        components = pathname.split("/")
        if (any(part in ("", ".", "..") for part in components) or "\\" in pathname
                or "\0" in pathname or ":" in pathname or PureWindowsPath(pathname).drive):
            problems.append(f"unsafe pathname for guid {guid}: {pathname}")
        if pathname in owner:
            problems.append(f"pathname {pathname} is claimed by both {owner[pathname]} and {guid}")
        owner[pathname] = guid
        found_guid = meta_guid(meta)
        if guid != found_guid:
            problems.append(f"meta guid {found_guid or '(none)'} disagrees with directory {guid}")
        assets.append(Asset(guid, pathname, meta, parts.get("asset")))

    roots = {"/".join(asset.pathname.split("/")[:2]) for asset in assets}
    if not assets:
        problems.append("archive carries no GUID directories")
    elif len(roots) != 1 or "/" not in next(iter(roots)):
        problems.append("pathnames do not share one import root")
    if problems:
        raise ValueError("artifact invariant violations:\n  - " + "\n  - ".join(problems))

    root = roots.pop()
    assets.sort(key=lambda asset: asset.pathname)
    return Artifact(root, tuple(assets), read_identity(root, assets), scratch_dependencies(assets))
