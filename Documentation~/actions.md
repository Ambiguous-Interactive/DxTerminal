# Actions

Use **Actions** to run a command without remembering its name or argument order. It reads the commands registered in the current shell. A change to the registry appears in the tab
without a new menu script.

## Run a scene command

1. Import **Typed Command Builder Examples** and attach `SimpleCommands` as described in [Your first command](first-command.md).
2. Open the terminal and choose **Actions**. Find **heal** in **Commands**.
3. Enter **50** for the amount and choose **ally** as the target. Check the command preview, then choose **Run**.
4. Open **Log** and look for `Healed ally for 50 HP.`. Return to **Actions** to find the command under **Recent**.

The preview uses the same argument order as the command line. If a card is unavailable, read its reason. A command can require a different audience tier or execution context.

## Find commands with subcommands

A parent command gets its own card when it has a handler. Attach `GameTimeCommands` from the sample. Choose **game** to see a list of commands in the log, or choose **game time
set** to set the hour. There is no **game time** card because that path only groups subcommands.

## Design a card

Use the [typed builder](commands.md) so the card knows which values it can accept. For example, insert these calls before `.Handler(...)` on the sample builder.

```csharp
.Group("Combat")
.Tier(CommandTier.Tester)
```

The command now appears under **Combat**. Its audience is Tester or Developer. `.HideFromActions()` removes a card from this view while keeping the command registered.

| Declaration              | What the person running the command sees |
| ------------------------ | ---------------------------------------- |
| `Arg<bool>`              | A toggle                                 |
| A set of choices         | A selection control                      |
| A numeric range          | A bounded numeric control                |
| A scene object           | A way to choose a matching object        |
| A string with no choices | A text field                             |

Use a short help sentence that explains the effect. Give optional arguments sensible defaults. Avoid putting information the user needs to keep private in a command line or an
example. The terminal can retain the line in history.

Use a short group name for phones. On narrow screens, the action count appears below the name. A name like `LevelTools` can wrap before `Tools`.

## Reuse a command

**Recent** holds up to four entries. If your project has a group named **Recent**, look for **Recent runs** at the top of the sidebar. To repeat a specific line or edit part of it,
use the history keys in [Log](open.md). For controller input, see [Touch and gamepad](touch-and-gamepad.md).
