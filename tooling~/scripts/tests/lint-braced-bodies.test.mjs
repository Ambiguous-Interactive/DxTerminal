/*
    Contract tests for tooling~/scripts/lint-braced-bodies.mjs.

    The rule: no expression-bodied members and no expression lambdas; switch expression
    arms keep their required `=>` (context.md rule 3, issue #325). The negative cases
    carry the weight: braced lambda bodies, switch arms (constant, tuple, property
    patterns, nested switch), statement switches, literals and comments containing
    `=>`, and generic commas must all stay silent, or the sweep flags legal code. The
    positive cases pin every member kind and the lambda placements the migration hits.
*/
import test from "node:test";
import assert from "node:assert";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath, pathToFileURL } from "node:url";

const repoRoot = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "../.."
);
const linterPath = path.join(repoRoot, "scripts", "lint-braced-bodies.mjs");
const { expressionBodyViolations } = await import(
  pathToFileURL(linterPath).href
);

function violationsOf(source) {
  return expressionBodyViolations(source);
}

/** Shapes whose `=>` arrows are all legal. Every one stays silent. */
const EXEMPT = [
  [
    "a braced lambda body in a call",
    "list.Sort((a, b) => { return a - b; });",
  ],
  [
    "an empty braced lambda body",
    "onClick.AddListener(() => { });",
  ],
  [
    "a braced lambda assigned to a field",
    "System.Func<int> make = () => { return 1; };",
  ],
  [
    "switch expression arms",
    "int y = x switch { 1 => 2, _ => 3 };",
  ],
  [
    "tuple pattern arms",
    "_ = pair switch { (1, 2) => 3, _ => 4 };",
  ],
  [
    "property pattern arms",
    "_ = entry switch { { Count: 0 } => 1, _ => 2 };",
  ],
  [
    "a nested switch expression inside an arm",
    "_ = x switch { 1 => y switch { 2 => 3, _ => 4 }, _ => 5 };",
  ],
  [
    "a braced lambda inside an arm's expression",
    "_ = x switch { 1 => Pick(() => { return 2; }), _ => 3 };",
  ],
  [
    "a statement switch holding a braced lambda",
    "switch (value) { case 1: Run(() => { Step(); }); break; }",
  ],
  [
    "arrows inside a verbatim string",
    "var source = @\"\n() => 1\n\";",
  ],
  [
    "arrows inside an interpolated literal around the hole",
    "var text = $\"() => 1 {x} => 2\";",
  ],
  [
    "arrows inside comments",
    "// x => x\n/* => */ int a = 1;",
  ],
  [
    "generic commas between braced lambda bodies",
    "Register<int, string>((x) => { return x; }, (s) => { return s; });",
  ],
  [
    "a raw string containing arrows",
    "var doc = \"\"\"\n() => 1\n\"\"\";",
  ],
  [
    "an auto-property without an arrow body",
    "public int X { get; set; }",
  ],
  [
    "preprocessor lines around a braced body",
    "#if UNITY_EDITOR\npublic int X { get { return 1; } }\n#endif",
  ],
];

/** Shapes that ARE expression bodies. Every one is caught. */
const CAUGHT = [
  ["an expression-bodied method", "public int Add(int a, int b) => a + b;", 1],
  ["an expression-bodied void method", "public void Run() => Do();", 1],
  ["an expression-bodied constructor", "public Slot(int x) => _x = x;", 1],
  [
    "an expression-bodied operator",
    "public static bool operator ==(Slot a, Slot b) => a.Equals(b);",
    1,
  ],
  ["an expression-bodied property", "public int X => _x;", 1],
  ["an expression-bodied getter", "public int X { get => _x; }", 1],
  [
    "expression-bodied accessors, one violation each",
    "public int X { get => _x; set => _x = value; }",
    2,
  ],
  ["an expression-bodied local function", "int Local() => 1;", 1],
  ["an expression lambda in a call", "Find(predicate: x => x.Live);", 1],
  [
    "an expression lambda in a field initializer",
    "private readonly System.Func<int> _make = () => 1;",
    1,
  ],
  [
    "an expression lambda inside a ternary",
    "var pick = ready ? new System.Func<int>(() => 1) : Other;",
    1,
  ],
  [
    "an expression lambda inside an interpolated hole",
    "var text = $\"{list.Count(x => x.Live)}\";",
    1,
  ],
  [
    "an unbraced lambda inside an arm's expression",
    "_ = x switch { 1 => Pick(() => 2), _ => 3 };",
    1,
  ],
  [
    "lambdas nested in lambdas, one violation each",
    "Feed(x => G(y => y));",
    2,
  ],
];

test("exempt shapes stay silent", () => {
  for (const [name, source] of EXEMPT) {
    assert.deepStrictEqual(violationsOf(source), [], name);
  }
});

test("expression bodies are caught", () => {
  for (const [name, source, expected] of CAUGHT) {
    const violations = violationsOf(source);
    assert.strictEqual(violations.length, expected, name);
  }
});

test("violations report one-based line and column", () => {
  const source = "int a;\npublic int X => 1;";
  const [violation] = violationsOf(source);
  assert.strictEqual(violation.line, 2);
  assert.strictEqual(source.split("\n")[1].indexOf("=>") + 1, violation.column);
});

test("every arrow in a caught shape points at the violation column", () => {
  const source = "public int X { get => _x; set => _x = value; }";
  const columns = violationsOf(source).map((violation) => violation.column);
  assert.deepStrictEqual(columns, [source.indexOf("=>") + 1, source.lastIndexOf("=>") + 1]);
});

function writeFixture(root, relative, content) {
  const full = path.join(root, relative);
  fs.mkdirSync(path.dirname(full), { recursive: true });
  fs.writeFileSync(full, content);
}

function runScanner(roots, files) {
  const fixtureRoot = fs.mkdtempSync(path.join(os.tmpdir(), "braced-bodies-"));
  try {
    for (const [relative, content] of Object.entries(files)) {
      writeFixture(fixtureRoot, relative, content);
    }
    return spawnSync(process.execPath, [linterPath], {
      encoding: "utf8",
      cwd: repoRoot,
      env: { ...process.env, BRACED_BODIES_ROOTS: roots.map((root) =>
        path.join(fixtureRoot, root)
      ).join(path.delimiter) },
    });
  } finally {
    fs.rmSync(fixtureRoot, { recursive: true, force: true });
  }
}

test("the scan reports the violating file and exits 1", () => {
  const result = runScanner(["pkg"], {
    "pkg/Clean.cs": "public int X { get { return 1; } }\n",
    "pkg/Bodies.cs": "public int X => 1;\n",
  });
  assert.strictEqual(result.status, 1);
  assert.match(result.stderr, /pkg\/Bodies\.cs:1:/);
  assert.ok(!result.stderr.includes("Clean.cs"));
});

test("the scan passes when every file is braced and fails on nothing scanned", () => {
  const clean = runScanner(["pkg"], {
    "pkg/Clean.cs": "public int X { get { return 1; } }\n",
  });
  assert.strictEqual(clean.status, 0);

  const empty = runScanner(["pkg"], { "pkg/Readme.md": "# nothing\n" });
  assert.strictEqual(empty.status, 1);
  assert.match(empty.stderr, /no C# files were found/);
});
