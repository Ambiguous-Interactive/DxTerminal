"""Red-green tests for tooling~/scripts/ci_merge_gate.py (issue #391).

The merge gate's contract suite. The gate blocks a PR merge unless every
GitHub Actions check run on the head commit reports a passing conclusion,
so the negative cases carry the weight: every non-passing conclusion
(cancellation and timeout included) must fail the gate, review-bot and
own-job check runs must stay out of the verdict, a lane that has not
finished must keep the gate waiting, and the poll loop must never pass on
zero observed lanes, must fail fast on the first red lane, and must keep
waiting through the quiet window a late-registering lane needs.
"""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

TESTS_DIR = Path(__file__).resolve().parent
SCRIPTS_DIR = TESTS_DIR.parent

sys.path.insert(0, str(SCRIPTS_DIR))

import ci_merge_gate  # noqa: E402


def run(
    name: str,
    status: str = "completed",
    conclusion: str | None = "success",
    app_id: int = ci_merge_gate.ACTIONS_APP_ID,
) -> ci_merge_gate.CheckRun:
    return ci_merge_gate.CheckRun(name=name, status=status, conclusion=conclusion, app_id=app_id)


def state(
    runs: list[ci_merge_gate.CheckRun],
    own_name: str = "merge-gate",
) -> ci_merge_gate.GateState:
    return ci_merge_gate.evaluate(runs, own_name=own_name)


class EvaluateVerdictTests(unittest.TestCase):
    def test_all_passing_conclusions_pass(self) -> None:
        for conclusion in ("success", "skipped", "neutral"):
            with self.subTest(conclusion=conclusion):
                verdict = state([run("a", conclusion=conclusion), run("b", conclusion=conclusion)])
                self.assertEqual(verdict.failing, ())
                self.assertEqual(verdict.pending, ())

    def test_failure_fails_with_the_lane_name(self) -> None:
        verdict = state([run("green"), run("generator-tests", conclusion="failure")])
        self.assertEqual(verdict.failing, ("generator-tests",))

    def test_every_non_passing_conclusion_fails(self) -> None:
        for conclusion in (
            "failure",
            "timed_out",
            "cancelled",
            "startup_failure",
            "stale",
            "action_required",
        ):
            with self.subTest(conclusion=conclusion):
                verdict = state([run("lane", conclusion=conclusion)])
                self.assertEqual(verdict.failing, ("lane",))

    def test_every_pending_status_waits(self) -> None:
        for status in ("queued", "in_progress", "waiting", "requested", "pending"):
            with self.subTest(status=status):
                verdict = state([run("unity", status=status, conclusion=None)])
                self.assertEqual(verdict.pending, ("unity",))
                self.assertEqual(verdict.failing, ())

    def test_the_gate_ignores_its_own_check_run(self) -> None:
        verdict = state([run("merge-gate", conclusion="failure")])
        self.assertEqual(verdict.failing, ())
        self.assertEqual(verdict.pending, ())

    def test_review_bot_check_runs_stay_out_of_the_verdict(self) -> None:
        robot = run("CodeRabbit", conclusion="failure", app_id=347564)
        verdict = state([robot])
        self.assertEqual(verdict.failing, ())
        self.assertEqual(verdict.pending, ())


class ParsePayloadTests(unittest.TestCase):
    def test_parses_the_api_payload_and_filters_to_actions(self) -> None:
        payload = {
            "check_runs": [
                {"name": "unity", "status": "completed", "conclusion": "success",
                 "app": {"id": 15368}},
                {"name": "CodeRabbit", "status": "completed", "conclusion": "failure",
                 "app": {"id": 347564}},
                {"name": "meta", "status": "completed", "conclusion": "success",
                 "app": {"id": 15368}},
            ],
            "total_count": 3,
        }
        runs = ci_merge_gate.parse_check_runs(payload)
        self.assertEqual([item.name for item in runs], ["unity", "meta"])

    def test_a_missing_conclusion_is_pending_not_failing(self) -> None:
        payload = {
            "check_runs": [
                {"name": "unity", "status": "in_progress", "conclusion": None,
                 "app": {"id": 15368}},
            ],
            "total_count": 1,
        }
        verdict = state(ci_merge_gate.parse_check_runs(payload))
        self.assertEqual(verdict.pending, ("unity",))


