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

The generator removes attributed methods without a Player context from player catalogs. It also leaves out handlers that a build profile strips. This happens before it creates
delegates, typed factories or private binders, so those references cannot keep an excluded method alive.

For the remaining commands, generated code keeps direct delegates reachable. The build step `CommandCompatibilityBake` adds a temporary `link.xml` under `Temp` for handlers
resolved by name, including private methods on non-partial classes and commands in precompiled libraries. See
[issue #38](https://github.com/Ambiguous-Interactive/DxTerminal/issues/38) for the original IL2CPP and WebGL registration drills.

## Build profiles

Open **Project Settings > DxTerminal > Build profiles** and create a profile or select an existing one. Without a profile, the terminal UI and all three tiers stay enabled. A
settings asset assigned to one scene cannot change the build.

| Preset         | Editor and Development | Release                          |
| -------------- | ---------------------- | -------------------------------- |
| Recommended    | All tiers, with UI     | Player tier only, no terminal UI |
| Player console | All tiers, with UI     | Player tier only, with UI        |

Both presets let Development players open the terminal with a three-finger tap. Touch the screen with three fingers and lift them together within 350 ms. A drag or a fourth finger
cancels the tap. Turn on **Corner button** in Development for a visible opener. The button sits above the lower left safe edge and moves up when the Watches HUD uses that corner.
The controls stay off in projects without a profile. **Touch bindings** controls your own Input System actions independently.

On a narrow screen, the terminal sits above the reported keyboard area. Tap **Tab** to complete, **↑** and **↓** to recall commands, and **Esc** to close.

Choose the allowed tiers, UI and opening devices for each build. **Strip** removes the excluded command references from the generated catalog and the linker manifest. IL2CPP can
then remove unreferenced handlers. **Disable** keeps the handlers and the shell reports an error if you run an excluded command. Handlers without a Player context are excluded from
player discovery in both modes. `EditorOnly` removes the Player context and `DevelopmentOnly` maps to the Developer tier.

Mono keeps the IL. The build cannot strip commands registered with a builder or remove a handler your own code still calls. A disabled tier still prevents shell dispatch. If a
method must never ship, exclude both the method and its registration at compile time. A smaller `ActiveTier` changes what the UI shows. The profile still limits dispatch if code
raises that value.

For CI, select the profile before the player build. Pass a populated `BuildPlayerOptions` through `Configure` to include the symbols in that compilation. Keep this code in an
Editor assembly.

```csharp
using UnityEditor;
using UnityEditor.Build.Reporting;
using WallstopStudios.DxCommandTerminal.Backend;

public static class GameBuild
{
    public static BuildReport Build(TerminalBuildProfile profile, BuildPlayerOptions options)
    {
        TerminalBuild.UseProfile(profile);
        return BuildPipeline.BuildPlayer(TerminalBuild.Configure(options));
    }
}
```

The override applies to the next player build. Build a release player with your intended stripping level. Run a Player command, enter an off-tier command directly, and inspect the
player output for code that must be absent.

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
- [API Reference](xref:WallstopStudios.DxCommandTerminal.Attributes.RegisterCommandAttribute) - the attribute and its options.
