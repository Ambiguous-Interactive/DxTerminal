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
        internal static bool TryRecordQuickLaunch(CommandPaletteUI palette, Object owner, string shortcut)
        {
            if (palette == null || owner == null || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }

            // A locked inspector can outlive the settings assignment shown beside Record.
            TerminalSettings settings = palette.ResolveShortcutSettings();
            Object current = settings == null ? palette : settings;
            if (owner != current)
            {
                return false;
            }

            if (settings == null)
            {
                Save(palette, "Record Quick launch shortcut", () =>
                {
                    palette.toggleHotkey = shortcut;
                });
            }
            else
            {
                Save(settings, "Record shared Quick launch shortcut", () =>
                {
                    settings.paletteToggleHotkey = shortcut;
                });
            }
            return true;
        }

        internal static void AddPaletteShortcut(VisualElement parent, CommandPaletteUI palette, string label, string name)
        {
            TerminalSettings settings = palette.ResolveShortcutSettings();
            Object owner = settings == null ? palette : settings;
            _ = new TerminalShortcutField(
                parent,
                label,
                name,
                () =>
                {
                    return owner == null ? string.Empty
                        : settings == null ? palette.toggleHotkey
                        : settings.paletteToggleHotkey;
                },
                value =>
                {
                    TryRecordQuickLaunch(palette, owner, value);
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

        private static Component KeyboardSource(TerminalUI terminal)
        {
#if ENABLE_INPUT_SYSTEM
            if (
                terminal.TryGetComponent(out TerminalPlayerInputController controller)
                && controller.enabled
                && controller.terminal == terminal
                && terminal.TryGetComponent(out PlayerInput player)
                && player.enabled
                && TerminalSetup.HasOpeningAction(player, controller)
            )
            {
                // Recording overrides only affect the packaged map while it is active.
                InputActionMap map = player.actions.FindActionMap(player.defaultActionMap);
                return map.id == TerminalPlayerInputController.PackageMapId ? controller : player;
            }
#endif
            return terminal.TryGetComponent(out TerminalKeyboardController keyboard) && keyboard.enabled && keyboard.terminal == terminal ? keyboard : null;
        }

        private static void AddKeyboard(VisualElement parent, Component source)
        {
#if ENABLE_INPUT_SYSTEM
            if (source is PlayerInput player)
            {
                parent.Add(
                    new Button(() =>
                    {
                        Selection.activeObject = player.actions;
                    })
                    {
                        text = "Edit custom input actions",
                        name = "EditCustomActions",
                    }
                );
                return;
            }

            if (source is TerminalPlayerInputController controller)
            {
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
            if (source is not TerminalKeyboardController keyboard)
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
                    if (EditorApplication.isPlayingOrWillChangePlaymode)
                    {
                        return;
                    }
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
                TerminalEditorControls.EditModeOnly(add);
                parent.Add(add);
                return;
            }

            AddPaletteShortcut(parent, palette, "Quick launch", "QuickLaunch");
        }

        private static void AddHints(VisualElement parent, TerminalUI terminal, Action rebuild)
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
            TerminalEditorControls.EditModeOnly(hints);
            hints.RegisterValueChangedCallback(evt =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    hints.SetValueWithoutNotify(evt.previousValue);
                    return;
                }
                HintDisplayMode value = (HintDisplayMode)(hints.index + 1);
                if (legacy)
                {
                    Save(terminal, "Change scene hints", () =>
                    {
                        terminal.hintDisplayMode = value;
                    });
                    return;
                }

                bool needsProjectSettings = settings == null;
                if (needsProjectSettings)
                {
                    settings = TerminalSettingsProvider.GetOrCreate();
                }
                Save(settings, "Change shared terminal hints", () =>
                {
                    settings.hintDisplayMode = value;
                });
                if (needsProjectSettings)
                {
                    // Hints and Quick launch now read from the new default.
                    rebuild();
                }
            });
        }

        private Action AddRemainingSettings(VisualElement root, TerminalUI terminal)
        {
            Foldout input = TerminalEditorControls.Section(root, "Input");
            input.Add(
                new Toggle
                {
                    text = "Track Changes In Editor",
                    name = "TrackChangesInEditor",
                    bindingPath = "_trackChangesInEditor",
                }
            );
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

            Component keyboard = null;
            bool hadKeyboard = false;
            CommandPaletteUI palette = null;
            TerminalSettings assigned = null;
            bool hadPalette = false;
            Rebuild();
            source.TrackPropertyValue(serializedObject.FindProperty(nameof(TerminalUI._settings)), current =>
            {
                Rebuild();
            });
            root.RegisterCallback<AttachToPanelEvent>(evt =>
            {
                Undo.undoRedoPerformed += Rebuild;
                EditorApplication.projectChanged += Rebuild;
            });
            root.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                Undo.undoRedoPerformed -= Rebuild;
                EditorApplication.projectChanged -= Rebuild;
            });
            return RefreshInput;

            void RefreshInput()
            {
                // A destroyed controller compares equal to null, but its old fields still need to leave.
                bool hasPalette = terminal.TryGetComponent(out CommandPaletteUI current);
                if (
                    (hadKeyboard && keyboard == null)
                    || keyboard != KeyboardSource(terminal)
                    || hadPalette != hasPalette
                    || palette != current
                    || (hasPalette && assigned != current._settings)
                )
                {
                    Rebuild();
                }
            }

            void Rebuild()
            {
                if (terminal == null || this == null)
                {
                    return;
                }
                keys.Clear();
                keyboard = KeyboardSource(terminal);
                hadKeyboard = keyboard != null;
                AddKeyboard(keys, keyboard);
                hadPalette = terminal.TryGetComponent(out palette);
                assigned = hadPalette ? palette._settings : null;
                AddQuickLaunch(keys, terminal, Rebuild);
                AddHints(keys, terminal, Rebuild);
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
