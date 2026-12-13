namespace DxTerminalProfileCheck
{
    using System;
    using System.IO;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Backend;
    using WallstopStudios.DxCommandTerminal.UI;

    public sealed class CheckScene : IProcessSceneWithReport
    {
        public int callbackOrder
        {
            get { return 500; }
        }

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null || !string.Equals(scene.path, Build.PathToScene, StringComparison.Ordinal))
            {
                return;
            }
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.GetComponentsInChildren<TerminalUI>(true).Length != 0 || root.GetComponentsInChildren<CommandPaletteUI>(true).Length != 0)
                {
                    throw new BuildFailedException("A terminal surface survived in the processed scene.");
                }
            }
            File.WriteAllText("Library/scene-check.txt", scene.path);
        }
    }

    public static class Build
    {
        public const string PathToScene = "Assets/Release.unity";

        public static void Run()
        {
            try
            {
                Execute();
                EditorApplication.Exit(0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorApplication.Exit(2);
            }
        }

        private static void Execute()
        {
            string[] args = Environment.GetCommandLineArgs();
            string output = args[Array.IndexOf(args, "-dxOutput") + 1];
            bool web = EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL;
            BuildTarget target = web ? BuildTarget.WebGL : BuildTarget.StandaloneWindows64;
            NamedBuildTarget named = web ? NamedBuildTarget.WebGL : NamedBuildTarget.Standalone;
            string before = PlayerSettings.GetScriptingDefineSymbols(named);
            PlayerSettings.SetScriptingBackend(named, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetManagedStrippingLevel(named, ManagedStrippingLevel.High);
            if (web)
            {
                PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject owner = new GameObject("Terminal");
            owner.SetActive(false);
            owner.AddComponent<UIDocument>();
            owner.AddComponent<TerminalUI>();
            owner.AddComponent<CommandPaletteUI>();
            if (!EditorSceneManager.SaveScene(scene, PathToScene))
            {
                throw new InvalidOperationException("The fixture scene could not be saved.");
            }

            TerminalBuildProfile profile = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            profile.UseRecommended();
            TerminalBuild.UseProfile(profile);
            BuildPlayerOptions options = new BuildPlayerOptions
            {
                target = target,
                locationPathName = web ? Path.Combine(output, "Player") : Path.Combine(output, "Player", "Trial.exe"),
                scenes = new[] { PathToScene },
                options = BuildOptions.None,
            };
            // Exercise raw BuildPlayer on Windows and explicit compiler options on WebGL.
            if (web)
            {
                options = TerminalBuild.Configure(options);
            }
            File.Delete("Library/scene-check.txt");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            string after = PlayerSettings.GetScriptingDefineSymbols(named);
            bool restored = string.Equals(before, after, StringComparison.Ordinal);
            bool removed = File.Exists("Library/scene-check.txt");
            File.WriteAllText(
                Path.Combine(output, "build.txt"),
                $"{report.summary.result} errors={report.summary.totalErrors} warnings={report.summary.totalWarnings} "
                    + $"duration={report.summary.totalTime} backend={PlayerSettings.GetScriptingBackend(named)} stripping={PlayerSettings.GetManagedStrippingLevel(named)} "
                    + $"restored={restored} scene={removed} extraDefines={web}"
            );
            if (
                !restored
                || !removed
                || report.summary.result != BuildResult.Succeeded
                || report.summary.totalErrors != 0
                || PlayerSettings.GetScriptingBackend(named) != ScriptingImplementation.IL2CPP
                || PlayerSettings.GetManagedStrippingLevel(named) != ManagedStrippingLevel.High
            )
            {
                throw new InvalidOperationException("See build report.");
            }
        }
    }
}
