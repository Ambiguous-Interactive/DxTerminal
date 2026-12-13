# Performance

The package includes allocation tests, timing checks and repeatable profiling workloads. Use the same host and build settings when comparing changes.

## Measured claims

The Editor measurements below came from the maintainer's macOS host running Unity 6000.4.6f1 with Mono. Generator timings use the .NET harness. See
[the build drills](https://github.com/Ambiguous-Interactive/DxTerminal/issues/38) for IL2CPP and WebGL. The cold Mono player target remains open in
[issue 282](https://github.com/Ambiguous-Interactive/DxTerminal/issues/282).

| Claim                                                                                                                                                                                                                               | Pinning test                                                                                          |
| ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------- |
| Designated hot paths allocate nothing when warmed: typing completion, history traversal + copy + wrap push, borrowed-view dispatch, log writes without stack traces, steady refresh passes, per-keystroke hint sweeps               | `StandardOperationsAllocationTests`, `DispatchAllocationTests`, `TerminalUIAllocationTests`           |
| Text command execution allocates by design (tokenizing) and is asserted as such, never claimed zero                                                                                                                                 | `StandardOperationsAllocationTests.TextCommandExecutionAllocatesByDesign`                             |
| First command readiness in a 1,000-command domain: p95 4.498 ms warm (gate < 5 ms, pinned-environment evidence; suite tripwire: warm median < 8 ms, warm p95 < 32 ms)                                                               | `CommandDiscoveryScalingTests.MeasuresReadinessAcrossCommandVolume`                                   |
| Provider completion with 1,000 candidates: p95 0.105 ms (gate < 1 ms)                                                                                                                                                               | `StandardOperationsBenchmarkTests.MeasuresProviderCompletion`, `ProviderCompletionStaysUnderTripwire` |
| Unused startup contribution: p95 0.001 ms (gate < 1 ms)                                                                                                                                                                             | `StandardOperationsBenchmarkTests.BackendStartupReuseStaysUnderTripwire`                              |
| Source generator execution: p95 5.99 ms per assembly (local gate p95 < 25 ms; CI gates median < 25 ms)                                                                                                                              | `GeneratorTimingGateTests.GeneratorExecutionStaysUnderTheTimingGate`                                  |
| Generated catalogs survive stripping at every level (`[Preserve]`); bake-preserved reflection-bound commands survive IL2CPP/WebGL Medium and High (build-level proof; runtime registration evidenced on a standalone IL2CPP player) | `CommandCompatibilityBakeTests` + local IL2CPP/WebGL strip drills                                     |

## How measurement works

- Zero-allocation claims prove the instrument first: a positive control must detect a forced allocation before a zero claim can pass, and a window on an unvalidated instrument can
  never report zero.
- Byte-level allocation counters stay inert on Unity's Mono; they report `Unavailable` rather than a fake zero.
- Timing tripwires in the benchmark suites catch order-of-magnitude regressions. They are guardrails, not benchmarks: do not quote their numbers as performance results.
- A tripwire failure names the statistic, the sample count, and the margin, plus the measured median, p95, and max for a windowed tripwire, so a trip says which statistic crossed
  and by how much.
- Where a tripwire asserts p95 over a window where p95 is effectively a maximum - under roughly 100 samples - a readiness tripwire asserts the warm median against the budget and
  the warm p95 against a loose multiple of it. At 30 samples p95 is the second-worst one, so two stalled samples on a shared editor cross it.
- Editor numbers never stand in for player numbers. IL2CPP and WebGL behavior is validated with local build drills.

## Profile log search on Linux

From the repository root, run the standalone Release test host with the .NET SDK pinned in `global.json`. Install Valgrind for the optional instruction count.

```sh
uv run --project tooling~ python tooling~/scripts/log_search_profile.py --callgrind
```

Omit `--callgrind` to measure just time and allocations. The workload searches 10,000 messages for `timeout`, checks for 1,000 matches and verifies the last result. It scans the
whole buffer each time, as it would when the query changes. A panel with an unchanged log and query reuses its previous result.

Each run saves raw data and a summary under `.artifacts/log-search/`. Timing and allocation use separate processes with 32 warmups and 1,000 samples each. Divide ticks by
`ticksPerSecond` for seconds. The byte counter must detect a 4 KiB allocation before the measured loop starts.

Callgrind runs a third process with tiered compilation disabled, as in the other two runs. `methods.json` maps instructions to methods in that process's JIT map. `applySelfIr`
counts instructions executed inside `LogFilter.Apply`, including warmups. Calls into other methods have their own counts. Native code and methods without JIT addresses can be
absent. Compare the same architecture, SDK and workload. Verify any player performance claim in Unity.

## Writing allocation-free commands

Reuse buffers the shell hands you. `PrecedingArguments` on a completion context and the borrowed argument views are views, not copies - do not call `ToArray()` per keystroke. Build
strings with interpolation, not long `+` chains. Register once, not per frame.

## Where next

- [Source-generated registration](generator.md) - no reflection sweeps at startup.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandShell.html) - `TryComplete`, borrowed views, and history
  buffers.
