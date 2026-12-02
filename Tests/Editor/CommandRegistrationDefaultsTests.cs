namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Reflection;
    using Attributes;
    using Backend;
    using NUnit.Framework;

    /*
        Pins the registration-context contract (#237 E3b2): Contexts defaults
        to Gameplay on every registration path, and the legacy
        EditorOnly/DevelopmentOnly flags map into contexts and tier at
        registration instead of filtering registration by build target.
     */
    public sealed class CommandRegistrationDefaultsTests
    {
        private static readonly Action<CommandArg[]> NoopHandler = _ => { };

        private static readonly MethodInfo MappingMethod = typeof(CommandRegistrationDefaultsTests).GetMethod(
            nameof(MappingFixtureCommand),
            BindingFlags.Static | BindingFlags.NonPublic
        );

        /*
            Declared without [RegisterCommand] so no generated catalog carries
            it; the attribute is built by hand for each case.
         */
        private static void MappingFixtureCommand(CommandArg[] arguments) { }

        [Test]
        public void AttributeContextsDefaultIsGameplay()
        {
            Assert.AreEqual(CommandExecutionContextSets.Gameplay, new RegisterCommandAttribute().Contexts, "Attributed commands opt out of Edit Mode unless they ask for it");
        }

        [Test]
        public void LegacyCommandInfoContextsDefaultIsGameplay()
        {
            CommandInfo info = new(NoopHandler, 0, null, "Legacy registration", null);
            Assert.AreEqual(CommandExecutionContextSets.Gameplay, info.executionContexts, "The legacy CommandInfo constructor defaults to the gameplay contexts");
        }

        [Test]
        public void CatalogEntryContextsDefaultIsGameplay()
        {
            CommandCatalogEntry entry = new(
                "entry-default-contexts",
                "EntryDefaultContexts",
                0,
                -1,
                null,
                null,
                true,
                false,
                false,
                false,
                () =>
                {
                    return NoopHandler;
                },
                null
            );
            Assert.AreEqual(CommandExecutionContextSets.Gameplay, entry.Contexts, "Hand-built catalog entries default to the gameplay contexts");
        }

        [Test]
        public void EditorOnlyFlagRemovesPlayerFromDefaultContextsAtRegistration()
        {
#pragma warning disable 618
            /*
                The obsolete flags stay functional: registration maps
                EditorOnly to Contexts without Player, so the default
                Gameplay set narrows to Editor Play Mode.
             */
            RegisterCommandAttribute attribute = new() { EditorOnly = true };
#pragma warning restore 618
            attribute.NormalizeName(MappingMethod);

            CommandShell.AutoCommand command = CommandShell.AutoCommand.FromReflected(MappingMethod, attribute);
            Assert.AreEqual(CommandExecutionContexts.EditorPlayMode, command.Contexts, "EditorOnly maps the default Gameplay contexts to Editor Play Mode only");
        }

        [Test]
        public void EditorOnlyFlagKeepsExplicitContextsMinusPlayer()
        {
#pragma warning disable 618
            RegisterCommandAttribute attribute = new() { EditorOnly = true, Contexts = CommandExecutionContextSets.All };
#pragma warning restore 618
            attribute.NormalizeName(MappingMethod);

            CommandShell.AutoCommand command = CommandShell.AutoCommand.FromReflected(MappingMethod, attribute);
            Assert.AreEqual(
                CommandExecutionContexts.EditorEditMode | CommandExecutionContexts.EditorPlayMode,
                command.Contexts,
                "EditorOnly removes exactly the Player bit from whatever Contexts the command declares"
            );
        }

        [Test]
        public void DevelopmentOnlyFlagPinsDeveloperTierAtRegistration()
        {
#pragma warning disable 618
            RegisterCommandAttribute attribute = new() { Tier = CommandTier.Player, DevelopmentOnly = true };
#pragma warning restore 618
            attribute.NormalizeName(MappingMethod);

            CommandShell.AutoCommand command = CommandShell.AutoCommand.FromReflected(MappingMethod, attribute);
            Assert.AreEqual(CommandTier.Developer, command.Tier, "DevelopmentOnly maps to the Developer tier so a build profile can strip it");
        }

        [Test]
        public void DevelopmentOnlyFlagKeepsExplicitTierWithoutFlag()
        {
            RegisterCommandAttribute attribute = new() { Tier = CommandTier.Tester };
            attribute.NormalizeName(MappingMethod);

            CommandShell.AutoCommand command = CommandShell.AutoCommand.FromReflected(MappingMethod, attribute);
            Assert.AreEqual(CommandTier.Tester, command.Tier, "Without DevelopmentOnly the declared tier passes through");
        }

        [Test]
        public void CatalogFlagsMapAtRegistration()
        {
#pragma warning disable 618
            /*
               Generated catalogs transport the flags as written; the runtime
               applies the same mapping to catalog commands as to reflected
               ones.
             */
            CommandCatalogEntry entry = new(
                "entry-mapped-flags",
                "EntryMappedFlags",
                0,
                -1,
                null,
                null,
                true,
                true,
                true,
                false,
                () =>
                {
                    return NoopHandler;
                },
                null,
                CommandExecutionContextSets.All,
                null,
                CommandTier.Tester,
                null,
                false
            );
#pragma warning restore 618

            CommandShell.AutoCommand command = CommandShell.AutoCommand.FromCatalog(entry);
            Assert.AreEqual(
                CommandExecutionContexts.EditorEditMode | CommandExecutionContexts.EditorPlayMode,
                command.Contexts,
                "Catalog EditorOnly maps to Contexts without Player"
            );
            Assert.AreEqual(CommandTier.Developer, command.Tier, "Catalog DevelopmentOnly maps to the Developer tier");
        }
    }
}
