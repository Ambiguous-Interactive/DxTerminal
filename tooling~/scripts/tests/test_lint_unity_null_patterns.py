"""Contract tests for the Unity null assertion gate and its fixer."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from codecs import BOM_UTF8
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from lint_unity_null_patterns import apply_fixes, violations

SCRIPT = Path(__file__).resolve().parents[1] / "lint_unity_null_patterns.py"


class UnityNullPatternTests(unittest.TestCase):
    def test_exempt_text(self) -> None:
        for source in (
            'var hint = "call Assert.IsNull(x) first";',
            'var source = @"\n    Assert.IsNull(fixture);\n";',
            'var text = $"see Assert.IsNotNull(x)";',
            "char c = '(';",
            "// Assert.IsNull(x);",
            "/*\nAssert.IsNull(x);\n*/",
            "#region Assert.IsNull calls",
            "ΔAssert.IsNull(x);",
        ):
            with self.subTest(source=source):
                self.assertEqual(list(violations(source)), [])

    def test_executable_interpolation_holes(self) -> None:
        for source in (
            'var text = $"{Render(() => { Assert.IsNull(x); })}";',
            'var text = $$"""{{Render(() => { Assert.IsNull(x); })}}""";',
            'var text = $"{Render($"{Render(() => { Assert.IsNull(x); })}")}";',
        ):
            with self.subTest(source=source):
                found = list(violations(source))
                self.assertEqual([(hit.line, hit.column) for hit in found], [(1, source.index("Assert") + 1)])
                self.assertEqual(
                    apply_fixes(source, found), (source.replace("Assert.IsNull(x)", "Assert.That(x == null)"), 1),
                )

    def test_fixes_assertions_in_outer_calls_and_their_interpolated_messages(self) -> None:
        source = 'Assert.IsNull(x, $"{Render(() => { Assert.IsNotNull(y); })}");'
        expected = 'Assert.That(x == null, $"{Render(() => { Assert.That(y != null); })}");'
        self.assertEqual(apply_fixes(source, list(violations(source))), (expected, 2))

    def test_report_kind_and_utf16_position(self) -> None:
        for newline in ("\n", "\r\n", "\r", "\u0085", "\u2028", "\u2029"):
            source = f"// comment{newline}/*😀*/ NUnit.Framework.Assert.IsNull(x); Assert.IsNotNull(y);"
            with self.subTest(newline=newline):
                self.assertEqual(
                    [(hit.line, hit.column, hit.method.text) for hit in violations(source)],
                    [(2, 24, "IsNull"), (2, 42, "IsNotNull")],
                )

    def test_exact_fixes(self) -> None:
        for source, expected in (
            ("Assert.IsNull(value);", "Assert.That(value == null);"),
            ("Assert.IsNotNull(value);", "Assert.That(value != null);"),
            ('Assert.IsNotNull(error, "queues an error");', 'Assert.That(error != null, "queues an error");'),
            ('Assert.IsNull(error, $"ran {name}");', 'Assert.That(error == null, $"ran {name}");'),
            ('Assert.IsNull(\n    shell.X,\n    "message"\n);', 'Assert.That(\n    shell.X == null,\n    "message"\n);'),
            ("NUnit.Framework.Assert.IsNull(x);", "NUnit.Framework.Assert.That(x == null);"),
            ("Assert . /*c*/ IsNull \n ( x );", "Assert . /*c*/ That \n ( x == null );"),
            ("Assert./*c*/IsNull(x);", "Assert./*c*/That(x == null);"),
            ("Assert.\n  IsNotNull(x);", "Assert.\n  That(x != null);"),
            ('Assert . IsNull ( x , "msg" );', 'Assert . That ( x == null , "msg" );'),
            ('Assert.IsNull(Pair(a, b), "message");', 'Assert.That(Pair(a, b) == null, "message");'),
            ("Assert.IsNull(grid[a, b]);", "Assert.That(grid[a, b] == null);"),
            ("Assert.IsNull(grid?[a, b]);", "Assert.That(grid?[a, b] == null);"),
            ("Assert.IsNull(@class);", "Assert.That(@class == null);"),
            ("Assert.IsNotNull((from item in items select item));",
             "Assert.That((from item in items select item) != null);"),
            ('Assert.IsNotNull(new object[] { first, second }, "message");',
             'Assert.That(new object[] { first, second } != null, "message");'),
            ("Assert.IsNull(subject // retain comment\n);",
             "Assert.That(subject == null // retain comment\n);"),
        ):
            with self.subTest(source=source):
                self.assertEqual(apply_fixes(source, list(violations(source))), (expected, 1))

    def test_fixer_leaves_ambiguous_subjects_and_partial_calls(self) -> None:
        for source in (
            "Assert.IsNull(c ? a : b);",
            "Assert.IsNull(a ?? b);",
            "Assert.IsNull(a = b);",
            "Assert.IsNull(factory.Create<A, B>());",
            "Assert.IsNull(anObject: x);",
            "Assert.IsNull(default);",
            "Assert.IsNull(new());",
            "Assert.IsNull((default));",
            "Assert.IsNull((new()));",
            "Assert.IsNull(a is not null);",
            "Assert.IsNull(from item in items select item);",
            "Assert.IsNull([a, b]);",
            "Assert.IsNull(x;",
            "Assert.IsNull();",
            "Assert.IsNull(\n#if FLAG\nx\n#else\ny\n#endif\n);",
        ):
            with self.subTest(source=source):
                found = list(violations(source))
                self.assertEqual(len(found), 1)
                self.assertEqual(apply_fixes(source, found), (source, 0))

    def run_linter(self, roots: Path, *args: str) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(SCRIPT), *args],
            check=False,
            capture_output=True,
            text=True,
            env={**os.environ, "UNITY_NULL_ROOTS": str(roots)},
        )

    def test_cli_red_fix_and_rescan_with_bom_and_crlf(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            sample = root / "Sample.cs"
            sample.write_bytes(BOM_UTF8 + b'int a = 1;\r\nAssert.IsNull(x);\r\nAssert.IsNotNull(y, "msg");\r\n')
            red = self.run_linter(root)
            self.assertEqual(red.returncode, 1)
            self.assertIn("Sample.cs:2:1: Assert.IsNull", red.stderr)
            self.assertIn("Sample.cs:3:1: Assert.IsNotNull", red.stderr)
            fixed = self.run_linter(root, "--fix")
            self.assertEqual(fixed.returncode, 0, fixed.stderr)
            self.assertIn("converted 2 assert call", fixed.stdout)
            self.assertEqual(
                sample.read_bytes(),
                BOM_UTF8 + b'int a = 1;\r\nAssert.That(x == null);\r\nAssert.That(y != null, "msg");\r\n',
            )
            green = self.run_linter(root)
            self.assertEqual(green.returncode, 0, green.stderr)

    def test_cli_reports_unfixed_assertions(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            sample = root / "Sample.cs"
            sample.write_bytes(b"Assert.IsNull(a); Assert.IsNull(a ?? b);")
            fixed = self.run_linter(root, "--fix")
            self.assertEqual(fixed.returncode, 1)
            self.assertIn("converted 1 assert call", fixed.stdout)
            self.assertIn("Sample.cs:1:19: Assert.IsNull", fixed.stderr)
            self.assertEqual(sample.read_bytes(), b"Assert.That(a == null); Assert.IsNull(a ?? b);")

    def test_cli_rejects_empty_scan(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            result = self.run_linter(Path(temporary) / "Missing")
            self.assertEqual(result.returncode, 1)
            self.assertIn("checked nothing", result.stderr)


if __name__ == "__main__":
    unittest.main()
