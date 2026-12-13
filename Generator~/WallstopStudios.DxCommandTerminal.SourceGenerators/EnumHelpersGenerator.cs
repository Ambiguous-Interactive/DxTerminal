namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    // Declare helpers on the enum or request them from a consuming assembly.
    [Generator]
    public sealed class EnumHelpersGenerator : ISourceGenerator
    {
        private const string AttributeMetadataName = "WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersAttribute";

        private const string RequestMetadataName = "WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersForAttribute";

        private const string FlagsAttributeMetadataName = "System.FlagsAttribute";

        private static readonly DiagnosticDescriptor InvalidRequest = new(
            "DxCmd1007",
            "Invalid enum helper request",
            "Cannot generate enum helpers because {0}",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        private static bool TryFindAttribute(INamedTypeSymbol enumType, INamedTypeSymbol attributeType, out AttributeData attribute)
        {
            if (attributeType != null)
            {
                foreach (AttributeData candidate in enumType.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(candidate.AttributeClass, attributeType))
                    {
                        attribute = candidate;
                        return true;
                    }
                }
            }

            attribute = null;
            return false;
        }

        private static bool GenerateFlagExtension(AttributeData marker)
        {
            if (marker != null)
            {
                foreach (KeyValuePair<string, TypedConstant> argument in marker.NamedArguments)
                {
                    if (string.Equals(argument.Key, "GenerateFlagExtension", StringComparison.Ordinal) && argument.Value.Value is bool enabled)
                    {
                        return enabled;
                    }
                }
            }

            return true;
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

            if (receiver.Candidates.Count == 0 && !receiver.HasAssemblyAttributes)
            {
                return;
            }

#pragma warning disable RS1035
            Compilation compilation = context.Compilation;
            Action<Diagnostic> reportDiagnostic = context.ReportDiagnostic;
#pragma warning restore RS1035
            INamedTypeSymbol attributeType = compilation.GetTypeByMetadataName(AttributeMetadataName);
            INamedTypeSymbol flagsAttribute = compilation.GetTypeByMetadataName(FlagsAttributeMetadataName);
            Dictionary<INamedTypeSymbol, AttributeData> enums = new(SymbolEqualityComparer.Default);
            if (receiver.HasAssemblyAttributes && compilation.GetTypeByMetadataName(RequestMetadataName) is INamedTypeSymbol requestType)
            {
                foreach (AttributeData request in compilation.Assembly.GetAttributes())
                {
                    if (!SymbolEqualityComparer.Default.Equals(request.AttributeClass, requestType))
                    {
                        continue;
                    }

                    if (
                        request.ConstructorArguments.Length != 1
                        || request.ConstructorArguments[0].Value is not INamedTypeSymbol target
                        || target.TypeKind != TypeKind.Enum
                        || !compilation.IsSymbolAccessibleWithin(target, compilation.Assembly)
                    )
                    {
                        reportDiagnostic(
                            Diagnostic.Create(InvalidRequest, request.ApplicationSyntaxReference?.GetSyntax().GetLocation(), "the requested type must be an accessible enum")
                        );
                        continue;
                    }

                    enums[target] = request;
                }
            }

            SemanticModel model = null;
            foreach (EnumDeclarationSyntax declaration in receiver.Candidates)
            {
#pragma warning disable RS1035
                context.CancellationToken.ThrowIfCancellationRequested();
#pragma warning restore RS1035
                if (model == null || model.SyntaxTree != declaration.SyntaxTree)
                {
                    model = compilation.GetSemanticModel(declaration.SyntaxTree);
                }

#pragma warning disable RS1035
                if (model.GetDeclaredSymbol(declaration, context.CancellationToken) is INamedTypeSymbol enumType && TryFindAttribute(enumType, attributeType, out _))
#pragma warning restore RS1035
                {
                    // A declaration keeps its original visibility even if also requested by the assembly.
                    enums[enumType] = null;
                }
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
                AttributeData request = enums[enumType];
                TryFindAttribute(enumType, attributeType, out AttributeData marker);
                EnumHelpersPlan plan = EnumHelpersPlan.TryCreate(
                    enumType,
                    TryFindAttribute(enumType, flagsAttribute, out _),
                    GenerateFlagExtension(marker),
                    request,
                    compilation,
                    reservedClassNames,
                    out string reason
                );
                if (plan == null)
                {
                    if (request != null)
                    {
                        reportDiagnostic(Diagnostic.Create(InvalidRequest, request.ApplicationSyntaxReference?.GetSyntax().GetLocation(), reason));
                    }
                    continue;
                }

#pragma warning disable RS1035
                context.AddSource(plan.HintName, EnumHelpersWriter.Write(plan, source));
#pragma warning restore RS1035
            }
        }
    }
}
