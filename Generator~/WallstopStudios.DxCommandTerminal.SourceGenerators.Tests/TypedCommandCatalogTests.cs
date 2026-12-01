namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Linq;
    using System.Reflection;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Xunit;

    /*
        Emission tests for typed [RegisterCommand] methods (#237 E3c). A
        typed method emits the same builder registration a hand-written
        CommandBuilder would produce, carried on the catalog entry as a
        Func<CommandBuilder> factory, so usage text, errors, and completions
        come from the builder path by construction.
    */
    public sealed class TypedCommandCatalogTests
    {
        private const string TypedHealFixture =
            @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class TypedCommands
    {
        public static int HealInvocations;

        [RegisterCommand(""typedheal"", Help = ""Heals a target"")]
        public static void TypedHeal(
            [Arg(Min = 1, Max = 100)] int amount,
            [Arg(Choices = new[] { ""self"", ""ally"", ""enemy"" })] string target = ""self"")
        {
            HealInvocations++;
        }
    }
}";

        [Fact]
        public void TypedMethodEmitsABuilderFactoryEntry()
        {
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(TestCompilationFactory.CreateCompilation("TypedCommands", TypedHealFixture));
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            CatalogView catalog = CatalogView.Load(assembly);

            object entry = catalog.Entries.Single(candidate => catalog.NameOf(candidate) == "typedheal");
            Assert.True(
                catalog.HasValidSignature(entry),
                "A typed [RegisterCommand] method must emit a valid builder-backed catalog entry; " + "the generator emitted it as a rejected invalid-signature command instead"
            );

            PropertyInfo factoryProperty = catalog.EntryType.GetProperty("BuilderFactory");
            Assert.True(factoryProperty != null, "CommandCatalogEntry exposes BuilderFactory for typed commands");

            Delegate factory = (Delegate)factoryProperty.GetValue(entry);
            Assert.True(factory != null, "The typed entry carries a builder factory");
            object builder = factory.DynamicInvoke();
            Assert.True(builder != null, "The builder factory produces a CommandBuilder");
            string name = (string)builder.GetType().GetProperty("Name").GetValue(builder);
            Assert.Equal("typedheal", name);
        }
    }
}
