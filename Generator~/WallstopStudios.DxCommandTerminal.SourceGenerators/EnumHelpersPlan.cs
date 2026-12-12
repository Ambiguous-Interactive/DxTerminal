namespace WallstopStudios.DxCommandTerminal.SourceGenerators
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using Microsoft.CodeAnalysis;
    using Microsoft.CodeAnalysis.CSharp;
    using Microsoft.CodeAnalysis.CSharp.Syntax;

    /*
        One attributed enum resolves to one EnumHelpersPlan: the compiler-checked
        facts every emitted member needs. The plan is where the safety rules live -
        accessibility is the intersection across the enum and every containing type,
        aliased values are ranked out of the keyed name tables so the runtime keeps
        owning which name ToString reports for them, and the lookup shape (array
        window, switch, or dictionary) is chosen from the declared values so gaps
        and negative members land on the same fast paths as dense enums.
    */
    internal sealed class EnumHelpersPlan
    {
        /*
            A name window costs one string slot per value in the window; past this
            width the window would waste memory on sparse enums, so they fall to the
            switch or dictionary shapes.
        */
        public const int MaximumWindowLength = 256;

        /* Below this member count a numeric switch beats every table it replaces. */
        public const int MaximumSwitchEntries = 16;

        public readonly INamedTypeSymbol EnumType;

        public readonly string ExternAlias;

        public readonly string EnumTypeName;

        public readonly string NamespaceName;

        public readonly string ClassName;

        public readonly string HintName;

        public readonly string Accessibility;

        /* The unsigned keyword the underlying type casts through: sbyte and int32 both rank as patterns through uint's sibling keywords. */
        public readonly string UnsignedCastType;

        public readonly bool IsSigned;

        public readonly bool IsFlags;

        public readonly bool GenerateFlagExtension;

        /*
            One entry per distinct declared value, ascending in the enum's own
            ordering; the name and display name are the first-declared member's.
            Dense tables (Values, Names, ToIndex, FromIndex) read this list.
        */
        public readonly EnumHelpersEntry[] Entries;

        /*
            Entries whose value no other member repeats. Keyed lookups (GetName,
            IsDefined tables, name shapes) read this list; an aliased value keeps
            out of it so generated code never has to guess which alias the runtime
            would name.
        */
        public readonly EnumHelpersEntry[] LookupEntries;

        /*
            Every declared member in Enum.GetNames order, alias names included:
            the parse tables read this list so an aliased name parses to its
            shared value, exactly like Enum.TryParse does.
        */
        public readonly EnumHelpersEntry[] ParseEntries;

        public readonly bool HasAliases;

        public readonly bool HasDisplayTable;

        /* Highest declared value plus one, in the (int)member + 1 sizing shape; null when it cannot compile as an int constant. */
        public readonly long? Slots;

        /* The highest single-bit flag doubled, the (int)member << 1 sizing shape; null when not flags or the doubling leaves the int range. */
        public readonly long? FlagSpan;

        public readonly bool UseWindow;

        public readonly bool UseSwitch;

        /* The converted key that maps to window slot zero. */
        public readonly ulong WindowMinimum;

        public readonly int WindowLength;

        private EnumHelpersPlan(
            INamedTypeSymbol enumType,
            string enumTypeName,
            string externAlias,
            string namespaceName,
            string className,
            string hintName,
            string accessibility,
            string unsignedCastType,
            bool isSigned,
            bool isFlags,
            bool generateFlagExtension,
            EnumHelpersEntry[] entries,
            EnumHelpersEntry[] lookupEntries,
            EnumHelpersEntry[] parseEntries,
            bool hasAliases,
            bool hasDisplayTable,
            long? slots,
            long? flagSpan,
            bool useWindow,
            bool useSwitch,
            ulong windowMinimum,
            int windowLength
        )
        {
            EnumType = enumType;
            EnumTypeName = enumTypeName;
            ExternAlias = externAlias;
            NamespaceName = namespaceName;
            ClassName = className;
            HintName = hintName;
            Accessibility = accessibility;
            UnsignedCastType = unsignedCastType;
            IsSigned = isSigned;
            IsFlags = isFlags;
            GenerateFlagExtension = generateFlagExtension;
            Entries = entries;
            LookupEntries = lookupEntries;
            ParseEntries = parseEntries;
            HasAliases = hasAliases;
            HasDisplayTable = hasDisplayTable;
            Slots = slots;
            FlagSpan = flagSpan;
            UseWindow = useWindow;
            UseSwitch = useSwitch;
            WindowMinimum = windowMinimum;
            WindowLength = windowLength;
        }

        public static EnumHelpersPlan TryCreate(
            INamedTypeSymbol enumType,
            bool isFlags,
            bool generateFlagExtension,
            AttributeData request,
            Compilation compilation,
            ISet<string> reservedClassNames,
            out string reason
        )
        {
            if (!TryResolveAccessibility(enumType, request != null, out string accessibility, out reason))
            {
                return null;
            }

            if (IsObsoleteError(enumType))
            {
                reason = "the enum is obsolete with error severity";
                return null;
            }

            if (!TryResolveUnderlying(enumType.EnumUnderlyingType, out string unsignedCastType, out bool isSigned))
            {
                reason = "the underlying type is not one of the eight integral types";
                return null;
            }

            EnumHelpersEntry[] entries;
            EnumHelpersEntry[] lookupEntries;
            EnumHelpersEntry[] parseEntries;
            bool hasAliases;
            bool hasDisplayTable;
            if (!TryCollectEntries(enumType, isSigned, out entries, out lookupEntries, out parseEntries, out hasAliases, out hasDisplayTable, out reason))
            {
                return null;
            }

            string enumTypeName = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string externAlias = null;
            if (request != null && !TryBindRequest(compilation, request, enumType, ref enumTypeName, out externAlias))
            {
                reason = "the qualified enum name cannot bind to the requested type in generated code";
                return null;
            }

            string namespaceName = enumType.ContainingNamespace.IsGlobalNamespace ? null : enumType.ContainingNamespace.ToDisplayString();
            string className = ResolveClassName(enumType, namespaceName, compilation, reservedClassNames);
            if (className == null)
            {
                reason = "every candidate class name is taken";
                return null;
            }

            long? slots;
            long? flagSpan;
            ComputeSizes(entries, isFlags, isSigned, enumType.EnumUnderlyingType.SpecialType, out slots, out flagSpan);

            bool useWindow;
            bool useSwitch;
            ulong windowMinimum;
            int windowLength;
            ChooseShape(lookupEntries, isFlags, isSigned, out useWindow, out useSwitch, out windowMinimum, out windowLength);

            reason = null;
            return new EnumHelpersPlan(
                enumType,
                enumTypeName,
                externAlias,
                namespaceName,
                className,
                BuildHintName(enumTypeName),
                accessibility,
                unsignedCastType,
                isSigned,
                isFlags,
                generateFlagExtension,
                entries,
                lookupEntries,
                parseEntries,
                hasAliases,
                hasDisplayTable,
                slots,
                flagSpan,
                useWindow,
                useSwitch,
                windowMinimum,
                windowLength
            );
        }

        private static bool TryBindRequest(Compilation compilation, AttributeData request, INamedTypeSymbol target, ref string typeName, out string externAlias)
        {
            SyntaxReference syntax = request.ApplicationSyntaxReference;
            if (syntax == null)
            {
                externAlias = null;
                return false;
            }

            SemanticModel model = compilation.GetSemanticModel(syntax.SyntaxTree);
            if (BindsTo(model, syntax.Span.Start, typeName, target))
            {
                externAlias = null;
                return true;
            }

            // A same-named enum in another assembly can make global:: resolve to the wrong type.
            const string prefix = "global::";
            if (typeName.StartsWith(prefix, StringComparison.Ordinal))
            {
                foreach (ExternAliasDirectiveSyntax directive in syntax.SyntaxTree.GetCompilationUnitRoot().Externs)
                {
                    string alias = directive.Identifier.Text;
                    string candidate = alias + "::" + typeName.Substring(prefix.Length);
                    if (BindsTo(model, syntax.Span.Start, candidate, target))
                    {
                        externAlias = alias;
                        typeName = candidate;
                        return true;
                    }
                }
            }
            externAlias = null;
            return false;
        }

        private static bool BindsTo(SemanticModel model, int position, string name, INamedTypeSymbol target)
        {
            TypeInfo binding = model.GetSpeculativeTypeInfo(position, SyntaxFactory.ParseTypeName(name), SpeculativeBindingOption.BindAsTypeOrNamespace);
            return SymbolEqualityComparer.Default.Equals(binding.Type, target);
        }

        private static bool TryCollectEntries(
            INamedTypeSymbol enumType,
            bool isSigned,
            out EnumHelpersEntry[] entries,
            out EnumHelpersEntry[] lookupEntries,
            out EnumHelpersEntry[] parseEntries,
            out bool hasAliases,
            out bool hasDisplayTable,
            out string reason
        )
        {
            /*
                Members first-declared win the dense tables' names; GetMembers walks
                source order, so the first duplicate value seen owns its entry and the
                later member is recorded as an alias. A member whose constant cannot
                be resolved leaves the whole enum unhelped rather than emitting a
                table with a hole.
            */
            List<EnumHelpersEntry> declared = new List<EnumHelpersEntry>();
            Dictionary<ulong, int> counts = new Dictionary<ulong, int>();
            bool displayTable = false;
            foreach (ISymbol member in enumType.GetMembers())
            {
                if (member.IsImplicitlyDeclared)
                {
                    continue;
                }

                if (!(member is IFieldSymbol field) || !field.HasConstantValue)
                {
                    entries = null;
                    lookupEntries = null;
                    parseEntries = null;
                    hasAliases = false;
                    hasDisplayTable = false;
                    reason = "a member constant cannot be resolved";
                    return false;
                }

                if (!TryConvertKey(field.ConstantValue, isSigned, out ulong key))
                {
                    entries = null;
                    lookupEntries = null;
                    parseEntries = null;
                    hasAliases = false;
                    hasDisplayTable = false;
                    reason = "a member constant cannot be converted to its underlying width";
                    return false;
                }

                string displayName = field.Name;
                foreach (AttributeData attribute in field.GetAttributes())
                {
                    if (
                        attribute.AttributeClass != null
                        && string.Equals(attribute.AttributeClass.ToDisplayString(), "UnityEngine.InspectorNameAttribute", StringComparison.Ordinal)
                        && attribute.ConstructorArguments.Length != 0
                        && attribute.ConstructorArguments[0].Value is string text
                        && text != null
                    )
                    {
                        displayTable = true;
                        displayName = text;
                    }
                }

                declared.Add(new EnumHelpersEntry(key, field.Name, displayName));
                counts[key] = (counts.TryGetValue(key, out int count) ? count : 0) + 1;
            }

            Dictionary<ulong, EnumHelpersEntry> distinct = new Dictionary<ulong, EnumHelpersEntry>();
            List<EnumHelpersEntry> lookups = new List<EnumHelpersEntry>();
            bool aliases = false;
            foreach (EnumHelpersEntry entry in declared)
            {
                if (distinct.ContainsKey(entry.Key))
                {
                    aliases = true;
                    continue;
                }

                distinct[entry.Key] = entry;
                if (counts[entry.Key] == 1)
                {
                    lookups.Add(entry);
                }
            }

            entries = SortByOwnOrder(distinct.Values, isSigned);
            lookupEntries = SortByOwnOrder(lookups, isSigned);
            parseEntries = SortParseEntries(declared);
            hasAliases = aliases;
            hasDisplayTable = displayTable;
            reason = null;
            return true;
        }

        /*
            Every declared member in the order Enum.GetNames reports (unsigned
            value ascending, declaration order on ties), because the parse
            tables must answer every declared name - alias names included -
            and the case-folded table keeps the name an ignore-case Enum.TryParse
            would answer first for its fold group.
        */
        private static EnumHelpersEntry[] SortParseEntries(List<EnumHelpersEntry> declared)
        {
            EnumHelpersEntry[] parseEntries = declared.ToArray();
            int[] order = new int[parseEntries.Length];
            for (int index = 0; index < order.Length; ++index)
            {
                order[index] = index;
            }

            Array.Sort(order, (left, right) =>
            {
                int byKey = parseEntries[left].Key.CompareTo(parseEntries[right].Key);
                return byKey != 0 ? byKey : left.CompareTo(right);
            });

            EnumHelpersEntry[] sorted = new EnumHelpersEntry[parseEntries.Length];
            for (int index = 0; index < order.Length; ++index)
            {
                sorted[index] = parseEntries[order[index]];
            }

            return sorted;
        }

        /* Signed enums rank by their own ordering, so negative members sort below positive ones instead of above them. */
        private static EnumHelpersEntry[] SortByOwnOrder(IEnumerable<EnumHelpersEntry> entries, bool isSigned)
        {
            EnumHelpersEntry[] sorted = new List<EnumHelpersEntry>(entries).ToArray();
            Array.Sort(sorted, (left, right) =>
            {
                if (isSigned)
                {
                    return unchecked((long)left.Key).CompareTo(unchecked((long)right.Key));
                }

                return left.Key.CompareTo(right.Key);
            });
            return sorted;
        }

        private static bool TryConvertKey(object constant, bool isSigned, out ulong key)
        {
            try
            {
                if (isSigned)
                {
                    key = unchecked((ulong)Convert.ToInt64(constant, CultureInfo.InvariantCulture));
                    return true;
                }

                key = Convert.ToUInt64(constant, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception exception) when (exception is FormatException || exception is InvalidCastException || exception is OverflowException)
            {
                key = 0UL;
                return false;
            }
        }

        private static bool TryResolveAccessibility(INamedTypeSymbol enumType, bool assemblyRequest, out string accessibility, out string reason)
        {
            if (!IsExposedAccessibility(enumType.DeclaredAccessibility, out reason))
            {
                accessibility = null;
                return false;
            }

            // Keep extension methods for shared types local to each requesting assembly.
            bool isPublic = !assemblyRequest && enumType.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public;
            for (INamedTypeSymbol owner = enumType.ContainingType; owner != null; owner = owner.ContainingType)
            {
                if (owner.Arity != 0 && (!assemblyRequest || owner.IsUnboundGenericType || owner.IsDefinition))
                {
                    reason = "the containing type needs concrete type arguments";
                    accessibility = null;
                    return false;
                }

                if (!IsExposedAccessibility(owner.DeclaredAccessibility, out reason))
                {
                    accessibility = null;
                    return false;
                }

                if (owner.DeclaredAccessibility != Microsoft.CodeAnalysis.Accessibility.Public)
                {
                    isPublic = false;
                }
            }

            accessibility = isPublic ? "public" : "internal";
            reason = null;
            return true;
        }

        /*
            A top-level helper class cannot expose a member whose signature names a
            private or protected enum: the extension methods would be unreachable
            from outside the owner, and inconsistent-accessibility errors are worse
            than no emission. Private enums stay on the hand-written paths.
        */
        private static bool IsExposedAccessibility(Microsoft.CodeAnalysis.Accessibility declared, out string reason)
        {
            switch (declared)
            {
                case Microsoft.CodeAnalysis.Accessibility.Private:
                    reason = "the enum or a containing type is private";
                    return false;
                case Microsoft.CodeAnalysis.Accessibility.Protected:
                    reason = "the enum or a containing type is protected";
                    return false;
                case Microsoft.CodeAnalysis.Accessibility.ProtectedAndInternal:
                    reason = "the enum or a containing type is private protected";
                    return false;
                case Microsoft.CodeAnalysis.Accessibility.NotApplicable:
                    reason = "the enum or a containing type is file-local";
                    return false;
                default:
                    reason = null;
                    return true;
            }
        }

        private static bool TryResolveUnderlying(ITypeSymbol underlying, out string unsignedCastType, out bool isSigned)
        {
            switch (underlying?.SpecialType)
            {
                case SpecialType.System_SByte:
                    unsignedCastType = "byte";
                    isSigned = true;
                    return true;
                case SpecialType.System_Byte:
                    unsignedCastType = "byte";
                    isSigned = false;
                    return true;
                case SpecialType.System_Int16:
                    unsignedCastType = "ushort";
                    isSigned = true;
                    return true;
                case SpecialType.System_UInt16:
                    unsignedCastType = "ushort";
                    isSigned = false;
                    return true;
                case SpecialType.System_Int32:
                    unsignedCastType = "uint";
                    isSigned = true;
                    return true;
                case SpecialType.System_UInt32:
                    unsignedCastType = "uint";
                    isSigned = false;
                    return true;
                case SpecialType.System_Int64:
                    unsignedCastType = "ulong";
                    isSigned = true;
                    return true;
                case SpecialType.System_UInt64:
                    unsignedCastType = "ulong";
                    isSigned = false;
                    return true;
                default:
                    unsignedCastType = null;
                    isSigned = false;
                    return false;
            }
        }

        private static bool IsObsoleteError(INamedTypeSymbol type)
        {
            for (INamedTypeSymbol current = type; current != null; current = current.ContainingType)
            {
                foreach (AttributeData attribute in current.GetAttributes())
                {
                    if (
                        attribute.AttributeClass != null
                        && string.Equals(attribute.AttributeClass.ToDisplayString(), "System.ObsoleteAttribute", StringComparison.Ordinal)
                        && HasErrorArgument(attribute)
                    )
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool HasErrorArgument(AttributeData attribute)
        {
            foreach (TypedConstant argument in attribute.ConstructorArguments)
            {
                if (argument.Value is bool isError && isError)
                {
                    return true;
                }
            }

            return false;
        }

        /*
            Slots is the highest member value plus one (the (int)member + 1 sizing
            shape) and FlagSpan is the highest single-bit flag doubled (the
            (int)member << 1 sizing shape). Flags rank as bit patterns at the
            enum's underlying width - sign-extended keys would hide a sign-bit
            member behind an all-ones mask - so a high-bit member such as
            int.MinValue keeps the rank its bits hold. Either size leaves unsized
            when its constant cannot compile as an int - a negative floor, a
            sign-bit flag whose doubling goes negative or out of int - rather
            than emitting a value the consuming arithmetic cannot produce.
        */
        private static void ComputeSizes(EnumHelpersEntry[] entries, bool isFlags, bool isSigned, SpecialType underlying, out long? slots, out long? flagSpan)
        {
            if (entries.Length == 0)
            {
                slots = null;
                flagSpan = null;
                return;
            }

            EnumHelpersEntry highest = entries[entries.Length - 1];
            if (isSigned)
            {
                long computedSlots = unchecked((long)highest.Key) + 1L;
                slots = 0L <= computedSlots && computedSlots <= int.MaxValue ? computedSlots : null;
            }
            else if (highest.Key < (ulong)int.MaxValue)
            {
                slots = unchecked((long)highest.Key) + 1L;
            }
            else
            {
                slots = null;
            }

            if (!isFlags)
            {
                flagSpan = null;
                return;
            }

            ulong mask = UnderlyingMask(underlying);
            ulong highestFlagPattern = 0UL;
            bool hasFlag = false;
            foreach (EnumHelpersEntry entry in entries)
            {
                ulong pattern = entry.Key & mask;
                if (IsSingleBit(pattern) && (!hasFlag || highestFlagPattern < pattern))
                {
                    highestFlagPattern = pattern;
                    hasFlag = true;
                }
            }

            /*
                The span doubles the highest flag exactly as the consuming
                arithmetic does - a signed read casts to int first, so a negative
                member doubles negative and a sign-bit or otherwise out-of-int
                flag leaves the int range; any of those stays unsized.
            */
            if (!hasFlag)
            {
                flagSpan = null;
                return;
            }

            if (isSigned)
            {
                long highestFlagValue = SignExtend(highestFlagPattern, mask);
                if (highestFlagValue < int.MinValue || int.MaxValue < highestFlagValue)
                {
                    flagSpan = null;
                    return;
                }

                long span = highestFlagValue * 2L;
                flagSpan = 0L <= span && span <= int.MaxValue ? span : null;
                return;
            }

            /*
                Guard before multiplying: at 2^63 and above the doubling wraps to
                zero in ulong, and a wrapped zero would pass a post-multiply
                bound check while emitting a bogus constant. The doubled value
                must also fit the int constant the consuming arithmetic declares,
                so a uint flag at bit 30 doubles to 2^31 and stays unsized.
            */
            if (highestFlagPattern <= (ulong)int.MaxValue)
            {
                ulong doubledPattern = highestFlagPattern * 2UL;
                flagSpan = doubledPattern <= (ulong)int.MaxValue ? unchecked((long)doubledPattern) : null;
            }
            else
            {
                flagSpan = null;
            }
        }

        private static ulong UnderlyingMask(SpecialType underlying)
        {
            switch (underlying)
            {
                case SpecialType.System_SByte:
                case SpecialType.System_Byte:
                    return 0xFFUL;
                case SpecialType.System_Int16:
                case SpecialType.System_UInt16:
                    return 0xFFFFUL;
                case SpecialType.System_Int32:
                case SpecialType.System_UInt32:
                    return 0xFFFFFFFFUL;
                default:
                    return ulong.MaxValue;
            }
        }

        private static long SignExtend(ulong pattern, ulong mask)
        {
            ulong signBit = (mask >> 1) + 1UL;
            if (mask == ulong.MaxValue || pattern < signBit)
            {
                return unchecked((long)pattern);
            }

            return unchecked((long)(pattern | ~mask));
        }

        /*
            The name-lookup shape. A flags enum whose whole mask fits a byte spans
            the full mask window, so composite combos land in bounds and fall to
            ToString only for the combinations nothing names. Otherwise a window
            spans the enum's own min..max ordering - gaps become null slots, which
            is what makes non-contiguous values first-class. Wider or sparser sets
            fall to a switch for few members and a dictionary for many.
        */
        private static void ChooseShape(
            EnumHelpersEntry[] lookupEntries,
            bool isFlags,
            bool isSigned,
            out bool useWindow,
            out bool useSwitch,
            out ulong windowMinimum,
            out int windowLength
        )
        {
            if (lookupEntries.Length == 0)
            {
                useWindow = false;
                useSwitch = false;
                windowMinimum = 0UL;
                windowLength = 0;
                return;
            }

            if (isFlags && TryFlagWindow(lookupEntries, out windowLength))
            {
                useWindow = true;
                useSwitch = false;
                windowMinimum = 0UL;
                return;
            }

            ulong minimumKey = lookupEntries[0].Key;
            ulong maximumKey = lookupEntries[lookupEntries.Length - 1].Key;
            if (isSigned)
            {
                long span = unchecked((long)maximumKey) - unchecked((long)minimumKey);
                if (0L <= span && span < MaximumWindowLength)
                {
                    useWindow = true;
                    useSwitch = false;
                    windowMinimum = minimumKey;
                    windowLength = (int)span + 1;
                    return;
                }
            }
            else
            {
                ulong span = unchecked(maximumKey - minimumKey);
                if (span < (ulong)MaximumWindowLength)
                {
                    useWindow = true;
                    useSwitch = false;
                    windowMinimum = minimumKey;
                    windowLength = (int)span + 1;
                    return;
                }
            }

            useWindow = false;
            useSwitch = lookupEntries.Length <= MaximumSwitchEntries;
            windowMinimum = 0UL;
            windowLength = 0;
        }

        private static bool TryFlagWindow(EnumHelpersEntry[] lookupEntries, out int windowLength)
        {
            ulong mask = 0UL;
            foreach (EnumHelpersEntry entry in lookupEntries)
            {
                if ((ulong)MaximumWindowLength <= entry.Key)
                {
                    windowLength = 0;
                    return false;
                }

                mask |= entry.Key;
            }

            windowLength = (int)mask + 1;
            return true;
        }

        private static bool IsSingleBit(ulong value)
        {
            return 0UL != value && 0UL == (value & (value - 1UL));
        }

        /*
            Nested enums flatten their owner chain into the class name so the helper
            stays top-level: extension methods only resolve from non-nested static
            classes. A name the compilation already owns leaves the enum unhelped -
            a hand-written type keeps the name and the suffix would strand the
            migrated call sites - while two generated names that flatten alike are
            disambiguated with a stable hash suffix.
        */
        private static string ResolveClassName(INamedTypeSymbol enumType, string namespaceName, Compilation compilation, ISet<string> reservedClassNames)
        {
            string baseClassName = BuildBaseClassName(enumType);
            string className = baseClassName;
            string fullClassName = namespaceName == null ? className : namespaceName + "." + className;
            if (NameInUse(compilation, fullClassName))
            {
                return null;
            }

            int salt = 0;
            while (reservedClassNames.Contains(fullClassName))
            {
                if (100 <= salt)
                {
                    return null;
                }

                className = baseClassName + "_" + StableHash(enumType.ToDisplayString() + "#" + salt);
                fullClassName = namespaceName == null ? className : namespaceName + "." + className;
                if (NameInUse(compilation, fullClassName))
                {
                    return null;
                }

                ++salt;
            }

            reservedClassNames.Add(fullClassName);
            return className;
        }

        private static bool NameInUse(Compilation compilation, string name)
        {
            // A reference can contain its own internal helper for the same shared enum.
            INamedTypeSymbol existing = compilation.GetTypeByMetadataName(name);
            return existing != null && compilation.IsSymbolAccessibleWithin(existing, compilation.Assembly);
        }

        private static string BuildBaseClassName(INamedTypeSymbol enumType)
        {
            string name = enumType.Name;
            List<INamedTypeSymbol> owners = new List<INamedTypeSymbol>();
            for (INamedTypeSymbol owner = enumType.ContainingType; owner != null; owner = owner.ContainingType)
            {
                owners.Add(owner);
            }

            for (int index = owners.Count - 1; 0 <= index; --index)
            {
                name = owners[index].Name + "_" + name;
            }

            return name + "Helpers";
        }

        private static string BuildHintName(string enumTypeName)
        {
            char[] characters = new char[enumTypeName.Length];
            for (int index = 0; index < enumTypeName.Length; ++index)
            {
                char character = enumTypeName[index];
                characters[index] = ('a' <= character && character <= 'z') || ('A' <= character && character <= 'Z') || ('0' <= character && character <= '9') ? character : '_';
            }

            return new string(characters) + "_" + StableHash(enumTypeName) + ".g.cs";
        }

        private static string StableHash(string text)
        {
            uint hash = 2166136261;
            foreach (char character in text)
            {
                hash ^= character;
                hash *= 16777619;
            }

            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }
    }
}
