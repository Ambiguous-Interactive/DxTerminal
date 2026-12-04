"""Contract tests for the production blocking-wait gate."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from csharp_production_scan import REPO_ROOT
from lint_blocking_waits import blocking_wait_violations


class BlockingWaitTests(unittest.TestCase):
    def test_ignores_non_code_and_non_blocking_calls(self) -> None:
        for source in (
            "namespace N { public sealed class C {} }",
            "// Thread.Sleep would block the main thread here",
            "/* SpinWait.SpinUntil is banned */",
            "/// <summary>Do not call task.Wait().</summary>",
            'string note = "Thread.Sleep is banned";',
            "int sleepCount = 0, waitHandleCount = 0;",
            "await System.Threading.Tasks.Task.Delay(10);",
            'string.Join(", ", parts);',
            "String.Join(separator, parts);",
            "Path.Join(a, b); Environment.Join(a, b); Uri.Join(a, b);",
            'string msg = $"Use {nameof(task)} instead of Thread.Sleep";',
            'string msg = $"{Format("task.Result")}";',
            'string msg = $"{value:task.Result}";',
            'string msg = $"{Format(/* task.Result */ value)}";',
            'string msg = $$"""literal {task.Result} and {{value}}""";',
        ):
            with self.subTest(source=source):
                self.assertEqual(list(blocking_wait_violations(source)), [])

    def test_finds_waits(self) -> None:
        for source, line in (
            ("System.Threading.Thread.Sleep(100);", 1),
            ("using static System.Threading.Thread;\nSleep(450);", 2),
            ("System.Threading.SpinWait.SpinUntil(() => done, 450);", 1),
            ("SpinWait spin = new SpinWait();", 1),
            ("SpinUntil(() => done);", 1),
            ("task.Wait();", 1),
            ("task.\u00a0Wait();", 1),
            ("string json = readerTask.Result;", 1),
            ("string json = task.GetAwaiter().GetResult();", 1),
            ("doneHandle.WaitOne();", 1),
            ("worker.Join();", 1),
            ("System.Threading.Monitor.Wait(lockObject);", 1),
            ('string msg = $"{task.Wait(1)} wait done";', 1),
            ('string msg = $$"""{{task.Result}}""";', 1),
            ('string msg = $"{Format($"result {task.Result}")}";', 1),
            ("task.Wait(450);", 1),
            ("task.Wait(TimeSpan.FromSeconds(1));", 1),
            ("worker.Join(450);", 1),
            ("task.Join(450);", 1),
            ("Path.Join(a, b); worker.Join(450);", 1),
        ):
            with self.subTest(source=source):
                self.assertEqual([number for number, _ in blocking_wait_violations(source)], [line])

    def test_only_reasoned_line_comments_exempt_waits(self) -> None:
        for source, lines in (
            ("task.Result; // blocking-waits:allow: known complete", []),
            ("task.Result; // blocking-waits:allow:  ", [1]),
            ("// blocking-waits:allow: guarded\na.Result;\nb.Result;", [3]),
            ('var note = "blocking-waits:allow: data"; task.Wait();\ntask.Wait();', [1, 2]),
            ('var note = $$"""\n// blocking-waits:allow: data\n"""; task.Wait();', [3]),
            ("/* // blocking-waits:allow: data */ task.Wait();", [1]),
            ('var msg = $"prefix";\nvar nested = $@"{\n'
             '// blocking-waits:allow: completed\nready.Result}";\ntask.Wait();', [5]),
        ):
            with self.subTest(source=source):
                self.assertEqual([number for number, _ in blocking_wait_violations(source)], lines)

    def test_reports_each_violating_line_once(self) -> None:
        self.assertEqual(
            list(blocking_wait_violations("\r\n  Thread.Sleep(10); task.Wait();\r\n  task.Result;")),
            [(2, "Thread.Sleep(10); task.Wait();"), (3, "task.Result;")],
        )

    def test_cli_reports_clean_guarded_and_blocking_sources(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = root / "Source.cs"
            (root / "obj").mkdir()
            (root / "obj" / "Ignored.cs").write_text("Thread.Sleep(450);", encoding="utf-8")
            roots = os.pathsep.join((str(root), str(root / "Missing")))
            for code in (
                "await Task.Delay(10);\n// Thread.Sleep is banned",
                "// blocking-waits:allow: known complete\nreturn task.Result;",
            ):
                with self.subTest(code=code):
                    source.write_text(code, encoding="utf-8-sig")
                    clean = self.run_lint(roots, root)
                    self.assertEqual(clean.returncode, 0, clean.stderr)
                    self.assertEqual(clean.stdout, "[blocking-waits] 1 file(s) scanned\n")
                    self.assertEqual(clean.stderr, "")

            source.write_text("using System.Threading;\nThread.Sleep(450);\n", encoding="utf-8-sig")
            failed = self.run_lint(roots, root)
            self.assertEqual(failed.returncode, 1, failed.stderr)
            self.assertEqual(failed.stdout, "[blocking-waits] 1 file(s) scanned\n")
            self.assertIn("Source.cs:2: blocking wait in production code", failed.stderr)
            self.assertTrue(failed.stderr.endswith(": Thread.Sleep(450);\n"), failed.stderr)

    def test_cli_fails_when_the_scan_is_empty(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            result = self.run_lint(str(root / "Missing"), root)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertEqual(result.stdout, "")
            self.assertIn("[blocking-waits] ERROR: no C# files were found", result.stderr)

    def run_lint(self, roots: str, cwd: Path) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(REPO_ROOT / "tooling~" / "scripts" / "lint_blocking_waits.py")],
            cwd=cwd,
            env={**os.environ, "BLOCKING_WAIT_ROOTS": roots},
            capture_output=True,
            text=True,
            check=False,
        )


if __name__ == "__main__":
    unittest.main()
