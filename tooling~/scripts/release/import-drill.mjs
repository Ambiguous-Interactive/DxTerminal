// Unity compatibility fixture and consumer helpers.
import { execFileSync, spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import zlib from "node:zlib";

const TAR_BLOCK = 512;
const GUID_PATTERN = /^[0-9a-f]{32}$/u;
const GUID_LINE_PATTERN = /^guid:\s*([0-9a-fA-F]{32})\b/m;
const LOG_ERROR_PATTERNS = [
  /\berror CS\d+\b/u,
  /\b(?:warning|error) (?:CS8032|CS8784|CS8785|CS9057|AD0001)\b/u,
  /^Aborting batchmode/u,
  /Scripts have compiler errors/u
];
export const SETTLE_PHASE_ENV = { DX_IMPORT_DRILL_SETTLE: "1" };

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

// Assembly names used to select UPM dependencies from the shipped asmdefs.
const SCRATCH_UPM_PACKAGES = [
  { id: "com.unity.inputsystem", provides: ["Unity.InputSystem"] },
  {
    id: "com.unity.test-framework",
    provides: ["UnityEngine.TestRunner", "UnityEditor.TestRunner"]
  }
];

/*
    Reads a ustar+gzip archive (the exporter's format) into a Map of
    `name -> { contents, isDirectory }`. Rejects pax/GNU extension headers,
    malformed size fields, duplicate names, and any typeflag other than 0/5:
    the exporter emits plain ustar, so anything else means the input is not
    an exporter artifact.
*/
export function readTar(buffer) {
  const entries = new Map();
  const tar = zlib.gunzipSync(buffer);
  let offset = 0;
  while (offset + TAR_BLOCK <= tar.length) {
    const header = tar.subarray(offset, offset + TAR_BLOCK);
    if (header.every((byte) => byte === 0)) {
      break;
    }
    const name = readTarString(header.subarray(0, 100));
    const sizeField = readTarString(header.subarray(124, 136));
    if (sizeField !== "" && !/^[0-7]{1,11}$/u.test(sizeField.trim())) {
      throw new Error(`malformed tar size field at entry ${name}`);
    }
    const size = Number.parseInt(sizeField.trim() || "0", 8);
    const typeflag = String.fromCharCode(header[156]);
    if (typeflag !== "0" && typeflag !== "5") {
      throw new Error(`unsupported tar entry type (${typeflag}) at entry ${name}`);
    }
    const prefix = readTarString(header.subarray(345, 500));
    // The exporter emits the GUID directory itself as a "5" entry whose name
    // ends in "/"; Unity's package format carries it, and it is structural.
    const fullName = (prefix ? `${prefix}/${name}` : name).replace(/\/$/u, "");
    offset += TAR_BLOCK;
    const isDirectory = typeflag === "5";
    const dataEnd = offset + size;
    if (dataEnd > tar.length) {
      throw new Error(`truncated tar entry ${fullName}`);
    }
    if (!(isDirectory && GUID_PATTERN.test(fullName))) {
      if (entries.has(fullName)) {
        throw new Error(`duplicate tar entry ${fullName}`);
      }
      entries.set(fullName, { contents: tar.subarray(offset, dataEnd), isDirectory });
    }
    offset = Math.ceil((offset + size) / TAR_BLOCK) * TAR_BLOCK;
  }
  if (offset < tar.length && tar.subarray(offset).some((byte) => byte !== 0)) {
    throw new Error(`trailing garbage after the last tar entry (byte ${offset})`);
  }
  return entries;
}

function readTarString(bytes) {
  const end = bytes.indexOf(0);
  return bytes.subarray(0, end === -1 ? bytes.length : end).toString("utf8");
}

/*
    Unity meta labels are either inline (`labels: RoslynAnalyzer`) or a
    `- item` list of any length. Returns the label set for the first
    `labels:` block, or an empty set.
*/
export function metaLabels(metaText) {
  const lines = metaText.split(/\r?\n/);
  const labels = new Set();
  for (let index = 0; index < lines.length; index += 1) {
    if (!/^labels:\s*$/u.test(lines[index]) && !/^labels:\s+\S/u.test(lines[index])) {
      continue;
    }
    const inline = /^labels:\s+(\S.*)$/u.exec(lines[index]);
    if (inline !== null) {
      labels.add(inline[1].trim());
      break;
    }
    for (index += 1; index < lines.length; index += 1) {
      const item = /^\s*-\s*(\S.*)$/u.exec(lines[index]);
      if (item === null) {
        break;
      }
      labels.add(item[1].trim());
    }
    break;
  }
  return labels;
}

/*
    Groups raw tar entries into the artifact model: one record per GUID
    directory with its pathname, meta text, and optional asset content.
    Fails closed on unknown entry shapes, missing members, duplicate GUIDs,
    GUID/meta disagreement, and pathnames escaping or mixing import roots.
*/
export function listArtifact(buffer) {
  const entries = readTar(buffer);
  const byGuid = new Map();
  const seenPathnames = new Map();
  const violations = [];

  for (const [name, entry] of entries) {
    const segments = name.split("/");
    const guid = segments[0];
    const member = segments.slice(1).join("/");
    if (segments.length !== 2 || !GUID_PATTERN.test(guid)) {
      violations.push(`unexpected archive entry: ${name}`);
      continue;
    }
    if (member !== "asset" && member !== "asset.meta" && member !== "pathname") {
      violations.push(`unexpected member ${member} in ${guid}`);
      continue;
    }
    const record = byGuid.get(guid) ?? { guid, pathname: "", metaText: "", hasAsset: false, assetText: "" };
    byGuid.set(guid, record);
    if (member === "pathname") {
      if (record.pathname !== "") {
        violations.push(`duplicate pathname entry for guid ${guid}`);
        continue;
      }
      const pathname = entry.contents.toString("utf8").trim();
      const owner = seenPathnames.get(pathname);
      if (owner !== undefined) {
        violations.push(`pathname ${pathname} is claimed by both ${owner} and ${guid}`);
        continue;
      }
      seenPathnames.set(pathname, guid);
      record.pathname = pathname;
    } else if (member === "asset.meta") {
      record.metaText = entry.contents.toString("utf8");
    } else {
      record.hasAsset = true;
      record.assetText = entry.contents.toString("utf8");
    }
  }

  for (const record of byGuid.values()) {
    if (record.pathname === "") {
      violations.push(`guid ${record.guid} has no pathname`);
      continue;
    }
    if (record.metaText === "") {
      violations.push(`guid ${record.guid} has no asset.meta`);
      continue;
    }
    if (record.pathname.includes("\\") || path.isAbsolute(record.pathname) || record.pathname.split("/").includes("..")) {
      violations.push(`unsafe pathname for guid ${record.guid}: ${record.pathname}`);
    }
    const metaGuid = GUID_LINE_PATTERN.exec(record.metaText)?.[1]?.toLowerCase();
    if (metaGuid !== record.guid) {
      violations.push(`meta guid ${metaGuid ?? "(none)"} disagrees with directory ${record.guid}`);
    }
  }

  const assets = [...byGuid.values()].sort((left, right) =>
    left.pathname < right.pathname ? -1 : left.pathname > right.pathname ? 1 : 0
  );

  let root = null;
  if (assets.length === 0) {
    violations.push("archive carries no GUID directories");
  } else {
    root = commonRoot(assets.map((asset) => asset.pathname));
    if (root === null) {
      violations.push("pathnames do not share one import root");
    }
  }

  if (violations.length > 0) {
    throw new Error(`artifact invariant violations:\n  - ${violations.join("\n  - ")}`);
  }
  const model = {
    root,
    packageIdentity: packageIdentity(assets, root),
    assets: assets.map((asset) => ({
      guid: asset.guid,
      pathname: asset.pathname,
      isFolder: !asset.hasAsset,
      metaText: asset.metaText,
      asmdefSource: asset.pathname.endsWith(".asmdef") ? asset.assetText : undefined
    }))
  };
  model.scratchDependencies = scratchDependencies(model);
  return model;
}

function packageIdentity(assets, root) {
  const packageAsset = assets.find((asset) => asset.pathname === `${root}/package.json`);
  if (packageAsset === undefined || !packageAsset.hasAsset) {
    return null;
  }
  try {
    const source = JSON.parse(packageAsset.assetText);
    if (typeof source.name !== "string" || typeof source.version !== "string") {
      return null;
    }
    return { name: source.name, version: source.version };
  } catch {
    return null;
  }
}

function commonRoot(pathnames) {
  if (pathnames.length === 0) {
    return null;
  }
  const first = pathnames[0].split("/");
  if (first.length < 2) {
    return null;
  }
  const root = `${first[0]}/${first[1]}`;
  for (const pathname of pathnames) {
    if (!pathname.startsWith(`${root}/`) && pathname !== root) {
      return null;
    }
  }
  return root;
}

/*
    Derives the UPM packages the scratch manifest needs: every assembly an
    artifact asmdef references must either be another artifact asmdef or be
    provided by a SCRATCH_UPM_PACKAGES entry; defineConstraints count
    UNITY_INCLUDE_TESTS against the test framework. Fail-closed: an
    unsatisfiable reference makes the drill refuse to scaffold.
*/
function scratchDependencies(artifact) {
  const violations = [];
  const asmdefs = [];
  for (const asset of artifact.assets) {
    if (asset.pathname.endsWith(".asmdef")) {
      try {
        asmdefs.push(JSON.parse(asset.asmdefSource ?? ""));
      } catch {
        violations.push(`unreadable asmdef: ${asset.pathname}`);
      }
    }
  }
  const localAssemblies = new Set(asmdefs.map((asmdef) => asmdef.name).filter((name) => typeof name === "string"));
  const versions = fixtureDependencies("2021.3");
  const dependencies = {};
  const providerFor = (assemblyName) =>
    SCRATCH_UPM_PACKAGES.find((entry) => entry.provides.includes(assemblyName));
  for (const asmdef of asmdefs) {
    if (!Array.isArray(asmdef.references)) {
      if (asmdef.references !== undefined) {
        violations.push(`asmdef ${asmdef.name ?? "?"} has malformed references`);
      }
      continue;
    }
    for (const reference of asmdef.references) {
      if (localAssemblies.has(reference)) {
        continue;
      }
      const provider = providerFor(reference);
      if (provider === undefined) {
        violations.push(`asmdef ${asmdef.name ?? "?"} references unknown assembly ${reference}`);
        continue;
      }
      dependencies[provider.id] = versions[provider.id];
    }
    if ((asmdef.defineConstraints ?? []).includes("UNITY_INCLUDE_TESTS")) {
      const provider = SCRATCH_UPM_PACKAGES.find((entry) => entry.id === "com.unity.test-framework");
      dependencies[provider.id] = versions[provider.id];
    }
  }
  if (violations.length > 0) {
    throw new Error(`artifact asmdef dependencies cannot be satisfied:\n  - ${violations.join("\n  - ")}`);
  }
  return dependencies;
}

/*
    Builds the batch-mode settle driver written into the scratch project.
    Deterministic content with no artifact path: the artifact travels as the
    CLI -importPackage argument in phase 1. This driver runs in both phases
    (the script exists in the project from the start), but it only subscribes
    when the settle-phase environment is present, so it can never quit during
    or before the import. Phase 2 waits out the import-triggered compilation
    (domain reload included - [InitializeOnLoad] re-subscribes after the
    reload), then exits: 0 settled, 3 idle past the deadline. The deadline is
    checked only while the pipeline is idle, so a long compile is never
    aborted by it; the drill's outer process timeout bounds that wait.
*/
export function buildImportDriver() {
  return `/*
    Generated by tooling~/scripts/release/import-drill.mjs - do not edit.
    Batch-mode settle driver: waits for the import-triggered compilation to
    finish, then exits with a code the drill gates on (0 settled, 3 gave up).
    Runs in a scratch project under -batchmode, so no dialog can block an
    editor main thread. Inert unless DX_IMPORT_DRILL_SETTLE is set, so the
    import phase can never be quit by this driver.
*/
using System;
using UnityEditor;
using UnityEngine;

[InitializeOnLoad]
public static class DxTerminalImportDrill
{
    static DxTerminalImportDrill()
    {
        if (Environment.GetEnvironmentVariable("DX_IMPORT_DRILL_SETTLE") == "1")
        {
            EditorApplication.update += WaitForImportAndCompile;
        }
    }

    private static void WaitForImportAndCompile()
    {
        if (_start == default)
        {
            _start = DateTime.UtcNow;
        }
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            return;
        }
        double elapsedSeconds = (DateTime.UtcNow - _start).TotalSeconds;
        if (elapsedSeconds > 120.0)
        {
            Debug.Log("[import-drill] idle past the settle deadline, exiting");
            EditorApplication.Exit(3);
            return;
        }
        if (elapsedSeconds < 3.0)
        {
            return;
        }
        Debug.Log("[import-drill] import and compile settled");
        EditorApplication.update -= WaitForImportAndCompile;
        EditorApplication.Exit(0);
    }

    private static DateTime _start;
}
`;
}

/*
    Shapes the two Unity invocations. Phase 1 imports the artifact through
    Unity's documented CLI argument (batch-mode AssetDatabase.ImportPackage
    silently drops the whole package when any pathname targets Packages/ -
    measured on 6000.4.6f1, see the header note). Phase 2 waits out the
    import-triggered compilation.
*/
export function importUnityArgs(projectDir, artifactPath, logPath) {
  return [
    "-batchmode",
    "-nographics",
    "-quit",
    "-projectPath",
    projectDir,
    "-importPackage",
    artifactPath,
    "-logFile",
    logPath
  ];
}

export function settleUnityArgs(projectDir, logPath) {
  return [
    "-batchmode",
    "-nographics",
    "-executeMethod",
    "DxTerminalImportDrill.WaitForImportAndCompile",
    "-projectPath",
    projectDir,
    "-logFile",
    logPath
  ];
}

/*
    Scaffolds the throwaway project: version file (probed from the same
    editor binary), a manifest carrying the artifact's UPM dependencies (the
    import itself brings the package in as embedded content under
    Packages/<name>), and the import driver.
*/
export function scaffoldProject(projectDir, editorVersion, dependencies) {
  if (!/^[0-9a-zA-Z][0-9a-zA-Z.\-_]*$/u.test(editorVersion)) {
    throw new Error(`implausible editor version: ${editorVersion}`);
  }
  fs.mkdirSync(path.join(projectDir, "ProjectSettings"), { recursive: true });
  fs.mkdirSync(path.join(projectDir, "Packages"), { recursive: true });
  fs.mkdirSync(path.join(projectDir, "Assets", "Editor"), { recursive: true });
  fs.writeFileSync(
    path.join(projectDir, "ProjectSettings", "ProjectVersion.txt"),
    `m_EditorVersion: ${editorVersion}\n`
  );
  fs.writeFileSync(
    path.join(projectDir, "Packages", "manifest.json"),
    `${JSON.stringify({ dependencies }, null, 2)}\n`
  );
  fs.writeFileSync(path.join(projectDir, "Assets", "Editor", "DxTerminalImportDrill.cs"), buildImportDriver());
}

const ASSEMBLY_NAME_PATTERN = /^[A-Za-z0-9._-]+$/u;
// Unity predefines these; an artifact asmdef reusing one would make the
// compiled-DLL check pass off the scratch project's own driver assembly.
const RESERVED_ASSEMBLY_NAMES = new Set(["Assembly-CSharp", "Assembly-CSharp-Editor", "Assembly-CSharp-firstpass"]);

export function metadataMatches(relative, expected, actual) {
  if (actual === expected) return true;
  // Older editors expand GUID-only script metas with these measured defaults.
  const header = expected.replace(/[\r\n]+$/, "");
  if (!relative.endsWith(".cs.meta") || !/^fileFormatVersion: 2\r?\nguid: [0-9a-fA-F]{32}$/.test(header)) return false;
  const defaults = "\nMonoImporter:\n  externalObjects: {}\n  serializedVersion: 2\n" +
    "  defaultReferences: []\n  executionOrder: 0\n  icon: {instanceID: 0}\n" +
    "  userData: \n  assetBundleName: \n  assetBundleVariant: \n";
  return actual.replaceAll("\r\n", "\n") === header.replaceAll("\r\n", "\n") + defaults;
}

/*
    Post-import validation. Purely file-system based against the artifact
    model; returns { failures, checks } and never throws for a failed check
    (failures carry the messages).
*/
export function validateImportedProject(projectDir, artifact) {
  const failures = [];
  const checks = [];
  const check = (name, ok, detail = "") => {
    checks.push({ name, ok, detail });
    if (!ok) {
      failures.push(`${name}${detail === "" ? "" : `: ${detail}`}`);
    }
  };

  const asmdefPaths = [];
  const analyzerPaths = [];
  for (const asset of artifact.assets) {
    const importedPath = path.join(projectDir, asset.pathname);
    const stat = fs.statSync(importedPath, { throwIfNoEntry: false });
    if (asset.isFolder) {
      check(`folder exists ${asset.pathname}`, stat?.isDirectory() === true);
    } else {
      check(`file exists ${asset.pathname}`, stat?.isFile() === true);
    }
    const importedMetaPath = `${importedPath}.meta`;
    const importedMeta = fs.existsSync(importedMetaPath)
      ? fs.readFileSync(importedMetaPath, "utf8")
      : null;
    check(`meta exists ${asset.pathname}.meta`, importedMeta !== null);
    if (importedMeta !== null) {
      const metaMatches = metadataMatches(`${asset.pathname}.meta`, asset.metaText, importedMeta);
      check(`meta content matches ${asset.pathname}`, metaMatches, metaMatches && importedMeta !== asset.metaText ? "Unity default MonoImporter expansion" : "");
      const importedGuid = GUID_LINE_PATTERN.exec(importedMeta)?.[1]?.toLowerCase();
      check(
        `meta guid matches ${asset.pathname}`,
        importedGuid === asset.guid,
        `${importedGuid ?? "(none)"} != ${asset.guid}`
      );
    }
    if (asset.pathname.endsWith(".asmdef")) {
      asmdefPaths.push(asset.pathname);
    }
    if (asset.pathname.endsWith(".dll") && asset.pathname.includes("/Analyzers/")) {
      analyzerPaths.push({ assetPath: asset.pathname, importedMeta });
    }
  }

  for (const { assetPath, importedMeta } of analyzerPaths) {
    check(
      `analyzer label survives ${assetPath}`,
      importedMeta !== null && metaLabels(importedMeta).has("RoslynAnalyzer")
    );
  }

  check("artifact carries at least one asmdef", asmdefPaths.length > 0);
  for (const asmdefPath of asmdefPaths) {
    let assemblyName = null;
    try {
      const source = fs.readFileSync(path.join(projectDir, asmdefPath), "utf8");
      assemblyName = JSON.parse(source).name;
    } catch {
      assemblyName = null;
    }
    check(
      `asmdef parses ${asmdefPath}`,
      typeof assemblyName === "string" && assemblyName.length > 0
    );
    const safeName =
      typeof assemblyName === "string" &&
      ASSEMBLY_NAME_PATTERN.test(assemblyName) &&
      !RESERVED_ASSEMBLY_NAMES.has(assemblyName);
    check(
      `asmdef name is a safe assembly name ${asmdefPath}`,
      safeName,
      typeof assemblyName === "string" ? assemblyName : "(unreadable)"
    );
    if (safeName) {
      const compiled = path.join(projectDir, "Library", "ScriptAssemblies", `${assemblyName}.dll`);
      check(
        `compiled assembly exists ${assemblyName}.dll`,
        fs.statSync(compiled, { throwIfNoEntry: false })?.isFile() === true
      );
    }
  }

  return { failures, checks };
}

/*
    Probes the editor version with `<unity> -version` (no project, no license
    surface). The first stdout line shaped like a Unity version wins, so
    banner noise does not fail the probe. Injectable; tests stub this.
*/
export function probeEditorVersion(unityPath, versionArgs = ["-version"]) {
  const stdout = execFileSync(unityPath, versionArgs, { encoding: "utf8", timeout: 60_000 });
  for (const line of stdout.split(/\r?\n/)) {
    if (/^\d{4,}\.\d[\w.\-]*$/u.test(line.trim())) {
      return line.trim();
    }
  }
  throw new Error(`<unity> -version printed no plausible version for ${unityPath}: ${stdout.trim().slice(0, 200)}`);
}

export function runUnityProcess(unityPath, args, logPath, timeoutMs, extraEnv = {}) {
  return new Promise((resolve) => {
    const child = spawn(unityPath, args, {
      env: { ...process.env, ...extraEnv },
      stdio: ["ignore", "ignore", "ignore"]
    });
    let settled = false;
    const timers = new Set();
    const clearTimers = () => {
      for (const timer of timers) {
        clearTimeout(timer);
      }
    };
    const finish = (result) => {
      if (settled) {
        return;
      }
      settled = true;
      resolve(result);
    };
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      child.kill();
      // SIGTERM can be ignored; make sure the editor dies even if it hangs.
      timers.add(
        setTimeout(() => {
          if (child.exitCode === null && child.signalCode === null) {
            child.kill("SIGKILL");
          }
        }, 10_000)
      );
    }, timeoutMs);
    timers.add(timer);
    child.on("close", (code, signal) => {
      clearTimers();
      finish({ timedOut, code, signal });
    });
    child.on("error", (error) => {
      clearTimers();
      finish({ timedOut: false, code: null, signal: null, spawnError: error.message });
    });
  });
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
