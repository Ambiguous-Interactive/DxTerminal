"""Check that NUnit null assertions use Unity's overloaded null operators."""

from __future__ import annotations

import argparse
import re
import sys
from bisect import bisect_right
from codecs import BOM_UTF8
from collections.abc import Iterator
from dataclasses import dataclass
from unicodedata import category

from csharp_production_scan import CSHARP_NEWLINE, collect_cs_files, display_path
from lint_braced_bodies import Token, tokenize

NAME = "unity-null-patterns"
ROOTS = ("Runtime", "Editor", "Tests", "Generator~")
OPERATORS = {"IsNull": "==", "IsNotNull": "!="}
DELIMITERS = {"(": ")", "[": "]", "?[": "]", "{": "}"}
CLOSERS = frozenset(DELIMITERS.values())
# A top-level angle token can also belong to a type argument list with commas.
AMBIGUOUS = {
    "?", "??", ":", "=>", "=", "<", ">", "==", "!=", "&", "^", "|", "&&", "||", "is",
    "+=", "-=", "*=", "/=", "%=", "&=", "^=", "|=", "??=",
}
IDENTIFIER_CONTINUATION = {"Lu", "Ll", "Lt", "Lm", "Lo", "Nl", "Nd", "Pc", "Mn", "Mc", "Cf"}
DIRECTIVE = re.compile(r"(?m)^[^\S\n]*#")


@dataclass(frozen=True)
class Violation:
    line: int
    column: int
    method: Token
    subject_end: int | None

    @property
    def operator(self) -> str:
        return OPERATORS[self.method.text]


def subject_boundary(tokens: list[Token], start: int) -> tuple[int, int] | None:
    """Return the subject's last token and the call's closing parenthesis."""
    closing = [")"]
    subject_last: int | None = None
    can_fix = True
    for index in range(start, len(tokens)):
        token = tokens[index]
        if len(closing) == 1 and subject_last is None:
            if token.text in (",", ")"):
                subject_last = index - 1
            elif token.text in AMBIGUOUS:
                can_fix = False

        if token.kind != "punct":
            continue
        punctuation = token.text
        if punctuation in DELIMITERS:
            closing.append(DELIMITERS[punctuation])
        elif punctuation in CLOSERS:
            if closing.pop() != punctuation:
                return None
            if not closing:
                if can_fix and subject_last is not None and start <= subject_last:
                    return subject_last, index
                return None
        elif punctuation == ";" and len(closing) == 1:
            return None
    return None


def assertion_offsets(source: str, lexical: str, tokens: list[Token]) -> Iterator[tuple[int, Token, int | None]]:
    for index in range(len(tokens) - 3):
        assertion, dot, method, opening = tokens[index:index + 4]
        if (
            assertion.kind != "ident" or assertion.text != "Assert"
            or dot.text != "." or method.kind != "ident" or method.text not in OPERATORS
            or opening.text != "("
        ):
            continue

        if assertion.start and category(source[assertion.start - 1]) in IDENTIFIER_CONTINUATION:
            continue

        subject_end = None
        boundary = subject_boundary(tokens, index + 4)
        if boundary is not None:
            last, close = boundary
            first = index + 4
            while first < last and tokens[first].text == "(":
                first += 1
            head = tokens[first]
            last_token = tokens[last]
            if (
                (first != index + 4 or head.text != "from")
                and head.text != "["
                and (head.text != "default" or tokens[first + 1].text == "(")
                and not (head.text == "new" and tokens[first + 1].text == "(")
                and not DIRECTIVE.search(lexical, assertion.start, tokens[close].start)
            ):
                subject_end = last_token.start + len(last_token.text)
                if last_token.kind == "ident" and source[last_token.start] == "@":
                    subject_end += 1

        yield assertion.start, method, subject_end


def violations(source: str) -> Iterator[Violation]:
    line_starts = [0, *(match.end() for match in CSHARP_NEWLINE.finditer(source))]
    lexical = CSHARP_NEWLINE.sub(lambda match: " " * (len(match[0]) - 1) + "\n", source)
    # Scan each expression on its own so calls cannot cross literal boundaries.
    token_groups: list[list[Token]] = []
    token_groups.append(tokenize(lexical, on_hole=token_groups.append))
    found = sorted(
        (assertion for tokens in token_groups for assertion in assertion_offsets(source, lexical, tokens)),
        key=lambda assertion: assertion[0],
    )
    for offset, method, subject_end in found:
        line = bisect_right(line_starts, offset)
        prefix = source[line_starts[line - 1]:offset]
        column = len(prefix.encode("utf-16-le", errors="surrogatepass")) // 2 + 1
        yield Violation(line, column, method, subject_end)


def apply_fixes(source: str, found: list[Violation]) -> tuple[str, int]:
    edits: list[tuple[int, int, str]] = []
    converted = 0
    for violation in found:
        if violation.subject_end is None:
            continue
        method = violation.method
        method_end = method.start + len(method.text) + int(source[method.start] == "@")
        edits.append((method.start, method_end, "That"))
        edits.append((violation.subject_end, violation.subject_end, f" {violation.operator} null"))
        converted += 1
    for start, end, replacement in sorted(edits, reverse=True):
        source = source[:start] + replacement + source[end:]
    return source, converted


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fix", action="store_true", help="Convert safe assertions in place.")
    fix: bool = parser.parse_args().fix
    files = collect_cs_files(NAME, "UNITY_NULL_ROOTS", ROOTS)
    if not files:
        return 1

    failed = False
    converted = 0
    for file in files:
        original = file.read_bytes()
        source = original.decode("utf-8-sig", errors="surrogateescape")
        found = list(violations(source))
        for violation in found:
            if fix and violation.subject_end is not None:
                continue
            failed = True
            print(
                f"{display_path(file)}:{violation.line}:{violation.column}: "
                f"Assert.{violation.method.text} bypasses Unity's null operator; "
                f"use Assert.That(x {violation.operator} null)",
                file=sys.stderr,
            )
        if fix:
            updated, count = apply_fixes(source, found)
            if count:
                bom = BOM_UTF8 if original.startswith(BOM_UTF8) else b""
                file.write_bytes(bom + updated.encode("utf-8", errors="surrogateescape"))
                converted += count

    if fix:
        print(f"[{NAME}] converted {converted} assert call(s) to Assert.That")
    else:
        print(f"[{NAME}] {len(files)} file(s) scanned")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
