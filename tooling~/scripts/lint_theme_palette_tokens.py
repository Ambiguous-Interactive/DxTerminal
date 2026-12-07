"""Check shipped theme variables, palette var() references and control styles without Unity."""

from __future__ import annotations

import os
import re
import sys
from collections.abc import Iterator
from dataclasses import dataclass
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_ROOTS = ("Styles/Themes", "Styles/BaseStyles.uss", "Styles/LegacyColors.uss")
SKIPPED_DIRECTORIES = {"bin", "obj", "node_modules"}

REQUIRED_TOKENS = (
    "--terminal-bg", "--button-bg", "--input-field-bg", "--button-selected-bg",
    "--button-hover-bg", "--scroll-bg", "--scroll-inverse-bg", "--scroll-active-bg",
    "--button-text", "--button-selected-text", "--button-hover-text", "--input-text-color",
    "--text-message", "--text-warning", "--text-input-echo", "--text-shell", "--text-error",
    "--scroll-color", "--caret-color",
)
SEMANTIC_TOKENS = frozenset(
    f"--dxt-{role}" for role in (
        "surface", "surface-raised", "hover", "input", "line", "ink", "ink-body",
        "ink-muted", "accent", "accent-soft", "on-accent", "selection", "selection-line",
        "text-selection", "warning", "error", "error-text", "error-line", "syn-number",
        "syn-string", "syn-choice",
    )
)

# Match the USS whitespace accepted by the previous gate, including a BOM.
WHITESPACE = r"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]"
LEADING_SPACE = re.compile(rf"{WHITESPACE}*")
EDGE_SPACE = re.compile(rf"^{WHITESPACE}+|{WHITESPACE}+\Z")
COMMENT = re.compile(r"/\*.*?\*/", re.DOTALL)
VAR = re.compile(rf"var\({WHITESPACE}*(--[a-zA-Z0-9_-]+){WHITESPACE}*(?:(,)|(?=\)))")
DEFINITION = re.compile(rf"(--[a-z-]+){WHITESPACE}*:")
REQUIRED_DEFINITIONS = {
    token: re.compile(rf"{token}{WHITESPACE}*:", re.IGNORECASE | re.ASCII)
    for token in REQUIRED_TOKENS
}
THEME_SELECTOR = re.compile(r"theme-|-theme", re.IGNORECASE | re.ASCII)
PALETTE_SELECTOR = re.compile(r"^(?:\.dxt-legacy )?\.palette-")
PARENTHESIS = re.compile(r"[()]")
INNER_SPACE = re.compile(rf"{WHITESPACE}+")
LEGACY_CLASS = ".dxt-legacy "
# Classic sheets reach these widgets only through LegacyColors.uss (#475).
LEGACY_PARITY_SCOPE = re.compile(
    r"^\.(?:palette-|terminal-header|terminal-search|terminal-severities|terminal-input|input-container)"
)
COMBINATOR = re.compile(rf"{WHITESPACE}*>{WHITESPACE}*")
PROPERTY = re.compile(rf"(?:^|;){WHITESPACE}*(-{{0,2}}[A-Za-z][\w-]*){WHITESPACE}*:([^;]*)")
CLASS_NAME = re.compile(r"\.([\w-]+)")
ID_NAME = re.compile(r"#([\w-]+)")
SIDES = ("top", "right", "bottom", "left")
# CSS order: one, two, three or four values cover top, right, bottom, left.
SHORTHAND_SIDES = ((0, 0, 0, 0), (0, 1, 0, 1), (0, 1, 2, 1), (0, 1, 2, 3))
VALUE_BREAK = re.compile(rf"[()]|{WHITESPACE}+")
# Buttons, toggles, tabs, rows and fields draw one border on all four sides or none (#371).
CONTROL_CLASS = re.compile(
    r"(?:terminal-button|palette-input-container|terminal-search-field)(?:(?:--|__)[\w-]+)?"
    r"|(?:terminal-type-chip|terminal-header-tab|palette-row)[\w-]*"
)
# Each entry names the milestone that deletes it; an entry that matches nothing fails.
CONTROL_BORDER_ALLOW_LIST = {
    ("LegacyColors.uss", ".dxt-legacy .terminal-severities .terminal-type-chip--excluded"): "removed by F5 (#477)",
}
TEXT_FIELDS = (
    ".terminal-search-field > #unity-text-input",
    ".terminal-input-field > #unity-text-input",
    ".palette-input > #unity-text-input",
)
TEXT_SELECTION = "var(--dxt-text-selection)"
LEGACY_TEXT_SELECTION = "var(--button-hover-bg)"
INPUT_FIELD_CLASS = re.compile(r"(?:palette-input|terminal-input-field)(?:(?:--|__)[\w-]+)?")
STATUS_TOKEN = re.compile(r"--(?:dxt-error(?:-[\w-]+)?|dxt-warning|text-error|text-warning)")


