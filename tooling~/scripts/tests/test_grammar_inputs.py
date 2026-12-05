"""Drive the grammar gate against temporary Git repositories."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "grammar_inputs.py"


class GrammarInputsTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.repository = self.root / "source"
        self.repository.mkdir()
        self.git("init", "--initial-branch=main")
        self.before = self.commit("Start history")

    def git(self, *args: str, cwd: Path | None = None, check: bool = True) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [
                "git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + str(self.root / "no-hooks"),
                *args,
            ],
            cwd=cwd or self.repository,
            capture_output=True,
            text=True,
            check=check,
            timeout=30,
        )

    def commit(self, message: str, file: str | None = None) -> str:
        if file is not None:
            path = self.repository / file
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(message, encoding="utf-8")
            self.git("add", "--force", "--", file)
        self.git("commit", "--allow-empty", "-m", message)
        return self.git("rev-parse", "HEAD").stdout.strip()

    def shallow_checkout(self, depth: int) -> Path:
        checkout = self.root / "checkout"
        self.git("clone", "--depth", str(depth), self.repository.as_uri(), str(checkout), cwd=self.root)
        return checkout

    def gate(
        self,
        *,
        cwd: Path | None = None,
        event: str = "push",
        before: str = "",
        pr_base: str = "",
        ref: str = "",
    ) -> bool:
        output = self.root / "github-output"
        output.write_text("prior=preserved\n", encoding="utf-8")
        result = subprocess.run(
            [sys.executable, str(SCRIPT)],
            cwd=cwd or self.repository,
            env={
                **os.environ,
                "GITHUB_EVENT_NAME": event,
                "GITHUB_REF": ref,
                "GITHUB_OUTPUT": str(output),
                "PUSH_BEFORE": before,
                "PR_BASE_SHA": pr_base,
            },
            capture_output=True,
            text=True,
            timeout=45,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        prior, verdict = output.read_text(encoding="utf-8").splitlines()
        self.assertEqual(prior, "prior=preserved")
        self.assertIn(verdict, ("changed=true", "changed=false"))
        return verdict == "changed=true"

    def test_push_fetches_shallow_base_and_checks_every_commit(self) -> None:
        self.commit("Change registry", "tooling~/scripts/t11/scenario-registry.json")
        prior = self.commit("Update guide", "guide.md")
        self.commit("Update guide again", "guide.md")
        checkout = self.shallow_checkout(2)
        self.assertNotEqual(self.git("cat-file", "-e", self.before, cwd=checkout, check=False).returncode, 0)
        self.assertTrue(self.gate(cwd=checkout, before=self.before))
        self.assertEqual(self.git("cat-file", "-e", self.before, cwd=checkout).returncode, 0)
        self.assertFalse(self.gate(cwd=checkout, before=prior))

    def test_push_runs_when_the_base_cannot_be_fetched(self) -> None:
        self.commit("Change linked capture", "tooling~/scripts/mcp/DxTerminalStateCapture.cs.txt")
        self.commit("Update guide", "guide.md")
        checkout = self.shallow_checkout(2)
        self.git("remote", "remove", "origin", cwd=checkout)
        self.assertTrue(self.gate(cwd=checkout, before=self.before))

    def test_new_branch_runs_without_a_before_commit(self) -> None:
        self.assertTrue(self.gate(before="0" * 40))

    def test_failed_diff_runs_grammar_checks(self) -> None:
        self.git("symbolic-ref", "HEAD", "refs/heads/unborn")
        self.assertTrue(self.gate(before=self.before))

    def test_pull_request_uses_merge_parent_when_payload_base_is_missing(self) -> None:
        self.git("branch", "topic")
        self.commit("Advance base", "base.md")
        base_tip = self.commit("Advance base again", "base.md")
        self.git("switch", "topic")
        self.commit("Change gate", "tooling~/scripts/grammar_inputs.py")
        self.commit("Update guide", "guide.md")
        self.git("switch", "main")
        self.git("merge", "--no-ff", "topic", "-m", "Merge pull request")
        checkout = self.shallow_checkout(2)
        self.assertNotEqual(self.git("cat-file", "-e", self.before, cwd=checkout, check=False).returncode, 0)
        self.assertEqual(self.git("rev-parse", "HEAD^1", cwd=checkout).stdout.strip(), base_tip)
        self.assertTrue(self.gate(cwd=checkout, event="pull_request", ref="refs/pull/1/merge", pr_base=self.before))

    def test_pull_request_skips_when_the_merge_parent_has_the_same_inputs(self) -> None:
        self.git("branch", "topic")
        self.commit("Change base input", "global.json")
        self.git("switch", "topic")
        self.commit("Update guide", "guide.md")
        self.git("switch", "main")
        self.git("merge", "--no-ff", "topic", "-m", "Merge pull request")
        checkout = self.shallow_checkout(2)
        self.assertFalse(self.gate(cwd=checkout, event="pull_request", ref="refs/pull/1/merge", pr_base="f" * 40))

    def test_missing_pr_merge_parent_runs(self) -> None:
        self.commit("Update guide", "guide.md")
        self.assertTrue(self.gate(event="pull_request", ref="refs/pull/1/merge", pr_base="f" * 40))

    def test_push_checks_root_npm_configuration(self) -> None:
        self.commit("Change npm config", ".npmrc")
        self.assertTrue(self.gate(before=self.before))

    def test_push_checks_npm_cache_lookup(self) -> None:
        self.commit("Change cache lookup", "tooling~/scripts/npm_cache_directory.py")
        self.assertTrue(self.gate(before=self.before))

    def test_push_checks_npm_lockfile_changes(self) -> None:
        for file in ("npm-shrinkwrap.json", "package-lock.json", "yarn.lock"):
            with self.subTest(file=file):
                before = self.git("rev-parse", "HEAD").stdout.strip()
                self.commit("Change locked dependency", f"tooling~/{file}")
                self.assertTrue(self.gate(before=before))


if __name__ == "__main__":
    unittest.main()
