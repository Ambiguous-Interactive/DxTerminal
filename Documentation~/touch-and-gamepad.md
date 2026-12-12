# Touch and gamepad

The terminal accepts UI Toolkit navigation and routes from Unity's Input System. Set up a controller with your own action map, then check it in the same project and input mode as
your player build.

## Connect PlayerInput

1. Enable the Input System in **Active Input Handling** and restart the Editor if Unity asks.
2. Add a `PlayerInput` and a `TerminalPlayerInputController` alongside `TerminalUI`. Assign the terminal and the player if they live on other GameObjects.
3. Select your actions asset and enable its console map. For **Send Messages**, use the default names below on the same GameObject.
4. For custom names, choose **Invoke C Sharp Events** and set each route on the controller. A qualified name such as `Console/MoveFocus` selects a specific map. An unqualified name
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

## Narrow screens

With **Window Anchor** set to **Auto**, the terminal sits at the bottom below the narrow breakpoint. The default is 480 points. Leave **Respect Safe Area** enabled to allow space
for display cutouts. Test portrait, landscape and an open on-screen keyboard on the target device.

For a touch opener, connect a button in your game's UI to a method that calls `terminal.SetState(TerminalState.OpenSmall)`. Use `TerminalState.Closed` to dismiss it. Keep the
button reachable while the terminal is closed. See [Open the terminal](open.md) for a complete script.
