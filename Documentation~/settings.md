# Settings

A `TerminalSettings` asset holds shared session options. The **Panel Settings** field on `UIDocument` controls how Unity renders the UI. These two assets have different jobs.

## Share a configuration

1. Open **Edit > Project Settings > DxTerminal**. Set log and history capacities and choose which logs to forward.
2. Select **Select settings asset** to locate the project default. Commit the asset, its `.meta` file and the updated Player Settings with your project.
3. Leave the settings slots on new `TerminalUI` and `CommandPaletteUI` components empty to use the project default.
4. Enter Play mode and run a command. Use the other surface to recall the same command.

To override the default in one scene, choose **Assets > Create > DxTerminal > Terminal Settings**. Assign that asset to both components. They share a session, so give them the same
configuration.

An assigned asset wins. A terminal with custom settings from an older version keeps them until you [upgrade the scene](migration.md#session-settings-and-windows). New components
with an empty slot use the project default. Without a project asset, the built-in defaults apply.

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

For the optional Run button and custom size and close labels from 1.0.x, see [window controls](migration.md#window-controls).

## Per terminal

Set **Max Height**, **Small Terminal Ratio**, **Window Anchor**, the narrow breakpoint and **Respect Safe Area** on the terminal. Give each terminal a distinct ID if you want
[separate saved themes and fonts](theming.md). See [Watches](watches.md) for sample code and [Build profiles](build-profiles.md) for release checks.
