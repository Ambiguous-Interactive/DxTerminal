"""Release decisions verified without writing to GitHub or npm."""

from __future__ import annotations

import base64
import hashlib
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

RELEASE = Path(__file__).resolve().parents[1] / "release"
sys.path.insert(0, str(RELEASE.parent))

from release.release import dist_tag_for, notes_for, prepare_release, publish_decision, registry_integrity
from release.versioning import (
    Version, bump_version, diff_lines, evaluate_tag_push, extract_section, find_version_heading,
    parse_release_subject, parse_version, rotate_unreleased, section_heading,
)

RC = "1.0.0-rc25.0"
NEXT = "1.0.0-rc26.0"
OLD = "## [1.0.0-rc25.0] - 2026-03-10"
CHANGELOG = f"# Changelog\n\n## Unreleased\n\n### Added\n\n- Feature one.\n\n{OLD}\n\n- Old.\n"
PACKAGE = b'{\r\n  "name": "fixture",\r\n  "version": "1.0.0-rc25.0"\r\n}\r\n'


class VersioningTests(unittest.TestCase):
    def test_semver(self) -> None:
        for value, expected in (
            ("0.0.0", Version(0, 0, 0, None, None)),
            ("1.2.3", Version(1, 2, 3, None, None)),
            (RC, Version(1, 0, 0, ("rc25", "0"), None)),
            ("1.0.0-0", Version(1, 0, 0, ("0",), None)),
            ("1.0.0-rc.1", Version(1, 0, 0, ("rc", "1"), None)),
            ("2.0.0+build.5", Version(2, 0, 0, None, ("build", "5"))),
            ("1.2.3-alpha.1+meta", Version(1, 2, 3, ("alpha", "1"), ("meta",))),
        ):
            with self.subTest(value=value):
                self.assertEqual(parse_version(value), expected)
        for value in ("", "v1.2.3", "1.2", "1.2.3.4", "01.2.3", "1.02.3", "1.2.3-", "1.2.3-rc.",
                      "1.2.3+", "latest", "1.2.3-rc#", "1.2.3-01", "1.2.3\n", None, 42):
            with self.subTest(value=value):
                self.assertIsNone(parse_version(value))

    def test_bumps_and_distribution_tags(self) -> None:
        for before, kind, expected in (
            ("1.2.3", "patch", "1.2.4"), ("1.2.3", "minor", "1.3.0"), ("1.2.3", "major", "2.0.0"),
            (RC, "patch", "1.0.1"), (RC, "minor", "1.1.0"), (RC, "major", "2.0.0"),
            ("1.2.3+build.5", "patch", "1.2.4"), ("0.0.1", "major", "1.0.0"),
        ):
            with self.subTest(before=before, kind=kind):
                self.assertEqual(bump_version(before, kind), expected)
        with self.assertRaisesRegex(ValueError, "invalid semver"):
            bump_version("invalid", "patch")
        with self.assertRaisesRegex(ValueError, "unknown bump kind"):
            bump_version("1.2.3", "prerelease")
        self.assertEqual(dist_tag_for(RC), "next")
        self.assertEqual(dist_tag_for("1.0.1"), "latest")
        self.assertEqual(dist_tag_for("2.0.0-beta.1+build"), "next")

    def test_release_subject(self) -> None:
        for suffix in ("", " (#123)", " (#5)\n\nLong squash body\nwith lines"):
            self.assertEqual(parse_release_subject(f"release: v{NEXT}{suffix}"), NEXT)
        for invalid in ("release: 1.2.3", "release: v1.2", "Release: v1.2.3", "release: v1.2.3 extra",
                        "release:v1.2.3", "merge release: v1.2.3", "docs: readme", "release: vnot-a-version",
                        "release: v1.2.3 (#abc)", None):
            self.assertIsNone(parse_release_subject(invalid))

    def test_changelog_rotation_and_extract(self) -> None:
        date = "2026-09-16"
        heading = section_heading(NEXT, date)
        expected = f"# Changelog\n\n## Unreleased\n\n{heading}\n\n### Added\n\n- Feature one.\n\n{OLD}\n\n- Old.\n"
        for source in (CHANGELOG, CHANGELOG.replace("\n", "\r\n")):
            self.assertEqual(rotate_unreleased(source, NEXT, date), expected)
            self.assertEqual(extract_section(source, "## Unreleased"), "### Added\n\n- Feature one.")
        self.assertEqual(extract_section(expected, "## Unreleased"), "")
        self.assertIsNone(extract_section(expected, "## [9.9.9] - 2026-01-01"))
        self.assertEqual(extract_section("## Unreleased\n\n- At EOF.", "## Unreleased"), "- At EOF.")
        self.assertEqual(find_version_heading(expected, NEXT), heading)
        self.assertEqual(find_version_heading(expected.replace("\n", "\r\n"), NEXT), heading)
        self.assertIsNone(find_version_heading(expected.replace("2026-09-16", "2026-9-16"), NEXT))
        for source, version, released, error in (
            ("missing", NEXT, date, 'no "## Unreleased" section'),
            ("## Unreleased\n\n- Entry.\n", NEXT, date, "last section"),
            (f"## Unreleased\n\n{OLD}", NEXT, date, "is empty"),
            (f"## Unreleased\n   \n\n{OLD}", NEXT, date, "is empty"),
            (CHANGELOG, "invalid", date, "invalid semver"),
            (CHANGELOG, NEXT, "2026-02-30", "invalid release date"),
        ):
            with self.subTest(error=error):
                with self.assertRaisesRegex(ValueError, error):
                    rotate_unreleased(source, version, released)

    def test_tag_decision_table(self) -> None:
        for version, subject, existing, documented, expected in (
            (NEXT, f"release: v{NEXT} (#84)", False, True, "tag"),
            (NEXT, f"release: v{NEXT}", False, True, "tag"),
            (NEXT, f"release: v{NEXT}", False, False, "fail"),
            (NEXT, f"release: v{NEXT}", True, True, "noop"),
            (NEXT, "docs: readme", False, True, "warn"),
            (NEXT, "release: v1.0.0-rc27.0", False, True, "warn"),
            (NEXT, "release: v1.0.0-rc27.0", False, False, "noop"),
            (NEXT, "chore: bump", False, False, "noop"),
            ("garbage", "release: vgarbage", False, False, "fail"),
        ):
            with self.subTest(subject=subject, documented=documented):
                decision = evaluate_tag_push(version, subject, existing, documented)
                self.assertEqual(decision.action, expected)
                self.assertEqual(decision.tag, None if version == "garbage" else f"v{version}")

    def test_line_diff(self) -> None:
        for before, after, expected in (
            ("", "", []), ("a\nb\nc", "a\nb\nc", ["  a", "  b", "  c"]),
            ("a\nb", "a\nc", ["  a", "- b", "+ c"]), ("x", "", ["- x"]), ("", "x", ["+ x"]),
            (RC, NEXT, [f"- {RC}", f"+ {NEXT}"]),
            ("one\ntwo\nthree", "three", ["- one", "- two", "  three"]),
            ("three", "one\ntwo\nthree", ["+ one", "+ two", "  three"]),
        ):
            self.assertEqual(diff_lines(before, after), expected)


