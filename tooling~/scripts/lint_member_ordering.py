"""Check C# member order, nested type placement, and enum ordinals.

Adapted from unity-helpers under the MIT license.
"""

from __future__ import annotations

import os
import re
import sys
from collections.abc import Iterator, Sequence
from dataclasses import dataclass, replace

from csharp_production_scan import collect_cs_files, display_path
from lint_braced_bodies import Token, consume_literal, tokenize

NAME = "nested-type-placement"
ROOTS = "NESTED_TYPE_PLACEMENT_ROOTS"
DEFAULT_ROOTS = ("Runtime", "Editor", "Tests", "Samples~", "Generator~")
ORDER_TIERS = (
    "const", "event", "delegate", "static property", "static field", "property", "field",
    "constructor", "static method", "method",
)
ACCESS = ("public", "protected", "internal", "private", "none")
MODIFIERS = frozenset("""
public protected internal private static readonly const volatile new virtual override abstract sealed
unsafe extern async partial required file ref event
""".split())
TYPE_DECLARATION = re.compile(r"\b(class|struct|interface|record|enum)\s+(@?[A-Za-z_]\w*)", re.ASCII)
NOT_TYPE_NAMES = frozenset("""
where new class struct record interface enum unmanaged notnull default null this base void delegate
""".split())
OPEN = {"(": ")", "[": "]", "{": "}"}
IDENTIFIER = re.compile(r"@?[A-Za-z_]\w*", re.ASCII)
LAST_NAME = re.compile(r"~?@?[A-Za-z_]\w*\s*$", re.ASCII)
OUTER_TYPE = re.compile(r"([A-Za-z_]\w*)\s*(<[^<>]*>)?\s*$", re.ASCII)
NON_LINE_BREAK = re.compile(r"[^\r\n]")
DIRECTIVE = re.compile(r"^[ \t]*#", re.MULTILINE)
PRAGMA_RESTORE = re.compile(r"^\s*#pragma\s+warning\s+restore\b")
PRAGMA_DISABLE = re.compile(r"#pragma\s+warning\s+disable\b")
INITIALIZER = re.compile(r"[^=!<>]([+|&^]?|\|\||&&)=([^=>]|$)")
OBSOLETE = re.compile(r"(?:global::)?(?:System\.)?Obsolete(?:Attribute)?")
SINGLE_BIT = re.compile(r"1(?:[uU][lL]?|[lL][uU]?)?<<(?:[0-5]?\d|6[0-3])", re.ASCII)
NUMBER = re.compile(r"[+-]?(?:0[xX][\da-fA-F]+|0[bB][01]+|\d+)", re.ASCII)
LOG_TYPE_PATH = "Runtime/CommandTerminal/Backend/TerminalLogType.cs"
LOG_TYPE_PREFIX = "namespaceWallstopStudios.DxCommandTerminal.Backend{usingUnityEngine;publicenumTerminalLogType{"
LOG_TYPE_MAPPING = (
    "Error=LogType.Error,Assert=LogType.Assert,Warning=LogType.Warning,Message=LogType.Log,"
    "Exception=LogType.Exception,Input=5,ShellMessage=6"
)


@dataclass(frozen=True)
class Span:
    start: int
    end: int


@dataclass(frozen=True)
class Body(Span):
    kind: str
    name: str


@dataclass(frozen=True)
class Member(Span):
    header: int
    nested_kind: str = ""
    name: str = ""
    trailing: bool = False


@dataclass(frozen=True)
class Classification:
    tier: str
    access: str
    name: str | None

    @property
    def rank(self) -> tuple[int, int]:
        return ORDER_TIERS.index(self.tier), ACCESS.index(self.access)


@dataclass(frozen=True)
class Violation:
    line: int
    kind: str
    container: str
    name: str | None = None
    message: str = ""


@dataclass(frozen=True)
class Edit(Span):
    replacement: str


@dataclass(frozen=True)
class Analysis:
    violations: list[Violation]
    edits: list[Edit]


