r"""CI merge gate (issue #391).

Fails unless every GitHub Actions check run on a commit reports a passing
conclusion. The default-branch ruleset requires this gate next to
"Unity CI Success", so a PR cannot merge while any CI lane on its head is
red - the gap that let #389 merge with a failing generator lane on its own
head.

Scope: only the github-actions app's check runs. Review bots (CodeRabbit
and friends) are governed by review state, not by this gate. The gate's
own check run is excluded by name, and a lane that never registered (a
path-filtered workflow that did not match the change) imposes nothing:
the gate waits on the lanes that did register, holds a quiet window so a
late-registering lane is still seen, fails fast on the first red lane,
and fails on the timeout rather than pass unknown state.

Passing conclusions: success, skipped, neutral (skipped covers fork PRs
and conditional jobs). Every other conclusion - failure, timed_out,
cancelled, startup_failure, stale, action_required - fails.

Entry points:
- the ci-merge-gate workflow, whose `merge-gate` job is the required check
- the contract suite tooling~/scripts/tests/test_ci_merge_gate.py
"""

from __future__ import annotations

import argparse
import http.client
import json
import os
import sys
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from functools import partial
from typing import Any, Callable

ACTIONS_APP_ID = 15368
OWN_JOB_NAME = "merge-gate"
PASSING_CONCLUSIONS = frozenset({"success", "skipped", "neutral"})
PENDING_STATUSES = frozenset({"queued", "in_progress", "waiting", "requested", "pending"})


@dataclass(frozen=True)
class CheckRun:
    """One check run, already filtered to what the gate may read."""

    name: str
    status: str
    conclusion: str | None
    app_id: int


@dataclass(frozen=True)
class GateState:
    """The lanes whose conclusions decide the merge, grouped by verdict."""

    failing: tuple[str, ...]
    pending: tuple[str, ...]

    @property
    def settled(self) -> bool:
        return not self.pending


def evaluate(runs: list[CheckRun], own_name: str) -> GateState:
    """Sort the runs into failing and pending; everything else passed.

    Only the github-actions app decides the verdict - a review bot's red
    check never fails the gate - and a missing conclusion is pending,
    never passing: an unknown state must hold the gate, not clear it.
    """
    failing = tuple(
        sorted(
            {
                item.name
                for item in runs
                if item.app_id == ACTIONS_APP_ID
                and item.name != own_name
                and item.status == "completed"
                and item.conclusion is not None
                and item.conclusion not in PASSING_CONCLUSIONS
            }
        )
    )
    pending = tuple(
        sorted(
            {
                item.name
                for item in runs
                if item.app_id == ACTIONS_APP_ID
                and item.name != own_name
                and (item.status in PENDING_STATUSES or item.conclusion is None)
            }
        )
    )
    return GateState(failing=failing, pending=pending)


def parse_check_runs(payload: dict[str, Any]) -> list[CheckRun]:
    """Parse one API payload, keeping only the github-actions app's runs."""
    runs: list[CheckRun] = []
    for entry in payload.get("check_runs") or []:
        app = entry.get("app") or {}
        runs.append(
            CheckRun(
                name=entry.get("name") or "",
                status=entry.get("status") or "",
                conclusion=entry.get("conclusion"),
                app_id=int(app.get("id") or 0),
            )
        )
    return [item for item in runs if item.app_id == ACTIONS_APP_ID]


