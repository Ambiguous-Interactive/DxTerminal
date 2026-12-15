"""Terminal package test evidence must come from both named Unity assemblies."""
from __future__ import annotations

from contextlib import redirect_stderr, redirect_stdout
import errno
from io import StringIO
import json
import os
from pathlib import Path
import subprocess
import sys
from unittest.mock import Mock, patch
from tempfile import TemporaryDirectory
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unity import activate_seat, compatibility_docs, package_tests as runner, runner_workspace


def windows_error(code: int) -> OSError:
    error = PermissionError("Simulated Windows file error")
    setattr(error, "winerror", code)
    return error


class CompatibilityDocsTests(unittest.TestCase):
    def test_commands_share_editor_assemblies_and_stop_on_first_failure(self) -> None:
        editor = compatibility_docs.ROOT / "Unity 2021.3 & tools" / "Unity.exe"
        npm = str(editor.parent / ("npm.cmd" if os.name == "nt" else "npm"))
        expected = [
            [npm, "run", "compat:check"],
            ["dotnet", "build", "tooling~/compat/tests/tests-2021.3.csproj", "-c", "Release", "--nologo"],
            [sys.executable, "tooling~/docs/build.py"],
            [sys.executable, "tooling~/scripts/lint_docs_catalog.py"],
        ]
        for failure in (None, 0, 1, 2, 3):
            with self.subTest(failure=failure), patch.dict(os.environ, {
                "UNITY_EDITOR_PATH": str(editor), "UNITY_EDITOR_MANAGED": "stale",
            }), patch.object(compatibility_docs.shutil, "which", return_value=npm) as which, patch.object(
                compatibility_docs.subprocess, "run",
                side_effect=[subprocess.CompletedProcess(command, 17 if index == failure else 0)
                             for index, command in enumerate(expected)],
            ) as run:
                self.assertEqual(compatibility_docs.main(), 0 if failure is None else 17)
                which.assert_called_once_with("npm.cmd" if os.name == "nt" else "npm")
                self.assertEqual([call.args[0] for call in run.call_args_list],
                                 expected if failure is None else expected[:failure + 1])
                for call in run.call_args_list:
                    self.assertEqual(call.kwargs["cwd"], compatibility_docs.ROOT)
                    self.assertEqual(Path(call.kwargs["env"]["UNITY_EDITOR_MANAGED"]),
                                     editor.parent / "Data/Managed/UnityEngine")
                self.assertEqual(os.environ["UNITY_EDITOR_MANAGED"], "stale")


