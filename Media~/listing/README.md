# Asset Store draft

| Field     | Value                                                                                             |
| --------- | ------------------------------------------------------------------------------------------------- |
| Title     | DxTerminal — In-game console for Unity                                                            |
| Publisher | Ambiguous Interactive                                                                             |
| Category  | Tools / Utilities                                                                                 |
| Price     | Free                                                                                              |
| Summary   | In-game console with typed commands, Actions, watches, and per-build control. Unity 2021.3+. MIT. |

## Description

Reproduce a bug while the game runs. Give a tester a form to run the same command, watch a value change on screen and copy the log entry for the bug report.

### Quick start

1. In an open scene, choose **GameObject > DxTerminal > Terminal**. Save the scene.
2. Enter Play mode, click the Game view and press the backtick key.
3. Type `help` and press **Enter** to see the available commands.

### Commands

Connect C# methods to commands. Use typed arguments to set a range, offer choices or supply a default. Press **Tab** to complete a name or a value. Search the log by text, filter
by severity and collapse repeated entries.

### Actions and Watches

With the Package Manager version, import **Typed Command Builder Examples** from the package's **Samples** tab. Attach `SimpleCommands` to an active GameObject. Enter Play mode,
open the terminal and choose **Actions**. Choose **heal**, enter **25**, select **ally** and choose **Run**. Look for `Healed ally for 25 HP.` in **Log**. To repeat the action at
the prompt, enter `heal 25 ally`.

Run `watch fps` to keep an eye on the frame rate with the terminal closed. Pin your own values to compare readings as you play.

### Build profiles

Choose which commands to include in the Editor, in development builds and in release builds. Assign a build profile in **Project Settings > DxTerminal > Build profiles**. The
recommended release profile keeps player commands and omits the terminal UI.

### Platforms and requirements

The source package supports Unity 2021.3 and later. Use the built-in Input Manager for keyboard control or Unity's Input System for the supplied gamepad bindings. Test the controls
on your target device.

DxTerminal skips clipboard writes on WebGL and tvOS. A browser can supply text during a paste gesture.

- Standalone and WebGL players can use keyboard input.
- Mobile games can use touch input and the on-screen keyboard.
- Console projects can bind a gamepad through the Input System. Platform access and device testing remain with the developer.

DxTerminal uses the MIT license. The fonts use the SIL Open Font License 1.1 or the Ubuntu Font Licence 1.0. See `Fonts/Third-Party Notices.txt` in the package for the license of
each family.

[Documentation](https://ambiguous-interactive.github.io/DxTerminal/) · [Source](https://github.com/Ambiguous-Interactive/DxTerminal) ·
[Support](https://github.com/Ambiguous-Interactive/DxTerminal/issues)

## Publisher notes

Keep these notes out of the description. Check the [submission guidelines](https://assetstore.unity.com/publishing/submission-guidelines) before submitting.

- Use a supported submission Editor, at least Unity 2022.3. Set the store download's minimum version to the version tested for that upload.
- Check the package license and third-party notices in the actual download. Verify the documentation and support links.
- In the AI description field, identify the tools and the contributions to this release. OpenAI Codex helped write code, tests and copy. The key images come from the project's
  design board. The screenshot command adds captions to Unity captures. Review the release history for other tools and edits before submitting.
- Check the images against the table below. Use the reviewed release build for all six screenshots.
- Get explicit maintainer approval before submitting the draft.

| Use               | PNG                                                                 | Size        | Text or content                                                     |
| ----------------- | ------------------------------------------------------------------- | ----------- | ------------------------------------------------------------------- |
| Icon              | [icon.png](icon.png)                                                | 160 × 160   | Mark only                                                           |
| Card              | [card.png](card.png)                                                | 420 × 280   | Title and publisher                                                 |
| Cover             | [cover.png](cover.png)                                              | 1950 × 1300 | Title, publisher and tagline                                        |
| Social sharing    | [Docs preview](../../Documentation~/assets/brand/dxterminal-og.png) | 1200 × 630  | External sharing only                                               |
| Screenshots 01–05 | `Media~/store/m/01.png` through `05.png`                            | 2400 × 1600 | Commands, Actions, log, watches, touch and gamepad in the Game view |
| Screenshot 06     | `Media~/store/m/06.png`                                             | 2400 × 1600 | Build profiles in the Editor                                        |
