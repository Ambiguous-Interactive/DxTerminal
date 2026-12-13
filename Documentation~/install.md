# Install

DxTerminal supports Unity 2021.3 and newer. It works with the built-in render pipeline, URP and HDRP. The generator runs at compile time. The runtime supports the .NET Standard and
.NET Framework API compatibility levels.

## Install from Git

Open **Window > Package Manager**, choose **+ > Add package from git URL** and paste the repository URL.

```text
https://github.com/Ambiguous-Interactive/DxTerminal.git
```

The package appears as **DxTerminal**. Its identifier is `com.wallstop-studios.dxcommandterminal`. Keep this identifier when updating an existing project.

## Add a terminal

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

Exit Play mode. Create `Assets/HelloGameCommand.cs` and replace the file contents with this code.

```csharp
using WallstopStudios.DxCommandTerminal.Attributes;
using WallstopStudios.DxCommandTerminal.Backend;

public static class HelloGameCommand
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

Try [typed arguments](first-command.md), [explore the log](open.md) or [use the shipped gamepad bindings](touch-and-gamepad.md).

## Configure an existing GameObject

For an existing terminal, keep your bindings. To assemble a terminal by hand, follow these steps.

1. Add **Terminal UI** to an active GameObject. Check for a **UI Document** on the same object.
2. Check the document's **Panel Settings**. If empty, assign `Styles/TerminalSettings.asset` from the package. The panel needs a theme style sheet to render.
3. Check the terminal's theme and font packs. If either is missing, assign `Packs/Themes/Dx.asset` and `Packs/Fonts/JetBrains Mono.asset`.
4. Use **Terminal Keyboard Controller** for the default shortcuts. For an actions asset, follow [Connect PlayerInput](touch-and-gamepad.md#connect-playerinput).

## Other installation options

- **Release archive**. Download the matching package from [Releases](https://github.com/Ambiguous-Interactive/DxTerminal/releases). For a `.tgz`, choose **Add package from
  tarball** in Package Manager. Import a `.unitypackage` from **Assets > Import Package > Custom Package**.
- **Scoped registry**. Open **Project Settings > Package Manager > Scoped Registries**. Add a registry named `npm` with URL `https://registry.npmjs.org` and scope
  `com.wallstop-studios.dxcommandterminal`. In Package Manager, select that package and choose a version.
- **Local checkout**. Clone the repository. Choose **Add package from disk** and select its `package.json`. Keep `Runtime`, `Editor`, `Packs`, `Styles`, `Fonts` and their metadata
  together. The packs reference fonts and styles by GUID.
