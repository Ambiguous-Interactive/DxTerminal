#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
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
        private static readonly string[] Swatches = { "surface", "ink-body", "accent", "error" };

        private void BuildAppearance(VisualElement parent, TerminalUI terminal)
        {
            TerminalThemePack dx = LoadDefault<TerminalThemePack>(DefaultThemePackGuid);
            TerminalThemePack classic = LoadDefault<TerminalThemePack>(ClassicGuid);
            Dictionary<string, string> verdicts = ClassicThemeContrast.ReadDxVerdicts();
            DropdownField themes = new() { name = "Theme" };
            DropdownField fonts = new() { name = "Font" };
            ObjectField themePack = new() { objectType = typeof(TerminalThemePack), allowSceneObjects = false };
            ObjectField fontPack = new() { objectType = typeof(TerminalFontPack), allowSceneObjects = false };
            List<Font> available = new();
            List<string> names = new();
            TerminalThemePack activeThemes = null;
            TerminalFontPack activeFonts = null;

            parent.Add(TerminalEditorStyles.Text("Theme", "dx-detail"));
            VisualElement cards = TerminalEditorControls.Row(parent);
            cards.name = "ThemeCards";
            if (dx != null && dx._themeNames != null)
            {
                for (int i = 0; i < Math.Min(dx._themeNames.Count, 3); ++i)
                {
                    string theme = dx._themeNames[i];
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
                if (activeThemes != null && 0 <= themes.index && themes.index < activeThemes._themeNames.Count)
                {
                    ApplyTheme(activeThemes, activeThemes._themeNames[themes.index]);
                }
            });
            fonts.RegisterValueChangedCallback(evt =>
            {
                if (0 <= fonts.index && fonts.index < available.Count)
                {
                    Change(terminal, "Set terminal font", () =>
                    {
                        terminal.SetFont(available[fonts.index], persist: true);
                    });
                }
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

            void Refresh()
            {
                if (terminal == null)
                {
                    return;
                }

                TerminalThemePack current = terminal._themePack;
                TerminalFontPack family = terminal._fontPack;
                int themeCount = current != null && current._themeNames != null ? current._themeNames.Count : 0;
                if (current != activeThemes || themes.choices.Count != themeCount)
                {
                    activeThemes = current;
                    themePack.SetValueWithoutNotify(current);
                    List<string> choices = new();
                    if (0 < themeCount)
                    {
                        choices.AddRange(FriendlyThemeNames(current));
                        if (current == dx && choices.Count == ThemeTitles.Length)
                        {
                            choices = new List<string>(ThemeTitles);
                        }
                    }
                    themes.choices = choices;
                }

                int index = 0 < themeCount ? current._themeNames.IndexOf(terminal.CurrentTheme) : -1;
                themes.SetValueWithoutNotify(0 <= index && index < themes.choices.Count ? themes.choices[index] : string.Empty);
                themes.SetEnabled(0 < themeCount);
                for (int i = 0; i < cards.childCount; ++i)
                {
                    cards[i].EnableInClassList("dx-selected", current == dx && index == i);
                }

                if (activeFonts != family)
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
                            names.Add(font.name.Replace("JetBrainsMono-Regular", "JetBrains Mono"));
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
            if (Application.isPlaying)
            {
                Toggle themes = new() { text = "Cycle themes" };
                Toggle fonts = new() { text = "Cycle fonts" };
                parent.Add(themes);
                parent.Add(fonts);
                persist.RegisterValueChangedCallback(evt =>
                {
                    themes.value = false;
                    fonts.value = false;
                });
                parent
                    .schedule.Execute(() =>
                    {
                        if (themes.value)
                        {
                            Preview(true, true);
                        }
                        if (fonts.value)
                        {
                            Preview(false, true);
                        }
                    })
                    .Every(750);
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
}
#endif
