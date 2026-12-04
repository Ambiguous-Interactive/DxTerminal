"""Contract tests for explicit string comparisons in production C#."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from csharp_production_scan import REPO_ROOT
from lint_string_equality import string_equality_violations


class StringEqualityTests(unittest.TestCase):
    def test_ignores_non_string_comparisons_and_literal_data(self) -> None:
        for source in (
            "font.name == defaultFontName",
            "font != null && _persistedFont == null",
            """firstChar == '"' || c != '\\\\'""",
            "index == 0 || count != 1",
            "state == TerminalState.Closed && CurrentFont == font",
            'string.Equals(fieldName, "Array", StringComparison.Ordinal)',
            "string.Equals(font.name, defaultFontName, StringComparison.OrdinalIgnoreCase)",
            "public static bool operator ==(C left, C right) { return left.font == right.font; }",
            r'string note = "if (a == \"b\") it is data";',
            "char pattern = '=';",
            '// if (a == "b") is banned here',
            '/*\n    if (a == "b") is banned here\n*/\nint x = 0;',
            '#warning Avoid a == "b"',
            'Log($"{a > b} and {c == d}");',
            '[Tooltip("Rate from 0 to 1")] public float rate = 0.5f;',
            'var text = """\n    if (a == "b") is data\n    """;',
            "@event != null",
            'Log($$"""literal {name == "on"} and {{name == other}}""");',
            r'Log($"{(name == other):literal == \"text\"}");',
        ):
            with self.subTest(source=source):
                self.assertEqual(list(string_equality_violations(source)), [])

    def test_reports_string_operands_in_each_expression(self) -> None:
        for source in (
            'name == "value"',
            '"value" == name',
            'name != "value"',
            "name == string.Empty",
            "string.Empty != name",
            "name == String.Empty",
            "System.String./* member */Empty == name",
            'name == @"C:\\temp"',
            'name == $"{prefix}"',
            'Log($"{name == "on"}");',
            r'Log($"flag: {name == \"on\"}");',
            'Log($"{name == $"{suffix}"}");',
            'Log($"{$"{suffix}" == name}");',
            'Log($$"""{{name == "on"}}""");',
            'Log($@"{(global::System.String.Empty == name)}");',
            'text == """\n    body\n    """',
            'comparison = (a, b) => a == "b";',
            'if (command is { } c when c == "run") {}',
        ):
            with self.subTest(source=source):
                operator = "!=" if "!=" in source else "=="
                self.assertEqual(list(string_equality_violations(source)), [(1, source.index(operator) + 1)])

    def test_reports_operators_in_source_order(self) -> None:
        source = 'name == $"{suffix != "value"}";'
        self.assertEqual(list(string_equality_violations(source)), [(1, 6), (1, 19)])

    def test_reports_utf16_columns_and_csharp_lines(self) -> None:
        for newline in ("\n", "\r\n", "\r", "\u0085", "\u2028", "\u2029"):
            with self.subTest(newline=newline):
                source = (
                    '\ufeffname == "first";' + newline
                    + '// if (a == "b")' + newline
                    + '  /* 🧪 */ name != "last";'
                )
                self.assertEqual(list(string_equality_violations(source)), [(1, 7), (3, 17)])

    def test_cli_reports_clean_and_violating_sources(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "obj").mkdir()
            (root / "obj" / "Ignored.cs").write_text('name == "ignored"', encoding="utf-8")
            roots = os.pathsep.join((str(root), str(root / "missing")))
            source = root / "Source.cs"
            source.write_text(
                'bool Match(string name) => string.Equals(name, "on", StringComparison.Ordinal);',
                encoding="utf-8-sig",
            )
            clean = self.run_lint(roots, root)
            self.assertEqual(clean.returncode, 0, clean.stderr)
            self.assertEqual(clean.stdout, "[string-equality] 1 file(s) scanned\n")
            self.assertEqual(clean.stderr, "")

            source.write_bytes(b'// Compare names\r\n  bool Match(string name) => name == "on";\r\n')
            failed = self.run_lint(roots, root)
            self.assertEqual(failed.returncode, 1, failed.stderr)
            self.assertEqual(failed.stdout, clean.stdout)
            self.assertIn(
                'Source.cs:2:35: string comparison without an explicit StringComparison: '
                'bool Match(string name) => name == "on";\n',
                failed.stderr,
            )

    def test_cli_rejects_empty_walk(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            result = self.run_lint(str(root / "missing"), root)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertEqual(result.stdout, "")
            self.assertIn("so this run checked nothing", result.stderr)

    def run_lint(self, roots: str, cwd: Path) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(REPO_ROOT / "tooling~" / "scripts" / "lint_string_equality.py")],
            cwd=cwd,
            env={**os.environ, "STRING_EQUALITY_ROOTS": roots},
            capture_output=True,
            text=True,
            check=False,
        )


if __name__ == "__main__":
    unittest.main()
