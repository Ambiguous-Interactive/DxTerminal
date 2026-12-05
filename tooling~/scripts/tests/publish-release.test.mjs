/* Release workflow contract tests. */
import test from "node:test";
import assert from "node:assert";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { runInNewContext } from "node:vm";

const toolingRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..");
const tempDirs = [];
test.after(() => {
  for (const dir of tempDirs) {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

function tempRoot(label) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), `dxt-publish-${label}-`));
  tempDirs.push(dir);
  return dir;
}

const workflowRoot = path.resolve(toolingRoot, "../.github/workflows");

function toLf(text) {
  return text.replaceAll("\r\n", "\n");
}

function readWorkflow(name) {
  return toLf(fs.readFileSync(path.join(workflowRoot, name), "utf8"));
}

const publishWorkflow = readWorkflow("release.yml");
const tagWorkflow = readWorkflow("release-tag.yml");

function job(text, name) {
  const normalized = toLf(text);
  const start = normalized.indexOf(`\n  ${name}:\n`);
  assert.notStrictEqual(start, -1, `missing job ${name}`);
  return normalized.slice(start + 1).split(/\n(?=  [a-z][a-z-]*:\n)/)[0];
}

function condition(text) {
  return text.match(/^    if: (.+)$/m)?.[1];
}

function shellScript(jobText, step = "Verify handoff commit") {
  return jobText.split(`- name: ${step}\n`)[1].split("        run: |\n")[1].split("\n\n")[0].replace(/^          /gm, "");
}

test("workflow scanners extract jobs, conditions, and shell identically from LF and CRLF", () => {
  const lf = readWorkflow("release.yml");
  assert.doesNotMatch(lf, /\r/);
  const crlf = lf.replaceAll("\n", "\r\n");
  for (const [name, expected] of [
    ["verify", "github.repository == 'wallstop/DxCommandTerminal' && github.ref == 'refs/heads/master'"],
    ["attest", "${{ !inputs.dry_run }}"],
    ["publish-npm", "${{ !inputs.dry_run }}"],
    ["github-release", "${{ !inputs.dry_run }}"]
  ]) {
    assert.strictEqual(job(crlf, name), job(lf, name), `${name} extraction differs by EOL`);
    for (const writer of [job(lf, name), job(crlf, name)]) {
      assert.doesNotMatch(writer, /\r/);
      assert.strictEqual(condition(writer), expected);
    }
  }
  const script = shellScript(job(crlf, "verify"));
  assert.strictEqual(script, shellScript(job(lf, "verify")));
  assert.match(script, /test -z "\$EXPECTED_SHA" \|\| test "\$sha" = "\$EXPECTED_SHA"/);
  assert.match(script, /echo "sha=\$sha" >> "\$GITHUB_OUTPUT"/);
});

function enabled(text, context) {
  return runInNewContext(condition(text).replace(/^\$\{\{ | \}\}$/g, ""), context, { timeout: 100 });
}

test("workflow structure: one dispatch entry point defaults to rehearsal", () => {
  const triggers = publishWorkflow.split("\nconcurrency:")[0];
  assert.doesNotMatch(triggers, /^  (push|workflow_call):/m);
  assert.match(triggers.split("  workflow_dispatch:")[1], /dry_run:[\s\S]*?default: true/);
});

test("workflow structure: rehearsal excludes all Release, npm, and attestation writer jobs", () => {
  for (const name of ["attest", "publish-npm", "github-release"]) {
    const writer = job(publishWorkflow, name);
    assert.strictEqual(condition(writer), "${{ !inputs.dry_run }}");
    assert.strictEqual(enabled(writer, { inputs: { dry_run: true } }), false);
    assert.strictEqual(enabled(writer, { inputs: { dry_run: false } }), true);
  }
  for (const name of ["verify", "validate", "unitypackage"]) {
    const build = job(publishWorkflow, name);
    assert.match(build, /contents: read/);
    assert.doesNotMatch(build, /(?:contents|id-token|attestations): write|gh release|npm publish|attest-build-provenance/);
  }
  assert.doesNotMatch(job(publishWorkflow, "github-release"), /always\(\)|cancelled\(\)|result == 'skipped'/);
});

test("workflow structure: publishing depends on npm success without environment approval", () => {
  assert.match(job(publishWorkflow, "publish-npm"), /needs: \[verify, validate, unitypackage, attest\]/);
  assert.match(job(publishWorkflow, "github-release"), /needs: \[verify, validate, unitypackage, publish-npm\]/);
  for (const name of ["publish-npm", "github-release"]) {
    assert.doesNotMatch(job(publishWorkflow, name), /environment:/);
  }
});

