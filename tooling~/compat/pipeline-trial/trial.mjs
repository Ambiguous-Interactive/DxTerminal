import { randomBytes } from "node:crypto";
import { EventEmitter } from "node:events";
import { PassThrough } from "node:stream";
import { setTimeout as pause } from "node:timers/promises";
import fs from "node:fs";
import path from "node:path";
import assert from "node:assert/strict";
import {
  projectPort, startBridge, withMcpSession, runTestLeg, runClaimPaths
} from "../../scripts/mcp/unity-mcp.mjs";

// Load the trial's actual module graph before taking the Unity lock.
if (process.argv[2] === "--check-imports") {
  for (const fn of [projectPort, startBridge, withMcpSession, runTestLeg, runClaimPaths]) {
    assert.equal(typeof fn, "function");
  }
  process.exit(0);
}

const project = process.argv[2];
const trial = path.join(project, "Library", "trial");
const reporter = runClaimPaths(path.join(project, "Packages", "com.wallstop-studios.dxcommandterminal", ".artifacts", "unity-state"));
const flags = { host: "127.0.0.1", bindHost: "127.0.0.1", endpointPath: "/mcp",
  repoRoot: project, projectPath: project, port: projectPort(project), portSource: "derived",
  connectTimeout: 3000, timeout: 4000, sessionTimeout: 90000, requestTimeout: 8000,
  protocolVersion: "2025-11-25", bearerToken: randomBytes(32).toString("hex"), logLevel: "none" };
const results = [];
const calls = [];
let next = 0;

async function callPipeline({ name, arguments: args }) {
  const id = ++next;
  const input = path.join(trial, "request.json");
  const output = path.join(trial, "reply.json");
  const limit = Date.now() + 6000;
  const call = { name, arguments: args, id };
  calls.push(call);
  fs.writeFileSync(input + ".tmp", JSON.stringify(call));
  fs.renameSync(input + ".tmp", input);
  while (Date.now() < limit) {
    if (fs.existsSync(output)) {
      const reply = JSON.parse(fs.readFileSync(output, "utf8"));
      fs.rmSync(output);
      if (reply.id === id) {
        call.answer = reply.result;
        return { content: [{ type: "text", text: JSON.stringify(reply.result) }] };
      }
    }
    await pause(25);
  }
  throw new Error("No Pipeline response for " + name);
}

function editorRelay() {
  const relay = Object.assign(new EventEmitter(), {
    stdin: new PassThrough(), stdout: new PassThrough(), stderr: new PassThrough(),
    exitCode: null, signalCode: null,
    kill(signal) { this.signalCode = signal; this.emit("exit", null, signal); }
  });
  let queue = Promise.resolve();
  relay.stdin.setEncoding("utf8").on("data", (line) => {
    const request = JSON.parse(line);
    if (!("id" in request)) return;
    queue = queue.then(async () => {
      const answer = { jsonrpc: "2.0", id: request.id };
      try {
        if (request.method === "initialize") {
          answer.result = { protocolVersion: flags.protocolVersion, capabilities: { tools: {} },
            serverInfo: { name: "ci-unity-pipeline", version: "0.8.0-exp.1" } };
        } else {
          assert.equal(request.method, "tools/call");
          answer.result = await callPipeline(request.params);
        }
      } catch (error) {
        answer.error = { code: -32603, message: error.message };
      }
      relay.stdout.write(JSON.stringify(answer) + "\n");
    });
  });
  return relay;
}

async function check(client, filter, count) {
  const start = Date.now();
  const summary = await runTestLeg(client, AbortSignal.timeout(60000), "playmode", filter, start + 60000, reporter);
  const elapsed = Date.now() - start;
  const claim = fs.existsSync(reporter.claim) ? fs.readFileSync(reporter.claim, "utf8") : null;
  results.push({ filter, elapsed, summary, claim });
  assert.equal(summary.total, count);
  assert.equal(summary.passed, count);
  assert.equal(summary.failed, 0);
  assert.equal(summary.skipped, 0);
  assert.equal(fs.existsSync(reporter.request), false);
  if (count === 0) {
    assert.equal(claim, null);
    assert.ok(elapsed < 10000);
  } else {
    assert.match(claim, /pass=1 .*token=playmode-.*mode=PlayMode/);
  }
}

let bridge;
try {
  bridge = await startBridge(flags, { spawnRelay: editorRelay });
  await withMcpSession(bridge.options, bridge.options, async (client) => {
    await check(client, "FullRingKeepsSelectedEntry", 0);
    await check(client, "MissingSerializedDocumentRecoversFromComponent", 1);
  });
  assert.equal(calls.filter((c) => c.name === "run_tests").length, 2);
} finally {
  if (bridge?.close) await bridge.close();
  fs.writeFileSync(path.join(trial, "controls.json"), JSON.stringify({ calls, results }, null, 2));
  fs.writeFileSync(path.join(trial, "done"), "");
}
