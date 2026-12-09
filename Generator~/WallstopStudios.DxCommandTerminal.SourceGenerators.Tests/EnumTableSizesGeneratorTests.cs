namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.Linq;
    using Basic.Reference.Assemblies;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Xunit;

    /*
        Contract tests for the [GenerateTableSizes] emitter (#480). The size
        derives from the enum declaration: Slots is the highest member value
        plus one (dense, sparse, and gap-start enums included), FlagSpan is
        the highest single-bit flag doubled with composites skipped and
        sign-bit flags left unsized, and a nested enum lands in a nested
        sizes class inside its partial host. The pin that matters: adding a
        member past the sized one changes the generated value at the next
        compile, which is the failure mode #480 raised for hand-written
        arithmetic.
    */
    public sealed class EnumTableSizesGeneratorTests
    {
        private const string GeneratedHintName = "DxCommandTerminalTableSizes.g.cs";

        private const string AttributeSource =
            @"
namespace WallstopStudios.DxCommandTerminal.Attributes
{
    using System;

    [AttributeUsage(AttributeTargets.Enum, AllowMultiple = false, Inherited = false)]
    public sealed class GenerateTableSizesAttribute : Attribute { }
}";

        private static string Generate(string fixtureSource)
        {
            List<SyntaxTree> syntaxTrees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(AttributeSource), CSharpSyntaxTree.ParseText(fixtureSource) };
            CSharpCompilation compilation = CSharpCompilation.Create(
                "WallstopStudios.DxCommandTerminal",
                syntaxTrees,
                NetStandard21.References.All,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new WallstopStudios.DxCommandTerminal.SourceGenerators.EnumTableSizesGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out ImmutableArray<Diagnostic> generatorDiagnostics);
            List<Diagnostic> warnings = generatorDiagnostics
                .Where(diagnostic =>
                {
                    return DiagnosticSeverity.Warning <= diagnostic.Severity;
                })
                .ToList();
            Assert.True(0 == warnings.Count, $"generator produced diagnostics: {string.Join("; ", warnings)}");
            SyntaxTree generated = output.SyntaxTrees.FirstOrDefault(tree =>
            {
                return tree.FilePath == GeneratedHintName || tree.FilePath.EndsWith(GeneratedHintName, StringComparison.Ordinal);
            });
            return generated == null ? string.Empty : generated.ToString();
        }

        [Fact]
        public void GeneratesSlotsFromTheHighestMember()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Role
    {
        Unknown = 0,
        Command = 1,
        Pending = 9,
    }
}"
            );
            Assert.Contains("internal const int Slots = 10;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void TakenSizesNameStaysUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    internal class RoleTableSizes { }

    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Role
    {
        Pending = 9,
    }
}"
            );
            Assert.True(0 == source.Length, $"expected no generated source, found: {source}");
        }

        [Fact]
        public void AliasSpelledAttributeStillGenerates()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    using Sizes = WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizesAttribute;

    [Sizes]
    internal enum Role
    {
        Pending = 9,
    }
}"
            );
            Assert.Contains("internal const int Slots = 10;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void AddingAMemberPastTheSizedOneUpdatesSlots()
        {
            string before = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Role
    {
        Unknown = 0,
        Command = 1,
        Pending = 9,
    }
}"
            );
            string after = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Role
    {
        Unknown = 0,
        Command = 1,
        Pending = 9,
        Newest = 10,
    }
}"
            );
            Assert.Contains("internal const int Slots = 10;", before, StringComparison.Ordinal);
            Assert.Contains("internal const int Slots = 11;", after, StringComparison.Ordinal);
        }

        [Fact]
        public void SparseEnumsSizeFromTheHighestValueNotTheMemberCount()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Gaps
    {
        A = 1,
        B = 5,
    }
}"
            );
            Assert.Contains("internal const int Slots = 6;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void FlagsSpanRanksTheHighestFlagAndSkipsComposites()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum KeyHints
    {
        None = 0,
        Previous = 1 << 0,
        Word = 1 << 4,
        All = Previous | Word,
    }
}"
            );
            Assert.Contains("internal const int Slots = 18;", source, StringComparison.Ordinal);
            Assert.Contains("internal const int FlagSpan = 32;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void SignBitHighestFlagLeavesFlagSpanUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum SignedFlags
    {
        None = 0,
        Low = 1,
        Top = int.MinValue,
    }
}"
            );
            Assert.Contains("internal const int Slots = 2;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void BitThirtyHighestFlagLeavesFlagSpanUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum WideFlags
    {
        None = 0,
        High = 1 << 30,
    }
}"
            );
            Assert.Contains("internal const int Slots = 1073741825;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void NegativeNarrowHighestFlagLeavesFlagSpanUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum NarrowFlags : sbyte
    {
        None = 0,
        Low = 1,
        Top = -128,
    }
}"
            );
            Assert.Contains("internal const int Slots = 2;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void LongSignBitHighestFlagLeavesFlagSpanUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum LongFlags : long
    {
        None = 0,
        Low = 1,
        Sign = long.MinValue,
    }
}"
            );
            Assert.Contains("internal const int Slots = 2;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void LongFlooredEnumStaysUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Floored : long
    {
        Only = long.MinValue,
    }
}"
            );
            Assert.True(0 == source.Length, $"expected no generated source, found: {source}");
        }

        [Fact]
        public void NestedEnumLandsInAPartialHostChain()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    public partial class View
    {
        [System.Flags]
        [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
        private enum KeyHints
        {
            None = 0,
            Word = 1 << 4,
        }
    }
}"
            );
            Assert.Contains("partial class View", source, StringComparison.Ordinal);
            Assert.Contains("private static class KeyHintsTableSizes", source, StringComparison.Ordinal);
            Assert.Contains("internal const int FlagSpan = 32;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void NonFlagsEnumNeverGetsAFlagSpan()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
    internal enum Plain
    {
        Low = 1,
        High = 8,
    }
}"
            );
            Assert.Contains("internal const int Slots = 9;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void UnattributedEnumsEmitNothing()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    internal enum Unattributed
    {
        Only = 0,
    }
}"
            );
            Assert.True(0 == source.Length, $"expected no generated source, found: {source}");
        }
    }
}
