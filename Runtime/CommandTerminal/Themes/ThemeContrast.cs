namespace WallstopStudios.DxCommandTerminal.Themes
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    internal static class ThemeContrast
    {
        private const double TextMinimum = 4.5;
        private const double OutlineMinimum = 3.0;

        internal static readonly IReadOnlyList<(string Foreground, string Background, double Minimum)> Pairs = Array.AsReadOnly(
            new (string, string, double)[]
            {
                ("ink", "surface", TextMinimum),
                ("ink", "input", TextMinimum),
                ("ink", "selection", TextMinimum),
                ("ink", "hover", TextMinimum),
                ("ink", "surface-raised", TextMinimum),
                ("ink-body", "surface", TextMinimum),
                ("ink-body", "surface-raised", TextMinimum),
                ("ink-muted", "surface", TextMinimum),
                ("ink-muted", "input", TextMinimum),
                ("ink-muted", "selection", TextMinimum),
                ("ink-muted", "hover", TextMinimum),
                ("accent", "input", TextMinimum),
                ("accent-soft", "surface", TextMinimum),
                ("accent-soft", "selection", TextMinimum),
                ("accent-soft", "hover", TextMinimum),
                ("on-accent", "accent", TextMinimum),
                ("warning", "surface", TextMinimum),
                ("warning", "surface-raised", TextMinimum),
                ("error-text", "surface", TextMinimum),
                ("error-text", "surface-raised", TextMinimum),
                ("error-text", "input", TextMinimum),
                ("syn-number", "surface", TextMinimum),
                ("syn-number", "input", TextMinimum),
                ("syn-string", "surface", TextMinimum),
                ("syn-string", "input", TextMinimum),
                ("syn-choice", "surface", TextMinimum),
                ("syn-choice", "input", TextMinimum),
                ("ink", "text-selection", TextMinimum),
                ("ink-body", "text-selection", TextMinimum),
                ("ink-muted", "text-selection", TextMinimum),
                ("accent-soft", "text-selection", TextMinimum),
                ("warning", "text-selection", TextMinimum),
                ("error-text", "text-selection", TextMinimum),
                ("syn-number", "text-selection", TextMinimum),
                ("syn-string", "text-selection", TextMinimum),
                ("syn-choice", "text-selection", TextMinimum),
                ("error", "surface", OutlineMinimum),
                ("error", "surface-raised", OutlineMinimum),
                ("accent", "surface", OutlineMinimum),
                ("selection-line", "surface", OutlineMinimum),
                ("error-line", "surface", OutlineMinimum),
                ("error-line", "input", OutlineMinimum),
            }
        );

        private static readonly (string Name, Color Color)[] Backdrops =
        {
            ("black", Color.black),
            ("mid gray", new Color(128f / 255f, 128f / 255f, 128f / 255f)),
            ("white", Color.white),
        };

        internal static (double Ratio, string Backdrop) Measure(Color foreground, Color surface, Color? backdropLayer, Color? control = null, Color? selection = null)
        {
            (double ratio, string backdrop, _, _) = MeasureComposite(foreground, surface, backdropLayer, control, selection);
            return (ratio, backdrop);
        }

        internal static (double Ratio, string Backdrop, Color Foreground, Color Background) MeasureComposite(
            Color foreground,
            Color surface,
            Color? backdropLayer,
            Color? control = null,
            Color? selection = null
        )
        {
            Color worstForeground = default;
            Color worstBackground = default;
            double worstRatio = double.PositiveInfinity;
            string worstBackdrop = string.Empty;
            foreach ((string name, Color game) in Backdrops)
            {
                Color baseColor = Over(surface, game);
                Color background = backdropLayer is Color layer ? Over(layer, baseColor) : baseColor;
                if (control is Color fill)
                {
                    background = Over(fill, background);
                }
                Color letters = Over(foreground, background);
                double ratio = Ratio(letters, background);
                if (selection is Color overlay)
                {
                    // Unity tints both the letters and the surface. Keep the weaker of the two states.
                    Color selectedLetters = Over(overlay, letters);
                    Color selectedFill = Over(overlay, background);
                    double selectedRatio = Ratio(selectedLetters, selectedFill);
                    if (selectedRatio < ratio)
                    {
                        ratio = selectedRatio;
                        letters = selectedLetters;
                        background = selectedFill;
                    }
                }
                if (ratio < worstRatio)
                {
                    worstRatio = ratio;
                    worstBackdrop = name;
                    worstForeground = letters;
                    worstBackground = background;
                }
            }

            return (worstRatio, worstBackdrop, worstForeground, worstBackground);
        }

        internal static Color ResultSurface(Color terminal, Color? hover, Color? selected)
        {
            if (terminal.a < 1f && (NeedsSolidSurface(terminal, null) || NeedsSolidSurface(terminal, hover) || NeedsSolidSurface(terminal, selected)))
            {
                // A single foreground cannot span both the brightest and the darkest game scenes.
                terminal.a = 1f;
            }
            return terminal;
        }

        internal static Color ControlSurface(Color terminal, Color card, Color hover, Color control)
        {
            Color surface = ResultSurface(terminal, card, hover);
            return ResultSurface(surface, control, null);
        }

        internal static Color WatchSurface(Color terminal, Color card, Color selected)
        {
            Color surface = ResultSurface(terminal, card, selected);
            // Prefer the theme's opaque card. If the card is translucent too, keep the panel color and make it solid.
            return surface.a != terminal.a && 1f <= card.a ? card : surface;
        }

        internal static bool CanTintLogMatches(Color ink, Color tint, Color panel, Color card, Color selection)
        {
            Color marked = Over(tint, ink);
            return 1f <= ink.a && Readable(null) && Readable(card);

            bool Readable(Color? row)
            {
                // Check the selection over the marked row and under the rich text overlay.
                return TextMinimum <= Measure(marked, panel, row, tint, selection).Ratio && TextMinimum <= Measure(ink, panel, row, selection, tint).Ratio;
            }
        }

        internal static bool IsReadable(Color foreground, Color terminal, Color? surface, Color? control = null)
        {
            return TextMinimum <= Measure(foreground, terminal, surface, control).Ratio;
        }

        internal static TextInk ChooseInk(Color foreground, Color terminal, Color? card, Color? control = null)
        {
            if (IsReadable(foreground, terminal, card, control))
            {
                return TextInk.Theme;
            }
            double dark = Measure(Color.black, terminal, card, control).Ratio;
            double light = Measure(Color.white, terminal, card, control).Ratio;
            return dark < light ? TextInk.White : TextInk.Black;
        }

        internal static Color FieldText(Color foreground, Color panel, Color field)
        {
            return ChooseInk(foreground, panel, field) switch
            {
                TextInk.Black => Color.black,
                TextInk.White => Color.white,
                _ => foreground,
            };
        }

        internal static (Color Command, Color Muted, Color Error) PreviewText(Color ink, Color error, Color terminal, Color card, Color? field)
        {
            ink = ChooseInk(ink, terminal, card, field) switch
            {
                TextInk.Black => Color.black,
                TextInk.White => Color.white,
                _ => ink,
            };
            error = LogInk(error, terminal, card, field);
            return (ink, ink, error);
        }

        internal static Color LogInk(Color ink, Color panel, Color? raised = null, Color? badge = null, bool marker = false, Color? selection = null)
        {
            double minimum = marker ? OutlineMinimum : TextMinimum;
            if (minimum <= Measure(ink, panel, raised, badge, selection).Ratio)
            {
                return ink;
            }

            /*
                Move a failing tint toward the stronger endpoint. Test the rounded
                eight-bit color so a channel rounded at draw time cannot drop it
                below the target. Keep the lightest change that passes.
             */
            double dark = Measure(Color.black, panel, raised, badge, selection).Ratio;
            double light = Measure(Color.white, panel, raised, badge, selection).Ratio;
            Color best = dark < light ? Color.white : Color.black;
            int endpoint = dark < light ? 255 : 0;
            int low = -1;
            int high = 255;
            while (low + 1 < high)
            {
                int step = (low + high) / 2;
                Color candidate = new(Mix(ink.r, step), Mix(ink.g, step), Mix(ink.b, step));
                if (minimum <= Measure(candidate, panel, raised, badge, selection).Ratio)
                {
                    best = candidate;
                    high = step;
                }
                else
                {
                    low = step;
                }
            }

            return best;

            float Mix(float channel, int step)
            {
                return (float)Math.Round(channel * (255 - step) + (endpoint * step / 255f)) / 255f;
            }
        }

        internal static double Linearize(double channel)
        {
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        private static bool NeedsSolidSurface(Color terminal, Color? fill)
        {
            return Measure(Color.black, terminal, fill).Ratio < TextMinimum && Measure(Color.white, terminal, fill).Ratio < TextMinimum;
        }

        private static Color Over(Color foreground, Color opaqueBackground)
        {
            float remaining = 1f - foreground.a;
            return new Color(
                foreground.r * foreground.a + opaqueBackground.r * remaining,
                foreground.g * foreground.a + opaqueBackground.g * remaining,
                foreground.b * foreground.a + opaqueBackground.b * remaining
            );
        }

        private static double Ratio(Color ink, Color fill)
        {
            double front = Luminance(ink);
            double back = Luminance(fill);
            return (Math.Max(front, back) + 0.05) / (Math.Min(front, back) + 0.05);
        }

        private static double Luminance(Color color)
        {
            return 0.2126 * Linearize(color.r) + 0.7152 * Linearize(color.g) + 0.0722 * Linearize(color.b);
        }

        internal enum TextInk
        {
            [Obsolete("Use Theme for the original foreground.")]
            Unknown = 0,
            Theme = 1,
            Black = 2,
            White = 3,
        }
    }
}
