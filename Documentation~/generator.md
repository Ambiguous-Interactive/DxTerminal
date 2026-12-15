# Source-generated registration

`[RegisterCommand]` methods bind without a runtime reflection sweep. A source generator runs at compile time, finds the attributed methods in the same assembly, and emits a static
catalog. On first use the session loads the catalog and binds handlers through direct delegates or cached lookups.

## What the generator needs

- The handler is `static` and the attribute sits on the method.
- The command name comes from the method name (`COMMAND` infix, suffix, or prefix is stripped); `Name = "..."` overrides it.
- Declare the containing class `partial` when a handler is private (or otherwise inaccessible from the catalog): the generator then injects a binder companion into the class, so
  the handler binds through generated code instead of a by-name lookup. Accessible handlers bind as direct delegates either way; a non-`partial` class with only accessible handlers
  needs nothing extra.

The shell checks each assembly for a generated catalog. If an assembly has no catalog, its catalog is empty, collection fails or any entry is missing, the shell tries the
registered discovery providers. If none claims that assembly, the shell scans its types for attributed methods. This also supports precompiled plugins. An inaccessible handler and
a missing entry are different cases. The generator can bind an inaccessible handler by its exact signature. See [IL2CPP and WebGL stripping](#il2cpp-and-webgl-stripping) to keep
those methods in a player.

## Deferral and timing

The default Play Mode session defers registration until the first request. Reading the command table, completing a line or running a command can start discovery.
`CommandShell.AutoCommandsRegistered` reports the state. Call `EnsureAutoCommandsRegistered()` to load the catalog early. See [Command lifetime](lifecycle.md) and
[measuring the first command](performance.md#first-command).

## IL2CPP and WebGL stripping

The generator omits attributed commands without a `Player` context from Unity player catalogs. It also skips any tiers marked for stripping by the compilation symbols. Filtering
happens before it creates delegates, typed factories or private binders. An excluded command therefore has no generated reference keeping its handler alive.

For the remaining commands, generated code keeps direct delegates reachable. The build step `CommandCompatibilityBake` writes a temporary `link.xml` under `Temp` for handlers
resolved by name. These include private methods on non-partial classes and commands in precompiled libraries. See
[issue #38](https://github.com/Ambiguous-Interactive/DxTerminal/issues/38) for the original IL2CPP and WebGL registration drills.

Omitting a catalog entry does not erase a handler from a managed assembly. Other callers or preservation rules can still keep the method. Commands registered by a builder follow
the registration code in your game.

See [Build profiles](build-profiles.md) to set command tiers for each build and choose a profile in CI.

## Rules of thumb

- Keep handlers needed in the player in runtime assemblies. Include `CommandExecutionContexts.Player` when specifying contexts. The obsolete `EditorOnly = true` excludes the
  command from the player catalog.
- Commands default to gameplay contexts. Opt in to Edit Mode execution explicitly.
- Keep runtime code independent of `UnityEditor`.

## Enum helpers

Put `[EnumHelpers]` on an enum to generate a helper class in the same namespace. For an enum you cannot edit, add an assembly attribute before the namespace declaration.

```csharp
using System;
using WallstopStudios.DxCommandTerminal.Attributes;

[assembly: EnumHelpersFor(typeof(DayOfWeek))]
[assembly: EnumHelpersFor(typeof(UnityEngine.LogType))]
```

Use `DayOfWeek.Friday.GetName()` for the name or `DayOfWeekHelpers.Slots` for a table length. Import the enum's namespace to use its extension methods. Each assembly gets its own
internal helper. Repeated requests share one class. A direct `[EnumHelpers]` declaration keeps its original visibility.

The generator provides these members.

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

A nested enum includes its owner in the helper name, as in `TerminalInputHints_InputKeysHelpers`. A direct declaration creates a public helper when the enum and each owner are
public. A top-level helper needs access to the enum. Move a private or protected enum to an accessible scope before requesting helpers. For a generic owner, specify the closed
type, such as `typeof(Container<int>.State)`. If you reference a library through `extern alias Shared`, declare that alias in the file that requests
`typeof(Shared::Contracts.Kind)`. When the generator cannot bind the qualified name to that exact enum, it reports `DxCmd1007` at the attribute.

DxTerminal uses an assembly request for `TerminalLogType` to preserve its Unity serialization mapping. For runtime types without generated helpers, the parser uses `EnumCache<T>`
to cache names and values. Enum values that arrive boxed - watch samples and default-value previews - resolve through `BoxedEnumNames.TryGetName`, a per-type cached table with the
same alias contract; custom watch formats keep `IFormattable.ToString`.

## Where next

- [Registering commands](commands.md) - attribute, manual, and builder forms.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Attributes.RegisterCommandAttribute.html) - the attribute and its
  options.

## Discovery exclusions

By default, discovery skips dynamic assemblies and assemblies whose metadata has no reference to DxTerminal. To opt in a plugin assembly, keep a handle to
`CommandShell.IncludeDiscoveryAssembly(myPluginAssembly)`. Call it before the first command request. Dispose the handle when the assembly no longer needs to participate in
discovery. If the shell already registered its commands, changes apply on the next registration cycle.
