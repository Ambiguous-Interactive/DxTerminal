"""Read T13 editor profiles and validate the files emitted by Unity."""

from __future__ import annotations

import hashlib
import json
import re
import shutil
from dataclasses import dataclass
from pathlib import Path
from typing import TypedDict
from xml.etree import ElementTree

INPUT_HANDLERS = {"legacy": 0, "both": 2, "input-system": 1}
REQUIRED_FAMILIES = frozenset(("2021.3", "2022.3", "6000.0"))
FIXED_TEST_FILES = (
    "EditorCompatibilityProbe.cs", "EditorCompatibilityProbe.cs.meta",
    "Compatibility.Editor.Tests.asmdef", "Compatibility.Editor.Tests.asmdef.meta",
)
PERSISTENCE_FILES = ("FixtureThemePersister.cs", "FixtureThemePersister.cs.meta")


@dataclass(frozen=True)
class Profile:
    input_profile: str
    domain_reload_enabled: bool


@dataclass(frozen=True)
class Leg:
    id: str
    family: str
    pattern: re.Pattern[str]
    expected_version: str | None
    profile: Profile

    def matches(self, version: str) -> bool:
        return bool(version and (self.expected_version is None or version == self.expected_version)
                    and self.pattern.search(version))


@dataclass(frozen=True)
class Matrix:
    revision: str
    coverage: tuple[str, ...]
    editors: tuple[Leg, ...]
    digest: str


class DomainSettings(TypedDict):
    enabled: int
    options: int
    domainReloadEnabled: bool


class TestResults(TypedDict):
    passed: bool
    result: str | None
    reason: str | None


def string_field(data: dict[str, object], field: str, owner: str) -> str:
    value = data.get(field)
    if not isinstance(value, str) or not value:
        raise ValueError(f"{owner} is missing {field}")
    return value


def read_profile(data: dict[str, object], owner: str, default: Profile | None = None) -> Profile:
    profile = data.get("inputProfile")
    if profile is None and default is not None:
        profile = default.input_profile
    if not isinstance(profile, str) or profile not in INPUT_HANDLERS:
        raise ValueError(f"{owner} inputProfile must be legacy, both, or input-system")
    default_reload = default.domain_reload_enabled if default is not None else None
    reload = data.get("domainReloadEnabled", default_reload)
    if not isinstance(reload, bool):
        raise ValueError(f"{owner} domainReloadEnabled must be boolean")
    return Profile(profile, reload)


def decode_matrix(raw: object) -> Matrix:
    if not isinstance(raw, dict):
        raise ValueError("compatibility matrix must be an object")
    schema = raw.get("schemaVersion")
    if isinstance(schema, bool) or schema != 1:
        raise ValueError("compatibility matrix has an unsupported schema")
    revision = string_field(raw, "fixtureRevision", "compatibility matrix")
    profile = read_profile(raw, "compatibility matrix")
    coverage = raw.get("coverage")
    if not isinstance(coverage, list) or not coverage or not all(isinstance(item, str) and item for item in coverage):
        raise ValueError("compatibility matrix coverage must name the covered contracts")
    editors = raw.get("editors")
    if not isinstance(editors, list) or not editors:
        raise ValueError("compatibility matrix has no editors")
    legs: dict[str, Leg] = {}
    for entry in editors:
        if not isinstance(entry, dict):
            raise ValueError("compatibility matrix contains an invalid editor")
        leg_id = string_field(entry, "id", "compatibility matrix editor")
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]*", leg_id):
            raise ValueError(f"compatibility matrix editor has an invalid id: {leg_id}")
        if leg_id in legs:
            raise ValueError(f"duplicate compatibility matrix editor: {leg_id}")
        family = string_field(entry, "family", "compatibility matrix editor")
        pattern = re.compile(string_field(entry, "versionPattern", "compatibility matrix editor"))
        expected = string_field(entry, "expectedVersion", f"editor {leg_id}") if "expectedVersion" in entry else None
        legs[leg_id] = Leg(leg_id, family, pattern, expected, read_profile(entry, f"editor {leg_id}", profile))
    missing = sorted(REQUIRED_FAMILIES - {leg.family for leg in legs.values()})
    if missing:
        raise ValueError(f"compatibility matrix is missing the {missing[0]} editor family")
    # Match JSON.stringify while preserving the source member order for older reports.
    digest = hashlib.sha256(json.dumps(raw, separators=(",", ":"), ensure_ascii=False).encode()).hexdigest()
    return Matrix(revision, tuple(coverage), tuple(legs.values()), digest)


def load_matrix(path: Path) -> Matrix:
    return decode_matrix(json.loads(path.read_bytes()))


