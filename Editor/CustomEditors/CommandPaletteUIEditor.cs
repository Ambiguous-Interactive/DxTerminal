#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    [CustomEditor(typeof(CommandPaletteUI))]
    internal sealed class CommandPaletteUIEditor : Editor
    {
        private static void RepairDocument(CommandPaletteUI palette)
        {
            const string label = "Set up Quick launch";
            Undo.RecordObject(palette, label);
            if (palette._uiDocument == null)
            {
                palette._uiDocument = palette.TryGetComponent(out UIDocument document) ? document : Undo.AddComponent<UIDocument>(palette.gameObject);
            }
            if (palette._uiDocument.panelSettings == null && TerminalUIEditor.TryLoadDefault(TerminalUIEditor.DefaultPanelGuid, out PanelSettings settings))
            {
                Undo.RecordObject(palette._uiDocument, label);
                palette._uiDocument.panelSettings = settings;
                PrefabUtility.RecordPrefabInstancePropertyModifications(palette._uiDocument);
            }
            PrefabUtility.RecordPrefabInstancePropertyModifications(palette);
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

        private static void Number(VisualElement parent, string label, string path)
        {
            TerminalEditorControls.Field(parent, label, new FloatField { bindingPath = path });
        }

        public override VisualElement CreateInspectorGUI()
        {
            CommandPaletteUI palette = (CommandPaletteUI)target;
            VisualElement root = TerminalEditorControls.Inspector("Quick launch", "Command palette");
            Label status = TerminalEditorStyles.Text(string.Empty, "dx-status");
            root.Add(status);
            status.style.display = Application.isPlaying ? DisplayStyle.Flex : DisplayStyle.None;
            if (Application.isPlaying)
            {
                ShowStatus();
                status.schedule.Execute(ShowStatus).Every(250);
            }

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
            Number(layout, "Width", nameof(CommandPaletteUI.width));
            TerminalEditorControls.Height(layout, serializedObject.FindProperty(nameof(CommandPaletteUI.verticalPosition)), "Position", "Top offset", " of screen");
            TerminalEditorControls.Field(layout, "Visible rows", new SliderInt(1, 32) { bindingPath = nameof(CommandPaletteUI.maxVisibleRows), showInputField = true });
            Number(layout, "Row height", nameof(CommandPaletteUI.rowHeight));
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
            return root;

            void Refresh(SerializedObject current)
            {
                keys.Clear();
                TerminalUIEditor.AddPaletteShortcut(keys, palette, "Toggle", "Toggle");
                validation.Clear();
                if (palette._uiDocument == null || palette._uiDocument.panelSettings == null)
                {
                    TerminalEditorControls.Warning(validation, "Quick launch needs a UI Document with panel settings.", "Set up UI Document", "FixDocument", () =>
                    {
                        RepairDocument(palette);
                        serializedObject.Update();
                        Refresh(serializedObject);
                    });
                }
            }

            void ShowStatus()
            {
                if (palette != null)
                {
                    status.text = palette.IsOpen ? "● Play Mode · open" : "● Play Mode · closed";
                }
            }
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
    }
}
#endif