def line_of(text: str, index: int) -> int:
    return text.count("\n", 0, index) + 1


def mask_noise(text: str) -> str:
    """Blank comments and entire literals while preserving physical line breaks."""
    chunks: list[str] = []
    cursor = index = 0
    while index < len(text):
        if text.startswith("//", index):
            newline = text.find("\n", index)
            end = len(text) if newline == -1 else newline
        elif text.startswith("/*", index):
            close = text.find("*/", index + 2)
            end = len(text) if close == -1 else close + 2
        else:
            literal = consume_literal(text, index) if text[index] in "\"'@$" else None
            if literal is None:
                index += 1
                continue
            end = min(literal.end, len(text))
        chunks.extend((text[cursor:index], NON_LINE_BREAK.sub(" ", text[index:end])))
        cursor = index = end
    chunks.append(text[cursor:])
    return "".join(chunks)


def region_keys(text: str) -> list[tuple[int, ...]]:
    """Assign each position the identity of its active conditional branches."""
    keys: list[tuple[int, ...]] = []
    branches: list[int] = []
    for number, line in enumerate(text.split("\n"), 1):
        stripped = line.lstrip()
        if stripped.startswith("#if"):
            branches.append(number)
        elif stripped.startswith(("#elif", "#else")):
            if branches:
                branches[-1] = number
            else:
                branches.append(number)
        elif stripped.startswith("#endif") and branches:
            branches.pop()
        keys.extend([tuple(branches)] * (len(line) + 1))
    return keys


def skip_group(masked: str, start: int) -> int | None:
    """Return the first position after a balanced group."""
    stack = [OPEN[masked[start]]]
    for index in range(start + 1, len(masked)):
        character = masked[index]
        if character in OPEN:
            stack.append(OPEN[character])
        elif character == stack[-1]:
            stack.pop()
            if not stack:
                return index + 1
    return None


def skip_space(text: str, start: int, end: int) -> int:
    while start < end and (text[start].isspace() or text[start] == "\ufeff"):
        start += 1
    return start


def find_boundary(masked: str, start: int, end: int, boundaries: str) -> int | None:
    cursor = start
    while cursor < end:
        character = masked[cursor]
        if character in boundaries:
            return cursor
        if character in OPEN:
            close = skip_group(masked, cursor)
            if close is None:
                return None
            cursor = close
        else:
            cursor += 1
    return None


def type_bodies(masked: str) -> list[Body]:
    bodies: list[Body] = []
    for match in TYPE_DECLARATION.finditer(masked):
        kind, name = match.groups()
        if name in NOT_TYPE_NAMES:
            continue
        begin = find_boundary(masked, match.end(), len(masked), "{;}")
        if begin is None or masked[begin] != "{":
            continue
        close = skip_group(masked, begin)
        if close is not None:
            bodies.append(Body(begin + 1, close - 1, kind, name))
    return sorted(bodies, key=lambda body: (body.start, -body.end))


def after_line(text: str, masked: str, end: int, body_end: int) -> int:
    cursor = end
    while cursor < body_end and text[cursor] in " \t":
        cursor += 1
    if cursor < body_end and masked[cursor] in " \r\n":
        while cursor < body_end and text[cursor] != "\n":
            if masked[cursor] not in " \r":
                return end
            cursor += 1
        if cursor < body_end:
            return cursor + 1
    return end


