r"""C# braced-body linter (context.md rule 3, issue #325, #220 typed python).

Enforces one rule over the C# files under the scan roots:

1. No expression-bodied members and no expression lambdas. Every method,
   property, accessor, constructor, operator, local function, and lambda is
   written with a braced body. Switch expression arms keep their required
   `=>` - there is no braced spelling for an arm.

A `=>` body hides its return behind punctuation, reads as one expression
where a statement block would show the flow, and can change callback overload
selection when rewritten later, so the rule is absolute. The scan is a token
walk, not a grep, because fixture and sample sources embed C# inside string
literals: strings, verbatim and interpolated literals (whose holes are
tokenized in place), raw strings, char literals, comments, and preprocessor
lines never reach the analysis. One pass classifies every arrow:

  * an arrow immediately followed by `{` is a braced lambda body: legal. No
    legal C# expression starts with `{`, so every other arrow is either an
    arm or a violation.
  * a `{` whose previous token spells `switch` opens a switch-expression
    body; its arrows at the entry paren depth are arms. A statement
    `switch (x) { ... }` holds no arms and its brace follows `)`, so its
    arrows stay ordinary code.
  * an arrow deeper than the entry paren depth inside a switch body sits in
    an arm's expression - `1 => Pick(() => 2)` - and is an ordinary lambda:
    flagged.

Accepted blind spot, per the family's false-negative policy: an arm whose
whole expression is an unbraced lambda without intervening parentheses
(`1 => x => x`) sits at arm depth and stays silent. It costs a conversion,
not a broken verdict.

Per-file counts match a Roslyn ground-truth scan of the tree exactly
(1,160 = 1,160 across 258 tracked files on the stage-1 base commit), which
pins the tokenizer against the real C# the repository ships.

Default roots cover the directories the #325 migration has already
converted; each migration stage widens them, and the final stage spans the
tree. Override with BRACED_BODIES_ROOTS (os.pathsep-delimited absolute or
repository-relative paths).

Messages use the [braced-bodies] prefix.

No --fix by design: converting a body is a per-site edit (a constructor body
is not a `return`, a `ref` return needs `ref` again), and a wrong rewrite
changes semantics.

Entry points:
- pre-commit hook `braced-bodies-lint` (uv run --project tooling~ python ...)
- the preflight `lint-braced-bodies` gate and CI's csharp-lints job
- the contract test suite next to it (test_lint_braced_bodies.py)
"""

from __future__ import annotations

import argparse
import os
import sys
from dataclasses import dataclass
from pathlib import Path

DEFAULT_SCAN_ROOTS: tuple[str, ...] = (
    "Runtime/Helper",
    "Runtime/DataStructures",
    "Runtime/Extensions",
)

# Longest-match first, matching lint-comparison-direction.mjs: `=>` must win over `=`,
# and `>>=` must never lex as one token that hides an arrow.
_PUNCTUATORS: tuple[str, ...] = (
    "??=",
    "...",
    "=>",
    "==",
    "!=",
    "&&",
    "||",
    "??",
    "?.",
    "?[",
    "++",
    "--",
    "+=",
    "-=",
    "*=",
    "/=",
    "%=",
    "&=",
    "|=",
    "^=",
    "->",
    "::",
)

_IDENT_CHARACTERS = frozenset(
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_"
)


@dataclass(frozen=True)
class Token:
    """One lexical token; `kind` is `ident`, `punct`, or `other`."""

    kind: str
    text: str
    start: int


@dataclass(frozen=True)
class Literal:
    """A consumed string or char literal: its exclusive end and its holes."""

    end: int
    holes: tuple[tuple[int, int], ...]


@dataclass(frozen=True)
class BraceContext:
    """One open `{`: whether it is a switch-expression body, and the paren
    depth it was opened at (its arms live there)."""

    switch_body: bool
    switch_paren_depth: int


@dataclass(frozen=True)
class Violation:
    """One `=>` that starts an expression body, reported at the arrow."""

    line: int
    column: int


