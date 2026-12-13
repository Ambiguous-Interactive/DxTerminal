# Built-in commands

Run `help` for the commands registered in your current session. Run `help find` for a single command. The tables below show the package defaults. Your project can disable commands,
add its own or skip all built-ins. See [Settings](settings.md) and [Build profiles](build-profiles.md).

Brackets mark an optional argument. Leave them out when you type a command. Quote values that contain spaces.

## Read and share the log

| Command                | Tier      | Effect                                                                    |
| ---------------------- | --------- | ------------------------------------------------------------------------- |
| `help [command]`       | Player    | List commands or print help for one command.                              |
| `find [text]`          | Player    | Filter the log by text. Run `find` again to step through the matches.     |
| `clear-filter`         | Player    | Remove the log filter.                                                    |
| `copy-last`            | Player    | Copy the newest output line, skipping the trailing command echo.          |
| `copy-log [count]`     | Player    | Copy the most recent lines, or all buffered output if you omit the count. |
| `clear-console`        | Player    | Empty the log.                                                            |
| `clear-history`        | Developer | Empty command history without adding this command to it.                  |
| `log-terminal message` | Developer | Write the message directly to the terminal.                               |
| `log message`          | Developer | Write the message to Unity through `Debug.Log`.                           |
| `trace`                | Developer | Print the stack trace for the previous message when available.            |

Before you share a copied log, check for account identifiers, local paths and private values.

## Appearance

| Command            | Tier      | Effect                                 |
| ------------------ | --------- | -------------------------------------- |
| `list-themes`      | Player    | Show the available themes.             |
| `get-theme`        | Player    | Print the current theme.               |
| `set-theme name`   | Player    | Switch to a theme in the current pack. |
| `set-random-theme` | Developer | Choose a random theme.                 |
| `list-fonts`       | Player    | Show the available fonts.              |
| `get-font`         | Player    | Print the current font.                |
| `set-font name`    | Player    | Switch to a font in the current pack.  |
| `set-random-font`  | Developer | Choose a random font.                  |

See [Themes and fonts](theming.md) for text size, motion, High Contrast and persistence.

## Live values

| Command                   | Tier      | Effect                                              |
| ------------------------- | --------- | --------------------------------------------------- |
| `watches`                 | Player    | List visible watches and their most recent samples. |
| `watch name`              | Player    | Pin a value to the HUD. Try `watch fps`.            |
| `unwatch name`            | Player    | Unpin a watch without removing its getter.          |
| `set-variable name value` | Developer | Set a shell variable.                               |
| `get-variable name`       | Developer | Read one variable.                                  |
| `list-variables`          | Developer | Print all variable names and values.                |
| `clear-variable name`     | Developer | Remove one variable.                                |
| `clear-all-variables`     | Developer | Remove every variable.                              |

## Execution

| Command            | Tier      | Effect                                                                         |
| ------------------ | --------- | ------------------------------------------------------------------------------ |
| `time command`     | Developer | Run a command and report how long it took.                                     |
| `time-scale value` | Developer | Change Unity's `Time.timeScale`. Use `time-scale 1` to return to normal speed. |
| `no-op`            | Developer | Do nothing. Useful for checking a binding.                                     |
| `quit`             | Player    | Stop Play Mode in the Editor or request application exit in a player.          |
