"""Check release, Pages, and generator workflow contracts through their real entry points."""

from __future__ import annotations

import os
import re
import selectors
import shutil
import subprocess
import sys
import tempfile
import unittest
from collections.abc import Mapping
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parents[1]
TOOLING = SCRIPTS.parent
WORKFLOWS = ROOT / ".github" / "workflows"
RUNNER_BASH = unittest.skipIf(os.name == "nt", "these workflow commands run on Bash")
GENERATOR_PROJECT = "WallstopStudios.DxCommandTerminal.SourceGenerators.Tests"


def workflow(name: str) -> str:
    return (WORKFLOWS / name).read_text(encoding="utf-8")


def job(text: str, name: str) -> str:
    match = re.search(rf"(?m)^  {re.escape(name)}:\n", text.replace("\r\n", "\n"))
    if match is None:
        raise AssertionError(f"missing job {name}")
    normalized = text.replace("\r\n", "\n")
    start = match.start()
    tail = normalized[match.end():]
    end = re.search(r"(?m)^  [a-z][a-z-]*:\n", tail)
    return normalized[start:match.end() + end.start()] if end is not None else normalized[start:]


def step(text: str, name: str) -> str:
    sections = re.split(r"(?m)^      - name: ", text)
    return next(item for item in sections if item.startswith(name + "\n"))


def command(text: str, step_name: str) -> str:
    section = step(text, step_name)
    matched = re.search(r"(?m)^        run: (.+)$", section)
    if matched is None:
        raise AssertionError(f"missing run command: {step_name}")
    prefix = matched[1]
    if prefix not in ("|", ">-"):
        return prefix
    pieces: list[str] = []
    for line in section[matched.end():].splitlines()[1:]:
        if line and not line.startswith("          "):
            break
        pieces.append(line[10:])
    return ("\n" if prefix == "|" else " ").join(pieces).strip()


def condition(text: str, indent: int = 4) -> str:
    match = re.search(rf"(?m)^ {{{indent}}}if: (.+)$", text)
    if match is None:
        raise AssertionError(f"missing guard in {text.splitlines()[0]}")
    return match[1]


def comparisons_enabled(guard: str, context: Mapping[str, object]) -> bool:
    expression = guard.removeprefix("${{ ").removesuffix(" }}")
    if expression.startswith("!"):
        return not bool(context[expression[1:]])
    result = True
    for clause in re.split(r"\s+&&\s+", expression):
        match = re.fullmatch(r"([a-z][a-z_.]+) (==|!=) '([^']*)'", clause)
        if match is None:
            raise AssertionError(f"unexpected guard comparison: {clause}")
        value = context.get(match[1])
        equal = ("" if value is None else value) == match[3]
        result = result and (equal if match[2] == "==" else not equal)
    return result


def bash_command(script: str, cwd: Path, env: Mapping[str, str]) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        ["bash", "--noprofile", "--norc", "-e", "-o", "pipefail", "-c", script],
        cwd=cwd, env={**os.environ, **env}, text=True, capture_output=True, timeout=20, check=False,
    )


def workflow_inputs(text: str, event: str) -> list[str]:
    if event == "push":
        block = re.search(r"(?ms)^  push:\n(.*?)^  pull_request:", text)
        pattern = r'(?m)^      - "([^"\n]+)"$'
    else:
        block = re.search(r"(?m)^      paths: \|\n((?:^        [^\n]+\n)+)", text)
        pattern = r"(?m)^        (.+)$"
    return re.findall(pattern, block[1]) if block else []