def consume_literal(text: str, start: int) -> Literal | None:
    """Consume a string or char literal starting at `start`; None when the
    quote opens nothing (or is unterminated on its line, like the .mjs
    tokenizer this ports - swallowing the rest of the file would hide every
    later arrow)."""
    index = start
    interpolated = False
    verbatim = False
    while index < len(text) and text[index] in ("@", "$"):
        if text[index] == "$":
            interpolated = True
        else:
            verbatim = True
        index += 1

    if index >= len(text):
        return None
    quote = text[index]
    if quote not in ('"', "'"):
        return None

    # Raw string literal: the opening fence's length sets the closing fence's length.
    if quote == '"' and text.startswith('"""', index):
        fence = 0
        while index + fence < len(text) and text[index + fence] == '"':
            fence += 1
        found = text.find('"' * fence, index + fence)
        end = len(text) if found < 0 else found + fence
        return Literal(end=end, holes=())

    index += 1
    holes: list[tuple[int, int]] = []
    while index < len(text):
        character = text[index]
        if verbatim and character == quote and index + 1 < len(text) and text[index + 1] == quote:
            index += 2
            continue
        if not verbatim and character == "\\":
            index += 2
            continue
        if interpolated and character == "{":
            if index + 1 < len(text) and text[index + 1] == "{":
                index += 2
                continue
            hole_start = index + 1
            depth = 1
            index += 1
            while index < len(text) and 0 < depth:
                # Holes live inside the literal, so (for non-verbatim literals) the
                # literal's escape rules still apply inside them: `\\` and `\\"` must be
                # consumed as data before the quote check, or an escaped quote inside a
                # hole starts a phantom nested literal that swallows the rest of the file.
                if not verbatim and text[index] == "\\":
                    index += 2
                    continue
                if text[index] == "{":
                    depth += 1
                elif text[index] == "}":
                    depth -= 1
                    if depth == 0:
                        break
                elif text[index] in ('"', "'"):
                    nested = consume_literal(text, index)
                    if nested is not None:
                        index = nested.end
                        continue
                index += 1
            holes.append((hole_start, index))
            index += 1
            continue
        if character == quote:
            return Literal(end=index + 1, holes=tuple(holes))
        if not verbatim and character == "\n":
            return None
        index += 1
    return Literal(end=index, holes=tuple(holes))


def _consume_preprocessor(text: str, index: int) -> int | None:
    """The exclusive end of a preprocessor directive's line, or None when the
    `#` is not a directive: a directive is a `#` with nothing but whitespace
    before it on its line (a mid-line `#` - a format specifier inside an
    interpolation hole, say - is code and lexes onward, like the .mjs
    tokenizer this ports)."""
    line_start = text.rfind("\n", 0, index) + 1
    if text[line_start:index].strip() != "":
        return None
    end = text.find("\n", index)
    return len(text) if end < 0 else end


def tokenize(text: str) -> list[Token]:
    """One left-to-right pass. Literals and comments become `other` spans;
    interpolated holes are tokenized in place before their literal."""
    tokens: list[Token] = []
    index = 0
    length = len(text)
    while index < length:
        character = text[index]
        if character in (" ", "\t", "\n", "\r", "\f", "\v"):
            index += 1
            continue

        if character == "#":
            directive_end = _consume_preprocessor(text, index)
            if directive_end is not None:
                index = directive_end
                continue

        if character == "/" and index + 1 < length and text[index + 1] == "/":
            end = text.find("\n", index)
            index = length if end < 0 else end
            continue

        if character == "/" and index + 1 < length and text[index + 1] == "*":
            end = text.find("*/", index + 2)
            index = length if end < 0 else end + 2
            continue

        if character in ('"', "'", "@", "$"):
            literal = consume_literal(text, index)
            if literal is not None:
                for hole_start, hole_end in literal.holes:
                    tokens.extend(tokenize(text[hole_start:hole_end]))
                tokens.append(Token(kind="other", text=text[index:literal.end], start=index))
                index = literal.end
                continue

        if character.isalpha() or character == "_" or (
            character == "@" and index + 1 < length and text[index + 1] in _IDENT_CHARACTERS
        ):
            word_start = index + 1 if character == "@" else index
            word_end = word_start
            while word_end < length and text[word_end] in _IDENT_CHARACTERS:
                word_end += 1
            tokens.append(Token(kind="ident", text=text[word_start:word_end], start=index))
            index = word_end
            continue

        if character.isdigit():
            word_end = index + 1
            while word_end < length and (
                text[word_end] in _IDENT_CHARACTERS or text[word_end] == "."
            ):
                if text[word_end] == "." and (
                    word_end + 1 >= length or not text[word_end + 1].isdigit()
                ):
                    break
                word_end += 1
            tokens.append(Token(kind="other", text=text[index:word_end], start=index))
            index = word_end
            continue

        punctuator = next(
            (candidate for candidate in _PUNCTUATORS if text.startswith(candidate, index)),
            None,
        )
        if punctuator is not None:
            tokens.append(Token(kind="punct", text=punctuator, start=index))
            index += len(punctuator)
            continue

        tokens.append(Token(kind="punct", text=character, start=index))
        index += 1
    return tokens


