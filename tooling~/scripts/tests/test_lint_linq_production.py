"""Contract tests for the production LINQ ban."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from csharp_production_scan import REPO_ROOT
from lint_linq_production import linq_violations


def run_lint(roots: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [sys.executable, str(REPO_ROOT / "tooling~" / "scripts" / "lint_linq_production.py")],
        cwd=Path(roots.split(os.pathsep)[0]).parent,
        env={**os.environ, "LINQ_PRODUCTION_ROOTS": roots},
        capture_output=True,
        text=True,
        check=False,
    )


class LinqProductionTests(unittest.TestCase):
    def test_exempt_shapes(self) -> None:
        for source in (
            "namespace N { public sealed class C {} }",
            "List<string> list = new();\nstring[] copy = list.ToArray();",
            "list.CopyTo(result, 0);",
            "map.Keys.CopyTo(keys, 0);",
            "// using System.Linq is banned",
            "/* Enumerable.Empty allocates */",
            "/// <summary>Does not use LINQ.</summary>",
            "list.ToArray(); // Enumerable.Empty",
            "/*\nusing System.Linq;\nEnumerable.Range(0, 3);\n*/\nint x = 0;",
            "int y = 1; /* Enumerable.Range is data */ int z = 2;",
            'string note = "using System.Linq is banned";',
            'string note = $"Enumerable.Empty is data {name}";',
            'string note = @"Enumerable.Empty";',
            'string note = """Enumerable.Empty""";',
            'string note = $"{Format("Enumerable.Empty")}";',
            'string note = $"{count:Enumerable.Empty}";',
            'string note = $"{count::Enumerable.Empty}";',
            'string note = $"{Format(/* Enumerable.Empty */ count)}";',
            "T value = @event;",
            'string never = "unterminated',
            "sealed class EnumerableFactory {}",
            "int linqFreeCount = 0;",
        ):
            with self.subTest(source=source):
                self.assertEqual(list(linq_violations(source)), [])

    def test_violation_shapes(self) -> None:
        for source in (
            "using System.Linq;",
            "    using System.Linq;",
            "System.Linq.Enumerable.Empty<string>()",
            "Enumerable.Range(0, 10)",
            "Enumerable .Empty<string>()",
            "using   System.Linq;",
            'string names = $"{System.Linq.Enumerable.Range(0, 9)} joined";',
            'var text = $"{System.Tuple.Create<int, int>(0, System.Linq.Enumerable.Count(values))}";',
            'var text = $$"""{{{System.Linq.Enumerable.Count(values),4:D}}}""";',
            'string names = $"{Format($"{Enumerable.Empty<int>()}")}";',
            'string names = $$"""{{Enumerable.Empty<int>()}}""";',
        ):
            with self.subTest(source=source):
                self.assertEqual([line for line, _ in linq_violations(source)], [1])

    def test_formatted_hole_closes_before_escaped_braces(self) -> None:
        source = (
            "class C\n{\n    string M(int[] values)\n    {\n"
            '        return $"{{{System.Linq.Enumerable.Count(values):D}}}";\n'
            "    }\n}\n"
        )
        self.assertEqual([line for line, _ in linq_violations(source)], [5])

    def test_one_report_per_violating_line(self) -> None:
        source = (
            "namespace N\r\n{\r\n    using System.Linq;\r\n"
            "    var values = System.Linq.Enumerable.Range(0, 3); // Enumerable.Empty\r\n}"
        )
        self.assertEqual(list(linq_violations(source)), [
            (3, "using System.Linq;"),
            (4, "var values = System.Linq.Enumerable.Range(0, 3);"),
        ])

    def test_cli_scopes_the_scan_and_reports_violations(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            workspace = Path(temporary)
            production = workspace / "Production"
            production.mkdir()
            source = production / "Source.cs"
            for parent in (production / "bin", production / "obj", production / "node_modules",
                           workspace / "Tests", workspace / "Generator~"):
                parent.mkdir()
                (parent / "Ignored.cs").write_text("using System.Linq;", encoding="utf-8")
            (production / "Template.cs.txt").write_text("using System.Linq;", encoding="utf-8")
            source.write_text("list.ToArray(); // using System.Linq\n", encoding="utf-8")
            roots = os.pathsep.join((str(production), str(workspace / "Missing")))
            clean = run_lint(roots)
            self.assertEqual(clean.returncode, 0, clean.stderr)
            self.assertEqual(clean.stdout, "[linq-production] 1 file(s) scanned\n")
            self.assertEqual(clean.stderr, "")

            source.write_text("using System.Linq;\nEnumerable.Empty<int>();\n", encoding="utf-8-sig")
            failed = run_lint(roots)
            self.assertEqual(failed.returncode, 1, failed.stderr)
            self.assertEqual(failed.stdout, clean.stdout)
            self.assertEqual(len(failed.stderr.splitlines()), 2)
            self.assertIn("Source.cs:1: LINQ in production code: using System.Linq;", failed.stderr)
            self.assertIn("Source.cs:2: LINQ in production code: Enumerable.Empty<int>();", failed.stderr)

    def test_cli_fails_when_nothing_is_scanned(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            for root in (Path(temporary) / "Missing", Path(temporary)):
                with self.subTest(root=root):
                    result = run_lint(str(root))
                    self.assertEqual(result.returncode, 1, result.stderr)
                    self.assertIn("checked nothing", result.stderr)
                    self.assertEqual(result.stdout, "")


if __name__ == "__main__":
    unittest.main()
