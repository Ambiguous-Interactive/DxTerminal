# Performance

The package includes allocation tests, timing checks and repeatable profiling workloads. Use the same host and build settings when comparing changes.

## First command

Play Mode normally delays command registration until the first request. Reading `CommandShell.Commands`, completing text or running a command can start discovery. If your game has
a loading screen, you can choose when to pay this cost. After your startup settings take effect, call `Terminal.Shell.EnsureAutoCommandsRegistered()` once. Use
`CommandShell.AutoCommandsRegistered` to check whether registration has finished. See [Command lifetime](lifecycle.md) for when a session can replace the shell.

Measure these two cases separately for 1,000 generated commands.

| Case | What to time                                                           | Samples                                           |
| ---- | ---------------------------------------------------------------------- | ------------------------------------------------- |
| Cold | The first shell in a fresh release player after Unity starts           | Start 30 processes per configuration.             |
| Warm | A new shell in a process that has already registered the same commands | Discard eight warmups, then measure 1,000 shells. |

Include history and shell construction, deferred setup and registration. Check that every handler binds and commands run after the timer stops. Report the median, p95 and maximum.
Record the Unity version, platform, scripting backend, stripping level and input settings with the raw samples. The release target is p95 below 5 ms.
[Cold Mono readiness remains open](https://github.com/Ambiguous-Interactive/DxTerminal/issues/282). The
[Windows player procedure](https://github.com/Ambiguous-Interactive/DxTerminal/blob/master/tooling~/docs/release-runbook.md#player-readiness-measurements) covers Mono and IL2CPP.

## Measured claims

The Editor measurements below came from Unity 6000.4.6f1 with Mono on the maintainer’s Mac. The generator ran in a separate .NET test process. Use the same host and settings to
compare changes. The targets for provider completion and unused startup cost are both below 1 ms at p95. The local generator target is below 25 ms at p95.

| Workload                                          | p95      | Test                                                                     |
| ------------------------------------------------- | -------- | ------------------------------------------------------------------------ |
| Warm Editor command readiness with 1,000 commands | 4.498 ms | `CommandDiscoveryScalingTests.MeasuresReadinessAcrossCommandVolume`      |
| Completion provider with 1,000 candidates         | 0.105 ms | `StandardOperationsBenchmarkTests.MeasuresProviderCompletion`            |
| Startup with no commands requested                | 0.001 ms | `StandardOperationsBenchmarkTests.BackendStartupReuseStaysUnderTripwire` |
| Source generation per assembly                    | 5.99 ms  | `GeneratorTimingGateTests.GeneratorExecutionStaysUnderTheTimingGate`     |

## How measurement works

The Editor tests allow for stalls on shared machines. For example, the 1,000-command volume test checks a warm median below 8 ms and a warm p95 below 32 ms. With 30 samples, p95 is
the second slowest result. Run the release player separately to check the 5 ms target. For stripping checks, see [generated registration](generator.md#il2cpp-and-webgl-stripping)
and the [IL2CPP and WebGL builds](https://github.com/Ambiguous-Interactive/DxTerminal/issues/38).

### Allocations

Warm the code before measuring it. Run the timing and allocation checks separately. Confirm that the counter detects a forced allocation. If that fails, record the byte count as
unavailable. Some Unity Mono hosts cannot supply it.

- `StandardOperationsAllocationTests` checks that typing completions, reading history and writing logs without traces allocate no memory after warmup. Executing a text command
  allocates memory to split the text into arguments.
- `DispatchAllocationTests` checks that borrowed argument dispatch with history off, fixed-capacity history updates and copies into an existing buffer allocate no memory after
  warmup.
- `TerminalUIAllocationTests` checks the input highlights and refresh loop. Measure new log entries, stack traces and first use separately from idle frames.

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

Register commands once. Reuse the buffers the shell provides. Read `PrecedingArguments` and borrowed argument views during the callback. Calling `ToArray()` on each keystroke
creates a copy. Copy only the values you need to keep after the callback returns.

## Where next

- [Source-generated registration](generator.md) explains when the shell scans a plugin assembly.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandShell.html) - `TryComplete`, borrowed views, and history
  buffers.
