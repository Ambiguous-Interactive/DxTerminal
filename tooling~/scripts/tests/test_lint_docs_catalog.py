"""Contract tests for the docs catalog CLI and its fixture paths."""

from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))

from lint_docs_catalog import collect_api_uids, guide_problems


class DocsCatalogTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.catalog = json.loads((SCRIPTS / "t11/scenario-catalog.json").read_text(encoding="utf-8"))
        registry = json.loads((SCRIPTS / "t11/scenario-registry.json").read_text(encoding="utf-8"))
        self.canon = registry["canon"]
        self.store = self.root / "store"
        self.guides = self.root / "guides"
        self.samples = self.root / "samples"
        self.api = self.root / "api"
        self.guides.mkdir()
        self.samples.mkdir()
        (self.guides / "commands.md").touch()
        self.write_index("pinned", self.canon)
        self.write_index("variant", registry["variant"], pinned=False)

    def write_index(self, environment: str, names: list[str], pinned: bool = True) -> None:
        directory = self.store / environment
        directory.mkdir(parents=True, exist_ok=True)
        index = {"scenarios": dict.fromkeys(names, {}), "environment": {} if pinned else {"pinned": False}}
        (directory / "index.json").write_text(json.dumps(index), encoding="utf-8")

    def run_gate(self) -> subprocess.CompletedProcess[str]:
        env = {
            **os.environ,
            "DOCS_CATALOG": "catalog.json",
            "DOCS_BASELINES_DIR": "store",
            "DOCS_GUIDES_DIR": "guides",
            "DOCS_SAMPLES_DIR": "samples",
            "DOCS_API_DIR": "api",
        }
        (self.root / "catalog.json").write_text(json.dumps(self.catalog), encoding="utf-8")
        return subprocess.run(
            [sys.executable, str(SCRIPTS / "lint_docs_catalog.py")],
            cwd=self.root, env=env, text=True, capture_output=True, timeout=30,
        )

    def assert_rejected(self, *messages: str) -> None:
        result = self.run_gate()
        self.assertEqual(result.returncode, 1, result.stderr)
        for message in messages:
            self.assertIn(message, result.stderr)

    def test_public_api_urls_still_match_the_generated_type_inventory(self) -> None:
        text = (
            "[Shell](https://ambiguous-interactive.github.io/DxTerminal/api/Some.Api.Type.html)\n"
            "[Broken](https://ambiguous-interactive.github.io/DxTerminal/api/Missing.Type.html#member)\n"
            "[Parser](https://ambiguous-interactive.github.io/DxTerminal/api/Some.Parser-1.html#type)\n"
            "[Other](https://example.com/DxTerminal/api/Missing.Type.html)"
        )
        problems = guide_problems(text, "test.md", self.guides, self.samples, {"Some.Api.Type", "Some.Parser`1"})
        self.assertEqual(len(problems), 1)
        self.assertIn("test.md:2", problems[0])
        self.assertIn("Missing.Type", problems[0])

    def test_clean_catalog_store_and_guides_with_no_api(self) -> None:
        result = self.run_gate()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("skipping xref checks", result.stdout)
        self.assertIn(f"{len(self.catalog['scenarios'])} scenario(s) cataloged, store scanned, guides scanned", result.stdout)

    def test_schema_and_registry_drift(self) -> None:
        entries = self.catalog["scenarios"]
        first, second, third, fourth = self.canon[:4]
        del entries[first]
        entries[second].update(summary=" ", group="mystery", baselined=False)
        entries[third]["group"] = "negative"
        entries[fourth] = None
        entries["BlankRenderFailsBounds"]["baselined"] = True
        entries["NotARealScenario"] = {}
        self.catalog["version"] = True
        self.assert_rejected(
            "unsupported catalog version true", f"{first} has no catalog entry",
            f"{second} needs a non-empty summary", 'group "mystery"',
            f"{second} must not declare baselined: false", f'{third} is a canon scenario and cannot use group "negative"',
            f"{fourth} entry is not an object", "BlankRenderFailsBounds must declare baselined: false",
            "unknown scenario NotARealScenario",
        )

    def test_store_drift_and_unreadable_index(self) -> None:
        first, second = self.canon[:2]
        self.write_index("pinned", self.canon[2:])
        self.write_index("extra", [first, "Removed", "BlankRenderFailsBounds"], pinned=False)
        (self.store / "missing-index").mkdir()
        self.assert_rejected(
            f"{first} has no baseline in a pinned environment", f"{second} has no committed baseline",
            "baseline Removed (extra) is missing from the catalog",
            "baseline BlankRenderFailsBounds (extra) is cataloged as never-baselined",
            "missing-index/index.json is unreadable",
        )

    def test_empty_store_and_guides_fail(self) -> None:
        for index in self.store.glob("*/index.json"):
            index.unlink()
            index.parent.rmdir()
        (self.guides / "commands.md").unlink()
        self.assert_rejected("no baseline environments", "no guide markdown found")

    def test_guide_diagnostics_and_valid_links(self) -> None:
        (self.samples / "Widget.cs").touch()
        for name in ("with space.md", "literal%23.md", "100%.md", "caf\N{LATIN SMALL LETTER E WITH ACUTE}.md"):
            (self.guides / name).touch()
        text = """[Guide](commands.md#section) and [image](with%20space.md)
[Escaped](literal%23.md) [Malformed](100%.md) [UTF-8](caf%C3%A9.md)
[!code-csharp[Widget](samples/Widget.cs#L4-L10)]
[API](xref:Some.Api.Type) and <xref:Other.Api.Type>
[Missing](nowhere.md)
[!code-csharp[Ghost](samples/Ghost.cs)]
[Bad](xref:Never.Generated)
<https://example.com> [External](https://example.com) [anchor](#section)
```md
[not scanned](also-skipped.md)
```
[ref]: missing.md
"""
        problems = guide_problems(text, "a.md", self.guides, self.samples, {"Some.Api.Type", "Other.Api.Type"})
        self.assertEqual(len(problems), 4, problems)
        for problem, line in zip(problems, (6, 5, 7, 12), strict=True):
            self.assertIn(f"Documentation~/a.md:{line}:", problem)
        (self.guides / "a.md").write_text(text, encoding="utf-8")
        result = self.run_gate()
        self.assertIn("skipping xref checks", result.stdout)
        self.assertIn("broken link 'nowhere.md'", result.stderr)
        self.assertNotIn("Never.Generated", result.stderr)
        self.api.mkdir()
        (self.api / "types.yml").write_text("uid: Some.Api.Type\nitems:\n- uid: Other.Api.Type\n", encoding="utf-8")
        self.assertEqual(collect_api_uids(self.api), {"Some.Api.Type", "Other.Api.Type"})
        self.assert_rejected("xref target 'Never.Generated' is not in the generated API model")


if __name__ == "__main__":
    unittest.main()
