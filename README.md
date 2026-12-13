# DxTerminal

![Your game, one command away. In-game console for Unity 2021.3 and newer.](https://raw.githubusercontent.com/Ambiguous-Interactive/DxTerminal/master/Documentation~/assets/brand/dxterminal-banner.png)

Run C# commands, inspect logs and watch live values without leaving your Unity game. Type a command in **Log**, fill out its form in **Actions** or open **Quick launch** for a
single command. Pin a value in **Watches** to keep it on screen while playing.

[Try the browser demo](https://ambiguous-interactive.github.io/DxTerminal/) · [Quick start](https://ambiguous-interactive.github.io/DxTerminal/install.html) ·
[API reference](https://ambiguous-interactive.github.io/DxTerminal/api/) · [Releases](https://github.com/Ambiguous-Interactive/DxTerminal/releases)

## Install

In Unity, open **Window > Package Manager > + > Add package from git URL** and enter the repository URL.

```text
https://github.com/Ambiguous-Interactive/DxTerminal.git
```

DxTerminal supports Unity 2021.3 and newer. The package ID is `com.wallstop-studios.dxcommandterminal`. Existing projects can keep their package ID and
`WallstopStudios.DxCommandTerminal` namespaces. See [installation options](https://ambiguous-interactive.github.io/DxTerminal/install.html) for a tarball, npm or local checkout.

## Run a command

1. Add **Terminal UI** to a GameObject in your scene. Check the [setup steps](https://ambiguous-interactive.github.io/DxTerminal/install.html) for the panel and input controller.
2. Enter Play Mode. Press the backtick key, type `help` and press Enter. Shift + backtick opens the full terminal.
3. Try `watch fps`. Close the terminal with Escape to see the frame rate on the HUD. Run `unwatch fps` to remove it.

Tab completes a command. Up and Down recall history. Filter messages in the header, or run `find timeout` and press F3 to step through matches.

## Add a command in C#

Save this file as `GameCommands.cs` in a runtime scripts folder. Enter Play Mode and run `greet Ada`. The terminal prints `Hello, Ada!`. Run `greet` to use the default.

```csharp
using WallstopStudios.DxCommandTerminal.Attributes;
using WallstopStudios.DxCommandTerminal.Backend;

public static class GameCommands
{
    [RegisterCommand("greet", Help = "Greet a player")]
    public static void Greet(string name = "player")
    {
        Terminal.Log("Hello, {0}!", name);
    }
}
```

For a command that belongs to a scene object, inherit from `TerminalCommandBehaviour`. Import **Typed Command Builder Examples** from Package Manager or follow
[Your first command](https://ambiguous-interactive.github.io/DxTerminal/first-command.html).

## Guides

| I want to                          | Start here                                                                                                                                                                                                                                    |
| ---------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Search, copy or scroll output      | [Open the terminal](https://ambiguous-interactive.github.io/DxTerminal/open.html) · [Built-in commands](https://ambiguous-interactive.github.io/DxTerminal/builtins.html)                                                                     |
| Register a command                 | [Commands](https://ambiguous-interactive.github.io/DxTerminal/commands.html) · [Arguments](https://ambiguous-interactive.github.io/DxTerminal/arguments.html) · [Lifetime](https://ambiguous-interactive.github.io/DxTerminal/lifecycle.html) |
| Use commands without typing        | [Actions](https://ambiguous-interactive.github.io/DxTerminal/actions.html) · [Touch and gamepad](https://ambiguous-interactive.github.io/DxTerminal/touch-and-gamepad.html)                                                                   |
| Inspect game state                 | [Watches](https://ambiguous-interactive.github.io/DxTerminal/watches.html) · [Quick launch](https://ambiguous-interactive.github.io/DxTerminal/palette.html)                                                                                  |
| Choose colors, text size or motion | [Themes and fonts](https://ambiguous-interactive.github.io/DxTerminal/theming.html) · [Settings](https://ambiguous-interactive.github.io/DxTerminal/settings.html)                                                                            |
| Prepare a player                   | [Build profiles](https://ambiguous-interactive.github.io/DxTerminal/build-profiles.html) · [Performance](https://ambiguous-interactive.github.io/DxTerminal/performance.html)                                                                 |
| Upgrade an existing project        | [Migration](https://ambiguous-interactive.github.io/DxTerminal/migration.html) · [Changelog](CHANGELOG.md)                                                                                                                                    |

Looking for a section from the longer README? Use the [topic map](https://ambiguous-interactive.github.io/DxTerminal/topics.html) or
[browse the Markdown guides on GitHub](https://github.com/Ambiguous-Interactive/DxTerminal/tree/master/Documentation~).

Earlier versions showed the [Hotkeys inspector](https://raw.githubusercontent.com/Ambiguous-Interactive/DxTerminal/master/Media/Hotkeys.png) and
[Managed Stripping Level in Player Settings](https://raw.githubusercontent.com/Ambiguous-Interactive/DxTerminal/master/Media/ManagedStrippingLevel.png). You can also watch the
[original demo (GIF, 7.5 MiB)](https://raw.githubusercontent.com/Ambiguous-Interactive/DxTerminal/master/Media/demo.gif).

## License and origin

DxTerminal is a fork of [Command Terminal](https://github.com/stillwwater/command_terminal), originally inspired by [Jonathan Blow's console](https://youtu.be/N2UdveBwWY4).
Released under the [MIT license](LICENSE).

## Disclosure

> DxTerminal builds on the original Command Terminal project. The initial development of this fork was entirely human-authored, involving months of code study, refactoring,
> testing, and refinement. Recent development is LLM-assisted, including generated code. I, wallstop, heavily review user-facing code changes and will continue to do so, but those
> changes should no longer be understood as entirely human-authored. This approach makes continued development practical within the time I can commit and allows faster iteration.
>
> This project is MIT licensed and will remain so. There are no plans for paid features, subscriptions, or mechanisms for charging users. This disclosure is provided so you can
> decide whether the project fits your preferences.
