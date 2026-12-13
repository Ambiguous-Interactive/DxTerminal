#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System;
    using System.Collections.Generic;
    using Backend;
    using DxCommandTerminal.Helper;
    using UI;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using Object = UnityEngine.Object;

    internal static class TerminalSessionUpgrade
    {
        private const string MenuPath = "Tools/DxTerminal/Upgrade Open Scenes";
        private const string UndoName = "Move DxTerminal settings to asset";

        internal static TerminalSettings Upgrade(TerminalUI terminal, string preferredPath = "Assets/DxTerminal Session.asset")
        {
            if (
                terminal == null
                || terminal._settings != null
                || !terminal.HasLegacySessionValues
                || EditorUtility.IsPersistent(terminal)
                || EditorApplication.isPlayingOrWillChangePlaymode
            )
            {
                return null;
            }

            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            TerminalSettings defaults = ScriptableObject.CreateInstance<TerminalSettings>();
            try
            {
                settings.logBufferSize = terminal._logBufferSize;
                settings.historyBufferSize = terminal._historyBufferSize;
                settings.inputCaret = terminal._inputCaret;
                settings.cursorBlinkRateMilliseconds = terminal._cursorBlinkRateMilliseconds;
                settings.hintDisplayMode = terminal.hintDisplayMode;
                settings.makeHintsClickable = terminal.makeHintsClickable;
                settings.showGUIButtons = terminal.showGUIButtons;
                settings.runButtonText = terminal.runButtonText;
                settings.closeButtonText = terminal.closeButtonText;
                settings.smallButtonText = terminal.smallButtonText;
                settings.fullButtonText = terminal.fullButtonText;
                settings.resetStateOnInit = terminal.resetStateOnInit;
                settings.skipSameCommandsInHistory = terminal.skipSameCommandsInHistory;
                settings.ignoreDefaultCommands = terminal.ignoreDefaultCommands;
                settings.ignoredLogTypes = terminal._ignoredLogTypes == null ? new List<TerminalLogType>() : new List<TerminalLogType>(terminal._ignoredLogTypes);
                settings.disabledCommands = terminal._disabledCommands == null ? new List<string>() : new List<string>(terminal._disabledCommands);
                settings.logUnityMessages = terminal._logUnityMessages;
                settings.stackTraceMode = terminal._stackTraceMode;
                settings.watchesHudEnabled = terminal.watchesHudEnabled;
                settings.watchesHudCorner = terminal.watchesHudCorner;
                settings.watchesHudMaxRows = terminal.watchesHudMaxRows;
                settings.watchesSampleRate = terminal.watchesSampleRate;

                string path = AssetDatabase.GenerateUniqueAssetPath(preferredPath);
                AssetDatabase.CreateAsset(settings, path);
                if (!AssetDatabase.Contains(settings))
                {
                    throw new InvalidOperationException($"Could not save the session settings at {path}.");
                }

                Undo.RegisterCompleteObjectUndo(terminal, UndoName);
                terminal._settings = settings;
                terminal.LoadSessionValues(defaults);
                PrefabUtility.RecordPrefabInstancePropertyModifications(terminal);
                EditorSceneManager.MarkSceneDirty(terminal.gameObject.scene);
                return settings;
            }
            finally
            {
                Object.DestroyImmediate(defaults);
                if (settings != null && !AssetDatabase.Contains(settings))
                {
                    Object.DestroyImmediate(settings);
                }
            }
        }

        [MenuItem(MenuPath, true)]
        private static bool CanUpgrade()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        [MenuItem(MenuPath)]
        private static void UpgradeOpenScenes()
        {
            int changed = 0;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                for (int index = 0; index < SceneManager.sceneCount; ++index)
                {
                    Scene scene = SceneManager.GetSceneAt(index);
                    if (!scene.isLoaded || EditorSceneManager.IsPreviewScene(scene))
                    {
                        continue;
                    }
                    foreach (GameObject root in scene.GetRootGameObjects())
                    {
                        foreach (TerminalUI terminal in root.GetComponentsInChildren<TerminalUI>(true))
                        {
                            if (Upgrade(terminal) != null)
                            {
                                ++changed;
                            }
                        }
                    }
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }

            if (changed == 0)
            {
                Debug.Log("All open DxTerminal scenes are up to date.");
                return;
            }

            string result = changed == 1 ? "Created one session asset." : $"Created {changed} session assets.";
            Debug.Log(LogTextSanitizer.Sanitize($"{result} Review the changes and save the scenes to keep them."));
        }
    }
}
#endif