class ReleaseWorkflow(unittest.TestCase):
    release = workflow("release.yml")
    tagging = workflow("release-tag.yml")

    def test_crlf_parsing_and_immutable_checkout(self) -> None:
        crlf = self.release.replace("\n", "\r\n")
        for name in ("verify", "attest", "publish-npm", "github-release"):
            with self.subTest(name=name):
                self.assertEqual(job(self.release, name), job(crlf, name))
                self.assertNotIn("\r", job(crlf, name))
        verify = job(crlf, "verify")
        self.assertEqual(
            condition(verify),
            "github.repository == 'Ambiguous-Interactive/DxTerminal' && github.ref == 'refs/heads/master'",
        )
        self.assertIn("ref: ${{ steps.source.outputs.ref }}", verify)
        self.assertIn("EXPECTED_SHA: ${{ inputs.expected_sha }}", verify)
        script = command(verify, "Verify handoff commit")
        self.assertEqual(script, command(job(self.release, "verify"), "Verify handoff commit"))
        self.assertIn('test -z "$EXPECTED_SHA" || test "$sha" = "$EXPECTED_SHA"', script)
        self.assertIn('echo "sha=$sha" >> "$GITHUB_OUTPUT"', script)
        for name in ("validate", "unitypackage", "publish-npm", "github-release"):
            self.assertIn("ref: ${{ needs.verify.outputs.sha }}", job(self.release, name))

    def test_rehearsal_keeps_writer_jobs_disabled(self) -> None:
        triggers = self.release.split("\nconcurrency:")[0]
        self.assertNotRegex(triggers, r"(?m)^  (push|workflow_call):")
        self.assertRegex(triggers.split("  workflow_dispatch:")[1], r"(?s)dry_run:.*?default: true")
        for name in ("attest", "publish-npm", "github-release"):
            with self.subTest(name=name):
                guard = condition(job(self.release, name))
                self.assertEqual(guard, "${{ !inputs.dry_run }}")
                self.assertFalse(comparisons_enabled(guard, {"inputs.dry_run": True}))
                self.assertTrue(comparisons_enabled(guard, {"inputs.dry_run": False}))
        for name in ("verify", "validate", "unitypackage"):
            build = job(self.release, name)
            self.assertIn("contents: read", build)
            self.assertNotRegex(build, r"(?:contents|id-token|attestations): write|gh release|npm publish|attest-build-provenance")
        self.assertNotRegex(job(self.release, "github-release"), r"always\(\)|cancelled\(\)|result == 'skipped'")

    def test_release_dependencies_guard_remote_mutations(self) -> None:
        publish = job(self.release, "publish-npm")
        release = job(self.release, "github-release")
        self.assertIn("needs: [verify, validate, unitypackage, attest]", publish)
        self.assertIn("needs: [verify, validate, unitypackage, publish-npm]", release)
        self.assertNotIn("environment:", publish + release)
        self.assertEqual(self.release.count('verify-remote-tag --tag "$TAG" --sha "$RELEASE_SHA"'), 4)
        ahead = publish.index("npm publish")
        self.assertLess(publish.index("verify-remote-tag"), ahead)
        self.assertLess(publish.index("sha256sum --check"), ahead)
        self.assertIn('--artifact "com.wallstop-studios.dxcommandterminal-${version}.tgz"', publish)
        self.assertIn("args=(--verify-tag --draft", release)
        for name in ("release.yml", "release-tag.yml", "release-prepare.yml"):
            self.assertNotRegex(workflow(name), r"RELEASE_PUBLISH_ENABLED|RELEASE_ENABLED|environment: release|check-environment")
        for section in (publish, release):
            self.assertIn("RELEASE_SHA: ${{ needs.verify.outputs.sha }}", section)
        for event in ("push", "pull_request"):
            self.assertIn(".github/workflows/**", workflow_inputs(workflow("tooling-tests.yml"), event))

    def test_automatic_tag_handoff_requires_the_tag_gate(self) -> None:
        handoff = job(self.tagging, "publish")
        self.assertIn("needs: tag", handoff)
        self.assertEqual(condition(handoff), "${{ needs.tag.outputs.action == 'tag' }}")
        for fragment in (
            "gh workflow run release.yml", "TAG: ${{ needs.tag.outputs.tag }}", "RELEASE_SHA: ${{ github.sha }}",
            "-f dry_run=false", "actions: write",
        ):
            self.assertIn(fragment, handoff)
        for action in ("tag", "noop", "warn", "fail", ""):
            self.assertEqual(comparisons_enabled(condition(handoff), {"needs.tag.outputs.action": action}), action == "tag")
        self.assertNotRegex(handoff, r"always\(\)|continue-on-error|secrets: inherit|contents: write|id-token: write|attestations: write")
        tag = job(self.tagging, "tag")
        self.assertIn("action: ${{ steps.decide.outputs.action }}", tag)
        self.assertIn("tag: ${{ steps.decide.outputs.tag }}", tag)

    def test_resume_reuses_draft_release(self) -> None:
        release = job(self.release, "github-release")
        create = command(release, "Create the draft release")
        self.assertLess(create.index("gh release view"), create.index("gh release create"))
        self.assertRegex(create, r'(?s)gh release view "\$TAG"[^\n]*\|\|.*gh release create "\$TAG"')
        self.assertNotIn("--clobber", create)
        self.assertIn('gh release upload "$TAG" --clobber', release)
        self.assertEqual(release.count("--clobber"), 1)

    def test_candidate_source_policy_and_packages_are_distinct(self) -> None:
        verify = job(self.release, "verify")
        self.assertLess(verify.index("- name: Select source"), verify.index("uses: actions/checkout@"))
        self.assertIn("CANDIDATE_REF: ${{ inputs.candidate_ref }}", verify)
        triggers = self.release.split("\nconcurrency:")[0].split("  workflow_dispatch:")
        self.assertNotIn("candidate_ref:", triggers[0])
        self.assertRegex(triggers[1], r"(?s)tag:.*?required: false")
        self.assertIn('version=$(node -p "require(\'./package.json\').version")', verify)
        self.assertRegex(verify, r'(?s)if \[ -n "\$TAG" \]; then.*verify-release.*--tag "\$TAG".*else.*verify-candidate --dry-run')
        for repository in ("Ambiguous-Interactive/DxTerminal", "wallstop/DxCommandTerminal", "other/fork"):
            for ref in ("refs/heads/master", "refs/heads/candidate", "refs/tags/v1.0.1"):
                self.assertEqual(
                    comparisons_enabled(condition(verify), {"github.repository": repository, "github.ref": ref}),
                    repository == "Ambiguous-Interactive/DxTerminal" and ref == "refs/heads/master",
                )
        for name in ("verify", "publish-npm", "github-release"):
            section = job(self.release, name)
            self.assertIn("ref: ${{ github.workflow_sha }}", section)
            self.assertIn("path: .release-policy", section)
            self.assertIn("uv run --project .release-policy/tooling~ python .release-policy/tooling~/scripts/release/release.py", section)
            self.assertNotIn("node tooling~/scripts/release/release.mjs", section)

    @RUNNER_BASH
    def test_handoff_shell_pins_source_sha(self) -> None:
        verify = job(self.release, "verify")
        script = "git() { printf '%s\\n' \"$BUILD_SHA\"; };\n" + command(verify, "Verify handoff commit")
        sha, alternate = "a" * 40, "b" * 40
        for event_sha, expected, succeeds in (
            (sha, sha, True), (alternate, "", True), (alternate, sha, True), (sha, alternate, False),
        ):
            with self.subTest(event_sha=event_sha, expected=expected), tempfile.TemporaryDirectory() as scratch:
                directory = Path(scratch)
                output = directory / "output"
                result = bash_command(script, directory, {
                    "BUILD_SHA": sha, "GITHUB_SHA": event_sha, "EXPECTED_SHA": expected, "GITHUB_OUTPUT": str(output),
                })
                self.assertEqual(result.returncode, 0 if succeeds else 1, result.stderr)
                if succeeds:
                    self.assertEqual(output.read_text(), f"sha={sha}\n")
                else:
                    self.assertFalse(output.exists())

    @RUNNER_BASH
    def test_source_selection_shell(self) -> None:
        select = command(job(self.release, "verify"), "Select source")
        dispatch = "workflow_dispatch"
        sha = "a" * 40
        cases: list[tuple[str, str, str, str, str | None]] = [
            ("", "", "true", dispatch, "refs/heads/master"),
            ("", "session/rehearsal", "true", dispatch, "refs/heads/session/rehearsal"),
            ("", "refs/heads/master", "true", dispatch, "refs/heads/master"),
            ("", sha, "true", dispatch, sha),
            ("v1.0.1", "", "false", "push", "refs/tags/v1.0.1"),
            ("v1.0.1", "", "true", dispatch, "refs/tags/v1.0.1"),
            ("", "", "false", dispatch, None),
            ("v1.0.1", "master", "true", dispatch, None),
            ("v1.0.1", "master", "false", dispatch, None),
            ("", "master", "true", "push", None),
        ]
        cases.extend(("", "master", dry, dispatch, None) for dry in ("false", "", "TRUE"))
        cases.extend(("", ref, "true", dispatch, None) for ref in ("refs/tags/v1.0.1", "master~1", "-bad", "bad\nref"))
        for tag, candidate, dry, event, ref in cases:
            with self.subTest(tag=tag, candidate=candidate, dry=dry, event=event), tempfile.TemporaryDirectory() as scratch:
                directory = Path(scratch)
                output = directory / "output"
                result = bash_command(select, directory, {
                    "TAG": tag, "CANDIDATE_REF": candidate, "DRY_RUN": dry, "GITHUB_EVENT_NAME": event,
                    "GITHUB_OUTPUT": str(output),
                })
                if ref is None:
                    self.assertNotEqual(result.returncode, 0)
                    self.assertFalse(output.exists())
                else:
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assertEqual(output.read_text(), f"ref={ref}\n")

    @RUNNER_BASH
    def test_dispatch_shell_passes_pinned_tag_and_merge_sha(self) -> None:
        shell = "gh() { printf '%s\\n' \"$@\"; };\n" + command(job(self.tagging, "publish"), "Start publishing")
        sha = "a" * 40
        with tempfile.TemporaryDirectory() as scratch:
            result = bash_command(shell, Path(scratch), {
                "TAG": "v1.0.1", "RELEASE_SHA": sha, "GITHUB_REPOSITORY": "Ambiguous-Interactive/DxTerminal",
            })
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.splitlines(), [
            "workflow", "run", "release.yml", "--repo", "Ambiguous-Interactive/DxTerminal", "--ref",
            "master", "-f", "tag=v1.0.1", "-f", f"expected_sha={sha}", "-f", "dry_run=false",
        ])

    def test_scope_covers_tooling_and_actual_lint_inputs(self) -> None:
        for event in ("push", "pull_request"):
            for name in ("tooling-tests.yml", "llm-instructions-lint.yml", "docs-build.yml", "theme-style-lint.yml",
                         "generator-tests.yml", "compat-2021.yml", "content-gates.yml"):
                self.assertIn(".gitattributes", workflow_inputs(workflow(name), event))
            for name in ("tooling-tests.yml", "docs-build.yml", "compat-2021.yml"):
                inputs = workflow_inputs(workflow(name), event)
                self.assertIn(".npmrc", inputs)
                self.assertIn("tooling~/.npmrc", inputs)
            tools = workflow_inputs(workflow("tooling-tests.yml"), event)
            self.assertIn(".npmignore", tools)
            self.assertIn("**/*.dll", tools)
            llm = workflow_inputs(workflow("llm-instructions-lint.yml"), event)
            for pattern in ("tooling~/**/*.py", ".devcontainer/*.py", "tooling~/pyproject.toml", "tooling~/ty.toml"):
                self.assertIn(pattern, llm)
            self.assertEqual([item for item in llm if item.startswith("tooling~/scripts/tests/")],
                             ["tooling~/scripts/tests/fixtures/valid-skill.md"])
            meta = re.search(rf"(?ms)^  {event}:\n(.*?)(?=^  [a-z_]+:|^permissions:)", workflow("unity-meta-lint.yml"))
            assert meta is not None
            self.assertNotRegex(meta[1], r"(?m)^\s+paths(?:-ignore)?:")

        llm, meta = workflow("llm-instructions-lint.yml"), workflow("unity-meta-lint.yml")
        linter_step = "Test LLM lint, sizes, meta linter, and index generator"
        self.assertIn("working-directory: tooling~/scripts/tests", step(llm, linter_step))
        self.assertEqual(command(llm, linter_step).split(), [
            "uv", "run", "--project", "../..", "python", "-m", "unittest", "-v",
            "test_lint_llm_instructions", "test_lint_skill_sizes", "test_lint_unity_meta", "test_generate_skills_index",
        ])
        for name in ("lint_llm_instructions", "lint_skill_sizes"):
            self.assertIn(f"run: uv run --project tooling~ python tooling~/scripts/{name}.py --verbose-output", llm)
        self.assertIn("run: uv run --project tooling~ python tooling~/scripts/lint_unity_meta.py", meta)
        self.assertNotRegex(llm + meta, r"(?m)^\s+shell:")


