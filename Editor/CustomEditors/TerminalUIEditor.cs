namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using System.Collections.Generic;
    using UnityEditor.UIElements;
    using Backend;
    using DxCommandTerminal.Helper;
    using Helper;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Input;
    using Persistence;
    using Themes;
    using UI;
    using Object = UnityEngine.Object;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
#endif

    [InitializeOnLoad]
    [CustomEditor(typeof(TerminalUI))]
    public sealed partial class TerminalUIEditor : Editor
    {
        private const string DefaultPanelGuid = "377752b5bbad35946929e3209f026e8c";
        private const string DefaultFontPackGuid = "63dd8088b3194ac3a9eae9e12b8d6e83";
        private const string DefaultThemePackGuid = "6dac1d93083d4776a6e29ebef180573a";

        private static readonly string[] TextSizeLabels = { "S 13", "M 15", "L 18" };
        private static readonly string[] MotionPresetLabels = { "None", "Subtle", "Snappy" };
        private static readonly Dictionary<TerminalThemePack, (string[] Names, string[] Labels)> ThemeDisplayNames = new();

        static TerminalUIEditor()
        {
            ObjectFactory.componentWasAdded += HandleComponentAdded;
            EditorApplication.projectChanged += ThemeDisplayNames.Clear;
        }

        internal static string[] FriendlyThemeNames(TerminalThemePack pack)
        {
            List<string> names = pack._themeNames;
            if (ThemeDisplayNames.TryGetValue(pack, out (string[] Names, string[] Labels) entry) && SameThemeNames(entry.Names, names))
            {
                return entry.Labels;
            }

            Dictionary<string, double> ratios = ClassicThemeContrast.ReadRatios(pack);
            string[] labels = CreateNames(names, name =>
            {
                string displayName = FriendlyThemeName(name);
                if (ratios.TryGetValue(name, out double ratio))
                {
                    return FormattableString.Invariant($"{displayName} ({ratio:F2}:1 contrast)");
                }

                return displayName;
            });
            ThemeDisplayNames[pack] = (names.ToArray(), labels);
            return labels;
        }

        internal static bool TryLoadDefault<T>(string guid, out T asset)
            where T : Object
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            asset = string.IsNullOrWhiteSpace(assetPath) ? default : AssetDatabase.LoadAssetAtPath<T>(assetPath);
            return asset != null;
        }

        internal static void ConfigureTerminal(TerminalUI terminal)
        {
            CheckForUIDocumentProblems(terminal);

            if (terminal._themePack == null && TryLoadDefault(DefaultThemePackGuid, out TerminalThemePack themePack))
            {
                terminal._themePack = themePack;
                TrySetupDefaultTheme(terminal);
            }

            if (terminal._fontPack == null && TryLoadDefault(DefaultFontPackGuid, out TerminalFontPack fontPack))
            {
                terminal._fontPack = fontPack;
                TrySetupDefaultFont(terminal);
            }

#if ENABLE_INPUT_SYSTEM
            if (terminal.TryGetComponent(out PlayerInput player))
            {
                ConfigurePlayer(player, terminal);
            }
            else
#endif
            {
                if (!terminal.TryGetComponent(out TerminalKeyboardController keyboard))
                {
                    keyboard = terminal.gameObject.AddComponent<TerminalKeyboardController>();
                }
                if (keyboard.terminal == null)
                {
                    keyboard.terminal = terminal;
                    EditorUtility.SetDirty(keyboard);
                }
            }

            if (!terminal.TryGetComponent(out TerminalThemePersister persistence))
            {
                persistence = terminal.gameObject.AddComponent<TerminalThemePersister>();
            }
            if (persistence.terminal == null)
            {
                persistence.terminal = terminal;
                EditorUtility.SetDirty(persistence);
            }

            EditorUtility.SetDirty(terminal);
            EditorUtility.SetDirty(terminal.gameObject);
        }

#if ENABLE_INPUT_SYSTEM
        private static void ConfigurePlayer(PlayerInput player, TerminalUI terminal)
        {
            if (!player.TryGetComponent(out TerminalPlayerInputController controller))
            {
                controller = player.gameObject.AddComponent<TerminalPlayerInputController>();
            }
            if (controller.terminal == null)
            {
                controller.terminal = terminal;
                EditorUtility.SetDirty(controller);
            }
            if (player.TryGetComponent(out TerminalKeyboardController keyboard))
            {
                keyboard.enabled = false;
                EditorUtility.SetDirty(keyboard);
            }
        }
