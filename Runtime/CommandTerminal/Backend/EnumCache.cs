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

        Unconstrained on purpose: CommandArg.TryGet<T> and the spec builder see
        every argument type and gate with Type.IsEnum before touching a member.
        Enum.GetValues throws for a non-enum T, so an ungated touch fails loud
        instead of answering from an empty table.
    */
    internal static class EnumCache<T>
    {
        /*
            GetNames and GetValues are index-aligned by contract, sorted by the
            unsigned underlying value, aliases repeated - which is exactly the
            ordering the numeric-index fallback and the name scan want.
        */
        internal static readonly T[] Values = (T[])Enum.GetValues(typeof(T));

        internal static readonly string[] Names = Enum.GetNames(typeof(T));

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
    }
}
