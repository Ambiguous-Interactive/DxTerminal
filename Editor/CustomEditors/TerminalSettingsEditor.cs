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

        internal static VisualElement Fields(SerializedObject serialized)
        {
            VisualElement fields = new();
            using SerializedProperty property = serialized.GetIterator();
            bool enterChildren = true;
            while (property.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (string.Equals(property.propertyPath, "m_Script", StringComparison.Ordinal))
                {
                    continue;
                }
                fields.Add(new PropertyField(property.Copy()));
                if (string.Equals(property.propertyPath, nameof(TerminalSettings.disabledCommands), StringComparison.Ordinal))
                {
                    fields.Add(
                        new Button(() =>
                        {
                            ShowCommands(serialized);
                        })
                        {
                            text = "Disable a command",
                        }
                    );
                    fields.Add(
                        new Button(() =>
                        {
                            CleanUp(serialized);
                        })
                        {
                            text = "Remove blanks and duplicates",
                        }
                    );
                }
            }
            return fields;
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
    }
}
#endif
