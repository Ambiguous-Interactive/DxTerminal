"""Prepare and verify a release without publishing it."""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import NoReturn

if __package__:
    from .versioning import (
        TagDecision, bump_version, diff_lines, evaluate_tag_push, extract_section,
        find_version_heading, parse_version, rotate_unreleased,
    )
else:
    from versioning import (
        TagDecision, bump_version, diff_lines, evaluate_tag_push, extract_section,
        find_version_heading, parse_version, rotate_unreleased,
    )

REPO_ROOT = Path(__file__).resolve().parents[3]
VERSION_FIELD = re.compile(r'("version"\s*:\s*")([^"]+)(")')
PACKAGE_NAME = re.compile(r"(?:@[A-Za-z0-9_.-]+/)?[A-Za-z0-9_][A-Za-z0-9_.-]*")
INTEGRITY = re.compile(r"sha512-[A-Za-z0-9+/]{86}==")


@dataclass(frozen=True)
class Change:
    path: Path
    label: str
    before: str
    after: str


@dataclass(frozen=True)
class Preparation:
    current: str
    version: str
    tag: str
    branch: str
    date: str
    changes: tuple[Change, ...]


@dataclass(frozen=True)
class PublishDecision:
    publish: bool
    dist_tag: str
    reason: str


def read_utf8(path: Path) -> str:
    return path.read_bytes().decode("utf-8")


def version_from_manifest(path: Path) -> str:
    manifest: object = json.loads(read_utf8(path))
    version: object = manifest.get("version") if isinstance(manifest, dict) else None
    if not isinstance(version, str) or parse_version(version) is None:
        raise ValueError(f"package.json carries an invalid version: {version}")
    return version


def ref_exists(ref: str) -> bool:
    try:
        result = subprocess.run(
            ["git", "rev-parse", "--verify", "-q", ref],
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        )
    except FileNotFoundError:
        raise ValueError("git is unavailable; cannot check for existing release refs") from None
    return result.returncode == 0


def prepare_release(
    package: Path, changelog: Path, *, bump: str | None, version: str | None,
    exists: Callable[[str], bool] = ref_exists,
) -> Preparation:
    text = read_utf8(package)
    fields = list(VERSION_FIELD.finditer(text))
    if len(fields) != 1:
        raise ValueError(f'expected exactly one "version" field in package.json, found {len(fields)}')
    field = fields[0]
    current = field[2]
    if parse_version(current) is None:
        raise ValueError(f"package.json carries an invalid version: {current}")
    if version is None:
        if bump not in ("patch", "minor", "major"):
            raise ValueError(f"unknown --bump kind: {bump} (expected patch, minor, or major; or pass --version)")
        version = bump_version(current, bump)
    parsed = parse_version(version)
    if parsed is None:
        raise ValueError(f"invalid --version (expected semver): {version}")
    if version == current:
        raise ValueError(f"version is already {version}; nothing to release")
    if parsed.build is not None:
        raise ValueError(f"--version {version} carries build metadata; build metadata is not supported for release versions")
    tag = f"v{version}"
    branch = f"release/{tag}"
    if exists(f"refs/tags/{tag}"):
        raise ValueError(f"refs/tags/{tag} already exists; delete it or pick another version")
    local, remote = f"refs/heads/{branch}", f"refs/remotes/origin/{branch}"
    if exists(local) or exists(remote):
        raise ValueError(f"{branch} already exists (checked {local} and {remote}); delete it or pick another version")
    release_date = datetime.now(timezone.utc).date().isoformat()
    notes = read_utf8(changelog)
    return Preparation(current, version, tag, branch, release_date, (
        Change(package, "package.json", text, text[:field.start(2)] + version + text[field.end(2):]),
        Change(changelog, "CHANGELOG.md", notes, rotate_unreleased(notes, version, release_date)),
    ))


def notes_for(version: str, changelog: Path) -> str:
    text = read_utf8(changelog)
    heading = find_version_heading(text, version)
    if heading is None:
        raise ValueError(f'CHANGELOG has no "## [{version}] - date" heading; release notes cannot be extracted')
    notes = extract_section(text, heading)
    if not notes:
        raise ValueError(f"CHANGELOG section for {version} is empty; nothing to publish as release notes")
    return notes


def dist_tag_for(version: str) -> str:
    parsed = parse_version(version)
    if parsed is None:
        raise ValueError(f"invalid semver version: {version}")
    return "next" if parsed.prerelease is not None else "latest"


