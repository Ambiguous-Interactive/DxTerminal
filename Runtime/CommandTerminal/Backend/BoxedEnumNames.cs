namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /*
        Cached name lookup for enum values that arrive boxed: watch samples read
        Func<object> getters and default-value previews hold object, so neither
        can name the enum type at compile time and neither EnumCache<T> nor the
        generated helper class applies. One table per enum type is built from
        GetNames/GetValues on first sight, then a value scan answers without
        allocating: the table stores the members as boxes made once at build,
        and Enum.Equals unboxes the argument without allocating on any runtime.
        Aliased keys stay out - the table answers false and the caller falls
        back to ToString, matching the generated helpers' contract that the
        runtime owns which alias name ToString reports.
    */
    internal static class BoxedEnumNames
    {
        private static readonly Dictionary<Type, EnumNameTable> TablesByType = new Dictionary<Type, EnumNameTable>();

        internal static bool TryGetName(object value, out string name)
        {
            if (!(value is Enum))
            {
                name = null;
                return false;
            }

            Type type = value.GetType();
            if (!TablesByType.TryGetValue(type, out EnumNameTable table))
            {
                table = Build(type);
                TablesByType[type] = table;
            }

            return table.TryGetName(value, out name);
        }

        private static EnumNameTable Build(Type enumType)
        {
            string[] names = Enum.GetNames(enumType);
            Array values = Enum.GetValues(enumType);
            List<string> tableNames = new List<string>(names.Length);
            List<object> tableValues = new List<object>(names.Length);
            List<ulong> tableKeys = new List<ulong>(names.Length);
            Dictionary<ulong, int> keyCounts = new Dictionary<ulong, int>();
            for (int index = 0; index < names.Length; ++index)
            {
                object boxed = values.GetValue(index);
                if (!TryConvertKey(boxed, out ulong key))
                {
                    continue;
                }

                keyCounts[key] = (keyCounts.TryGetValue(key, out int count) ? count : 0) + 1;
                if (keyCounts[key] == 1)
                {
                    tableNames.Add(names[index]);
                    tableValues.Add(boxed);
                    tableKeys.Add(key);
                }
                else
                {
                    /*
                        The earlier entry for this key answers nothing now that the
                        value is known to alias: drop it so the lookup falls back
                        to the runtime's own choice of alias name.
                    */
                    int existing = tableKeys.LastIndexOf(key);
                    if (0 <= existing)
                    {
                        tableKeys.RemoveAt(existing);
                        tableValues.RemoveAt(existing);
                        tableNames.RemoveAt(existing);
                    }
                }
            }

            return new EnumNameTable(tableValues.ToArray(), tableNames.ToArray());
        }

        /*
            Build-time alias ranking only; per-sample lookups never convert, they
            compare against the boxes built here.
        */
        private static bool TryConvertKey(object boxed, out ulong key)
        {
            IConvertible convertible = (IConvertible)boxed;
            switch (Type.GetTypeCode(boxed.GetType()))
            {
                case TypeCode.SByte:
                case TypeCode.Int16:
                case TypeCode.Int32:
                case TypeCode.Int64:
                    key = unchecked((ulong)convertible.ToInt64(CultureInfo.InvariantCulture));
                    return true;
                case TypeCode.Byte:
                case TypeCode.UInt16:
                case TypeCode.UInt32:
                case TypeCode.UInt64:
                    key = convertible.ToUInt64(CultureInfo.InvariantCulture);
                    return true;
                default:
                    key = 0UL;
                    return false;
            }
        }

        private sealed class EnumNameTable
        {
            private readonly object[] _values;
            private readonly string[] _names;

            internal EnumNameTable(object[] values, string[] names)
            {
                _values = values;
                _names = names;
            }

            internal bool TryGetName(object boxed, out string name)
            {
                object[] values = _values;
                for (int index = 0; index < values.Length; ++index)
                {
                    if (values[index].Equals(boxed))
                    {
                        name = _names[index];
                        return true;
                    }
                }

                name = null;
                return false;
            }
        }
    }
}
