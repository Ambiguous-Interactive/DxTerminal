namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using NUnit.Framework;
    using Themes;
    using UnityEngine;
#if UNITY_EDITOR
    using System.IO;
    using UnityEditor;
    using UnityEngine.UIElements;
#endif

    public sealed class TerminalThemeConversionTests
    {
        private static Dictionary<string, Color> CreatePalette(Color surface, Color input, Color ink, Color onAccent)
        {
            Dictionary<string, Color> colors = new(StringComparer.Ordinal)
            {
                ["surface"] = surface,
                ["input"] = input,
                ["selection"] = surface,
                ["hover"] = surface,
                ["text-selection"] = surface,
                ["surface-raised"] = surface,
                ["on-accent"] = onAccent,
            };
            foreach ((string foreground, _, _) in ThemeContrast.Pairs)
            {
                colors.TryAdd(foreground, ink);
            }

            return colors;
        }

        private static TerminalThemeRoles CreatePaperRoles(Color textSelection)
        {
            return new TerminalThemeRoles(
                surface: new Color(244f / 255f, 241f / 255f, 234f / 255f, 0.97f),
                surfaceRaised: new Color(250f / 255f, 248f / 255f, 243f / 255f),
                hover: new Color(239f / 255f, 235f / 255f, 225f / 255f),
                input: Color.white,
                ink: new Color(27f / 255f, 24f / 255f, 19f / 255f),
                inkBody: new Color(70f / 255f, 66f / 255f, 58f / 255f),
                inkMuted: new Color(95f / 255f, 90f / 255f, 79f / 255f),
                accent: new Color(31f / 255f, 122f / 255f, 71f / 255f),
                accentSoft: new Color(35f / 255f, 112f / 255f, 74f / 255f),
                selection: new Color(220f / 255f, 239f / 255f, 227f / 255f),
                textSelection: textSelection,
                warning: new Color(154f / 255f, 91f / 255f, 0f),
                errorText: new Color(196f / 255f, 40f / 255f, 71f / 255f)
            );
        }

#if UNITY_EDITOR
        private static string WithoutTextSelection(string uss)
        {
            return Regex.Replace(uss, "    --dxt-text-selection: [^\n]*\n", string.Empty);
        }

        [Test]
        public void AssetSavedBeforeTextSelectionLoadsItsOwnHover()
        {
            TerminalThemeAsset saved = TerminalThemeAsset.CreateSemantic();
            TerminalThemeAsset loaded = ScriptableObject.CreateInstance<TerminalThemeAsset>();
            try
            {
                saved.name = "paper";
                loaded.name = "paper";
                Color paperHover = new(239f / 255f, 235f / 255f, 225f / 255f);
                using (SerializedObject serialized = new(saved))
                {
                    serialized.FindProperty("_roles._hover").colorValue = paperHover;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                string current = JsonUtility.ToJson(saved);
                string beforeTextSelection = Regex.Replace(current, "\"_textSelection\":\\{[^}]*\\},|,\"_version\":[0-9]+", string.Empty);
                Assert.That(beforeTextSelection, Does.Not.Contain("_textSelection").And.Not.Contain("_version"));
                JsonUtility.FromJsonOverwrite(beforeTextSelection, loaded);

                Assert.That(loaded.UsesSemanticRoles, Is.True);
                Assert.That(loaded.ReadRoleColors()["text-selection"], Is.EqualTo(paperHover));
                Assert.That(saved.ReadRoleColors()["text-selection"], Is.EqualTo(new TerminalThemeRoles().ReadColors()["text-selection"]));
                Assert.That(WithoutTextSelection(loaded.BuildUss()), Is.EqualTo(WithoutTextSelection(saved.BuildUss())));
                Assert.That(loaded.BuildUss(), Does.Contain("--dxt-text-selection: rgba(239, 235, 225, 1);"));

                Color edited = new(230f / 255f, 236f / 255f, 245f / 255f);
                using (SerializedObject serialized = new(loaded))
                {
                    serialized.FindProperty("_roles._textSelection").colorValue = edited;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                Assert.That(loaded.ReadRoleColors()["text-selection"], Is.EqualTo(edited));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(loaded);
                UnityEngine.Object.DestroyImmediate(saved);
            }
        }

        [Test]
        public void LegacyThemeConversionRepairsLowContrastText()
        {
            TerminalThemeAsset source = ScriptableObject.CreateInstance<TerminalThemeAsset>();
            TerminalThemeAsset defaults = TerminalThemeAsset.CreateSemantic();
            TerminalThemeAsset converted = null;
            try
            {
                IReadOnlyDictionary<string, Color> roles = defaults.ReadRoleColors();
                using (SerializedObject serialized = new(source))
                {
                    serialized.FindProperty("_terminalBg").colorValue = roles["surface"];
                    serialized.FindProperty("_buttonBg").colorValue = roles["surface-raised"];
                    serialized.FindProperty("_buttonHoverBg").colorValue = roles["hover"];
                    serialized.FindProperty("_inputFieldBg").colorValue = roles["input"];
                    serialized.FindProperty("_inputTextColor").colorValue = roles["ink"];
                    serialized.FindProperty("_textMessage").colorValue = roles["ink-body"];
                    serialized.FindProperty("_textShell").colorValue = new Color(0.2f, 0.2f, 0.2f, 1f);
                    serialized.FindProperty("_caretColor").colorValue = roles["accent"];
                    serialized.FindProperty("_textInputEcho").colorValue = roles["accent-soft"];
                    serialized.FindProperty("_buttonSelectedBg").colorValue = roles["selection"];
                    serialized.FindProperty("_textWarning").colorValue = roles["warning"];
                    serialized.FindProperty("_textError").colorValue = roles["error-text"];
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                converted = source.CreateSemanticCopy();
                IReadOnlyDictionary<string, Color> colors = converted.ReadRoleColors();
                (double ratio, string backdrop) = ThemeContrast.Measure(colors["ink-muted"], colors["surface"], colors["input"]);
                Assert.That(ratio, Is.GreaterThanOrEqualTo(4.5), backdrop);
                Assert.That(converted.BuildUss(), Does.Not.Contain("--dxt-ink-muted: rgba(51, 51, 51, 1);"));
                Assert.That(source.BuildUss(), Does.Contain("--text-shell: rgba(51, 51, 51, 1);"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(converted);
                UnityEngine.Object.DestroyImmediate(defaults);
                UnityEngine.Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void AssetsMenuConvertsAndImportsACopyWithoutReplacingExistingFiles()
        {
            string folder = $"Assets/DxTerminalThemeTest-{Guid.NewGuid():N}";
            UnityEngine.Object[] previousSelection = Selection.objects;
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            try
            {
                string originalPath = folder + "/Legacy.asset";
                string originalSheetPath = Path.ChangeExtension(originalPath, ".uss");
                TerminalThemeAsset source = ScriptableObject.CreateInstance<TerminalThemeAsset>();
                source.name = "Legacy";
                using (SerializedObject serialized = new(source))
                {
                    serialized.FindProperty("_textError").colorValue = new Color(31f / 255f, 63f / 255f, 127f / 255f, 0.45f);
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                AssetDatabase.CreateAsset(source, originalPath);
                byte[] originalAsset = File.ReadAllBytes(originalPath);
                string originalSheet = File.ReadAllText(originalSheetPath);
                string occupiedSheetPath = folder + "/Legacy Semantic.uss";
                const string handWritten = ".custom-theme { color: red; }";
                File.WriteAllText(occupiedSheetPath, handWritten);
                AssetDatabase.ImportAsset(occupiedSheetPath, ImportAssetOptions.ForceSynchronousImport);
                string occupiedAssetPath = folder + "/Legacy Semantic 1.asset";
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TerminalThemePack>(), occupiedAssetPath);
                string occupiedAssetGuid = AssetDatabase.AssetPathToGUID(occupiedAssetPath);

                Selection.activeObject = source;
                Assert.That(EditorApplication.ExecuteMenuItem("Assets/DxTerminal/Convert Legacy Theme"), Is.True);

                string convertedPath = AssetDatabase.GetAssetPath(Selection.activeObject);
                Assert.That(convertedPath, Is.EqualTo(folder + "/Legacy Semantic 2.asset"));
                AssetDatabase.ImportAsset(convertedPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                TerminalThemeAsset converted = AssetDatabase.LoadAssetAtPath<TerminalThemeAsset>(convertedPath);
                Assert.That(converted != null, Is.True);
                Assert.That(converted.UsesSemanticRoles, Is.True);

                string convertedSheetPath = Path.ChangeExtension(convertedPath, ".uss");
                string convertedSheet = File.ReadAllText(convertedSheetPath);
                Assert.That(convertedSheet, Is.EqualTo(converted.BuildUss()));
                Assert.That(convertedSheet, Does.Contain(".legacy-semantic-2-theme"));
                Assert.That(convertedSheet, Does.Contain("--dxt-error-text: rgba(31, 63, 127, 0.45);"));
                Assert.That(AssetDatabase.LoadAssetAtPath<StyleSheet>(convertedSheetPath) != null, Is.True);
                Assert.That(source.UsesSemanticRoles, Is.False);
                Assert.That(File.ReadAllBytes(originalPath), Is.EqualTo(originalAsset));
                Assert.That(File.ReadAllText(originalSheetPath), Is.EqualTo(originalSheet));
                Assert.That(File.ReadAllText(occupiedSheetPath), Is.EqualTo(handWritten));
                Assert.That(AssetDatabase.AssetPathToGUID(occupiedAssetPath), Is.EqualTo(occupiedAssetGuid));
                Assert.That(AssetDatabase.LoadAssetAtPath<TerminalThemePack>(occupiedAssetPath) != null, Is.True);
            }
            finally
            {
                Selection.objects = previousSelection;
                AssetDatabase.DeleteAsset(folder);
            }
        }
#endif

        [TestCase("ink-muted", "hover")]
        [TestCase("ink-muted", "selection")]
        [TestCase("accent-soft", "hover")]
        public void RepairIncludesQuickLaunchHintsAndMatches(string role, string background)
        {
            Dictionary<string, Color> colors = CreatePalette(Color.black, Color.black, Color.white, Color.black);
            Color original = new(0.5f, 0.5f, 0.5f);
            Color fill = new(0.22f, 0.22f, 0.22f);
            colors[role] = original;
            colors[background] = fill;
            Assert.That(ThemeContrast.Measure(original, Color.black, null).Ratio, Is.GreaterThanOrEqualTo(4.5));
            Assert.That(ThemeContrast.Measure(original, Color.black, fill).Ratio, Is.LessThan(4.5));

            Assert.That(ThemeContrastRepair.TryRepair(colors, out IReadOnlyDictionary<string, Color> repaired), Is.True);

            Assert.That(ThemeContrast.Measure(repaired[role], Color.black, repaired[background]).Ratio, Is.GreaterThanOrEqualTo(4.5));
            Assert.That(repaired[background], Is.EqualTo(fill));
            Assert.That(colors[role], Is.EqualTo(original));
        }

        [TestCase(0, 116, 117)]
        [TestCase(255, 119, 118)]
        public void RepairUsesTheFirstPassingExportedGray(int background, int original, int expected)
        {
            Color surface = new(background / 255f, background / 255f, background / 255f);
            Color ink = new(original / 255f, original / 255f, original / 255f);
            Color passing = background == 0 ? Color.white : Color.black;
            Dictionary<string, Color> colors = CreatePalette(surface, surface, passing, surface);
            colors["ink"] = ink;

            Assert.That(ThemeContrastRepair.TryRepair(colors, out IReadOnlyDictionary<string, Color> repaired), Is.True);
            Assert.That(repaired["ink"], Is.EqualTo(new Color(expected / 255f, expected / 255f, expected / 255f)));
            Assert.That(colors["ink"], Is.EqualTo(ink));
        }

        [Test]
        public void RepairFindsAnExportedColorBetweenTwoFailingLightnessSamples()
        {
            Color surface = new(10f / 255f, 4f / 255f, 6f / 255f);
            Color passing = new(168f / 255f, 99f / 255f, 108f / 255f);
            Dictionary<string, Color> colors = CreatePalette(surface, Color.white, passing, Color.black);
            colors["ink-muted"] = new Color(117f / 255f, 53f / 255f, 64f / 255f);

            Assert.That(ThemeContrast.Measure(passing, surface, null).Ratio, Is.GreaterThanOrEqualTo(4.5));
            Assert.That(ThemeContrast.Measure(passing, surface, Color.white).Ratio, Is.GreaterThanOrEqualTo(4.5));
            Assert.That(ThemeContrastRepair.TryRepair(colors, out IReadOnlyDictionary<string, Color> repaired), Is.True);
            Assert.That(repaired["ink-muted"], Is.EqualTo(passing));
        }

        [Test]
        public void RepairKeepsChromaHueAndAlphaWithinExportPrecision()
        {
            IReadOnlyDictionary<string, Color> defaults = new TerminalThemeRoles().ReadColors();
            Dictionary<string, Color> colors = new(defaults, StringComparer.Ordinal);
            Color original = new(84f / 255f, 70f / 255f, 79f / 255f, 0.9f);
            colors["ink-muted"] = original;

            Assert.That(ThemeContrastRepair.TryRepair(colors, out IReadOnlyDictionary<string, Color> repaired), Is.True);
            (double l, double a, double b) = ThemeContrastRepair.ToLab(original);
            (double repairedL, double repairedA, double repairedB) = ThemeContrastRepair.ToLab(repaired["ink-muted"]);
            Assert.That(repairedL, Is.GreaterThan(l));
            Assert.That(repairedA, Is.EqualTo(a).Within(0.002));
            Assert.That(repairedB, Is.EqualTo(b).Within(0.002));
            Assert.That(repaired["ink-muted"].a, Is.EqualTo(original.a));
            foreach ((string foreground, string background, double minimum) in ThemeContrast.Pairs)
            {
                Color? layer = string.Equals(background, "surface", StringComparison.Ordinal) ? null : repaired[background];
                Assert.That(ThemeContrast.Measure(repaired[foreground], repaired["surface"], layer).Ratio, Is.GreaterThanOrEqualTo(minimum), $"{foreground}/{background}");
            }

            foreach (KeyValuePair<string, Color> role in defaults)
            {
                if (!string.Equals(role.Key, "ink-muted", StringComparison.Ordinal))
                {
                    Assert.That(repaired[role.Key], Is.EqualTo(role.Value), role.Key);
                }
            }
        }

        [TestCase(1f, 0f, 0f, 1f)]
        [TestCase(0.2f, 0.2f, 0.2f, 0.1f)]
        public void UnrepairableRoleLeavesTheWholePaletteAsItWas(float red, float green, float blue, float alpha)
        {
            IReadOnlyDictionary<string, Color> defaults = new TerminalThemeRoles().ReadColors();
            Dictionary<string, Color> colors = new(defaults, StringComparer.Ordinal) { ["ink"] = new Color(0.2f, 0.2f, 0.2f), ["error-text"] = new Color(red, green, blue, alpha) };

            Assert.That(ThemeContrastRepair.TryRepair(colors, out IReadOnlyDictionary<string, Color> repaired), Is.False);
            Assert.That(repaired, Is.SameAs(colors));
            Assert.That(repaired["ink"], Is.EqualTo(new Color(0.2f, 0.2f, 0.2f)));
        }

        [Test]
        public void RolesReadWithoutAVersionTakeTheirOwnHoverForTextSelection()
        {
            TerminalThemeRoles roles = CreatePaperRoles(Color.red);
            IReadOnlyDictionary<string, Color> before = roles.ReadColors();

            roles.OnAfterDeserialize();

            IReadOnlyDictionary<string, Color> after = roles.ReadColors();
            Assert.That(after["text-selection"], Is.EqualTo(before["hover"]));
            foreach (KeyValuePair<string, Color> role in before)
            {
                if (!string.Equals(role.Key, "text-selection", StringComparison.Ordinal))
                {
                    Assert.That(after[role.Key], Is.EqualTo(role.Value), role.Key);
                }
            }
        }

        [Test]
        public void SavedRolesKeepTheirTextSelection()
        {
            Color textSelection = new(230f / 255f, 236f / 255f, 245f / 255f);
            TerminalThemeRoles roles = CreatePaperRoles(textSelection);

            roles.OnBeforeSerialize();
            roles.OnAfterDeserialize();
            roles.OnAfterDeserialize();

            Assert.That(roles.ReadColors()["text-selection"], Is.EqualTo(textSelection));
        }

        [Test]
        public void LegacyColorsFeedSemanticRolesAndNewRolesKeepTheirDefaults()
        {
            TerminalThemeAsset source = ScriptableObject.CreateInstance<TerminalThemeAsset>();
            TerminalThemeAsset defaults = TerminalThemeAsset.CreateSemantic();
            TerminalThemeAsset converted = source.CreateSemanticCopy();
            try
            {
                string legacyUss = source.BuildUss();
                IReadOnlyDictionary<string, Color> roles = converted.ReadRoleColors();
                Dictionary<string, string> legacyVariables = new(StringComparer.Ordinal)
                {
                    ["surface"] = "terminal-bg",
                    ["surface-raised"] = "button-bg",
                    ["input"] = "input-field-bg",
                    ["selection"] = "button-selected-bg",
                    ["hover"] = "button-hover-bg",
                    ["text-selection"] = "button-hover-bg",
                    ["ink"] = "input-text-color",
                    ["ink-body"] = "text-message",
                    ["ink-muted"] = "text-shell",
                    ["accent"] = "caret-color",
                    ["accent-soft"] = "text-input-echo",
                    ["warning"] = "text-warning",
                    ["error-text"] = "text-error",
                };
                string convertedUss = converted.BuildUss();
                IReadOnlyDictionary<string, Color> defaultColors = defaults.ReadRoleColors();
                Assert.That(roles.Keys, Is.EquivalentTo(defaultColors.Keys));
                foreach (KeyValuePair<string, Color> role in roles)
                {
                    if (legacyVariables.TryGetValue(role.Key, out string variable))
                    {
                        Match originalColor = Regex.Match(legacyUss, $"--{variable}: (rgba[^;]+);");
                        Assert.That(originalColor.Success, Is.True, variable);
                        Assert.That(convertedUss, Does.Contain($"--dxt-{role.Key}: {originalColor.Groups[1].Value};"), role.Key);
                    }
                    else
                    {
                        Assert.That(role.Value, Is.EqualTo(defaultColors[role.Key]), role.Key);
                    }
                }

                Assert.That(converted.UsesSemanticRoles, Is.True);
                Assert.That(source.UsesSemanticRoles, Is.False);
                Assert.That(source.BuildUss(), Is.EqualTo(legacyUss));
            }
            finally
            {
#if UNITY_EDITOR
                UnityEngine.Object.DestroyImmediate(converted);
                UnityEngine.Object.DestroyImmediate(defaults);
                UnityEngine.Object.DestroyImmediate(source);
#endif
            }
        }
    }
}
