#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System.IO;
    using DxCommandTerminal.Editor;
    using NUnit.Framework;
    using UI;
    using UnityEditor;
    using UnityEditor.PackageManager.UI;
    using UnityEngine;
    using UnityEngine.UIElements;
    using PackageInfo = UnityEditor.PackageManager.PackageInfo;

    public sealed class TerminalSetupWindowTests
    {
        [InitializeOnLoadMethod]
        private static void RegisterSetupCapture()
        {
            Runtime.TerminalMediaCaptureTests.RegisterSetupWindow<TerminalSetupWindow>(window =>
            {
                window.CreateGUI();
            });
        }

        [Test]
        public void TheSetupCommandAppliesTheWindowChoicesBeforeTheWindowCloses()
        {
            TerminalSetupWindow window = ScriptableObject.CreateInstance<TerminalSetupWindow>();
            Object previous = Selection.activeObject;
            Object[] preloaded = PlayerSettings.GetPreloadedAssets();
            string path = $"Assets/SetupTest-{System.Guid.NewGuid():N}.asset";
            TerminalUI created = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                TerminalSettings settings = TerminalSettingsProvider.GetOrCreate(path);
                window.CreateGUI();
                window.SelectTheme(2);
                window.SelectAnchor(TerminalAnchor.Bottom);
                created = window.CreateTerminal();
                Assert.That(created != null, Is.True);
                Assert.That(Selection.activeGameObject == created.gameObject, Is.True);
                Assert.That(created.windowAnchor, Is.EqualTo(TerminalAnchor.Bottom));
                Assert.That(created.CurrentTheme, Is.EqualTo("phosphor-theme"));
                Assert.That(created.TryGetComponent(out CommandPaletteUI palette), Is.True);
                Assert.That(palette._uiDocument == created._uiDocument, Is.True);
                Assert.That(TerminalSettings.Resolve(null) == settings, Is.True);
                Assert.That(window != null, Is.True);
            }
            finally
            {
                Undo.RevertAllDownToGroup(group);
                if (created != null)
                {
                    Object.DestroyImmediate(created.gameObject);
                }
                PlayerSettings.SetPreloadedAssets(preloaded);
                if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                {
                    AssetDatabase.DeleteAsset(path);
                }
                Selection.activeObject = previous;
                if (window != null)
                {
                    Object.DestroyImmediate(window);
                }
            }
        }

        [TestCase(TerminalAnchor.Top, "dx-paper-theme", true)]
        [TestCase(TerminalAnchor.Bottom, "phosphor-theme", false)]
        [TestCase(TerminalAnchor.Auto, "dx-high-contrast-theme", true)]
        public void SetupAppliesChoicesInOneUndoGroup(TerminalAnchor anchor, string theme, bool quickLaunch)
        {
            Object previous = Selection.activeObject;
            GameObject parent = new("Parent");
            GameObject created = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                TerminalUI terminal = TerminalSetup.Create(parent, anchor, theme, quickLaunch);
                created = terminal.gameObject;
                Assert.That(terminal.transform.parent == parent.transform, Is.True);
                Assert.That(terminal.windowAnchor, Is.EqualTo(anchor));
                Assert.That(terminal.CurrentTheme, Is.EqualTo(theme));
                Assert.That(terminal._persistedTheme, Is.EqualTo(theme));
                Assert.That(terminal.TryGetComponent(out CommandPaletteUI palette), Is.EqualTo(quickLaunch));
                if (quickLaunch)
                {
                    Assert.That(palette._uiDocument == terminal._uiDocument, Is.True);
                    Assert.That(palette._themePack == terminal._themePack, Is.True);
                    Assert.That(terminal.GetComponents<UIDocument>(), Has.Length.EqualTo(1));
                }
                Undo.RevertAllDownToGroup(group);
                Assert.That(created == null, Is.True);
                Assert.That(parent != null, Is.True);
            }
            finally
            {
                if (created != null)
                {
                    Object.DestroyImmediate(created);
                }
                Object.DestroyImmediate(parent);
                Selection.activeObject = previous;
            }
        }

        [Test]
        public void SetupOnlyOffersTheCommandSampleAtAnUnusedPath()
        {
            const string Commands = "Typed Command Builder Examples";
            string unused = Path.Combine(Application.dataPath, System.Guid.NewGuid().ToString("N"));
            Assert.That(TerminalSetupWindow.CanImportCommands("Shader example", false, unused), Is.False);
            Assert.That(TerminalSetupWindow.CanImportCommands(Commands, false, unused), Is.True);
            Assert.That(TerminalSetupWindow.CanImportCommands(Commands, true, unused), Is.False);
            Assert.That(TerminalSetupWindow.CanImportCommands(Commands, false, Application.dataPath), Is.False);
            Assert.That(TerminalSetupWindow.CanImportCommands(Commands, false, "ProjectSettings/ProjectVersion.txt"), Is.False);
            Assert.That(TerminalSetupWindow.CanImportCommands(Commands, false, string.Empty), Is.False);
        }

        [Test]
        public void OpeningTheWindowPreviewsAThemeWithoutWritingSettingsOrImportingSamples()
        {
            Object[] before = PlayerSettings.GetPreloadedAssets();
            TerminalSetupWindow window = ScriptableObject.CreateInstance<TerminalSetupWindow>();
            try
            {
                window.CreateGUI();
                VisualElement root = window.rootVisualElement;
                Assert.That(root.Q<Toggle>("QuickLaunch").value, Is.True);
                Toggle samples = root.Q<Toggle>("Samples");
                Assert.That(samples.value, Is.False);
                PackageInfo package = PackageInfo.FindForAssembly(typeof(TerminalUI).Assembly);
                if (package != null && Directory.Exists(Path.Combine(package.resolvedPath, "Samples~", "TerminalCommands")))
                {
                    bool found = false;
                    foreach (Sample sample in Sample.FindByPackage(package.name, package.version))
                    {
                        if (string.Equals(sample.displayName, "Typed Command Builder Examples", System.StringComparison.Ordinal))
                        {
                            found = true;
                            bool available = !sample.isImported && !Directory.Exists(sample.importPath) && !File.Exists(sample.importPath);
                            Assert.That(samples.enabledSelf, Is.EqualTo(available));
                            break;
                        }
                    }
                    Assert.That(found, Is.True, "The package must expose its command examples to the setup window.");
                }
                Assert.That(root.Q<Button>("CreateTerminal"), Is.Not.Null);
                Assert.That(root.Q("Auto").ClassListContains("dx-selected"), Is.True);
                VisualElement preview = root.Q("ThemePreview");
                Assert.That(preview.ClassListContains("dx-dark-theme"), Is.True);
                // Detached editor fields do not dispatch change events.
                window.SelectTheme(1);
                Assert.That(root.Q<DropdownField>("Theme").value, Is.EqualTo("Dx Paper"));
                Assert.That(preview.ClassListContains("dx-dark-theme"), Is.False);
                Assert.That(preview.ClassListContains("dx-paper-theme"), Is.True);
                Assert.That(PlayerSettings.GetPreloadedAssets(), Is.EqualTo(before));
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }
    }
}
#endif
