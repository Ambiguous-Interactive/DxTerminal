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

1. Add **Terminal UI** to an active GameObject. Check for a **UI Document** on the same object.
2. Check the document's **Panel Settings**. If empty, assign `Styles/TerminalSettings.asset` from the package. The panel needs a theme style sheet to render.
3. Check the terminal's theme and font packs. If either is missing, assign `Packs/Themes/Dx.asset` and `Packs/Fonts/JetBrains Mono.asset`.
4. Use **Terminal Keyboard Controller** for the default shortcuts. For an actions asset, follow [Connect PlayerInput](touch-and-gamepad.md#connect-playerinput).

## Try it

Enter Play Mode. Use the backtick key to open the terminal, or Shift + backtick for the full window. Type `help` and press Enter. Press Up to recall the command. The same toggle
closes its window while a text field has focus. Escape closes the terminal when no list needs dismissal.

Next, [add your first command](first-command.md) or [explore the log](open.md). If you prefer a single input without the full terminal, set up [Quick launch](palette.md).
