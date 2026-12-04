"""Report empty or redundant comments that annotate a C# source line (#255).

Treat a literal as part of the statement it belongs to. The scanner skips
comments inside interpolation holes and uses the surrounding source line as
the annotation target for comments outside the literal.
"""

from __future__ import annotations

import re
from bisect import bisect_right
from collections.abc import Iterator
from dataclasses import dataclass
from typing import Literal

from csharp_production_scan import run_cs_scan
from lint_braced_bodies import consume_literal

STOPWORDS = frozenset(
    "the a an of to for and or is are be been was were in on at by with from as that this these those it its if when while not no new "
    "get gets got set sets set's setting returning return returns current value values flag flags use uses using used uses' we our out into per only all any each every "
    "before after during under over via than then so because but also more less most least own has have had do does did done can cannot may might must "
    "should would will shall need needs up down back again once twice one two first last both either neither none here there where which who whose what why how "
    "whether about above below between through against without within along across behind beyond plus vs eg ie etc itself they them their "
    "let make makes made take takes taken give gives given keep keeps kept put puts call calls called add adds added run runs ran "
    "line lines item items entry entries element elements field fields member members method methods property properties type types class classes "
    "case cases true false null empty default defaults other others another same different instead rather just even still yet already always never "
    "todo fixme hack xxx note "
    "summary param paramref see cref returns remarks inheritdoc typeparam list description term example code c"
    .split()
)

ANNOTATION_WINDOW_LINES = 3
ALLOW_MARKER = "minimal-comments:allow:"
DOC_CONTINUATION = re.compile(r"\n[ \t]*///")
CODE_WORD = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")
CONTENT_WORD = re.compile(r"[a-z0-9]+")
IDENTIFIER_BOUNDARY = re.compile(r"([a-z0-9])([A-Z])")
ACRONYM_BOUNDARY = re.compile(r"([A-Z]+)([A-Z][a-z])")
COMPLEXITY_NOTE = re.compile(r"\bO\([^)]*\)", re.ASCII)
SCAN_TOKEN = re.compile(
    r"""(?P<pragma>^[ \t]*\ufeff?[ \t]*#[ \t]*pragma\b)|//|/\*|["'@$]""",
    re.MULTILINE,
)


@dataclass(frozen=True)
class Comment:
    kind: Literal["line", "block", "doc"]
    start: int
    end: int
    text: str


def line_end(source: str, start: int) -> int:
    end = source.find("\n", start)
    return len(source) if end == -1 else end


def comments(source: str) -> Iterator[Comment]:
    cursor = 0
    while match := SCAN_TOKEN.search(source, cursor):
        start = match.start()
        cursor = match.end()
        if match["pragma"] is not None:
            cursor = line_end(source, cursor)
        elif match[0] == "/*":
            close = source.find("*/", cursor)
            cursor = len(source) if close == -1 else close + 2
            end = len(source) if close == -1 else close
            yield Comment("block", start, cursor, source[start + 2:end])
        elif source.startswith("///", start):
            parts = []
            body = start + 3
            while True:
                cursor = line_end(source, body)
                parts.append(source[body:cursor].removesuffix("\r"))
                continuation = DOC_CONTINUATION.match(source, cursor)
                if continuation is None:
                    break
                body = continuation.end()
            yield Comment("doc", start, cursor, " ".join(parts))
        elif match[0] == "//":
            cursor = line_end(source, cursor)
            yield Comment("line", start, cursor, source[start + 2:cursor].removesuffix("\r"))
        elif literal := consume_literal(source, start):
            cursor = literal.end


def identifier_parts(word: str) -> list[str]:
    word = IDENTIFIER_BOUNDARY.sub(r"\1 \2", word)
    return CONTENT_WORD.findall(ACRONYM_BOUNDARY.sub(r"\1 \2", word).lower())


def code_words(line: str) -> set[str]:
    words: set[str] = set()
    for word in CODE_WORD.findall(line):
        words.add(word.lower())
        words.update(identifier_parts(word))
    return words


def diagnostic_reason(comment: Comment, code: str) -> str | None:
    content = comment.text.strip()
    if comment.kind == "line" and content.startswith(ALLOW_MARKER):
        if content[len(ALLOW_MARKER):].strip():
            return None
        content = ""

    words = {word for word in CONTENT_WORD.findall(content.lower()) if 1 < len(word) and word not in STOPWORDS}
    if not words:
        if comment.kind == "doc" or COMPLEXITY_NOTE.search(content):
            return None
        return "carries no content; delete it or say what only the code cannot"
    if words <= code_words(code):
        return "restates the code it annotates; delete it or write the why the code cannot say"
    return None


def minimal_comment_diagnostics(source: str) -> Iterator[tuple[int, str]]:
    line_starts = [0, *(newline.end() for newline in re.finditer("\n", source))]
    lines = source.split("\n")
    for comment in comments(source):
        line = bisect_right(line_starts, comment.start) - 1
        prefix = source[line_starts[line]:comment.start].strip()
        if prefix:
            target, code = line, prefix
        else:
            end_line = bisect_right(line_starts, comment.end) - 1
            for target in range(end_line, min(len(lines), end_line + ANNOTATION_WINDOW_LINES + 1)):
                code = lines[target].strip()
                if code and not code.startswith(("//", "/*", "*")):
                    break
            else:
                continue
        reason = diagnostic_reason(comment, code)
        if reason is not None:
            preview = comment.text.strip()
            if 80 < len(preview):
                preview = preview[:77] + "..."
            yield line + 1, f"{reason} ({comment.kind} comment over line {target + 1}): {preview}"


if __name__ == "__main__":
    raise SystemExit(run_cs_scan(
        "minimal-comments",
        "MINIMAL_COMMENT_ROOTS",
        ("Runtime", "Editor", "Tests", "Generator~"),
        minimal_comment_diagnostics,
    ))
