namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using NUnit.Framework;
    using UI;
    using UnityEngine;
    using Object = UnityEngine.Object;
#if UNITY_EDITOR
    using System;
    using DxCommandTerminal.Editor;
    using UnityEditor;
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
