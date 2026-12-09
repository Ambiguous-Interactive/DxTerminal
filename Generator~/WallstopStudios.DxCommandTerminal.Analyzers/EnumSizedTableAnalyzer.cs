namespace WallstopStudios.DxCommandTerminal.Analyzers
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;
    using Microsoft.CodeAnalysis.Diagnostics;

    /*
        Stale-table enforcement for tables sized from a named enum member (#480):
        an array size or a constant that reads (int)E.Member + 1 covers only the
        members up to Member, and (int)E.Member << 1 on a flags enum covers every
        flag combination only while Member stays the highest flag. A member added
        past the sized one makes the table too short or drops data quietly, the
        exact failure the PR #479 review caught in CommandSyntaxRoleExtensions
        .RoleSlotCount. Only the table-sizing shapes are audited: plain
        arithmetic with an enum read (loop bounds, locals, returns) and << 1 on
        non-flags enums stay allowed, and only a + 1 / << 1 with the sized read
        on the left counts - a literal-first order or another right operand is
        not a table-sized-from-a-member shape. Internal-only gating matches the
        Unity null-pattern analyzer in this assembly: diagnostics fire only for
        this repository's own assemblies, and both distribution layers keep the
        binary out of client packages.
    */
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class EnumSizedTableAnalyzer : DiagnosticAnalyzer
    {
        private const string Category = "Usage";

        private const string RepoAssemblyNamePrefix = "WallstopStudios.DxCommandTerminal";

        private const string FlagsAttributeFullName = "global::System.FlagsAttribute";

        private const string MemberNoun = "member";

        private const string FlagNoun = "flag";

        private static readonly DiagnosticDescriptor StaleTableSizeDescriptor = new DiagnosticDescriptor(
            "DxCmd0006",
            "Enum-sized table misses a member added past the sized one",
            "'{0}' is not the highest {1} of '{2}' ('{3}' is); a member added past '{0}' makes this table too short or drops data",
            Category,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true
        );

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
        {
            get { return ImmutableArray.Create(StaleTableSizeDescriptor); }
        }

        private static void AnalyzeSizingExpression(SyntaxNodeAnalysisContext context)
        {
            if (!IsRepoCompilation(context.Compilation))
            {
                return;
            }

            BinaryExpressionSyntax expression = (BinaryExpressionSyntax)context.Node;
            if (!IsTableSizingContext(expression) || !IsOne(context, expression.Right))
            {
                return;
            }

            IFieldSymbol member = GetEnumMember(context, expression.Left);
            if (member == null)
            {
                return;
            }

            INamedTypeSymbol enumType = member.ContainingType;
            bool shift = SyntaxKind.LeftShiftExpression == expression.Kind();
            if (shift && !HasFlagsAttribute(enumType))
            {
                /* Doubling a non-flags enum read is not one of the audited table shapes. */
                return;
            }

            ITypeSymbol underlying = enumType.EnumUnderlyingType;
            if (underlying == null)
            {
                return;
            }

            /*
               HighestMember walks every member and answers null when any
               constant value is unresolvable, so a null here means the sized
               read stays unjudged rather than compliant.
            */
            IFieldSymbol highest = HighestMember(enumType, shift, underlying);
            if (highest == null)
            {
                return;
            }

            bool unsigned = IsUnsignedUnderlying(underlying.SpecialType);
            bool stale;
            if (shift)
            {
                /* Flags tables judge bit patterns at the underlying width, so a signed high-bit flag ranks as the top flag. */
                if (unsigned)
                {
                    stale = TryToUInt64(member.ConstantValue, out ulong memberBits) && TryToUInt64(highest.ConstantValue, out ulong highestBits) && memberBits != highestBits;
                }
                else
                {
                    stale =
                        TryToBitPattern(member.ConstantValue, underlying, out ulong memberBits)
                        && TryToBitPattern(highest.ConstantValue, underlying, out ulong highestBits)
                        && memberBits != highestBits;
                }
            }
            else if (unsigned)
            {
                stale = TryToUInt64(member.ConstantValue, out ulong memberValue) && memberValue != ValueAsUInt64(highest.ConstantValue);
            }
            else
            {
                stale = TryToInt64(member.ConstantValue, out long memberValue) && memberValue != ValueAsInt64(highest.ConstantValue);
            }

            if (!stale)
            {
                return;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    StaleTableSizeDescriptor,
                    expression.GetLocation(),
                    member.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    shift ? FlagNoun : MemberNoun,
                    enumType.Name,
                    highest.Name
                )
            );
        }

        /*
           The audited contexts are exactly the table shapes: a rank specifier
           size of an array (or stackalloc buffer) creation, and the
           initializer of a const field or local. Parentheses and
           checked/unchecked wrappers are transparent on the way up, so
           unchecked((int)role + 1) in a const initializer still lands here.
           Other declarations and plain expressions never fire, so
           (int)role + 1 arithmetic in loop bounds or non-const locals stays
           allowed.
        */
        private static bool IsTableSizingContext(BinaryExpressionSyntax expression)
        {
            SyntaxNode parent = SkipTransparentWrappers(expression.Parent);
            if (parent is ArrayRankSpecifierSyntax)
            {
                return true;
            }

            if (parent is EqualsValueClauseSyntax valueClause)
            {
                return IsConstDeclarator(valueClause.Parent as VariableDeclaratorSyntax);
            }

            return false;
        }

        private static bool IsConstDeclarator(VariableDeclaratorSyntax declarator)
        {
            if (declarator == null)
            {
                return false;
            }

            if (declarator.Parent is VariableDeclarationSyntax declaration)
            {
                if (declaration.Parent is FieldDeclarationSyntax field)
                {
                    return field.Modifiers.Any(SyntaxKind.ConstKeyword);
                }

                if (declaration.Parent is LocalDeclarationStatementSyntax local)
                {
                    return local.Modifiers.Any(SyntaxKind.ConstKeyword);
                }
            }

            return false;
        }

        private static SyntaxNode SkipTransparentWrappers(SyntaxNode node)
        {
            while (node is ParenthesizedExpressionSyntax || node is CheckedExpressionSyntax)
            {
                node = node.Parent;
            }

            return node;
        }

        private static ExpressionSyntax UnwrapWrappers(ExpressionSyntax expression)
        {
            ExpressionSyntax current = expression;
            while (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
            }

            if (current is CheckedExpressionSyntax checkedExpression)
            {
                current = UnwrapWrappers(checkedExpression.Expression);
            }

            return current;
        }

        /*
           The sized read must be an enum member on the left of the + 1 or
           << 1, either through an explicit int cast ((int)E.Member, the
           shape every current site uses) or as a bare member read that
           converts implicitly. Parentheses and checked/unchecked wrappers
           around the cast or the member read are unwrapped first, so
           ((int)E.Member) + 1 is the same audited shape. A literal-first
           order or a non-int cast never reaches the enum member here.
        */
        private static IFieldSymbol GetEnumMember(SyntaxNodeAnalysisContext context, ExpressionSyntax expression)
        {
            ExpressionSyntax operand = UnwrapWrappers(expression);
            if (operand is CastExpressionSyntax cast)
            {
                if (!IsIntCast(context, cast))
                {
                    return null;
                }

                operand = UnwrapWrappers(cast.Expression);
            }

            SymbolInfo symbolInfo = context.SemanticModel.GetSymbolInfo(operand, context.CancellationToken);
            if (!(symbolInfo.Symbol is IFieldSymbol field))
            {
                return null;
            }

            if (field.ContainingType == null || TypeKind.Enum != field.ContainingType.TypeKind)
            {
                return null;
            }

            return field;
        }

        private static bool IsIntCast(SyntaxNodeAnalysisContext context, CastExpressionSyntax cast)
        {
            ITypeSymbol converted = context.SemanticModel.GetTypeInfo(cast.Type, context.CancellationToken).Type;
            return converted != null && SpecialType.System_Int32 == converted.SpecialType;
        }

        private static bool IsOne(SyntaxNodeAnalysisContext context, ExpressionSyntax expression)
        {
            Optional<object> constant = context.SemanticModel.GetConstantValue(expression, context.CancellationToken);
            return constant.HasValue && constant.Value is int value && 1 == value;
        }

        /*
           The highest member of the enum: every member when judging a + 1
           table (a composite flag above the sized member really would miss
           slots), only single-bit flags when judging a flags << 1 table
           (a composite such as All sits inside the highest flag's doubled
           span). Flags scans rank bit patterns at the enum's underlying
           width, so a signed high-bit flag such as int.MinValue counts as
           the top flag; + 1 scans keep numeric ordering because the table
           indexes the cast value. Duplicate maxima pass on value equality:
           any member holding the highest value covers the same span.
           Constants are compared in the enum's own domain, signed or
           unsigned.
        */
        private static IFieldSymbol HighestMember(INamedTypeSymbol enumType, bool flagsOnly, ITypeSymbol underlying)
        {
            bool unsigned = IsUnsignedUnderlying(underlying.SpecialType);
            IFieldSymbol highest = null;
            ulong highestPattern = 0UL;
            long highestNumeric = 0L;
            foreach (IFieldSymbol field in EnumMemberFields(enumType))
            {
                if (!field.HasConstantValue)
                {
                    return null;
                }

                if (unsigned)
                {
                    if (!TryToUInt64(field.ConstantValue, out ulong value))
                    {
                        return null;
                    }

                    if (flagsOnly && !IsSingleBit(value))
                    {
                        continue;
                    }

                    if (highest == null || highestPattern < value)
                    {
                        highest = field;
                        highestPattern = value;
                    }
                }
                else if (flagsOnly)
                {
                    if (!TryToBitPattern(field.ConstantValue, underlying, out ulong pattern))
                    {
                        return null;
                    }

                    if (!IsSingleBit(pattern))
                    {
                        continue;
                    }

                    if (highest == null || highestPattern < pattern)
                    {
                        highest = field;
                        highestPattern = pattern;
                    }
                }
                else
                {
                    if (!TryToInt64(field.ConstantValue, out long value))
                    {
                        return null;
                    }

                    if (highest == null || highestNumeric < value)
                    {
                        highest = field;
                        highestNumeric = value;
                    }
                }
            }

            return highest;
        }

        private static IEnumerable<IFieldSymbol> EnumMemberFields(INamedTypeSymbol enumType)
        {
            foreach (ISymbol candidate in enumType.GetMembers())
            {
                if (candidate is IFieldSymbol field)
                {
                    yield return field;
                }
            }
        }

        private static bool HasFlagsAttribute(INamedTypeSymbol enumType)
        {
            foreach (AttributeData attribute in enumType.GetAttributes())
            {
                if (string.Equals(attribute.AttributeClass?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), FlagsAttributeFullName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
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

        /*
           Reinterprets a signed enum constant as the unsigned bit pattern at
           the enum's underlying width, so high-bit flags (int.MinValue at 32
           bits, for example) keep the rank their bits actually hold instead
           of sign-extending to a huge or negative ulong.
        */
        private static bool TryToBitPattern(object constant, ITypeSymbol underlying, out ulong pattern)
        {
            if (!TryToInt64(constant, out long value))
            {
                pattern = 0UL;
                return false;
            }

            pattern = BitPattern(value, underlying.SpecialType);
            return true;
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

        private static ulong ValueAsUInt64(object constant)
        {
            return Convert.ToUInt64(constant);
        }

        private static long ValueAsInt64(object constant)
        {
            return Convert.ToInt64(constant);
        }

        /*
           The repo gate accepts the runtime assembly's exact name and the
           dotted names of the repo's other assemblies (Editor, Tests,
           Samples); a consumer name that merely starts with the prefix
           without the dot separator stays outside.
        */
        private static bool IsRepoCompilation(Compilation compilation)
        {
            string assemblyName = compilation.Assembly?.Name;
            if (assemblyName == null)
            {
                return false;
            }

            if (string.Equals(assemblyName, RepoAssemblyNamePrefix, StringComparison.Ordinal))
            {
                return true;
            }

            return assemblyName.StartsWith(RepoAssemblyNamePrefix, StringComparison.Ordinal)
                && RepoAssemblyNamePrefix.Length < assemblyName.Length
                && '.' == assemblyName[RepoAssemblyNamePrefix.Length];
        }

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(AnalyzeSizingExpression, SyntaxKind.AddExpression, SyntaxKind.LeftShiftExpression);
        }
    }
}
