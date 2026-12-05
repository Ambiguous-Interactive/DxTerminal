"""Contract tests for the comparison-direction linter.

Cases adapted from unity-helpers under the MIT license.
"""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from lint_comparison_direction import Edit, apply_edits, comparisons_in, plan_fix

EXEMPT = (
    ('a generic closer', 'Dictionary<string, List<int>> map = null;'),
    ('a nested generic closer', 'Func<int, Func<int, bool>> f = null;'),
    ('a tuple inside a generic', 'Dictionary<string, (int Line, string Text)> d = new();'),
    ('a tuple type argument', 'Buffers<(string, Func<object, object>)>.List.Get();'),
    ('a lambda arrow', 'Func<int, int> f = x => x;'),
    ('a right shift', 'int y = value >> 2;'),
    ('a shift assignment', 'value >>= 2;'),
    ('a relational pattern', 'bool ok = c is >= (char)65 and <= (char)90;'),
    ('a property pattern', 'bool ok = obj is { Count: > 0 };'),
    ('a switch-expression arm', 'int r = v switch { > 5 => 1, _ => 0 };'),
    ('a switch-statement label', 'switch (v) { case > 1: break; }'),
    ('an or-pattern', 'bool ok = value is < 0 or > 100;'),
    ('an operator declaration', 'public static bool operator >(A a, A b) => false;'),
    ('a line comment', '// count > 0'),
    ('a block comment', '/* count > 0 */'),
    ('a doc comment', '/// <summary>count > 0</summary>'),
    ('a string literal', 'string s = "a > b";'),
    ('a verbatim string literal', 'string s = @"a > b";'),
    ('a character literal', "char c = '>';"),
    ('a generic constraint', 'void M<T>() where T : IComparable<T> { }'),
    ('a pointer dereference', 'unsafe { int v = p->field; }'),
    ('a raw string literal', 'string s = """a > b""";'),
)

FLAGGED = (
    ('a plain greater-than', 'if (a > b) { }', 1),
    ('a greater-or-equal', 'if (a >= b) { }', 1),
    ('a comparison beside a generic', 'if (Comparer<int>.Default.Compare(a, b) > 0) { }', 1),
    ('a comparison after a less-than', 'if (a < b && c > d) { }', 1),
    ('a numeric argument cannot form a generic', 'Use(a < 0, b > c);', 1),
    ('a loop condition', 'for (int i = n; i > 0; i--) { }', 1),
    ('an indexer comparison', 'if (arr[i] >= arr[j]) { }', 1),
    ('a comparison inside a lambda body', 'Func<int, bool> f = x => x > 0;', 1),
    ('a comparison in an interpolation hole', 'string s = $"{x > y}";', 1),
    ('a comparison in an interpolation hole beside an escaped quote', 'string s = $"{x > \\"y\\"}";', 1),
    ('a comparison after an interpolated string with an escaped quote in its hole', 'string s = $"a {\\"b\\"}";\nif (i > 0) { }', 1),
    ('a comparison after an increment', 'if (i++ > 0) { }', 1),
    ('both operators on one line', 'if (a > b && c >= d) { }', 2),
    ('a property pattern beside a comparison', 'if (o is { Count: > 0 } && n > 0) { }', 1),
)


class ComparisonDirectionTests(unittest.TestCase):
    def test_exempt_shapes(self) -> None:
        for name, source in EXEMPT:
            with self.subTest(name=name):
                self.assertEqual(comparisons_in(source), [])

    def test_flagged_shapes(self) -> None:
        for name, source, count in FLAGGED:
            with self.subTest(name=name):
                self.assertEqual(len(comparisons_in(source)), count)

    def test_rewrites(self) -> None:
        for source, expected in (
            ("if (a > b) { }", "if (b < a) { }"),
            ("if (index >= 0) { }", "if (0 <= index) { }"),
            ("if (list.Count > 0) { }", "if (0 < list.Count) { }"),
            ("if (a + b > c * d) { }", "if (c * d < a + b) { }"),
            ("if (a > b && c > d) { }", "if (b < a && d < c) { }"),
            ("int r = a > b ? 1 : 2;", "int r = b < a ? 1 : 2;"),
            ("if (GetCount() > 0) { }", "if (0 < GetCount()) { }"),
            ('Write($"x: {a > b}");', 'Write($"x: {b < a}");'),
            ('Write($"{a > b} and {c >= d}");', 'Write($"{b < a} and {d <= c}");'),
            ("if (x > @return) { }", "if (@return < x) { }"),
            ("if (x > y + when) { }", "if (y + when < x) { }"),
            ("if (yield + x > obj.when) { }", "if (obj.when < yield + x) { }"),
            ("case int x when x > 0: break;", "case int x when 0 < x: break;"),
            ("if (values?[index] > limit) { }", "if (limit < values?[index]) { }"),
            ('var s = $""" {limit > values?[index]} """;', 'var s = $""" {values?[index] < limit} """;'),
        ):
            with self.subTest(source=source):
                plans = [plan_fix(source, item) for item in comparisons_in(source)]
                self.assertTrue(plans)
                self.assertTrue(all(isinstance(plan, Edit) for plan in plans), plans)
                self.assertEqual(apply_edits(source, [p for p in plans if isinstance(p, Edit)]), expected)

    def test_refuses_partial_or_unsafe_rewrites(self) -> None:
        for source in (
            "if (Next() > Peek()) { }",
            "if (i > i++) { }",
            "if ((a = Read()) > a) { }",
            "if (Read() > state.Count) { }",
            "if (\n    someVeryLongName\n    > other) { }",
            "if (Read<int>() > 0) { }",
            "if (a >> b > c) { }",
        ):
            with self.subTest(source=source):
                found = comparisons_in(source)
                self.assertEqual(len(found), 1)
                self.assertIsInstance(plan_fix(source, found[0]), str)

    def test_raw_interpolation_hole_ignores_surrounding_text(self) -> None:
        source = 'Write($$"""a > b {{x >= y}} m > n""");'
        found = comparisons_in(source)
        self.assertEqual(len(found), 1)
        self.assertEqual(plan_fix(source, found[0]), Edit(source.index("x"), source.index("y") + 1, "y <= x"))

    def test_cli_empty_red_fix_and_green(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            env = {**os.environ, "COMPARISON_DIRECTION_ROOTS": directory}
            command = [sys.executable, str(SCRIPTS / "lint_comparison_direction.py")]
            empty = subprocess.run(command, env=env, capture_output=True, text=True)
            self.assertEqual(empty.returncode, 1, empty.stderr)
            self.assertIn("checked nothing", empty.stderr)
            file = Path(directory) / "Sample.cs"
            file.write_bytes(b"\xef\xbb\xbfclass Sample { bool M(int a, int b) => a > b; }\r\n")

            red = subprocess.run(command, env=env, capture_output=True, text=True)
            self.assertEqual(red.returncode, 1, red.stderr)
            self.assertIn("Sample.cs:1:43:", red.stderr)

            fixed = subprocess.run([*command, "--fix"], env=env, capture_output=True, text=True)
            self.assertEqual(fixed.returncode, 0, fixed.stderr)
            self.assertEqual(file.read_bytes(), b"\xef\xbb\xbfclass Sample { bool M(int a, int b) => b < a; }\r\n")
            green = subprocess.run(command, env=env, capture_output=True, text=True)
            self.assertEqual(green.returncode, 0, green.stderr)


if __name__ == "__main__":
    unittest.main()
