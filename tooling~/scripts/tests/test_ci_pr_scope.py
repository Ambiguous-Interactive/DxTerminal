"""Exercise the PR scope verdict and its Actions output."""

from __future__ import annotations

import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
WORKFLOW = SCRIPTS.parents[1] / ".github" / "workflows" / "ci-pr-scope.yml"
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

    def test_entry_appends_the_expected_actions_output(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            fixture = Path(temp) / "compare.json"
            output = Path(temp) / "actions-output"
            for data, expected in (
                (b'{"files":[{"filename":"Runtime/Foo.cs"}]}', "true"),
                (b'{"files":[{"filename":"outside.txt"}]}', "false"),
                (b'{', "true"),
                (b'\xff', "true"),
                (None, "true"),
            ):
                with self.subTest(data=data):
                    if data is not None:
                        fixture.write_bytes(data)
                    output.write_text("other=value\n", encoding="utf-8")
                    with patch.dict(os.environ, {
                        "COMPARE_FILE": str(fixture) if data is not None else "",
                        "SCOPE_GLOBS": "Runtime/**",
                        "GITHUB_OUTPUT": str(output),
                    }):
                        ci_pr_scope.main()
                    self.assertEqual(output.read_text(encoding="utf-8"), f"other=value\nmatches={expected}\n")

    def test_missing_comparison_file_runs_the_workflow(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            comparison = ci_pr_scope.read_comparison(str(Path(temp) / "missing.json"))
            self.assertTrue(ci_pr_scope.scope_matches(comparison, "Runtime/**"))

    def test_workflow_fetches_before_checkout_and_gates_partial_files(self) -> None:
        workflow = WORKFLOW.read_text(encoding="utf-8")
        fetch, evaluate = workflow.split("      - name: Checkout scope script", 1)
        self.assertIn("GH_TOKEN:", fetch)
        self.assertIn("continue-on-error: true", fetch)
        self.assertIn("compare/$PR_BASE...$PR_HEAD?per_page=1", fetch)
        self.assertNotIn("GH_TOKEN:", evaluate)
        self.assertIn("steps.compare.outcome == 'success'", evaluate)
        self.assertIn("persist-credentials: false", evaluate)
        self.assertIn("ref: ${{ github.event.pull_request.base.sha }}", evaluate)
        self.assertIn("hashFiles('tooling~/scripts/ci_pr_scope.py') != ''", evaluate)
        self.assertIn("steps.paths.outputs.matches || 'true'", fetch)
