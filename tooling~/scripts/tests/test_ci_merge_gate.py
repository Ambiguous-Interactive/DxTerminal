"""Contract tests for CI workflow registration and verdict publication."""

from __future__ import annotations

import http.client
import os
import json
import re
import subprocess
import sys
import tempfile
import textwrap
import unittest
import urllib.error
from email.message import Message
from pathlib import Path
from typing import Any
from unittest.mock import Mock, patch

SCRIPTS = Path(__file__).resolve().parents[1]
WORKFLOWS = SCRIPTS.parents[1] / ".github" / "workflows"
sys.path.insert(0, str(SCRIPTS))

import ci_merge_gate  # noqa: E402


def workflow(
    name: str, status: str = "completed", conclusion: str | None = "success", number: int = 1
) -> dict[str, Any]:
    return {
        "path": f".github/workflows/{name}",
        "run_number": number,
        "status": status,
        "conclusion": conclusion,
    }


def green() -> list[dict[str, Any]]:
    return [workflow(name) for name in sorted(ci_merge_gate.REQUIRED_WORKFLOWS)]


class WorkflowVerdictTests(unittest.TestCase):
    def test_gate_uses_workflow_run_and_manual_dispatch(self) -> None:
        gate = (WORKFLOWS / "ci-merge-gate.yml").read_text(encoding="utf-8")
        triggers = gate.split("\non:\n", 1)[1].split("\npermissions:", 1)[0]
        self.assertCountEqual(
            re.findall(r"(?m)^  ([a-z_]+):", triggers),
            ["workflow_run", "workflow_dispatch"],
        )

    def test_every_pull_request_workflow_registers_and_triggers_reevaluation(self) -> None:
        registered: dict[str, str] = {}
        for path in WORKFLOWS.glob("*.yml"):
            source = path.read_text(encoding="utf-8")
            trigger = re.search(r"(?m)^  pull_request:[^\n]*\n((?:    [^\n]+\n)*)", source)
            if trigger:
                self.assertNotRegex(trigger[1], r"(?m)^    (?:paths|branches)(?:-ignore)?:")
                registered[path.name] = source.splitlines()[0].removeprefix("name: ")
        self.assertEqual(registered.keys(), ci_merge_gate.REQUIRED_WORKFLOWS)

        gate = (WORKFLOWS / "ci-merge-gate.yml").read_text(encoding="utf-8")
        watched = set(gate.split("    workflows:\n", 1)[1].split("    types:", 1)[0].splitlines())
        self.assertEqual(watched, {f"      - {name}" for name in registered.values()})

    def test_green_snapshot_waits_for_every_missing_workflow(self) -> None:
        self.assertEqual(ci_merge_gate.evaluate(green()), ([], []))
        for name in ci_merge_gate.REQUIRED_WORKFLOWS:
            runs = [run for run in green() if run["path"] != f".github/workflows/{name}"]
            with self.subTest(name=name):
                self.assertEqual(ci_merge_gate.evaluate(runs), ([], [name]))

    def test_workflow_conclusions_are_explicitly_whitelisted(self) -> None:
        for conclusion in (
            "success", "neutral", "skipped", "failure", "timed_out", "cancelled",
            "startup_failure", "stale", "action_required", None,
        ):
            with self.subTest(conclusion=conclusion):
                name = "example.yml"
                runs = [*green(), workflow(name, conclusion=conclusion)]
                expected = (
                    ([], []) if conclusion in {"success", "neutral", "skipped"}
                    else (([], [name]) if conclusion is None else ([name], []))
                )
                self.assertEqual(ci_merge_gate.evaluate(runs), expected)

    def test_only_the_latest_run_decides_the_workflow(self) -> None:
        name = "pr-copy-lint.yml"
        superseded = workflow(name, conclusion="cancelled", number=2)
        queued = workflow(name, status="queued", conclusion=None, number=3)
        settled = workflow(name, number=3)
        self.assertEqual(ci_merge_gate.evaluate([queued, *green(), superseded]), ([], [name]))
        self.assertEqual(ci_merge_gate.evaluate([settled, superseded, *green()]), ([], []))
        self.assertEqual(ci_merge_gate.evaluate([superseded, *green()]), ([name], []))

    def test_workflow_api_paths_can_include_the_ref_suffix(self) -> None:
        runs = green()
        for run in runs:
            run["path"] += "@refs/pull/12/merge"
        self.assertEqual(ci_merge_gate.evaluate(runs), ([], []))

    def test_a_red_workflow_named_after_the_gate_still_fails(self) -> None:
        runs = [*green(), workflow("merge-gate.yml", conclusion="failure")]
        self.assertEqual(ci_merge_gate.evaluate(runs), (["merge-gate.yml"], []))


