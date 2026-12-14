namespace WallstopStudios.DxCommandTerminal.Editor
{
#if UNITY_EDITOR
    using System;
    using CustomEditors;
    using Input;
    using UI;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.Events;
    using UnityEngine.InputSystem;
#endif

    internal static class TerminalSetup
    {
        private const string DefaultActionsGuid = "f40eb2f460394757a946a7e3bf5b7108";

        internal static TerminalUI Create(GameObject parent, TerminalAnchor anchor = TerminalAnchor.Auto, string theme = null, bool quickLaunch = false)
        {
            GameObject owner = new("DxTerminal");
            try
            {
                owner.SetActive(false);
                StageUtility.PlaceGameObjectInCurrentStage(owner);
                GameObjectUtility.SetParentAndAlign(owner, parent);
#if ENABLE_INPUT_SYSTEM
                SetDefaultActions(owner.AddComponent<PlayerInput>(), LoadDefaultActions(DefaultActionsGuid));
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

        internal static void RepairInput(TerminalUI terminal, string defaultActionsGuid = DefaultActionsGuid)
        {
            GameObject owner = terminal.gameObject;
            const string action = "Set up terminal input";
#if ENABLE_INPUT_SYSTEM
            owner.TryGetComponent(out TerminalPlayerInputController controller);
            owner.TryGetComponent(out PlayerInput player);
            InputRepair repair = GetInputRepair(player, controller);
            // Load before editing the scene. A missing asset must not leave half a repair.
            InputActionAsset defaults = repair == InputRepair.DefaultActions ? LoadDefaultActions(defaultActionsGuid) : null;
            if (controller == null)
            {
                controller = Undo.AddComponent<TerminalPlayerInputController>(owner);
            }
            Undo.RecordObject(controller, action);
            controller.terminal = terminal;
            controller.enabled = true;
            if (owner.TryGetComponent(out TerminalKeyboardController keyboard))
            {
                Undo.RecordObject(keyboard, action);
                keyboard.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(keyboard);
            }
            if (player == null)
            {
                player = Undo.AddComponent<PlayerInput>(owner);
            }
            Undo.RecordObject(player, action);
            if (defaults != null)
            {
                SetDefaultActions(player, defaults);
                controller.toggleSmallActionName = "ToggleSmall";
            }
            else if (repair == InputRepair.CSharpEvents)
            {
                player.notificationBehavior = PlayerNotifications.InvokeCSharpEvents;
            }
            player.enabled = true;
            PrefabUtility.RecordPrefabInstancePropertyModifications(controller);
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
        internal static bool HasOpeningAction(PlayerInput player, TerminalPlayerInputController controller)
        {
            return GetInputRepair(player, controller) == InputRepair.Ready;
        }

        internal static InputRepair GetInputRepair(PlayerInput player, TerminalPlayerInputController controller)
        {
            if (player == null)
            {
                return InputRepair.DefaultActions;
            }
            string name = controller == null ? "ToggleSmall" : controller.toggleSmallActionName;
            if (!TryGetBoundAction(player.actions, player.defaultActionMap, name, out InputAction action))
            {
                return InputRepair.DefaultActions;
            }

            bool dispatches = player.notificationBehavior switch
            {
                PlayerNotifications.InvokeCSharpEvents => true,
                PlayerNotifications.SendMessages or PlayerNotifications.BroadcastMessages => CallsReceiver(action.name, "ToggleSmall") || CallsReceiver(action.name, "ToggleFull"),
                PlayerNotifications.InvokeUnityEvents => CallsTerminal(player, action),
                _ => false,
            };
            return dispatches ? InputRepair.Ready : InputRepair.CSharpEvents;
        }

        // PlayerInput removes punctuation and capitalizes the first letter when naming a message.
        private static bool CallsReceiver(string name, string receiver)
        {
            int matched = 0;
            for (int i = 0; i < name.Length; ++i)
            {
                char value = name[i];
                if (!char.IsLetterOrDigit(value) && value != '_')
                {
                    continue;
                }
                if (matched == receiver.Length || receiver[matched] != (matched == 0 ? char.ToUpperInvariant(value) : value))
                {
                    return false;
                }
                ++matched;
            }
            return matched == receiver.Length;
        }

        private static bool CallsTerminal(PlayerInput player, InputAction action)
        {
            foreach (PlayerInput.ActionEvent listener in player.actionEvents)
            {
                if (listener == null || !Guid.TryParse(listener.actionId, out Guid id) || action.id != id)
                {
                    continue;
                }
                int count = listener.GetPersistentEventCount();
                for (int index = 0; index < count; ++index)
                {
                    if (
                        listener.GetPersistentListenerState(index) == UnityEventCallState.Off
                        || listener.GetPersistentTarget(index) is not TerminalUI target
                        || target == null
                        || target.gameObject != player.gameObject
                    )
                    {
                        continue;
                    }
                    string method = listener.GetPersistentMethodName(index);
                    if (
                        string.Equals(method, nameof(TerminalUI.ToggleSmall), StringComparison.Ordinal)
                        || string.Equals(method, nameof(TerminalUI.ToggleFull), StringComparison.Ordinal)
                    )
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryGetBoundAction(InputActionAsset asset, string mapName, string actionName, out InputAction action)
        {
            // In Edit Mode the map is not enabled yet. Check the map PlayerInput will enable at startup.
            if (asset == null || string.IsNullOrWhiteSpace(mapName) || string.IsNullOrWhiteSpace(actionName))
            {
                action = null;
                return false;
            }
            InputActionMap map = asset.FindActionMap(mapName);
            int separator = actionName.IndexOf('/');
            if (map == null || separator == 0 || separator == actionName.Length - 1)
            {
                action = null;
                return false;
            }
            InputAction candidate = separator < 0 ? map.FindAction(actionName) : asset.FindAction(actionName);
            if (candidate == null || candidate.actionMap != map)
            {
                action = null;
                return false;
            }
            foreach (InputBinding binding in candidate.bindings)
            {
                if (!binding.isComposite && !string.IsNullOrWhiteSpace(binding.effectivePath))
                {
                    action = candidate;
                    return true;
                }
            }
            action = null;
            return false;
        }

        private static InputActionAsset LoadDefaultActions(string guid)
        {
            if (!TerminalUIEditor.TryLoadDefault(guid, out InputActionAsset actions) || !TryGetBoundAction(actions, "DxTerminal", "ToggleSmall", out _))
            {
                throw new InvalidOperationException("DxTerminal could not load the default input actions. Reimport DxTerminal.inputactions and try again.");
            }
            return actions;
        }

        private static void SetDefaultActions(PlayerInput player, InputActionAsset actions)
        {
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

#if ENABLE_INPUT_SYSTEM
        internal enum InputRepair
        {
            [Obsolete("Choose an input repair after checking the action")]
            Unknown = 0,
            Ready = 1,
            DefaultActions = 2,
            CSharpEvents = 3,
        }
#endif
    }
#endif
}
