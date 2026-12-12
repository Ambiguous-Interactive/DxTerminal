#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using DxCommandTerminal.Editor;
    using NUnit.Framework;
    using UI;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;

    public sealed class TerminalSetupWindowTests
    {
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
        public void OpeningTheWindowPreviewsAThemeWithoutWritingSettingsOrImportingSamples()
        {
            Object[] before = PlayerSettings.GetPreloadedAssets();
            TerminalSetupWindow window = ScriptableObject.CreateInstance<TerminalSetupWindow>();
            try
            {
                window.CreateGUI();
                VisualElement root = window.rootVisualElement;
                Assert.That(root.Q<Toggle>("QuickLaunch").value, Is.True);
                Assert.That(root.Q<Toggle>("Samples").value, Is.False);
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
