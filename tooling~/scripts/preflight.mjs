/*
    Runs all Unity-free local gates concurrently. Commands match CI without
    npm wrapper startup. Successful checks cache their declared inputs;
    external-runtime integration tests always run. --only=name1,name2 runs
    just those gates; --skip=name1,name2 runs everything but them.

    Usage: node tooling~/scripts/preflight.mjs [--only=a,b] [--skip=a,b] [--no-cache]
    Exit 1 on a failed check, an empty selection, or an unknown name.
    Shell commands resolve Windows shims the same way CI does.
*/
import { spawn } from "node:child_process";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { createCacheContext, createCacheKeyComputer, isCacheableCheck, readCacheEntry, writeCacheEntry } from "./preflight-cache.mjs";

const REPO_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..");

/*
    The node suite (CI's `npm --prefix tooling~ test` glob pair) split into
    two gates with honest per-file input enumeration (#307). CI keeps the
    full globs, so coverage does not move; locally a C# edit skips the
    tooling-keyed half and a tooling-only edit skips the tree-keyed half.
    Assignment rule: a file whose read surface reaches outside tooling~
    goes in the tree-keyed half - worst case it re-runs, and a stale pass
    is the hazard that matters.
 */
export const NODE_TEST_SPLITS = {
  /*
      Inputs ⊆ tooling~ ∪ .github/workflows ∪ .llm: the mcp tests drive
      unity-mcp.mjs against temp trees, the release/versioning/t11/lint
      tests import scripts under tooling~ and point linter roots at temp
      fixtures, publish-release/docs-pages/generator-workflow read workflow
      YAML, and python-entries runs the typed-python linters over the live
      .llm tree through uv. Keys: tooling~ (scripts, fixtures, manifest),
      the workflow files, .llm, the bash shim two members execute snippets
      with, the uv runtime python-entries resolves through, the installed
      dependency bytes the mcp tests load the SDK from, and the npm
      config the exporter members pack their fixtures under.
   */
  "node-tests-tooling": [
    "tooling~/scripts/mcp/__tests__/bridge-port.test.mjs",
    "tooling~/scripts/mcp/__tests__/client-configs.test.mjs",
    "tooling~/scripts/mcp/__tests__/dotenv.test.mjs",
    "tooling~/scripts/mcp/__tests__/env-and-capture.test.mjs",
    "tooling~/scripts/mcp/__tests__/ports.test.mjs",
    "tooling~/scripts/mcp/__tests__/tests-command.test.mjs",
    "tooling~/scripts/tests/docs-pages.test.mjs",
    "tooling~/scripts/tests/export-unitypackage.test.mjs",
    "tooling~/scripts/tests/export-unitypackage-cache.test.mjs",
    "tooling~/scripts/tests/generator-workflow.test.mjs",
    "tooling~/scripts/tests/import-drill.test.mjs",
    "tooling~/scripts/tests/lint-comparison-direction.test.mjs",
    "tooling~/scripts/tests/lint-out-param-discipline.test.mjs",
    "tooling~/scripts/tests/prepare-release.test.mjs",
    "tooling~/scripts/tests/publish-release.test.mjs",
    "tooling~/scripts/tests/python-entries.test.mjs",
    "tooling~/scripts/tests/t11-comparator.test.mjs",
    "tooling~/scripts/tests/t11-commands.test.mjs",
    "tooling~/scripts/tests/t4-capture.test.mjs",
    "tooling~/scripts/tests/t7-consumer-drill.test.mjs",
    "tooling~/scripts/tests/versioning.test.mjs"
  ],
  /*
      Inputs reach the live root trees: the lint sweeps and display-text
      walk Runtime/Editor/Tests/Generator~/Packs/Styles/Samples~, t13 and
      export-unitypackage-real read the packaged allowlist plus the mcp
      capture sources, analyzer-placement hunts stray payload copies from
      the repo root down (Media/ and progress/ included), and
      preflight.test reads .config and tooling~/compat. Keys: every walked
      root plus the tooling~ scripts those members import, and both suite
      directories - their bytes are the gate's own inputs, and the
      completeness pin that fails on an unassigned new suite file lives in
      preflight.test.mjs, so a file added to either half re-runs this gate
      and fails loudly. Stated coin: a NEW repo-root entry the stray hunt
      walks - a loose file named exactly like an analyzer payload, or a
      whole new root-level directory - defeats the key until the next
      keyed edit.
   */
  "node-tests-csharp": [
    "tooling~/scripts/tests/analyzer-placement.test.mjs",
    "tooling~/scripts/tests/display-text.test.mjs",
    "tooling~/scripts/tests/export-unitypackage-real.test.mjs",
    "tooling~/scripts/tests/lint-member-ordering.test.mjs",
    "tooling~/scripts/tests/preflight.test.mjs",
    "tooling~/scripts/tests/t13-compatibility-fixtures.test.mjs"
  ]
};

