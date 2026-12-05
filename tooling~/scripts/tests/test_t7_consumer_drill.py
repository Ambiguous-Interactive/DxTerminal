"""Exercise the consumer drill and its phase evidence with a stub editor."""

from __future__ import annotations

import contextlib
import hashlib
import io
import json
import sys
import tempfile
import time
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from release.import_drill import UnityRun
from t7.consumer import runner


class ConsumerDrill(unittest.TestCase):
    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.unity = self.root / "Unity Stub"
        self.unity.write_bytes(b"stub")
        self.artifact = self.root / "artifact.unitypackage"
        self.artifact.write_bytes(b"release data")
        self.output = self.root / "evidence"
        self.project = self.output / "project"
        self.target = self.project / runner.EDIT_TARGET
        self.options = runner.Options(str(self.unity), self.artifact, self.output, pairs=2)
        self.phases: list[str] = []

    def execute(self, case: str = "pass", *, keep: bool = False) -> runner.Manifest:
        options = runner.Options(str(self.unity), self.artifact, self.output, pairs=2, keep=keep)

        def phase(_: str, entry: runner.Phase, deadline: float) -> UnityRun:
            self.assertGreater(deadline, time.monotonic())
            self.phases.append(entry.name)
            known_log = entry.log
            if case == "timeout" and entry.kind == "import":
                return UnityRun(timed_out=True)
            if case == "spawn" and entry.kind == "import":
                return UnityRun(spawn_error="could not start editor")
            if case == "exit" and entry.kind == "import":
                return UnityRun(code=3)
            if case == "old log" and entry.kind == "import":
                self.assertFalse(known_log.exists())
                return UnityRun(code=0)
            if case == "invalid log" and entry.kind == "import" or case == "later log" and entry.kind == "settle":
                known_log.write_text("error CS1234 compile rejected\n")
                return UnityRun(code=0)
            if entry.kind == "import" and case != "no package":
                self.target.parent.mkdir(parents=True, exist_ok=True)
                self.target.write_text("// original\n")
            if entry.kind == "control" and case == "vanishing file":
                self.target.unlink()
            if entry.kind == "edit":
                self.assertIn(f"// t7 consumer drill sample {entry.pair}", self.target.read_text())
            log = "Unity phase succeeded\n"
            if entry.kind in ("control", "edit") and case != "no attribution":
                compile_ms = 500 if entry.kind == "control" else 675
                log += f"Scripting: domain reloads=1, domain reload time=540.2 ms, compile time={compile_ms}.0 ms\n"
                if entry.kind == "edit":
                    log += "Requested script compilation because: package edited\n"
            known_log.write_text(log)
            return UnityRun(code=0)

        return runner.run_drill(options, run_phase=phase, probe_version=lambda _: "6000.5.2f1")

    def test_cli_accepts_required_paths_defaults_and_equals_forms(self) -> None:
        parsed = runner.parse_args(["--unity=editor", "--artifact", "package", "--keep", "--out=evidence"])
        self.assertEqual((parsed.unity, parsed.artifact, parsed.out, parsed.pairs, parsed.timeout_minutes, parsed.keep),
                         ("editor", Path("package"), Path("evidence"), 4, 30, True))
        for args in (
            [],
            ["--unity", "u", "--artifact", "a"],
            ["--unity", "u", "--artifact", "a", "--out", "o", "--pairs", "0"],
            ["--unity", "u", "--artifact", "a", "--out", "o", "--timeout-minutes", "1.5"],
            ["--unity", "u", "--artifact", "a", "--out", "o", "--test-flag"],
        ):
            with self.subTest(args=args), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                runner.parse_args(args)

    def test_plan_retains_the_unity_cli_contract(self) -> None:
        phases = runner.plan_phases(self.options)
        self.assertEqual([phase.name for phase in phases], ["import", "settle", "control-1", "edit-1", "control-2", "edit-2"])
        self.assertEqual([phase.pair for phase in phases], [None, None, 1, 1, 2, 2])
        self.assertEqual(len({phase.log for phase in phases}), len(phases))
        for phase in phases:
            self.assertEqual("-quit" in phase.args, phase.kind != "settle")
            self.assertEqual("-importPackage" in phase.args, phase.kind == "import")
        self.assertEqual(phases[1].env, {"DX_T7_CONSUMER_SETTLE": "1"})

    def test_scaffold_uses_pinned_dependencies_and_guarded_driver(self) -> None:
        versions = (
            ("2021.3.45f1", "1.15.0", "1.4.6"), ("2022.3.45f1", "1.19.0", "1.4.6"),
            ("6000.4.6f1", "1.20.1", "1.4.6"), ("6000.5.2f1", "1.20.1", "1.7.0"),
        )
        for editor, system, framework in versions:
            with self.subTest(editor=editor):
                project = self.root / editor
                runner.scaffold_project(project, editor)
                self.assertEqual((project / "ProjectSettings/ProjectVersion.txt").read_bytes(), f"m_EditorVersion: {editor}\n".encode())
                dependencies = json.loads((project / "Packages/manifest.json").read_bytes())["dependencies"]
                self.assertEqual(dependencies, {"com.unity.inputsystem": system, "com.unity.test-framework": framework})
                driver = (project / "Assets/Editor/DxT7ConsumerSettle.cs").read_text()
                for anchor in ("[InitializeOnLoad]", "DX_T7_CONSUMER_SETTLE", "EditorApplication.Exit(0)", "EditorApplication.Exit(3)"):
                    self.assertIn(anchor, driver)
                with self.assertRaisesRegex(ValueError, "empty or missing"):
                    runner.scaffold_project(project, editor)
        with self.assertRaisesRegex(ValueError, "implausible editor version"):
            runner.scaffold_project(self.root / "invalid", "6000.5.2f1\nnoise")

    def test_complete_run_records_pair_attribution_and_removes_project(self) -> None:
        manifest = self.execute()
        self.assertEqual(json.loads((self.output / "manifest.json").read_bytes()), manifest)
        self.assertFalse(manifest["failed"])
        self.assertFalse(self.project.exists())
        self.assertEqual(manifest["artifact"]["sha256"], hashlib.sha256(self.artifact.read_bytes()).hexdigest())
        self.assertEqual(manifest["pairs"]["pairs"], 2)
        self.assertEqual(manifest["pairs"]["recompilePairs"], 2)
        self.assertEqual(manifest["pairs"]["compileTimeDeltaMedianMs"], 175)
        self.assertIn("drill complete", (self.output / "progress.txt").read_text())

    def test_keeps_success_when_requested_and_allows_missing_compile_summary(self) -> None:
        manifest = self.execute("no attribution", keep=True)
        self.assertFalse(manifest["failed"])
        self.assertTrue(self.project.exists())
        self.assertIsNone(manifest["pairs"]["compileTimeDeltaMedianMs"])
        self.assertEqual(manifest["pairs"]["recompilePairs"], 0)

    def test_failures_preserve_project_and_do_not_enter_following_phase(self) -> None:
        expectations = (
            ("timeout", 1, "deadline"), ("spawn", 1, "could not launch"), ("exit", 1, "exited 3"),
            ("invalid log", 1, "log validation"), ("later log", 2, "settle log validation"),
            ("no package", 2, "import did not land"), ("vanishing file", 3, "could not edit"),
        )
        for case, count, problem in expectations:
            with self.subTest(case=case):
                self.output = self.root / case
                self.project = self.output / "project"
                self.target = self.project / runner.EDIT_TARGET
                self.phases.clear()
                manifest = self.execute(case)
                self.assertTrue(manifest["failed"])
                self.assertEqual(len(manifest["phases"]), count)
                self.assertTrue(self.project.is_dir())
                self.assertIn(problem, manifest["failure"] or "")

    def test_restart_removes_stale_logs_and_refusal_preserves_existing_evidence(self) -> None:
        self.output.mkdir()
        logs = self.output / "logs"
        logs.mkdir()
        (logs / "import.log").write_text("previous success")
        manifest_path = self.output / "manifest.json"
        manifest_path.write_text("stale")
        result = self.execute("old log")
        self.assertTrue(result["failed"])
        self.assertIn("no log file", result["failure"] or "")
        persisted = manifest_path.read_bytes()
        (logs / "untouched").write_text("leave it")
        with self.assertRaisesRegex(ValueError, "empty or missing"):
            self.execute()
        self.assertEqual(manifest_path.read_bytes(), persisted)
        self.assertTrue((logs / "untouched").is_file())

    def test_real_subprocess_watchdog_and_absent_binary(self) -> None:
        base = runner.Phase("probe", "import", None, self.root / "probe.log", ["-c", "print('ok')"])
        self.assertEqual(runner.default_run_phase(sys.executable, base, time.monotonic() + 10).code, 0)
        self.assertIsNotNone(runner.default_run_phase(str(self.root / "missing"), base, time.monotonic() + 10).spawn_error)
        sleepy = runner.Phase("probe", "import", None, base.log, ["-c", "import time; time.sleep(15)"])
        self.assertTrue(runner.default_run_phase(sys.executable, sleepy, time.monotonic() + 0.1).timed_out)


if __name__ == "__main__":
    unittest.main()
