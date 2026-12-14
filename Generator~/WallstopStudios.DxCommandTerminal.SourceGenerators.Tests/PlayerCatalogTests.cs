namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Xunit;

    public sealed class PlayerCatalogTests
    {
        private const string Fixture =
            @"
namespace Fixtures
{
    using WallstopStudios.DxCommandTerminal.Attributes;
    using WallstopStudios.DxCommandTerminal.Backend;

    public static partial class Commands
    {
        [RegisterCommand(""play"", Tier = CommandTier.Player)]
        public static void Play(CommandArg[] args) { }

        [RegisterCommand(""test"", Tier = CommandTier.Tester)]
        private static void Test(int value) { }

        [RegisterCommand(""dev"")]
        private static void Developer(CommandArg[] args) { }

        [RegisterCommand(""edit"", Contexts = CommandExecutionContexts.EditorPlayMode, Tier = CommandTier.Player)]
        public static void Edit(CommandArg[] args) { }

        [RegisterCommand(""legacy-edit"", EditorOnly = true, Tier = CommandTier.Player)]
        public static void LegacyEdit(CommandArg[] args) { }

        [RegisterCommand(""legacy-dev"", Tier = CommandTier.Player, DevelopmentOnly = true)]
        private static void LegacyDev(CommandArg[] args) { }
    }

    public static class Reflected
    {
        [RegisterCommand(""private"", Tier = CommandTier.Tester)]
        private static void Private(CommandArg[] args) { }
    }
}";

        [Theory]
        [InlineData("UNITY_EDITOR DXTERMINAL_STRIP_DEVELOPER", "dev edit legacy-dev legacy-edit play private test")]
        [InlineData("", "dev legacy-dev play private test")]
        [InlineData("DEVELOPMENT_BUILD", "dev legacy-dev play private test")]
        [InlineData("DXTERMINAL_DISABLE_TESTER DXTERMINAL_DISABLE_DEVELOPER", "dev legacy-dev play private test")]
        [InlineData("DXTERMINAL_STRIP_TESTER", "dev legacy-dev play")]
        [InlineData("DXTERMINAL_STRIP_PLAYER", "dev legacy-dev private test")]
        [InlineData("DXTERMINAL_STRIP_TESTER DXTERMINAL_STRIP_DEVELOPER", "play")]
        public void PlayerCatalogOmitsStrippedBinders(string options, string expected)
        {
            ArgumentNullException.ThrowIfNull(expected);
            string[] defines = ("UNITY_5_3_OR_NEWER " + options).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            CSharpCompilation compilation = TestCompilationFactory.CreateCompilation("BuildKind", Fixture, defines);
            (SyntaxTree generated, CSharpCompilation output) = TestCompilationFactory.RunGenerator(compilation);
            CatalogView view = CatalogView.Load(TestCompilationFactory.CompileAndLoad(output));
            List<string> names = new List<string>();
            foreach (object entry in view.Entries)
            {
                names.Add(view.NameOf(entry));
            }

            Assert.Equal(
                expected.Split(' '),
                names
                    .OrderBy(
                        name =>
                        {
                            return name;
                        },
                        StringComparer.Ordinal
                    )
                    .ToArray()
            );
            if (string.Equals(expected, "play", StringComparison.Ordinal))
            {
                string text = generated.ToString();
                Assert.DoesNotContain(".Developer", text, StringComparison.Ordinal);
                Assert.DoesNotContain(".LegacyDev", text, StringComparison.Ordinal);
                Assert.DoesNotContain(".Test(", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Private", text, StringComparison.Ordinal);
                Assert.DoesNotContain(".Edit", text, StringComparison.Ordinal);
                Assert.DoesNotContain(".LegacyEdit", text, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void StrippedPrivateContainerCannotForceKeptCommandsToReflection()
        {
            const string hidden =
                @"
public class Host
{
    private class Hidden
    {
        [WallstopStudios.DxCommandTerminal.Attributes.RegisterCommand(""skip"")]
        public static void Skip(WallstopStudios.DxCommandTerminal.Backend.CommandArg[] args) { }
    }
}";
            string[] symbols = { "UNITY_5_3_OR_NEWER", "DXTERMINAL_STRIP_DEVELOPER", "DXTERMINAL_STRIP_TESTER" };
            (SyntaxTree generated, CSharpCompilation output) = TestCompilationFactory.RunGenerator(
                TestCompilationFactory.CreateCompilation("ExcludedPrivate", Fixture + hidden, symbols)
            );
            Assert.NotNull(generated);
            CatalogView view = CatalogView.Load(TestCompilationFactory.CompileAndLoad(output));
            Assert.Equal("play", view.NameOf(Assert.Single(view.Entries)));
        }
    }
}