/** The default gate set. Names are stable identifiers used by --skip. */
export function buildChecks() {
  const pythonCommand = process.platform === "win32" ? "python" : "python3";
  const nodeTestsCheck = (name, cachePaths, extra = {}) => ({
    name,
    command: `node --test ${NODE_TEST_SPLITS[name].map((file) => `"${file}"`).join(" ")}`,
    cacheRuntimeEnvironment: true,
    cachePaths,
    ...extra
  });
  const csharpCheck = (name, command, script, roots, cacheEnvironment) => ({
    name,
    command,
    cacheEnvironment,
    cacheRuntimeEnvironment: true,
    /*
        Generator~'s obj/bin are build outputs the linters never read as
        inputs; keying them made every first key pay a 3 s content walk
        (now stat signatures) and invalidated linter keys on every local
        generator build.
     */
    cacheExcludes: [
      "Generator~/WallstopStudios.DxCommandTerminal.Analyzers/obj",
      "Generator~/WallstopStudios.DxCommandTerminal.Analyzers/bin",
      "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators/obj",
      "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators/bin",
      "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests/obj",
      "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests/bin"
    ],
    cachePaths: [
      ...roots,
      `tooling~/scripts/${script}`,
      "tooling~/scripts/lint-comparison-direction.mjs"
    ]
  });
  return [
    nodeTestsCheck(
      "node-tests-tooling",
      ["tooling~", ".github/workflows", ".llm"],
      {
        /*
            python-entries resolves the typed-python linters through uv,
            and publish-release/generator-workflow execute workflow
            snippets through bash - both runtimes join the key the same
            way npm and git do for the checks that spawn them. The mcp
            tests import unity-mcp.mjs, which loads the MCP SDK from
            tooling~/node_modules (or the baked /opt/dxt-mcp tree), so
            the installed dependency bytes join the key too, and the
            export-unitypackage members spawn npm pack against their
            fixture roots, so the npm config joins it the way
            package-validate keys its own npm pack.

            Stated coin: the uv venv (tooling~/.venv, uv.lock - both
            git-ignored) is keyed only through the uv release here; uv
            run re-syncs the venv from the tracked pyproject before
            executing, so a recreated or drifted venv heals at run time
            instead of moving this key. The npm that packs the exporter
            fixtures is keyed through its install bytes under
            tooling~/node_modules (cacheDependencies) and its config, not
            through a resolved-executable walk - a global npm outside the
            workspace is the same documented coin the exporter's own
            artifact cache states, and a node upgrade carries its npm
            behind the always-keyed node version.
         */
        cacheUv: true,
        cacheBash: true,
        cacheDependencies: true,
        cacheNpmConfig: true
      }
    ),
    nodeTestsCheck(
      "node-tests-csharp",
      [
        "Runtime",
        "Editor",
        "Tests",
        "Generator~",
        "Packs",
        "Styles",
        "Fonts",
        "Samples~",
        "Media",
        "progress",
        "package.json",
        "package.json.meta",
        "CHANGELOG.md",
        "CHANGELOG.md.meta",
        "LICENSE",
        "LICENSE.meta",
        "README.md",
        "README.md.meta",
        ".config",
        ".npmignore",
        ".gitignore",
        "tooling~/compat",
        "tooling~/scripts/release",
        "tooling~/scripts/t13",
        "tooling~/scripts/tests",
        "tooling~/scripts/mcp/__tests__",
        "tooling~/scripts/preflight.mjs",
        "tooling~/scripts/preflight-cache.mjs",
        "tooling~/scripts/lint-comparison-direction.mjs",
        "tooling~/scripts/lint-member-ordering.mjs",
        "tooling~/scripts/lib",
        "tooling~/scripts/mcp/DxTerminalStateCapture.cs.txt",
        "tooling~/scripts/mcp/DxTerminalTestRunReporter.cs.txt"
      ],
      {
        // export-unitypackage-real spawns npm pack over the packaged
        // allowlist; key the npm bytes and config through the workspace
        // install (the cheap dependencies fold), not an executable walk.
        cacheDependencies: true,
        cacheNpmConfig: true
      }
    ),
    {
      /*
          The player-tooling python suites CI runs in tooling-tests.yml,
          in CI's order. One interpreter for the suites (CI keeps one
          discover step each): measured 4.1 s -> 1.0 s standalone here, more
          saved under preflight's parallel load. unittest aggregates the
          module list without failing between suites, and any suite failure
          still fails the gate's exit code. The cwd option hosts the suites'
          own directory; a shell `cd` would make this gate the only one
          parsing a tilde path through cmd.exe on Windows.

          Cached: the suite files (the whole tests directory - worst case a
          new suite file re-runs this gate, a stale pass is the hazard that
          matters), the modules they exercise (.devcontainer for the OpenCode
          verifier, tooling~/scripts/t13 for the player tooling, the
          tooling~/compat/player-smoke fixture sources the player suites
          install through install_fixtures), and the python runtime join the
          key. The theme suite also reads shipped USS and the Editor token list.
          The ambient PATH folds in through the runtime
          environment the way it does for every cached gate (the
          delegator-style resolutions happen inside the suite). Stated
          limits: only the player fixtures and fixture package pins are keyed, not all of
          tooling~/compat - the sibling obj/bin trees are build outputs the
          suites never read; and the player suites' no-repo-read property
          for run_leg rests on their subprocess mocks, so a suite change
          that un-mocks a git-backed helper needs its read surface re-
          proven before this key can trust it again.
       */
      name: "python-tests",
      cwd: "tooling~/scripts/tests",
      command: `${pythonCommand} -m unittest test_ci_merge_gate test_docs_build test_t11_check test_lint_blocking_waits test_lint_braced_bodies test_lint_docs_catalog test_lint_exception_tostring test_lint_linq_production test_lint_minimal_comments test_lint_multiline_comments test_lint_pr_copy test_lint_string_equality test_lint_theme_palette_tokens test_lint_unity_null_patterns test_verify_opencode test_player_smoke test_player_readiness test_webgl_player test_package_unity test_validate_package_contents`,
      cachePython: true,
      cacheGit: true,
      cacheGitConfig: true,
      cacheNpm: true,
      cacheNpmConfig: true,
      cacheRuntimeEnvironment: true,
      cachePaths: [".devcontainer", ".github/workflows", "tooling~/scripts/t13", "tooling~/scripts/unity", "tooling~/scripts/tests", "tooling~/docs/build.py", "tooling~/scripts/release/validate_package_contents.py", "tooling~/scripts/ci_merge_gate.py", "tooling~/scripts/csharp_production_scan.py", "tooling~/scripts/lint_blocking_waits.py", "tooling~/scripts/lint_braced_bodies.py", "tooling~/scripts/lint_docs_catalog.py", "tooling~/scripts/lint_exception_tostring.py", "tooling~/scripts/t11/check.py", "tooling~/scripts/t11/scenario-catalog.json", "tooling~/scripts/t11/scenario-registry.json", "tooling~/scripts/lint_linq_production.py", "tooling~/scripts/lint_minimal_comments.py", "tooling~/scripts/lint_multiline_comments.py", "tooling~/scripts/lint_pr_copy.py", "tooling~/scripts/lint_string_equality.py", "tooling~/scripts/lint_theme_palette_tokens.py", "tooling~/scripts/lint_unity_null_patterns.py", "Styles", "Editor/Helper/TerminalThemeStyleSheetHelper.cs", "tooling~/compat/player-smoke", "tooling~/compat/fixture-packages.json"]
    },
    {
      /*
          CI's ubuntu-only devcontainer contract step: the typed ports of
          the retired test-devcontainer.sh and test-ai-backends.sh
          (issue #220). The suites drive the real .devcontainer scripts
          through /bin/bash with stubbed CLIs, so they skip themselves on
          Windows exactly where CI gates the step to one leg. Keys: the
          whole .devcontainer directory (every script and baked config the
          suites read or copy), both suite files, bash, and the python
          runtime. Stated coin: a new suite helper imported from the tests
          directory without touching either suite file ages a cached pass
          until the next keyed edit - the sibling python-tests gate keys
          the whole tests directory instead and pays that over-invalidation
          on every suite edit.
       */
      name: "devcontainer-contract",
      cwd: "tooling~/scripts/tests",
      command: `${pythonCommand} -m unittest test_devcontainer test_ai_backends`,
      cachePython: true,
      cacheBash: true,
      cacheRuntimeEnvironment: true,
      cachePaths: [
        ".devcontainer",
        "tooling~/scripts/tests/test_devcontainer.py",
        "tooling~/scripts/tests/test_ai_backends.py"
      ]
    },
    {
      name: "t11-check",
      command: "uv run --project tooling~ python tooling~/scripts/t11/check.py",
      cachePython: true,
      cacheUv: true,
      cacheRuntimeEnvironment: true,
      cachePaths: [
        "Tests/Runtime/Capture/Baselines~",
        "tooling~/scripts/t11/check.py",
        "tooling~/scripts/t11/scenario-registry.json",
        "tooling~/pyproject.toml"
      ]
    },
    {
      name: "package-validate",
      command: "uv run --project tooling~ python tooling~/scripts/release/validate_package_contents.py",
      cacheGitTracked: true,
      cacheGit: true,
      cacheUv: true,
      cachePython: true,
      cacheNpm: true,
      cacheRuntimeEnvironment: true,
      cacheNpmConfig: true,
      cacheGitConfig: true,
      cachePaths: [
        "Runtime",
        "Editor",
        "Packs",
        "Styles",
        "Fonts",
        "Samples~",
        "package.json",
        "README.md",
        "LICENSE",
        "CHANGELOG.md",
        "package.json.meta",
        "Runtime.meta",
        "Editor.meta",
        "Packs.meta",
        "Styles.meta",
        "Fonts.meta",
        "README.md.meta",
        "LICENSE.meta",
        "CHANGELOG.md.meta",
        ".gitignore",
        ".npmignore",
        ".npmrc",
        "tooling~/scripts/release/validate_package_contents.py",
        "tooling~/pyproject.toml",
        "tooling~/package.json"
      ]
    },
    {
      name: "docs-guides",
      command: "uv run --project tooling~ python tooling~/docs/build.py --guides-only",
      cacheUv: true,
      cachePython: true,
      cacheRuntimeEnvironment: true,
      cacheDotnet: true,
      cacheDotnetTool: true,
      cacheDocsApi: true,
      cachePaths: [
        "global.json",
        "Documentation~",
        "Samples~/TerminalCommands",
        "Tests/Runtime/Capture/Baselines~",
        "tooling~/docs/build.py",
        "tooling~/docs/docfx.json",
        "tooling~/docs/toc.yml",
        "tooling~/scripts/t11/scenario-catalog.json",
        "tooling~/scripts/t11/scenario-registry.json",
        ".config/dotnet-tools.json",
        "tooling~/pyproject.toml"
      ]
    },
    // The compatibility compiles use the licensed runner's 2021.3 installation.
    // This execution host only uses repository-owned stand-ins.
    {
      name: "editor-run",
      command:
        "dotnet build tooling~/compat/testhost/testhost.csproj -c Release --nologo "
          + "&& dotnet run --project tooling~/compat/testhost -c Release --no-build -- --noresult",
      cacheDotnet: true,
      cacheRuntimeEnvironment: true,
      cachePaths: [
        "global.json",
        "Runtime",
        "Tests/Editor",
        "Styles/Themes/DxThemes.uss",
        "Generator~",
        "tooling~/compat/testhost"
      ],
      cacheExcludes: [
        "Runtime/Analyzers",
        "tooling~/compat/testhost/obj",
        "tooling~/compat/testhost/bin",
        "tooling~/compat/testhost/TestResult.xml",
        "Generator~/WallstopStudios.DxCommandTerminal.Analyzers/obj",
        "Generator~/WallstopStudios.DxCommandTerminal.Analyzers/bin",
        "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators/obj",
        "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators/bin",
        "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests"
      ]
    },
    {
      name: "lint-braced-bodies",
      command: "uv run --project tooling~ python tooling~/scripts/lint_braced_bodies.py",
      // The linter owns its roots, and the environment can point outside the repo.
      cache: false
    },
    csharpCheck(
      "lint-comparison-direction",
      "node tooling~/scripts/lint-comparison-direction.mjs",
      "lint-comparison-direction.mjs",
      ["Runtime", "Editor", "Tests", "Generator~"],
      ["COMPARISON_DIRECTION_ROOTS"]
    ),
    csharpCheck(
      "lint-member-ordering",
      "node tooling~/scripts/lint-member-ordering.mjs",
      "lint-member-ordering.mjs",
      ["Runtime", "Editor", "Tests", "Samples~", "Generator~"],
      ["NESTED_TYPE_PLACEMENT_ROOTS"]
    ),
    {
      name: "lint-multiline-comments",
      command: "uv run --project tooling~ python tooling~/scripts/lint_multiline_comments.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    {
      name: "lint-minimal-comments",
      command: "uv run --project tooling~ python tooling~/scripts/lint_minimal_comments.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    {
      name: "lint-linq-production",
      command: "uv run --project tooling~ python tooling~/scripts/lint_linq_production.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    {
      name: "lint-exception-tostring",
      command: "uv run --project tooling~ python tooling~/scripts/lint_exception_tostring.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    {
      name: "lint-blocking-waits",
      command: "uv run --project tooling~ python tooling~/scripts/lint_blocking_waits.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    {
      name: "lint-string-equality",
      command: "uv run --project tooling~ python tooling~/scripts/lint_string_equality.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    csharpCheck(
      "lint-out-param-discipline",
      "node tooling~/scripts/lint-out-param-discipline.mjs",
      "lint-out-param-discipline.mjs",
      ["Runtime", "Editor", "Tests", "Samples~", "Generator~"],
      ["OUT_PARAM_DISCIPLINE_ROOTS"]
    ),
    {
      name: "lint-unity-null-patterns",
      command: "uv run --project tooling~ python tooling~/scripts/lint_unity_null_patterns.py",
      // The scan includes ignored files and supports roots outside the repository.
      cache: false
    },
    {
      name: "lint-theme-palette-tokens",
      command: "uv run --project tooling~ python tooling~/scripts/lint_theme_palette_tokens.py",
      // Overrides can name files outside the declared cache inputs.
      cache: !process.env.THEME_TOKEN_ROOTS,
      cacheRuntimeEnvironment: true,
      cachePython: true,
      cacheUv: true,
      cachePaths: ["Styles/Themes", "Styles/BaseStyles.uss", "Styles/LegacyColors.uss", "tooling~/scripts/lint_theme_palette_tokens.py", "tooling~/pyproject.toml"]
    },
    {
      /*
          Keys the tracked markdown files it formats (index listing, not the
          whole snapshot: a C# edit must not re-run the markdown gate - the
          local mirror of CI's trigger diet) plus the formatter's own inputs:
          both config files prettier resolves (.prettierrc.json and
          .editorconfig) and the node_modules tree prettier runs from.
       */
      name: "lint-md-format",
      command: "uv run --project tooling~ python tooling~/scripts/lint_md_format.py",
      cacheGit: true,
      cacheGitConfig: true,
      cacheUv: true,
      cachePython: true,
      cacheTrackedPaths: ["*.md", ":!.llm/skills/index.md", ".prettierrc.json", ".editorconfig"],
      cacheDependencies: true,
      cacheRuntimeEnvironment: true,
      cachePaths: ["tooling~/scripts/lint_md_format.py", "tooling~/pyproject.toml", ".prettierrc.json", ".editorconfig"]
    },
    {
      name: "lint-docs-catalog",
      command: "uv run --project tooling~ python tooling~/scripts/lint_docs_catalog.py",
      cacheUv: true,
      cachePython: true,
      cacheRuntimeEnvironment: true,
      cacheDocsApi: true,
      cacheEnvironment: ["DOCS_CATALOG", "DOCS_GUIDES_DIR", "DOCS_SAMPLES_DIR", "DOCS_BASELINES_DIR", "DOCS_API_DIR"],
      cachePaths: [
        "Documentation~",
        "Samples~",
        "Tests/Runtime/Capture/Baselines~",
        "tooling~/scripts/t11",
        "tooling~/scripts/lint_docs_catalog.py",
        "tooling~/pyproject.toml"
      ]
    }
  ];
}

