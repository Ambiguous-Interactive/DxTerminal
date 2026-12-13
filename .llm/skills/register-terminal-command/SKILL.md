---
name: register-terminal-command
description: Register terminal commands in DxCommandTerminal via RegisterCommandAttribute or Terminal.Shell.AddCommand, including name inference, arg count bounds, hint text, editor/development-only flags, and ignoring built-in commands. Use when adding console commands/cheats, changing command signatures, debugging why a command is not recognized, or extending the typed builder and argument-spec internals.
metadata:
  category: Feature
---

# Register Terminal Command

## Option 1 - Attribute registration (static methods)

Import `WallstopStudios.DxCommandTerminal.Attributes` and `WallstopStudios.DxCommandTerminal.Backend`. Put this method in a class in your game assembly.

```csharp
[RegisterCommand(Help = "Add two integers.")]
public static void CommandAdd(int left, int right)
{
    Terminal.Log("{0} + {1} = {2}", left, right, (long)left + right);
}
```

Run `add 1 2`. The signature tells the shell to require two integers. A missing argument or invalid number stops the command before the method runs.

- Use a static `void` method. The signature sets argument counts for typed parameters. For a raw `CommandArg[]`, set `MinArgCount` and `MaxArgCount` on the attribute. A maximum of
  `-1` leaves the count open.
- Name inference removes the first occurrence of `Command` without regard to case. `CommandAdd` becomes `add`. Use `[RegisterCommand("sum")]` to set a name explicitly.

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

## Option 2 - Manual registration

Pass the current shell into `RegisterSum` once per session. It returns `false` if the name is taken.

```csharp
public static bool RegisterSum(CommandShell shell)
{
    return shell.AddCommand("sum", Sum, 2, 2, "Add two integers.");
}

private static void Sum(CommandArg[] args)
{
    if (!args[0].TryGet(out int left) || !args[1].TryGet(out int right))
    {
        Terminal.Log(TerminalLogType.Error, "Enter two integers.");
        return;
    }

    Terminal.Log("{0} + {1} = {2}", left, right, (long)left + right);
}
```

Use a bound instance method when a handler needs scene state. For a command that must follow a scene object's lifetime and shell changes, use `TerminalCommandBehaviour` and
register in `RegisterCommands`.

## Ignoring commands

Terminals can ignore built-in or third-party commands by name (configured on `TerminalUI` or its settings; the custom editor lists discoverable commands). Register your own
conflicting command (e.g. a custom `help`) after enabling ignoring of the default commands.

## Programmatic execution

- `Terminal.Shell.RunCommand("add 1 2")` parses and executes a full line.
- Prefer typed invocation paths when possible; programmatic runs still honor `AddToHistory`.

## Gotchas

- Generated catalogs preserve their entry points. The player compatibility bake keeps reflection-bound handlers. Check release stripping with
  [webgl-command-registration](../webgl-command-registration/SKILL.md).
- Validate raw arguments with `TryGet`. The shell catches handler exceptions and queues an error. Check `TryConsumeErrorMessage(out string message)` when testing failures. A
  dispatched command can return `true` even if its handler threw.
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
