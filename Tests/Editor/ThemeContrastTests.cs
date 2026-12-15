namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text.RegularExpressions;
    using NUnit.Framework;
    using Themes;
    using UnityEngine;
#if UNITY_EDITOR
    using DxCommandTerminal.Editor.CustomEditors;
    using UnityEditor;
    using PackageInfo = UnityEditor.PackageManager.PackageInfo;
    using UnityEngine.UIElements;
#endif

    public sealed class ThemeContrastTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal/";
        private const string ThemeSheet = "Styles/Themes/DxThemes.uss";
        private const string HighContrastTheme = "dx-high-contrast-theme";
        private const double HighContrastTextMinimum = 7.0;
        private const double HighContrastOutlineMinimum = 4.5;
        private static readonly string[] ThemeClasses = { "dx-dark-theme", "dx-paper-theme", "phosphor-theme", HighContrastTheme };
        private static readonly Lazy<Dictionary<string, Dictionary<string, Rgb>>> Themes = new(LoadThemes);

        private static readonly (string Name, Rgb Color)[] Backdrops = { ("black", new Rgb(0x000000)), ("mid gray", new Rgb(0x808080)), ("white", new Rgb(0xFFFFFF)) };

        private static readonly (string Mode, double[,] Matrix)[] VisionModels =
        {
            (
                "normal",
                new double[,]
                {
                    { 1, 0, 0 },
                    { 0, 1, 0 },
                    { 0, 0, 1 },
                }
            ),
            // Machado et al. (2009), full severity, https://doi.org/10.1109/TVCG.2009.113
            (
                "protan",
                new double[,]
                {
                    { 0.152286, 1.052583, -0.204868 },
                    { 0.114503, 0.786281, 0.099216 },
                    { -0.003882, -0.048116, 1.051998 },
                }
            ),
            (
                "deutan",
                new double[,]
                {
                    { 0.367322, 0.860646, -0.227968 },
                    { 0.280085, 0.672501, 0.047413 },
                    { -0.011820, 0.042940, 0.968881 },
                }
            ),
            (
                "tritan",
                new double[,]
                {
                    { 1.255528, -0.076749, -0.178779 },
                    { -0.078411, 0.930809, 0.147602 },
                    { 0.004733, 0.691367, 0.303900 },
                }
            ),
        };

        private static Dictionary<string, Dictionary<string, Rgb>> LoadThemes()
        {
#if UNITY_EDITOR
            PackageInfo package = PackageInfo.FindForAssetPath(PackageRoot + ThemeSheet);
            string sheet = File.ReadAllText(Path.Combine(package.resolvedPath, ThemeSheet));
#else
            using StreamReader reader = new(typeof(ThemeContrastTests).Assembly.GetManifestResourceStream(ThemeSheet));
            string sheet = reader.ReadToEnd();
#endif
            Dictionary<string, Dictionary<string, Rgb>> themes = ParseThemes(sheet);
            Assert.That(themes.Keys, Is.EquivalentTo(ThemeClasses));
            return themes;
        }

        private static Dictionary<string, Dictionary<string, Rgb>> ParseThemes(string sheet)
        {
            sheet = Regex.Replace(sheet, @"/\*[\s\S]*?\*/", string.Empty);
            Dictionary<string, Dictionary<string, Rgb>> themes = new(StringComparer.Ordinal);
            foreach (Match block in Regex.Matches(sheet, @"^\.([a-z0-9-]+)\s*\{([^}]*)\}", RegexOptions.Multiline))
            {
                string themeClass = block.Groups[1].Value;
                Dictionary<string, Rgb> roles = new(StringComparer.Ordinal);
                foreach (string declaration in block.Groups[2].Value.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(declaration))
                    {
                        continue;
                    }

                    Match literal = Regex.Match(declaration.Trim(), @"^--([a-z-]+):\s*rgba\(([^)]*)\)$");
                    Assert.That(literal.Success, Is.True, $"{themeClass}: {declaration}");
                    string token = literal.Groups[1].Value;
                    string[] components = literal.Groups[2].Value.Split(',');
                    Assert.That(components.Length, Is.EqualTo(4), $"{themeClass} --{token}");
                    double alpha = double.Parse(components[3], CultureInfo.InvariantCulture);
                    Assert.That(alpha, Is.InRange(0.0, 1.0), $"{themeClass} --{token} alpha");
                    roles.Add(
                        token,
                        new Rgb(
                            byte.Parse(components[0], CultureInfo.InvariantCulture) / 255.0,
                            byte.Parse(components[1], CultureInfo.InvariantCulture) / 255.0,
                            byte.Parse(components[2], CultureInfo.InvariantCulture) / 255.0,
                            alpha
                        )
                    );
                }

                themes.Add(themeClass, roles);
            }

            return themes;
        }

        private static IEnumerable<TestCaseData> ContrastCases()
        {
            foreach (string theme in ThemeClasses)
            {
                foreach ((string foreground, string background, double minimum) in ThemeContrast.Pairs)
                {
                    yield return new TestCaseData(theme, foreground, background, minimum);
                }
            }
        }

        private static IEnumerable<TestCaseData> HighContrastCases()
        {
            foreach ((string foreground, string background, double minimum) in ThemeContrast.Pairs)
            {
                double required = minimum < HighContrastOutlineMinimum ? HighContrastOutlineMinimum : HighContrastTextMinimum;
                yield return new TestCaseData(foreground, background, required);
            }

            yield return new TestCaseData("line", "surface", HighContrastOutlineMinimum);
        }

        private static double Apca(Rgb foreground, Rgb background)
        {
            double text = foreground.ApcaLuminance();
            double back = background.ApcaLuminance();
            if (Math.Abs(back - text) < 0.0005)
            {
                return 0.0;
            }

            if (text < back)
            {
                double lighterBackground = (Math.Pow(back, 0.56) - Math.Pow(text, 0.57)) * 1.14;
                return lighterBackground < 0.1 ? 0.0 : (lighterBackground - 0.027) * 100;
            }

            double darkerBackground = (Math.Pow(back, 0.65) - Math.Pow(text, 0.62)) * 1.14;
            return -0.1 < darkerBackground ? 0.0 : (darkerBackground + 0.027) * 100;
        }

        private static (double Ratio, string Result) MeasureContrast(string theme, string foregroundRole, string backgroundRole)
        {
            Dictionary<string, Rgb> colors = Themes.Value[theme];
            Color? layer = string.Equals(backgroundRole, "surface", StringComparison.Ordinal) ? null : colors["dxt-" + backgroundRole].ToColor();
            (double worstRatio, string worstBackdrop) = ThemeContrast.Measure(colors["dxt-" + foregroundRole].ToColor(), colors["dxt-surface"].ToColor(), layer);
            double weakestLc = double.PositiveInfinity;
            string weakestBackdrop = string.Empty;
            foreach ((string backdrop, Rgb game) in Backdrops)
            {
                Rgb surface = colors["dxt-surface"].Over(game);
                Rgb background = string.Equals(backgroundRole, "surface", StringComparison.Ordinal) ? surface : colors["dxt-" + backgroundRole].Over(surface);
                Rgb foreground = colors["dxt-" + foregroundRole].Over(background);
                double lc = Apca(foreground, background);
                if (Math.Abs(lc) < Math.Abs(weakestLc))
                {
                    weakestLc = lc;
                    weakestBackdrop = backdrop;
                }
            }

            string pair = $"{theme} {foregroundRole} on {backgroundRole}";
            TestContext.WriteLine(FormattableString.Invariant($"{pair} on {weakestBackdrop}: APCA Lc {weakestLc:F1} (advisory)"));
            string result = FormattableString.Invariant($"{pair} on {worstBackdrop}: {worstRatio:F2}:1");
            TestContext.WriteLine(result);
            return (worstRatio, result);
        }

        private static void AssertControlText(string role, string layer, string panelControl)
        {
            int count = 0;
            List<string> failed = new();
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }

                    ++count;
                    Color panel = colors["terminal-bg"].ToColor();
                    Color? fill = layer == null ? null : colors[layer].ToColor();
                    Color original = colors[role].ToColor();
                    panel = ThemeContrast.ControlSurface(panel, colors["button-bg"].ToColor(), colors["button-hover-bg"].ToColor(), colors[panelControl].ToColor());
                    Color ink = ThemeContrast.ChooseInk(original, panel, fill) switch
                    {
                        ThemeContrast.TextInk.Black => Color.black,
                        ThemeContrast.TextInk.White => Color.white,
                        _ => original,
                    };
                    if (4.5 <= ThemeContrast.Measure(original, panel, fill).Ratio)
                    {
                        Assert.That(ink, Is.EqualTo(original), theme.Key);
                    }
                    if (ThemeContrast.Measure(ink, panel, fill).Ratio < 4.5)
                    {
                        failed.Add(theme.Key);
                    }
                }
            }

            Assert.That(count, Is.EqualTo(124));
            Assert.That(failed, Is.Empty, $"{failed.Count} Classic themes failed for {role} over {layer}. {string.Join(", ", failed)}");
        }

        private static IEnumerable<string> ClassicSheets()
        {
#if UNITY_EDITOR
            PackageInfo package = PackageInfo.FindForAssetPath(PackageRoot + ThemeSheet);
            string folder = Path.Combine(package.resolvedPath, "Styles", "Themes");
            foreach (string path in Directory.EnumerateFiles(folder, "*.uss"))
            {
                yield return File.ReadAllText(path);
            }
#else
            System.Reflection.Assembly assembly = typeof(ThemeContrastTests).Assembly;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (name.StartsWith("Styles/Themes/", StringComparison.Ordinal) && name.EndsWith(".uss", StringComparison.Ordinal))
                {
                    using StreamReader reader = new(assembly.GetManifestResourceStream(name));
                    yield return reader.ReadToEnd();
                }
            }
