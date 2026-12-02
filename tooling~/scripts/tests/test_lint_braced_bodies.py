"""Red-green tests for tooling~/scripts/lint_braced_bodies.py (issue #325).

The braced-body linter's contract suite. The negative cases carry the
weight: braced lambda bodies, switch-expression arms (constant, tuple, and
property patterns, nested switch expressions, braced lambdas inside arm
expressions), statement switches, arrows inside literals and comments, and
generic commas must all stay silent, or the sweep flags legal code. The
positive cases pin every member kind and the lambda placements the #325
migration hits, plus the reporting surface (line, column, [braced-bodies]
prefix) and the CLI (fixture roots through BRACED_BODIES_ROOTS, exit codes,
the nothing-scanned guard).
"""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

TESTS_DIR = Path(__file__).resolve().parent
SCRIPTS_DIR = TESTS_DIR.parent
REPO_ROOT = SCRIPTS_DIR.parent
LINTER_SCRIPT = SCRIPTS_DIR / "lint_braced_bodies.py"

sys.path.insert(0, str(SCRIPTS_DIR))

import lint_braced_bodies  # noqa: E402


def violations_of(source: str) -> list[lint_braced_bodies.Violation]:
    return lint_braced_bodies.expression_body_violations(source)


# Shapes whose `=>` arrows are all legal. Every one stays silent.
EXEMPT: list[tuple[str, str]] = [
    ("a braced lambda body in a call", "list.Sort((a, b) => { return a - b; });"),
    ("an empty braced lambda body", "onClick.AddListener(() => { });"),
    ("a braced lambda assigned to a field", "System.Func<int> make = () => { return 1; };"),
    ("switch expression arms", "int y = x switch { 1 => 2, _ => 3 };"),
    ("tuple pattern arms", "_ = pair switch { (1, 2) => 3, _ => 4 };"),
    ("property pattern arms", "_ = entry switch { { Count: 0 } => 1, _ => 2 };"),
    (
        "a nested switch expression inside an arm",
        "_ = x switch { 1 => y switch { 2 => 3, _ => 4 }, _ => 5 };",
    ),
    (
        "a braced lambda inside an arm's expression",
        "_ = x switch { 1 => Pick(() => { return 2; }), _ => 3 };",
    ),
    (
        "an arm expression holding a nested switch expression",
        "_ = x switch { 1 => y switch { 2 => 3, _ => 4 }, _ => 5 };",
    ),
    (
        "a statement switch holding a braced lambda",
        "switch (value) { case 1: Run(() => { Step(); }); break; }",
    ),
    ("arrows inside a verbatim string", "var source = @\"\n() => 1\n\";"),
    (
        "arrows inside an interpolated literal around the hole",
        "var text = $\"() => 1 {x} => 2\";",
    ),
    (
        "a closing brace inside a hole comment is not a boundary",
        "var f = $\"{F(/* }} */ x => { return x; })}\";",
    ),
    (
        "holes of a raw interpolated literal are scanned",
        "var f = $\"\"\"intro {x => { return x; }} outro\"\"\";",
    ),
    (
        "raw interpolated holes take doubled braces for two dollars",
        "var f = $$\"\"\"{{ list.Count(x => { return x.Live; }) }}\"\"\";",
    ),
    (
        "escaped braces stay literal text",
        "var text = $\"{{x}}\";",
    ),
    (
        "format text after the alignment comma is not code",
        "var t = $\"{v,10}\";",
    ),
    (
        "a format specifier holding an arrow is not a lambda",
        "var f = $\"{value:=>}\";",
    ),
    (
        "a parenthesized ternary in a hole stays expression",
        "var t = $\"{(c ? a : b)}\";",
    ),
    (
        "a null-conditional operator is not a ternary opener",
        "var t = $\"{value?.ToString():=>}\";",
    ),
    (
        "null coalescing inside a hole keeps the format colon working",
        "var t = $\"{(x ?? y).ToString(F2)}\";",
    ),
    (
        "a switch expression's arms inside a hole stay arms",
        "_ = $\"The policy for {s switch { > 90 => \"Unlimited\", _ => \"Limited\" }}\";",
    ),
    (
        "an indexer's commas do not reset a switch arm",
        "_ = x switch { 1 => obj[0, y => { return y; }], _ => 0 };",
    ),
    (
        "literal braces around a braced lambda in a raw hole",
        "var s = $$\"\"\" {{{x => { return x; }}}} \"\"\";",
    ),
    ("arrows inside comments", "// x => x\n/* => */ int a = 1;"),
    (
        "generic commas between braced lambda bodies",
        "Register<int, string>((x) => { return x; }, (s) => { return s; });",
    ),
    ("a raw string containing arrows", "var doc = \"\"\"\n() => 1\n\"\"\";"),
    ("an auto-property without an arrow body", "public int X { get; set; }"),
    (
        "preprocessor lines around a braced body",
        "#if UNITY_EDITOR\npublic int X { get { return 1; } }\n#endif",
    ),
]

