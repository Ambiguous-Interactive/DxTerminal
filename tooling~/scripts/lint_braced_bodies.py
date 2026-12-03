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
    body. Within it, at the entry paren depth, the first arrow after each
    arm separator is the arm - a pattern never holds two arrows - and a
    later arrow there is a lambda inside the arm's expression (`1 => x => x`),
    which is flagged. Arrows deeper than the entry paren depth sit inside an
    arm's expression too (`1 => Pick(() => 2)`) and are flagged. A statement
    `switch (x) { ... }` holds no arms and its brace follows `)`, so its
    arrows stay ordinary code.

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
    "Samples~",
    "Runtime/Extensions",
    "Runtime/CommandTerminal/Backend",
    "Runtime/CommandTerminal/UI",
    "Runtime/CommandTerminal/Input",
    "Runtime/CommandTerminal/Persistence",
    "Runtime/CommandTerminal/Themes",
    "Editor",
    "Tests/Runtime",
    "Tests/Editor/BorrowedCommandArgumentsTests.cs",
    "Tests/Editor/BuiltinCommandsTests.cs",
    "Tests/Editor/CommandArgTests.cs",
    "Tests/Editor/CommandCatalogTests.cs",
    "Tests/Editor/CommandCompletionTests.cs",
    "Tests/Editor/CommandDiscoveryInclusionTests.cs",
    "Tests/Editor/CommandDiscoveryProviderTests.cs",
    "Tests/Editor/CommandDiscoveryScalingTests.cs",
    "Tests/Editor/CommandLogConcurrencyTests.cs",
    "Tests/Editor/CommandLogTests.cs",
    "Tests/Editor/CommandReflectionBindingTests.cs",
    "Tests/Editor/CommandRegistrationDefaultsTests.cs",
    "Tests/Editor/CommandShellDeferredRegistrationTests.cs",
    "Tests/Editor/LogWindowCacheTests.cs",
    "Tests/Editor/TerminalSessionTests.cs",
    "Tests/Editor/TerminalWatchesModelTests.cs",
    "Tests/Editor/TypedCommandRegistrationTests.cs",
    "Tests/Editor/ValueEqualityTests.cs",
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
# Identifier entry characters. ASCII-only, matching the .mjs tokenizer this ports: a
# Unicode letter (`class Café`) falls through to single-character punctuation and the
# scan advances, so the arrow analysis never stalls on it and never loses its place.
_IDENT_START = frozenset("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_")

# Punctuation allowed inside a type-argument list, matching the comparison-direction
# linter's TYPE_ARGUMENT_PUNCTUATION set.
_TYPE_ARGUMENT_PUNCTUATION = frozenset((".", ",", "?", "[", "]", "*", "::", "(", ")"))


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
    """One open `{`: whether it is a switch-expression body, the paren depth
    it was opened at (its arms live there), and whether an arm expression is
    in progress (its first arrow was the arm; a later arrow at the entry
    depth is a lambda inside that arm's expression)."""

    switch_body: bool
    switch_paren_depth: int
    arm_in_progress: bool = False


@dataclass(frozen=True)
class Violation:
    """One `=>` that starts an expression body, reported at the arrow."""

    line: int
    column: int


def _skip_line_comment(text: str, index: int) -> int:
    end = text.find("\n", index)
    return len(text) if end < 0 else end


def _skip_block_comment(text: str, index: int) -> int:
    end = text.find("*/", index + 2)
    return len(text) if end < 0 else end + 2


