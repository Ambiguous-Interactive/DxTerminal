import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { describe, it } from "node:test";
import { compareT4Baselines } from "../mcp/unity-mcp.mjs";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { readBaselineIndex } from "../t11/comparator.mjs";

const python = process.platform === "win32" ? "python" : "python3";
const codec = fileURLToPath(new URL("../t11/comparator.py", import.meta.url));

function encodePng(width, height, rgba) {
  const code = [
    "import sys",
    "from comparator import Image, encode_png",
    "sys.stdout.buffer.write(encode_png(Image(int(sys.argv[1]), int(sys.argv[2]), sys.stdin.buffer.read())))"
  ].join(";");
  return execFileSync(python, ["-c", code, String(width), String(height)], {
    cwd: path.dirname(codec), input: rgba
  });
}

function writeBaselineIndex(store, key, index) {
  fs.writeFileSync(path.join(store, key, "index.json"), JSON.stringify(index));
}

const WIDTH = 32;
const HEIGHT = 24;

/** Deterministic fixture image; `seed` shifts every channel within a byte. */
function fixtureImage(seed = 0, width = WIDTH, height = HEIGHT) {
  const data = Buffer.alloc(width * height * 4);
  for (let offset = 0; offset < data.length; offset += 4) {
    data[offset] = (offset / 4) % 256;
    data[offset + 1] = 80 + seed;
    data[offset + 2] = 160;
    data[offset + 3] = 255;
  }
  return data;
}

const manifest = (scenario, overrides = {}) => ({
  scenario,
  capturedUtc: "2026-09-22T04:00:00.0000000Z",
  complete: true,
  resolution: { width: WIDTH, height: HEIGHT },
  logicalScale: 1,
  colorSpace: "Linear",
  unityVersion: "6000.4.6f1",
  graphicsApi: "Metal",
  theme: "dark-theme",
  font: "FiraMono-Regular",
  png: `${scenario}.png`,
  metrics: {
    width: WIDTH,
    height: HEIGHT,
    distinctColors: 42,
    backgroundFraction: 0.62,
    backgroundRgb: "#1B1B1E",
    pngBytes: 0
  },
  violations: [],
  ...overrides
});

