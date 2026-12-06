"""Contract tests for theme definitions, palette references, and the CLI scan."""

from __future__ import annotations

import os
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from lint_theme_palette_tokens import (
    REPO_ROOT,
    REQUIRED_TOKENS,
    Violation,
    extract_blocks,
    legacy_parity_violations,
    strip_comments,
    uss_violations,
)

FULL_THEME = ".dark-theme {\n" + "\n".join(f"  {token}: red;" for token in REQUIRED_TOKENS) + "\n}"
CLEAN_PALETTE = """.palette-panel { color: var(--terminal-bg, rgba(31, 31, 31, 0.96)); }
.palette-input > #unity-text-input { color: var(--input-text-color, red); }"""


class ThemePaletteTests(unittest.TestCase):
    def test_comments_and_blocks(self) -> None:
        text = ".a { x: 1; }\n/* --button-bg: hidden */\n.b, .c-theme { y: 2;"
        stripped = strip_comments(text)
        self.assertNotIn("--button-bg", stripped)
        self.assertEqual(stripped.count("\n"), 2)
        first, second = extract_blocks(stripped)
        self.assertEqual((first.selector, second.selector), (".a", ".b, .c-theme"))
        self.assertIn("y: 2;", second.contents)

    def test_clean_rules(self) -> None:
        for source in (
            f"{FULL_THEME}\n{CLEAN_PALETTE}",
            CLEAN_PALETTE,
            ".terminal-button { color: var(--button-bg); }",
            f"/* .palette-input {{ color: var(--unmentioned); }} */\n{CLEAN_PALETTE}",
        ):
            with self.subTest(source=source):
                self.assertEqual(uss_violations(source), [])

    def test_each_theme_must_define_every_token(self) -> None:
        source = FULL_THEME.replace("--scroll-color: red;", "")
        self.assertEqual(
            uss_violations(source),
            [Violation(1, "--scroll-color", "theme block does not define")],
        )
        source = FULL_THEME + "\n\n.broken-theme { --terminal-bg: red; }"
        self.assertEqual(
            uss_violations(source),
            [Violation(23, token, "theme block does not define") for token in REQUIRED_TOKENS[1:]],
        )

    def test_base_styles_reads_only_bare_semantic_roles(self) -> None:
        source = """\ufeff.terminal-header { background-color: var(--terminal-bg); }
.palette-panel { color: var( --dxt-surface ); }
.palette-row { color: var(--dxt-ink_body); }
.palette-row { color: var(--button-text, white); }
.terminal-button { color: var(--dxt-ink); }
.palette-panel { color: var(--dxt-surface, black); }"""
        self.assertEqual(
            uss_violations(source, "BaseStyles.uss"),
            [
                Violation(1, "--terminal-bg", "unknown style token"),
                Violation(3, "--dxt-ink_body", "unknown style token"),
                Violation(4, "--button-text", "unknown style token"),
                Violation(6, "--dxt-surface", "var() fallback breaks defined colors on older Unity"),
            ],
        )

    def test_legacy_palette_reads_root_defaults(self) -> None:
        source = ".dxt-legacy .palette-panel { color: var(--terminal-bg); }"
        self.assertEqual(
            uss_violations(source, "LegacyColors.uss"),
            [Violation(1, "--terminal-bg", "legacy palette token needs a root default")],
        )
        self.assertEqual(
            uss_violations(":root { --terminal-bg: black; }\n" + source, "LegacyColors.uss"),
            [],
        )

    def test_palette_fallbacks(self) -> None:
        for expression, token, reason in (
            ("var(--text-error)", "--text-error", "missing var() fallback"),
            ("var(--text-error, )", "--text-error", "missing var() fallback"),
            ("var(--text-error, var(--button-text))", "--button-text", "missing var() fallback"),
            ("var(--text-error, var(--ghost, red))", "--ghost", "token is not guaranteed in every shipped theme"),
            ("var(--ghost, red)", "--ghost", "token is not guaranteed in every shipped theme"),
        ):
            with self.subTest(expression=expression):
                source = f".palette-row:hover, .palette-row-selected {{ color: {expression}; }}"
                self.assertEqual(uss_violations(source), [Violation(1, token, reason)])

    def test_finding_line_survives_crlf_and_comment_masking(self) -> None:
        source = ".palette-a {\r\n color: var(--text-error, red);\r\n}\r\n/* x\r\ny */\r\n.palette-b { color: var(--made-up, red); }"
        self.assertEqual(
            uss_violations(source),
            [Violation(6, "--made-up", "token is not guaranteed in every shipped theme")],
        )

    def test_legacy_parity_requires_a_rule_for_each_scoped_role_selector(self) -> None:
        base = """.palette-prompt { color: var(--dxt-accent); }
.palette-panel { padding: 12px; }
.terminal-log-row { color: var(--dxt-ink); }
/* .palette-hidden { color: var(--dxt-ink); } */
.palette-row-hint,
.terminal-severities  .terminal-type-chip__glyph { color: var(--dxt-ink-muted); }
.palette-input > #unity-text-input { --unity-selection-color: var(--dxt-text-selection); }
.palette-row-hint { margin: 0; color: var(--dxt-ink-muted); }"""
        self.assertEqual(
            legacy_parity_violations(base, ""),
            [
                Violation(1, ".palette-prompt", "role-colored selector has no .dxt-legacy rule"),
                Violation(5, ".palette-row-hint", "role-colored selector has no .dxt-legacy rule"),
                Violation(5, ".terminal-severities .terminal-type-chip__glyph", "role-colored selector has no .dxt-legacy rule"),
                Violation(7, ".palette-input > #unity-text-input", "role-colored selector has no .dxt-legacy rule"),
            ],
        )
        legacy = """.dxt-legacy .palette-prompt { color: var(--caret-color); }
.dxt-legacy .palette-row-hint,
.dxt-legacy   .terminal-severities .terminal-type-chip__glyph { color: var(--text-shell); }
/* .dxt-legacy .palette-input > #unity-text-input { color: red; } */"""
        self.assertEqual(
            legacy_parity_violations(base, legacy),
            [Violation(7, ".palette-input > #unity-text-input", "role-colored selector has no .dxt-legacy rule")],
        )

    def test_legacy_parity_scope_prefixes(self) -> None:
        for selector, checked in (
            (".palette-feedback--error", True),
            (".terminal-header-tab:focus", True),
            (".terminal-search-field", True),
            (".terminal-severities .terminal-button", True),
            (".terminal-input-field > #unity-text-input", True),
            (".input-container .terminal-button:focus", True),
            (".terminal-validation", False),
            (".terminal-actions-run:focus", False),
            (".dxt-legacy .palette-prompt", False),
        ):
            with self.subTest(selector=selector):
                found = legacy_parity_violations(f"{selector} {{ color: var(--dxt-ink); }}", "")
                self.assertEqual([violation.token for violation in found], [selector] if checked else [])

    def test_editor_required_variable_list_matches(self) -> None:
        helper = REPO_ROOT / "Editor/Helper/TerminalThemeStyleSheetHelper.cs"
        source = helper.read_text(encoding="utf-8-sig")
        _, marker, rest = source.partition("RequiredVariables = new()")
        body, end, _ = rest.partition("};")
        self.assertTrue(marker and end)
        self.assertEqual(tuple(re.findall(r'"(--[a-zA-Z0-9-]+)"', body)), REQUIRED_TOKENS)