#endif
        }

        private static double CardContrast(Rgb text, Rgb terminal, Rgb card, Rgb? layer, Rgb? selection = null)
        {
            double worst = double.PositiveInfinity;
            foreach ((string _, Rgb game) in Backdrops)
            {
                Rgb surface = card.Over(terminal.Over(game));
                Rgb background = layer?.Over(surface) ?? surface;
                Rgb letters = text.Over(background);
                Measure(letters, background);
                if (selection is Rgb overlay)
                {
                    Measure(overlay.Over(letters), overlay.Over(background));
                }
            }

            void Measure(Rgb ink, Rgb fill)
            {
                double back = fill.Luminance();
                double front = ink.Luminance();
                worst = Math.Min(worst, (Math.Max(front, back) + 0.05) / (Math.Min(front, back) + 0.05));
            }
            return worst;
        }

        [TestCase("ink-body", false, 4.5)]
        [TestCase("ink-muted", false, 4.5)]
        [TestCase("ink", true, 4.5)]
        [TestCase("accent", false, 3.0)]
        [TestCase("accent", true, 3.0)]
        public void SemanticTraceActionsAndTimestampsStayReadableOnRaisedRows(string role, bool hover, double minimum)
        {
            int count = 0;
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (!colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }
                    ++count;
                    double required = minimum;
                    if (string.Equals(theme.Key, HighContrastTheme, StringComparison.Ordinal))
                    {
                        required = minimum < HighContrastOutlineMinimum ? HighContrastOutlineMinimum : HighContrastTextMinimum;
                    }
                    Rgb? fill = hover ? colors["dxt-hover"] : null;
                    double ratio = CardContrast(colors["dxt-" + role], colors["dxt-surface"], colors["dxt-surface-raised"], fill);
                    Assert.That(ratio, Is.GreaterThanOrEqualTo(required), theme.Key);
                }
            }
            Assert.That(count, Is.EqualTo(6));
        }

        [TestCase("text-message", false)]
        [TestCase("text-shell", false)]
        [TestCase("text-error", false)]
        [TestCase("text-warning", false)]
        [TestCase("text-input-echo", false)]
        [TestCase("caret-color", false)]
        [TestCase("button-text", false)]
        [TestCase("text-shell", true)]
        [TestCase("text-error", true)]
        [TestCase("text-message", true)]
        [TestCase("caret-color", true)]
        [TestCase("button-text", true)]
        public void ClassicLogRowsStayReadableOnEveryBackdrop(string text, bool expanded)
        {
            int count = 0;
            int changed = 0;
            List<string> failures = new();
            bool marker = string.Equals(text, "caret-color", StringComparison.Ordinal);
            bool badge = string.Equals(text, "button-text", StringComparison.Ordinal);
            double threshold = marker ? 3.0 : 4.5;
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }

                    ++count;
                    Color panel = colors["terminal-bg"].ToColor();
                    Color surface = ThemeContrast.ResultSurface(panel, colors["button-bg"].ToColor(), null);
                    Assert.That(surface.a, Is.EqualTo(string.Equals(theme.Key, "slime-theme", StringComparison.Ordinal) ? 1f : panel.a), theme.Key);
                    Rgb background = new(surface.r, surface.g, surface.b, surface.a);
                    Rgb card = expanded ? colors["button-bg"] : new Rgb(0, 0);
                    Rgb? badgeFill = badge ? colors["button-bg"] : null;
                    Rgb original = colors[text];
                    Rgb overlay = colors.TryGetValue("text-selection-overlay", out Rgb tint) ? tint : new Rgb(0x7CA7E1, 0.10);
                    Rgb? selection = badge || marker ? null : overlay;
                    double before = CardContrast(original, background, card, badgeFill, selection);
                    Color result = ThemeContrast.LogInk(original.ToColor(), surface, expanded ? card.ToColor() : null, badgeFill?.ToColor(), marker, selection?.ToColor());
                    Assert.That(result.Equals(original.ToColor()), Is.EqualTo(threshold <= before), theme.Key + " " + text);
                    if (before < threshold)
                    {
                        ++changed;
                    }

                    Rgb actual = new(result.r, result.g, result.b, result.a);
                    double after = CardContrast(actual, background, card, badgeFill, selection);
                    if (after < threshold)
                    {
                        failures.Add($"{theme.Key} {text} ({before:F2} to {after:F2})");
                    }
                }
            }

            Assert.That(count, Is.EqualTo(124));
            TestContext.WriteLine($"{text} on expanded={expanded} changed for {changed} of {count} Classic sheets.");
            Assert.That(failures, Is.Empty, string.Join(", ", failures));
        }

        [Test]
        public void ASelectedSearchResultMustRemainReadableOnEachRow()
        {
            Color tint = new(1f, 1f, 1f, 41f / 255f);
            Color selection = new(1f, 1f, 1f, 0.10f);
            Color gray = new(0.35f, 0.35f, 0.35f);
            Assert.That(ThemeContrast.CanTintLogMatches(Color.white, tint, Color.black, Color.black, selection), Is.True);
            Assert.That(ThemeContrast.CanTintLogMatches(Color.white, tint, gray, Color.black, selection), Is.False);
            Assert.That(ThemeContrast.CanTintLogMatches(Color.white, tint, Color.black, gray, selection), Is.False);
        }

        [Test]
        public void ClassicSearchUsesUnderlinesWhenTintWouldObscureTheHit()
        {
            int sheets = 0;
            int underlines = 0;
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }
                    ++sheets;
                    Rgb ink = colors["input-text-color"];
                    Color text = ink.ToColor();
                    Color tint = new(text.r, text.g, text.b, 41f / 255f);
                    Rgb card = colors["button-bg"];
                    Color surface = ThemeContrast.ResultSurface(colors["terminal-bg"].ToColor(), card.ToColor(), null);
                    Rgb panel = new(surface.r, surface.g, surface.b, surface.a);
                    Rgb mark = new(tint.r, tint.g, tint.b, tint.a);
                    Rgb selection = colors.TryGetValue("text-selection-overlay", out Rgb configured) ? configured : new Rgb(0x7CA7E1, 0.10);
                    bool readable = Visible(new Rgb(0, 0)) && Visible(card);
                    bool Visible(Rgb row)
                    {
                        return 4.5 <= CardContrast(mark.Over(ink), panel, row, mark, selection) && 4.5 <= CardContrast(ink, panel, row, selection, mark);
                    }
                    bool useTint = ThemeContrast.CanTintLogMatches(text, tint, surface, card.ToColor(), selection.ToColor());
                    Assert.That(useTint, Is.EqualTo(readable), theme.Key);
                    if (!useTint)
                    {
                        ++underlines;
                    }
                }
            }
            Assert.That(sheets, Is.EqualTo(124));
            Assert.That(underlines, Is.GreaterThan(0).And.LessThan(sheets));
            TestContext.WriteLine($"Underline search hits in {underlines} of {sheets} Classic sheets.");
        }

        [TestCase("text-shell", null)]
        [TestCase("text-message", null)]
        [TestCase("input-text-color", null)]
        [TestCase("input-text-color", "input-field-bg")]
        [TestCase("text-shell", "input-field-bg")]
        [TestCase("input-text-color", "button-bg")]
        [TestCase("button-text", "button-bg")]
        [TestCase("text-shell", "button-bg")]
        [TestCase("text-warning", "button-bg")]
        [TestCase("text-error", "button-bg")]
        [TestCase("button-hover-text", "button-hover-bg")]
        public void ClassicHeaderKeepsEachTextRoleReadable(string role, string layer)
        {
            AssertControlText(role, layer, "input-field-bg");
        }

        [TestCase("input-text-color", null)]
        [TestCase("text-shell", null)]
        [TestCase("button-text", "button-bg")]
        [TestCase("button-selected-text", "button-selected-bg")]
        [TestCase("button-hover-text", "button-hover-bg")]
        public void ClassicCompletionTextFollowsTheSuggestionState(string role, string layer)
        {
            AssertControlText(role, layer, "button-selected-bg");
        }

        [TestCase("input-text-color")]
        [TestCase("text-shell")]
        [TestCase("text-error")]
        [TestCase("caret-color")]
        public void ClassicCommandTextStaysReadableInsideTheInputField(string role)
        {
            int count = 0;
            List<string> failed = new();
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }

                    ++count;
                    Color panel = colors["terminal-bg"].ToColor();
                    Color fill = colors["input-field-bg"].ToColor();
                    Color original = colors[role].ToColor();
                    Color ink = string.Equals(role, "text-error", StringComparison.Ordinal)
                        ? ThemeContrast.LogInk(original, panel, fill)
                        : ThemeContrast.FieldText(original, panel, fill);
                    if (4.5 <= ThemeContrast.Measure(original, panel, fill).Ratio)
                    {
                        Assert.That(ink, Is.EqualTo(original), theme.Key);
                    }
                    if (ThemeContrast.Measure(ink, panel, fill).Ratio < 4.5)
                    {
                        failed.Add(theme.Key);
                    }
                }
            }

            Assert.That(count, Is.EqualTo(124));
            Assert.That(failed, Is.Empty, $"{failed.Count} Classic themes failed for {role} in the input field. {string.Join(", ", failed)}");
        }

        [Test]
        public void ClassicActionPreviewsKeepEveryInlineTokenReadable()
        {
            int count = 0;
            List<string> failures = new();
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }

                    ++count;
                    Color panel = colors["terminal-bg"].ToColor();
                    Color card = colors["button-bg"].ToColor();
                    Color field = colors["input-field-bg"].ToColor();
                    Color ink = colors["input-text-color"].ToColor();
                    Color error = colors["text-error"].ToColor();
                    (Color command, Color muted, Color invalid) = ThemeContrast.PreviewText(ink, error, panel, card, field);
                    Assert.That(muted, Is.EqualTo(command), theme.Key);
                    if (4.5 <= ThemeContrast.Measure(ink, panel, card, field).Ratio)
                    {
                        Assert.That(command, Is.EqualTo(ink), theme.Key);
                    }
                    if (4.5 <= ThemeContrast.Measure(error, panel, card, field).Ratio)
                    {
                        Assert.That(invalid, Is.EqualTo(error), theme.Key);
                    }
                    if (ThemeContrast.Measure(command, panel, card, field).Ratio < 4.5 || ThemeContrast.Measure(invalid, panel, card, field).Ratio < 4.5)
                    {
                        failures.Add(theme.Key);
                    }
                }
            }

            Assert.That(count, Is.EqualTo(124));
            Assert.That(failures, Is.Empty, string.Join(", ", failures));
        }

        [TestCase("input-text-color", null)]
        [TestCase("text-shell", null)]
        [TestCase("text-error", null)]
        [TestCase("button-text", null)]
        [TestCase("button-hover-text", "button-hover-bg")]
        [TestCase("input-text-color", "input-field-bg")]
        [TestCase("button-selected-text", "button-selected-bg")]
        public void ClassicCardsAndValidationKeepReadableThemeInkAndCorrectLowContrast(string text, string fill)
        {
            int count = 0;
            int corrections = 0;
            List<string> failures = new();
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }
                    ++count;
                    Rgb card = colors["button-bg"];
                    Rgb background = colors["terminal-bg"];
                    Color panel = ThemeContrast.ResultSurface(background.ToColor(), card.ToColor(), null);
                    Rgb terminal = new(panel.r, panel.g, panel.b, panel.a);
                    Rgb? layer = fill == null ? null : colors[fill];
                    Rgb original = colors[text];
                    double before = CardContrast(original, terminal, card, layer);
                    ThemeContrast.TextInk ink = ThemeContrast.ChooseInk(original.ToColor(), terminal.ToColor(), card.ToColor(), layer?.ToColor());
                    Assert.That(ink == ThemeContrast.TextInk.Theme, Is.EqualTo(4.5 <= before), theme.Key + " " + text);
                    if (ink != ThemeContrast.TextInk.Theme)
                    {
                        ++corrections;
                    }
                    Rgb result = ink switch
                    {
                        ThemeContrast.TextInk.Black => new Rgb(0),
                        ThemeContrast.TextInk.White => new Rgb(0xFFFFFF),
                        _ => original,
                    };
                    if (CardContrast(result, terminal, card, layer) < 4.5)
                    {
                        failures.Add($"{theme.Key} {text} ({before:F2})");
                    }
                }
            }
            Assert.That(count, Is.EqualTo(124));
            TestContext.WriteLine($"{text} changed for {corrections} of {count} Classic sheets.");
            Assert.That(failures, Is.Empty, string.Join(", ", failures));
        }

        [TestCase("dx-dark-theme")]
        [TestCase("dx-paper-theme")]
        [TestCase("phosphor-theme")]
        [TestCase(HighContrastTheme)]
        [TestCase("dimmed-theme")]
        [TestCase("eldritch-horror-theme")]
        public void NativeSelectionKeepsTheInkVisibleOverThePanelAndInput(string theme)
        {
            Dictionary<string, Rgb> colors = null;
            foreach (string sheet in ClassicSheets())
            {
                if (ParseThemes(sheet).TryGetValue(theme, out colors))
                {
                    break;
                }
            }
            Assert.That(colors, Is.Not.Null, theme);
            Rgb overlay = colors["text-selection-overlay"];
            double minimum = string.Equals(theme, HighContrastTheme, StringComparison.Ordinal) ? HighContrastTextMinimum : 4.5;
            foreach ((string backdrop, Rgb game) in Backdrops)
            {
                Rgb panel = colors["dxt-surface"].Over(game);
                foreach (Rgb surface in new[] { panel, colors["dxt-input"].Over(panel), colors["dxt-surface-raised"].Over(panel) })
                {
                    Rgb fill = overlay.Over(surface);
                    foreach ((string foreground, string background, _) in ThemeContrast.Pairs)
                    {
                        if (!string.Equals(background, "text-selection", StringComparison.Ordinal))
                        {
                            continue;
                        }
                        Rgb ink = overlay.Over(colors["dxt-" + foreground].Over(surface));
                        (double ratio, _) = ThemeContrast.Measure(ink.ToColor(), fill.ToColor(), null);
                        Assert.That(ratio, Is.GreaterThanOrEqualTo(minimum), $"{theme} {foreground} on {backdrop}");
                    }
                }
            }
        }

        [TestCase("button-text", null)]
        [TestCase("button-hover-text", "button-hover-bg")]
        [TestCase("button-selected-text", "button-selected-bg")]
        public void ClassicQuickLaunchKeepsLegibleNamesHelpAndHints(string text, string fill)
        {
            int count = 0;
            int opacityChanges = 0;
            List<string> failures = new();
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }
                    ++count;
                    Rgb terminal = colors["terminal-bg"];
                    Rgb? layer = fill == null ? null : colors[fill];
                    Rgb name = colors[text];
                    Rgb detail = colors["text-shell"];
                    Rgb clear = new(0, 0);
                    Color panel = terminal.ToColor();
                    Color result = ThemeContrast.ResultSurface(panel, colors["button-hover-bg"].ToColor(), colors["button-selected-bg"].ToColor());
                    Assert.That(result.r, Is.EqualTo(panel.r));
                    Assert.That(result.g, Is.EqualTo(panel.g));
                    Assert.That(result.b, Is.EqualTo(panel.b));
                    if (panel.a != result.a)
                    {
                        ++opacityChanges;
                        Assert.That(result.a, Is.EqualTo(1f));
                    }
                    Rgb surface = new(result.r, result.g, result.b, result.a);
                    ThemeContrast.TextInk ink = ThemeContrast.ChooseInk(name.ToColor(), result, layer?.ToColor());
                    Rgb label = ink switch
                    {
                        ThemeContrast.TextInk.Black => new Rgb(0),
                        ThemeContrast.TextInk.White => new Rgb(0xFFFFFF),
                        _ => name,
                    };
                    bool keepDetail = ThemeContrast.IsReadable(detail.ToColor(), result, layer?.ToColor());
                    Assert.That(ink == ThemeContrast.TextInk.Theme, Is.EqualTo(4.5 <= CardContrast(name, surface, clear, layer)), theme.Key + " name");
                    Assert.That(keepDetail, Is.EqualTo(4.5 <= CardContrast(detail, surface, clear, layer)), theme.Key + " detail");
                    Rgb note = keepDetail ? detail : label;
                    if (CardContrast(label, surface, clear, layer) < 4.5)
                    {
                        failures.Add(theme.Key + " name");
                    }
                    if (CardContrast(note, surface, clear, layer) < 4.5)
                    {
                        failures.Add(theme.Key + " detail");
                    }
                }
            }
            Assert.That(count, Is.EqualTo(124));
            Assert.That(failures, Is.Empty, string.Join(", ", failures));
            Assert.That(opacityChanges, Is.EqualTo(6));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TranslucentWatchRowsAndPinsCanUseOneInkOnLightAndDarkScenes(bool pin)
        {
            Rgb panel = new(0x7A7A7A, 0.2);
            Rgb button = new(0x7A7A7A, 0.2);
            Rgb? fill = pin ? button : null;
            Color terminal = panel.ToColor();
            Color card = button.ToColor();
            Color background = ThemeContrast.WatchSurface(terminal, card, card);
            Rgb surface = new(background.r, background.g, background.b, background.a);
            ThemeContrast.TextInk ink = ThemeContrast.ChooseInk(Color.white, background, fill?.ToColor());
            Rgb result = ink == ThemeContrast.TextInk.Black ? new Rgb(0) : new Rgb(0xFFFFFF);
            Assert.That(CardContrast(result, surface, new Rgb(0, 0), fill), Is.GreaterThanOrEqualTo(4.5));
            Assert.That(ink, Is.EqualTo(ThemeContrast.TextInk.Black));
            Assert.That(background.a, Is.EqualTo(1f));
        }

        [TestCase("text-message", null)]
        [TestCase("text-shell", null)]
        [TestCase("text-input-echo", null)]
        [TestCase("button-text", "button-bg")]
        [TestCase("button-selected-text", "button-selected-bg")]
        public void ClassicWatchesKeepReadableColorsInGridAndOverlay(string text, string fill)
        {
            int count = 0;
            List<string> failures = new();
            foreach (string source in ClassicSheets())
            {
                foreach (KeyValuePair<string, Dictionary<string, Rgb>> theme in ParseThemes(source))
                {
                    Dictionary<string, Rgb> colors = theme.Value;
                    if (colors.ContainsKey("dxt-ink"))
                    {
                        continue;
                    }
                    ++count;
                    Rgb terminal = colors["terminal-bg"];
                    Rgb? layer = fill == null ? null : colors[fill];
                    Rgb original = colors[text];
                    Rgb card = colors["button-bg"];
                    Color background = ThemeContrast.WatchSurface(terminal.ToColor(), card.ToColor(), colors["button-selected-bg"].ToColor());
                    Rgb surface = new(background.r, background.g, background.b, background.a);
                    ThemeContrast.TextInk ink = ThemeContrast.ChooseInk(original.ToColor(), surface.ToColor(), layer?.ToColor());
                    Assert.That(ink == ThemeContrast.TextInk.Theme, Is.EqualTo(4.5 <= CardContrast(original, surface, new Rgb(0, 0), layer)), theme.Key + " " + text);
                    Rgb result = ink switch
                    {
                        ThemeContrast.TextInk.Black => new Rgb(0),
                        ThemeContrast.TextInk.White => new Rgb(0xFFFFFF),
                        _ => original,
                    };
                    if (CardContrast(result, surface, new Rgb(0, 0), layer) < 4.5)
                    {
                        failures.Add(theme.Key + " " + text);
                    }
                }
            }
            Assert.That(count, Is.EqualTo(124));
            Assert.That(failures, Is.Empty, string.Join(", ", failures));
        }

        [Test]
        public void NewThemeAssetGeneratesEveryDxDarkColor()
        {
            TerminalThemeAsset asset = TerminalThemeAsset.CreateSemantic();
            try
            {
                asset.name = "sample";
                Dictionary<string, Rgb> roles = ParseThemes(asset.BuildUss())["sample-theme"];
                Assert.That(roles, Is.EquivalentTo(Themes.Value["dx-dark-theme"]));
            }
            finally
            {
#if UNITY_EDITOR
                UnityEngine.Object.DestroyImmediate(asset);
#endif
            }
        }

        [Test]
        public void ContrastRejectsTextThatOnlyPassesOnDarkBackdrops()
        {
            Color surface = new(13f / 255f, 17f / 255f, 23f / 255f, 0.94f);
            Color error = new(236f / 255f, 70f / 255f, 97f / 255f);
            (double ratio, string backdrop) = ThemeContrast.Measure(error, surface, null);
            Assert.That(backdrop, Is.EqualTo("white"));
            Assert.That(ratio, Is.EqualTo(4.41).Within(0.01));
        }

        [TestCaseSource(nameof(ContrastCases))]
        public void RolesMeetContrastMinimum(string theme, string foregroundRole, string backgroundRole, double minimum)
        {
            (double ratio, string result) = MeasureContrast(theme, foregroundRole, backgroundRole);
            Assert.That(ratio, Is.GreaterThanOrEqualTo(minimum), result);
        }

        // Xbox Accessibility Guideline 102 asks a high-contrast mode for 7:1 text.
        [TestCaseSource(nameof(HighContrastCases))]
        public void HighContrastRolesMeetEnhancedContrast(string foregroundRole, string backgroundRole, double minimum)
        {
            (double ratio, string result) = MeasureContrast(HighContrastTheme, foregroundRole, backgroundRole);
            Assert.That(ratio, Is.GreaterThanOrEqualTo(minimum), result);
        }

        [TestCase("dx-dark-theme")]
        [TestCase("dx-paper-theme")]
        [TestCase("phosphor-theme")]
        [TestCase(HighContrastTheme)]
        public void WidgetVariablesMatchSemanticRoles(string theme)
        {
            Dictionary<string, Rgb> colors = Themes.Value[theme];
            (string Widget, string Role)[] mappings =
            {
                ("terminal-bg", "surface"),
                ("button-bg", "surface-raised"),
                ("input-field-bg", "input"),
                ("button-selected-bg", "selection"),
                ("button-hover-bg", "hover"),
                ("scroll-bg", "surface"),
                ("scroll-color", "ink-muted"),
                ("scroll-inverse-bg", "ink-muted"),
                ("scroll-active-bg", "ink-body"),
                ("button-text", "ink-body"),
                ("button-selected-text", "ink"),
                ("button-hover-text", "ink"),
                ("input-text-color", "ink"),
                ("text-message", "ink-body"),
                ("text-warning", "warning"),
                ("text-input-echo", "accent-soft"),
                ("text-shell", "ink-muted"),
                ("text-error", "error-text"),
                ("caret-color", "accent"),
            };
            foreach ((string widget, string role) in mappings)
            {
                Assert.That(colors[widget], Is.EqualTo(colors["dxt-" + role]), $"{theme} --{widget}");
            }

            Assert.That(colors.ContainsKey("dxt-line"), Is.True, $"{theme} needs a separator color");
        }

        [TestCase("dx-dark-theme", "syn-number", "syn-string", false)]
        [TestCase("dx-dark-theme", "syn-number", "syn-choice", false)]
        [TestCase("dx-dark-theme", "syn-number", "error-text", false)]
        [TestCase("dx-dark-theme", "syn-string", "syn-choice", false)]
        [TestCase("dx-dark-theme", "syn-string", "error-text", false)]
        [TestCase("dx-dark-theme", "syn-choice", "error-text", false)]
        [TestCase("dx-paper-theme", "syn-number", "syn-string", false)]
        [TestCase("dx-paper-theme", "syn-number", "syn-choice", false)]
        [TestCase("dx-paper-theme", "syn-string", "syn-choice", false)]
        [TestCase("dx-paper-theme", "syn-choice", "error-text", false)]
        [TestCase("dx-paper-theme", "syn-number", "error-text", false)]
        // The Paper error keeps its glyph and underline below the usual CVD minimum.
        [TestCase("dx-paper-theme", "syn-string", "error-text", true)]
        [TestCase("phosphor-theme", "syn-number", "error-text", false)]
        [TestCase("phosphor-theme", "syn-choice", "error-text", false)]
        [TestCase(HighContrastTheme, "syn-number", "syn-string", false)]
        [TestCase(HighContrastTheme, "syn-number", "syn-choice", false)]
        [TestCase(HighContrastTheme, "syn-number", "error-text", false)]
        [TestCase(HighContrastTheme, "syn-string", "syn-choice", false)]
        [TestCase(HighContrastTheme, "syn-string", "error-text", false)]
        [TestCase(HighContrastTheme, "syn-choice", "error-text", false)]
        public void SyntaxHuesMeetDistanceMinimum(string theme, string first, string second, bool errorUnderline)
        {
            Dictionary<string, Rgb> colors = Themes.Value[theme];
            foreach ((string backdrop, Rgb game) in Backdrops)
            {
                Rgb surface = colors["dxt-surface"].Over(game);
                Rgb input = colors["dxt-input"].Over(surface);
                foreach ((string background, Rgb color) in new[] { ("input", input), ("surface", surface) })
                {
                    Rgb firstColor = colors["dxt-" + first].Over(color);
                    Rgb secondColor = colors["dxt-" + second].Over(color);
                    foreach ((string mode, double[,] matrix) in VisionModels)
                    {
                        double minimum =
                            string.Equals(mode, "normal", StringComparison.Ordinal) ? 15.0
                            : errorUnderline ? 6.0
                            : 8.0;
                        double distance = firstColor.OkLabDistance(secondColor, matrix);
                        string result = FormattableString.Invariant($"{theme} {first}/{second} on {background} over {backdrop}, {mode}: {distance:F2}");
                        TestContext.WriteLine(result);
                        Assert.That(distance, Is.GreaterThanOrEqualTo(minimum), result);
                    }
                }
            }
        }

        // The renderer milestones own the weight and italic cues.
        [TestCase("dx-paper-theme", "syn-choice", "ink")]
        [TestCase("phosphor-theme", "syn-choice", "ink")]
        [TestCase("phosphor-theme", "syn-number", "ink-body")]
        [TestCase("phosphor-theme", "syn-string", "ink-body")]
        public void CueBasedSyntaxUsesTheSharedInk(string theme, string syntax, string ink)
        {
            Dictionary<string, Rgb> colors = Themes.Value[theme];
            Assert.That(colors["dxt-" + syntax], Is.EqualTo(colors["dxt-" + ink]));
        }

