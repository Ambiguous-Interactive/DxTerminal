"""Check descending C# comparisons and swap operands that can be isolated.

The original linter was adapted from unity-helpers under the MIT license.
"""

from __future__ import annotations

import os
import sys
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path

from csharp_production_scan import REPO_ROOT, collect_cs_files, display_path
from lint_braced_bodies import Token, mark_generics, tokenize

NAME = "comparison-direction"
ROOTS = "COMPARISON_DIRECTION_ROOTS"
DEFAULT_ROOTS = ("Runtime", "Editor", "Tests", "Generator~")
KEYWORDS = frozenset("""
abstract as base bool break byte case catch char checked class const continue decimal default
delegate do double else enum event explicit extern false finally fixed float for foreach goto if
implicit in int interface internal is lock long namespace new null object operator out override
params private protected public readonly ref return sbyte sealed short sizeof stackalloc static
string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual
void volatile while
""".split())
EXPRESSION_ENDS = frozenset(("this", "base", "true", "false", "default", ")", "]", "++", "--"))
NON_EXPRESSION_WORDS = KEYWORDS | {"and", "or", "not"}
TYPE_WORDS = frozenset("""
bool byte char decimal double float int long object sbyte short string uint ulong ushort void
in out ref readonly
""".split())
OPERAND_BOUNDARIES = frozenset("""
( ) [ ] { } , ; : ? => == != && || ?? & | ^ = += -= *= /= %= &= |= ^= ??= ...
return if while do for foreach switch case is as throw else in out ref lock using goto
params const
""".split())
GROUP_OPENERS = frozenset(("(", "[", "?[", "{"))
GROUP_CLOSERS = frozenset((")", "]", "}"))
MUTATIONS = frozenset((
    "++", "--", "new", "stackalloc", "await", "=", "+=", "-=", "*=", "/=", "%=",
    "&=", "|=", "^=", "??=",
))


@dataclass(frozen=True)
class Comparison:
    tokens: list[Token]
    generic: set[int]
    index: int
    operator: str

    @property
    def start(self) -> int:
        return self.tokens[self.index].start

    @property
    def operator_token_end(self) -> int:
        return self.index + (len(self.operator) - 1)


@dataclass(frozen=True)
class Edit:
    start: int
    end: int
    replacement: str


def comparisons_in(source: str) -> list[Comparison]:
    batches: list[list[Token]] = []
    offset = int(source.startswith("\ufeff"))
    batches.append(tokenize(source[offset:], offset=offset, on_hole=batches.append))
    found: list[Comparison] = []
    def is_type_word(token: Token) -> bool:
        return token.kind == "ident" and (
            token.text not in KEYWORDS or token.text in TYPE_WORDS or source[token.start] == "@"
        )

    for tokens in batches:
        generic = mark_generics(tokens, is_type_word=is_type_word)
        skip_until = 0
        for index, token in enumerate(tokens):
            if index < skip_until or index in generic or token.text != ">":
                continue
            if index + 1 < len(tokens):
                following = tokens[index + 1]
                if following.start == token.start + 1:
                    if following.text == ">":
                        skip_until = index + 2
                        while skip_until < len(tokens):
                            tail = tokens[skip_until]
                            if tail.text not in ("<", ">") or tail.start != tokens[skip_until - 1].start + 1:
                                break
                            skip_until += 1
                        continue
                    if following.text == "==":
                        continue
            if not index:
                continue
            previous = tokens[index - 1]
            if (
                previous.kind == "other"
                or previous.text in EXPRESSION_ENDS
                or (previous.text == ">" and index - 1 in generic)
                or (
                    previous.kind == "ident"
                    and (
                        source[previous.start] == "@"
                        or previous.text not in NON_EXPRESSION_WORDS
                    )
                )
            ):
                operator = ">=" if source.startswith(">=", token.start) else ">"
                found.append(Comparison(tokens, generic, index, operator))
    return found


def operand(source: str, comparison: Comparison, left: bool) -> range | None:
    tokens = comparison.tokens
    start = comparison.index - 1 if left else comparison.operator_token_end + 1
    step = -1 if left else 1
    opens, closes = (GROUP_CLOSERS, GROUP_OPENERS) if left else (GROUP_OPENERS, GROUP_CLOSERS)
    depth = 0
    index = start
    while 0 <= index < len(tokens):
        token = tokens[index]
        value = token.text
        if token.kind == "punct" and value in opens:
            depth += 1
        elif token.kind == "punct" and value in closes:
            if not depth:
                break
            depth -= 1
        elif not depth and value in ("<", ">"):
            # This scan cannot separate a shift or generic from a partial operand.
            return None
        elif not depth and source[token.start] != "@":
            if value in OPERAND_BOUNDARIES:
                break
            if left and value == "when" and index:
                previous = tokens[index - 1]
                if previous.kind in ("ident", "other") or previous.text in EXPRESSION_ENDS | {"}"}:
                    break
        index += step
    if depth or index == start:
        return None
    return range(index + 1, start + 1) if left else range(start, index)


