namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Immutable;
    using System.Globalization;
    using System.Text;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /*
        Builds the builder-factory model for a typed [RegisterCommand]
        method (#237 E3c): one configure chain per parameter mirroring the
        [Arg] rules, one arguments.Get<T> expression per parameter, and the
        diagnostics for every shape the builder would reject at definition
        time (surfaced at compile time instead).
    */
    internal static class TypedCommandModelBuilder
    {
        private const string ArgAttributeDisplay = "WallstopStudios.DxCommandTerminal.Attributes.ArgAttribute";

        private const string ContextParameterDisplay = "WallstopStudios.DxCommandTerminal.Backend.CommandExecutionContext";

        private const string ReadOnlyListOfTDisplay = "System.Collections.Generic.IReadOnlyList<T>";

        private const string ListOfTDisplay = "System.Collections.Generic.List<T>";

        private const string ParseChoiceHelper = "global::WallstopStudios.DxCommandTerminal.Backend.CommandArg.ParseChoice";

        internal static readonly DiagnosticDescriptor TypedArgCounts = new(
            "DxCmd1001",
            "Typed command argument counts come from the signature",
            "RegisterCommand MinArgCount/MaxArgCount is not valid on typed method '{0}'; remove them (a default value makes an argument optional, a trailing array takes the rest)",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        internal static readonly DiagnosticDescriptor TypedSignature = new(
            "DxCmd1002",
            "Typed command methods must be void, by-value, and array-free except for a trailing array",
            "Typed command method '{0}' {1}",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        internal static readonly DiagnosticDescriptor TypedArgumentRule = new(
            "DxCmd1003",
            "[Arg] rules must fit their parameter",
            "{0}",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        internal static readonly DiagnosticDescriptor ChoicesFromMember = new(
            "DxCmd1004",
            "ChoicesFrom must name a static list member with the parameter's element type",
            "{0}",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        internal static readonly DiagnosticDescriptor ContextParameterShape = new(
            "DxCmd1005",
            "The CommandExecutionContext parameter must be first and optional",
            "Typed command method '{0}': {1}",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        internal static readonly DiagnosticDescriptor TypedHolderNotNameable = new(
            "DxCmd1006",
            "A typed command must be nameable from generated code",
            "Typed command method '{0}' must be public, internal, or in a partial holder so the generated builder factory can name it",
            "Usage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

        /*
            True when the attributed method should take the typed path: any
            static void signature whose parameters are not exactly one
            CommandArg[] array. One CommandArg[] parameter keeps the legacy
            path, and so does the emission for shapes the typed build
            rejects (reported as compile errors with the legacy registration
            fallback kept for stale-runtime compilations). A CommandArg
            array of any rank or by-ref spelling stays in the legacy family:
            it reads as a botched legacy command, so it keeps the legacy
            invalid-signature diagnostic at registration.
         */
        public static bool IsTypedSignature(IMethodSymbol method, ITypeSymbol commandArgumentType)
        {
            ImmutableArray<IParameterSymbol> parameters = method.Parameters;
            if (parameters.Length != 1)
            {
                return true;
            }

            return !IsCommandArgArrayFamily(parameters[0].Type, commandArgumentType);
        }

        /*
            Fills the typed model (parameter chains and getter expressions)
            or reports why the method cannot take the typed path. Returns
            false when a diagnostic was reported; the caller then falls back
            to the invalid-signature emission, which keeps every later gate
            (nameability, holder tables) on the legacy path.
        */
        public static bool TryBuild(IMethodSymbol method, MethodDeclarationSyntax methodDeclaration, CommandModel model, Action<Diagnostic> reportDiagnostic)
        {
            List<Diagnostic> diagnostics = new List<Diagnostic>();
            bool ok = TryBuildCore(method, methodDeclaration, model, diagnostics);
            foreach (Diagnostic diagnostic in diagnostics)
            {
                reportDiagnostic(diagnostic);
            }

            return ok;
        }

        private static bool IsCommandArgArrayFamily(ITypeSymbol type, ITypeSymbol commandArgumentType)
        {
            while (type is IArrayTypeSymbol arrayType)
            {
                if (commandArgumentType != null && SymbolEqualityComparer.Default.Equals(arrayType.ElementType, commandArgumentType))
                {
                    return true;
                }

                if (string.Equals(arrayType.ElementType.ToDisplayString(), CommandCatalogGenerator.ArgumentMetadataName, StringComparison.Ordinal))
                {
                    return true;
                }

                type = arrayType.ElementType;
            }

            return false;
        }

        private static Location GetParameterLocation(IParameterSymbol parameter, Location fallback)
        {
            foreach (Location location in parameter.Locations)
            {
                return location;
            }

            return fallback;
        }

        private static bool TryBuildCore(IMethodSymbol method, MethodDeclarationSyntax methodDeclaration, CommandModel model, List<Diagnostic> diagnostics)
        {
            string methodDisplay = method.Name;
            Location methodLocation = methodDeclaration.GetLocation();

            if (!method.ReturnsVoid)
            {
                diagnostics.Add(Diagnostic.Create(TypedSignature, methodLocation, methodDisplay, "must return void; the shell dispatches commands without a result"));
                return false;
            }

            /*
                A generic method cannot infer its type arguments from the
                emitted bridge call, and an open generic holder cannot be
                named by generated code; both close the door on every
                emission form, so they report before any parameter work.
             */
            if (method.IsGenericMethod || model.ContainingTypeIsUnbound)
            {
                diagnostics.Add(
                    Diagnostic.Create(TypedSignature, methodLocation, methodDisplay, "must not be generic; the generated builder factory cannot name an open generic definition")
                );
                return false;
            }

            ImmutableArray<IParameterSymbol> parameters = method.Parameters;
            List<TypedParameterModel> typedParameters = new List<TypedParameterModel>(parameters.Length);
            int firstUserParameter = 0;
            if (0 < parameters.Length && IsContextParameter(parameters[0].Type))
            {
                if (parameters[0].RefKind != RefKind.None)
                {
                    diagnostics.Add(Diagnostic.Create(TypedSignature, methodLocation, methodDisplay, "must not declare the context parameter by reference"));
                    return false;
                }

                ParameterSyntax contextSyntax = methodDeclaration.ParameterList.Parameters[0];
                if (contextSyntax.Default == null)
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            ContextParameterShape,
                            contextSyntax.GetLocation(),
                            methodDisplay,
                            "the CommandExecutionContext parameter must declare a default (= default) so it is injected, not parsed"
                        )
                    );
                    return false;
                }

                if (HasArgAttribute(parameters[0]))
                {
                    diagnostics.Add(
                        Diagnostic.Create(TypedArgumentRule, contextSyntax.GetLocation(), "[Arg] rules do not apply to the injected CommandExecutionContext parameter")
                    );
                    return false;
                }

                typedParameters.Add(new TypedParameterModel { GetterExpression = "context", IsContext = true });
                firstUserParameter = 1;
            }

            for (int i = firstUserParameter; i < parameters.Length; i++)
            {
                IParameterSymbol parameter = parameters[i];
                ParameterSyntax parameterSyntax = methodDeclaration.ParameterList.Parameters[i];
                if (parameter.RefKind != RefKind.None)
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            TypedSignature,
                            GetParameterLocation(parameter, methodLocation),
                            methodDisplay,
                            $"must not declare '{parameter.Name}' by reference ({parameter.RefKind} parameters cannot be command arguments)"
                        )
                    );
                    return false;
                }

                if (IsContextParameter(parameter.Type))
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            ContextParameterShape,
                            GetParameterLocation(parameter, methodLocation),
                            methodDisplay,
                            $"only the first parameter may be CommandExecutionContext; '{parameter.Name}' would be parsed as a command argument"
                        )
                    );
                    return false;
                }

                if (!IsAddressable(parameter.Type))
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            TypedSignature,
                            GetParameterLocation(parameter, methodLocation),
                            methodDisplay,
                            $"cannot address '{parameter.Name}'s type ({parameter.Type.ToDisplayString()}) in generated code"
                        )
                    );
                    return false;
                }

                if (IsCommandArgArrayFamily(parameter.Type, null))
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            TypedSignature,
                            GetParameterLocation(parameter, methodLocation),
                            methodDisplay,
                            $"must keep CommandArg-array methods untyped ('{parameter.Name}'); a method with one CommandArg[] parameter keeps the legacy path"
                        )
                    );
                    return false;
                }

                bool isRemaining = i == parameters.Length - 1 && parameter.Type is IArrayTypeSymbol { Rank: 1 };
                if (i == parameters.Length - 1 && parameter.Type is IArrayTypeSymbol { Rank: not 1 })
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            TypedSignature,
                            GetParameterLocation(parameter, methodLocation),
                            methodDisplay,
                            $"must use a one-dimensional array for the trailing parameter ('{parameter.Name}' is {parameter.Type.ToDisplayString()})"
                        )
                    );
                    return false;
                }

                if (isRemaining)
                {
                    if (parameterSyntax.Default != null)
                    {
                        diagnostics.Add(
                            Diagnostic.Create(
                                TypedSignature,
                                GetParameterLocation(parameter, methodLocation),
                                methodDisplay,
                                $"must not give the trailing array '{parameter.Name}' a default; an invocation without trailing tokens reads as an empty array"
                            )
                        );
                        return false;
                    }
                }
                else if (parameter.Type is IArrayTypeSymbol)
                {
                    diagnostics.Add(
                        Diagnostic.Create(
                            TypedSignature,
                            GetParameterLocation(parameter, methodLocation),
                            methodDisplay,
                            $"must only use an array for the trailing parameter ('{parameter.Name}' would swallow every later argument)"
                        )
                    );
                    return false;
                }

                ITypeSymbol elementType = isRemaining ? ((IArrayTypeSymbol)parameter.Type).ElementType : parameter.Type;
                TypedParameterModel typed = BuildParameter(method, parameter, parameterSyntax, isRemaining, elementType, diagnostics, model);
                if (typed == null)
                {
                    return false;
                }

                typedParameters.Add(typed);
            }

            model.IsTyped = true;
            model.TypedParameters = typedParameters.ToArray();
            return true;
        }

        private static TypedParameterModel BuildParameter(
            IMethodSymbol method,
            IParameterSymbol parameter,
            ParameterSyntax parameterSyntax,
            bool isRemaining,
            ITypeSymbol elementType,
            List<Diagnostic> diagnostics,
            CommandModel model
        )
        {
            string parameterName = parameter.Name;
            string typeDisplay = elementType.ToDisplayString(CatalogEmitter.FullyQualified);

            AttributeData argAttribute = null;
            foreach (AttributeData attributeData in parameter.GetAttributes())
            {
                if (string.Equals(attributeData.AttributeClass?.ToDisplayString(), ArgAttributeDisplay, StringComparison.Ordinal))
                {
                    argAttribute = attributeData;
                    break;
                }
            }

            object minConstant = null;
            object maxConstant = null;
            bool hasMin = false;
            bool hasMax = false;
            string[] choiceTexts = null;
            string choicesFrom = null;
            string help = null;
            if (argAttribute != null)
            {
                foreach (KeyValuePair<string, TypedConstant> namedArgument in argAttribute.NamedArguments)
                {
                    switch (namedArgument.Key)
                    {
                        case "Min":
                        case "Max":
                        case "ChoicesFrom":
                        case "Help":
                            /*
                                Scalar settings read TypedConstant.Value,
                                which throws on composite constants (an
                                array-typed Min is legal C# because the
                                property is object); the diagnostic keeps the
                                generator alive.
                             */
                            if (!namedArgument.Value.IsNull && namedArgument.Value.Kind != TypedConstantKind.Primitive)
                            {
                                diagnostics.Add(
                                    Diagnostic.Create(
                                        TypedArgumentRule,
                                        parameterSyntax.GetLocation(),
                                        $"[Arg] {namedArgument.Key} on '{parameterName}' must be a compile-time constant"
                                    )
                                );
                                return null;
                            }

                            break;
                    }

                    switch (namedArgument.Key)
                    {
                        case "Min":
                            minConstant = namedArgument.Value.Value;
                            hasMin = true;
                            break;
                        case "Max":
                            maxConstant = namedArgument.Value.Value;
                            hasMax = true;
                            break;
                        case "Choices":
                            choiceTexts = UnwrapStringArray(namedArgument.Value);
                            break;
                        case "ChoicesFrom":
                            choicesFrom = namedArgument.Value.Value as string;
                            break;
                        case "Help":
                            help = namedArgument.Value.Value as string;
                            break;
                    }
                }

                if (hasMin != hasMax)
                {
                    diagnostics.Add(
                        Diagnostic.Create(TypedArgumentRule, parameterSyntax.GetLocation(), $"[Arg] on '{parameterName}' needs both Min and Max (or neither) to declare a range")
                    );
                    return null;
                }

                if (choiceTexts != null && choicesFrom != null)
                {
                    diagnostics.Add(Diagnostic.Create(TypedArgumentRule, parameterSyntax.GetLocation(), $"[Arg] on '{parameterName}' cannot set both Choices and ChoicesFrom"));
                    return null;
                }
            }

            StringBuilder chain = new StringBuilder("spec");
            bool factoryNeedsHolderScope = false;
            if (parameterSyntax.Default != null)
            {
                if (!TryFormatDefaultValue(parameter, parameterSyntax, typeDisplay, diagnostics, out string defaultExpression))
                {
                    return null;
                }

                chain.Append(".Default(").Append(defaultExpression).Append(')');
            }
            else if (!(isRemaining && parameter.IsParams))
            {
                /*
                    `params` spells zero-or-more tokens, which is the builder's
                    optional remaining argument (an invocation without
                    trailing tokens reads as an empty array); the bare spec is
                    already optional, so only non-params parameters need
                    Required.
                 */
                chain.Append(".Required()");
            }

            if (hasMin)
            {
                if (!TryBuildRange(parameter, parameterSyntax, elementType, minConstant, maxConstant, diagnostics, out string range))
                {
                    return null;
                }

                chain.Append(range);
            }

            if (choiceTexts != null)
            {
                if (!TryBuildStaticChoices(parameterSyntax, parameterName, elementType, choiceTexts, diagnostics))
                {
                    return null;
                }

                chain.Append(".Choices(");
                bool first = true;
                foreach (string choiceText in choiceTexts)
                {
                    if (!first)
                    {
                        chain.Append(", ");
                    }

                    string literal = SymbolDisplay.FormatLiteral(choiceText, quote: true);
                    if (elementType.SpecialType == SpecialType.System_String)
                    {
                        chain.Append(literal);
                    }
                    else
                    {
                        chain.Append(ParseChoiceHelper).Append('<').Append(typeDisplay).Append(">(").Append(literal).Append(", \"").Append(parameterName).Append("\")");
                    }

                    first = false;
                }

                chain.Append(')');
            }
            else if (choicesFrom != null)
            {
                if (!TryBuildDynamicChoices(method, parameterSyntax, elementType, choicesFrom, diagnostics, out string providerExpression, out bool memberNeedsHolderScope))
                {
                    return null;
                }

                factoryNeedsHolderScope |= memberNeedsHolderScope;
                chain.Append(".Choices(static _ => ").Append(providerExpression).Append(')');
            }
            else if (elementType.SpecialType == SpecialType.System_Boolean)
            {
                chain.Append(".BoolChoices()");
            }
            else if (elementType is INamedTypeSymbol namedElement && namedElement.TypeKind == TypeKind.Enum)
            {
                chain.Append(".EnumChoices()");
            }

            if (help != null)
            {
                chain.Append(".Describe(").Append(SymbolDisplay.FormatLiteral(help, quote: true)).Append(')');
            }

            if (factoryNeedsHolderScope)
            {
                model.TypedFactoryNeedsHolderScope = true;
            }

            return new TypedParameterModel
            {
                ArgumentName = parameterName,
                TypeDisplay = typeDisplay,
                IsRemaining = isRemaining,
                ConfigureChain = chain.ToString(),
                GetterExpression = isRemaining ? $"arguments.Get<{typeDisplay}[]>(\"{parameterName}\")" : $"arguments.Get<{typeDisplay}>(\"{parameterName}\")",
            };
        }

        private static bool TryBuildRange(
            IParameterSymbol parameter,
            ParameterSyntax parameterSyntax,
            ITypeSymbol elementType,
            object min,
            object max,
            List<Diagnostic> diagnostics,
            out string range
        )
        {
            string parameterName = parameter.Name;
            if (!TryFormatNumericConstant(min, out string minText, out _) || !TryFormatNumericConstant(max, out string maxText, out _))
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        TypedArgumentRule,
                        parameterSyntax.GetLocation(),
                        $"[Arg(Min, Max)] on '{parameterName}' needs numeric bounds; a bound must be a constant of the parameter's own numeric type"
                    )
                );
                range = null;
                return false;
            }

            SpecialType minType = GetNumericSpecialType(min);
            SpecialType maxType = GetNumericSpecialType(max);
            if (minType == SpecialType.None || maxType == SpecialType.None)
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        TypedArgumentRule,
                        parameterSyntax.GetLocation(),
                        $"[Arg(Min, Max)] on '{parameterName}' needs numeric bounds; string and other non-numeric constants cannot bound a range"
                    )
                );
                range = null;
                return false;
            }

            bool matchesParameter = minType == maxType && (elementType.SpecialType == minType || MatchesEnumUnderlying(elementType, minType));
            if (!matchesParameter)
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        TypedArgumentRule,
                        parameterSyntax.GetLocation(),
                        $"[Arg(Min = {minText}, Max = {maxText})] on '{parameterName}' ({elementType.ToDisplayString()}) needs bounds of the parameter's own numeric type"
                    )
                );
                range = null;
                return false;
            }

            if (elementType is INamedTypeSymbol namedElement && namedElement.TypeKind == TypeKind.Enum)
            {
                string enumDisplay = namedElement.ToDisplayString(CatalogEmitter.FullyQualified);
                range = $".Range(({enumDisplay})({minText}), ({enumDisplay})({maxText}))";
                return true;
            }

            range = $".Range({minText}, {maxText})";
            return true;
        }

        private static bool TryBuildStaticChoices(
            ParameterSyntax parameterSyntax,
            string parameterName,
            ITypeSymbol elementType,
            string[] choiceTexts,
            List<Diagnostic> diagnostics
        )
        {
            if (choiceTexts.Length == 0)
            {
                diagnostics.Add(Diagnostic.Create(TypedArgumentRule, parameterSyntax.GetLocation(), $"[Arg(Choices)] on '{parameterName}' needs at least one choice"));
                return false;
            }

            foreach (string choiceText in choiceTexts)
            {
                if (choiceText == null)
                {
                    diagnostics.Add(Diagnostic.Create(TypedArgumentRule, parameterSyntax.GetLocation(), $"[Arg(Choices)] on '{parameterName}' must not contain null entries"));
                    return false;
                }
            }

            return true;
        }

        private static bool TryBuildDynamicChoices(
            IMethodSymbol method,
            ParameterSyntax parameterSyntax,
            ITypeSymbol elementType,
            string memberName,
            List<Diagnostic> diagnostics,
            out string providerExpression,
            out bool memberNeedsHolderScope
        )
        {
            string parameterName = parameterSyntax.Identifier.ValueText;
            if (string.IsNullOrEmpty(memberName))
            {
                diagnostics.Add(
                    Diagnostic.Create(ChoicesFromMember, parameterSyntax.GetLocation(), $"[Arg(ChoicesFrom)] on '{parameterName}' needs a member name (spell it with nameof)")
                );
                providerExpression = null;
                memberNeedsHolderScope = false;
                return false;
            }

            string expression = null;
            string shapeError = null;
            ISymbol resolvedMember = null;
            string holderDisplay = method.ContainingType.ToDisplayString(CatalogEmitter.FullyQualified);
            for (INamedTypeSymbol current = method.ContainingType; current != null; current = current.BaseType)
            {
                foreach (ISymbol member in current.GetMembers(memberName))
                {
                    if (member is IPropertySymbol property && property.IsStatic && IsListShape(property.Type, elementType))
                    {
                        expression = holderDisplay + "." + EscapeIdentifier(member.Name);
                        resolvedMember = property;
                        break;
                    }

                    if (member is IFieldSymbol field && field.IsStatic && IsListShape(field.Type, elementType))
                    {
                        expression = holderDisplay + "." + EscapeIdentifier(member.Name);
                        resolvedMember = field;
                        break;
                    }

                    if (
                        member is IMethodSymbol candidate
                        && candidate.IsStatic
                        && candidate.Parameters.Length == 0
                        && !candidate.IsGenericMethod
                        && IsListShape(candidate.ReturnType, elementType)
                    )
                    {
                        expression = holderDisplay + "." + EscapeIdentifier(member.Name) + "()";
                        resolvedMember = candidate;
                        break;
                    }

                    if (shapeError == null)
                    {
                        shapeError = DescribeShapeMismatch(member);
                    }
                }

                if (expression != null)
                {
                    break;
                }
            }

            if (expression == null)
            {
                string typeDisplay = elementType.ToDisplayString();
                string expectation =
                    $"[Arg(ChoicesFrom = nameof({memberName}))] on '{parameterName}': {method.ContainingType.Name}.{memberName} must be a static property, field, "
                    + $"or parameterless method returning {typeDisplay}[], List<{typeDisplay}>, or IReadOnlyList<{typeDisplay}>";
                if (shapeError != null)
                {
                    expectation += $" ({shapeError})";
                }

                diagnostics.Add(Diagnostic.Create(ChoicesFromMember, parameterSyntax.GetLocation(), expectation));
                providerExpression = null;
                memberNeedsHolderScope = false;
                return false;
            }

            providerExpression = expression;
            memberNeedsHolderScope = !IsCatalogAccessible(resolvedMember.DeclaredAccessibility);
            return true;
        }

        private static bool IsCatalogAccessible(Accessibility accessibility)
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

        private static string DescribeShapeMismatch(ISymbol member)
        {
            return member switch
            {
                IPropertySymbol property => $"'{member.Name}' is a {(property.IsStatic ? "static" : "instance")} property",
                IFieldSymbol field => $"'{member.Name}' is a {(field.IsStatic ? "static" : "instance")} field",
                IMethodSymbol candidate => $"'{member.Name}' is a method with {candidate.Parameters.Length} parameter(s)",
                _ => $"'{member.Name}' is neither a property, field, nor method",
            };
        }

        private static bool IsListShape(ITypeSymbol type, ITypeSymbol elementType)
        {
            if (type is IArrayTypeSymbol arrayType && arrayType.Rank == 1 && SymbolEqualityComparer.Default.Equals(arrayType.ElementType, elementType))
            {
                return true;
            }

            if (type is INamedTypeSymbol namedType && namedType.IsGenericType && namedType.TypeArguments.Length == 1)
            {
                bool elementMatches = SymbolEqualityComparer.Default.Equals(namedType.TypeArguments[0], elementType);
                string original = namedType.OriginalDefinition.ToDisplayString();
                return elementMatches
                    && (string.Equals(original, ReadOnlyListOfTDisplay, StringComparison.Ordinal) || string.Equals(original, ListOfTDisplay, StringComparison.Ordinal));
            }

            return false;
        }

        private static bool TryFormatDefaultValue(
            IParameterSymbol parameter,
            ParameterSyntax parameterSyntax,
            string typeDisplay,
            List<Diagnostic> diagnostics,
            out string defaultExpression
        )
        {
            object value = parameter.ExplicitDefaultValue;
            if (value == null)
            {
                /*
                    `= null` on reference types and `= default` on value types
                    both report null; the target-typed default keeps either
                    spelling's meaning.
                 */
                defaultExpression = "default(" + typeDisplay + ")";
                return true;
            }

            if (value is Enum)
            {
                /*
                    The numeric cast round-trips every underlying type and
                    stays independent of member names.
                 */
                defaultExpression = "(" + typeDisplay + ")(" + Enum.Format(value.GetType(), value, "D") + ")";
                return true;
            }

            /*
                Roslyn hands enum-typed defaults back as their underlying
                numeric value; the cast keeps the emitted literal in the
                parameter's own type.
             */
            bool parameterIsEnum = parameter.Type is INamedTypeSymbol namedType && namedType.TypeKind == TypeKind.Enum;
            if (parameterIsEnum && value is IFormattable)
            {
                defaultExpression = "(" + typeDisplay + ")(" + Convert.ToString(value, CultureInfo.InvariantCulture) + ")";
                return true;
            }

            if (!TryFormatConstant(value, out string constantText, out string error))
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        TypedArgumentRule,
                        parameterSyntax.GetLocation(),
                        $"the default for '{parameter.Name}' ({error}) is not representable in generated code; use a literal default"
                    )
                );
                defaultExpression = null;
                return false;
            }

            defaultExpression = constantText;
            return true;
        }

        /*
            Formats a boxed constant as a literal the generated file can
            compile without the consumer's namespace in scope. Enum values
            use the numeric cast so the emission stays independent of member
            names; non-finite floats have no legal literal and are rejected.
         */
        private static bool TryFormatConstant(object value, out string text, out string error)
        {
            switch (value)
            {
                case string s:
                    text = SymbolDisplay.FormatLiteral(s, quote: true);
                    error = null;
                    return true;
                case bool b:
                    text = b ? "true" : "false";
                    error = null;
                    return true;
                case char c:
                    text = SymbolDisplay.FormatLiteral(c, quote: true);
                    error = null;
                    return true;
                case Type _:
                    text = null;
                    error = "a System.Type constant";
                    return false;
            }

            Type type = value.GetType();
            if (type.IsEnum)
            {
                text = "(" + Enum.Format(type, value, "D") + ")";
                error = null;
                return true;
            }

            switch (Convert.GetTypeCode(value))
            {
                case TypeCode.Byte:
                case TypeCode.SByte:
                case TypeCode.Int16:
                case TypeCode.Int32:
                case TypeCode.Int64:
                    text = Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                    error = null;
                    return true;
                case TypeCode.UInt16:
                case TypeCode.UInt32:
                {
                    uint numeric = Convert.ToUInt32(value, CultureInfo.InvariantCulture);
                    text = numeric.ToString(CultureInfo.InvariantCulture) + (numeric <= int.MaxValue ? string.Empty : "u");
                    error = null;
                    return true;
                }
                case TypeCode.UInt64:
                {
                    ulong numeric = Convert.ToUInt64(value, CultureInfo.InvariantCulture);
                    text = numeric.ToString(CultureInfo.InvariantCulture) + (numeric <= long.MaxValue ? string.Empty : "UL");
                    error = null;
                    return true;
                }
                case TypeCode.Single:
                {
                    if (!IsFinite((float)value))
                    {
                        text = null;
                        error = "a non-finite float";
                        return false;
                    }

                    text = ((float)value).ToString("R", CultureInfo.InvariantCulture) + "f";
                    error = null;
                    return true;
                }
                case TypeCode.Double:
                {
                    if (!IsFinite((double)value))
                    {
                        text = null;
                        error = "a non-finite double";
                        return false;
                    }

                    text = ((double)value).ToString("R", CultureInfo.InvariantCulture);
                    error = null;
                    return true;
                }
                case TypeCode.Decimal:
                    text = ((decimal)value).ToString(CultureInfo.InvariantCulture) + "m";
                    error = null;
                    return true;
                default:
                    text = null;
                    error = "an unsupported constant type (" + type.Name + ")";
                    return false;
            }
        }

        private static bool TryFormatNumericConstant(object value, out string text, out string error)
        {
            if (value is Enum)
            {
                // Range bounds are numerics; an enum constant here means the [Arg] was written on the wrong parameter.
                text = null;
                error = "an enum constant";
                return false;
            }

            return TryFormatConstant(value, out text, out error);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string[] UnwrapStringArray(TypedConstant constant)
        {
            if (constant.IsNull || constant.Kind != TypedConstantKind.Array)
            {
                return null;
            }

            string[] texts = new string[constant.Values.Length];
            for (int i = 0; i < constant.Values.Length; i++)
            {
                texts[i] = constant.Values[i].Value as string;
            }

            return texts;
        }

        private static bool HasArgAttribute(IParameterSymbol parameter)
        {
            foreach (AttributeData attributeData in parameter.GetAttributes())
            {
                if (string.Equals(attributeData.AttributeClass?.ToDisplayString(), ArgAttributeDisplay, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static SpecialType GetNumericSpecialType(object value)
        {
            return value switch
            {
                byte _ => SpecialType.System_Byte,
                sbyte _ => SpecialType.System_SByte,
                short _ => SpecialType.System_Int16,
                ushort _ => SpecialType.System_UInt16,
                int _ => SpecialType.System_Int32,
                uint _ => SpecialType.System_UInt32,
                long _ => SpecialType.System_Int64,
                ulong _ => SpecialType.System_UInt64,
                float _ => SpecialType.System_Single,
                double _ => SpecialType.System_Double,
                _ => SpecialType.None,
            };
        }

        private static bool MatchesEnumUnderlying(ITypeSymbol type, SpecialType specialType)
        {
            if (type is not INamedTypeSymbol enumType || enumType.TypeKind != TypeKind.Enum)
            {
                return false;
            }

            return enumType.EnumUnderlyingType != null && enumType.EnumUnderlyingType.SpecialType == specialType;
        }

        private static bool IsContextParameter(ITypeSymbol type)
        {
            return string.Equals(type.ToDisplayString(), ContextParameterDisplay, StringComparison.Ordinal);
        }

        private static bool IsAddressable(ITypeSymbol type)
        {
            switch (type.TypeKind)
            {
                case TypeKind.Dynamic:
                case TypeKind.Error:
                case TypeKind.TypeParameter:
                case TypeKind.FunctionPointer:
                case TypeKind.Pointer:
                    return false;
            }

            if (type is IArrayTypeSymbol arrayType)
            {
                return IsAddressable(arrayType.ElementType);
            }

            if (type is INamedTypeSymbol namedType)
            {
                if (0 < namedType.TypeParameters.Length && namedType.TypeArguments.Length == 0)
                {
                    return false;
                }

                foreach (ITypeSymbol typeArgument in namedType.TypeArguments)
                {
                    if (!IsAddressable(typeArgument))
                    {
                        return false;
                    }
                }

                return true;
            }

            return true;
        }

        private static string EscapeIdentifier(string identifier)
        {
            if (SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None)
            {
                return "@" + identifier;
            }

            return identifier;
        }
    }

    /// <summary>
    ///     One typed method parameter as the emitter needs it: the builder
    ///     type and argument name, the configure chain (spec => expression
    ///     body), and the bridged getter that reads the parsed value.
    /// </summary>
    internal sealed class TypedParameterModel
    {
        public string ArgumentName;
        public string TypeDisplay;
        public bool IsContext;
        public bool IsRemaining;
        public string ConfigureChain;
        public string GetterExpression;
    }
}
