#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Backend
{
    using UI;
    using UnityEditor;
    using UnityEditor.Build.Reporting;

    /// <summary>Editor-only profile selection and per-build scripting defines.</summary>
    public static class TerminalBuild
    {
        internal static TerminalBuildOptions? InProgress;
        private static TerminalBuildProfile _next;

        /// <summary>Override the next player build. Pass null to return to the project setting.</summary>
        public static void UseProfile(TerminalBuildProfile profile)
        {
            _next = profile;
        }

        /// <summary>Supply compiler symbols directly to BuildPipeline.BuildPlayer in a batch build.</summary>
        public static BuildPlayerOptions Configure(BuildPlayerOptions options)
        {
            TerminalBuildProfile profile = Selected();
            if (profile != null)
            {
                TerminalBuildOptions build = Resolve(profile, options.options);
                options.extraScriptingDefines = build.WithDefines(options.extraScriptingDefines);
            }
            return options;
        }

        internal static TerminalBuildProfile ProjectProfile()
        {
            TerminalSettings settings = TerminalSettings.Resolve(null);
            return settings != null ? settings.buildProfile : null;
        }

        internal static void LoadEditorProfile()
        {
            TerminalBuildProfile profile = ProjectProfile();
            TerminalBuildProfile.Current = profile != null ? profile.Editor : TerminalBuildOptions.Unrestricted;
        }

        internal static TerminalBuildProfile Selected()
        {
            return _next != null ? _next : ProjectProfile();
        }

        internal static TerminalBuildOptions Active(BuildReport report)
        {
            if (InProgress.HasValue)
            {
                return InProgress.Value;
            }
            return Resolve(Selected(), report == null ? BuildOptions.None : report.summary.options);
        }

        internal static TerminalBuildOptions Resolve(TerminalBuildProfile profile, BuildOptions options)
        {
            if (profile == null)
            {
                return TerminalBuildOptions.Unrestricted;
            }

            if ((options & BuildOptions.Development) != 0)
            {
                return profile.Development;
            }

            TerminalBuildOptions release = profile.Release;
            release.OpenGestures &= ~OpenGestures.CornerButton;
            return release;
        }
    }
}
#endif
