"""Exercise the import drill using exporter-shaped archives and a stub Editor."""

from __future__ import annotations

import contextlib
import gzip
import io
import json
import subprocess
import sys
import tarfile
import tempfile
import unittest
from collections.abc import Mapping, Sequence
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from release.import_drill import (
    MONO_IMPORTER_DEFAULTS, SETTLE_PHASE_ENV, Options, UnityRun, metadata_matches, parse_args,
    probe_editor_version, run_import_drill, run_unity_process, scan_log_for_errors,
    validate_imported_project,
)
from release.unitypackage_artifact import archive_members, list_artifact, meta_labels

ROOT = "Packages/test.package"
RUNTIME = f"{ROOT}/Runtime/Foo.cs"
ASMDEF = f"{ROOT}/Runtime/Foo.asmdef"
ANALYZER = f"{ROOT}/Runtime/Analyzers/Generator.dll"


def tar_member(name: str, body: bytes = b"", kind: bytes = tarfile.REGTYPE) -> bytes:
    entry = tarfile.TarInfo(name)
    entry.size = len(body)
    entry.type = kind
    return entry.tobuf(tarfile.USTAR_FORMAT) + body + bytes(-len(body) % 512)


def payload(*parts: bytes, tail: bytes = b"") -> bytes:
    return gzip.compress(b"".join(parts) + bytes(1024) + tail)


def unity_asset(
    guid: str, pathname: str | None, asset: bytes | None, *, meta: str | None = None,
) -> bytes:
    parts = [tar_member(f"{guid}/", kind=tarfile.DIRTYPE)]
    if meta != "":
        meta = meta or f"fileFormatVersion: 2\nguid: {guid}\n"
        parts.append(tar_member(f"{guid}/asset.meta", meta.encode()))
    if pathname is not None:
        parts.append(tar_member(f"{guid}/pathname", pathname.encode()))
    if asset is not None:
        parts.append(tar_member(f"{guid}/asset", asset))
    return b"".join(parts)


def sample(*extra: bytes, references: object = ("Unity.InputSystem",)) -> bytes:
    analyzer_guid = "c" * 32
    return payload(
        unity_asset("a" * 32, RUNTIME, b"// runtime"),
        unity_asset("b" * 32, ASMDEF, json.dumps({"name": "Foo", "references": references}).encode()),
        unity_asset(analyzer_guid, ANALYZER, b"MZ", meta=f"guid: {analyzer_guid}\nlabels:\n- RoslynAnalyzer\n"),
        unity_asset("d" * 32, f"{ROOT}/Runtime", None),
        unity_asset("e" * 32, f"{ROOT}/package.json", b'{"name":"test.package","version":"1.0.2"}'),
        *extra,
    )


def materialize(project: Path, archive: bytes) -> None:
    for item in list_artifact(archive).assets:
        path = project / item.pathname
        if item.content is None:
            path.mkdir(parents=True, exist_ok=True)
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(item.content)
        Path(f"{path}.meta").write_bytes(item.meta.encode())
    assemblies = project / "Library/ScriptAssemblies"
    assemblies.mkdir(parents=True)
    (assemblies / "Foo.dll").write_bytes(b"MZ")


