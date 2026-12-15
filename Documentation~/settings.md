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
3. Assign the same asset to **Session > Override** on your `TerminalUI` and `CommandPaletteUI` components.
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

| Section         | Setting                     | Default      | Use                                                                       |
| --------------- | --------------------------- | ------------ | ------------------------------------------------------------------------- |
| Log and history | Log entries                 | 256          | Keep more output during large bursts.                                     |
| Log and history | History entries             | 512          | Limit how many commands you can recall.                                   |
| Log and history | Skip consecutive duplicates | On           | Turn off to recall consecutive copies of the same command.                |
| Log and history | Include Unity messages      | Off          | Show Unity messages in the terminal.                                      |
| Log and history | Stack traces                | All          | Choose Errors And Warnings or Disabled to collect fewer traces.           |
| Log and history | Ignored log types           | Empty        | Drop these messages before the log stores them.                           |
| Input           | Caret                       | `›`          | Choose the prompt character.                                              |
| Input           | Blink time (ms)             | 666          | Set the interval between cursor blinks.                                   |
| Input           | Show hints                  | While typing | Choose when to show [completion hints](completion.md#hints-and-previews). |
| Input           | Make hints clickable        | On           | Select a hint with the pointer.                                           |
| Input           | Quick launch                | Ctrl + Space | Choose a shortcut that leaves game controls available.                    |
| Watches         | Show pinned values          | On           | Show pinned values when the terminal closes.                              |
| Watches         | Corner                      | Bottom Right | Position the heads-up display.                                            |
| Watches         | Max rows                    | 6            | Limit how many pinned values appear.                                      |
| Watches         | Samples (Hz)                | 4            | Set how often the terminal reads the values each second.                  |
| Commands        | Reset state on start        | Off          | Reset [command state](lifecycle.md) at startup and on re-enable.          |
| Commands        | Ignore built-in commands    | Off          | Supply your own command set.                                              |
| Commands        | Disabled commands           | Empty        | Exclude specific commands from automatic registration.                    |

## Per terminal

In **Layout**, choose **Anchor**, **Full height** and **Small height**. The small height is a percentage of the full height. Expand **Narrow screens** to change **Breakpoint**,
**Min height** and **Safe area**. See [Touch and gamepad](touch-and-gamepad.md#narrow-screens).

Choose a unique **Session > Terminal ID** for [separate saved themes and fonts](theming.md). See [Watches](watches.md) for sample code and [Build profiles](build-profiles.md) for
release checks.
