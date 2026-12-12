#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System;
    using Backend;
    using Input;
    using Persistence;
    using UI;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using Object = UnityEngine.Object;

    internal sealed class TerminalBuildProcessor : BuildPlayerProcessor, IPreprocessBuildWithReport, IPostprocessBuildWithReport, IProcessSceneWithReport
    {
        private static NamedBuildTarget _target;
        private static string[] _previous;
        private static string[] _applied;
        private static string[] _extra;

        public override int callbackOrder
        {
            get { return -1000; }
        }

        internal static void RemoveSurfaces(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Remove<TerminalKeyboardController>(root);
#if ENABLE_INPUT_SYSTEM
                Remove<TerminalPlayerInputController>(root);
#endif
                Remove<TerminalThemePersister>(root);
                Remove<CommandPaletteUI>(root);
                Remove<TerminalUI>(root);
            }
        }

        [InitializeOnLoadMethod]
        private static void ListenForPlayMode()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.EnteredEditMode)
                {
                    LoadEditorProfile();
                }
            };
            EditorApplication.delayCall += LoadEditorProfile;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void LoadEditorProfile()
        {
            TerminalBuildProfile profile = TerminalBuild.ProjectProfile();
            TerminalBuildProfile.Current = profile != null ? profile.Editor : TerminalBuildOptions.Unrestricted;
        }

        private static void Remove<T>(GameObject root)
            where T : Component
        {
            foreach (T component in root.GetComponentsInChildren<T>(true))
            {
                Object.DestroyImmediate(component);
            }
        }

        private static bool Equal(string[] left, string[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            for (int i = 0; i < left.Length; ++i)
            {
                if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private static void RestoreIfIdle()
        {
            if (BuildPipeline.isBuildingPlayer)
            {
                EditorApplication.delayCall += RestoreIfIdle;
                return;
            }
            Restore();
        }

        private static void Restore()
        {
            EditorApplication.delayCall -= RestoreIfIdle;
            AssemblyReloadEvents.beforeAssemblyReload -= Restore;
            EditorApplication.quitting -= Restore;
            TerminalBuild.InProgress = null;
            _extra = null;
            if (_previous == null)
            {
                return;
            }

            PlayerSettings.GetScriptingDefineSymbols(_target, out string[] symbols);
            if (Equal(_applied, symbols))
            {
                PlayerSettings.SetScriptingDefineSymbols(_target, _previous);
            }
            else
            {
                // Another callback edited the target. Retain its unrelated changes.
                PlayerSettings.SetScriptingDefineSymbols(_target, TerminalBuildOptions.RestoreDefines(_previous, symbols));
            }
            _previous = null;
            _applied = null;
        }

        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
            _extra = buildPlayerContext.BuildPlayerOptions.extraScriptingDefines;
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            if (_previous != null)
            {
                // A preceding failed build can return directly into another batch build.
                string[] extra = _extra;
                Restore();
                _extra = extra;
            }
            TerminalBuildProfile profile = TerminalBuild.Selected();
            TerminalBuild.UseProfile(null);
            TerminalBuildOptions build = TerminalBuild.Resolve(profile, report.summary.options);
            TerminalBuild.InProgress = build;
            EditorApplication.delayCall -= RestoreIfIdle;
            EditorApplication.delayCall += RestoreIfIdle;
            if (profile == null)
            {
                return;
            }

            string[] required = build.WithDefines(Array.Empty<string>());
            bool supplied = true;
            foreach (string symbol in required)
            {
                if (_extra == null || Array.IndexOf(_extra, symbol) < 0)
                {
                    supplied = false;
                    break;
                }
            }

            BuildTargetGroup group = report.summary.platformGroup;
            _target =
                group == BuildTargetGroup.Standalone && report.summary.GetSubtarget<StandaloneBuildSubtarget>() == StandaloneBuildSubtarget.Server
                    ? NamedBuildTarget.Server
                    : NamedBuildTarget.FromBuildTargetGroup(group);

            PlayerSettings.GetScriptingDefineSymbols(_target, out string[] symbols);
            string[] desired = supplied ? TerminalBuildOptions.Unrestricted.WithDefines(symbols) : build.WithDefines(symbols);
            if (Equal(symbols, desired))
            {
                return;
            }

            // An ordinary File > Build has no extra defines. Scope the target symbols to player compilation.
            AssemblyReloadEvents.beforeAssemblyReload += Restore;
            EditorApplication.quitting += Restore;
            _previous = symbols;
            _applied = desired;
            PlayerSettings.SetScriptingDefineSymbols(_target, desired);
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            Restore();
        }

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null || !BuildPipeline.isBuildingPlayer || TerminalBuild.Active(report).IncludeTerminalUI)
            {
                return;
            }
            RemoveSurfaces(scene);
        }
    }
}
#endif