def run_gate(
    fetch: Callable[[], list[CheckRun]],
    sleep: Callable[[float], None],
    *,
    own_name: str,
    interval_seconds: float,
    timeout_seconds: float,
    quiet_polls: int,
    clock: Callable[[], float] = time.monotonic,
    log: Callable[[str], None] = print,
) -> int:
    """Poll until the head commit's lanes settle green; 0 pass, 1 fail.

    A lane registers when its check run first appears, which can lag the
    push by minutes on a queued runner - so a pass additionally requires
    `quiet_polls` consecutive fully quiet polls: the observed lane set
    unchanged, nothing pending, and no new registration. Pending polls
    never accrue quiet - a lane that queues for an hour has not paid the
    window, and the gate still holds three quiet polls after it settles.
    A lane that registers inside the window resets it, which is what
    stops the gate from passing under a lane that is still on its way.
    A transient fetch failure is one more waiting poll, never a verdict.
    """
    start = clock()
    observed: set[str] = set()
    quiet = 0
    while True:
        try:
            runs = fetch()
        except ApiUnavailable:
            if clock() - start >= timeout_seconds:
                log(
                    "[merge-gate] timed out after "
                    f"{int(timeout_seconds)}s: the check-runs API stayed unreachable"
                )
                return 1
            sleep(interval_seconds)
            continue
        state = evaluate(runs, own_name=own_name)
        if state.failing:
            log(f"[merge-gate] failing lane(s): {', '.join(state.failing)}")
            return 1
        names = {item.name for item in runs} - {own_name}
        if names - observed:
            observed |= names
            quiet = 0
            log(f"[merge-gate] {len(observed)} lane(s) registered so far")
        elif state.pending:
            quiet = 0
        else:
            quiet += 1
        if observed and state.settled and quiet >= quiet_polls:
            log(f"[merge-gate] all {len(observed)} lane(s) green")
            return 0
        if clock() - start >= timeout_seconds:
            if not observed:
                detail = "no lane ever registered"
            elif state.pending:
                detail = f"still pending: {', '.join(state.pending)}"
            else:
                detail = "the quiet window never closed"
            log(f"[merge-gate] timed out after {int(timeout_seconds)}s: {detail}")
            return 1
        sleep(interval_seconds)


def next_page_url(link_header: str | None) -> str | None:
    """The `rel="next"` target of a Link header, or None on the last page."""
    if not link_header:
        return None
    for part in link_header.split(","):
        segments = part.split(";")
        if len(segments) < 2:
            continue
        target = segments[0].strip()
        for parameter in segments[1:]:
            key, _, value = parameter.strip().partition("=")
            if key == "rel" and value.strip('"') == "next":
                return target.strip("<>") or None
    return None


class ApiUnavailable(RuntimeError):
    """The check-runs API stayed unreachable for one attempt batch."""


def fetch_one_page(
    url: str,
    token: str,
    sleep: Callable[[float], None] = time.sleep,
) -> tuple[dict[str, Any], str | None]:
    """One API page with its continuation URL, retrying transient errors.

    Rate limits and 5xx wait out their backoff for a bounded batch of
    attempts and then raise ApiUnavailable, so the caller can retry
    within its deadline; a 404 (unknown SHA) or any other client error
    raises immediately, because no retry can make a wrong commit exist.
    """
    headers = {
        "Authorization": f"Bearer {token}",
        "Accept": "application/vnd.github+json",
        "X-GitHub-Api-Version": "2022-11-28",
        "User-Agent": "dxterminal-ci-merge-gate",
    }
    for attempt in range(5):
        request = urllib.request.Request(url, headers=headers, method="GET")
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                payload: dict[str, Any] = json.loads(response.read())
                return payload, next_page_url(response.headers.get("link"))
        except urllib.error.HTTPError as error:
            if error.code in (403, 429) or error.code >= 500:
                sleep(min(30.0, 5.0 * (attempt + 1)))
                continue
            raise
        except (http.client.HTTPException, TimeoutError, urllib.error.URLError):
            # A truncated body surfaces as IncompleteRead (an
            # HTTPException) and a hung read as TimeoutError; neither is
            # a URLError, and both are transient read failures the
            # attempt batch absorbs.
            sleep(min(30.0, 5.0 * (attempt + 1)))
            continue
    raise ApiUnavailable(f"the check-runs API stayed unreachable: {url}")


