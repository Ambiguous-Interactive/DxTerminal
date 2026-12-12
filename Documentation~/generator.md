# Source-generated registration

`[RegisterCommand]` methods bind without a runtime reflection sweep. A source generator runs at compile time, finds the attributed methods in the same assembly, and emits a static
catalog. At startup the shell loads that catalog: direct delegates for bindable shapes, cached by-name binders for the rest.

## What the generator needs

- The handler is `static` and the attribute sits on the method.
- The command name comes from the method name (`COMMAND` infix, suffix, or prefix is stripped); `Name = "..."` overrides it.
- Declare the containing class `partial` when a handler is private (or otherwise inaccessible from the catalog): the generator then injects a binder companion into the class, so
  the handler binds through generated code instead of a by-name lookup. Accessible handlers bind as direct delegates either way; a non-`partial` class with only accessible handlers
  needs nothing extra.

Every assembly that compiles with the package gets its own catalog. A precompiled DLL without one still works - the shell falls back to a reflection walk for that assembly, and
player builds preserve those handlers (see below).

## Deferral and timing

Catalogs load when the shell applies registration: at terminal startup by default, or on first command request under deferred registration. `CommandShell.AutoCommandsRegistered`
reports the state; `EnsureAutoCommandsRegistered` forces it early. See [Lifetime](lifecycle.md).

## IL2CPP and WebGL stripping

Players strip managed code. The generated catalogs root attributed commands with generated code, so they survive any stripping level. Handlers that can only bind by name - private
handlers in non-`partial` classes, shapes the catalog cannot call directly, and attributed methods in catalog-less DLLs - are preserved by a player-build step
(`CommandCompatibilityBake`) that feeds the Unity linker a surgical `link.xml` manifest: it preserves exactly those handlers, nothing else. The manifest lives under `Temp` for the
linker run only; your `Assets` folder is never touched.

Standalone IL2CPP Medium and WebGL Medium/High drills validate this on real builds; evidence is summarized on
[issue #38](https://github.com/Ambiguous-Interactive/DxTerminal/issues/38).

## Rules of thumb

- Keep handlers in normal runtime assemblies; do not move commands into editor-only code you need at runtime (`Contexts` without `Player` prevents a command from running in
  players; the obsolete `EditorOnly = true` maps to that set at registration).
- Every registration path defaults to gameplay contexts; Edit Mode execution stays opt-in.
- No runtime code may depend on `UnityEditor`.

## Enum helpers

`[EnumHelpers]` on an enum generates a static helper class next to it at compile time, so hand-written per-enum tables and extensions have nothing left to do. The class carries:

- `SlotCount`, `Slots`, and `FlagSpan` compile-time constants (`Slots` is the highest member value plus one; `FlagSpan` is the highest single-bit flag doubled; each stays absent
  when its constant cannot compile as an `int`).
- `Values` and `Names` - literal arrays of the distinct declared values with their first-declared names, ascending.
- `ToIndex`, `FromIndex`, `TryFromIndex` - dense table indexing that works for any declared value set, not only contiguous ones: contiguous enums index by their value, gapped ones
  through a generated switch.
- `GetName`, `GetDisplayName`, `TryFormatName` - cached name text from literal tables, `InspectorName`-aware for display text, with `ToString()` retained as the answer for
  undeclared values.
- `TryParseName` - literal parse tables with an optional case-insensitive form.
- `IsDefined`, `HasFlagNoAlloc`, `TryConvertToUInt64`, `TryConvertToInt64` - membership, allocation-free flag checks, and boxed-free numeric conversion.

The shape of the name lookup is chosen per enum from its declared values: a slots array spanning the values (gaps stay `null`, so non-contiguous members and negative members use
the same path as dense ones), a numeric switch for few members on a wide range, or a dictionary for large sparse sets. Values that alias an earlier member keep their dense entry
but stay out of the keyed tables, which keep answering the runtime's own `ToString` for them.

A nested enum flattens its owner into the helper name (`TerminalInputHints_InputKeysHelpers`); the class stays top-level, so extension syntax resolves everywhere. The helper is
`public` only when the enum and every containing type are; private, protected, and generic-owner enums stay ungenerated. Making a private enum `internal` is enough when its only
blocker is accessibility, but an enum inside a generic or inaccessible containing type must move to an eligible containing type - changing the enum's own accessibility does not
lift those blockers. `TerminalLogType` is the one deliberately unattributed enum - its Unity serialized mapping is pinned byte-exact by CI.

Enums the package cannot attribute - user enums parsed at runtime, Unity's own enums - share `EnumCache<T>` in `WallstopStudios.DxCommandTerminal.Backend`: one reflection read of
names and values per enum type, then allocation-free `TryParseName`, `IsDefined`, and `Values`/`Names` access. It answers the same questions as the generated helpers with a linear
scan instead of literal tables. Enum values that arrive boxed - watch samples and default-value previews - resolve through `BoxedEnumNames.TryGetName`, a per-type cached table with
the same alias contract; custom watch formats keep `IFormattable.ToString`.

## Where next

- [Registering commands](commands.md) - attribute, manual, and builder forms.
- [API Reference](xref:WallstopStudios.DxCommandTerminal.Attributes.RegisterCommandAttribute) - the attribute and its options.
