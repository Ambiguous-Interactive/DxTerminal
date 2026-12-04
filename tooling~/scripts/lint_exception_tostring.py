"""Report .Message used in Unity Debug.Log-family arguments."""

from __future__ import annotations

import re
from collections.abc import Iterator

from csharp_production_scan import mask_non_code, run_production_scan

DEBUG_LOG_CALL = re.compile(r"\bDebug\.(?:Log|LogWarning|LogError)\s*\(", re.ASCII)
MEMBER_MESSAGE = re.compile(r"(?<![\w.])\w+(?:\??\.\w+)*\??\.Message\b", re.ASCII)
PARENTHESES = re.compile(r"[()]")


def exception_message_violations(source: str) -> Iterator[tuple[int, str]]:
    code = mask_non_code(source)
    for call in DEBUG_LOG_CALL.finditer(code):
        depth = 1
        for paren in PARENTHESES.finditer(code, call.end()):
            if paren[0] == "(":
                depth += 1
                continue
            depth -= 1
            if depth == 0:
                for member in MEMBER_MESSAGE.finditer(code, call.end(), paren.start()):
                    yield code.count("\n", 0, member.start()) + 1, member[0]
                break


if __name__ == "__main__":
    raise SystemExit(run_production_scan(
        "exception-tostring",
        "EXCEPTION_TOSTRING_ROOTS",
        "exception .Message in a Debug.Log call; log the exception itself (ToString)",
        exception_message_violations,
    ))