class ArtifactTests(unittest.TestCase):
    def test_archive_accepts_guid_structure_and_derives_dependencies(self) -> None:
        extra = unity_asset(
            "f" * 32, f"{ROOT}/Tests/Test.asmdef",
            b'{"name":"Test","references":["Foo"],"defineConstraints":["UNITY_INCLUDE_TESTS"]}',
        )
        artifact = list_artifact(sample(extra))
        self.assertEqual(artifact.root, ROOT)
        self.assertEqual(tuple(asset.pathname for asset in artifact.assets), tuple(sorted((
            RUNTIME, ASMDEF, ANALYZER, f"{ROOT}/Runtime", f"{ROOT}/package.json", f"{ROOT}/Tests/Test.asmdef",
        ))))
        self.assertEqual([asset.pathname for asset in artifact.assets if asset.is_folder], [f"{ROOT}/Runtime"])
        self.assertEqual(artifact.dependencies, {"com.unity.inputsystem": "1.15.0", "com.unity.test-framework": "1.4.6"})
        assert artifact.identity is not None
        self.assertEqual((artifact.identity.name, artifact.identity.version), ("test.package", "1.0.2"))

    def test_strict_tar_member_validation(self) -> None:
        name = f"{'a' * 32}/asset"
        good = tar_member(name, b"body")
        invalid_size = good[:124] + b"9999999999X\0" + good[136:]
        checksum = bytearray(good)
        checksum[148:156] = b"000001\0 "
        for archive, error in (
            (payload(tar_member(name, kind=tarfile.XHDTYPE)), "unsupported tar entry type"),
            (payload(tar_member(name, kind=tarfile.GNUTYPE_LONGNAME)), "unsupported tar entry type"),
            (payload(tar_member(name, kind=tarfile.SYMTYPE)), "unsupported tar entry type"),
            (payload(invalid_size), "malformed tar size field"),
            (payload(bytes(checksum)), "invalid tar checksum"),
            (payload(good, good), "duplicate tar entry"),
            (payload(good, tail=b"junk"), "trailing garbage"),
            (gzip.compress(good[:514]), "truncated tar entry"),
        ):
            with self.subTest(error=error), self.assertRaisesRegex(ValueError, error):
                archive_members(archive)

    def test_archive_invariants_fail_closed(self) -> None:
        guid = "f" * 32
        for archive, error in (
            (payload(), "no GUID directories"),
            (sample(unity_asset(guid, None, b"x")), "no pathname"),
            (sample(unity_asset(guid, f"{ROOT}/more", b"x", meta="")), r"no asset\.meta"),
            (sample(unity_asset(guid, f"{ROOT}/more", b"x", meta=f"guid: {'1' * 32}\n")), "disagrees"),
            (sample(unity_asset(guid, f"{ROOT}/../../secret", b"x")), "unsafe pathname"),
            (sample(unity_asset(guid, f"{ROOT}/stream:content", b"x")), "unsafe pathname"),
            (sample(unity_asset(guid, "Assets/Other/foo", b"x")), "do not share one import root"),
            (sample(unity_asset(guid, RUNTIME, b"x")), "claimed by both"),
            (sample(tar_member(f"{guid}/junk")), "unexpected member junk"),
            (sample(references="Automatic"), "malformed references"),
            (sample(references=["Unknown.Asm"]), "references unknown assembly Unknown.Asm"),
            (sample(unity_asset(guid, f"{ROOT}/broken.asmdef", b"invalid")), "unreadable asmdef"),
        ):
            with self.subTest(error=error), self.assertRaisesRegex(ValueError, error):
                list_artifact(archive)

    def test_meta_labels_and_only_measured_importer_expansion(self) -> None:
        self.assertEqual(meta_labels("labels: RoslynAnalyzer\n"), {"RoslynAnalyzer"})
        self.assertEqual(meta_labels("labels:\n  - Other\n  - RoslynAnalyzer\n"), {"Other", "RoslynAnalyzer"})
        minimal = f"fileFormatVersion: 2\r\nguid: {'a' * 32}\r\n"
        expanded = minimal.rstrip("\r\n") + MONO_IMPORTER_DEFAULTS
        self.assertTrue(metadata_matches("Foo.cs.meta", minimal, expanded))
        self.assertFalse(metadata_matches("Foo.dll.meta", minimal, expanded))
        self.assertFalse(metadata_matches("Foo.cs.meta", minimal, expanded.replace("executionOrder: 0", "executionOrder: 1")))