describe("compareT4Baselines", () => {
  const ENV = "6000.4.6f1-metal-linear-32x24-scale1";

  /** Seeds <repoRoot>/Tests/Runtime/Capture/Baselines~ via a promote, then runs the gate. */
  function setup(root, baselineImage) {
    const store = path.join(root, "Tests", "Runtime", "Capture", "Baselines~");
    fs.mkdirSync(store, { recursive: true });
    const environment = path.join(store, ENV);
    fs.mkdirSync(environment, { recursive: true });
    const base = manifest("CapturesSurfaceA");
    const png = encodePng(WIDTH, HEIGHT, baselineImage);
    fs.writeFileSync(path.join(environment, base.png), png);
    writeBaselineIndex(store, ENV, {
      version: 1,
      environment: { unityVersion: base.unityVersion, graphicsApi: base.graphicsApi, colorSpace: base.colorSpace,
        resolution: base.resolution, logicalScale: base.logicalScale },
      scenarios: { CapturesSurfaceA: { png: base.png, theme: base.theme, font: base.font } }
    });
    return { store };
  }

  function gate(root, store, actualImage, manifestOverrides = {}) {
    const png = encodePng(WIDTH, HEIGHT, actualImage);
    const base = manifest("CapturesSurfaceA");
    const captureManifest = {
      ...base,
      metrics: { ...base.metrics, pngBytes: png.length },
      ...manifestOverrides
    };
    const captureDir = path.join(root, "capture");
    fs.mkdirSync(captureDir, { recursive: true });
    fs.writeFileSync(path.join(captureDir, "CapturesSurfaceA.png"), png);
    const manifestPath = path.join(captureDir, "CapturesSurfaceA.manifest.json");
    fs.writeFileSync(manifestPath, JSON.stringify(captureManifest));
    const problems = [];
    compareT4Baselines(
      { repoRoot: root },
      [{ scenario: "CapturesSurfaceA", manifest: captureManifest, manifestPath }],
      problems
    );
    return problems;
  }

  it("approves a byte-identical capture and flags pixel drift with artifacts", () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "t11-gate-"));
    try {
      const { store } = setup(root, fixtureImage());
      assert.deepEqual(gate(root, store, fixtureImage()), []);

      const problems = gate(root, store, fixtureImage(9));
      assert.equal(problems.length, 1);
      assert.ok(problems[0].includes("pixels differ from the baseline"));
      assert.ok(problems[0].includes("review artifacts at"));
      assert.ok(fs.readdirSync(path.join(root, ".artifacts", "t11")).length > 0);
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("reports pending without a store or environment, and never fails there", () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "t11-gate-"));
    try {
      const png = encodePng(WIDTH, HEIGHT, fixtureImage());
      const base = manifest("CapturesSurfaceA");
      base.metrics.pngBytes = png.length;
      const problems = [];
      compareT4Baselines(
        { repoRoot: root },
        [{ scenario: "CapturesSurfaceA", manifest: base, manifestPath: path.join(root, "x.json") }],
        problems
      );
      assert.deepEqual(problems, []);

      const { store } = setup(root, fixtureImage());
      const foreign = { ...base, graphicsApi: "Vulkan" };
      const foreignProblems = [];
      compareT4Baselines(
        { repoRoot: root },
        [{ scenario: "CapturesSurfaceA", manifest: foreign, manifestPath: path.join(root, "x.json") }],
        foreignProblems
      );
      assert.deepEqual(foreignProblems, []);
      assert.ok(fs.existsSync(store));
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("fails loudly on a corrupted index instead of reading it as pending", () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "t11-gate-"));
    try {
      const { store } = setup(root, fixtureImage());
      fs.writeFileSync(path.join(store, ENV, "index.json"), "null");
      assert.ok(gate(root, store, fixtureImage())[0].includes("baseline compare failed"));

      fs.writeFileSync(path.join(store, ENV, "index.json"), "{}");
      assert.ok(gate(root, store, fixtureImage())[0].includes("baseline compare failed"));

      // Entry present but the PNG gone must fail too, not pass as pending.
      fs.rmSync(path.join(store, ENV, "CapturesSurfaceA.png"));
      assert.ok(gate(root, store, fixtureImage())[0].includes("baseline compare failed"));
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("reports pending for a scenario an existing environment has not baselined yet", () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "t11-gate-"));
    try {
      const { store } = setup(root, fixtureImage());

      // A capture of a different scenario resolving to the same environment
      // (e.g. a newly added variant hosted by the pinned store) must read
      // as pending, not as a failed compare.
      const png = encodePng(WIDTH, HEIGHT, fixtureImage());
      const base = manifest("CapturesSurfaceB");
      base.metrics.pngBytes = png.length;
      const captureDir = path.join(root, "capture-b");
      fs.mkdirSync(captureDir, { recursive: true });
      fs.writeFileSync(path.join(captureDir, "CapturesSurfaceB.png"), png);
      const manifestPath = path.join(captureDir, "CapturesSurfaceB.manifest.json");
      fs.writeFileSync(manifestPath, JSON.stringify(base));
      const problems = [];
      compareT4Baselines(
        { repoRoot: root },
        [{ scenario: "CapturesSurfaceB", manifest: base, manifestPath }],
        problems
      );
      assert.deepEqual(problems, []);

      // A corrupt entry (present but null) still fails loudly.
      const index = readBaselineIndex(store, ENV);
      index.scenarios.CapturesSurfaceB = null;
      writeBaselineIndex(store, ENV, index);
      const corrupt = [];
      compareT4Baselines(
        { repoRoot: root },
        [{ scenario: "CapturesSurfaceB", manifest: base, manifestPath }],
        corrupt
      );
      assert.equal(corrupt.length, 1);
      assert.ok(corrupt[0].includes("baseline compare failed"));
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });

  it("labels a provenance mismatch as provenance, not pixels", () => {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), "t11-gate-"));
    try {
      const { store } = setup(root, fixtureImage());
      const problems = gate(root, store, fixtureImage(), { theme: "light-theme" });
      assert.equal(problems.length, 1);
      assert.ok(problems[0].includes("baseline provenance mismatch"));
    } finally {
      fs.rmSync(root, { recursive: true, force: true });
    }
  });
});
