namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    internal static class WatchCatalogEmitter
    {
        private const string AttributeName = "WallstopStudios.DxCommandTerminal.Attributes.WatchAttribute";
        private const string CatalogEntry = "WallstopStudios.DxCommandTerminal.Backend.WatchCatalogEntry";
        private const string Tier = "WallstopStudios.DxCommandTerminal.Backend.CommandTier";
        private const string AlwaysLinkAssembly = "UnityEngine.Scripting.AlwaysLinkAssemblyAttribute";
        private const string EntryArray = "global::" + CatalogEntry + "[]";
        private const string Companion = "DxWatchCatalogBinder";
        private const string Preserve = "[global::UnityEngine.Scripting.Preserve]";

        // Unity 2021.3 runs only ISourceGenerator (Roslyn 3.8); RS1035 bans its context types, so each use suppresses it.
        public static void Emit(GeneratorExecutionContext context, List<AttributeSyntax> candidates)
        {
#pragma warning disable RS1035
            Compilation compilation = context.Compilation;
#pragma warning restore RS1035
            if (candidates.Count == 0 || compilation.GetTypeByMetadataName(CatalogEntry) == null)
            {
                return;
            }

            INamedTypeSymbol watchAttribute = compilation.GetTypeByMetadataName(AttributeName);
            if (watchAttribute == null)
            {
                return;
            }

            bool preserve = compilation.GetTypeByMetadataName(CommandCatalogGenerator.PreserveAttributeMetadataName) != null;
            INamedTypeSymbol obsolete = compilation.GetTypeByMetadataName("System.ObsoleteAttribute");
            Dictionary<INamedTypeSymbol, bool> holders = new Dictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
            List<INamedTypeSymbol> order = new List<INamedTypeSymbol>();
            SemanticModel model = null;
            foreach (AttributeSyntax candidate in candidates)
            {
#pragma warning disable RS1035
                context.CancellationToken.ThrowIfCancellationRequested();
#pragma warning restore RS1035
                if (model == null || model.SyntaxTree != candidate.SyntaxTree)
                {
                    model = compilation.GetSemanticModel(candidate.SyntaxTree);
                }

#pragma warning disable RS1035
                if (
                    model.GetSymbolInfo(candidate, context.CancellationToken).Symbol is not IMethodSymbol constructor
                    || !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, watchAttribute)
                )
#pragma warning restore RS1035
                {
                    continue;
                }

                BaseTypeDeclarationSyntax declaration = candidate.FirstAncestorOrSelf<BaseTypeDeclarationSyntax>();
#pragma warning disable RS1035
                if (declaration == null || model.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol holder)
#pragma warning restore RS1035
                {
                    continue;
                }

                if (!holders.TryGetValue(holder, out bool requiresReflection))
                {
                    order.Add(holder);
                }

                holders[holder] = requiresReflection || candidate.Parent?.Parent is AccessorDeclarationSyntax or EventFieldDeclarationSyntax or LocalFunctionStatementSyntax;
            }

            StringBuilder entries = new StringBuilder();
            StringBuilder companions = new StringBuilder();
            int entryCount = 0;
            List<(ISymbol Member, AttributeData Watch)> members = new List<(ISymbol Member, AttributeData Watch)>();
            foreach (INamedTypeSymbol holder in order)
            {
                members.Clear();
                CollectWatches(holder, watchAttribute, members);
                bool requiresReflection = holders[holder];
                if (members.Count == 0 && !requiresReflection)
                {
                    continue;
                }

                if (!requiresReflection && CanBindHolder(holder, obsolete) && !HasFileLocalHolder(holder))
                {
                    if (
                        members.All(item =>
                        {
                            return CanBind(item.Member, obsolete, insideHolder: false);
                        })
                    )
                    {
                        AppendEntries(entries, holder, members);
                        entryCount += members.Count;
                        continue;
                    }

                    if (TryAppendCompanion(companions, holder, members, obsolete))
                    {
                        string holderName = holder.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        entries.Append("            ").Append(holderName).Append('.').Append(Companion).AppendLine(".Collect(entries, ref index);");
                        entryCount += members.Count;
                        continue;
                    }
                }

                entries.Append("            entries[index++] = new global::").Append(CatalogEntry).Append('(').Append(Literal(ReflectionName(holder))).AppendLine(");");
                ++entryCount;
            }

            if (entryCount == 0)
            {
                return;
            }

            StringBuilder source = new StringBuilder();
            source.AppendLine("// <auto-generated/>");
            INamedTypeSymbol alwaysLink = compilation.GetTypeByMetadataName(AlwaysLinkAssembly);
            if (alwaysLink != null && !HasAttribute(compilation.Assembly, alwaysLink))
            {
                source.Append("[assembly: global::").Append(AlwaysLinkAssembly).AppendLine("]");
            }

            source.AppendLine("namespace WallstopStudios.DxCommandTerminal.Generated").AppendLine("{");
            if (preserve)
            {
                source.Append("    ").AppendLine(Preserve);
            }

            source.AppendLine("    internal static class WatchCatalog").AppendLine("    {");
            if (preserve)
            {
                source.Append("        ").AppendLine(Preserve);
            }

            source.Append("        public static ").Append(EntryArray).AppendLine(" Collect()").AppendLine("        {");
            source.Append("            ").Append(EntryArray).Append(" entries = new global::").Append(CatalogEntry).Append('[');
            source.Append(entryCount.ToString(CultureInfo.InvariantCulture)).AppendLine("];").AppendLine("            int index = 0;");
            source.Append(entries).AppendLine("            return entries;").AppendLine("        }").AppendLine("    }").AppendLine("}");
            source.Append(companions);
#pragma warning disable RS1035
            context.AddSource("DxCommandTerminalWatchCatalog.g.cs", source.ToString());
#pragma warning restore RS1035
        }

        private static bool TryAppendCompanion(StringBuilder output, INamedTypeSymbol holder, List<(ISymbol Member, AttributeData Watch)> members, INamedTypeSymbol obsolete)
        {
            for (INamedTypeSymbol type = holder; type != null; type = type.BaseType)
            {
                if (type.GetMembers(Companion).Length != 0)
                {
                    return false;
                }
            }

            if (
                !CommandModelBuilder.TryBuildPartialCompanion(holder, out PartialChainLevel[] chain, out string scope)
                || !members.All(item =>
                {
                    return CanBind(item.Member, obsolete, insideHolder: true);
                })
            )
            {
                return false;
            }

            if (scope != null)
            {
                output.Append("namespace ").AppendLine(scope).AppendLine("{");
            }

            foreach (PartialChainLevel level in chain)
            {
                output.Append("partial ").Append(level.Keyword).Append(' ').AppendLine(level.Name).AppendLine("{");
            }

            output.Append("    internal static class ").AppendLine(Companion).AppendLine("    {");
            output.Append("        internal static void Collect(").Append(EntryArray).AppendLine(" entries, ref int index)").AppendLine("        {");
            AppendEntries(output, holder, members);
            output.AppendLine("        }").AppendLine("    }");
            foreach (PartialChainLevel level in chain)
            {
                output.AppendLine("}");
            }

            if (scope != null)
            {
                output.AppendLine("}");
            }

            return true;
        }

        private static void AppendEntries(StringBuilder entries, INamedTypeSymbol holder, List<(ISymbol Member, AttributeData Watch)> members)
        {
            foreach (
                (ISymbol member, AttributeData watch) in members.OrderBy(item =>
                {
                    // Match the registry's precedence for duplicate names within a type.
                    return item.Member.Kind == SymbolKind.Property ? 0
                        : item.Member.Kind == SymbolKind.Field ? 1
                        : 2;
                })
            )
            {
                AppendDirectEntry(entries, holder, member, watch);
            }
        }

        private static void CollectWatches(INamedTypeSymbol holder, INamedTypeSymbol watchAttribute, List<(ISymbol Member, AttributeData Watch)> members)
        {
            foreach (ISymbol member in holder.GetMembers())
            {
                if (
                    !member.IsStatic
                    || member is IPropertySymbol property && (property.GetMethod == null || property.Parameters.Length != 0)
                    || member is IMethodSymbol method && (method.ReturnsVoid || method.Parameters.Length != 0)
                )
                {
                    continue;
                }

                foreach (AttributeData attribute in member.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, watchAttribute))
                    {
                        members.Add((member, attribute));
                        break;
                    }
                }
            }
        }

        private static bool HasFileLocalHolder(INamedTypeSymbol holder)
        {
            for (INamedTypeSymbol type = holder; type != null; type = type.ContainingType)
            {
                foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax() is BaseTypeDeclarationSyntax declaration)
                    {
                        foreach (SyntaxToken modifier in declaration.Modifiers)
                        {
                            if (string.Equals(modifier.ValueText, "file", StringComparison.Ordinal))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static bool CanBindHolder(INamedTypeSymbol holder, INamedTypeSymbol obsolete)
        {
            for (INamedTypeSymbol type = holder; type != null; type = type.ContainingType)
            {
                if (type.Arity != 0 || !CommandModelBuilder.IsAccessibleDeclaration(type.DeclaredAccessibility) || HasAttribute(type, obsolete))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool CanBind(ISymbol member, INamedTypeSymbol obsolete, bool insideHolder)
        {
            if (
                !member.CanBeReferencedByName
                || member.IsAbstract
                || member.IsVirtual
                || (!insideHolder && !CommandModelBuilder.IsAccessibleDeclaration(member.DeclaredAccessibility))
                || HasAttribute(member, obsolete)
            )
            {
                return false;
            }

            ITypeSymbol valueType;
            switch (member)
            {
                case IFieldSymbol field when !field.IsFixedSizeBuffer:
                    valueType = field.Type;
                    break;
                case IPropertySymbol property
                    when (insideHolder || CommandModelBuilder.IsAccessibleDeclaration(property.GetMethod.DeclaredAccessibility)) && !HasAttribute(property.GetMethod, obsolete):
                    valueType = property.Type;
                    break;
                case IMethodSymbol method when method.MethodKind == MethodKind.Ordinary && !method.IsGenericMethod:
                    valueType = method.ReturnType;
                    break;
                default:
                    return false;
            }

            return !valueType.IsRefLikeType && valueType.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer);
        }

        private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attributeType)
        {
            if (attributeType == null)
            {
                return false;
            }

            foreach (AttributeData attribute in symbol.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
                {
                    return true;
                }
            }

            return false;
        }

        private static void AppendDirectEntry(StringBuilder entries, INamedTypeSymbol holder, ISymbol member, AttributeData watch)
        {
            string holderName = holder.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string name = 0 < watch.ConstructorArguments.Length ? watch.ConstructorArguments[0].Value as string : null;
            string format = null;
            int tier = CommandCatalogGenerator.DefaultCommandTier;
            foreach (KeyValuePair<string, TypedConstant> argument in watch.NamedArguments)
            {
                if (string.Equals(argument.Key, "Format", StringComparison.Ordinal))
                {
                    format = argument.Value.Value as string;
                }
                else if (string.Equals(argument.Key, "Tier", StringComparison.Ordinal) && argument.Value.Value is int value)
                {
                    tier = value;
                }
            }

            entries.Append("            entries[index++] = new global::").Append(CatalogEntry).Append("(typeof(").Append(holderName).Append("), ");
            entries.Append(Literal(member.Name)).Append(", ").Append(Literal(name)).Append(", ").Append(Literal(format)).Append(", (global::");
            entries.Append(Tier).Append(')').Append(tier.ToString(CultureInfo.InvariantCulture)).AppendLine(", () =>");
            entries.AppendLine("            {").Append("                return (object)").Append(holderName).Append(".@").Append(member.Name);
            if (member is IMethodSymbol)
            {
                entries.Append("()");
            }

            entries.AppendLine(";").AppendLine("            });");
        }

        private static string Literal(string value)
        {
            return value == null ? "null" : SymbolDisplay.FormatLiteral(value, quote: true);
        }

        private static string ReflectionName(INamedTypeSymbol holder)
        {
            string name = holder.MetadataName;
            for (INamedTypeSymbol outer = holder.ContainingType; outer != null; outer = outer.ContainingType)
            {
                name = outer.MetadataName + "+" + name;
            }

            return holder.ContainingNamespace.IsGlobalNamespace
                ? name
                : holder.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.None))
                    + "."
                    + name;
        }
    }
}