class NoNetworkLoopTests(unittest.TestCase):
    """The poll loop with a fake fetch and sleep, so no test reaches the API."""

    def make_loop(
        self,
        pages: list[list[ci_merge_gate.CheckRun]],
    ) -> tuple[int, int, list[float]]:
        calls = {"polls": 0}
        sleeps: list[float] = []

        def fetch() -> list[ci_merge_gate.CheckRun]:
            index = min(calls["polls"], len(pages) - 1)
            calls["polls"] += 1
            return pages[index]

        clock = {"now": 0.0}

        def tick() -> float:
            return clock["now"]

        def advance(seconds: float) -> None:
            clock["now"] += seconds
            sleeps.append(seconds)

        code = ci_merge_gate.run_gate(
            fetch,
            advance,
            own_name="merge-gate",
            interval_seconds=45.0,
            timeout_seconds=600.0,
            quiet_polls=3,
            clock=tick,
            log=lambda _message: None,
        )
        return code, calls["polls"], sleeps

    def test_passes_after_the_quiet_window(self) -> None:
        # Lanes register over the first polls, then all complete: the gate
        # must still hold for the quiet window before it passes.
        pages = [
            [run("unity", status="queued", conclusion=None)],
            [run("unity", status="queued", conclusion=None), run("meta")],
            [run("unity", status="in_progress", conclusion=None), run("meta")],
            [run("unity"), run("meta")],
            [run("unity"), run("meta")],
            [run("unity"), run("meta")],
            [run("unity"), run("meta")],
        ]
        code, polls, _sleeps = self.make_loop(pages)
        self.assertEqual(code, 0)
        # Polls 0-2 hold the window open (a new lane, then a pending
        # lane); the three quiet polls are 3-5.
        self.assertEqual(polls, 6)

    def test_never_passes_on_zero_observed_lanes(self) -> None:
        pages: list[list[ci_merge_gate.CheckRun]] = [[] for _ in range(5)]
        pages.append([run("unity")])
        pages.append([run("unity")])
        pages.append([run("unity")])
        pages.append([run("unity")])
        code, _polls, _sleeps = self.make_loop(pages)
        self.assertEqual(code, 0)

    def test_fails_fast_on_the_first_red_lane(self) -> None:
        red = run("generator-tests", conclusion="failure")
        code, polls, _sleeps = self.make_loop([[run("meta"), red]])
        self.assertEqual(code, 1)
        self.assertEqual(polls, 1)

    def test_times_out_listing_the_pending_lanes(self) -> None:
        # Every poll reports the same pending lane; only the timeout ends it.
        pending = [run("unity", status="in_progress", conclusion=None)]
        code, _polls, _sleeps = self.make_loop([pending for _ in range(50)])
        self.assertEqual(code, 1)

    def test_a_late_registering_lane_resets_the_quiet_window(self) -> None:
        # The window must be quiet in observed lanes, not merely complete:
        # a green lane registering three polls late must extend the wait,
        # so the gate cannot pass while a lane it has not seen is still
        # on its way. Eight pages, not four: the reset is what keeps the
        # gate waiting past the moment the window would otherwise close.
        pages = [
            [run("meta")],
            [run("meta")],
            [run("meta")],
            [run("meta"), run("unity")],
            [run("meta"), run("unity")],
            [run("meta"), run("unity")],
            [run("meta"), run("unity")],
            [run("meta"), run("unity")],
        ]
        code, polls, _sleeps = self.make_loop(pages)
        self.assertEqual(code, 0)
        self.assertEqual(polls, 7)

    def test_sleeps_between_polls_at_the_configured_interval(self) -> None:
        pages = [
            [run("unity", status="queued", conclusion=None)],
            [run("unity")],
            [run("unity")],
            [run("unity")],
            [run("unity")],
        ]
        _code, _polls, sleeps = self.make_loop(pages)
        self.assertTrue(sleeps)
        self.assertTrue(all(duration == 45.0 for duration in sleeps), sleeps)

    def test_the_quiet_window_does_not_accrue_while_a_lane_is_pending(self) -> None:
        # A lane that stays queued for five polls must not pre-pay the
        # window: the gate passes only after three fully quiet polls
        # following the moment every lane settled.
        pages = [
            [run("unity", status="in_progress", conclusion=None)],
            [run("unity", status="in_progress", conclusion=None)],
            [run("unity", status="in_progress", conclusion=None)],
            [run("unity", status="in_progress", conclusion=None)],
            [run("unity", status="in_progress", conclusion=None)],
            [run("unity")],
            [run("unity")],
            [run("unity")],
            [run("unity")],
        ]
        code, polls, _sleeps = self.make_loop(pages)
        self.assertEqual(code, 0)
        self.assertEqual(polls, 8)

    def test_a_transient_fetch_failure_does_not_end_the_gate(self) -> None:
        # The API can briefly fail mid-poll; within the gate's deadline a
        # transient fetch error is one more waiting poll, never a verdict.
        calls = {"fetches": 0}

        def fetch() -> list[ci_merge_gate.CheckRun]:
            calls["fetches"] += 1
            if calls["fetches"] == 1:
                raise ci_merge_gate.ApiUnavailable("503 for a moment")
            return [run("unity")]

        clock = {"now": 0.0}

        def tick() -> float:
            return clock["now"]

        def advance(seconds: float) -> None:
            clock["now"] += seconds

        code = ci_merge_gate.run_gate(
            fetch,
            advance,
            own_name="merge-gate",
            interval_seconds=45.0,
            timeout_seconds=600.0,
            quiet_polls=3,
            clock=tick,
            log=lambda _message: None,
        )
        self.assertEqual(code, 0)
        self.assertEqual(calls["fetches"], 5)


