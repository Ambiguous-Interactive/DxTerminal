namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;

    /*
        Cached Enum data per enum type: one reflection read of names and values
        at first use, then allocation-free answers. This is the shared path for
        enum types this package cannot attribute with
        WallstopStudios.DxCommandTerminal.Attributes.EnumHelpersAttribute - user
        enums parsed at runtime, Unity's own enums - where the generated helper
        class cannot exist. Attributed enums bind the generated helpers instead;
        both answer the same questions.

        Unconstrained on purpose, and the initializer must be safe for every T:
        Unity Mono hoists the type-initializer check of a referenced static
        class past the runtime guards at its call sites (CoreCLR initializes
        lazily per access, so only enum T ever initializes there), which makes
        a throwing Enum.GetValues initializer poison every TryGet<T> call for
        non-enum T. Non-enum instantiations get empty tables, and every caller
        gates with Type.IsEnum before reading.
    */
    internal static class EnumCache<T>
    {
        /*
            GetNames and GetValues are index-aligned by contract, sorted by the
            unsigned underlying value, aliases repeated - which is exactly the
            ordering the numeric-index fallback and the name scan want.
        */
        internal static readonly T[] Values = IsEnumType() ? (T[])Enum.GetValues(typeof(T)) : Array.Empty<T>();

        internal static readonly string[] Names = IsEnumType() ? Enum.GetNames(typeof(T)) : Array.Empty<string>();

        internal static bool IsDefined(T value)
        {
            foreach (T candidate in Values)
            {
                if (EqualityComparer<T>.Default.Equals(candidate, value))
                {
                    return true;
                }
            }

            return false;
        }

        /*
            Name parse over the cached table, case-sensitive like the
            Enum.IsDefined + Enum.TryParse pair it replaces, without the boxing
            that pair pays per call. A declared alias parses to its shared value
            either way.
        */
        internal static bool TryParseName(string name, out T value, bool ignoreCase = false)
        {
            if (name == null)
            {
                value = default;
                return false;
            }

            StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string[] names = Names;
            T[] values = Values;
            for (int index = 0; index < names.Length; ++index)
            {
                if (!string.Equals(names[index], name, comparison))
                {
                    continue;
                }

                value = values[index];
                return true;
            }

            value = default;
            return false;
        }

        /*
            Declared after the fields it initializes; static field
            initializers may call static methods declared later in the type.
        */
        private static bool IsEnumType()
        {
            return typeof(T).IsEnum;
        }
    }
}
