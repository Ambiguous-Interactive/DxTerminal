"""Exercise analyzer placement checks against isolated package trees."""
from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "check_analyzer_placement.py"
GENERATOR = "WallstopStudios.DxCommandTerminal.SourceGenerators.dll"
INTERNAL = "WallstopStudios.DxCommandTerminal.Analyzers.dll"
META = "guid: 0123456789abcdef0123456789abcdef\nlabels:\n- RoslynAnalyzer\nPluginImporter:\n"


class AnalyzerPlacementTests(unittest.TestCase):
    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.analyzers = self.root / "Runtime" / "Analyzers"
        self.analyzers.mkdir(parents=True)
        self.asmdef = self.analyzers.parent / "WallstopStudios.DxCommandTerminal.asmdef"
        self.asmdef.write_text("{}", encoding="utf-8")
        self.write_manifest(["Runtime", f"!Runtime/Analyzers/{INTERNAL}", f"!Runtime/Analyzers/{INTERNAL}.meta"])
        for name in (GENERATOR, INTERNAL):
            (self.analyzers / name).write_bytes(b"test payload")
            (self.analyzers / (name + ".meta")).write_text(META, encoding="utf-8")

    def write_manifest(self, files: list[str]) -> None:
        manifest = {"name": "analyzer-placement-fixture", "version": "1.0.0", "files": files}
        (self.root / "package.json").write_text(json.dumps(manifest), encoding="utf-8")

    def check(self) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(SCRIPT), "--repo-root", str(self.root)],
            capture_output=True, text=True, check=False,
        )

    def assert_rejects(self, *messages: str) -> None:
        result = self.check()
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        for message in messages:
            self.assertIn(f"[analyzer-placement] ERROR: {message}", result.stderr.splitlines())

    def test_correct_payloads_and_ignored_copies_pass(self) -> None:
        for directory in (".scratch", "Build~", "node_modules", "Library", "Temp", "obj", "bin"):
            folder = self.root / "NewRoot" / directory
            folder.mkdir(parents=True)
            (folder / INTERNAL).touch()
        result = self.check()
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_root_and_new_directory_copies_fail(self) -> None:
        (self.root / INTERNAL).touch()
        directory = self.root / "NewRoot" / "Nested"
        directory.mkdir(parents=True)
        (directory / GENERATOR).touch()
        self.assert_rejects(f"{INTERNAL}: stray analyzer copy", f"NewRoot/Nested/{GENERATOR}: stray analyzer copy")

    def test_copy_below_analyzer_directory_fails(self) -> None:
        folder = self.analyzers / "Duplicate"
        folder.mkdir()
        (folder / GENERATOR).touch()
        self.assert_rejects(f"Runtime/Analyzers/Duplicate/{GENERATOR}: stray analyzer copy")

    def test_missing_generator_fails(self) -> None:
        (self.analyzers / GENERATOR).unlink()
        self.assert_rejects(f"Runtime/Analyzers: missing source generator {GENERATOR}")

    def test_payload_and_meta_require_valid_content(self) -> None:
        (self.analyzers / GENERATOR).write_bytes(b"")
        (self.analyzers / (GENERATOR + ".meta")).unlink()
        meta = self.analyzers / (INTERNAL + ".meta")
        for missing in ("PluginImporter:", "- RoslynAnalyzer", "0123456789abcdef0123456789abcdef"):
            with self.subTest(missing=missing):
                meta.write_text(META.replace(missing, ""), encoding="utf-8")
                self.assert_rejects(
                    f"Runtime/Analyzers/{GENERATOR}: expected a nonempty analyzer DLL",
                    f"Runtime/Analyzers/{GENERATOR}.meta: missing analyzer metadata",
                    f"Runtime/Analyzers/{INTERNAL}.meta: expected PluginImporter, RoslynAnalyzer label and GUID",
                )

    def test_nested_asmdef_shadows_runtime_scope(self) -> None:
        (self.analyzers / "Other.ASMDEF").write_text("{}", encoding="utf-8")
        self.assert_rejects(
            "Runtime/Analyzers: expected governing asmdef "
            "Runtime/WallstopStudios.DxCommandTerminal.asmdef, found Runtime/Analyzers/Other.ASMDEF"
        )

    def test_editor_only_runtime_asmdef_fails(self) -> None:
        self.asmdef.write_text('{"includePlatforms":["Editor"]}', encoding="utf-8")
        self.assert_rejects(
            "Runtime/WallstopStudios.DxCommandTerminal.asmdef: analyzer payloads must reach runtime assemblies"
        )

    def test_distribution_rules_cover_dll_and_meta(self) -> None:
        self.write_manifest([f"!Runtime/Analyzers/{GENERATOR}", f"!Runtime/Analyzers/{GENERATOR}.meta"])
        self.assert_rejects(
            f"package.json: exclude the internal analyzer entry Runtime/Analyzers/{INTERNAL}",
            f"package.json: exclude the internal analyzer entry Runtime/Analyzers/{INTERNAL}.meta",
            f"package.json: include the source generator entry Runtime/Analyzers/{GENERATOR}",
            f"package.json: include the source generator entry Runtime/Analyzers/{GENERATOR}.meta",
        )

    def test_manifest_must_ship_generator_dll_and_meta(self) -> None:
        self.write_manifest(["Editor", f"!Runtime/Analyzers/{INTERNAL}", f"!Runtime/Analyzers/{INTERNAL}.meta"])
        self.assert_rejects(
            f"npm archive: missing Runtime/Analyzers/{GENERATOR}",
            f"npm archive: missing Runtime/Analyzers/{GENERATOR}.meta",
        )

    def test_package_must_ship_generator_meta_with_dll(self) -> None:
        (self.analyzers / ".npmignore").write_text(GENERATOR + ".meta\n", encoding="utf-8")
        self.assert_rejects(f"npm archive: missing Runtime/Analyzers/{GENERATOR}.meta")

    def test_archive_check_ignores_package_scripts(self) -> None:
        manifest = self.root / "package.json"
        document = json.loads(manifest.read_text(encoding="utf-8"))
        document["scripts"] = {"prepack": 'node -e "process.exit(8)"'}
        manifest.write_text(json.dumps(document), encoding="utf-8")
        result = self.check()
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_package_main_cannot_force_an_internal_entry_into_archive(self) -> None:
        manifest = self.root / "package.json"
        document = json.loads(manifest.read_text(encoding="utf-8"))
        for suffix in ("", ".meta"):
            entry = f"Runtime/Analyzers/{INTERNAL}{suffix}"
            with self.subTest(entry=entry):
                document["main"] = entry
                manifest.write_text(json.dumps(document), encoding="utf-8")
                self.assert_rejects(f"npm archive: contains internal analyzer entry {entry}")
