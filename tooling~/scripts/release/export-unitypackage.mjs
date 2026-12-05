/* Compatibility entry for the Node Unity fixture tools. */
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const script = fileURLToPath(new URL("./export_unitypackage.py", import.meta.url));
const tooling = fileURLToPath(new URL("../..", import.meta.url));

// The licensed runner supplies its already-installed embedded interpreter.
function runExporter(args, options) {
  const embedded = process.env.UNITYPACKAGE_EXPORT_PYTHON;
  return embedded
    ? execFileSync(embedded, [script, ...args], options)
    : execFileSync("uv", ["run", "--project", tooling, "python", script, ...args], options);
}

export function exportUnityPackage({ packageRoot, out, rootPrefix = "", cache = false }) {
  const scratch = out ? "" : fs.mkdtempSync(path.join(os.tmpdir(), "dxt-export-"));
  const destination = out || path.join(scratch, "package.unitypackage");
  try {
    const args = ["--package-root", packageRoot, "--out", destination, "--root-prefix", rootPrefix, "--json"];
    if (cache) args.push("--cache");
    const metadata = JSON.parse(runExporter(args, { encoding: "utf8", timeout: 180_000 }));
    return { ...metadata, buffer: fs.readFileSync(destination) };
  } finally {
    if (scratch) fs.rmSync(scratch, { recursive: true, force: true });
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    runExporter(process.argv.slice(2), { stdio: "inherit", timeout: 180_000 });
  } catch (error) {
    process.exitCode = error.status ?? 1;
  }
}
