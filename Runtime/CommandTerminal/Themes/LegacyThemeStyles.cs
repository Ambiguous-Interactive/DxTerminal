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
        private static readonly CustomStyleProperty<Color> TerminalFill = new("--terminal-bg");
        private static readonly CustomStyleProperty<Color> CardFill = new("--button-bg");

        private static readonly (CustomStyleProperty<Color> Text, CustomStyleProperty<Color>? Fill, string Black, string White)[] ActionColors =
        {
            (new("--button-text"), null, "dxt-card-black", "dxt-card-white"),
            (new("--input-text-color"), new CustomStyleProperty<Color>("--input-field-bg"), "dxt-field-black", "dxt-field-white"),
            (new("--button-selected-text"), new CustomStyleProperty<Color>("--button-selected-bg"), "dxt-choice-black", "dxt-choice-white"),
            (new("--button-hover-text"), new CustomStyleProperty<Color>("--button-hover-bg"), "dxt-hover-black", "dxt-hover-white"),
        };

        private static readonly CustomStyleProperty<Color>[] LegacyColors =
        {
            TerminalFill,
            CardFill,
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
                ApplyActionContrast(root, styles, semantic);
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

        private static void ApplyActionContrast(VisualElement root, ICustomStyle styles, bool semantic)
        {
            /*
                Resolve original values on the terminal. The overrides live on its Actions
                child so another style pass never measures our replacement as the original.
             */
            Color terminal = default;
            Color card = default;
            bool available = !semantic && styles.TryGetValue(TerminalFill, out terminal) && styles.TryGetValue(CardFill, out card);
            foreach ((CustomStyleProperty<Color> text, CustomStyleProperty<Color>? fill, string black, string white) in ActionColors)
            {
                ThemeContrast.ActionInk ink = ThemeContrast.ActionInk.Theme;
                if (available && styles.TryGetValue(text, out Color foreground))
                {
                    Color? layer = fill is CustomStyleProperty<Color> property && styles.TryGetValue(property, out Color color) ? color : null;
                    ink = ThemeContrast.ChooseActionInk(foreground, terminal, card, layer);
                }
                root.EnableInClassList(black, ink == ThemeContrast.ActionInk.Black);
                root.EnableInClassList(white, ink == ThemeContrast.ActionInk.White);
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
