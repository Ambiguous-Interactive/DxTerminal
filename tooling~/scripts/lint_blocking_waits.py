"""Report blocking waits in Unity production code."""

from __future__ import annotations

import re
from collections.abc import Iterator

from csharp_production_scan import mask_non_code, run_production_scan

BLOCKING_WAIT = re.compile(
    r"\bThread\s*\.\s*Sleep\b"
    r"|\bSleep\s*\(\s*[0-9]"
    r"|\bSpinWait\b"
    r"|\bSpinUntil\s*[.(]"
    r"|\.\s*(?:Wait|WaitOne)\s*\("
    r"|\.\s*Result\b"
    r"|\.\s*GetAwaiter\s*\(\s*\)\s*\.\s*GetResult\s*\(\s*\)"
    r"|\bMonitor\s*\.\s*Wait\b"
)
JOIN = re.compile(r"\.\s*Join\s*\(")
JOIN_RECEIVER = re.compile(r"([A-Za-z_][A-Za-z0-9_]*)\s*$")
NON_BLOCKING_JOIN_RECEIVERS = {"string", "String", "Path", "Environment", "Uri"}
ALLOW_MARKER = "blocking-waits:allow:"


def has_blocking_join(line: str) -> bool:
    for join in JOIN.finditer(line):
        receiver = JOIN_RECEIVER.search(line, 0, join.start())
        if receiver is None or receiver[1] not in NON_BLOCKING_JOIN_RECEIVERS:
            return True
    return False


def blocking_wait_violations(source: str) -> Iterator[tuple[int, str]]:
    comments: dict[int, str] = {}
    code = mask_non_code(source, line_comments=comments)
    allowed: set[int] = set()
    for start, comment in comments.items():
        marker = comment.lstrip()
        if marker.startswith(ALLOW_MARKER) and marker[len(ALLOW_MARKER):].strip():
            number = source.count("\n", 0, start) + 1
            allowed.update((number, number + 1))

    for number, line in enumerate(code.split("\n"), 1):
        if number not in allowed and (BLOCKING_WAIT.search(line) or has_blocking_join(line)):
            yield number, line.strip()


if __name__ == "__main__":
    raise SystemExit(run_production_scan(
        "blocking-waits",
        "BLOCKING_WAIT_ROOTS",
        "blocking wait in production code - the main thread is a no-go to block, ever",
        blocking_wait_violations,
    ))