class ReleaseContract(unittest.TestCase):
    def setUp(self) -> None:
        fixture = tempfile.TemporaryDirectory()
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name)
        self.package = self.root / "package.json"
        self.changelog = self.root / "CHANGELOG.md"
        self.output = self.root / "github-output"
        self.package.write_bytes(PACKAGE)
        self.changelog.write_bytes(CHANGELOG.encode("utf-8"))

    def invoke(self, *args: str) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(RELEASE / "release.py"), *args],
            cwd=self.root, capture_output=True, text=True, encoding="utf-8", timeout=15,
        )

    def git(self, *args: str) -> str:
        return subprocess.check_output(["git", *args], cwd=self.root, text=True, encoding="utf-8").strip()

    def init_git(self) -> None:
        self.git("init", "-q")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "commit", "--allow-empty", "-qm", "fixture")

    def test_prepare_dry_run_then_exact_write(self) -> None:
        args = ("prepare", "--bump", "patch", "--package-json", str(self.package), "--changelog", str(self.changelog))
        dry = self.invoke(*args, "--dry-run")
        self.assertEqual(dry.returncode, 0, dry.stderr)
        self.assertIn("dry-run", dry.stdout)
        self.assertIn('+   "version": "1.0.1"', dry.stdout)
        self.assertEqual(self.package.read_bytes(), PACKAGE)
        self.assertEqual(self.changelog.read_bytes(), CHANGELOG.encode("utf-8"))
        result = self.invoke(*args)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.package.read_bytes(), PACKAGE.replace(RC.encode(), b"1.0.1"))
        self.assertEqual(extract_section(self.changelog.read_text(encoding="utf-8"), "## Unreleased"), "")
        self.assertEqual(notes_for("1.0.1", self.changelog), "### Added\n\n- Feature one.")

    def test_prepare_refuses_conflicts_and_invalid_input(self) -> None:
        for ref in ("refs/tags/v1.0.1", "refs/heads/release/v1.0.1", "refs/remotes/origin/release/v1.0.1"):
            with self.subTest(ref=ref):
                with self.assertRaisesRegex(ValueError, "already exists"):
                    prepare_release(self.package, self.changelog, bump="patch", version=None, exists=lambda requested: requested == ref)
        for bump, version, error in (
            ("patch", RC, "already"), ("patch", RC + "+build.2", "carries build metadata"),
            ("prerelease", None, "unknown --bump"), ("patch", "not-semver", "invalid --version"),
        ):
            with self.subTest(error=error):
                with self.assertRaisesRegex(ValueError, error):
                    prepare_release(self.package, self.changelog, bump=bump, version=version, exists=lambda _: False)
        explicit = prepare_release(self.package, self.changelog, bump="patch", version=NEXT, exists=lambda _: False)
        self.assertEqual(explicit.version, NEXT)
        self.assertEqual(self.package.read_bytes(), PACKAGE)
        self.package.write_text('{"name": "x"}', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, 'expected exactly one "version" field'):
            prepare_release(self.package, self.changelog, bump="patch", version=None, exists=lambda _: False)

    def test_tag_gate_honors_both_tag_names_and_never_writes_refs(self) -> None:
        self.init_git()
        args = ("tag-gate", "--package-json", str(self.package), "--subject", f"release: v{RC} (#84)",
                "--changelog", str(self.changelog), "--github-output", str(self.output))
        rerun = self.invoke(*args)
        self.assertEqual(rerun.returncode, 0, rerun.stderr)
        self.assertEqual(self.output.read_bytes(), f"action=tag\nversion={RC}\ntag=v{RC}\n".encode())
        self.assertEqual(self.git("tag"), "")
        for existing in (RC, f"v{RC}"):
            with self.subTest(existing=existing):
                self.git("tag", existing)
                self.output.unlink()
                rerun = self.invoke(*args)
                self.assertEqual(rerun.returncode, 0, rerun.stderr)
                self.assertTrue(self.output.read_bytes().startswith(b"action=noop\n"))
                self.git("tag", "-d", existing)

    def test_tag_gate_warn_and_fail_outputs(self) -> None:
        common = ("--changelog", str(self.changelog), "--github-output", str(self.output))
        warning = self.invoke("tag-gate", "--version", RC, "--subject=--ordinary-change", *common)
        self.assertEqual(warning.returncode, 0, warning.stderr)
        self.assertIn(f"git push origin v{RC}", warning.stdout)
        self.assertTrue(self.output.read_bytes().startswith(b"action=warn\n"))
        self.output.unlink()
        denied = self.invoke("tag-gate", "--version", NEXT, "--subject", f"release: v{NEXT}", *common)
        self.assertEqual(denied.returncode, 1)
        self.assertTrue(self.output.read_bytes().startswith(b"action=fail\n"))

    def test_candidate_and_release_verify_notes_before_outputs(self) -> None:
        common = ("--version", RC, "--changelog", str(self.changelog), "--github-output", str(self.output))
        candidate = ("verify-candidate", *common)
        verification = ("verify-release", *common, "--tag", f"v{RC}")
        for args in (candidate, (*candidate, "--dry-run", "--tag", f"v{RC}"),
                     ("verify-release", *common, "--tag", "v0.0.0")):
            result = self.invoke(*args)
            self.assertEqual(result.returncode, 1)
            self.assertFalse(self.output.exists())
        valid = self.invoke(*candidate, "--dry-run")
        self.assertEqual(valid.returncode, 0, valid.stderr)
        self.assertEqual(self.output.read_bytes(), f"version={RC}\ndist-tag=next\n".encode())
        self.output.unlink()
        valid = self.invoke(*verification)
        self.assertEqual(valid.returncode, 0, valid.stderr)
        self.assertEqual(self.output.read_bytes(), f"version={RC}\ntag=v{RC}\ndist-tag=next\n".encode())
        self.output.unlink()
        for content in (f"{OLD}\n", f"{OLD}\n\n \t\n", f"{OLD}\n## [0.9.0] - 2026-01-01\n- Older.\n", "## Unreleased\n- No."):
            self.changelog.write_bytes(content.encode())
            for args in ((*candidate, "--dry-run"), verification):
                result = self.invoke(*args)
                self.assertEqual(result.returncode, 1)
                self.assertFalse(self.output.exists())

    def test_notes_extract_requested_older_version_and_write_utf8(self) -> None:
        self.changelog.write_bytes((f"## [{NEXT}] - 2026-09-16\r\n\r\n- New.\r\n{OLD}\r\n\r\n- Old.\r\n").encode())
        path = self.root / "nested" / "notes.md"
        result = self.invoke("notes", "--version", RC, "--changelog", str(self.changelog), "--output", str(path))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(path.read_bytes(), b"- Old.\n")

    def test_registry_response_codes_and_integrity_shape(self) -> None:
        integrity = "sha512-" + "a" * 86 + "=="
        for code, stdout, expected, error in (
            (0, json.dumps(integrity), integrity, None),
            (1, '{"error":{"code":"E404"}}', None, None),
            (2, '{"error":{"code":"E404"}}', None, "registry probe failed"),
            (1, '{"error":{"code":"E401"}}', None, "registry probe failed"),
            (1, '{"error":{"code":"E503"}}', None, "registry probe failed"),
            (1, "invalid", None, "registry probe failed"),
            (0, '""', None, "unsupported integrity"),
            (0, "null", None, "unsupported integrity"),
            (0, '"sha1-old"', None, "unsupported integrity"),
            (0, "{}", None, "unsupported integrity"),
            (0, "[]", None, "unsupported integrity"),
        ):
            with self.subTest(code=code, stdout=stdout), patch("release.release.shutil.which", return_value="fixture-npm"), patch(
                "release.release.subprocess.run", return_value=subprocess.CompletedProcess([], code, stdout.encode(), b""),
            ) as run:
                if error is None:
                    self.assertEqual(registry_integrity(f"fixture@{RC}"), expected)
                else:
                    with self.assertRaisesRegex(ValueError, error):
                        registry_integrity(f"fixture@{RC}")
                self.assertEqual(run.call_args.args[0], [
                    "fixture-npm", "view", f"fixture@{RC}", "dist.integrity", "--json", "--registry=https://registry.npmjs.org",
                ])

    def test_publication_skips_only_identical_artifact(self) -> None:
        artifact = self.root / "fixture.tgz"
        artifact.write_bytes(b"original")
        integrity = "sha512-" + base64.b64encode(hashlib.sha512(artifact.read_bytes()).digest()).decode()
        for version, dist in ((RC, "next"), ("1.0.1", "latest")):
            decision = publish_decision("fixture", version, artifact, probe=lambda _: integrity)
            self.assertFalse(decision.publish)
            self.assertEqual(decision.dist_tag, dist)
            self.assertTrue(publish_decision("fixture", version, artifact, probe=lambda _: None).publish)
        artifact.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "integrity does not match"):
            publish_decision("fixture", RC, artifact, probe=lambda _: integrity)
        for name, version, error in (("", RC, "missing package name"), ("fixture & bad", RC, "invalid package name"),
                                     ("fixture", "invalid", "invalid semver")):
            with self.assertRaisesRegex(ValueError, error):
                publish_decision(name, version, artifact, probe=lambda _: self.fail("invalid request reached npm"))

    def test_verify_remote_tag_against_local_git_remote(self) -> None:
        self.init_git()
        remote = self.root / "remote.git"
        self.git("init", "--bare", str(remote))
        self.git("remote", "add", "origin", str(remote))
        sha = self.git("rev-parse", "HEAD")
        self.git("tag", f"v{RC}")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "tag", "-a",
                 f"v{NEXT}", "-m", "fixture")
        self.git("push", "-q", "origin", "--tags")
        for tag in (f"v{RC}", f"v{NEXT}"):
            ok = self.invoke("verify-remote-tag", "--tag", tag, "--sha", sha)
            self.assertEqual(ok.returncode, 0, ok.stderr)
            moved = self.invoke("verify-remote-tag", "--tag", tag, "--sha", "0" * 40)
            self.assertEqual(moved.returncode, 1)
        self.git("push", "-q", "origin", "--delete", f"v{NEXT}")
        self.assertEqual(self.invoke("verify-remote-tag", "--tag", f"v{NEXT}", "--sha", sha).returncode, 1)


if __name__ == "__main__":
    unittest.main()
