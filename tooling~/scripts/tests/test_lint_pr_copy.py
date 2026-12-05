"""Contract tests for the PR copy rules and their command-line entry point."""

from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from lint_pr_copy import DISCLOSURE_LINE, SUMMARY_END, SUMMARY_START, lint_pull_request_copy

TITLE = "Add feature X"
WHY = "**Why:**\nReason."
WHAT = "**What:**\n- One.\n- Two.\n- Three."
EVIDENCE = "**How we know:**\nEvidence."
MINIMUM_BODY = f"{DISCLOSURE_LINE}\n\n{WHY}\n\n{WHAT}"
VALID_BODY = f"{MINIMUM_BODY}\n\n{EVIDENCE}"


class CopyRulesTests(unittest.TestCase):
    def test_valid_bodies(self) -> None:
        cases = (
            VALID_BODY,
            MINIMUM_BODY,
            VALID_BODY.replace("Reason.", "Reason.\nCloses #10"),
            VALID_BODY.replace("\n", "\r\n"),
            VALID_BODY.replace("\n- ", "\n\n- "),
            VALID_BODY.replace("**Why:**", "\ufeff**Why:**\u00a0"),
            f"{VALID_BODY}\n\n{SUMMARY_START}\n> Appended by the bot.",
            f"{MINIMUM_BODY}\n{SUMMARY_START}\n**Notes:**\n{SUMMARY_END}\n{EVIDENCE}",
        )
        for body in cases:
            with self.subTest(body=body):
                self.assertEqual(lint_pull_request_copy(TITLE, body), [])

    def test_each_violation(self) -> None:
        cases = (
            ("  ", VALID_BODY, "title is empty"),
            ("x" * 73, VALID_BODY, "title is 73 chars (max 72)"),
            ("x" * 71 + "🐈", VALID_BODY, "title is 73 chars (max 72)"),
            (TITLE, VALID_BODY.removeprefix(DISCLOSURE_LINE), "line 1 must be"),
            (TITLE, "\n" + VALID_BODY, "line 1 must be"),
            (TITLE, VALID_BODY + "\nextra" * 9, "body is 17 content lines (max 16)"),
            (TITLE, VALID_BODY.replace(WHY, f"Preamble\n{WHY}"), "no content between"),
            (TITLE, VALID_BODY.replace(WHY, ""), 'missing "**Why:**"'),
            (TITLE, VALID_BODY.replace(WHAT, ""), 'missing "**What:**"'),
            (TITLE, VALID_BODY.replace(WHY, "**Why:**"), '"**Why:**" is empty'),
            (TITLE, VALID_BODY.replace(WHY, f"{WHY}\nTwo.\nThree."), '"**Why:**" has 3 lines'),
            (TITLE, VALID_BODY.replace("\n- Three.", ""), '"**What:**" has 2 bullets'),
            (TITLE, VALID_BODY.replace(WHAT, WHAT + "\n- Extra." * 4), '"**What:**" has 7 bullets'),
            (TITLE, VALID_BODY.replace("- Three.", "  - Three."), 'entries must all be one-line bullets'),
            (TITLE, VALID_BODY.replace(EVIDENCE, "**How we know:**"), '"**How we know:**" is empty'),
            (TITLE, VALID_BODY + "\nMore." * 3, '"**How we know:**" has 4 lines'),
            (TITLE, VALID_BODY + "\n**Notes:**\nExtra.", 'unknown section "**Notes:**"'),
            (TITLE, VALID_BODY + "\n" + WHY, 'duplicate "**Why:**" section'),
        )
        for title, body, expected in cases:
            with self.subTest(expected=expected):
                self.assertTrue(any(expected in violation for violation in lint_pull_request_copy(title, body)))

    def test_empty_body_requires_disclosure_and_sections(self) -> None:
        violations = lint_pull_request_copy(TITLE, "")
        self.assertEqual(len(violations), 3)
        self.assertIn(f'line 1 must be "{DISCLOSURE_LINE}"', violations)
        self.assertIn('missing "**Why:**" section (1-2 sentences)', violations)
        self.assertIn('missing "**What:**" section (3-6 one-line bullets)', violations)

    def test_release_body_is_exempt(self) -> None:
        self.assertEqual(lint_pull_request_copy("release: v1.0.0-rc26.0", "Changelog excerpt"), [])
        violations = lint_pull_request_copy("release: v" + "x" * 70, "")
        self.assertEqual(len(violations), 1)
        self.assertIn("title is 80 chars", violations[0])


