"""Validate pull request copy against the repository's simple-writing rules."""

from __future__ import annotations

import json
import re
import sys
from collections.abc import Sequence
from pathlib import Path

DISCLOSURE_LINE = "DISCLOSURE: LLM-GENERATED TEXT"
SECTION_NAMES = ("Why", "What", "How we know")
SECTION_MARKER = re.compile(r"\*\*([^\n\r\u2028\u2029]+?):\*\*")
SUMMARY_START = "<!-- CURSOR_SUMMARY -->"
SUMMARY_END = "<!-- /CURSOR_SUMMARY -->"
# Match the whitespace set used by the original JavaScript trim().
TRIM_CHARS = (
    "\t\n\v\f\r \u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005"
    "\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff"
)
USAGE = (
    "usage: uv run --project tooling~ python tooling~/scripts/lint_pr_copy.py "
    "--title <text> (--body-file <path> | --body <text>)\n"
    '       (reads the body from stdin when --body-file is "-")\n'
    "       or pass --pr-json <path> to lint a GitHub PR response"
)


def body_lines(body: str) -> list[str]:
    start = body.find(SUMMARY_START)
    if start != -1:
        end = body.find(SUMMARY_END, start)
        body = body[:start] if end == -1 else body[:start] + body[end + len(SUMMARY_END) :]
    return [line.removesuffix("\r") for line in body.split("\n")]


def parse_sections(lines: Sequence[str]) -> tuple[list[str], list[tuple[str, list[str]]]]:
    preamble: list[str] = []
    sections: list[tuple[str, list[str]]] = []
    current = preamble
    for line in lines:
        marker = SECTION_MARKER.fullmatch(line.strip(TRIM_CHARS))
        if marker is None:
            current.append(line)
            continue
        current = []
        sections.append((marker[1], current))
    return preamble, sections


def lint_pull_request_copy(title: str, body: str) -> list[str]:
    violations: list[str] = []
    # Keep the length budget in UTF-16 code units, as in the original gate.
    title_length = len(title.encode("utf-16-le", errors="surrogatepass")) // 2
    if not title.strip(TRIM_CHARS):
        violations.append("title is empty")
    elif title_length > 72:
        violations.append(f"title is {title_length} chars (max 72): keep it imperative and short")
    if title.startswith("release: v"):
        return violations

    lines = body_lines(body)
    if lines[0] == DISCLOSURE_LINE:
        lines = lines[1:]
    else:
        violations.append(f'line 1 must be "{DISCLOSURE_LINE}"')

    content = [line for line in lines if line.strip(TRIM_CHARS)]
    if len(content) > 16:
        violations.append(
            f"body is {len(content)} content lines (max 16); cut before adding - link instead of restating"
        )

    preamble, sections = parse_sections(content)
    if preamble:
        violations.append("no content between the disclosure line and the first section")

    seen: dict[str, list[str]] = {}
    for name, entries in sections:
        if name in seen:
            violations.append(f'duplicate "**{name}:**" section')
            continue
        seen[name] = entries
        if name not in SECTION_NAMES:
            allowed = ", ".join(f"**{section}:**" for section in SECTION_NAMES)
            violations.append(f'unknown section "**{name}:**" (allowed: {allowed})')

    why = seen.get("Why")
    if why is None:
        violations.append('missing "**Why:**" section (1-2 sentences)')
    elif not why:
        violations.append('"**Why:**" is empty (1-2 sentences)')
    elif len(why) > 2:
        violations.append(f'"**Why:**" has {len(why)} lines (max 2)')

    what = seen.get("What")
    if what is None:
        violations.append('missing "**What:**" section (3-6 one-line bullets)')
    else:
        if any(not entry.startswith("- ") for entry in what):
            violations.append('"**What:**" entries must all be one-line bullets starting with "- "')
        if not 3 <= len(what) <= 6:
            violations.append(f'"**What:**" has {len(what)} bullets (need 3-6)')

    evidence = seen.get("How we know")
    if evidence is not None:
        if not evidence:
            violations.append('"**How we know:**" is empty (1-3 evidence lines, or omit the section)')
        elif len(evidence) > 3:
            violations.append(f'"**How we know:**" has {len(evidence)} lines (max 3)')

    return violations


def read_pr_json(path: Path) -> tuple[str, str]:
    try:
        response: object = json.loads(path.read_text(encoding="utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise ValueError("invalid PR JSON (expected a UTF-8 JSON object)") from error

    if isinstance(response, dict) and "body" in response:
        title: object = response.get("title")
        body: object = response["body"]
        if isinstance(title, str) and (body is None or isinstance(body, str)):
            return title, body or ""
    raise ValueError("invalid PR JSON (expected a text title and a text or null body)")


def parse_args(args: Sequence[str]) -> tuple[str, str]:
    if args and args[0] == "--pr-json":
        if len(args) != 2:
            raise ValueError("pass --pr-json with exactly one path")
        return read_pr_json(Path(args[1]))

    title = ""
    body: str | None = None
    arguments = iter(args)
    for option in arguments:
        if option not in ("--title", "--body", "--body-file"):
            raise ValueError(f"unknown argument: {option}")
        value = next(arguments, None)
        if value is None:
            raise ValueError(f"missing value for {option}")
        if option == "--title":
            title = value
        elif option == "--body":
            body = value
        else:
            data = sys.stdin.buffer.read() if value == "-" else Path(value).read_bytes()
            body = data.decode("utf-8", errors="replace")
    if body is None:
        raise ValueError("missing body (pass --body-file <path>, --body <text>, or --body-file -)")
    return title, body


def main(args: Sequence[str]) -> int:
    try:
        title, body = parse_args(args)
    except (ValueError, OSError) as error:
        sys.stderr.buffer.write(f"[pr-copy] ERROR: {error}\n{USAGE}\n".encode("utf-8", errors="replace"))
        return 1

    violations = lint_pull_request_copy(title, body)
    if not violations:
        print("[pr-copy] ok: PR title and description follow the STE copy rules")
        return 0

    report = [
        f"[pr-copy] {len(violations)} violation(s):",
        *(f"[pr-copy] - {violation}" for violation in violations),
        "[pr-copy] rules: .llm/skills/simple-writing/SKILL.md",
    ]
    sys.stderr.buffer.write(("\n".join(report) + "\n").encode("utf-8", errors="replace"))
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
