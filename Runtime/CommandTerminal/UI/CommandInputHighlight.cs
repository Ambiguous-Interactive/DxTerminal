namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using Backend;
    using Helper;
    using Themes;
    using UnityEngine;
    using UnityEngine.UIElements;
    using CommandSyntaxRole = Backend.CommandSyntaxClassifier.CommandSyntaxRole;
    using CommandSyntaxSpan = Backend.CommandSyntaxClassifier.CommandSyntaxSpan;
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.LowLevel;
#endif

    internal sealed class CommandInputHighlight
    {
        private const string NarrowGlyphs = "iiiiiiiiiiiiiiiiiiiiiiiiiiiiiiii";
        private const string WideGlyphs = "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW";
        private const int RichTextTagOverheadPerSpan = 32;
        private const int SignatureTagOverheadPerPart = 28;
        private const int ExamplePrefixOverhead = 32;

        internal string MonoTag
        {
            get { return _monoTag; }
        }

        internal IReadOnlyList<CommandSyntaxSpan> Spans
        {
            get { return _spans; }
        }

        internal bool Composing
        {
            get { return _inputComposing; }
        }

        internal VisualElement NativeText
        {
            get { return _nativeText; }
        }

        private readonly Label _label;
        private readonly VisualElement _nativeText;
        private readonly bool _labelFollowsNativeScroll;
        private readonly CommandSyntaxClassifier _classifier = new();
        private readonly Palette _palette = new();
        private List<CommandSyntaxSpan> _spans = new();
        private List<CommandSyntaxSpan> _nextSpans = new();
        private string _line;
        private string _ghost;
        private char? _unclosedQuote;
        private CommandShell _shell;
        private long _commandsVersion;
        private long _variablesVersion;
        private string _monoTag;
        private float _advance;
        private float _fontSize;
        private float _legacyTextWidth;
        private FontDefinition _font;
        private bool _labelDirty = true;
        private bool _geometryChanged = true;
        private bool _visible;
        private bool _inputComposing;
        private int _regularColumns;
        private bool _hasWaves;
        private bool _hasLineBreak;
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        private Keyboard _keyboard;
        private bool _composing;
#endif

        internal CommandInputHighlight(VisualElement root, VisualElement input)
        {
            _nativeText = input.Q<TextElement>(className: "unity-text-element") ?? input;
            _labelFollowsNativeScroll = _nativeText is TextElement;
#if UNITY_6000_5_OR_NEWER
            if (_nativeText is TextElement text)
            {
                text.PostProcessTextVertices += RestoreNativeInk;
            }
#endif
            _label = new Label
            {
                name = "CommandInputHighlight",
                pickingMode = PickingMode.Ignore,
                enableRichText = true,
            };
#if UNITY_2022_2_OR_NEWER
            _label.parseEscapeSequences = false;
#endif
#if UNITY_6000_0_OR_NEWER
            // Advanced Text's worker stack overflows when it lays out a long line of rich-text spans.
            _label.style.unityTextGenerator = TextGeneratorType.Standard;
#endif
            _label.style.position = Position.Absolute;
            _label.style.whiteSpace = WhiteSpace.NoWrap;
            _label.style.marginLeft = 0;
            _label.style.marginTop = 0;
            _label.style.marginRight = 0;
            _label.style.marginBottom = 0;
            _label.style.paddingLeft = 0;
            _label.style.paddingTop = 0;
            _label.style.paddingRight = 0;
            _label.style.paddingBottom = 0;
            _label.style.display = DisplayStyle.None;
            _nativeText.Add(_label);
            _nativeText.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            _nativeText.RegisterCallback<DetachFromPanelEvent>(OnDetachFromPanel);
#endif
            root.RegisterCallback<CustomStyleResolvedEvent>(OnCustomStyleResolved);
            _label.generateVisualContent += DrawWaves;
        }

        internal static int CountRegularColumns(string line)
        {
            int regularColumns = 0;
            foreach (char character in line.AsSpan())
            {
                if (character < ' ' || '~' < character)
                {
                    break;
                }

                ++regularColumns;
            }

            return regularColumns;
        }

        private static bool SpansMatch(List<CommandSyntaxSpan> previous, List<CommandSyntaxSpan> next)
        {
            int count = previous.Count;
            if (count != next.Count)
            {
                return false;
            }

            for (int index = 0; index < count; ++index)
            {
                CommandSyntaxSpan oldSpan = previous[index];
                CommandSyntaxSpan newSpan = next[index];
                if (oldSpan.Start != newSpan.Start || oldSpan.End != newSpan.End || oldSpan.Role != newSpan.Role)
                {
                    return false;
                }
            }

            return true;
        }

        internal void Refresh(string line, CommandShell shell, bool inputOwnsFocus, string ghost = null, char? unclosedQuote = null)
        {
            if (!string.Equals(_ghost, ghost, StringComparison.Ordinal))
            {
                _ghost = ghost;
                _labelDirty = true;
            }

            if (_unclosedQuote != unclosedQuote)
            {
                _unclosedQuote = unclosedQuote;
                _labelDirty = true;
            }

            long commandsVersion = shell?.CommandsVersion ?? 0;
            long variablesVersion = shell?.VariablesVersion ?? 0;
            bool lineChanged = !string.Equals(_line, line, StringComparison.Ordinal);
            bool hasInput = shell != null && !string.IsNullOrEmpty(line);
            if (
                !ReferenceEquals(_shell, shell)
                || _commandsVersion != commandsVersion
                || _variablesVersion != variablesVersion
                || lineChanged
                || (hasInput && _classifier.RefreshConfiguration())
            )
            {
                _shell = shell;
                _line = line;
                if (!hasInput)
                {
                    _labelDirty |= lineChanged || 0 < _spans.Count;
                    _spans.Clear();
                }
                else if (lineChanged)
                {
                    _classifier.Classify(line, shell, _spans, editing: true);
                    _labelDirty = true;
                }
                else
                {
                    _classifier.Classify(line, shell, _nextSpans, editing: true);
                    if (!SpansMatch(_spans, _nextSpans))
                    {
                        (_spans, _nextSpans) = (_nextSpans, _spans);
                        _labelDirty = true;
                    }
                }

                _commandsVersion = shell?.CommandsVersion ?? 0;
                _variablesVersion = shell?.VariablesVersion ?? 0;
                _regularColumns = 0;
                _hasLineBreak = false;
                bool regular = true;
                foreach (char character in line.AsSpan())
                {
                    _hasLineBreak |= character is '\r' or '\n';
                    regular &= ' ' <= character && character <= '~';
                    if (regular)
                    {
                        ++_regularColumns;
                    }
                }

                _hasWaves = false;
                foreach (CommandSyntaxSpan span in _spans)
                {
                    if (span.Start < _regularColumns && span.Role is CommandSyntaxRole.Invalid or CommandSyntaxRole.UnknownCommand)
                    {
                        _hasWaves = true;
                        break;
                    }
                }
            }

            IResolvedStyle nativeStyle = _nativeText.resolvedStyle;
            if (_geometryChanged || !_fontSize.Equals(nativeStyle.fontSize) || !_font.Equals(nativeStyle.unityFontDefinition))
            {
                RefreshGeometry(nativeStyle);
            }

            if (_labelDirty)
            {
                WriteLabel();
                _label.MarkDirtyRepaint();
                if (!_labelFollowsNativeScroll && !string.IsNullOrEmpty(line) && !_hasLineBreak)
                {
                    _legacyTextWidth = 0 < _advance && line.Length == _regularColumns ? _advance * line.Length : MeasureWidth(_label.text);
                }
            }

            _inputComposing = IsComposing(inputOwnsFocus);
            bool visible = !_inputComposing && !string.IsNullOrEmpty(line) && !_hasLineBreak;

            if (visible && !_labelFollowsNativeScroll)
            {
                // Unity 2021 keeps the single-line scroll offset inside its text editor.
                visible = 0 < _legacyTextWidth && _legacyTextWidth < _nativeText.contentRect.width;
            }

            if (_visible != visible)
            {
                _visible = visible;
                SetNativeTextVisible(!visible);
                _label.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        internal void SetNativeTextVisible(bool visible)
        {
#if UNITY_6000_4_OR_NEWER
            // Clearing the inline color can leave transparent glyphs in a focused Unity 6 field.
            if (visible && _nativeText is TextElement)
            {
                _nativeText.style.color = _palette.Ink;
                return;
            }
#endif
            _nativeText.style.color = visible ? new StyleColor(StyleKeyword.Null) : new StyleColor(Color.clear);
        }

        /*
            A column in the leading monospace run sits at a fixed advance from
            the native text's left edge. Unity 2022.1 and newer scroll that
            text element, so a child moves with it. Unity 2021.3 keeps its
            scroll offset internal, so there the whole line must fit.
         */
        internal bool TryGetColumnX(int column, out float x)
        {
            Rect content = _nativeText.contentRect;
            bool fits = _labelFollowsNativeScroll || string.IsNullOrEmpty(_line) || (0 < _legacyTextWidth && _legacyTextWidth < content.width);
            if (_hasLineBreak || !fits || _advance <= 0 || column < 0 || _regularColumns < column)
            {
                x = 0f;
                return false;
            }

            x = content.x + (column * _advance);
            return true;
        }

        /* The right edge of the line and its ghost; only printable ASCII has a fixed advance to measure. */
        internal bool TryGetLineEndX(out float x)
        {
            int lineLength = _line?.Length ?? 0;
            int ghostLength = _ghost?.Length ?? 0;
            Rect content = _nativeText.contentRect;
            if (lineLength == 0 && ghostLength == 0)
            {
                x = content.x;
                return true;
            }

            if (_hasLineBreak || _advance <= 0 || lineLength != _regularColumns || (0 < ghostLength && CountRegularColumns(_ghost) != ghostLength))
            {
                x = 0f;
                return false;
            }

            x = content.x + ((lineLength + ghostLength) * _advance);
            return true;
        }

        private bool IsComposing(bool inputOwnsFocus)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            return inputOwnsFocus && !string.IsNullOrEmpty(UnityEngine.Input.compositionString);
#elif ENABLE_INPUT_SYSTEM
            SetKeyboard(inputOwnsFocus ? Keyboard.current : null);
            return _composing;
#else
            return false;
#endif
        }

#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        private void OnDetachFromPanel(DetachFromPanelEvent evt)
        {
            SetKeyboard(null);
        }

        private void SetKeyboard(Keyboard keyboard)
        {
            if (ReferenceEquals(_keyboard, keyboard))
            {
                return;
            }

            if (_keyboard != null)
            {
                _keyboard.onIMECompositionChange -= OnCompositionChanged;
            }

            _composing = false;
            _keyboard = keyboard;
            if (_keyboard != null)
            {
                _keyboard.onIMECompositionChange += OnCompositionChanged;
            }
        }

        private void OnCompositionChanged(IMECompositionString composition)
        {
            _composing = 0 < composition.Count;
        }
#endif

#if UNITY_6000_5_OR_NEWER
        /*
            Advanced Text can reuse transparent glyphs when a focused field takes
            over from syntax highlighting for IME composition. Keep its shaping,
            selection and caret. Restore only missing ink on the native characters.
         */
        private void RestoreNativeInk(TextElement.GlyphsEnumerable glyphs)
        {
            IResolvedStyle style = _nativeText.resolvedStyle;
            Color32 ink = style.color;
            if (ink.a == 0 || style.unityTextGenerator != TextGeneratorType.Advanced)
            {
                return;
            }

            foreach (TextElement.Glyph glyph in glyphs)
            {
                if (glyph.kind != TextElement.GlyphKind.Character)
                {
                    continue;
                }

                Unity.Collections.NativeSlice<Vertex> vertices = glyph.vertices;
                for (int index = 0; index < vertices.Length; ++index)
                {
                    Vertex vertex = vertices[index];
                    if (vertex.tint.a == 0)
                    {
                        vertex.tint = ink;
                        vertices[index] = vertex;
                    }
                }
            }
        }
#endif

        private void OnCustomStyleResolved(CustomStyleResolvedEvent evt)
        {
            // Inline tags must use the same corrected colors as native text.
            if (LegacyThemeStyles.TryApplyInput((VisualElement)evt.currentTarget, evt.customStyle, out (Color Command, Color Muted, Color Error) classic))
            {
                _palette.ApplyClassic(classic);
            }
            else
            {
                _palette.Apply(evt.customStyle);
            }

            _label.style.color = _palette.Ink;
#if UNITY_6000_4_OR_NEWER
            if (!_visible && _nativeText is TextElement)
            {
                _nativeText.style.color = _palette.Ink;
            }
#endif
            _labelDirty = true;
            _geometryChanged = true;
        }

        private void OnGeometryChanged(GeometryChangedEvent evt)
        {
            _geometryChanged = true;
        }

        private void RefreshGeometry(IResolvedStyle nativeStyle)
        {
            _geometryChanged = false;
            Rect rect = _nativeText.contentRect;
            _label.style.left = rect.x;
            _label.style.top = rect.y;
            _label.style.width = rect.width;
            _label.style.height = rect.height;
            _label.style.unityTextAlign = nativeStyle.unityTextAlign;

            FontDefinition font = nativeStyle.unityFontDefinition;
            float size = nativeStyle.fontSize;
            if (_monoTag == null || !_fontSize.Equals(size) || !_font.Equals(font))
            {
                _font = font;
                _fontSize = size;
                _label.style.unityFontDefinition = font;
                _label.style.fontSize = size;
                float narrow = MeasureWidth(NarrowGlyphs);
                float wide = MeasureWidth(WideGlyphs);
                _advance = 0 < narrow && Mathf.Approximately(narrow, wide) ? wide / WideGlyphs.Length : 0;
                _monoTag = 0 < _advance ? "<mspace=" + _advance.ToString("0.####", CultureInfo.InvariantCulture) + ">" : string.Empty;
                _labelDirty = true;
            }

            _labelDirty |= !_labelFollowsNativeScroll && !float.IsFinite(_legacyTextWidth);
            _label.MarkDirtyRepaint();
        }

        private float MeasureWidth(string sample)
        {
            return _label.MeasureTextSize(sample, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
        }

        private void WriteLabel()
        {
            _labelDirty = false;
            // A Label change event would reach the command field as another edit.
            INotifyValueChanged<string> display = _label;
            if (string.IsNullOrEmpty(_line))
            {
                display.SetValueWithoutNotify(string.Empty);
                return;
            }

            int initialCapacity = _line.Length + (_spans.Count * RichTextTagOverheadPerSpan);
            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(initialCapacity);
            StringBuilder builder = scope.Builder;
            _palette.AppendHighlighted(builder, _line, _spans, forceBold: false, monoTag: _monoTag, regularColumns: _regularColumns);
            bool hasGhost = !string.IsNullOrEmpty(_ghost);
            if (hasGhost || _unclosedQuote.HasValue)
            {
                string ghostTag = _palette.GhostTag;
                builder.Append(ghostTag);
                if (hasGhost)
                {
                    string safeGhost = LogTextSanitizer.Sanitize(_ghost);
                    TerminalRichText.AppendLiteral(builder, safeGhost, 0, safeGhost.Length);
                }

                if (_unclosedQuote is char closingQuote)
                {
                    switch (closingQuote)
                    {
                        case '<':
                            builder.Append("<noparse><</noparse>");
                            break;
                        case '>':
                            builder.Append("<noparse>></noparse>");
                            break;
                        default:
                            builder.Append(closingQuote);
                            break;
                    }
                }

                if (ghostTag != null)
                {
                    builder.Append("</color></i>");
                }
            }

            display.SetValueWithoutNotify(builder.ToString());
        }

        private void DrawWaves(MeshGenerationContext context)
        {
            if (!_hasWaves || _advance <= 0)
            {
                return;
            }

            Color errorColor = _palette.Error;
            foreach (CommandSyntaxSpan span in _spans)
            {
                if (span.Role is not (CommandSyntaxRole.Invalid or CommandSyntaxRole.UnknownCommand))
                {
                    continue;
                }

                float left = span.Start * _advance;
                float right = Mathf.Min(_label.contentRect.width, Math.Min(_regularColumns, span.End) * _advance);
                if (right <= left)
                {
                    continue;
                }

                int segments = Mathf.Clamp(Mathf.CeilToInt((right - left) / 2f), 1, 16000);
                float step = (right - left) / segments;
                float y = _label.contentRect.yMax - 2f;
                MeshWriteData mesh = context.Allocate((segments + 1) * 2, segments * 6);
                for (int index = 0; index <= segments; ++index)
                {
                    float x = left + index * step;
                    float wave = (index & 1) == 0 ? y : y + 1f;
                    mesh.SetNextVertex(new Vertex { position = new Vector3(x, wave, Vertex.nearZ), tint = errorColor });
                    mesh.SetNextVertex(new Vertex { position = new Vector3(x, wave + 1f, Vertex.nearZ), tint = errorColor });
                    if (index < segments)
                    {
                        ushort top = (ushort)(index * 2);
                        mesh.SetNextIndex(top);
                        mesh.SetNextIndex((ushort)(top + 2));
                        mesh.SetNextIndex((ushort)(top + 1));
                        mesh.SetNextIndex((ushort)(top + 2));
                        mesh.SetNextIndex((ushort)(top + 3));
                        mesh.SetNextIndex((ushort)(top + 1));
                    }
                }
            }
        }

        internal sealed class Palette
        {
            private static readonly CustomStyleProperty<Color> AccentProperty = new("--dxt-accent");
            private static readonly CustomStyleProperty<Color> InkBodyProperty = new("--dxt-ink-body");
            private static readonly CustomStyleProperty<Color> InkProperty = new("--dxt-ink");
            private static readonly CustomStyleProperty<Color> MutedProperty = new("--dxt-ink-muted");
            private static readonly CustomStyleProperty<Color> NumberProperty = new("--dxt-syn-number");
            private static readonly CustomStyleProperty<Color> StringProperty = new("--dxt-syn-string");
            private static readonly CustomStyleProperty<Color> ChoiceProperty = new("--dxt-syn-choice");
            private static readonly CustomStyleProperty<Color> ErrorProperty = new("--dxt-error-text");
            private static readonly CustomStyleProperty<Color> LegacyInkProperty = new("--input-text-color");
            private static readonly CustomStyleProperty<Color> LegacyErrorProperty = new("--text-error");

            private static readonly Color DefaultInk = new(230f / 255f, 237f / 255f, 243f / 255f);
            private static readonly Color DefaultInkBody = new(201f / 255f, 210f / 255f, 220f / 255f);
            private static readonly Color DefaultMuted = new(154f / 255f, 163f / 255f, 175f / 255f);
            private static readonly Color DefaultNumber = new(108f / 255f, 182f / 255f, 255f / 255f);
            private static readonly Color DefaultText = new(250f / 255f, 192f / 255f, 98f / 255f);
            private static readonly Color DefaultChoice = new(194f / 255f, 245f / 255f, 216f / 255f);
            private static readonly Color DefaultError = new(255f / 255f, 122f / 255f, 142f / 255f);

            internal long Version
            {
                get { return _version; }
            }

            internal Color MatchTint
            {
                get
                {
                    Color tint = _accent;
                    tint.a = 41f / 255f;
                    return tint;
                }
            }

            internal Color Ink
            {
                get
                {
                    int commandIndex = CommandSyntaxRole.Command.ToIndex();
                    return _colors[commandIndex];
                }
            }

            internal Color Error
            {
                get
                {
                    int invalidIndex = CommandSyntaxRole.Invalid.ToIndex();
                    return _colors[invalidIndex];
                }
            }

            internal string GhostTag
            {
                get { return _ghostTag; }
            }

            private readonly Color[] _colors = new Color[CommandSyntaxClassifier_CommandSyntaxRoleHelpers.Slots];
            private readonly string[] _tags = new string[CommandSyntaxClassifier_CommandSyntaxRoleHelpers.Slots];
            private string _ghostTag;
            private Color _accent;
            private string _hitTag;
            private long _version;

            internal Palette()
            {
                ApplyColors(DefaultInk, DefaultInkBody, DefaultMuted, DefaultNumber, DefaultText, DefaultChoice, DefaultError, DefaultNumber);
            }

            private static Color Read(ICustomStyle styles, CustomStyleProperty<Color> property, Color fallback)
            {
                return styles.TryGetValue(property, out Color color) ? color : fallback;
            }

            internal bool Apply(ICustomStyle styles)
            {
                Color legacyInk = Read(styles, LegacyInkProperty, Color.white);
                Color ink = Read(styles, InkProperty, legacyInk);
                Color legacyError = Read(styles, LegacyErrorProperty, ink);
                Color error = Read(styles, ErrorProperty, legacyError);
                Color inkBody = Read(styles, InkBodyProperty, ink);
                Color muted = Read(styles, MutedProperty, ink);
                Color number = Read(styles, NumberProperty, ink);
                Color text = Read(styles, StringProperty, ink);
                Color choice = Read(styles, ChoiceProperty, ink);
                return ApplyColors(ink, inkBody, muted, number, text, choice, error, Read(styles, AccentProperty, number));
            }

            internal bool ApplyClassic((Color Command, Color Muted, Color Error) colors)
            {
                Color ink = colors.Command;
                return ApplyColors(ink, ink, colors.Muted, ink, ink, ink, colors.Error, ink);
            }

            internal void AppendHighlighted(StringBuilder builder, string line, List<CommandSyntaxSpan> spans, bool forceBold, string monoTag, int regularColumns)
            {
                TerminalRichText.MatchWriter matches = default;
                int start = 0;
                foreach (CommandSyntaxSpan span in spans)
                {
                    start = AppendSpan(builder, line, span, start, ref matches, forceBold, monoTag, regularColumns);
                }

                int lineLength = line.Length;
                TerminalRichText.AppendLiteral(builder, line, start, lineLength);
            }

            internal bool TryFormatLogMatches(string line, string query, out string markup)
            {
                return TerminalRichText.TryFormatLogMatches(line, query, _hitTag, out markup);
            }

            internal string FormatEchoLine(string line, List<CommandSyntaxSpan> spans, string monoTag)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    return string.Empty;
                }

                int initialCapacity = line.Length + (spans.Count * RichTextTagOverheadPerSpan);
                using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(initialCapacity);
                StringBuilder builder = scope.Builder;
                int regularColumns = CountRegularColumns(line);
                AppendHighlighted(builder, line, spans, forceBold: false, monoTag: monoTag, regularColumns: regularColumns);
                return builder.ToString();
            }

            internal string FormatHelpSignature(CommandHelpCard card, ref TerminalRichText.MatchWriter matches)
            {
                CommandHelpCard.SignaturePart[] parts = card.SignatureParts;
                int initialCapacity = card.SignaturePlainText.Length + (parts.Length * SignatureTagOverheadPerPart);
                using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(initialCapacity);
                StringBuilder builder = scope.Builder;
                int commandIndex = CommandSyntaxRole.Command.ToIndex();
                int punctuationIndex = CommandSyntaxRole.Punctuation.ToIndex();
                string commandTag = _tags[commandIndex];
                string mutedTag = _tags[punctuationIndex];
                bool first = true;
                foreach (CommandHelpCard.SignaturePart part in parts)
                {
                    if (!first)
                    {
                        matches.Append(builder, " ", 0, 1);
                    }

                    first = false;
                    string safeText = LogTextSanitizer.Sanitize(part.Text);
                    bool isCommand = part.Kind == CommandHelpCard.SignaturePartKind.Command;
                    bool isProminent = part.Kind is CommandHelpCard.SignaturePartKind.Command or CommandHelpCard.SignaturePartKind.Required;
                    string openTag = isProminent ? commandTag : mutedTag;
                    builder.Append(openTag);
                    if (isCommand)
                    {
                        builder.Append("<b>");
                    }

                    int safeLength = safeText.Length;
                    matches.Append(builder, safeText, 0, safeLength);
                    string closeTag = isCommand ? "</b></color>" : "</color>";
                    builder.Append(closeTag);
                }

                return builder.ToString();
            }

            internal string FormatHelpExample(CommandHelpCard card, ref TerminalRichText.MatchWriter matches)
            {
                string example = card.ExampleLine;
                if (string.IsNullOrWhiteSpace(example))
                {
                    return string.Empty;
                }

                CommandSyntaxSpan[] spans = card.ExampleSpans ?? Array.Empty<CommandSyntaxSpan>();
                int initialCapacity = example.Length + (spans.Length * RichTextTagOverheadPerSpan) + ExamplePrefixOverhead;
                using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(initialCapacity);
                StringBuilder builder = scope.Builder;
                int punctuationIndex = CommandSyntaxRole.Punctuation.ToIndex();
                string punctuationTag = _tags[punctuationIndex];
                const string prefix = "e.g. ";
                matches.SkipTo(prefix);
                builder.Append(punctuationTag);
                matches.Append(builder, prefix, 0, prefix.Length);
                builder.Append("</color>");
                int start = 0;
                foreach (CommandSyntaxSpan span in spans)
                {
                    start = AppendSpan(builder, example, span, start, ref matches, forceBold: true, monoTag: null, regularColumns: int.MaxValue);
                }

                int exampleLength = example.Length;
                matches.Append(builder, example, start, exampleLength);
                return builder.ToString();
            }

            private bool ApplyColors(Color ink, Color inkBody, Color muted, Color number, Color text, Color choice, Color error, Color accent)
            {
                bool changed = SetRole(CommandSyntaxRole.Command, ink);
                changed |= SetRole(CommandSyntaxRole.UnknownCommand, error);
                changed |= SetRole(CommandSyntaxRole.Choice, choice);
                changed |= SetRole(CommandSyntaxRole.Number, number);
                changed |= SetRole(CommandSyntaxRole.String, text);
                changed |= SetRole(CommandSyntaxRole.Variable, inkBody);
                changed |= SetRole(CommandSyntaxRole.Punctuation, muted);
                changed |= SetRole(CommandSyntaxRole.Invalid, error);
                changed |= SetRole(CommandSyntaxRole.PendingCommand, ink);
                if (!changed && _accent == accent)
                {
                    return false;
                }

                _accent = accent;
                // TextCore draws the tint over the text. Keep the foreground legible underneath.
                _hitTag = $"<mark=#{ColorUtility.ToHtmlStringRGBA(MatchTint)}>{_tags[CommandSyntaxRole.Command.ToIndex()]}";
                int punctuationIndex = CommandSyntaxRole.Punctuation.ToIndex();
                string punctuationTag = _tags[punctuationIndex];
                _ghostTag = "<i>" + punctuationTag;
                ++_version;
                return true;
            }

            private bool SetRole(CommandSyntaxRole role, Color color)
            {
                int slot = role.ToIndex();
                if (_tags[slot] != null && _colors[slot] == color)
                {
                    return false;
                }

                _colors[slot] = color;
                string htmlColor = ColorUtility.ToHtmlStringRGBA(color);
                _tags[slot] = "<color=#" + htmlColor + ">";
                return true;
            }

            private int AppendSpan(
                StringBuilder builder,
                string line,
                in CommandSyntaxSpan span,
                int start,
                ref TerminalRichText.MatchWriter matches,
                bool forceBold,
                string monoTag,
                int regularColumns
            )
            {
                int spanStart = span.Start;
                int spanEnd = span.End;
                matches.Append(builder, line, start, spanStart);
                int textStart = spanStart;
                bool italic = span.Role == CommandSyntaxRole.Variable && textStart < line.Length && line[textStart] == '$';
                if (italic)
                {
                    int punctuationIndex = CommandSyntaxRole.Punctuation.ToIndex();
                    string punctuationTag = _tags[punctuationIndex];
                    builder.Append(punctuationTag);
                    matches.Append(builder, line, textStart, textStart + 1);
                    builder.Append("</color>");
                    ++textStart;
                }

                int roleIndex = span.Role.ToIndex();
                string tag = _tags[roleIndex];
                builder.Append(tag);
                bool useMspace = !forceBold && !string.IsNullOrWhiteSpace(monoTag);
                bool bold = span.Role is CommandSyntaxRole.Command or CommandSyntaxRole.Choice && (forceBold || (spanEnd <= regularColumns && useMspace));
                if (bold)
                {
                    if (useMspace)
                    {
                        // Synthetic bold adds advance in TextCore unless the span has fixed-width cells.
                        builder.Append(monoTag);
                    }

                    builder.Append("<b>");
                }

                if (italic)
                {
                    builder.Append("<i>");
                }

                matches.Append(builder, line, textStart, spanEnd);
                if (italic)
                {
                    builder.Append("</i>");
                }

                if (bold)
                {
                    string closeBoldTag = useMspace ? "</b></mspace>" : "</b>";
                    builder.Append(closeBoldTag);
                }

                if (tag != null)
                {
                    builder.Append("</color>");
                }

                return spanEnd;
            }
        }
    }
}
