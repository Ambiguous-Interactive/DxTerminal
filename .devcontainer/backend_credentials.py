"""Resolve backend settings and render the shell autoload exports."""

from __future__ import annotations

import locale
import os
import re
import string
import sys
import unicodedata
from collections.abc import Mapping, Sequence
from pathlib import Path

EXPORT_KEYS: tuple[tuple[bytes, ...], ...] = (
    (b"ZAI_API_KEY", b"Z_AI_API_KEY"),
    (b"ZHIPU_API_KEY", b"ZAI_API_KEY", b"Z_AI_API_KEY"),
    (b"OPENROUTER_API_KEY",),
    (b"GEMINI_API_KEY",),
    (b"GITHUB_TOKEN", b"GH_TOKEN", b"GITHUB_PERSONAL_ACCESS_TOKEN", b"GITHUB_PAT", b"GITHUB_MCP_PAT"),
    (b"UNITY_MCP_BEARER_TOKEN",),
    (b"UNITY_MCP_ENABLED",),
    (b"UNITY_PROJECT_PATH",),
)

_KEY = re.compile(r"(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)", re.ASCII)
_ASCII_SPACE = string.whitespace


def assignment_space(line: str, use_unicode: bool) -> str:
    # Bash's UTF-8 POSIX space class excludes no-break separators.
    if line.isascii() or not use_unicode:
        return _ASCII_SPACE
    return _ASCII_SPACE + "".join(
        char
        for char in set(line)
        if unicodedata.category(char).startswith("Z") and not unicodedata.decomposition(char).startswith("<noBreak>")
    )


def read_env_file(path: Path) -> dict[bytes, bytes]:
    try:
        if not path.is_file():
            return {}
        data = path.read_bytes()
    except FileNotFoundError:
        return {}
    except OSError as error:
        print(f"[ai-backends] {error}", file=sys.stderr)
        return {}

    locale_name = os.environ.get("LC_ALL") or os.environ.get("LC_CTYPE") or os.environ.get("LANG")
    use_unicode = locale_name not in (None, "C", "POSIX")
    encoding = locale.getencoding() if use_unicode else "latin-1"
    values: dict[bytes, bytes] = {}
    for raw in data.split(b"\n"):
        try:
            line = raw.replace(b"\0", b"").removeprefix(b"\xef\xbb\xbf").decode(encoding)
        except UnicodeDecodeError:
            continue
        prefix, separator, value = line.partition("=")
        if not separator:
            continue
        space = assignment_space(line, use_unicode)
        key = _KEY.fullmatch(re.sub(f"[{re.escape(space)}]+", " ", prefix.strip(space)))
        if key is None:
            continue
        value = value.strip(space)
        if len(value) >= 2 and value[:1] in ("'", '"') and value[:1] == value[-1:]:
            value = value[1:-1]
        values[key[1].encode("ascii")] = value.encode(encoding)
    return values


def resolve(keys: Sequence[bytes], source: Mapping[bytes, bytes]) -> tuple[bytes, bytes] | None:
    for key in keys:
        # Bash command substitution strips final line feeds from environment values.
        value = source.get(key, b"").rstrip(b"\n")
        if value:
            return key, value
    return None


def shell_export(key: bytes, value: bytes) -> bytes:
    escaped = value.replace(b"'", b"'\\''")
    return b"export " + key + b"='" + escaped + b"'\n"


def render_exports(environment: Mapping[bytes, bytes], file_values: Mapping[bytes, bytes]) -> bytes:
    output: list[bytes] = []
    for keys in EXPORT_KEYS:
        result = resolve(keys, environment) or resolve(keys, file_values)
        if result is None:
            continue
        supplier, value = result
        canonical = keys[0]
        output.append(shell_export(canonical, value))
        if supplier != canonical:
            # OpenCode can reference the supplying alias by its exact name.
            output.append(shell_export(supplier, value))
    return b"".join(output)


def main(args: Sequence[str]) -> int:
    if len(args) >= 2 and args[0] == "get":
        keys = tuple(os.fsencode(key) for key in args[1:])
    elif tuple(args) != ("env",):
        return 2
    else:
        keys = ()

    if keys:
        result = resolve(keys, os.environb)
        if result is not None:
            sys.stdout.buffer.write(result[1])
            return 0

    override = os.environ.get("AI_BACKENDS_REPO_ROOT")
    root = Path(override) if override else Path(__file__).resolve().parents[1]
    file_values = read_env_file(root / ".env.local")
    if not keys:
        sys.stdout.buffer.write(render_exports(os.environb, file_values))
        return 0

    result = resolve(keys, file_values)
    if result is None:
        return 1
    sys.stdout.buffer.write(result[1])
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
