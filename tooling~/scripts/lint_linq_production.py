"""Report LINQ imports and qualified calls in Runtime and Editor C# files."""

from __future__ import annotations

import re
from collections.abc import Iterator

from csharp_production_scan import mask_non_code, run_production_scan

LINQ = re.compile(
    r"(?a:\b)using\s+System\s*\.\s*Linq(?a:\b)"
    r"|(?a:\b)System\s*\.\s*Linq\s*\."
    r"|(?a:\b)Enumerable\s*\.\s*(?a:\w+)"
)


def linq_violations(source: str) -> Iterator[tuple[int, str]]:
    for number, line in enumerate(mask_non_code(source).split("\n"), 1):
        if LINQ.search(line):
            yield number, line.strip()


if __name__ == "__main__":
    raise SystemExit(run_production_scan(
        "linq-production", "LINQ_PRODUCTION_ROOTS", "LINQ in production code", linq_violations
    ))
