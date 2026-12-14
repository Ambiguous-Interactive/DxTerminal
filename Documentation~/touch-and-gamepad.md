# Touch and gamepad

The **GameObject > DxTerminal > Terminal** menu sets up keyboard and gamepad controls for projects with the Input System enabled. To keep existing bindings,
[connect your own map](#connect-an-existing-map).

## Connect PlayerInput

To configure an existing object or switch from the legacy Input Manager, follow these steps.

1. Enable the Input System in **Active Input Handling** and restart the Editor if Unity asks.
2. Add **Terminal UI**, then **Player Input** on the same GameObject. Check that **Terminal Player Input Controller** is present and **Terminal Keyboard Controller** is disabled.
3. In **Player Input**, set **Actions** to `Runtime/CommandTerminal/Input/DxTerminal.inputactions` inside the package. Choose **DxTerminal** as the default map.
4. Choose **Send Messages** or **Invoke C Sharp Events** for **Behavior**. Enter Play Mode with the gamepad connected.
5. Hold **View** and **Menu** together for one second. Release them, then press the right shoulder button to open **Actions**. Repeat the hold to close the terminal.

| Control                    | Action                                         |
| -------------------------- | ---------------------------------------------- |
| D-pad or left stick        | Move focus. Hold to repeat.                    |
| Left or right shoulder     | Switch tabs.                                   |
| North face button          | Edit values in Actions.                        |
| South or east face button  | Confirm or cancel.                             |
| Backtick, Shift + backtick | Toggle the small or full terminal.             |
| Tab, Shift + Tab           | Cycle through completions forward or backward. |
| Up, Down                   | Browse command history.                        |
| Enter or keypad Enter      | Run the current line.                          |
| Escape                     | Close the terminal.                            |

In **Actions**, follow the outline to the active card. The strip below the cards shows the current gamepad bindings. The south button selects a group, changes a switch or runs the
command when **Run** has focus. The strip hides when you type or use a pointer. Disabled actions have no prompt.

## Connect an existing map

Assign your own actions asset and enable its console map. For **Send Messages**, use the default action names below on the same GameObject. For custom names, choose **Invoke C
Sharp Events** and set each route on the controller. A qualified name such as `Console/MoveFocus` selects a specific map. An unqualified name checks the current map first.

Give each route its own action. Avoid binding both a gameplay action and the console toggle to the same unmodified input while the console is visible.

| Default action                              | Input          | Result                                              |
| ------------------------------------------- | -------------- | --------------------------------------------------- |
| `ToggleSmall`, `ToggleFull`                 | Button         | Open the chosen height or close that view.          |
| `Close`                                     | Button         | Close the terminal.                                 |
| `Navigate`                                  | Value, Vector2 | Move focus with a stick or D-pad. Hold to repeat.   |
| `Submit`                                    | Button         | Activate the focused control or run the input line. |
| `Cancel`                                    | Button         | Leave the current field or close the terminal.      |
| `NextTab`, `PreviousTab`                    | Button         | Switch between Log, Actions and Watches.            |
| `EditValues`                                | Button         | Edit values in Actions.                             |
| `HandlePrevious`, `HandleNext`              | Button         | Browse command history.                             |
| `CompleteCommand`, `ReverseCompleteCommand` | Button         | Cycle through completions.                          |
| `EnterCommand`                              | Button         | Run the current line.                               |

## Try the controller

Open **Actions** and select a command with a text field. Press **EditValues** and move focus to that field. Press **Cancel** to return to the active group, then press it again to
close the terminal. If focus is already outside a text field in Actions, one press closes the terminal.

In **Log** and **Watches**, **Cancel** returns focus to the command line. If the command line already has focus, it closes the terminal. Release the stick to neutral before
navigating again.

Enabled, bound actions take over the corresponding UI Toolkit events in this terminal. Other documents keep their own navigation.

## Narrow screens

In **Layout**, set **Anchor** to **Auto**. Open **Narrow screens** to check **Breakpoint** and **Safe area**. The terminal moves to the bottom below the breakpoint (480 points by
default). Keep **Safe area** on to allow space for display cutouts. Test portrait and landscape with the on-screen keyboard open.

In a [build profile](build-profiles.md#open-the-terminal-on-a-touch-screen), enable **Three-finger tap** or **Corner button** for a development build. For a custom button, call
`terminal.SetState(TerminalState.OpenSmall)`. Use `TerminalState.Closed` to close the terminal. Keep the button in reach while the terminal is closed. See
[Open the terminal](open.md) for a complete script.

## Avoid double input

When adding components in the Editor, add `TerminalUI` before `PlayerInput`. Check that only one controller handles the same keys. If you add `PlayerInput` in code, disable the
polled keyboard controller yourself.

A character key bound to a command stays available to the focused text field. The two terminal toggles are exceptions. Use a **Button** action for a toggle. A Value action can send
one message on press and another on release, immediately closing the terminal again.

The polled keyboard controller checks Close, Enter, Previous, Next, Toggle Full, Toggle Small, reverse completion and forward completion in that order. PlayerInput follows its
enabled actions. For custom behavior, subclass the controller and override a protected method such as `Navigate(Vector2)` or `Submit(bool)`.
