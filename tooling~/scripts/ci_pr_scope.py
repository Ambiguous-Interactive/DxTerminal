"""Choose whether a workflow must run for the complete pull request diff."""

from __future__ import annotations

import json
import os
from pathlib import Path
import re


def glob_regex(pattern: str) -> re.Pattern[str]:
    tokens = {"**/": "(?:.*/)?", "**": ".*", "*": "[^/]*"}
    return re.compile(
        "".join(tokens.get(part, re.escape(part)) for part in re.split(r"(\*\*/|\*\*|\*)", pattern)),
        re.DOTALL,
    )


def scope_matches(comparison: object, globs: str) -> bool:
    files = comparison.get("files") if isinstance(comparison, dict) else None
    # GitHub returns at most 300 changed files for the entire comparison.
    if not isinstance(files, list) or len(files) >= 300:
        return True

    patterns = [glob_regex(line) for line in globs.splitlines() if line]
    for change in files:
        if not isinstance(change, dict):
            return True
        filename = change.get("filename")
        previous = change.get("previous_filename", "")
        if not isinstance(filename, str) or not filename or not isinstance(previous, str):
            return True
        if change.get("status") == "renamed" and not previous:
            return True
        if any(pattern.fullmatch(filename) or (previous and pattern.fullmatch(previous)) for pattern in patterns):
            return True
    return False


def read_comparison(path: str) -> object:
    if not path:
        return None

    try:
        return json.loads(Path(path).read_bytes())
    except (OSError, ValueError) as error:
        print(f"PR comparison unavailable ({type(error).__name__}). Running the workflow.")
        return None


def main() -> None:
    comparison = read_comparison(os.environ.get("COMPARE_FILE", ""))
    matches = scope_matches(comparison, os.environ["SCOPE_GLOBS"])
    with Path(os.environ["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as output:
        print(f"matches={str(matches).lower()}", file=output)


if __name__ == "__main__":
    main()