#if UNITY_EDITOR
        [TestCase("ClassicThemes", 126)]
        [TestCase("Large", 63)]
        [TestCase("Medium", 26)]
        public void ClassicThemePacksExposeOneChoicePerStylesheet(string packName, int count)
        {
            string packPath = PackageRoot + $"Packs/Themes/{packName}.asset";
            TerminalThemePack pack = AssetDatabase.LoadAssetAtPath<TerminalThemePack>(packPath);
            Assert.That(pack != null, Is.True, packPath);
            Assert.That(pack.Themes.Count, Is.EqualTo(count));
            Assert.That(pack.ThemeNames.Count, Is.EqualTo(count));
            Assert.That(pack.ThemeNames, Is.Unique);
            PackageInfo package = PackageInfo.FindForAssetPath(packPath);
            for (int index = 0; index < count; ++index)
            {
                StyleSheet sheet = pack.Themes[index];
                Assert.That(sheet != null, Is.True, $"Missing stylesheet {index}");
                string sheetPath = AssetDatabase.GetAssetPath(sheet);
                string filePath = Path.Combine(package.resolvedPath, sheetPath.Substring(PackageRoot.Length));
                string css = File.ReadAllText(filePath);
                Match rule = Regex.Match(css, @"^\.([a-z0-9-]+)\s*\{", RegexOptions.Multiline);
                Assert.That(rule.Success, Is.True, sheetPath);
                Assert.That(pack.ThemeNames[index], Is.EqualTo(rule.Groups[1].Value), sheetPath);
            }

            Assert.That(pack.ThemeNames, Does.Contain("dracula-theme"));
            Assert.That(pack.ThemeNames, Does.Contain("one-dark-pro-theme"));
        }

        [Test]
        public void ClassicPackKeepsTheExistingPackGuid()
        {
            const string existingPackGuid = "5c84fcacc1618bf44aecf333887191e1";
            string path = AssetDatabase.GUIDToAssetPath(existingPackGuid);
            Assert.That(path, Is.EqualTo(PackageRoot + "Packs/Themes/ClassicThemes.asset"));
            TerminalThemePack pack = AssetDatabase.LoadAssetAtPath<TerminalThemePack>(path);
            Assert.That(pack != null, Is.True);
            Assert.That(pack.name, Is.EqualTo("Classic Themes"));
        }

        [Test]
        public void ClassicPickerShowsTheWorstTextContrastForEveryLegacySheet()
        {
            TerminalThemePack classic = AssetDatabase.LoadAssetAtPath<TerminalThemePack>(PackageRoot + "Packs/Themes/ClassicThemes.asset");
            TerminalThemePack dx = AssetDatabase.LoadAssetAtPath<TerminalThemePack>(PackageRoot + "Packs/Themes/Dx.asset");
            Assert.That(classic != null && dx != null, Is.True);
            Assert.That(TerminalUIEditor.FriendlyThemeNames(dx), Is.EqualTo(new[] { "dx-dark", "dx-paper", "phosphor", "dx-high-contrast" }));

            string[] labels = TerminalUIEditor.FriendlyThemeNames(classic);
            Assert.That(labels.Length, Is.EqualTo(classic.ThemeNames.Count));
            for (int index = 0; index < labels.Length; ++index)
            {
                string theme = classic.ThemeNames[index];
                string friendly = ThemeNameHelper.GetFriendlyThemeName(theme);
                if (string.Equals(theme, "dimmed-theme", StringComparison.Ordinal) || string.Equals(theme, "eldritch-horror-theme", StringComparison.Ordinal))
                {
                    Assert.That(labels[index], Is.EqualTo(friendly));
                }
                else
                {
                    Assert.That(labels[index], Does.Match(@$"^{Regex.Escape(friendly)} \([0-9]+\.[0-9]{{2}}:1 contrast\)$"));
                }
            }

            Assert.That(labels, Does.Contain("alien-jungle (2.83:1 contrast)"));
            Assert.That(labels, Does.Contain("one-dark-pro (2.21:1 contrast)"));
            TerminalUIEditor.FriendlyThemeNames(dx);
            Assert.That(TerminalUIEditor.FriendlyThemeNames(classic), Is.SameAs(labels));
        }

        [TestCase("DimmedTheme.uss", "dimmed-theme")]
        [TestCase("EldritchHorrorTheme.uss", "eldritch-horror-theme")]
        public void RepairedClassicSheetsMeetEverySemanticContrastGate(string filename, string theme)
        {
            string relativePath = $"Styles/Themes/{filename}";
            PackageInfo package = PackageInfo.FindForAssetPath(PackageRoot + relativePath);
            string source = File.ReadAllText(Path.Combine(package.resolvedPath, relativePath));
            Dictionary<string, Rgb> colors = ParseThemes(source)[theme];
            foreach ((string foreground, string background, double minimum) in ThemeContrast.Pairs)
            {
                Color? layer = string.Equals(background, "surface", StringComparison.Ordinal) ? null : colors["dxt-" + background].ToColor();
                double ratio = ThemeContrast.Measure(colors["dxt-" + foreground].ToColor(), colors["dxt-surface"].ToColor(), layer).Ratio;
                Assert.That(ratio, Is.GreaterThanOrEqualTo(minimum), $"{theme}: {foreground}/{background}");
            }
        }

        [Test]
        public void DxPackReferencesTheMeasuredStylesheet()
        {
            TerminalThemePack pack = AssetDatabase.LoadAssetAtPath<TerminalThemePack>(PackageRoot + "Packs/Themes/Dx.asset");
            StyleSheet sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(PackageRoot + ThemeSheet);
            Assert.That(pack != null, Is.True);
            Assert.That(sheet != null, Is.True);
            Assert.That(pack._themes, Is.EqualTo(new[] { sheet }));
            Assert.That(pack._themeNames, Is.EqualTo(ThemeClasses));
        }
