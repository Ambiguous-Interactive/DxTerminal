namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using Basic.Reference.Assemblies;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Xunit;

    /*
        Contract tests for the [EnumHelpers] emitter (#480). Sizes still derive
        from the enum declaration: Slots is the highest member value plus one
        (dense, sparse, and gap-start enums included), FlagSpan is the highest
        single-bit flag doubled with composites skipped and sign-bit flags left
        unsized, and SlotCount is the distinct member count. The extension pins
        the rest of the generated surface - dense Values/Names tables, identity
        and switched ToIndex, FromIndex round trips, windowed name lookups over
        gaps and negatives, alias exclusion, and the parse tables - by compiling
        the emitted source and invoking the generated methods through reflection.
    */
    public sealed class EnumHelpersGeneratorTests
    {
        private static readonly string[] LogTypeInputs = { "Runtime/AssemblyInfo.cs", "Runtime/CommandTerminal/Backend/TerminalLogType.cs" };

        private static readonly List<SyntaxTree> Attributes = TestCompilationFactory.LoadRuntimeSources(
            new[] { "Runtime/Attributes/EnumHelpersAttribute.cs", "Runtime/Attributes/EnumHelpersForAttribute.cs" }
        );

        private static List<string> GenerateSources(string fixtureSource)
        {
            List<SyntaxTree> syntaxTrees = new List<SyntaxTree>(Attributes) { CSharpSyntaxTree.ParseText(fixtureSource) };
            CSharpCompilation compilation = CSharpCompilation.Create(
                "WallstopStudios.DxCommandTerminal",
                syntaxTrees,
                NetStandard21.References.All,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new WallstopStudios.DxCommandTerminal.SourceGenerators.EnumHelpersGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> generatorDiagnostics);
            List<Diagnostic> warnings = generatorDiagnostics
                .Where(diagnostic =>
                {
                    return DiagnosticSeverity.Warning <= diagnostic.Severity;
                })
                .ToList();
            Assert.True(0 == warnings.Count, $"generator produced diagnostics: {string.Join("; ", warnings)}");
            List<string> sources = driver
                .GetRunResult()
                .Results.SelectMany(result =>
                {
                    return result.GeneratedSources;
                })
                .Select(source =>
                {
                    return source.SyntaxTree.ToString();
                })
                .ToList();
            sources.Sort(StringComparer.Ordinal);
            return sources;
        }

        private static string Generate(string fixtureSource)
        {
            List<string> sources = GenerateSources(fixtureSource);
            return string.Join(Environment.NewLine, sources);
        }

        private static Assembly CompileFixture(string fixtureSource)
        {
            List<SyntaxTree> syntaxTrees = new List<SyntaxTree>(Attributes) { CSharpSyntaxTree.ParseText(fixtureSource) };
            CSharpCompilation compilation = CSharpCompilation.Create(
                "WallstopStudios.DxCommandTerminal.Fixtures." + Guid.NewGuid().ToString("N"),
                syntaxTrees,
                NetStandard21.References.All,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new WallstopStudios.DxCommandTerminal.SourceGenerators.EnumHelpersGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out ImmutableArray<Diagnostic> generatorDiagnostics);
            List<Diagnostic> errors = generatorDiagnostics
                .Where(diagnostic =>
                {
                    return DiagnosticSeverity.Error == diagnostic.Severity;
                })
                .ToList();
            Assert.True(0 == errors.Count, $"generator produced error diagnostics: {string.Join("; ", errors)}");
            ImmutableArray<Diagnostic> compileDiagnostics = output.GetDiagnostics();
            errors = compileDiagnostics
                .Where(diagnostic =>
                {
                    return DiagnosticSeverity.Error == diagnostic.Severity;
                })
                .ToList();
            Assert.True(0 == errors.Count, $"generated source did not compile: {string.Join("; ", errors)}");
            MemoryStream binary = new MemoryStream();
            Microsoft.CodeAnalysis.Emit.EmitResult result = output.Emit(binary);
            Assert.True(result.Success, "generated compilation did not emit");
            return Assembly.Load(binary.ToArray());
        }

        private static object MakeEnumValue(Assembly assembly, string enumTypeName, object underlyingValue)
        {
            Type enumType = assembly.GetType(enumTypeName);
            Assert.True(enumType != null, $"fixture enum type {enumTypeName} was not found");
            return Enum.ToObject(enumType, Convert.ToInt64(underlyingValue, System.Globalization.CultureInfo.InvariantCulture));
        }

        /*
            Compiles the fixture and invokes one generated static helper through
            reflection, so every behavior pin below runs the exact emitted code
            rather than a paraphrase of it. Fixtures with private or internal
            members need the NonPublic flag; public fixtures simply resolve too.
        */
        private static object Invoke(Assembly assembly, string helperTypeName, string methodName, params object[] arguments)
        {
            Type helperType = assembly.GetType(helperTypeName);
            Assert.True(helperType != null, $"generated helper type {helperTypeName} was not found");
            MethodInfo method = helperType
                .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(candidate =>
                {
                    return string.Equals(candidate.Name, methodName, StringComparison.Ordinal) && candidate.GetParameters().Length == arguments.Length;
                });
            Assert.True(method != null, $"generated method {helperTypeName}.{methodName} was not found");
            return method.Invoke(null, arguments);
        }

        private static long InvokeReturnsOut(Assembly assembly, string helperTypeName, string methodName, object value)
        {
            object[] arguments = new object[] { value, 0L };
            Assert.True((bool)Invoke(assembly, helperTypeName, methodName, arguments));
            return (long)arguments[1];
        }

        [Fact]
        public void ExistingFlagExtensionCanForwardToTheGeneratedStaticMethod()
        {
            const string fixture =
                @"
using WallstopStudios.DxCommandTerminal.Attributes;
namespace Fixtures
{
    [EnumHelpers(GenerateFlagExtension = false)]
    public enum Mode { None = 0, Read = 1, Write = 2 }

    [EnumHelpers]
    public enum Other { None = 0, Read = 1 }

    public static class Original
    {
        public static bool HasFlagNoAlloc(this Mode value, Mode flag)
        {
            return ModeHelpers.HasFlagNoAlloc(value, flag);
        }

        public static bool Check()
        {
            return Mode.Read.HasFlagNoAlloc(Mode.Read)
                && !Mode.Read.HasFlagNoAlloc(Mode.Write)
                && Other.Read.HasFlagNoAlloc(Other.Read);
        }
    }
}";
            Assembly assembly = CompileFixture(fixture);
            Assert.Equal(true, Invoke(assembly, "Fixtures.Original", "Check"));
            Type extension = typeof(System.Runtime.CompilerServices.ExtensionAttribute);
            MethodInfo staticMethod = assembly.GetType("Fixtures.ModeHelpers", throwOnError: true).GetMethod("HasFlagNoAlloc");
            MethodInfo defaultMethod = assembly.GetType("Fixtures.OtherHelpers", throwOnError: true).GetMethod("HasFlagNoAlloc");
            Assert.NotNull(staticMethod);
            Assert.NotNull(defaultMethod);
            Assert.False(staticMethod.IsDefined(extension, false));
            Assert.True(defaultMethod.IsDefined(extension, false));
        }

        [Fact]
        public void AssemblyRequestsGenerateForUnmodifiedAndReferencedEnums()
        {
            const string fixture =
                @"
using Request = WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersForAttribute;

[assembly: Request(typeof(Fixtures.LogType))]
[assembly: Request(typeof(System.DayOfWeek))]
[assembly: Request(typeof(System.AttributeTargets))]
namespace Fixtures
{
    public enum LogType { Error = 0, Warning = 2, Input = 5, ShellMessage = 6 }

    internal static class Consumer
    {
        internal static int[] Counts = new int[LogTypeHelpers.Slots];
    }
}";
            List<string> sources = GenerateSources(fixture);
            Assert.Equal(3, sources.Count);
            Assembly assembly = CompileFixture(fixture);
            Type consumer = assembly.GetType("Fixtures.Consumer", throwOnError: true);
            FieldInfo counts = consumer.GetField("Counts", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.Equal(7, ((int[])counts.GetValue(null)).Length);
            Assert.Equal("Friday", Invoke(assembly, "System.DayOfWeekHelpers", "GetName", DayOfWeek.Friday));
            Assert.Equal(true, Invoke(assembly, "System.AttributeTargetsHelpers", "HasFlagNoAlloc", AttributeTargets.All, AttributeTargets.Assembly));
            Assert.False(assembly.GetType("System.DayOfWeekHelpers", throwOnError: true).IsPublic);
        }

        [Fact]
        public void AssemblyAndDeclarationRequestsCoalesceByType()
        {
            const string fixture =
                @"
using WallstopStudios.DxCommandTerminal.Attributes;
[assembly: EnumHelpersFor(typeof(Fixtures.Kind))]
[assembly: EnumHelpersFor(typeof(Fixtures.Kind))]
namespace Fixtures
{
    [EnumHelpers]
    public enum Kind { First = 0 }
}";
            Assert.Single(GenerateSources(fixture));
            Assembly assembly = CompileFixture(fixture);
            Assert.True(assembly.GetType("Fixtures.KindHelpers", throwOnError: true).IsPublic);
        }

        [Fact]
        public void RuntimeAssemblyRequestsSlotsForTheSerializedLogType()
        {
            List<SyntaxTree> trees = TestCompilationFactory.LoadRuntimeSources(LogTypeInputs);
            trees.AddRange(Attributes);
            trees.Add(
                CSharpSyntaxTree.ParseText(
                    @"namespace UnityEngine { public enum LogType { Error, Assert, Warning, Log, Exception } }
namespace WallstopStudios.DxCommandTerminal.Backend
{
    internal static class Probe { internal const int Length = TerminalLogTypeHelpers.Slots; }
}",
                    cancellationToken: TestContext.Current.CancellationToken
                )
            );
            CSharpCompilation compilation = CSharpCompilation.Create(
                "Runtime",
                trees,
                NetStandard21.References.All,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new EnumHelpersGenerator());
            driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out ImmutableArray<Diagnostic> diagnostics, TestContext.Current.CancellationToken);
            Assert.Empty(diagnostics);
            Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken));
            INamedTypeSymbol probe = output.GetTypeByMetadataName("WallstopStudios.DxCommandTerminal.Backend.Probe");
            Assert.Equal(7, ((IFieldSymbol)Assert.Single(probe.GetMembers("Length"))).ConstantValue);
        }

        [Theory]
        [InlineData("Shared", false)]
        [InlineData("@class", true)]
        public void AssemblyRequestsBindTheExactExternAlias(string alias, bool shadowed)
        {
            CSharpCompilationOptions options = new(OutputKind.DynamicallyLinkedLibrary);
            SyntaxTree contract = CSharpSyntaxTree.ParseText("namespace Contracts { public enum Kind { Value } }", cancellationToken: TestContext.Current.CancellationToken);
            CSharpCompilation library = CSharpCompilation.Create("Library", new[] { contract }, NetStandard21.References.All, options);
            ArgumentNullException.ThrowIfNull(alias);
            MetadataReference reference = library.ToMetadataReference(aliases: ImmutableArray.Create(alias.TrimStart('@')));
            string source =
                $@"extern alias {alias};
[assembly: WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersFor(typeof({alias}::Contracts.Kind))]
namespace Contracts
{{
    internal static class Probe
    {{
        internal static {alias}::Contracts.Kind Get() {{ return KindHelpers.FromIndex(0); }}
    }}
}}";
            List<SyntaxTree> trees = new(Attributes) { CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken) };
            if (shadowed)
            {
                trees.Add(CSharpSyntaxTree.ParseText("namespace Contracts { public enum Kind { Decoy } }", cancellationToken: TestContext.Current.CancellationToken));
            }

            CSharpCompilation compilation = CSharpCompilation.Create("Consumer", trees, NetStandard21.References.All.Append(reference), options);
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new EnumHelpersGenerator());
            driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out ImmutableArray<Diagnostic> diagnostics, TestContext.Current.CancellationToken);
            Assert.Empty(diagnostics);
            Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken));
        }

        [Fact]
        public void AssemblyRequestCanBindAClosedGenericOwner()
        {
            const string fixture =
                @"
[assembly: WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersFor(typeof(Fixtures.Container<Fixtures.Token>.State))]
namespace Fixtures
{
    internal class Token { }
    public class Container<T>
    {
        public enum State : short { Idle = -1, Running = 3 }
    }

    internal static class Consumer
    {
        internal static int Index = Container<Token>.State.Idle.ToIndex();
    }
}";
            Assembly assembly = CompileFixture(fixture);
            Type consumer = assembly.GetType("Fixtures.Consumer", throwOnError: true);
            Assert.Equal(0, consumer.GetField("Index", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null));
        }

        [Fact]
        public void ReferencedAssembliesCanRequestTheSameHelpersIndependently()
        {
            const string source =
                @"
[assembly: WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersFor(typeof(System.DayOfWeek))]
internal class Consumer { internal static int Count = System.DayOfWeekHelpers.Slots; }";
            CSharpCompilationOptions options = new(OutputKind.DynamicallyLinkedLibrary);
            SyntaxTree tree = CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken);
            CSharpCompilation provider = CSharpCompilation.Create("Provider", new List<SyntaxTree>(Attributes) { tree }, NetStandard21.References.All, options);
            GeneratorDriver first = CSharpGeneratorDriver.Create(new EnumHelpersGenerator());
            first.RunGeneratorsAndUpdateCompilation(provider, out Compilation generated, out _, TestContext.Current.CancellationToken);
            using MemoryStream image = new();
            Assert.True(generated.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            CSharpCompilation consumer = CSharpCompilation.Create(
                "Consumer",
                new[] { tree },
                NetStandard21.References.All.Append(MetadataReference.CreateFromImage(image.ToArray())),
                options
            );
            GeneratorDriver second = CSharpGeneratorDriver.Create(new EnumHelpersGenerator());
            second.RunGeneratorsAndUpdateCompilation(consumer, out Compilation output, out ImmutableArray<Diagnostic> diagnostics, TestContext.Current.CancellationToken);
            Assert.Empty(diagnostics);
            Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("sbyte", -128, "127")]
        [InlineData("byte", 0, "255")]
        [InlineData("short", -32768, "32767")]
        [InlineData("ushort", 0, "65535")]
        [InlineData("int", int.MinValue, "2147483647")]
        [InlineData("uint", 0, "4294967295")]
        [InlineData("long", long.MinValue, "9223372036854775807")]
        [InlineData("ulong", 0, "18446744073709551615")]
        public void AssemblyRequestsHandleEveryUnderlyingType(string underlying, long floor, string ceiling)
        {
            string fixture = FormattableString.Invariant(
                $@"
[assembly: WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersFor(typeof(Kind))]
enum Kind : {underlying} {{ Low = {floor}, Alias = {floor}, High = {ceiling} }}"
            );
            Assembly assembly = CompileFixture(fixture);
            object low = MakeEnumValue(assembly, "Kind", floor);
            object high = Enum.Parse(assembly.GetType("Kind", throwOnError: true), "High");
            Assert.Equal(0, Invoke(assembly, "KindHelpers", "ToIndex", low));
            Assert.Equal(1, Invoke(assembly, "KindHelpers", "ToIndex", high));
            Assert.Equal(high, Invoke(assembly, "KindHelpers", "FromIndex", 1));
            Assert.Equal("High", Invoke(assembly, "KindHelpers", "GetName", high));
            object[] arguments = { "Alias", null };
            Assert.Equal(true, Invoke(assembly, "KindHelpers", "TryParseName", arguments));
            Assert.Equal(low, arguments[1]);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("typeof(int)")]
        [InlineData("typeof(Kind[])")]
        [InlineData("typeof(Outer<>.Nested)")]
        [InlineData("typeof(Kind)")]
        public void InvalidAssemblyRequestReportsAtTheAttribute(string target)
        {
            string fixture =
                $@"
using WallstopStudios.DxCommandTerminal.Attributes;
[assembly: EnumHelpersFor({target})]
[assembly: EnumHelpersFor(typeof(System.DayOfWeek))]
class Outer<T> {{ public enum Nested {{ A }} }}
enum Kind {{ Value }}
class KindHelpers {{ }}";
            SyntaxTree tree = CSharpSyntaxTree.ParseText(fixture, cancellationToken: TestContext.Current.CancellationToken);
            CSharpCompilation compilation = CSharpCompilation.Create(
                "InvalidFixture",
                new List<SyntaxTree>(Attributes) { tree },
                NetStandard21.References.All,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new EnumHelpersGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> diagnostics, TestContext.Current.CancellationToken);
            Diagnostic problem = Assert.Single(diagnostics);
            Assert.Equal("DxCmd1007", problem.Id);
            Assert.Equal(DiagnosticSeverity.Error, problem.Severity);
            Assert.Equal($"EnumHelpersFor({target})", tree.GetText(TestContext.Current.CancellationToken).ToString(problem.Location.SourceSpan));
            Assert.Contains("DayOfWeekHelpers", Assert.Single(driver.GetRunResult().GeneratedTrees).ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public void GeneratesSlotsFromTheHighestMember()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Role
    {
        Unknown = 0,
        Command = 1,
        Pending = 9,
    }
}"
            );
            Assert.Contains("internal const int Slots = 10;", source, StringComparison.Ordinal);
            Assert.Contains("internal const int SlotCount = 3;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
        }

        [Fact]
        public void TakenHelperNameStaysUnhelped()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    internal class RoleHelpers { }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    using Helpers = WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersAttribute;

    [Helpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Gaps
    {
        A = 1,
        B = 5,
    }
}"
            );
            Assert.Contains("internal const int Slots = 6;", source, StringComparison.Ordinal);
            Assert.Contains("internal const int SlotCount = 2;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void FlagsSpanRanksTheHighestFlagAndSkipsComposites()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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
        public void LongFlooredEnumLeavesSlotsUnsizedButStillGenerates()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Floored : long
    {
        Only = long.MinValue,
    }
}"
            );
            Assert.Contains("internal const int SlotCount = 1;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("internal const int Slots = ", source, StringComparison.Ordinal);
        }

        [Fact]
        public void NestedEnumFlattensItsOwnerIntoTheHelperName()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    public class View
    {
        [System.Flags]
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum KeyHints
        {
            None = 0,
            Word = 1 << 4,
        }
    }
}"
            );
            Assert.Contains("internal static class View_KeyHintsHelpers", source, StringComparison.Ordinal);
            Assert.DoesNotContain("partial", source, StringComparison.Ordinal);
        }

        [Fact]
        public void PrivateNestedEnumStaysUnhelped()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    public class View
    {
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        private enum KeyHints
        {
            None = 0,
            Word = 1 << 4,
        }
    }
}"
            );
            Assert.True(0 == source.Length, $"expected no generated source, found: {source}");
        }

        [Fact]
        public void GenericOwnerStaysUnhelped()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    public class Holder<T>
    {
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum Key
        {
            Only = 0,
        }
    }
}"
            );
            Assert.True(0 == source.Length, $"expected no generated source, found: {source}");
        }

        [Fact]
        public void ObsoleteErrorEnumStaysUnhelped()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Obsolete(""dead"", true)]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Dead
    {
        Only = 0,
    }
}"
            );
            Assert.True(0 == source.Length, $"expected no generated source, found: {source}");
        }

        [Fact]
        public void FlattenedNamesThatCollideGetAStableSuffix()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum A_B
    {
        Only = 0,
    }

    internal class A
    {
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum B
        {
            Only = 0,
        }
    }
}"
            );
            Assert.Contains("internal static class A_BHelpers" + Environment.NewLine, source, StringComparison.Ordinal);
            Assert.Contains("internal static class A_BHelpers_", source, StringComparison.Ordinal);
        }

        [Fact]
        public void NonFlagsEnumNeverGetsAFlagSpan()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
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

        [Fact]
        public void PublicEnumsGetPublicHelpers()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    public enum Open
    {
        Only = 0,
    }
}"
            );
            Assert.Contains("public static class OpenHelpers", source, StringComparison.Ordinal);
            Assert.Contains("public static bool HasFlagNoAlloc(this global::Fixtures.Open value, global::Fixtures.Open flag)", source, StringComparison.Ordinal);
        }

        [Fact]
        public void OutputIsDeterministicAcrossRuns()
        {
            string fixture =
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Role
    {
        Unknown = 0,
        Pending = 9,
    }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Other
    {
        Only = 3,
    }
}";
            Assert.Equal(Generate(fixture), Generate(fixture));
        }

        [Fact]
        public void EveryEnumGetsItsOwnHintName()
        {
            List<string> sources = GenerateSources(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum One
    {
        Only = 0,
    }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Two
    {
        Only = 0,
    }
}"
            );
            Assert.True(2 == sources.Count, $"expected one generated file per enum, found {sources.Count}");
            Assert.NotEqual(sources[0], sources[1]);
        }

        [Fact]
        public void EmittedSourceCompilesForEveryLookupShape()
        {
            CompileFixture(
                @"
namespace Fixtures
{
    using System;

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Sparse
    {
        A = 0,
        B = 1000,
        C = 2000,
    }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Aliased
    {
        A = 1,
        B = 1,
        C = 2,
    }

    [Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum NegativeFlags : sbyte
    {
        None = 0,
        Low = 1,
        Top = -128,
    }

    [Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum WideFlags : ulong
    {
        None = 0,
        High = 1UL << 63,
    }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum EmptyEnum
    {
    }
}"
            );
        }

        [Fact]
        public void UlongSignBitHighestFlagLeavesFlagSpanUnsized()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum UlongFlags : ulong
    {
        None = 0,
        Low = 1UL << 10,
        Sign = 1UL << 63,
    }
}"
            );
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
            Assert.DoesNotContain("internal const int Slots", source, StringComparison.Ordinal);
        }

        [Fact]
        public void UintBitThirtyHighestFlagLeavesFlagSpanUnsized()
        {
            /*
                The unsigned span doubles in long space but the emitted constant
                is an int: a uint flag at bit 30 doubles to 2^31, which does not
                fit, so the span must stay unsized even though the flag itself
                sits inside the int range.
            */
            string source = Generate(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum UintFlags : uint
    {
        None = 0,
        High = 1u << 30,
    }
}"
            );
            Assert.DoesNotContain("FlagSpan", source, StringComparison.Ordinal);
            Assert.Contains("internal const int Slots = 1073741825;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void EmptyEnumExposesTheFullHelperSurface()
        {
            string source = Generate(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum EmptyEnum
    {
    }
}"
            );
            Assert.Contains("internal const int SlotCount = 0;", source, StringComparison.Ordinal);
            Assert.Contains("internal static readonly global::Fixtures.EmptyEnum[] Values = new global::Fixtures.EmptyEnum[]", source, StringComparison.Ordinal);
            Assert.Contains("internal static readonly string[] Names = new string[]", source, StringComparison.Ordinal);
            Assert.Contains("static bool TryFromIndex(int index, out global::Fixtures.EmptyEnum value)", source, StringComparison.Ordinal);
            Assert.Contains("static bool TryParseName(string name, out global::Fixtures.EmptyEnum value)", source, StringComparison.Ordinal);
            Assert.Contains("static bool TryParseName(string name, bool ignoreCase, out global::Fixtures.EmptyEnum value)", source, StringComparison.Ordinal);
            Assert.Contains("static string GetName(this global::Fixtures.EmptyEnum value)", source, StringComparison.Ordinal);
            Assert.Contains("static bool IsDefined(this global::Fixtures.EmptyEnum value)", source, StringComparison.Ordinal);
        }

        [Fact]
        public void AliasNamesParseToTheirSharedValue()
        {
            /*
                The parse tables read every declared name, aliases included: an
                Enum.TryParse-compatible answer for enum E { First = 1, Alias = 1 }
                resolves "Alias" to the shared value 1.
            */
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Aliased
    {
        First = 1,
        Alias = 1,
    }
}"
            );
            object[] alias = new object[] { "Alias", null };
            Assert.True((bool)Invoke(assembly, "Fixtures.AliasedHelpers", "TryParseName", alias));
            Assert.Equal(1, Convert.ToInt32(alias[1], System.Globalization.CultureInfo.InvariantCulture));
            object[] first = new object[] { "First", null };
            Assert.True((bool)Invoke(assembly, "Fixtures.AliasedHelpers", "TryParseName", first));
            Assert.Equal(1, Convert.ToInt32(first[1], System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void AllAliasEnumWithDisplayNamesStillCompilesAndForwardsDisplayName()
        {
            /*
                An enum whose every value is aliased keeps display names out of
                the keyed tables with the rest of the keyed lookups, so
                GetDisplayName must forward to GetName instead of referencing a
                display table that was never emitted.
            */
            Assembly assembly = CompileFixture(
                @"
namespace UnityEngine
{
    using System;

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Enum, AllowMultiple = false, Inherited = false)]
    public sealed class InspectorNameAttribute : Attribute
    {
        public InspectorNameAttribute(string displayName) { DisplayName = displayName; }

        public string DisplayName { get; }
    }
}

namespace Fixtures
{
    using UnityEngine;

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Aliased
    {
        [InspectorName(""Shown"")]
        A = 1,

        B = 1,
    }
}"
            );
            object aliased = MakeEnumValue(assembly, "Fixtures.Aliased", 1);
            string displayName = (string)Invoke(assembly, "Fixtures.AliasedHelpers", "GetDisplayName", aliased);
            Assert.True(
                string.Equals(displayName, "Shown", StringComparison.Ordinal) || string.Equals(displayName, "A", StringComparison.Ordinal),
                $"GetDisplayName should answer the runtime's own alias text, got: {displayName}"
            );
        }

        [Fact]
        public void ConsumerTypesNamedSystemOrEDoNotBreakGeneration()
        {
            /*
                The generated file imports nothing and spells every reference
                fully qualified, so a consumer type named E or System cannot
                collide with it.
            */
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    internal class E { }

    internal class System { }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Level
    {
        Unknown = 0,
        High = 9,
    }
}"
            );
            object high = MakeEnumValue(assembly, "Fixtures.Level", 9);
            Assert.Equal(9, Convert.ToInt32(Invoke(assembly, "Fixtures.LevelHelpers", "FromIndex", 1), System.Globalization.CultureInfo.InvariantCulture));
            Assert.True((bool)Invoke(assembly, "Fixtures.LevelHelpers", "IsDefined", high));
        }

        [Fact]
        public void CaseOnlyNamesParseInBothCasings()
        { /*
                Two names that differ only by case are distinct declared members;
                the ignore-case parse table keeps the first and the runtime check
                proves the tables initialize instead of throwing on a duplicate
                folded key.
            */
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum CaseOnly
    {
        Foo = 0,
        foo = 1,
    }
}"
            );
            object[] strict = new object[] { "Foo", null };
            Assert.True((bool)Invoke(assembly, "Fixtures.CaseOnlyHelpers", "TryParseName", strict));
            Assert.Equal(0, Convert.ToInt32(strict[1], System.Globalization.CultureInfo.InvariantCulture));
            object[] folded = new object[] { "FOO", true, null };
            Assert.True((bool)Invoke(assembly, "Fixtures.CaseOnlyHelpers", "TryParseName", folded));
            Assert.Equal(0, Convert.ToInt32(folded[2], System.Globalization.CultureInfo.InvariantCulture));
            object[] exact = new object[] { "foo", null };
            Assert.True((bool)Invoke(assembly, "Fixtures.CaseOnlyHelpers", "TryParseName", exact));
            Assert.Equal(1, Convert.ToInt32(exact[1], System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void WideSparseEnumsFallToTheDictionaryShape()
        {
            System.Text.StringBuilder fixture = new System.Text.StringBuilder();
            fixture.AppendLine("namespace Fixtures");
            fixture.AppendLine("{");
            fixture.AppendLine("    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]");
            fixture.AppendLine("    internal enum Spread");
            fixture.AppendLine("    {");
            for (int index = 0; index < 18; ++index)
            {
                fixture.Append("        Member").Append(index).Append(" = ").Append(index * 1000).AppendLine(",");
            }

            fixture.AppendLine("    }");
            fixture.AppendLine("}");
            string source = Generate(fixture.ToString());
            Assert.Contains("private static readonly global::System.Collections.Generic.Dictionary<ulong, string> NameMap", source, StringComparison.Ordinal);
            Assert.DoesNotContain("NameSlots", source, StringComparison.Ordinal);
        }

        [Fact]
        public void ToIndexMapsIdentityEnumsByTheirValue()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Dense
    {
        Unknown = 0,
        First = 1,
        Second = 2,
    }
}"
            );
            object second = MakeEnumValue(assembly, "Fixtures.Dense", 2);
            Assert.Equal(2, Invoke(assembly, "Fixtures.DenseHelpers", "ToIndex", second));
        }

        [Fact]
        public void ToIndexMapsGappedEnumsByDeclaredPosition()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Gaps
    {
        A = 1,
        B = 5,
        C = 3,
    }
}"
            );
            object a = MakeEnumValue(assembly, "Fixtures.Gaps", 1);
            object c = MakeEnumValue(assembly, "Fixtures.Gaps", 3);
            object b = MakeEnumValue(assembly, "Fixtures.Gaps", 5);
            Assert.Equal(0, Invoke(assembly, "Fixtures.GapsHelpers", "ToIndex", a));
            Assert.Equal(1, Invoke(assembly, "Fixtures.GapsHelpers", "ToIndex", c));
            Assert.Equal(2, Invoke(assembly, "Fixtures.GapsHelpers", "ToIndex", b));
            object undefined = MakeEnumValue(assembly, "Fixtures.Gaps", 2);
            Assert.Equal(-1, Invoke(assembly, "Fixtures.GapsHelpers", "ToIndex", undefined));
        }

        [Fact]
        public void FromIndexRoundTripsThroughTheDenseTables()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Gaps
    {
        A = 1,
        B = 5,
        C = 3,
    }
}"
            );
            Assert.Equal(5, Convert.ToInt32(Invoke(assembly, "Fixtures.GapsHelpers", "FromIndex", 2), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(1, Convert.ToInt32(Invoke(assembly, "Fixtures.GapsHelpers", "FromIndex", 0), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(0, Convert.ToInt32(Invoke(assembly, "Fixtures.GapsHelpers", "FromIndex", 99), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(0, Convert.ToInt32(Invoke(assembly, "Fixtures.GapsHelpers", "FromIndex", -1), System.Globalization.CultureInfo.InvariantCulture));

            object[] tryArguments = new object[] { 2, null };
            Assert.True((bool)Invoke(assembly, "Fixtures.GapsHelpers", "TryFromIndex", tryArguments));
            Assert.Equal(5, Convert.ToInt32(tryArguments[1], System.Globalization.CultureInfo.InvariantCulture));
            object[] missing = new object[] { 99, null };
            Assert.False((bool)Invoke(assembly, "Fixtures.GapsHelpers", "TryFromIndex", missing));
            Assert.Equal(0, Convert.ToInt32(missing[1], System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void IsDefinedAnswersEveryDeclaredValueIncludingAliases()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Gaps
    {
        A = 1,
        B = 5,
    }

    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Aliased
    {
        A = 1,
        B = 1,
        C = 2,
    }
}"
            );
            Assert.True((bool)Invoke(assembly, "Fixtures.GapsHelpers", "IsDefined", MakeEnumValue(assembly, "Fixtures.Gaps", 5)));
            Assert.False((bool)Invoke(assembly, "Fixtures.GapsHelpers", "IsDefined", MakeEnumValue(assembly, "Fixtures.Gaps", 2)));
            Assert.True((bool)Invoke(assembly, "Fixtures.AliasedHelpers", "IsDefined", MakeEnumValue(assembly, "Fixtures.Aliased", 1)));
            Assert.False((bool)Invoke(assembly, "Fixtures.AliasedHelpers", "IsDefined", MakeEnumValue(assembly, "Fixtures.Aliased", 3)));
        }

        [Fact]
        public void GetNameAnswersDeclaredValuesAndFallsBackForGaps()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Gaps
    {
        A = 1,
        B = 5,
    }
}"
            );
            Assert.Equal("B", Invoke(assembly, "Fixtures.GapsHelpers", "GetName", MakeEnumValue(assembly, "Fixtures.Gaps", 5)));
            Assert.Equal("A", Invoke(assembly, "Fixtures.GapsHelpers", "GetName", MakeEnumValue(assembly, "Fixtures.Gaps", 1)));
            Assert.Equal("2", Invoke(assembly, "Fixtures.GapsHelpers", "GetName", MakeEnumValue(assembly, "Fixtures.Gaps", 2)));
        }

        [Fact]
        public void TryParseNameResolvesNamesInBothCasings()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Gaps
    {
        A = 1,
        B = 5,
    }
}"
            );
            object[] ordinal = new object[] { "B", null };
            Assert.True((bool)Invoke(assembly, "Fixtures.GapsHelpers", "TryParseName", ordinal));
            Assert.Equal(5, Convert.ToInt32(ordinal[1], System.Globalization.CultureInfo.InvariantCulture));
            object[] relaxed = new object[] { "b", true, null };
            Assert.True((bool)Invoke(assembly, "Fixtures.GapsHelpers", "TryParseName", relaxed));
            Assert.Equal(5, Convert.ToInt32(relaxed[2], System.Globalization.CultureInfo.InvariantCulture));
            object[] strict = new object[] { "b", null };
            Assert.False((bool)Invoke(assembly, "Fixtures.GapsHelpers", "TryParseName", strict));
            object[] undefined = new object[] { "2", null };
            Assert.False((bool)Invoke(assembly, "Fixtures.GapsHelpers", "TryParseName", undefined));
        }

        [Fact]
        public void HasFlagNoAllocAnswersBitwiseWithoutBoxing()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [System.Flags]
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum KeyHints
    {
        None = 0,
        Previous = 1 << 0,
        Next = 1 << 1,
    }
}"
            );
            object both = MakeEnumValue(assembly, "Fixtures.KeyHints", 3);
            object previous = MakeEnumValue(assembly, "Fixtures.KeyHints", 1);
            Assert.True((bool)Invoke(assembly, "Fixtures.KeyHintsHelpers", "HasFlagNoAlloc", both, previous));
            Assert.False((bool)Invoke(assembly, "Fixtures.KeyHintsHelpers", "HasFlagNoAlloc", previous, both));
        }

        [Fact]
        public void ConversionsRankNegativeMembersThroughTheSignedDomain()
        {
            Assembly assembly = CompileFixture(
                @"
namespace Fixtures
{
    [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
    internal enum Floors : int
    {
        Below = -1,
        Zero = 0,
    }
}"
            );
            object below = MakeEnumValue(assembly, "Fixtures.Floors", -1);
            Assert.Equal(-1L, InvokeReturnsOut(assembly, "Fixtures.FloorsHelpers", "TryConvertToInt64", below));
            object[] unsigned = new object[] { below, 0UL };
            Assert.True((bool)Invoke(assembly, "Fixtures.FloorsHelpers", "TryConvertToUInt64", unsigned));
            Assert.Equal(18446744073709551615UL, (ulong)unsigned[1]);
        }
    }
}
