"""Require explicit StringComparison when an equality borders a string operand.

Interpolation holes are code. Scan their tokens in their own expression so
literal text and format specifiers cannot count as operands. Comparisons that
need type information stay a review convention.
"""

from __future__ import annotations

import re
import sys
from bisect import bisect_right
from collections.abc import Iterator

from csharp_production_scan import CSHARP_NEWLINE, DEFAULT_ROOTS, collect_cs_files, display_path
from lint_braced_bodies import Token, tokenize

NAME = "string-equality"
ROOTS_VARIABLE = "STRING_EQUALITY_ROOTS"


def is_string_literal(token: Token) -> bool:
    return token.kind == "other" and token.text.lstrip("@$").startswith('"')


def is_string_empty(tokens: list[Token]) -> bool:
    return (
        len(tokens) == 3
        and tokens[0].text in {"string", "String"}
        and tokens[1].text == "."
        and tokens[2].text == "Empty"
    )


def comparison_offsets(tokens: list[Token]) -> Iterator[int]:
    for index, token in enumerate(tokens):
        if token.kind != "punct" or token.text not in {"==", "!="}:
            continue

        left = index - 1
        right = index + 1
        # Keep diagnostics for escaped quotes in partially typed holes.
        while 0 <= left and tokens[left].text == "\\":
            left -= 1
        while right < len(tokens) and tokens[right].text == "\\":
            right += 1

        if (
            (0 <= left and is_string_literal(tokens[left]))
            or (right < len(tokens) and is_string_literal(tokens[right]))
            or (2 <= left and is_string_empty(tokens[left - 2:left + 1]))
            or is_string_empty(tokens[right:right + 3])
        ):
            yield token.start


def string_equality_violations(source: str) -> Iterator[tuple[int, int]]:
    lexical_source = CSHARP_NEWLINE.sub("\n", source)
    if lexical_source.startswith("\ufeff"):
        lexical_source = " " + lexical_source[1:]
    offsets: list[int] = []

    def scan_hole(tokens: list[Token]) -> None:
        offsets.extend(comparison_offsets(tokens))

    offsets.extend(comparison_offsets(tokenize(lexical_source, on_hole=scan_hole)))
    line_starts = [0, *(match.end() for match in re.finditer("\n", lexical_source))]
    for offset in sorted(offsets):
        line = bisect_right(line_starts, offset)
        prefix = lexical_source[line_starts[line - 1]:offset]
        yield line, len(prefix.encode("utf-16-le")) // 2 + 1


def main() -> int:
    files = collect_cs_files(NAME, ROOTS_VARIABLE, DEFAULT_ROOTS)
    if not files:
        return 1

    failed = False
    for file in files:
        source = file.read_bytes().decode("utf-8", errors="replace")
        lines = CSHARP_NEWLINE.split(source.removeprefix("\ufeff"))
        for line, column in string_equality_violations(source):
            print(
                f"{display_path(file)}:{line}:{column}: string comparison without an explicit "
                f"StringComparison: {lines[line - 1].strip()}",
                file=sys.stderr,
            )
            failed = True

    print(f"[{NAME}] {len(files)} file(s) scanned")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
