namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Runtime.Loader;
    using System.Text;
    using Basic.Reference.Assemblies;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Emit;
    using Xunit;

    internal static class TestCompilationFactory
    {
        public const string CatalogTypeName = "WallstopStudios.DxCommandTerminal.Generated.CommandCatalog";

        public const string EntryTypeName = "WallstopStudios.DxCommandTerminal.Backend.CommandCatalogEntry";

        public const string GeneratedHintName = "DxCommandTerminalCommandCatalog.g.cs";

        private static readonly IReadOnlyList<MetadataReference> References = NetStandard21.References.All;

        private static readonly List<SyntaxTree> CoreRuntimeSources = LoadRuntimeSources(
            new[]
            {
                "Runtime/Attributes/RegisterCommandAttribute.cs",
                "Runtime/Attributes/ArgAttribute.cs",
                "Runtime/Attributes/EnumHelpersAttribute.cs",
                "Runtime/CommandTerminal/Backend/CommandArg.cs",
                "Runtime/CommandTerminal/Backend/EnumCache.cs",
                "Runtime/CommandTerminal/Backend/CommandConfigurationException.cs",
                "Runtime/CommandTerminal/Backend/CommandConfigurationFailure.cs",
                "Runtime/CommandTerminal/Backend/CommandArgParsers.cs",
                "Runtime/CommandTerminal/Backend/CommandExecutionContexts.cs",
                "Runtime/CommandTerminal/Backend/CommandExecutionContextsExtensions.cs",
                "Runtime/CommandTerminal/Backend/CommandExecutionContextSets.cs",
                "Runtime/CommandTerminal/Backend/CommandExecutionContext.cs",
                "Runtime/CommandTerminal/Backend/CommandTier.cs",
                "Runtime/CommandTerminal/Backend/CommandArgParser.cs",
            }
        );

        private static readonly List<SyntaxTree> WatchSources = LoadRuntimeSources(
            new[] { "Runtime/Attributes/PreserveAttribute.cs", "Runtime/Attributes/WatchAttribute.cs", "Runtime/CommandTerminal/Backend/WatchCatalogEntry.cs" }
        );

        private static readonly List<SyntaxTree> ContractSources = LoadRuntimeSources(new[] { "Runtime/CommandTerminal/Backend/CommandCatalogEntry.cs" });

        private static readonly List<SyntaxTree> UnityShimSources = LoadRuntimeSources(
            new[] { "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests/UnityScriptingShim.cs" }
        );

        private static readonly List<SyntaxTree> BuilderShimSources = LoadRuntimeSources(
            new[] { "Generator~/WallstopStudios.DxCommandTerminal.SourceGenerators.Tests/CommandBuilderShim.cs" }
        );

        public static (SyntaxTree generated, CSharpCompilation output) RunGenerator(CSharpCompilation compilation)
        {
            /*
                Real Unity compilations run every generator the package ships
                together, and CommandExecutionContext.cs binds the enum helper the
                EnumHelpers generator emits, so the catalog fixtures drive both.
            */
            CommandCatalogGenerator catalogGenerator = new CommandCatalogGenerator();
            EnumHelpersGenerator enumGenerator = new EnumHelpersGenerator();
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                new ISourceGenerator[] { catalogGenerator, enumGenerator },
                parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.Last().Options
            );
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation outputCompilation, out ImmutableArray<Diagnostic> generatorDiagnostics);

            List<Diagnostic> errors = generatorDiagnostics
                .Where(diagnostic =>
                {
                    return diagnostic.Severity == DiagnosticSeverity.Error;
                })
                .ToList();
            if (0 < errors.Count)
            {
                throw new InvalidOperationException(
                    "The generator produced error diagnostics: "
                        + string.Join(
                            Environment.NewLine,
                            errors.Select(diagnostic =>
                            {
                                return diagnostic.ToString();
                            })
                        )
                );
            }

            foreach (GeneratorRunResult result in driver.GetRunResult().Results)
            {
                foreach (GeneratedSourceResult source in result.GeneratedSources)
                {
                    Assert.DoesNotContain(source.SyntaxTree.GetRoot().DescendantNodes(), node =>
                    {
                        return node is ArrowExpressionClauseSyntax or LambdaExpressionSyntax { Body: ExpressionSyntax };
                    });
                }
            }

            CSharpCompilation output = (CSharpCompilation)outputCompilation;
            SyntaxTree generated = output.SyntaxTrees.FirstOrDefault(tree =>
            {
                return tree.FilePath == GeneratedHintName || tree.FilePath.EndsWith(GeneratedHintName, StringComparison.Ordinal);
            });
            return (generated, output);
        }

        public static ImmutableArray<Diagnostic> RunGeneratorWithDiagnostics(CSharpCompilation compilation)
        {
            CommandCatalogGenerator generator = new CommandCatalogGenerator();
            CSharpGeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> generatorDiagnostics);
            return generatorDiagnostics;
        }

        public static string GeneratedSource(Compilation output)
        {
            SyntaxTree generated = output.SyntaxTrees.FirstOrDefault(tree =>
            {
                return tree.FilePath == GeneratedHintName || tree.FilePath.EndsWith(GeneratedHintName, StringComparison.Ordinal);
            });
            return generated == null ? string.Empty : generated.ToString();
        }

        public static CSharpCompilation CreateCompilation(
            string assemblyName,
            string fixtureSource,
            string[] defines = null,
            bool includeCommandCatalogEntry = true,
            bool includeUnityShim = true,
            bool includeWatchContract = false
        )
        {
            List<SyntaxTree> syntaxTrees = new List<SyntaxTree>();
            if (includeUnityShim)
            {
                syntaxTrees.AddRange(UnityShimSources);
            }

            syntaxTrees.AddRange(BuilderShimSources);
            syntaxTrees.AddRange(CoreRuntimeSources);
            if (includeWatchContract)
            {
                syntaxTrees.AddRange(WatchSources);
            }
            if (includeCommandCatalogEntry)
            {
                syntaxTrees.AddRange(ContractSources);
            }

            /*
               The fixture is parsed with the caller's preprocessor symbols so
               conditional compilation is exercised at parse time, exactly as
               it is in real compilations.
            */
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(fixtureSource, new CSharpParseOptions(preprocessorSymbols: defines ?? Array.Empty<string>())));

            return CSharpCompilation.Create(assemblyName, syntaxTrees, References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        }

        public static Assembly CompileAndLoad(CSharpCompilation compilation, params byte[][] dependencyImages)
        {
            List<Diagnostic> errors = compilation
                .GetDiagnostics()
                .Where(diagnostic =>
                {
                    return diagnostic.Severity == DiagnosticSeverity.Error;
                })
                .ToList();
            if (0 < errors.Count)
            {
                StringBuilder message = new StringBuilder("Fixture compilation has errors:");
                foreach (Diagnostic error in errors)
                {
                    message.AppendLine().Append(error.ToString());
                }

                SyntaxTree generatedTree = compilation.SyntaxTrees.FirstOrDefault(tree =>
                {
                    return tree.FilePath == GeneratedHintName || tree.ToString().Contains("auto-generated", StringComparison.Ordinal);
                });
                if (generatedTree != null)
                {
                    message.AppendLine().AppendLine("Generated source was:").Append(generatedTree.ToString());
                }

                throw new InvalidOperationException(message.ToString());
            }

            using MemoryStream peStream = new MemoryStream();
            EmitResult emitResult = compilation.Emit(peStream);
            if (!emitResult.Success)
            {
                List<Diagnostic> emitErrors = emitResult
                    .Diagnostics.Where(diagnostic =>
                    {
                        return diagnostic.Severity == DiagnosticSeverity.Error;
                    })
                    .ToList();
                throw new InvalidOperationException(
                    "Fixture compilation could not be emitted to an assembly:"
                        + Environment.NewLine
                        + string.Join(
                            Environment.NewLine,
                            emitErrors.Select(diagnostic =>
                            {
                                return diagnostic.ToString();
                            })
                        )
                );
            }

            peStream.Position = 0;
            TestAssemblyLoadContext loadContext = new TestAssemblyLoadContext();
            foreach (byte[] dependencyImage in dependencyImages)
            {
                using MemoryStream dependencyStream = new MemoryStream(dependencyImage);
                loadContext.LoadFromStream(dependencyStream);
            }
            return loadContext.LoadFromStream(peStream);
        }

        internal static List<SyntaxTree> LoadRuntimeSources(string[] relativePaths)
        {
            string repoRoot = FindRepoRoot();
            List<SyntaxTree> syntaxTrees = new List<SyntaxTree>();
            foreach (string relativePath in relativePaths)
            {
                string path = Path.Combine(repoRoot, relativePath);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException($"Runtime source for the test harness was not found: {path}");
                }

                syntaxTrees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: relativePath));
            }

            return syntaxTrees;
        }

        private static string FindRepoRoot()
        {
            string current = AppContext.BaseDirectory;
            while (current != null)
            {
                string generatorDirectory = Path.Combine(current, "Generator~");
                if (Directory.Exists(generatorDirectory) && File.Exists(Path.Combine(current, "Runtime/Attributes/RegisterCommandAttribute.cs")))
                {
                    return current;
                }

                current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar));
            }

            throw new InvalidOperationException(
                "Could not locate the repository root from " + AppContext.BaseDirectory + "; expected an ancestor directory containing Generator~ and the Runtime sources."
            );
        }

        private sealed class TestAssemblyLoadContext : AssemblyLoadContext
        {
            /*
                A collectible context unloads as soon as GC sees no references,
                and that unload raced facade resolution mid-load once (#518,
                "AssemblyLoadContext is unloading"). No test exercises
                unloading, so the context is non-collectible: it never
                unloads, and no load or resolution can race an unload.
            */
            public TestAssemblyLoadContext()
                : base(name: "DxCommandTerminalGeneratorTests", isCollectible: false) { }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                /*
                   netstandard and the System.* facades forward to the shared
                   framework; anything else is a genuine harness failure. The
                   ALC requires the resolved simple name to match, so the
                   netstandard facade is loaded from the runtime directory.
                */
                if (assemblyName.Name == "netstandard")
                {
                    string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
                    string facadePath = Path.Combine(runtimeDirectory, "netstandard.dll");
                    return File.Exists(facadePath) ? LoadFromAssemblyPath(facadePath) : null;
                }

                return null;
            }
        }
    }

    /*
        Reflection-typed view over the generated catalog of a loaded
        synthetic assembly. The catalog and contract types belong to that
        assembly, so everything is accessed through reflection.
     */
    internal sealed class CatalogView
    {
        public Assembly Assembly { get; }
        public IReadOnlyList<object> Entries { get; }

        public Type EntryType { get; }

        private CatalogView(Assembly assembly, IReadOnlyList<object> entries, Type entryType)
        {
            Assembly = assembly;
            Entries = entries;
            EntryType = entryType;
        }

        public static CatalogView Load(Assembly assembly)
        {
            Type catalogType = assembly.GetType(TestCompilationFactory.CatalogTypeName);
            if (catalogType == null)
            {
                throw new InvalidOperationException($"Assembly {assembly.GetName().Name} has no generated command catalog.");
            }

            Type entryType = assembly.GetType(TestCompilationFactory.EntryTypeName);
            MethodInfo collect = catalogType.GetMethod("Collect", BindingFlags.Public | BindingFlags.Static);
            if (collect == null)
            {
                throw new InvalidOperationException("The generated catalog does not expose a public static Collect method.");
            }

            IList entries = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType));
            collect.Invoke(null, new object[] { entries });
            List<object> snapshot = new List<object>();
            foreach (object entry in entries)
            {
                snapshot.Add(entry);
            }

            return new CatalogView(assembly, snapshot, entryType);
        }

        public string NameOf(object entry)
        {
            return (string)GetValue(entry, "Name");
        }

        public string MethodNameOf(object entry)
        {
            return (string)GetValue(entry, "MethodName");
        }

        public int MinArgCountOf(object entry)
        {
            return (int)GetValue(entry, "MinArgCount");
        }

        public int MaxArgCountOf(object entry)
        {
            return (int)GetValue(entry, "MaxArgCount");
        }

        public string HelpOf(object entry)
        {
            return (string)GetValue(entry, "Help");
        }

        public string HintOf(object entry)
        {
            return (string)GetValue(entry, "Hint");
        }

        public bool AddToHistoryOf(object entry)
        {
            return (bool)GetValue(entry, "AddToHistory");
        }

        public bool EditorOnlyOf(object entry)
        {
            return (bool)GetValue(entry, "EditorOnly");
        }

        public bool DevelopmentOnlyOf(object entry)
        {
            return (bool)GetValue(entry, "DevelopmentOnly");
        }

        public bool IsDefaultOf(object entry)
        {
            return (bool)GetValue(entry, "IsDefault");
        }

        public int ContextsOf(object entry)
        {
            return (int)GetValue(entry, "Contexts");
        }

        public Func<object[], object> BinderOf(object entry)
        {
            /*
               Binder is Func<Action<CommandArg[]>> against the loaded
               assembly's own CommandArg type; both legs go through
               DynamicInvoke so no compile-time reference is needed.
            */
            Delegate binderFactory = (Delegate)GetValue(entry, "Binder");
            if (binderFactory == null)
            {
                return null;
            }

            Delegate handler = (Delegate)binderFactory.DynamicInvoke();
            return arguments =>
            {
                return handler.DynamicInvoke(arguments);
            };
        }

        public MethodInfo MethodAccessorOf(object entry)
        {
            Delegate accessorFactory = (Delegate)GetValue(entry, "MethodAccessor");
            if (accessorFactory == null)
            {
                return null;
            }

            return (MethodInfo)accessorFactory.DynamicInvoke();
        }

        public Delegate BuilderFactoryOf(object entry)
        {
            Delegate factory = (Delegate)GetValue(entry, "BuilderFactory");
            if (factory == null)
            {
                return null;
            }

            return factory;
        }

        public string DeclaringTypeNameOf(object entry)
        {
            return (string)GetValue(entry, "DeclaringTypeName");
        }

        /*
            Invokes the entry's memoized bind (GetHandler) twice and returns
            both products: the first call binds, the second must answer the
            same delegate instance.
        */
        public (object first, object second) GetHandlerPairOf(object entry)
        {
            MethodInfo getHandler = EntryType.GetMethod("GetHandler", BindingFlags.Public | BindingFlags.Instance);
            if (getHandler == null)
            {
                throw new InvalidOperationException("The entry type does not expose a public GetHandler bind.");
            }

            return (getHandler.Invoke(entry, null), getHandler.Invoke(entry, null));
        }

        public bool HasValidSignature(object entry)
        {
            return (bool)GetValue(entry, "IsValid");
        }

        private object GetValue(object entry, string propertyName)
        {
            return EntryType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance).GetValue(entry);
        }
    }
}
