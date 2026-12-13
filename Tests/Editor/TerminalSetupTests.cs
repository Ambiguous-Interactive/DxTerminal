namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
#if UNITY_EDITOR
    using System;
    using System.IO;
    using DxCommandTerminal.Editor.CustomEditors;
    using DxCommandTerminal.Editor.Helper;
    using Input;
    using NUnit.Framework;
    using Persistence;
    using UI;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;
    using PackageInfo = UnityEditor.PackageManager.PackageInfo;

    public sealed class TerminalSetupTests
    {
        private const string PackagePath = "Packages/com.wallstop-studios.dxcommandterminal";

        [Test]
        public void GameObjectMenuCreatesOneReadyTerminalAndSupportsUndo()
        {
            Object previous = Selection.activeObject;
            GameObject created = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                Selection.activeObject = null;
                Assert.That(EditorApplication.ExecuteMenuItem("GameObject/DxTerminal/Terminal"), Is.True);
                created = Selection.activeGameObject;
                Assert.That(created != null && created.activeSelf, Is.True);
                TerminalUI terminal = created.GetComponent<TerminalUI>();
                Assert.That(terminal != null && terminal.enabled, Is.True);
                Assert.That(terminal._uiDocument.panelSettings.themeStyleSheet != null, Is.True);
                Assert.That(terminal._uiDocument.panelSettings.sortingOrder, Is.GreaterThan(0f));
                Assert.That(terminal._themePack != null && terminal._fontPack != null, Is.True);
                Assert.That(terminal.GetComponent<TerminalThemePersister>().terminal == terminal, Is.True);
#if ENABLE_INPUT_SYSTEM
                Assert.That(created.GetComponent<TerminalKeyboardController>() == null, Is.True);
                // Check the scene data without an Input System reference in the Editor test assembly.
                Behaviour player = created.GetComponent("PlayerInput") as Behaviour;
                Assert.That(player != null && player.enabled, Is.True);
                using (SerializedObject input = new(player))
                {
                    SerializedProperty actions = input.FindProperty("m_Actions");
                    SerializedProperty map = input.FindProperty("m_DefaultActionMap");
                    Assert.That(actions, Is.Not.Null);
                    Assert.That(map, Is.Not.Null);
                    Assert.That(actions.objectReferenceValue != null, Is.True);
                    Assert.That(map.stringValue, Is.EqualTo("DxTerminal"));
                }
                TerminalPlayerInputController controller = created.GetComponent<TerminalPlayerInputController>();
                Assert.That(controller != null && controller.enabled && controller.terminal == terminal, Is.True);
#else
                TerminalKeyboardController controller = created.GetComponent<TerminalKeyboardController>();
                Assert.That(controller != null && controller.enabled && controller.terminal == terminal, Is.True);
#endif
                Undo.RevertAllDownToGroup(group);
                Assert.That(created == null, Is.True, "Undo removes the terminal and its input controller together");
            }
            finally
            {
                if (created != null)
                {
                    Object.DestroyImmediate(created);
                }
                Selection.activeObject = previous;
            }
        }

        [Test]
        public void MissingOrIncompatibleDefaultsLeaveTheSlotEmpty()
        {
            string missing = Guid.NewGuid().ToString("N");
            Assert.That(TerminalUIEditor.TryLoadDefault(missing, out PanelSettings absent), Is.False);
            Assert.That(absent == null, Is.True);

            string panel = AssetDatabase.AssetPathToGUID(PackagePath + "/Styles/TerminalSettings.asset");
            Assert.That(panel, Is.Not.Null.And.Not.Empty);
            Assert.That(TerminalUIEditor.TryLoadDefault(panel, out Font wrongType), Is.False);
            Assert.That(wrongType == null, Is.True);
        }

        [Test]
        public void AddingTerminalWiresThePackageDefaults()
        {
            GameObject owner = new("New terminal");
            try
            {
                TerminalUI terminal = ObjectFactory.AddComponent<TerminalUI>(owner);
                UIDocument document = owner.GetComponent<UIDocument>();
                Assert.That(document != null, Is.True);
                Assert.That(terminal._uiDocument == document, Is.True);
                Assert.That(document.panelSettings != null, Is.True);
                Assert.That(document.panelSettings.themeStyleSheet != null, Is.True);
                Assert.That(AssetDatabase.GetAssetPath(document.panelSettings), Is.EqualTo(PackagePath + "/Styles/TerminalSettings.asset"));
                Assert.That(AssetDatabase.GetAssetPath(terminal._themePack), Is.EqualTo(PackagePath + "/Packs/Themes/Dx.asset"));
                Assert.That(terminal.CurrentTheme, Is.EqualTo("dx-dark-theme"));
                Assert.That(terminal.CurrentFont != null, Is.True);
                Assert.That(terminal._fontPack.Fonts, Does.Contain(terminal.CurrentFont));
                Assert.That(AssetDatabase.GetAssetPath(terminal._fontPack), Is.EqualTo(PackagePath + "/Packs/Fonts/JetBrains Mono.asset"));
                Assert.That(terminal.CurrentFont.name, Is.EqualTo("JetBrainsMono-Regular"));
                TerminalKeyboardController keyboard = owner.GetComponent<TerminalKeyboardController>();
                Assert.That(keyboard != null && keyboard.terminal == terminal && keyboard.enabled, Is.True);
#if ENABLE_INPUT_SYSTEM
                Assert.That(keyboard.inputMode, Is.EqualTo(InputMode.NewInputSystem));
#elif ENABLE_LEGACY_INPUT_MANAGER
                Assert.That(keyboard.inputMode, Is.EqualTo(InputMode.LegacyInputSystem));
#endif
                Assert.That(owner.GetComponent<TerminalThemePersister>().terminal == terminal, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void AddingTerminalLeavesUnrelatedPanelEditsUnsaved()
        {
            string path = $"Assets/DxTerminalSetup-{Guid.NewGuid():N}.asset";
            GameObject owner = new("Add terminal with unrelated edits");
            PanelSettings other = ScriptableObject.CreateInstance<PanelSettings>();
            try
            {
                AssetDatabase.CreateAsset(other, path);
                other.scale = 2f;
                EditorUtility.SetDirty(other);
                Assert.That(EditorUtility.IsDirty(other), Is.True);

                ObjectFactory.AddComponent<TerminalUI>(owner);

                Assert.That(EditorUtility.IsDirty(other), Is.True, "Adding a component must leave other assets unsaved");
            }
            finally
            {
                Object.DestroyImmediate(owner);
                if (!AssetDatabase.DeleteAsset(path) && other != null)
                {
                    Object.DestroyImmediate(other);
                }
            }
        }

        [Test]
        public void AddingTerminalPreservesTheExistingDocumentAndBindings()
        {
            GameObject owner = new("Configured terminal");
            PanelSettings custom = ScriptableObject.CreateInstance<PanelSettings>();
            try
            {
                UIDocument document = owner.AddComponent<UIDocument>();
                document.panelSettings = custom;
                TerminalKeyboardController keyboard = owner.AddComponent<TerminalKeyboardController>();
                keyboard.toggleHotkey = "f12";
                TerminalThemePersister persistence = owner.AddComponent<TerminalThemePersister>();
                TerminalUI terminal = ObjectFactory.AddComponent<TerminalUI>(owner);
                Assert.That(terminal._uiDocument == document && terminal._uiDocument.panelSettings == custom, Is.True);
                Assert.That(owner.GetComponents<UIDocument>(), Has.Length.EqualTo(1));
                Assert.That(owner.GetComponents<TerminalKeyboardController>(), Has.Length.EqualTo(1));
                Assert.That(owner.GetComponents<TerminalThemePersister>(), Has.Length.EqualTo(1));
                Assert.That(keyboard.terminal == terminal, Is.True);
                Assert.That(keyboard.toggleHotkey, Is.EqualTo("f12"));
                Assert.That(persistence.terminal == terminal, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(custom);
            }
        }

        [Test]
        public void PackPickerAcceptsOnlyRegisteredAssetFolders()
        {
            PackageInfo package = PackageInfo.FindForAssembly(typeof(TerminalUI).Assembly);
            Assert.That(package, Is.Not.Null);
            Assert.That(DirectoryHelper.TryGetAssetFolder(Path.Combine(package.resolvedPath, "Fonts"), out string path), Is.True);
            Assert.That(path, Is.EqualTo(PackagePath + "/Fonts"));
            Assert.That(DirectoryHelper.TryGetAssetFolder(path, out string virtualPath), Is.True);
            Assert.That(virtualPath, Is.EqualTo(path));
            PanelSettings panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(PackagePath + "/Styles/TerminalSettings.asset");
            Assert.That(DirectoryHelper.GetAssetFolder(panel), Is.EqualTo(PackagePath + "/Styles"));
            Assert.That(DirectoryHelper.TryGetAssetFolder(Application.dataPath, out string assets), Is.True);
            Assert.That(assets, Is.EqualTo("Assets"));
            Assert.That(DirectoryHelper.TryGetAssetFolder(Directory.GetParent(Application.dataPath).FullName, out _), Is.False);
            Assert.That(DirectoryHelper.TryGetAssetFolder(Application.dataPath + Guid.NewGuid().ToString("N"), out _), Is.False);
            Assert.That(DirectoryHelper.TryGetAssetFolder(string.Empty, out _), Is.False);
        }
    }
#endif
}
