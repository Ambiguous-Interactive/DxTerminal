#if UNITY_EDITOR
namespace SetupTrial
{
    using System;
    using System.IO;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using WallstopStudios.DxCommandTerminal.Backend;
    using WallstopStudios.DxCommandTerminal.UI;

    public static class Upgrade
    {
        public static void Check()
        {
            const string scenePath = "Assets/FromRc25.unity";
            Scene scene = EditorSceneManager.OpenScene(scenePath);
            if (!EditorApplication.ExecuteMenuItem("Tools/DxTerminal/Upgrade Open Scenes") || !scene.isDirty || !EditorSceneManager.SaveScene(scene))
            {
                throw new InvalidOperationException("Upgrade did not save.");
            }

            scene = EditorSceneManager.OpenScene(scenePath);
            TerminalUI terminal = scene.GetRootGameObjects()[0].GetComponent<TerminalUI>();
            using SerializedObject serialized = new(terminal);
            TerminalSettings settings = (TerminalSettings)serialized.FindProperty("_settings").objectReferenceValue;
            if (
                settings == null
                || !string.Equals(serialized.FindProperty("id").stringValue, "legacy-check", StringComparison.Ordinal)
                || terminal.maxHeight != 0.56f
                || settings.logBufferSize != 189
                || settings.historyBufferSize != 417
                || settings.cursorBlinkRateMilliseconds != 422
                || !settings.logUnityMessages
                || settings.makeHintsClickable
                || !settings.showGUIButtons
                || !string.Equals(settings.runButtonText, "Send", StringComparison.Ordinal)
                || !string.Equals(settings.closeButtonText, "Hide", StringComparison.Ordinal)
                || !string.Equals(settings.smallButtonText, "Shrink", StringComparison.Ordinal)
                || !string.Equals(settings.fullButtonText, "Grow", StringComparison.Ordinal)
                || settings.skipSameCommandsInHistory
                || !string.Equals(settings.inputCaret, ">", StringComparison.Ordinal)
                || settings.ignoredLogTypes.Count != 1
                || settings.ignoredLogTypes[0] != TerminalLogType.Warning
                || settings.disabledCommands.Count != 1
                || !string.Equals(settings.disabledCommands[0], "freeze", StringComparison.Ordinal)
            )
            {
                throw new InvalidOperationException("A saved rc25 value changed.");
            }

            if (!EditorApplication.ExecuteMenuItem("Tools/DxTerminal/Upgrade Open Scenes") || scene.isDirty)
            {
                throw new InvalidOperationException("Upgrade reprocessed the migrated component.");
            }
            File.WriteAllText(Path.Combine(Directory.GetParent(Application.dataPath).FullName, "migrated.json"), JsonUtility.ToJson(settings, true));
        }
    }
}
#endif
