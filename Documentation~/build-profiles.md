# Build profiles

Decide which commands to include before you build a player. A command's audience, its allowed execution environments and whether its implementation ships are separate choices.

## Choose a profile

Open **Project Settings > DxTerminal > Build profiles** and create a profile or select an existing one. Without a profile, the terminal UI and all three tiers stay enabled. A
settings asset assigned to one scene cannot change the build.

| Preset         | Editor and Development | Release                          |
| -------------- | ---------------------- | -------------------------------- |
| Recommended    | All tiers, with UI     | Player tier only, no terminal UI |
| Player console | All tiers, with UI     | Player tier only, with UI        |

Configure opening gestures separately for each build. The profile controls whether keyboard, touch and gamepad bindings may open the terminal. Turning off these bindings still lets
a player close an open terminal.

## Open the terminal on a touch screen

Both presets enable the three-finger tap in Development builds. Place three fingers on the screen and lift them within 350 ms. Dragging or adding a fourth finger cancels the tap.
Enable **Corner button** in Development to show an opener at the lower left of the safe area. It moves up when the Watches HUD uses that corner. Without a profile, both gestures
stay off. **Touch bindings** controls your own Input System actions independently.

On a narrow screen, the terminal sits above the reported keyboard area. Tap **Tab** to complete, **↑** or **↓** to recall a command and **Esc** to close.

## Describe the audience

| Tier      | Typical use                                                                                   |
| --------- | --------------------------------------------------------------------------------------------- |
| Player    | Options or help intended for everyone.                                                        |
| Tester    | Quality assurance commands for test builds.                                                   |
| Developer | Diagnostics and tools for the development team. This is the default for new builder commands. |

`Terminal.Shell.ActiveTier` starts at the highest enabled tier or `CommandTier.Player` if all tiers are off. With all tiers off, the shell rejects commands at every tier. The
[Actions](actions.md) tab uses this value to explain unavailable cards. [Watches](watches.md) uses it to filter visible entries. Changing the tier alone leaves handler code in the
player.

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

## Strip or disable commands

Choose the allowed tiers, UI and opening devices for each build. **Strip** removes the excluded command references from the generated catalog and the linker manifest. IL2CPP can
then remove unreferenced handlers. **Disable** keeps the handlers and the shell reports an error if you run an excluded command. Handlers without a Player context are excluded from
player discovery in both modes. `EditorOnly` removes the Player context and `DevelopmentOnly` maps to the Developer tier.

Mono keeps the IL. The build cannot strip commands registered with a builder or remove a handler your own code still calls. A disabled tier still prevents shell dispatch. If a
method must never ship, exclude both the method and its registration at compile time. A smaller `ActiveTier` changes what the UI shows. The profile still limits dispatch if code
raises that value.

## Select a profile in CI

Select the profile before the player build. Pass a populated `BuildPlayerOptions` through `Configure` to include the symbols in that compilation. Keep this code in an Editor
assembly.

```csharp
using UnityEditor;
using UnityEditor.Build.Reporting;
using WallstopStudios.DxCommandTerminal.Backend;

public static class GameBuild
{
    public static BuildReport Build(TerminalBuildProfile profile, BuildPlayerOptions options)
    {
        TerminalBuild.UseProfile(profile);
        try
        {
            return BuildPipeline.BuildPlayer(TerminalBuild.Configure(options));
        }
        finally
        {
            TerminalBuild.UseProfile(null);
        }
    }
}
```

The override applies to the next player build. The `finally` block clears it even if the build stops before preprocessing.

## Check the release

- Build the same player configuration you plan to ship, including the intended scripting backend and stripping level.
- Run `help`, try Tab completion and inspect Actions and Watches. Check the contents against your release list.
- Enter a removed command directly and verify that the handler cannot run. Check shipped assemblies for code that should have been excluded.
- Review [source generation and stripping](generator.md) when a command works in the Editor but disappears in your player.
