"""Contract tests for the minimal-comments gate."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from csharp_production_scan import REPO_ROOT
from lint_minimal_comments import minimal_comment_diagnostics


class MinimalCommentTests(unittest.TestCase):
    def test_flags_comments_that_restate_code_or_carry_no_content(self) -> None:
        for name, source, reason in (
            (
                'a full-line comment restating the line below',
                '// the buffer\n_buffer = new TerminalBuffer();',
                'restates the code it annotates',
            ),
            (
                'a doc summary that restates the member name',
                '/// <summary>Gets the count.</summary>\npublic int Count => _count;',
                'restates the code it annotates',
            ),
            (
                'a trailing comment restating its own line',
                'shell.RunCommand("clear-history"); // runs clear history',
                'restates the code it annotates',
            ),
            (
                'an empty comment',
                '//\nTick();',
                'carries no content',
            ),
            (
                'a marker-only TODO',
                '// TODO\n{',
                'carries no content',
            ),
            (
                'a dash separator',
                '// ---\nTick();',
                'carries no content',
            ),
            (
                'a comment restating a line two rows below',
                '// the buffer\n\n_buffer = new TerminalBuffer();',
                'restates the code it annotates',
            ),
        ):
            with self.subTest(name=name):
                [(line, diagnostic)] = minimal_comment_diagnostics(source)
                self.assertEqual(line, 1)
                self.assertIn(reason, diagnostic)

    def test_keeps_comments_that_add_information_or_have_no_target(self) -> None:
        for name, source in (
            (
                'a why-comment whose words the code does not say',
                '// The probe races the OS write; answer in dispatch (measured on the pinned host).\n'
                'void Copy() { }',
            ),
            (
                'a comment that adds one real word to a restatement',
                '// the buffer, wrapped in place\n'
                '_buffer = new TerminalBuffer();',
            ),
            (
                'a comment spread over a section, past the annotation window',
                '// Bootstrap owns the session lifecycle.\n'
                '\n'
                '\n'
                '\n'
                '\n'
                'Terminal.Bootstrap();',
            ),
            (
                'a doc run judged whole, not by its tail fragment',
                '/// <summary>\n'
                '/// Re-runs the search for <paramref name="query"/>, rebuilding the rows\n'
                '/// and resetting the selection to the first match, reading the caret at\n'
                '/// the end of the query.\n'
                '/// </summary>\n'
                'public void SetQuery(string query) { }',
            ),
            (
                'an act label the code does not name',
                '// Arrange\n'
                'var shell = new CommandShell();',
            ),
            (
                "a pragma line's mandated trailing text",
                '#pragma warning disable CS0612 // Type or member is obsolete',
            ),
            (
                'the allow marker exempts one site',
                '// minimal-comments:allow: reviewer asked to keep the echo\n'
                'Tick();',
            ),
            (
                'a single-line comment inside an interpolated string',
                'var message = $"// not a comment";',
            ),
            (
                'a single-line comment inside a verbatim string',
                'const string source = @"\n'
                '// not a comment either\n'
                '";',
            ),
            (
                'a single-line comment inside a raw string',
                'const string raw = """\n'
                '// still not a comment\n'
                '""";',
            ),
            (
                'a comment inside a block comment stays a block comment case',
                '/*\n'
                '// nested text\n'
                '*/\n'
                'Tick();',
            ),
            (
                'a budget note with units and host facts',
                '// 450 ms budget, measured on the pinned host\n'
                'AwaitDispatch();',
            ),
            (
                'a markup-only doc run is XML input, not authoring prose',
                '/// <inheritdoc />\n'
                'public void Tick() { }',
            ),
            (
                'a complexity note tokenizes to filtered fragments but carries its contract',
                '// O(1)\n'
                'value = _buffer[_buffer.Length - 1];',
            ),
            (
                'a compound complexity note',
                '// O(n log n)\n'
                'Sort(values);',
            ),
        ):
            with self.subTest(name=name):
                self.assertEqual(list(minimal_comment_diagnostics(source)), [])

    def test_blank_line_ends_doc_run(self) -> None:
        source = (
            "/// <summary>Stores the primary index so the wrap is O(1).</summary>\n"
            "public int First { get; }\n\n"
            "/// <summary>Gets the count.</summary>\n"
            "public int Count => _count;"
        )
        [(line, diagnostic)] = minimal_comment_diagnostics(source)
        self.assertEqual(line, 4)
        self.assertIn("(doc comment over line 5)", diagnostic)

    def test_crlf_groups_doc_lines_and_keeps_target_line(self) -> None:
        source = (
            "    /// <summary>\r\n"
            "    ///     Re-runs the search, at the end of the query.\r\n"
            "    /// </summary>\r\n"
            "    public void SetQuery(string query) { }\r\n"
            "    /// <summary>Sets the count.</summary>\r\n"
            "    public int Count => _count;"
        )
        [(line, diagnostic)] = minimal_comment_diagnostics(source)
        self.assertEqual(line, 5)
        self.assertIn("(doc comment over line 6)", diagnostic)

    def test_reports_block_comment_at_start_and_targets_line_after_end(self) -> None:
        source = "/* Gets the count.\n */\npublic int Count => _count;\n"
        self.assertEqual(
            list(minimal_comment_diagnostics(source)),
            [(1, "restates the code it annotates; delete it or write the why the code cannot say "
                 "(block comment over line 3): Gets the count.")],
        )

    def test_pragma_exemption_requires_a_directive(self) -> None:
        source = (
            "  # pragma warning disable CS0618 //\n"
            'var pragma = "#pragma"; //\n'
            'var text = @"\n'
            '#pragma inside a literal"; //'
        )
        self.assertEqual([line for line, _ in minimal_comment_diagnostics(source)], [2, 4])

    def test_allow_marker_requires_a_reason(self) -> None:
        source = "// minimal-comments:allow: \nTick();\n// minimal-comments:allow: reviewed\nTick();"
        [(line, diagnostic)] = minimal_comment_diagnostics(source)
        self.assertEqual(line, 1)
        self.assertIn("carries no content", diagnostic)

    def test_cli_reports_file_and_line(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Runtime").mkdir()
            (root / "Runtime" / "Sample.cs").write_text(
                "// the buffer\n_buffer = new TerminalBuffer();\n", encoding="utf-8-sig"
            )
            (root / "Runtime" / "obj").mkdir()
            (root / "Runtime" / "obj" / "Generated.cs").write_text("//\nTick();", encoding="utf-8")
            result = self.run_lint(root / "Runtime", root)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertEqual(result.stdout, "[minimal-comments] 1 file(s) scanned\n")
            self.assertIn(f"Runtime{os.sep}Sample.cs:1: restates the code it annotates", result.stderr)

    def test_cli_refuses_an_empty_scan(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            result = self.run_lint(root, root)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn("[minimal-comments] ERROR: no C# files were found", result.stderr)

    def run_lint(self, root: Path, cwd: Path) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(REPO_ROOT / "tooling~" / "scripts" / "lint_minimal_comments.py")],
            cwd=cwd,
            env={**os.environ, "MINIMAL_COMMENT_ROOTS": str(root)},
            capture_output=True,
            text=True,
            check=False,
        )


if __name__ == "__main__":
    unittest.main()
