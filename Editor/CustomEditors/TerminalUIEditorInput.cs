namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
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
            palette.TryResolveShortcutSettings(out TerminalSettings settings);
            Object current = settings == null ? palette : settings;
            if (owner != current)
            {
                return false;
            }

            if (settings == null)
            {
                Save(palette, "Record Quick launch shortcut", () =>
                {
                    palette._useLocalShortcut = true;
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

        internal static Action AddPaletteShortcut(VisualElement parent, CommandPaletteUI palette, string label, string name)
        {
            Object owner = null;
            string displayed = null;
            Label source = TerminalEditorStyles.Text(string.Empty, "dx-detail");
            TerminalShortcutField field = null;
            Button inherit = new(() =>
            {
                if (palette != null && palette._settings == null && !EditorApplication.isPlayingOrWillChangePlaymode && TerminalSettings.Resolve(null) != null)
                {
                    Save(palette, "Use project shortcut", () =>
                    {
                        palette._useLocalShortcut = false;
                        palette.toggleHotkey = CommandPaletteUI.DefaultShortcut;
                    });
                }
                field.Refresh();
            })
            {
                text = "Use project shortcut",
                name = "UseProjectShortcut",
            };
            TerminalEditorControls.EditModeOnly(inherit);
            field = new TerminalShortcutField(parent, label, name, Read, value =>
            {
                return TryRecordQuickLaunch(palette, owner, value);
            });
            parent.Add(source);
            parent.Add(inherit);
            return RefreshShared;

            void RefreshShared()
            {
                if (owner is TerminalSettings settings && (settings == null || !string.Equals(displayed, settings.paletteToggleHotkey, StringComparison.Ordinal)))
                {
                    field.Refresh();
                }
            }

            string Read()
            {
                source.style.display = DisplayStyle.None;
                inherit.style.display = DisplayStyle.None;
                if (palette == null)
                {
                    return string.Empty;
                }
                if (palette.TryResolveShortcutSettings(out TerminalSettings settings))
                {
                    owner = settings;
                    source.text = $"Quick launch is shared through {settings.name}.";
                    source.style.display = DisplayStyle.Flex;
                    displayed = settings.paletteToggleHotkey;
                    return displayed;
                }

                owner = palette;
                if (TerminalSettings.Resolve(null) != null)
                {
                    inherit.style.display = DisplayStyle.Flex;
                }
                return palette.toggleHotkey;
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

        private static bool TryGetKeyboardSource(TerminalUI terminal, out Component source)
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
                source = map.id == TerminalPlayerInputController.PackageMapId ? controller : player;
                return true;
            }
#endif
            source = terminal.TryGetComponent(out TerminalKeyboardController keyboard) && keyboard.enabled && keyboard.terminal == terminal ? keyboard : null;
            return source != null;
        }

        private static void AddKeyboard(VisualElement parent, TerminalUI terminal, Component source)
        {
            bool Record(string undoLabel, Action save)
            {
                if (source == null || terminal == null || !TryGetKeyboardSource(terminal, out Component active) || active != source)
                {
                    return false;
                }
                Save(source, undoLabel, save);
                return true;
            }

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
                        return controller == null ? string.Empty
                            : string.IsNullOrEmpty(controller._toggleOverride) ? "`"
                            : controller._toggleOverride;
                    },
                    value =>
                    {
                        return Record("Record toggle shortcut", () =>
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
                        return controller == null ? string.Empty
                            : string.IsNullOrEmpty(controller._fullOverride) ? "shift+`"
                            : controller._fullOverride;
                    },
                    value =>
                    {
                        return Record("Record full toggle shortcut", () =>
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
                    return keyboard == null ? string.Empty : keyboard.toggleHotkey;
                },
                value =>
                {
                    return Record("Record toggle shortcut", () =>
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
                    return keyboard == null ? string.Empty : keyboard.toggleFullHotkey;
                },
                value =>
                {
                    return Record("Record full toggle shortcut", () =>
                    {
                        keyboard.toggleFullHotkey = value;
                    });
                }
            );
        }

        private static Action AddQuickLaunch(VisualElement parent, TerminalUI terminal, Action rebuild)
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
                return null;
            }

            return AddPaletteShortcut(parent, palette, "Quick launch", "QuickLaunch");
        }

        private static void AddHints(VisualElement parent, TerminalUI terminal, Action rebuild)
        {
            bool legacy = terminal._settings == null && terminal.HasLegacySessionValues;
            TerminalSettings settings = legacy ? null : TerminalSettings.Resolve(terminal._settings);
            HintDisplayMode mode = settings == null ? terminal.hintDisplayMode : settings.hintDisplayMode;
            int selected = mode switch
            {
                HintDisplayMode.Always => 0,
                HintDisplayMode.Never => 2,
                _ => 1,
            };
            DropdownField hints = new(new List<string> { "Always", "While typing", "Off" }, selected) { name = "Hints" };
            TerminalEditorControls.Field(parent, "Hints", hints);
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
            Action refreshShortcut = null;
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
                bool hasKeyboard = TryGetKeyboardSource(terminal, out Component active);
                if (hadKeyboard != hasKeyboard || keyboard != active || hadPalette != hasPalette || palette != current || (hasPalette && assigned != current._settings))
                {
                    Rebuild();
                }
                refreshShortcut?.Invoke();
            }

            void Rebuild()
            {
                if (terminal == null || this == null)
                {
                    return;
                }
                keys.Clear();
                hadKeyboard = TryGetKeyboardSource(terminal, out keyboard);
                AddKeyboard(keys, terminal, keyboard);
                hadPalette = terminal.TryGetComponent(out palette);
                assigned = hadPalette ? palette._settings : null;
                refreshShortcut = AddQuickLaunch(keys, terminal, Rebuild);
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
#endif
}