#endif

        private static void HandleComponentAdded(Component component)
        {
            if (component == null || !component.TryGetComponent(out TerminalUI terminal))
            {
                return;
            }

            switch (component)
            {
                case TerminalUI added:
                    ConfigureTerminal(added);
                    break;
                case TerminalKeyboardController keyboard when keyboard.terminal == null:
                    keyboard.terminal = terminal;
                    EditorUtility.SetDirty(keyboard);
                    break;
                case TerminalThemePersister persistence when persistence.terminal == null:
                    persistence.terminal = terminal;
                    EditorUtility.SetDirty(persistence);
                    break;
#if ENABLE_INPUT_SYSTEM
                case PlayerInput player:
                    ConfigurePlayer(player, terminal);
                    break;
#endif
            }
        }

        private static bool CheckForUIDocumentProblems(TerminalUI terminal)
        {
            bool anyChanged = false;
            if (terminal._uiDocument == null)
            {
                terminal._uiDocument = terminal.TryGetComponent(out UIDocument uiDocument) ? uiDocument : terminal.gameObject.AddComponent<UIDocument>();
                anyChanged = true;
            }

            if (terminal._uiDocument.panelSettings != null)
            {
                return anyChanged;
            }

            if (!TryLoadDefault(DefaultPanelGuid, out PanelSettings settings))
            {
                return anyChanged;
            }

            terminal._uiDocument.panelSettings = settings;
            EditorUtility.SetDirty(terminal._uiDocument);
            return true;
        }

        private static bool NamesContain(List<string> names, string candidate)
        {
            foreach (string name in names)
            {
                if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TrySetupDefaultTheme(TerminalUI terminal)
        {
            if (
                !string.IsNullOrWhiteSpace(terminal.CurrentTheme)
                && terminal._themePack != null
                && terminal._themePack._themeNames != null
                && NamesContain(terminal._themePack._themeNames, terminal.CurrentTheme)
            )
            {
                return false;
            }

            if (terminal._themePack == null || terminal._themePack._themeNames is not { Count: > 0 })
            {
                return false;
            }

            string defaultTheme = FindThemeName(terminal._themePack._themeNames, "Dark", "Light");

            terminal.SetTheme(defaultTheme, persist: true);
            return true;
        }

        private static string FindThemeName(List<string> names, string firstMarker, string secondMarker)
        {
            string name = FindName(names, firstMarker);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = FindName(names, secondMarker);
            }

            if (string.IsNullOrWhiteSpace(name) && 0 < names.Count)
            {
                name = names[0];
            }

            return name;
        }

        private static string FindName(List<string> names, string marker)
        {
            foreach (string name in names)
            {
                if (name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }

            return null;
        }

        private static string FindFontName(List<Font> fonts, string firstMarker, string secondMarker)
        {
            foreach (Font font in fonts)
            {
                if (font == null)
                {
                    continue;
                }

                string fontName = font.name;
                if (
                    fontName.Contains(firstMarker, StringComparison.OrdinalIgnoreCase)
                    && (secondMarker == null || fontName.Contains(secondMarker, StringComparison.OrdinalIgnoreCase))
                )
                {
                    return fontName;
                }
            }

            return null;
        }

        private static bool TrySetupDefaultFont(TerminalUI terminal)
        {
            if (terminal.CurrentFont != null && terminal._fontPack != null && terminal._fontPack._fonts != null && terminal._fontPack._fonts.Contains(terminal.CurrentFont))
            {
                return false;
            }

            if (terminal._fontPack == null || terminal._fontPack._fonts is not { Count: > 0 })
            {
                return false;
            }

            List<Font> fonts = terminal._fontPack._fonts;
            string defaultFontName = FindFontName(fonts, "SourceCodePro", "Regular");
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFontName = FindFontName(fonts, "Mono", "Regular");
            }
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFontName = FindFontName(fonts, "Mono", null);
            }
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFontName = FindFontName(fonts, "Regular", null);
            }

            Font defaultFont;
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFont = null;
                foreach (Font font in fonts)
                {
                    if (font != null)
                    {
                        defaultFont = font;
                        break;
                    }
                }
            }
            else
            {
                defaultFont = null;
                foreach (Font font in fonts)
                {
                    if (font != null && string.Equals(font.name, defaultFontName, StringComparison.OrdinalIgnoreCase))
                    {
                        defaultFont = font;
                        break;
                    }
                }
            }

            if (defaultFont == null)
            {
                return false;
            }
            terminal.SetFont(defaultFont, persist: true);
            return true;
        }

        private static string[] CreateNames<T>(List<T> source, Func<T, string> nameOf)
        {
            string[] names = new string[source.Count];
            int position = 0;
            foreach (T item in source)
            {
                names[position++] = nameOf(item);
            }

            return names;
        }

        private static string FriendlyThemeName(string themeName)
        {
            if (themeName.Contains("-theme", StringComparison.OrdinalIgnoreCase) || themeName.Contains("theme-", StringComparison.OrdinalIgnoreCase))
            {
                return LogTextSanitizer.Sanitize(
                    themeName.Replace("-theme", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("theme-", string.Empty, StringComparison.OrdinalIgnoreCase)
                );
            }

            return LogTextSanitizer.Sanitize(themeName);
        }

        private static void RenderSessionSettings(TerminalUI terminal)
        {
            if (terminal._settings != null)
            {
                if (GUILayout.Button("Edit session settings"))
                {
                    Selection.activeObject = terminal._settings;
                }
                return;
            }
            if (!EditorApplication.isPlayingOrWillChangePlaymode && terminal.HasLegacySessionValues)
            {
                if (EditorUtility.IsPersistent(terminal))
                {
                    EditorGUILayout.HelpBox("Open the prefab in Prefab Mode, select this terminal, then choose Move settings to asset and save the prefab.", MessageType.Info);
                    return;
                }

                EditorGUILayout.HelpBox("This terminal has local session settings. Move them into an asset to keep editing them.", MessageType.Info);
                if (GUILayout.Button("Move settings to asset"))
                {
                    TerminalSessionUpgrade.Upgrade(terminal);
                }
                return;
            }
            if (GUILayout.Button("Open Project Settings > DxTerminal"))
            {
                SettingsService.OpenProjectSettings("Project/DxTerminal");
            }
        }

        private static RepairProblem Problems(TerminalUI terminal)
        {
            RepairProblem result = terminal._uiDocument == null || terminal._uiDocument.panelSettings == null ? RepairProblem.MissingDocument : default;
            if (terminal._themePack == null || terminal._fontPack == null || terminal._persistedFont == null)
            {
                result |= RepairProblem.MissingAssets;
            }
#if ENABLE_INPUT_SYSTEM
            if (terminal.TryGetComponent(out PlayerInput player))
            {
                terminal.TryGetComponent(out TerminalPlayerInputController controller);
                TerminalSetup.InputRepair repair = TerminalSetup.GetInputRepair(player, controller);
                if (repair == TerminalSetup.InputRepair.DefaultActions && player.actions != null)
                {
                    result |= RepairProblem.InvalidActions;
                }
                else if (repair == TerminalSetup.InputRepair.CSharpEvents)
                {
                    result |= RepairProblem.MissingReceiver;
                }
                else if (repair == TerminalSetup.InputRepair.Ready && player.enabled && controller != null && controller.enabled && controller.terminal == terminal)
                {
                    return result;
                }
            }
#endif
            if (terminal.TryGetComponent(out TerminalKeyboardController keyboard) && keyboard.enabled && keyboard.terminal == terminal)
            {
#if ENABLE_INPUT_SYSTEM
                if (keyboard.inputMode == InputMode.NewInputSystem)
                {
                    return result;
                }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
                if (keyboard.inputMode == InputMode.LegacyInputSystem)
                {
                    return result;
                }
#endif
            }
            return result | RepairProblem.MissingController;
        }

        private static void AddRepairs(VisualElement parent, TerminalUI terminal, RepairProblem problems)
        {
            if (problems.HasFlagNoAlloc(RepairProblem.MissingDocument))
            {
                TerminalEditorControls.Warning(parent, "The terminal needs a UI Document and panel.", "Use default panel", "FixDocument", () =>
                {
                    Undo.RecordObject(terminal, "Repair terminal document");
                    if (terminal._uiDocument == null)
                    {
                        terminal._uiDocument = terminal.TryGetComponent(out UIDocument existing) ? existing : Undo.AddComponent<UIDocument>(terminal.gameObject);
                    }
                    Undo.RecordObject(terminal._uiDocument, "Assign terminal panel");
                    CheckForUIDocumentProblems(terminal);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(terminal._uiDocument);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(terminal);
                });
            }
            else if (problems.HasFlagNoAlloc(RepairProblem.MissingAssets))
            {
                TerminalEditorControls.Warning(parent, "A theme, font pack or font is missing.", "Restore missing assets", "FixAppearance", () =>
                {
                    Undo.RecordObject(terminal, "Repair terminal appearance");
                    if (terminal._themePack == null && TryLoadDefault(DefaultThemePackGuid, out TerminalThemePack themePack))
                    {
                        terminal._themePack = themePack;
                    }
                    if (terminal._fontPack == null && TryLoadDefault(DefaultFontPackGuid, out TerminalFontPack fontPack))
                    {
                        terminal._fontPack = fontPack;
                    }
                    TrySetupDefaultFont(terminal);
                    TrySetupDefaultTheme(terminal);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(terminal);
                });
            }

            if (problems.HasFlagNoAlloc(RepairProblem.MissingController))
            {
#if ENABLE_INPUT_SYSTEM
                string label =
                    problems.HasFlagNoAlloc(RepairProblem.InvalidActions) ? "Use default actions"
                    : problems.HasFlagNoAlloc(RepairProblem.MissingReceiver) ? "Use C# events"
                    : "Set up Player Input";
#else
                const string label = "Set up keyboard";
#endif
                TerminalEditorControls.Warning(parent, "No active input controller can open this terminal from a key.", label, "FixController", () =>
                {
                    TerminalSetup.RepairInput(terminal);
                });
            }
        }

        public override VisualElement CreateInspectorGUI()
        {
            TerminalUI terminal = (TerminalUI)target;
            VisualElement root = new() { name = "TerminalInspector" };
            TerminalEditorStyles.Apply(root);
            root.AddToClassList("dx-inspector");
            UnityEditor.PackageManager.PackageInfo package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TerminalUI).Assembly);
            string version = package == null ? string.Empty : package.version;
            VisualElement header = TerminalEditorStyles.Header("Terminal UI", $"DxTerminal {version}");
            header.Add(
                new Button(() =>
                {
                    Application.OpenURL("https://ambiguous-interactive.github.io/DxTerminal/open.html");
                })
                {
                    text = "?",
                    tooltip = "Open the terminal guide",
                    name = "Help",
                }
            );
            root.Add(header);
            Label detail = header.Q<Label>(className: "dx-detail");
            Label status = TerminalEditorStyles.Text(string.Empty, "dx-status");
            status.name = "Status";
            root.Add(status);
            VisualElement validation = new() { name = "Validation" };
            validation.AddToClassList("dx-validation");
            root.Add(validation);
            BuildAppearance(TerminalEditorControls.Section(root, "Appearance"), terminal);
            BuildLayout(TerminalEditorControls.Section(root, "Layout"), terminal);
            AddRemainingSettings(root, terminal);
            Foldout live = null;
            TerminalState? lastState = null;
            CommandTier? lastTier = null;
            int lastCount = -1;
            RepairProblem? lastProblems = null;
            bool? lastPlaying = null;
            Refresh();
            root.schedule.Execute(Refresh).Every(250);
            return root;

            void Refresh()
            {
                if (terminal == null || this == null)
                {
                    return;
                }

                bool inPlayMode = Application.IsPlaying(terminal.gameObject);
                if (inPlayMode)
                {
                    if (live == null)
                    {
                        live = TerminalEditorControls.Section(root, "Play Mode overrides", false);
                        live.Add(TerminalEditorStyles.Text(TerminalSettingsEditor.LiveSessionNote, "dx-detail"));
                        foreach (string name in TerminalSettingsEditor.LiveSessionFields)
                        {
                            live.Add(new PropertyField(serializedObject.FindProperty(name)));
                        }
                        if (root.panel != null)
                        {
                            live.Bind(serializedObject);
                        }
                    }
                }
                else if (live != null)
                {
                    live.Unbind();
                    live.RemoveFromHierarchy();
                    live = null;
                }

                RepairProblem problems = Problems(terminal);
                if (lastProblems != problems)
                {
                    validation.Clear();
                    AddRepairs(validation, terminal, problems);
                    lastProblems = problems;
                }
                bool playing = inPlayMode && terminal.isActiveAndEnabled && Terminal.Shell != null && Terminal.Buffer != null;
                if (lastPlaying != playing)
                {
                    status.style.display = playing ? DisplayStyle.Flex : DisplayStyle.None;
                    lastPlaying = playing;
                }

                CommandTier tier = playing ? Terminal.Shell.ActiveTier : CommandTier.Developer;
                if (lastTier != tier)
                {
                    detail.text = $"DxTerminal {version} · {tier} tier";
                    lastTier = tier;
                }
                if (!playing)
                {
                    return;
                }
                int count = Terminal.Buffer.Count;
                TerminalState state = terminal.State;
                if (lastCount == count && lastState == state)
                {
                    return;
                }

                string mode = state switch
                {
                    TerminalState.OpenFull => "open (full)",
                    TerminalState.OpenSmall => "open (small)",
                    _ => "closed",
                };
                string unit = count == 1 ? "line" : "lines";
                status.text = $"● Play Mode · {mode} · {count} {unit}";
                lastCount = count;
                lastState = state;
            }
        }

        private void BuildLayout(VisualElement parent, TerminalUI terminal)
        {
            SerializedProperty anchor = serializedObject.FindProperty(nameof(TerminalUI.windowAnchor));
            string[] anchors = { "Top", "Bottom", "Auto" };
            TerminalEditorControls.Segments(parent, anchor, "Anchor", "Anchor", anchors, anchors);
            TerminalEditorControls.Height(parent, serializedObject.FindProperty(nameof(TerminalUI.maxHeight)), "FullHeight", "Full height", string.Empty);
            TerminalEditorControls.Height(parent, serializedObject.FindProperty(nameof(TerminalUI.smallTerminalRatio)), "SmallHeight", "Small height", " of full");
            SerializedProperty motion = serializedObject.FindProperty(nameof(TerminalUI._persistedMotionPreset));
            TerminalEditorControls.Segments(parent, motion, "Motion", "Motion", MotionPresetLabels, MotionPresetLabels, value =>
            {
                Change(terminal, "Set terminal motion", () =>
                {
                    terminal.SetMotionPreset((TerminalMotionPreset)value, persist: true);
                });
            });
            Label caption = TerminalEditorStyles.Text(string.Empty, "dx-detail");
            parent.Add(caption);
            UpdateCaption(motion);
            caption.TrackPropertyValue(motion, UpdateCaption);

            Foldout advanced = new() { text = "Narrow screens", value = false };
            parent.Add(advanced);
            TerminalEditorControls.Field(advanced, "Breakpoint", new IntegerField { bindingPath = nameof(TerminalUI.narrowWindowBreakpoint) });
            TerminalEditorControls.Field(advanced, "Min height", new IntegerField { bindingPath = nameof(TerminalUI.narrowWindowMinimumHeight) });
            advanced.Add(new Toggle("Safe area") { bindingPath = nameof(TerminalUI.respectSafeArea) });

            void UpdateCaption(SerializedProperty value)
            {
                caption.text = (TerminalMotionPreset)value.intValue switch
                {
                    TerminalMotionPreset.Off => "None · opens and closes immediately.",
                    TerminalMotionPreset.Snappy => "Snappy · 60 ms ease-out.",
                    _ => "Subtle · 120 ms ease-out. Replaces 2 curves and 3 times.",
                };
            }
        }

        private void AddRemainingSettings(VisualElement root, TerminalUI terminal)
        {
            Foldout input = TerminalEditorControls.Section(root, "Input", false);
            input.Add(
                new Toggle
                {
                    text = "Track Changes In Editor",
                    name = "TrackChangesInEditor",
                    bindingPath = "_trackChangesInEditor",
                }
            );
            input.Add(
                new IMGUIContainer(() =>
                {
                    if (terminal == null)
                    {
                        return;
                    }
                    serializedObject.Update();
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TerminalUI.keyBindings)), true);
                    serializedObject.ApplyModifiedProperties();
                })
            );
            Foldout session = TerminalEditorControls.Section(root, "Session", false);
            session.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI._settings)), "Override"));
            session.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI.id)), "Terminal ID"));
            session.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI._uiDocument)), "UI Document"));
            session.Add(
                new IMGUIContainer(() =>
                {
                    if (terminal != null)
                    {
                        RenderSessionSettings(terminal);
                    }
                })
            );
        }

        private void Change(TerminalUI terminal, string label, Action action)
        {
            Undo.RecordObject(terminal, label);
            action();
            PrefabUtility.RecordPrefabInstancePropertyModifications(terminal);
            serializedObject.Update();
        }

        [Flags]
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum RepairProblem
        {
            [Obsolete("Use default when setup is complete")]
            None = 0,
            MissingDocument = 1 << 0,
            MissingController = 1 << 1,
            MissingAssets = 1 << 2,
            InvalidActions = 1 << 3,
            MissingReceiver = 1 << 4,
        }
    }
#endif
}