test("workflow structure: automatic tag handoff depends on successful tagging", () => {
  const handoff = job(tagWorkflow, "publish");
  assert.match(handoff, /needs: tag/);
  assert.strictEqual(condition(handoff), "${{ needs.tag.outputs.action == 'tag' }}");
  assert.match(handoff, /gh workflow run release.yml/);
  assert.match(handoff, /TAG: \$\{\{ needs.tag.outputs.tag \}\}/);
  assert.match(handoff, /RELEASE_SHA: \$\{\{ github.sha \}\}/);
  assert.match(handoff, /-f dry_run=false/);
  for (const action of ["tag", "noop", "warn", "fail", ""]) {
    assert.strictEqual(enabled(handoff, { needs: { tag: { outputs: { action } } } }), action === "tag");
  }
  assert.doesNotMatch(handoff, /always\(\)|continue-on-error|secrets: inherit/);
  assert.match(handoff, /actions: write/);
  assert.doesNotMatch(handoff, /contents: write|id-token: write|attestations: write/);
  assert.match(job(tagWorkflow, "tag"), /action: \$\{\{ steps.decide.outputs.action \}\}/);
  assert.match(job(tagWorkflow, "tag"), /tag: \$\{\{ steps.decide.outputs.tag \}\}/);
});

test("workflow structure: default-branch guard and immutable checkouts", () => {
  const verify = job(publishWorkflow, "verify");
  assert.strictEqual(condition(verify), "github.repository == 'wallstop/DxCommandTerminal' && github.ref == 'refs/heads/master'");
  assert.match(verify, /ref: \$\{\{ steps.source.outputs.ref \}\}/);
  assert.match(verify, /EXPECTED_SHA: \$\{\{ inputs.expected_sha \}\}/);
  assert.match(verify, /test -z "\$EXPECTED_SHA" \|\| test "\$sha" = "\$EXPECTED_SHA"/);
  for (const name of ["validate", "unitypackage", "publish-npm", "github-release"]) {
    assert.match(job(publishWorkflow, name), /ref: \$\{\{ needs.verify.outputs.sha \}\}/);
  }
});

test("workflow structure: remote checks precede npm and all Release mutations", () => {
  assert.strictEqual(publishWorkflow.match(/verify-remote-tag --tag "\$TAG" --sha "\$RELEASE_SHA"/g)?.length, 4);
  assert.match(job(publishWorkflow, "publish-npm"), /verify-remote-tag[\s\S]*npm publish/);
  assert.match(job(publishWorkflow, "publish-npm"), /--artifact "com.wallstop-studios.dxcommandterminal-\$\{version\}.tgz"/);
  assert.match(job(publishWorkflow, "github-release"), /args=\(--verify-tag --draft/);
  const ci = readWorkflow("tooling-tests.yml");
  assertWorkflowScopeIncludes(ci, ".github/workflows/**");
});

function inputsFor(workflow, event) {
  const match = event === "push"
    ? workflow.match(/^  push:\n([\s\S]*?)^  pull_request:/m)
    : workflow.match(/^      paths: \|\n((?:^        [^\n]+\n)+)/m);
  const pattern = event === "push" ? /^      - "([^"\n]+)"$/gm : /^        (.+)$/gm;
  return Array.from((match?.[1] ?? "").matchAll(pattern), (line) => line[1]);
}

function assertWorkflowScopeIncludes(workflow, input) {
  for (const event of ["push", "pull_request"]) {
    assert.ok(inputsFor(workflow, event).includes(input), `${event} must cover ${input}`);
  }
}

