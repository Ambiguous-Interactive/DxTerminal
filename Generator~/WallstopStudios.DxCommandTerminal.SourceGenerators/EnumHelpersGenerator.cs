namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /*
        Generates a static helper class per [EnumHelpers] enum: compile-time
        SlotCount/Slots/FlagSpan constants, literal Values/Names tables, dense
        ToIndex/FromIndex conversion, cached GetName/GetDisplayName, literal
        TryParseName, IsDefined, allocation-free HasFlagNoAlloc, span
        TryFormatName, and TryConvertToUInt64/TryConvertToInt64 (#480). Tables
        derive from the enum declaration, so any member - at any value, not only
        contiguous ones - updates the generated code at the next compile instead
        of drifting from a hand-written copy. One file per enum (hint name built
        from the enum's qualified name plus a stable hash); a helper class whose
        name the compilation already owns gets a stable hash suffix before that
        enum is skipped, and anything that cannot be helped honestly - a private
        or protected enum, a generic owner, an obsolete-with-error type, an
        unresolvable member constant - is skipped rather than emitted wrong.
        Mirrors the shipped ISourceGenerator contract: Roslyn 3.8, Unity 2021.3
        (RS1035 suppressions on the context types).
    */
    [Generator]
    public sealed class EnumHelpersGenerator : ISourceGenerator
    {
        private const string AttributeMetadataName = "WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersAttribute";

        private const string FlagsAttributeMetadataName = "System.FlagsAttribute";

        private static bool HasAttribute(INamedTypeSymbol enumType, INamedTypeSymbol attributeType)
        {
            if (attributeType == null)
            {
                return false;
            }

            foreach (AttributeData attribute in enumType.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
                {
                    return true;
                }
            }

            return false;
        }

        public void Initialize(GeneratorInitializationContext context)
        {
#pragma warning disable RS1035
            context.RegisterForSyntaxNotifications(() =>
#pragma warning restore RS1035
            {
                return new EnumHelpersReceiver();
            });
        }

        public void Execute(GeneratorExecutionContext context)
        {
#pragma warning disable RS1035
            if (context.SyntaxReceiver is not EnumHelpersReceiver receiver)
#pragma warning restore RS1035
            {
                return;
            }

            if (receiver.Candidates.Count == 0)
            {
                return;
            }

#pragma warning disable RS1035
            Compilation compilation = context.Compilation;
#pragma warning restore RS1035
            INamedTypeSymbol attributeType = compilation.GetTypeByMetadataName(AttributeMetadataName);
            if (attributeType == null)
            {
                /* The attribute ships with the runtime; a compilation without it has nothing to help. */
                return;
            }

            INamedTypeSymbol flagsAttribute = compilation.GetTypeByMetadataName(FlagsAttributeMetadataName);
            SemanticModel model = null;
            Dictionary<INamedTypeSymbol, bool> enums = new Dictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
            foreach (AttributeSyntax candidate in receiver.Candidates)
            {
#pragma warning disable RS1035
                context.CancellationToken.ThrowIfCancellationRequested();
#pragma warning restore RS1035
                if (model == null || model.SyntaxTree != candidate.SyntaxTree)
                {
                    model = compilation.GetSemanticModel(candidate.SyntaxTree);
                }

                if (
#pragma warning disable RS1035
                    model.GetSymbolInfo(candidate, context.CancellationToken).Symbol is not IMethodSymbol constructor
#pragma warning restore RS1035
                    || !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, attributeType)
                )
                {
                    continue;
                }

                BaseTypeDeclarationSyntax declaration = candidate.FirstAncestorOrSelf<BaseTypeDeclarationSyntax>();
#pragma warning disable RS1035
                if (declaration == null || model.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol enumType)
#pragma warning restore RS1035
                {
                    continue;
                }

                bool isFlags = HasAttribute(enumType, flagsAttribute);
                enums[enumType] = isFlags;
            }

            if (enums.Count == 0)
            {
                return;
            }

            List<INamedTypeSymbol> order = new List<INamedTypeSymbol>(enums.Keys);
            order.Sort(
                (left, right) =>
                {
                    return string.CompareOrdinal(left.ToDisplayString(), right.ToDisplayString());
                }
            );

            HashSet<string> reservedClassNames = new HashSet<string>(StringComparer.Ordinal);
            StringBuilder source = new StringBuilder();
            foreach (INamedTypeSymbol enumType in order)
            {
#pragma warning disable RS1035
                context.CancellationToken.ThrowIfCancellationRequested();
#pragma warning restore RS1035
                EnumHelpersPlan plan = EnumHelpersPlan.TryCreate(enumType, enums[enumType], compilation, reservedClassNames, out string _);
                if (plan == null)
                {
                    continue;
                }

#pragma warning disable RS1035
                context.AddSource(plan.HintName, EnumHelpersWriter.Write(plan, source));
#pragma warning restore RS1035
            }
        }
    }
}
