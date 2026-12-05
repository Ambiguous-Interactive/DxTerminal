import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { once } from "node:events";
import { spawn, spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const workflow = fs.readFileSync(fileURLToPath(new URL("../../../.github/workflows/generator-tests.yml", import.meta.url)), "utf8").replace(/\r\n/g, "\n");
function step(name) {
    const start = workflow.indexOf(`      - name: ${name}\n`);
    assert.notEqual(start, -1, `missing step: ${name}`);
    const end = workflow.indexOf("\n      - name:", start + 1);
    return workflow.slice(start, end === -1 ? undefined : end);
}
function pythonCommand(name) {
    const run = /^        run: (.*)$/m.exec(step(name));
    assert.ok(run, `missing run command: ${name}`);
    const command = run[1] === ">-"
        ? step(name).slice(run.index + run[0].length).split("\n").filter((line) => line.startsWith("          ")).map((line) => line.trim()).join(" ")
        : run[1];
    assert.match(command, /^python3 tooling~\/scripts\/generator_ci\.py /);
    return command;
}

function sandbox() {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "generator-workflow-"));
    fs.symlinkSync(fileURLToPath(new URL("../..", import.meta.url)), path.join(root, "tooling~"), "dir");
    return root;
}

for (const [name, command, log, expectedArgs] of [
    [
        "Run generator tests",
        "dotnet",
        "generator-tests.log",
        ["test", "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests.csproj", "-c", "Release"],
    ],
    [
        "Test payload verifier with real compilers",
        "uv",
        "payload-verifier-tests.log",
        ["run", "--project", "tooling~", "python", "-m", "unittest", "discover", "-s", "tooling~/scripts/tests", "-p", "test_verify_analyzer_payload.py", "-v"],
    ],
    [
        "Verify shipped analyzer payload and two-checkout reproducibility",
        "uv",
        "payload-reproducibility.log",
        ["run", "--project", "tooling~", "python", "tooling~/scripts/verify_analyzer_payload.py", "--two-checkout"],
    ],
]) {
    for (const code of [0, 42]) {
        test(`${name}: actual workflow command retains output and exit ${code}`, { skip: process.platform === "win32" }, () => {
            const root = sandbox();
            try {
                const calls = path.join(root, "arguments");
                const diagnostics = path.join(root, "diagnostics with spaces");
                const retainedOutput = Buffer.from("stub stdout\nstub stderr with no final newline");
                fs.writeFileSync(path.join(root, command),
                    '#!/bin/bash\nprintf "%s\\0" "$@" > "$CALLS_PATH"\nprintf "stub stdout\\n"\nprintf "stub stderr with no final newline" >&2\nexit "$STUB_EXIT"\n',
                    { mode: 0o755 });
                const result = spawnSync("bash", ["--noprofile", "--norc", "-ec", pythonCommand(name)], {
                    cwd: root,
                    env: { ...process.env, PATH: `${root}:${process.env.PATH}`, RUNNER_TEMP: root, GENERATOR_DIAGNOSTICS_DIR: path.basename(diagnostics), CALLS_PATH: calls, STUB_EXIT: String(code) },
                });
                assert.ifError(result.error);
                assert.equal(result.status, code, result.stderr);
                const actualArgs = fs.readFileSync(calls, "utf8").split("\0").slice(0, -1);
                assert.deepEqual(actualArgs.slice(0, expectedArgs.length), expectedArgs);
                assert.ok(!actualArgs.includes("--filter"), "the actual command must remain unfiltered");
                if (command === "dotnet") {
                    assert.ok(actualArgs.includes("trx;LogFileName=generator-tests.trx"));
                    assert.ok(actualArgs.includes("/clp:PerformanceSummary"));
                    assert.equal(actualArgs[actualArgs.indexOf("--results-directory") + 1], diagnostics);
                } else {
                    assert.deepEqual(actualArgs, expectedArgs);
                }
                assert.deepEqual(result.stdout, retainedOutput);
                assert.deepEqual(fs.readFileSync(path.join(diagnostics, log)), retainedOutput);
            } finally {
                fs.rmSync(root, { recursive: true, force: true });
            }
        });
    }
}

test("generator diagnostics upload runs after earlier failures", () => {
    const upload = step("Upload generator diagnostics");
    assert.match(upload, /if: always\(\)/);
    assert.match(upload, /actions\/upload-artifact@[a-f0-9]{40}/);
    assert.match(upload, /path: \$\{\{ runner\.temp \}\}\/\$\{\{ env\.GENERATOR_DIAGNOSTICS_DIR \}\}/);
    assert.match(step("Record runner diagnostics"), /if: always\(\)/);
    assert.match(workflow, /^      GENERATOR_DIAGNOSTICS_DIR: generator-test-diagnostics$/m);
    const input = "tooling~/scripts/generator_ci.py";
    assert.ok(workflow.includes(`      - "${input}"`), "push filter must include the runner");
    assert.ok(workflow.includes(`        ${input}\n`), "PR scope must include the runner");
});

