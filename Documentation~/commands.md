# Registering commands

Three ways to register a command: the `[RegisterCommand]` attribute on a static method, `Terminal.Shell.AddCommand` by hand, or the typed builder. All three land in the same shell
and complete the same way.

## The attribute (static methods)

```csharp
[RegisterCommand(Help = "Adds 2 numbers", MinArgCount = 2, MaxArgCount = 2)]
static void CommandAdd(CommandArg[] args)
{
    int a = args[0].Int;
    int b = args[1].Int;
    Terminal.Log("{0} + {1} = {2}", a, b, a + b);
}
```

- The name is inferred from the method name (`Command` infix, suffix, or prefix stripped) - here `add`. Override with `Name = "..."`.
- The source generator finds the method at compile time and emits a catalog, so the command survives managed code stripping (IL2CPP/WebGL).
- The method must be static. `MinArgCount`/`MaxArgCount` let the shell reject wrong-arity input before the handler runs.

## Manual (instance handlers)

```csharp
Terminal.Shell.AddCommand("reset-score", ResetScore, 0, 0, "Resets the score");
```

Use this for non-static handlers or registrations that need runtime state. A duplicate name returns `false`. For a command owned by a scene object, use
[`TerminalCommandBehaviour`](lifecycle.md) to handle shell replacement and cleanup.

## The typed builder

The builder derives argument bounds, the usage hint, validation, and completion from one declaration, and returns a handle that removes exactly its own registration:

[SimpleCommands.cs](../Samples~/TerminalCommands/SimpleCommands.cs)

- `.Required()`, `.Default(...)`, `.Range(...)`, and `.Choices(...)` are per-argument validation; bad input is rejected with a shell error before the handler runs.
- Subcommands route one command through its first argument, each with its own arguments and completion (`inventory add pickaxe 3`); see the [quick-launch bar](palette.md) and the
  shipped samples.
- Misconfiguration (missing handler, duplicate names, required after optional) throws `CommandConfigurationException` at definition time.

## Where next

- [Arguments](arguments.md) - typed parsing and custom parsers.
- [Lifetime](lifecycle.md) - when to register, and how to unregister.
- [API Reference](https://ambiguous-interactive.github.io/DxTerminal/api/WallstopStudios.DxCommandTerminal.Backend.CommandBuilder.html) - `CommandBuilder`,
  `RegisterCommandAttribute`, `CommandShell`.

## Subcommands and trailing arguments

Use subcommands for a family of actions such as `inventory add pickaxe 3` and `inventory remove pickaxe 1`. Tab first offers the subcommand names, then the selected subcommand's
argument choices. A bare invocation runs the parent's handler if present. Otherwise the shell lists the available subcommands.

Put the execution contexts and history policy on the parent. A command with subcommands cannot also declare parent arguments. The builder rejects a subcommand that tries to
override `Contexts` or `AddToHistory`.

Use `.Remaining<string>("words")` for a final argument that collects a variable number of tokens. Read the array with `arguments.Get<string[]>("words")`. No tokens gives an empty
array by default. Add `.Required()` in the argument configuration to require at least one value. A remaining argument must be last and cannot have a default.

A `CommandConfigurationException` describes invalid declarations through its `Failure`, `CommandName`, `ArgumentName` and related properties. If a handler requests the wrong type,
`CommandArgumentTypeMismatchException` reports the stored and requested types. For a remaining argument, request an array.
