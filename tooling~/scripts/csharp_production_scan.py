"""Scan production C# files and preserve positions while masking non-code text."""

from __future__ import annotations

import os
import re
import sys
from collections.abc import Callable, Iterator
from pathlib import Path

from lint_braced_bodies import consume_literal

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_ROOTS = ("Runtime", "Editor")
SKIP_DIRECTORIES = {"bin", "obj", "node_modules"}
CSHARP_NEWLINE = re.compile(r"\r\n|[\r\n\u0085\u2028\u2029]")
NON_NEWLINE = re.compile(r"[^\n]")


def mask_non_code(text: str, *, line_comments: dict[int, str] | None = None) -> str:
    """Keep line breaks and recursively mask comments and literal text."""
    return _mask_non_code(text, line_comments, 0)


def _mask_non_code(text: str, line_comments: dict[int, str] | None, offset: int) -> str:
    chunks: list[str] = []
    cursor = 0
    index = 0
    while index < len(text):
        if text.startswith("//", index):
            newline = text.find("\n", index)
            end = len(text) if newline == -1 else newline
            if line_comments is not None:
                line_comments[offset + index] = text[index + 2:end]
            holes: tuple[tuple[int, int], ...] = ()
        elif text.startswith("/*", index):
            close = text.find("*/", index + 2)
            end = len(text) if close == -1 else close + 2
            holes = ()
        else:
            literal = consume_literal(text, index) if text[index] in "\"'@$" else None
            if literal is None:
                index += 1
                continue
            end = literal.end
            holes = literal.holes

        chunks.append(text[cursor:index])
        cursor = index
        for start, stop in holes:
            chunks.append(NON_NEWLINE.sub(" ", text[cursor:start]))
            chunks.append(_mask_non_code(text[start:stop], line_comments, offset + start))
            cursor = stop
        chunks.append(NON_NEWLINE.sub(" ", text[cursor:end]))
        cursor = index = end

    chunks.append(text[cursor:])
    return "".join(chunks)


def scan_cs_files(root: Path) -> Iterator[Path]:
    with os.scandir(root) as entries:
        ordered = sorted(entries, key=lambda entry: entry.name)
    for entry in ordered:
        if entry.is_dir(follow_symlinks=False):
            if entry.name not in SKIP_DIRECTORIES:
                yield from scan_cs_files(Path(entry.path))
        elif entry.name.endswith(".cs"):
            yield Path(entry.path)


def run_production_scan(
    name: str, roots_variable: str, diagnostic: str, violations: Callable[[str], Iterator[tuple[int, str]]]
) -> int:
    def diagnostics(source: str) -> Iterator[tuple[int, str]]:
        for line, detail in violations(source):
            yield line, f"{diagnostic}: {detail}"

    return run_cs_scan(name, roots_variable, DEFAULT_ROOTS, diagnostics)


def collect_cs_files(name: str, roots_variable: str, default_roots: tuple[str, ...]) -> list[Path]:
    configured = os.environ.get(roots_variable)
    roots = [part for part in configured.split(os.pathsep) if part] if configured else default_roots
    files: list[Path] = []
    for path in roots:
        root = Path(os.path.abspath(REPO_ROOT / path))
        if root.exists():
            files.extend(scan_cs_files(root))

    if not files:
        print(
            f"[{name}] ERROR: no C# files were found under {', '.join(roots)}, "
            "so this run checked nothing. A scan that matched nothing is the absence "
            "of a measurement, not a pass.",
            file=sys.stderr,
        )
    return files


def display_path(file: Path) -> str:
    try:
        return os.path.relpath(file, REPO_ROOT)
    except ValueError:  # Windows paths on different drives have no relative form.
        return str(file)


def run_cs_scan(
    name: str,
    roots_variable: str,
    default_roots: tuple[str, ...],
    diagnostics: Callable[[str], Iterator[tuple[int, str]]],
) -> int:
    files = collect_cs_files(name, roots_variable, default_roots)
    if not files:
        return 1

    failed = False
    for file in files:
        source = file.read_bytes().decode("utf-8-sig", errors="replace")
        for number, message in diagnostics(source):
            print(f"{display_path(file)}:{number}: {message}", file=sys.stderr)
            failed = True

    print(f"[{name}] {len(files)} file(s) scanned")
    return int(failed)
