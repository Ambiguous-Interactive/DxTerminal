---
name: custom-argument-parsing
description: Parse CommandArg values with TryGet<T>, register custom CommandArgParser functions, and control input cleaning, delimiters, and quote handling sets. Use when writing command handlers that read arguments, adding parsers for new types (e.g. JSON), or fixing "failed to parse" behavior.
metadata:
  category: Feature
---

# Custom Argument Parsing

## The TryGet contract

`CommandArg.TryGet<T>(out T parsed)` returns `false` on failure - it never silently defaults. `arg.contents` exposes the raw input string.

```csharp
CommandArg arg = new CommandArg("1");
Assert.IsTrue(arg.TryGet(out int number));
Assert.AreEqual(1, number);
Assert.IsFalse(arg.TryGet(out Vector2 _));
Assert.IsTrue(new CommandArg("red").TryGet(out Color color));
Assert.AreEqual(Color.red, color);
```

Built-in support: `string`, `char`, `bool`, all numeric primitives, `decimal`, `Guid`, `DateTime`, `DateTimeOffset`, enums; Unity types `Vector2/3/4`, `Vector2Int/3Int`,
`Quaternion`, `Rect`, `RectInt`, `Color`.

Named-constant matching: `TryGet` also resolves `public static`/`public const` fields - `"MaxValue"` parses as `double.MaxValue`, `"red"` as `Color.red`. Multi-value types accept
logical formats: `"RGBA(0.7, 0.5, 0.1, 1.0)"`, `"(0.7, 0.5, 0.1)"`, `"red"`.

## Custom parsers

Pass a parser to `TryGet` to override conversion for one call. This example accepts only a positive count.

```csharp
bool TryReadCount(string input, out int count)
{
    return CommandArgParsers.Int(input, out count) && 0 < count;
}

CommandArg value = new CommandArg("32");
Assert.IsTrue(value.TryGet(out int count, TryReadCount));
Assert.AreEqual(32, count);
Assert.IsFalse(new CommandArg("0").TryGet(out int _, TryReadCount));
```

Register a parser for a type once per session. `CommandArgParser<T>` is the delegate type. `CommandArg` owns the registry.

```csharp
public static bool Install<T>(CommandArgParser<T> parser)
{
    return CommandArg.RegisterParser(parser, force: false);
}
```

By default a second registration returns `false`. Pass `force: true` to replace the registered parser. Use `CommandArg.UnregisterParser<T>()` or
`CommandArg.UnregisterParser(typeof(T))` to restore default behavior for one type. `CommandArg.UnregisterAllParsers()` clears every user registration. The built-in parsers remain
available.

`TryGet` passes cleaned text unless `T` is in `CommandArg.DoNotCleanTypes`. Use `TryGetRaw(out T value, parser)` to pass the original token to a specific parser.

## Input control sets (static on `CommandArg`)

| Set                            | Controls                                                                                                                    |
| ------------------------------ | --------------------------------------------------------------------------------------------------------------------------- |
| `Delimiters`                   | Splits multi-value types; first matching delimiter wins (`"1,2,3"` -> 3 parts)                                              |
| `Quotes`                       | Characters that capture spaces/ignored chars as one argument; unmatched quote consumes to end of line (`say "hello world"`) |
| `IgnoredValuesForCleanedTypes` | Substrings replaced with empty string during cleaning (`"\r"`, `"\n"`)                                                      |
| `DoNotCleanTypes`              | Types exempt from cleaning (raw `contents` passed to parser)                                                                |
| `IgnoredValuesForComplexTypes` | Substrings stripped from complex-type input before splitting                                                                |

Mutate these sets only during initialization, not per-frame or per-command, and document any non-default configuration - it changes parsing for every terminal in the process.

With domain reload off, the package resets these sets and user-registered parsers at every play-session boundary. Re-apply any registration or non-default configuration in `Awake`
or a `RuntimeInitializeOnLoadMethod` hook at `BeforeSplashScreen` or later; a `SubsystemRegistration` hook runs in unspecified order against the package's reset and can be wiped
for the session.

## Identifier and completion boundaries

- Scene-object names reject null, empty, and whitespace-only input; preserve meaningful leading/trailing whitespace in nonblank names. Never trim identifiers implicitly.
- General command arguments can contain quoted whitespace. Do not replace all `IsNullOrEmpty` checks with `IsNullOrWhiteSpace`; test the value's contract first.
- Dynamic choice formatters must round-trip through their parser. Keep formatting opt-in so existing `ToString()`-based parsers remain compatible.
- Add negative cases for unsupported types, default/invalid policies, missing and destroyed objects, malformed input, and throwing providers/formatters with recovery.
- Obsolete enum members are not automatically rejected by enum parsers or choices. Use explicit valid choices and a valid `.Default(...)` for optional enum arguments.

## House rules for parsers

- Parser signature is `bool X(string input, out T value)`; return `false` on any invalid input, never throw.
- Parsers must be deterministic and allocation-light (they run on every command invocation).
- When adding built-in parser support for a new type, extend the README's supported-types list in the same change (the README is the public contract).
