# Install

DxTerminal supports Unity 2021.3 and newer. It works with the built-in render pipeline, URP and HDRP. The generator runs at compile time. The runtime supports the .NET Standard and
.NET Framework API compatibility levels.

These guides follow the `master` branch. Install from Git to use the controls and packs shown here. If you use the 1.0.2 release, the package appears as **DxCommandTerminal**.
Follow the [1.0.2 setup steps](https://github.com/Ambiguous-Interactive/DxTerminal/blob/v1.0.2/Documentation~/install.md#open-the-terminal) for that version.

## Install from Git

Open **Window > Package Manager**, choose **+ > Add package from git URL** and paste the repository URL.

```text
https://github.com/Ambiguous-Interactive/DxTerminal.git
```

The package appears as **DxTerminal**. Its identifier is `com.wallstop-studios.dxcommandterminal`. Keep this identifier when updating an existing project.

## Other installation options

- **Release archive**. Download the matching package from [Releases](https://github.com/Ambiguous-Interactive/DxTerminal/releases). For a `.tgz`, choose **Add package from
  tarball** in Package Manager. Import a `.unitypackage` from **Assets > Import Package > Custom Package**.
- **Scoped registry**. Open **Project Settings > Package Manager > Scoped Registries**. Add a registry named `npm` with URL `https://registry.npmjs.org` and scope
  `com.wallstop-studios.dxcommandterminal`. In Package Manager, select that package and choose a version.
- **Local checkout**. Clone the repository. Choose **Add package from disk** and select its `package.json`. Keep `Runtime`, `Editor`, `Packs`, `Styles`, `Fonts` and their metadata
  together. The packs reference fonts and styles by GUID.

## Add a terminal

1. Choose **GameObject > DxTerminal > Terminal** in an open scene. Save the scene.
2. Enter Play Mode and focus the Game view. Press **backtick** for a small terminal or **Shift + backtick** for full height.
3. Enter `help` and press **Enter**. Press **Escape** to close the terminal.

The menu sets the panel theme and input controls. With the Input System or Both, it adds Player Input and the package action map. With the legacy Input Manager, it adds a keyboard
controller. To use your own panel, assign its Theme Style Sheet to `Styles/TerminalThemeSettings-Base.tss`.

## Run your own command

Exit Play Mode. Create `Assets/HelloGameCommand.cs` and replace the file contents with this code.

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

Wait for Unity to compile. Open the terminal in Play Mode, run `hello-game` and look for `Hello from the game!` in the log. Unity discovers this static command without a scene
component.

For a gamepad, [try the package controls](touch-and-gamepad.md). To add arguments, validation and completion, [register a typed command](first-command.md).

## Choose a theme and placement

To customize a new terminal before you add it, open **Tools > DxTerminal > Setup...**. Use this window in place of the GameObject menu for that scene.

1. Choose **Top**, **Bottom** or **Auto**. Auto opens a bottom sheet on narrow screens.
2. Preview a theme. Leave **Also add Quick launch** on if you want the compact command bar.
3. To try the example commands, select **Import sample commands** when available. The window leaves existing samples alone.
4. Select **Create terminal**, then save the scene. The window uses [the project settings asset](settings.md#set-project-defaults) and creates one if needed.

Use **Undo** to remove the new scene object. Project settings and imported files remain in the project.

## Configure an existing object

Add **Terminal UI** to an active GameObject. Check the **UI Document** and **Panel Settings**. If an existing setup is missing references, assign `Styles/TerminalSettings.asset` on
the document and `Packs/Themes/Dx.asset` and `Packs/Fonts/JetBrains Mono.asset` on the terminal. For a custom map,
[connect PlayerInput](touch-and-gamepad.md#connect-an-existing-map).

Next, [explore the log](open.md) or set up [Quick launch](palette.md) for a single command bar.
