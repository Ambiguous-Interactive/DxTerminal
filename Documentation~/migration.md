# Migrating from Command Terminal

DxTerminal (previously shipped as DxCommandTerminal) is a fork of [Command Terminal](https://github.com/stillwwater/command_terminal). The terminal workflow is the same: attach a
UI component, toggle with a hotkey, Tab completes, Up/Down walks history. Names and behaviors changed where the fork fixed bugs or tightened guarantees.

## Bring settings forward from rc25

Open the scenes you want to update and choose **Tools > DxTerminal > Upgrade Open Scenes**. Review and save the scenes. To update a single terminal, select it and choose **Move
settings to asset** in the Inspector.

The upgrader copies custom session values to a new `TerminalSettings` asset in `Assets` and assigns it to the terminal. It keeps your caret, log and history limits, hints, disabled
commands, ignored log types, trace options and watch preferences. Scene IDs, window layout and style packs stay on their components. It skips terminals with an assigned asset and
terminals with current defaults. You can run the command again safely.

Undo restores the scene assignments and local values. The new assets stay on disk. Remove an unused asset only after checking that no other component references it.

You can keep using an old scene without upgrading. Its local overrides stay active. After upgrading, edit the assigned asset or clear its slot to use **Project Settings >
DxTerminal**.

## API mapping

| Command Terminal                      | DxTerminal                                                                                                                    |
| ------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------- |
| `CommandArg.Int` / `.Float` / `.Bool` | `CommandArg.TryGet<T>(out T value)` - returns `false` on bad input instead of defaulting and logging                          |
| `Shell.RegisterCommands()`            | Automatic: a source-generated catalog per assembly loads at shell startup (see [Source-generated registration](generator.md)) |
| `FRONTCOMMAND` methods                | Removed. Use a builder command with subcommands, or one attributed command with typed arguments                               |
| `Shell.RunCommand(line)` (void)       | `Terminal.Shell.RunCommand(line)` returns `bool`: `true` when a command ran                                                   |
| `Shell.IssuedErrorMessage`            | `Shell.HasErrors` and `Shell.TryConsumeErrorMessage(out string)`                                                              |
| `Shell.Commands` (Dictionary)         | `Terminal.Shell.Commands` (read-only view)                                                                                    |
| `Shell.AddCommand(...)`               | Same name, validated inputs, returns `false` on a duplicate instead of corrupting the table                                   |

Registration moves to the `Terminal` static facade (`Terminal.Shell`, `Terminal.Log`, `Terminal.Buffer`); the shell itself is `CommandShell`.

## Behavior changes to review

- Quoted input: `"give item 12"` reaches the command as one argument. Matched single or double quotes both work; a hanging quote takes the rest of the line.
- All name comparisons are `OrdinalIgnoreCase`; nothing depends on the player's culture.
- Command names, history filtering, error queueing, and buffer wrapping keep their names but validate inputs on every public method - calls that used to misbehave silently now
  reject with a log.
- Collections come back read-only. Code that cast them to mutable collections needs its own storage.

## Known limitations

- Completion is synchronous and local; async or network providers are out of scope by design.
- Byte-level allocation counters report `Unavailable` on Unity's Mono - the allocation claims rest on a validated instrument, not raw bytes (see [Performance](performance.md)).

## Moving from DxCommandTerminal

For new projects, [install](install.md) from `https://github.com/Ambiguous-Interactive/DxTerminal.git`. Existing Git installs follow GitHub's redirect. Keep
`com.wallstop-studios.dxcommandterminal` in the manifest and `WallstopStudios.DxCommandTerminal` in your scripts. The repository move leaves both names unchanged.

Play Mode now initializes the default session before scene objects load. Register a value with `Terminal.Watch("score", () => score)` and dispose the returned handle when its owner
goes away. See the [DxTerminal roadmap](https://github.com/Ambiguous-Interactive/DxTerminal/issues/228) for the remaining inspector and input work.

## Where next

- [Install](install.md) - package setup.
- [Registering commands](commands.md) - the three registration forms.
- [API Reference](xref:WallstopStudios.DxCommandTerminal.Backend.CommandShell) - `CommandShell` and the `Terminal` facade.