def _scan_hole(
    text: str,
    index: int,
    delimiter: int,
    verbatim_escapes: bool,
) -> tuple[int, int | None]:
    """Scan one interpolation hole from just after its opening delimiter run.
    Returns the index of the matching closing brace run and the index where
    format text begins (None when the whole hole is expression; the hole span
    excludes both delimiters, matching the .mjs tokenizer this ports). Braces
    only count when they form a delimiter-sized run - smaller runs are
    literal text in raw interpolated literals, where `$` plus a triple-quote
    fence delimits holes with braces matching the dollar count. Holes are
    code, so the scanner skips line and block comments whole (a closing
    brace inside one is data, not a boundary) and consumes nested literals.

    Past the expression, a hole carries format text: the first top-level `:`
    that no pending ternary claims, or a top-level alignment comma, starts
    it. Format text is data - `{value:=>}` holds no lambda - so from there
    only a delimiter-sized closing brace run ends the hole. Ternary colons
    claim their `?` first, and anything inside parentheses or brackets stays
    expression, so named-argument and ternary colons never trigger the
    format mode."""
    depth = 1
    group = 0
    ternaries = 0
    in_format = False
    format_start: int | None = None
    length = len(text)
    while index < length:
        character = text[index]
        if in_format:
            # Format text is literal except the closing delimiter; doubled or
            # longer brace runs are escapes, not boundaries.
            if character == "}":
                run = index
                while run < length and text[run] == "}":
                    run += 1
                if run - index == delimiter and depth == 1:
                    return index, format_start
                index = run
                continue
            index += 1
            continue
        if verbatim_escapes and character == "\\":
            index += 2
            continue
        if character == "/" and index + 1 < length and text[index + 1] == "/":
            index = _skip_line_comment(text, index)
            continue
        if character == "/" and index + 1 < length and text[index + 1] == "*":
            index = _skip_block_comment(text, index)
            continue
        if character in ("(", "["):
            group += 1
            index += 1
            continue
        if character in (")", "]"):
            group = max(0, group - 1)
            index += 1
            continue
        if character == "?":
            # `?.`, `?[` and `??` are operators, not ternary openers; a bare `?`
            # at the hole's top level opens a ternary whose colon stays
            # expression instead of starting format text.
            if (
                index + 1 < length
                and text[index + 1] in (".", "?", "[")
            ):
                index += 2
                continue
            index += 1
            if group == 0 and depth == 1:
                ternaries += 1
            continue
        if character == ":":
            index += 1
            if group == 0 and depth == 1:
                if ternaries > 0:
                    ternaries -= 1
                else:
                    in_format = True
                    format_start = index
            continue
        if character == ",":
            index += 1
            if group == 0 and depth == 1:
                in_format = True
                format_start = index
            continue
        if character == "{":
            run = index
            while run < length and text[run] == "{":
                run += 1
            if run - index == delimiter:
                depth += 1
            index = run
            continue
        if character == "}":
            run = index
            while run < length and text[run] == "}":
                run += 1
            # Delimiter-sized chunks close one brace group each; a longer run
            # (`}}` after an anonymous type inside the hole) holds separate
            # closes, and any remainder below a full chunk is literal text.
            if run - index >= delimiter:
                chunk = index
                while chunk + delimiter <= run:
                    depth -= 1
                    if depth == 0:
                        return chunk, format_start
                    chunk += delimiter
            index = run
            continue
        if character in ('"', "'"):
            nested = consume_literal(text, index)
            if nested is not None:
                index = nested.end
                continue
        index += 1
    return index, format_start


def _consume_raw_holes(
    text: str,
    body_start: int,
    fence: int,
    dollar_order: int,
) -> tuple[tuple[int, int], ...]:
    """Holes of a raw interpolated literal, scanned before the closing fence
    is looked for: the `$` count is the delimiter brace count - one `$`
    before a triple-quote fence delimits holes with single braces, two `$`
    with doubled braces. A quote run of fence length outside a hole closes
    the literal; inside hole code the scanner consumed quotes as nested
    literals first."""
    delimiter = dollar_order
    holes: list[tuple[int, int]] = []
    index = body_start
    length = len(text)
    while index < length:
        character = text[index]
        if character == "{":
            run = index
            while run < length and text[run] == "{":
                run += 1
            if run - index >= delimiter:
                # Runs longer than the dollar count group from inside to outside
                # (the C# reference): the innermost `delimiter` braces are the
                # hole delimiter and every outer brace is verbatim text, so the
                # span starts after the whole run.
                hole_start = run
                close, format_start = _scan_hole(text, run, delimiter, verbatim_escapes=False)
                holes.append((hole_start, format_start if format_start is not None else close))
                index = length if close >= length else close + delimiter
                continue
            index = run
            continue
        if character == '"':
            run = index
            while run < length and text[run] == '"':
                run += 1
            if run - index >= fence:
                break
            index = run
            continue
        index += 1
    return tuple(holes)