test("workflow path filters include repository execution inputs", () => {
  for (const name of [
    "tooling-tests.yml", "llm-instructions-lint.yml", "docs-build.yml",
    "theme-style-lint.yml", "generator-tests.yml", "compat-2021.yml", "content-gates.yml"
  ]) {
    assertWorkflowScopeIncludes(readWorkflow(name), ".gitattributes");
  }
  for (const name of ["tooling-tests.yml", "docs-build.yml", "compat-2021.yml"]) {
    const workflow = readWorkflow(name);
    assertWorkflowScopeIncludes(workflow, ".npmrc");
    assertWorkflowScopeIncludes(workflow, "tooling~/.npmrc");
  }
  const tooling = readWorkflow("tooling-tests.yml");
  assertWorkflowScopeIncludes(tooling, ".npmignore");
  assertWorkflowScopeIncludes(tooling, "**/*.dll");
  const llm = readWorkflow("llm-instructions-lint.yml");
  const meta = readWorkflow("unity-meta-lint.yml");
  for (const event of ["push", "pull_request"]) {
    const eventBlock = new RegExp(`^  ${event}:\\n([\\s\\S]*?)(?=^  [a-z_]+:|^permissions:)`, "m");
    const metaTrigger = meta.match(eventBlock)?.[1];
    assert.notStrictEqual(metaTrigger, undefined, `${event} must run the real repository meta gate`);
    assert.doesNotMatch(metaTrigger, /^\s+paths(?:-ignore)?:/m, "the real repository meta gate must cover every path");
    const inputs = inputsFor(llm, event);
    for (const input of ["tooling~/**/*.py", ".devcontainer/*.py", "tooling~/pyproject.toml", "tooling~/pyrightconfig.json"]) {
      assert.ok(inputs.includes(input), `${event} must trigger on ${input}`);
    }
    assert.deepStrictEqual(inputs.filter((input) => input.startsWith("tooling~/scripts/tests/")), [
      "tooling~/scripts/tests/fixtures/valid-skill.md"
    ], `${event} must include the fixture without triggering on unrelated Node tests`);
  }
  const suites = llm.match(/^        working-directory: tooling~\/scripts\/tests\n        run: >-\n          uv run --project \.\.\/\.\. python -m unittest -v\n((?:          test_\w+\n)+)/m);
  assert.ok(suites, "run unittest directly from the directory containing the test modules");
  assert.deepStrictEqual(suites[1].trim().split(/\s+/), [
    "test_lint_llm_instructions", "test_lint_skill_sizes", "test_lint_unity_meta", "test_generate_skills_index"
  ]);
  for (const linter of ["lint_llm_instructions", "lint_skill_sizes"]) {
    assert.ok(llm.includes(`run: uv run --project tooling~ python tooling~/scripts/${linter}.py --verbose-output`));
  }
  assert.ok(meta.includes("run: uv run --project tooling~ python tooling~/scripts/lint_unity_meta.py"));
  assert.doesNotMatch(llm + meta, /^\s+shell:/m, "use the runner's default shell for direct Python commands");
});

test("workflow structure: an existing Release is reused on re-run, never re-created", () => {
  const script = shellScript(job(publishWorkflow, "github-release"), "Create the draft release");
  const view = script.indexOf("gh release view");
  const create = script.indexOf("gh release create");
  assert.ok(view !== -1, "the create step must probe for an existing release first");
  assert.ok(create !== -1, "the create step must be able to create a missing release");
  assert.ok(view < create, "the reuse probe must precede creation");
  assert.match(script, /gh release view "\$TAG".*\|\|[\s\S]*gh release create "\$TAG"/);
  // Issue #93: a re-run over an already-published release must not fail on
  // create, and the clobber upload is the only asset-mutating step.
  assert.doesNotMatch(script, /--clobber/);
  assert.match(job(publishWorkflow, "github-release"), /gh release upload "\$TAG" --clobber/);
  assert.strictEqual(
    job(publishWorkflow, "github-release").match(/--clobber/g)?.length,
    1,
    "--clobber must stay exclusive to the upload step"
  );
});

test("handoff pins automatic source while manual recovery accepts an older tag", { skip: process.platform === "win32" }, () => {
  const verify = job(publishWorkflow, "verify");
  assert.doesNotMatch(verify, /RELEASE_ENABLED|RELEASE_PUBLISH_ENABLED/);
  const script = shellScript(verify);
  const sha = "a".repeat(40);
  for (const [eventSha, expected, succeeds] of [
    [sha, sha, true],
    ["b".repeat(40), "", true],
    ["b".repeat(40), sha, true],
    [sha, "b".repeat(40), false]
  ]) {
    const out = path.join(tempRoot("handoff"), "output");
    const invoke = () => execFileSync("bash", ["-e", "-c", `git() { printf '%s\\n' "$BUILD_SHA"; };\n${script}`], {
      encoding: "utf8", stdio: "pipe",
      env: { ...process.env, BUILD_SHA: sha, GITHUB_SHA: eventSha, EXPECTED_SHA: expected,
        GITHUB_OUTPUT: out }
    });
    if (succeeds) {
      invoke();
      assert.strictEqual(fs.readFileSync(out, "utf8"), `sha=${sha}\n`);
    } else {
      assert.throws(invoke, (error) => error.status === 1);
      assert.strictEqual(fs.existsSync(out), false);
    }
  }
});

