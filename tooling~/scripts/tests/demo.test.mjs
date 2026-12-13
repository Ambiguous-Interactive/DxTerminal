import assert from "node:assert/strict";
import test from "node:test";
import { complete, evaluateCommand, watchPoints } from "../../../Documentation~/assets/demo-commands.mjs";

test("help explains the command shown on the homepage", () => {
  assert.deepEqual(evaluateCommand("HELP  Heal"), {
    message: "Restore health to yourself, an ally or an enemy."
  });
  for (const name of ["heal", "spawn", "clear", "help"]) {
    assert.ok(evaluateCommand("help " + name).message);
  }
  assert.match(evaluateCommand("help").message, /spawn/u);
  for (const line of ["help __proto__", "help constructor", "help heal now", "clear extra", "ghost"]) {
    assert.ok(evaluateCommand(line).warning, line);
  }
  assert.deepEqual(evaluateCommand(" clear "), { clear: true });
});

test("only valid commands update the matching watch", () => {
  for (const [line, key, change] of [
    ["heal 1", "health.self", 1],
    [" HEAL  100 Ally ", "health.ally", 100],
    ["heal 50 enemy", "health.enemy", 50],
    ["spawn goblin", "spawn.count", 1],
    ["spawn golem 50", "spawn.count", 50]
  ]) {
    assert.deepEqual(evaluateCommand(line).watch, { key, change }, line);
  }
  for (const line of [
    "heal", "heal 0", "heal 101", "heal 1.2", "heal 2 goblin", "heal 4 self again",
    "spawn", "spawn boss", "spawn golem 0", "spawn goblin 51", "spawn golem 2 trailing"
  ]) {
    const result = evaluateCommand(line);
    assert.ok(result.warning, line);
    assert.equal(result.watch, undefined, line);
  }
});

test("Tab replaces the last partial command or choice and then leaves the input", () => {
  for (const [line, expected] of [
    ["  He", "  heal "], ["heal  30 a", "heal  30 ally "], ["HEAL 1 EN", "HEAL 1 enemy "],
    ["spawn gol", "spawn golem "], ["help sp", "help spawn "]
  ]) {
    assert.equal(complete(line), expected);
    assert.equal(complete(expected), null);
  }
  for (const line of ["", " ", "heal 5", "heal 1 x", "spawn golem 2", "help bad", "spawn __proto__"]) {
    assert.equal(complete(line), null, line);
  }
});

test("Tab on an empty choice preserves spacing and lets the next Tab leave", () => {
  for (const [line, expected] of [
    ["spawn ", "spawn goblin "], ["  SPAWN   ", "  SPAWN   goblin "],
    ["help ", "help heal "], ["heal   5  ", "heal   5  self "]
  ]) {
    assert.equal(complete(line), expected);
    assert.equal(complete(expected), null);
  }
  assert.equal(complete(complete("spa")), "spawn goblin ");
  for (const line of ["", "   ", "heal ", "heal 0 ", "heal abc ", "clear ", "unknown "]) {
    assert.equal(complete(line), null);
  }
});

test("watch plots show real samples, including flat readings", () => {
  assert.equal(watchPoints([3]), "96,12");
  assert.equal(watchPoints([3, 3]), "0,12 96,12");
  assert.equal(watchPoints([20, 70, 70]), "0,22 48,2 96,2");
});
