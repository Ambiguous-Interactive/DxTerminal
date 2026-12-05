"""Exercise the PR scope verdict and its Actions output."""

from __future__ import annotations

import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

import ci_pr_scope  # noqa: E402


class ScopeTests(unittest.TestCase):
    def test_complete_comparison_uses_both_names_and_path_globs(self) -> None:
        globs = "**/*.md\n.github/workflows/**\nRuntime/*.cs\nStyles/Theme[1].uss"
        cases = (
            ([], False),
            ([{"filename": "outside.txt"}], False),
            ([{"filename": "README.md"}, {"filename": "outside.txt"}], True),
            ([{"filename": ".github/workflows/build.yml"}], True),
            ([{"filename": "README.txt", "previous_filename": ".llm/deep/README.md", "status": "renamed"}], True),
            ([{"filename": "Runtime/nested/Foo.cs"}], False),
            ([{"filename": "Runtime/Foo.cs"}], True),
            ([{"filename": "Styles/Theme[1].uss"}], True),
            ([{"filename": "Styles/Theme1.uss"}], False),
            ([{"filename": "outside.txt"}] * 299, False),
        )
        for files, expected in cases:
            with self.subTest(files=len(files), first=files[:1]):
                self.assertEqual(ci_pr_scope.scope_matches({"files": files}, globs), expected)

    def test_incomplete_comparison_runs_workflow(self) -> None:
        cases = (
            None,
            [],
            {},
            {"files": None},
            {"files": {}},
            {"files": [None]},
            {"files": [{}]},
            {"files": [{"filename": ""}]},
            {"files": [{"filename": "outside", "previous_filename": 123}]},
            {"files": [{"filename": "outside", "status": "renamed"}]},
            {"files": [{"filename": "outside"}] * 300},
        )
        for index, comparison in enumerate(cases):
            with self.subTest(case=index):
                self.assertTrue(ci_pr_scope.scope_matches(comparison, "Runtime/**"))

    def test_entry_reads_full_range_and_appends_actions_output(self) -> None:
        with tempfile.TemporaryDirectory() as temp, patch("ci_pr_scope.subprocess.run") as run:
            output = Path(temp) / "actions-output"
            output.write_text("other=value\n", encoding="utf-8")
            run.return_value.stdout = b'{"files":[{"filename":"Runtime/Foo.cs"}]}'
            with patch.dict(os.environ, {
                "GITHUB_REPOSITORY": "owner/repo",
                "PR_BASE": "event-base",
                "PR_HEAD": "event-head",
                "SCOPE_GLOBS": "Runtime/**",
                "GITHUB_OUTPUT": str(output),
            }):
                ci_pr_scope.main()

            run.assert_called_once_with(
                ["gh", "api", "repos/owner/repo/compare/event-base...event-head?per_page=1"],
                check=True, stdout=subprocess.PIPE, timeout=30,
            )
            self.assertEqual(output.read_text(encoding="utf-8"), "other=value\nmatches=true\n")

    def test_invalid_api_response_or_failed_request_runs_workflow(self) -> None:
        for failure in (None, subprocess.CalledProcessError(1, "gh"), subprocess.TimeoutExpired("gh", 30), OSError()):
            with self.subTest(failure=failure), patch("ci_pr_scope.subprocess.run", side_effect=failure) as run:
                run.return_value.stdout = b"{"
                self.assertIsNone(ci_pr_scope.read_comparison("owner/repo", "base", "head"))

    def test_missing_commit_does_not_send_a_comparison(self) -> None:
        with patch("ci_pr_scope.subprocess.run") as run:
            self.assertIsNone(ci_pr_scope.read_comparison("owner/repo", "", "head"))
            run.assert_not_called()
