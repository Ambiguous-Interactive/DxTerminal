# Install

DxTerminal is a Unity package. It supports Unity 2021.3 and newer.

## Install the package

- Git URL: `Window > Package Manager > + > Add package from git URL`, then enter `https://github.com/Ambiguous-Interactive/DxTerminal.git`.
- Tarball: download `com.wallstop-studios.dxcommandterminal-*.tgz` from the repository's [Releases](https://github.com/Ambiguous-Interactive/DxTerminal/releases) page, then
  `+ > Add package from tarball`.
- Local checkout: `+ > Add package from disk...`, then pick the `package.json` in a clone of this repository.

## Open the terminal

1. Choose **GameObject > DxTerminal > Terminal** in an open scene. Save the scene.
2. Enter Play mode and focus the Game view. Press **backtick** for a small terminal or **Shift + backtick** for full height.
3. Enter `help` and press **Enter**. Press **Escape** to close the terminal.

The menu wires a themed UI Document and the active input backend. With the Input System or Both, it adds Player Input and the package action map. With the legacy Input Manager, it
adds a keyboard controller. To use your own panel, assign its Theme Style Sheet to `Styles/TerminalThemeSettings-Base.tss`.

## Choose a layout and theme

Use **Tools > DxTerminal > Setup...** instead of the creation menu to preview Dx Dark, Dx Paper, Phosphor or High Contrast. Choose Top or Bottom to pin the terminal. Auto switches
to a bottom sheet on narrow screens.

Leave **Also add Quick launch** checked to open the command palette with **Ctrl + Space**. Select **Import sample commands** to add the package examples under `Assets/Samples`. The
window leaves an existing sample import alone. Choose **Create terminal** and save your scene.

## Run your own command

Exit Play mode. Create `Assets/GameCommands.cs` and replace the file contents with this code.

```csharp
using WallstopStudios.DxCommandTerminal.Attributes;
using WallstopStudios.DxCommandTerminal.Backend;

public static class GameCommands
{
    [RegisterCommand("hello-game", Help = "Check the terminal")]
    public static void Hello(CommandArg[] args)
    {
        Terminal.Log("Hello from the game!");
    }
}
```

Wait for Unity to compile. Open the terminal in Play mode, run `hello-game` and look for `Hello from the game!` in the log. Unity discovers this static command without a scene
component.

## Use a gamepad

The creation menu configures the gamepad with the Input System. To wire an existing object, assign `Runtime/CommandTerminal/Input/DxTerminal.inputactions` to a `PlayerInput` beside
`TerminalPlayerInputController`. Select the **DxTerminal** default map. Use **Send Messages** or **Invoke C Sharp Events** and disable the polled keyboard controller to avoid
duplicate input.

Hold View and Menu together for one second to toggle the terminal. Use the D-pad or left stick to move, the shoulder buttons to switch tabs, the north face button to edit values,
the south button to confirm and the east button to cancel. The same map includes backtick, Shift + backtick, Tab, Shift + Tab, Up, Down, Enter and Escape.

## Try it

- `help` lists registered commands.
- Up and Down cycle the history.
- Tab completes commands and argument values.
