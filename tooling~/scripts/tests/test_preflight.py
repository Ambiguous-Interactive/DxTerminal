"""Contracts for preflight selection, process execution, and content keys."""

from __future__ import annotations

import contextlib
import io
import json
import os
import shlex
import signal
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from dataclasses import replace
from pathlib import Path
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from preflight import main, output_tail, parse_names, run_checks, run_one, select
from preflight_cache import CACHE_VERSION, CacheContext, Check, ResultCache, cacheable, parse_status_records
from preflight_checks import NODE_TOOLING_TESTS, build_checks


def command(code: str) -> str:
    args = [sys.executable, "-c", f"exec({code!r})"]
    return subprocess.list2cmdline(args) if os.name == "nt" else shlex.join(args)


class Gates(unittest.TestCase):
    def test_gate_names_and_inputs(self) -> None:
        checks = {check.name: check for check in build_checks()}
        self.assertEqual(len(checks), len(build_checks()))
        expected = {
            "node-tests-tooling", "package-export-real", "python-tests", "devcontainer-contract",
            "analyzer-placement", "t11-check", "package-validate", "docs-guides", "editor-run",
            "lint-braced-bodies", "lint-comparison-direction", "lint-member-ordering", "lint-multiline-comments",
            "lint-minimal-comments", "lint-linq-production", "lint-exception-tostring", "lint-blocking-waits",
            "lint-string-equality", "lint-out-param-discipline", "lint-unity-null-patterns",
            "lint-theme-palette-tokens", "lint-md-format", "lint-docs-catalog",
        }
        self.assertEqual(set(checks), expected)
        for check in checks.values():
            with self.subTest(name=check.name):
                self.assertTrue(check.command)
                self.assertNotIn("npm --prefix", check.command)
        for name in ("lint-linq-production", "lint-braced-bodies", "lint-unity-null-patterns"):
            self.assertFalse(checks[name].cache)
        self.assertEqual(
            parse_names(["--only=node-tests-csharp"], "--only", list(checks)), {"package-export-real"}
        )
        remaining = {check.name for check in select(["--skip=node-tests-csharp"], list(checks.values()))}
        self.assertEqual(remaining, expected - {"package-export-real"})
        for suite in ("test_export_unitypackage_real", "test_preflight"):
            self.assertIn(suite, checks["package-export-real"].command)
            self.assertNotIn(suite, checks["python-tests"].command)
        for path in ("Runtime", "Editor", "Packs", "Styles", "Fonts"):
            self.assertIn(path + ".meta", checks["package-export-real"].paths)
        self.assertIn("test_lint_member_ordering", checks["python-tests"].command)
        self.assertIn("Styles/Themes/DxThemes.uss", checks["editor-run"].paths)
        self.assertIn("tooling~/compat/testhost/obj", checks["editor-run"].excludes)
        preview = checks["docs-guides"]
        self.assertIn("--check-guides", preview.command)
        self.assertNotIn("docs_api", preview.inputs)
        self.assertIn("tooling~/docs/mkdocs.yml", preview.paths)
        self.assertIn("tooling~/docs/api_nav.py", preview.paths)
        self.assertIn("tooling~/docs/overrides", preview.paths)
        self.assertIn("Fonts/IBM_Plex_Sans", preview.paths)
        self.assertIn("Fonts/JetBrains_Mono", preview.paths)
        self.assertIn("CHANGELOG.md", preview.paths)
        self.assertIn("Documentation~", preview.paths)
        self.assertIn("Tests/Runtime/Capture/Baselines~", checks["t11-check"].paths)
        self.assertIn("git_tracked", checks["package-validate"].inputs)
        self.assertEqual(checks["lint-md-format"].tracked_paths, (
            "*.md", ":!.llm/skills/index.md", ".dprint.json", ".editorconfig",
        ))

    def test_theme_roots_override_disables_only_theme_cache(self) -> None:
        with patch.dict(os.environ, {"THEME_TOKEN_ROOTS": "outside"}):
            theme = next(check for check in build_checks() if check.name == "lint-theme-palette-tokens")
            self.assertFalse(cacheable(theme))

    def test_every_node_suite_belongs_to_one_gate(self) -> None:
        suite_paths = (
            list((SCRIPTS / "tests").glob("*.test.mjs"))
            + list((SCRIPTS / "mcp/__tests__").glob("*.test.mjs"))
        )
        expected = {path.relative_to(SCRIPTS.parents[1]).as_posix() for path in suite_paths}
        selected = NODE_TOOLING_TESTS
        self.assertEqual(set(selected), expected)
        self.assertEqual(len(selected), len(expected))

    def test_parse_and_select_gate_names(self) -> None:
        checks = [Check(name, "unused") for name in ("alpha", "beta", "gamma")]
        names = [check.name for check in checks]
        self.assertEqual(parse_names(["--skip", "alpha, beta,"], "--skip", names), {"alpha", "beta"})
        self.assertEqual(parse_names(["--skip=alpha", "--skip=beta"], "--skip", names), {"beta"})
        self.assertEqual(select(["--skip=alpha,beta"], checks), checks[2:])
        self.assertEqual(select(["--only", "alpha,gamma"], checks), [checks[0], checks[2]])
        for args, error in (
            (["--skip"], "requires a comma-separated"),
            (["--only=missing"], "known: alpha, beta, gamma"),
            (["--skip=alpha", "--only=beta"], "mutually exclusive"),
        ):
            with self.subTest(args=args), self.assertRaisesRegex(ValueError, error):
                select(args, checks)

    def test_execute_concurrently_and_keep_input_order(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            checks = []
            for own, peer in (("first", "second"), ("second", "first")):
                marker, waiting = str(root / own), str(root / peer)
                code = (
                    "import pathlib,time\n"
                    f"pathlib.Path({marker!r}).touch()\n"
                    "for _ in range(500):\n"
                    f"    if pathlib.Path({waiting!r}).exists(): break\n"
                    "    time.sleep(0.01)\n"
                    "else: raise SystemExit(1)\n"
                )
                checks.append(Check(own, command(code)))
            settled = []
            results = run_checks(checks, on_settled=settled.append)
            self.assertEqual([item.name for item in results], ["first", "second"])
            self.assertCountEqual(results, settled)
            self.assertTrue(all(item.ok for item in results), results)

    def test_exit_status_output_tail_and_timeout(self) -> None:
        failing = run_one(Check("fail", command("import sys; print('diagnostic'); sys.exit(7)")))
        self.assertFalse(failing.ok)
        self.assertIn("diagnostic", failing.tail)
        self.assertIn("exited with status 7", failing.tail)
        silent = run_one(Check("silent", command("raise SystemExit(19)")))
        self.assertFalse(silent.ok)
        self.assertEqual(silent.tail, "[preflight] check exited with status 19")
        success = run_one(Check("success", command("pass")))
        self.assertTrue(success.ok)
        self.assertEqual(success.tail, "")
        timed = run_one(Check("timeout", command("import time; time.sleep(60)")), timeout=0.3)
        self.assertFalse(timed.ok)
        self.assertIn("check exceeded 0.3s; killed", timed.tail)
        self.assertNotIn("exit", timed.tail)
        self.assertEqual(output_tail("a\nb\n\nc\n", 2), "... (1 earlier lines trimmed)\nb\nc")

    @unittest.skipIf(os.name == "nt", "requires POSIX process signals")
    def test_reports_signal_when_the_worker_dies_without_output(self) -> None:
        source = "import os, signal; os.kill(os.getpid(), signal.SIGTERM)"
        result = run_one(Check("worker", "exec " + command(source)))
        self.assertFalse(result.ok)
        self.assertEqual(result.tail, f"[preflight] check terminated by signal {signal.SIGTERM.value}")

    @unittest.skipIf(os.name == "nt", "requires POSIX detached subprocesses")
    def test_timeout_does_not_wait_for_an_escaped_stdout_writer(self) -> None:
        source = (
            "import subprocess, sys, time\n"
            "subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(4)'], start_new_session=True)\n"
            "print('worker ready', flush=True)\n"
            "time.sleep(30)\n"
        )
        started = time.monotonic()
        result = run_one(Check("escaped", command(source)), timeout=0.6)
        self.assertLess(time.monotonic() - started, 3)
        self.assertIn("worker ready", result.tail)
        self.assertFalse(result.ok)

    @unittest.skipIf(os.name == "nt", "requires POSIX SIGINT")
    def test_interrupt_stops_active_checks(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            marker = Path(directory) / "pid"
            source = command(
                f"import os, pathlib, time; pathlib.Path({str(marker)!r}).write_text(str(os.getpid())); time.sleep(12)"
            )
            driver = f"from preflight import Check, main; raise SystemExit(main(['--no-cache'], [Check('wait', {source!r})]))"
            process = subprocess.Popen(
                [sys.executable, "-c", driver], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                env={**os.environ, "PYTHONPATH": str(SCRIPTS)}, text=True,
            )
            try:
                limit = time.monotonic() + 6
                while not marker.exists() and time.monotonic() < limit:
                    time.sleep(0.02)
                self.assertTrue(marker.exists(), "worker did not start")
                process.send_signal(signal.SIGINT)
                output, _ = process.communicate(timeout=3)
                self.assertEqual(process.returncode, 130, output)
            finally:
                if process.poll() is None:
                    process.kill()
                    process.communicate(timeout=3)
                if marker.exists():
                    with contextlib.suppress(ProcessLookupError, ValueError):
                        os.kill(int(marker.read_text()), signal.SIGKILL)

    def test_fixture_respects_its_own_git_repository(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            clean_env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
            subprocess.run(["git", "init", "-q", directory], check=True, env=clean_env)
            subprocess.run(["git", "-C", directory, "config", "user.name", "External fixture"],
                           check=True, env=clean_env)
            fixture = CacheFixture()
            with patch.dict(os.environ, {"GIT_DIR": str(Path(directory) / ".git"), "GIT_WORK_TREE": directory}):
                try:
                    fixture.setUp()
                    self.assertTrue((fixture.root / ".git").is_dir())
                finally:
                    fixture.doCleanups()
            name = subprocess.check_output(
                ["git", "-C", directory, "config", "user.name"], text=True, env=clean_env,
            ).strip()
            self.assertEqual(name, "External fixture")


class CacheFixture(unittest.TestCase):
    def setUp(self) -> None:
        fixture = tempfile.TemporaryDirectory()
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name)
        clean_env = patch.dict(os.environ, {"CI": ""})
        clean_env.start()
        self.addCleanup(clean_env.stop)
        for key in [name for name in os.environ if name.startswith("GIT_")]:
            del os.environ[key]
        self.git("init", "-q")
        self.git("config", "user.name", "Preflight Fixture")
        self.git("config", "user.email", "fixture@example.invalid")
        self.git("config", "core.autocrlf", "false")
        self.git("config", "commit.gpgsign", "false")

    def git(self, *args: str) -> bytes:
        return subprocess.check_output(["git", *args], cwd=self.root, stderr=subprocess.DEVNULL, timeout=15)

    def put(self, relative: str, contents: str) -> Path:
        file = self.root / relative
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(contents.encode("utf-8"))
        return file

    def commit(self) -> None:
        self.git("add", "-A")
        self.git("commit", "-qm", "fixture")

    def key(self, check: Check) -> str:
        return CacheContext(self.root).key_for(check)

    def test_repo_rename_consumes_second_path_as_data(self) -> None:
        status = parse_status_records(b"RM new\0?? old-name\0 M dirty\0?? scratch\0")
        self.assertEqual(status.changed, ("new", "dirty", "scratch"))
        self.assertEqual(status.dirty_paths, {"new", "dirty"})

    def test_tracked_content_and_untracked_files_move_only_their_root(self) -> None:
        self.put(".gitignore", "src/ignored.txt\n")
        self.put("src/Tracked.cs", "first")
        self.put("outside.txt", "outside")
        self.commit()
        check = Check("probe", "noop", paths=("src",))
        old = self.key(check)
        self.put("outside.txt", "changed")
        self.put("src/ignored.txt", "ignored")
        self.assertEqual(self.key(check), old)
        self.put("src/Tracked.cs", "dirty")
        dirty = self.key(check)
        self.assertNotEqual(dirty, old)
        self.put("src/Tracked.cs", "other")
        self.assertNotEqual(self.key(check), dirty)
        self.put("src/Tracked.cs", "first")
        self.assertEqual(self.key(check), old)
        self.put("src/untracked.cs", "new")
        self.assertNotEqual(self.key(check), old)

    def test_staging_between_index_and_status_never_uses_the_old_blob(self) -> None:
        file = self.put("src/input", "first")
        self.commit()
        check = Check("probe", "noop", paths=("src",))
        clean = CacheContext(self.root).key_for(check)
        context = CacheContext(self.root)
        git = context.git

        def git_with_stage(*args: str) -> bytes:
            if args[0] == "status":
                file.write_bytes(b"second")
                self.git("add", "src/input")
            return git(*args)

        with patch.object(context, "git", side_effect=git_with_stage):
            self.assertNotEqual(context.key_for(check), clean)

    def test_success_after_an_input_change_is_not_cached_as_the_old_key(self) -> None:
        file = self.put("src/input", "old")
        self.commit()
        check = Check("probe", command(f"import pathlib; pathlib.Path({str(file)!r}).write_bytes(b'new')"),
                      paths=("src",))
        context = CacheContext(self.root)
        key = context.key_for(check)
        store = ResultCache(self.root / "cache")
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(main((), [check], context=context, storage=store), 0)
        self.assertEqual(file.read_bytes(), b"new")
        self.assertFalse(store.read(check, key))

    def test_malformed_docfx_manifest_skips_cache_and_runs_the_gate(self) -> None:
        self.put(".config/dotnet-tools.json", '{"tools":{"docfx":{"version":2}}}')
        check = Check("docs", command("print('docs run')"), inputs=("docfx_tool",))
        store = ResultCache(self.root / "cache")
        context = CacheContext(self.root)
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            self.assertEqual(main((), [check], context=context, storage=store), 0)
        self.assertIn("ok   docs", output.getvalue())
        self.assertFalse(store.directory.exists())

    def test_ignored_root_hashes_names_empty_directories_and_bytes(self) -> None:
        self.put(".gitignore", "scratch/\n")
        self.commit()
        check = Check("probe", "noop", paths=("scratch",))
        missing = self.key(check)
        (self.root / "scratch").mkdir()
        empty = self.key(check)
        self.assertNotEqual(empty, missing)
        (self.root / "scratch/nested").mkdir()
        nested = self.key(check)
        self.assertNotEqual(nested, empty)
        self.put("scratch/nested/fixture", "old")
        old = self.key(check)
        self.put("scratch/nested/fixture", "new")
        self.assertNotEqual(self.key(check), old)

    def test_snapshot_uses_index_and_each_dirty_rewrite(self) -> None:
        file = self.put("data.txt", "first")
        self.commit()
        check = Check("repo", "noop", inputs=("repository",))
        original = self.key(check)
        self.put("data.txt", "second")
        self.commit()
        self.assertEqual(self.git("status", "--porcelain"), b"")
        self.assertNotEqual(self.key(check), original)
        self.put("data.txt", "stage1")
        self.git("add", str(file))
        status = self.git("status", "--porcelain")
        staged = self.key(check)
        self.put("data.txt", "stage2")
        self.git("add", str(file))
        self.assertEqual(self.git("status", "--porcelain"), status)
        self.assertNotEqual(self.key(check), staged)
        self.put("data.txt", "dirty1")
        dirty = self.key(check)
        self.put("data.txt", "dirty2")
        self.assertNotEqual(self.key(check), dirty)

    def test_tracked_pathspec_ignores_untracked_and_other_paths(self) -> None:
        self.put("guides/Readme.md", "first")
        self.put("unrelated.cs", "first")
        self.commit()
        check = Check("docs", "noop", tracked_paths=("*.md",))
        before = self.key(check)
        self.put("guides/Draft.md", "scratch")
        self.put("unrelated.cs", "second")
        self.assertEqual(self.key(check), before)
        self.put("guides/Readme.md", "second")
        self.assertNotEqual(self.key(check), before)

    def test_implementation_checkout_and_environment_are_keyed(self) -> None:
        check = Check("docs", "noop", environment=("DOCS_GUIDES_DIR",))
        unrelated = Check("other", "noop")
        self.put("docs/Guide.md", "old")
        with patch.dict(os.environ, {"DOCS_GUIDES_DIR": str(self.root / "docs")}):
            old = self.key(check)
            elsewhere = self.key(unrelated)
            self.put("docs/Guide.md", "new")
            self.assertNotEqual(self.key(check), old)
            self.assertEqual(self.key(unrelated), elsewhere)
        self.put("tooling~/scripts/preflight_checks.py", "new implementation")
        self.assertNotEqual(self.key(unrelated), elsewhere)
        with tempfile.TemporaryDirectory() as other:
            self.assertNotEqual(CacheContext(Path(other)).key_for(unrelated), self.key(unrelated))

    def test_runtime_declarations_scope_version_changes(self) -> None:
        unchanged = Check("unrelated", "noop")
        check = Check("one", "noop", runtimes=("uv",))
        before, old = self.key(check), self.key(unchanged)
        original = CacheContext.command_output

        def new_version(ctx: CacheContext, command_: str, *args: str) -> bytes:
            return b"uv alternate version" if command_ == "uv" else original(ctx, command_, *args)

        with patch.object(CacheContext, "command_output", new_version):
            self.assertNotEqual(self.key(check), before)
            self.assertEqual(self.key(unchanged), old)

    def test_path_selection_and_runtime_environment(self) -> None:
        tool = "tool.cmd" if os.name == "nt" else "tool"
        file = self.put(f"fake/{tool}", "one")
        file.chmod(0o755)
        second = self.put(f"alternate/{tool}", "two")
        second.chmod(0o755)
        with patch.dict(os.environ, {"PATH": f"fake{os.pathsep}alternate"}):
            ctx = CacheContext(self.root)
            self.assertEqual(ctx.resolve_executable(tool), file)
            before = ctx.executable_state(tool)
            self.put(f"alternate/{tool}", "ignored").chmod(0o755)
            self.assertEqual(CacheContext(self.root).executable_state(tool), before)
            self.put(f"fake/{tool}", "changed").chmod(0o755)
            self.assertNotEqual(CacheContext(self.root).executable_state(tool), before)
        with patch.dict(os.environ, {"NODE_OPTIONS": "--require ./untracked.js"}):
            self.assertFalse(cacheable(Check("opaque", "noop", runtime_environment=True)))
            self.assertTrue(cacheable(Check("explicit", "noop")))

    def test_dependency_and_dotnet_tool_content_changes(self) -> None:
        self.put("modules/pkg/index.js", "old")
        self.put("baked/pkg/index.js", "old")
        self.put(".config/dotnet-tools.json", '{"tools":{"docfx":{"version":"2.0"}}}')
        paths = (self.root / "modules", self.root / "baked")
        old = CacheContext(self.root).dependency_state(*paths)
        self.put("baked/pkg/index.js", "new")
        self.assertNotEqual(CacheContext(self.root).dependency_state(*paths), old)
        with patch.dict(os.environ, {"DOTNET_CLI_HOME": str(self.root / "cli"), "NUGET_PACKAGES": str(self.root / "nuget")}):
            old = CacheContext(self.root).dotnet_tool_state("docfx")
            self.put("nuget/docfx/2.0/docfx.dll", "new")
            self.assertNotEqual(CacheContext(self.root).dotnet_tool_state("docfx"), old)

    @unittest.skipIf(os.name == "nt", "requires POSIX symlinks")
    def test_walk_follows_link_changes_and_stops_cycles(self) -> None:
        self.put(".gitignore", "scratch/\n")
        self.commit()
        target = self.put("outside/file", "old")
        link = self.root / "scratch"
        link.symlink_to(target.parent, target_is_directory=True)
        (target.parent / "cycle").symlink_to(target.parent, target_is_directory=True)
        check = Check("links", "noop", paths=("scratch",))
        old = self.key(check)
        target.write_bytes(b"new")
        self.assertNotEqual(self.key(check), old)

    def test_cache_storage_and_stdout(self) -> None:
        check = Check("probe", command("print('run')"))
        store = ResultCache(self.root / "cache")
        context = CacheContext(self.root)

        def run(args: tuple[str, ...]) -> tuple[int, str]:
            output = io.StringIO()
            with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
                code = main(args, [check], context=context, storage=store)
            return code, output.getvalue()

        code, output = run(())
        self.assertEqual(code, 0)
        self.assertIn("ok   probe", output)
        code, output = run(())
        self.assertEqual(code, 0)
        self.assertIn("cached probe", output)
        self.assertIn("1/1 passed, 1 cached", output)
        code, output = run(("--no-cache",))
        self.assertEqual(code, 0)
        self.assertNotIn("cached probe", output)
        code, output = run(("--skip=probe",))
        self.assertEqual(code, 1)
        self.assertIn("no checks to run", output)
        key = context.key_for(check)
        store.entry(check, key).write_text("{broken", encoding="utf-8")
        self.assertFalse(store.read(check, key))
        store.entry(check, key).write_text(json.dumps({"version": CACHE_VERSION, "key": "wrong", "ok": True}), encoding="utf-8")
        self.assertFalse(store.read(check, key))
        self.assertTrue(store.write(check, key))
        self.assertTrue(store.read(check, key))
        with patch.dict(os.environ, {"CI": "1"}):
            self.assertFalse(store.read(check, key))
            self.assertFalse(store.write(check, key))

    @unittest.skipIf(os.name == "nt", "requires POSIX symlinks")
    def test_cache_rejects_entry_and_directory_symlinks(self) -> None:
        check = Check("probe", "noop")
        directory = self.root / "cache"
        directory.mkdir()
        store = ResultCache(directory)
        self.assertTrue(store.write(check, "key"))
        self.assertTrue(store.read(check, "key"))
        entry = store.entry(check, "key")
        target = self.root / "external"
        entry.replace(target)
        contents = target.read_bytes()
        entry.symlink_to(target)
        self.assertFalse(store.read(check, "key"))
        store.clear(check, "key")
        self.assertFalse(entry.is_symlink())
        self.assertEqual(target.read_bytes(), contents)
        alias = self.root / "alias"
        alias.symlink_to(directory, target_is_directory=True)
        self.assertFalse(ResultCache(alias).write(check, "key"))

    def test_early_checks_overlap_keying(self) -> None:
        marker = str(self.root / "started")
        early = Check("early", command(f"import pathlib; pathlib.Path({marker!r}).touch(); raise SystemExit(1)"),
                      cache=False, start_before_cache=True)
        normal = Check("normal", command("import sys; print('normal failure'); sys.exit(1)"))
        reached = threading.Event()

        class Observe(CacheContext):
            def key_for(self, check: Check) -> str:
                for _ in range(100):
                    if Path(marker).is_file():
                        reached.set()
                        break
                    reached.wait(0.05)
                return super().key_for(check)

        output = io.StringIO()
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            result = main((), [early, normal], context=Observe(self.root), storage=ResultCache(self.root / "cache"))
        self.assertEqual(result, 1)
        self.assertTrue(reached.is_set())
        self.assertIn("running 1 additional checks", output.getvalue())
        self.assertIn("normal failure", output.getvalue())
        self.assertIn("--- early failed", output.getvalue())


if __name__ == "__main__":
    unittest.main()
