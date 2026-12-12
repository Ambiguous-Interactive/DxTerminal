# Command lifetime

Use `TerminalCommandBehaviour` for commands that belong to an object in a scene. Use `[RegisterCommand]` for a static command that should be available across scenes.

## Register a scene command

Override `RegisterCommands()` and pass each builder to `Register`. The base class registers the commands when the component becomes active and releases its handles when it becomes
inactive. The sample base inherits that behavior.

[TerminalCommandSample.cs](../Samples~/TerminalCommands/TerminalCommandSample.cs)

In Play Mode, the shared session creates `Terminal.Shell` before the first scene's `Awake`, even when domain reload is disabled. A command can register before any terminal UI
opens. In Edit Mode, check that the shell exists before using it.

## What happens on reset

| Operation                              | Effect on commands                                                                                              |
| -------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| `Terminal.Reset()`                     | Clears the log, history and shell variables. Registered commands remain.                                        |
| **Reset State On Init** on a terminal  | Can replace the shell during startup. An enabled `TerminalCommandBehaviour` registers again on the replacement. |
| Disable or destroy a command component | The base class disposes the handles it owns. Other registrations remain.                                        |

Moving a one-time registration to `Start` still depends on component order. If you override `OnEnable` or `OnDisable`, call the base implementation to keep the subscription and
cleanup intact.

## Manage a single handle

Use `Terminal.Shell.AddCommand(builder, out handle)` for direct control over a command. A duplicate name returns `false` and leaves the handle null. Disposing a handle removes only
that registration. The sample releases the previous handle before registering on a replacement shell and releases the current handle on disable.

[LifecycleCommands.cs](../Samples~/TerminalCommands/LifecycleCommands.cs)

Import **Typed Command Builder Examples**, attach `LifecycleCommands` and run `ping`. It prints `pong`. Disable the component and try again. Enable it to restore the command.

## Discover static commands

The default Play Mode session defers discovery until a request such as reading `Terminal.Shell.Commands`, completing a command or running one. `CommandShell.AutoCommandsRegistered`
reports the state. Call `EnsureAutoCommandsRegistered()` to pay that cost at a time you choose.

## Related pages

- [Registering commands](commands.md)
- [Source-generated registration](generator.md)
- [CommandShell API](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandShell.html)
