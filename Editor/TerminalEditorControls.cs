#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class TerminalEditorControls
    {
        internal static VisualElement Inspector(string title, string description)
        {
            VisualElement root = new();
            TerminalEditorStyles.Apply(root);
            root.AddToClassList("dx-inspector");
            root.Add(TerminalEditorStyles.Header(title, description));
            return root;
        }

        internal static Foldout Section(VisualElement parent, string title, bool expanded = true)
        {
            Foldout section = new()
            {
                name = title,
                text = title,
                value = expanded,
                viewDataKey = $"DxTerminal.{title}",
            };
            section.AddToClassList("dx-section");
            section.contentContainer.AddToClassList("dx-section-content");
            parent.Add(section);
            return section;
        }

        internal static VisualElement Row(VisualElement parent, string label = null)
        {
            VisualElement row = new();
            row.AddToClassList("dx-row");
            row.AddToClassList("dx-control");
            if (label != null)
            {
                row.Add(TerminalEditorStyles.Text(label, "dx-caption"));
            }
            parent.Add(row);
            return row;
        }

        internal static void Field(VisualElement parent, string label, VisualElement input)
        {
            input.AddToClassList("dx-field");
            Row(parent, label).Add(input);
        }

        internal static void Segments(VisualElement parent, SerializedProperty property, string label, string prefix, string[] values, string[] labels, Action<int> apply = null)
        {
            VisualElement row = Row(parent, label);
            Button[] buttons = new Button[labels.Length];
            for (int i = 0; i < buttons.Length; ++i)
            {
                int option = i + 1;
                Button choice = new(() =>
                {
                    if (apply == null)
                    {
                        property.serializedObject.UpdateIfRequiredOrScript();
                        property.intValue = option;
                        property.serializedObject.ApplyModifiedProperties();
                    }
                    else
                    {
                        apply(option);
                    }
                    Refresh(property);
                })
                {
                    name = prefix + values[i],
                    text = labels[i],
                    tooltip = labels[i],
                };
                choice.AddToClassList("dx-segment");
                row.Add(choice);
                buttons[i] = choice;
            }

            Refresh(property);
            row.TrackPropertyValue(property, Refresh);

            void Refresh(SerializedProperty current)
            {
                for (int i = 0; i < buttons.Length; ++i)
                {
                    buttons[i].EnableInClassList("dx-selected", current.intValue == i + 1);
                }
            }
        }

        internal static void Height(VisualElement parent, SerializedProperty property, string name, string label, string suffix)
        {
            VisualElement row = Row(parent);
            row.Add(TerminalEditorStyles.Text(label, "dx-caption"));
            Label value = TerminalEditorStyles.Text(string.Empty, "dx-value");
            row.Add(value);
            Slider slider = new(0f, 1f)
            {
                bindingPath = property.propertyPath,
                name = name,
                tooltip = property.tooltip,
            };
            slider.AddToClassList("dx-height");
            parent.Add(slider);
            ShowPercent(property.floatValue);
            slider.RegisterValueChangedCallback(evt =>
            {
                ShowPercent(evt.newValue);
            });

            void ShowPercent(float current)
            {
                value.text = $"{Mathf.RoundToInt(current * 100)}%{suffix}";
            }
        }

        internal static void Warning(VisualElement parent, string message, string label, string name, Action fix)
        {
            VisualElement warning = new();
            warning.AddToClassList("dx-warning");
            warning.Add(TerminalEditorStyles.Text(message, "dx-message"));
            Button repair = new(() =>
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    fix();
                }
            })
            {
                text = label,
                name = name,
            };
            warning.Add(repair);
            parent.Add(warning);
            EditModeOnly(repair);
        }

        internal static void EditModeOnly(VisualElement control)
        {
            RefreshAvailability();
            control.schedule.Execute(RefreshAvailability).Every(250);

            void RefreshAvailability()
            {
                bool canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
                if (control.enabledSelf != canEdit)
                {
                    control.SetEnabled(canEdit);
                }
            }
        }
    }
}
#endif
