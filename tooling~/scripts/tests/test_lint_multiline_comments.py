"""Contract tests for the multiline-comments gate and its source rewrites."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from codecs import BOM_UTF8
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from csharp_production_scan import REPO_ROOT
from lint_multiline_comments import ROOTS_VARIABLE, duplicate_blocks, plan_fix, scan

SCRIPT = Path(__file__).resolve().parents[1] / "lint_multiline_comments.py"


def lint(root: Path, *args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(SCRIPT), *args],
        cwd=REPO_ROOT,
        env={**os.environ, ROOTS_VARIABLE: str(root)},
        capture_output=True,
        text=True,
        check=False,
    )


class MultilineCommentTests(unittest.TestCase):
    def test_only_consecutive_comment_only_lines_form_a_run(self) -> None:
        for source in (
            "// one",
            "/// <summary>\n/// Text.\n/// </summary>",
            "// first\n\n// second",
            "// first\n/// doc\n// second",
            "// first\nint x = 1;\n// second",
            "// first\n#if UNITY_EDITOR\n// second",
            "int a = 1; // one\nint b = 2; // two",
            "// one\nint a = 1; // trailing\n// two",
        ):
            with self.subTest(source=source):
                runs, _ = scan(source)
                if "Keep" in source:
                    self.assertEqual([[entry.line for entry in run] for run in runs], [[1, 2], [4, 5]])
                else:
                    self.assertEqual(runs, [])

        for source in ("// first\n// second", "\t// first\n\t// second\n\t// third"):
            with self.subTest(source=source):
                runs, _ = scan("int a;\n" + source)
                self.assertEqual(len(runs), 1)
                self.assertEqual(len(runs[0]), source.count("\n") + 1)
                self.assertEqual(runs[0][0].line, 2)

    def test_literal_and_block_contents_are_untouched(self) -> None:
        for literal_or_block in (
            'var url = "https://example.test/a//b";',
            'var fixture = @"\nnamespace Fixtures\n{\n// first\n// second\n}";',
            'var text = $"a {x} // still text";',
            'var text = $@"a {\n// a hole comment\n// another hole comment\nx}";',
            'var text = $$"""\n// first\n// second\n{{true}}\n""";',
            'var text = $"{@"a\n// first\n// second\nend"}";',
            'char quote = \'"\';\n// single comment',
            "/*\n// inside a block\n// still inside\n*/",
            '#region @"\n#endregion',
        ):
            with self.subTest(source=literal_or_block):
                runs, _ = scan(literal_or_block + "\nint b;\n// actual\n// run")
                self.assertEqual(len(runs), 1)
                self.assertEqual(runs[0][0].line, literal_or_block.count("\n") + 3)
                self.assertEqual(len(runs[0]), 2)

    def test_fix_preserves_indentation_terminators_and_surrounding_code(self) -> None:
        for ending in ("\n", "\r\n", "\r", "\u0085", "\u2028", "\u2029"):
            for suffix in ("", ending, ending + "int b;"):
                with self.subTest(ending=ending, suffix=suffix):
                    before = ending.join(("int a;", "    // outer  ", "    //", "    //   inner\t"))
                    after = ending.join(("int a;", "    /*", "       outer", "", "         inner", "    */"))
                    source = before + suffix
                    runs, _ = scan(source)
                    fix = plan_fix(source, runs[0])
                    self.assertIsNotNone(fix)
                    assert fix is not None
                    start, end, replacement = fix
                    self.assertEqual(source[:start] + replacement + source[end:], after + suffix)

    def test_duplicate_blocks_use_adjacent_significant_words(self) -> None:
        first = "/* Alpha beta gamma delta epsilon */"
        for intervening, second, expected in (
            ("\n", first, [(1, 100)]),
            ("\n\t", "/* Alpha beta gamma delta zeta */", [(1, 67)]),
            (" ", "/* Alpha beta gamma zeta */", []),
            (" ", "/* separate ideas elsewhere */", []),
            ("\nvoid A() {}\n", first, []),
            ("\n/// doc\n", first, []),
            (" ", "", []),
        ):
            with self.subTest(intervening=intervening, second=second):
                source = first + intervening + second
                _, blocks = scan(source)
                self.assertEqual(duplicate_blocks(source, blocks), expected)

        for source in ('var text = "' + first + " " + first + '";', "/* a b */ /* a b */"):
            with self.subTest(source=source):
                _, blocks = scan(source)
                self.assertEqual(duplicate_blocks(source, blocks), [])

    def test_cli_reports_and_converts_a_run_then_scans_clean(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sample = root / "Sample.cs"
            sample.write_bytes(BOM_UTF8 + "// one\r\n// π two\r\n".encode())
            skipped = root / "obj"
            skipped.mkdir()
            (skipped / "Ignored.cs").write_bytes(b"// keep */\n// unchanged")

            red = lint(root)
            self.assertEqual(red.returncode, 1, red.stderr)
            self.assertIn("Sample.cs:1: 2 stacked // comment lines", red.stderr)
            fixed = lint(root, "--fix")
            self.assertEqual(fixed.returncode, 0, fixed.stderr)
            self.assertIn("converted 1 comment run", fixed.stdout)
            self.assertEqual(sample.read_bytes(), BOM_UTF8 + "/*\r\n   one\r\n   π two\r\n*/\r\n".encode())
            green = lint(root)
            self.assertEqual(green.returncode, 0, green.stderr)
            self.assertIn("1 file(s) scanned", green.stdout)

    def test_cli_fix_never_swallows_code_after_a_line_separator(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sample = root / "Sample.cs"
            original = BOM_UTF8 + "// first\u2028class Keep {}\n// second\n".encode()
            sample.write_bytes(original)
            result = lint(root, "--fix")
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(sample.read_bytes(), original)

    def test_cli_fix_reports_unsafe_runs_and_newly_adjacent_duplicates(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sample = root / "Sample.cs"
            sample.write_bytes(
                b"/* alpha beta gamma delta */\n// alpha beta\n// gamma delta\n"
                b"int a;\n// contains */\n// unsafe\n"
            )
            result = lint(root, "--fix")
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn("Sample.cs:5: 2 stacked // comment lines", result.stderr)
            self.assertIn("Sample.cs:1: two block comments restate each other", result.stderr)
            self.assertEqual(
                sample.read_bytes(),
                b"/* alpha beta gamma delta */\n/*\n   alpha beta\n   gamma delta\n*/\n"
                b"int a;\n// contains */\n// unsafe\n",
            )
            red = lint(root)
            self.assertEqual(red.returncode, 1, red.stderr)
            self.assertIn("Sample.cs:1: two block comments restate each other", red.stderr)

    def test_cli_empty_scan_is_an_error(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            result = lint(Path(directory) / "Missing")
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn("checked nothing", result.stderr)


if __name__ == "__main__":
    unittest.main()
