namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using Backend;
    using NUnit.Framework;
    using UI;
    using UnityEngine;
    using Object = UnityEngine.Object;
#if UNITY_EDITOR
    using System;
    using DxCommandTerminal.Editor;
    using DxCommandTerminal.Editor.CustomEditors;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine.SceneManagement;
#endif

    public sealed class TerminalProjectSettingsTests
    {
        [Test]
        public void OnlyAnExplicitProjectAssetSuppliesDefaults()
        {
            TerminalSettings ordinary = ScriptableObject.CreateInstance<TerminalSettings>();
            TerminalSettings project = ScriptableObject.CreateInstance<TerminalSettings>();
            try
            {
                project._projectDefault = true;
                Assert.That(TerminalSettings.FindProjectDefault(new Object[] { null, ordinary }) == null, Is.True);
                Assert.That(TerminalSettings.FindProjectDefault(new Object[] { ordinary, null, project }) == project, Is.True);
                Assert.That(TerminalSettings.Resolve(ordinary) == ordinary, Is.True);
            }
            finally
            {
#if UNITY_EDITOR
                Object.DestroyImmediate(ordinary);
                Object.DestroyImmediate(project);
#endif
            }
        }

#if !UNITY_EDITOR
        [Test]
        public void PlayerKeepsThePreloadedAssetWhenItLoadsASceneOverride()
        {
            TerminalSettings ordinary = ScriptableObject.CreateInstance<TerminalSettings>();
            TerminalSettings project = ScriptableObject.CreateInstance<TerminalSettings>();
            project._projectDefault = true;
            try
            {
                project.OnEnable();
                ordinary.OnEnable();
                Assert.That(TerminalSettings.Resolve(null) == project, Is.True);
                Assert.That(TerminalSettings.Resolve(ordinary) == ordinary, Is.True);
                ordinary.OnDisable();
                Assert.That(TerminalSettings.Resolve(null) == project, Is.True);
            }
            finally
            {
                project.OnDisable();
            }
            Assert.That(TerminalSettings.Resolve(null) == null, Is.True);
        }
#else
        [Test]
        public void SessionKeepsLocalButtonValuesUntilTheUserAssignsAnAsset()
        {
            Object[] previous = PlayerSettings.GetPreloadedAssets();
            string path = $"Assets/DxTerminal-Test-{Guid.NewGuid():N}.asset";
            Scene scene = EditorSceneManager.NewPreviewScene();
            TerminalSettings assigned = ScriptableObject.CreateInstance<TerminalSettings>();
            try
            {
                PlayerSettings.SetPreloadedAssets(Array.Empty<Object>());
                TerminalSettings project = TerminalSettingsProvider.GetOrCreate(path);
                project.showGUIButtons = true;
                project.runButtonText = "Project";
                project.closeButtonText = "Hide";

                GameObject owner = new("Session");
                owner.SetActive(false);
                SceneManager.MoveGameObjectToScene(owner, scene);
                TerminalUI terminal = owner.AddComponent<TerminalUI>();
                Assert.That(terminal.HasLegacySessionValues, Is.False);
                terminal.runButtonText = "Send";
                Assert.That(terminal.HasLegacySessionValues, Is.True);
                terminal.ApplySharedSettings();
                Assert.That(terminal.runButtonText, Is.EqualTo("Send"));
                Assert.That(terminal.showGUIButtons, Is.False);

                terminal.runButtonText = "run";
                terminal.ApplySharedSettings();
                Assert.That(terminal.showGUIButtons, Is.True);
                Assert.That(terminal.runButtonText, Is.EqualTo("Project"));
                Assert.That(terminal.closeButtonText, Is.EqualTo("Hide"));
                project.runButtonText = "Run again";
                terminal.ApplySharedSettings();
                Assert.That(terminal.runButtonText, Is.EqualTo("Run again"));

                assigned.showGUIButtons = false;
                assigned.runButtonText = "Go";
                terminal._settings = assigned;
                terminal.ApplySharedSettings();
                Assert.That(terminal.showGUIButtons, Is.False);
                Assert.That(terminal.runButtonText, Is.EqualTo("Go"));
                Assert.That(terminal.closeButtonText, Is.EqualTo("close"));
                terminal._settings = null;
                terminal.ApplySharedSettings();
                Assert.That(terminal.runButtonText, Is.EqualTo("Run again"));

                GameObject launcher = new("Quick launch");
                launcher.SetActive(false);
                SceneManager.MoveGameObjectToScene(launcher, scene);
                CommandPaletteUI palette = launcher.AddComponent<CommandPaletteUI>();
                project.paletteToggleHotkey = "ctrl+p";
                palette.toggleHotkey = "ctrl+t";
                Assert.That(palette.TryResolveShortcutSettings(out _), Is.False);
                palette.ApplyShortcut();
                Assert.That(palette.toggleHotkey, Is.EqualTo("ctrl+t"));
                Assert.That(TerminalUIEditor.TryRecordQuickLaunch(palette, palette, "ctrl+space"), Is.True);
                palette.ApplyShortcut();
                Assert.That(palette.toggleHotkey, Is.EqualTo("ctrl+space"));
                Assert.That(project.paletteToggleHotkey, Is.EqualTo("ctrl+p"));
                Assert.That(palette.TryResolveShortcutSettings(out _), Is.False);

                palette._useLocalShortcut = false;
                Assert.That(palette.TryResolveShortcutSettings(out TerminalSettings inherited), Is.True);
                Assert.That(inherited == project, Is.True);
                palette.ApplyShortcut();
                Assert.That(palette.toggleHotkey, Is.EqualTo("ctrl+p"));
                Assert.That(palette.TryResolveShortcutSettings(out inherited), Is.True);
                Assert.That(inherited == project, Is.True);
                Assert.That(TerminalUIEditor.TryRecordQuickLaunch(palette, project, "ctrl+y"), Is.True);
                palette.ApplyShortcut();
                Assert.That(palette.toggleHotkey, Is.EqualTo("ctrl+y"));
                palette.toggleHotkey = "f7";
                palette.ApplyShortcut();
                Assert.That(palette.toggleHotkey, Is.EqualTo("f7"));

                palette._settings = assigned;
                palette._useLocalShortcut = true;
                Assert.That(palette.TryResolveShortcutSettings(out TerminalSettings selected), Is.True);
                Assert.That(selected == assigned, Is.True);
                palette.ApplyShortcut();
                Assert.That(palette.toggleHotkey, Is.EqualTo("ctrl+space"));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                PlayerSettings.SetPreloadedAssets(previous);
                Object.DestroyImmediate(assigned);
                AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void SessionReadsTheEditorProfileBeforeItCreatesTheShell()
        {
            Object[] previous = PlayerSettings.GetPreloadedAssets();
            TerminalBuildOptions original = TerminalBuildProfile.Current;
            string path = $"Assets/DxTerminal-Test-{Guid.NewGuid():N}.asset";
            TerminalBuildProfile profile = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            try
            {
                PlayerSettings.SetPreloadedAssets(Array.Empty<Object>());
                TerminalSettings project = TerminalSettingsProvider.GetOrCreate(path);
                profile.Editor.EnabledTiers = CommandTiers.Player;
                project.buildProfile = profile;
                TerminalBuildProfile.Current = TerminalBuildOptions.Unrestricted;

                TerminalSession session = new();
                session.BeginPlaySession();
                session.Shell.ActiveTier = CommandTier.Developer;
                Assert.That(session.Shell.ActiveTier, Is.EqualTo(CommandTier.Player));
                Assert.That(session.Shell.AllowsTier(CommandTier.Tester), Is.False);
                Assert.That(session.HasComponentConfiguration, Is.False);

                project.buildProfile = null;
                session.BeginPlaySession();
                Assert.That(session.Shell.AllowsTier(CommandTier.Developer), Is.True);
                Assert.That(session.Shell.ActiveTier, Is.EqualTo(CommandTier.Developer));
            }
            finally
            {
                TerminalBuildProfile.Current = original;
                PlayerSettings.SetPreloadedAssets(previous);
                AssetDatabase.DeleteAsset(path);
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void VisitingProjectSettingsCreatesOnePreloadAndPreservesOtherAssets()
        {
            Object[] previous = PlayerSettings.GetPreloadedAssets();
            string path = $"Assets/DxTerminal-Test-{Guid.NewGuid():N}.asset";
            TerminalSettings ordinary = ScriptableObject.CreateInstance<TerminalSettings>();
            string added = null;
            try
            {
                AssetDatabase.CreateAsset(ordinary, path);
                PlayerSettings.SetPreloadedAssets(new Object[] { ordinary });
                Assert.That(TerminalSettings.Resolve(null) == null, Is.True);
                SettingsProvider provider = TerminalSettingsProvider.Create();
                Assert.That(provider.settingsPath, Is.EqualTo("Project/DxTerminal"));
                Assert.That(PlayerSettings.GetPreloadedAssets(), Has.Length.EqualTo(1), "Listing providers leaves the project alone");

                TerminalSettings project = TerminalSettingsProvider.GetOrCreate(path);
                added = AssetDatabase.GetAssetPath(project);
                Assert.That(project != null && project != ordinary, Is.True, "Do not overwrite the existing asset");
                Assert.That(AssetDatabase.LoadAssetAtPath<TerminalSettings>(path) == ordinary, Is.True);
                Assert.That(TerminalSettingsProvider.GetOrCreate(path) == project, Is.True);
                Assert.That(PlayerSettings.GetPreloadedAssets(), Is.EqualTo(new Object[] { ordinary, project }));
                Assert.That(TerminalSettings.Resolve(null) == project, Is.True);
                Assert.That(TerminalSettings.Resolve(ordinary) == ordinary, Is.True);
            }
            finally
            {
                PlayerSettings.SetPreloadedAssets(previous);
                if (!string.IsNullOrEmpty(added) && !string.Equals(path, added, StringComparison.Ordinal))
                {
                    AssetDatabase.DeleteAsset(added);
                }
                AssetDatabase.DeleteAsset(path);
            }
        }
#endif
    }
}
