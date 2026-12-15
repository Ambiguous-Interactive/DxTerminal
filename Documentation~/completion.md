# Completion

Tab completes command names and argument values - in the terminal and in the quick-launch bar alike. Choices come from the command definition; dynamic providers can read live game
state.

## Static and dynamic choices

Static choices complete fixed values. Dynamic choices run a provider on every completion request, so the list reflects the game right now:

[InventoryCommands.cs](../Samples~/TerminalCommands/InventoryCommands.cs)

`pickup`'s item argument and `inventory remove`'s item argument both complete from the current inventory. Tab stages across arguments: with `inventory remove` typed, the next Tab
offers what the command's own next argument can take.

## Provider context is scoped to the command

A provider always sees the command's own arguments: `context.ActiveArgumentIndex` and `context.PrecedingArguments` are relative to that command, and the shell shifts them per
routing level for subcommands. A provider never sees the parent command's tokens.

## Caret placement and Unicode

The rules below cover the text value. See [Emoji and missing glyphs](theming.md#emoji-and-missing-glyphs) if a character appears as a box.

One visible character can span several UTF-16 code units. For example, `🤖` occupies two. When the caret falls inside a character that DxTerminal recognizes, completion moves the
position back to the start of that character. This keeps the argument text intact when the provider reads it and when you accept a suggestion.

DxTerminal groups combining accents, flag pairs and many emoji sequences. It treats separate Hangul jamo as individual letters, so the caret can still fall inside a decomposed
syllable. A [paste](paste.md) leaves the caret at the end of the inserted text.

## Engine-backed values

Scene objects complete through the opt-in `SceneObjectArgumentAdapter<T>`, which takes a `GameObject`, a `Component`, or a component subclass and throws for anything else:
`.RawParser(adapter.TryParse) .Choices(adapter.GetChoices, adapter.FormatChoice)` - see `SceneObjectCommands` in the imported samples. Layers and tags are not object names, so the
adapter does not cover them; a choice list built from `LayerMask.LayerToName` or live `GameObject.tag` is a plain dynamic choice - see `ObjectFilterCommands` in the samples.
Completions stay suggestions; execution validates again and reports a shell error on a miss.

## Where next

- [Registering commands](commands.md) - where choices are declared.
- [Quick-launch bar](palette.md) - the same completion in the bar.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandCompletionContext.html) - `CommandCompletionContext`,
  `CommandAutoComplete`.

## Hints and previews

The terminal ranks exact matches first, then prefixes and fuzzy matches. When the results list is active, use Up and Down to move between rows, Tab to accept the selected row and
Escape to dismiss the list. Right Arrow accepts the next word of a visible preview. To select a hint with the pointer, enable **Make hints clickable**.

In [Settings](settings.md), open **Input > Show hints**. Choose **Always**, **While typing** or **Off**.

The command signature can show argument names, ranges, defaults and descriptions. Use `DescribeChoices` to label individual choices and `Default(value, displayText)` to give a
default value a readable label.
