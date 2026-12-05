"""Ensure tooltips, popup labels, and Unity log messages escape display text."""

from __future__ import annotations

import re
import sys
import unittest
from collections.abc import Iterator
from dataclasses import dataclass
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from csharp_production_scan import REPO_ROOT, scan_cs_files
from lint_braced_bodies import consume_literal, mark_generics, tokenize

SANITIZE = "LogTextSanitizer.Sanitize("
GUI = re.compile(r"\bGUIContent\s+\w+\s*=\s*new\s*\(|\bnew\s+GUIContent\s*\(")
LOG = re.compile(r"\bDebug\.(?:Log|LogError|LogWarning)\s*\(")
JOIN = re.compile(r"^(?:UnityEngine\.)?JoinArguments\s*\(")
VISIBLE_ROOTS = ("Runtime", "Editor", "Packs", "Styles", "Samples~")
NON_NEWLINE = re.compile(r"[^\r\n]")
GROUPS = {"(": ")", "[": "]", "{": "}"}
AFTER_TYPE_ARGUMENTS = frozenset(
    "( ) [ ] { } : ; , . ? ?. ?[ ?? == != | ^ && || & => < is as".split()
)


@dataclass(frozen=True)
class Code:
    masked: str
    holes: tuple[tuple[int, int], ...]


def scan(source: str) -> Code:
    masked: list[str] = []
    holes: list[tuple[int, int]] = []
    index = cursor = 0
    while index < len(source):
        if source.startswith("//", index):
            newline = source.find("\n", index)
            end = len(source) if newline == -1 else newline
        elif source.startswith("/*", index):
            close = source.find("*/", index + 2)
            end = len(source) if close == -1 else close + 2
        else:
            literal = consume_literal(source, index) if source[index] in "\"'@$" else None
            if literal is None:
                index += 1
                continue
            end = literal.end
            holes.extend(literal.holes)
        masked.extend((source[cursor:index], NON_NEWLINE.sub(" ", source[index:end])))
        cursor = index = end
    masked.append(source[cursor:])
    return Code("".join(masked), tuple(holes))


def argument_end(
    masked: str, open_paren: int, *, first_only: bool = False, generic_angles: frozenset[int] = frozenset(),
) -> int | None:
    if masked[open_paren:open_paren + 1] != "(":
        return None
    stack = [")"]
    for index in range(open_paren + 1, len(masked)):
        character = masked[index]
        if character in GROUPS:
            stack.append(GROUPS[character])
        elif character == "<" and index in generic_angles:
            stack.append(">")
        elif character == stack[-1] and (character != ">" or index in generic_angles):
            stack.pop()
            if not stack:
                return index
        elif first_only and character == "," and len(stack) == 1:
            return index
    return None


def wrapped(masked: str, start: int, end: int) -> bool:
    argument = masked[start:end]
    leading = len(argument) - len(argument.lstrip())
    trailing = len(argument.rstrip()) - 1
    if not argument.startswith(SANITIZE, leading):
        return False
    return argument_end(argument, leading + len(SANITIZE) - 1) == trailing


def line(source: str, offset: int) -> int:
    return source.count("\n", 0, offset) + 1


def tooltip_findings(source: str, code: Code) -> Iterator[str]:
    for match in GUI.finditer(code.masked):
        end = argument_end(code.masked, match.end() - 1)
        if end is None:
            continue
        for start, close in code.holes:
            if match.end() <= start and close <= end:
                expression = source[start:close].strip()
                if not expression.startswith(SANITIZE):
                    yield f"line {line(source, start)}: {expression}"


def popup_finding(code: Code) -> bool:
    return "EditorGUILayout.Popup(" in code.masked and "LogTextSanitizer." not in code.masked


def generic_angle_offsets(source: str) -> frozenset[int]:
    tokens = tokenize(source, on_hole=lambda _: None)

    def accepts_span(start: int, close: int) -> bool:
        # A relational expression in the context argument can have its own >.
        if close + 1 == len(tokens):
            return False
        following = tokens[close + 1]
        return following.text in AFTER_TYPE_ARGUMENTS or (
            following.kind == "ident" and start >= 2 and tokens[start - 2].text in {"is", "case", "out"}
        )

    return frozenset(tokens[index].start for index in mark_generics(tokens, accepts_span=accepts_span))