class DrillTests(unittest.TestCase):
    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.artifact = self.root / "release.unitypackage"
        self.buffer = sample()
        self.artifact.write_bytes(self.buffer)
        self.project = self.root / "project"
        self.options = Options(self.artifact, "editor", self.project, report_dir=self.root / "report")

    def test_disk_validates_assembly_meta_guid_and_analyzer_labels(self) -> None:
        artifact = list_artifact(self.buffer)
        materialize(self.project, self.buffer)
        bad_asmdef = self.project / ASMDEF
        bad_meta = Path(f"{self.project / ANALYZER}.meta")
        self.assertEqual(validate_imported_project(self.project, artifact)[0], [])
        bad_asmdef.write_text('{"name":"Assembly-CSharp"}')
        bad_meta.write_text(f"guid: {'f' * 32}\n")
        failures, _ = validate_imported_project(self.project, artifact)
        self.assertTrue(any("safe assembly name" in problem for problem in failures), failures)
        self.assertTrue(any("meta content matches" in problem for problem in failures), failures)
        self.assertTrue(any("meta guid matches" in problem for problem in failures), failures)
        self.assertTrue(any("analyzer label survives" in problem for problem in failures), failures)

    def test_direct_script_entry_resolves_the_release_package(self) -> None:
        result = subprocess.run(
            [sys.executable, str(SCRIPTS / "release/import_drill.py"), "--help"],
            capture_output=True, text=True, check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("--artifact", result.stdout)

    def test_cli_parses_paths_and_rejects_invalid_timeout(self) -> None:
        args = parse_args(["--artifact", "a", "--unity", "editor", "--project", "p", "--keep", "--timeout-minutes", "2.5"])
        self.assertTrue(args.artifact.is_absolute())
        self.assertTrue(args.keep)
        self.assertEqual(args.timeout_minutes, 2.5)
        for invalid in ("0", "-1", "NaN", "Infinity", "bad"):
            with self.subTest(invalid=invalid), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                parse_args(["--artifact", "a", "--unity", "editor", "--timeout-minutes", invalid])

    def test_probes_and_waits_for_real_non_unity_subprocesses(self) -> None:
        version = probe_editor_version(sys.executable, ("-c", "print('banner'); print('6000.4.6f1')"))
        self.assertEqual(version, "6000.4.6f1")
        with self.assertRaisesRegex(ValueError, "no plausible version"):
            probe_editor_version(sys.executable, ("-c", "print('banner')"))
        result = run_unity_process(sys.executable, ("-c", "import sys; sys.exit(4)"), 10)
        self.assertEqual(result.code, 4)
        timeout = run_unity_process(sys.executable, ("-c", "import time; time.sleep(30)"), 0.1)
        self.assertTrue(timeout.timed_out)
        missed = run_unity_process(str(self.root / "no-editor"), (), 10)
        self.assertIsNotNone(missed.spawn_error)

    def test_two_phase_cli_preserves_evidence_and_cleans_success(self) -> None:
        for failure in (None, "timeout", "exit", "log", "missing log", "missing assembly"):
            with self.subTest(failure=failure):
                project = self.project / str(failure)
                report_dir = self.root / "report" / str(failure)
                calls: list[tuple[Sequence[str], float, Mapping[str, str] | None]] = []

                def run(_: str, args: Sequence[str], timeout: float, env: Mapping[str, str] | None) -> UnityRun:
                    calls.append((args, timeout, env))
                    log = Path(args[args.index("-logFile") + 1])
                    if "-importPackage" in args:
                        if failure != "missing log":
                            log.write_text("imported\n", encoding="utf-8")
                        if failure == "timeout":
                            return UnityRun(timed_out=True, signal="SIGTERM")
                        if failure == "exit":
                            return UnityRun(code=3)
                        materialize(project, self.buffer)
                    else:
                        log.write_text("warning CS8785 generator failed\n" if failure == "log" else "success\n")
                        if failure == "missing assembly":
                            (project / "Library/ScriptAssemblies/Foo.dll").unlink()
                    return UnityRun(code=0)

                options = Options(self.artifact, "editor", project, timeout_minutes=0.5, report_dir=report_dir)
                with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    manifest = run_import_drill(options, run_unity=run, probe_version=lambda _: "6000.5.2f1")
                self.assertEqual(json.loads((report_dir / "manifest.json").read_bytes()), manifest)
                self.assertEqual(calls[0][1:], (30, None))
                self.assertIn("-quit", calls[0][0])
                self.assertEqual(manifest["failed"], failure is not None)
                self.assertEqual(project.exists(), failure is not None)
                if failure in ("timeout", "exit"):
                    self.assertEqual(len(calls), 1)
                    self.assertIsNone(manifest["unitySettle"])
                else:
                    self.assertEqual(len(calls), 2)
                    self.assertEqual(calls[1][1:], (60, SETTLE_PHASE_ENV))
                    self.assertNotIn("-quit", calls[1][0])
                if failure == "log":
                    self.assertIn("warning CS8785 generator failed", manifest["logErrors"])

    def test_refuses_dirty_project_and_invalid_artifact_before_launch(self) -> None:
        def unused(_: str) -> str:
            self.fail("Editor version probe must not run")

        self.project.mkdir()
        (self.project / "keep").write_text("preserve")
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(ValueError, "empty or missing"):
            run_import_drill(self.options, probe_version=unused)
        self.artifact.write_bytes(b"invalid archive")
        with self.assertRaises(gzip.BadGzipFile):
            run_import_drill(self.options, probe_version=unused)
        self.assertEqual((self.project / "keep").read_text(), "preserve")

    def test_log_scans_are_bounded(self) -> None:
        log = self.root / "unity.log"
        self.assertEqual(scan_log_for_errors(log), ["(unity produced no log file)"])
        log.write_text("warning CS1234 unrelated\n" + "error CS0999 detected\n" * 20)
        self.assertEqual(scan_log_for_errors(log), ["error CS0999 detected"] * 10)


if __name__ == "__main__":
    unittest.main()
