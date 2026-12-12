# Build profiles

Decide which commands to include before you build a player. A command's audience, its allowed execution environments and whether its implementation ships are separate choices.

## Describe the audience

| Tier      | Typical use                                                                                   |
| --------- | --------------------------------------------------------------------------------------------- |
| Player    | Options or help intended for everyone.                                                        |
| Tester    | Quality assurance commands for test builds.                                                   |
| Developer | Diagnostics and tools for the development team. This is the default for new builder commands. |

`Terminal.Shell.ActiveTier` defaults to `CommandTier.Developer`. The [Actions](actions.md) tab uses this value to explain unavailable cards. [Watches](watches.md) uses it to filter
visible entries. Changing the tier alone leaves handler code in the player.

## Restrict where a command runs

A command can run in Editor Edit Mode, Editor Play Mode or the player. Use the [typed builder](commands.md) to specify the environments it accepts. This example adds a diagnostic
in Play Mode in the Editor.

```csharp
CommandBuilder.Create("inspect-level", "Print the current level name")
    .Tier(CommandTier.Developer)
    .Contexts(CommandExecutionContexts.EditorPlayMode)
    .Handler((context, arguments) =>
    {
        Terminal.Log(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
    });
```

Pass the resulting builder to `Register` in a `TerminalCommandBehaviour`. If the implementation must stay out of a release, place its code and registration in an Editor-only
assembly or guard both with the appropriate compile-time condition. Hiding a card, changing a tab or disabling a key binding leaves other command entry points.

## Check the release

- Build the same player configuration you plan to ship, including the intended scripting backend and stripping level.
- Run `help`, try Tab completion and inspect Actions and Watches. Check the contents against your release list.
- Enter a removed command directly and verify that the handler cannot run. Check shipped assemblies for code that should have been excluded.
- Review [source generation and stripping](generator.md) when a command works in the Editor but disappears in your player.
