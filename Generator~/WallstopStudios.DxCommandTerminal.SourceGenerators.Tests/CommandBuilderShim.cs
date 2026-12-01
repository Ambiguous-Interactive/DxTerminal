/*
    Minimal stand-ins for the builder stack so Unity-free generator test
    compilations can type-check the emitted typed-command factories
    (pattern of UnityScriptingShim.cs). Only the members the emitted
    factories actually name are provided, with the real runtime's
    signatures: CommandBuilder.Create plus the fluent chain the emitter
    writes, the CommandArgumentSpec<T> chain, and CommandArguments.Get<T>.
    These stubs verify emission legality (member names, arity, generics,
    literals); runtime behavior - parsing, validation, completion parity -
    is pinned by Tests/Editor in the engine-independent test host, which
    compiles the real stack.
*/
namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;

    public sealed class CommandCompletionContext
    {
        public string Token { get; }
    }

    public delegate void TypedCommandHandler(CommandExecutionContext context, CommandArguments arguments);

    public sealed class CommandArgumentSpec<T>
    {
        public CommandArgumentSpec<T> Required()
        {
            return this;
        }

        public CommandArgumentSpec<T> Default(T value)
        {
            return this;
        }

        public CommandArgumentSpec<T> Range(T min, T max)
        {
            return this;
        }

        public CommandArgumentSpec<T> Choices(params T[] values)
        {
            return this;
        }

        public CommandArgumentSpec<T> Choices(Func<CommandCompletionContext, IReadOnlyList<T>> provider)
        {
            return this;
        }

        public CommandArgumentSpec<T> BoolChoices()
        {
            return this;
        }

        public CommandArgumentSpec<T> EnumChoices()
        {
            return this;
        }

        public CommandArgumentSpec<T> Describe(string description)
        {
            return this;
        }
    }

    public sealed class CommandArguments
    {
        public T Get<T>(string name)
        {
            return default;
        }

        public T Get<T>(int index)
        {
            return default;
        }
    }

    public sealed class CommandBuilder
    {
        public string Name { get; }

        private CommandBuilder(string name)
        {
            Name = name;
        }

        public static CommandBuilder Create(string name)
        {
            return new CommandBuilder(name);
        }

        public static CommandBuilder Create(string name, string help)
        {
            return new CommandBuilder(name);
        }

        public CommandBuilder Help(string help)
        {
            return this;
        }

        public CommandBuilder Hint(string hint)
        {
            return this;
        }

        public CommandBuilder Contexts(CommandExecutionContexts contexts)
        {
            return this;
        }

        public CommandBuilder Group(string group)
        {
            return this;
        }

        public CommandBuilder Tier(CommandTier tier)
        {
            return this;
        }

        public CommandBuilder HideFromActions(bool hideFromActions)
        {
            return this;
        }

        public CommandBuilder AddToHistory(bool addToHistory)
        {
            return this;
        }

        public CommandBuilder Arg<T>(string name, Func<CommandArgumentSpec<T>, CommandArgumentSpec<T>> configure = null)
        {
            return this;
        }

        public CommandBuilder Remaining<T>(string name, Func<CommandArgumentSpec<T>, CommandArgumentSpec<T>> configure = null)
        {
            return this;
        }

        public CommandBuilder Handler(TypedCommandHandler handler)
        {
            return this;
        }
    }
}
