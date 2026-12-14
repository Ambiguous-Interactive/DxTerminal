#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.Helper
{
    using System;
    using System.Collections.Generic;
    using Themes;
    using UnityEngine;

    internal readonly struct RoleContrast
    {
        internal readonly string Background;
        internal readonly string Backdrop;
        internal readonly double Ratio;
        internal readonly double Minimum;
        internal readonly double Lightness;

        private RoleContrast(string background, string backdrop, double ratio, double minimum, double lightness)
        {
            Background = background;
            Backdrop = backdrop;
            Ratio = ratio;
            Minimum = minimum;
            Lightness = lightness;
        }

        internal static Dictionary<string, RoleContrast> Measure(IReadOnlyDictionary<string, Color> roles)
        {
            Dictionary<string, RoleContrast> results = new(StringComparer.Ordinal);
            foreach ((string foreground, string background, double minimum) in ThemeContrast.Pairs)
            {
                Color? layer = string.Equals(background, "surface", StringComparison.Ordinal) ? null : roles[background];
                (double ratio, string backdrop, Color text, Color back) = ThemeContrast.MeasureComposite(roles[foreground], roles["surface"], layer);
                // A role can have both text and outline checks. Show the pair nearest its own limit.
                if (!results.TryGetValue(foreground, out RoleContrast prior) || ratio / minimum < prior.Ratio / prior.Minimum)
                {
                    results[foreground] = new RoleContrast(background, backdrop, ratio, minimum, Apca(text, back));
                }
            }
            return results;
        }

        internal static double Apca(Color foreground, Color background)
        {
            double text = Luminance(foreground);
            double back = Luminance(background);
            if (Math.Abs(back - text) < 0.0005)
            {
                return 0.0;
            }

            if (text < back)
            {
                double lighter = (Math.Pow(back, 0.56) - Math.Pow(text, 0.57)) * 1.14;
                return lighter < 0.1 ? 0 : (lighter - 0.027) * 100;
            }
            double darker = (Math.Pow(back, 0.65) - Math.Pow(text, 0.62)) * 1.14;
            return -0.1 < darker ? 0 : (darker + 0.027) * 100;
        }

        private static double Luminance(Color color)
        {
            double value = 0.2126729 * Math.Pow(color.r, 2.4) + 0.7151522 * Math.Pow(color.g, 2.4) + 0.0721750 * Math.Pow(color.b, 2.4);
            return value < 0.022 ? value + Math.Pow(0.022 - value, 1.414) : value;
        }
    }
}
#endif
