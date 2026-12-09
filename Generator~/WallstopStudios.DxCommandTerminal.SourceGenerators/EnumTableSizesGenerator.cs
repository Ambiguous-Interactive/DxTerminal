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

    /*
        Generates compile-time table sizes for [GenerateTableSizes] enums (#480):
        Slots is the highest member value plus one (the (int)member + 1 sizing
        shape), and FlagSpan is the highest single-bit flag doubled (the
        (int)member << 1 flags shape, ranked as a bit pattern at the enum's
        underlying width, composites skipped). Sizes derive from the enum
        declaration, so a member added past the old top updates the generated
        value at the next compile instead of silently shrinking a hand-written
        table - the generator replaces the arithmetic the review on #480 asked
        to stop policing. Emission is one file per assembly
        (DxCommandTerminalTableSizes.g.cs); a nested enum lands in a nested
        sizes class inside a partial host chain built by
        CommandModelBuilder.TryBuildPartialCompanion. Constants the compiler
        cannot resolve (or sizes that leave the int range) leave that enum
        unsized rather than emitting a wrong value. Mirrors the shipped
        ISourceGenerator contract: Roslyn 3.8, Unity 2021.3 (RS1035
        suppressions on the context types).
    */
    [Generator]
    public sealed class EnumTableSizesGenerator : ISourceGenerator
    {
        private const string AttributeMetadataName = "WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizesAttribute";

        private const string FlagsAttributeMetadataName = "System.FlagsAttribute";

        private const string GeneratedHintName = "DxCommandTerminalTableSizes.g.cs";

        /*
           One emission block per enum: a top-level enum gets a sibling static
           class in its namespace; a nested enum gets a nested sizes class
           inside its containing type's partial chain (the host must be
           declared partial by hand, like every partial companion in this
           generator). Anything that cannot be sized honestly - an
           unresolvable member constant, a value outside int, a host chain
           that cannot merge, or a flags enum whose highest flag sits in the
           sign bit (doubling it overflows the cast domain) - leaves that
           piece out instead of emitting a wrong constant.
        */
        private static bool TryEmit(INamedTypeSymbol enumType, bool isFlags, StringBuilder source)
        {
            if (!TryComputeSizes(enumType, isFlags, out long slots, out long? flagSpan))
            {
                return false;
            }

            INamedTypeSymbol host = enumType.ContainingType;
            string sizesName = enumType.Name + "TableSizes";

            /*
               A hand-written type already owning the generated name wins:
               emitting alongside it would duplicate the type and break the
               consuming compilation, so the attributed enum stays unsized
               until the collision is renamed. The name scopes to the
               namespace for a top-level enum and to the host for a nested
               one.
            */
            bool collision;
            if (host == null)
            {
                collision = enumType.ContainingNamespace != null && enumType.ContainingNamespace.GetMembers(sizesName).Any();
            }
            else
            {
                collision = false;
                foreach (ISymbol member in host.GetMembers())
                {
                    if (string.Equals(member.Name, sizesName, StringComparison.Ordinal))
                    {
                        collision = true;
                        break;
                    }
                }
            }

            if (collision)
            {
                return false;
            }

            string accessibility = AccessibilityKeyword(enumType.DeclaredAccessibility);
            if (accessibility == null)
            {
                return false;
            }

            source.Append("// Sized from ").Append(enumType.ToDisplayString()).AppendLine(" by [GenerateTableSizes].");
            if (host == null)
            {
                if (!enumType.ContainingNamespace.IsGlobalNamespace)
                {
                    source.Append("namespace ").AppendLine(enumType.ContainingNamespace.ToDisplayString()).AppendLine("{");
                }

                AppendSizes(source, accessibility, sizesName, slots, flagSpan, "    ");

                if (!enumType.ContainingNamespace.IsGlobalNamespace)
                {
                    source.AppendLine("}");
                }

                return true;
            }

            if (!CommandModelBuilder.TryBuildPartialCompanion(host, out PartialChainLevel[] chain, out string scope))
            {
                return false;
            }

            if (scope != null)
            {
                source.Append("namespace ").AppendLine(scope).AppendLine("{");
            }

            foreach (PartialChainLevel level in chain)
            {
                source.Append("partial ").Append(level.Keyword).Append(' ').AppendLine(level.Name).AppendLine("{");
            }

            AppendSizes(source, accessibility, sizesName, slots, flagSpan, "    ");

            for (int index = chain.Length - 1; 0 <= index; --index)
            {
                source.AppendLine("}");
            }

            if (scope != null)
            {
                source.AppendLine("}");
            }

            return true;
        }

        private static void AppendSizes(StringBuilder source, string accessibility, string sizesName, long slots, long? flagSpan, string indent)
        {
            source.Append(indent).Append(accessibility).Append(" static class ").AppendLine(sizesName).Append(indent).AppendLine("{");
            source.Append(indent).Append("    internal const int Slots = ").Append(slots.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            if (flagSpan != null)
            {
                source.Append(indent).Append("    internal const int FlagSpan = ").Append(flagSpan.Value.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            }

            source.Append(indent).AppendLine("}");
        }

        private static bool TryComputeSizes(INamedTypeSymbol enumType, bool isFlags, out long slots, out long? flagSpan)
        {
            ITypeSymbol underlying = enumType.EnumUnderlyingType;
            if (underlying == null)
            {
                slots = 0L;
                flagSpan = null;
                return false;
            }

            bool unsigned = IsUnsignedUnderlying(underlying.SpecialType);
            long maxSigned = 0L;
            ulong maxUnsigned = 0UL;
            long highestFlagSigned = 0L;
            ulong highestFlagUnsigned = 0UL;
            bool hasMember = false;
            bool hasFlag = false;
            foreach (ISymbol candidate in enumType.GetMembers())
            {
                /*
                   Enum symbols carry implicitly declared members (the
                   synthesized value__ field and the type-named method), which
                   are not enum members and have no constants.
                */
                if (candidate.IsImplicitlyDeclared)
                {
                    continue;
                }

                if (!(candidate is IFieldSymbol field) || !field.HasConstantValue)
                {
                    slots = 0L;
                    flagSpan = null;
                    return false;
                }

                if (unsigned)
                {
                    if (!TryToUInt64(field.ConstantValue, out ulong value))
                    {
                        slots = 0L;
                        flagSpan = null;
                        return false;
                    }

                    if (!hasMember || maxUnsigned < value)
                    {
                        maxUnsigned = value;
                        hasMember = true;
                    }

                    if (isFlags && IsSingleBit(value) && (!hasFlag || highestFlagUnsigned < value))
                    {
                        highestFlagUnsigned = value;
                        hasFlag = true;
                    }
                }
                else
                {
                    if (!TryToInt64(field.ConstantValue, out long value))
                    {
                        slots = 0L;
                        flagSpan = null;
                        return false;
                    }

                    if (!hasMember || maxSigned < value)
                    {
                        maxSigned = value;
                        hasMember = true;
                    }

                    /*
                       Flags rank as bit patterns at the underlying width, so a
                       high-bit member such as int.MinValue keeps the rank its
                       bits hold; a sign-bit highest flag would overflow the
                       int cast when doubled, so it leaves FlagSpan unsized.
                    */
                    if (isFlags)
                    {
                        ulong pattern = BitPattern(value, underlying.SpecialType);
                        if (IsSingleBit(pattern) && (!hasFlag || highestFlagUnsigned < pattern))
                        {
                            highestFlagUnsigned = pattern;
                            highestFlagSigned = value;
                            hasFlag = true;
                        }
                    }
                }
            }

            if (!hasMember)
            {
                slots = 0L;
                flagSpan = null;
                return false;
            }

            long computedSlots;
            if (unsigned)
            {
                if ((uint)int.MaxValue <= maxUnsigned)
                {
                    slots = 0L;
                    flagSpan = null;
                    return false;
                }

                computedSlots = (long)maxUnsigned + 1L;
            }
            else
            {
                if (int.MaxValue <= maxSigned)
                {
                    slots = 0L;
                    flagSpan = null;
                    return false;
                }

                computedSlots = maxSigned + 1L;
            }

            /*
               A slot count is an array size in the consuming code, so a
               negative or otherwise out-of-int value (long.MinValue enum
               floors, for example) leaves the enum unsized instead of
               emitting a constant that cannot compile.
            */
            if (computedSlots < 0L || int.MaxValue < computedSlots)
            {
                slots = 0L;
                flagSpan = null;
                return false;
            }

            slots = computedSlots;
            if (!hasFlag)
            {
                flagSpan = null;
                return true;
            }

            /*
               The span doubles the highest flag exactly as the consuming
               arithmetic does - a signed read casts to int first, so a
               negative flag doubles negative and a wide or sign-bit flag
               leaves the int range; any of those stays unsized rather than
               emitting a constant the runtime expression cannot produce.
            */
            long span;
            if (unsigned)
            {
                ulong doubledPattern = highestFlagUnsigned * 2UL;
                if ((ulong)int.MaxValue < doubledPattern)
                {
                    flagSpan = null;
                    return true;
                }

                span = (long)doubledPattern;
            }
            else
            {
                if (highestFlagSigned < int.MinValue || int.MaxValue < highestFlagSigned)
                {
                    flagSpan = null;
                    return true;
                }

                span = highestFlagSigned * 2L;
                if (span < 0L || int.MaxValue < span)
                {
                    flagSpan = null;
                    return true;
                }
            }

            flagSpan = span;
            return true;
        }

        private static bool IsUnsignedUnderlying(SpecialType specialType)
        {
            return SpecialType.System_Byte == specialType
                || SpecialType.System_UInt16 == specialType
                || SpecialType.System_UInt32 == specialType
                || SpecialType.System_UInt64 == specialType;
        }

        private static bool IsSingleBit(ulong value)
        {
            return 0UL != value && 0UL == (value & (value - 1UL));
        }

        private static ulong BitPattern(long value, SpecialType underlying)
        {
            if (SpecialType.System_SByte == underlying)
            {
                return (byte)(sbyte)value;
            }

            if (SpecialType.System_Int16 == underlying)
            {
                return (ushort)(short)value;
            }

            if (SpecialType.System_Int64 == underlying)
            {
                return unchecked((ulong)value);
            }

            return unchecked((uint)(int)value);
        }

        private static bool TryToUInt64(object constant, out ulong value)
        {
            try
            {
                value = Convert.ToUInt64(constant);
                return true;
            }
            catch (OverflowException)
            {
                value = 0UL;
                return false;
            }
            catch (InvalidCastException)
            {
                value = 0UL;
                return false;
            }
        }

        private static bool TryToInt64(object constant, out long value)
        {
            try
            {
                value = Convert.ToInt64(constant);
                return true;
            }
            catch (OverflowException)
            {
                value = 0L;
                return false;
            }
            catch (InvalidCastException)
            {
                value = 0L;
                return false;
            }
        }

        private static string AccessibilityKeyword(Accessibility accessibility)
        {
            switch (accessibility)
            {
                case Accessibility.Public:
                    return "public";
                case Accessibility.Internal:
                    return "internal";
                case Accessibility.Protected:
                    return "protected";
                case Accessibility.ProtectedOrInternal:
                    return "protected internal";
                case Accessibility.ProtectedAndInternal:
                    return "private protected";
                case Accessibility.Private:
                    return "private";
                default:
                    return null;
            }
        }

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
                return new EnumTableSizesReceiver();
            });
        }

        public void Execute(GeneratorExecutionContext context)
        {
#pragma warning disable RS1035
            if (context.SyntaxReceiver is not EnumTableSizesReceiver receiver)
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
                /* The attribute ships with the runtime; a compilation without it has nothing to size. */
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

            StringBuilder source = new StringBuilder();
            source.AppendLine("// <auto-generated/>");
            int emitted = 0;
            foreach (INamedTypeSymbol enumType in order)
            {
#pragma warning disable RS1035
                context.CancellationToken.ThrowIfCancellationRequested();
#pragma warning restore RS1035
                if (!TryEmit(enumType, enums[enumType], source))
                {
                    continue;
                }

                ++emitted;
            }

            if (emitted == 0)
            {
                return;
            }

#pragma warning disable RS1035
            context.AddSource(GeneratedHintName, source.ToString());
#pragma warning restore RS1035
        }
    }
}
