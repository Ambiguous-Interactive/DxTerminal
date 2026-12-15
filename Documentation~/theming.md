# Themes and fonts

Select a theme and font in the Terminal UI Inspector. Change them in Play Mode to test the result against your game.

## Theme and font packs

A `TerminalThemePack` asset lists `Themes` (style sheets) and their `ThemeNames`. A `TerminalFontPack` asset lists `Fonts`. The built-in packs live under `Packs/`; add your own
assets to extend either list.

New terminals use the Dx pack. To use the older themes, select **Classic Themes** in the Terminal UI inspector. This pack replaces Everything and preserves existing asset
references. The theme picker shows the lowest text contrast for themes that keep their legacy colors.

Check Classic themes against a bright scene and a dark scene. If text contrast falls below 4.5:1, the terminal can adjust the text color in Quick launch results, validation
messages, Actions previews, watch readings and the header. The command field and Quick launch check the prompt, hints and typed text against the input background. The preview
checks each command against the input field on its card. The header checks each tab, the search hint and the severity chips against their own backgrounds. Suggestions use the text
color for the current row state. The header, suggestions and results can also use a solid background. When the scene makes Watches hard to read, the grid and pinned readings use
the theme's solid button background. If that background is translucent too, they use the panel color at full opacity. These changes leave the theme asset intact.

Try the theming commands in Play Mode. Run `list-themes` and `list-fonts` to see the names in the active packs. With the Dx pack, run `set-theme dx-paper` for a light background.

### Check your theme colors

Select one theme asset. For an older asset, use **Convert legacy theme** to create a copy with color roles. Keep the original until you have compared the two.

1. In **Live preview**, turn **Bright scene** on and off to check the prompt and log against a light and a dark background.
2. Edit a role with its color picker. The **WCAG** column shows the ratio for the weakest pair relative to its threshold. **APCA** shows lightness contrast for the same pair. Hover
   over a result to see the details.
3. Select **Repair failing roles** to adjust colors on this asset. Review the result in the preview and in your scene. Use **Undo** to restore the previous values.
4. If a role still fails, check the background color and opacity. The inspector tests black, gray and white backgrounds. A game scene can have other colors.

### Keep selected font styles

On a font pack, use **Add fonts** to import references from a folder. Leave **Styles** empty to include every style. To remove references, expand **Remove fonts**, choose the
styles and select **Remove selected styles**. Removing Bold alone keeps SemiBold and BoldItalic. This only changes the pack.

## High Contrast, text size and motion

The Dx pack includes **Dx Dark**, **Dx Paper**, **Phosphor** and **Dx High Contrast**. To increase separation between text and its background, run `set-theme dx-high-contrast`.
Return to the default with `set-theme dx-dark`. Try the result with the log, a selected command and the completion list.

| Size   | Text  | Log row | Hint row |
| ------ | ----- | ------- | -------- |
| Small  | 13 px | 22 px   | 24 px    |
| Medium | 15 px | 26 px   | 28 px    |
| Large  | 18 px | 32 px   | 34 px    |

**Text** applies to log messages, command input and the controls and previews in Actions. Descriptions and argument types in Actions use 11, 13 and 15 px for Small, Medium and
Large.

**Log row** and **Hint row** show the base heights for messages and completion suggestions. All sizes use UI Toolkit points at 1x scale. Wrapped text can increase row height.
Narrow windows use taller rows at the smaller sizes.

**None** removes motion. **Subtle** opens in 120 ms and closes in 100 ms. **Snappy** opens in 60 ms and closes in 50 ms. Use **None** for an immediate transition. The runtime name
for **None** is `TerminalMotionPreset.Off`.

```csharp
terminal.SetTextSize(TerminalTextSize.Large);
terminal.SetMotionPreset(TerminalMotionPreset.Off);
```

Watch names and values use the log font size. Sources and pinned readings use 12, 14 and 16 px at Small, Medium and Large. On narrow screens, Large uses 15 px for sources.

### Check the controls in your game

