namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using System.Collections.Generic;
    using Helper;
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    public sealed partial class TerminalUIEditor
    {
        private const string ClassicGuid = "5c84fcacc1618bf44aecf333887191e1";
        private static readonly string[] ThemeTitles = { "Dx Dark", "Dx Paper", "Phosphor", "High Contrast" };
        private static readonly string[] DxNames = { "dx-dark-theme", "dx-paper-theme", "phosphor-theme", "dx-high-contrast-theme" };
        private static readonly string[] Swatches = { "surface", "ink-body", "accent", "error" };

        private static string DxTitle(string name, string fallback)
        {
            int index = Array.IndexOf(DxNames, name);
            return 0 <= index ? ThemeTitles[index] : fallback;
        }

        private static bool SameItems<T>(T[] snapshot, List<T> current)
        {
            int count = current?.Count ?? 0;
            if (count != snapshot.Length)
            {
                return false;
            }
            for (int index = 0; index < count; ++index)
            {
                if (!EqualityComparer<T>.Default.Equals(snapshot[index], current[index]))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool SameFonts(List<Font> snapshot, TerminalFontPack pack)
        {
            int index = 0;
            if (pack != null && pack._fonts != null)
            {
                foreach (Font font in pack._fonts)
                {
                    if (font == null)
                    {
                        continue;
                    }
                    if (snapshot.Count <= index || snapshot[index] != font)
                    {
                        return false;
                    }
                    ++index;
                }
            }
            return index == snapshot.Count;
        }

        private static string UniqueLabel(List<string> choices, string title)
        {
            string label = title;
            int suffix = 2;
            while (choices.Contains(label))
            {
                label = FormattableString.Invariant($"{title} ({suffix++})");
            }
            return label;
        }

        private void BuildAppearance(VisualElement parent, TerminalUI terminal)
        {
            TryLoadDefault(DefaultThemePackGuid, out TerminalThemePack dx);
            TryLoadDefault(ClassicGuid, out TerminalThemePack classic);
            Dictionary<string, string> verdicts = ClassicThemeContrast.ReadDxVerdicts();
            DropdownField themes = new() { name = "Theme" };
            DropdownField fonts = new() { name = "Font" };
            ObjectField themePack = new() { objectType = typeof(TerminalThemePack), allowSceneObjects = false };
            ObjectField fontPack = new() { objectType = typeof(TerminalFontPack), allowSceneObjects = false };
            List<Font> available = new();
            List<string> names = new();
            string[] themeNames = Array.Empty<string>();
            StyleSheet[] themeSheets = Array.Empty<StyleSheet>();
            TerminalThemePack activeThemes = null;
            TerminalFontPack activeFonts = null;

            parent.Add(TerminalEditorStyles.Text("Theme", "dx-detail"));
            VisualElement cards = TerminalEditorControls.Row(parent);
            cards.name = "ThemeCards";
            if (dx != null && dx._themeNames != null)
            {
                for (int i = 0; i < 3; ++i)
                {
                    string theme = DxNames[i];
                    if (!dx._themeNames.Contains(theme))
                    {
                        continue;
                    }
                    Button card = new(() =>
                    {
                        ApplyTheme(dx, theme);
                    })
                    {
                        name = theme,
                        tooltip = ThemeTitles[i],
                    };
                    card.AddToClassList("dx-card");
                    card.AddToClassList("dx-segment");
                    VisualElement colors = new() { pickingMode = PickingMode.Ignore };
                    colors.AddToClassList("dx-row");
                    colors.AddToClassList(theme);
                    foreach (string role in Swatches)
                    {
                        VisualElement swatch = new() { pickingMode = PickingMode.Ignore };
                        swatch.AddToClassList("dx-swatch");
                        swatch.AddToClassList($"dx-swatch-{role}");
                        colors.Add(swatch);
                    }

                    card.Add(colors);
                    card.Add(TerminalEditorStyles.Text(ThemeTitles[i], "dx-card-title"));
                    if (verdicts.TryGetValue(theme, out string verdict))
                    {
                        card.Add(TerminalEditorStyles.Text(verdict, "dx-verdict"));
                    }
                    cards.Add(card);
                }
            }

            if (classic != null && classic._themeNames != null)
            {
                VisualElement browse = TerminalEditorControls.Row(parent);
                Label count = TerminalEditorStyles.Text($"+ {classic._themeNames.Count} in Classic themes", "dx-detail");
                count.AddToClassList("dx-field");
                browse.Add(count);
                browse.Add(
                    new Button(() =>
                    {
                        GenericMenu menu = new();
                        string[] labels = FriendlyThemeNames(classic);
                        for (int i = 0; i < labels.Length; ++i)
                        {
                            string value = classic._themeNames[i];
                            bool selected = terminal._themePack == classic && string.Equals(value, terminal.CurrentTheme, StringComparison.Ordinal);
                            menu.AddItem(new GUIContent(labels[i]), selected, () =>
                            {
                                if (terminal != null && this != null)
                                {
                                    ApplyTheme(classic, value);
                                }
                            });
                        }
                        menu.ShowAsContext();
                    })
                    {
                        text = "Browse…",
                        name = "Browse",
                    }
                );
            }

            TerminalEditorControls.Field(parent, "Theme", themes);
            TerminalEditorControls.Field(parent, "Font", fonts);
            TerminalEditorControls.Segments(
                parent,
                serializedObject.FindProperty(nameof(TerminalUI._persistedTextSize)),
                "Text size",
                "TextSize",
                new[] { "Small", "Medium", "Large" },
                TextSizeLabels,
                value =>
                {
                    Change(terminal, "Set terminal text size", () =>
                    {
                        terminal.SetTextSize((TerminalTextSize)value, persist: true);
                    });
                }
            );

            Foldout sources = new()
            {
                name = "PacksAndPreview",
                text = "Packs and preview",
                value = false,
            };
            parent.Add(sources);
            TerminalEditorControls.Field(sources, "Theme pack", themePack);
            TerminalEditorControls.Field(sources, "Font pack", fontPack);

            Refresh();
            themes.RegisterValueChangedCallback(evt =>
            {
                int index = themes.index;
                if (
                    activeThemes != null
                    && terminal._themePack == activeThemes
                    && 0 <= index
                    && index < themeNames.Length
                    && activeThemes._themeNames != null
                    && activeThemes._themeNames.Contains(themeNames[index])
                )
                {
                    ApplyTheme(activeThemes, themeNames[index]);
                }
                else
                {
                    Refresh();
                }
            });
            fonts.RegisterValueChangedCallback(evt =>
            {
                int index = fonts.index;
                if (activeFonts != null && terminal._fontPack == activeFonts && 0 <= index && index < available.Count)
                {
                    Font font = available[index];
                    if (font != null && activeFonts._fonts != null && activeFonts._fonts.Contains(font))
                    {
                        Change(terminal, "Set terminal font", () =>
                        {
                            terminal.SetFont(font, persist: true);
                        });
                    }
                }
                Refresh();
            });
            themePack.RegisterValueChangedCallback(evt =>
            {
                Change(terminal, "Select theme pack", () =>
                {
                    terminal._themePack = evt.newValue as TerminalThemePack;
                    TrySetupDefaultTheme(terminal);
                });
                Refresh();
            });
            fontPack.RegisterValueChangedCallback(evt =>
            {
                Change(terminal, "Select font pack", () =>
                {
                    terminal._fontPack = evt.newValue as TerminalFontPack;
                    if (terminal._uiDocument != null)
                    {
                        TrySetupDefaultFont(terminal);
                    }
                });
                Refresh();
            });
            parent.TrackSerializedObjectValue(serializedObject, changed =>
            {
                Refresh();
            });
            // Pack edits in a second inspector do not change the serialized terminal.
            parent
                .schedule.Execute(() =>
                {
                    if (terminal != null && (ThemesChanged(terminal._themePack) || FontsChanged(terminal._fontPack)))
                    {
                        Refresh();
                    }
                })
                .Every(250);
            BuildPreview(sources, terminal, Refresh);

            void ApplyTheme(TerminalThemePack pack, string name)
            {
                Change(terminal, "Set terminal theme", () =>
                {
                    terminal._themePack = pack;
                    terminal.SetTheme(name, persist: true);
                });
                Refresh();
            }

            bool ThemesChanged(TerminalThemePack current)
            {
                return current != activeThemes
                    || !SameItems(themeNames, current == null ? null : current._themeNames)
                    || !SameItems(themeSheets, current == null ? null : current._themes);
            }

            bool FontsChanged(TerminalFontPack current)
            {
                return current != activeFonts || !SameFonts(available, current);
            }

            void Refresh()
            {
                if (terminal == null)
                {
                    return;
                }

                TerminalThemePack current = terminal._themePack;
                TerminalFontPack family = terminal._fontPack;
                if (ThemesChanged(current))
                {
                    activeThemes = current;
                    themePack.SetValueWithoutNotify(current);
                    themeNames = current != null && current._themeNames != null ? current._themeNames.ToArray() : Array.Empty<string>();
                    themeSheets = current != null && current._themes != null ? current._themes.ToArray() : Array.Empty<StyleSheet>();
                    List<string> choices = new(themeNames.Length);
                    if (0 < themeNames.Length)
                    {
                        string[] labels = FriendlyThemeNames(current);
                        for (int i = 0; i < labels.Length; ++i)
                        {
                            string title = current == dx ? DxTitle(themeNames[i], labels[i]) : labels[i];
                            choices.Add(UniqueLabel(choices, title));
                        }
                    }
                    themes.choices = choices;
                }

                int index = Array.IndexOf(themeNames, terminal.CurrentTheme);
                themes.SetValueWithoutNotify(0 <= index ? themes.choices[index] : string.Empty);
                themes.SetEnabled(0 < themeNames.Length);
                int cardCount = cards.childCount;
                for (int i = 0; i < cardCount; ++i)
                {
                    VisualElement card = cards[i];
                    card.EnableInClassList("dx-selected", current == dx && string.Equals(card.name, terminal.CurrentTheme, StringComparison.Ordinal));
                }

                if (FontsChanged(family))
                {
                    activeFonts = family;
                    fontPack.SetValueWithoutNotify(family);
                    names.Clear();
                    available.Clear();
                    if (family != null && family._fonts != null)
                    {
                        foreach (Font font in family._fonts)
                        {
                            if (font == null)
                            {
                                continue;
                            }
                            available.Add(font);
                            string title = font.name.Replace("JetBrainsMono-Regular", "JetBrains Mono", StringComparison.OrdinalIgnoreCase);
                            names.Add(UniqueLabel(names, title));
                        }
                    }
                    fonts.choices = names;
                }
                int fontIndex = available.IndexOf(terminal.CurrentFont);
                fonts.SetValueWithoutNotify(0 <= fontIndex ? names[fontIndex] : string.Empty);
                fonts.SetEnabled(terminal._uiDocument != null && 0 < names.Count);
            }
        }

        private void BuildPreview(VisualElement parent, TerminalUI terminal, Action refresh)
        {
            Toggle persist = new() { text = "Save preview choices" };
            parent.Add(persist);
            VisualElement random = TerminalEditorControls.Row(parent);
            Button theme = new(() =>
            {
                Preview(true, false);
            })
            {
                text = "Random theme",
            };
            Button font = new(() =>
            {
                Preview(false, false);
            })
            {
                text = "Random font",
            };
            theme.AddToClassList("dx-segment");
            font.AddToClassList("dx-segment");
            random.Add(theme);
            random.Add(font);
            VisualElement cycles = new() { name = "PreviewCycles" };
            Toggle cycleThemes = new() { text = "Cycle themes", name = "CycleThemes" };
            Toggle cycleFonts = new() { text = "Cycle fonts", name = "CycleFonts" };
            cycles.Add(cycleThemes);
            cycles.Add(cycleFonts);
            parent.Add(cycles);
            persist.RegisterValueChangedCallback(evt =>
            {
                StopCycles();
            });
            bool? wasPlaying = null;
            RefreshCycles();
            parent.schedule.Execute(RefreshCycles).Every(750);

            void StopCycles()
            {
                cycleThemes.SetValueWithoutNotify(false);
                cycleFonts.SetValueWithoutNotify(false);
            }

            void RefreshCycles()
            {
                bool playing = terminal != null && this != null && Application.IsPlaying(terminal.gameObject);
                if (playing != wasPlaying)
                {
                    StopCycles();
                    cycles.style.display = playing ? DisplayStyle.Flex : DisplayStyle.None;
                    wasPlaying = playing;
                }
                if (!playing)
                {
                    return;
                }
                if (cycleThemes.value)
                {
                    Preview(true, true);
                }
                if (cycleFonts.value)
                {
                    Preview(false, true);
                }
            }

            void Preview(bool changeTheme, bool cycle)
            {
                if (terminal == null || this == null)
                {
                    return;
                }

                if (persist.value)
                {
                    Change(terminal, "Save terminal preview", Apply);
                }
                else
                {
                    Apply();
                }
                refresh();

                void Apply()
                {
                    if (changeTheme)
                    {
                        if (terminal._themePack != null && terminal._themePack._themeNames is { Count: > 0 } names)
                        {
                            if (cycle)
                            {
                                terminal.SetTheme(names[(names.IndexOf(terminal.CurrentTheme) + 1) % names.Count], persist.value);
                            }
                            else
                            {
                                terminal.SetRandomTheme(persist.value);
                            }
                        }
                        return;
                    }

                    if (terminal._uiDocument != null && terminal._fontPack != null && terminal._fontPack._fonts is { Count: > 0 } fonts)
                    {
                        if (cycle)
                        {
                            int index = fonts.IndexOf(terminal.CurrentFont);
                            for (int i = 1; i <= fonts.Count; ++i)
                            {
                                Font next = fonts[(index + i) % fonts.Count];
                                if (next != null)
                                {
                                    terminal.SetFont(next, persist.value);
                                    break;
                                }
                            }
                        }
                        else
                        {
                            terminal.SetRandomFont(persist.value);
                        }
                    }
                }
            }
        }
    }
#endif
}
