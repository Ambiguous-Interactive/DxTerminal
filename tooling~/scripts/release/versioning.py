"""Pure version, changelog, and release-tag rules."""

from __future__ import annotations

import re
from dataclasses import dataclass
from datetime import date
from typing import Literal

SEMVER = (
    r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)"
    r"(?:-((?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*))?"
    r"(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"
)
VERSION = re.compile(SEMVER)
RELEASE_SUBJECT = re.compile(rf"release: v({SEMVER})(?: \(#[0-9]+\))?")
DATE = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}")
UNRELEASED_HEADING = "## Unreleased"


@dataclass(frozen=True)
class Version:
    major: int
    minor: int
    patch: int
    prerelease: tuple[str, ...] | None
    build: tuple[str, ...] | None


@dataclass(frozen=True)
class TagDecision:
    action: Literal["tag", "noop", "warn", "fail"]
    tag: str | None
    reason: str


def parse_version(value: object) -> Version | None:
    match = VERSION.fullmatch(value) if isinstance(value, str) else None
    if match is None:
        return None
    return Version(
        int(match[1]), int(match[2]), int(match[3]),
        tuple(match[4].split(".")) if match[4] else None,
        tuple(match[5].split(".")) if match[5] else None,
    )


def bump_version(value: str, kind: str) -> str:
    version = parse_version(value)
    if version is None:
        raise ValueError(f"invalid semver version: {value}")
    major, minor, patch = version.major, version.minor, version.patch
    if kind == "patch":
        patch += 1
    elif kind == "minor":
        minor, patch = minor + 1, 0
    elif kind == "major":
        major, minor, patch = major + 1, 0, 0
    else:
        raise ValueError(f"unknown bump kind: {kind} (expected patch, minor, or major)")
    return f"{major}.{minor}.{patch}"


def parse_release_subject(subject: object) -> str | None:
    if not isinstance(subject, str):
        return None
    first_line = subject.partition("\n")[0].strip()
    match = RELEASE_SUBJECT.fullmatch(first_line)
    return match[1] if match else None


def section_heading(version: str, released: str) -> str:
    if parse_version(version) is None:
        raise ValueError(f"invalid semver version: {version}")
    try:
        if not DATE.fullmatch(released):
            raise ValueError()
        date.fromisoformat(released)
    except ValueError:
        raise ValueError(f"invalid release date (expected YYYY-MM-DD): {released}") from None
    return f"## [{version}] - {released}"


def changelog_lines(text: str) -> list[str]:
    return [line.removesuffix("\r") for line in text.split("\n")]


def section_bounds(lines: list[str], heading: str) -> tuple[int, int] | None:
    if heading not in lines:
        return None
    start = lines.index(heading)
    end = next((index for index in range(start + 1, len(lines)) if lines[index].startswith("## ")), len(lines))
    return start, end


def extract_section(text: str, heading: str) -> str | None:
    lines = changelog_lines(text)
    bounds = section_bounds(lines, heading)
    if bounds is None:
        return None
    start, end = bounds
    return "\n".join(lines[start + 1:end]).strip()


def find_version_heading(text: str, version: str) -> str | None:
    if parse_version(version) is None:
        raise ValueError(f"invalid semver version: {version}")
    prefix = f"## [{version}] - "
    return next((
        line for line in changelog_lines(text)
        if line.startswith(prefix) and DATE.fullmatch(line[len(prefix):].rstrip(" \t"))
    ), None)


def rotate_unreleased(text: str, version: str, released: str) -> str:
    heading = section_heading(version, released)
    lines = changelog_lines(text)
    bounds = section_bounds(lines, UNRELEASED_HEADING)
    if bounds is None:
        raise ValueError(f'CHANGELOG has no "{UNRELEASED_HEADING}" section')
    start, end = bounds
    if end == len(lines):
        raise ValueError(f'"{UNRELEASED_HEADING}" is the last section; expected a released version heading after it')
    body = "\n".join(lines[start + 1:end]).strip()
    if not body:
        raise ValueError(f'"{UNRELEASED_HEADING}" is empty; nothing to release')
    return "\n".join([*lines[:start], UNRELEASED_HEADING, "", heading, "", body, "", *lines[end:]])


def evaluate_tag_push(version: str, subject: str, tag_exists: bool, documented: bool) -> TagDecision:
    if parse_version(version) is None:
        return TagDecision("fail", None, f"package.json carries an invalid version: {version}")
    tag = f"v{version}"
    if tag_exists:
        return TagDecision("noop", tag, f"tag {tag} already exists; nothing to do")
    subject_version = parse_release_subject(subject)
    if subject_version is not None and subject_version != version:
        return TagDecision(
            "warn" if documented else "noop", tag,
            f"push subject names release v{subject_version} but package.json carries {version}",
        )
    if subject_version is not None:
        if documented:
            return TagDecision("tag", tag, f"release subject names {tag} and the changelog heading exists")
        return TagDecision("fail", tag, f'release subject names {tag} but CHANGELOG has no "## [{version}] - date" heading')
    if documented:
        return TagDecision("warn", tag, f'CHANGELOG documents {version} but the push subject is not "release: {tag}"')
    return TagDecision("noop", tag, "ordinary package.json push; not a release")


def diff_lines(before_text: str, after_text: str) -> list[str]:
    """Align unchanged lines using the longest common subsequence."""
    before = before_text.split("\n") if before_text else []
    after = after_text.split("\n") if after_text else []
    lengths = [[0] * (len(after) + 1) for _ in range(len(before) + 1)]
    for row in range(len(before) - 1, -1, -1):
        for column in range(len(after) - 1, -1, -1):
            if before[row] == after[column]:
                lengths[row][column] = lengths[row + 1][column + 1] + 1
            else:
                lengths[row][column] = max(lengths[row + 1][column], lengths[row][column + 1])
    result: list[str] = []
    row = column = 0
    while row < len(before) and column < len(after):
        if before[row] == after[column]:
            result.append(f"  {before[row]}")
            row += 1
            column += 1
        elif lengths[row + 1][column] >= lengths[row][column + 1]:
            result.append(f"- {before[row]}")
            row += 1
        else:
            result.append(f"+ {after[column]}")
            column += 1
    result.extend(f"- {line}" for line in before[row:])
    result.extend(f"+ {line}" for line in after[column:])
    return result
