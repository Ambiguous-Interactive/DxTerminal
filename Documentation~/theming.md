# Themes and fonts

Select a theme and font in the Terminal UI Inspector. Change them in Play Mode to test the result against your game.

## Theme and font packs

A `TerminalThemePack` asset lists `Themes` (style sheets) and their `ThemeNames`. A `TerminalFontPack` asset lists `Fonts`. The built-in packs live under `Packs/`; add your own
assets to extend either list.

New terminals use the Dx pack. To use the older themes, select **Classic Themes** in the Terminal UI inspector. This pack replaces Everything and preserves existing asset
references. The theme picker shows the lowest text contrast for themes that keep their legacy colors.

`list-themes` and `list-fonts` print every entry in the active packs.

## High Contrast, text size and motion

The Dx pack includes **Dx Dark**, **Dx Paper**, **Phosphor** and **Dx High Contrast**. To increase separation between text and its background, run `set-theme dx-high-contrast`.
Return to the default with `set-theme dx-dark`. Try the result with the log, a selected command and the completion list.

| Text size | Log and input type | Base log row | Completion row |
| --------- | ------------------ | ------------ | -------------- |
| Small     | 13 px              | 22 px        | 24 px          |
| Medium    | 15 px              | 26 px        | 28 px          |
| Large     | 18 px              | 32 px        | 34 px          |

Watch names and values use the log font size. Sources and pinned readings use 12, 14 and 16 px at Small, Medium and Large. On narrow screens, Large uses 15 px for sources.

Actions uses the same sizes for group names, command names, controls and previews. Descriptions and type labels use 11, 13 and 15 px for Small, Medium and Large.

These sizes are UI Toolkit points at 1x scale. Wrapped text can increase row height. Narrow windows use a larger minimum for the smaller log rows.

**None** removes motion. **Subtle** opens in 120 ms and closes in 100 ms. **Snappy** opens in 60 ms and closes in 50 ms. Use **None** for an immediate transition. The runtime name
for **None** is `TerminalMotionPreset.Off`.

```csharp
terminal.SetTextSize(TerminalTextSize.Large);
terminal.SetMotionPreset(TerminalMotionPreset.Off);
```

## Choose a font for your game

Try **JetBrains Mono** for the command line and **IBM Plex Sans** for proportional text. Both packs ship in `Packs/Fonts`. Changing the terminal font affects the whole terminal.
For additional scripts, the larger packs include these fonts.

- `MPLUS1Code-Regular` covers many CJK characters and kana. Find it in `Large`, `Everything-Basic`, and `Everything-All`.
- `NanumGothicCoding-Regular` covers Hangul and kana. Find it in `Everything-Basic` and `Everything-All`.

### Emoji and missing glyphs

Each shipped font pack includes a monochrome [Noto Emoji](https://github.com/google/fonts/tree/main/ofl/notoemoji) fallback. The terminal keeps your selected font for characters it
can draw. It checks the fallback for missing symbols such as 🚀 (U+1F680). The input, log and Quick launch bar use the same pack. Copying preserves the original characters.

The fallback loads its own glyph atlas when a symbol first appears. It leaves the project's panel settings alone. To use your own fallback, assign the **Emoji Fallback** field on a
custom font pack. Leave it empty to rely on your panel's fonts. Color, combined sequences and flags depend on the font and the target platform.

To add a writing system that your font lacks, follow these steps.

1. Import a font that contains the characters your game uses and that Unity can render on the target platform.
2. Select **Assets > Create > DxTerminal > Font Pack**. Add the font to **Fonts**.
3. In the Terminal UI inspector, select that pack and font. In Play Mode, `list-fonts` shows the names accepted by `set-font`.
4. Paste a representative string into the input and log the same string in a player build. Check both surfaces. Test joined emoji and flags as complete sequences.

A font with individual symbols may still lack the combined glyph or its color layers. Use a text label alongside any symbol that conveys important information.

## Switching at runtime

`TerminalUI` exposes both switches. `persist: true` stores the choice for next session:

```csharp
terminal.SetTheme("dx-paper", persist: true);
terminal.SetFont(myFont, persist: true);
```

Theme names come from the pack, so the exact list depends on which pack asset the terminal uses.

`SetRandomTheme()` and `SetRandomFont()` pick an entry from the pack and return what they picked. `CurrentTheme`, `CurrentFriendlyTheme`, and `CurrentFont` read the current state.

Theme names are matched with `ThemeNameHelper`, so case does not matter.

## Persisting across sessions

Check for a `TerminalThemePersister` next to `TerminalUI`. Add one if it is missing.

- It saves the terminal's font and theme to `Application.persistentDataPath/DxCommandTerminal/TerminalTheme.json`.
- On start it hydrates the terminal from that file.
- With `Save Periodically` on, it writes within `Save Period` seconds of any change.

Each terminal persists by its `id`, so several terminals keep separate choices.

## Where next

- [Quick-launch bar](palette.md) - the palette follows the same theme.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.UI.TerminalUI.html) - `TerminalUI.SetTheme`, `SetFont`, and friends.