@dataclass(frozen=True)
class Block:
    selector: str
    contents: str
    start: int


@dataclass(frozen=True)
class Violation:
    line: int
    token: str
    reason: str


@dataclass(frozen=True)
class Rule:
    line: int
    selectors: tuple[str, ...]
    declarations: tuple[tuple[str, str], ...]


def strip_comments(text: str) -> str:
    return COMMENT.sub(lambda match: re.sub(r"[^\n]", " ", match[0]), text)


def extract_blocks(text: str) -> Iterator[Block]:
    # Match the flat selector and brace scan used by the Editor helper.
    offset = 0
    while (opening := text.find("{", offset)) != -1:
        previous = text.rfind("}", offset, opening)
        whitespace = LEADING_SPACE.match(text, max(offset, previous + 1))
        assert whitespace is not None
        start = whitespace.end()
        end = text.find("}", opening + 1)
        if end == -1:
            end = len(text)
        yield Block(EDGE_SPACE.sub("", text[start:opening]), text[start:end], start)
        offset = end + 1


def selector_parts(block: Block) -> list[str]:
    return [
        COMBINATOR.sub(" > ", INNER_SPACE.sub(" ", EDGE_SPACE.sub("", part)))
        for part in block.selector.split(",")
    ]


def parse_rules(raw_text: str) -> Iterator[Rule]:
    text = strip_comments(raw_text)
    for block in extract_blocks(text):
        body = block.contents[block.contents.find("{") + 1:]
        yield Rule(
            text.count("\n", 0, block.start) + 1,
            tuple(selector_parts(block)),
            tuple((match[1].lower(), EDGE_SPACE.sub("", match[2])) for match in PROPERTY.finditer(body)),
        )


def compounds(selector: str) -> list[str]:
    return [compound for compound in selector.split(" ") if compound != ">"]


def split_values(value: str) -> list[str]:
    values: list[str] = []
    depth = 0
    start = 0
    for match in VALUE_BREAK.finditer(value):
        if match[0] == "(":
            depth += 1
        elif match[0] == ")":
            depth -= 1
        elif depth == 0:
            values.append(value[start:match.start()])
            start = match.end()
    values.append(value[start:])
    return [INNER_SPACE.sub("", item) for item in values if item]


def border_sides(declarations: tuple[tuple[str, str], ...], kind: str) -> dict[str, str]:
    sides: dict[str, str] = {}
    for name, value in declarations:
        if name == f"border-{kind}":
            values = split_values(value)
            if values:
                indexes = SHORTHAND_SIDES[min(len(values), len(SIDES)) - 1]
                sides.update((side, values[index]) for side, index in zip(SIDES, indexes))
            continue
        side = name.removeprefix("border-").removesuffix(f"-{kind}")
        if side in SIDES and name == f"border-{side}-{kind}":
            sides[side] = INNER_SPACE.sub("", value)
    return sides


def legacy_parity_violations(base_text: str, legacy_text: str) -> list[Violation]:
    legacy = {
        part
        for block in extract_blocks(strip_comments(legacy_text))
        for part in selector_parts(block)
    }
    text = strip_comments(base_text)
    violations: list[Violation] = []
    reported: set[str] = set()
    for block in extract_blocks(text):
        if not any(match[1].startswith("--dxt-") for match in VAR.finditer(block.contents)):
            continue
        line = text.count("\n", 0, block.start) + 1
        for part in selector_parts(block):
            if part in reported or not LEGACY_PARITY_SCOPE.match(part) or LEGACY_CLASS + part in legacy:
                continue
            reported.add(part)
            violations.append(Violation(line, part, "role-colored selector has no .dxt-legacy rule"))
    return violations


