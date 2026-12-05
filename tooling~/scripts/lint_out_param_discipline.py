"""Find initial out-parameter values that a later assignment overwrites."""

from __future__ import annotations

import os
import sys
from collections.abc import Iterator
from dataclasses import dataclass
from typing import Literal

from csharp_production_scan import collect_cs_files, display_path
from lint_braced_bodies import Token, tokenize

NAME = "out-param-discipline"
ROOTS = "OUT_PARAM_DISCIPLINE_ROOTS"
DEFAULT_ROOTS = ("Runtime", "Editor", "Tests", "Samples~", "Generator~")
ASSIGNMENTS = frozenset(("=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "??="))
OPEN = {"(": ")", "[": "]", "{": "}", "?[": "]"}
CLOSE = frozenset(OPEN.values())
CONTROL = frozenset(("if", "switch", "while", "for", "foreach", "do", "try", "using", "lock", "fixed"))
LOOP = frozenset(("while", "for", "foreach", "do"))
TERMINAL = frozenset(("return", "throw", "break", "continue"))
NON_DECLARATIONS = CONTROL | TERMINAL | {
    "catch", "checked", "default", "else", "new", "sizeof", "typeof", "unchecked", "when",
}


@dataclass(frozen=True)
class Statement:
    kind: Literal["simple", "terminal", "control"]
    start: int
    end: int
    arms: tuple[list[Statement], ...] = ()
    cleanup: list[Statement] | None = None


@dataclass(frozen=True)
class Violation:
    line: int
    message: str


class ParseError(ValueError):
    pass


class Parser:
    def __init__(self, source: str, tokens: list[Token]) -> None:
        self.source = source
        self.tokens = tokens
        self.brackets: dict[int, int] = {}
        openings: list[int] = []
        for index, token in enumerate(tokens):
            if token.text in OPEN:
                openings.append(index)
            elif token.text in CLOSE:
                if not openings or OPEN[tokens[openings[-1]].text] != token.text:
                    openings.clear()
                else:
                    self.brackets[openings.pop()] = index

    def value(self, index: int) -> str:
        return self.tokens[index].text if 0 <= index < len(self.tokens) else ""

    def word(self, index: int) -> str:
        if not 0 <= index < len(self.tokens):
            return ""
        token = self.tokens[index]
        if token.kind != "ident" or self.source[token.start] == "@":
            return ""
        return token.text

    def close(self, index: int, end: int) -> int:
        match = self.brackets.get(index)
        if match is None or match >= end:
            raise ParseError()
        return match

    def skip_group(self, index: int, end: int) -> int:
        if self.value(index) != "(":
            raise ParseError()
        return self.close(index, end) + 1

    def parameters(self, start: int, close: int) -> list[str]:
        names: list[str] = []
        beginning = index = start + 1
        angles = 0
        while index <= close:
            value = self.value(index)
            if index == close or (value == "," and angles == 0):
                first = beginning
                while first < index and self.value(first) == "[":
                    first = self.close(first, index) + 1
                if first < index and self.word(first) == "out":
                    if first == index - 1 or self.tokens[index - 1].kind != "ident":
                        raise ParseError()
                    if (name := self.value(index - 1)) != "_":
                        names.append(name)
                beginning = index + 1
            elif value in OPEN:
                index = self.close(index, close)
            elif value == "<":
                angles += 1
            elif value == ">" and angles:
                angles -= 1
            index += 1
        return names

    def function_name(self, open_paren: int) -> str:
        index = open_paren - 1
        if self.value(index) == ">":
            angles = 1
            while angles and index > 0:
                index -= 1
                if self.value(index) == ">":
                    angles += 1
                elif self.value(index) == "<":
                    angles -= 1
            index -= 1
        while index >= 0:
            if self.tokens[index].kind == "ident":
                return "function" if self.word(index) in {"delegate", "return"} else self.value(index)
            index -= 1
        return "function"

    def statements(self, start: int, end: int) -> list[Statement]:
        found: list[Statement] = []
        index = start
        while index < end:
            if self.value(index) == ";":
                index += 1
            elif self.word(index) in ("case", "default"):
                index = self.skip_label(index + 1, end)
            else:
                statement = self.statement(index, end)
                found.append(statement)
                index = statement.end
        return found

    def skip_label(self, start: int, end: int) -> int:
        index = start
        while index < end:
            value = self.value(index)
            if value == ":":
                return index + 1
            if value in OPEN:
                index = self.close(index, end)
            index += 1
        raise ParseError()

    def arm(self, start: int, end: int) -> tuple[list[Statement], int]:
        if start >= end:
            raise ParseError()
        if self.value(start) == "{":
            close = self.close(start, end)
            return self.statements(start + 1, close), close + 1
        statement = self.statement(start, end)
        return [statement], statement.end

    def statement(self, start: int, end: int) -> Statement:
        word = self.word(start)
        block = start + (word in ("checked", "unchecked", "unsafe"))
        if self.value(block) == "{":
            arm, cursor = self.arm(block, end)
            return Statement("control", start, cursor, (arm,))
        if word in CONTROL and (word != "using" or self.value(start + 1) == "("):
            return self.control(word, start, end)
        index = start
        while index < end:
            value = self.value(index)
            if value == ";":
                return Statement("terminal" if word in TERMINAL else "simple", start, index + 1)
            if value == "{":
                close = self.close(index, end)
                next_index = close + 1 + (self.value(close + 1) == ";")
                return Statement("simple", start, next_index)
            if value in OPEN:
                index = self.close(index, end)
            index += 1
        raise ParseError()

    def control(self, word: str, start: int, end: int) -> Statement:
        cursor = start + 1
        if word == "try" and self.value(cursor) != "{":
            raise ParseError()
        if self.value(cursor) == "(":
            cursor = self.skip_group(cursor, end)
        arm, cursor = self.arm(cursor, end)
        arms = [arm]
        cleanup: list[Statement] | None = None
        if word == "do":
            if self.word(cursor) != "while":
                raise ParseError()
            cursor = self.skip_group(cursor + 1, end)
            if self.value(cursor) != ";":
                raise ParseError()
            cursor += 1
        elif word == "try":
            while cursor < end and self.word(cursor) == "catch":
                cursor += 1
                if self.value(cursor) == "(":
                    cursor = self.skip_group(cursor, end)
                if self.word(cursor) == "when":
                    cursor = self.skip_group(cursor + 1, end)
                arm, cursor = self.arm(cursor, end)
                arms.append(arm)
            if self.word(cursor) == "finally":
                cleanup, cursor = self.arm(cursor + 1, end)
        elif word == "if":
            while cursor < end and self.word(cursor) == "else":
                cursor += 1
                if self.word(cursor) == "if":
                    cursor = self.skip_group(cursor + 1, end)
                arm, cursor = self.arm(cursor, end)
                arms.append(arm)
        return Statement("control", start, cursor, tuple(arms), cleanup)

    def assigned(self, statement: Statement) -> str | None:
        index = statement.start
        if statement.kind == "simple" and self.tokens[index].kind == "ident" and self.value(index + 1) in ASSIGNMENTS:
            return self.value(index)
        return None

    def overwritten(
        self, statements: list[Statement], params: set[str], following: set[str],
        break_target: set[str], exit_target: set[str], in_loop: bool = False,
    ) -> tuple[set[str], list[tuple[int, str]]]:
        # Track assignments reachable from this statement to the next exit.
        visible = following
        violations: list[tuple[int, str]] = []
        for statement in reversed(statements):
            if statement.kind == "terminal":
                visible = break_target if self.word(statement.start) == "break" else exit_target
            elif statement.kind == "control":
                control = self.word(statement.start)
                in_arm_loop = in_loop or control in LOOP
                arm_break = visible if control == "switch" or control in LOOP else break_target
                arm_exit = exit_target
                suffix = visible
                if statement.cleanup is not None:
                    suffix, nested = self.overwritten(
                        statement.cleanup, params, visible, break_target, exit_target, in_loop,
                    )
                    violations.extend(nested)
                    # A terminal in the try still executes the finally before leaving.
                    writes, _ = self.overwritten(statement.cleanup, params, set(), set(), set(), True)
                    arm_break = arm_break | writes
                    arm_exit = exit_target | writes
                branches: set[str] = set()
                for arm in statement.arms:
                    reachable, nested = self.overwritten(arm, params, suffix, arm_break, arm_exit, in_arm_loop)
                    branches.update(reachable)
                    violations.extend(nested)
                visible = suffix | branches
            elif (param := self.assigned(statement)) is not None and param in params:
                if not in_loop and param in visible:
                    violations.append((statement.start, param))
                visible = visible | {param}
        return visible, violations

    def lint(self, file: str) -> Iterator[Violation]:
        end = len(self.tokens)
        for index in sorted(self.brackets):
            if self.value(index) != "(" or index == 0:
                continue
            lead = self.tokens[index - 1]
            if self.word(index - 1) in NON_DECLARATIONS:
                continue
            if lead.kind != "ident" and lead.text not in (">", "=", ",", "(", "=>"):
                continue
            close = self.brackets[index]
            body = close + 1
            if self.word(body) == "where":
                while body < end and self.value(body) not in ("{", "=>"):
                    body += 1
            if self.value(body) == "=>":
                body += 1
            if self.value(body) != "{":
                continue
            # Most parenthesized constructs have no out parameter.
            if not any(self.word(part) == "out" for part in range(index + 1, close)):
                continue
            name = self.function_name(index)
            try:
                params = set(self.parameters(index, close))
            except ParseError:
                yield self.report(file, index, f"the parameter list of '{name}' could not be parsed; fix or extend the linter rather than letting this function pass on a silent skip")
                continue
            if not params:
                continue
            try:
                statements = self.statements(body + 1, self.close(body, end))
                _, overwritten = self.overwritten(statements, params, set(), set(), set())
            except ParseError:
                yield self.report(file, body, f"the body of '{name}' could not be parsed into statements; fix or extend the linter rather than letting this file pass on a silent skip")
                continue
            except RecursionError:
                yield self.report(file, body, f"the body of '{name}' defeated the statement walk (nesting too deep); fix or extend the linter rather than letting this file pass on a silent skip")
                continue
            for fallback, param in sorted(overwritten):
                yield self.report(
                    file, fallback, f"out parameter '{param}' of '{name}' is assigned here and re-assigned on a path "
                    "that can follow, so this first value is a blanket fallback that defeats the compiler's "
                    "definite-assignment check; assign the parameter once, immediately before each return",
                )

    def report(self, file: str, index: int, problem: str) -> Violation:
        line = self.source.count("\n", 0, self.tokens[index].start) + 1
        return Violation(line, f"{file}:{line}: {problem} (context.md rule 13).")


def analyze_source(source: str, file: str = "file") -> list[Violation]:
    holes: list[list[Token]] = []
    offset = int(source.startswith("\ufeff"))
    tokens = tokenize(source[offset:], offset, on_hole=holes.append)
    report = [violation for batch in [tokens, *holes] for violation in Parser(source, batch).lint(file)]
    return sorted(report, key=lambda violation: violation.line)


def main() -> int:
    files = sorted(set(collect_cs_files(NAME, ROOTS, DEFAULT_ROOTS)), key=display_path)
    if not files:
        return 1
    failed = False
    for file in files:
        source = file.read_bytes().decode("utf-8", errors="replace")
        for violation in analyze_source(source, display_path(file).replace(os.sep, "/")):
            print(violation.message, file=sys.stderr)
            failed = True
    print(f"[{NAME}] {len(files)} file(s) scanned")
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