# Shapes that ARE expression bodies: (name, source, expected violation count).
CAUGHT: list[tuple[str, str, int]] = [
    ("an expression-bodied method", "public int Add(int a, int b) => a + b;", 1),
    ("an expression-bodied void method", "public void Run() => Do();", 1),
    ("an expression-bodied constructor", "public Slot(int x) => _x = x;", 1),
    (
        "an expression-bodied operator",
        "public static bool operator ==(Slot a, Slot b) => a.Equals(b);",
        1,
    ),
    ("an expression-bodied property", "public int X => _x;", 1),
    ("an expression-bodied getter", "public int X { get => _x; }", 1),
    (
        "expression-bodied accessors, one violation each",
        "public int X { get => _x; set => _x = value; }",
        2,
    ),
    ("an expression-bodied local function", "int Local() => 1;", 1),
    ("an expression lambda in a call", "Find(predicate: x => x.Live);", 1),
    (
        "an expression lambda in a field initializer",
        "private readonly System.Func<int> _make = () => 1;",
        1,
    ),
    (
        "an expression lambda inside a ternary",
        "var pick = ready ? new System.Func<int>(() => 1) : Other;",
        1,
    ),
    (
        "an expression lambda inside an interpolated hole",
        "var text = $\"{list.Count(x => x.Live)}\";",
        1,
    ),
    (
        "an unbraced lambda inside an arm's expression",
        "_ = x switch { 1 => Pick(() => 2), _ => 3 };",
        1,
    ),
    (
        "an arm whose whole expression is an unbraced lambda",
        "System.Func<int, int> f = value switch { 0 => x => x, _ => x => x + 1 };",
        2,
    ),
    (
        "lambdas nested in lambdas, one violation each",
        "Feed(x => G(y => y));",
        2,
    ),
    (
        "an unbraced lambda inside a raw interpolated hole",
        "var f = $\"\"\"{x => x}\"\"\";",
        1,
    ),
    (
        "a hole comment does not end the hole early",
        "var f = $\"{F(/* }} */ x => x)}\";",
        1,
    ),
    (
        "raw interpolated holes with doubled braces",
        "var f = $$\"\"\"{{x => x}}\"\"\";",
        1,
    ),
    (
        "an indexer comma does not hide a lambda from an arm",
        "_ = x switch { 1 => obj[0, y => y], _ => 0 };",
        1,
    ),
    (
        "literal braces around an unbraced lambda in a raw hole",
        "var s = $$\"\"\" {{{x => x}}} \"\"\";",
        1,
    ),
    (
        "generic commas do not reset a switch arm",
        "Func<int, int> f = mode switch { 0 => Check<int, int>(1) is int ? x => x : 0, _ => 1 };",
        1,
    ),
    (
        "adjacent hole and initializer closes do not swallow the rest of the file",
        "var s = $\"{new { X = 1 }}\";\npublic int Bad => 1;",
        1,
    ),
]