test("candidate source is dispatch-only, read-only, and selected before checkout", { skip: process.platform === "win32" }, () => {
  const verify = job(publishWorkflow, "verify");
  const script = shellScript(verify, "Select source");
  assert.ok(verify.indexOf("- name: Select source") < verify.indexOf("uses: actions/checkout@"));
  assert.match(verify, /CANDIDATE_REF: \$\{\{ inputs.candidate_ref \}\}/);
  const triggers = publishWorkflow.split("\nconcurrency:")[0];
  assert.doesNotMatch(triggers.split("  workflow_dispatch:")[0], /candidate_ref:/);
  assert.match(triggers.split("  workflow_dispatch:")[1], /tag:[\s\S]*?required: false/);
  for (const [tag, candidate, dryRun, event, ref] of [
    ["", "", "true", "workflow_dispatch", "refs/heads/master"],
    ["", "session/rehearsal", "true", "workflow_dispatch", "refs/heads/session/rehearsal"],
    ["", "refs/heads/master", "true", "workflow_dispatch", "refs/heads/master"],
    ["", "a".repeat(40), "true", "workflow_dispatch", "a".repeat(40)],
    ["v1.0.1", "", "false", "push", "refs/tags/v1.0.1"],
    ["v1.0.1", "", "true", "workflow_dispatch", "refs/tags/v1.0.1"],
    ...["false", "", "TRUE"].map((dry) => ["", "master", dry, "workflow_dispatch", null]),
    ["", "", "false", "workflow_dispatch", null],
    ["v1.0.1", "master", "true", "workflow_dispatch", null],
    ["v1.0.1", "master", "false", "workflow_dispatch", null],
    ["", "master", "true", "push", null],
    ...["refs/tags/v1.0.1", "master~1", "-bad", "bad\nref"].map((ref) => ["", ref, "true", "workflow_dispatch", null])
  ]) {
    const out = path.join(tempRoot("source"), "output");
    const invoke = () => execFileSync("bash", ["-e", "-c", script], {
      encoding: "utf8", stdio: "pipe",
      env: { ...process.env, TAG: tag, CANDIDATE_REF: candidate, DRY_RUN: dryRun,
        GITHUB_EVENT_NAME: event, GITHUB_OUTPUT: out }
    });
    if (ref === null) {
      assert.throws(invoke, (error) => error.status !== 0);
      assert.strictEqual(fs.existsSync(out), false);
    } else {
      invoke();
      assert.strictEqual(fs.readFileSync(out, "utf8"), `ref=${ref}\n`);
    }
  }
});

test("candidate verification uses the selected package version without a synthetic release tag", () => {
  const verify = job(publishWorkflow, "verify");
  assert.match(verify, /version=\$\(node -p "require\('\.\/package.json'\).version"\)/);
  assert.match(verify, /if \[ -n "\$TAG" \]; then[\s\S]*verify-release[\s\S]*--tag "\$TAG"[\s\S]*else[\s\S]*verify-candidate --dry-run/);
  for (const repository of ["wallstop/DxCommandTerminal", "other/fork"]) {
    for (const ref of ["refs/heads/master", "refs/heads/candidate", "refs/tags/v1.0.1"]) {
      assert.strictEqual(enabled(verify, { github: { repository, ref } }),
        repository === "wallstop/DxCommandTerminal" && ref === "refs/heads/master");
    }
  }
});

test("release policy comes from the workflow revision for older package tags", () => {
  for (const name of ["verify", "publish-npm", "github-release"]) {
    const step = job(publishWorkflow, name);
    assert.match(step, /ref: \$\{\{ github.workflow_sha \}\}/);
    assert.match(step, /path: \.release-policy/);
    assert.match(step, /uv run --project \.release-policy\/tooling~ python \.release-policy\/tooling~\/scripts\/release\/release\.py/);
    assert.doesNotMatch(step, /node tooling~\/scripts\/release\/release\.mjs/);
  }
});

test("release flows have no opt-in switch or environment gate", () => {
  for (const name of ["release.yml", "release-tag.yml", "release-prepare.yml"]) {
    assert.doesNotMatch(readWorkflow(name), /RELEASE_PUBLISH_ENABLED|RELEASE_ENABLED|environment: release|check-environment/);
  }
  for (const name of ["publish-npm", "github-release"]) {
    assert.match(job(publishWorkflow, name), /RELEASE_SHA: \$\{\{ needs.verify.outputs.sha \}\}/);
  }
});

test("npm checks the downloaded artifact checksum before publication", () => {
  const publish = job(publishWorkflow, "publish-npm");
  const checksum = publish.indexOf("sha256sum --check");
  assert.ok(checksum !== -1 && checksum < publish.indexOf("npm publish"));
});

test("automatic dispatch passes the pinned tag and merge SHA to the single publisher", { skip: process.platform === "win32" }, () => {
  const script = shellScript(job(tagWorkflow, "publish"), "Start publishing");
  const sha = "a".repeat(40);
  const output = execFileSync("bash", ["-e", "-c", `gh() { printf '%s\\n' "$@"; };\n${script}`], {
    encoding: "utf8", stdio: "pipe",
    env: { ...process.env, TAG: "v1.0.1", RELEASE_SHA: sha, GITHUB_REPOSITORY: "wallstop/DxCommandTerminal" }
  });
  assert.deepStrictEqual(output.trim().split("\n"), ["workflow", "run", "release.yml", "--repo",
    "wallstop/DxCommandTerminal", "--ref", "master", "-f", "tag=v1.0.1", "-f", `expected_sha=${sha}`, "-f", "dry_run=false"]);
});
