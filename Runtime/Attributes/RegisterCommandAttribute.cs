namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;
    using System.Reflection;
    using Backend;

    /// <summary>
    ///     Exposes a static method as a terminal command.
    ///     For example, place <c>[RegisterCommand("ping", Help = "Test the connection")]</c>
    ///     on a method that takes a <c>CommandArg[]</c> and returns <c>void</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RegisterCommandAttribute : Attribute
    {
        /// <summary>Name to type in the terminal. Omit it to derive a name from the method.</summary>
        public string Name { get; set; }

        /// <summary>Fewest arguments accepted after the command name for an array handler.</summary>
        public int MinArgCount { get; set; }

        /*
            int, not int?: attribute properties must be constant-compatible,
            so nullable types are not legal here. Negative means unbounded;
            CommandInfo normalizes it to null at registration.
         */
        /// <summary>Most arguments accepted by an array handler. A negative value allows any number.</summary>
        public int MaxArgCount { get; set; } = -1;

        /// <summary>A short description of the command for the help listing.</summary>
        public string Help { get; set; }

        /// <summary>A usage hint for arguments, such as <c>amount [target]</c>.</summary>
        public string Hint { get; set; }

        /// <summary>Group label for the command in Actions.</summary>
        public string Group { get; set; }

        /// <summary>Audience for UI filters and build profiles. Defaults to Developer.</summary>
        public CommandTier Tier { get; set; } = CommandTier.Developer;

        /// <summary>Hides the command card in Actions. Use <see cref="Contexts"/> to restrict where the command can run.</summary>
        public bool HideFromActions { get; set; }

        /// <summary>
        ///     Legacy editor-only marker. Registration maps it to
        ///     <see cref="Contexts"/> without
        ///     <see cref="Backend.CommandExecutionContexts.Player"/>; use
        ///     <see cref="Contexts"/> directly.
        /// </summary>
        [Obsolete("Use Contexts without CommandExecutionContexts.Player; EditorOnly maps to that set at registration")]
        public bool EditorOnly { get; set; }

        /// <summary>
        ///     Legacy development-only marker. Registration maps it to
        ///     <see cref="Tier"/>'s <see cref="CommandTier.Developer"/>; use
        ///     <see cref="Tier"/> directly.
        /// </summary>
        [Obsolete("Use Tier = CommandTier.Developer; DevelopmentOnly maps to that tier at registration")]
        public bool DevelopmentOnly { get; set; }

        /// <summary>Whether to record the command line in history. Enabled by default.</summary>
        public bool AddToHistory { get; set; } = true;

        /// <summary>
        ///     Environments the command may run in. Defaults to
        ///     <see cref="CommandExecutionContextSets.Gameplay"/> (Editor Play
        ///     Mode and players); Edit Mode execution requires explicit
        ///     opt-in by including
        ///     <see cref="Backend.CommandExecutionContexts.EditorEditMode"/>.
        /// </summary>
        public CommandExecutionContexts Contexts { get; set; } = CommandExecutionContextSets.Gameplay;

        // Should not be used by client code - internal flag to indicate that this is a "Default", or in-built command
        internal bool Default { get; set; }

        /*
            Raw legacy flags as written, for registration-time mapping
            (#237 E3b2). Discovery and the bake consume these instead of the
            obsolete properties, so these accessors are the only internal
            read site.
         */
        internal bool LegacyEditorOnly
        {
#pragma warning disable 618
            get { return EditorOnly; }
#pragma warning restore 618
        }

        internal bool LegacyDevelopmentOnly
        {
#pragma warning disable 618
            get { return DevelopmentOnly; }
#pragma warning restore 618
        }

        /// <summary>Sets a command name or leaves it for discovery to infer from the method.</summary>
        public RegisterCommandAttribute(string commandName = null)
        {
            if (commandName == null)
            {
                Name = null;
                return;
            }

            if (0 <= commandName.IndexOf(' ', StringComparison.Ordinal))
            {
                commandName = commandName.Replace(" ", string.Empty, StringComparison.Ordinal);
            }

            Name = commandName.Trim();
        }

        internal RegisterCommandAttribute(bool isDefault)
            : this(string.Empty)
        {
            Default = isDefault;
        }

        private static string InferCommandName(string methodName)
        {
            const string commandId = "COMMAND";
            int index = methodName.IndexOf(commandId, StringComparison.OrdinalIgnoreCase);

            // Method is prefixed, suffixed with, or contains "COMMAND".
            string commandName = 0 <= index ? methodName.Remove(index, commandId.Length) : methodName;

            return commandName;
        }

        /// <summary>Fills a blank name from the method name without its first occurrence of <c>Command</c>, then removes spaces.</summary>
        public void NormalizeName(MethodInfo method)
        {
            if (method == null)
            {
                throw new ArgumentNullException(nameof(method));
            }

            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = InferCommandName(method.Name);
            }

            if (0 <= Name.IndexOf(' ', StringComparison.Ordinal))
            {
                Name = Name.Replace(" ", string.Empty, StringComparison.Ordinal);
            }

            Name = Name.Trim();
        }
    }
}