def members_of(text: str, masked: str, body: Body) -> list[Member] | None:
    members: list[Member] = []
    cursor = body.start
    while cursor < body.end:
        header = skip_space(masked, cursor, body.end)
        boundary = find_boundary(masked, header, body.end, "{;")
        if boundary is None:
            members.append(Member(cursor, body.end, header, trailing=True))
            break
        if masked[boundary] == ";":
            end = boundary + 1
        else:
            close = skip_group(masked, boundary)
            if close is None:
                return None
            end = close
            tail = skip_space(masked, end, body.end)
            if tail < body.end and masked[tail] in ".)+=,?:];":
                terminal = find_boundary(masked, tail, body.end, ";")
                if terminal is None:
                    return None
                end = terminal + 1
        end = after_line(text, masked, min(end, body.end), body.end)
        if end <= cursor:
            return None
        nested = TYPE_DECLARATION.search(masked, header, boundary)
        if nested is not None and nested[2] not in NOT_TYPE_NAMES:
            members.append(Member(cursor, end, header, nested[1], nested[2]))
        else:
            members.append(Member(cursor, end, header))
        cursor = end
    return members


def plain_equals(masked: str, index: int) -> bool:
    return (
        (not index or masked[index - 1] not in "=!<>=+-*/%&|^?:")
        and masked[index + 1:index + 2] not in ("=", ">")
    )


def declaration_prefix(masked: str, start: int, end: int) -> tuple[str, int] | None:
    index = start
    while index < end:
        character = masked[index]
        if character in "{(;" or (
            character == "=" and (masked.startswith("=>", index) or plain_equals(masked, index))
        ):
            return masked[start:index].strip(), index
        if character == "[":
            close = skip_group(masked, index)
            if close is None:
                return None
            index = close
        else:
            index += 1
    return masked[start:end].strip(), end


def tuple_member(masked: str, paren: int, end: int) -> tuple[str | None, bool, int]:
    tail = skip_group(masked, paren)
    if tail is None:
        return None, False, end
    cursor = skip_space(masked, tail, end)
    match = IDENTIFIER.match(masked, cursor, end)
    if match is None:
        return None, False, cursor
    cursor = skip_space(masked, match.end(), end)
    if cursor < end and masked[cursor] == "<":
        depth = 0
        while cursor < end:
            value = masked[cursor]
            cursor += 1
            if value == "<":
                depth += 1
            elif value == ">":
                depth -= 1
                if not depth:
                    break
            elif value in ";{":
                return match[0], False, cursor
        cursor = skip_space(masked, cursor, end)
    return match[0], cursor < end and masked[cursor] == "(", cursor


def classify_member(masked: str, member: Member, type_name: str) -> Classification | None:
    prefix = declaration_prefix(masked, member.header, member.end)
    if prefix is None:
        return None
    declaration, end = prefix
    identifiers = set(IDENTIFIER.findall(declaration))
    access = next((item for item in ACCESS[:-1] if item in identifiers), "none")
    is_static = "static" in identifiers
    match = LAST_NAME.search(declaration)
    name = match[0].strip() if match else None
    for special in ("event", "delegate", "const"):
        if special in identifiers:
            return Classification(special, access, name)
    delimiter = masked[end:end + 1]
    if delimiter == "(":
        operator = bool(identifiers & {"operator", "implicit", "explicit"})
        if operator or (name is not None and name not in MODIFIERS) or declaration.endswith(">"):
            constructor = not operator and name in (type_name, "~" + type_name)
            tier = "constructor" if constructor else "static method" if is_static else "method"
            return Classification(tier, access, name)
        name, method, cursor = tuple_member(masked, end, member.end)
        if method:
            return Classification("static method" if is_static else "method", access, name)
        end = cursor
        delimiter = masked[end:end + 1]
    property_ = delimiter == "{" or masked.startswith("=>", end)
    tier = "property" if property_ else "field"
    return Classification(f"static {tier}" if is_static else tier, access, name)


def directive_prefix_end(text: str, member: Member) -> int:
    start = member.start
    while start < member.end:
        index = skip_space(text, start, member.end)
        if index >= member.end or text[index] != "#":
            break
        newline = text.find("\n", index, member.end)
        if newline == -1:
            break
        start = newline + 1
    return start