def control_border_violations(raw_text: str, file_name: str = "") -> list[Violation]:
    allowed = {
        selector: reason
        for (name, selector), reason in CONTROL_BORDER_ALLOW_LIST.items()
        if name == file_name
    }
    used: set[str] = set()
    violations: list[Violation] = []
    for rule in parse_rules(raw_text):
        partial: list[str] = []
        problems: list[str] = []
        for kind in ("width", "color"):
            sides = border_sides(rule.declarations, kind)
            if not sides:
                continue
            if len(sides) < len(SIDES):
                partial.extend(f"border-{side}-{kind}" for side in SIDES if side in sides)
            elif len(set(sides.values())) != 1:
                problems.append(f"control border-{kind} differs by side ({' '.join(sides[side] for side in SIDES)})")
        if partial:
            problems.insert(0, f"control border sets {', '.join(partial)} without the other sides")
        if not problems:
            continue
        for selector in rule.selectors:
            if not any(CONTROL_CLASS.fullmatch(name) for name in CLASS_NAME.findall(selector)):
                continue
            if selector in allowed:
                used.add(selector)
                continue
            violations.extend(Violation(rule.line, selector, problem) for problem in problems)
    violations.extend(
        Violation(1, selector, f"allow-list entry matches no one-sided border ({reason}); delete it")
        for selector, reason in allowed.items()
        if selector not in used
    )
    return violations


def selection_color_violations(raw_text: str) -> list[Violation]:
    styled: dict[str, int] = {}
    selected: set[str] = set()
    violations: list[Violation] = []
    for rule in parse_rules(raw_text):
        values = [value for name, value in rule.declarations if name == "--unity-selection-color"]
        for selector in rule.selectors:
            styled.setdefault(selector, rule.line)
            if not values:
                continue
            selected.add(selector)
            legacy = "dxt-legacy" in CLASS_NAME.findall(selector)
            expected = LEGACY_TEXT_SELECTION if legacy else TEXT_SELECTION
            if any(INNER_SPACE.sub("", value) != expected for value in values):
                violations.append(Violation(rule.line, selector, f"--unity-selection-color must be {expected}"))
    fields = {form for field in TEXT_FIELDS for form in (field, LEGACY_CLASS + field)}
    violations.extend(
        Violation(line, selector, "text field has no --unity-selection-color")
        for selector, line in styled.items()
        if selector in fields and selector not in selected
    )
    return violations


def is_input_text(selector: str) -> bool:
    *ancestors, subject = compounds(selector)
    if "unity-text-input" not in ID_NAME.findall(subject) and "unity-text-element" not in CLASS_NAME.findall(subject):
        return False
    return any(INPUT_FIELD_CLASS.fullmatch(name) for ancestor in ancestors for name in CLASS_NAME.findall(ancestor))


def input_color_violations(raw_text: str) -> list[Violation]:
    violations: list[Violation] = []
    for rule in parse_rules(raw_text):
        status = next(
            (
                match[1]
                for name, value in rule.declarations
                if name == "color"
                for match in VAR.finditer(value)
                if STATUS_TOKEN.fullmatch(match[1])
            ),
            None,
        )
        if status is None:
            continue
        violations.extend(
            Violation(rule.line, selector, f"input text uses status color {status}")
            for selector in rule.selectors
            if is_input_text(selector)
        )
    return violations


def fallback_end(source: str, start: int) -> int | None:
    depth = 1
    for match in PARENTHESIS.finditer(source, start):
        depth += 1 if match[0] == "(" else -1
        if depth == 0:
            return match.start()
    return None


def palette_problems(source: str) -> Iterator[tuple[str, str]]:
    offset = 0
    while (match := VAR.search(source, offset)) is not None:
        token, comma = match.groups()
        offset = match.end()
        if not comma:
            yield token, "missing var() fallback"
            continue

        end = fallback_end(source, offset)
        if end is None:
            break
        fallback = source[offset:end]
        offset = end + 1
        if not EDGE_SPACE.sub("", fallback):
            yield token, "missing var() fallback"
            continue
        if token not in REQUIRED_DEFINITIONS:
            yield token, "token is not guaranteed in every shipped theme"
        yield from palette_problems(fallback)


