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
        private const string Preserve = "[global::UnityEngine.Scripting.Preserve]";

        public static void Emit(GeneratorExecutionContext context, List<AttributeSyntax> candidates)
        {
            Compilation compilation = context.Compilation;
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
                context.CancellationToken.ThrowIfCancellationRequested();
                if (model == null || model.SyntaxTree != candidate.SyntaxTree)
                {
                    model = compilation.GetSemanticModel(candidate.SyntaxTree);
                }

                if (
                    model.GetSymbolInfo(candidate, context.CancellationToken).Symbol is not IMethodSymbol constructor
                    || !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, watchAttribute)
                )
                {
                    continue;
                }

                BaseTypeDeclarationSyntax declaration = candidate.FirstAncestorOrSelf<BaseTypeDeclarationSyntax>();
                if (declaration == null || model.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol holder)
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

                // Older Roslyn APIs cannot reliably obtain the emitted name of a file-local type.
                if (HasFileLocalHolder(holder))
                {
                    return;
                }

                if (
                    !requiresReflection
                    && CanBindHolder(holder, obsolete)
                    && members.All(item =>
                    {
                        return CanBind(item.Member, obsolete);
                    })
                )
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
                else
                {
                    entries.Append("                new global::").Append(CatalogEntry).Append('(').Append(Literal(ReflectionName(holder))).AppendLine("),");
                }
            }

            if (entries.Length == 0)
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

            source.Append("        public static global::").Append(CatalogEntry).AppendLine("[] Collect()");
            source.AppendLine("        {").Append("            return new global::").Append(CatalogEntry).AppendLine("[]");
            source.AppendLine("            {").Append(entries).AppendLine("            };").AppendLine("        }").AppendLine("    }").AppendLine("}");
            context.AddSource("DxCommandTerminalWatchCatalog.g.cs", source.ToString());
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

        private static bool CanBind(ISymbol member, INamedTypeSymbol obsolete)
        {
            if (!member.CanBeReferencedByName || !CommandModelBuilder.IsAccessibleDeclaration(member.DeclaredAccessibility) || HasAttribute(member, obsolete))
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
                    when CommandModelBuilder.IsAccessibleDeclaration(property.GetMethod.DeclaredAccessibility) && !HasAttribute(property.GetMethod, obsolete):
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

            entries.Append("                new global::").Append(CatalogEntry).Append("(typeof(").Append(holderName).Append("), ");
            entries.Append(Literal(member.Name)).Append(", ").Append(Literal(name)).Append(", ").Append(Literal(format)).Append(", (global::");
            entries.Append(Tier).Append(')').Append(tier.ToString(CultureInfo.InvariantCulture)).AppendLine(", () =>");
            entries.AppendLine("                {").Append("                    return (object)").Append(holderName).Append(".@").Append(member.Name);
            if (member is IMethodSymbol)
            {
                entries.Append("()");
            }

            entries.AppendLine(";").AppendLine("                }),");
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