1. Set the text size to **Large**. Open [Quick launch](palette.md), enter a command prefix and check the selected result.
2. In a narrow window, check a long [log entry](open.md#inspect-a-busy-log) and its actions. Verify that the prompt and the [touch keys](touch-and-gamepad.md#narrow-screens) stay
   above the keyboard.
3. Open [Actions](actions.md) with a gamepad. Follow the focus outline from the group to an argument and then to **Run**. Keep a text label for each important color or symbol.

DxTerminal does not register a screen reader hierarchy. High Contrast and text size change the display. Test spoken controls separately if your game uses TalkBack or VoiceOver.

## Choose a font for your game

New **Terminal UI** components use **JetBrains Mono**. Existing components keep their assigned font packs. For proportional text, choose **IBM Plex Sans**. Both packs ship in
`Packs/Fonts`. Changing the font affects the whole terminal.

For additional scripts, the larger packs include these fonts.

- `MPLUS1Code-Regular` covers many CJK characters and kana. Find it in `Large`, `Everything-Basic`, and `Everything-All`.
- `NanumGothicCoding-Regular` covers Hangul and kana. Find it in `Everything-Basic` and `Everything-All`.

### Emoji and missing glyphs

DxTerminal keeps the text you enter. The font determines what you see. The package includes no color emoji font. A symbol such as a rocket (U+1F680) can appear as a box even when
copying the line preserves the original character.

1. Choose a font that contains the characters your game uses. In the import settings for both fonts, set **Characters** to **Dynamic** and enable **Include Font Data**. Select
   **Apply**. These settings let Unity load the glyphs in the player.
2. Select **Assets > Create > DxTerminal > Font Pack**. Add your main font to **Fonts**. To fill gaps, assign a second font to **Symbols**. Leave **Symbols** empty to keep the
   platform defaults.
3. In the Terminal UI inspector, select that pack and font. In Play Mode, `list-fonts` shows the names accepted by `set-font`.
4. Paste a representative string into the input and log the same string in a player build. Check both surfaces. Test joined emoji and flags as complete sequences.

Try either of these examples with JetBrains Mono as the main font. Both fallback fonts come with DxTerminal. Run the command at the Developer tier.

| Assign to **Symbols**       | Command                  | What to look for in the log |
| --------------------------- | ------------------------ | --------------------------- |
| `SourceCodePro-Regular.ttf` | `log-terminal Bot 🤖 🔒` | A monochrome robot and lock |
| `B612Mono-Regular.ttf`      | `log-terminal Sky ☀ ☁`   | A sun and cloud             |

Select and copy the symbols from the log to check the text. For the rocket, assign a dynamic font that includes U+1F680. The first missing symbol can allocate a dynamic atlas. The
fallback leaves the project's panel settings unchanged.

For a keycap such as 1️⃣, DxTerminal checks the Symbols font for the enclosing mark (U+20E3). A font with individual symbols may still lack the combined glyph or its color layers.
Use a text label alongside any symbol that conveys important information.

## Switching at runtime

Call these methods on a `TerminalUI` instance. Set `persist: true` to update the component's stored choice. To save between game sessions, use a
[`TerminalThemePersister`](#persisting-across-sessions).

```csharp
terminal.SetTheme("dx-paper", persist: true);
terminal.SetFont(myFont, persist: true);
```

Theme names come from the pack, so the exact list depends on which pack asset the terminal uses.

`SetRandomTheme()` and `SetRandomFont()` pick an entry from the pack and return what they picked. `CurrentTheme`, `CurrentFriendlyTheme`, and `CurrentFont` read the current state.

Theme names are matched with `ThemeNameHelper`, so case does not matter.

## Persisting across sessions

The [setup menu](install.md) adds `TerminalThemePersister` to the terminal. If you set up a terminal by hand, add this component to the same GameObject.

At startup, the component loads the saved theme and font from `Application.persistentDataPath/DxCommandTerminal/TerminalTheme.json`. It matches the names against the assigned
packs. If you change a theme or font while the file loads, your new choice takes priority. An empty file starts with the terminal's current settings. Terminals with different IDs
keep separate choices in the same file.

With **Save Periodically** on, the component checks for changes every **Save Period** seconds, even when the game is paused. It saves only the theme and font. To restore text size
and motion between sessions, save them in your game's preferences and call `SetTextSize` and `SetMotionPreset` when you load them.

## Where next

- [Quick-launch bar](palette.md) - the palette follows the same theme.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.UI.TerminalUI.html) - `TerminalUI.SetTheme`, `SetFont`, and friends.