def impure(tokens: list[Token], indices: range) -> bool:
    for index in indices:
        token = tokens[index]
        if token.text in MUTATIONS:
            return True
        if token.text == "(" and index:
            previous = tokens[index - 1]
            if previous.kind == "ident" or previous.text in (">", ")", "]"):
                return True
    return False


def numeric_literal(tokens: list[Token], indices: range) -> bool:
    start, stop = indices.start, indices.stop
    if tokens[start].text in ("+", "-"):
        start += 1
    return stop == start + 1 and tokens[start].kind == "other" and tokens[start].text[0] in "0123456789"


def token_end(source: str, token: Token) -> int:
    prefix = token.kind == "ident" and source[token.start] == "@"
    return token.start + len(token.text) + prefix


def plan_fix(source: str, comparison: Comparison) -> Edit | str:
    left = operand(source, comparison, left=True)
    right = operand(source, comparison, left=False)
    if left is None or right is None:
        return "operand boundary not resolvable"
    tokens = comparison.tokens
    for index in range(left.start, right.stop):
        if tokens[index].text in ("<", ">") and index not in comparison.generic and index != comparison.index:
            return "operand contains a shift or another comparison"
    start = tokens[left.start].start
    end = token_end(source, tokens[right.stop - 1])
    span = source[start:end]
    if "\n" in span:
        return "comparison spans more than one line"
    if "//" in span or "/*" in span:
        return "comparison contains a comment"
    if (impure(tokens, left) and not numeric_literal(tokens, right)) or (
        impure(tokens, right) and not numeric_literal(tokens, left)
    ):
        return "an operand can change state observed by the other"
    lhs = source[start:token_end(source, tokens[left.stop - 1])]
    rhs = source[tokens[right.start].start:end]
    flipped = "<=" if comparison.operator == ">=" else "<"
    return Edit(start, end, f"{rhs} {flipped} {lhs}")


def apply_edits(source: str, edits: list[Edit]) -> str:
    for edit in sorted(edits, key=lambda change: change.start, reverse=True):
        source = source[:edit.start] + edit.replacement + source[edit.end:]
    return source


def main(args: Sequence[str]) -> int:
    fix = "--fix" in args
    explicit = [Path(os.path.abspath(REPO_ROOT / arg)) for arg in args if arg.endswith(".cs")]
    files = explicit or collect_cs_files(NAME, ROOTS, DEFAULT_ROOTS)
    fixed = 0
    manual: list[str] = []
    for file in files:
        source = file.read_bytes().decode("utf-8", errors="replace")
        edits: list[Edit] = []
        for item in comparisons_in(source):
            plan = plan_fix(source, item) if fix else ""
            if isinstance(plan, Edit):
                if any(plan.start < edit.end and edit.start < plan.end for edit in edits):
                    plan = "comparison overlaps another rewrite"
                else:
                    edits.append(plan)
                    continue
            line_start = source.rfind("\n", 0, item.start) + 1
            line_end = source.find("\n", item.start)
            line = source.count("\n", 0, item.start) + 1
            column = len(source[line_start:item.start].encode("utf-16-le")) // 2 + 1
            snippet = source[line_start:line_end if line_end >= 0 else len(source)].strip().lstrip("\ufeff")
            location = display_path(file).replace(os.sep, "/")
            entry = f"{location}:{line}:{column}: '{item.operator}' should read left-to-right -- {snippet}"
            manual.append(f"{entry}\n    ({plan})" if fix else entry)
        if edits:
            file.write_bytes(apply_edits(source, edits).encode("utf-8"))
            fixed += len(edits)

    if fix:
        print(f"[{NAME}] rewrote {fixed} comparison(s) across {len(files)} file(s).")
    if manual:
        print(f"[{NAME}] {len(manual)} comparison(s) do not read left-to-right. "
              "Use only '<' and '<=': swap the operands, not the meaning (issue #51).", file=sys.stderr)
        for entry in manual:
            print(f"  {entry}", file=sys.stderr)
        return 1
    if not files:
        return 1
    if "--verbose" in args:
        print(f"[{NAME}] {len(files)} file(s) clean.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