def expression_body_violations(text: str) -> list[Violation]:
    """Every `=>` that is neither a braced lambda body nor a switch arm at
    its entry paren depth starts an expression body."""
    tokens = tokenize(text)
    violations: list[Violation] = []
    braces: list[BraceContext] = []
    paren_depth = 0
    for index, token in enumerate(tokens):
        if token.kind != "punct":
            continue
        if token.text == "{":
            previous = tokens[index - 1] if index > 0 else None
            braces.append(
                BraceContext(
                    switch_body=previous is not None and previous.text == "switch",
                    switch_paren_depth=paren_depth,
                )
            )
            continue
        if token.text == "}":
            if braces:
                braces.pop()
            continue
        if token.text == "(":
            paren_depth += 1
            continue
        if token.text == ")":
            paren_depth = max(0, paren_depth - 1)
            continue
        if token.text != "=>":
            continue
        following = tokens[index + 1] if index + 1 < len(tokens) else None
        if following is not None and following.text == "{":
            continue
        innermost = braces[-1] if braces else None
        if (
            innermost is not None
            and innermost.switch_body
            and paren_depth == innermost.switch_paren_depth
        ):
            continue
        line = text.count("\n", 0, token.start) + 1
        column = token.start - (text.rfind("\n", 0, token.start) + 1) + 1
        violations.append(Violation(line=line, column=column))
    return violations


def scan_roots() -> list[Path]:
    """Roots from BRACED_BODIES_ROOTS, else the converted directories."""
    configured = os.environ.get("BRACED_BODIES_ROOTS", "")
    parts = [part for part in configured.split(os.pathsep) if part]
    if parts:
        return [Path(part) for part in parts]
    return [Path(part) for part in DEFAULT_SCAN_ROOTS]


def collect_cs_files(root: Path) -> list[Path]:
    """Every .cs file under `root`, sorted, skipping build output."""
    if not root.is_dir():
        return []
    out: list[Path] = []
    for directory, subdirectories, files in os.walk(root):
        subdirectories[:] = sorted(
            name for name in subdirectories if name not in ("obj", "bin", "node_modules")
        )
        for name in sorted(files):
            if name.endswith(".cs"):
                out.append(Path(directory) / name)
    return out


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Lint braced C# bodies (rule 3, issue #325).")
    parser.add_argument(
        "--verbose",
        action="store_true",
        help="print the file count even when the scan is clean",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    repo_root = Path(__file__).resolve().parent.parent.parent
    roots = [root if root.is_absolute() else repo_root / root for root in scan_roots()]
    files = sorted({path for root in roots for path in collect_cs_files(root)})

    manual: list[str] = []
    for path in files:
        text = path.read_text(encoding="utf-8")
        lines = text.split("\n")
        for violation in expression_body_violations(text):
            line = lines[violation.line - 1] if violation.line - 1 < len(lines) else ""
            relative = (
                path.relative_to(repo_root).as_posix()
                if path.is_relative_to(repo_root)
                else path.as_posix()
            )
            manual.append(
                f"{relative}:{violation.line}:{violation.column}: "
                f"'=>' starts an expression body -- {line.strip()}"
            )

    if manual:
        print(
            f"[braced-bodies] {len(manual)} expression body(ies). Write a braced body: "
            "'{ get { return x; } }', 'void F() { Do(); }', 'x => { return x; }' "
            "(context.md rule 3, issue #325). No --fix by design.",
            file=sys.stderr,
        )
        for entry in manual:
            print(f"  {entry}", file=sys.stderr)
        return 1

    if not files:
        # A walk that matched nothing is the absence of a measurement rather than a pass: a
        # renamed source root, a moved tree, or a walk that stopped descending all reach
        # this line. Reported whatever the verbosity, because a silent zero is the defect.
        roots_text = ", ".join(str(root) for root in roots)
        print(
            f"[braced-bodies] no C# files were found under {roots_text}, so this run checked nothing.",
            file=sys.stderr,
        )
        return 1

    if args.verbose:
        print(f"[braced-bodies] {len(files)} file(s) clean.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
