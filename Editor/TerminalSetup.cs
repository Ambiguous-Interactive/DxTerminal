#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System;
    using CustomEditors;
    using Input;
    using UI;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
#endif

    internal static class TerminalSetup
    {
#if ENABLE_INPUT_SYSTEM
        private const string DefaultActionsGuid = "f40eb2f460394757a946a7e3bf5b7108";
#endif

        internal static TerminalUI Create(GameObject parent, TerminalAnchor anchor = TerminalAnchor.Auto, string theme = null, bool quickLaunch = false)
        {
            GameObject owner = new("DxTerminal");
            try
            {
                owner.SetActive(false);
                StageUtility.PlaceGameObjectInCurrentStage(owner);
                GameObjectUtility.SetParentAndAlign(owner, parent);
#if ENABLE_INPUT_SYSTEM
                SetDefaultActions(owner.AddComponent<PlayerInput>());
#endif
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                TerminalUIEditor.ConfigureTerminal(terminal);
                terminal.windowAnchor = anchor;
                if (!string.IsNullOrEmpty(theme))
                {
                    terminal.SetTheme(theme, persist: true);
                }
                if (quickLaunch)
                {
                    CommandPaletteUI palette = owner.AddComponent<CommandPaletteUI>();
                    palette._uiDocument = terminal._uiDocument;
                    palette._themePack = terminal._themePack;
                }
                owner.SetActive(true);
                Undo.RegisterCreatedObjectUndo(owner, "Create DxTerminal");
                Selection.activeGameObject = owner;
                return terminal;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(owner);
                throw;
            }
        }

        internal static void RepairInput(TerminalUI terminal)
        {
            GameObject owner = terminal.gameObject;
            const string action = "Set up terminal input";
#if ENABLE_INPUT_SYSTEM
            if (!owner.TryGetComponent(out TerminalPlayerInputController controller))
            {
                controller = Undo.AddComponent<TerminalPlayerInputController>(owner);
            }
            Undo.RecordObject(controller, action);
            controller.terminal = terminal;
            controller.enabled = true;
            PrefabUtility.RecordPrefabInstancePropertyModifications(controller);
            if (owner.TryGetComponent(out TerminalKeyboardController keyboard))
            {
                Undo.RecordObject(keyboard, action);
                keyboard.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(keyboard);
            }
            if (!owner.TryGetComponent(out PlayerInput player))
            {
                player = Undo.AddComponent<PlayerInput>(owner);
            }
            Undo.RecordObject(player, action);
            if (player.actions == null)
            {
                SetDefaultActions(player);
            }
            player.enabled = true;
            PrefabUtility.RecordPrefabInstancePropertyModifications(player);
#else
            if (!owner.TryGetComponent(out TerminalKeyboardController controller))
            {
                controller = Undo.AddComponent<TerminalKeyboardController>(owner);
            }
            Undo.RecordObject(controller, action);
            controller.terminal = terminal;
#if ENABLE_LEGACY_INPUT_MANAGER
            controller.inputMode = InputMode.LegacyInputSystem;
#endif
            controller.enabled = true;
            PrefabUtility.RecordPrefabInstancePropertyModifications(controller);
#endif
        }

#if ENABLE_INPUT_SYSTEM
        private static void SetDefaultActions(PlayerInput player)
        {
            InputActionAsset actions = AssetDatabase.LoadAssetAtPath<InputActionAsset>(AssetDatabase.GUIDToAssetPath(DefaultActionsGuid));
            if (actions == null || actions.FindActionMap("DxTerminal") == null)
            {
                throw new InvalidOperationException("DxTerminal could not load the default input actions. Reimport DxTerminal.inputactions and try again.");
            }
            player.actions = actions;
            player.defaultActionMap = "DxTerminal";
            player.notificationBehavior = PlayerNotifications.InvokeCSharpEvents;
        }
#endif

        [MenuItem("GameObject/DxTerminal/Terminal", false, 10)]
        private static void CreateTerminal(MenuCommand command)
        {
            Create(command.context as GameObject);
        }
    }
}
#endif
