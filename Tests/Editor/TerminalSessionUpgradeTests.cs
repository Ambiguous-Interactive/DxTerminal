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
        // Serialized field names and enum ordinals from the 1.0.0-rc25.0 tag.
        private const string Rc25 =
            "{\"_logBufferSize\":87,\"_historyBufferSize\":93,\"_inputCaret\":\">\",\"hintDisplayMode\":3,\"makeHintsClickable\":false,"
            + "\"_cursorBlinkRateMilliseconds\":721,\"resetStateOnInit\":true,\"skipSameCommandsInHistory\":false,\"ignoreDefaultCommands\":true,"
            + "\"_ignoredLogTypes\":[2,0],\"_disabledCommands\":[\"help\",\"clear\"],\"_logUnityMessages\":true,\"maxHeight\":0.625}";

        private static Scene ReopenPreview(string path)
        {
#if UNITY_6000_5_OR_NEWER
            return EditorSceneManager.OpenPreviewScene(path);
#else
            // Older editors expose the same preview loader internally. Additive loading rejects untitled scenes.
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            System.Reflection.MethodInfo open = typeof(EditorSceneManager).GetMethod("OpenPreviewScene", flags, null, new[] { typeof(string) }, null);
            Assert.That(open, Is.Not.Null, "This editor must support reopening a saved preview without replacing the current scene.");
            return (Scene)open.Invoke(null, new object[] { path });
#endif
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

        [Test]
        public void Rc25ValuesSurviveSavingAndReopeningAnUpgradedScene()
        {
            string name = $"Assets/TerminalSession-{Guid.NewGuid():N}";
            string scenePath = name + ".unity";
            string assetPath = name + ".asset";
            Scene original = SceneManager.GetActiveScene();
            Scene scene = EditorSceneManager.NewPreviewScene();
            try
            {
                Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.True);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                GameObject owner = new("Legacy");
                owner.SetActive(false);
                SceneManager.MoveGameObjectToScene(owner, scene);
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                EditorJsonUtility.FromJsonOverwrite(Rc25, terminal);
                terminal.showGUIButtons = true;
                terminal.runButtonText = "Send";
                terminal.closeButtonText = "Hide";
                terminal.smallButtonText = "Shrink";
                terminal.fullButtonText = "Grow";
                string id = terminal.id;
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                Assert.That(terminal.HasLegacySessionValues, Is.True);

                TerminalSettings settings = TerminalSessionUpgrade.Upgrade(terminal, assetPath);
                Assert.That(settings != null && terminal._settings == settings, Is.True);
                Assert.That(scene.isDirty, Is.True);
                Assert.That(TerminalSessionUpgrade.Upgrade(terminal, assetPath) == null, Is.True, "Already upgraded");
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                Assert.That(EditorSceneManager.ClosePreviewScene(scene), Is.True);
                scene = ReopenPreview(scenePath);
                Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.True);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                terminal = scene.GetRootGameObjects()[0].GetComponent<TerminalUI>();
                Assert.That(terminal._settings == settings, Is.True);
                Assert.That(terminal.id, Is.EqualTo(id));
                Assert.That(terminal.maxHeight, Is.EqualTo(0.625f));
                Assert.That(settings.logBufferSize, Is.EqualTo(87));
                Assert.That(settings.historyBufferSize, Is.EqualTo(93));
                Assert.That(settings.inputCaret, Is.EqualTo(">"));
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
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
                AssetDatabase.DeleteAsset(scenePath);
                AssetDatabase.DeleteAsset(assetPath);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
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
