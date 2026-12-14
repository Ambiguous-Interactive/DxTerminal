#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using Backend;
    using DxCommandTerminal.Editor;
    using DxCommandTerminal.Editor.CustomEditors;
    using NUnit.Framework;
    using UI;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using Object = UnityEngine.Object;

    public sealed class TerminalSessionUpgradeTests
    {
        private static void SetRc25Values(TerminalUI terminal)
        {
            // Use the same serialized fields and enum ordinals as the rc25 scene trial.
            using SerializedObject serialized = new(terminal);
            serialized.FindProperty("id").stringValue = "legacy-upgrade";
            serialized.FindProperty("maxHeight").floatValue = 0.625f;
            serialized.FindProperty("_logBufferSize").intValue = 87;
            serialized.FindProperty("_historyBufferSize").intValue = 93;
            serialized.FindProperty("_inputCaret").stringValue = "$";
            serialized.FindProperty("_cursorBlinkRateMilliseconds").intValue = 721;
            serialized.FindProperty("hintDisplayMode").intValue = 3;
            serialized.FindProperty("makeHintsClickable").boolValue = false;
            serialized.FindProperty("showGUIButtons").boolValue = true;
            serialized.FindProperty("runButtonText").stringValue = "Send";
            serialized.FindProperty("closeButtonText").stringValue = "Hide";
            serialized.FindProperty("smallButtonText").stringValue = "Shrink";
            serialized.FindProperty("fullButtonText").stringValue = "Grow";
            serialized.FindProperty("resetStateOnInit").boolValue = true;
            serialized.FindProperty("skipSameCommandsInHistory").boolValue = false;
            serialized.FindProperty("ignoreDefaultCommands").boolValue = true;
            serialized.FindProperty("_logUnityMessages").boolValue = true;
            SerializedProperty ignored = serialized.FindProperty("_ignoredLogTypes");
            ignored.arraySize = 2;
            ignored.GetArrayElementAtIndex(0).intValue = 2;
            ignored.GetArrayElementAtIndex(1).intValue = 0;
            SerializedProperty disabled = serialized.FindProperty("_disabledCommands");
            disabled.arraySize = 2;
            disabled.GetArrayElementAtIndex(0).stringValue = "help";
            disabled.GetArrayElementAtIndex(1).stringValue = "clear";
            Assert.That(serialized.ApplyModifiedPropertiesWithoutUndo(), Is.True);
        }

        [Test]
        public void CommandPickerEditsTheSettingsAssetAndKeepsBuilderCommands()
        {
            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            try
            {
                settings.disabledCommands.Add("game-command");
                settings.disabledCommands.Add("GAME-Command");
                settings.disabledCommands.Add(" ");
                using SerializedObject serialized = new(settings);
                TerminalSettingsEditor.Disable(serialized, "help");
                TerminalSettingsEditor.Disable(serialized, "HELP");
                Assert.That(settings.disabledCommands, Has.Count.EqualTo(4));
                TerminalSettingsEditor.CleanUp(serialized);
                Assert.That(settings.disabledCommands, Is.EqualTo(new[] { "game-command", "help" }));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        /*
            Unity blocks additive scenes when the active scene is untitled and
            dirty. A preview scene cannot be saved as a scene. Persist its
            root as a prefab so a developer can run this test with unsaved work.
            The separate CI upgrade trial reopens an actual rc25 scene.
         */
        [Test]
        public void Rc25ValuesSurviveSavingAndReopeningAnUpgradedPrefab()
        {
            string name = $"Assets/TerminalSession-{Guid.NewGuid():N}";
            string prefabPath = name + ".prefab";
            string assetPath = name + ".asset";
            Scene original = SceneManager.GetActiveScene();
            Scene scene = EditorSceneManager.NewPreviewScene();
            GameObject contents = null;
            try
            {
                Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.True);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                GameObject owner = new("Legacy");
                owner.SetActive(false);
                SceneManager.MoveGameObjectToScene(owner, scene);
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                SetRc25Values(terminal);
                Assert.That(terminal.maxHeight, Is.EqualTo(0.625f), "Legacy values applied");
                string id = terminal.id;
                Assert.That(PrefabUtility.SaveAsPrefabAsset(owner, prefabPath) != null, Is.True);
                Assert.That(EditorSceneManager.ClosePreviewScene(scene), Is.True);
                scene = default;

                TerminalUI saved = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).GetComponent<TerminalUI>();
                Assert.That(EditorUtility.IsPersistent(saved), Is.True);
                Assert.That(saved.HasLegacySessionValues, Is.True);
                Assert.That(TerminalSessionUpgrade.Upgrade(saved, assetPath) == null, Is.True);
                Assert.That(AssetDatabase.LoadAssetAtPath<TerminalSettings>(assetPath) == null, Is.True);

                contents = PrefabUtility.LoadPrefabContents(prefabPath);
                terminal = contents.GetComponent<TerminalUI>();
                Assert.That(terminal.id, Is.EqualTo(id));
                Assert.That(EditorUtility.IsPersistent(terminal), Is.False);
                Assert.That(terminal.maxHeight, Is.EqualTo(0.625f), "Saved legacy prefab");
                Assert.That(terminal.HasLegacySessionValues, Is.True);

                TerminalSettings settings = TerminalSessionUpgrade.Upgrade(terminal, assetPath);
                Assert.That(settings != null && terminal._settings == settings, Is.True);
                Assert.That(terminal.maxHeight, Is.EqualTo(0.625f), "Upgrade keeps local window settings");
                Assert.That(contents.scene.isDirty, Is.True);
                Assert.That(TerminalSessionUpgrade.Upgrade(terminal, assetPath) == null, Is.True, "Already upgraded");
                Assert.That(PrefabUtility.SaveAsPrefabAsset(contents, prefabPath) != null, Is.True);
                PrefabUtility.UnloadPrefabContents(contents);
                contents = null;

                contents = PrefabUtility.LoadPrefabContents(prefabPath);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                terminal = contents.GetComponent<TerminalUI>();
                Assert.That(terminal._settings == settings, Is.True);
                Assert.That(terminal.id, Is.EqualTo(id));
                Assert.That(terminal.maxHeight, Is.EqualTo(0.625f));
                Assert.That(settings.logBufferSize, Is.EqualTo(87));
                Assert.That(settings.historyBufferSize, Is.EqualTo(93));
                Assert.That(settings.inputCaret, Is.EqualTo("$"));
                Assert.That(settings.cursorBlinkRateMilliseconds, Is.EqualTo(721));
                Assert.That(settings.hintDisplayMode, Is.EqualTo(HintDisplayMode.Never));
                Assert.That(settings.makeHintsClickable, Is.False);
                Assert.That(settings.showGUIButtons, Is.True);
                Assert.That(settings.runButtonText, Is.EqualTo("Send"));
                Assert.That(settings.closeButtonText, Is.EqualTo("Hide"));
                Assert.That(settings.smallButtonText, Is.EqualTo("Shrink"));
                Assert.That(settings.fullButtonText, Is.EqualTo("Grow"));
                Assert.That(settings.resetStateOnInit, Is.True);
                Assert.That(settings.skipSameCommandsInHistory, Is.False);
                Assert.That(settings.ignoreDefaultCommands, Is.True);
                Assert.That(settings.ignoredLogTypes, Is.EqualTo(new[] { TerminalLogType.Warning, TerminalLogType.Error }));
                Assert.That(settings.disabledCommands, Is.EqualTo(new[] { "help", "clear" }));
                Assert.That(settings.logUnityMessages, Is.True);
                Assert.That(settings._projectDefault, Is.False);
            }
            finally
            {
                if (contents != null)
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }

                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
                AssetDatabase.DeleteAsset(prefabPath);
                AssetDatabase.DeleteAsset(assetPath);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
            }
        }

        [Test]
        public void LiveSessionFieldsEditTheComponentWithoutChangingItsAsset()
        {
            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            GameObject owner = new("Preview");
            try
            {
                owner.SetActive(false);
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                terminal._settings = settings;
                terminal.ApplySharedSettings();
                using SerializedObject serialized = new(terminal);
                Assert.That(TerminalSettingsEditor.LiveSessionFields, Has.Length.EqualTo(17));
                Assert.That(TerminalSettingsEditor.LiveSessionFields, Is.Unique);
                foreach (string name in TerminalSettingsEditor.LiveSessionFields)
                {
                    using SerializedProperty property = serialized.FindProperty(name);
                    Assert.That(property, Is.Not.Null, name);
                    if (name == nameof(TerminalUI.hintDisplayMode))
                    {
                        property.intValue = (int)HintDisplayMode.Never;
                    }
                }
                Assert.That(serialized.ApplyModifiedPropertiesWithoutUndo(), Is.True);
                Assert.That(terminal.hintDisplayMode, Is.EqualTo(HintDisplayMode.Never));
                Assert.That(settings.hintDisplayMode, Is.EqualTo(HintDisplayMode.AutoCompleteOnly));
                terminal.ApplySharedSettings();
                Assert.That(terminal.hintDisplayMode, Is.EqualTo(settings.hintDisplayMode));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void UpgradeSkipsDefaultsAndRespectsExistingSettings()
        {
            string path = $"Assets/TerminalSession-{Guid.NewGuid():N}.asset";
            TerminalSettings assigned = ScriptableObject.CreateInstance<TerminalSettings>();
            GameObject owner = new("Current");
            try
            {
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                Assert.That(terminal.HasLegacySessionValues, Is.False);
                Assert.That(TerminalSessionUpgrade.Upgrade(terminal, path) == null, Is.True);
                terminal._inputCaret = ">";
                Assert.That(terminal.HasLegacySessionValues, Is.True);
                terminal._settings = assigned;
                Assert.That(TerminalSessionUpgrade.Upgrade(terminal, path) == null, Is.True);
                Assert.That(terminal._settings == assigned, Is.True);
                Assert.That(AssetDatabase.LoadMainAssetAtPath(path) == null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(assigned);
                Object.DestroyImmediate(owner);
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void UndoRestoresComponentValuesAndTheUpgradeDoesNotAliasLists()
        {
            string path = $"Assets/TerminalSession-{Guid.NewGuid():N}.asset";
            GameObject owner = new("Modified");
            try
            {
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                terminal.watchesHudMaxRows = 13;
                terminal.watchesSampleRate = 8f;
                terminal._stackTraceMode = TerminalStackTraceMode.Disabled;
                terminal._disabledCommands.Add("pause");
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                TerminalSettings created = TerminalSessionUpgrade.Upgrade(terminal, path);
                Assert.That(created.watchesHudMaxRows, Is.EqualTo(13));
                Assert.That(created.watchesSampleRate, Is.EqualTo(8f));
                Assert.That(created.stackTraceMode, Is.EqualTo(TerminalStackTraceMode.Disabled));
                Assert.That(created.disabledCommands, Is.Not.SameAs(terminal._disabledCommands));
                Assert.That(terminal._disabledCommands, Is.Empty);
                Assert.That(terminal.HasLegacySessionValues, Is.False);
                Undo.RevertAllDownToGroup(group);
                Assert.That(terminal._settings == null, Is.True);
                Assert.That(terminal.watchesHudMaxRows, Is.EqualTo(13));
                Assert.That(terminal._disabledCommands, Does.Contain("pause"));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                AssetDatabase.DeleteAsset(path);
            }
        }
    }
}
#endif