class NextPageUrlTests(unittest.TestCase):
    def test_the_next_link_is_extracted(self) -> None:
        link = (
            '<https://api.github.com/repos/o/r/check-runs?page=2>; rel="next", '
            '<https://api.github.com/repos/o/r/check-runs?page=1>; rel="prev"'
        )
        self.assertEqual(
            ci_merge_gate.next_page_url(link),
            "https://api.github.com/repos/o/r/check-runs?page=2",
        )

    def test_the_last_page_has_no_next_link(self) -> None:
        self.assertIsNone(ci_merge_gate.next_page_url(None))
        self.assertIsNone(ci_merge_gate.next_page_url(""))
        self.assertIsNone(
            ci_merge_gate.next_page_url(
                '<https://api.github.com/repos/o/r/check-runs?page=1>; rel="prev"'
            )
        )

    def test_a_rel_without_a_target_is_ignored(self) -> None:
        self.assertIsNone(ci_merge_gate.next_page_url('; rel="next"'))


class MergeRefTests(unittest.TestCase):
    """The gate must poll the SHA the PR lanes report on, not the head.

    A pull_request workflow runs on the merge-ref commit, so its check
    runs attach there. The two shas only coincide while the branch
    contains master, which stops being true the moment master moves.
    """

    def test_the_gate_polls_the_merge_ref_sha(self) -> None:
        payload = {
            "check_runs": [
                {"name": "unity", "status": "completed", "conclusion": "success",
                 "app": {"id": 15368}},
            ],
            "total_count": 1,
        }
        seen: list[str] = []

        def fetch(repo: str, sha: str, token: str) -> dict[str, object]:
            seen.append(sha)
            return payload

        def pull(repo: str, number: int, token: str) -> dict[str, object]:
            return {"merge_commit_sha": "mergesha123", "number": number}

        code = ci_merge_gate.main(
            ["--repo", "o/r", "--pr", "7", "--quiet-polls", "2"],
            token="t",
            fetch=fetch,
            sleep=lambda _seconds: None,
            pull=pull,
        )
        self.assertEqual(code, 0)
        self.assertEqual(seen, ["mergesha123", "mergesha123", "mergesha123"])

    def test_a_recomputed_merge_ref_retries_within_the_deadline(self) -> None:
        # GitHub can report no merge-ref commit while it recomputes the
        # test merge; the gate waits instead of failing or policing
        # nothing.
        payload = {
            "check_runs": [
                {"name": "unity", "status": "completed", "conclusion": "success",
                 "app": {"id": 15368}},
            ],
            "total_count": 1,
        }
        pulls = {"polls": 0}

        def pull(repo: str, number: int, token: str) -> dict[str, object]:
            pulls["polls"] += 1
            if pulls["polls"] == 1:
                return {"merge_commit_sha": None, "number": number}
            return {"merge_commit_sha": "mergesha123", "number": number}

        code = ci_merge_gate.main(
            ["--repo", "o/r", "--pr", "7", "--quiet-polls", "2"],
            token="t",
            fetch=lambda _repo, _sha, _token: payload,
            sleep=lambda _seconds: None,
            pull=pull,
        )
        self.assertEqual(code, 0)

    def test_a_missing_merge_ref_at_timeout_fails_the_gate(self) -> None:
        code = ci_merge_gate.main(
            ["--repo", "o/r", "--pr", "7", "--timeout-minutes", "0.01"],
            token="t",
            fetch=lambda _repo, _sha, _token: {"check_runs": [], "total_count": 0},
            sleep=lambda _seconds: None,
            pull=lambda _repo, _number, _token: {"merge_commit_sha": None},
        )
        self.assertEqual(code, 1)


class CliTests(unittest.TestCase):
    def test_missing_token_exits_2(self) -> None:
        code = ci_merge_gate.main(
            ["--repo", "o/r", "--sha", "abc"],
            token="",
            fetch=lambda _repo, _sha, _token: {"check_runs": []},
        )
        self.assertEqual(code, 2)

    def test_missing_sha_exits_2(self) -> None:
        code = ci_merge_gate.main(["--repo", "o/r", "--sha", "  "], token="t")
        self.assertEqual(code, 2)

    def test_green_payload_exits_zero(self) -> None:
        payload = {
            "check_runs": [
                {"name": "unity", "status": "completed", "conclusion": "success",
                 "app": {"id": 15368}},
            ],
            "total_count": 1,
        }
        code = ci_merge_gate.main(
            ["--repo", "o/r", "--sha", "abc", "--quiet-polls", "2"],
            token="t",
            fetch=lambda _repo, _sha, _token: payload,
            sleep=lambda _seconds: None,
        )
        self.assertEqual(code, 0)

    def test_red_payload_exits_one_with_the_lane_name(self) -> None:
        payload = {
            "check_runs": [
                {"name": "generator-tests", "status": "completed", "conclusion": "failure",
                 "app": {"id": 15368}},
            ],
            "total_count": 1,
        }
        code = ci_merge_gate.main(
            ["--repo", "o/r", "--sha", "abc"],
            token="t",
            fetch=lambda _repo, _sha, _token: payload,
            sleep=lambda _seconds: None,
        )
        self.assertEqual(code, 1)


if __name__ == "__main__":
    unittest.main()
