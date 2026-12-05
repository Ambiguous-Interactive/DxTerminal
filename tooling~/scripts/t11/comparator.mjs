/* Baseline lookup for the Node Unity bridge. Python compares the pixels. */
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const script = fileURLToPath(new URL("./comparator.py", import.meta.url));
const project = fileURLToPath(new URL("../..", import.meta.url));

export function provenanceOf(manifest) {
  return {
    unityVersion: manifest.unityVersion,
    graphicsApi: manifest.graphicsApi,
    colorSpace: manifest.colorSpace,
    width: manifest.resolution?.width,
    height: manifest.resolution?.height,
    logicalScale: manifest.logicalScale,
    theme: manifest.theme,
    font: manifest.font
  };
}

export function environmentProvenance(environment, theme, font) {
  return provenanceOf({ ...environment, theme, font });
}

export function environmentKey(provenance) {
  const { logicalScale: scale, width, height } = provenance;
  if (!Number.isFinite(scale) || !(scale > 0)) {
    throw new Error(`environment logicalScale must be a finite positive number, got ${String(scale)}`);
  }
  if (!Number.isInteger(width) || !Number.isInteger(height)) {
    throw new Error("environment resolution must record integer width/height");
  }
  return (`${provenance.unityVersion}-${provenance.graphicsApi}-${provenance.colorSpace}-`
    + `${width}x${height}-scale${scale}`).toLowerCase().replace(/[^a-z0-9.]+/g, "-").replace(/^-+|-+$/g, "");
}

export function readBaselineIndex(store, key) {
  const file = path.join(store, key, "index.json");
  if (!fs.existsSync(file)) return null;
  const index = JSON.parse(fs.readFileSync(file, "utf8"));
  if (index === null || typeof index !== "object" || Array.isArray(index) || index.version !== 1 ||
      index.environment === null || typeof index.environment !== "object" || Array.isArray(index.environment) ||
      index.scenarios === null || typeof index.scenarios !== "object" || Array.isArray(index.scenarios)) {
    throw new Error(`baseline index ${file} is malformed`);
  }
  return index;
}

export function compareScenario(baseline, actual, expected, provenance, artifacts) {
  const input = JSON.stringify({
    baseline: baseline.toString("base64"), actual: actual.toString("base64"),
    expected, provenance, artifacts
  });
  const result = execFileSync("uv", ["run", "--project", project, "python", script], {
    input, encoding: "utf8", timeout: 120_000, stdio: ["pipe", "pipe", "pipe"]
  });
  return JSON.parse(result);
}
