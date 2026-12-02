/*
    C# bodies are braced: no expression-bodied members and no expression lambdas
    (context.md rule 3, issue #325). A `=>` body hides its return behind punctuation,
    reads as one expression where a statement block would show the flow, and can change
    callback overload selection when rewritten later, so the rule is absolute. Switch
    expression arms keep their required `=>` - there is no braced spelling for an arm.

    The scan reuses the comparison-direction tokenizer, so a `=>` inside a string,
    verbatim or interpolated literal (holes are tokenized in place), char, comment, or
    preprocessor line never reaches the analysis. One pass walks the token stream:

      * a `{` whose previous token spells `switch` opens a switch-expression body; its
        arrows at the entry paren depth are arms. A statement `switch (x) { ... }` has
        no arms, and its brace follows `)`, so its arrows stay ordinary code.
      * an arrow deeper than the entry paren depth inside a switch body sits in an
        arm's expression - `1 => Pick(() => 2)` - and is an ordinary lambda: flagged.
      * an arrow immediately followed by `{` is a braced lambda body: legal. No legal
        construct else starts with `{`, so every other arrow is an expression body.

    Accepted blind spot, per the family's false-negative policy: an arm whose whole
    expression is an unbraced lambda without intervening parentheses (`1 => x => x`)
    sits at arm depth and stays silent. It costs a conversion, not a broken verdict.

    Default roots cover the directories the #325 migration has already converted; each
    migration stage widens them, and the final stage spans the tree.

    No --fix by design: converting a body is a per-site edit (a constructor body is not
    a `return`, a `ref` return needs `ref` again), and a wrong rewrite changes semantics.

    Exit codes: 0 = clean, 1 = at least one violation remains (or nothing was scanned).
*/
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const REPO_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "../.."
);
// Overridable so the contract tests can point the scan at a fixture tree. Nothing in CI sets it.
const SCAN_ROOTS = process.env.BRACED_BODIES_ROOTS
  ? process.env.BRACED_BODIES_ROOTS.split(path.delimiter).filter(Boolean)
  : ["Runtime/Helper", "Runtime/DataStructures", "Runtime/Extensions"];

const { tokenize } = await import(
  pathToFileURL(
    path.join(REPO_ROOT, "tooling~", "scripts", "lint-comparison-direction.mjs")
  ).href
);

/*
    Every `=>` that is neither a braced lambda body nor a switch arm at its entry
    paren depth is an expression-bodied member or an expression lambda.
 */
export function expressionBodyViolations(text) {
  const tokens = tokenize(text);
  const violations = [];
  const braces = [];
  let parenDepth = 0;
  for (let index = 0; index < tokens.length; index++) {
    const token = tokens[index];
    if (token.kind !== "punctuation") {
      continue;
    }

    if (token.text === "{") {
      const previous = tokens[index - 1];
      braces.push({
        switchBody: previous !== undefined && previous.text === "switch",
        switchParenDepth: parenDepth,
      });
      continue;
    }

    if (token.text === "}") {
      braces.pop();
      continue;
    }

    if (token.text === "(") {
      parenDepth++;
      continue;
    }

    if (token.text === ")") {
      parenDepth = Math.max(0, parenDepth - 1);
      continue;
    }

    if (token.text !== "=>") {
      continue;
    }

    const next = tokens[index + 1];
    if (next !== undefined && next.text === "{") {
      continue;
    }

    const innermost = braces[braces.length - 1];
    if (
      innermost !== undefined &&
      innermost.switchBody &&
      parenDepth === innermost.switchParenDepth
    ) {
      continue;
    }

    violations.push({
      start: token.start,
      end: token.end,
      line: token.line,
      column: token.column,
    });
  }

  return violations;
}

function collectCsFiles(root) {
  const out = [];
  const walk = (dir) => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) {
        // Build output. `obj/` holds generated sources -- nobody can fix a violation there.
        if (entry.name !== "obj" && entry.name !== "bin" && entry.name !== "node_modules") {
          walk(full);
        }
      } else if (entry.isFile() && entry.name.endsWith(".cs")) {
        out.push(full);
      }
    }
  };
  if (fs.existsSync(root)) {
    walk(root);
  }
  return out.sort();
}

function main(argv) {
  const verbose = argv.includes("--verbose");
  const explicitFiles = argv.filter((argument) => argument.endsWith(".cs"));
  const files =
    0 < explicitFiles.length
      ? explicitFiles.map((file) => path.resolve(REPO_ROOT, file))
      : SCAN_ROOTS.flatMap((root) => collectCsFiles(path.resolve(REPO_ROOT, root)));

  const manual = [];
  for (const file of files) {
    const text = fs.readFileSync(file, "utf8");
    const violations = expressionBodyViolations(text);
    if (violations.length === 0) {
      continue;
    }

    const relative = path.relative(REPO_ROOT, file).split(path.sep).join("/");
    const lines = text.split("\n");
    for (const violation of violations) {
      const line = lines[violation.line - 1] || "";
      manual.push(
        `${relative}:${violation.line}:${violation.column}: '=>' starts an expression body -- ${line.trim()}`
      );
    }
  }

  if (0 < manual.length) {
    console.error(
      `[braced-bodies] ${manual.length} expression body(ies). Write a braced body: ` +
        "'{ get { return x; } }', 'void F() { Do(); }', 'x => { return x; }' " +
        "(context.md rule 3, issue #325). No --fix by design."
    );
    for (const entry of manual) {
      console.error(`  ${entry}`);
    }
    return 1;
  }

  if (files.length === 0) {
    // A walk that matched nothing is the absence of a measurement rather than a pass: a renamed
    // source root, a moved tree, or a walk that stopped descending all reach this line.
    // Reported whatever the verbosity, because a silent zero is the whole defect.
    console.error(
      `[braced-bodies] no C# files were found under ${SCAN_ROOTS.join(", ")}, so this run ` +
        `checked nothing.`
    );
    return 1;
  }

  if (verbose) {
    console.log(`[braced-bodies] ${files.length} file(s) clean.`);
  }
  return 0;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  /*
      exitCode, not exit: on Windows, writes to a piped stderr are
      asynchronous, and process.exit() would truncate the violation
      report this process is still flushing. Letting the loop drain
      keeps the report whole and the exit code identical.
   */
  process.exitCode = main(process.argv.slice(2));
}