def enum_members(tokens: list[Token], start: int) -> Iterator[list[Token]]:
    depth = 0
    member: list[Token] = []
    for index in range(start, len(tokens)):
        token = tokens[index]
        value = token.text
        if depth == 0 and value in (",", "}"):
            if member:
                yield member
            if value == "}":
                break
            member = []
        else:
            member.append(token)
            if value in OPEN:
                depth += 1
            elif value in (")", "]", "}"):
                depth -= 1


def enum_attribute_prefix(member: list[Token], keys: list[tuple[int, ...]], declaration: Token) -> tuple[int, bool]:
    cursor = 0
    obsolete = False
    while cursor < len(member) and member[cursor].text == "[":
        cursor += 1
        depth = 0
        prefix: list[str] = []
        while cursor < len(member):
            token = member[cursor]
            value = token.text
            if not depth and value in ("(", ",", "]"):
                if OBSOLETE.fullmatch("".join(prefix)) and keys[member[cursor - 1].start] == keys[declaration.start]:
                    obsolete = True
                prefix.clear()
            cursor += 1
            if not depth and value == "]":
                break
            if not depth and value not in ("(", ","):
                prefix.append(value)
            if value in OPEN:
                depth += 1
            elif value in (")", "]", "}"):
                depth -= 1
    return cursor, obsolete


def enum_value(expression: str) -> int | None:
    if SINGLE_BIT.fullmatch(expression):
        return 1
    literal = re.sub(r"[uUlL]+$", "", expression.replace("_", ""))
    if not NUMBER.fullmatch(literal):
        return None
    digits = literal.lstrip("+-")
    base = 0 if digits.lower().startswith(("0x", "0b")) else 10
    try:
        return int(literal, base)
    except ValueError:
        return None


def enum_violations(text: str, file: str = "") -> list[Violation]:
    offset = int(text.startswith("\ufeff"))
    tokens = tokenize(text[offset:], offset=offset, on_hole=lambda _: None)
    keys = region_keys(text)
    violations: list[Violation] = []
    for index, declaration in enumerate(tokens[:-1]):
        name = tokens[index + 1]
        if declaration.text != "enum" or text[declaration.start] == "@" or name.kind != "ident":
            continue
        body = index + 2
        while body < len(tokens) and tokens[body].text not in ("{", ";", "}"):
            body += 1
        if body == len(tokens) or tokens[body].text != "{":
            continue
        legacy = file.replace("\\", "/") == LOG_TYPE_PATH and (
            "".join(token.text for token in tokens[:body + 1]) == LOG_TYPE_PREFIX
        )

        def report(token: Token, message: str) -> None:
            violations.append(Violation(line_of(text, token.start), "enum contract", name.text, message=message))

        sentinel = False
        mapping: list[str] = []
        for member in enum_members(tokens, body + 1):
            cursor, obsolete = enum_attribute_prefix(member, keys, declaration)
            if cursor + 2 >= len(member) or member[cursor + 1].text != "=":
                token = member[cursor] if cursor < len(member) else declaration
                report(token, "Every enum member needs an explicit assigned value; preserve existing ordinals by hand.")
                continue
            token = member[cursor]
            expression = "".join(item.text for item in member[cursor + 2:])
            mapping.append(f"{token.text}={expression}")
            if legacy:
                continue
            value = enum_value(expression)
            if value is None:
                report(
                    token, "Use an integer literal or single-bit shift (1 << n) so the zero contract can be checked; preserve existing ordinals.",
                )
                continue
            reserved = token.text in ("Unknown", "None")
            if value == 0 and reserved and obsolete and keys[token.start] == keys[declaration.start]:
                sentinel = True
            elif value == 0 or reserved:
                report(token, "Only an [Obsolete] Unknown or None may represent zero; sentinels must equal zero.")
        if legacy:
            if ",".join(mapping) != LOG_TYPE_MAPPING:
                report(declaration, "Preserve the exact TerminalLogType Unity serialized mapping (Error = 0).")
        elif not sentinel:
            report(declaration, "Enum needs an [Obsolete] Unknown = 0 or None = 0 member; do not shift existing ordinals.")
    return violations