class PagesWorkflow(unittest.TestCase):
    file = workflow("docs-build.yml")

    def test_manual_gallery_uses_the_outputs_of_one_licensed_matrix(self) -> None:
        unity = workflow("unity-tests.yml")
        licensed = job(unity, "unity-tests")
        gallery = job(unity, "docs-gallery")
        self.assertIn("max-parallel: ${{ inputs.capture_graphics && 1 || 3 }}", licensed)
        self.assertIn("needs: unity-ci-success", gallery)
        self.assertEqual(condition(gallery), "${{ github.event_name == 'workflow_dispatch' && inputs.capture_graphics }}")
        self.assertIn("runs-on: ubuntu-latest", gallery)
        self.assertNotIn("secrets.", gallery)
        self.assertNotIn("permissions:", gallery)
        self.assertIn("name: docs-site", gallery)
        self.assertIn("path: tooling~/docs/obj/_site", gallery)
        self.assertIn("--from-graphics", command(gallery, "Build the site with the current Unity captures"))
        api = step(licensed, "Upload the rendered API documentation")
        self.assertIn("inputs.capture_graphics && 'docs-api' || 'docs-site'", api)
        self.assertIn("tooling~/docs/obj/guides/api", api)
        stamp = step(licensed, "Record the API revision")
        self.assertIn("2021.3.45f1", condition(stamp, 8))
        self.assertIn("GITHUB_SHA", stamp)
        frames = step(licensed, "Upload the verified gallery input")
        self.assertIn("6000.5.2f1", condition(frames, 8))
        self.assertIn("inputs.capture_graphics", condition(frames, 8))
        self.assertIn("name: docs-media", frames)
        for source in ("api", "media"):
            self.assertIn(f"name: docs-{source}", gallery)
            self.assertIn(f"/gallery/{source}", gallery)

    def test_deployment_permissions_and_triggers(self) -> None:
        build, deploy = job(self.file, "docs-build"), job(self.file, "deploy")
        self.assertRegex(self.file, r"(?m)^  workflow_dispatch:$")
        self.assertIn("needs: docs-build", deploy)
        self.assertIn("environment: github-pages", deploy)
        self.assertIn("actions/upload-pages-artifact@fc324d3547104276b827a68afc52ff2a11cc49c9", build)
        self.assertIn("actions/deploy-pages@368f82528645a54fb793d4d04e342629a3f51346", deploy)
        self.assertIn("pages: write", deploy)
        self.assertIn("id-token: write", deploy)
        self.assertNotRegex(deploy, r"(?m)^      (?:contents|attestations): write$")

    def test_pages_only_uses_licensed_default_branch_runs(self) -> None:
        build = job(self.file, "docs-build")
        steps = re.split(r"(?m)^      - name: ", build)
        guarded = [condition(job(self.file, "deploy"))]
        for action in ("gh run download", "actions/upload-pages-artifact@"):
            guarded.append(condition(next(section for section in steps if action in section), 8))
        release: dict[str, object] = {
            "github.event_name": "workflow_dispatch", "github.repository": "Ambiguous-Interactive/DxTerminal",
            "github.ref": "refs/heads/master", "inputs.licensed_run_id": "12345",
        }
        invalid = (
            ("inputs.licensed_run_id", ""), ("inputs.licensed_run_id", None), ("github.event_name", "push"),
            ("github.event_name", "pull_request"), ("github.repository", "another/repository"),
            ("github.repository", "wallstop/DxCommandTerminal"), ("github.ref", "refs/heads/feature"),
        )
        for guard in guarded:
            self.assertTrue(comparisons_enabled(guard, release))
            for name, value in invalid:
                self.assertFalse(comparisons_enabled(guard, {**release, name: value}))
        fetch = next(section for section in steps if "gh run download" in section)
        verify = 'python tooling~/docs/build.py --verify-pages "$RUNNER_TEMP/full-docs"'
        self.assertLess(fetch.index("gh run download"), fetch.index(verify))
        self.assertLess(build.index(verify), build.index("actions/upload-pages-artifact@"))
        preview = next(section for section in steps if "name: docs-guides" in section)
        self.assertNotRegex(preview, r"(?m)^ +if:")
        self.assertNotIn("download-artifact", preview)
        self.assertNotIn("id-token: write", build)


