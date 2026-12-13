# Upgrade to DxTerminal

This guide targets **DxTerminal 1.1.0**. Start here if your project uses DxCommandTerminal rc25 or 1.0.x. If you use the original Command Terminal, see
[the API mapping](#api-mapping).

On Unity 2021.3, rc25 can fail to compile where it sets `cursorIndex` or `selectIndex`. Update the package reference before opening scenes. The current package handles the older
text field API.

## Moving from DxCommandTerminal

1. Commit the project, including scene, prefab and package lock files. Record which custom commands, theme, input bindings and log limits you use.
2. For a Git install, change the URL for `com.wallstop-studios.dxcommandterminal` to `https://github.com/Ambiguous-Interactive/DxTerminal.git`. Pin the revision you are testing.
   Once the tag is available, append `#v1.1.0` to the URL. Keep the package ID and the `WallstopStudios.DxCommandTerminal` namespaces. For a tarball or local package,
   [replace the existing install](install.md).
3. Let Unity finish importing. Check for script errors and review the registration defaults below. Existing command delegates and saved button labels still work.
4. Open your existing scenes outside Play mode. Keep the existing terminal and its input bindings. Run **Tools > DxTerminal > Upgrade Open Scenes**. Review each changed component
   and asset before you save. Repeat for any unloaded scenes.
5. Enter Play mode. Open the terminal, run `help`, test a custom command and check the theme and keyboard shortcuts. Save, reopen and repeat. Run the same checks in a development
   build. Check separately which commands a release player can run.

To roll back, restore the original package reference, lock file, scripts and scenes together. Remove only new assets that those scenes no longer reference. Restore their `.meta`
files when restoring assets.

Examples use the `Attributes`, `Backend` and `UI` namespaces under `WallstopStudios.DxCommandTerminal`. Some changes apply only to features added after rc25.

## Session and scene commands

The shell exists before the first scene's `Awake`. To clear log entries, history and shell variables at a specific point in your game, call `Terminal.Reset()`. It keeps the
registered commands. The legacy `resetStateOnInit` setting can still replace the shell on startup. Turn it off when you move the reset into your own code.

```csharp
// Before
public void Configure(TerminalUI terminal)
{
    terminal.resetStateOnInit = true;
}
```

```csharp
// After
public void StartNewRound()
{
    Terminal.Reset();
}
```

Unity keeps imported samples under `Assets` when you update a package. Keep the original sample assembly definition with a 1.0.2 import. If you want the new sample code, back up
any edits and replace the old import. Two copies of the same sample assembly conflict.

For scene commands, you can now use the runtime base class without importing any samples. Keep the `RegisterCommands` override and calls to `Register`. The base class handles
enable, disable and shell replacement. Remove any extra registration in `Start`. See [command lifetime](lifecycle.md).

```csharp
// Before v1.0.2
public abstract class MatchCommands : WallstopStudios.DxCommandTerminal.Samples.TerminalCommandSample
{
}
```

```csharp
// After
public abstract class MatchCommands : TerminalCommandBehaviour
{
}
```

## Command permissions and contexts

`EditorOnly` and `DevelopmentOnly` still map to the new options during registration. Replace the obsolete flags. **Contexts** controls where a command runs. **Tier** lets a build
profile keep or remove it.

```csharp
// Before
[RegisterCommand("audit", EditorOnly = true, DevelopmentOnly = true)]
public static void Audit(CommandArg[] args)
{
    Terminal.Log("Audit started");
}
```

```csharp
// After
[RegisterCommand("audit",
    Contexts = CommandExecutionContexts.EditorEditMode | CommandExecutionContexts.EditorPlayMode,
    Tier = CommandTier.Developer)]
public static void Audit(CommandArg[] args)
{
    Terminal.Log("Audit started");
}
```

In 1.0.x the default for an attribute or a short `CommandInfo` constructor was `CommandExecutionContextSets.All`. The new default, `Gameplay`, covers Editor Play mode and players.
Only opt into `EditorEditMode` for commands that can safely run outside Play mode.

```csharp
// Before v1.0.2
public static void Report(CommandArg[] args)
{
    Terminal.Log("Report started");
}

public CommandInfo Describe()
{
    return new CommandInfo(Report, 0, 0, "Start a report", "");
}
```

```csharp
// After
public static void Report(CommandArg[] args)
{
    Terminal.Log("Report started");
}

public CommandInfo Describe()
{
    return new CommandInfo(Report, null, null, CommandExecutionContextSets.All,
        0, 0, "Start a report", "");
}
```

Use the same explicit set on an attribute with `Contexts = CommandExecutionContextSets.All` to keep all three environments. Review the [build profile](build-profiles.md) before
exposing a command to players.

### Player builds and input

An upgrade keeps all three command tiers and the terminal UI available until you assign a build profile. Check your release configuration before switching to **Recommended**. Its
Release settings keep the Player tier and omit the terminal UI. Choose **Player console** if players need to open the terminal.

For a scripted build, call `TerminalBuild.UseProfile` before compiling the player. Pass your options through [TerminalBuild.Configure](build-profiles.md#select-a-profile-in-ci).
Test the shipped player with each allowed input device. Existing scenes can keep their action maps. See [Touch and gamepad](touch-and-gamepad.md) for the package bindings and
optional three-finger tap.

## Direct calls to built-ins

A prompt command such as `time-scale 0.5` still takes text. The `CommandArg[]` overloads remain available for existing delegates. Use typed arguments for new C# calls, such as
`CommandClearConsole()` and `CommandSetTheme("dx-paper")`. `CommandTime` still takes `CommandArg[]` to preserve quoted arguments.

If you use reflection, specify the parameter types when you look up an overloaded method. For optional arguments, call `CommandHelp()` or pass a `CommandArg[]` variable. A bare
`null` can match more than one overload.

```csharp
// Before
public void SlowMotion()
{
    BuiltInCommands.CommandTimeScale(new[] { new CommandArg("0.5") });
}
```

```csharp
// After
public void SlowMotion()
{
    BuiltInCommands.CommandTimeScale(0.5f);
}
```

Existing calls to `CommandExecutionContextsExtensions.HasFlagNoAlloc` and `value.HasFlagNoAlloc(flag)` both work. If your enum already has a `HasFlagNoAlloc` extension, use
`[EnumHelpers(GenerateFlagExtension = false)]`. You can still call the generated method on the helper class.

## Session settings and windows

### Bring settings forward from rc25

Open the scenes you want to update and choose **Tools > DxTerminal > Upgrade Open Scenes**. Review and save the scenes. To update a single terminal, select it and choose **Move
settings to asset** in the Inspector.

The upgrader copies custom session values to a new `TerminalSettings` asset in `Assets` and assigns it to the terminal. It keeps your button labels, caret, log and history limits,
hints, disabled commands, ignored log types, trace options and watch preferences. Scene IDs, window layout and style packs stay on their components. It skips terminals with an
assigned asset and terminals with current defaults. You can run the command again safely. Review prefab overrides separately.

Undo restores the scene assignments and local values. The new assets stay on disk. Remove an unused asset only after checking that no other component references it.

You can keep using an old scene without upgrading. Its local overrides stay active. After upgrading, edit the assigned asset or clear its slot to use **Project Settings >
DxTerminal**.

Open **Project Settings > DxTerminal** to create or edit the project default. To override it, create an asset with **Assets > Create > DxTerminal > Terminal Settings** and assign
it to the component. Edit the asset before entering Play mode. See [Settings](settings.md) for precedence.

```csharp
// Before
public void ConfigureHints(TerminalUI terminal)
{
    terminal.makeHintsClickable = false;
}
```

```csharp
// After
public void ConfigureHints(TerminalSettings settings)
{
    settings.makeHintsClickable = false;
}
```

### Motion

On the first load, DxTerminal maps the average of the old opening and closing durations to a preset. Up to 27.5 ms selects None. Up to 82.5 ms selects Snappy. Longer durations
select Subtle. `easeInCurve` and `easeOutCurve` no longer control the animation. Choose **None** (`Off` in code), **Snappy** or **Subtle**. If your game used custom curves, check
the result in Play mode.

```csharp
// Before
public void DisableMotion(TerminalUI terminal)
{
    terminal.easeInTime = 0f;
    terminal.easeOutTime = 0f;
}
```

```csharp
// After
public void DisableMotion(TerminalUI terminal)
{
    terminal.SetMotionPreset(TerminalMotionPreset.Off);
}
```

### Window controls

The header provides size and close controls. The scene upgrade preserves `showGUIButtons`, `runButtonText`, `smallButtonText`, `fullButtonText` and `closeButtonText` in the
settings asset. These fields are hidden in the Inspector. You can still set them in code.

When `showGUIButtons` is on, the header uses your saved labels. The Run button appears beside a nonempty command if its label has text. For a separate toolbar, bind buttons to
`ToggleSmall`, `ToggleFull`, `Close` or `EnterCommand`.

```csharp
// Before
public void ShowButtons(TerminalUI terminal)
{
    terminal.showGUIButtons = true;
    terminal.closeButtonText = "Dismiss";
}
```

```csharp
// After
public void Dismiss(TerminalUI terminal)
{
    terminal.Close();
}
```

### Quick launch

New `CommandPaletteUI` components use 40-pixel rows. Check the visible row count if a prefab still stores 30.

```csharp
// Before v1.0.2
public void SetRows(CommandPaletteUI palette)
{
    palette.rowHeight = 30f;
}
```

```csharp
// After
public void SetRows(CommandPaletteUI palette)
{
    palette.rowHeight = 40f;
}
```

## Themes and menus

Move editor scripts and saved menu paths from `Wallstop Studios/DxCommandTerminal/Theme Pack` to `DxTerminal/Theme Pack`. The Font Pack menu moved the same way. Use **Assets >
Create > DxTerminal** for new assets.

Select a legacy `TerminalThemeAsset` in the Project window and choose **Assets > DxTerminal > Convert Legacy Theme**. The converter creates a separate asset. Check its contrast,
add it to your theme pack and verify it before removing the old asset.

For a hand-written USS sheet, keep the original class name. Replace the old widget variables with color roles. Start with the complete role set in `Styles/Themes/DxThemes.uss` and
check the terminal and Quick launch together.

```css
/* Before */
.night-theme {
    --terminal-bg: #0d1117;
    --input-field-bg: #0a0e13;
}
```

```css
/* After */
.night-theme {
    --dxt-surface: #0d1117;
    --dxt-input: #0a0e13;
}
```

## Original Command Terminal

DxTerminal (previously shipped as DxCommandTerminal) is a fork of [Command Terminal](https://github.com/stillwwater/command_terminal). The terminal workflow is the same: attach a
UI component, toggle with a hotkey, Tab completes, Up/Down walks history. Names and behaviors changed where the fork fixed bugs or tightened guarantees.

## API mapping

| Command Terminal                      | DxTerminal                                                                                                                |
| ------------------------------------- | ------------------------------------------------------------------------------------------------------------------------- |
| `CommandArg.Int` / `.Float` / `.Bool` | `CommandArg.TryGet<T>(out T value)` - returns `false` on bad input instead of defaulting and logging                      |
| `Shell.RegisterCommands()`            | Automatic: a source-generated catalog per assembly loads on first use (see [Source-generated registration](generator.md)) |
| `FRONTCOMMAND` methods                | Removed. Use a builder command with subcommands, or one attributed command with typed arguments                           |
| `Shell.RunCommand(line)` (void)       | `Terminal.Shell.RunCommand(line)` returns `bool`: `true` when a command ran                                               |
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
