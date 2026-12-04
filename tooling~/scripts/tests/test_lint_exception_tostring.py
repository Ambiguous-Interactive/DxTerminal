"""Contract tests for the exception logging gate."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from csharp_production_scan import REPO_ROOT
from lint_exception_tostring import exception_message_violations


class ExceptionLoggingTests(unittest.TestCase):
    def test_ignores_non_code_and_other_sinks(self) -> None:
        for source in (
            'Debug.LogWarning($"failed: {e}");',
            '// Debug.LogWarning($"failed: {e.Message}");',
            '/* Debug.LogError($"failed: {e.Message}"); */',
            'const string sample = """Debug.Log($"{e.Message}");""";',
            'Debug.LogError("Read ex.Message in your handler.");',
            'Debug.LogError(Sanitize($"why {e}" + " see ex.Message"));',
            'Debug.LogError($"key {config["ex.Message"]}");',
            'Debug.LogError($"key {config["e?.Message"]}");',
            'Debug.LogError($"key {config["e!.Message"]}");',
            'Debug.LogError($"value {value:ex.Message}");',
            'Debug.LogError($"value {Format(/* ex.Message */ value)}");',
            'Debug.LogError($$"""literal {e.Message} and {{e}}""");',
            'Terminal.Log(TerminalLogType.Error, $"failed: {e.Message}");',
            'IssueErrorMessage(e.Message); Debug.LogException(e);',
            'var copy = new CommandConfigurationException(e.Failure, e.Message);',
            'Debug.Log("look here"); var message = e.Message;',
            'Debug.Log(values[..Message]);',
            'Debug.Log(e.Message',
        ):
            with self.subTest(source=source):
                self.assertEqual(list(exception_message_violations(source)), [])

    def test_finds_message_members_inside_log_arguments(self) -> None:
        for source, member in (
            ('UnityEngine.Debug.Log(e.Message);', 'e.Message'),
            ('Debug.LogError(Sanitize($"bind failed for {name}: {e.Message}"));', 'e.Message'),
            ('Debug.LogWarning(Sanitize("[Dx] bake failed: " + e.Message));', 'e.Message'),
            ('Debug.Log($"values [{string.Join("); ", errors.Select(e => e.Message))}]");', 'e.Message'),
            ('Debug.LogError($"rethrow lost: {ex.InnerException.Message}");', 'ex.InnerException.Message'),
            ('Debug.Log($$"""failed {{e.Message}}""");', 'e.Message'),
            ('Debug.Log($"""{e?.Message}""");', 'e?.Message'),
            ('Debug.LogWarning(e?.InnerException?.Message);', 'e?.InnerException?.Message'),
            ('Debug.Log(e!.Message);', 'e!.Message'),
            ('Debug.Log(e!.InnerException!.Message);', 'e!.InnerException!.Message'),
            ('Debug.Log(GetException().Message);', '.Message'),
            ('Debug.Log(errors[0]?.Message);', '.Message'),
            ('Debug.Log(e . Message);', '.Message'),
            ('Debug.Log(e.@Message);', 'e.@Message'),
            ('Debug.LogError($"data {Format($"failure {e.Message}")}");', 'e.Message'),
            ('Debug.Log($"failure {Format<int, int>(0, e.Message)}");', 'e.Message'),
        ):
            with self.subTest(source=source):
                self.assertEqual(list(exception_message_violations(source)), [(1, member)])

    def test_reports_the_line_of_each_member(self) -> None:
        source = (
            'Debug.LogError(\r\n'
            '    Format(") 😀", first.Message,\r\n'
            '        /* ) */ second.Message));\r\n'
            'IssueErrorMessage(third.Message);\r\n'
        )
        self.assertEqual(
            list(exception_message_violations(source)), [(2, 'first.Message'), (3, 'second.Message')]
        )
        self.assertEqual(list(exception_message_violations("Debug.Log(e.\nMessage);")), [(2, "e.Message")])

    def test_cli_reports_the_scan_and_fails_on_a_violation(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = root / "Source.cs"
            ignored = root / "obj"
            ignored.mkdir()
            (ignored / "Ignored.cs").write_text("Debug.Log(ignored.Message);", encoding="utf-8")
            roots = os.pathsep.join((str(root), str(root / "Missing")))
            source.write_text("Debug.Log(e);\n", encoding="utf-8-sig")
            clean = self.run_lint(roots, root)
            self.assertEqual(clean.returncode, 0, clean.stderr)
            self.assertEqual(clean.stdout, "[exception-tostring] 1 file(s) scanned\n")
            self.assertEqual(clean.stderr, "")

            source.write_text("Debug.Log(e.Message);\n", encoding="utf-8-sig")
            failed = self.run_lint(roots, root)
            self.assertEqual(failed.returncode, 1, failed.stderr)
            self.assertEqual(failed.stdout, clean.stdout)
            self.assertEqual(len(failed.stderr.splitlines()), 1)
            self.assertIn(
                "Source.cs:1: exception .Message in a Debug.Log call; log the exception itself (ToString): e.Message",
                failed.stderr,
            )

    def test_cli_fails_when_the_scan_is_empty(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            result = self.run_lint(str(root / "Missing"), root)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertEqual(result.stdout, "")
        self.assertIn("[exception-tostring] ERROR: no C# files were found", result.stderr)

    def run_lint(self, roots: str, cwd: Path) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(REPO_ROOT / "tooling~" / "scripts" / "lint_exception_tostring.py")],
            cwd=cwd,
            env={**os.environ, "EXCEPTION_TOSTRING_ROOTS": roots},
            capture_output=True,
            text=True,
            check=False,
        )


if __name__ == "__main__":
    unittest.main()
