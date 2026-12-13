# Your first command

Commands are plain C#. The typed builder below registers a `heal` command with a validated argument, a default value, and Tab-completable choices.

## The sample

1. In Package Manager, select **DxTerminal** and import **Typed Command Builder Examples** from **Samples**.
2. [Add a terminal](install.md) and attach `SimpleCommands` to an active GameObject in the scene.

[SimpleCommands.cs](../Samples~/TerminalCommands/SimpleCommands.cs)

The component inherits `TerminalCommandBehaviour` through `TerminalCommandSample`. Its `RegisterCommands` method runs on enable and again if the terminal replaces the shell. The
base class unregisters the command on disable. See [Command lifetime](lifecycle.md).

## Run it

Enter Play Mode and open the terminal with the backtick key. Try each line and press Enter.

| Input          | Expected result                                      |
| -------------- | ---------------------------------------------------- |
| `heal 50 ally` | `Healed ally for 50 HP.`                             |
| `heal 25`      | `Healed self for 25 HP.`                             |
| `heal 101`     | A range error. The amount must be between 1 and 100. |
| `heal x`       | A parse error. The amount must be an integer.        |

From C#, calling `RunCommand` on `Terminal.Shell` with `"heal 101"` returns `true` because the shell dispatched the command. The builder rejects the amount before calling the
handler. To read the range error, call `TryConsumeErrorMessage(out string error)` on the same shell.

For completion, type `heal 50`, then press Space and Tab. The target choices are `self`, `ally` and `enemy`.

## Other registration forms

- `[RegisterCommand]` on a static method - discovered by the source generator, no runtime code needed.
- `Terminal.Shell.AddCommand(name, handler, min, max, help)` - manual, imperative registration.

Both are documented in [Registering commands](commands.md).

## Where next

- [Registering commands](commands.md) - every registration form, side by side.
- [Typed arguments](arguments.md) - parsing, validation, custom parsers.
- [Quick-launch bar](palette.md) - run commands without the terminal.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandBuilder.html) - `CommandBuilder`, `CommandDefinition`,
  `CommandShell`, and the rest of the Runtime API.