def log_findings(source: str, code: Code) -> Iterator[str]:
    matches = tuple(LOG.finditer(code.masked))
    if not matches:
        return
    generic_angles = generic_angle_offsets(source) if "<" in code.masked else frozenset()
    for match in matches:
        start = match.end()
        end = argument_end(code.masked, start - 1, first_only=True, generic_angles=generic_angles)
        if end is None:
            continue
        holes = [source[hole:close].strip() for hole, close in code.holes if start <= hole and close <= end]
        direct = JOIN.match(code.masked[start:end].lstrip()) is not None
        if (holes or direct) and not wrapped(code.masked, start, end):
            message = "JoinArguments output" if direct else ", ".join(holes)
            yield f"line {line(source, start - 1)}: {message}"


class DisplayTextTests(unittest.TestCase):
    def test_shipped_sources(self) -> None:
        findings: list[str] = []
        files = [file for root in VISIBLE_ROOTS for file in scan_cs_files(REPO_ROOT / root) if file.is_file()]
        self.assertTrue(files, "no shipped C# files were scanned")
        for file in files:
            source = file.read_bytes().decode("utf-8", errors="replace")
            code = scan(source)
            path = file.relative_to(REPO_ROOT).as_posix()
            findings.extend(f"{path} {entry}" for entry in tooltip_findings(source, code))
            findings.extend(f"{path} {entry}" for entry in log_findings(source, code))
            if popup_finding(code):
                findings.append(f"{path} popup labels must reach LogTextSanitizer")
        self.assertEqual(findings, [])

    def test_control_order_warning_remains_covered_in_live_source(self) -> None:
        file = REPO_ROOT / "Runtime/CommandTerminal/Input/TerminalKeyboardController.cs"
        text = file.read_text(encoding="utf-8-sig")
        self.assertRegex(text, r"Debug\.LogWarning\(\s*LogTextSanitizer\.Sanitize\(")

    def test_tooltip_shapes(self) -> None:
        for source, expected in (
            ('GUIContent tip = new(\n    "Set Theme",\n    $"Will set {theme}"\n);', ["line 3: theme"]),
            ('GUIContent tip = new("Set Theme", $"Will set {theme}");', ["line 1: theme"]),
            ('GUIContent tip = new("Set Theme", $"Will set {LogTextSanitizer.Sanitize(theme)}");', []),
            ('GUIContent tip = new(\n"Label",\n@"a""b (c) {d}",\n$"Will set {name}"\n);', ["line 4: name"]),
            ('// GUIContent tip = new("x", $"raw {name}");', []),
            ('/* GUIContent tip = new("x", $"raw {name}"); */', []),
            ('var text = @"GUIContent = new(""x"", $""raw {name}"")";', []),
            ('public override float GetPropertyHeight(SerializedProperty property, GUIContent label)', []),
            ('GUIContent tip = new("a", $@"Will set {name} now");', ["line 1: name"]),
            ('GUIContent tip = new("a", $@"literal {{name}} text");', []),
            ('GUIContent tip = new("a", $@"Will set {LogTextSanitizer.Sanitize(name)}");', []),
            ('var tip = new GUIContent("a", $$"""name {{value}}""");', ["line 1: value"]),
        ):
            with self.subTest(source=source):
                self.assertEqual(list(tooltip_findings(source, scan(source))), expected)

    def test_popup_requires_code_reference(self) -> None:
        for source, expected in (
            ('string a = "a"; // LogTextSanitizer.Sanitize\nstring b = "b"; EditorGUILayout.Popup(0,names);', True),
            ('Debug.Log("LogTextSanitizer.Sanitize"); EditorGUILayout.Popup(0,names);', True),
            ('LogTextSanitizer.SanitizeInto(names, ref labels); EditorGUILayout.Popup(0,labels);', False),
        ):
            with self.subTest(source=source):
                self.assertEqual(popup_finding(scan(source)), expected)

    def test_log_message_shapes(self) -> None:
        for source, expected in (
            ('Debug.Log($"Will set the theme to {theme}.", this);', ["line 1: theme"]),
            ('UnityEngine.Debug.Log($"count {count} ms");', ["line 1: count"]),
            ('Debug.LogWarning(\n$"assembly {assemblyName} failed"\n);', ["line 1: assemblyName"]),
            ('Debug.Log(LogTextSanitizer.Sanitize($"Will set {theme}."), this);', []),
            ('Debug.LogWarning(\nLogTextSanitizer.Sanitize($"assembly {name} failed" + $" ({reason})"),\nthis);', []),
            ('Debug.Log(LogTextSanitizer.Sanitize(currentFont == null ? $"a {font.name}" : $"b {font.name}"), this);', []),
            ('Debug.LogError("Cannot set null font.", this);', []),
            ('Debug.Log(Format<Pair<A, B>>($"name {value}"));', ["line 1: value"]),
            ('Debug.Log(Pair<A, B>.Format($"name {value}"), this);', ["line 1: value"]),
            ('Debug.Log(LogTextSanitizer.Sanitize(Format<Pair<A, B>>($"name {value}")), this);', []),
            ('Debug.Log(left < right, context > floor ? $"other {value}" : null);', []),
            ('Debug.Log(left < right, context >> 1 == 0 ? $"other {value}" : null);', []),
            ('Debug.Log(model is Pair<A, B> pair ? $"found {pair}" : "");', ["line 1: pair"]),
            ('Debug.Log(new Pair<A, B> { Name = $"name {value}" }, this);', ["line 1: value"]),
            ('Debug.Log(message);', []),
            ('Debug.LogFormat("legacy {0}", name);', []),
            ('Debug.DrawLine(a, b);', []),
            ('Logger.Debug.Log($"constant");', []),
            ('UnityEngine.Debug.Log(JoinArguments(args));', ["line 1: JoinArguments output"]),
            ('UnityEngine.Debug.Log(LogTextSanitizer.Sanitize(JoinArguments(args)));', []),
            ('UnityEngine.Debug.Log(SomeOther(JoinArguments(args)));', []),
            ('// Debug.Log($"raw {name} in a line comment");', []),
            ('/* Debug.Log($"raw {name} in a block comment"); */', []),
            (r'var s = "Debug.Log($\"raw {name} in a string\");";', []),
            ('Debug.Log(LogTextSanitizer.Sanitize($"theme {theme} set"), this);', []),
            ('Debug.LogWarning($"Missing: [{string.Join(", ", missingControls)}]." + " intentional?", this);',
             ['line 1: string.Join(", ", missingControls)']),
            ('Debug.LogWarning(LogTextSanitizer.Sanitize($"Missing: [{string.Join(", ", missingControls)}]."), this);', []),
            ('Debug.Log($"values [{string.Join("; ", items.Select(i => i["key"]))}]");',
             ['line 1: string.Join("; ", items.Select(i => i["key"]))']),
            (r"""Debug.Log($"flag {value is '\'' ? "quote" : "plain"} end");""",
             [r"""line 1: value is '\'' ? "quote" : "plain" """.strip()]),
            ('Debug.Log($"outer {string.Concat($"inner {nested}")} tail");',
             ['line 1: string.Concat($"inner {nested}")']),
            ('Debug.Log(LogTextSanitizer.Sanitize($"outer {string.Concat($"inner {nested}")} tail"));', []),
            (r'Debug.Log($@"scanning {directory} \\server\{shared} now");', ["line 1: directory, shared"]),
            ('Debug.Log(@$"found {count} in ""{directory}""");', ["line 1: count, directory"]),
            (r'Debug.Log(LogTextSanitizer.Sanitize($@"scanning {directory} \\server\{shared} now"));', []),
            ('Debug.Log(LogTextSanitizer.Sanitize(@"scanning $directory ""x"""));', []),
        ):
            with self.subTest(source=source):
                self.assertEqual(list(log_findings(source, scan(source))), expected)


if __name__ == "__main__":
    unittest.main()
