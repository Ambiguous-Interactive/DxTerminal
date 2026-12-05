import test from "node:test";
import assert from "node:assert";
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fixtureRelativePaths, persistentFixturePackage } from "./support/fixture-package.mjs";

function mutablePackage(context) {
  const options = { name: "cache.pkg", version: "0.2.0", variant: crypto.randomUUID() };
  const materialize = () => persistentFixturePackage(options);
  const root = materialize();
  context.after(() => fs.rmSync(root, { recursive: true, force: true }));
  return { root, materialize };
}

test("fixture materialization never stages inside the packaged tree", (context) => {
  /*
      The materializer rewrites via rename-into-place; the staging file must
      live outside the `files` allowlist (under .artifacts/) because a
      staged sibling inside Runtime/ is walkable - npm pack ships it
      without a meta and the export throws, live or as a crash leftover.
      Dirtying a file forces a real rewrite, then the packaged tree (the
      root minus .artifacts/) must equal the canonical set exactly - the
      same no-tmp-leak invariant the MCP config writer's tests pin.
   */
  const { root: packageRoot, materialize } = mutablePackage(context);
  fs.writeFileSync(path.join(packageRoot, "Runtime", "Foo.cs"), "// dirty, forces a rewrite\n");
  materialize();
  const present = [];
  const visit = (directory) => {
    for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
      if (entry.name === ".artifacts") continue;
      const absolute = path.join(directory, entry.name);
      if (entry.isDirectory()) visit(absolute);
      else present.push(path.relative(packageRoot, absolute).split(path.sep).join("/"));
    }
  };
  visit(packageRoot);
  assert.deepStrictEqual(
    present.sort(),
    fixtureRelativePaths({ name: "cache.pkg", version: "0.2.0" }).sort(),
    "materialization leaves exactly the canonical packaged tree; no staging siblings"
  );
});