#endif

        private readonly struct Rgb
        {
            private readonly double _red;
            private readonly double _green;
            private readonly double _blue;
            private readonly double _alpha;

            public Rgb(int hex, double alpha = 1)
                : this((hex >> 16) / 255.0, ((hex >> 8) & 255) / 255.0, (hex & 255) / 255.0, alpha) { }

            public Rgb(double red, double green, double blue, double alpha)
            {
                _red = red;
                _green = green;
                _blue = blue;
                _alpha = alpha;
            }

            private static double Linearize(double channel)
            {
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }

            private static double SimulateChannel(double[,] matrix, int row, double red, double green, double blue)
            {
                return Math.Clamp(matrix[row, 0] * red + matrix[row, 1] * green + matrix[row, 2] * blue, 0, 1);
            }

            public Rgb Over(Rgb opaqueBackground)
            {
                double remaining = 1.0 - _alpha;
                return new Rgb(
                    _red * _alpha + opaqueBackground._red * remaining,
                    _green * _alpha + opaqueBackground._green * remaining,
                    _blue * _alpha + opaqueBackground._blue * remaining,
                    1
                );
            }

            public double OkLabDistance(Rgb other, double[,] matrix)
            {
                (double firstL, double firstA, double firstB) = ToOkLab(matrix);
                (double secondL, double secondA, double secondB) = other.ToOkLab(matrix);
                double deltaL = firstL - secondL;
                double deltaA = firstA - secondA;
                double deltaB = firstB - secondB;
                return 100 * Math.Sqrt(deltaL * deltaL + deltaA * deltaA + deltaB * deltaB);
            }

            public Color ToColor()
            {
                return new Color((float)_red, (float)_green, (float)_blue, (float)_alpha);
            }

            public double Luminance()
            {
                return 0.2126 * Linearize(_red) + 0.7152 * Linearize(_green) + 0.0722 * Linearize(_blue);
            }

            public double ApcaLuminance()
            {
                double luminance = 0.2126729 * Math.Pow(_red, 2.4) + 0.7151522 * Math.Pow(_green, 2.4) + 0.0721750 * Math.Pow(_blue, 2.4);
                return luminance < 0.022 ? luminance + Math.Pow(0.022 - luminance, 1.414) : luminance;
            }

            // Linear sRGB to Oklab, https://bottosson.github.io/posts/oklab/
            private (double L, double A, double B) ToOkLab(double[,] matrix)
            {
                double linearRed = Linearize(_red);
                double linearGreen = Linearize(_green);
                double linearBlue = Linearize(_blue);
                double red = SimulateChannel(matrix, 0, linearRed, linearGreen, linearBlue);
                double green = SimulateChannel(matrix, 1, linearRed, linearGreen, linearBlue);
                double blue = SimulateChannel(matrix, 2, linearRed, linearGreen, linearBlue);
                double l = Math.Pow(0.4122214708 * red + 0.5363325363 * green + 0.0514459929 * blue, 1.0 / 3.0);
                double m = Math.Pow(0.2119034982 * red + 0.6806995451 * green + 0.1073969566 * blue, 1.0 / 3.0);
                double s = Math.Pow(0.0883024619 * red + 0.2817188376 * green + 0.6299787005 * blue, 1.0 / 3.0);
                return (
                    0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                    1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                    0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s
                );
            }
        }
    }
}
