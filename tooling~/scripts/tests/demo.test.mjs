import assert from "node:assert/strict";
import test from "node:test";
import { complete, createCommandHistory, evaluateCommand, previewHeal, watchPoints } from "../../../Documentation~/assets/demo-commands.mjs";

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

test("Actions previews the integer command that runs, including whole values in decimal notation", () => {
  for (const value of ["25.0", "1e2", "005", "1"]) {
    const amount = Number(value);
    const { line } = previewHeal(amount, "ally");
    assert.equal(line, `heal ${amount} ally`);
    assert.deepEqual(evaluateCommand(line).watch, { key: "health.ally", change: amount });
  }
  for (const value of [NaN, 0, 1.5, 101]) {
    assert.deepEqual(previewHeal(value, "self"), { warning: "Enter a whole number from 1 to 100." });
  }
  assert.ok(previewHeal(20, "goblin").warning);
  assert.ok(evaluateCommand("heal 25.0 ally").warning);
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

test("running an example while browsing history keeps the draft and its selection", () => {
  const history = createCommandHistory();
  const draft = { value: "spawn golem 34", start: 6, end: 11, direction: "backward" };
  assert.equal(history.move(-1, draft), null);
  history.record("help", true);
  const previous = history.move(-1, draft);
  assert.equal(previous.value, "help");
  assert.equal(previous.start, previous.value.length);
  assert.equal(history.move(-1, previous), null);
  history.record("heal 50 ally", false);
  const example = history.move(1, previous);
  assert.equal(example.value, "heal 50 ally");
  assert.deepEqual(history.move(1, example), draft);
  assert.equal(history.move(1, draft), null);

  history.move(-1, draft);
  history.record("clear", true);
  assert.equal(history.move(1, draft), null);
  const cleared = { value: "", start: 0, end: 0 };
  assert.equal(history.move(-1, cleared).value, "clear");
  assert.deepEqual(history.move(1, example), cleared);
});

test("expiring the displayed entry keeps all 50 new commands reachable", () => {
  const history = createCommandHistory();
  history.record("help", true);
  const draft = { value: "unfinished", start: 3, end: 3 };
  let shown = history.move(-1, draft);
  for (let i = 1; i <= 55; i++) history.record("heal " + i, false);
  assert.equal(history.move(-1, shown), null);
  for (let i = 6; i <= 55; i++) {
    shown = history.move(1, shown);
    assert.equal(shown.value, "heal " + i);
  }
  assert.deepEqual(history.move(1, shown), draft);
});
