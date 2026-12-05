import assert from "node:assert/strict";
import { describe, it } from "node:test";
import {
  T4_ALL_SCENARIOS,
  T4_DEFAULT_SCENARIOS,
  T4_EXPECTED_INCOMPLETE,
  T4_VARIANT_SCENARIOS,
  parseT4Scenarios
} from "../mcp/unity-mcp.mjs";

describe("T4 scenario registries", () => {
  it("keeps the env-variant registry disjoint from the pinned canon", () => {
    assert.ok(T4_VARIANT_SCENARIOS.length > 0);
    for (const name of T4_VARIANT_SCENARIOS) {
      assert.ok(!T4_DEFAULT_SCENARIOS.includes(name), `${name} must stay out of the canon`);
    }
    assert.deepEqual(T4_ALL_SCENARIOS, [...T4_DEFAULT_SCENARIOS, ...T4_VARIANT_SCENARIOS]);
  });

  it("never baselines an expected-incomplete scenario", () => {
    for (const name of T4_EXPECTED_INCOMPLETE) {
      assert.ok(
        !T4_ALL_SCENARIOS.includes(name),
        `${name} fails its bounds by design and must stay out of the baseline registries`
      );
    }
  });
});

describe("parseT4Scenarios", () => {
  it("defaults to every capture scenario (canon plus env variants)", () => {
    assert.deepEqual(parseT4Scenarios(undefined), [...T4_ALL_SCENARIOS]);
  });

  it("treats null as the default too", () => {
    assert.deepEqual(parseT4Scenarios(null), [...T4_ALL_SCENARIOS]);
  });

  it("splits and trims a comma-separated list", () => {
    assert.deepEqual(parseT4Scenarios(" A , b ,C"), ["A", "b", "C"]);
  });

  it("is idempotent: accepts an already-parsed array", () => {
    const once = parseT4Scenarios("A,B");
    assert.deepEqual(parseT4Scenarios(once), ["A", "B"]);
    assert.deepEqual(parseT4Scenarios([" A ", "b"]), ["A", "b"]);
  });

  it("rejects non-string scalars cleanly", () => {
    assert.throws(() => parseT4Scenarios(42), /Invalid scenario name/);
  });

  it("rejects empty lists and malformed names", () => {
    assert.throws(() => parseT4Scenarios("  "), /at least one scenario/);
    assert.throws(() => parseT4Scenarios("ok,9bad"), /Invalid scenario name/);
    assert.throws(() => parseT4Scenarios("has space"), /Invalid scenario name/);
    assert.throws(() => parseT4Scenarios(["ok", "9bad"]), /Invalid scenario name/);
  });
});
