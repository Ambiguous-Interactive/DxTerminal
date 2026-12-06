# Visual restore target (#472)

This branch holds everything that track F (#472-#478) needs, with no Claude login or other account. Do not delete the branch or the tag `visual-restore-target-v3`.

## Files

| Path | What it is |
| --- | --- |
| `captures/visual-restore/target-*.png` | Target screenshots. F6 compares against these. |
| `captures/visual-restore/current-*.png` | Current state, from the PR #471 graphics CI run. Each image is labeled Before and After; the After half is current `master`. |
| `boards/visual-restore/target-*.html` | Static HTML of each target. Open it in a browser. Fonts come from Google Fonts; offline, the browser uses fallback fonts. |
| `source/visual-restore/*.dc.html` | Board sources. Their scripts make them interactive: tabs, chips, typing, arrow keys, Tab, Enter and Esc. |
| `source/visual-restore/tokens.json` | Role values for Dx Dark, Dx Paper, Phosphor, Dx High Contrast, and the two Classic sheets that define roles (Dimmed, Eldritch Horror). Also the Classic mapping and the contrast pairs. |
| `source/visual-restore/contrast.py` | Checks `tokens.json` with the method of `ThemeContrast.Measure` and the limits of `ThemeContrastTests`. The repo tests are the real gate. |
| `source/visual-restore/render.py` + `harness.js` | Regenerate every PNG and HTML file above. |

## Targets

| State | Capture |
| --- | --- |
| Audit of the drift | `target-audit.png` |
| Role table | `target-tokens.png` |
| Terminal, Log tab | `target-terminal-dark.png`, `-paper.png`, `-phosphor.png` |
| Terminal, Warnings and Messages chips off | `target-terminal-dark-chips-off.png` |
| Quick launch, typing a prefix (`capture`) | `target-ql-dark.png`, `-paper.png`, `-phosphor.png` |
| Quick launch, empty input | `target-ql-dark-empty.png` |
| Quick launch, second row selected | `target-ql-dark-second-row.png` |
| Quick launch, unknown word, then Enter | `target-ql-dark-no-match.png` |

Every Quick launch capture also shows two side panels: "text selected" and "no match after Enter". Browsers do not draw an underline inside an `<input>`, so the live left panel shows the unknown word without its wavy underline. The "no match" side panel shows the intended result.

The boards show Dx themes only. A Classic theme must have the same structure as Dx Dark in the same state: the prompt, the input border, row selection, the chips and the error block. Its colors come from its own sheet through `LegacyColors.uss`. "Default Classic" means `dark-theme` (`Styles/Themes/DarkTheme.uss`).

## Rules

1. One accent per theme. It marks the prompt, the caret, focus and the current-tab indicator. Its only fill is the primary Run button in the Actions tab (DESIGN.md 3.2).
2. A command name (token 0) that a registered command still starts with is `ink` while you type. A command name that cannot match gets `error-text` and a wavy underline. Argument validation is unchanged (DESIGN.md 4.1 and 4.5). Status colors never sit on a selection fill.
3. Every widget has the same structure in every theme. Dx themes fill the `--dxt-*` roles. Legacy-only Classic sheets reach the same widgets through `LegacyColors.uss`, using the `legacy` column of `tokens.json`.

Where the boards' own text disagrees with this README or #472, this README and #472 win.

## Changes to DESIGN.md

The pinned spec is [DESIGN.md at ad2541d9](https://github.com/Ambiguous-Interactive/DxTerminal/blob/ad2541d953273698ea4f1c5889e5c9fcb67df9b5/DESIGN.md). It is not on `master`, so do not edit it. This list and #472 are the record of the changes.

- **3.2:** New role `text-selection`, so the 17 color roles become 18 (21 counting `syn-*`). Values are in `tokens.json`. Its pairs join `ThemeContrast.Pairs`.
- **4.1:** While editing, token 0 is not `unknown command` if it ends the line and a registered command starts with it. `TerminalValidationView` already uses this rule (`typingPrefix`). Echo rows and help examples keep the strict rule.
- **5:** The current tab is `ink` with a 2 px `accent` indicator. Draw the indicator as a child element, not as a one-sided border (#371). Actions are ghost buttons. Toggles (severity chips, Collapse) are chips with a 1 px border on all four sides.
- **6, first defect row:** Selected input text is drawn on `text-selection`, not on `selection`.
- **5 and 6, input border (new):** A focused input has a `selection-line` border. After a failed run, the Quick launch input has an `error-line` border until the line is edited. Otherwise the border is `line`.

DESIGN.md stays in force for everything the boards do not show or simplify:
- the single 38 px header row, tab counts, and search with `/`
- the signature line, the expanded error row, ghost text, the group column and Recent
- the sizes in section 6

Where a board and DESIGN.md differ in layout, DESIGN.md wins. Known layout differences: the boards draw the header as two rows (DESIGN.md: one 38 px row at full width), and the empty Quick launch board lists commands (DESIGN.md 6: Recent). Where they differ in color, emphasis or button style, the board wins. Copy comes from DESIGN.md and the T13 tests, never from the boards.

## Regenerate

From the branch root:

```sh
uv run --isolated --with playwright python -m playwright install chromium
uv run --isolated --with playwright python source/visual-restore/render.py
python3 source/visual-restore/contrast.py
```

On a bare Linux host, also run `uv run --isolated --with playwright python -m playwright install-deps chromium` once.