def registry_integrity(spec: str) -> str | None:
    npm = shutil.which("npm.cmd" if os.name == "nt" else "npm")
    if not npm:
        raise ValueError("npm is unavailable; cannot check the release registry")
    result = subprocess.run(
        [npm, "view", spec, "dist.integrity", "--json", "--registry=https://registry.npmjs.org"],
        stdin=subprocess.DEVNULL, capture_output=True,
    )
    try:
        output: object = json.loads(result.stdout)
    except (ValueError, UnicodeError):
        output = None
    if result.returncode:
        if result.returncode == 1 and isinstance(output, dict):
            error: object = output.get("error")
            if isinstance(error, dict) and error.get("code") == "E404":
                return None
        raise ValueError("registry probe failed; cannot prove whether the version exists")
    if not isinstance(output, str) or not INTEGRITY.fullmatch(output):
        raise ValueError("registry returned missing or unsupported integrity")
    return output


def publish_decision(
    name: str, version: str, artifact: Path | None, *, probe: Callable[[str], str | None] = registry_integrity,
) -> PublishDecision:
    tag = dist_tag_for(version)
    if not name:
        raise ValueError("missing package name")
    if not PACKAGE_NAME.fullmatch(name):
        raise ValueError("invalid package name")
    spec = f"{name}@{version}"
    integrity = probe(spec)
    if integrity is None:
        return PublishDecision(True, tag, f"{spec} is not on the registry yet")
    if artifact is None:
        raise ValueError("missing --artifact")
    actual = "sha512-" + base64.b64encode(hashlib.sha512(artifact.read_bytes()).digest()).decode("ascii")
    if integrity != actual:
        raise ValueError("registry integrity does not match the release tarball; refusing to skip publish")
    return PublishDecision(False, tag, f"{spec} has identical registry integrity; skipping publish")


def verify_remote_tag(tag: str, sha: str) -> None:
    if not tag.startswith("v") or parse_version(tag[1:]) is None or not re.fullmatch(r"[a-f0-9]{40}", sha):
        raise ValueError("expected a version tag and full commit SHA")
    ref = f"refs/tags/{tag}"
    peeled = f"{ref}^{{}}"
    result = subprocess.run(
        ["git", "ls-remote", "--exit-code", "origin", ref, peeled],
        stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8", check=True,
    )
    refs: dict[str, str] = {}
    for line in result.stdout.splitlines():
        fields = line.split()
        if len(fields) == 2:
            commit, name = fields
            refs[name] = commit
    if ref not in refs or refs.get(peeled, refs[ref]) != sha:
        raise ValueError("remote tag is missing or does not point to the verified commit")


def append_output(file: Path | None, entries: dict[str, str]) -> None:
    if file is not None:
        with file.open("a", encoding="utf-8", newline="\n") as stream:
            stream.writelines(f"{key}={value}\n" for key, value in entries.items())


def run_prepare(args: argparse.Namespace) -> None:
    result = prepare_release(args.package_json, args.changelog, bump=args.bump, version=args.version)
    if args.dry_run:
        print(f"[release] dry-run: {result.current} -> {result.version} ({result.date}); nothing written, nothing pushed")
        for change in result.changes:
            print(f"--- {change.label}\n+++ {change.label} (proposed)")
            print("\n".join(diff_lines(change.before, change.after)))
        return
    for change in result.changes:
        change.path.write_bytes(change.after.encode("utf-8"))
    print(f"[release] prepared {result.current} -> {result.version} ({result.date})")
    print(f"[release] tag: {result.tag}; branch: {result.branch}")
    print(
        f'[release] wrote package.json, CHANGELOG.md; open the release branch and squash-merge with '
        f'subject "release: {result.tag}" to trigger auto-tagging'
    )


def run_tag_gate(args: argparse.Namespace) -> None:
    version = args.version if args.version is not None else version_from_manifest(args.package_json)
    if parse_version(version) is None:
        raise ValueError(f"package.json carries an invalid version: {version}")
    checked = args.tag_exists
    if args.package_json is not None and not checked:
        checked = ref_exists(f"refs/tags/v{version}") or ref_exists(f"refs/tags/{version}")
    documented = find_version_heading(read_utf8(args.changelog), version) is not None
    decision: TagDecision = evaluate_tag_push(version, args.subject, checked, documented)
    values = {"action": decision.action}
    if decision.tag is not None:
        values.update(version=version, tag=decision.tag)
    append_output(args.github_output, values)
    if decision.action == "tag":
        print(f"[release-tag] decision: tag {decision.tag} ({decision.reason})")
    elif decision.action == "noop":
        print(f"[release-tag] decision: no-op ({decision.reason})")
    elif decision.action == "warn":
        print(f"::warning::[release-tag] {decision.reason}")
        print(f"[release-tag] refusing auto-tag; manual fallback for {decision.tag}:")
        print(f'[release-tag]   git tag -a {decision.tag} -m "DxTerminal {version}"')
        print(f"[release-tag]   git push origin {decision.tag}")
    else:
        raise ValueError(decision.reason)