def consume_literal(text: str, start: int) -> Literal | None:
    """Consume a string or char literal starting at `start`; None when the
    quote opens nothing (or is unterminated on its line, like the .mjs
    tokenizer this ports - swallowing the rest of the file would hide every
    later arrow). Interpolated literals - `$` before a quote or before a
    triple-quote fence - record their holes so the caller tokenizes the code
    inside them; the raw branch scans them too, which the .mjs tokenizer it
    ports does not."""
    index = start
    interpolated = False
    verbatim = False
    dollar_order = 0
    while index < len(text) and text[index] in ("@", "$"):
        if text[index] == "$":
            interpolated = True
            dollar_order += 1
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
        raw_holes = _consume_raw_holes(text, index + fence, fence, dollar_order) if interpolated else ()
        body_end = max(index + fence, max((hole_end for _, hole_end in raw_holes), default=0))
        found = text.find('"' * fence, body_end)
        end = len(text) if found < 0 else found + fence
        return Literal(end=end, holes=raw_holes)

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
            close, format_start = _scan_hole(text, index + 1, 1, verbatim_escapes=not verbatim)
            holes.append((hole_start, format_start if format_start is not None else close))
            index = close + 1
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


def tokenize(text: str, offset: int = 0) -> list[Token]:
    """One left-to-right pass. Literals and comments become `other` spans;
    interpolated holes are tokenized in place before their literal, with
    their tokens' `start` moved by `offset` so violation positions read
    against the whole file, not the hole substring."""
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
                    tokens.extend(tokenize(text[hole_start:hole_end], offset=offset + hole_start))
                tokens.append(Token(kind="other", text=text[index:literal.end], start=index + offset))
                index = literal.end
                continue

        if character in _IDENT_START or (
            character == "@" and index + 1 < length and text[index + 1] in _IDENT_CHARACTERS
        ):
            word_start = index + 1 if character == "@" else index
            word_end = word_start
            while word_end < length and text[word_end] in _IDENT_CHARACTERS:
                word_end += 1
            tokens.append(Token(kind="ident", text=text[word_start:word_end], start=index + offset))
            index = word_end
            continue

        if character in "0123456789":
            word_end = index + 1
            while word_end < length and (
                text[word_end] in _IDENT_CHARACTERS or text[word_end] == "."
            ):
                if text[word_end] == "." and (
                    word_end + 1 >= length or not text[word_end + 1].isdigit()
                ):
                    break
                word_end += 1
            tokens.append(Token(kind="other", text=text[index:word_end], start=index + offset))
            index = word_end
            continue

        punctuator = next(
            (candidate for candidate in _PUNCTUATORS if text.startswith(candidate, index)),
            None,
        )
        if punctuator is not None:
            tokens.append(Token(kind="punct", text=punctuator, start=index + offset))
            index += len(punctuator)
            continue

        tokens.append(Token(kind="punct", text=character, start=index + offset))
        index += 1
    return tokens