class GeneratorWorkflow(unittest.TestCase):
    file = workflow("generator-tests.yml")
    generator_tests = "Run generator tests"

    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory(prefix="generator-workflow-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.env = {
            "RUNNER_TEMP": str(self.root), "GENERATOR_DIAGNOSTICS_DIR": "diagnostics with spaces",
            "PATH": str(self.root) + os.pathsep + os.environ.get("PATH", ""),
        }
        self.diagnostics = self.root / self.env["GENERATOR_DIAGNOSTICS_DIR"]
        if os.name != "nt":
            (self.root / "tooling~").symlink_to(TOOLING, target_is_directory=True)

    def script(self, name: str) -> str:
        script = command(self.file, name)
        self.assertTrue(script.startswith("python3 tooling~/scripts/generator_ci.py "), script)
        return script

    def stub(self, name: str, content: str) -> None:
        file = self.root / name
        file.write_text("#!/bin/bash\n" + content)
        file.chmod(0o755)

    def test_enum_helper_inputs_trigger_the_generator_lane(self) -> None:
        for event in ("push", "pull_request"):
            paths = workflow_inputs(self.file, event)
            for file in (
                Path("Runtime/Attributes/EnumHelpersAttribute.cs"),
                Path("Runtime/Attributes/EnumHelpersForAttribute.cs"),
                Path("Runtime/AssemblyInfo.cs"),
                Path("Runtime/CommandTerminal/Backend/TerminalLogType.cs"),
            ):
                self.assertTrue(any(file.match(pattern) for pattern in paths), (event, file))

    def test_diagnostics_upload_and_runtime_config_are_failure_tolerant(self) -> None:
        upload = step(self.file, "Upload generator diagnostics")
        self.assertIn("if: always()", upload)
        self.assertRegex(upload, r"actions/upload-artifact@[a-f0-9]{40}")
        self.assertIn("path: ${{ runner.temp }}/${{ env.GENERATOR_DIAGNOSTICS_DIR }}", upload)
        self.assertIn("if: always()", step(self.file, "Record runner diagnostics"))
        self.assertIn("if: always()", step(self.file, "Retain test runtime configuration"))
        self.assertRegex(self.file, r"(?m)^      GENERATOR_DIAGNOSTICS_DIR: generator-test-diagnostics$")
        for event in ("push", "pull_request"):
            self.assertIn("tooling~/scripts/generator_ci.py", workflow_inputs(self.file, event))

    @RUNNER_BASH
    def test_real_workflow_commands_preserve_logs_and_exit_status(self) -> None:
        retention = "stub stdout\nstub stderr with no final newline"
        args = (
            (self.generator_tests, "dotnet", "generator-tests.log",
             ["test", f"Generator~/{GENERATOR_PROJECT}/{GENERATOR_PROJECT}.csproj", "-c", "Release"]),
            ("Test payload verifier with real compilers", "uv", "payload-verifier-tests.log",
             ["run", "--project", "tooling~", "python", "-m", "unittest", "discover",
              "-s", "tooling~/scripts/tests", "-p", "test_verify_analyzer_payload.py", "-v"]),
            ("Verify shipped analyzer payload and two-checkout reproducibility", "uv", "payload-reproducibility.log",
             ["run", "--project", "tooling~", "python", "tooling~/scripts/verify_analyzer_payload.py", "--two-checkout"]),
        )
        for name, binary, log, expected in args:
            for code in (0, 42):
                with self.subTest(name=name, code=code):
                    self.stub(binary, 'printf "%s\\0" "$@" > "$CALLS_PATH"\nprintf "stub stdout\\n"\n'
                              'printf "stub stderr with no final newline" >&2\nexit "$STUB_EXIT"\n')
                    calls = self.root / "calls"
                    result = bash_command(self.script(name), self.root, {
                        **self.env, "CALLS_PATH": str(calls), "STUB_EXIT": str(code),
                    })
                    self.assertEqual(result.returncode, code, result.stderr)
                    recorded = calls.read_text().rstrip("\0").split("\0")
                    self.assertEqual(recorded[:len(expected)], expected)
                    self.assertNotIn("--filter", recorded)
                    if binary == "dotnet":
                        self.assertIn("trx;LogFileName=generator-tests.trx", recorded)
                        self.assertIn("/clp:PerformanceSummary", recorded)
                        self.assertEqual(recorded[recorded.index("--results-directory") + 1], str(self.diagnostics))
                    else:
                        self.assertEqual(recorded, expected)
                    self.assertEqual(result.stdout, retention)
                    self.assertEqual((self.diagnostics / log).read_text(), retention)

    @RUNNER_BASH
    def test_runtime_configuration_reports_retained_or_unavailable(self) -> None:
        data = '{"runtimeOptions":{"configProperties":{"System.GC.Server":false}}}\n'
        script = self.script("Retain test runtime configuration")
        for available in (False, True):
            if available:
                directory = self.root / "Generator~" / GENERATOR_PROJECT / "bin/Release/net11.0"
                directory.mkdir(parents=True)
                (directory / f"{GENERATOR_PROJECT}.runtimeconfig.json").write_text(data)
            result = bash_command(script, self.root, self.env)
            self.assertEqual(result.returncode, 0, result.stderr)
            state = "retained" if available else "unavailable"
            self.assertEqual((self.diagnostics / "runtimeconfig-status.txt").read_text(), f"test_runtimeconfig={state}\n")
            report = self.diagnostics / "test.runtimeconfig.json"
            self.assertEqual(report.exists(), available)
            if available:
                self.assertEqual(report.read_text(), data)

    @unittest.skipUnless(sys.platform == "linux", "runner diagnostics describe the Linux job")
    def test_setup_failure_still_collects_diagnostics(self) -> None:
        (self.root / "global.json").write_text('{"sdk":{"version":"11.0.100"}}')
        self.stub("git", "printf 'checkout-revision\\n'\n")
        self.stub("dotnet", 'if [[ "$1" == --version ]]; then printf "SDK unavailable\\n" >&2; exit 42; fi\nprintf "%s\\n" "$1"\n')
        result = bash_command(self.script("Record runner diagnostics"), self.root, {
            **self.env, "GITHUB_SHA": "event-revision", "DOTNET_SETUP_OUTCOME": "failure", "DOTNET_TieredPGO": "",
        })
        self.assertEqual(result.returncode, 0, result.stderr)
        report = (self.diagnostics / "runner.txt").read_text()
        for fragment in (
            "event_sha=event-revision\ncheckout_revision=checkout-revision",
            "dotnet_setup_outcome=failure\nrequested_sdk=11.0.100", "\nDOTNET_TieredPGO=\n",
            "selected_sdk=SDK unavailable\navailable_sdks:\n--list-sdks\navailable_runtimes:\n--list-runtimes",
        ):
            self.assertIn(fragment, report)

    @RUNNER_BASH
    def test_workflow_relays_output_before_the_child_exits(self) -> None:
        self.stub("dotnet", 'printf "started\\n"\nread -r reply\n[[ "$reply" == continue ]]\n')
        with subprocess.Popen(
            ["bash", "--noprofile", "--norc", "-ec", "exec " + self.script(self.generator_tests)],
            cwd=self.root, env={**os.environ, **self.env}, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        ) as child:
            assert child.stdout is not None
            try:
                with selectors.DefaultSelector() as stream:
                    stream.register(child.stdout, selectors.EVENT_READ)
                    self.assertTrue(stream.select(timeout=10), "expected the child log before allowing it to exit")
                first_line = child.stdout.readline()
                self.assertEqual(first_line, b"started\n")
                self.assertEqual((self.diagnostics / "generator-tests.log").read_bytes(), first_line)
                remaining, _ = child.communicate(b"continue\n", timeout=10)
                self.assertEqual(remaining, b"")
                self.assertEqual(child.returncode, 0)
            finally:
                if child.poll() is None:
                    child.kill()
                    child.wait()