const OUTPUT_TAIL_LINES = 40;
const CHECK_TIMEOUT_MS = 5 * 60 * 1000;

/** Keeps the last `maxLines` lines of a check's output for failure reports. */
function tailLines(text, maxLines = OUTPUT_TAIL_LINES) {
  const lines = text.split(/\r?\n/).filter((line) => line.length > 0);
  const tail = lines.slice(-maxLines);
  const trimmed = tail.length < lines.length ? `... (${lines.length - tail.length} earlier lines trimmed)\n` : "";
  return trimmed + tail.join("\n");
}

/**
 * Runs every check concurrently and resolves once all exits are collected;
 * never rejects for a check's non-zero exit (that is a result, not a crash).
 * A check exceeding CHECK_TIMEOUT_MS is killed and reported as failed so a
 * hung gate cannot hang the run.
 */
export function runChecks(checks, { onSettled = () => {} } = {}) {
  return Promise.all(
    checks.map((check) => runOne(check).then((result) => {
      onSettled(result);
      return result;
    }))
  );
}

function runOne(check) {
  return new Promise((resolve) => {
    const startedAt = Date.now();
    const child = spawn(check.command, {
      shell: true,
      cwd: check.cwd ? path.resolve(REPO_ROOT, check.cwd) : REPO_ROOT,
      stdio: ["ignore", "pipe", "pipe"]
    });
    let output = "";
    let timedOut = false;
    const capture = (chunk) => {
      output += chunk;
    };
    const timer = setTimeout(() => {
      timedOut = true;
      output += `\n[preflight] check exceeded ${CHECK_TIMEOUT_MS / 1000}s; killed`;
      child.kill("SIGKILL");
    }, CHECK_TIMEOUT_MS);
    child.stdout.on("data", capture);
    child.stderr.on("data", capture);
    child.on("error", (error) => {
      output += `\n[preflight] failed to spawn: ${error.message}`;
    });
    child.on("close", (code) => {
      clearTimeout(timer);
      resolve({
        name: check.name,
        command: check.command,
        ok: code === 0 && !timedOut,
        durationMs: Date.now() - startedAt,
        output: tailLines(output)
      });
    });
  });
}