def mark_generics(tokens: list[Token]) -> set[int]:
    """Indexes of the angle tokens that open or close type-argument lists,
    ported from the comparison-direction linter's markGenerics: a `<` after an
    identifier scans forward over identifier/keyword/punctuation-only tokens
    (with balanced parentheses) and is a generic only when a matching `>` ends
    it. Deliberately permissive toward 'this looks like a generic' - reading a
    comparison as a generic costs a conversion, never a broken verdict - which
    is exactly the error direction an arm-boundary read of the same comma can
    afford."""
    generic: set[int] = set()
    for index, token in enumerate(tokens):
        if token.kind != "punct" or token.text != "<" or index in generic:
            continue
        previous = tokens[index - 1] if index > 0 else None
        if previous is None or previous.kind != "ident":
            continue

        depth = 0
        group = 0
        matched = -1
        for scan in range(index, len(tokens)):
            inner = tokens[scan]
            if inner.kind == "punct" and inner.text == "<":
                depth += 1
                continue
            if inner.kind == "punct" and inner.text == ">":
                depth -= 1
                if depth == 0 and group == 0:
                    matched = scan
                if depth <= 0:
                    break
                continue
            if inner.kind == "punct" and inner.text == "(":
                group += 1
            elif inner.kind == "punct" and inner.text == ")":
                group -= 1
                # An unmatched `)` means the scan has left the expression that
                # opened it, so this `<` was a comparison: `if (a < b) M(c > d)`.
                if group < 0:
                    break
            if inner.kind == "punct" and inner.text not in _TYPE_ARGUMENT_PUNCTUATION:
                break
        if matched < 0:
            continue
        for close in range(index, matched + 1):
            if tokens[close].kind == "punct" and tokens[close].text in ("<", ">"):
                generic.add(close)
    return generic


def expression_body_violations(text: str) -> list[Violation]:
    """Every `=>` that is neither a braced lambda body nor a switch arm
    starts an expression body. Within a switch body at its entry grouping
    depth, the first arrow after each arm separator is the arm - patterns
    never hold two arrows - and a later arrow there is a lambda inside the
    arm's expression (`1 => x => x`), so it is flagged like any other."""
    tokens = tokenize(text)
    generic = mark_generics(tokens)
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
        if token.text == "<":
            if index in generic:
                paren_depth += 1
            continue
        if token.text == ">":
            if index in generic:
                paren_depth = max(0, paren_depth - 1)
            continue
        if token.text in ("(", "["):
            paren_depth += 1
            continue
        if token.text in (")", "]"):
            paren_depth = max(0, paren_depth - 1)
            continue
        if token.text == ",":
            innermost = braces[-1] if braces else None
            if (
                innermost is not None
                and innermost.switch_body
                and paren_depth == innermost.switch_paren_depth
            ):
                braces[-1] = (
                    BraceContext(
                        switch_body=True,
                        switch_paren_depth=innermost.switch_paren_depth,
                        arm_in_progress=False,
                    )
                )
            continue
        if token.text != "=>":
            continue
        following = tokens[index + 1] if index + 1 < len(tokens) else None
        if following is not None and following.text == "{":
            continue
        innermost = braces[-1] if braces else None
        if innermost is not None and innermost.switch_body:
            if paren_depth != innermost.switch_paren_depth:
                # An arrow deeper than the entry depth sits in an arm's expression:
                # `1 => Pick(() => 2)` - an ordinary lambda.
                pass
            elif not innermost.arm_in_progress:
                braces[-1] = BraceContext(
                    switch_body=True,
                    switch_paren_depth=innermost.switch_paren_depth,
                    arm_in_progress=True,
                )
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
    """Collect a validated C# file or walk a directory, skipping build output."""
    if root.is_file():
        return [root]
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
    missing = [root for root in roots if not root.is_dir() and not root.is_file()]
    if missing:
        # A configured root that does not exist shrinks the scan silently - exactly the
        # silent zero this linter refuses to report. A renamed tree fails loudly instead.
        missing_text = ", ".join(str(root) for root in missing)
        print(
            f"[braced-bodies] scan root(s) do not exist: {missing_text}. "
            "Fix BRACED_BODIES_ROOTS or the default roots.",
            file=sys.stderr,
        )
        return 1
    non_csharp = [root for root in roots if root.is_file() and root.suffix != ".cs"]
    if non_csharp:
        print(
            "[braced-bodies] file scan root(s) must end in .cs: "
            + ", ".join(str(root) for root in non_csharp),
            file=sys.stderr,
        )
        return 1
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
