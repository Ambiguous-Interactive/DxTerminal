# Touch and gamepad

With the Input System or Both selected in **Active Input Handling**, [create a terminal](install.md#add-a-terminal) to get the **DxTerminal** action map and **Player Input**. The
legacy Input Manager uses keyboard shortcuts.

## Use the shipped gamepad bindings

Hold View and Menu together for one second to toggle the terminal. Move with the D-pad or left stick. The shoulder buttons switch tabs. In Actions, use the north face button to
edit values, the south button to confirm and the east button to cancel.

When you use a pad in **Actions**, the strip below the cards shows the bound buttons. Follow the outline to the active card. The south button selects a group, flips a switch or
runs the command when **Run** has focus. The strip hides when you type or use a pointer. A disabled action has no prompt.

The same map supports backtick, Shift + backtick, Tab, Shift + Tab, Up, Down, Enter and Escape.

## Connect PlayerInput

1. Enable the Input System in **Active Input Handling** and restart the Editor if Unity asks.
2. Add a `PlayerInput` and a `TerminalPlayerInputController` alongside `TerminalUI`. Assign the terminal and the player if they live on other GameObjects.
3. Assign `Runtime/CommandTerminal/Input/DxTerminal.inputactions` from the package and select **DxTerminal** as the default map. Choose **Invoke C Sharp Events**. Disable the
   polled keyboard controller to avoid duplicate input.
4. To use your own actions asset, enable its console map. For **Send Messages**, use the default names below on the same GameObject.
5. For custom names, choose **Invoke C Sharp Events** and set each route on the controller. A qualified name such as `Console/MoveFocus` selects a specific map. An unqualified name
   checks the current map first.

Give each route its own action. Avoid binding both a gameplay action and the console toggle to the same unmodified input while the console is visible.

| Default action                              | Input          | Result                                                 |
| ------------------------------------------- | -------------- | ------------------------------------------------------ |
| `ToggleSmall`, `ToggleFull`                 | Button         | Open the chosen height or close that view.             |
| `Close`                                     | Button         | Close the terminal.                                    |
| `Navigate`                                  | Value, Vector2 | Move focus with a stick or D-pad. Hold to repeat.      |
| `Submit`                                    | Button         | Activate the focused control or run the input line.    |
| `Cancel`                                    | Button         | Return to command input, then close on the next press. |
| `NextTab`, `PreviousTab`                    | Button         | Switch between Log, Actions and Watches.               |
| `EditValues`                                | Button         | Edit values in Actions.                                |
| `HandlePrevious`, `HandleNext`              | Button         | Browse command history.                                |
| `CompleteCommand`, `ReverseCompleteCommand` | Button         | Cycle through completions.                             |
| `EnterCommand`                              | Button         | Run the current line.                                  |

## Try the controller

Toggle the terminal, switch to **Actions**, move to an available command and press Submit. Try editing its values and canceling. After Cancel, release the stick to neutral before
navigating again. Enabled, bound actions take over the corresponding UI Toolkit events in this terminal. Other documents keep their own navigation.

## Open by touch

Choose **Recommended** or **Player console** in [Build profiles](build-profiles.md) to enable **Three-finger tap** for Development players. Touch the screen with three fingers and
lift them within 350 ms. A drag or a fourth finger cancels the gesture.

Enable **Corner button** under Development for a visible opener. It sits above the lower left safe edge and moves up when the Watches HUD uses that corner. Projects without a
profile leave both openers off. **Touch bindings** controls your own Input System actions separately.

## Narrow screens

With **Window Anchor** set to **Auto**, the terminal sits at the bottom below the narrow breakpoint. The default is 480 points. Leave **Respect Safe Area** enabled to allow space
for display cutouts. Test portrait, landscape and an open on-screen keyboard on the target device.

The terminal sits above the keyboard area reported by the device. Tap **Tab** to complete, **↑** and **↓** to recall commands, and **Esc** to close.

For a custom touch opener, connect a button in your game's UI to a method that calls `terminal.SetState(TerminalState.OpenSmall)`. Use `TerminalState.Closed` to dismiss it. Keep
the button reachable while the terminal is closed. See [Open the terminal](open.md) for a complete script.

## Avoid double input

When adding components in the Editor, add `TerminalUI` before `PlayerInput`. Check that only one controller handles the same keys. If you add `PlayerInput` in code, disable the
polled keyboard controller yourself.

A character key bound to a command stays available to the focused text field. The two terminal toggles are exceptions. Use a **Button** action for a toggle. A Value action can send
one message on press and another on release, immediately closing the terminal again.

The polled keyboard controller checks Close, Enter, Previous, Next, Toggle Full, Toggle Small, reverse completion and forward completion in that order. PlayerInput follows its
enabled actions. For custom behavior, subclass the controller and override a protected method such as `Navigate(Vector2)` or `Submit(bool)`.
