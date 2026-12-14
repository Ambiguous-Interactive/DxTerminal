#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
    using System;
    using Backend;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine.UIElements;

    [CustomEditor(typeof(TerminalBuildProfile))]
    internal sealed class TerminalBuildProfileEditor : Editor
    {
        internal static VisualElement Fields(SerializedObject serialized)
        {
            TerminalBuildProfile profile = (TerminalBuildProfile)serialized.targetObject;
            VisualElement root = TerminalEditorControls.Inspector("Build profile", "Choose who can run commands in each build.");
            root.AddToClassList("dx-build-profile");
            VisualElement presets = TerminalEditorControls.Row(root);
            Preset("Recommended", "Recommended", profile.UseRecommended);
            Preset("PlayerConsole", "Player console", profile.UsePlayerConsole);
            int players = 0;
            int testers = 0;
            int developers = 0;
            foreach (CommandCompatibilityBake.AttributedCommand command in CommandCompatibilityBake.CollectAttributedCommands())
            {
                if (!TerminalBuildOptions.Unrestricted.KeepsPlayerHandler(command.Attribute))
                {
                    continue;
                }
#pragma warning disable CS0618 // Older commands carry their Developer tier in a separate flag.
                CommandTier tier = command.Attribute.DevelopmentOnly ? CommandTier.Developer : command.Attribute.Tier;
#pragma warning restore CS0618
                switch (tier)
                {
                    case CommandTier.Player:
                        ++players;
                        break;
                    case CommandTier.Tester:
                        ++testers;
                        break;
                    default:
                        ++developers;
                        break;
                }
            }

            root.Add(TerminalEditorStyles.Text("Counts include attributed commands with a Player context.", "dx-detail"));
            VisualElement kinds = new();
            kinds.AddToClassList("dx-build-kinds");
            root.Add(kinds);
            Kind(nameof(TerminalBuildProfile.Editor));
            Kind(nameof(TerminalBuildProfile.Development));
            Kind(nameof(TerminalBuildProfile.Release));
            Label help = TerminalEditorStyles.Text(
                "Strip removes catalog and linker references. Disable keeps the code and rejects calls. Mono can keep the IL. Builder commands remain in the build.",
                "dx-detail"
            );
            help.name = "BuildProfileHelp";
            root.Add(help);
            return root;

            void Preset(string name, string caption, Action action)
            {
                Button button = new(() =>
                {
                    serialized.ApplyModifiedProperties();
                    Undo.RecordObject(profile, "Apply terminal preset");
                    action();
                    EditorUtility.SetDirty(profile);
                    serialized.Update();
                })
                {
                    name = name,
                    text = caption,
                };
                button.AddToClassList("dx-segment");
                presets.Add(button);
            }

            void Kind(string kind)
            {
                Foldout column = TerminalEditorControls.Section(kinds, kind);
                SerializedProperty group = serialized.FindProperty(kind);
                SerializedProperty tiers = group.FindPropertyRelative(nameof(TerminalBuildOptions.EnabledTiers));
                Flag(column, tiers, kind + "Player", $"Player · {players}", (int)CommandTiers.Player);
                Flag(column, tiers, kind + "Tester", $"Tester · {testers}", (int)CommandTiers.Tester);
                Flag(column, tiers, kind + "Developer", $"Developer · {developers}", (int)CommandTiers.Developer);

                string[] modes = { "Strip", "Disable" };
                TerminalEditorControls.Segments(column, group.FindPropertyRelative(nameof(TerminalBuildOptions.OffTierMode)), "Off tiers", kind, modes, modes);
                SerializedProperty includeUI = group.FindPropertyRelative(nameof(TerminalBuildOptions.IncludeTerminalUI));
                column.Add(
                    new Toggle
                    {
                        text = "Include terminal UI",
                        name = kind + "UI",
                        bindingPath = includeUI.propertyPath,
                    }
                );
                VisualElement input = new();
                column.Add(input);
                input.Add(TerminalEditorStyles.Text("Open with", "dx-detail"));
                SerializedProperty gestures = group.FindPropertyRelative(nameof(TerminalBuildOptions.OpenGestures));
                Flag(input, gestures, kind + "Keys", "Keyboard", (int)OpenGestures.Keys);
                Flag(input, gestures, kind + "Touch", "Touch bindings", (int)OpenGestures.Touch);
                Flag(input, gestures, kind + "Tap", "Three-finger tap", (int)OpenGestures.ThreeFingerTap);
                if (string.Equals(kind, nameof(TerminalBuildProfile.Development), StringComparison.Ordinal))
                {
                    Flag(input, gestures, kind + "Corner", "Corner button", (int)OpenGestures.CornerButton);
                }
                Flag(input, gestures, kind + "Gamepad", "View + Menu", (int)OpenGestures.Gamepad);
                input.SetEnabled(includeUI.boolValue);
                input.TrackPropertyValue(includeUI, current =>
                {
                    input.SetEnabled(current.boolValue);
                });
            }
        }

        private static void Flag(VisualElement parent, SerializedProperty property, string name, string text, int mask)
        {
            Toggle toggle = new() { text = text, name = name };
            parent.Add(toggle);
            Refresh(property);
            toggle.TrackPropertyValue(property, Refresh);
            toggle.RegisterValueChangedCallback(evt =>
            {
                property.serializedObject.UpdateIfRequiredOrScript();
                property.intValue = evt.newValue ? property.intValue | mask : property.intValue & ~mask;
                property.serializedObject.ApplyModifiedProperties();
            });

            void Refresh(SerializedProperty source)
            {
                toggle.SetValueWithoutNotify((source.intValue & mask) != 0);
            }
        }

        public override VisualElement CreateInspectorGUI()
        {
            return Fields(serializedObject);
        }
    }
}
#endif
