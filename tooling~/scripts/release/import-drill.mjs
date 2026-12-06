// Compatibility helpers for the Node T7 consumer.
import fs from "node:fs";

const LOG_ERROR_PATTERNS = [
  /\berror CS\d+\b/u,
  /\b(?:warning|error) (?:CS8032|CS8784|CS8785|CS9057|AD0001)\b/u,
  /^Aborting batchmode/u,
  /Scripts have compiler errors/u
];

const fixtureProfiles = JSON.parse(fs.readFileSync(new URL("../../compat/fixture-packages.json", import.meta.url), "utf8"));

export function fixtureDependencies(editorVersion, required) {
  const [major, minor] = editorVersion.split(".").map(Number);
  const profile = fixtureProfiles.find(({ minimumEditor: [firstMajor, firstMinor] }) =>
    major > firstMajor || (major === firstMajor && minor >= firstMinor)
  );
  if (!profile) throw new Error(`No fixture package versions for Unity ${editorVersion}`);
  if (required === undefined) return { ...profile.dependencies };
  const dependencies = {};
  for (const id of required) {
    if (!Object.hasOwn(profile.dependencies, id)) throw new Error(`No ${id} fixture version for Unity ${editorVersion}`);
    dependencies[id] = profile.dependencies[id];
  }
  return dependencies;
}

export function scanLogForErrors(logPath) {
  if (!fs.existsSync(logPath)) {
    return ["(unity produced no log file)"];
  }
  const found = [];
  for (const line of fs.readFileSync(logPath, "utf8").split(/\r?\n/)) {
    if (LOG_ERROR_PATTERNS.some((pattern) => pattern.test(line))) {
      found.push(line);
      if (found.length >= 10) {
        break;
      }
    }
  }
  return found;
}
