namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Net;
    using System.Numerics;
    using System.Reflection;
    using UnityEngine;
    using Plane = UnityEngine.Plane;
    using Quaternion = UnityEngine.Quaternion;
    using Vector2 = UnityEngine.Vector2;
    using Vector3 = UnityEngine.Vector3;
    using Vector4 = UnityEngine.Vector4;

    /*
        Configuration is mutating these five sets through the Set methods or
        in place; the play-session reset restores all of them from the
        defaults snapshotted below.
     */
    /// <summary>
    ///     Holds one argument and its optional opening and closing quotes.
    ///     Use <c>arg.TryGet(out int count)</c> for a typed value. Read <see cref="contents"/>
    ///     when spaces or punctuation in the token matter.
    /// </summary>
    public readonly struct CommandArg : IEquatable<CommandArg>
    {
        // Public to allow custom-mutation, if desired
        /// <summary>
        ///     Untyped parser adapter: parses into a boxed value for the
        ///     non-generic <see cref="TryGet(Type, out object)" /> path.
        /// </summary>
        internal delegate bool UntypedParser(string input, out object parsed);

        /// <summary>
        ///     Types the built-in parser table covers. Internal for test
        ///     coverage; callers cannot mutate the returned collection.
        /// </summary>
        internal static IReadOnlyCollection<Type> BuiltInParserTypes
        {
            get { return BuiltInParsers.Keys; }
        }

        internal static long ParserVersion
        {
            get { return _parserVersion; }
        }

        /// <summary>Characters that split components of a value such as a vector. Use <see cref="SetDelimiters"/> to replace them.</summary>
        public static readonly HashSet<char> Delimiters = new() { ',', ';', ':', '_', '/', '\\' };

        /// <summary>Characters that can group words into a single argument. Use <see cref="SetQuotes"/> to replace them.</summary>
        public static readonly List<char> Quotes = new() { '"', '\'' };

        /// <summary>
        ///     Fragments removed from <see cref="CleanedContents"/>. Use <see cref="SetIgnoredValuesForCleanedTypes"/> to update them.
        /// </summary>
        public static readonly HashSet<string> IgnoredValuesForCleanedTypes = new(StringComparer.Ordinal) { "\r", "\n" };

        /// <summary>Types whose parsers receive the original token. Use <see cref="SetDoNotCleanTypes"/> to change this set.</summary>
        public static readonly HashSet<Type> DoNotCleanTypes = new() { typeof(string), typeof(char), typeof(DateTime), typeof(DateTimeOffset) };

        /// <summary>
        ///     Fragments skipped when parsing components of a value. Configure them with <see cref="SetIgnoredValuesForComplexTypes"/>.
        /// </summary>
        public static readonly HashSet<string> IgnoredValuesForComplexTypes = new(StringComparer.Ordinal) { "(", ")", "[", "]", "'", "`", "|", "{", "}", "<", ">" };

        /*
            The five sets above are public mutable configuration, so a play
            session can edit them. The snapshots below hold each set's
            contents as first constructed, so ResetForNextPlaySession can
            restore them when domain reload is off - a static initializer
            runs once per domain, not once per session. Read-only on
            purpose: the defaults are invariants, and a stray write to one
            should not compile.
         */
        private static readonly ReadOnlyCollection<char> DefaultDelimiters = CopyOf(Delimiters);

        private static readonly ReadOnlyCollection<char> DefaultQuotes = CopyOf(Quotes);

        private static readonly ReadOnlyCollection<string> DefaultIgnoredValuesForCleanedTypes = CopyOf(IgnoredValuesForCleanedTypes);

        private static readonly ReadOnlyCollection<Type> DefaultDoNotCleanTypes = CopyOf(DoNotCleanTypes);

        private static readonly ReadOnlyCollection<string> DefaultIgnoredValuesForComplexTypes = CopyOf(IgnoredValuesForComplexTypes);

        private static readonly Dictionary<Type, object> RegisteredParsers = new();
        private static long _parserVersion;

        /*
            Untyped adapters for the built-in parser table, so the non-generic
            TryGet(Type, out object) path needs no reflection at runtime
            (IL2CPP/WebGL safe). Registered parsers mirror into the same
            delegate shape at registration time.
         */
        private static readonly Dictionary<Type, UntypedParser> BuiltInUntypedParsers = new()
        {
            [typeof(bool)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Bool(input, out bool value);
                parsed = value;
                return ok;
            },
            [typeof(float)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Float(input, out float value);
                parsed = value;
                return ok;
            },
            [typeof(int)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Int(input, out int value);
                parsed = value;
                return ok;
            },
            [typeof(uint)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Uint(input, out uint value);
                parsed = value;
                return ok;
            },
            [typeof(long)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Long(input, out long value);
                parsed = value;
                return ok;
            },
            [typeof(ulong)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Ulong(input, out ulong value);
                parsed = value;
                return ok;
            },
            [typeof(double)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Double(input, out double value);
                parsed = value;
                return ok;
            },
            [typeof(short)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Short(input, out short value);
                parsed = value;
                return ok;
            },
            [typeof(ushort)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Ushort(input, out ushort value);
                parsed = value;
                return ok;
            },
            [typeof(byte)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Byte(input, out byte value);
                parsed = value;
                return ok;
            },
            [typeof(sbyte)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Sbyte(input, out sbyte value);
                parsed = value;
                return ok;
            },
            [typeof(Guid)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Guid(input, out Guid value);
                parsed = value;
                return ok;
            },
            [typeof(DateTime)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.DateTime(input, out DateTime value);
                parsed = value;
                return ok;
            },
            [typeof(DateTimeOffset)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.DateTimeOffset(input, out DateTimeOffset value);
                parsed = value;
                return ok;
            },
            [typeof(char)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Char(input, out char value);
                parsed = value;
                return ok;
            },
            [typeof(decimal)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Decimal(input, out decimal value);
                parsed = value;
                return ok;
            },
            [typeof(BigInteger)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.BigInteger(input, out BigInteger value);
                parsed = value;
                return ok;
            },
            [typeof(TimeSpan)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.TimeSpan(input, out TimeSpan value);
                parsed = value;
                return ok;
            },
            [typeof(Version)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Version(input, out Version value);
                parsed = value;
                return ok;
            },
            [typeof(IPAddress)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.IPAddress(input, out IPAddress value);
                parsed = value;
                return ok;
            },
            [typeof(Vector2)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Vector2(input, out Vector2 value);
                parsed = value;
                return ok;
            },
            [typeof(Vector3)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Vector3(input, out Vector3 value);
                parsed = value;
                return ok;
            },
            [typeof(Vector4)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Vector4(input, out Vector4 value);
                parsed = value;
                return ok;
            },
            [typeof(Vector2Int)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Vector2Int(input, out Vector2Int value);
                parsed = value;
                return ok;
            },
            [typeof(Vector3Int)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Vector3Int(input, out Vector3Int value);
                parsed = value;
                return ok;
            },
            [typeof(Color)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Color(input, out Color value);
                parsed = value;
                return ok;
            },
            [typeof(Quaternion)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Quaternion(input, out Quaternion value);
                parsed = value;
                return ok;
            },
            [typeof(Rect)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Rect(input, out Rect value);
                parsed = value;
                return ok;
            },
            [typeof(RectInt)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.RectInt(input, out RectInt value);
                parsed = value;
                return ok;
            },
            [typeof(Bounds)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Bounds(input, out Bounds value);
                parsed = value;
                return ok;
            },
            [typeof(BoundsInt)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.BoundsInt(input, out BoundsInt value);
                parsed = value;
                return ok;
            },
            [typeof(RectOffset)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.RectOffset(input, out RectOffset value);
                parsed = value;
                return ok;
            },
            [typeof(Plane)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Plane(input, out Plane value);
                parsed = value;
                return ok;
            },
            [typeof(Ray)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Ray(input, out Ray value);
                parsed = value;
                return ok;
            },
            [typeof(Complex)] = (string input, out object parsed) =>
            {
                bool ok = CommandArgParsers.Complex(input, out Complex value);
                parsed = value;
                return ok;
            },
        };

        private static readonly Dictionary<Type, UntypedParser> RegisteredUntypedParsers = new();
        private static readonly Dictionary<Type, Dictionary<string, PropertyInfo>> StaticProperties = new();
        private static readonly Dictionary<Type, Dictionary<string, FieldInfo>> SelfTypedFields = new();
        private static readonly Dictionary<Type, Dictionary<string, object>> NamedConstantBoxes = new();
        private static readonly Dictionary<Type, object> EnumValues = new();

        private static readonly Dictionary<Type, Delegate> BuiltInParsers = new()
        {
            [typeof(bool)] = (CommandArgParser<bool>)CommandArgParsers.Bool,
            [typeof(float)] = (CommandArgParser<float>)CommandArgParsers.Float,
            [typeof(int)] = (CommandArgParser<int>)CommandArgParsers.Int,
            [typeof(uint)] = (CommandArgParser<uint>)CommandArgParsers.Uint,
            [typeof(long)] = (CommandArgParser<long>)CommandArgParsers.Long,
            [typeof(ulong)] = (CommandArgParser<ulong>)CommandArgParsers.Ulong,
            [typeof(double)] = (CommandArgParser<double>)CommandArgParsers.Double,
            [typeof(short)] = (CommandArgParser<short>)CommandArgParsers.Short,
            [typeof(ushort)] = (CommandArgParser<ushort>)CommandArgParsers.Ushort,
            [typeof(byte)] = (CommandArgParser<byte>)CommandArgParsers.Byte,
            [typeof(sbyte)] = (CommandArgParser<sbyte>)CommandArgParsers.Sbyte,
            [typeof(Guid)] = (CommandArgParser<Guid>)CommandArgParsers.Guid,
            [typeof(DateTime)] = (CommandArgParser<DateTime>)CommandArgParsers.DateTime,
            [typeof(DateTimeOffset)] = (CommandArgParser<DateTimeOffset>)CommandArgParsers.DateTimeOffset,
            [typeof(char)] = (CommandArgParser<char>)CommandArgParsers.Char,
            [typeof(decimal)] = (CommandArgParser<decimal>)CommandArgParsers.Decimal,
            [typeof(BigInteger)] = (CommandArgParser<BigInteger>)CommandArgParsers.BigInteger,
            [typeof(TimeSpan)] = (CommandArgParser<TimeSpan>)CommandArgParsers.TimeSpan,
            [typeof(Version)] = (CommandArgParser<Version>)CommandArgParsers.Version,
            [typeof(IPAddress)] = (CommandArgParser<IPAddress>)CommandArgParsers.IPAddress,
            [typeof(Vector2)] = (CommandArgParser<Vector2>)CommandArgParsers.Vector2,
            [typeof(Vector3)] = (CommandArgParser<Vector3>)CommandArgParsers.Vector3,
            [typeof(Vector4)] = (CommandArgParser<Vector4>)CommandArgParsers.Vector4,
            [typeof(Vector2Int)] = (CommandArgParser<Vector2Int>)CommandArgParsers.Vector2Int,
            [typeof(Vector3Int)] = (CommandArgParser<Vector3Int>)CommandArgParsers.Vector3Int,
            [typeof(Color)] = (CommandArgParser<Color>)CommandArgParsers.Color,
            [typeof(Quaternion)] = (CommandArgParser<Quaternion>)CommandArgParsers.Quaternion,
            [typeof(Rect)] = (CommandArgParser<Rect>)CommandArgParsers.Rect,
            [typeof(RectInt)] = (CommandArgParser<RectInt>)CommandArgParsers.RectInt,
            [typeof(Bounds)] = (CommandArgParser<Bounds>)CommandArgParsers.Bounds,
            [typeof(BoundsInt)] = (CommandArgParser<BoundsInt>)CommandArgParsers.BoundsInt,
            [typeof(RectOffset)] = (CommandArgParser<RectOffset>)CommandArgParsers.RectOffset,
            [typeof(Plane)] = (CommandArgParser<Plane>)CommandArgParsers.Plane,
            [typeof(Ray)] = (CommandArgParser<Ray>)CommandArgParsers.Ray,
            [typeof(Complex)] = (CommandArgParser<Complex>)CommandArgParsers.Complex,
        };

        /// <summary>The token after removing each configured fragment, ignoring case.</summary>
        public string CleanedContents
        {
            get
            {
                if (string.IsNullOrEmpty(contents))
                {
                    return string.Empty;
                }

                string cleanedString = contents;
                foreach (string ignoredValue in IgnoredValuesForCleanedTypes)
                {
                    if (!string.IsNullOrEmpty(ignoredValue))
                    {
                        cleanedString = cleanedString.Replace(ignoredValue, string.Empty, StringComparison.OrdinalIgnoreCase);
                    }
                }

                return cleanedString;
            }
        }

        /// <summary>The text of the argument without the surrounding quote marks.</summary>
        public readonly string contents;

        /// <summary>The opening quote character, or <c>null</c> for an unquoted argument.</summary>
        public readonly char? startQuote;

        /// <summary>The closing quote character, or <c>null</c> if there was none.</summary>
        public readonly char? endQuote;

        /// <summary>Creates a token with optional quote characters. Null text becomes an empty string.</summary>
        public CommandArg(string contents, char? startQuote = null, char? endQuote = null)
        {
            this.contents = contents ?? string.Empty;
            this.startQuote = startQuote;
            this.endQuote = endQuote;
        }

        /// <summary>Checks whether the token text and both quote characters match exactly.</summary>
        public static bool operator ==(CommandArg left, CommandArg right)
        {
            return left.Equals(right);
        }

        /// <summary>Checks whether the token text or either quote character differs.</summary>
        public static bool operator !=(CommandArg left, CommandArg right)
        {
            return !left.Equals(right);
        }

        /// <summary>
        ///     Installs a parser for <typeparamref name="T"/>. Pass <c>force: true</c> to replace an existing registration.
        ///     Returns <c>false</c> for a null parser or a duplicate registration without replacement.
        /// </summary>
        public static bool RegisterParser<T>(CommandArgParser<T> parser, bool force = false)
        {
            if (parser == null)
            {
                return false;
            }

            Type type = typeof(T);
            UntypedParser untypedParser = (string input, out object parsed) =>
            {
                bool ok = parser(input, out T value);
                parsed = value;
                return ok;
            };
            if (force)
            {
                RegisteredParsers[type] = parser;
                RegisteredUntypedParsers[type] = untypedParser;
                ++_parserVersion;
                return true;
            }

            if (!RegisteredParsers.TryAdd(type, parser))
            {
                return false;
            }

            RegisteredUntypedParsers[type] = untypedParser;
            ++_parserVersion;
            return true;
        }

        /// <summary>Looks up a custom parser registered for <typeparamref name="T"/>.</summary>
        public static bool TryGetParser<T>(out CommandArgParser<T> parser)
        {
            if (RegisteredParsers.TryGetValue(typeof(T), out object untypedParser))
            {
                parser = (CommandArgParser<T>)untypedParser;
                return true;
            }

            parser = null;
            return false;
        }

        /// <summary>Removes the custom parser for <typeparamref name="T"/> and reports whether one existed.</summary>
        public static bool UnregisterParser<T>()
        {
            return UnregisterParser(typeof(T));
        }

        /// <summary>Removes the custom parser for the specified type and reports whether one existed.</summary>
        public static bool UnregisterParser(Type type)
        {
            RegisteredUntypedParsers.Remove(type);
            if (!RegisteredParsers.Remove(type))
            {
                return false;
            }

            ++_parserVersion;
            return true;
        }

        /// <summary>Clears all custom parsers and returns the number removed. The built-in parsers remain available.</summary>
        public static int UnregisterAllParsers()
        {
            int parserCount = RegisteredParsers.Count;
            RegisteredParsers.Clear();
            RegisteredUntypedParsers.Clear();
            if (0 < parserCount)
            {
                ++_parserVersion;
            }

            return parserCount;
        }

        /// <summary>
        ///     Parses one <c>[Arg(Choices)]</c> entry with
        ///     <typeparamref name="T"/>'s own parser, the same table
        ///     <see cref="TryGet{T}(out T)"/> uses. The generated builder
        ///     factory for a typed command calls this at registration, so a
        ///     choice the parameter cannot parse surfaces as a
        ///     definition-time <see cref="CommandConfigurationException"/>,
        ///     never at invocation.
        /// </summary>
        public static T ParseChoice<T>(string text, string argumentName)
        {
            if (new CommandArg(text).TryGet(out T value))
            {
                return value;
            }

            throw new CommandConfigurationException(
                CommandConfigurationFailure.InvalidChoices,
                $"Argument '{argumentName}' choice '{text}' does not parse as {typeof(T).Name}.",
                argumentName: argumentName,
                argumentType: typeof(T)
            );
        }

        /// <summary>
        ///     Replaces the contents of <see cref="Delimiters" /> with
        ///     <paramref name="delimiters" />. The set stays the same instance,
        ///     so references to it keep working; a null array throws, and an
        ///     empty one leaves no delimiter configured.
        /// </summary>
        public static void SetDelimiters(params char[] delimiters)
        {
            ReplaceContents(Delimiters, delimiters, nameof(delimiters));
        }

        /// <summary>
        ///     Replaces the contents of <see cref="Quotes" /> with
        ///     <paramref name="quotes" />. The list stays the same instance; a
        ///     null array throws, and an empty one disables quote grouping.
        /// </summary>
        public static void SetQuotes(params char[] quotes)
        {
            ReplaceContents(Quotes, quotes, nameof(quotes));
        }

        /// <summary>
        ///     Replaces the contents of <see cref="IgnoredValuesForCleanedTypes" />
        ///     with <paramref name="values" />. A null array throws. The same
        ///     set stays in use. Cleaning skips null and empty entries.
        /// </summary>
        public static void SetIgnoredValuesForCleanedTypes(params string[] values)
        {
            ReplaceContents(IgnoredValuesForCleanedTypes, values, nameof(values));
        }

        /// <summary>
        ///     Replaces the contents of <see cref="DoNotCleanTypes" /> with
        ///     <paramref name="types" />. The set stays the same instance; a
        ///     null array throws.
        /// </summary>
        public static void SetDoNotCleanTypes(params Type[] types)
        {
            ReplaceContents(DoNotCleanTypes, types, nameof(types));
        }

        /// <summary>
        ///     Replaces the contents of <see cref="IgnoredValuesForComplexTypes" />
        ///     with <paramref name="values" />. The set stays the same instance;
        ///     a null array throws.
        /// </summary>
        public static void SetIgnoredValuesForComplexTypes(params string[] values)
        {
            ReplaceContents(IgnoredValuesForComplexTypes, values, nameof(values));
        }

        /// <summary>
        ///     Adds <paramref name="quote" /> to <see cref="Quotes" /> when it
        ///     is not already present, leaving the rest of the quote
        ///     configuration alone. The list stays the same instance; adding a
        ///     character that is already a quote does nothing, and
        ///     <see cref="ResetParsingConfiguration" /> removes it again.
        /// </summary>
        public static void AddQuote(char quote)
        {
            if (!Quotes.Contains(quote))
            {
                Quotes.Add(quote);
            }
        }

        /// <summary>
        ///     Restores every parsing control set to its default contents, the
        ///     same restore the play-session reset applies. A game that
        ///     re-applies its configuration per session calls this first, then
        ///     the Set methods.
        /// </summary>
        public static void ResetParsingConfiguration()
        {
            Delimiters.Clear();
            Delimiters.UnionWith(DefaultDelimiters);
            Quotes.Clear();
            Quotes.AddRange(DefaultQuotes);
            IgnoredValuesForCleanedTypes.Clear();
            IgnoredValuesForCleanedTypes.UnionWith(DefaultIgnoredValuesForCleanedTypes);
            DoNotCleanTypes.Clear();
            DoNotCleanTypes.UnionWith(DefaultDoNotCleanTypes);
            IgnoredValuesForComplexTypes.Clear();
            IgnoredValuesForComplexTypes.UnionWith(DefaultIgnoredValuesForComplexTypes);
        }

        /*
            Runs once per Play Mode session (TerminalUI.ResetForNextPlaySession,
            SubsystemRegistration), so with disabled domain reload the
            registrations and control-set edits a previous session made do
            not leak into this one: user parsers drop, and every public
            control set returns to its default contents. A game that
            configures a set or registers a parser re-applies it for the new
            session in Awake or a RuntimeInitializeOnLoadMethod hook at
            BeforeSplashScreen or later: a SubsystemRegistration hook runs in
            the same phase as this reset, in unspecified order across
            assemblies, so a registration made there can be wiped for the
            whole session (#224).
         */
        internal static int ResetForNextPlaySession()
        {
            int parserCount = UnregisterAllParsers();
            ResetParsingConfiguration();
            return parserCount;
        }

        internal static bool CanParse(Type type)
        {
            /*
                Build-time parseability probe for the typed command builder: a
                definition is only accepted when its argument types can parse
                at execution. Mirrors the ordinary TryGet paths (registered
                parsers, built-in parsers, strings, enums); types that rely
                solely on the named-constant fallback need an explicit parser
                registration.
             */
            return type == typeof(string) || type.IsEnum || BuiltInParsers.ContainsKey(type) || RegisteredParsers.ContainsKey(type);
        }

        private static void ReplaceContents<T>(ICollection<T> contents, T[] replacement, string name)
        {
            /*
                `name` carries the caller's parameter name as its value: the
                exception must read it (ArgumentNullException(name)), not
                nameof(name), which is always the literal "name".
             */
            if (replacement == null)
            {
                throw new ArgumentNullException(name);
            }

            contents.Clear();
            if (contents is HashSet<T> set)
            {
                set.UnionWith(replacement);
            }
            else
            {
                foreach (T item in replacement)
                {
                    contents.Add(item);
                }
            }
        }

        private static ReadOnlyCollection<T> CopyOf<T>(IEnumerable<T> source)
        {
            /*
                Enumerable.ToArray is banned in shipped code
                (lint:linq-production, PR #60: every LINQ operator
                allocates), so the snapshot goes through the List<T>
                constructor and a read-only wrapper instead - the defaults
                are invariants, and a stray write to one should not compile.
             */
            return new ReadOnlyCollection<T>(new List<T>(source));
        }

        private static Dictionary<string, PropertyInfo> LoadStaticPropertiesForType(Type type)
        {
            Dictionary<string, PropertyInfo> properties = new(StringComparer.OrdinalIgnoreCase);
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Static | BindingFlags.Public))
            {
                if (property.PropertyType == type)
                {
                    properties.Add(property.Name, property);
                }
            }

            return properties;
        }

        private static Dictionary<string, FieldInfo> LoadSelfTypedFields(Type type)
        {
            /*
                Metadata only: no GetValue here, so loading the field table
                never runs a type's own static initializer. The value is read
                lazily, after the requested name matches.
            */
            Dictionary<string, FieldInfo> fields = new(StringComparer.OrdinalIgnoreCase);
            foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public))
            {
                if (field.FieldType == type)
                {
                    fields.Add(field.Name, field);
                }
            }

            return fields;
        }

        private static bool TryGetNamedConstantUntyped(Type type, string input, out object value)
        {
            if (!StaticProperties.TryGetValue(type, out Dictionary<string, PropertyInfo> properties))
            {
                properties = LoadStaticPropertiesForType(type);
                StaticProperties[type] = properties;
            }

            if (properties.TryGetValue(input, out PropertyInfo property))
            {
                value = property.GetValue(null);
                return true;
            }

            if (!SelfTypedFields.TryGetValue(type, out Dictionary<string, FieldInfo> fields))
            {
                fields = LoadSelfTypedFields(type);
                SelfTypedFields[type] = fields;
            }

            if (fields.TryGetValue(input, out FieldInfo field))
            {
                /*
                    Untyped callers may hold the returned box or mutate a mutable
                    struct through it, so every hit reads a fresh box - the
                    pre-cache behavior. The shared-box cache serves only the
                    generic path, whose (T)resolved unbox hands callers a copy.
                */
                value = field.GetValue(null);
                return true;
            }

            value = default;
            return false;
        }

        private static bool TryGetNamedConstant<T>(string input, out T value)
        {
            Type type = typeof(T);

            if (!StaticProperties.TryGetValue(type, out Dictionary<string, PropertyInfo> properties))
            {
                properties = LoadStaticPropertiesForType(type);
                StaticProperties[type] = properties;
            }

            if (properties.TryGetValue(input, out PropertyInfo property))
            {
                value = (T)property.GetValue(null);
                return true;
            }

            if (!SelfTypedFields.TryGetValue(type, out Dictionary<string, FieldInfo> fields))
            {
                fields = LoadSelfTypedFields(type);
                SelfTypedFields[type] = fields;
            }

            if (fields.TryGetValue(input, out FieldInfo field))
            {
                /*
                    Generic callers receive the unboxed copy, so the cached box
                    cannot leak between parses the way a shared untyped box can.
                    Only const and readonly members are cached: a plain mutable
                    static field can be reassigned between parses, and its
                    named-constant hit must answer the current value.
                */
                if (field.IsLiteral || field.IsInitOnly)
                {
                    if (!NamedConstantBoxes.TryGetValue(type, out Dictionary<string, object> boxes))
                    {
                        boxes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        NamedConstantBoxes[type] = boxes;
                    }

                    if (boxes.TryGetValue(input, out object boxed))
                    {
                        value = (T)boxed;
                        return true;
                    }

                    object fresh = field.GetValue(null);
                    boxes[input] = fresh;
                    value = (T)fresh;
                    return true;
                }

                value = (T)field.GetValue(null);
                return true;
            }

            value = default;
            return false;
        }

        public bool Equals(CommandArg other)
        {
            return string.Equals(contents, other.contents, StringComparison.Ordinal) && startQuote == other.startQuote && endQuote == other.endQuote;
        }

        public override bool Equals(object obj)
        {
            return obj is CommandArg other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(contents, startQuote, endQuote);
        }

        /// <summary>Converts the argument to a type selected at runtime. Read the output only on success.</summary>
        public bool TryGet(Type type, out object parsed)
        {
            if (type == null)
            {
                parsed = default;
                return false;
            }

            string stringValue = DoNotCleanTypes.Contains(type) ? contents ?? string.Empty : CleanedContents;

            if (RegisteredUntypedParsers.TryGetValue(type, out UntypedParser registered))
            {
                return registered(stringValue, out parsed);
            }

            if (type == typeof(string))
            {
                parsed = stringValue;
                return true;
            }

            if (TryGetNamedConstantUntyped(type, stringValue, out parsed))
            {
                return true;
            }

            if (BuiltInUntypedParsers.TryGetValue(type, out UntypedParser builtIn))
            {
                return builtIn(stringValue, out parsed);
            }

            if (type.IsEnum)
            {
                if (Enum.IsDefined(type, stringValue))
                {
                    if (Enum.TryParse(type, stringValue, out object parsedObject))
                    {
                        parsed = parsedObject;
                        return true;
                    }
                }

                if (CommandArgParsers.Int(stringValue, out int enumIntValue))
                {
                    if (!EnumValues.TryGetValue(type, out object enumValues))
                    {
                        enumValues = Enum.GetValues(type);
                        EnumValues[type] = enumValues;
                    }

                    Array values = (Array)enumValues;
                    if (0 <= enumIntValue && enumIntValue < values.Length)
                    {
                        parsed = values.GetValue(enumIntValue);
                        return true;
                    }
                }
            }

            parsed = default;
            return false;
        }

        /// <summary>Tries to convert the argument to <typeparamref name="T"/> using the configured parsing rules.</summary>
        public bool TryGet<T>(out T parsed)
        {
            return TryGet(out parsed, parserOverride: null);
        }

        /// <summary>Uses the supplied parser for this conversion. Pass <c>null</c> to use the configured parser.</summary>
        public bool TryGet<T>(out T parsed, CommandArgParser<T> parserOverride)
        {
            return TryGet(out parsed, parserOverride, out _);
        }

        /// <summary>Passes the original token to a parser without cleaning the text. A null parser returns <c>false</c>.</summary>
        public bool TryGetRaw<T>(out T parsed, CommandArgParser<T> parser)
        {
            if (parser == null)
            {
                parsed = default;
                return false;
            }

            return parser(contents ?? string.Empty, out parsed);
        }

        public override string ToString()
        {
            return contents ?? string.Empty;
        }

        internal bool TryGet<T>(out T parsed, CommandArgParser<T> parserOverride, out bool isNamedConstant)
        {
            Type type = typeof(T);
            bool usesRawContents = DoNotCleanTypes.Contains(type);
            string stringValue = usesRawContents ? contents ?? string.Empty : CleanedContents;

            if (parserOverride != null)
            {
                isNamedConstant = false;
                return parserOverride(stringValue, out parsed);
            }

            bool hasRegisteredParser = TryGetParser(out CommandArgParser<T> parser);
            if (hasRegisteredParser)
            {
                isNamedConstant = false;
                return parser(stringValue, out parsed);
            }

            if (type == typeof(string))
            {
                parsed = (T)(object)stringValue;
                isNamedConstant = false;
                return true;
            }

            bool foundConstant = TryGetNamedConstant(stringValue, out parsed);
            if (foundConstant)
            {
                isNamedConstant = true;
                return true;
            }

            bool hasBuiltInParser = BuiltInParsers.TryGetValue(type, out Delegate builtInParser);
            if (hasBuiltInParser)
            {
                isNamedConstant = false;
                return ((CommandArgParser<T>)builtInParser)(stringValue, out parsed);
            }

            if (type.IsEnum)
            {
                /*
                    The EnumCache scan replaces the Enum.IsDefined + boxed
                    Enum.TryParse pair this path paid per execution; names only,
                    case-sensitive, exactly what that pair accepted.
                */
                if (EnumCache<T>.TryParseName(stringValue, out parsed))
                {
                    isNamedConstant = false;
                    return true;
                }

                bool parsedIndex = CommandArgParsers.Int(stringValue, out int enumIntValue);
                if (parsedIndex && (uint)enumIntValue < (uint)EnumCache<T>.Values.Length)
                {
                    parsed = EnumCache<T>.Values[enumIntValue];
                    isNamedConstant = false;
                    return true;
                }
            }

            parsed = default;
            isNamedConstant = false;
            return false;
        }
    }
}
