namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    [CustomEditor(typeof(CommandPaletteUI))]
    internal sealed class CommandPaletteUIEditor : Editor
    {
        internal static bool TryRepairDocument(CommandPaletteUI palette, PanelSettings defaults)
        {
            if (palette == null || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }
            UIDocument document = palette._uiDocument;
            if (document == null)
            {
                palette.TryGetComponent(out document);
            }
            if ((document == null || document.panelSettings == null) && defaults == null)
            {
                return false;
            }

            const string label = "Set up Quick launch";
            if (palette._uiDocument == null)
            {
                Undo.RecordObject(palette, label);
                if (document == null)
                {
                    document = Undo.AddComponent<UIDocument>(palette.gameObject);
                }
                palette._uiDocument = document;
                PrefabUtility.RecordPrefabInstancePropertyModifications(palette);
            }
            if (document.panelSettings == null)
            {
                Undo.RecordObject(document, label);
                document.panelSettings = defaults;
                PrefabUtility.RecordPrefabInstancePropertyModifications(document);
            }
            return true;
        }

        private static void ObjectInput<T>(VisualElement parent, string label, string path, bool scene = false)
            where T : Object
        {
            TerminalEditorControls.Field(
                parent,
                label,
                new ObjectField
                {
                    objectType = typeof(T),
                    bindingPath = path,
                    allowSceneObjects = scene,
                }
            );
        }

        public override VisualElement CreateInspectorGUI()
        {
            CommandPaletteUI palette = (CommandPaletteUI)target;
            VisualElement root = TerminalEditorControls.Inspector("Quick launch", "Command palette");
            Label status = TerminalEditorStyles.Text(string.Empty, "dx-status");
            status.name = "Status";
            root.Add(status);
            bool? playing = null;
            bool? open = null;
            bool? needsDocument = null;
            VisualElement validation = new();
            root.Add(validation);
            Foldout appearance = TerminalEditorControls.Section(root, "Appearance");
            ObjectInput<TerminalThemePack>(appearance, "Theme pack", nameof(CommandPaletteUI._themePack));
            ObjectInput<Font>(appearance, "Font", "_font");
            Choices(
                appearance,
                "Text size",
                "TextSize",
                nameof(CommandPaletteUI._textSize),
                nameof(CommandPaletteUI._overrideTextSize),
                new[] { "Small", "Medium", "Large" },
                TerminalUIEditor.TextSizeLabels,
                (int)TerminalTextSize.Small
            );

            Foldout layout = TerminalEditorControls.Section(root, "Layout");
            Number(layout, "Width", nameof(CommandPaletteUI.width), CommandPaletteUI.MinimumWidth);
            TerminalEditorControls.Height(layout, serializedObject.FindProperty(nameof(CommandPaletteUI.verticalPosition)), "Position", "Top offset", " of screen");
            TerminalEditorControls.Field(layout, "Visible rows", new SliderInt(1, 32) { bindingPath = nameof(CommandPaletteUI.maxVisibleRows), showInputField = true });
            Number(layout, "Row height", nameof(CommandPaletteUI.rowHeight), CommandPaletteUI.MinimumRowHeight);
            Choices(
                layout,
                "Motion",
                "Motion",
                nameof(CommandPaletteUI._motionPreset),
                nameof(CommandPaletteUI._overrideMotionPreset),
                TerminalUIEditor.MotionPresetLabels,
                TerminalUIEditor.MotionPresetLabels,
                (int)TerminalMotionPreset.Subtle
            );

            Foldout input = TerminalEditorControls.Section(root, "Input");
            VisualElement keys = new();
            Action refreshShortcut = null;
            input.Add(keys);
            TerminalEditorControls.Field(input, "Backend", new EnumField(palette.inputMode) { bindingPath = nameof(CommandPaletteUI.inputMode) });
            input.Add(new PropertyField(serializedObject.FindProperty(nameof(CommandPaletteUI.keyBindings)), "Editing and navigation"));
            Toggle close = new() { text = "Close after success", bindingPath = nameof(CommandPaletteUI.closeOnSuccessfulExecution) };
            input.Add(close);

            Foldout session = TerminalEditorControls.Section(root, "Session", false);
            ObjectInput<TerminalSettings>(session, "Override", nameof(CommandPaletteUI._settings));
            ObjectInput<UIDocument>(session, "UI Document", nameof(CommandPaletteUI._uiDocument), true);
            session.Add(
                new Button(() =>
                {
                    SettingsService.OpenProjectSettings("Project/DxTerminal");
                })
                {
                    text = "Open Project Settings › DxTerminal",
                }
            );

            Refresh(serializedObject);
            root.TrackSerializedObjectValue(serializedObject, Refresh);
            root.schedule.Execute(RefreshState).Every(250);
            return root;

            void Refresh(SerializedObject current)
            {
                keys.Clear();
                refreshShortcut = TerminalUIEditor.AddPaletteShortcut(keys, palette, "Toggle", "Toggle");
                RefreshState();
            }

            void RefreshState()
            {
                if (palette == null)
                {
                    return;
                }
                refreshShortcut?.Invoke();
                bool live = Application.IsPlaying(palette.gameObject) && palette.isActiveAndEnabled;
                if (live != playing)
                {
                    status.style.display = live ? DisplayStyle.Flex : DisplayStyle.None;
                    playing = live;
                }
                if (live && open != palette.IsOpen)
                {
                    open = palette.IsOpen;
                    status.text = open == true ? "● Play Mode · open" : "● Play Mode · closed";
                }

                bool missing = palette._uiDocument == null || palette._uiDocument.panelSettings == null;
                if (needsDocument == missing)
                {
                    return;
                }
                needsDocument = missing;
                validation.Clear();
                if (missing)
                {
                    Label unavailable = null;
                    TerminalEditorControls.Warning(validation, "Quick launch needs a UI Document with panel settings.", "Set up UI Document", "FixDocument", () =>
                    {
                        TerminalUIEditor.TryLoadDefault(TerminalUIEditor.DefaultPanelGuid, out PanelSettings defaults);
                        if (TryRepairDocument(palette, defaults))
                        {
                            serializedObject.Update();
                            RefreshState();
                        }
                        else if (unavailable == null)
                        {
                            unavailable = TerminalEditorStyles.Text("Assign panel settings or restore the package default.", "dx-message");
                            validation.Add(unavailable);
                        }
                    });
                }
            }
        }

        private void Number(VisualElement parent, string label, string path, float minimum)
        {
            SerializedProperty property = serializedObject.FindProperty(path);
            TerminalEditorControls.Field(
                parent,
                label,
                new MinimumFloatField(minimum)
                {
                    name = path,
                    bindingPath = path,
                    tooltip = property.tooltip,
                }
            );
        }

        private void Choices(VisualElement parent, string label, string id, string path, string flag, string[] values, string[] labels, int fallback)
        {
            SerializedProperty property = serializedObject.FindProperty(path);
            SerializedProperty custom = serializedObject.FindProperty(flag);
            TerminalEditorControls.Segments(parent, property, label, id, values, labels, option =>
            {
                Set(option, true);
            });
            Button inherit = new(() =>
            {
                Set(fallback, false);
            })
            {
                text = $"Use terminal {label.ToLowerInvariant()}",
            };
            parent.Add(inherit);
            Refresh(serializedObject);
            inherit.TrackSerializedObjectValue(serializedObject, Refresh);

            void Set(int option, bool local)
            {
                serializedObject.UpdateIfRequiredOrScript();
                property.intValue = option;
                custom.boolValue = local;
                serializedObject.ApplyModifiedProperties();
            }

            void Refresh(SerializedObject current)
            {
                inherit.SetEnabled(custom.boolValue || property.intValue != fallback);
            }
        }

        /*
            Unity 2021 draws [Min] with IMGUI, which requires an Editor OnGUI context.
            Clamp committed edits only so a binding refresh never rewrites an existing asset.
         */
        private sealed class MinimumFloatField : FloatField
        {
            public override float value
            {
                get { return base.value; }
                set { base.value = _minimum <= value && !float.IsInfinity(value) ? value : _minimum; }
            }

            private readonly float _minimum;

            public MinimumFloatField(float minimum)
            {
                _minimum = minimum;
                isDelayed = true;
            }
        }
    }
#endif
}
