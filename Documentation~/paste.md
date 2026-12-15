# Paste

Press Ctrl + V (Command + V on macOS) in the command line or the Quick launch field. The clipboard text replaces the selection. With no selection, the text goes at the caret.

## Copy and cut

Select text in either field. Press Ctrl + C to copy it or Ctrl + X to cut it. On macOS use Command. For read-only log entries, see
[Copy a selection or transcript](open.md#copy-a-selection-or-transcript).

For example, type `Bot 🤖 🔒` and select both symbols and the space between them. You can drag in either direction. Cut the selection and paste it back. The caret lands after `🔒`.
If either symbol looks like a box, see [Emoji and missing glyphs](theming.md#emoji-and-missing-glyphs).

Before removing text, DxTerminal checks that the clipboard contains the selection. If it cannot confirm the write, it keeps the text and logs a `Could not copy` warning. The
warning omits the selected text.

## A pasted block is not typed input

Every run of whitespace collapses to the single space that separates arguments. A copied stack trace, a copied log line, and a command copied with its trailing newline all paste as
one line of arguments:

```text
give item 42      <- a three-line clipboard pastes as this
```

A run at the start of the field separates nothing, so it is dropped.

In `set-variable name "two words"`, the quotes keep `two words` together as the second argument. When you paste text, the field turns a newline inside the quotes into a space
before the command runs. See [Typed arguments](arguments.md#separators).

## Where the clipboard is unavailable

DxTerminal skips clipboard writes on WebGL and tvOS. A WebGL player can read back text it just wrote even when the system clipboard did not change. On tvOS there is no system
clipboard.

In WebGL, a browser may supply text during a paste gesture. If there is no text to paste, the terminal leaves the key available to the platform.

## Limits

A control character that is not whitespace is left in the field. A single line cannot show it, so it is invisible while you type, and it reaches the argument as the exact character
you copied. Dropping it would lose your text; escaping it there would change the command. A command that prints it gets the visible escape from the log.

## Where next

- [Typed arguments](arguments.md) - what a separator is.
- [Quick-launch bar](palette.md) - the same paste in the bar.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.UI.CommandPaletteUI.html) - `CommandPaletteUI`.
