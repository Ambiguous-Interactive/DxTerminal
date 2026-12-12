#if UNITY_EDITOR
namespace DxCommandTerminal.T13.Compatibility.Tests
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.IO;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Backend;
    using WallstopStudios.DxCommandTerminal.Persistence;
    using WallstopStudios.DxCommandTerminal.Themes;
    using WallstopStudios.DxCommandTerminal.UI;
    using Object = UnityEngine.Object;

    public sealed class CompatibilityProbe
    {
        private const string FixtureRoot = "Assets/Compatibility";
#if ENABLE_INPUT_SYSTEM
        private const bool InputSystemEnabled = true;
#else
        private const bool InputSystemEnabled = false;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        private const bool LegacyInputEnabled = true;
#else
        private const bool LegacyInputEnabled = false;
#endif

        [UnityTest]
        public IEnumerator StoredPrefabPlayModeLifecycle()
        {
            Assert.That(Application.isPlaying, Is.True);
            Assert.That(TerminalUI.Instance == null, Is.True);
            /*
                The play-session reset bootstraps default backends at
                SubsystemRegistration (#380), so every facade getter is
                non-null from Play Mode entry onward. No component exists
                yet, so Instance stays null.
             */
            Assert.That(Terminal.Buffer, Is.Not.Null);
            Assert.That(Terminal.History, Is.Not.Null);
            Assert.That(Terminal.Shell, Is.Not.Null);
            Assert.That(Terminal.AutoComplete, Is.Not.Null);
            Assert.That(Terminal.Watches, Is.Not.Null);
            yield return VerifyStoredPrefabLifecycle();
        }

        public static IEnumerator VerifyStoredPrefabLifecycle()
        {
            Assert.That(Application.isPlaying, Is.True);
            string expectedInputProfile = Environment.GetEnvironmentVariable("DX_T13_INPUT_PROFILE");
            Assert.That(expectedInputProfile, Is.EqualTo("legacy").Or.EqualTo("input-system").Or.EqualTo("both"));
            Assert.That(InputSystemEnabled, Is.EqualTo(!string.Equals(expectedInputProfile, "legacy", StringComparison.Ordinal)));
            Assert.That(LegacyInputEnabled, Is.EqualTo(!string.Equals(expectedInputProfile, "input-system", StringComparison.Ordinal)));
            string expectedDomainReload = Environment.GetEnvironmentVariable("DX_T13_DOMAIN_RELOAD_ENABLED");
            if (expectedDomainReload != null)
            {
                Assert.That(EditorSettings.enterPlayModeOptionsEnabled, Is.EqualTo(expectedDomainReload == "0"));
                if (expectedDomainReload == "0")
                {
                    Assert.That((EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0, Is.True);
                }
            }
            Scene originalScene = SceneManager.GetActiveScene();
            List<Scene> scenes = new();
            string persistenceFile = Environment.GetEnvironmentVariable("DX_T13_PERSISTENCE_FILE");
            Assert.That(string.IsNullOrEmpty(persistenceFile), Is.False);
            string fixturePersistence = Path.Combine(Application.dataPath, "Compatibility", "TerminalFixture.persistence.json");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(persistenceFile));
                File.Copy(fixturePersistence, persistenceFile, true);
                Scene firstScene = SceneManager.CreateScene("DxCmdT13First");
                SceneManager.SetActiveScene(firstScene);
                scenes.Add(firstScene);
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{FixtureRoot}/TerminalFixture.prefab");
                Assert.That(prefab != null, Is.True);
                GameObject firstObject = Object.Instantiate(prefab);
                TerminalUI firstTerminal = firstObject.GetComponent<TerminalUI>();
                TerminalThemePersister persister = firstObject.GetComponent<TerminalThemePersister>();
                Assert.That(persister != null, Is.True);
                persister.savePeriod = 0;
                UIDocument document = firstObject.AddComponent<UIDocument>();
                SerializedObject terminalObject = new SerializedObject(firstTerminal);
                terminalObject.FindProperty("_uiDocument").objectReferenceValue = document;
                terminalObject.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(terminalObject.FindProperty("resetStateOnInit").boolValue, Is.False);
                Assert.That(Terminal.Buffer.Capacity, Is.EqualTo(64));
                Assert.That(Terminal.History.Capacity, Is.EqualTo(32));
                Assert.That(firstTerminal.CurrentTheme, Is.EqualTo("light-theme"));
                Font initialFont = AssetDatabase.LoadAssetAtPath<Font>("Packages/com.wallstop-studios.dxcommandterminal/Fonts/Courier_Prime/CourierPrime-Regular.ttf");
                Assert.That(initialFont != null, Is.True);
                Assert.That(firstTerminal.CurrentFont, Is.SameAs(initialFont));
                CommandLog buffer = Terminal.Buffer;
                Assert.That(Terminal.Log("t13-early-log"), Is.True);
                yield return null;
                Assert.That(Terminal.Buffer, Is.SameAs(buffer));
                Assert.That(ContainsLog(buffer, "t13-early-log"), Is.True);
                int frameBudget = 120;
                while (0 < frameBudget-- && !string.Equals(firstTerminal.CurrentTheme, "dark-theme", StringComparison.Ordinal))
                {
                    yield return null;
                }
                Assert.That(firstTerminal.CurrentTheme, Is.EqualTo("dark-theme"));
                TerminalFontPack fontPack = AssetDatabase.LoadAssetAtPath<TerminalFontPack>("Packages/com.wallstop-studios.dxcommandterminal/Packs/Fonts/Minimal.asset");
                Assert.That(fontPack != null, Is.True);
                Font persistedFont = fontPack.Fonts[0];
                firstTerminal.SetTheme("light-theme", persist: true);
                firstTerminal.SetFont(persistedFont, persist: true);
                persister.savePeriodically = true;
                frameBudget = 120;
                while (0 < frameBudget-- && !PersistenceContains(persistenceFile, persistedFont.name))
                {
                    yield return null;
                }
                Assert.That(PersistenceContains(persistenceFile, persistedFont.name), Is.True);
                Assert.That(PersistenceContains(persistenceFile, "light-theme"), Is.True);

                Scene secondScene = SceneManager.CreateScene("DxCmdT13Second");
                SceneManager.SetActiveScene(secondScene);
                scenes.Add(secondScene);
                yield return SceneManager.UnloadSceneAsync(firstScene);
                Assert.That(TerminalUI.Instance == null, Is.True);
                Assert.That(Terminal.Buffer, Is.SameAs(buffer));
                Assert.That(Terminal.Log("t13-after-scene-change"), Is.True);
                GameObject secondObject = Object.Instantiate(prefab);
                TerminalUI secondTerminal = secondObject.GetComponent<TerminalUI>();
                UIDocument secondDocument = secondObject.AddComponent<UIDocument>();
                SerializedObject secondTerminalObject = new SerializedObject(secondTerminal);
                secondTerminalObject.FindProperty("_uiDocument").objectReferenceValue = secondDocument;
                secondTerminalObject.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(secondTerminalObject.FindProperty("resetStateOnInit").boolValue, Is.False);
                Assert.That(Terminal.Buffer.Capacity, Is.EqualTo(64));
                Assert.That(Terminal.History.Capacity, Is.EqualTo(32));
                frameBudget = 120;
                while (0 < frameBudget-- && secondTerminal.CurrentFont != persistedFont)
                {
                    yield return null;
                }
                Assert.That(secondTerminal.CurrentTheme, Is.EqualTo("light-theme"));
                Assert.That(secondTerminal.CurrentFont, Is.SameAs(persistedFont));
                Assert.That(Terminal.Buffer, Is.SameAs(buffer));
                Assert.That(ContainsLog(buffer, "t13-after-scene-change"), Is.True);
                Assert.That(Terminal.Log("t13-before-reset"), Is.True);
                GameObject resetObject = Object.Instantiate(prefab);
                resetObject.SetActive(false);
                TerminalUI resetTerminal = resetObject.GetComponent<TerminalUI>();
                SerializedObject resetObjectData = new SerializedObject(resetTerminal);
                resetObjectData.FindProperty("resetStateOnInit").boolValue = true;
                resetObjectData.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(resetTerminal.CurrentFont, Is.SameAs(initialFont));
                Assert.That(persistedFont != initialFont, Is.True);
                resetObject.SetActive(true);
                yield return null;
                Assert.That(Terminal.Buffer == buffer, Is.False);
                Assert.That(ContainsLog(Terminal.Buffer, "t13-before-reset"), Is.False);

                // Let the last prefab finish its asynchronous read before scene teardown.
                frameBudget = 120;
                while (0 < frameBudget-- && resetTerminal.CurrentFont != persistedFont)
                {
                    yield return null;
                }
                Assert.That(resetTerminal.CurrentFont, Is.SameAs(persistedFont));
            }
            finally
            {
                if (originalScene.IsValid() && originalScene.isLoaded)
                {
                    SceneManager.SetActiveScene(originalScene);
                }
                for (int index = 0; index < scenes.Count; ++index)
                {
                    if (scenes[index].IsValid() && scenes[index].isLoaded)
                    {
                        SceneManager.UnloadSceneAsync(scenes[index]);
                    }
                }
            }
        }

        public static bool ContainsLog(CommandLog buffer, string expected)
        {
            LogItem[] window = new LogItem[buffer.Capacity];
            int count = buffer.CopyTo(window);
            for (int index = 0; index < count; ++index)
            {
                if (string.Equals(window[index].message, expected, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool PersistenceContains(string path, string expected)
        {
            try
            {
                return File.Exists(path) && 0 <= File.ReadAllText(path).IndexOf(expected, StringComparison.Ordinal);
            }
            catch (IOException)
            {
                return false;
            }
        }
    }
}
#endif
