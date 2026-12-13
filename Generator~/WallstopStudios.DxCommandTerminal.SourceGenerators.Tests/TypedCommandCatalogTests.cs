namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Collections.Immutable;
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

        /*
            One fixture exercising every mapping at once: the chain text each
            parameter must produce is pinned below against the generated
            source.
        */
        private const string MappingMatrixFixture =
            @"
namespace Fixtures
{
    using System.Collections.Generic;
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class MatrixCommands
    {
        public enum Mode { Fast, Slow }

        public static IReadOnlyList<string> QuestNames { get { return null; } }

        public static List<int> ItemIds() { return null; }

        [RegisterCommand(""matrix"", Help = ""Full mapping"", Group = ""Cheats"", Tier = CommandTier.Tester, HideFromActions = true, AddToHistory = false, Hint = ""custom hint"", Contexts = CommandExecutionContexts.EditorEditMode)]
        public static void Matrix(
            [Arg(Min = 1, Max = 100)] int amount,
            [Arg(Choices = new[] { ""self"", ""ally"" })] string target = ""self"",
            [Arg(Choices = new[] { ""1"", ""2"" })] int slot = 1,
            [Arg(ChoicesFrom = nameof(QuestNames))] string quest = null,
            [Arg(ChoicesFrom = nameof(ItemIds))] int itemId = 0,
            [Arg(Min = 3000000000UL, Max = 4000000000UL)] ulong weight = 3000000000UL,
            [Arg(Help = ""the flag"")] bool flag = true,
            Mode mode = Mode.Slow,
            params int[] tags)
        {
        }

        [RegisterCommand(""contextual"")]
        public static void Contextual(CommandExecutionContext context = default, [Arg(Min = 0, Max = 9)] int hp = 10)
        {
        }
    }
}";

        [Fact]
        public void TypedMethodEmitsABuilderFactoryEntry()
        {
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(TestCompilationFactory.CreateCompilation("TypedCommands", TypedHealFixture));
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            CatalogView catalog = CatalogView.Load(assembly);

            object entry = catalog.Entries.Single(candidate =>
            {
                return catalog.NameOf(candidate) == "typedheal";
            });
            Assert.True(
                catalog.HasValidSignature(entry),
                "A typed [RegisterCommand] method must emit a valid builder-backed catalog entry; " + "the generator emitted it as a rejected invalid-signature command instead"
            );

            Delegate factory = catalog.BuilderFactoryOf(entry);
            Assert.True(factory != null, "The typed entry carries a builder factory");
            object builder = factory.DynamicInvoke();
            Assert.True(builder != null, "The builder factory produces a CommandBuilder");
            string name = (string)builder.GetType().GetProperty("Name").GetValue(builder);
            Assert.Equal("typedheal", name);
        }

        [Fact]
        public void TypedMappingsEmitTheBuilderChains()
        {
            (SyntaxTree generated, CSharpCompilation output) = TestCompilationFactory.RunGenerator(TestCompilationFactory.CreateCompilation("MappingMatrix", MappingMatrixFixture));
            TestCompilationFactory.CompileAndLoad(output);
            string source = generated.ToString();

            /*
                One pin per [Arg] rule, in declaration order. The chains are
                exactly what the equal builder command would write, so usage
                text, errors, and completions match by construction.
            */
            Assert.Contains(".Arg<int>(\"amount\", static spec => { return spec.Required().Range(1, 100); })", source, StringComparison.Ordinal);
            Assert.Contains(".Arg<string>(\"target\", static spec => { return spec.Default(\"self\").Choices(\"self\", \"ally\"); })", source, StringComparison.Ordinal);
            Assert.Contains(".Arg<int>(\"slot\", static spec => { return spec.Default(1).Choices(", source, StringComparison.Ordinal);
            Assert.Contains("ParseChoice<int>(\"1\", \"slot\")", source, StringComparison.Ordinal);
            Assert.Contains(
                ".Arg<string>(\"quest\", static spec => { return spec.Default(default(string)).Choices(static _ => { return global::Fixtures.MatrixCommands.QuestNames; }); })",
                source,
                StringComparison.Ordinal
            );
            Assert.Contains(
                ".Arg<int>(\"itemId\", static spec => { return spec.Default(0).Choices(static _ => { return global::Fixtures.MatrixCommands.ItemIds(); }); })",
                source,
                StringComparison.Ordinal
            );
            int weightIndex = source.IndexOf("\"weight\"", StringComparison.Ordinal);
            Assert.True(
                0 <= weightIndex,
                "weight emission missing. Window:\n" + (weightIndex == -1 ? "" : source[Math.Max(0, weightIndex - 300)..Math.Min(source.Length, weightIndex + 200)])
            );
            Assert.Contains(".Arg<bool>(\"flag\", static spec => { return spec.Default(true).BoolChoices().Describe(\"the flag\"); })", source, StringComparison.Ordinal);
            Assert.Contains(
                ".Arg<global::Fixtures.MatrixCommands.Mode>(\"mode\", static spec => { return spec.Default((global::Fixtures.MatrixCommands.Mode)(1)).EnumChoices(); })",
                source,
                StringComparison.Ordinal
            );
            Assert.Contains(".Remaining<int>(\"tags\", static spec => { return spec; })", source, StringComparison.Ordinal);
            Assert.Contains(".Group(\"Cheats\")", source, StringComparison.Ordinal);
            int factoryIndex = source.IndexOf(".Group(\"Cheats\")", StringComparison.Ordinal);
            Assert.True(
                0 <= factoryIndex,
                "Group emission missing. Source:\n" + (factoryIndex == -1 ? source : source[Math.Max(0, factoryIndex - 400)..Math.Min(source.Length, factoryIndex + 400)])
            );
            Assert.Contains(".Contexts((global::WallstopStudios.DxCommandTerminal.Backend.CommandExecutionContexts)(1))", source, StringComparison.Ordinal);
            Assert.Contains(".Tier((global::WallstopStudios.DxCommandTerminal.Backend.CommandTier)(2))", source, StringComparison.Ordinal);
            Assert.Contains(".HideFromActions(true)", source, StringComparison.Ordinal);
            Assert.Contains(".AddToHistory(false)", source, StringComparison.Ordinal);
            Assert.Contains(".Hint(\"custom hint\")", source, StringComparison.Ordinal);
            Assert.Contains(
                ".Handler(static (context, arguments) => { global::Fixtures.MatrixCommands.Matrix(arguments.Get<int>(\"amount\"), arguments.Get<string>(\"target\"), arguments.Get<int>(\"slot\"), arguments.Get<string>(\"quest\"), arguments.Get<int>(\"itemId\"), arguments.Get<ulong>(\"weight\"), arguments.Get<bool>(\"flag\"), arguments.Get<global::Fixtures.MatrixCommands.Mode>(\"mode\"), arguments.Get<int[]>(\"tags\")); })",
                source,
                StringComparison.Ordinal
            );

            Assert.Contains(".Arg<int>(\"hp\", static spec => { return spec.Default(10).Range(0, 9); })", source, StringComparison.Ordinal);
            Assert.Contains(
                ".Handler(static (context, arguments) => { global::Fixtures.MatrixCommands.Contextual(context, arguments.Get<int>(\"hp\")); })",
                source,
                StringComparison.Ordinal
            );
        }

        [Fact]
        public void PrivateChoicesFromMemberHostsTheFactoryInTheHolder()
        {
            /*
                The catalog cannot name a private choice member; the factory
                must live in the holder's own partial companion, where the
                private member is in scope.
            */
            string fixture =
                @"
namespace Fixtures
{
    using System.Collections.Generic;
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static partial class ScopedCommands
    {
        private static IReadOnlyList<string> Modes { get { return new[] { ""walk"", ""fly"" }; } }

        [RegisterCommand]
        public static void Scoped([Arg(ChoicesFrom = nameof(Modes))] string mode = ""walk"") { }
    }
}";
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(TestCompilationFactory.CreateCompilation("ScopedChoicesFrom", fixture));
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            CatalogView catalog = CatalogView.Load(assembly);
            object entry = catalog.Entries.Single(candidate =>
            {
                return catalog.NameOf(candidate) == "Scoped";
            });
            Assert.True(catalog.HasValidSignature(entry), "Sanity: the typed command emits a factory");
            string source = TestCompilationFactory.GeneratedSource(output);
            int catalogIndex = source.IndexOf("internal static class CommandCatalog", StringComparison.Ordinal);
            int companionIndex = source.IndexOf("DxCommandTerminalBinder", StringComparison.Ordinal);
            int modesIndex = source.IndexOf(".Choices(static _ => { return global::Fixtures.ScopedCommands.Modes; })", StringComparison.Ordinal);
            Assert.True(0 <= modesIndex, "The dynamic choices reference the member by name");
            Assert.True(0 <= companionIndex, "A partial companion is emitted");
            Assert.True(catalogIndex < modesIndex && companionIndex < modesIndex, "The private member access must live in the holder's companion, not the catalog");
        }

        [Theory]
        [InlineData("MinArgCount = 1")]
        [InlineData("MaxArgCount = 4")]
        public void ExplicitCountsOnATypedMethodIsAGeneratorError(string counts)
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class CountedCommands
    {
        [RegisterCommand("
                + counts
                + @")]
        public static void Counted(int amount) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("Counted", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1001";
            });
        }

        [Theory]
        [InlineData("public static void ByRef(ref int value) { }", "by reference")]
        [InlineData("public static int Valued(int value) { return value; }", "must return void")]
        [InlineData("public static void Mixed(int value, CommandArg[] args) { }", "keeps the legacy path")]
        [InlineData("public static void MidArray(int[] first, string last) { }", "only use an array for the trailing parameter")]
        [InlineData("public static void DefaultedRemaining(params int[] tags = null) { }", "must not give the trailing array")]
        [InlineData("public static void GenericBound<T>(int level) { }", "must not be generic")]
        [InlineData("public static void Grid(int[,] cells) { }", "one-dimensional array")]
        [InlineData("public static unsafe void Run(int* value) { }", "cannot address")]
        public void TypedSignatureMisuseIsAGeneratorError(string method, string expectedFragment)
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class MisusedCommands
    {
        [RegisterCommand]
        "
                + method
                + @"
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("MisusedSignature", fixture));
            Diagnostic diagnostic = Assert.Single(diagnostics, candidate =>
            {
                return candidate.Id == "DxCmd1002";
            });
            Assert.Contains(expectedFragment, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        [Fact]
        public void MissingChoicesFromMemberIsAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class MissingCommands
    {
        [RegisterCommand]
        public static void Choiced([Arg(ChoicesFrom = nameof(Nope))] string target = ""a"") { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("MissingChoicesFrom", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1004";
            });
        }

        [Theory]
        [InlineData("CommandExecutionContext context, [Arg(Min = 0)] int first", "must declare a default")]
        [InlineData("int first, CommandExecutionContext context = default", "only the first parameter")]
        public void MisplacedContextParameterIsAGeneratorError(string parameters, string expectedFragment)
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class ContextCommands
    {
        [RegisterCommand]
        public static void Contexted("
                + parameters
                + @") { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("MisplacedContext", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1005"
                    && diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains(expectedFragment, StringComparison.Ordinal);
            });
        }

        [Fact]
        public void RequiredContextParameterWithoutDefaultIsAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class RequiredContextCommands
    {
        [RegisterCommand]
        public static void Contexted(CommandExecutionContext context, int hp) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("RequiredContext", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1005";
            });
        }

        [Fact]
        public void PartialRangeBoundsIsAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class PartialRangeCommands
    {
        [RegisterCommand]
        public static void Ranged([Arg(Min = 1)] int amount) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("PartialRange", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1003";
            });
        }

        [Fact]
        public void NonPrimitiveAttributeValueIsAGeneratorErrorWithoutAborting()
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class ArrayBoundCommands
    {
        [RegisterCommand]
        public static void Ranged([Arg(Min = new int[] { 1 }, Max = 2)] int amount) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("ArrayBound", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1003";
            });
        }

        [Fact]
        public void StringBoundsAreAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using System;
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class StringBoundCommands
    {
        [RegisterCommand]
        public static void Ranged([Arg(Min = ""a"", Max = ""z"")] Guid value) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("StringBound", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1003";
            });
        }

        [Fact]
        public void GenericChoicesFromMemberIsAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using System.Collections.Generic;
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class GenericProviderCommands
    {
        public static string[] Options<T>() { return null; }

        [RegisterCommand]
        public static void Choiced([Arg(ChoicesFrom = nameof(Options))] string mode = ""a"") { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("GenericChoicesFrom", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1004";
            });
        }

        [Fact]
        public void BoundTypeMismatchWithParameterIsAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class WrongBoundCommands
    {
        [RegisterCommand]
        public static void Ranged([Arg(Min = 1.5, Max = 2.5)] int amount) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("WrongBound", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1003";
            });
        }

        [Fact]
        public void PrivateTypedCommandInNonPartialHolderIsAGeneratorError()
        {
            string fixture =
                @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static class HiddenCommands
    {
        [RegisterCommand]
        private static void Hidden(int amount) { }
    }
}";
            ImmutableArray<Diagnostic> diagnostics = TestCompilationFactory.RunGeneratorWithDiagnostics(TestCompilationFactory.CreateCompilation("HiddenTyped", fixture));
            Assert.Contains(diagnostics, diagnostic =>
            {
                return diagnostic.Id == "DxCmd1006";
            });
        }

        [Fact]
        public void TypedCommandsEmitWithoutTheFactoryContract()
        {
            /*
                Version skew: a consumer compilation carrying a runtime older
                than the BuilderFactory contract must keep today's behavior -
                no factory, no diagnostics, the typed method stays on the
                invalid-signature path.
            */
            string staleContract =
                @"
namespace WallstopStudios.DxCommandTerminal.Backend
{
    public sealed class CommandCatalogEntry
    {
        public string Name { get; }
        public string MethodName { get; }
        public int MinArgCount { get; }
        public int MaxArgCount { get; }
        public string Help { get; }
        public string Hint { get; }
        public bool AddToHistory { get; }
        public bool EditorOnly { get; }
        public bool DevelopmentOnly { get; }
        public bool IsDefault { get; }
        public CommandExecutionContexts Contexts { get; }
        public CommandTier Tier { get; }
        public string Group { get; }
        public bool HideFromActions { get; }
        public System.Func<System.Action<CommandArg[]>> Binder { get; }
        public System.Func<System.Reflection.MethodInfo> MethodAccessor { get; }
        public string DeclaringTypeName { get; }
        public bool IsValid { get { return Binder != null; } }

        public CommandCatalogEntry(
            string name, string methodName, int minArgCount, int maxArgCount, string help, string hint,
            bool addToHistory, bool editorOnly, bool developmentOnly, bool isDefault,
            System.Func<System.Action<CommandArg[]>> binder, System.Func<System.Reflection.MethodInfo> methodAccessor,
            CommandExecutionContexts contexts, string declaringTypeName, CommandTier tier,
            string group, bool hideFromActions)
        {
            Name = name; MethodName = methodName; MinArgCount = minArgCount; MaxArgCount = maxArgCount;
            Help = help; Hint = hint; AddToHistory = addToHistory; EditorOnly = editorOnly;
            DevelopmentOnly = developmentOnly; IsDefault = isDefault; Binder = binder;
            MethodAccessor = methodAccessor; Contexts = contexts; DeclaringTypeName = declaringTypeName;
            Tier = tier; Group = group; HideFromActions = hideFromActions;
        }
    }
}";
            string fixture = TypedHealFixture.Replace("namespace Fixtures", "namespace StaleFixtures", StringComparison.Ordinal);
            CSharpCompilation compilation = TestCompilationFactory.CreateCompilation("StaleContract", staleContract + fixture, includeCommandCatalogEntry: false);
            (SyntaxTree generated, _) = TestCompilationFactory.RunGenerator(compilation);
            string source = generated.ToString();
            Assert.DoesNotContain("CreateBuilder", source, StringComparison.Ordinal);
            Assert.DoesNotContain("BuilderFactory", source, StringComparison.Ordinal);
            Assert.Contains("global::StaleFixtures.TypedCommands", source, StringComparison.Ordinal);
        }
    }
}
