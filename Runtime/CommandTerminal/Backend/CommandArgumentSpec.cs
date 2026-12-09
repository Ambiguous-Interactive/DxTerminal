namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using UnityEngine;
    using CommandSyntaxRole = CommandSyntaxClassifier.CommandSyntaxRole;

    /// <summary>
    ///     Fluent, immutable specification of one typed command argument.
    ///     Parsing reuses <see cref="CommandArg.TryGet{T}"/> and the registered
    ///     parser table; validation composes static choices, numeric ranges,
    ///     and custom validators; completion derives from static or dynamic
    ///     choices.
    /// </summary>
    public sealed class CommandArgumentSpec<T> : CommandArgument
    {
        private static readonly CommandSyntaxRole TypeSyntaxRole = CommandSyntaxClassifier.GetTypeRole(typeof(T));
        private static readonly bool TypeHasSyntaxComponents = CommandSyntaxClassifier.HasComponents(typeof(T));
        private static readonly bool TypeSupportsSyntaxCaching = TypeSyntaxRole is CommandSyntaxRole.Number or CommandSyntaxRole.Choice || typeof(T) == typeof(string);

        /*
            C# keyword aliases for usage text and errors. nameof cannot express
            these: it resolves to the type's name (nameof(Int32) is "Int32"),
            and the keyword spellings are keywords, not identifiers. Unmapped
            types fall back to Type.Name.
         */
        private static readonly Dictionary<Type, string> FriendlyTypeNames = new()
        {
            [typeof(bool)] = "bool",
            [typeof(byte)] = "byte",
            [typeof(char)] = "char",
            [typeof(decimal)] = "decimal",
            [typeof(double)] = "double",
            [typeof(float)] = "float",
            [typeof(int)] = "int",
            [typeof(long)] = "long",
            [typeof(object)] = "object",
            [typeof(sbyte)] = "sbyte",
            [typeof(short)] = "short",
            [typeof(string)] = "string",
            [typeof(uint)] = "uint",
            [typeof(ulong)] = "ulong",
            [typeof(ushort)] = "ushort",
        };

        public override bool IsRequired
        {
            get { return _required; }
        }

        public override string Description { get; }

        public override bool HasChoices
        {
            get { return _staticChoices != null || _dynamicChoices != null; }
        }

        internal override string SignatureType
        {
            get { return _staticChoiceTexts == null ? TypeName + _rangeText : string.Join("|", _staticChoiceTexts); }
        }

        internal override string SignatureSuffix
        {
            get
            {
                string remaining = _isRemaining ? "..." : string.Empty;
                if (_required)
                {
                    return remaining;
                }

                return string.Concat(remaining, " = ", DefaultDisplayText, "]");
            }
        }

        internal override string HelpType
        {
            get
            {
                string baseType = HasChoices && typeof(T) == typeof(string) ? "choice" : TypeName + _rangeText;
                return _isRemaining ? baseType + "..." : baseType;
            }
        }

        internal override string DefaultDisplayText
        {
            get
            {
                if (_defaultDisplay != null)
                {
                    return _defaultDisplay;
                }

                return _defaultValue is not null ? FormatValue(_defaultValue) : "null";
            }
        }

        internal override Type DeclaredType
        {
            get { return typeof(T); }
        }

        internal override CommandSyntaxRole SyntaxRole
        {
            get { return TypeSyntaxRole; }
        }

        internal override bool HasSyntaxComponents
        {
            get { return TypeHasSyntaxComponents; }
        }

        internal override bool CanCacheSyntax
        {
            get
            {
                if (!TypeSupportsSyntaxCaching || _parserOverride != null || _validator != null)
                {
                    return false;
                }

                bool hasRegisteredParser = CommandArg.TryGetParser<T>(out _);
                return !hasRegisteredParser;
            }
        }

        /// <summary>
        ///     True when the argument is its command's unbounded trailing
        ///     argument; see <see cref="CommandBuilder.Remaining{T}"/>.
        /// </summary>
        internal override bool IsRemaining
        {
            get { return _isRemaining; }
        }

        /// <summary>True when an explicit default was configured for this argument.</summary>
        internal override bool HasExplicitDefault
        {
            get { return _hasExplicitDefault; }
        }

        internal override string[] StaticChoiceTexts
        {
            get { return _staticChoiceTexts; }
        }

        internal override bool HasDynamicChoices
        {
            get { return _dynamicChoices != null; }
        }

        private readonly bool _required;
        private readonly bool _isRemaining;
        private readonly bool _hasExplicitDefault;
        private readonly T _defaultValue;
        private readonly string _defaultDisplay;
        private readonly CommandArgParser<T> _parserOverride;
        private readonly bool _useRawInput;
        private readonly IReadOnlyList<T> _staticChoices;
        private readonly string[] _staticChoiceTexts;
        private readonly Func<CommandCompletionContext, IReadOnlyList<T>> _dynamicChoices;
        private readonly Func<T, string> _choiceFormatter;
        private readonly Func<T, string> _choiceHint;
        private readonly Func<T, string> _rangeValidator;
        private readonly string _rangeText;
        private readonly Func<T, string> _validator;

        internal CommandArgumentSpec(string name)
            : this(
                name,
                required: false,
                defaultValue: default,
                parserOverride: null,
                staticChoices: null,
                dynamicChoices: null,
                rangeValidator: null,
                validator: null,
                description: null
            ) { }

        internal CommandArgumentSpec(string name, bool isRemaining)
            : this(
                name,
                required: false,
                defaultValue: default,
                parserOverride: null,
                staticChoices: null,
                dynamicChoices: null,
                rangeValidator: null,
                validator: null,
                description: null,
                isRemaining: isRemaining
            ) { }

        private CommandArgumentSpec(
            string name,
            bool required,
            T defaultValue,
            CommandArgParser<T> parserOverride,
            IReadOnlyList<T> staticChoices,
            Func<CommandCompletionContext, IReadOnlyList<T>> dynamicChoices,
            Func<T, string> rangeValidator,
            Func<T, string> validator,
            string description,
            bool isRemaining = false,
            bool hasExplicitDefault = false,
            Func<T, string> choiceFormatter = null,
            bool useRawInput = false,
            string rangeText = null,
            Func<T, string> choiceHint = null,
            string defaultDisplay = null
        )
            : base(name, GetTypeName(typeof(T)))
        {
            _required = required;
            _isRemaining = isRemaining;
            _hasExplicitDefault = hasExplicitDefault;
            _defaultValue = defaultValue;
            _defaultDisplay = defaultDisplay;
            _parserOverride = parserOverride;
            _useRawInput = useRawInput;

            /*
                Copy caller-owned choice arrays: the spec is immutable, so a
                later mutation of the caller's array must not change
                validation or completion of a registered command. The
                IReadOnlyList branch is not reachable from the public API
                today (the only entry point is the params array) and keeps
                its reference.
             */
            if (staticChoices is T[] choicesArray)
            {
                T[] choicesCopy = new T[choicesArray.Length];
                choicesArray.CopyTo(choicesCopy, 0);
                _staticChoices = choicesCopy;
            }
            else
            {
                _staticChoices = staticChoices;
            }

            _staticChoiceTexts = _staticChoices == null ? null : FormatChoices(_staticChoices);
            _dynamicChoices = dynamicChoices;
            _choiceFormatter = choiceFormatter;
            _choiceHint = choiceHint;
            _rangeValidator = rangeValidator;
            _rangeText = rangeText;
            _validator = validator;
            Description = description;
        }

        private static string GetTypeName(Type type)
        {
            return FriendlyTypeNames.TryGetValue(type, out string friendly) ? friendly : type.Name;
        }

        private static bool ChoicesEqual(T candidate, T value)
        {
            if (candidate is string candidateText && value is string valueText)
            {
                return string.Equals(candidateText, valueText, StringComparison.OrdinalIgnoreCase);
            }

            return EqualityComparer<T>.Default.Equals(candidate, value);
        }

        private static string FormatValue(T value)
        {
            if (value is bool boolean)
            {
                return boolean ? "true" : "false";
            }

            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string[] FormatChoices(IReadOnlyList<T> values)
        {
            int count = values.Count;
            string[] texts = new string[count];
            for (int i = 0; i < count; ++i)
            {
                texts[i] = FormatValue(values[i]);
            }

            return texts;
        }

        private static bool TryFormatExampleValue(T value, out string token)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            string raw = value switch
            {
                Vector2 v => $"({v.x.ToString(inv)},{v.y.ToString(inv)})",
                Vector3 v => $"({v.x.ToString(inv)},{v.y.ToString(inv)},{v.z.ToString(inv)})",
                Vector4 v => $"({v.x.ToString(inv)},{v.y.ToString(inv)},{v.z.ToString(inv)},{v.w.ToString(inv)})",
                Vector2Int v => $"({v.x.ToString(inv)},{v.y.ToString(inv)})",
                Vector3Int v => $"({v.x.ToString(inv)},{v.y.ToString(inv)},{v.z.ToString(inv)})",
                Color c => $"({c.r.ToString(inv)},{c.g.ToString(inv)},{c.b.ToString(inv)},{c.a.ToString(inv)})",
                _ => FormatValue(value),
            };
            return CommandTokenizer.TrySerializeValue(raw, out token, out _);
        }

        private static string FormatTypeExample(string argumentName)
        {
            Type type = typeof(T);
            if (type == typeof(bool))
            {
                return "true";
            }

            if (type.IsEnum)
            {
                T defaultEnum = default;
                return defaultEnum.ToString();
            }

            if (type == typeof(Vector2) || type == typeof(Vector2Int))
            {
                return "(0,0)";
            }

            if (type == typeof(Vector3) || type == typeof(Vector3Int))
            {
                return "(0,0,0)";
            }

            if (type == typeof(Vector4))
            {
                return "(0,0,0,0)";
            }

            return type == typeof(Color) ? "white" : (TypeSyntaxRole == CommandSyntaxRole.Number ? "1" : argumentName);
        }

        /// <summary>Shows a short hint beside each matching choice.</summary>
        public CommandArgumentSpec<T> DescribeChoices(Func<T, string> hint)
        {
            if (hint == null)
            {
                throw new ArgumentNullException(nameof(hint));
            }

            return new CommandArgumentSpec<T>(
                name: Name,
                required: _required,
                defaultValue: _defaultValue,
                parserOverride: _parserOverride,
                staticChoices: _staticChoices,
                dynamicChoices: _dynamicChoices,
                rangeValidator: _rangeValidator,
                validator: _validator,
                description: Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: hint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>Marks the argument required. Omitting it fails the invocation.</summary>
        public CommandArgumentSpec<T> Required()
        {
            return new CommandArgumentSpec<T>(
                Name,
                true,
                _defaultValue,
                _parserOverride,
                _staticChoices,
                _dynamicChoices,
                _rangeValidator,
                _validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>
        ///     Marks the argument optional and sets the value used when it is
        ///     omitted. Optional arguments without an explicit default use
        ///     <c>default(T)</c>; a later <see cref="Required"/> makes the
        ///     argument mandatory again and leaves the default unused.
        /// </summary>
        public CommandArgumentSpec<T> Default(T value)
        {
            return Default(value, null);
        }

        /// <summary>Sets an optional argument default and its display text in the signature.</summary>
        public CommandArgumentSpec<T> Default(T value, string displayText)
        {
            return new CommandArgumentSpec<T>(
                Name,
                required: false,
                value,
                _parserOverride,
                _staticChoices,
                _dynamicChoices,
                _rangeValidator,
                _validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: true,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: displayText
            );
        }

        /// <summary>Sets the description shown with the argument's completions.</summary>
        public CommandArgumentSpec<T> Describe(string description)
        {
            return new CommandArgumentSpec<T>(
                Name,
                _required,
                _defaultValue,
                _parserOverride,
                _staticChoices,
                _dynamicChoices,
                _rangeValidator,
                _validator,
                description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>
        ///     Restricts the argument to the given values and completes them.
        ///     String choices compare case-insensitively, like command names.
        /// </summary>
        public CommandArgumentSpec<T> Choices(params T[] values)
        {
            if (values == null || values.Length == 0)
            {
                throw new CommandConfigurationException(CommandConfigurationFailure.InvalidChoices, $"Argument '{Name}' needs at least one choice.", argumentName: Name);
            }

            for (int i = 0; i < values.Length; ++i)
            {
                if (values[i] == null)
                {
                    throw new CommandConfigurationException(CommandConfigurationFailure.InvalidChoices, $"Argument '{Name}' choices must not contain null.", argumentName: Name);
                }
            }

            return new CommandArgumentSpec<T>(
                Name,
                _required,
                _defaultValue,
                _parserOverride,
                values,
                _dynamicChoices,
                _rangeValidator,
                _validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>
        ///     Completes the argument from live context: the callback runs on
        ///     every completion request for this argument and its returned
        ///     values are offered as candidates. Dynamic choices inform
        ///     completion only; execution validation stays with
        ///     <see cref="Validate"/> and <see cref="Range"/> so an item that
        ///     disappeared between suggestion and Enter is still rejected.
        /// </summary>
        public CommandArgumentSpec<T> Choices(Func<CommandCompletionContext, IReadOnlyList<T>> provider)
        {
            return Choices(provider, FormatValue);
        }

        public CommandArgumentSpec<T> Choices(Func<CommandCompletionContext, IReadOnlyList<T>> provider, Func<T, string> formatter)
        {
            if (provider == null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            if (formatter == null)
            {
                throw new ArgumentNullException(nameof(formatter));
            }

            return new CommandArgumentSpec<T>(
                Name,
                _required,
                _defaultValue,
                _parserOverride,
                _staticChoices,
                provider,
                _rangeValidator,
                _validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: formatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>
        ///     Completes both boolean values. Only valid on
        ///     <see cref="CommandArgumentSpec{bool}" />.
        /// </summary>
        public CommandArgumentSpec<T> BoolChoices()
        {
            if (typeof(T) != typeof(bool))
            {
                throw new CommandConfigurationException(
                    CommandConfigurationFailure.UnsupportedArgumentFeature,
                    $"Argument '{Name}' of type {TypeName} cannot use {nameof(BoolChoices)}; only bool arguments can.",
                    argumentName: Name,
                    argumentType: typeof(T)
                );
            }

            return Choices((T)(object)true, (T)(object)false);
        }

        /// <summary>
        ///     Completes every enum value of the argument's type. Completion
        ///     offers the enum names; input may also use any spelling the
        ///     shared <see cref="CommandArg.TryGet{T}"/> enum path accepts,
        ///     including bare numeric values.
        /// </summary>
        public CommandArgumentSpec<T> EnumChoices()
        {
            if (!typeof(T).IsEnum)
            {
                throw new CommandConfigurationException(
                    CommandConfigurationFailure.UnsupportedArgumentFeature,
                    $"Argument '{Name}' of type {TypeName} cannot use {nameof(EnumChoices)}; only enum arguments can.",
                    argumentName: Name,
                    argumentType: typeof(T)
                );
            }

            /*
                The cached table replaces the per-construction Enum.GetValues
                boxed read; the copy keeps the spec's choices isolated from the
                shared cache array.
            */
            T[] choices = new T[EnumCache<T>.Values.Length];
            EnumCache<T>.Values.CopyTo(choices, 0);
            return Choices(choices);
        }

        /// <summary>
        ///     Constrains the argument to the inclusive range
        ///     [<paramref name="min"/>, <paramref name="max"/>].
        /// </summary>
        public CommandArgumentSpec<T> Range(T min, T max)
        {
            Type type = typeof(T);
            if (!typeof(IComparable<T>).IsAssignableFrom(type) && !typeof(IComparable).IsAssignableFrom(type))
            {
                throw new CommandConfigurationException(
                    CommandConfigurationFailure.UnsupportedArgumentFeature,
                    $"Argument '{Name}' of type {TypeName} cannot use {nameof(Range)}; {type} is not comparable.",
                    argumentName: Name,
                    argumentType: type
                );
            }

            if (min == null || max == null)
            {
                throw new ArgumentNullException(min == null ? nameof(min) : nameof(max), $"Argument '{Name}' range bounds must not be null.");
            }

            /*
                Comparer<T>.Default calls IComparable<T>.CompareTo directly on
                value types (no per-invocation boxing), and still works for
                non-generic-IComparable types through the BCL fallback.
             */
            IComparer<T> comparer = Comparer<T>.Default;
            if (0 < comparer.Compare(min, max))
            {
                throw new CommandConfigurationException(
                    CommandConfigurationFailure.InvalidRange,
                    $"Argument '{Name}' range {FormatValue(min)}..{FormatValue(max)} is inverted.",
                    argumentName: Name
                );
            }

            string rangeBounds = $"{FormatValue(min)}–{FormatValue(max)}";
            return new CommandArgumentSpec<T>(
                Name,
                _required,
                _defaultValue,
                _parserOverride,
                _staticChoices,
                _dynamicChoices,
                value =>
                {
                    if (comparer.Compare(min, value) <= 0 && comparer.Compare(value, max) <= 0)
                    {
                        return null;
                    }

                    return $"{Name} must be {rangeBounds}. You typed {FormatValue(value)}.";
                },
                _validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: $" {rangeBounds}",
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>
        ///     Runs a custom validator after parsing and the built-in checks.
        ///     Return null to accept the value, or the error text describing
        ///     the problem.
        /// </summary>
        public CommandArgumentSpec<T> Validate(Func<T, string> validator)
        {
            if (validator == null)
            {
                throw new ArgumentNullException(nameof(validator));
            }

            return new CommandArgumentSpec<T>(
                Name,
                _required,
                _defaultValue,
                _parserOverride,
                _staticChoices,
                _dynamicChoices,
                _rangeValidator,
                validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: _useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        /// <summary>Overrides the parser used to convert input to this argument's type.</summary>
        public CommandArgumentSpec<T> Parser(CommandArgParser<T> parser)
        {
            return WithParser(parser, useRawInput: false);
        }

        public CommandArgumentSpec<T> RawParser(CommandArgParser<T> parser)
        {
            return WithParser(parser, useRawInput: true);
        }

        /// <summary>
        ///     Throws when the argument's type has no parse path and no parser
        ///     override was configured, so misconfigured definitions fail at
        ///     definition time instead of on the first invocation.
        /// </summary>
        internal void EnsureParseable()
        {
            if (_parserOverride != null || CommandArg.CanParse(typeof(T)))
            {
                return;
            }

            throw new CommandConfigurationException(
                CommandConfigurationFailure.UnparseableArgumentType,
                $"Argument '{Name}' of type {typeof(T)} has no registered parser. "
                    + $"Register one through {nameof(CommandArg)}.{nameof(CommandArg.RegisterParser)} "
                    + "or provide one with CommandArgumentSpec.Parser.",
                argumentName: Name,
                argumentType: typeof(T)
            );
        }

        internal override bool TryGetNumericRange(out double min, out double max)
        {
            if (_rangeValidator != null && !string.IsNullOrWhiteSpace(_rangeText))
            {
                string trimmed = _rangeText.Trim();
                int separator = trimmed.IndexOf('\u2013');
                if (0 < separator && separator < trimmed.Length - 1)
                {
                    string minPart = trimmed.Substring(0, separator);
                    string maxPart = trimmed.Substring(separator + 1);
                    if (
                        double.TryParse(minPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedMin)
                        && double.TryParse(maxPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedMax)
                    )
                    {
                        min = parsedMin;
                        max = parsedMax;
                        return true;
                    }
                }
            }

            min = 0d;
            max = 0d;
            return false;
        }

        internal override bool TryParse(CommandArg input, out object parsed)
        {
            bool ok = TryParseValue(input, out T value);
            parsed = value;
            return ok;
        }

        internal override bool TryValidateSyntax(CommandArg input, out bool isNamedConstant)
        {
            bool parsed = TryParseValue(input, out T value, out bool fromConstant);
            string error = parsed ? ValidateValue(value) : null;
            isNamedConstant = fromConstant;
            return parsed && error == null;
        }

        internal override bool IsSimpleSyntaxValid(ReadOnlySpan<char> input)
        {
            if (!CanCacheSyntax || _staticChoices != null || _rangeValidator != null)
            {
                return false;
            }

            Type type = typeof(T);
            if (type == typeof(string))
            {
                return CommandArg.DoNotCleanTypes.Contains(type);
            }

            if (type != typeof(int))
            {
                return false;
            }

            if (!CommandArg.DoNotCleanTypes.Contains(type))
            {
                foreach (string ignoredValue in CommandArg.IgnoredValuesForCleanedTypes)
                {
                    if (ignoredValue is not { Length: 1 } || ignoredValue[0] is not ('\r' or '\n') || 0 <= input.IndexOf(ignoredValue[0]))
                    {
                        return false;
                    }
                }
            }

            return CommandArgParsers.Int(input, out _);
        }

        internal override bool TryParseAll(BorrowedCommandArguments arguments, int start, object[] parsedValues, int slot, out CommandArg failedToken, out string validationError)
        {
            if (!IsRemaining)
            {
                throw new InvalidOperationException($"Argument '{Name}' is not a remaining argument; " + "TryParseAll collects only a command's unbounded trailing argument.");
            }

            /*
                Every token parses straight into the typed array and each
                value validates with full type knowledge; the collected
                array reaches the shared parsed-values buffer as one typed
                hand-off at its own slot, like any single parsed value.
             */
            int count = Math.Max(0, arguments.Count - start);
            T[] values = new T[count];
            for (int i = 0; i < count; ++i)
            {
                CommandArg input = arguments[start + i];
                if (!TryParseValue(input, out values[i]))
                {
                    failedToken = input;
                    validationError = null;
                    return false;
                }

                string error = ValidateValue(values[i]);
                if (error != null)
                {
                    failedToken = input;
                    validationError = error;
                    return false;
                }
            }

            parsedValues[slot] = values;
            failedToken = default;
            validationError = null;
            return true;
        }

        internal override object GetDefault()
        {
            return _defaultValue;
        }

        internal override string ValidateParsed(object parsed)
        {
            return ValidateValue((T)parsed);
        }

        internal override string FormatParseError(CommandArg input)
        {
            string expected = _staticChoices == null ? TypeName : $"one of: {string.Join(", ", _staticChoiceTexts)}";
            return $"{Name} must be {expected}. You typed {input.contents}.";
        }

        internal override void AppendUsage(StringBuilder builder)
        {
            builder.Append(_required ? '<' : '[');
            builder.Append(Name);
            builder.Append(':');
            builder.Append(TypeName);
            if (_isRemaining)
            {
                builder.Append("...");
            }

            builder.Append(_required ? '>' : ']');
        }

        internal override bool TryGetExampleToken(out string token)
        {
            if (_staticChoices != null)
            {
                int choiceCount = _staticChoices.Count;
                for (int i = 0; i < choiceCount; ++i)
                {
                    T choice = _staticChoices[i];
                    string choiceText = _staticChoiceTexts[i];
                    if (ValidateValue(choice) == null && CommandTokenizer.TrySerializeValue(choiceText, out string serializedChoice, out _))
                    {
                        token = serializedChoice;
                        return true;
                    }
                }

                token = null;
                return false;
            }

            if (!_required && _hasExplicitDefault && _defaultValue is not null)
            {
                if (ValidateValue(_defaultValue) == null && TryFormatExampleValue(_defaultValue, out string serializedDefault))
                {
                    token = serializedDefault;
                    return true;
                }

                token = null;
                return false;
            }

            if (_rangeText != null)
            {
                int dashIndex = _rangeText.IndexOf('–');
                if (1 < dashIndex)
                {
                    int minLength = dashIndex - 1;
                    string minText = _rangeText.Substring(1, minLength);
                    CommandArg minArg = new(minText);
                    if (CommandTokenizer.TrySerializeValue(minText, out string serializedMin, out _) && TryParseValue(minArg, out T parsedMin) && ValidateValue(parsedMin) == null)
                    {
                        token = serializedMin;
                        return true;
                    }
                }

                token = null;
                return false;
            }

            string raw = FormatTypeExample(Name);
            CommandArg rawArg = new(raw);
            if (CommandTokenizer.TrySerializeValue(raw, out string serialized, out _) && TryParseValue(rawArg, out T parsed) && ValidateValue(parsed) == null)
            {
                token = serialized;
                return true;
            }

            token = null;
            return false;
        }

        internal override void AppendCompletions(in CommandCompletionContext context, List<CommandCompletion> results)
        {
            if (_staticChoices != null)
            {
                for (int i = 0; i < _staticChoiceTexts.Length; ++i)
                {
                    AppendCandidate(_staticChoiceTexts[i], _staticChoices[i], context, results);
                }

                return;
            }

            if (_dynamicChoices == null)
            {
                return;
            }

            IReadOnlyList<T> provided = _dynamicChoices(context);
            if (provided == null)
            {
                return;
            }

            int providedCount = provided.Count;
            for (int i = 0; i < providedCount; ++i)
            {
                T value = provided[i];
                AppendCandidate(_choiceFormatter(value), value, context, results);
            }
        }

        private void AppendCandidate(string text, T value, in CommandCompletionContext context, List<CommandCompletion> results)
        {
            if (!string.IsNullOrEmpty(text) && text.StartsWith(context.Token, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new CommandCompletion(text, displayLabel: null, Description, replacement: null, hint: _choiceHint?.Invoke(value)));
            }
        }

        private CommandArgumentSpec<T> WithParser(CommandArgParser<T> parser, bool useRawInput)
        {
            if (parser == null)
            {
                throw new ArgumentNullException(nameof(parser));
            }

            return new CommandArgumentSpec<T>(
                Name,
                _required,
                _defaultValue,
                parser,
                _staticChoices,
                _dynamicChoices,
                _rangeValidator,
                _validator,
                Description,
                isRemaining: _isRemaining,
                hasExplicitDefault: _hasExplicitDefault,
                choiceFormatter: _choiceFormatter,
                useRawInput: useRawInput,
                rangeText: _rangeText,
                choiceHint: _choiceHint,
                defaultDisplay: _defaultDisplay
            );
        }

        private bool TryParseValue(CommandArg input, out T value)
        {
            return TryParseValue(input, out value, out _);
        }

        private bool TryParseValue(CommandArg input, out T value, out bool isNamedConstant)
        {
            if (_useRawInput)
            {
                isNamedConstant = false;
                return input.TryGetRaw(out value, _parserOverride);
            }

            return input.TryGet(out value, _parserOverride, out isNamedConstant);
        }

        private string ValidateValue(T value)
        {
            if (_staticChoices != null)
            {
                bool matches = false;
                int choiceCount = _staticChoices.Count;
                for (int i = 0; i < choiceCount; ++i)
                {
                    if (ChoicesEqual(_staticChoices[i], value))
                    {
                        matches = true;
                        break;
                    }
                }

                if (!matches)
                {
                    return $"{Name} must be one of: {string.Join(", ", _staticChoiceTexts)}. You typed {FormatValue(value)}.";
                }
            }

            string error = _rangeValidator?.Invoke(value);
            if (error != null)
            {
                return error;
            }

            error = _validator?.Invoke(value);
            if (error != null)
            {
                string trimmed = error.TrimEnd('.');
                return $"{Name} {trimmed}. You typed {FormatValue(value)}.";
            }

            return null;
        }
    }
}
