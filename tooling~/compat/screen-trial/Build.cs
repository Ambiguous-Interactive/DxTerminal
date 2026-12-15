namespace DxTerminalScreenTrial
{
    using System;
    using System.IO;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Themes;
    using WallstopStudios.DxCommandTerminal.UI;

    public static class Build
    {
        public static void Run()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                string output = args[Array.IndexOf(args, "-dxOutput") + 1];
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Selection.activeGameObject = null;
                if (!EditorApplication.ExecuteMenuItem("GameObject/DxTerminal/Terminal"))
                {
                    throw new BuildFailedException("Terminal menu missing");
                }
                GameObject owner = Selection.activeGameObject;
                if (
                    owner == null
                    || !owner.TryGetComponent(out TerminalUI terminal)
                    || !owner.TryGetComponent(out UIDocument document)
                    || document.panelSettings == null
                    || document.panelSettings.themeStyleSheet == null
                    || terminal.windowAnchor != TerminalAnchor.Auto
                )
                {
                    throw new BuildFailedException("The menu must select an automatically anchored terminal with a panel and theme");
                }

                using (SerializedObject component = new(terminal))
                {
                    if (component.FindProperty("_settings").objectReferenceValue != null || terminal.runButtonText != "run" || terminal.watchesHudMaxRows != 6)
                    {
                        throw new BuildFailedException("Expected a new terminal with no settings override");
                    }
                }

                TerminalSettings shared = ScriptableObject.CreateInstance<TerminalSettings>();
                shared.runButtonText = "Execute from preload";
                shared.watchesHudMaxRows = 7;
                using (SerializedObject settings = new(shared))
                {
                    settings.FindProperty("_projectDefault").boolValue = true;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                const string sharedPath = "Assets/ScreenSettings.asset";
                AssetDatabase.CreateAsset(shared, sharedPath);
                UnityEngine.Object[] preloaded = PlayerSettings.GetPreloadedAssets();
                Array.Resize(ref preloaded, preloaded.Length + 1);
                preloaded[preloaded.Length - 1] = shared;
                PlayerSettings.SetPreloadedAssets(preloaded);
                AssetDatabase.SaveAssets();
                if (!AssetDatabase.Contains(shared) || Array.IndexOf(PlayerSettings.GetPreloadedAssets(), shared) < 0)
                {
                    throw new BuildFailedException("Could not preload session settings");
                }

                Camera camera = new GameObject("Game camera").AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color32(33, 48, 60, 255);
                ScreenTrial screen = new GameObject("Input trial").AddComponent<ScreenTrial>();
                screen.terminal = terminal;

                const string package = "Packages/com.wallstop-studios.dxcommandterminal/";
                TerminalFontPack primary = AssetDatabase.LoadAssetAtPath<TerminalFontPack>(package + "Packs/Fonts/JetBrains Mono.asset");
                screen.symbolFont = AssetDatabase.LoadAssetAtPath<Font>(package + "Fonts/Source_Code_Pro/static/SourceCodePro-Regular.ttf");
                if (primary == null || primary.Fonts.Count == 0 || primary.Fonts[0] == null || screen.symbolFont == null)
                {
                    throw new BuildFailedException("Missing fonts for the documented symbol example");
                }
                screen.symbolPack = UnityEngine.Object.Instantiate(primary);
                using (SerializedObject pack = new(screen.symbolPack))
                {
                    pack.FindProperty("_emojiFallback").objectReferenceValue = screen.symbolFont;
                    pack.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.CreateAsset(screen.symbolPack, "Assets/ScreenFontPack.asset");
                AssetDatabase.SaveAssets();
                const string scene = "Assets/ScreenTrial.unity";
                if (!EditorSceneManager.SaveScene(owner.scene, scene))
                {
                    throw new BuildFailedException("Scene was not saved");
                }

                NamedBuildTarget target = NamedBuildTarget.Standalone;
                PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.Mono2x);
                PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.Low);
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.runInBackground = true;
                PlayerSettings.defaultScreenWidth = 960;
                PlayerSettings.defaultScreenHeight = 720;
                PlayerSettings.resizableWindow = true;
                PlayerSettings.companyName = "DxTerminalTests";
                PlayerSettings.productName = "InputTrial";
                bool windows = EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64;
                if (!windows && EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneLinux64)
                {
                    throw new BuildFailedException("Unexpected player platform");
                }
                BuildPlayerOptions options = new()
                {
                    target = EditorUserBuildSettings.activeBuildTarget,
                    locationPathName = Path.Combine(output, "Player", windows ? "Game.exe" : "Game.x86_64"),
                    scenes = new[] { scene },
                    options = BuildOptions.None,
                };
                BuildReport report = BuildPipeline.BuildPlayer(options);
                if (report.summary.result != BuildResult.Succeeded || report.summary.totalErrors != 0)
                {
                    throw new BuildFailedException("Screen trial build failed");
                }
                File.WriteAllText(Path.Combine(output, "screen-build.txt"), $"{report.summary.platform} Mono Low {report.summary.totalTime} {report.summary.totalSize}");
                EditorApplication.Exit(0);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorApplication.Exit(2);
            }
        }
    }
}
