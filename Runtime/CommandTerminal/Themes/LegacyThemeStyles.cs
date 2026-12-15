namespace WallstopStudios.DxCommandTerminal.Themes
{
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class LegacyThemeStyles
    {
        private const string LegacyClass = "dxt-legacy";
        private const string SolidHeader = "dxt-solid-header";
        private const string SolidResults = "dxt-solid-results";

        private static readonly CustomStyleProperty<Color>[] SemanticColors =
        {
            new("--dxt-accent"),
            new("--dxt-accent-soft"),
            new("--dxt-error-text"),
            new("--dxt-hover"),
            new("--dxt-ink"),
            new("--dxt-ink-body"),
            new("--dxt-ink-muted"),
            new("--dxt-input"),
            new("--dxt-line"),
            new("--dxt-selection"),
            new("--dxt-selection-line"),
            new("--dxt-surface"),
            new("--dxt-surface-raised"),
            new("--dxt-warning"),
        };
        private static readonly CustomStyleProperty<Color> TerminalFill = new("--terminal-bg");
        private static readonly CustomStyleProperty<Color> CardFill = new("--button-bg");

        private static readonly CustomStyleProperty<Color> Detail = new("--text-shell");
        private static readonly CustomStyleProperty<Color> HoverFill = new("--button-hover-bg");
        private static readonly CustomStyleProperty<Color> SelectedFill = new("--button-selected-bg");

        private static readonly CustomStyleProperty<Color> InputFill = new("--input-field-bg");
        private static readonly CustomStyleProperty<Color> Caret = new("--caret-color");
        private static readonly CustomStyleProperty<Color> LegacyInk = new("--input-text-color");
        private static readonly CustomStyleProperty<Color> LegacyError = new("--text-error");
        private static readonly CustomStyleProperty<Color> HoverInk = new("--button-hover-text");
        private static readonly CustomStyleProperty<Color> SelectedInk = new("--button-selected-text");

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White, string StrongDetail)[] ControlColors =
        {
            (new("--button-text"), null, "dxt-card-black", "dxt-card-white", "dxt-strong-detail"),
            (LegacyInk, InputFill, "dxt-field-black", "dxt-field-white", null),
            (SelectedInk, SelectedFill, "dxt-choice-black", "dxt-choice-white", "dxt-selected-detail"),
            (HoverInk, HoverFill, "dxt-hover-black", "dxt-hover-white", "dxt-hover-detail"),
        };

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] CompletionColors =
        {
            (LegacyInk, null, "dxt-completion-name-black", "dxt-completion-name-white"),
            (Detail, null, "dxt-completion-help-black", "dxt-completion-help-white"),
            (new("--button-text"), CardFill, "dxt-completion-button-black", "dxt-completion-button-white"),
            (HoverInk, HoverFill, "dxt-completion-hover-black", "dxt-completion-hover-white"),
            (SelectedInk, SelectedFill, "dxt-completion-selection-black", "dxt-completion-selection-white"),
        };

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] HeaderColors =
        {
            (Detail, null, "dxt-header-detail-black", "dxt-header-detail-white"),
            (new("--text-message"), null, "dxt-header-button-black", "dxt-header-button-white"),
            (LegacyInk, null, "dxt-header-active-black", "dxt-header-active-white"),
            (LegacyInk, InputFill, "dxt-header-search-black", "dxt-header-search-white"),
            (Detail, InputFill, "dxt-header-hint-black", "dxt-header-hint-white"),
            (new("--button-text"), CardFill, "dxt-header-caption-black", "dxt-header-caption-white"),
            (LegacyInk, CardFill, "dxt-header-chip-black", "dxt-header-chip-white"),
            (Detail, CardFill, "dxt-header-dot-black", "dxt-header-dot-white"),
            (new("--text-warning"), CardFill, "dxt-header-warning-black", "dxt-header-warning-white"),
            (LegacyError, CardFill, "dxt-header-error-black", "dxt-header-error-white"),
            (HoverInk, HoverFill, "dxt-header-hover-black", "dxt-header-hover-white"),
        };

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] WatchColors =
        {
            (new("--text-message"), null, "dxt-watch-black", "dxt-watch-white"),
            (Detail, null, "dxt-source-black", "dxt-source-white"),
            (new("--text-input-echo"), null, "dxt-value-black", "dxt-value-white"),
            (new("--button-text"), CardFill, "dxt-pin-black", "dxt-pin-white"),
            (SelectedInk, SelectedFill, "dxt-pinned-black", "dxt-pinned-white"),
        };

        private static readonly CustomStyleProperty<Color>[] LegacyColors =
        {
            TerminalFill,
            CardFill,
            InputFill,
            SelectedFill,
            HoverFill,
            new("--scroll-bg"),
            new("--scroll-inverse-bg"),
            new("--scroll-active-bg"),
            new("--button-text"),
            SelectedInk,
            HoverInk,
            LegacyInk,
            new("--text-message"),
            new("--text-warning"),
            new("--text-input-echo"),
            Detail,
            LegacyError,
            new("--scroll-color"),
            Caret,
        };

        private static bool _reportedLegacyTheme;

        internal static void Register(VisualElement root)
        {
            root.AddToClassList(LegacyClass);
            root.RegisterCallback<CustomStyleResolvedEvent>(Apply);
        }

        internal static bool TryApplyInput(VisualElement root, ICustomStyle styles, out (Color Command, Color Muted, Color Error) colors)
        {
            Color panel = default;
            Color field = default;
            Color original = default;
            bool classic =
                !HasSemanticColors(styles)
                && styles.TryGetValue(TerminalFill, out panel)
                && styles.TryGetValue(InputFill, out field)
                && styles.TryGetValue(LegacyInk, out original);
            Color command = ApplyColor(original, "dxt-command-black", "dxt-command-white");
            Color muted = ApplyColor(styles.TryGetValue(Detail, out Color detail) ? detail : original, "dxt-input-hint-black", "dxt-input-hint-white");
            if (root.ClassListContains("palette-root"))
            {
                ApplyColor(styles.TryGetValue(Caret, out Color prompt) ? prompt : original, "dxt-prompt-black", "dxt-prompt-white");
            }
            if (!classic)
            {
                colors = default;
                return false;
            }

            Color error = styles.TryGetValue(LegacyError, out Color warning) ? ThemeContrast.LogInk(warning, panel, field) : command;
            colors = (command, muted, error);
            return true;

            Color ApplyColor(Color source, string black, string white)
            {
                Color text = classic ? ThemeContrast.FieldText(source, panel, field) : source;
                bool changed = !text.Equals(source);
                root.EnableInClassList(black, changed && text.Equals(Color.black));
                root.EnableInClassList(white, changed && text.Equals(Color.white));
                return text;
            }
        }

        internal static (Color Command, Color Muted, Color Error) PreviewText(ICustomStyle styles, Color ink, Color error)
        {
            // Inline tags override the text color inherited from the card.
            if (styles.TryGetValue(TerminalFill, out Color terminal) && styles.TryGetValue(CardFill, out Color card))
            {
                Color? field = styles.TryGetValue(InputFill, out Color background) ? background : null;
                return ThemeContrast.PreviewText(ink, error, terminal, card, field);
            }
            return (ink, ink, error);
        }

        internal static (Color Ink, Color Error) ApplyValidation(VisualElement bar, ICustomStyle styles, Color ink, Color error)
        {
            Color terminal = default;
            Color card = default;
            bool available = !HasSemanticColors(styles) && styles.TryGetValue(TerminalFill, out terminal) && styles.TryGetValue(CardFill, out card);

            // Return the same colors for inline rich text that the sheet uses for labels and glyphs.
            Color message = ApplyColor(LegacyInk, null, ink, "dxt-message-black", "dxt-message-white");
            Color failure = ApplyColor(LegacyError, null, error, "dxt-error-black", "dxt-error-white");
            ApplyColor(Detail, null, ink, "dxt-hint-black", "dxt-hint-white");
            ApplyColor(SelectedInk, SelectedFill, ink, "dxt-fix-black", "dxt-fix-white");
            ApplyColor(HoverInk, HoverFill, ink, "dxt-fix-hover-black", "dxt-fix-hover-white");
            return (message, failure);

            Color ApplyColor(CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, Color fallback, string black, string white)
            {
                Color original = fallback;
                ThemeContrast.TextInk choice = ThemeContrast.TextInk.Theme;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    original = foreground;
                    Color? layer = fill is CustomStyleProperty<Color> property && styles.TryGetValue(property, out Color color) ? color : null;
                    choice = ThemeContrast.ChooseInk(original, terminal, card, layer);
                }
                bar.EnableInClassList(black, choice == ThemeContrast.TextInk.Black);
                bar.EnableInClassList(white, choice == ThemeContrast.TextInk.White);
                return choice switch
                {
                    ThemeContrast.TextInk.Black => Color.black,
                    ThemeContrast.TextInk.White => Color.white,
                    _ => original,
                };
            }
        }

        private static void Apply(CustomStyleResolvedEvent evt)
        {
            VisualElement root = (VisualElement)evt.currentTarget;
            ICustomStyle styles = evt.customStyle;
            bool semantic = HasSemanticColors(styles);
            root.EnableInClassList(LegacyClass, !semantic);
            bool palette = root.ClassListContains("palette-root");
            bool terminal = root.ClassListContains("terminal-root");
            if (terminal)
            {
                ApplyPanelContrast(root, styles, semantic, "TerminalHeader", SolidHeader, InputFill, HeaderColors);
                ApplyPanelContrast(root, styles, semantic, "CompletionPanel", "dxt-solid-completion", SelectedFill, CompletionColors);
            }
            if (palette || terminal)
            {
                ApplyControlContrast(root, styles, semantic, palette);
            }
            if (!palette)
            {
                ApplyWatchContrast(root, styles, semantic);
            }
            if (semantic || _reportedLegacyTheme)
            {
                return;
            }

            foreach (CustomStyleProperty<Color> color in LegacyColors)
            {
                if (styles.TryGetValue(color, out _))
                {
                    _reportedLegacyTheme = true;
                    Debug.LogWarning("A legacy terminal theme is in use. Convert its colors to semantic roles.");
                    return;
                }
            }
        }

        private static void ApplyPanelContrast(
            VisualElement root,
            ICustomStyle styles,
            bool semantic,
            string name,
            string marker,
            CustomStyleProperty<Color> background,
            (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] colors
        )
        {
            Color panel = default;
            Color card = default;
            Color hover = default;
            Color control = default;
            bool available =
                !semantic
                && styles.TryGetValue(TerminalFill, out panel)
                && styles.TryGetValue(CardFill, out card)
                && styles.TryGetValue(HoverFill, out hover)
                && styles.TryGetValue(background, out control);
            Color surface = available ? ThemeContrast.ControlSurface(panel, card, hover, control) : panel;
            ApplyPanelSurface(root, name, marker, panel, surface);

            foreach ((CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, string black, string white) in colors)
            {
                ThemeContrast.TextInk ink = ThemeContrast.TextInk.Theme;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    Color? layer = fill is CustomStyleProperty<Color> property && styles.TryGetValue(property, out Color color) ? color : null;
                    ink = ThemeContrast.ChooseInk(foreground, surface, layer);
                }
                root.EnableInClassList(black, ink == ThemeContrast.TextInk.Black);
                root.EnableInClassList(white, ink == ThemeContrast.TextInk.White);
            }
        }

        private static void ApplyControlContrast(VisualElement root, ICustomStyle styles, bool semantic, bool palette)
        {
            /*
                Measure original tokens on the root. Scope corrections to the Actions
                or Quick launch subtree so a later style pass reads the same inputs.
             */
            Color terminal = default;
            Color card = default;
            Color detail = default;
            bool available = !semantic && styles.TryGetValue(TerminalFill, out terminal);
            if (palette)
            {
                available = available && styles.TryGetValue(Detail, out detail);
                terminal = ApplyResultSurface(root, styles, terminal, available);
            }
            else
            {
                available = available && styles.TryGetValue(CardFill, out card);
            }

            foreach ((CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, string black, string white, string strongDetail) in ControlColors)
            {
                if (palette && strongDetail == null)
                {
                    continue;
                }

                ThemeContrast.TextInk ink = ThemeContrast.TextInk.Theme;
                bool useName = false;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    Color? layer = fill is CustomStyleProperty<Color> property && styles.TryGetValue(property, out Color color) ? color : null;
                    ink = ThemeContrast.ChooseInk(foreground, terminal, palette ? null : card, layer);
                    useName = palette && !ThemeContrast.IsReadable(detail, terminal, layer);
                }
                root.EnableInClassList(black, ink == ThemeContrast.TextInk.Black);
                root.EnableInClassList(white, ink == ThemeContrast.TextInk.White);
                if (palette)
                {
                    root.EnableInClassList(strongDetail, useName);
                }
            }
        }

        private static Color ApplyResultSurface(VisualElement root, ICustomStyle styles, Color terminal, bool available)
        {
            Color result = terminal;
            if (available)
            {
                styles.TryGetValue(HoverFill, out Color hover);
                styles.TryGetValue(SelectedFill, out Color selected);
                result = ThemeContrast.ResultSurface(terminal, hover, selected);
            }
            bool solid = terminal.a != result.a;
            if (solid || root.ClassListContains(SolidResults))
            {
                VisualElement results = root.Q(className: "palette-results");
                if (results != null)
                {
                    results.style.backgroundColor = solid ? new StyleColor(result) : new StyleColor(StyleKeyword.Null);
                    root.EnableInClassList(SolidResults, solid);
                }
            }
            return result;
        }

        private static void ApplyPanelSurface(VisualElement root, string name, string marker, Color panel, Color surface)
        {
            bool solid = surface.a != panel.a;
            if (solid || root.ClassListContains(marker))
            {
                VisualElement target = root.Q(name);
                if (target != null)
                {
                    target.style.backgroundColor = solid ? new StyleColor(surface) : new StyleColor(StyleKeyword.Null);
                    root.EnableInClassList(marker, solid);
                }
            }
        }

        private static void ApplyWatchContrast(VisualElement root, ICustomStyle styles, bool semantic)
        {
            Color terminal = default;
            Color card = default;
            Color selected = default;
            bool available =
                !semantic && styles.TryGetValue(TerminalFill, out terminal) && styles.TryGetValue(CardFill, out card) && styles.TryGetValue(SelectedFill, out selected);
            Color surface = available ? ThemeContrast.WatchSurface(terminal, card, selected) : terminal;
            string name = root.ClassListContains("terminal-root") ? "TerminalWatchesView" : "TerminalWatchesHud";
            ApplyPanelSurface(root, name, "dxt-solid-watches", terminal, surface);
            foreach ((CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, string black, string white) in WatchColors)
            {
                ThemeContrast.TextInk ink = ThemeContrast.TextInk.Theme;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    Color? layer = fill is CustomStyleProperty<Color> property && styles.TryGetValue(property, out Color color) ? color : null;
                    ink = ThemeContrast.ChooseInk(foreground, surface, layer);
                }
                root.EnableInClassList(black, ink == ThemeContrast.TextInk.Black);
                root.EnableInClassList(white, ink == ThemeContrast.TextInk.White);
            }
        }

        private static bool HasSemanticColors(ICustomStyle styles)
        {
            foreach (CustomStyleProperty<Color> color in SemanticColors)
            {
                if (!styles.TryGetValue(color, out _))
                {
                    return false;
                }
            }

            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _reportedLegacyTheme = false;
        }

        // One palette per terminal. Recycled rows never measure contrast.
        internal sealed class LogColors
        {
            private static readonly CustomStyleProperty<Color> MessageInk = new("--text-message");
            private static readonly CustomStyleProperty<Color> WarningInk = new("--text-warning");
            private static readonly CustomStyleProperty<Color> EchoInk = new("--text-input-echo");
            private static readonly CustomStyleProperty<Color> BadgeInk = new("--button-text");
            private static readonly CustomStyleProperty<Color> MarkerInk = new("--caret-color");

            private static readonly CustomStyleProperty<Color> Surface = new("--dxt-surface");
            private static readonly CustomStyleProperty<Color> Raised = new("--dxt-surface-raised");
            private static readonly CustomStyleProperty<Color> Selection = new("--text-selection-overlay");

            internal int Version { get; private set; }
            internal bool IsClassic
            {
                get { return _previous.HasValue; }
            }
            internal (Color Command, Color Muted, Color Error) EchoText { get; private set; }
            internal (Color Command, Color Muted, Color Error) HelpText { get; private set; }
            internal bool UnderlineMatches { get; private set; }
            internal StyleColor Background { get; private set; } = StyleKeyword.Null;
            internal StyleColor Message { get; private set; } = StyleKeyword.Null;
            internal StyleColor Warning { get; private set; } = StyleKeyword.Null;
            internal StyleColor Echo { get; private set; } = StyleKeyword.Null;
            internal StyleColor Time { get; private set; } = StyleKeyword.Null;
            internal StyleColor Error { get; private set; } = StyleKeyword.Null;
            internal StyleColor Badge { get; private set; } = StyleKeyword.Null;
            internal StyleColor Marker { get; private set; } = StyleKeyword.Null;
            internal StyleColor ExpandedTime { get; private set; } = StyleKeyword.Null;
            internal StyleColor ExpandedError { get; private set; } = StyleKeyword.Null;
            internal StyleColor ExpandedBadge { get; private set; } = StyleKeyword.Null;
            internal StyleColor ExpandedMarker { get; private set; } = StyleKeyword.Null;
            internal StyleColor Trace { get; private set; } = StyleKeyword.Null;

            private (Color, Color, Color, Color, Color, Color, Color, Color, Color, Color, Color, Color)? _previous;

            internal bool Apply(ICustomStyle styles, Color matchInk, Color matchTint)
            {
                if (!styles.TryGetValue(Selection, out Color selection))
                {
                    selection = new Color(124f / 255f, 167f / 255f, 225f / 255f, 0.10f);
                }

                if (
                    HasSemanticColors(styles)
                    || !styles.TryGetValue(TerminalFill, out Color terminal)
                    || !styles.TryGetValue(CardFill, out Color card)
                    || !styles.TryGetValue(MessageInk, out Color message)
                    || !styles.TryGetValue(WarningInk, out Color warning)
                    || !styles.TryGetValue(EchoInk, out Color echo)
                    || !styles.TryGetValue(Detail, out Color time)
                    || !styles.TryGetValue(LegacyError, out Color error)
                    || !styles.TryGetValue(BadgeInk, out Color badge)
                    || !styles.TryGetValue(MarkerInk, out Color marker)
                )
                {
                    bool underline =
                        !styles.TryGetValue(Surface, out Color panel)
                        || !styles.TryGetValue(Raised, out Color raisedPanel)
                        || !ThemeContrast.CanTintLogMatches(matchInk, matchTint, panel, raisedPanel, selection);
                    if (!_previous.HasValue && UnderlineMatches == underline)
                    {
                        return false;
                    }

                    _previous = null;
                    EchoText = HelpText = default;
                    UnderlineMatches = underline;
                    Background = Message = Warning = Echo = Time = Error = Badge = Marker = StyleKeyword.Null;
                    ExpandedTime = ExpandedError = ExpandedBadge = ExpandedMarker = Trace = StyleKeyword.Null;
                    ++Version;
                    return true;
                }

                (Color, Color, Color, Color, Color, Color, Color, Color, Color, Color, Color, Color) tokens = (
                    terminal,
                    card,
                    message,
                    warning,
                    echo,
                    time,
                    error,
                    badge,
                    marker,
                    selection,
                    matchInk,
                    matchTint
                );
                if (_previous.HasValue && _previous.Value.Equals(tokens))
                {
                    return false;
                }

                _previous = tokens;
                Color surface = ThemeContrast.ResultSurface(terminal, card, null);
                Background = surface.a == terminal.a ? StyleKeyword.Null : new StyleColor(surface);
                UnderlineMatches = !ThemeContrast.CanTintLogMatches(matchInk, matchTint, surface, card, selection);
                Message = Adjust(message);
                Warning = Adjust(warning);
                Echo = Adjust(echo);
                Time = Adjust(time);
                Error = Adjust(error);
                Badge = Adjust(badge, null, card);
                Marker = Adjust(marker, outline: true);
                ExpandedTime = Adjust(time, card);
                ExpandedError = Adjust(error, card);
                ExpandedBadge = Adjust(badge, card, card);
                ExpandedMarker = Adjust(marker, card, outline: true);
                Trace = Adjust(message, card);
                EchoText = (Resolve(Echo, echo), Resolve(Time, time), Resolve(Error, error));
                HelpText = (Resolve(Trace, message), Resolve(ExpandedTime, time), Resolve(ExpandedError, error));
                ++Version;
                return true;

                // Inline rich text cannot inherit the label's resolved color.
                static Color Resolve(StyleColor adjusted, Color original)
                {
                    return adjusted.keyword == StyleKeyword.Null ? original : adjusted.value;
                }

                StyleColor Adjust(Color original, Color? raised = null, Color? layer = null, bool outline = false)
                {
                    Color ink = ThemeContrast.LogInk(original, surface, raised, layer, outline, outline || layer.HasValue ? null : selection);
                    return ink.Equals(original) ? StyleKeyword.Null : new StyleColor(ink);
                }
            }
        }
    }
}
