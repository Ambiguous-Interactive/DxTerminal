namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.Globalization;
    using System.Threading;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    [Generator]
    public sealed class CommandCatalogGenerator : ISourceGenerator
    {
        internal const string ArgumentMetadataName = "WallstopStudios.DxCommandTerminal.Backend.CommandArg";

        /*
            Matches RegisterCommandAttribute's Contexts default so attributed
            commands that omit Contexts keep gameplay eligibility (Editor
            Play Mode and players; Edit Mode stays opt-in).
        */
        internal const int GameplayExecutionContexts = 6;

        internal const int DefaultCommandTier = 3;

        internal const string PreserveAttributeMetadataName = "UnityEngine.Scripting.PreserveAttribute";

        private const string AttributeMetadataName = "WallstopStudios.DxCommandTerminal.Attributes.RegisterCommandAttribute";

        private const string EntryMetadataName = "WallstopStudios.DxCommandTerminal.Backend.CommandCatalogEntry";

        private const string CommandBuilderMetadataName = "WallstopStudios.DxCommandTerminal.Backend.CommandBuilder";

        /*
            The runtime contract member typed emission requires. When the
            consumer compilation carries a runtime older than the factory
            contract, typed methods keep today's invalid-signature path
            (registration-time diagnostics) instead of emitting code the
            older runtime could not compile.
        */
        private const string EntryBuilderFactoryMemberName = "BuilderFactory";

        private const string ContextsMetadataName = "WallstopStudios.DxCommandTerminal.Backend.CommandExecutionContexts";

        private const string TierMetadataName = "WallstopStudios.DxCommandTerminal.Backend.CommandTier";

        private const string GeneratedHintName = "DxCommandTerminalCommandCatalog.g.cs";

        /*
            Read the same symbols as #if before building the catalog. An
            emitted branch around Add alone would leave typed factories,
            partial companions and indexed binders rooting excluded handlers.
         */
        private static bool IncludeInPlayer(CommandAttributeData attribute, HashSet<string> symbols)
        {
            const int playerContext = 4;
            if (attribute.EditorOnly || (attribute.Contexts & playerContext) == 0)
            {
                return false;
            }

            int tier = attribute.DevelopmentOnly ? DefaultCommandTier : attribute.Tier;
            string symbol = tier switch
            {
                1 => "DXTERMINAL_STRIP_PLAYER",
                2 => "DXTERMINAL_STRIP_TESTER",
                _ => "DXTERMINAL_STRIP_DEVELOPER",
            };
            return !symbols.Contains(symbol);
        }

        private static bool IsRegisterCommand(INamedTypeSymbol attributeClass)
        {
            if (attributeClass == null)
            {
                return false;
            }

            /*
                Cheap name check first: candidate methods carry several
                unrelated attributes ([Test], [DllImport], ...), and the
                display string that resolves the namespace qualification is
                only built when the simple name already matches.
             */
            if (!string.Equals(attributeClass.Name, "RegisterCommandAttribute", StringComparison.Ordinal))
            {
                return false;
            }

            return string.Equals(attributeClass.ToDisplayString(), AttributeMetadataName, StringComparison.Ordinal);
        }

        private static bool HasPublicMember(ITypeSymbol type, string memberName)
        {
            foreach (ISymbol member in type.GetMembers(memberName))
            {
                if (member is IPropertySymbol)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseAttribute(IMethodSymbol method, out CommandAttributeData attribute)
        {
            foreach (AttributeData attributeData in method.GetAttributes())
            {
                if (!IsRegisterCommand(attributeData.AttributeClass))
                {
                    continue;
                }

                /*
                    AllowMultiple defaults to false on the attribute, so a
                    method carries at most one match and the first is the only
                    one. Named arguments always win over constructor arguments,
                    matching C# application order.
                 */
                attribute = new CommandAttributeData();
                INamedTypeSymbol attributeClass = attributeData.AttributeClass;
                IMethodSymbol attributeConstructor = attributeData.AttributeConstructor;
                ImmutableArray<IParameterSymbol> constructorParameters = attributeConstructor.Parameters;
                ImmutableArray<TypedConstant> constructorArguments = attributeData.ConstructorArguments;
                for (int i = 0; i < constructorArguments.Length; i++)
                {
                    /*
                       Resolve constructor arguments by parameter name instead
                       of type, so overload or order changes in the attribute
                       cannot silently bind to the wrong field.
                    */
                    ApplyArgument(attribute, constructorParameters[i].Name, constructorArguments[i]);
                }

                foreach (KeyValuePair<string, TypedConstant> namedArgument in attributeData.NamedArguments)
                {
                    ApplyArgument(attribute, namedArgument.Key, namedArgument.Value);
                }

                return true;
            }

            attribute = null;
            return false;
        }

        private static void ApplyArgument(CommandAttributeData attribute, string argumentName, TypedConstant argument)
        {
            switch (argumentName)
            {
                case "commandName":
                case "Name":
                    attribute.ExplicitName = argument.Value as string;
                    break;
                case "isDefault":
                case "Default":
                    attribute.IsDefault = argument.Value is bool isDefault && isDefault;
                    break;
                case "MinArgCount":
                    attribute.MinArgCount = argument.Value is int minArgCount ? minArgCount : 0;
                    attribute.HasExplicitMinArgCount = true;
                    break;
                case "MaxArgCount":
                    attribute.MaxArgCount = argument.Value is int maxArgCount ? maxArgCount : -1;
                    attribute.HasExplicitMaxArgCount = true;
                    break;
                case "Help":
                    attribute.Help = argument.Value as string;
                    break;
                case "Hint":
                    attribute.Hint = argument.Value as string;
                    break;
                case "AddToHistory":
                    attribute.AddToHistory = argument.Value is bool addToHistory && addToHistory;
                    break;
                case "EditorOnly":
                    attribute.EditorOnly = argument.Value is bool editorOnly && editorOnly;
                    break;
                case "DevelopmentOnly":
                    attribute.DevelopmentOnly = argument.Value is bool developmentOnly && developmentOnly;
                    break;
                case "Contexts":
                    attribute.Contexts = argument.Value is int contexts ? contexts : GameplayExecutionContexts;
                    break;
                case "Tier":
                    attribute.Tier = argument.Value is int tier ? tier : DefaultCommandTier;
                    break;
                case "Group":
                    attribute.Group = argument.Value as string;
                    break;
                case "HideFromActions":
                    attribute.HideFromActions = argument.Value is bool hideFromActions && hideFromActions;
                    break;
            }
        }

        // Unity 2021.3 runs only ISourceGenerator (Roslyn 3.8); RS1035 bans its context types, so each use suppresses it.
        public void Initialize(GeneratorInitializationContext context)
        {
#pragma warning disable RS1035
            context.RegisterForSyntaxNotifications(() =>
#pragma warning restore RS1035
            {
                return new CommandSyntaxReceiver();
            });
        }

        public void Execute(GeneratorExecutionContext context)
        {
#pragma warning disable RS1035
            if (context.SyntaxReceiver is not CommandSyntaxReceiver receiver)
#pragma warning restore RS1035
            {
                return;
            }

            WatchCatalogEmitter.Emit(context, receiver.WatchCandidates);
#pragma warning disable RS1035
            Compilation compilation = context.Compilation;
            HashSet<string> symbols = new HashSet<string>(context.ParseOptions.PreprocessorSymbolNames, StringComparer.Ordinal);
            bool player = symbols.Contains("UNITY_5_3_OR_NEWER") && !symbols.Contains("UNITY_EDITOR");
#pragma warning restore RS1035

            /*
                Version-skew guard: the generated code compiles against the
                runtime contract types. When the consuming compilation carries
                an older runtime assembly that predates the catalog contract,
                emit nothing so discovery falls back to reflection instead of
                breaking the consumer build.
             */
            ITypeSymbol entryType = compilation.GetTypeByMetadataName(EntryMetadataName);
            ITypeSymbol commandArgumentType = compilation.GetTypeByMetadataName(ArgumentMetadataName);
            ITypeSymbol contextsType = compilation.GetTypeByMetadataName(ContextsMetadataName);
            ITypeSymbol tierType = compilation.GetTypeByMetadataName(TierMetadataName);
            if (entryType == null || commandArgumentType == null || contextsType == null || tierType == null)
            {
                return;
            }

            bool supportTypedCommands = compilation.GetTypeByMetadataName(CommandBuilderMetadataName) != null && HasPublicMember(entryType, EntryBuilderFactoryMemberName);

            /*
                Stripping preservation: the generated catalog is bound only
                through reflection, so without [Preserve] the linker can strip
                it and every command it carries. Unity compilations always
                reference UnityEngine, but a consumer with noEngineReferences
                would fail to compile the attribute, so emission is gated on
                the attribute type actually resolving; without it the catalog
                keeps today's stripping behavior.
             */
            bool preserveCatalog = compilation.GetTypeByMetadataName(PreserveAttributeMetadataName) != null;

            List<CommandModel> commands = new List<CommandModel>();
            HashSet<IMethodSymbol> seenMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            SemanticModel semanticModel = null;
            INamedTypeSymbol containingType = null;
            (string DeclaringTypeName, string Display, bool IsUnbound) typeMetadata = default;
            foreach (MethodDeclarationSyntax candidate in receiver.Candidates)
            {
#pragma warning disable RS1035
                context.CancellationToken.ThrowIfCancellationRequested();
#pragma warning restore RS1035
                if (semanticModel == null || semanticModel.SyntaxTree != candidate.SyntaxTree)
                {
                    semanticModel = compilation.GetSemanticModel(candidate.SyntaxTree);
                }
#pragma warning disable RS1035
                IMethodSymbol method = semanticModel.GetDeclaredSymbol(candidate, context.CancellationToken);
#pragma warning restore RS1035
                if (method == null)
                {
                    /*
                       Declarations inside inactive preprocessor branches and
                       other exotic syntax contribute no symbol; legacy
                       reflection discovery would not see them either.
                    */
                    continue;
                }

                /*
                    Partial methods surface as two distinct symbols (the
                    definition part and the implementation part); canonicalize
                    on the definition so the merged symbol is emitted once,
                    exactly as reflection's type.GetMethods sees it.
                 */
                IMethodSymbol canonicalMethod = method.PartialDefinitionPart ?? method;
                if (!seenMethods.Add(canonicalMethod))
                {
                    continue;
                }
                if (!TryParseAttribute(method, out CommandAttributeData attribute) || !method.IsStatic || (player && !IncludeInPlayer(attribute, symbols)))
                {
                    continue;
                }

                if (!SymbolEqualityComparer.Default.Equals(containingType, method.ContainingType))
                {
                    containingType = method.ContainingType;
                    typeMetadata = CommandModelBuilder.BuildContainingTypeMetadata(containingType);
                }
#pragma warning disable RS1035
                CommandModel model = CommandModelBuilder.Build(method, attribute, commandArgumentType, candidate, typeMetadata, supportTypedCommands, context.ReportDiagnostic);
#pragma warning restore RS1035
                if (model != null)
                {
                    commands.Add(model);
                }
            }

            if (commands.Count == 0)
            {
                return;
            }

            /*
                The generated catalog can only name types whose declaration
                chain is accessible from same-assembly code. For a handler in
                a private nested or file-local class, every emission path
                (method-group bind, cached binder, rejected-command accessor)
                would emit an illegal typeof(...). Dropping just that command
                would silently lose it, so the assembly gets no catalog at all
                and the shell falls back to reflection, which finds everything
                the compatibility path has always found.
             */
            foreach (CommandModel command in commands)
            {
                if (!command.TypeChainNameable)
                {
                    return;
                }
            }

            string source = CatalogEmitter.Emit(commands, preserveCatalog);
#pragma warning disable RS1035
            context.AddSource(GeneratedHintName, source);
#pragma warning restore RS1035
        }
    }

    internal sealed class CommandAttributeData
    {
        public string ExplicitName;
        public bool IsDefault;
        public int MinArgCount;
        public int MaxArgCount = -1;
        public bool HasExplicitMinArgCount;
        public bool HasExplicitMaxArgCount;
        public string Help;
        public string Hint;
        public bool AddToHistory = true;
        public bool EditorOnly;
        public bool DevelopmentOnly;
        public int Contexts = CommandCatalogGenerator.GameplayExecutionContexts;
        public int Tier = CommandCatalogGenerator.DefaultCommandTier;
        public string Group;
        public bool HideFromActions;
    }

    internal sealed class CommandModel
    {
        public string CommandName;
        public string MethodName;
        public int MinArgCount;
        public int MaxArgCount;
        public string Help;
        public string Hint;
        public bool AddToHistory;
        public bool EditorOnly;
        public bool DevelopmentOnly;
        public bool IsDefault;
        public int Contexts;
        public int Tier;
        public string Group;
        public bool HideFromActions;

        // Non-null for valid (CommandArg[]) signatures.
        public bool HasValidSignature;

        /*
            True for a typed-parameter method the generator compiled into a
            builder factory (carried on TypedParameters). Such an entry has
            no (CommandArg[]) binder; the shell registers it through the
            builder path.
        */
        public bool IsTyped;

        /*
            Typed methods only: one model per parameter, in declaration
            order, with the injected CommandExecutionContext (when declared)
            first.
        */
        public TypedParameterModel[] TypedParameters;

        /*
            Typed methods only: a ChoicesFrom member is inaccessible from the
            catalog, so the factory must live in the holder's partial
            companion where the member is in scope.
        */
        public bool TypedFactoryNeedsHolderScope;

        /*
            Valid signatures only. True when the generated catalog can bind
            the handler without reflection: accessible method, accessible
            declaration chain, and a void return (the shell dispatches
            Action<CommandArg[]>; any other return type fails delegate
            creation exactly as the reflection path does).
         */
        public bool DirectlyBindable;

        /*
            Whether every declaration in the containing-type chain can be
            named from same-assembly code. False for private nested and
            file-local holders; such commands force the whole assembly to the
            reflection path because every emission form needs a legal
            typeof(...) for the chain.
         */
        public bool TypeChainNameable;

        public string ContainingTypeDisplay;

        public bool ContainingTypeIsUnbound;

        /*
            The reflection-style declaring type name (containing namespace and
            nested chain joined by dots, no C# keyword escaping). Emitted into
            the entry so the shell can resolve valid handlers by exact
            signature for catalog-backed discovery; reflection-style because
            it feeds Assembly.GetType, not C# name resolution.
        */
        public string DeclaringTypeName;

        /*
            The handler method name escaped for use as a C# identifier
            (keyword names such as `@params`).
        */
        public string MethodNameIdentifierDisplay;

        // Whether the handler method itself is a generic method definition.
        public bool IsMethodGeneric;

        /*
            False when a parameter type or the method itself is open, dynamic,
            or otherwise not addressable by an exact typeof signature.
        */
        public bool ExactSignatureAddressable;

        /*
            Full typeof-able expressions per parameter, in declaration order.
            Managed references (ref/out/in) are emitted as
            typeof(T).MakeByRefType() because typeof(T&) is not legal C#.
            Null when nothing needs them (valid signatures that bind directly
            or through a partial companion); the unbound finder only consumes
            the length.
         */
        public string[] ParameterTypeExpressions;

        /*
            Valid signatures only. True when the generated catalog can bind
            the inaccessible handler without reflection: the containing chain
            is a non-generic class-or-struct chain of partial declarations
            with no file-local level, so the emitted file carries a partial
            companion of that chain whose nested binder names the private
            method directly.
        */
        public bool PartialBindable;

        /*
            The containing chain's declaration levels, outermost first, with
            names escaped for emission (@object). Null unless PartialBindable.
        */
        public PartialChainLevel[] PartialChain;

        /*
            The consumer namespace the companion is emitted into, escaped
            segment by segment. Null for the global namespace.
        */
        public string PartialNamespace;
    }

    /*
        One declaration level of a partial containing chain: the escaped
        identifier and the type keyword exactly as the consumer wrote them
        (class or struct), so the emitted companion merges into the
        consumer's declarations.
    */
    internal readonly struct PartialChainLevel
    {
        public readonly string Name;
        public readonly string Keyword;

        public PartialChainLevel(string name, string keyword)
        {
            Name = name;
            Keyword = keyword;
        }
    }

    internal static class CommandModelBuilder
    {
        public static CommandModel Build(
            IMethodSymbol method,
            CommandAttributeData attribute,
            ITypeSymbol commandArgumentType,
            MethodDeclarationSyntax methodDeclaration,
            (string DeclaringTypeName, string Display, bool IsUnbound) typeMetadata,
            bool supportTypedCommands,
            Action<Diagnostic> reportDiagnostic
        )
        {
            /*
               Legacy discovery walks static methods only (BindingFlags.Static);
               instance methods attributed with RegisterCommandAttribute were
               never registered and must stay unregistered.
            */
            if (!method.IsStatic)
            {
                return null;
            }

            CommandModel model = new CommandModel
            {
                CommandName = NormalizeName(attribute.ExplicitName, method.Name),
                MethodName = method.Name,
                MinArgCount = attribute.MinArgCount,
                MaxArgCount = attribute.MaxArgCount,
                Help = attribute.Help,
                Hint = attribute.Hint,
                AddToHistory = attribute.AddToHistory,
                EditorOnly = attribute.EditorOnly,
                DevelopmentOnly = attribute.DevelopmentOnly,
                IsDefault = attribute.IsDefault,
                Contexts = attribute.Contexts,
                Tier = attribute.Tier,
                Group = attribute.Group,
                HideFromActions = attribute.HideFromActions,
                MethodNameIdentifierDisplay = EscapeIdentifier(method.Name),
                IsMethodGeneric = method.IsGenericMethod,
                DeclaringTypeName = typeMetadata.DeclaringTypeName,
                ContainingTypeDisplay = typeMetadata.Display,
                ContainingTypeIsUnbound = typeMetadata.IsUnbound,
            };

            BuildSignature(method, commandArgumentType, typeMetadata.IsUnbound, model);

            /*
                The symbol accessibility walk cannot see file-local
                declarations (the Roslyn this generator compiles against has
                no file-local API; file-local levels report Internal), so the
                syntax chain supplies the check: a file-local level cannot be
                named from the generated file, exactly like a private nested
                holder.
            */
            if (model.TypeChainNameable && HasFileLevelDeclaration(methodDeclaration))
            {
                model.TypeChainNameable = false;
            }

            if (model.HasValidSignature && model.DirectlyBindable)
            {
                /*
                   Nothing else is needed; the emitter binds the method group
                   without parameter expressions.
                */
                return model;
            }

            /*
                Typed methods take the builder-factory path. When the typed
                build reports a misuse the compilation already fails on its
                diagnostic; the model keeps the legacy rejected emission so a
                stale-runtime compilation (no factory contract) behaves
                exactly like today's invalid-signature fallback.
            */
            bool typedCandidate = supportTypedCommands && TypedCommandModelBuilder.IsTypedSignature(method, commandArgumentType);
            if (typedCandidate && (attribute.HasExplicitMinArgCount || attribute.HasExplicitMaxArgCount))
            {
                reportDiagnostic(Diagnostic.Create(TypedCommandModelBuilder.TypedArgCounts, methodDeclaration.GetLocation(), method.Name));
                typedCandidate = false;
            }

            if (typedCandidate)
            {
                if (TypedCommandModelBuilder.TryBuild(method, methodDeclaration, model, reportDiagnostic))
                {
                    if (!IsAccessibleFromCatalog(method) || model.TypedFactoryNeedsHolderScope)
                    {
                        model.PartialBindable = TryBuildPartialBindable(method, methodDeclaration, model);
                        if (model.PartialBindable)
                        {
                            /*
                               The companion hosts the factory (an inaccessible
                               handler, or a private ChoicesFrom member only
                               the holder's scope can name); the catalog still
                               carries the exact-signature accessor the
                               RegisteredCommands preview resolves.
                            */
                            BuildParameterExpressions(method, model);
                            return model;
                        }

                        reportDiagnostic(Diagnostic.Create(TypedCommandModelBuilder.TypedHolderNotNameable, methodDeclaration.GetLocation(), method.Name));
                        model.IsTyped = false;
                        BuildParameterExpressions(method, model);
                        return model;
                    }

                    BuildParameterExpressions(method, model);
                    return model;
                }

                BuildParameterExpressions(method, model);
                return model;
            }

            model.PartialBindable = TryBuildPartialBindable(method, methodDeclaration, model);
            if (!model.PartialBindable)
            {
                BuildParameterExpressions(method, model);
            }

            return model;
        }

        public static (string DeclaringTypeName, string Display, bool IsUnbound) BuildContainingTypeMetadata(INamedTypeSymbol containingType)
        {
            string declaringTypeName = BuildDeclaringTypeName(containingType);
            string display = BuildContainingTypeDisplay(containingType, out bool isUnbound);
            return (declaringTypeName, display, isUnbound);
        }

        /*
            Mirrors RegisterCommandAttribute.NormalizeName exactly: explicit
            names are stripped of spaces at construction, blank names fall
            back to inference, and the final result is space-stripped again.
            The guards make the mirror allocation-free when there is nothing
            to strip (string.Replace and string.Trim return the original
            instance unchanged, but only after a search).
         */
        public static string NormalizeName(string explicitName, string methodName)
        {
            string name = explicitName;
            if (name != null && name.Contains(" "))
            {
                name = name.Replace(" ", string.Empty);
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                name = InferCommandName(methodName);
            }

            /*
               Method names are identifiers, so inference cannot produce
               spaces or surrounding whitespace; the guard keeps this a
               no-op pass for the common case while preserving the runtime
               attribute's exact semantics.
            */
            if (name.Contains(" "))
            {
                name = name.Replace(" ", string.Empty);
            }

            return name.Trim();
        }

        internal static bool TryBuildPartialCompanion(INamedTypeSymbol holder, out PartialChainLevel[] chain, out string scope)
        {
            if (!TryBuildPartialChain(holder.DeclaringSyntaxReferences[0].GetSyntax(), out PartialChainLevel[] levels))
            {
                chain = null;
                scope = null;
                return false;
            }

            chain = levels;
            scope = BuildPartialNamespace(holder);
            return true;
        }

        internal static bool IsAccessibleDeclaration(Accessibility accessibility)
        {
            switch (accessibility)
            {
                case Accessibility.Public:
                case Accessibility.Internal:
                case Accessibility.ProtectedOrInternal:
                    return true;
                default:
                    return false;
            }
        }

        /*
            True when any declaration in the containing chain is file-local.
            Only attributed methods reach this walk, so the chain depth is
            bounded by the source, not by the assembly.
        */
        private static bool HasFileLevelDeclaration(MethodDeclarationSyntax methodDeclaration)
        {
            for (SyntaxNode current = methodDeclaration.Parent; current is TypeDeclarationSyntax typeDeclaration; current = current.Parent)
            {
                foreach (SyntaxToken modifier in typeDeclaration.Modifiers)
                {
                    if (string.Equals(modifier.Text, "file", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /*
            A valid-signature void handler the catalog cannot name directly is
            shimmable when its containing chain is a full partial declaration
            chain: the emitted companion merges into the consumer's own
            declarations and names the private method directly, keeping the
            handler inside the catalog's static reachability graph for the
            linker. Generic chains cannot bind a closed delegate anyway, and
            file-local levels cannot be merged from another file.
        */
        private static bool TryBuildPartialBindable(IMethodSymbol method, MethodDeclarationSyntax methodDeclaration, CommandModel model)
        {
            if (
                !(model.HasValidSignature || model.IsTyped)
                || !method.ReturnsVoid
                || (IsAccessibleFromCatalog(method) && !model.TypedFactoryNeedsHolderScope)
                || !model.TypeChainNameable
            )
            {
                return false;
            }

            if (!TryBuildPartialChain(methodDeclaration.Parent, out PartialChainLevel[] chain))
            {
                return false;
            }

            model.PartialChain = chain;
            model.PartialNamespace = BuildPartialNamespace(method.ContainingType);
            return true;
        }

        private static bool TryBuildPartialChain(SyntaxNode declaration, out PartialChainLevel[] chain)
        {
            List<PartialChainLevel> levels = null;
            for (SyntaxNode current = declaration; current is TypeDeclarationSyntax typeDeclaration; current = current.Parent)
            {
                if (typeDeclaration is not (ClassDeclarationSyntax or StructDeclarationSyntax))
                {
                    chain = null;
                    return false;
                }

                if (typeDeclaration.TypeParameterList != null)
                {
                    chain = null;
                    return false;
                }

                bool partial = false;
                foreach (SyntaxToken modifier in typeDeclaration.Modifiers)
                {
                    if (modifier.IsKind(SyntaxKind.PartialKeyword))
                    {
                        partial = true;
                    }
                    else if (string.Equals(modifier.Text, "file", StringComparison.Ordinal))
                    {
                        chain = null;
                        return false;
                    }
                }

                if (!partial)
                {
                    chain = null;
                    return false;
                }

                (levels ??= new List<PartialChainLevel>()).Add(new PartialChainLevel(EscapeIdentifier(typeDeclaration.Identifier.Text), typeDeclaration.Keyword.ValueText));
            }

            if (levels == null)
            {
                chain = null;
                return false;
            }

            levels.Reverse();
            chain = levels.ToArray();
            return true;
        }

        /*
            Nested types share their outermost declaration's namespace, so the
            containing type symbol's namespace is the companion's namespace.
            Segments are re-escaped because a namespace written as
            `namespace @object { }` reports the bare keyword name.
        */
        private static string BuildPartialNamespace(INamedTypeSymbol containingType)
        {
            INamespaceSymbol namespaceSymbol = containingType.ContainingNamespace;
            if (namespaceSymbol == null || namespaceSymbol.IsGlobalNamespace)
            {
                return null;
            }

            return EscapeNamespace(namespaceSymbol.ToDisplayString());
        }

        private static string EscapeNamespace(string namespaceName)
        {
            List<string> escapedSegments = new List<string>();
            int segmentStart = 0;
            for (int i = 0; i <= namespaceName.Length; ++i)
            {
                if (i == namespaceName.Length || namespaceName[i] == '.')
                {
                    escapedSegments.Add(EscapeIdentifier(namespaceName.Substring(segmentStart, i - segmentStart)));
                    segmentStart = i + 1;
                }
            }

            return string.Join(".", escapedSegments);
        }

        private static void BuildSignature(IMethodSymbol method, ITypeSymbol commandArgumentType, bool containingTypeIsUnbound, CommandModel model)
        {
            /*
               Methods inside open generic types (or open generic methods
               themselves) can never be bound to a closed delegate; legacy
               discovery would fail inside Delegate.CreateDelegate for them.
            */
            bool methodIsOpen = method.IsGenericMethod;
            bool signatureAddressable = !methodIsOpen && !containingTypeIsUnbound;

            ImmutableArray<IParameterSymbol> parameterList = method.Parameters;

            /*
                Validity first, without building any strings: one value
                parameter of type CommandArg[], mirroring the reflection
                signature check exactly (managed references make the CLR
                parameter type CommandArg[]&).
             */
            model.HasValidSignature =
                signatureAddressable && parameterList.Length == 1 && parameterList[0].RefKind == RefKind.None && IsCommandArgArray(parameterList[0].Type, commandArgumentType);

            model.DirectlyBindable = model.HasValidSignature && method.ReturnsVoid && IsAccessibleFromCatalog(method);

            /*
                Exact-signature addressability drives the rejected-command
                accessor form; parameter types that typeof cannot name (open
                generics, dynamic) fall back to the name-based finder.
             */
            bool exactSignatureAddressable = signatureAddressable;
            foreach (IParameterSymbol parameter in parameterList)
            {
                if (!IsAddressableType(parameter.Type))
                {
                    exactSignatureAddressable = false;
                    break;
                }
            }

            model.ExactSignatureAddressable = exactSignatureAddressable;
            model.TypeChainNameable = IsTypeChainNameable(method.ContainingType);
        }

        /*
            Builds the parameter typeof-expressions used by cached reflection
            binders and rejected-command accessors. Skipped for handlers the
            emitter binds directly, which is the common all-public case.
         */
        private static void BuildParameterExpressions(IMethodSymbol method, CommandModel model)
        {
            List<string> parameterExpressions = new List<string>(method.Parameters.Length);
            foreach (IParameterSymbol parameter in method.Parameters)
            {
                string display = parameter.Type.ToDisplayString(CatalogEmitter.FullyQualified);
                parameterExpressions.Add(parameter.RefKind == RefKind.None ? "typeof(" + display + ")" : "typeof(" + display + ").MakeByRefType()");
            }

            model.ParameterTypeExpressions = parameterExpressions.ToArray();
        }

        private static bool IsCommandArgArray(ITypeSymbol type, ITypeSymbol commandArgumentType)
        {
            if (type is not IArrayTypeSymbol arrayType || arrayType.Rank != 1)
            {
                return false;
            }

            if (commandArgumentType != null && SymbolEqualityComparer.Default.Equals(arrayType.ElementType, commandArgumentType))
            {
                return true;
            }

            return string.Equals(arrayType.ElementType.ToDisplayString(), CommandCatalogGenerator.ArgumentMetadataName, StringComparison.Ordinal);
        }

        private static bool IsAddressableType(ITypeSymbol type)
        {
            switch (type.TypeKind)
            {
                case TypeKind.Dynamic:
                case TypeKind.Error:
                    return false;
                case TypeKind.TypeParameter:
                    return false;
                case TypeKind.FunctionPointer:
                    return false;
            }

            if (type is IArrayTypeSymbol arrayType)
            {
                return IsAddressableType(arrayType.ElementType);
            }

            if (type is IPointerTypeSymbol pointerType)
            {
                /*
                   Unmanaged pointers only; managed references (ref/out/in) are
                   modeled on IParameterSymbol.RefKind, not on the type symbol.
                */
                return IsAddressableType(pointerType.PointedAtType);
            }

            if (type is INamedTypeSymbol namedType)
            {
                if (0 < namedType.TypeParameters.Length && namedType.TypeArguments.Length == 0)
                {
                    /*
                       Generic definition; addressable only in unbound form,
                       which the caller handles via ContainingTypeIsUnbound.
                    */
                    return false;
                }

                if (namedType.TypeArguments.Length == 0 && namedType.IsUnboundGenericType)
                {
                    return false;
                }

                foreach (ITypeSymbol typeArgument in namedType.TypeArguments)
                {
                    if (!IsAddressableType(typeArgument))
                    {
                        return false;
                    }
                }

                return true;
            }

            return false;
        }

        /*
            Whether the method itself can be named from same-assembly code.
            The containing-type chain is judged separately by
            IsTypeChainNameable.
         */
        private static bool IsAccessibleFromCatalog(IMethodSymbol method)
        {
            return IsAccessibleDeclaration(method.DeclaredAccessibility);
        }

        /*
            A type can be written in the generated catalog only when every
            declaration in its chain is visible to same-assembly code. Note
            `protected internal` qualifies (the internal half applies inside
            the assembly), but plain `protected` and `private` do not.
         */
        private static bool IsTypeChainNameable(INamedTypeSymbol containingType)
        {
            for (INamedTypeSymbol current = containingType; current != null; current = current.ContainingType)
            {
                if (!IsAccessibleDeclaration(current.DeclaredAccessibility))
                {
                    return false;
                }
            }

            return true;
        }

        private static string InferCommandName(string methodName)
        {
            const string commandId = "COMMAND";
            int index = methodName.IndexOf(commandId, StringComparison.OrdinalIgnoreCase);

            // Method is prefixed, suffixed with, or contains "COMMAND".
            return 0 <= index ? methodName.Remove(index, commandId.Length) : methodName;
        }

        /*
            The declaring type's name in reflection form: the containing
            namespace, then the nested-type chain joined by plus signs -
            Type.FullName shape, which Assembly.GetType resolves on every
            scripting backend. Plain symbol names, not C#-escaped displays -
            Assembly.GetType consumes this, so `@object` must read `object`.
        */
        private static string BuildDeclaringTypeName(INamedTypeSymbol containingType)
        {
            string namespaceName = null;
            for (
                INamespaceSymbol containingNamespace = containingType.ContainingNamespace;
                containingNamespace != null && !containingNamespace.IsGlobalNamespace;
                containingNamespace = containingNamespace.ContainingNamespace
            )
            {
                namespaceName = containingNamespace.Name + (namespaceName == null ? "" : "." + namespaceName);
            }

            string typeName = containingType.Name;
            for (INamedTypeSymbol outer = containingType.ContainingType; outer != null; outer = outer.ContainingType)
            {
                typeName = outer.Name + "+" + typeName;
            }

            return namespaceName == null ? typeName : namespaceName + "." + typeName;
        }

        private static string BuildContainingTypeDisplay(INamedTypeSymbol containingType, out bool isUnbound)
        {
            isUnbound = HasOpenTypeChain(containingType);
            if (!isUnbound)
            {
                return containingType.ToDisplayString(CatalogEmitter.FullyQualified);
            }

            return BuildUnboundDisplay(containingType);
        }

        private static bool HasOpenTypeChain(INamedTypeSymbol type)
        {
            for (INamedTypeSymbol current = type; current != null; current = current.ContainingType)
            {
                if (ContainsTypeParameter(current))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsTypeParameter(ITypeSymbol type)
        {
            if (type is ITypeParameterSymbol)
            {
                return true;
            }

            if (type is not INamedTypeSymbol namedType)
            {
                return false;
            }

            if (namedType.IsUnboundGenericType)
            {
                return true;
            }

            if (namedType.TypeArguments.Length == 0)
            {
                return 0 < namedType.TypeParameters.Length;
            }

            foreach (ITypeSymbol typeArgument in namedType.TypeArguments)
            {
                if (ContainsTypeParameter(typeArgument))
                {
                    return true;
                }
            }

            return false;
        }

        private static string EscapeIdentifier(string identifier)
        {
            if (SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None)
            {
                return "@" + identifier;
            }

            return identifier;
        }

        /*
            Renders `Ns.Outer<,>.Inner` so the emitter can address the
            declaration chain of an open generic type with a legal
            typeof(...) expression.
         */
        private static string BuildUnboundDisplay(INamedTypeSymbol type)
        {
            List<string> nestedNames = new List<string>();
            for (INamedTypeSymbol current = type; current != null; current = current.ContainingType)
            {
                nestedNames.Add(FormatName(current.Name, current.TypeParameters.Length));
            }

            INamedTypeSymbol outermost = type;
            while (outermost.ContainingType != null)
            {
                outermost = outermost.ContainingType;
            }

            INamespaceSymbol containingNamespace = outermost.ContainingNamespace;
            string namespacePrefix = string.Empty;
            if (containingNamespace != null && !containingNamespace.IsGlobalNamespace)
            {
                namespacePrefix = "global::" + containingNamespace.ToDisplayString() + ".";
            }

            nestedNames.Reverse();
            return namespacePrefix + string.Join(".", nestedNames);
        }

        private static string FormatName(string name, int arity)
        {
            if (SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
            {
                name = "@" + name;
            }

            if (0 < arity)
            {
                /*
                   Generator-time formatting only; string.Concat keeps the
                   arity suffix a single allocation.
                */
                return string.Concat(name, "<", new string(',', arity - 1), ">");
            }

            return name;
        }
    }

    /*
        Collects plausible attributed method syntax first (any method with an
        attribute list); the exact attribute symbol is resolved later through
        the semantic model, which keeps qualified names, aliases, and
        `RegisterCommandAttribute` spellings supported.
     */
    internal sealed class CommandSyntaxReceiver : ISyntaxReceiver
    {
        public readonly List<MethodDeclarationSyntax> Candidates = new List<MethodDeclarationSyntax>();

        public readonly List<AttributeSyntax> WatchCandidates = new List<AttributeSyntax>();

        public void OnVisitSyntaxNode(SyntaxNode syntaxNode)
        {
            if (
                syntaxNode is AttributeSyntax attribute
                && attribute.Parent?.Parent
                    is BaseFieldDeclarationSyntax
                        or PropertyDeclarationSyntax
                        or MethodDeclarationSyntax
                        or EnumMemberDeclarationSyntax
                        or AccessorDeclarationSyntax
                        or LocalFunctionStatementSyntax
            )
            {
                WatchCandidates.Add(attribute);
            }

            if (syntaxNode is not MethodDeclarationSyntax method)
            {
                return;
            }

            foreach (AttributeListSyntax attributeList in method.AttributeLists)
            {
                if (0 < attributeList.Attributes.Count)
                {
                    Candidates.Add(method);
                    return;
                }
            }
        }
    }
}