def static_hazard(masked: str, member: Member, type_name: str, siblings: set[str]) -> bool:
    classified = declaration_prefix(masked, member.header, member.end)
    if classified is None:
        return False
    declaration, end = classified
    if "static" not in IDENTIFIER.findall(declaration) or masked[end:end + 1] == "(":
        return False
    match = INITIALIZER.search(masked, member.header, member.end)
    if match is None:
        return False
    init = masked[match.start() + 1:member.end]
    name_match = OUTER_TYPE.search(declaration)
    declared = OUTER_TYPE.search(declaration[:name_match.start()].rstrip()) if name_match else None
    self_typed = re.search(r"\bnew\s+" + re.escape(type_name) + r"\b", init) is not None
    self_typed |= declared is not None and declared[1] == type_name and re.search(r"=\s*new\s*[\s(]", init) is not None
    name = name_match[1] if name_match else ""
    return self_typed or bool((siblings - {name}) & set(IDENTIFIER.findall(init)))


def reorder_runs(
    text: str, masked: str, keys: list[tuple[int, ...]], body: Body,
    members: list[Member], classifications: dict[Member, Classification],
) -> Edit | None:
    pieces: list[Span] = []
    run: list[tuple[Member, Classification]] = []
    changed = False
    siblings: set[str] = set()
    for member in classifications:
        prefix = declaration_prefix(masked, member.header, member.end)
        if prefix is not None and (name := OUTER_TYPE.search(prefix[0])) is not None:
            siblings.add(name[1])

    def flush() -> None:
        nonlocal changed
        sorted_run = sorted(run, key=lambda pair: pair[1].rank)
        changed |= sorted_run != run
        pieces.extend(member for member, _ in sorted_run)
        run.clear()

    for member in members:
        start = directive_prefix_end(text, member)
        if start != member.start:
            prefix = text[member.start:start]
            previous = run[-1][0] if run else pieces[-1] if pieces else None
            if (
                isinstance(previous, Member) and PRAGMA_RESTORE.search(prefix)
                and PRAGMA_DISABLE.search(text[previous.start:previous.end])
            ):
                closed = replace(previous, end=start)
                if run:
                    run[-1] = (closed, run[-1][1])
                else:
                    pieces[-1] = closed
            else:
                flush()
                pieces.append(Span(member.start, start))
        if start >= member.end:
            continue
        piece = replace(member, start=start)
        slice_text = text[start:member.end]
        classified = classifications.get(member)
        if (
            classified is not None and slice_text.strip() and not DIRECTIVE.match(slice_text)
            and keys[start] == keys[member.end - 1]
            and not static_hazard(masked, member, body.name, siblings)
        ):
            run.append((piece, classified))
        else:
            flush()
            pieces.append(piece)
    flush()
    if not changed:
        return None
    return Edit(body.start, body.end, "".join(text[item.start:item.end] for item in pieces))


def move_types(text: str, keys: list[tuple[int, ...]], body: Body, members: list[Member], offenders: list[Member]) -> Edit | None:
    destination = keys[body.end]
    movable = [
        item for item in offenders
        if keys[item.start] == destination and keys[item.end - 1] == destination
        and directive_prefix_end(text, item) == item.start
    ]
    if not movable:
        return None
    moved = set(movable)
    trailing = next(
        (item for item in members if item.trailing and not DIRECTIVE.search(text[item.start:item.end])), None,
    )
    ordered = [item for item in members if item not in moved and item != trailing]
    ordered.extend(movable)
    if trailing is not None:
        ordered.append(trailing)
    return Edit(body.start, body.end, "".join(text[item.start:item.end] for item in ordered))


def describe(tier: str, access: str) -> str:
    return tier if access == "none" else f"{access} {tier}"


