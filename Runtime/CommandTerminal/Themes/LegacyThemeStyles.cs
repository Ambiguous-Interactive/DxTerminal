namespace WallstopStudios.DxCommandTerminal.Themes
{
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class LegacyThemeStyles
    {
        private const string LegacyClass = "dxt-legacy";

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
        private static readonly CustomStyleProperty<Color>[] LegacyColors =
        {
            new("--terminal-bg"),
            new("--button-bg"),
            new("--input-field-bg"),
            new("--button-selected-bg"),
            new("--button-hover-bg"),
            new("--scroll-bg"),
            new("--scroll-inverse-bg"),
            new("--scroll-active-bg"),
            new("--button-text"),
            new("--button-selected-text"),
            new("--button-hover-text"),
            new("--input-text-color"),
            new("--text-message"),
            new("--text-warning"),
            new("--text-input-echo"),
            new("--text-shell"),
            new("--text-error"),
            new("--scroll-color"),
            new("--caret-color"),
        };

        private static readonly CustomStyleProperty<Color> TerminalFill = new("--terminal-bg");
        private static readonly CustomStyleProperty<Color> CardFill = new("--button-bg");
        private static readonly CustomStyleProperty<Color> Detail = new("--text-shell");
        private static readonly CustomStyleProperty<Color> LegacyError = new("--text-error");

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] ControlColors =
        {
            (new("--button-text"), null, "dxt-card-black", "dxt-card-white"),
            (new("--button-hover-text"), new CustomStyleProperty<Color>("--button-hover-bg"), "dxt-hover-black", "dxt-hover-white"),
            (new("--button-selected-text"), new CustomStyleProperty<Color>("--button-selected-bg"), "dxt-choice-black", "dxt-choice-white"),
            (new("--input-text-color"), new CustomStyleProperty<Color>("--input-field-bg"), "dxt-field-black", "dxt-field-white"),
        };

        private static bool _reportedLegacyTheme;

        internal static void Register(VisualElement root)
        {
            root.AddToClassList(LegacyClass);
            root.RegisterCallback<CustomStyleResolvedEvent>(Apply);
        }

        private static void Apply(CustomStyleResolvedEvent evt)
        {
            VisualElement root = (VisualElement)evt.currentTarget;
            ICustomStyle styles = evt.customStyle;
            bool semantic = HasSemanticColors(styles);
            root.EnableInClassList(LegacyClass, !semantic);
            if (root.ClassListContains("terminal-root"))
            {
                ApplyControlContrast(root, styles, semantic);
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

        private static void ApplyControlContrast(VisualElement root, ICustomStyle styles, bool semantic)
        {
            // Read the original palette here. Apply corrected text colors only to the cards and trace controls.
            Color terminal = default;
            Color card = default;
            bool available = !semantic && styles.TryGetValue(TerminalFill, out terminal) && styles.TryGetValue(CardFill, out card);
            Color panel = available ? ThemeContrast.ResultSurface(terminal, card, null) : default;
            foreach ((CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, string black, string white) in ControlColors)
            {
                ThemeContrast.TextInk ink = ThemeContrast.TextInk.Theme;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    Color? layer = fill is CustomStyleProperty<Color> property && styles.TryGetValue(property, out Color color) ? color : null;
                    ink = ThemeContrast.ChooseInk(foreground, panel, card, layer);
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
