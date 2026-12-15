"""Cover the T13 matrix, project profiles, and phase reports without Unity."""

from __future__ import annotations

import hashlib
import json
import sys
import tempfile
import unittest
from collections.abc import Mapping, Sequence
from pathlib import Path
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from release.import_drill import SETTLE_PHASE_ENV, UnityRun
from t13 import compatibility_fixtures as runner
from t13.fixture_configuration import (
    Profile, apply_project_settings, decode_matrix, load_matrix, parse_test_results,
    read_domain_settings, read_input_handler,
)
from test_import_drill import payload, unity_asset

VALID_XML = '<test-run result="Passed" total="1" passed="1" failed="0" skipped="0" inconclusive="0" />'


class Profiles(unittest.TestCase):
    def test_pinned_matrix_profiles_and_resolution(self) -> None:
        matrix = load_matrix(runner.MATRIX)
        default, no_reload = matrix.editors[-2:]
        self.assertEqual(default.profile, Profile("legacy", True))
        self.assertEqual(no_reload.profile, Profile("legacy", False))
        self.assertTrue(default.matches("6000.5.2f1"))
        self.assertFalse(default.matches("6000.5.1f1"))
        args = runner.parse_args(["--artifact=a", "--only=unity-6", "--unity-6=Editor", "--timeout-minutes=12"])
        self.assertEqual(runner.resolve_legs(args, matrix), [default])
        incomplete = runner.parse_args(["--artifact", "a", "--unity", "Editor"])
        with self.assertRaisesRegex(ValueError, r"missing --unity-2021"):
            runner.resolve_legs(incomplete, matrix)

    def test_limit_import_workers_during_unity_six_settle_and_play_mode_reload(self) -> None:
        for leg in load_matrix(runner.MATRIX).editors:
            with self.subTest(leg=leg.id), tempfile.TemporaryDirectory() as scratch:
                root = Path(scratch)
                phases = runner.unity_phases(root, root / "project", runner.Options(root / "package.unitypackage"), leg)
                self.assertEqual([p.name for p in phases], ["import", "settle", "tests", "playmode-tests"])
                for phase in phases:
                    single = (
                        (phase.name == "settle" and leg.id in ("unity-6", "unity-6-no-reload"))
                        or (phase.name == "playmode-tests" and leg.id == "unity-6")
                    )
                    for flag in ("-desiredWorkerCount", "-standbyWorkerCount"):
                        self.assertEqual(phase.args.count(flag), int(single))
                        if single:
                            self.assertEqual(phase.args[phase.args.index(flag) + 1], "1")

    def test_matrix_rejects_invalid_leg_inputs(self) -> None:
        raw = json.loads(runner.MATRIX.read_bytes())
        for edits, problem in (
            ({"coverage": []}, "coverage"),
            ({"inputProfile": "undefined"}, "inputProfile"),
            ({"domainReloadEnabled": "off"}, "domainReloadEnabled"),
            ({"editors": raw["editors"][1:]}, "missing the 2021.3 editor"),
            ({"editors": [*raw["editors"], raw["editors"][0]]}, "duplicate"),
            ({"editors": [{**raw["editors"][0], "id": "../unsafe"}]}, "invalid id"),
        ):
            with self.subTest(problem=problem), self.assertRaisesRegex(ValueError, problem):
                decode_matrix({**raw, **edits})

    def test_yml_settings_preserve_line_endings_and_fail_before_touching_other_file(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            project = Path(scratch)
            settings = project / "ProjectSettings"
            settings.mkdir()
            player = settings / "ProjectSettings.asset"
            editor = settings / "EditorSettings.asset"
            original = b"PlayerSettings:\r\n  activeInputHandler: 0 \r\n  other: 7\r\n"
            player.write_bytes(original)
            bad = b"m_EnterPlayModeOptionsEnabled: 1\nm_EnterPlayModeOptions: 0\nm_EnterPlayModeOptions: 2\n"
            editor.write_bytes(bad)
            with self.assertRaisesRegex(ValueError, r"exactly one m_EnterPlayModeOptions"):
                apply_project_settings(project, Profile("both", False))
            self.assertEqual(player.read_bytes(), original)
            self.assertEqual(editor.read_bytes(), bad)
            editor.write_bytes(b"m_EnterPlayModeOptionsEnabled: 1\nm_EnterPlayModeOptions: 3\n")
            apply_project_settings(project, Profile("both", False))
            self.assertEqual(player.read_bytes(), original.replace(b"Handler: 0", b"Handler: 2"))
            self.assertEqual(read_input_handler(project), 2)
            self.assertEqual(read_domain_settings(project), {"enabled": 1, "options": 1, "domainReloadEnabled": False})
            self.assertEqual(parse_test_results(settings / "missing")["reason"], "test results file was not written")

    def test_xml_validates_structure_and_all_passed_counts(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            result = Path(scratch) / "results.xml"
            elements = '<test-suite><test-case><output><![CDATA[log <test-run> ]]></output></test-case></test-suite>'
            for valid in (VALID_XML, '<?xml version="1.0"?>' + VALID_XML, VALID_XML.replace(" />", f">{elements}</test-run>")):
                result.write_text(valid)
                self.assertEqual(parse_test_results(result), {"passed": True, "result": "Passed", "reason": None})
            cases = (
                ("", "malformed test-run root"),
                (VALID_XML.replace(" />", "><test-suite>"), "malformed test-run root"),
                (VALID_XML.replace(" />", "><test-run/></test-run>"), "malformed test-run root"),
                (VALID_XML.replace(" />", '><child name="a"name="b"/></test-run>'), "malformed test-run root"),
                ("<!DOCTYPE test-run>" + VALID_XML, "malformed test-run root"),
                (VALID_XML.replace('result="Passed"', 'result="Passed" result="Failed"'), "malformed test-run attributes"),
                (VALID_XML.replace('result="Passed"', 'result="Failed"'), "result is not Passed"),
                (VALID_XML.replace('total="1"', 'total="-1"'), "total count is invalid"),
                (VALID_XML.replace('total="1"', 'total="9999999999999999"'), "total count is invalid"),
                (VALID_XML.replace(' inconclusive="0"', ""), "inconclusive count is invalid"),
                (VALID_XML.replace('total="1"', 'total="0"'), "no passed tests"),
                (VALID_XML.replace('total="1"', 'total="2"'), "passed count does not equal total"),
                (VALID_XML.replace('skipped="0"', 'skipped="1"'), "failed, skipped, or inconclusive tests"),
            )
            for xml, problem in cases:
                with self.subTest(problem=problem):
                    result.write_text(xml)
                    parsed = parse_test_results(result)
                    self.assertFalse(parsed["passed"])
                    assert parsed["reason"] is not None
                    self.assertIn(problem, parsed["reason"])


class MatrixRun(unittest.TestCase):
    def test_artifact_provenance_and_four_editor_phases(self) -> None:
        buffer = (runner.ROOT / "package.json").read_bytes()
        name = json.loads(buffer)["name"]
        archive = payload(unity_asset("a" * 32, f"Packages/{name}/package.json", buffer))
        digest = hashlib.sha256(archive).hexdigest()
        matrix = load_matrix(runner.MATRIX)
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            artifact = root / "package.unitypackage"
            artifact.write_bytes(archive)
            for problem in (None, "artifact hash", "identity", "version", "compiler", "input", "reload", "results"):
                with self.subTest(problem=problem):
                    out = root / str(problem)
                    opts = runner.Options(artifact, output=out, only="unity-6-no-reload", unity="Editor")
                    calls: list[str] = []

                    def simulate(
                        _: str, args: Sequence[str], timeout: float, env: Mapping[str, str] | None,
                    ) -> UnityRun:
                        self.assertEqual(timeout, 1200)
                        log = Path(args[args.index("-logFile") + 1])
                        project = Path(args[args.index("-projectPath") + 1])
                        settings = project / "ProjectSettings"
                        calls.append(log.stem)
                        log.write_text("error CS1234\n" if problem == "compiler" else "phase done\n")
                        if "-importPackage" in args:
                            self.assertIn("-quit", args)
                            (settings / "ProjectSettings.asset").write_text("activeInputHandler: 1\n")
                            (settings / "EditorSettings.asset").write_text("m_EnterPlayModeOptionsEnabled: 0\nm_EnterPlayModeOptions: 0\n")
                        elif "-executeMethod" in args:
                            self.assertEqual(env, SETTLE_PHASE_ENV)
                            self.assertTrue((project / "Assets/Compatibility/Editor/EditorCompatibilityProbe.cs").is_file())
                            if problem == "input":
                                (settings / "ProjectSettings.asset").write_text("activeInputHandler: 2\n")
                            if problem == "reload":
                                (settings / "EditorSettings.asset").write_text("m_EnterPlayModeOptionsEnabled: 0\nm_EnterPlayModeOptions: 0\n")
                        else:
                            assert env is not None
                            self.assertEqual(env["DX_T13_DOMAIN_RELOAD_ENABLED"], "0")
                            result = Path(args[args.index("-testResults") + 1])
                            result.write_text(VALID_XML.replace("Passed", "Failed") if problem == "results" else VALID_XML)
                        return UnityRun(code=0)

                    runtime = runner.Runtime(
                        run=simulate, probe=lambda _: "6000.4.6f1" if problem == "version" else "6000.5.2f1",
                        validate=lambda _project, _artifact: ([], []),
                    )
                    data = archive if problem != "identity" else payload(unity_asset(
                        "a" * 32, "Packages/old/package.json", b'{"name":"old","version":"1"}',
                    ))
                    artifact.write_bytes(data)
                    expected = "wrong" if problem == "artifact hash" else hashlib.sha256(data).hexdigest()
                    report = runner.run_matrix(opts, matrix, runtime=runtime, expected_digest=expected)
                    disk = json.loads((out / "matrix-manifest.json").read_bytes())
                    self.assertEqual(disk["selectedLegs"], ["unity-6-no-reload"])
                    self.assertTrue(disk["complete"])
                    self.assertEqual(report["failed"], problem is not None)
                    leg = report["legs"][0]
                    self.assertEqual(leg["failed"], problem is not None)
                    if problem in ("artifact hash", "identity", "version"):
                        self.assertEqual(calls, [])
                    elif problem is None:
                        self.assertEqual(disk["artifactSha256"], digest)
                        self.assertEqual(calls, ["import", "settle", "tests", "playmode-tests"])
                        self.assertEqual(len(leg["effectiveDomainReloadSettings"]), 4)
                        self.assertFalse(Path(leg["project"]).exists())
                    else:
                        self.assertTrue(Path(leg["project"]).is_dir())
                        self.assertIsNotNone(leg["failure"])
                    with self.assertRaisesRegex(ValueError, "must be fresh"):
                        runner.run_matrix(opts, matrix, runtime=runtime, expected_digest=expected)

    def test_cli_hashes_current_export_before_editor_phases(self) -> None:
        matrix = load_matrix(runner.MATRIX)
        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch) / "report"
            artifact = Path(scratch) / "artifact"
            data = payload(unity_asset("a" * 32, "Packages/example/package.json", b'{"name":"example","version":"1"}'))
            artifact.write_bytes(data)
            args = runner.Options(artifact, output=output, only="unity-6", unity="Editor")
            with patch.object(runner, "export_unitypackage") as exporter:
                exporter.return_value.buffer = b"different bytes"
                report = runner.run_matrix(args, matrix, runtime=runner.Runtime(probe=lambda _: "6000.5.2f1"))
            self.assertTrue(report["failed"])
            self.assertFalse(report["artifactHashMatches"])
            exporter.assert_called_once_with(runner.ROOT, use_cache=True)


if __name__ == "__main__":
    unittest.main()