/** Extracts a comma-separated name list for `--skip` / `--only`. */
function parseNameList(argv, flag, knownNames) {
  let raw = "";
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === flag) {
      const value = argv[i + 1];
      if (value === undefined || value.startsWith("--")) {
        throw new Error(`${flag} requires a comma-separated name list`);
      }
      raw = value;
      i++;
    } else if (argv[i].startsWith(`${flag}=`)) {
      raw = argv[i].slice(flag.length + 1);
    }
  }
  const names = raw
    .split(",")
    .map((name) => name.trim())
    .filter((name) => name.length > 0);
  for (const name of names) {
    if (!knownNames.includes(name)) {
      throw new Error(`unknown ${flag} name '${name}' (known: ${knownNames.join(", ")})`);
    }
  }
  return names;
}

/** Extracts the --skip value (accepts `--skip=a,b` and `--skip a,b`). */
export function parseSkip(argv, knownNames) {
  return parseNameList(argv, "--skip", knownNames);
}

/** Extracts the --only value; the selection complement of --skip. */
export function parseOnly(argv, knownNames) {
  return parseNameList(argv, "--only", knownNames);
}

export async function main(argv = process.argv.slice(2), checks = buildChecks()) {
  const knownNames = checks.map((check) => check.name);
  const skip = parseSkip(argv, knownNames);
  const only = parseOnly(argv, knownNames);
  if (skip.length > 0 && only.length > 0) {
    throw new Error("--skip and --only are mutually exclusive");
  }
  const selected = checks.filter((check) => (only.length > 0 ? only.includes(check.name) : !skip.includes(check.name)));
  if (selected.length === 0) {
    console.error("[preflight] no checks to run; refusing to scan nothing");
    return 1;
  }

  const useCache = !process.env.CI && !argv.includes("--no-cache");
  const startedAt = Date.now();
  const cachedResults = [];
  const pending = [];
  const cacheKeys = new Map();
  const earlyChecks = useCache
    ? selected.filter((check) => check.startBeforeCache === true && !isCacheableCheck(check))
    : [];
  const onSettled = (result) => {
    const seconds = (result.durationMs / 1000).toFixed(1);
    if (result.ok) {
      const key = cacheKeys.get(result.name);
      if (key !== undefined && useCache) {
        writeCacheEntry(selected.find((check) => check.name === result.name), key);
      }
      console.log(`[preflight] ok   ${result.name} (${seconds}s)`);
    } else {
      console.log(`[preflight] FAIL ${result.name} (${seconds}s)`);
    }
  };
  if (earlyChecks.length > 0) {
    console.log(`[preflight] running ${earlyChecks.length} checks while checking caches...`);
  }
  const earlyResults = runChecks(earlyChecks, { onSettled });
  let cacheContext = null;
  let keyComputer = null;
  if (useCache && earlyChecks.length < selected.length) {
    try {
      cacheContext = createCacheContext();
      keyComputer = createCacheKeyComputer();
    } catch {
      console.warn("[preflight] cache setup failed; running every selected check");
    }
  }
  for (const check of selected) {
    if (earlyChecks.includes(check)) {
      continue;
    }
    let key = null;
    if (useCache && isCacheableCheck(check)) {
      try {
        key = keyComputer.keyFor(check, cacheContext);
        cacheKeys.set(check.name, key);
      } catch {
        key = null;
      }
    }
    if (key !== null && readCacheEntry(check, key)) {
      cachedResults.push({ name: check.name, command: check.command, ok: true, durationMs: 0, output: "", cached: true });
      console.log(`[preflight] cached ${check.name}`);
    } else {
      pending.push(check);
    }
  }

  console.log(`[preflight] running ${pending.length} ${earlyChecks.length > 0 ? "additional " : ""}checks in parallel...`);
  const groups = await Promise.all([earlyResults, runChecks(pending, { onSettled })]);
  const results = [...cachedResults, ...groups.flat()];

  const failures = results.filter((result) => !result.ok);
  for (const failure of failures) {
    console.error(`\n[preflight] --- ${failure.name} failed: ${failure.command} ---`);
    console.error(failure.output);
  }

  const totalSeconds = ((Date.now() - startedAt) / 1000).toFixed(1);
  const passed = results.length - failures.length;
  const cached = results.filter((result) => result.cached === true).length;
  console.log(`[preflight] ${passed}/${results.length} passed, ${cached} cached, wall ${totalSeconds}s`);
  return failures.length > 0 ? 1 : 0;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  process.exitCode = await main();
}
