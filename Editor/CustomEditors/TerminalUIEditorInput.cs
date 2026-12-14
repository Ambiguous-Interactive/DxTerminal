#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
    using System;
    using System.Collections.Generic;
    using Backend;
    using Input;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
#endif

    public sealed partial class TerminalUIEditor
    {
        internal static void AddPaletteShortcut(VisualElement parent, CommandPaletteUI palette, string label, string name)
        {
            TerminalSettings settings = palette.ResolveShortcutSettings();
            _ = new TerminalShortcutField(
                parent,
                label,
                name,
                () =>
                {
                    return settings == null ? palette.toggleHotkey : settings.paletteToggleHotkey;
                },
                value =>
                {
                    if (settings == null)
                    {
                        Save(palette, "Record Quick launch shortcut", () =>
                        {
                            palette.toggleHotkey = value;
                        });
                    }
                    else
                    {
                        Save(settings, "Record shared Quick launch shortcut", () =>
                        {
                            settings.paletteToggleHotkey = value;
                        });
                    }
                }
            );
            if (settings != null)
            {
                parent.Add(TerminalEditorStyles.Text($"Quick launch is shared through {settings.name}.", "dx-detail"));
            }
        }

        private static void Save(Object owner, string label, Action change)
        {
            Undo.RecordObject(owner, label);
            change();
            if (owner is Component component)
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }
            EditorUtility.SetDirty(owner);
        }

        private static TerminalSettings Settings(TerminalUI terminal)
        {
            if (terminal._settings == null && terminal.HasLegacySessionValues)
            {
                return null;
            }
            return TerminalSettings.Resolve(terminal._settings);
        }

        private static void AddKeyboard(VisualElement parent, TerminalUI terminal)
        {
#if ENABLE_INPUT_SYSTEM
            if (
                terminal.TryGetComponent(out TerminalPlayerInputController controller)
                && controller.enabled
                && terminal.TryGetComponent(out PlayerInput player)
                && player.actions != null
            )
            {
                InputActionMap map = player.actions.FindActionMap("DxTerminal");
                if (map == null || map.id != TerminalPlayerInputController.PackageMapId)
                {
                    parent.Add(
                        new Button(() =>
                        {
                            Selection.activeObject = player.actions;
                        })
                        {
                            text = "Edit custom input actions",
                        }
                    );
                    return;
                }

                _ = new TerminalShortcutField(
                    parent,
                    "Toggle",
                    "Toggle",
                    () =>
                    {
                        return string.IsNullOrEmpty(controller._toggleOverride) ? "`" : controller._toggleOverride;
                    },
                    value =>
                    {
                        Save(controller, "Record toggle shortcut", () =>
                        {
                            controller._toggleOverride = string.Equals(value, "`", StringComparison.Ordinal) ? string.Empty : value;
                        });
                    }
                );
                _ = new TerminalShortcutField(
                    parent,
                    "Full toggle",
                    "FullToggle",
                    () =>
                    {
                        return string.IsNullOrEmpty(controller._fullOverride) ? "shift+`" : controller._fullOverride;
                    },
                    value =>
                    {
                        Save(controller, "Record full toggle shortcut", () =>
                        {
                            controller._fullOverride = string.Equals(value, "shift+`", StringComparison.Ordinal) ? string.Empty : value;
                        });
                    }
                );
                TerminalEditorControls.Field(parent, "Gamepad", TerminalEditorStyles.Text("Hold View + Menu", "dx-message"));
                return;
            }
#endif
            if (!terminal.TryGetComponent(out TerminalKeyboardController keyboard) || !keyboard.enabled)
            {
                return;
            }
            _ = new TerminalShortcutField(
                parent,
                "Toggle",
                "Toggle",
                () =>
                {
                    return keyboard.toggleHotkey;
                },
                value =>
                {
                    Save(keyboard, "Record toggle shortcut", () =>
                    {
                        keyboard.toggleHotkey = value;
                    });
                }
            );
            _ = new TerminalShortcutField(
                parent,
                "Full toggle",
                "FullToggle",
                () =>
                {
                    return keyboard.toggleFullHotkey;
                },
                value =>
                {
                    Save(keyboard, "Record full toggle shortcut", () =>
                    {
                        keyboard.toggleFullHotkey = value;
                    });
                }
            );
        }

        private static void AddQuickLaunch(VisualElement parent, TerminalUI terminal, Action rebuild)
        {
            if (!terminal.TryGetComponent(out CommandPaletteUI palette))
            {
                Button add = new(() =>
                {
                    CommandPaletteUI created = Undo.AddComponent<CommandPaletteUI>(terminal.gameObject);
                    Save(created, "Add Quick launch", () =>
                    {
                        created._uiDocument = terminal._uiDocument;
                        created._themePack = terminal._themePack;
                        created._settings = terminal._settings;
                    });
                    rebuild();
                })
                {
                    text = "Add Quick launch",
                    name = "AddQuickLaunch",
                };
                add.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                parent.Add(add);
                return;
            }

            AddPaletteShortcut(parent, palette, "Quick launch", "QuickLaunch");
        }

        private static void AddHints(VisualElement parent, TerminalUI terminal)
        {
            TerminalSettings settings = Settings(terminal);
            HintDisplayMode mode = settings == null ? terminal.hintDisplayMode : settings.hintDisplayMode;
            int selected = mode switch
            {
                HintDisplayMode.Always => 0,
                HintDisplayMode.Never => 2,
                _ => 1,
            };
            DropdownField hints = new(new List<string> { "Always", "While typing", "Off" }, selected) { name = "Hints" };
            TerminalEditorControls.Field(parent, "Hints", hints);
            bool legacy = terminal._settings == null && terminal.HasLegacySessionValues;
            string caption =
                legacy ? "Hints use this scene's original settings."
                : settings == null ? "Changing hints creates shared project settings."
                : $"Hints are shared through {settings.name}.";
            parent.Add(TerminalEditorStyles.Text(caption, "dx-detail"));
            hints.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            hints.RegisterValueChangedCallback(evt =>
            {
                HintDisplayMode value = (HintDisplayMode)(hints.index + 1);
                if (legacy)
                {
                    Save(terminal, "Change scene hints", () =>
                    {
                        terminal.hintDisplayMode = value;
                    });
                    return;
                }

                if (settings == null)
                {
                    settings = TerminalSettingsProvider.GetOrCreate();
                }
                Save(settings, "Change shared terminal hints", () =>
                {
                    settings.hintDisplayMode = value;
                });
            });
        }

        private void AddRemainingSettings(VisualElement root, TerminalUI terminal)
        {
            Foldout input = TerminalEditorControls.Section(root, "Input");
            VisualElement keys = new();
            input.Add(keys);
            input.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI.keyBindings)), "Editing and navigation"));

            Foldout session = TerminalEditorControls.Section(root, "Session", false);
            session.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI._settings)), "Override"));
            VisualElement source = new();
            session.Add(source);
            session.Add(
                new Button(() =>
                {
                    SettingsService.OpenProjectSettings("Project/DxTerminal");
                })
                {
                    text = "Open Project Settings › DxTerminal",
                    name = "ProjectSettings",
                }
            );
            session.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI.id)), "Terminal ID"));
            session.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI._uiDocument)), "UI Document"));

            Foldout events = TerminalEditorControls.Section(root, "Events", false);
            events.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI._onOpened)), "Opened"));
            events.Add(new PropertyField(serializedObject.FindProperty(nameof(TerminalUI._onClosed)), "Closed"));

            Rebuild();
            source.TrackPropertyValue(serializedObject.FindProperty(nameof(TerminalUI._settings)), current =>
            {
                Rebuild();
            });
            root.RegisterCallback<AttachToPanelEvent>(evt =>
            {
                Undo.undoRedoPerformed += Rebuild;
            });
            root.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                Undo.undoRedoPerformed -= Rebuild;
            });
            _refreshInput = Rebuild;

            void Rebuild()
            {
                if (terminal == null || this == null)
                {
                    return;
                }
                keys.Clear();
                AddKeyboard(keys, terminal);
                AddQuickLaunch(keys, terminal, Rebuild);
                AddHints(keys, terminal);
                source.Clear();
                if (terminal._settings != null)
                {
                    source.Add(
                        new Button(() =>
                        {
                            Selection.activeObject = terminal._settings;
                        })
                        {
                            text = "Edit assigned settings",
                        }
                    );
                }
                else if (terminal.HasLegacySessionValues && EditorUtility.IsPersistent(terminal))
                {
                    source.Add(
                        TerminalEditorStyles.Text("Open the prefab in Prefab Mode, select this terminal, then choose Move settings to asset and save the prefab.", "dx-detail")
                    );
                }
                else if (terminal.HasLegacySessionValues)
                {
                    TerminalEditorControls.Warning(source, "This terminal uses its original scene settings.", "Move settings to asset", "Upgrade", () =>
                    {
                        TerminalSessionUpgrade.Upgrade(terminal);
                        Rebuild();
                    });
                    source.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                }
                else
                {
                    source.Add(TerminalEditorStyles.Text("Buffer, history and log forwarding come from Project Settings.", "dx-detail"));
                }
            }
        }
    }
}
#endif
