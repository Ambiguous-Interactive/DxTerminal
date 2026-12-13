# Typed arguments

Arguments parse through `CommandArg.TryGet<T>`: it returns `false` on failure instead of silently defaulting, so bad input is rejected, not misread.

## Built-in kinds

Primitives, `DateTime`, `Guid`, enums, Unity math types (`Vector2`, `Color`, `Quaternion`, `Bounds`, `Rect`, `Plane`, `Ray`, ...), plus named constants: `red` parses as
`Color.red`, `MaxValue` as `int.MaxValue`.

```csharp
if (args[0].TryGet<int>(out int count))
{
    Terminal.Log("count = {0}", count);
}
```

Inside a builder handler, parsed values come typed and validated:

[ArgumentKinds.cs](../Samples~/TerminalCommands/ArgumentKinds.cs)

`god` uses bool choices, `weather` completes and validates enum names, `timescale` clamps rejection to a 0-10 range. Out-of-range or unparsable input stops the command with a
descriptive shell error.

## Separators

Any whitespace character separates arguments, not only a space. A tab, a newline, or a non-breaking space ends an unquoted argument, so text that was not typed on one line - a
pasted block, a copied log line - arrives as the arguments it reads as rather than as one token.

A `$variable` is the exception, and by design: it is substituted after the split, so a value stored with `set-variable` keeps whatever whitespace it holds and arrives as one
argument.

Quote a value that must hold whitespace:

```text
set-variable name "two words"
```

Both quote characters open a quoted argument, a quoted value keeps its whitespace, and an unmatched quote takes the rest of the line.

## Custom parsers

Call `CommandArg.RegisterParser<T>` once per session. Builder arguments and `[RegisterCommand]` methods both use the parser. This example assumes your game defines
`AccountId.TryCreate(long, out AccountId)` and imports `WallstopStudios.DxCommandTerminal.Backend`.

```csharp
CommandArg.RegisterParser<AccountId>(
    (string input, out AccountId value) =>
    {
        value = default;
        return long.TryParse(input, out long raw)
            && AccountId.TryCreate(raw, out value);
    });
```

`force: true` replaces an existing parser. For one-off parsing, `TryGet<T>(out T value, parser)` takes a parser per call. The culture-invariant built-in parsers are also public
(`CommandArgParsers.Float`, `.Int`, `.DateTime`, ...).

## Where next

- [Registering commands](commands.md) - the three registration forms.
- [Completion](completion.md) - Tab completion for argument values.
- [`CommandArg`](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandArg.html) parses a value and registers parsers.
- [`CommandArgParsers`](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandArgParsers.html) lists the built-in parsers.
- [`CommandArgParser<T>`](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandArgParser-1.html) defines the parser signature.