class PythonEntries(unittest.TestCase):
    def test_entry_scripts_exist(self) -> None:
        for entry in (
            "lint_llm_instructions.py", "lint_skill_sizes.py", "lint_unity_meta.py", "lint_braced_bodies.py",
            "generate_skills_index.py", "verify_analyzer_payload.py",
        ):
            self.assertTrue((SCRIPTS / entry).is_file(), entry)

    @unittest.skipUnless(shutil.which("uv"), "uv is not installed")
    def test_uv_propagates_the_real_linter_report_and_status(self) -> None:
        args = ["uv", "run", "--project", str(TOOLING), "python", str(SCRIPTS / "lint_skill_sizes.py")]
        green = subprocess.run(args, text=True, capture_output=True, timeout=120, check=False)
        self.assertEqual(green.returncode, 0, green.stdout + green.stderr)
        self.assertIn("Summary: ", green.stdout)
        with tempfile.TemporaryDirectory(prefix="python-entries-") as scratch:
            root = Path(scratch)
            instructions = root / ".llm"
            instructions.mkdir()
            (instructions / "context.md").write_text("# oversize\n" * 301)
            red = subprocess.run([*args, "--repo-root", str(root)], text=True, capture_output=True, timeout=120, check=False)
        self.assertEqual(red.returncode, 1, red.stdout + red.stderr)
        self.assertIn("context.md: 301 lines", red.stdout)


if __name__ == "__main__":
    unittest.main()