class PollTests(unittest.TestCase):
    def test_late_workflow_registration_is_a_barrier(self) -> None:
        name = "generator-tests.yml"
        early = [run for run in green() if not run["path"].endswith(name)]
        pending = [*early, workflow(name, status="in_progress", conclusion=None)]
        for conclusion, expected in [("success", 0), ("failure", 1)]:
            with self.subTest(conclusion=conclusion):
                pages = iter([early, early, pending, [*early, workflow(name, conclusion=conclusion)]])
                pauses = []
                code = ci_merge_gate.run_gate(
                    lambda: next(pages), pauses.append, interval_seconds=1, timeout_seconds=10,
                    log=lambda _message: None,
                )
                self.assertEqual(code, expected)
                self.assertEqual(pauses, [1, 1, 1])

    def test_missing_workflow_at_deadline_fails_with_its_name(self) -> None:
        snapshot = green()
        missing = snapshot.pop()["path"].split("/")[-1]
        log = []
        code = ci_merge_gate.run_gate(
            lambda: snapshot, self.fail, interval_seconds=1, timeout_seconds=0, log=log.append,
        )
        self.assertEqual(code, 1)
        self.assertIn(f"waiting for {missing}", log[-1])

    def test_a_transient_api_outage_retries(self) -> None:
        with patch.object(ci_merge_gate, "evaluate", side_effect=[
            ci_merge_gate.ApiUnavailable("interrupted"), ([], []),
        ]) as evaluate:
            code = ci_merge_gate.run_gate(green, lambda _seconds: None, interval_seconds=0, timeout_seconds=1)
        self.assertEqual(code, 0)
        self.assertEqual(evaluate.call_count, 2)


class PublishTests(unittest.TestCase):
    def test_verdict_uses_the_commit_status_endpoint(self) -> None:
        with patch("urllib.request.urlopen") as urlopen:
            ci_merge_gate.publish_status("o/r", "head", "t", "pending", "Evaluating")
        request = urlopen.call_args.args[0]
        self.assertEqual(request.full_url, "https://api.github.com/repos/o/r/statuses/head")
        self.assertEqual(request.get_method(), "POST")
        self.assertEqual(
            json.loads(request.data),
            {"context": "merge-gate", "state": "pending", "description": "Evaluating"},
        )

    def test_failed_pending_post_still_attempts_to_publish_failure(self) -> None:
        publisher = Mock(
            side_effect=[ci_merge_gate.ApiUnavailable("pending failed"), None],
        )
        with self.assertRaises(ci_merge_gate.ApiUnavailable):
            ci_merge_gate.main(
                ["--repo", "o/r", "--sha", "head", "--report"],
                token="t", fetch=lambda *_args: self.fail("gate must stay blocked"), publish=publisher,
            )
        self.assertEqual([call.args[3] for call in publisher.call_args_list], ["pending", "failure"])

    def test_report_replaces_old_verdict_even_on_an_api_outage(self) -> None:
        scenarios = (
            (green(), "success"),
            ([*green(), workflow("extra.yml", conclusion="failure")], "failure"),
            (ci_merge_gate.ApiUnavailable("503 throughout the evaluation"), "failure"),
        )
        for snapshot, expected in scenarios:
            with self.subTest(expected=expected):
                writes = []

                def fetch(_repo: str, _sha: str, _token: str) -> list[dict[str, Any]]:
                    if isinstance(snapshot, Exception):
                        raise snapshot
                    return snapshot

                code = ci_merge_gate.main(
                    ["--repo", "o/r", "--sha", "head", "--report", "--timeout-minutes", "0"],
                    token="t", fetch=fetch, publish=lambda *args: writes.append(args[1:4:2]),
                )
                self.assertEqual(code, int(expected == "failure"))
                self.assertEqual(writes, [("head", "pending"), ("head", expected)])