def copy_fixture_files(fixture_root: Path, project: Path) -> None:
    source = fixture_root / "Assets"
    if not source.is_dir():
        raise ValueError(f"fixture root has no Assets directory: {fixture_root}")
    shutil.copytree(source, project / "Assets", symlinks=True, dirs_exist_ok=True)
    compatibility = project / "Assets/Compatibility"
    editor = compatibility / "Editor"
    editor.mkdir()
    for name in FIXED_TEST_FILES:
        (compatibility / name).rename(editor / name)
    for name in PERSISTENCE_FILES:
        (compatibility / name).rename(project / "Assets" / name)


def canonical_field(text: str, name: str, allowed: range) -> tuple[re.Match[str], int]:
    matches = list(re.finditer(rf"^([ \t]*{name}:[ \t]*)(.*?)([ \t]*\r?)$", text, re.MULTILINE))
    if len(matches) != 1:
        raise ValueError(f"settings must contain exactly one {name} field (found {len(matches)})")
    match = matches[0]
    value = int(match[2]) if re.fullmatch(r"[0-9]+", match[2]) else -1
    if value not in allowed:
        raise ValueError(f"settings have an unsupported {name} value: {match[2]}")
    return match, value


def replace_field(text: str, name: str, value: int, allowed: range) -> str:
    match, _ = canonical_field(text, name, allowed)
    return f"{text[:match.start()]}{match[1]}{value}{match[3]}{text[match.end():]}"


def read_input_handler(project: Path) -> int:
    text = (project / "ProjectSettings/ProjectSettings.asset").read_bytes().decode()
    return canonical_field(text, "activeInputHandler", range(3))[1]


def read_domain_settings(project: Path) -> DomainSettings:
    text = (project / "ProjectSettings/EditorSettings.asset").read_bytes().decode()
    enabled = canonical_field(text, "m_EnterPlayModeOptionsEnabled", range(2))[1]
    options = canonical_field(text, "m_EnterPlayModeOptions", range(4))[1]
    return DomainSettings(enabled=enabled, options=options, domainReloadEnabled=not enabled or not options & 1)


def apply_project_settings(project: Path, profile: Profile) -> None:
    player_file = project / "ProjectSettings/ProjectSettings.asset"
    editor_file = project / "ProjectSettings/EditorSettings.asset"
    handler = INPUT_HANDLERS[profile.input_profile]
    disable_reload = int(not profile.domain_reload_enabled)
    player = replace_field(player_file.read_bytes().decode(), "activeInputHandler", handler, range(3))
    editor = replace_field(editor_file.read_bytes().decode(), "m_EnterPlayModeOptionsEnabled", disable_reload, range(2))
    editor = replace_field(editor, "m_EnterPlayModeOptions", disable_reload, range(4))
    player_file.write_bytes(player.encode())
    editor_file.write_bytes(editor.encode())


class NoDoctype(ElementTree.TreeBuilder):
    def doctype(self, name: str, public_id: str | None, system_id: str | None) -> None:
        raise ElementTree.ParseError("DOCTYPE is not permitted in Unity test results")


def parse_test_results(path: Path) -> TestResults:
    def fail(reason: str, result: str | None = None) -> TestResults:
        return TestResults(passed=False, result=result, reason=reason)

    try:
        xml = path.read_text(encoding="utf-8-sig").lstrip()
    except FileNotFoundError:
        return fail("test results file was not written")
    except UnicodeError:
        return fail("test results have a malformed test-run root")
    try:
        root = ElementTree.fromstring(xml, parser=ElementTree.XMLParser(target=NoDoctype()))
    except ElementTree.ParseError as error:
        declaration_end = xml.find("?>") + 2 if xml.startswith("<?xml") else 0
        root_start = xml[declaration_end:].lstrip()
        root_end = xml.find(">", declaration_end)
        if (str(error).startswith("duplicate attribute") and error.position[0] == 1
                and root_start.startswith("<test-run") and error.position[1] <= root_end):
            return fail("test results have malformed test-run attributes")
        return fail("test results have a malformed test-run root")

    if root.tag != "test-run" or any(child is not root for child in root.iter("test-run")):
        return fail("test results have a malformed test-run root")
    result = root.get("result")
    if result != "Passed":
        return fail("test-run result is not Passed", result)
    counts: dict[str, int] = {}
    for name in ("total", "passed", "failed", "skipped", "inconclusive"):
        value = root.get(name, "")
        if not re.fullmatch(r"0|[1-9][0-9]{0,15}", value) or int(value) > 9_007_199_254_740_991:
            return fail(f"test-run {name} count is invalid", result)
        counts[name] = int(value)
    if not counts["total"] or not counts["passed"]:
        return fail("test-run contains no passed tests", result)
    if counts["total"] != counts["passed"]:
        return fail("test-run passed count does not equal total", result)
    if any(counts[name] for name in ("failed", "skipped", "inconclusive")):
        return fail("test-run contains failed, skipped, or inconclusive tests", result)
    return TestResults(passed=True, result=result, reason=None)
