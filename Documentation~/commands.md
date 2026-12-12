# Registering commands

Three ways to register a command: the `[RegisterCommand]` attribute on a static method, `Terminal.Shell.AddCommand` by hand, or the typed builder. All three land in the same shell
and complete the same way.

## The attribute (static methods)

Import `WallstopStudios.DxCommandTerminal.Attributes` and `WallstopStudios.DxCommandTerminal.Backend`. Put this method in a class in your game assembly.

```csharp
[RegisterCommand(Help = "Add two integers.")]
public static void CommandAdd(int left, int right)
{
    Terminal.Log("{0} + {1} = {2}", left, right, (long)left + right);
}
```

Run `add 1 2`. The signature tells the shell to require two integers. A missing argument or invalid number stops the command before the method runs.

The shell infers `add` from `CommandAdd`. Set an explicit name with `[RegisterCommand("sum")]`. For a raw `CommandArg[]` handler, use `MinArgCount` and `MaxArgCount` to limit the
number of arguments. Check each conversion with `TryGet`.

## Manual (instance handlers)

```csharp
bool added = Terminal.Shell.AddCommand("reset-score", ResetScore, 0, 0, "Reset the score.");
```

Use this for an instance method such as `void ResetScore(CommandArg[] args)`. If another command has that name, `added` is `false` and the original handler stays in place. For a
command owned by a scene object, use [`TerminalCommandBehaviour`](lifecycle.md) to handle shell replacement and cleanup.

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
