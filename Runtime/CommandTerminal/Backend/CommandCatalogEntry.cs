namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Reflection;

    /// <summary>
    ///     A single source-generated command registration. The DxTerminal
    ///     source generator emits one <c>CommandCatalog</c> per assembly that declares
    ///     <see cref="Attributes.RegisterCommandAttribute"/> methods; each catalog
    ///     produces instances of this type so the shell can register commands without
    ///     walking every type and method in the domain.
    /// </summary>
    /// <remarks>
    ///     Instances are produced exclusively by generated code and are treated as
    ///     immutable after construction.
    /// </remarks>
    public sealed class CommandCatalogEntry
    {
        /// <summary>
        ///     The normalized command name, exactly as
        ///     <see cref="Attributes.RegisterCommandAttribute"/> normalization would
        ///     produce it for the handler method. May be blank when inference
        ///     stripped the method name to empty; the shell rejects it with the
        ///     standard "Invalid Command Name" diagnostic.
        /// </summary>
        public string Name { get; }

        /// <summary>The name of the handler method, used for diagnostics.</summary>
        public string MethodName { get; }

        /// <summary>Minimum number of arguments the command accepts.</summary>
        public int MinArgCount { get; }

        /// <summary>
        ///     Maximum number of arguments the command accepts, or a negative
        ///     value for unbounded. int, not int?, because generated catalogs
        ///     transport the attribute's value as written;
        ///     <see cref="CommandInfo"/> normalizes negatives to
        ///     <c>null</c> at registration.
        /// </summary>
        public int MaxArgCount { get; }

        /// <summary>Help text shown by the built-in <c>help</c> command.</summary>
        public string Help { get; }

        /// <summary>Usage hint appended to argument-count errors.</summary>
        public string Hint { get; }

        /// <summary>
        ///     Whether invocations are recorded in the command history. Mirrors
        ///     <see cref="Attributes.RegisterCommandAttribute.AddToHistory"/>.
        /// </summary>
        public bool AddToHistory { get; }

        /// <summary>
        ///     Whether the command is available only in the Unity Editor.
        ///     Mirrors the obsolete
        ///     <see cref="Attributes.RegisterCommandAttribute.EditorOnly"/>;
        ///     registration maps it to <see cref="Contexts"/> without
        ///     <see cref="CommandExecutionContexts.Player"/>.
        /// </summary>
        public bool EditorOnly { get; }

        /// <summary>
        ///     Whether the command is available only in development builds and
        ///     the Editor. Mirrors the obsolete
        ///     <see cref="Attributes.RegisterCommandAttribute.DevelopmentOnly"/>;
        ///     registration maps it to <see cref="Tier"/>'s
        ///     <see cref="CommandTier.Developer"/>.
        /// </summary>
        public bool DevelopmentOnly { get; }

        /// <summary>
        ///     Whether this is an in-built default command. Mirrors the internal
        ///     <c>Default</c> flag of <see cref="Attributes.RegisterCommandAttribute"/>.
        /// </summary>
        public bool IsDefault { get; }

        /// <summary>
        ///     Environments the command may run in. Mirrors
        ///     <see cref="Attributes.RegisterCommandAttribute.Contexts"/>;
        ///     eligibility is enforced at dispatch.
        /// </summary>
        public CommandExecutionContexts Contexts { get; }

        /// <summary>Audience tier. Mirrors <see cref="Attributes.RegisterCommandAttribute.Tier"/>.</summary>
        public CommandTier Tier { get; }

        /// <summary>Optional group label. Mirrors <see cref="Attributes.RegisterCommandAttribute.Group"/>.</summary>
        public string Group { get; }

        /// <summary>When true, omits the command from Actions. Mirrors <see cref="Attributes.RegisterCommandAttribute.HideFromActions"/>.</summary>
        public bool HideFromActions { get; }

        /// <summary>
        ///     Binds the handler to a runnable delegate. Non-null only for commands
        ///     with a valid <c>(CommandArg[])</c> signature; accessible handlers are
        ///     bound by direct delegate creation, inaccessible ones by a cached,
        ///     exact-identity reflection binding. May throw in builds where the
        ///     handler was stripped; callers must contain failures.
        /// </summary>
        public Func<Action<CommandArg[]>> Binder { get; }

        /// <summary>
        ///     Materializes the handler <see cref="MethodInfo"/> for rejected-command
        ///     diagnostics. Non-null only for commands whose signature was rejected at
        ///     generation time; null for valid commands and for shapes whose metadata
        ///     cannot be addressed.
        /// </summary>
        public Func<MethodInfo> MethodAccessor { get; }

        /// <summary>
        ///     Builds the typed command's registration the way a hand-written
        ///     <see cref="CommandBuilder"/> would. Non-null only for typed
        ///     <c>[RegisterCommand]</c> methods, whose parameters the source
        ///     generator compiled into argument specs; the shell runs the
        ///     factory through the same builder path as
        ///     <see cref="CommandShell.AddCommand(CommandBuilder, out CommandRegistrationHandle)"/>,
        ///     so usage text, errors, and completions cannot drift from the
        ///     builder's. Null for <c>(CommandArg[])</c> commands, which
        ///     bind through <see cref="Binder"/>.
        /// </summary>
        public Func<CommandBuilder> BuilderFactory { get; }

        /// <summary>
        ///     The declaring type's reflection-style full name (containing
        ///     namespace and nested chain joined by dots), as emitted by the
        ///     source generator. Catalog-backed discovery resolves valid
        ///     handlers from it by exact signature without re-scanning the
        ///     assembly's types. Null in hand-built entries and for rejected
        ///     commands, which resolve through their accessor instead.
        /// </summary>
        public string DeclaringTypeName { get; }

        /// <summary>
        ///     Whether the shell can register this entry: a bound
        ///     <c>(CommandArg[])</c> handler through <see cref="Binder"/>, or
        ///     a typed command through <see cref="BuilderFactory"/>. Rejected
        ///     commands (neither) surface the invalid-signature diagnostic at
        ///     registration.
        /// </summary>
        public bool IsValid
        {
            get { return Binder != null || BuilderFactory != null; }
        }

        private Action<CommandArg[]> _boundHandler;

        /// <summary>Loads command catalogs compiled with DxCommandTerminal 1.0.1.</summary>
        public CommandCatalogEntry(
            string name,
            string methodName,
            int minArgCount,
            int maxArgCount,
            string help,
            string hint,
            bool addToHistory,
            bool editorOnly,
            bool developmentOnly,
            bool isDefault,
            Func<Action<CommandArg[]>> binder,
            Func<MethodInfo> methodAccessor,
            CommandExecutionContexts contexts
        )
            : this(
                name,
                methodName,
                minArgCount,
                maxArgCount,
                help,
                hint,
                addToHistory,
                editorOnly,
                developmentOnly,
                isDefault,
                binder,
                methodAccessor,
                contexts,
                declaringTypeName: null
            ) { }

        public CommandCatalogEntry(
            string name,
            string methodName,
            int minArgCount,
            int maxArgCount,
            string help,
            string hint,
            bool addToHistory,
            bool editorOnly,
            bool developmentOnly,
            bool isDefault,
            Func<Action<CommandArg[]>> binder,
            Func<MethodInfo> methodAccessor,
            CommandExecutionContexts contexts = CommandExecutionContextSets.Gameplay,
            string declaringTypeName = null
        )
            : this(
                name,
                methodName,
                minArgCount,
                maxArgCount,
                help,
                hint,
                addToHistory,
                editorOnly,
                developmentOnly,
                isDefault,
                binder,
                methodAccessor,
                contexts,
                declaringTypeName,
                CommandTier.Developer,
                group: null,
                hideFromActions: false
            ) { }

        public CommandCatalogEntry(
            string name,
            string methodName,
            int minArgCount,
            int maxArgCount,
            string help,
            string hint,
            bool addToHistory,
            bool editorOnly,
            bool developmentOnly,
            bool isDefault,
            Func<Action<CommandArg[]>> binder,
            Func<MethodInfo> methodAccessor,
            CommandExecutionContexts contexts,
            string declaringTypeName,
            CommandTier tier,
            string group = null,
            bool hideFromActions = false,
            Func<CommandBuilder> builderFactory = null
        )
        {
            /*
                A blank name is legal here: the legacy discovery path produces
                it for handlers whose inferred name strips to empty (for
                example a method named `Command`), and the shell rejects it at
                registration with the same "Invalid Command Name" diagnostic
                reflection discovery has always produced.
             */
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (string.IsNullOrWhiteSpace(methodName))
            {
                throw new ArgumentException("Method name must not be null or blank.", nameof(methodName));
            }

            if (binder == null && methodAccessor == null)
            {
                throw new ArgumentException("Rejected commands must provide a method accessor for diagnostics.", nameof(methodAccessor));
            }

            Name = name;
            MethodName = methodName;
            MinArgCount = minArgCount;
            MaxArgCount = maxArgCount;
            Help = help;
            Hint = hint;
            AddToHistory = addToHistory;
            EditorOnly = editorOnly;
            DevelopmentOnly = developmentOnly;
            IsDefault = isDefault;
            Binder = binder;
            MethodAccessor = methodAccessor;
            Contexts = contexts;
            DeclaringTypeName = declaringTypeName;
            Tier = tier;
            Group = group;
            HideFromActions = hideFromActions;
            BuilderFactory = builderFactory;
        }

        /// <summary>
        ///     Binds the handler at most once per entry instance: the first
        ///     call invokes <see cref="Binder"/>, later calls return the same
        ///     delegate. Entries from generated catalogs are constructed once
        ///     per domain, so a registration cycle never re-allocates a
        ///     handler; a throwing <see cref="Binder"/> (stripped handler)
        ///     caches nothing and throws again on the next call. A racing
        ///     first pair of calls may build two delegates, one of which
        ///     wins - both bind the same static handler, so the loser is
        ///     unobservable. Null when the entry has no <see cref="Binder"/>.
        /// </summary>
        public Action<CommandArg[]> GetHandler()
        {
            Action<CommandArg[]> handler = _boundHandler;
            if (handler != null)
            {
                return handler;
            }

            Func<Action<CommandArg[]>> binder = Binder;
            if (binder == null)
            {
                return null;
            }

            handler = binder();
            _boundHandler = handler;
            return handler;
        }
    }
}
