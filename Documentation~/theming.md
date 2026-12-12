# Themes and fonts

Themes are style sheets; fonts are TrueType assets. Both ship as ScriptableObject packs, and the terminal reads everything through them - no per-code style mutations.

## Theme and font packs

A `TerminalThemePack` asset lists `Themes` (style sheets) and their `ThemeNames`. A `TerminalFontPack` asset lists `Fonts`. The built-in packs live under `Packs/`; add your own
assets to extend either list.

New terminals use the Dx pack. To use the older themes, select **Classic Themes** in the Terminal UI inspector. This pack replaces Everything and preserves existing asset
references. The theme picker shows the lowest text contrast for themes that keep their legacy colors.

`list-themes` and `list-fonts` print every entry in the active packs.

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
2. Select **Assets > Create > Wallstop Studios > DxTerminal > Font Pack**. Add the font to **Fonts**.
3. In the Terminal UI inspector, select that pack and font. In Play Mode, `list-fonts` shows the names accepted by `set-font`.
4. Paste a representative string into the input and log the same string in a player build. Check both surfaces. Test joined emoji and flags as complete sequences.

A font with individual symbols may still lack the combined glyph or its color layers. Use a text label alongside any symbol that conveys important information.

## Switching at runtime

`TerminalUI` exposes both switches. `persist: true` stores the choice for next session:

```csharp
terminal.SetTheme("Dracula", persist: true);
terminal.SetFont(myFont, persist: true);
```

Theme names come from the pack, so the exact list depends on which pack asset the terminal uses.

`SetRandomTheme()` and `SetRandomFont()` pick an entry from the pack and return what they picked. `CurrentTheme`, `CurrentFriendlyTheme`, and `CurrentFont` read the current state.

Theme names are matched with `ThemeNameHelper`, so case does not matter.

## Persisting across sessions

Add a `TerminalThemePersister` component next to the `TerminalUI`:

- It saves the terminal's font and theme to `Application.persistentDataPath/DxCommandTerminal/TerminalTheme.json`.
- On start it hydrates the terminal from that file.
- With `Save Periodically` on, it writes within `Save Period` seconds of any change.

Each terminal persists by its `id`, so several terminals keep separate choices.

## Where next

- [Quick-launch bar](palette.md) - the palette follows the same theme.
- [API Reference](xref:WallstopStudios.DxCommandTerminal.UI.TerminalUI) - `TerminalUI.SetTheme`, `SetFont`, and friends.
