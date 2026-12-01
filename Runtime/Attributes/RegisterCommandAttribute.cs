namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;
    using System.Reflection;
    using Backend;

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RegisterCommandAttribute : Attribute
    {
        public string Name { get; set; }
        public int MinArgCount { get; set; }

        /*
            int, not int?: attribute properties must be constant-compatible,
            so nullable types are not legal here. Negative means unbounded;
            CommandInfo normalizes it to null at registration.
         */
        public int MaxArgCount { get; set; } = -1;
        public string Help { get; set; }
        public string Hint { get; set; }
        public string Group { get; set; }
        public CommandTier Tier { get; set; } = CommandTier.Developer;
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
