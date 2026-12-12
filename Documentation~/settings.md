# Settings

A `TerminalSettings` asset holds shared session options. The **Panel Settings** field on `UIDocument` controls how Unity renders the UI. These two assets have different jobs.

## Share a configuration

1. Choose **Assets > Create > Wallstop Studios > DxTerminal > Terminal Settings**.
2. Name the asset and set a log capacity, history capacity and log forwarding policy.
3. Assign the same asset to the settings slot on your `TerminalUI` and `CommandPaletteUI` components.
4. Start Play Mode and run a command. Use the other surface to recall the same command.

The assigned asset takes precedence over the corresponding component fields at initialization. An empty slot uses the component's configuration. Multiple terminals share a session.
Give them the same configuration to avoid a change in capacities when another terminal enables.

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