class CliTests(unittest.TestCase):
    def run_lint(
        self, *args: str, body: bytes | None = None, title: str | None = TITLE
    ) -> subprocess.CompletedProcess[bytes]:
        title_args = ["--title", title] if title is not None else []
        return subprocess.run(
            [sys.executable, str(SCRIPTS / "lint_pr_copy.py"), *title_args, *args],
            input=body,
            capture_output=True,
            check=False,
            env={**os.environ, "PYTHONIOENCODING": "ascii"},
        )

    def test_reads_copy_from_one_github_response(self) -> None:
        cases = (
            (TITLE, VALID_BODY.replace("Reason.", "Révision.").replace("\n", "\r\n"), 0, b"ok:"),
            (TITLE, None, 1, b"line 1 must be"),
            ("release: v1.0.0", "", 0, b"ok:"),
            ("x" * 71 + "🐈", VALID_BODY, 1, b"title is 73 chars"),
        )
        with tempfile.TemporaryDirectory() as temp:
            snapshot = Path(temp) / "PR copy.json"
            for title, body, status, message in cases:
                with self.subTest(title=title, body=body):
                    snapshot.write_text(
                        json.dumps({"title": title, "body": body}, ensure_ascii=False),
                        encoding="utf-8",
                    )
                    result = self.run_lint("--pr-json", str(snapshot), title=None)
                    self.assertEqual(result.returncode, status, result.stderr)
                    self.assertIn(message, result.stdout if status == 0 else result.stderr)

    def test_rejects_invalid_github_responses(self) -> None:
        cases = (
            "{",
            "[]",
            '{"title":"release: v1.0.0"}',
            '{"title":null,"body":""}',
            '{"title":"release: v1.0.0","body":12}',
        )
        with tempfile.TemporaryDirectory() as temp:
            snapshot = Path(temp) / "pr.json"
            for response in cases:
                with self.subTest(response=response):
                    snapshot.write_text(response, encoding="utf-8")
                    result = self.run_lint("--pr-json", str(snapshot), title=None)
                    self.assertEqual(result.returncode, 1)
                    self.assertIn(b"invalid PR JSON", result.stderr)

    def test_reads_body_argument_file_and_stdin(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            body_file = Path(temp) / "body.md"
            body_file.write_bytes(VALID_BODY.replace("\n", "\r\n").encode("utf-8"))
            results = (
                self.run_lint("--body", VALID_BODY),
                self.run_lint("--body-file", str(body_file)),
                self.run_lint("--body-file", "-", body=VALID_BODY.encode("utf-8")),
            )
        for result in results:
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn(b"[pr-copy] ok:", result.stdout)
            self.assertEqual(result.stderr, b"")

    def test_prints_violations_to_stderr(self) -> None:
        result = self.run_lint("--body-file", "-", body="**Révision:**\nWall of text.".encode("utf-8"))
        self.assertEqual(result.returncode, 1)
        self.assertEqual(result.stdout, b"")
        self.assertIn(b"4 violation(s)", result.stderr)
        self.assertIn(b"line 1 must be", result.stderr)
        self.assertIn("Révision".encode("utf-8"), result.stderr)
        self.assertIn(b"simple-writing", result.stderr)

    def test_reports_invalid_invocations(self) -> None:
        for args, expected in (
            ((), b"missing body"),
            (("--body",), b"missing value for --body"),
            (("--bogus",), b"unknown argument: --bogus"),
        ):
            with self.subTest(args=args):
                result = self.run_lint(*args)
                self.assertEqual(result.returncode, 1)
                self.assertIn(expected, result.stderr)
                self.assertIn(b"usage:", result.stderr)


if __name__ == "__main__":
    unittest.main()
