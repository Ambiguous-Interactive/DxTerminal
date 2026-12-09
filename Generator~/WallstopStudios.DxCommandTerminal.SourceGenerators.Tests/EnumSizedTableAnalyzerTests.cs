namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.Linq;
    using System.Threading;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.Diagnostics;
    using WallstopStudios.DxCommandTerminal.Analyzers;
    using Xunit;

    /*
        Contract tests for the enum-sized table analyzer (#480). Stale fixtures
        add a member past the sized one on each audited shape (const + 1, local
        const + 1, array size + 1, stackalloc + 1, flags << 1) and pin DxCmd0006
        to fire exactly once. Compliant fixtures pin that the four current
        Runtime sites (CommandSyntaxRole, TerminalLogType, KeyHints, InputKeys)
        stay silent, that value equality suffices for duplicate maxima and for
        composite flag members above the highest flag, and that everything
        outside the audited shapes (plain arithmetic, loop bounds, literal-first
        order, subtraction, shift by two, non-enum and non-int operands,
        non-flags shifts) never fires.
    */
    public sealed class EnumSizedTableAnalyzerTests
    {
        private const string DiagnosticId = "DxCmd0006";

        private const string DiagnosticIdPrefix = "DxCmd";

        private const string RepoAssemblyName = "WallstopStudios.DxCommandTerminal";

        private static readonly string[] RepoAssemblyNames =
        {
            "WallstopStudios.DxCommandTerminal",
            "WallstopStudios.DxCommandTerminal.Editor",
            "WallstopStudios.DxCommandTerminal.Tests.Runtime",
            "WallstopStudios.DxCommandTerminal.Samples.TerminalCommands",
        };

        private static readonly ImmutableArray<DiagnosticAnalyzer> Analyzer = ImmutableArray.Create<DiagnosticAnalyzer>(new EnumSizedTableAnalyzer());

        public static IEnumerable<object[]> StaleCases()
        {
            yield return new object[] { "const sized below the highest member", Fixture(string.Empty, "        private const int SlotCount = (int)StaleRole.Pending + 1;") };
            yield return new object[] { "local const sized below the highest member", Fixture("        const int slots = (int)StaleRole.Pending + 1;", string.Empty) };
            yield return new object[] { "array size below the highest member", Fixture("        int[] counts = new int[(int)StaleRole.Pending + 1];", string.Empty) };
            yield return new object[]
            {
                "stackalloc size below the highest member",
                Fixture("        System.Span<int> counts = stackalloc int[(int)StaleRole.Pending + 1];", string.Empty),
            };
            yield return new object[] { "flags shift below the highest flag", Fixture("        string[] labels = new string[(int)StaleKeyHint.Previous << 1];", string.Empty) };
            yield return new object[]
            {
                "flags shift of a composite member is not a flag",
                Fixture("        string[] labels = new string[(int)CompositeKeyHint.All << 1];", string.Empty),
            };
            yield return new object[] { "second rank specifier size", Fixture("        int[,] table = new int[(int)StaleRole.Pending + 1, 8];", string.Empty) };
            yield return new object[] { "parenthesized array size", Fixture("        int[] counts = new int[((int)StaleRole.Pending + 1)];", string.Empty) };
            yield return new object[]
            {
                "signed high-bit flag outranks the sized one",
                Fixture("        string[] labels = new string[(int)SignedFlagHint.Low << 1];", string.Empty),
            };
            yield return new object[] { "parenthesized cast around the sized read", Fixture("        int[] counts = new int[((int)StaleRole.Pending) + 1];", string.Empty) };
            yield return new object[] { "parenthesized member read inside the cast", Fixture("        int[] counts = new int[(int)(StaleRole.Pending) + 1];", string.Empty) };
            yield return new object[] { "unchecked const wrapper", Fixture(string.Empty, "        private const int SlotCount = unchecked((int)StaleRole.Pending + 1);") };
            yield return new object[] { "checked array size wrapper", Fixture("        int[] counts = new int[checked((int)StaleRole.Pending + 1)];", string.Empty) };
            yield return new object[]
            {
                "unchecked wrapper around the sized read",
                Fixture("        int[] counts = new int[unchecked((int)StaleRole.Pending) + 1];", string.Empty),
            };
        }

        public static IEnumerable<object[]> CompliantCases()
        {
            yield return new object[] { "the four current Runtime sites pass", RuntimeSitesFixture() };
            yield return new object[] { "const sized from the highest member", Fixture(string.Empty, "        private const int SlotCount = (int)Role.Pending + 1;") };
            yield return new object[]
            {
                "unchecked const wrapper from the highest member",
                Fixture(string.Empty, "        private const int SlotCount = unchecked((int)Role.Pending + 1);"),
            };
            yield return new object[] { "array size from the highest member", Fixture("        int[] counts = new int[(int)Role.Pending + 1];", string.Empty) };
            yield return new object[] { "flags shift from the highest flag", Fixture("        string[] labels = new string[(int)KeyHint.Word << 1];", string.Empty) };
            yield return new object[]
            {
                "flags shift stays keyed to the highest flag with a composite above it",
                Fixture("        string[] labels = new string[(int)FullKeyHint.Word << 1];", string.Empty),
            };
            yield return new object[] { "duplicate maxima pass on value equality", Fixture("        int[] counts = new int[(int)DuplicateRole.First + 1];", string.Empty) };
            yield return new object[] { "non-flags shift is not a table shape", Fixture("        string[] labels = new string[(int)Plain.High << 1];", string.Empty) };
            yield return new object[] { "plain arithmetic outside a table is not audited", Fixture("        int slots = (int)StaleRole.Pending + 1;", string.Empty) };
            yield return new object[] { "loop bound is not audited", Fixture("        for (int index = 0; index < (int)StaleRole.Pending + 1; ++index) { }", string.Empty) };
            yield return new object[] { "literal-first order is not the audited shape", Fixture("        int[] counts = new int[1 + (int)StaleRole.Pending];", string.Empty) };
            yield return new object[] { "subtraction is not the audited shape", Fixture("        int[] counts = new int[(int)StaleRole.Pending - 1];", string.Empty) };
            yield return new object[] { "shift by two is not the audited shape", Fixture("        string[] labels = new string[(int)StaleKeyHint.Word << 2];", string.Empty) };
            yield return new object[] { "non-enum operand is not audited", Fixture("        int[] counts = new int[BaseCount + 1];", "        private static int BaseCount = 2;") };
            yield return new object[] { "non-int cast is not audited", Fixture("        long[] wide = new long[(long)StaleRole.Pending + 1];", string.Empty) };
            yield return new object[] { "error-type operand does not fire", Fixture("        int[] counts = new int[(int)Missing.MEMBER + 1];", string.Empty) };
            yield return new object[] { "flags shift from the signed high-bit flag", Fixture("        string[] labels = new string[(int)SignedFlagHint.Top << 1];", string.Empty) };
        }

        private static ImmutableArray<Diagnostic> Analyze(string source)
        {
            return AnalyzeAs(RepoAssemblyName, source);
        }

        private static ImmutableArray<Diagnostic> AnalyzeAs(string assemblyName, string source)
        {
            CSharpCompilation compilation = TestCompilationFactory.CreateCompilation(assemblyName, source);
            CompilationWithAnalyzers analysis = compilation.WithAnalyzers(Analyzer);
            return analysis.GetAllDiagnosticsAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        private static string Fixture(string body, string members)
        {
            return @"
namespace Fixtures
{
    public static class EnumSizedTableCases
    {
        private enum Role
        {
            Unknown = 0,
            Command = 1,
            Pending = 2,
        }

        private enum StaleRole
        {
            Unknown = 0,
            Command = 1,
            Pending = 2,
            Newest = 3,
        }

        private enum DuplicateRole
        {
            First = 1,
            Second = 1,
        }

        private enum Plain
        {
            Low = 1,
            High = 8,
        }

        [System.Flags]
        private enum KeyHint
        {
            None = 0,
            Previous = 1 << 0,
            Word = 1 << 4,
        }

        [System.Flags]
        private enum StaleKeyHint
        {
            None = 0,
            Previous = 1 << 0,
            Word = 1 << 4,
            Extra = 1 << 5,
        }

        [System.Flags]
        private enum CompositeKeyHint
        {
            None = 0,
            Low = 1 << 0,
            High = 1 << 1,
            All = Low | High,
        }

        [System.Flags]
        private enum FullKeyHint
        {
            None = 0,
            Previous = 1 << 0,
            Word = 1 << 4,
            All = Previous | Word,
        }

        [System.Flags]
        private enum SignedFlagHint
        {
            None = 0,
            Low = 1,
            Top = int.MinValue,
        }

"
                + members
                + @"

        public static void Run()
        {
"
                + body
                + @"
        }
    }
}";
        }

        /*
           Verbatim mirrors of the four audited Runtime sites: the syntax
           palette slot constant (CommandSyntaxRoleExtensions.RoleSlotCount),
           the severity counter array (CommandLog._severityCounts), the
           completion footer labels (KeyHints), and the input hint labels
           (InputKeys). Their members stay the highest, so all four must
           never fire.
        */
        private static string RuntimeSitesFixture()
        {
            return @"
namespace Fixtures
{
    public static class RuntimeEnumSizedTableCases
    {
        private enum CommandSyntaxRole
        {
            Unknown = 0,
            Command = 1,
            UnknownCommand = 2,
            Choice = 3,
            Number = 4,
            String = 5,
            Variable = 6,
            Punctuation = 7,
            Invalid = 8,
            PendingCommand = 9,
        }

        private enum TerminalLogType
        {
            Error = 0,
            Assert = 1,
            Warning = 2,
            Message = 3,
            Exception = 4,
            Input = 5,
            ShellMessage = 6,
        }

        [System.Flags]
        private enum KeyHints
        {
            None = 0,
            Previous = 1 << 0,
            Next = 1 << 1,
            Accept = 1 << 2,
            Dismiss = 1 << 3,
            Word = 1 << 4,
        }

        [System.Flags]
        private enum InputKeys
        {
            None = 0,
            Complete = 1 << 0,
            History = 1 << 1,
            Close = 1 << 2,
        }

        private const int RoleSlotCount = (int)CommandSyntaxRole.PendingCommand + 1;

        public static void Run()
        {
            int[] severityCounts = new int[(int)TerminalLogType.ShellMessage + 1];
            string[] footerLabels = new string[(int)KeyHints.Word << 1];
            string[] inputHintLabels = new string[(int)InputKeys.Close << 1];
            _ = RoleSlotCount + severityCounts.Length + footerLabels.Length + inputHintLabels.Length;
        }
    }
}";
        }

        private static string Describe(ImmutableArray<Diagnostic> diagnostics)
        {
            if (diagnostics.IsEmpty)
            {
                return "(none)";
            }

            return string.Join(
                "; ",
                diagnostics.Select(diagnostic =>
                {
                    return diagnostic.ToString();
                })
            );
        }

        [Theory]
        [MemberData(nameof(StaleCases))]
        public void FlagsStaleEnumSizedTables(string caseName, string source)
        {
            ImmutableArray<Diagnostic> diagnostics = Analyze(source);
            int actual = diagnostics.Count(diagnostic =>
            {
                return diagnostic.Id == DiagnosticId;
            });
            int total = diagnostics.Count(diagnostic =>
            {
                return diagnostic.Id.StartsWith(DiagnosticIdPrefix, StringComparison.Ordinal);
            });
            Assert.True(1 == actual && 1 == total, $"{caseName}: expected 1 {DiagnosticId}, found {actual} (all DxCmd: {total}). All: {Describe(diagnostics)}");
        }

        [Theory]
        [MemberData(nameof(CompliantCases))]
        public void AllowsCompliantEnumSizedTables(string caseName, string source)
        {
            ImmutableArray<Diagnostic> diagnostics = Analyze(source);
            List<Diagnostic> stale = diagnostics
                .Where(diagnostic =>
                {
                    return diagnostic.Id.StartsWith(DiagnosticIdPrefix, StringComparison.Ordinal);
                })
                .ToList();
            Assert.True(0 == stale.Count, $"{caseName}: expected no diagnostics, found: {Describe(stale.ToImmutableArray())}");
        }

        /*
           Internal-only contract: outside the repository's own assembly names
           the analyzer is inert, so a consumer assembly never sees these
           diagnostics even if some distribution path ever carries the binary.
        */
        [Fact]
        public void ConsumerAssembliesAreNotAnalyzed()
        {
            ImmutableArray<Diagnostic> diagnostics = AnalyzeAs("Consumer.Game.Code", Fixture("        int[] counts = new int[(int)StaleRole.Pending + 1];", string.Empty));
            List<Diagnostic> stale = diagnostics
                .Where(diagnostic =>
                {
                    return diagnostic.Id.StartsWith(DiagnosticIdPrefix, StringComparison.Ordinal);
                })
                .ToList();
            Assert.True(0 == stale.Count, $"consumer assembly must not be analyzed, found: {Describe(stale.ToImmutableArray())}");
        }

        /*
           A consumer name that shares the repository prefix without the dot
           separator is not one of this repository's assemblies, so the gate
           stays closed for it too.
        */
        [Fact]
        public void PrefixSharingAssembliesAreNotAnalyzed()
        {
            ImmutableArray<Diagnostic> diagnostics = AnalyzeAs(
                "WallstopStudios.DxCommandTerminalPlugin",
                Fixture("        int[] counts = new int[(int)StaleRole.Pending + 1];", string.Empty)
            );
            List<Diagnostic> stale = diagnostics
                .Where(diagnostic =>
                {
                    return diagnostic.Id.StartsWith(DiagnosticIdPrefix, StringComparison.Ordinal);
                })
                .ToList();
            Assert.True(0 == stale.Count, $"prefix-sharing consumer assembly must not be analyzed, found: {Describe(stale.ToImmutableArray())}");
        }

        [Fact]
        public void RepoAssembliesAreAnalyzed()
        {
            foreach (string name in RepoAssemblyNames)
            {
                ImmutableArray<Diagnostic> diagnostics = AnalyzeAs(name, Fixture("        int[] counts = new int[(int)StaleRole.Pending + 1];", string.Empty));
                int actual = diagnostics.Count(diagnostic =>
                {
                    return diagnostic.Id == DiagnosticId;
                });
                Assert.True(1 == actual, $"{name}: expected 1 {DiagnosticId}, found {actual}. All: {Describe(diagnostics)}");
            }
        }
    }
}
