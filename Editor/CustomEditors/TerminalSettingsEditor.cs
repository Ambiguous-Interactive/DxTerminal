#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
    using System;
    using System.Collections.Generic;
    using Backend;
    using DxCommandTerminal.Helper;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    [CustomEditor(typeof(TerminalSettings))]
    internal sealed class TerminalSettingsEditor : Editor
    {
        internal const string LiveSessionNote = "These controls edit the running component. Rebuilding the UI reapplies its settings asset.";
        internal static readonly string[] LiveSessionFields =
        {
            nameof(TerminalUI.hintDisplayMode),
            nameof(TerminalUI.makeHintsClickable),
            nameof(TerminalUI.watchesHudEnabled),
            nameof(TerminalUI.watchesHudCorner),
            nameof(TerminalUI.watchesHudMaxRows),
            nameof(TerminalUI.watchesSampleRate),
            nameof(TerminalUI._logBufferSize),
            nameof(TerminalUI._historyBufferSize),
            nameof(TerminalUI._inputCaret),
            nameof(TerminalUI._cursorBlinkRateMilliseconds),
            nameof(TerminalUI.resetStateOnInit),
            nameof(TerminalUI.skipSameCommandsInHistory),
            nameof(TerminalUI.ignoreDefaultCommands),
            nameof(TerminalUI._ignoredLogTypes),
            nameof(TerminalUI._disabledCommands),
            nameof(TerminalUI._logUnityMessages),
            nameof(TerminalUI._stackTraceMode),
        };

        internal static VisualElement Fields(SerializedObject serialized, bool projectPage = false)
        {
            TerminalSettings settings = (TerminalSettings)serialized.targetObject;
            VisualElement root = TerminalEditorControls.Inspector(
                projectPage ? "DxTerminal" : "Terminal settings",
                projectPage ? "Project defaults for the terminal and Quick launch." : "Session values for components that use this asset."
            );
            if (projectPage)
            {
                Foldout asset = TerminalEditorControls.Section(root, "General");
                asset.Add(TerminalEditorStyles.Text("An asset assigned to a component overrides these defaults.", "dx-detail"));
                asset.Add(
                    new Button(() =>
                    {
                        Selection.activeObject = settings;
                        EditorGUIUtility.PingObject(settings);
                    })
                    {
                        text = "Select settings asset",
                        tooltip = AssetDatabase.GetAssetPath(settings),
                    }
                );
            }

            Foldout logs = TerminalEditorControls.Section(root, "Log and history");
            Bind(logs, "Log entries", nameof(TerminalSettings.logBufferSize), new CountField(1));
            Bind(logs, "History entries", nameof(TerminalSettings.historyBufferSize), new CountField(1));
            Check(logs, "Skip consecutive duplicates", nameof(TerminalSettings.skipSameCommandsInHistory));
            Check(logs, "Include Unity messages", nameof(TerminalSettings.logUnityMessages));
            Bind(logs, "Stack traces", nameof(TerminalSettings.stackTraceMode), new EnumField(settings.stackTraceMode));
            logs.Add(new PropertyField(serialized.FindProperty(nameof(TerminalSettings.ignoredLogTypes)), "Ignored log types"));

            Foldout input = TerminalEditorControls.Section(root, "Input");
            Bind(input, "Caret", nameof(TerminalSettings.inputCaret), new TextField());
            Bind(input, "Blink time (ms)", nameof(TerminalSettings.cursorBlinkRateMilliseconds), new CountField(0));
            Bind(input, "Show hints", nameof(TerminalSettings.hintDisplayMode), new EnumField(settings.hintDisplayMode));
            Check(input, "Make hints clickable", nameof(TerminalSettings.makeHintsClickable));
            Bind(input, "Quick launch", nameof(TerminalSettings.paletteToggleHotkey), new TextField());

            Foldout watches = TerminalEditorControls.Section(root, "Watches");
            Check(watches, "Show pinned values", nameof(TerminalSettings.watchesHudEnabled));
            Bind(watches, "Corner", nameof(TerminalSettings.watchesHudCorner), new EnumField(settings.watchesHudCorner));
            Bind(watches, "Max rows", nameof(TerminalSettings.watchesHudMaxRows), new CountField(1));
            Bind(watches, "Samples (Hz)", nameof(TerminalSettings.watchesSampleRate), new RateField());

            Foldout commands = TerminalEditorControls.Section(root, "Commands");
            Check(commands, "Reset state on start", nameof(TerminalSettings.resetStateOnInit));
            Check(commands, "Ignore built-in commands", nameof(TerminalSettings.ignoreDefaultCommands));
            commands.Add(new PropertyField(serialized.FindProperty(nameof(TerminalSettings.disabledCommands)), "Disabled commands"));
            commands.Add(
                new Button(() =>
                {
                    ShowCommands(serialized);
                })
                {
                    text = "Disable a command",
                }
            );
            commands.Add(
                new Button(() =>
                {
                    CleanUp(serialized);
                })
                {
                    text = "Remove blanks and duplicates",
                }
            );

            Foldout builds = TerminalEditorControls.Section(root, "Builds");
            Bind(builds, "Profile", nameof(TerminalSettings.buildProfile), new ObjectField { objectType = typeof(TerminalBuildProfile), allowSceneObjects = false });
            if (projectPage)
            {
                builds.Add(
                    new Button(() =>
                    {
                        SettingsService.OpenProjectSettings(TerminalBuildProvider.SettingsPath);
                    })
                    {
                        text = "Edit build profiles",
                    }
                );
            }
            else
            {
                builds.Add(TerminalEditorStyles.Text("Builds use only the project default asset.", "dx-detail"));
            }
            return root;

            void Bind(VisualElement parent, string label, string path, BindableElement field)
            {
                field.name = path;
                field.bindingPath = path;
                field.tooltip = serialized.FindProperty(path).tooltip;
                TerminalEditorControls.Field(parent, label, field);
            }

            void Check(VisualElement parent, string label, string path)
            {
                parent.Add(
                    new Toggle(label)
                    {
                        name = path,
                        bindingPath = path,
                        tooltip = serialized.FindProperty(path).tooltip,
                    }
                );
            }
        }

        internal static void Disable(SerializedObject serialized, string command)
        {
            serialized.UpdateIfRequiredOrScript();
            SerializedProperty disabled = serialized.FindProperty(nameof(TerminalSettings.disabledCommands));
            for (int i = 0; i < disabled.arraySize; ++i)
            {
                if (string.Equals(disabled.GetArrayElementAtIndex(i).stringValue, command, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            int index = disabled.arraySize;
            disabled.InsertArrayElementAtIndex(index);
            disabled.GetArrayElementAtIndex(index).stringValue = command;
            serialized.ApplyModifiedProperties();
        }

        internal static void CleanUp(SerializedObject serialized)
        {
            // A game's builder commands need not be registered in the editor.
            serialized.UpdateIfRequiredOrScript();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            SerializedProperty disabled = serialized.FindProperty(nameof(TerminalSettings.disabledCommands));
            for (int index = 0; index < disabled.arraySize; )
            {
                string command = disabled.GetArrayElementAtIndex(index).stringValue;
                if (string.IsNullOrWhiteSpace(command) || !seen.Add(command))
                {
                    disabled.DeleteArrayElementAtIndex(index);
                }
                else
                {
                    ++index;
                }
            }

            serialized.ApplyModifiedProperties();
        }

        private static void ShowCommands(SerializedObject serialized)
        {
            TerminalSettings settings = (TerminalSettings)serialized.targetObject;
            SortedSet<string> available = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, attribute) in CommandShell.RegisteredCommands.Value)
            {
                if (!attribute.Default || !settings.ignoreDefaultCommands)
                {
                    available.Add(attribute.Name);
                }
            }

            if (settings.disabledCommands != null)
            {
                available.ExceptWith(settings.disabledCommands);
            }
            GenericMenu menu = new();
            foreach (string command in available)
            {
                menu.AddItem(new GUIContent(LogTextSanitizer.Sanitize(command)), false, () =>
                {
                    if (settings != null)
                    {
                        using SerializedObject targetSettings = new(settings);
                        Disable(targetSettings, command);
                    }
                });
            }
            if (available.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("No more commands to disable"));
            }
            menu.ShowAsContext();
        }

        public override VisualElement CreateInspectorGUI()
        {
            return Fields(serializedObject);
        }

        // Match the minimum values from the property drawers without writing on bind.
        private sealed class CountField : IntegerField
        {
            public override int value
            {
                get { return base.value; }
                set { base.value = Math.Max(_minimum, value); }
            }

            private readonly int _minimum;

            internal CountField(int minimum)
            {
                _minimum = minimum;
                isDelayed = true;
            }
        }

        private sealed class RateField : FloatField
        {
            public override float value
            {
                get { return base.value; }
                set { base.value = Mathf.Max(0.5f, value); }
            }

            internal RateField()
            {
                isDelayed = true;
            }
        }
    }
}
#endif
