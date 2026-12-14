# Migrating from Command Terminal

DxTerminal (previously shipped as DxCommandTerminal) is a fork of [Command Terminal](https://github.com/stillwwater/command_terminal). The terminal workflow is the same: attach a
UI component, toggle with a hotkey, Tab completes, Up/Down walks history. Names and behaviors changed where the fork fixed bugs or tightened guarantees.

## Keep session settings from rc25 and 1.0.x

An existing scene with custom session fields keeps its values until you assign a settings asset. The old field names remain available to scripts and serialized scenes.

1. Open the scenes to upgrade and choose **Tools > DxTerminal > Upgrade Open Scenes**. To upgrade one terminal, select it and click **Move settings to asset** in its inspector.
2. Check the new settings assets under `Assets`. The upgrader copies the caret, button visibility and labels, log and history limits, hints, disabled commands, ignored log types,
   trace options and watch preferences. It leaves scene IDs, window layout and style packs on the components.
3. Review and save the scenes. Commit each new asset and its `.meta` file with the corresponding scene.

To upgrade a prefab, open it in Prefab Mode, select the terminal and click **Move settings to asset**. Save the prefab and commit it with the new asset and its `.meta` file.

The command skips terminals that already have a settings asset or use the built-in defaults. You can run it again safely. Undo restores component assignments and local values. The
created assets stay on disk. Check for references before removing them.

After upgrading, edit the assigned asset or clear the slot to use [project defaults](settings.md#set-project-defaults).

## API mapping

| Command Terminal                      | DxTerminal                                                                                                                |
| ------------------------------------- | ------------------------------------------------------------------------------------------------------------------------- |
| `CommandArg.Int` / `.Float` / `.Bool` | `CommandArg.TryGet<T>(out T value)` - returns `false` on bad input instead of defaulting and logging                      |
| `Shell.RegisterCommands()`            | Automatic: a source-generated catalog per assembly loads on first use (see [Source-generated registration](generator.md)) |
| `FRONTCOMMAND` methods                | Removed. Use a builder command with subcommands, or one attributed command with typed arguments                           |
| `Shell.RunCommand(line)` (void)       | `Terminal.Shell.RunCommand(line)` returns `bool`: `true` when the shell dispatches the command                            |
| `Shell.IssuedErrorMessage`            | `Shell.HasErrors` and `Shell.TryConsumeErrorMessage(out string)`                                                          |
| `Shell.Commands` (Dictionary)         | `Terminal.Shell.Commands` (read-only view)                                                                                |
| `Shell.AddCommand(...)`               | Same name, validated inputs, returns `false` on a duplicate instead of corrupting the table                               |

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

### Calling built-in commands from C#

Keep existing `Action<CommandArg[]>` delegates from 1.0.2. Pass `Array.Empty<CommandArg>()` for a command with no arguments. Only the typed overload registers with the shell.

If you tried the typed API before 1.1.0, a bare `null` now matches both the string and array overloads. Replace `BuiltInCommands.CommandHelp(null)` with
`BuiltInCommands.CommandHelp()` to list commands. Use `BuiltInCommands.CommandCopyLog()` to copy the whole log. To pass a null string explicitly, use
`BuiltInCommands.CommandHelp((string)null)` or `BuiltInCommands.CommandCopyLog((string)null)`. For a variable argument list such as `CommandLog`, pass a typed array.

## Where next

- [Install](install.md) - package setup.
- [Registering commands](commands.md) - the three registration forms.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandShell.html) - `CommandShell` and the `Terminal` facade.

## From the original console to DxTerminal

The fork adds typed argument parsing, [completions](completion.md) and [scene-owned commands](lifecycle.md). Use [Actions](actions.md) to build forms from the same command
definitions. Pin [Watches](watches.md) for recurring measurements. The terminal and [Quick launch](palette.md) share a session, so your project can offer both a full log and a
smaller command bar. See [Settings](settings.md) for session defaults and [Themes and fonts](theming.md) for appearance.

Use the [roadmap](https://github.com/Ambiguous-Interactive/DxTerminal/issues/228) to follow planned changes and the
[release notes](https://github.com/Ambiguous-Interactive/DxTerminal/releases) to check what shipped in your version.