def analyze_file(text: str, file: str = "") -> Analysis:
    masked = mask_noise(text)
    keys = region_keys(masked)
    violations = enum_violations(text, file)
    edits: list[Edit] = []
    for body in type_bodies(masked):
        if body.kind == "enum":
            continue
        members = members_of(text, masked, body)
        if members is None:
            continue
        classified: dict[Member, Classification] = {}
        previous: Classification | None = None
        previous_region: tuple[int, ...] | None = None
        out_of_order = False
        for member in members:
            if member.nested_kind or member.trailing:
                continue
            current = classify_member(masked, member, body.name)
            line = line_of(text, member.header)
            if current is None:
                violations.append(Violation(line, "unclassified member", body.name, message=(
                    f"a member of '{body.name}' defeats the declaration parser and cannot be classified "
                    "for the member ordering; classify it by hand or extend the parser"
                )))
                continue
            classified[member] = current
            region = keys[member.header]
            if previous is not None and previous_region == region and current.rank < previous.rank:
                name = current.name or "null"
                message = (
                    f"{describe(current.tier, current.access)} '{name}' is declared after a "
                    f"{describe(previous.tier, previous.access)} in '{body.name}'"
                )
                violations.append(Violation(line, current.tier, body.name, current.name, message))
                out_of_order = True
            previous, previous_region = current, region
        last_non_type = max(
            (index for index, member in enumerate(members) if not member.nested_kind and not member.trailing),
            default=0,
        )
        offenders = [member for member in members[:last_non_type] if member.nested_kind]
        if not out_of_order:
            for item in offenders:
                message = f"nested {item.nested_kind} '{item.name}' is declared between members of '{body.name}'"
                violations.append(Violation(line_of(text, item.header), item.nested_kind, body.name, item.name, message))
        if any(edit.start <= body.start and body.end <= edit.end for edit in edits):
            continue
        if out_of_order:
            edit = reorder_runs(text, masked, keys, body, members, classified)
        else:
            edit = move_types(text, keys, body, members, offenders)
        if edit is not None:
            edits.append(edit)
    return Analysis(violations, edits)


def apply_edits(text: str, edits: list[Edit]) -> str:
    for edit in sorted(edits, key=lambda item: item.start, reverse=True):
        text = text[:edit.start] + edit.replacement + text[edit.end:]
    return text


def main(args: Sequence[str]) -> int:
    fix = "--fix" in args
    files = sorted(set(collect_cs_files(NAME, ROOTS, DEFAULT_ROOTS)), key=display_path)
    if not files:
        return 1
    remaining: list[str] = []
    fixed_files = fixed_sites = 0
    for file in files:
        relative = display_path(file).replace(os.sep, "/")
        original = text = file.read_bytes().decode("utf-8", errors="replace")
        result = analyze_file(text, relative)
        before = len(result.violations)
        if fix:
            for _ in range(12):
                if not result.edits:
                    break
                updated = apply_edits(text, result.edits)
                if len(updated.encode("utf-8")) != len(text.encode("utf-8")):
                    print(f"[{NAME}] refusing to rewrite {relative}: reordering changed the byte count. Fix by hand.", file=sys.stderr)
                    break
                if updated == text:
                    break
                text = updated
                result = analyze_file(text, relative)
            if text != original:
                file.write_bytes(text.encode("utf-8"))
                fixed_files += 1
                fixed_sites += before - len(result.violations)
        for item in result.violations:
            message = f"{item.container}: {item.message}" if item.kind == "enum contract" else item.message
            remaining.append(f"{relative}:{item.line}: {message}")
    if fix:
        print(f"[{NAME}] moved {fixed_sites} nested type(s) to the end of their containing type across {fixed_files} file(s).")
    if remaining:
        print(
            f"[{NAME}] {len(remaining)} member-placement violation(s). "
            "Reorder members into the canonical ordering and place nested types last.",
            file=sys.stderr,
        )
        for entry in remaining:
            print(f"  {entry}", file=sys.stderr)
        return 1
    if "--verbose" in args:
        print(f"[{NAME}] {len(files)} file(s) clean.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
