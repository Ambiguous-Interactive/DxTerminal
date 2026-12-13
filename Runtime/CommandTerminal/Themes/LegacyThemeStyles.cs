namespace WallstopStudios.DxCommandTerminal.Themes
{
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class LegacyThemeStyles
    {
        private const string LegacyClass = "dxt-legacy";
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

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White, string StrongDetail)[] ControlColors =
        {
            (new("--button-text"), null, "dxt-card-black", "dxt-card-white", "dxt-strong-detail"),
            (new("--input-text-color"), new CustomStyleProperty<Color>("--input-field-bg"), "dxt-field-black", "dxt-field-white", null),
            (new("--button-selected-text"), SelectedFill, "dxt-choice-black", "dxt-choice-white", "dxt-selected-detail"),
            (new("--button-hover-text"), HoverFill, "dxt-hover-black", "dxt-hover-white", "dxt-hover-detail"),
        };

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] WatchColors =
        {
            (new("--text-message"), null, "dxt-watch-black", "dxt-watch-white"),
            (Detail, null, "dxt-source-black", "dxt-source-white"),
            (new("--text-input-echo"), null, "dxt-value-black", "dxt-value-white"),
            (new("--button-text"), CardFill, "dxt-pin-black", "dxt-pin-white"),
            (new("--button-selected-text"), SelectedFill, "dxt-pinned-black", "dxt-pinned-white"),
            (Detail, TerminalFill, "dxt-rate-black", "dxt-rate-white"),
        };

        private static readonly CustomStyleProperty<Color>[] LegacyColors =
        {
            TerminalFill,
            CardFill,
            new("--input-field-bg"),
            SelectedFill,
            HoverFill,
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
            Detail,
            new("--text-error"),
            new("--scroll-color"),
            new("--caret-color"),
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
            bool palette = root.ClassListContains("palette-root");
            if (palette || root.ClassListContains("terminal-root"))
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

        private static void ApplyWatchContrast(VisualElement root, ICustomStyle styles, bool semantic)
        {
            Color terminal = default;
            Color card = default;
            Color selected = default;
            bool available =
                !semantic && styles.TryGetValue(TerminalFill, out terminal) && styles.TryGetValue(CardFill, out card) && styles.TryGetValue(SelectedFill, out selected);
            bool solid = available && ThemeContrast.UseWatchCard(terminal, card, selected);
            root.EnableInClassList("dxt-watch-card", solid);
            foreach ((CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, string black, string white) in WatchColors)
            {
                ThemeContrast.TextInk ink = ThemeContrast.TextInk.Theme;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    // The sampling rate is in the header, outside the Watches panel.
                    bool header = fill.HasValue && fill.Value.Equals(TerminalFill);
                    Color surface = solid && !header ? card : terminal;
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
    }
}
