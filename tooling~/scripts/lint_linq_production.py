"""Report LINQ imports and qualified calls in Runtime and Editor C# files."""

from __future__ import annotations

import os
import re
import sys
from collections.abc import Iterator
from pathlib import Path

from lint_braced_bodies import consume_literal

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_ROOTS = ("Runtime", "Editor")
SKIP_DIRECTORIES = {"bin", "obj", "node_modules"}
NON_NEWLINE = re.compile(r"[^\n]")
LINQ = re.compile(
    r"(?a:\b)using\s+System\s*\.\s*Linq(?a:\b)"
    r"|(?a:\b)System\s*\.\s*Linq\s*\."
    r"|(?a:\b)Enumerable\s*\.\s*(?a:\w+)"
)


def mask_non_code(text: str) -> str:
    """Keep line breaks and recursively mask comments and literal text."""
    chunks: list[str] = []
    cursor = 0
    index = 0
    while index < len(text):
        if text.startswith("//", index):
            newline = text.find("\n", index)
            end = len(text) if newline == -1 else newline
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
            chunks.append(mask_non_code(text[start:stop]))
            cursor = stop
        chunks.append(NON_NEWLINE.sub(" ", text[cursor:end]))
        cursor = index = end

    chunks.append(text[cursor:])
    return "".join(chunks)


def linq_violations(source: str) -> Iterator[tuple[int, str]]:
    for number, line in enumerate(mask_non_code(source).split("\n"), 1):
        if LINQ.search(line):
            yield number, line.strip()


def scan_cs_files(root: Path) -> Iterator[Path]:
    with os.scandir(root) as entries:
        ordered = sorted(entries, key=lambda entry: entry.name)
    for entry in ordered:
        if entry.is_dir(follow_symlinks=False):
            if entry.name not in SKIP_DIRECTORIES:
                yield from scan_cs_files(Path(entry.path))
        elif entry.name.endswith(".cs"):
            yield Path(entry.path)


def main() -> int:
    configured = os.environ.get("LINQ_PRODUCTION_ROOTS")
    roots = [part for part in configured.split(os.pathsep) if part] if configured else DEFAULT_ROOTS
    files: list[Path] = []
    for name in roots:
        root = Path(os.path.abspath(REPO_ROOT / name))
        if root.exists():
            files.extend(scan_cs_files(root))

    if not files:
        print(
            f"[linq-production] ERROR: no C# files were found under {', '.join(roots)}, "
            "so this run checked nothing. A scan that matched nothing is the absence "
            "of a measurement, not a pass.",
            file=sys.stderr,
        )
        return 1

    failed = False
    for file in files:
        source = file.read_bytes().decode("utf-8-sig", errors="replace")
        for number, line in linq_violations(source):
            try:
                display_path = os.path.relpath(file, REPO_ROOT)
            except ValueError:  # Windows paths on different drives have no relative form.
                display_path = str(file)
            print(f"{display_path}:{number}: LINQ in production code: {line}", file=sys.stderr)
            failed = True

    print(f"[linq-production] {len(files)} file(s) scanned")
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
