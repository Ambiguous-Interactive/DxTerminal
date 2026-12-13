"""Terminal package test evidence must come from both named Unity assemblies."""
from __future__ import annotations

from contextlib import redirect_stdout
from io import StringIO
import json
import os
from pathlib import Path
import subprocess
import sys
from unittest.mock import patch
from tempfile import TemporaryDirectory
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from unity import activate_seat, compatibility_docs, package_tests as runner, runner_workspace


def windows_error(code: int) -> OSError:
    error = PermissionError("Simulated Windows file error")
    setattr(error, "winerror", code)
    return error


class SetupTrialTests(unittest.TestCase):
    def test_only_the_complete_offscreen_upgrade_and_first_command_count(self) -> None:
        steps = ["imported", "migrated", "setup-offscreen", "configured", "playing", "submitted", "visible"]
        with TemporaryDirectory() as folder:
            log = Path(folder) / "steps.txt"

            def write(values: list[str]) -> None:
                log.write_text("".join(f"{index + 1000} {value}\n" for index, value in enumerate(values)), encoding="utf-8")

            for incomplete in [[], ["imported", "migrated", "error", "error"], steps + ["error"],
                               steps[:3] + steps[4:], steps[:-1], steps[:-2] + ["visible", "submitted"]]:
                with self.subTest(steps=incomplete):
                    write(incomplete)
                    with self.assertRaisesRegex(ValueError, "first command"):
                        runner.verify_upgrade_steps(log)
            write(steps)
            runner.verify_upgrade_steps(log)

    def test_menu_probe_requires_ordered_steps_from_the_same_five_minute_window(self) -> None:
        with TemporaryDirectory() as folder:
            log = Path(folder) / "steps.txt"
            steps = ["1000 imported", "1001 menu", "1001 configured", "2001 playing", "3000 submitted", "301000 visible"]

            def write(values: list[str]) -> None:
                log.write_text("\n".join(values) + "\n", encoding="utf-8")

            write(steps)
            self.assertEqual(runner.menu_timings(log, 1000)["visible"], 300000)
            for invalid in ([], steps[:1] + steps[2:], steps[:-1], steps + [steps[-1]], steps + ["301001 error"],
                            ["999 imported"] + steps[1:], steps[:1] + ["1002 menu"] + steps[2:],
                            steps[:-1] + ["301001 visible"], steps[:1] + ["1001 setup-offscreen"] + steps[2:]):
                with self.subTest(steps=invalid):
                    write(invalid)
                    with self.assertRaises(ValueError):
                        runner.menu_timings(log, 1000)

    def test_consumer_uses_the_first_quick_start_example_with_the_probe(self) -> None:
        with TemporaryDirectory() as folder:
            assets = Path(folder)
            runner.stage_setup(assets)
            guide = (runner.ROOT / "Documentation~/install.md").read_text(encoding="utf-8")
            snippet = guide.split("```csharp\n", 1)[1].split("```", 1)[0]
            self.assertIn('RegisterCommand("hello-game"', snippet)
            self.assertEqual((assets / "HelloGameCommand.cs").read_text(encoding="utf-8"), snippet)
            self.assertIn('ExecuteMenuItem("GameObject/DxTerminal/Terminal")',
                          (assets / "FirstRunProbe.cs").read_text(encoding="utf-8"))
            self.assertTrue((assets / "Upgrade.cs").is_file())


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