class ScopeTests(unittest.TestCase):
    def test_pr_scope_matches_a_complete_diff_including_rename_sources(self) -> None:
        source = (WORKFLOWS / "ci-pr-scope.yml").read_text(encoding="utf-8")
        script = textwrap.dedent(source.split("<<'PY'\n", 1)[1].rsplit("\n          PY", 1)[0])
        for files, expected in [
            ([{"filename": "Runtime/Foo.cs"}], False),
            ([{"filename": "README.md"}], True),
            ([{"filename": ".github/workflows/ci-merge-gate.yml"}], True),
            ([{"filename": "README.txt", "previous_filename": ".llm/deep/README.md"}], True),
            (None, True),
            ([{"filename": "outside"}] * 300, True),
        ]:
            with self.subTest(expected=expected, count=len(files or [])), tempfile.TemporaryDirectory() as temp:
                payload = Path(temp) / "compare.json"
                output = Path(temp) / "output"
                payload.write_text(json.dumps({"files": files}), encoding="utf-8")
                subprocess.run(
                    [sys.executable, "-c", script, str(payload)],
                    env={**os.environ, "SCOPE_GLOBS": "**/*.md\n.github/workflows/**", "GITHUB_OUTPUT": str(output)},
                    check=True,
                )
                self.assertEqual(output.read_text(encoding="utf-8"), f"matches={str(expected).lower()}\n")


class ApiTests(unittest.TestCase):
    def test_pagination_preserves_the_latest_run_across_pages(self) -> None:
        newer = workflow("pr-copy-lint.yml", number=2)
        older = workflow("pr-copy-lint.yml", conclusion="cancelled")
        with patch.object(ci_merge_gate, "fetch_one_page", side_effect=[
            ({"workflow_runs": [newer]}, "https://api.github.com/next"),
            ({"workflow_runs": [older]}, None),
        ]) as pages:
            self.assertEqual(ci_merge_gate.fetch_workflows("o/r", "head", "t"), [newer, older])
        self.assertIn("event=pull_request&head_sha=head", pages.call_args_list[0].args[0])

    def test_next_link_is_extracted_from_multiple_relations(self) -> None:
        links = '<https://api.github.com/a>; rel="prev", <https://api.github.com/b>; rel="next"; type="json"'
        self.assertEqual(ci_merge_gate.next_page_url(links), "https://api.github.com/b")
        self.assertIsNone(ci_merge_gate.next_page_url('<https://api.github.com/a>; rel="last"'))

    def test_transient_response_read_errors_retry_within_the_batch(self) -> None:
        for error in (http.client.IncompleteRead(b"truncated"), TimeoutError("read timed out")):
            with self.subTest(error=error), patch("urllib.request.urlopen") as urlopen:
                urlopen.return_value.__enter__.return_value.read.side_effect = error
                with self.assertRaises(ci_merge_gate.ApiUnavailable):
                    ci_merge_gate.fetch_one_page("https://api.github.com/test", "t", lambda _seconds: None)
                self.assertEqual(urlopen.call_count, 5)

    def test_connection_reset_is_followed_by_a_successful_read(self) -> None:
        with patch("urllib.request.urlopen") as urlopen:
            response = urlopen.return_value.__enter__.return_value
            response.read.side_effect = [ConnectionResetError("peer reset"), b'{"workflow_runs": []}']
            response.headers = {}
            payload, _ = ci_merge_gate.fetch_one_page("https://api.github.com/test", "t", lambda _delay: None)
        self.assertEqual(payload, {"workflow_runs": []})
        self.assertEqual(urlopen.call_count, 2)

    def test_permanent_errors_fail_immediately(self) -> None:
        url = "https://api.github.com/test"
        error = urllib.error.HTTPError(url, 404, "not found", Message(), None)
        with patch("urllib.request.urlopen", side_effect=error) as urlopen:
            with self.assertRaises(urllib.error.HTTPError):
                ci_merge_gate.fetch_one_page(url, "t", lambda _seconds: None)
        self.assertEqual(urlopen.call_count, 1)


if __name__ == "__main__":
    unittest.main()