class ExemptShapes(unittest.TestCase):
    def test_exempt_shapes_stay_silent(self) -> None:
        for name, source in EXEMPT:
            with self.subTest(name):
                self.assertEqual(violations_of(source), [])


class CaughtShapes(unittest.TestCase):
    def test_expression_bodies_are_caught(self) -> None:
        for name, source, expected in CAUGHT:
            with self.subTest(name):
                self.assertEqual(len(violations_of(source)), expected)


class Reporting(unittest.TestCase):
    def test_violations_report_one_based_line_and_column(self) -> None:
        source = "int a;\npublic int X => 1;"
        (violation,) = violations_of(source)
        self.assertEqual(violation.line, 2)
        self.assertEqual(source.split("\n")[1].index("=>") + 1, violation.column)

    def test_every_arrow_points_at_its_column(self) -> None:
        source = "public int X { get => _x; set => _x = value; }"
        columns = [violation.column for violation in violations_of(source)]
        self.assertEqual(columns, [source.index("=>") + 1, source.rindex("=>") + 1])


def run_scanner(roots: list[str], files: dict[str, str]) -> subprocess.CompletedProcess[str]:
    """Run the linter CLI over a fixture tree through BRACED_BODIES_ROOTS,
    the override the pre-commit hook and CI never set."""
    with tempfile.TemporaryDirectory() as temporary:
        fixture_root = Path(temporary)
        for relative, content in files.items():
            target = fixture_root / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(content, encoding="utf-8")
        environment = dict(os.environ)
        environment["BRACED_BODIES_ROOTS"] = os.pathsep.join(
            str(fixture_root / root) for root in roots
        )
        return subprocess.run(
            [sys.executable, str(LINTER_SCRIPT)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            env=environment,
            timeout=120,
        )


class CommandLine(unittest.TestCase):
    def test_the_scan_reports_the_violating_file_and_exits_1(self) -> None:
        result = run_scanner(
            ["pkg"],
            {
                "pkg/Clean.cs": "public int X { get { return 1; } }\n",
                "pkg/Bodies.cs": "public int X => 1;\n",
            },
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("pkg/Bodies.cs:1:", result.stderr)
        self.assertIn("[braced-bodies]", result.stderr)
        self.assertNotIn("Clean.cs", result.stderr)

    def test_the_scan_passes_when_every_file_is_braced(self) -> None:
        result = run_scanner(["pkg"], {"pkg/Clean.cs": "public int X { get { return 1; } }\n"})
        self.assertEqual(result.returncode, 0)

    def test_a_walk_that_matches_nothing_fails_loudly(self) -> None:
        result = run_scanner(["pkg"], {"pkg/Readme.md": "# nothing\n"})
        self.assertEqual(result.returncode, 1)
        self.assertIn("no C# files were found", result.stderr)

    def test_a_missing_configured_root_fails_instead_of_scanning_less(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            fixture_root = Path(temporary)
            (fixture_root / "pkg").mkdir()
            (fixture_root / "pkg" / "Clean.cs").write_text(
                "public int X { get { return 1; } }\n", encoding="utf-8"
            )
            environment = dict(os.environ)
            environment["BRACED_BODIES_ROOTS"] = os.pathsep.join(
                [str(fixture_root / "pkg"), str(fixture_root / "missing")]
            )
            result = subprocess.run(
                [sys.executable, str(LINTER_SCRIPT)],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=environment,
                timeout=120,
            )
        self.assertEqual(result.returncode, 1)
        self.assertIn("scan root(s) do not exist", result.stderr)
        self.assertNotIn("1 file(s)", result.stderr)

    def test_a_file_root_scans_exactly_that_file(self) -> None:
        # A stage pins specific flat files in a directory whose
        # subdirectories are already converted: the file root contributes
        # that file alone, so the directory root beside it does not widen
        # the pin.
        with tempfile.TemporaryDirectory() as temporary:
            fixture_root = Path(temporary)
            (fixture_root / "flat").mkdir()
            (fixture_root / "nested").mkdir()
            (fixture_root / "flat" / "Bodies.cs").write_text(
                "public int X => 1;\n", encoding="utf-8"
            )
            (fixture_root / "flat" / "Clean.cs").write_text(
                "public int X { get { return 1; } }\n", encoding="utf-8"
            )
            (fixture_root / "nested" / "Deep.cs").write_text(
                "public int Y => 2;\n", encoding="utf-8"
            )
            environment = dict(os.environ)
            environment["BRACED_BODIES_ROOTS"] = os.pathsep.join(
                [str(fixture_root / "nested"), str(fixture_root / "flat" / "Bodies.cs")]
            )
            result = subprocess.run(
                [sys.executable, str(LINTER_SCRIPT)],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=environment,
                timeout=120,
            )
        self.assertEqual(result.returncode, 1)
        self.assertIn("flat/Bodies.cs:1:", result.stderr)
        self.assertIn("nested/Deep.cs:1:", result.stderr)
        self.assertNotIn("Clean.cs", result.stderr)

    def test_a_non_cs_file_root_is_a_loud_nothing_not_a_pass(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            fixture_root = Path(temporary)
            (fixture_root / "Notes.md").write_text("# nothing\n", encoding="utf-8")
            environment = dict(os.environ)
            environment["BRACED_BODIES_ROOTS"] = str(fixture_root / "Notes.md")
            result = subprocess.run(
                [sys.executable, str(LINTER_SCRIPT)],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=environment,
                timeout=120,
            )
        self.assertEqual(result.returncode, 1)
        self.assertIn("no C# files were found", result.stderr)

    def test_a_missing_file_root_fails_instead_of_scanning_less(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            fixture_root = Path(temporary)
            environment = dict(os.environ)
            environment["BRACED_BODIES_ROOTS"] = str(fixture_root / "gone" / "Late.cs")
            result = subprocess.run(
                [sys.executable, str(LINTER_SCRIPT)],
                capture_output=True,
                text=True,
                encoding="utf-8",
                env=environment,
                timeout=120,
            )
        self.assertEqual(result.returncode, 1)
        self.assertIn("scan root(s) do not exist", result.stderr)

    def test_a_unicode_identifier_advances_instead_of_stalling(self) -> None:
        # `é` is a letter to isalpha() but not to the ASCII identifier table; the
        # scan must consume it as punctuation, never loop on it.
        self.assertEqual(
            violations_of("class Caf\u00e9 { public int X { get { return 1; } } }"),
            [],
        )

    def test_hole_violations_report_whole_file_positions(self) -> None:
        source = "int a;\nvar f = $\"{list.Count(x => x.Live)}\";"
        (violation,) = violations_of(source)
        self.assertEqual(violation.line, 2)
        arrow = source.index("=>")
        line_start = source.rfind("\n", 0, arrow) + 1
        self.assertEqual(violation.column, arrow - line_start + 1)

    def test_nested_hole_violations_keep_the_enclosing_offset(self) -> None:
        # A hole inside a hole tokenizes against a substring of a substring;
        # both offsets must fold, or the diagnostic points outside the arrow.
        source = "var f = $\"{ $\"{x => x}\" }\";"
        (violation,) = violations_of(source)
        self.assertEqual(violation.line, 1)
        self.assertEqual(violation.column, source.index("=>") + 1)

    def test_build_output_is_skipped(self) -> None:
        result = run_scanner(
            ["pkg"],
            {
                "pkg/Clean.cs": "public int X { get { return 1; } }\n",
                "pkg/obj/Generated.cs": "public int X => 1;\n",
            },
        )
        self.assertEqual(result.returncode, 0)


if __name__ == "__main__":
    unittest.main()
