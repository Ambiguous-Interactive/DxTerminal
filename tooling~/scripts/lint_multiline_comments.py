"""Require block comments for consecutive comment-only lines and flag repeated blocks.

Skip complete C# literals, including interpolation holes, so the fixer leaves all
literal contents alone. Keep offsets into the original source when rewriting.
"""

from __future__ import annotations

import argparse
import re
import sys
from bisect import bisect_right
from codecs import BOM_UTF8
from dataclasses import dataclass
from itertools import pairwise

from csharp_production_scan import collect_cs_files, display_path
from lint_braced_bodies import consume_literal

NAME = "multiline-comments"
ROOTS_VARIABLE = "MULTILINE_COMMENT_ROOTS"
DEFAULT_ROOTS = ("Runtime", "Editor", "Tests", "Generator~")
NEWLINE = re.compile(r"\r\n|[\r\n\u0085\u2028\u2029]")
TOKEN_START = re.compile(r"""//|/\*|["'@$#]""")
SIGNIFICANT_WORD = re.compile(r"[a-z]{4,}")
INDENT = re.compile(r"[ \t]*")


@dataclass(frozen=True)
class LineComment:
    line: int
    line_start: int
    start: int
    end: int


@dataclass(frozen=True)
class BlockComment:
    line: int
    start: int
    end: int
    words: frozenset[str]


def scan(source: str) -> tuple[list[list[LineComment]], list[BlockComment]]:
    breaks = list(NEWLINE.finditer(source))
    line_starts = [0, *(match.end() for match in breaks)]
    # The shared literal scanner recognizes LF. Preserve offsets for the fixer.
    lexical_source = NEWLINE.sub(lambda match: " " * (len(match[0]) - 1) + "\n", source)
    runs: list[list[LineComment]] = []
    blocks: list[BlockComment] = []
    index = 0

    while (token := TOKEN_START.search(lexical_source, index)) is not None:
        start = token.start()
        index = token.end()
        line = bisect_right(line_starts, start)
        line_start = line_starts[line - 1]
        match token[0]:
            case "//":
                index = breaks[line - 1].start() if line <= len(breaks) else len(source)
                if not source[line_start:start].strip() and not source.startswith("///", start):
                    entry = LineComment(line, line_start, start, index)
                    if runs and runs[-1][-1].line + 1 == line:
                        runs[-1].append(entry)
                    else:
                        runs.append([entry])
            case "/*":
                close = source.find("*/", index)
                end = len(source) if close == -1 else close
                words = frozenset(SIGNIFICANT_WORD.findall(source[index:end].lower()))
                index = len(source) if close == -1 else close + 2
                blocks.append(BlockComment(line, start, index, words))
            case "#":
                if not source[line_start:start].strip():
                    index = breaks[line - 1].end() if line <= len(breaks) else len(source)
            case _:
                literal = consume_literal(lexical_source, start)
                if literal is not None:
                    index = literal.end

    return [run for run in runs if len(run) > 1], blocks


def duplicate_blocks(source: str, blocks: list[BlockComment]) -> list[tuple[int, int]]:
    duplicates: list[tuple[int, int]] = []
    for first, second in pairwise(blocks):
        if source[first.end:second.start].strip():
            continue
        shared = len(first.words & second.words)
        total = len(first.words) + len(second.words) - shared
        if shared * 2 > total:
            percentage = (shared * 200 + total) // (2 * total)
            duplicates.append((first.line, percentage))
    return duplicates


def plan_fix(source: str, run: list[LineComment]) -> tuple[int, int, str] | None:
    contents = [source[entry.start + 2:entry.end] for entry in run]
    if any("*/" in content for content in contents):
        return None

    first, last = run[0], run[-1]
    indent = INDENT.match(source, first.line_start)
    prefix = indent[0] if indent is not None else ""
    # Each run has at least two lines, so its first line has a terminator.
    eol = source[first.end:run[1].line_start]
    lines = [prefix + "/*"]
    for content in contents:
        trimmed = content.removeprefix(" ").rstrip(" \t")
        lines.append(prefix + "   " + trimmed if trimmed else "")
    lines.append(prefix + "*/")
    return first.line_start, last.end, eol.join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fix", action="store_true", help="convert safe runs into block comments")
    should_fix = parser.parse_args().fix
    files = collect_cs_files(NAME, ROOTS_VARIABLE, DEFAULT_ROOTS)
    if not files:
        return 1

    violations = 0
    converted = 0
    for file in files:
        raw = file.read_bytes()
        bom = BOM_UTF8 if raw.startswith(BOM_UTF8) else b""
        source = raw[len(bom):].decode("utf-8", errors="surrogateescape")
        relative = display_path(file)
        runs, blocks = scan(source)
        fixes: list[tuple[int, int, str]] = []
        for run in runs:
            fix = plan_fix(source, run) if should_fix else None
            if fix is None:
                violations += 1
                print(f"{relative}:{run[0].line}: {len(run)} stacked // comment lines", file=sys.stderr)
            else:
                fixes.append(fix)

        if fixes:
            for start, end, replacement in reversed(fixes):
                source = source[:start] + replacement + source[end:]
            file.write_bytes(bom + source.encode("utf-8", errors="surrogateescape"))
            converted += len(fixes)
            # Conversion can create a new adjacent pair.
            _, blocks = scan(source)

        for line, percentage in duplicate_blocks(source, blocks):
            violations += 1
            print(
                f"{relative}:{line}: two block comments restate each other ({percentage}% shared words); "
                "delete the stale one instead of adding a second",
                file=sys.stderr,
            )

    if should_fix:
        print(f"[{NAME}] converted {converted} comment run(s) to block comments")
    else:
        print(f"[{NAME}] {len(files)} file(s) scanned")
    return int(violations > 0)


if __name__ == "__main__":
    sys.exit(main())