def run_verify(args: argparse.Namespace) -> None:
    if parse_version(args.version) is None:
        raise ValueError(f"package.json carries an invalid version: {args.version}")
    candidate = args.command == "verify-candidate"
    if candidate and not args.dry_run:
        raise ValueError("verify-candidate requires --dry-run; publishing requires verify-release and a version tag")
    if not candidate and args.tag != f"v{args.version}":
        raise ValueError(
            f"tag {args.tag} does not match package.json version {args.version} (expected v{args.version})"
        )
    notes_for(args.version, args.changelog)
    dist = dist_tag_for(args.version)
    entries = {"version": args.version, "dist-tag": dist}
    if candidate:
        print(f"[release-candidate] artifact-only: package.json {args.version}, dated notes verified; not publish authorization")
    else:
        entries = {"version": args.version, "tag": args.tag, "dist-tag": dist}
        print(f"[release-verify] ok: tag {args.tag} == package.json {args.version}, changelog heading present, dist-tag: {dist}")
    append_output(args.github_output, entries)


def run_notes(args: argparse.Namespace) -> None:
    body = notes_for(args.version, args.changelog)
    lines = body.count("\n") + 1
    if args.output is not None:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_bytes(f"{body}\n".encode("utf-8"))
        print(f"[release-notes] wrote {lines} lines to {args.output}")
    else:
        print(body)
    append_output(args.github_output, {"lines": str(lines)})


def run_publish_gate(args: argparse.Namespace) -> None:
    decision = publish_decision(args.name, args.version, args.artifact)
    print(f"[release-publish] {decision.reason}")
    append_output(args.github_output, {"publish": str(decision.publish).lower(), "dist-tag": decision.dist_tag})


class Parser(argparse.ArgumentParser):
    def error(self, message: str) -> NoReturn:
        raise ValueError(message)


def cli_parser() -> argparse.ArgumentParser:
    parser = Parser(description=__doc__, allow_abbrev=False)
    commands = parser.add_subparsers(dest="command", required=True)

    def options(name: str, run: Callable[[argparse.Namespace], None]) -> argparse.ArgumentParser:
        subcommand = commands.add_parser(name, allow_abbrev=False)
        subcommand.set_defaults(run=run)
        return subcommand

    prepare = options("prepare", run_prepare)
    prepare.add_argument("--bump")
    prepare.add_argument("--version")
    prepare.add_argument("--package-json", type=Path, default=REPO_ROOT / "package.json")
    prepare.add_argument("--changelog", type=Path, default=REPO_ROOT / "CHANGELOG.md")
    prepare.add_argument("--dry-run", action="store_true")
    gate = options("tag-gate", run_tag_gate)
    version = gate.add_mutually_exclusive_group(required=True)
    version.add_argument("--version")
    version.add_argument("--package-json", type=Path)
    gate.add_argument("--subject", required=True)
    gate.add_argument("--tag-exists", action="store_true")
    for name, run in (("verify-release", run_verify), ("verify-candidate", run_verify), ("notes", run_notes)):
        subcommand = options(name, run)
        subcommand.add_argument("--version", required=True)
        subcommand.add_argument("--changelog", type=Path, default=REPO_ROOT / "CHANGELOG.md")
        subcommand.add_argument("--github-output", type=Path)
        if name == "verify-release":
            subcommand.add_argument("--tag", required=True)
        elif name == "verify-candidate":
            subcommand.add_argument("--dry-run", action="store_true")
        else:
            subcommand.add_argument("--output", type=Path)
    gate.add_argument("--changelog", type=Path, default=REPO_ROOT / "CHANGELOG.md")
    gate.add_argument("--github-output", type=Path)
    publish = options("publish-gate", run_publish_gate)
    publish.add_argument("--name", required=True)
    publish.add_argument("--version", required=True)
    publish.add_argument("--artifact", type=Path)
    publish.add_argument("--github-output", type=Path)
    remote = options("verify-remote-tag", lambda args: verify_remote_tag(args.tag, args.sha))
    remote.add_argument("--tag", required=True)
    remote.add_argument("--sha", required=True)
    return parser


def main(argv: Sequence[str]) -> int:
    parser = cli_parser()
    try:
        args = parser.parse_args(argv)
        args.run(args)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        print(f"[release] ERROR: {error}", file=sys.stderr)
        parser.print_usage(sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
