/*
    The T04/T11 capture scenario registries (issue #137): the pinned canon, the
    expected-incomplete negative controls, and the env-variant extensions. Pure
    data, stdlib-free, so Unity-free consumers (t11 gate, docs catalog lint)
    import them without pulling the MCP SDK; unity-mcp.mjs re-exports them for
    the bridge.

    The negative control proves the bounds can fail, and the closed-terminal
    capture proves the closed state actually produces that blank (a visible
    closed frame would mean close leaks pixels). Both are expected incomplete;
    neither is ever baselined because the store refuses blank pixels by design.
*/
import registry from "./scenario-registry.json" with { type: "json" };

export const T4_DEFAULT_SCENARIOS = Object.freeze(registry.canon);
export const T4_EXPECTED_INCOMPLETE = Object.freeze(registry.incomplete);
export const T4_VARIANT_SCENARIOS = Object.freeze(registry.variant);
/** Every scenario a capture may baseline: the pinned canon plus variants. */
export const T4_ALL_SCENARIOS = Object.freeze([
  ...T4_DEFAULT_SCENARIOS,
  ...T4_VARIANT_SCENARIOS
]);
export const T4_TEST_FILTER = "TerminalSurfaceCapture";

/** Catalog group names, in docs display order (catalog schema + screenshots page). */
export const SCREENSHOT_GROUPS = Object.freeze(registry.groups);