class PackageTests(unittest.TestCase):
    def test_fixture_node_setup_uses_the_job_matrix_flag(self) -> None:
        workflow = (runner.ROOT / ".github/workflows/unity-tests.yml").read_text(encoding="utf-8")
        unity_job = workflow.split("\n  unity-tests:\n", 1)[1]
        job_config = unity_job.split("\n    steps:\n", 1)[0]
        node_step = unity_job.split("\n      - name: Set up Node for compatibility fixtures\n", 1)[1]
        self.assertIn("      FULL_MATRIX: >-", job_config)
        self.assertIn("needs.t13-scope.outputs.matches == 'true'", job_config)
        self.assertIn("if: ${{ env.FULL_MATRIX == 'true' }}", node_step.split("\n      - name:", 1)[0])

    def test_github_actions_entry_keeps_report_path_options_and_exit_status(self) -> None:
        cases = (
            ("2021.3.45f1", "true", "false", ["unity-2021"]),
            ("2022.3.45f1", "True", "false", ["unity-2022"]),
            ("6000.5.2f1", "true", "false", ["unity-6", "unity-6-no-reload"]),
            ("6000.5.2f1", "false", "false", []),
            ("6000.5.2f1", "true", "true", ["unity-6", "unity-6-no-reload"]),
        )
        for version, full_matrix, graphics, legs in cases:
            with self.subTest(version=version, full_matrix=full_matrix, graphics=graphics):
                with TemporaryDirectory(prefix="Unity CI ") as directory:
                    root = Path(directory)
                    result = subprocess.run(
                        [sys.executable, runner.__file__, "--github-actions"],
                        env={**os.environ, "RUNNER_TEMP": directory, "GITHUB_RUN_ID": "1234",
                             "GITHUB_RUN_ATTEMPT": "2", "UNITY_VERSION": version,
                             "UNITY_EDITOR_PATH": str(root / "Missing Unity.exe"),
                             "FULL_MATRIX": full_matrix, "CAPTURE_GRAPHICS": graphics},
                        capture_output=True, text=True, timeout=30,
                    )
                    self.assertEqual(result.returncode, 1, result.stderr)
                    report = json.loads(
                        (root / f"dxterminal-1234-2-{version}" / "run.json").read_text(encoding="utf-8")
                    )
                    self.assertEqual(report["requestedEditor"], version)
                    self.assertEqual(report["graphics"], graphics == "true")
                    self.assertEqual(report["t13"], legs)
                    self.assertFalse(report["passed"])
                    self.assertTrue(report["errors"])

    def test_github_actions_full_matrix_requires_known_fixture_legs(self) -> None:
        with TemporaryDirectory() as directory:
            result = subprocess.run(
                [sys.executable, runner.__file__, "--github-actions"],
                env={**os.environ, "RUNNER_TEMP": directory, "GITHUB_RUN_ID": "1234",
                     "GITHUB_RUN_ATTEMPT": "2", "UNITY_VERSION": "6000.5.3f1",
                     "UNITY_EDITOR_PATH": str(Path(directory) / "Missing Unity.exe"),
                     "FULL_MATRIX": "true", "CAPTURE_GRAPHICS": "false"},
                capture_output=True, text=True, timeout=30,
            )
            self.assertEqual(result.returncode, 2, result.stderr)
            self.assertIn("No T13 legs for Unity 6000.5.3f1", result.stderr)

    def test_consumer_project_compiles_the_archived_terminal_sample(self) -> None:
        with TemporaryDirectory() as directory:
            raw = Path(directory)
            project = raw / "project"
            sample = "Samples~/TerminalCommands"
            asmdef = "TerminalCommands.asmdef"
            assembly = "WallstopStudios.DxCommandTerminal.Samples.TerminalCommands"
            assets = {
                asmdef: json.dumps({"name": assembly}),
                "SimpleCommands.cs": "public class SampleCommand {}",
            }
            with zipfile.ZipFile(raw / "sources.zip", "w") as archive:
                for name, content in assets.items():
                    archive.writestr(f"{sample}/{name}", content)

                archive.writestr("Tests/Runtime/Fixture~/ShippedPadTests.cs", "fixture source")
                archive.writestr("Tests/Runtime/Fixture~/ImportedActionTests.cs", "sample fixture")
                archive.writestr("Tests/Runtime/" + runner.ASSEMBLIES["PlayMode"] + ".asmdef",
                                 json.dumps({"references": ["Unity.InputSystem"]}))
            with patch.object(runner.subprocess, "run"):
                package = runner.create_project(project, "2021.3.45f1", "test-revision")
            for name, content in assets.items():
                self.assertEqual((package / sample / name).read_text(encoding="utf-8"), content)
                imported = project / "Assets/Samples/TerminalCommands" / name
                self.assertTrue(imported.is_file(), f"Missing imported sample asset: {name}")
                self.assertEqual(imported.read_text(encoding="utf-8"), content)

            manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8"))
            self.assertIn("com.unity.inputsystem", manifest["testables"])
            staged = package / "Tests/Runtime"
            self.assertEqual((staged / "ImportedActionTests.cs").read_text(encoding="utf-8"), "sample fixture")
            self.assertEqual((staged / "ShippedPadTests.cs").read_text(encoding="utf-8"), "fixture source")
            definition = staged / (runner.ASSEMBLIES["PlayMode"] + ".asmdef")
            self.assertEqual(json.loads(definition.read_text(encoding="utf-8"))["references"],
                             ["Unity.InputSystem", "Unity.InputSystem.TestFramework"])

            compiled = project / "Library/ScriptAssemblies" / (assembly + ".dll")
            with self.assertRaisesRegex(ValueError, "TerminalCommands"):
                runner.verify_sample_assembly(project)
            compiled.parent.mkdir(parents=True)
            compiled.touch()
            with self.assertRaisesRegex(ValueError, "TerminalCommands"):
                runner.verify_sample_assembly(project)
            compiled.write_bytes(b"compiled sample")
            self.assertEqual(runner.verify_sample_assembly(project), compiled.name)

    def test_only_the_unity_six_graphics_project_gets_the_panel_clipboard_cases(self) -> None:
        for version, graphics, expected in (("2021.3.45f1", True, False), ("2022.3.45f1", True, False),
                                            ("6000.5.2f1", False, False), ("6000.5.2f1", True, True)):
            with self.subTest(version=version, graphics=graphics), TemporaryDirectory() as directory:
                raw = Path(directory)
                names = ("TextFieldPasteTests.cs", "TextFieldCopyCutTests.cs")
                revision = "a1" * 20
                with zipfile.ZipFile(raw / "sources.zip", "w") as archive:
                    archive.comment = revision.encode("ascii")
                    archive.writestr("Samples~/TerminalCommands/SimpleCommands.cs", "class Commands {}")
                    archive.writestr("Tests/Runtime/Fixture~/PanelClipboard.cs", "class PanelClipboard {}")
                    archive.writestr("Tests/Runtime/Fixture~/ShippedPadTests.cs", "fixture source")
                    archive.writestr("Tests/Runtime/Fixture~/ImportedActionTests.cs", "sample fixture")
                    archive.writestr("Tests/Runtime/" + runner.ASSEMBLIES["PlayMode"] + ".asmdef",
                                     json.dumps({"references": ["Unity.InputSystem"]}))
                    for name in names:
                        archive.writestr("Tests/Editor/" + name, "detached " + name)
                with patch.object(runner.subprocess, "run"):
                    package = runner.create_project(raw / "p", version, revision, graphics=graphics)
                stamp = raw / "p/.dxt-capture-revision"
                self.assertEqual(stamp.is_file(), graphics)
                if graphics:
                    self.assertEqual(stamp.read_text(encoding="ascii").strip(), revision)
                for name in (*names, "PanelClipboard.cs"):
                    staged = package / "Tests/Runtime" / name
                    self.assertEqual(staged.is_file(), expected)
                    if expected:
                        source = "Runtime/Fixture~" if name == "PanelClipboard.cs" else "Editor"
                        self.assertEqual(staged.read_bytes(), (package / "Tests" / source / name).read_bytes())

    def test_capture_revision_must_identify_the_archived_source(self) -> None:
        for comment in (b"", b"b" * 40):
            with self.subTest(comment=comment), TemporaryDirectory() as directory:
                raw = Path(directory)
                with zipfile.ZipFile(raw / "sources.zip", "w") as archive:
                    archive.comment = comment
                with patch.object(runner.subprocess, "run"), self.assertRaisesRegex(ValueError, "archive"):
                    runner.create_project(raw / "p", "6000.5.2f1", "a" * 40, graphics=True)
                self.assertFalse((raw / "p/.dxt-capture-revision").exists())

    def test_graphics_report_includes_the_panel_clipboard_verdict(self) -> None:
        for error in (None, ValueError("Missing clipboard case")):
            with self.subTest(failure=bool(error)), TemporaryDirectory() as directory:
                raw = Path(directory)
                out = raw / "evidence"
                out.mkdir()

                def simulate(command: list[str], timeout: int, console: Path) -> int:
                    self.assertNotIn("-nographics", command)
                    Path(command[command.index("-logFile") + 1]).write_text("Editor diagnostics")
                    return 0

                report = {"editorVersion": "6000.5.2f1", "suites": {}, "errors": []}
                with (
                    patch.object(runner, "run_process", side_effect=simulate),
                    patch.object(runner, "read_results", return_value={"passed": 5}),
                    patch.object(runner, "verify_panel_clipboard", return_value=4, side_effect=error) as verify,
                ):
                    runner.package_suites(Path("Unity"), raw, raw, out, True, report)
                verify.assert_called_once_with(raw / "EditMode.xml", raw / "PlayMode.xml")
                self.assertEqual(bool(report["errors"]), error is not None)
                if error:
                    self.assertIn("Missing clipboard case", str(report["errors"]))
                else:
                    self.assertIn("panelClipboardCases", report["suites"]["PlayMode"])
                    self.assertEqual(report["suites"]["PlayMode"]["panelClipboardCases"], 4)

    def test_panel_clipboard_requires_the_same_cases_and_no_skips(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            detached = root / "EditMode.xml"
            panel = root / "PlayMode.xml"
            simple = "WallstopStudios.DxCommandTerminal.Tests.Runtime.TextFieldCopyCutTests"
            paste = "WallstopStudios.DxCommandTerminal.Tests.Runtime.TextFieldPasteTests"
            first = f'<test-case classname="{simple}" fullname="{simple}.Copy" result="Passed"/>'
            second = f'<test-case classname="{paste}" fullname="{paste}.Paste(1)" result="Passed"/>'
            block = "<test-run>{}</test-run>"
            detached.write_text(block.format(first + second.replace("Passed", "Skipped")), encoding="utf-8")
            for body in ("", first, first * 2, first + second * 2, first + second.replace("Passed", "Skipped"),
                         first + second.replace("Paste(1)", "Paste(2)")):
                with self.subTest(body=body):
                    panel.write_text(block.format(body), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "clipboard"):
                        runner.verify_panel_clipboard(detached, panel)
            panel.write_text(block.format(second + first), encoding="utf-8")
            self.assertEqual(2, runner.verify_panel_clipboard(detached, panel))
            detached.write_text(block.format(first), encoding="utf-8")
            panel.write_text(block.format(first), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "clipboard"):
                runner.verify_panel_clipboard(detached, panel)

    def test_fixture_packages_match_supported_editors(self) -> None:
        for editor, inputs, framework in [
            ("2021.3.45f1", "1.15.0", "1.4.6"),
            ("2022.3.45f1", "1.19.0", "1.4.6"),
            ("6000.5.2f1", "1.20.1", "1.7.0"),
        ]:
            with self.subTest(editor=editor):
                self.assertEqual(runner.fixture_dependencies(editor), {
                    "com.unity.inputsystem": inputs, "com.unity.test-framework": framework})

    def test_requires_a_passing_case_from_the_selected_assembly(self) -> None:
        with TemporaryDirectory() as directory:
            path = Path(directory) / "results.xml"
            xml = ('<test-run result="Passed" total="1" passed="1" failed="0" skipped="0" inconclusive="0">'
                   '<test-suite type="Assembly" name="Target.dll" result="Passed">'
                   '<test-case fullname="Tests.One" result="Passed"/></test-suite></test-run>')
            path.write_text(xml)
            self.assertEqual(runner.read_results(path, "Target")["passed"], 1)
            for broken in (
                xml.replace("Target.dll", "Other.dll"),
                xml.replace('total="1"', 'total="0"'),
                xml.replace('result="Passed"/>', 'result="Failed"/>'),
                xml.replace('result="Passed"/>', 'result="Skipped"/>'),
                xml.replace('<test-run result="Passed"', '<test-run result="Failed(Child)"'),
                xml.replace('</test-run>', ''),
            ):
                path.write_text(broken)
                with self.subTest(broken=broken), self.assertRaises(ValueError):
                    runner.read_results(path, "Target")

            path.write_text(xml.replace("Target.dll", runner.ASSEMBLIES["PlayMode"] + ".dll"))
            with self.assertRaisesRegex(ValueError, "Both profile"):
                runner.read_results(path, runner.ASSEMBLIES["PlayMode"])

            only_device = xml.replace("Target.dll", runner.ASSEMBLIES["PlayMode"] + ".dll")
            path.write_text(only_device.replace("Tests.One", runner.INPUT_TEST))
            with self.assertRaisesRegex(ValueError, "ShippedPadTests"):
                runner.read_results(path, runner.ASSEMBLIES["PlayMode"])

    def test_play_mode_must_exercise_the_imported_sample(self) -> None:
        with TemporaryDirectory() as directory:
            path = Path(directory) / "PlayMode.xml"
            assembly = runner.ASSEMBLIES["PlayMode"]
            for name, result in (("Unrelated", "Passed"), ("TerminalActionsTests.ImportedSampleCommandsExposeTheExpectedControls", "Skipped")):
                passed = 3 if result == "Passed" else 2
                path.write_text(f'<test-run result="Passed" total="3" passed="{passed}" failed="0" skipped="{3 - passed}" inconclusive="0">'
                                f'<test-suite type="Assembly" name="{assembly}.dll" result="Passed">'
                                f'<test-case fullname="{runner.INPUT_TEST}" result="Passed"/>'
                                f'<test-case fullname="{runner.PAD_TEST}" result="Passed"/>'
                                f'<test-case fullname="{assembly}.{name}" result="{result}"/></test-suite></test-run>')
                with self.assertRaisesRegex(ValueError, "ImportedSampleCommands"):
                    runner.read_results(path, assembly)

    def test_required_gamepad_trial_must_be_unambiguous(self) -> None:
        with TemporaryDirectory() as directory:
            path = Path(directory) / "PlayMode.xml"
            assembly = runner.ASSEMBLIES["PlayMode"]
            path.write_text(f'<test-run result="Passed" total="4" passed="4" failed="0" skipped="0" inconclusive="0">'
                            f'<test-suite type="Assembly" name="{assembly}.dll" result="Passed">'
                            f'<test-case fullname="{runner.INPUT_TEST}" result="Passed"/>'
                            f'<test-case fullname="{runner.PAD_TEST}" result="Passed"/>'
                            f'<test-case fullname="{runner.PAD_TEST}" result="Passed"/>'
                            f'<test-case fullname="{runner.SAMPLE_TEST}" result="Passed"/></test-suite></test-run>')
            with self.assertRaisesRegex(ValueError, "ShippedPadTests"):
                runner.read_results(path, assembly)

    def test_both_modes_run_and_keep_the_failing_assembly_result(self) -> None:
        for failed_mode in ("EditMode", "PlayMode", None):
            with self.subTest(failed_mode=failed_mode), TemporaryDirectory() as directory:
                raw = Path(directory)
                out = raw / "evidence"
                out.mkdir()
                modes: list[str] = []

                def simulate(command: list[str], timeout: int, console: Path) -> int:
                    mode = command[command.index("-testPlatform") + 1]
                    assembly = command[command.index("-assemblyNames") + 1]
                    self.assertNotIn("-quit", command)
                    self.assertIn("-nographics", command)
                    self.assertGreater(timeout, 0)
                    modes.append(mode)
                    result = "Failed" if mode == failed_mode else "Passed"
                    xml = (f'<test-run result="{result}" total="3" passed="3" failed="0" skipped="0" inconclusive="0">'
                           f'<test-suite type="Assembly" name="{assembly}.dll" result="{result}">'
                           f'<test-case fullname="{runner.INPUT_TEST}" result="{result}"/>'
                           f'<test-case fullname="{runner.PAD_TEST}" result="{result}"/>'
                           f'<test-case fullname="{assembly}.TerminalActionsTests.ImportedSampleCommandsExposeTheExpectedControls" '
                           f'result="{result}"/></test-suite></test-run>')
                    Path(command[command.index("-testResults") + 1]).write_text(xml)
                    Path(command[command.index("-logFile") + 1]).write_text("Editor diagnostics")
                    return 0

                report = {"suites": {}, "errors": []}
                with patch.object(runner, "run_process", side_effect=simulate):
                    runner.package_suites(Path("Unity"), raw, raw, out, False, report)
                self.assertEqual(modes, ["EditMode", "PlayMode"])
                self.assertEqual(bool(report["errors"]), failed_mode is not None)
                self.assertEqual({p.name for p in out.iterdir()},
                                 {"EditMode.xml", "EditMode.log", "PlayMode.xml", "PlayMode.log"})
                if failed_mode:
                    self.assertIn(failed_mode, str(report["errors"]))

    def test_input_profile_requires_one_canonical_setting(self) -> None:
        with TemporaryDirectory() as directory:
            raw = Path(directory)
            project = raw / "project"
            settings = project / "ProjectSettings/ProjectSettings.asset"
            settings.parent.mkdir(parents=True)
            with patch.object(runner, "run_process", return_value=0):
                settings.write_text("PlayerSettings:\n  activeInputHandler: 0\n")
                runner.prepare_profile(Path("Unity"), project, raw, raw / "out")
                self.assertIn("activeInputHandler: 2", settings.read_text())
                for bad in ("", "  activeInputHandler: 3", "  activeInputHandler: 2\n  activeInputHandler: 2"):
                    settings.write_text(bad)
                    with self.assertRaises(ValueError):
                        runner.prepare_profile(Path("Unity"), project, raw, raw / "out")

    def test_restart_manager_limits_the_query_to_one_file_and_ends_started_sessions(self) -> None:
        import ctypes

        path = Path("private-folder") / "create-project.log"

        def fill(handle, needed, count, users, reason) -> int:
            self.assertEqual(ctypes.sizeof(users[0]), 668)
            self.assertEqual(len(users), 16)
            count._obj.value = 3
            users[0].pid = 105
            users[1].pid = 28
            users[2].pid = 105
            return 0

        for failing in ("start", "register", "list", "none"):
            with self.subTest(failing=failing), patch.object(ctypes, "WinDLL", create=True) as load:
                api = load.return_value
                api.RmStartSession.return_value = 1 if failing == "start" else 0
                api.RmRegisterResources.return_value = 1 if failing == "register" else 0
                api.RmGetList.side_effect = fill if failing != "list" else lambda *args: 234
                result = runner_workspace._file_users(path)
                self.assertEqual(result, (28, 105) if failing == "none" else None)
                load.assert_called_once_with("Rstrtmgr.dll", winmode=0x0800)
                if failing == "start":
                    api.RmRegisterResources.assert_not_called()
                    api.RmEndSession.assert_not_called()
                else:
                    args = api.RmRegisterResources.call_args.args
                    self.assertEqual(list(args[2]), [str(path)])
                    self.assertEqual(args[3:], (0, None, 0, None))
                    api.RmEndSession.assert_called_once_with(args[0])

    def test_sharing_observation_only_starts_on_known_absolute_windows_logs(self) -> None:
        log = Path.cwd() / "PlayMode.log"
        with patch.object(runner_workspace, "Thread") as thread:
            with patch.object(sys, "platform", "linux"):
                runner_workspace._SharingWait(log)
            with patch.object(sys, "platform", "win32"):
                runner_workspace._SharingWait(log.with_name("private.log"))
                runner_workspace._SharingWait(Path("PlayMode.log"))
                thread.assert_not_called()
                probe = runner_workspace._SharingWait(log)
                thread.assert_called_once_with(target=probe._observe, args=(log,), daemon=True)
                thread.return_value.start.assert_called_once_with()
                self.assertEqual(probe.users, "pending")
                thread.return_value.start.side_effect = RuntimeError("no thread")
                self.assertEqual(runner_workspace._SharingWait(log).users, "unavailable")

    def test_observation_failure_stays_private_and_does_not_block_recovery(self) -> None:
        for outcome, text in ((OSError("private failure"), "unavailable"), ((), "none"), ((42, 69), "42,69")):
            with self.subTest(text=text):
                output = StringIO()
                probe = runner_workspace._SharingWait(Path("activation.log"))
                with patch.object(runner_workspace, "_file_users", return_value=outcome, side_effect=outcome if isinstance(outcome, OSError) else None):
                    probe._observe(Path("activation.log"))
                with redirect_stderr(output):
                    probe.report("read", 2, "recovered")
                self.assertIn("candidate_pids=" + text, output.getvalue())
                self.assertNotIn("private failure", output.getvalue())

    def test_sharing_retry_names_known_operations_and_bounds_the_observation(self) -> None:
        log = Path("private-name") / "activation.log"
        diagnostics = StringIO()
        blocked = windows_error(32)
        blocked.filename = str(log)
        with (
            redirect_stderr(diagnostics),
            patch.object(runner_workspace.time, "monotonic_ns", side_effect=[1_000_000, 1_026_000_000]),
            patch.object(runner_workspace.time, "sleep") as delay,
            patch.object(Path, "read_text", side_effect=[blocked, blocked, "private contents"]),
        ):
            self.assertEqual(runner_workspace.read_editor_text(log), "private contents")
        self.assertEqual(delay.call_count, 2)
        output = diagnostics.getvalue()
        self.assertEqual(output.count("Waiting for Windows"), 1)
        self.assertIn("operation=read first_file=activation.log", output)
        self.assertIn("retries=2 elapsed_ms=1025 outcome=recovered", output)
        self.assertNotIn("private", output)

    def test_sharing_retry_does_not_echo_unknown_names_or_hide_failure(self) -> None:
        diagnostics = StringIO()
        blocked = windows_error(32)
        path = Path("private-name") / "token1234\n::warning::secret.log"
        with (
            redirect_stderr(diagnostics),
            patch.object(runner_workspace.time, "sleep"),
            patch.object(Path, "read_text", side_effect=blocked),
            self.assertRaises(OSError) as failure,
        ):
            runner_workspace.read_editor_text(path)
        self.assertIs(failure.exception, blocked)
        output = diagnostics.getvalue()
        self.assertIn("first_file=other", output)
        self.assertIn("retries=20", output)
        self.assertIn("outcome=exhausted", output)
        for term in ("private", "token", "secret", "::warning::"):
            self.assertNotIn(term, output)

    def test_workspace_cleanup_uses_the_failing_file_and_keeps_the_original_error(self) -> None:
        blocked = windows_error(32)
        blocked.filename = "private-name/create-project.log"
        diagnostics = StringIO()
        denied = windows_error(5)
        workspace = Mock()
        workspace.name = "private-name"
        workspace.cleanup.side_effect = [blocked, denied]
        with (
            redirect_stderr(diagnostics),
            patch.object(runner_workspace.time, "sleep") as delay,
            patch.object(runner_workspace.tempfile, "TemporaryDirectory", return_value=workspace),
            self.assertRaises(OSError) as failure,
        ):
            with runner_workspace.temporary_workspace(prefix="private-name-", directory=None):
                pass
        self.assertIs(failure.exception, denied)
        delay.assert_called_once_with(runner_workspace.SHARING_RETRY_DELAY)
        output = diagnostics.getvalue()
        self.assertIn("operation=cleanup first_file=create-project.log", output)
        self.assertIn("outcome=interrupted", output)
        self.assertNotIn("private", output)

    def test_project_preparation_reads_log_after_sharing_violation(self) -> None:
        with TemporaryDirectory() as directory:
            raw = Path(directory)
            project = raw / "project"
            settings = project / "ProjectSettings/ProjectSettings.asset"
            settings.parent.mkdir(parents=True)
            settings.write_text("PlayerSettings:\n  activeInputHandler: 0\n")
            log = raw / "create-project.log"
            log.write_text("Project created")
            read_text = Path.read_text
            blocked: list[Path] = []

            def read(path: Path, *args, **kwargs) -> str:
                if path == log and not blocked:
                    blocked.append(path)
                    raise windows_error(32)
                return read_text(path, *args, **kwargs)

            with (patch.object(runner, "run_process", return_value=0), patch.object(Path, "read_text", read),
                  patch.object(runner_workspace.time, "sleep") as sleep):
                runner.prepare_profile(Path("Unity"), project, raw, raw / "out")
            self.assertEqual(blocked, [log])
            sleep.assert_called_once_with(runner_workspace.SHARING_RETRY_DELAY)
            self.assertEqual((raw / "out" / log.name).read_text(), "Project created")
            self.assertIn("activeInputHandler: 2", settings.read_text())

    def test_project_preparation_recovers_from_one_upm_disconnect(self) -> None:
        disconnect = "IPCStream (Upm-38816): IPC stream failed to read (Not connected)"
        cancellation = "[Package Manager] Failed to resolve packages: operation cancelled."
        diagnostic = f"{disconnect}\n{cancellation}\n"
        for first_code, first_log, second_code, retries in (
            (1, diagnostic, 0, True),
            (1, diagnostic, 1, True),
            (1, cancellation, 0, False),
            (1, disconnect, 0, False),
            (1, None, 0, False),
            (2, diagnostic, 0, False),
            (0, diagnostic, 0, False),
        ):
            with self.subTest(first_code=first_code, first_log=first_log, second_code=second_code):
                with TemporaryDirectory() as directory:
                    raw = Path(directory)
                    project = raw / "p"
                    out = raw / "out"
                    projects: list[Path] = []

                    def editor(command: list[str], _timeout: int, console: Path) -> int:
                        target = Path(command[command.index("-createProject") + 1])
                        self.assertFalse(target.exists())
                        projects.append(target)
                        first = len(projects) == 1
                        settings = target / "ProjectSettings/ProjectSettings.asset"
                        settings.parent.mkdir(parents=True)
                        settings.write_text("PlayerSettings:\n  activeInputHandler: 0\n")
                        log = Path(command[command.index("-logFile") + 1])
                        content = first_log if first else diagnostic
                        if content is not None:
                            log.write_text(content.rstrip("\n") + "\nAuthorization: Bearer fake-token\n")
                        console.write_text("first" if first else "second")
                        return first_code if first else second_code

                    with patch.object(runner, "run_process", side_effect=editor):
                        if first_code == 0 or (retries and second_code == 0):
                            prepared = runner.prepare_profile(Path("Unity"), project, raw, out)
                            self.assertEqual(prepared, projects[-1])
                            settings = prepared / "ProjectSettings/ProjectSettings.asset"
                            self.assertIn("activeInputHandler: 2", settings.read_text())
                        else:
                            with self.assertRaisesRegex(ValueError, "Creating the consumer project failed"):
                                runner.prepare_profile(Path("Unity"), project, raw, out)
                    self.assertEqual(len(projects), 2 if retries else 1)
                    self.assertEqual((out / "create-console.log").read_text(), "first")
                    self.assertEqual((out / "create-project.log").exists(), first_log is not None)
                    if first_log is not None:
                        self.assertIn(first_log, (out / "create-project.log").read_text())
                    if retries:
                        self.assertEqual((out / "create-console-retry.log").read_text(), "second")
                        self.assertIn(diagnostic, (out / "create-project-retry.log").read_text())
                    for log in out.glob("*.log"):
                        self.assertNotIn("fake-token", log.read_text())

    @unittest.skipUnless(sys.platform == "win32", "Requires Windows Restart Manager")
    def test_restart_manager_finds_the_process_holding_a_real_log(self) -> None:
        with TemporaryDirectory() as directory:
            log = Path(directory) / "create-project.log"
            with log.open("wb"):
                # A second process checks the exact file while this process keeps it open.
                query = (
                    "import sys; from pathlib import Path; sys.path.insert(0, sys.argv[1]); "
                    "import runner_workspace; users = runner_workspace._file_users(Path(sys.argv[2])); "
                    "print(int(sys.argv[3]) in (users or ()))"
                )
                result = subprocess.run(
                    [sys.executable, "-IS", "-c", query, str(Path(runner_workspace.__file__).parent), str(log), str(os.getpid())],
                    check=True, timeout=30, capture_output=True, text=True,
                )
                self.assertEqual(result.stdout.strip(), "True")

    @unittest.skipUnless(sys.platform == "win32", "Requires Windows file sharing")
    def test_workspace_cleanup_waits_for_a_real_windows_log_handle(self) -> None:
        with TemporaryDirectory() as directory:
            log_stream = None

            def release(_seconds: float) -> None:
                assert log_stream is not None
                log_stream.close()

            try:
                with patch.object(runner_workspace.time, "sleep", side_effect=release) as sleep:
                    with runner_workspace.temporary_workspace(prefix="test-", directory=directory) as raw:
                        log = raw / "activation.log"
                        log.write_text("Mock activation log")
                        log_stream = log.open("rb")
                sleep.assert_called_once_with(runner_workspace.SHARING_RETRY_DELAY)
                self.assertFalse(raw.exists())
            finally:
                if log_stream is not None:
                    log_stream.close()

    def test_only_a_confirmed_windows_sharing_violation_delays_an_ambiguous_read(self) -> None:
        path = Path("activation.log")
        for platform, code, opens, delays in [("linux", 32, 0, 0), ("win32", 5, 1, 0), ("win32", 32, 1, 1)]:
            ambiguous = PermissionError(errno.EACCES, "access denied")
            native = windows_error(code)
            with (
                self.subTest(platform=platform, code=code),
                patch.object(sys, "platform", platform),
                patch.object(Path, "read_text", side_effect=[ambiguous, "ok"]),
                patch.object(runner_workspace, "_open_windows_log", side_effect=native) as opener,
                patch.object(runner_workspace.time, "sleep") as delay,
            ):
                if delays:
                    self.assertEqual(runner_workspace.read_editor_text(path), "ok")
                else:
                    with self.assertRaises(PermissionError) as failure:
                        runner_workspace.read_editor_text(path)
                    self.assertIs(failure.exception, native if opens else ambiguous)
            self.assertEqual(opener.call_count, opens)
            self.assertEqual(delay.call_count, delays)

    @unittest.skipUnless(sys.platform == "win32", "Requires Windows file sharing")
    def test_read_recovers_from_an_exclusive_windows_log_handle(self) -> None:
        import ctypes
        from ctypes import wintypes

        with TemporaryDirectory() as directory:
            log = Path(directory) / "create-project.log"
            log.write_bytes(b"\xef\xbb\xbfok\r\n\xff")
            api = ctypes.WinDLL("kernel32.dll", use_last_error=True, winmode=0x0800)
            api.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                                        wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
            api.CreateFileW.restype = wintypes.HANDLE
            api.CloseHandle.argtypes = [wintypes.HANDLE]
            handle = api.CreateFileW(str(log), 0x80000000, 0, None, 3, 0, None)
            self.assertNotEqual(handle, wintypes.HANDLE(-1).value)

            def release(_seconds: float) -> None:
                nonlocal handle
                self.assertIsNotNone(handle)
                self.assertTrue(api.CloseHandle(handle))
                handle = None

            try:
                with patch.object(runner_workspace.time, "sleep", side_effect=release) as delay:
                    self.assertEqual(runner_workspace.read_editor_text(log), "ok\n\ufffd")
                delay.assert_called_once_with(runner_workspace.SHARING_RETRY_DELAY)
            finally:
                if handle is not None:
                    api.CloseHandle(handle)

            # If the owner exits between opens, read the successful handle and release it.
            with patch.object(Path, "read_text", side_effect=PermissionError(errno.EACCES, "access denied")):
                self.assertEqual(runner_workspace.read_editor_text(log), "ok\n\ufffd")
            log.unlink()

    def test_sharing_retries_are_bounded_and_other_errors_fail_immediately(self) -> None:
        for winerror, retries in [(32, runner_workspace.MAX_SHARING_RETRIES), (5, 0)]:
            error = windows_error(winerror)
            with (self.subTest(winerror=winerror), patch.object(runner_workspace.time, "sleep") as sleep,
                  patch.object(Path, "read_text", side_effect=error) as read,
                  self.assertRaises(OSError) as failure):
                runner_workspace.read_editor_text(Path("activation.log"))
            self.assertIs(failure.exception, error)
            self.assertEqual(read.call_count, retries + 1)
            self.assertEqual(sleep.call_count, retries)

    def test_activation_keeps_private_logs_and_retries_only_transient_license_failures(self) -> None:
        for diagnostic, exit_codes, reason in [
            ("Licensing:: error 20111", [1, 0], None),
            ("Licensing:: error 20111", [1, 1], "activation limit"),
            ("Licensing:: error 20111 and 20113", [1], "licensing code 20113"),
            ("Failed to resolve packages: operation cancelled", [1], "package resolution cancelled"),
            ("Editor error", [1], "unrecognized editor log"),
            (None, [1], "editor log missing"),
        ]:
            with self.subTest(diagnostic=diagnostic), TemporaryDirectory() as directory:
                environment = {
                    "RUNNER_TEMP": directory, "UNITY_EDITOR_PATH": "Unity",
                    "UNITY_EMAIL": "email", "UNITY_SERIAL": "serial", "UNITY_PASSWORD": "password",
                }

                def open_editor(command, *, cwd, env, **_kwargs):
                    self.assertEqual(env, {key: environment[key] for key in ("RUNNER_TEMP", "UNITY_EDITOR_PATH")})
                    if diagnostic is not None:
                        log = Path(command[command.index("-logFile") + 1])
                        log.write_text(diagnostic + "\nemail serial password raw-log-marker", encoding="utf-8")
                    self.assertEqual(cwd.parent, Path(directory))
                    return process.return_value

                output = StringIO()
                with (redirect_stdout(output),
                      patch.dict(os.environ, environment, clear=True),
                      patch.object(activate_seat.subprocess, "Popen") as process,
                      patch.object(activate_seat.time, "sleep") as sleep):
                    process.side_effect = open_editor
                    process.return_value.__enter__.return_value.wait.side_effect = exit_codes
                    if reason is None:
                        activate_seat.activate()
                    else:
                        with self.assertRaises(SystemExit) as failure:
                            activate_seat.activate()
                        self.assertEqual(str(failure.exception), f"Unity activation failed (exit 1, {reason})")
                    if len(exit_codes) == 2:
                        sleep.assert_called_once_with(15)
                        self.assertEqual(output.getvalue(),
                                         "Unity activation failed (exit 1, activation limit). Retrying.\n")
                    else:
                        sleep.assert_not_called()
                        self.assertEqual(output.getvalue(), "")
                    self.assertEqual(process.call_count, len(exit_codes))
                self.assertEqual(list(Path(directory).iterdir()), [])

    def test_rendered_evidence_requires_runtime_and_theme_captures(self) -> None:
        with TemporaryDirectory() as directory:
            out = Path(directory) / "out"
            captures = Path(directory) / "t4"
            stamp = captures / "timestamp"
            stamp.mkdir(parents=True)
            revision = "a" * 40
            version = "6000.4.6f1"
            (stamp / "BlankRenderFailsBounds.png").write_bytes(b"negative")
            for scenario in ("CapturesTerminalSmallSurface", "CapturesLightThemeSurface", "CapturesDarkThemeSurface"):
                with self.subTest(missing=scenario):
                    with self.assertRaisesRegex(ValueError, scenario):
                        runner.retain_captures(captures, out, version, revision)
                png = stamp / (scenario + ".png")
                png.write_bytes(b"\x89PNG\r\n\x1a\nfixture")
                manifest = stamp / (scenario + ".manifest.json")
                manifest.write_text(json.dumps(
                    {"scenario": scenario, "revision": revision, "complete": True, "unityVersion": version, "graphicsApi": "Direct3D12",
                     "png": png.name, "metrics": {"pngBytes": png.stat().st_size}}), encoding="utf-8")
            runner.retain_captures(captures, out, version, revision)
            self.assertEqual(sorted(file.name for file in (out / "captures" / stamp.name).iterdir()),
                             sorted(file.name for file in stamp.iterdir()))

            # Every fixture needs a source, including controls outside the required three.
            control = stamp / "BlankRenderFailsBounds.manifest.json"
            for value in (None, "b" * 40, revision):
                with self.subTest(revision=value):
                    control.write_text(json.dumps({"complete": False, "revision": value}), encoding="utf-8")
                    if value == revision:
                        runner.retain_captures(captures, out, version, revision)
                    else:
                        with self.assertRaisesRegex(ValueError, "BlankRenderFailsBounds"):
                            runner.retain_captures(captures, out, version, revision)
                        saved = out / "captures" / stamp.name / control.name
                        self.assertEqual(saved.read_bytes(), control.read_bytes())

            manifest = stamp / "CapturesDarkThemeSurface.manifest.json"
            data = json.loads(manifest.read_text(encoding="utf-8"))
            for key, wrong in (("complete", False), ("graphicsApi", "Null"), ("unityVersion", "other")):
                with self.subTest(invalid=key):
                    manifest.write_text(json.dumps({**data, key: wrong}), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "CapturesDarkThemeSurface"):
                        runner.retain_captures(captures, out, version, revision)

    def test_t13_retains_reports_without_copying_editor_or_project_data(self) -> None:
        with TemporaryDirectory() as directory:
            raw = Path(directory)
            out = raw / "evidence"

            def simulate(command: list[str], timeout: int, console: Path) -> int:
                self.assertEqual(command[0], sys.executable)
                destination = Path(command[command.index("--out") + 1])
                if "--only" not in command:
                    destination.write_bytes(b"test package")
                else:
                    self.assertEqual(Path(command[command.index("--artifact") + 1]).read_bytes(), b"test package")
                    leg = command[command.index("--only") + 1]
                    project = destination / leg / "project"
                    project.mkdir(parents=True)
                    for xml in ("results.xml", "playmode-results.xml"):
                        (project.parent / xml).write_text("<test-run/>")
                    (project / "private.dat").write_text("private")
                    (destination / "matrix-manifest.json").write_text(json.dumps(
                        {"complete": True, "failed": False, "selectedLegs": [leg]}))
                    (destination / leg / "manifest.json").write_text(json.dumps(
                        {"failure": "[Licensing::Client] access token: dummy1234"}))
                return 0

            errors: list[str] = []
            with patch.object(runner, "run_process", side_effect=simulate):
                runner.run_t13(Path("Unity"), ["unity-6"], raw, out, errors)
            self.assertEqual(errors, [])
            self.assertEqual({p.name for p in (out / "unity-6").iterdir()}, {"manifest.json", "matrix-manifest.json", "results.xml", "playmode-results.xml"})
            detail = json.loads((out / "unity-6/manifest.json").read_text())
            self.assertNotIn("dummy1234", detail["failure"])

    def test_scrubs_licensing_diagnostics_from_retained_text(self) -> None:
        text = '[Licensing::Client] Successfully updated the access token: AbC.1234\nAuthorization: Bearer abcd1234\n'
        self.assertNotIn("AbC.1234", runner.redact(text))
        self.assertNotIn("abcd1234", runner.redact(text))


if __name__ == "__main__":
    unittest.main()
