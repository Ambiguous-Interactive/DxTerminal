#if UNITY_EDITOR
namespace SetupTrial
{
    using System;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using WallstopStudios.DxCommandTerminal.UI;

    public static class Legacy
    {
        public static void Save()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject owner = new("Existing DxCommandTerminal");
            owner.SetActive(false);
            TerminalUI component = owner.AddComponent<TerminalUI>();
            UnityEditor.PackageManager.PackageInfo info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TerminalUI).Assembly);
            if (!string.Equals(info.version, "1.0.0-rc25.0", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(info.version);
            }
            using (SerializedObject serialized = new(component))
            {
                serialized.FindProperty("id").stringValue = "legacy-check";
                serialized.FindProperty("_logBufferSize").intValue = 189;
                serialized.FindProperty("_historyBufferSize").intValue = 417;
                serialized.FindProperty("_cursorBlinkRateMilliseconds").intValue = 422;
                serialized.FindProperty("_logUnityMessages").boolValue = true;
                serialized.FindProperty("skipSameCommandsInHistory").boolValue = false;
                serialized.FindProperty("makeHintsClickable").boolValue = false;
                serialized.FindProperty("showGUIButtons").boolValue = true;
                serialized.FindProperty("runButtonText").stringValue = "Send";
                serialized.FindProperty("closeButtonText").stringValue = "Hide";
                serialized.FindProperty("smallButtonText").stringValue = "Shrink";
                serialized.FindProperty("fullButtonText").stringValue = "Grow";
                serialized.FindProperty("maxHeight").floatValue = 0.56f;
                SerializedProperty logTypes = serialized.FindProperty("_ignoredLogTypes");
                logTypes.arraySize = 1;
                logTypes.GetArrayElementAtIndex(0).intValue = 2;
                SerializedProperty commands = serialized.FindProperty("_disabledCommands");
                commands.arraySize = 1;
                commands.GetArrayElementAtIndex(0).stringValue = "freeze";
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            if (!EditorSceneManager.SaveScene(owner.scene, "Assets/FromRc25.unity"))
            {
                throw new InvalidOperationException("Could not save rc25 scene.");
            }
        }
    }
}
#endif