def fetch_check_runs(
    repo: str,
    sha: str,
    token: str,
    retry_seconds: float = 60.0,
) -> dict[str, Any]:
    """Every latest check run on the commit, aggregated across pages.

    An unavailable API retries inside the gate's own timeout budget and
    fails the gate when it runs out - a gate that cannot see the lanes
    must never report them green.
    """
    retry_until = time.monotonic() + retry_seconds
    while True:
        entries: list[Any] = []
        url: str | None = (
            f"https://api.github.com/repos/{repo}/commits/{sha}/check-runs"
            "?filter=latest&per_page=100"
        )
        try:
            while url is not None:
                payload, url = fetch_one_page(url, token)
                entries.extend(payload.get("check_runs") or [])
            return {"check_runs": entries, "total_count": len(entries)}
        except ApiUnavailable:
            if time.monotonic() >= retry_until:
                raise SystemExit(
                    "[merge-gate] the check-runs API never became reachable; "
                    "fail the gate rather than pass unknown state"
                )
            time.sleep(30.0)


def create_check_run(
    repo: str,
    sha: str,
    token: str,
    verdict: str,
    summary: str,
) -> None:
    """Publish the gate verdict as a completed merge-gate check run.

    The job's own check run attaches to GITHUB_SHA, which under
    pull_request_target is the base commit - the ruleset evaluates the
    PR head, so the verdict must be created there explicitly.
    """
    url = f"https://api.github.com/repos/{repo}/check-runs"
    body = json.dumps(
        {
            "name": OWN_JOB_NAME,
            "head_sha": sha,
            "status": "completed",
            "conclusion": verdict,
            "output": {
                "title": f"merge gate {verdict}",
                "summary": summary,
            },
        }
    ).encode()
    request = urllib.request.Request(
        url,
        data=body,
        headers={
            "Authorization": f"Bearer {token}",
            "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "dxterminal-ci-merge-gate",
            "Content-Type": "application/json",
        },
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=30):
        return


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Fail unless every Actions check run on a commit passed (issue #391).",
    )
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    parser.add_argument("--sha", required=True)
    parser.add_argument("--interval-seconds", type=float, default=45.0)
    parser.add_argument("--timeout-minutes", type=float, default=120.0)
    parser.add_argument("--quiet-polls", type=int, default=3)
    parser.add_argument(
        "--report",
        default="",
        help="publish the verdict as a merge-gate check run on this SHA",
    )
    return parser.parse_args(argv)


def main(
    argv: list[str] | None = None,
    token: str | None = None,
    fetch: Callable[[str, str, str], dict[str, Any]] | None = None,
    sleep: Callable[[float], None] | None = None,
    publish: Callable[[str, str, str, str, str], None] | None = None,
) -> int:
    """CLI entry: 0 pass, 1 gate failure, 2 misuse."""
    args = parse_args(argv)
    sha = args.sha.strip()
    if not sha:
        print("[merge-gate] --sha is required", file=sys.stderr)
        return 2
    if not args.repo:
        print("[merge-gate] --repo (or GITHUB_REPOSITORY) is required", file=sys.stderr)
        return 2
    resolved_token = (
        token
        if token is not None
        else os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or ""
    )
    if not resolved_token:
        print("[merge-gate] no token: set GH_TOKEN", file=sys.stderr)
        return 2
    fetcher = (
        fetch
        if fetch is not None
        else partial(fetch_check_runs, retry_seconds=args.timeout_minutes * 60.0)
    )
    waiter = sleep if sleep is not None else time.sleep
    reporter = publish if publish is not None else create_check_run

    def poll() -> list[CheckRun]:
        return parse_check_runs(fetcher(args.repo, sha, resolved_token))

    code = run_gate(
        poll,
        waiter,
        own_name=OWN_JOB_NAME,
        interval_seconds=args.interval_seconds,
        timeout_seconds=args.timeout_minutes * 60.0,
        quiet_polls=args.quiet_polls,
    )
    if args.report.strip():
        reporter(
            args.repo,
            args.report.strip(),
            resolved_token,
            "success" if code == 0 else "failure",
            f"polled {sha}: {'all lanes green' if code == 0 else 'a lane failed or the gate timed out'}",
        )
    return code


if __name__ == "__main__":
    sys.exit(main())