def run_linter(*roots: Path) -> subprocess.CompletedProcess[str]:
    env = os.environ.copy()
    env.pop("THEME_TOKEN_ROOTS", None)
    if roots:
        env["THEME_TOKEN_ROOTS"] = os.pathsep.join(map(str, roots))
    env["PYTHONIOENCODING"] = "ascii"
    return subprocess.run(
        [sys.executable, str(REPO_ROOT / "tooling~/scripts/lint_theme_palette_tokens.py")],
        env=env,
        capture_output=True,
        encoding="utf-8",
        check=False,
    )


class ThemePaletteCliTests(unittest.TestCase):
    def test_shipped_styles_pass(self) -> None:
        result = run_linter()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertRegex(result.stdout, r"\[theme-palette-tokens\] [1-9]\d* file\(s\) scanned")

    def test_directory_and_file_roots_report_all_findings(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            themes = root / "themes"
            themes.mkdir()
            (themes / "Thème.uss").write_text(".dark-theme { --terminal-bg: red; }\n", encoding="utf-8")
            for name in ("bin", "obj", "node_modules"):
                ignored = themes / name
                ignored.mkdir()
                (ignored / "Ignored.uss").write_text(".broken-theme {}", encoding="utf-8")
            palette = root / "Palette.uss"
            palette.write_text(".palette-panel { color: var(--terminal-bg); }\n", encoding="utf-8")
            result = run_linter(themes, palette)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertEqual(result.stdout.strip(), "[theme-palette-tokens] 2 file(s) scanned")
        self.assertEqual(len(result.stderr.splitlines()), len(REQUIRED_TOKENS))
        self.assertIn("Thème.uss:1: theme block does not define '--caret-color'", result.stderr)
        self.assertIn("Palette.uss:1: missing var() fallback '--terminal-bg'", result.stderr)

    def test_base_styles_needs_its_legacy_sibling(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory) / "BaseStyles.uss"
            base.write_text(".palette-prompt { color: var(--dxt-accent); }\n", encoding="utf-8")
            result = run_linter(base)
            self.assertEqual(result.returncode, 1, result.stderr)
            self.assertIn("BaseStyles.uss:1: parity check cannot read the sibling 'LegacyColors.uss'", result.stderr)

            (Path(directory) / "LegacyColors.uss").write_text("", encoding="utf-8")
            result = run_linter(base)
            self.assertEqual(result.returncode, 1, result.stderr)
            findings = result.stderr.strip().splitlines()
            self.assertEqual(len(findings), 1, result.stderr)
            self.assertTrue(
                findings[0].endswith("BaseStyles.uss:1: role-colored selector has no .dxt-legacy rule '.palette-prompt'"),
                result.stderr,
            )

            (Path(directory) / "LegacyColors.uss").write_text(".dxt-legacy .palette-prompt { color: red; }\n", encoding="utf-8")
            result = run_linter(base)
            self.assertEqual(result.returncode, 0, result.stderr)

    def test_missing_root_fails(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            result = run_linter(Path(directory) / "missing")
        self.assertEqual(result.returncode, 1)
        self.assertIn("checked nothing", result.stderr)
        self.assertEqual(result.stdout, "")