def uss_violations(raw_text: str, file_name: str = "") -> list[Violation]:
    text = strip_comments(raw_text)
    blocks = list(extract_blocks(text))
    semantic_base = file_name == "BaseStyles.uss"
    legacy_colors = file_name == "LegacyColors.uss"
    known = SEMANTIC_TOKENS if semantic_base else REQUIRED_DEFINITIONS.keys()
    defaults = {
        match[1]
        for block in blocks
        if legacy_colors and block.selector == ":root"
        for match in DEFINITION.finditer(block.contents)
    }
    violations: list[Violation] = []
    for block in blocks:
        parts = [EDGE_SPACE.sub("", part) for part in block.selector.split(",")]
        line = text.count("\n", 0, block.start) + 1
        if any(part.startswith(".") and THEME_SELECTOR.search(part) for part in parts):
            for token, pattern in REQUIRED_DEFINITIONS.items():
                if not pattern.search(block.contents):
                    violations.append(Violation(line, token, "theme block does not define"))

        palette = any(PALETTE_SELECTOR.match(part) for part in parts)
        if semantic_base or legacy_colors:
            for match in VAR.finditer(block.contents):
                token, comma = match.groups()
                if token not in known:
                    reason = "unknown style token"
                elif comma:
                    reason = "var() fallback breaks defined colors on older Unity"
                elif legacy_colors and palette and token not in defaults:
                    reason = "legacy palette token needs a root default"
                else:
                    continue
                violations.append(Violation(line, token, reason))
        elif palette:
            violations.extend(
                Violation(line, token, reason)
                for token, reason in palette_problems(block.contents)
            )

    return violations


def iter_stylesheets(root: Path) -> Iterator[Path]:
    if root.is_file():
        if root.name.endswith(".uss"):
            yield root
        return
    if not root.exists():
        return

    with os.scandir(root) as entries:
        for entry in sorted(entries, key=lambda item: item.name):
            if entry.is_dir(follow_symlinks=False):
                if entry.name not in SKIPPED_DIRECTORIES:
                    yield from iter_stylesheets(Path(entry.path))
            elif entry.name.endswith(".uss"):
                yield Path(entry.path)


def main() -> int:
    override = os.environ.get("THEME_TOKEN_ROOTS")
    roots = [root for root in override.split(os.pathsep) if root] if override else DEFAULT_ROOTS
    files = [
        file for root in roots
        for file in iter_stylesheets(Path(os.path.abspath(REPO_ROOT / root)))
    ]
    if not files:
        message = (
            f"[theme-palette-tokens] ERROR: no .uss files were found under {', '.join(roots)}, "
            "so this run checked nothing. A scan that matched nothing is the absence of a "
            "measurement, not a pass.\n"
        )
        sys.stderr.buffer.write(message.encode("utf-8"))
        return 1

    failed = False
    for path in files:
        text = path.read_bytes().decode("utf-8", errors="replace")
        violations = uss_violations(text, path.name)
        if path.name == "BaseStyles.uss":
            legacy = path.with_name("LegacyColors.uss")
            if legacy.is_file():
                legacy_text = legacy.read_bytes().decode("utf-8", errors="replace")
                violations.extend(legacy_parity_violations(text, legacy_text))
            else:
                violations.append(Violation(1, legacy.name, "parity check cannot read the sibling"))
        violations.extend(control_border_violations(text, path.name))
        violations.extend(selection_color_violations(text))
        violations.extend(input_color_violations(text))
        if not violations:
            continue
        try:
            relative = os.path.relpath(path, REPO_ROOT)
        except ValueError:  # Windows paths can be on different drives.
            relative = str(path)
        for violation in violations:
            message = f"{relative}:{violation.line}: {violation.reason} '{violation.token}'\n"
            sys.stderr.buffer.write(message.encode("utf-8"))
        failed = True

    sys.stdout.buffer.write(f"[theme-palette-tokens] {len(files)} file(s) scanned\n".encode("utf-8"))
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
