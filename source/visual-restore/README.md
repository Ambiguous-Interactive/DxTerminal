# Visual restore target (#472)

This branch holds everything that track F (#472-#478) needs. It does not need a Claude login or any other account. Do not delete the branch.

## Files

| Path | What it is |
| --- | --- |
| `captures/visual-restore/target-*.png` | Target screenshots. These are the acceptance reference for F6. |
| `captures/visual-restore/current-*.png` | Current state, from the PR #471 graphics CI run. |
| `boards/visual-restore/target-*.html` | Static HTML of each target. Open it in a browser. Fonts load from Google Fonts. |
| `source/visual-restore/*.dc.html` | Board sources. The scripts make the boards interactive: tabs, chips, typing, arrow keys, Tab, Enter and Esc. |
| `source/visual-restore/tokens.json` | Role values per theme, Classic mapping, derivations and contrast gates. Machine-readable. |
| `source/visual-restore/contrast.py` | Checks `tokens.json` against its gates over black, mid-grey and white backdrops. |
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
| Quick launch, Enter with no match | `target-ql-dark-no-match.png` |

The two Quick launch side panels show the "text selected" and "no match after Enter" states in every capture.

## Rules

1. One accent per theme. It marks the prompt, the caret, focus and the current row or tab. Nothing in the header is filled with it.
2. Error, warning and info colors are for output and failed runs only. Text that is still being typed is always `ink`.
3. Every theme, Classic included, fills the same roles. Widget rules read only `--dxt-*`.

## Changes to DESIGN.md

The pinned spec is [DESIGN.md at ad2541d9](https://github.com/Ambiguous-Interactive/DxTerminal/blob/ad2541d953273698ea4f1c5889e5c9fcb67df9b5/DESIGN.md). These changes override it:

- **3.2:** New role `text-selection`, which gives 18 roles. The Paper `accent` moves from `#1F7A47` to `#19683D`, because the old value is 4.45:1 on `selection`.
- **4.1:** Token 0 is `unknown command` only if no registered command starts with it, the caret has left token 0, or the line was submitted.
- **5:** The current tab gets `ink` text and a 2 px `accent` underline instead of a `selection` fill. Action buttons are ghost buttons. Toggles are chips with a border on all four sides.
- **6, first defect row:** Selected input text is `ink` on `text-selection`, not on `selection`.

DESIGN.md stays in force for everything the boards do not show or simplify: the 38 px single header row, tab counts, search with `/`, the signature line, the expanded error row, ghost text, the group column, `Recent`, and the sizes in section 6. Where a board and DESIGN.md differ in layout, DESIGN.md wins. Where they differ in color, emphasis or button style, the board wins.

## Regenerate

Run from the branch root:

```sh
uv run --isolated --with playwright python -m playwright install chromium
uv run --isolated --with playwright python source/visual-restore/render.py
python3 source/visual-restore/contrast.py
```

On a bare Linux host, also run `uv run --isolated --with playwright python -m playwright install-deps chromium` once.
