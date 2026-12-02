"""Evaluate all registered PR workflows and publish the merge-gate status."""

from __future__ import annotations

import argparse
import http.client
import json
import os
import sys
import time
import urllib.error
import urllib.request
from typing import Any, Callable

STATUS_CONTEXT = "merge-gate"
PASSING_CONCLUSIONS = frozenset({"success", "skipped", "neutral"})
REQUIRED_WORKFLOWS = frozenset({
    "compat-2021.yml",
    "content-gates.yml",
    "devcontainer-build.yml",
    "docs-build.yml",
    "generator-tests.yml",
    "llm-instructions-lint.yml",
    "openai-review.yml",
    "pr-copy-lint.yml",
    "theme-style-lint.yml",
    "tooling-tests.yml",
    "unity-meta-lint.yml",
    "unity-tests.yml",
})


def evaluate(runs: list[dict[str, Any]]) -> tuple[list[str], list[str]]:
    """Return failing and unverified workflows using the latest run per file."""
    latest: dict[str, dict[str, Any]] = {}
    for run in runs:
        path = run["path"].split("@", 1)[0].removeprefix(".github/workflows/")
        if path not in latest or run["run_number"] > latest[path]["run_number"]:
            latest[path] = run
    failing = []
    waiting = set(REQUIRED_WORKFLOWS.difference(latest))
    for path, run in latest.items():
        if run["status"] != "completed" or run["conclusion"] is None:
            waiting.add(path)
        elif run["conclusion"] not in PASSING_CONCLUSIONS:
            failing.append(path)
    return sorted(failing), sorted(waiting)


def run_gate(
    fetch: Callable[[], list[dict[str, Any]]],
    sleep: Callable[[float], None],
    *,
    interval_seconds: float,
    timeout_seconds: float,
    clock: Callable[[], float] = time.monotonic,
    log: Callable[[str], None] = print,
) -> int:
    """Wait for every expected run; fail on red or exhausted observation."""
    deadline = clock() + timeout_seconds
    while True:
        try:
            failing, waiting = evaluate(fetch())
        except ApiUnavailable as error:
            detail = str(error)
        else:
            if failing:
                log(f"[merge-gate] failing workflow(s): {', '.join(failing)}")
                return 1
            if not waiting:
                log("[merge-gate] all expected pull request workflows passed")
                return 0
            detail = f"waiting for {', '.join(waiting)}"
        remaining = deadline - clock()
        if remaining <= 0:
            log(f"[merge-gate] timed out: {detail}")
            return 1
        sleep(min(remaining, interval_seconds))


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
    """The Actions API stayed unreachable for one attempt batch."""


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
        except (ConnectionError, http.client.HTTPException, TimeoutError, urllib.error.URLError):
            # A truncated body surfaces as IncompleteRead (an
            # HTTPException) and a hung read as TimeoutError; neither is
            # a URLError, and both are transient read failures the
            # attempt batch absorbs.
            sleep(min(30.0, 5.0 * (attempt + 1)))
            continue
    raise ApiUnavailable(f"the Actions API stayed unreachable: {url}")


def fetch_workflows(repo: str, sha: str, token: str) -> list[dict[str, Any]]:
    """List workflow runs for the commit, including superseded runs."""
    runs: list[dict[str, Any]] = []
    url: str | None = (
        f"https://api.github.com/repos/{repo}/actions/runs"
        f"?event=pull_request&head_sha={sha}&per_page=100"
    )
    while url is not None:
        payload, url = fetch_one_page(url, token)
        runs.extend(payload["workflow_runs"])
    return runs


def publish_status(repo: str, sha: str, token: str, state: str, summary: str) -> None:
    """Post a verdict outside Actions check suites on the evaluated commit."""
    url = f"https://api.github.com/repos/{repo}/statuses/{sha}"
    body = json.dumps(
        {"context": STATUS_CONTEXT, "state": state, "description": summary}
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
    for attempt in range(5):
        try:
            with urllib.request.urlopen(request, timeout=30):
                return
        except urllib.error.HTTPError as error:
            if error.code not in (403, 429) and error.code < 500:
                raise
        except (ConnectionError, http.client.HTTPException, TimeoutError, urllib.error.URLError):
            pass
        if attempt < 4:
            time.sleep(5.0 * (attempt + 1))
    raise ApiUnavailable(f"could not publish the {state} status on {sha}")


def main(
    argv: list[str] | None = None,
    token: str | None = None,
    fetch: Callable[[str, str, str], list[dict[str, Any]]] = fetch_workflows,
    sleep: Callable[[float], None] = time.sleep,
    publish: Callable[[str, str, str, str, str], None] = publish_status,
) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    parser.add_argument("--sha", required=True)
    parser.add_argument("--interval-seconds", type=float, default=30.0)
    parser.add_argument("--timeout-minutes", type=float, default=120.0)
    parser.add_argument("--report", action="store_true")
    args = parser.parse_args(argv)
    resolved_token = token if token is not None else (
        os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or ""
    )
    if not args.repo or not args.sha.strip() or not resolved_token:
        parser.error("provide a repository, a head SHA, and GH_TOKEN or GITHUB_TOKEN")

    code = 1
    try:
        if args.report:
            publish(args.repo, args.sha, resolved_token, "pending", "Evaluating PR workflows")
        code = run_gate(
            lambda: fetch(args.repo, args.sha, resolved_token),
            sleep,
            interval_seconds=args.interval_seconds,
            timeout_seconds=args.timeout_minutes * 60,
        )
    finally:
        if args.report:
            publish(
                args.repo,
                args.sha,
                resolved_token,
                "success" if code == 0 else "failure",
                "PR workflows passed" if code == 0 else "PR workflows did not pass",
            )
    return code


if __name__ == "__main__":
    sys.exit(main())
