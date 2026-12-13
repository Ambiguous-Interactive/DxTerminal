# Paste

Ctrl+V (Cmd+V on macOS) pastes the system clipboard into whichever console field has focus: the terminal's command line, or the quick-launch bar's search input. A selection is
replaced; a collapsed caret inserts at its position.

A UI Toolkit text field has no clipboard of its own, so the terminal answers the key. There is nothing to configure and no setting to turn on.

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

tvOS has no system clipboard. In WebGL, a browser may supply text during a paste gesture. If there is no text to paste, the terminal leaves the key available to the platform.

## Limits

A control character that is not whitespace is left in the field. A single line cannot show it, so it is invisible while you type, and it reaches the argument as the exact character
you copied. Dropping it would lose your text; escaping it there would change the command. A command that prints it gets the visible escape from the log.

## Where next

- [Typed arguments](arguments.md) - what a separator is.
- [Quick-launch bar](palette.md) - the same paste in the bar.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.UI.CommandPaletteUI.html) - `CommandPaletteUI`.

## Copy and cut

Select text in the command line or the Quick launch field. Ctrl + C copies it. Ctrl + X copies the selection and removes it only after the terminal confirms the write. On macOS use
Command. The log is read-only. See [Copy a selection or transcript](open.md#copy-a-selection-or-transcript) to copy part of one row or several entries.

A WebGL player can read back the text it just wrote even when the system clipboard did not change. DxTerminal declines clipboard writes on WebGL and tvOS. On other platforms, it
compares the clipboard text with the selection. If the terminal cannot confirm a cut, it keeps the selection and logs a `Could not copy` warning without the selected text.
