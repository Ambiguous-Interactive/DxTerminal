---
name: register-terminal-command
description: Register terminal commands in DxCommandTerminal via RegisterCommandAttribute or Terminal.Shell.AddCommand, including name inference, arg count bounds, hint text, editor/development-only flags, and ignoring built-in commands. Use when adding console commands/cheats, changing command signatures, debugging why a command is not recognized, or extending the typed builder and argument-spec internals.
metadata:
  category: Feature
---

# Register Terminal Command

## Option 1 - Attribute registration (static methods)

```csharp
[RegisterCommand(Help = "Adds 2 numbers", MinArgCount = 2, MaxArgCount = 2)]
static void CommandAdd(CommandArg[] args)
{
    int a = args[0].Int;
    int b = args[1].Int;
    if (Terminal.IssuedError) return;
    Terminal.Log("{0} + {1} = {2}", a, b, result);
}
```

- The method must be `static` (public or non-public) with signature `void Name(CommandArg[] args)`.
- Command name is inferred from the method name: the substring `COMMAND` (case-insensitive, prefix/infix/suffix) is removed - `CommandAdd` -> `add`, `SpawnEnemyCommand` ->
  `spawnenemy`. Override with `[RegisterCommand("myname")]` or `Name = "myname"` (spaces are stripped).
- `MinArgCount` / `MaxArgCount` (`-1` = unbounded) make the shell issue an error before your handler runs when arity is wrong; you may then index `args` safely.
- Discovery is catalog-first: the bundled source generator emits one internal `WallstopStudios.DxCommandTerminal.Generated.CommandCatalog` per assembly that declares
  `[RegisterCommand]` methods, and `CommandShell` binds those catalogs without walking types. Assemblies without a catalog (precompiled DLLs, or when analyzers are unavailable)
  fall back to reflection over terminal-referencing assemblies; user assemblies take precedence over built-ins with the same name either way.
- Registration is deferred to first use: the terminal applies its ignored/default configuration when enabled, but the discovery scan and delegate materialization run at the first
  command request (first `RunCommand`, first read of `Terminal.Shell.Commands`, or an explicit `Terminal.Shell.EnsureAutoCommandsRegistered()` call).
  `Terminal.Shell.AutoCommandsRegistered` reports whether registration has been applied.

## Attribute knobs

| Property                      | Meaning                                                                     |
| ----------------------------- | --------------------------------------------------------------------------- |
| `Name`                        | Explicit command name (spaces stripped)                                     |
| `Help`                        | Help text shown by `help`                                                   |
| `Hint`                        | Auto-complete hint text (defaults to `Help`)                                |
| `MinArgCount` / `MaxArgCount` | Arity bounds, validated by the shell                                        |
| `Contexts`                    | Environments the command runs in (default Gameplay; Edit Mode needs opt-in) |
| `Tier`                        | Audience tier: `Player`, `Tester`, or `Developer` (default `Developer`)     |
| `EditorOnly` (obsolete)       | Maps to `Contexts` without `Player` at registration                         |
| `DevelopmentOnly` (obsolete)  | Maps to `Tier = Developer` at registration                                  |
| `AddToHistory`                | Whether invocations enter command history (default true)                    |

## Option 2 - Manual registration (instance methods)

```csharp
Terminal.Shell.AddCommand("add", CommandAdd, 2, 2, "Adds 2 numbers");
```

Required when the handler is non-static or registered dynamically. Invalid/duplicate names make `AddCommand` return `false` and issue a shell error - check the result in editor
tooling.

## Ignoring commands

Terminals can ignore built-in or third-party commands by name (configured on the `Terminal` component; the custom editor lists discoverable commands). Register your own conflicting
command (e.g. a custom `help`) after enabling ignoring of the default commands.

## Programmatic execution

- `Terminal.Shell.RunCommand("add 1 2")` parses and executes a full line.
- Prefer typed invocation paths when possible; programmatic runs still honor `AddToHistory`.

## Gotchas

- WebGL builds require Managed Stripping Level <= Minimal or attribute discovery breaks - see [webgl-command-registration](../webgl-command-registration/SKILL.md).
- Handler exceptions are not caught for you; validate inputs (`args[i].TryGet<T>`) and let the shell's error channel (`Terminal.IssuedError`) do the reporting.
- Handler arguments are arbitrary strings at run time - completion choices are suggestions only. Engine APIs that throw on unknown values (`FindGameObjectsWithTag`, `FindWithTag`,
  the `GameObject.tag` setter) need an existence check first. Safe by contract: `CompareTag` and the `tag` getter (return `false` / the raw string for undefined tags - probed on
  Unity 6000.4.6f1, non-throwing docs back to 2021.3) and `LayerMask.NameToLayer` (`-1` for unknown layers). Validate before calling the throwing ones (PR #101 review).
- Sibling commands reading the same scene state must share one query scope: if one covers inactive objects, the companion name lookup needs `SceneObjectArgumentAdapter` with
  `includeInactive: true`, or the help text says "active object" (PR #101 review).

## Extending the typed builder and argument specs

- Keep argument types inside the type system end to end. New internal plumbing on `CommandArgument`/`CommandArgumentSpec<T>`/`CommandBuilder` must not surface `object` where a
  generic `T` can carry the contract (PR #69 review; see issue #68 for the broader typed-errors direction).
- The one accepted `object` boundary is the invocation's parsed-values `object[]` buffer in `CommandBuilder.RunTyped`: each fixed argument boxes its parsed value once into a slot,
  and the remaining argument's multi-token parse writes its collected `T[]` into one slot the same way. Parsing, validation, and completion stay typed up to that buffer - never box
  and immediately unbox, and never return `out object` from a new internal method.
- Validation must stay shared, not duplicated: `ValidateParsed(object)` is the buffer boundary's thin adapter over the typed `ValidateValue(T)`; extend `ValidateValue` when adding
  checks so every path (fixed, remaining, defaults) validates identically.
