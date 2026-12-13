---
name: terminal-theming
description: Work with DxCommandTerminal themes - TerminalThemeAsset authoring, TerminalThemePack and TerminalFontPack assets, Styles USS/TSS stylesheets, theme persistence, and the Editor custom inspectors and asset postprocessors. Use when adding or editing themes/fonts, generating theme sheets, changing theme properties, or debugging theme stylesheet resolution.
metadata:
  category: Feature
---

# Terminal Theming

## Asset model

| Asset       | Class                                                     | Role                                                                         |
| ----------- | --------------------------------------------------------- | ---------------------------------------------------------------------------- |
| Theme pack  | `TerminalThemePack` (`Runtime/CommandTerminal/Themes/`)   | Named set of UI Toolkit style values (colors, sizes) applied to `TerminalUI` |
| Font pack   | `TerminalFontPack` (`Runtime/CommandTerminal/Themes/`)    | Bundle of `FontAsset`s selectable per terminal                               |
| Theme asset | `TerminalThemeAsset` (`Runtime/CommandTerminal/Themes/`)  | Authoring asset that generates a sibling `.uss` on import                    |
| Stylesheets | `Styles/*.uss`, `Styles/*.tss`                            | Base USS (`BaseStyles.uss`), theme settings TSS chain                        |
| Persistence | `TerminalThemeConfiguration(s)`, `TerminalThemePersister` | Saved/serialized theme selections and per-theme overrides                    |

Built-in packs ship as ScriptableObject assets under `Packs/Themes/` and `Packs/Fonts/`.

## Theme assets (generated sheets)

New theme assets start with the 21 Dx Dark roles. The Inspector checks the serialized colors against the same contrast pairs as the shipped-theme gate. Generated USS includes
widget aliases for theme pack discovery. Old assets still generate their original widget colors.

`TerminalThemeAssetPostProcessor` writes `<AssetName>.uss` on import:

- Generated sheets carry the `TerminalThemeAsset.GeneratedMarkerPrefix` first-line stamp; only marker-carrying files are overwritten or deleted. A hand-written sheet sharing the
  asset's name is preserved with a warning.
- Writes are content-compared first (EOL-normalized; generated output is `\n`), so unchanged imports never rewrite or re-import.
- Unity 6000.4 derives asset GUIDs from paths: a rename mints a fresh stylesheet identity no matter what (verified live - `MoveAsset` cannot preserve it), so packs referencing the
  old file need reassignment. The stale sheet is cleaned up on rename.
- Sheet reads/deletes never `File.Exists`-guard before acting: `TerminalThemeAsset.TryReadText` (try/catch, null on missing/unreadable) is the read; `File.Delete` no-ops for
  missing files. An exists-check before an act on the same path is a check-then-act race.
- `OnPostprocessAllAssets` batches over every imported asset: filter with `AssetDatabase.GetMainAssetTypeAtPath` (metadata-only) before `LoadAssetAtPath` (deserializes). Keep the
  handler allocation-light and exception-safe - a thrown exception aborts Unity's whole import batch.

## How styling flows

1. `TerminalUI` (UI Toolkit) resolves the active `TerminalThemePack`.
2. `TerminalThemeStyleSheetHelper` (Editor helper) builds/patches USS variables from pack data; runtime styling reads the resolved `Styles/TerminalSettings.asset` + TSS chain
   (`TerminalThemeSettings-Base.tss` -> `UnityDefaultRuntimeTheme.tss`).
3. `TerminalThemePersister` loads/saves user theme configuration; `TerminalThemeConfigurations` holds the known set. Theme changes in-editor apply live when
   `Track Changes In Editor` is on.

## Adding a theme pack

1. Create a `TerminalThemePack` asset under `Packs/Themes/` (follow existing asset naming).
2. Populate the style values; give the theme a unique, user-facing name (`ThemeNameHelper` guards collisions).
3. Add the asset to the pack list references as needed by your setup.
4. Create `.meta` files alongside the asset - see [create-unity-meta](../create-unity-meta/SKILL.md).

## Editing stylesheets

- Prefer adding/overriding USS variables in the theme pack over editing `BaseStyles.uss`; base styles are shared by all themes.
- Keep selectors minimal and stable - `TerminalUI` queries elements by name; renaming UI elements requires updating selectors in the same change.
- `BaseStyles.uss` reads semantic `--dxt-*` roles. Use bare `var(--role)` references so older Unity can resolve defined colors.
- `LegacyColors.uss` preserves widget colors for sheets that only supply legacy variables. Keep those variables in that stylesheet when editing a legacy rule.
- `npm --prefix tooling~ run lint:theme-palette-tokens` checks BaseStyles role names, legacy palette defaults, and shipped theme variables. It also requires a `.dxt-legacy` rule
  for each role-colored palette, header, search, chip, input and signature-line selector in `BaseStyles.uss`.
- The same lint keeps controls consistent. Buttons, chips, tabs, palette rows and the input and search fields give all four border sides one value. Draw an indicator such as the
  current tab's accent bar as a child element. Input text never takes an error or warning color.
- The log and search use `var(--text-selection-overlay)` because Unity paints native selection over the glyphs. Generated sheets derive the tint from the surface and text-selection
  roles. Classic sheets can override the inherited tint. Check both the selected letters and the background after blending the tint. Classic command echoes use the corrected log
  colors for syntax. The command and Quick launch inputs draw syntax above the selection and use `var(--dxt-text-selection)` or `var(--button-hover-bg)` in Classic. Check the
  letters and the highlight in rendered frames.
- UI Toolkit has no `:focus-within`, so input state is a class on the container: `input-container--focused` and `palette-input-container--focused` select `selection-line`;
  `palette-input-container--failed` selects `error-line` and comes after the focused rule, so it wins while the input holds focus. Focused buttons get an `accent` border and keep
  their fill.

## Responsive layout settings

- Device-dependent layout thresholds belong in serialized per-terminal Window settings, alongside `maxHeight` and `smallTerminalRatio`, rather than shared session settings or
  private constants. `narrowWindowBreakpoint` and `narrowWindowMinimumHeight` use UI Toolkit points; zero disables the corresponding behavior and negative runtime writes act as
  zero.
- Recompute responsive classes and height targets together when geometry or settings change. A width-change callback alone misses a breakpoint edit at an unchanged width.
- Keep the narrow small-window floor bounded by the configured full height, except the wrapped-controls plus log-row bound, which may raise full height up to the viewport height.
  Validate the effective runtime value as well as supplying inspector attributes.
- Test defaults, threshold equality, runtime edits without a resize, geometry changes, disabled/invalid values, and oversized floors through the rendered terminal tree.

## Editor inspection

`TerminalThemePackEditor` and `TerminalFontPackEditor` provide custom inspectors (pack contents, available commands to ignore for terminals via `TerminalUIEditor`). When adding
serialized fields to packs, update the corresponding editor so the field stays editable and validated.

## WebGL / stripping notes

Theme packs are assets (not reflection-resolved), so they are unaffected by managed stripping; font assets must be referenced by a pack to survive stripping in builds.