class ReleaseProfileTests(unittest.TestCase):
    def setUp(self) -> None:
        self.version = "6000.5.2f1"
        self.windows = dict(version=self.version, platform="WindowsPlayer", aot=True, symbols=True, catalog=True,
                            calls=True, filtered=True, playerTier=True, passed=True, clipboard="", error="")
        self.web = dict(self.windows, platform="WebGLPlayer", browserUserAgent="Chromium fixture",
                        clipboard="The platform did not keep the text.")

    def test_recommended_requires_the_right_player_and_all_runtime_checks(self) -> None:
        for platform, report in (("Win64", self.windows), ("WebGL", self.web)):
            runner.check_release_report(report, self.version, platform)
            for key in ("aot", "symbols", "catalog", "calls", "filtered", "playerTier", "passed"):
                for bad in (False, None, 1, "true"):
                    with self.subTest(platform=platform, key=key, bad=bad):
                        with self.assertRaisesRegex(ValueError, key):
                            runner.check_release_report({**report, key: bad}, self.version, platform)
            for bad_report in (None, [], {"passed": True}, {**report, "version": "2021.3.45f1"},
                               {**report, "platform": "WindowsEditor"}, {**report, "error": "Trial failed"}):
                with self.subTest(platform=platform, bad_report=bad_report):
                    with self.assertRaises(ValueError):
                        runner.check_release_report(bad_report, self.version, platform)

    def test_browser_report_requires_real_browser_and_clipboard_refusal(self) -> None:
        for key, value in (("clipboard", None), ("clipboard", "Copied"), ("browserUserAgent", ""),
                           ("browserUserAgent", 1)):
            with self.subTest(key=key, value=value):
                with self.assertRaisesRegex(ValueError, key):
                    runner.check_release_report({**self.web, key: value}, self.version, "WebGL")

    def test_stripped_outputs_agree_about_private_direct_and_unrooted_methods(self) -> None:
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            library = root / "Library/Bee/artifacts/Win/ManagedStripped/Assembly-CSharp.dll"
            metadata = root / "Player/Data/il2cpp_data/Metadata/global-metadata.dat"
            browser = root / "Player/Build/Trial.data"
            kept = b"ProfileTrialPlayerKept\0ProfileTrialPrivateKept\0"
            for file in (library, metadata, browser):
                file.parent.mkdir(parents=True)
            with self.assertRaises(ValueError):
                runner.verify_methods(root, root, root)
            browser.write_bytes(kept)
            runner.verify_methods(root, root, root)
            metadata.write_bytes(kept)
            library.write_bytes(kept)
            runner.verify_methods(root, root, root)
            for invalid in (b"ProfileTrialPlayerKept", b"ProfileTrialPrivateKept", kept + b"ProfileTrialUnusedRemoved",
                            kept + b"ProfileTrialDeveloperRemoved", kept + b"ProfileTrialTesterRemoved",
                            kept + b"ProfileTrialEditorRemoved"):
                with self.subTest(invalid=invalid):
                    metadata.write_bytes(invalid)
                    with self.assertRaises(ValueError):
                        runner.verify_methods(root, root, root)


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

    def test_reader_trial_is_exclusive_to_unity_six_graphics(self) -> None:
        for version, graphics, expected in (
            ("2021.3.45f1", True, False), ("2022.3.45f1", True, False),
            ("6000.5.2f1", False, False), ("6000.5.2f1", True, True),
        ):
            with self.subTest(version=version, graphics=graphics), TemporaryDirectory() as directory:
                raw = Path(directory)
                files = ("TerminalReaderTrial.cs", "ReaderHierarchyTests.cs", "ImportedActionTests.cs", "PanelClipboard.cs")
                with zipfile.ZipFile(raw / "sources.zip", "w") as archive:
                    archive.writestr("Samples~/TerminalCommands/Example.cs", "sample")
                    archive.writestr("Tests/Runtime/" + runner.ASSEMBLIES["PlayMode"] + ".asmdef",
                                     json.dumps({"references": ["Unity.InputSystem"]}))
                    for name in (*files, "ShippedPadTests.cs"):
                        archive.writestr("Tests/Runtime/Fixture~/" + name, name)
                    for name in ("TextFieldPasteTests.cs", "TextFieldCopyCutTests.cs"):
                        archive.writestr("Tests/Editor/" + name, "detached " + name)
                project = raw / "project"
                with patch.object(runner.subprocess, "run"):
                    package = runner.create_project(project, version, "test-revision", graphics=graphics)
                manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8"))
                self.assertEqual("com.unity.modules.accessibility" in manifest["dependencies"], expected)
                for name in files:
                    self.assertEqual((package / "Tests/Runtime" / name).is_file(), expected)
                for name in ("TextFieldPasteTests.cs", "TextFieldCopyCutTests.cs"):
                    staged = package / "Tests/Runtime" / name
                    self.assertEqual(staged.is_file(), expected)
                    if expected:
                        self.assertEqual(staged.read_bytes(), (package / "Tests/Editor" / name).read_bytes())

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

    def test_action_control_does_not_need_the_later_sample_fixture(self) -> None:
        with TemporaryDirectory() as directory:
            raw = Path(directory)
            with zipfile.ZipFile(raw / "sources.zip", "w") as archive:
                archive.writestr("Samples~/TerminalCommands/Example.cs", "sample")
                archive.writestr("Tests/Runtime/" + runner.ASSEMBLIES["PlayMode"] + ".asmdef",
                                 json.dumps({"references": ["Unity.InputSystem"]}))
                for name in ("TerminalReaderTrial.cs", "ReaderHierarchyTests.cs", "ShippedPadTests.cs"):
                    archive.writestr("Tests/Runtime/Fixture~/" + name, name)
            with patch.object(runner.subprocess, "run"):
                package = runner.create_project(raw / "project", "6000.5.2f1", runner.ACTION_CONTROL, graphics=True)
            self.assertFalse((package / "Tests/Runtime/ImportedActionTests.cs").exists())

    def test_graphics_requires_each_rendered_check_to_pass(self) -> None:
        assembly = runner.ASSEMBLIES["PlayMode"]
        cases = [runner.INPUT_TEST, runner.PAD_TEST]
        with TemporaryDirectory() as directory:
            path = Path(directory) / "PlayMode.xml"

            def save() -> None:
                body = "".join(f'<test-case fullname="{case}" result="Passed"/>' for case in cases)
                path.write_text(
                    f'<test-run result="Passed" total="{len(cases)}" passed="{len(cases)}" failed="0" skipped="0" inconclusive="0">'
                    f'<test-suite type="Assembly" name="{assembly}.dll" result="Passed">{body}</test-suite></test-run>',
                    encoding="utf-8",
                )

            save()
            self.assertEqual(runner.read_results(path, assembly)["passed"], 2)
            with self.assertRaisesRegex(ValueError, "ScreenReaderTrial"):
                runner.read_results(path, assembly, rendered=True)
            cases.append(f"{assembly}.TerminalActionsTests.ScreenReaderTrialMapsVisibleControls")
            save()
            names = (
                "RenderedDeviceChecks.PointerSelectsCharactersAndCopiesToSystemClipboard",
                "RenderedDeviceChecks.PointerExpandsTheErrorAndCopiesTheTrace",
                "RenderedDeviceChecks.PointerFiltersAndCollapsesWithoutLosingSeverity",
                "RenderedDeviceChecks.PointerAndNativeTextFindTheSameMatchesAsTheCommand",
                "RenderedDeviceChecks.NarrowPanelIsBottomAnchoredWithLargeControls",
                "TerminalUILifecycleTests.EmojiFallbackLoadsOnDemandAndLeavesTheSourceFontAndTextIntact",
                "TerminalSurfaceCaptureTests.CapturesEmojiAbsentFromPlatform",
                "TerminalSurfaceCaptureTests.CapturesEmojiGlyphFallback",
                "TerminalSurfaceCaptureTests.MeasuresT5RenderedLogBudget",
                "TerminalActionsTests.ImportedSampleCommandsExposeTheExpectedControls",
                "TerminalMediaCaptureTests.S2ReviewDark",
                "TerminalMediaCaptureTests.S2ReviewClassic",
            )
            for name in names:
                with self.subTest(missing=name):
                    with self.assertRaisesRegex(ValueError, name):
                        runner.read_results(path, assembly, rendered=True)
                cases.append(f"{assembly}.{name}")
                save()
            self.assertEqual(runner.read_results(path, assembly, rendered=True)["passed"], len(cases))
            report = path.read_text(encoding="utf-8")
            for name in names:
                with self.subTest(skipped=name):
                    path.write_text(
                        report.replace(f'passed="{len(cases)}"', f'passed="{len(cases) - 1}"')
                        .replace('skipped="0"', 'skipped="1"')
                        .replace(name + '" result="Passed"', name + '" result="Skipped"'),
                        encoding="utf-8",
                    )
                    with self.assertRaisesRegex(ValueError, name):
                        runner.read_results(path, assembly, rendered=True)

    def test_action_control_needs_both_matching_tests_without_other_suites(self) -> None:
        assembly = runner.ASSEMBLIES["PlayMode"]
        expected = (f"{assembly}.TerminalMediaCaptureTests.S2ReviewDark",
                    f"{assembly}.TerminalMediaCaptureTests.S2ReviewClassic")
        with TemporaryDirectory() as directory:
            result = Path(directory) / "PlayMode.xml"

            def summary(cases: tuple[str, ...]) -> dict[str, int]:
                tests = "".join(f'<test-case fullname="{name}" result="Passed"/>' for name in cases)
                result.write_text(
                    f'<test-run result="Passed" total="{len(cases)}" passed="{len(cases)}" failed="0" skipped="0" inconclusive="0">'
                    f'<test-suite type="Assembly" name="{assembly}.dll" result="Passed">{tests}</test-suite></test-run>',
                    encoding="utf-8",
                )
                return runner.read_results(result, assembly, revision=runner.ACTION_CONTROL)

            self.assertEqual(summary(expected)["passed"], 2)
            for cases in (expected[:1], expected[1:], expected + expected[:1], expected + (runner.INPUT_TEST,),
                          (runner.PAD_TEST, runner.INPUT_TEST)):
                with self.subTest(cases=cases):
                    with self.assertRaisesRegex(ValueError, "Actions control"):
                        summary(cases)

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
                    xml = (f'<test-run result="{result}" total="2" passed="2" failed="0" skipped="0" inconclusive="0">'
                           f'<test-suite type="Assembly" name="{assembly}.dll" result="{result}">'
                           f'<test-case fullname="{runner.INPUT_TEST}" result="{result}"/>'
                           f'<test-case fullname="{runner.PAD_TEST}" result="{result}"/></test-suite></test-run>')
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
            version = "6000.4.6f1"
            (stamp / "BlankRenderFailsBounds.png").write_bytes(b"negative")
            for scenario in ("CapturesTerminalSmallSurface", "CapturesLightThemeSurface", "CapturesDarkThemeSurface"):
                with self.subTest(missing=scenario):
                    with self.assertRaisesRegex(ValueError, scenario):
                        runner.retain_captures(captures, out, version)
                png = stamp / (scenario + ".png")
                png.write_bytes(b"\x89PNG\r\n\x1a\nfixture")
                manifest = stamp / (scenario + ".manifest.json")
                manifest.write_text(json.dumps(
                    {"scenario": scenario, "complete": True, "unityVersion": version, "graphicsApi": "Direct3D12",
                     "png": png.name, "metrics": {"pngBytes": png.stat().st_size}}), encoding="utf-8")
            runner.retain_captures(captures, out, version)
            self.assertEqual(sorted(file.name for file in (out / "captures" / stamp.name).iterdir()),
                             sorted(file.name for file in stamp.iterdir()))

            manifest = stamp / "CapturesDarkThemeSurface.manifest.json"
            data = json.loads(manifest.read_text(encoding="utf-8"))
            for key, wrong in (("complete", False), ("graphicsApi", "Null"), ("unityVersion", "other")):
                with self.subTest(invalid=key):
                    manifest.write_text(json.dumps({**data, key: wrong}), encoding="utf-8")
                    with self.assertRaisesRegex(ValueError, "CapturesDarkThemeSurface"):
                        runner.retain_captures(captures, out, version)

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
