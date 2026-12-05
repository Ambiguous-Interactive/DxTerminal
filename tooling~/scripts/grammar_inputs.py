"""Check whether the CI change range affects the devtool grammar suite."""

from __future__ import annotations

import os
import re
import subprocess
from pathlib import Path

GRAMMAR_INPUTS = (
    ".github/workflows/tooling-tests.yml",
    ".gitattributes",
    ".npmrc",
    "global.json",
    "tooling~/.npmrc",
    "tooling~/npm-shrinkwrap.json",
    "tooling~/package-lock.json",
    "tooling~/package.json",
    "tooling~/pyproject.toml",
    "tooling~/scripts/grammar_inputs.py",
    "tooling~/scripts/mcp/grammar",
    "tooling~/scripts/mcp/DxTerminalTestRunReporter.cs.txt",
    "tooling~/scripts/mcp/DxTerminalStateCapture.cs.txt",
    "tooling~/scripts/mcp/unity-mcp.mjs",
    "tooling~/scripts/npm_cache_directory.py",
    "tooling~/scripts/t11/capture_evidence.py",
    "tooling~/scripts/t11/comparator.py",
    "tooling~/scripts/t11/check.py",
    "tooling~/scripts/t11/scenarios.mjs",
    "tooling~/scripts/t11/scenario-registry.json",
    "tooling~/yarn.lock",
)


def git_status(*args: str) -> int:
    return subprocess.run(
        ["git", *args],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        check=False,
        timeout=30,
    ).returncode


def commit_available(revision: str) -> bool:
    return git_status("rev-parse", "--verify", "--quiet", f"{revision}^{{commit}}") == 0


def resolve_base(event: str, ref: str, pr_base: str, push_before: str) -> str | None:
    if event == "pull_request":
        if re.fullmatch(r"[0-9a-f]{40}", pr_base) and commit_available(pr_base):
            return pr_base
        if re.fullmatch(r"refs/pull/[0-9]+/merge", ref) and commit_available("HEAD^2"):
            return "HEAD^1"
    elif event == "push" and re.fullmatch(r"[0-9a-f]{40}", push_before) and push_before != "0" * 40:
        if commit_available(push_before):
            return push_before
        if git_status("fetch", "--quiet", "--no-tags", "--depth=1", "origin", push_before) == 0:
            return push_before
    return None


def grammar_inputs_changed(event: str, ref: str, pr_base: str, push_before: str) -> bool:
    try:
        base = resolve_base(event, ref, pr_base, push_before)
        if base is None:
            print("Run grammar checks because the event base is unavailable.")
            return True
        result = git_status("diff", "--quiet", "--no-ext-diff", "--no-textconv", base, "HEAD", "--", *GRAMMAR_INPUTS)
    except (OSError, subprocess.TimeoutExpired) as error:
        print(f"Run grammar checks because Git could not check the range: {error}")
        return True
    if result not in (0, 1):
        print(f"Run grammar checks because git diff exited with status {result}.")
    return result != 0


def main() -> None:
    changed = grammar_inputs_changed(
        os.environ["GITHUB_EVENT_NAME"],
        os.environ.get("GITHUB_REF", ""),
        os.environ.get("PR_BASE_SHA", ""),
        os.environ.get("PUSH_BEFORE", ""),
    )
    with Path(os.environ["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as output:
        print(f"changed={str(changed).lower()}", file=output)


if __name__ == "__main__":
    main()
