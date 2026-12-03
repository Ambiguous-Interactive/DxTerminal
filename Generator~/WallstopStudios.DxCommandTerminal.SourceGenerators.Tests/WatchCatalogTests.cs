namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Globalization;
    using System.Net;
    using System.Numerics;
    using System.Reflection;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Xunit;

    public sealed class WatchCatalogTests
    {
        private static void AssertGetter(object entry, string name, string member, object value, string format, int tier)
        {
            Assert.Equal(name, Read(entry, "Name"));
            Assert.Equal(member, Read(entry, "MemberName"));
            Assert.Equal(format, Read(entry, "Format"));
            Assert.Equal(tier, Convert.ToInt32(Read(entry, "Tier"), CultureInfo.InvariantCulture));
            Assert.Equal(value, Assert.IsType<Func<object>>(Read(entry, "Getter"))());
        }

        private static object Read(object entry, string field)
        {
            return entry.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(entry);
        }

        [Fact]
        public void CatalogRootsAccessibleGettersAndKeepsPrivateHolders()
        {
            const string fixture = """
                using WallstopStudios.DxCommandTerminal.Attributes;
                using WallstopStudios.DxCommandTerminal.Backend;
                using Observe = WallstopStudios.DxCommandTerminal.Attributes.WatchAttribute;

                internal static class Stats
                {
                    [Watch] internal static string Status { get { return "ready"; } }

                    [Observe("round time", Format = "F1", Tier = CommandTier.Tester)]
                    internal static float Time = 2.5f;
                    [Watch("players")] internal static int @checked() { return 4; }
                }

                internal static class OtherStats
                {
                    private static class Hidden
                    {
                        [Watch("secret")] private static int Score() { return 5; }
                    }
                }
                """;
            CSharpCompilation input = TestCompilationFactory.CreateCompilation("WatchFixture", fixture, includeWatchContract: true);
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(input);
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            Type catalog = assembly.GetType("WallstopStudios.DxCommandTerminal.Generated.WatchCatalog");
            Assert.NotNull(catalog);
            Assert.Contains(assembly.CustomAttributes, attribute =>
            {
                return attribute.AttributeType.Name == "AlwaysLinkAssemblyAttribute";
            });
            MethodInfo collect = catalog.GetMethod("Collect");
            Assert.Contains(catalog.CustomAttributes, attribute =>
            {
                return attribute.AttributeType.Name == "PreserveAttribute";
            });
            Assert.Contains(collect.CustomAttributes, attribute =>
            {
                return attribute.AttributeType.Name == "PreserveAttribute";
            });
            Array entries = Assert.IsAssignableFrom<Array>(collect.Invoke(null, null));
            Assert.Equal(4, entries.Length);
            AssertGetter(entries.GetValue(0), null, "Status", "ready", null, 3);
            AssertGetter(entries.GetValue(1), "round time", "Time", 2.5f, "F1", 2);
            AssertGetter(entries.GetValue(2), "players", "checked", 4, null, 3);
            string holder = Assert.IsType<string>(Read(entries.GetValue(3), "ReflectionTypeName"));
            MethodInfo privateGetter = assembly.GetType(holder).GetMethod("Score", BindingFlags.Static | BindingFlags.NonPublic);
            CustomAttributeData watch = Assert.Single(privateGetter.CustomAttributes);
            Assert.Equal("PreserveAttribute", watch.AttributeType.BaseType.Name);
            Assert.Contains(watch.AttributeType.CustomAttributes, attribute =>
            {
                return attribute.AttributeType.Name == "RequireAttributeUsagesAttribute";
            });
        }

        [Fact]
        public void CatalogUsesReflectionForATypeWithAnInaccessibleGetter()
        {
            const string fixture = """
                using WallstopStudios.DxCommandTerminal.Attributes;

                internal static class Stats
                {
                    [Watch] internal static readonly int Score = 12;
                }

                namespace @class
                {
                    internal static class Stats
                    {
                        [Watch] internal static int Score { private get { return 9; } set { } }
                        [field: Watch] internal static int Total { get; set; }
                    }
                }
                """;
            CSharpCompilation input = TestCompilationFactory.CreateCompilation("WatchFixture", fixture, includeWatchContract: true);
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(input);
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            Type catalog = assembly.GetType("WallstopStudios.DxCommandTerminal.Generated.WatchCatalog");
            Assert.NotNull(catalog);
            Array entries = Assert.IsAssignableFrom<Array>(catalog.GetMethod("Collect").Invoke(null, null));
            Assert.Equal(2, entries.Length);
            AssertGetter(entries.GetValue(0), null, "Score", 12, null, 3);
            string fallbackType = Assert.IsType<string>(Read(entries.GetValue(1), "ReflectionTypeName"));
            Assert.Equal("class.Stats", fallbackType);
            Assert.NotNull(assembly.GetType(fallbackType));
        }

        [Fact]
        public void FileLocalWatchKeepsTheCatalogAndResolvesTheReflectedType()
        {
            const string fixture = """
                using WallstopStudios.DxCommandTerminal.Attributes;

                file static class Hidden
                {
                    [Watch] private static int Read() { return 8; }
                }

                internal static class Visible
                {
                    [Watch] internal static int Read() { return 9; }
                }
                """;
            CSharpCompilation input = TestCompilationFactory.CreateCompilation("FileLocalWatch", fixture, includeWatchContract: true);
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(input);
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            Type catalog = assembly.GetType("WallstopStudios.DxCommandTerminal.Generated.WatchCatalog");
            Assert.NotNull(catalog);
            Array entries = Assert.IsAssignableFrom<Array>(catalog.GetMethod("Collect").Invoke(null, null));
            Assert.Equal(2, entries.Length);
            string typeName = Assert.IsType<string>(Read(entries.GetValue(0), "ReflectionTypeName"));
            Assert.NotNull(assembly.GetType(typeName));
            AssertGetter(entries.GetValue(1), null, "Read", 9, null, 3);
        }

        [Fact]
        public void StaticInterfaceWatchUsesReflection()
        {
            const string fixture = """
                using WallstopStudios.DxCommandTerminal.Attributes;

                public interface IStats
                {
                    [Watch] static virtual int Count { get { return 1; } }

                    [Watch] static abstract int Read();
                }
                """;
            CSharpCompilation input = TestCompilationFactory
                .CreateCompilation("StaticInterfaceWatch", fixture, includeWatchContract: true)
                .WithReferences(
                    MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                    MetadataReference.CreateFromFile(typeof(BigInteger).Assembly.Location),
                    MetadataReference.CreateFromFile(typeof(IPAddress).Assembly.Location),
                    MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location)
                );
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(input);
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            Type catalog = assembly.GetType("WallstopStudios.DxCommandTerminal.Generated.WatchCatalog");
            Assert.NotNull(catalog);
            Array entries = Assert.IsAssignableFrom<Array>(catalog.GetMethod("Collect").Invoke(null, null));
            Assert.Equal("IStats", Read(Assert.Single(entries), "ReflectionTypeName"));
        }

        [Fact]
        public void PrivateWatchesInAPartialHolderHaveDirectGetters()
        {
            const string fixture = """
                using WallstopStudios.DxCommandTerminal.Attributes;

                namespace @class
                {
                    internal partial class Outer
                    {
                        internal static partial class Stats
                        {
                            [Watch] private static string State { get { return "ready"; } }

                            [Watch] private static int count = 3;

                            [Watch] private static int Read() { return count + 1; }
                        }
                    }
                }
                """;
            CSharpCompilation input = TestCompilationFactory.CreateCompilation("PartialWatch", fixture, includeWatchContract: true);
            (_, CSharpCompilation output) = TestCompilationFactory.RunGenerator(input);
            Assembly assembly = TestCompilationFactory.CompileAndLoad(output);
            Type catalog = assembly.GetType("WallstopStudios.DxCommandTerminal.Generated.WatchCatalog");
            Assert.NotNull(catalog);
            Array entries = Assert.IsAssignableFrom<Array>(catalog.GetMethod("Collect").Invoke(null, null));
            Assert.Equal(3, entries.Length);
            AssertGetter(entries.GetValue(0), null, "State", "ready", null, 3);
            AssertGetter(entries.GetValue(1), null, "count", 3, null, 3);
            AssertGetter(entries.GetValue(2), null, "Read", 4, null, 3);
        }
    }
}
