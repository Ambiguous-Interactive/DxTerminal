# Settings

A `TerminalSettings` asset holds shared session options. The **Panel Settings** field on `UIDocument` controls how Unity renders the UI. These two assets have different jobs.

## Set project defaults

1. Open **Edit > Project Settings > DxTerminal**. Unity creates a settings asset under `Assets` and adds it to the player's preloaded assets. Existing preloads stay in place.
2. Set the log capacity, history capacity and log forwarding policy. Use **Select settings asset** to find the file.
3. Save the project. Commit the asset, its `.meta` file and the updated `ProjectSettings/ProjectSettings.asset` together.

A new terminal and Quick launch use those settings without a component assignment. If you never open the settings page, the package uses the built-in defaults.

Use [Build profiles](build-profiles.md) in Project Settings to choose command tiers, opening gestures and whether the console appears in a player build.

## Share a configuration

1. Choose **Assets > Create > DxTerminal > Terminal Settings**.
2. Name the asset and edit the session options.
3. Assign the same asset to the settings slot on your `TerminalUI` and `CommandPaletteUI` components.
4. Start Play Mode and run a command. Use the other surface to recall the same command.

A settings asset on a component takes precedence over the project default. Terminals share a session. Give them the same configuration to keep capacities consistent.

An existing terminal with customized session fields and an empty settings slot keeps its local configuration. Quick launch also keeps a customized local shortcut. An assigned asset
overrides those local values. [Upgrade the component](migration.md#keep-session-settings-from-rc25-and-10x) to edit the values in an asset. The window size, theme and font stay on
the terminal.

For the optional Run button and custom size and close labels from 1.0.x, see [window controls](migration.md#window-controls).

## Try settings during Play Mode

On the running terminal, expand **Play Mode overrides** to try a different hint mode or adjust the log buffer. Leave **Track Changes In Editor** enabled. These controls edit the
running component and leave the asset alone. A UI rebuild reapplies the assigned or project asset. Edit the asset to keep a change for the next run.

## Defaults

| Setting                       | Default                    | When to change it                                                                            |
| ----------------------------- | -------------------------- | -------------------------------------------------------------------------------------------- |
| Log buffer size               | 256                        | Increase to keep earlier output through large bursts.                                        |
| History buffer size           | 512                        | Limit how many submitted commands can be recalled.                                           |
| Skip same commands in history | On                         | Turn off to keep consecutive identical submissions.                                          |
| Reset state on init           | Off                        | Turn on to rebuild the session at terminal startup. Review [command lifetime](lifecycle.md). |
| Log Unity messages            | Off                        | Turn on to include Unity messages in the terminal.                                           |
| Stack trace mode              | All                        | Choose Errors and Warnings or Disabled to spend less time collecting traces.                 |
| Ignore default commands       | Off                        | Turn on when you supply the full command set.                                                |
| Disabled commands             | Empty                      | Exclude specific commands from automatic registration.                                       |
| Ignored log types             | Empty                      | Exclude message categories at ingestion. Header filters only change what is visible.         |
| Cursor blink rate             | 666 ms                     | Adjust the interval between caret visibility changes.                                        |
| Palette toggle hotkey         | Ctrl + Space               | Choose a shortcut that leaves game controls available.                                       |
| Watches HUD                   | On, bottom right, six rows | Choose the corner and how many pinned values appear when closed.                             |
| Watches sample rate           | 4 Hz                       | Adjust the tradeoff between freshness and main-thread cost.                                  |

## Per terminal

Set **Max Height**, **Small Terminal Ratio**, **Window Anchor**, the narrow breakpoint and **Respect Safe Area** on the terminal. Give each terminal a distinct ID if you want
[separate saved themes and fonts](theming.md). See [Watches](watches.md) for sample code and [Build profiles](build-profiles.md) for release checks.