for (const available of [false, true]) {
    test(`runtime configuration is honestly retained after build (available=${available})`, { skip: process.platform === "win32" }, () => {
        const root = sandbox();
        try {
            const diagnostics = path.join(root, "diagnostics");
            const bytes = '{"runtimeOptions":{"configProperties":{"System.GC.Server":false}}}\n';
            if (available) {
                const source = path.join(root, "Generator~", "WallstopStudios.DxCommandTerminal.SourceGenerators.Tests", "bin", "Release", "net11.0");
                fs.mkdirSync(source, { recursive: true });
                fs.writeFileSync(path.join(source, "WallstopStudios.DxCommandTerminal.SourceGenerators.Tests.runtimeconfig.json"), bytes);
            }
            assert.match(step("Retain test runtime configuration"), /if: always\(\)/);
            const result = spawnSync("bash", ["--noprofile", "--norc", "-e", "-o", "pipefail", "-c", pythonCommand("Retain test runtime configuration")], {
                cwd: root,
                env: { ...process.env, RUNNER_TEMP: root, GENERATOR_DIAGNOSTICS_DIR: path.basename(diagnostics) },
                encoding: "utf8",
            });
            assert.ifError(result.error);
            assert.equal(result.status, 0, result.stderr);
            assert.equal(fs.readFileSync(path.join(diagnostics, "runtimeconfig-status.txt"), "utf8"), `test_runtimeconfig=${available ? "retained" : "unavailable"}\n`);
            assert.equal(fs.existsSync(path.join(diagnostics, "test.runtimeconfig.json")), available);
            if (available) assert.equal(fs.readFileSync(path.join(diagnostics, "test.runtimeconfig.json"), "utf8"), bytes);
        } finally {
            fs.rmSync(root, { recursive: true, force: true });
        }
    });
}

test("runner diagnostics retain SDK setup failures and continue collecting evidence", { skip: process.platform !== "linux" }, () => {
    const root = sandbox();
    try {
        fs.writeFileSync(path.join(root, "global.json"), '{"sdk":{"version":"11.0.100"}}');
        fs.writeFileSync(path.join(root, "git"), "#!/bin/bash\nprintf 'checkout-revision\\n'\n", { mode: 0o755 });
        fs.writeFileSync(path.join(root, "dotnet"),
            '#!/bin/bash\nif [[ "$1" == --version ]]; then printf "SDK unavailable\\n" >&2; exit 42; fi\nprintf "%s\\n" "$1"\n',
            { mode: 0o755 });
        const result = spawnSync("bash", ["--noprofile", "--norc", "-ec", pythonCommand("Record runner diagnostics")], {
            cwd: root,
            env: {
                ...process.env,
                PATH: `${root}:${process.env.PATH}`,
                RUNNER_TEMP: root,
                GENERATOR_DIAGNOSTICS_DIR: "diagnostics",
                GITHUB_SHA: "event-revision",
                DOTNET_SETUP_OUTCOME: "failure",
                DOTNET_TieredPGO: "",
            },
            encoding: "utf8",
        });
        assert.ifError(result.error);
        assert.equal(result.status, 0, result.stderr);
        const report = fs.readFileSync(path.join(root, "diagnostics", "runner.txt"), "utf8");
        assert.match(report, /^event_sha=event-revision\ncheckout_revision=checkout-revision$/m);
        assert.match(report, /^dotnet_setup_outcome=failure\nrequested_sdk=11\.0\.100$/m);
        assert.match(report, /^DOTNET_TieredPGO=$/m);
        assert.match(report, /^selected_sdk=SDK unavailable\navailable_sdks:\n--list-sdks\navailable_runtimes:\n--list-runtimes$/m);
    } finally {
        fs.rmSync(root, { recursive: true, force: true });
    }
});

test("workflow relays and retains output before the child exits", { skip: process.platform === "win32", timeout: 10000 }, async (context) => {
    const root = sandbox();
    try {
        fs.writeFileSync(path.join(root, "dotnet"),
            '#!/bin/bash\nprintf "started\\n"\nread -r reply\n[[ "$reply" == continue ]]\n',
            { mode: 0o755 });
        const child = spawn("bash", ["--noprofile", "--norc", "-ec", `exec ${pythonCommand("Run generator tests")}`], {
            cwd: root,
            env: { ...process.env, PATH: `${root}:${process.env.PATH}`, RUNNER_TEMP: root, GENERATOR_DIAGNOSTICS_DIR: "diagnostics" },
            signal: context.signal,
        });
        context.signal.addEventListener("abort", () => child.stdin.destroy(), { once: true });
        const closed = once(child, "close");
        try {
            let output = "";
            for await (const chunk of child.stdout) {
                output += chunk;
                if (output === "started\n") {
                    assert.equal(fs.readFileSync(path.join(root, "diagnostics", "generator-tests.log"), "utf8"), output);
                    child.stdin.end("continue\n");
                }
            }
            assert.equal(output, "started\n");
            const [status] = await closed;
            assert.equal(status, 0);
        } finally {
            child.stdin.end();
            await closed;
        }
    } finally {
        fs.rmSync(root, { recursive: true, force: true });
    }
});
