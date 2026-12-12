namespace WallstopStudios.DxCommandTerminal.Backend
{
    using UnityEngine;

    /// <summary>Assign a profile in Project Settings &gt; DxTerminal to control player builds.</summary>
    [CreateAssetMenu(menuName = "DxTerminal/Build Profile", fileName = nameof(TerminalBuildProfile), order = 1_111_126)]
    public sealed class TerminalBuildProfile : ScriptableObject
    {
#if UNITY_EDITOR
        internal static TerminalBuildOptions Current { get; set; } = TerminalBuildOptions.Unrestricted;
#else
        internal static readonly TerminalBuildOptions Current = Compiled();
#endif
        public TerminalBuildOptions Editor = TerminalBuildOptions.Unrestricted;
        public TerminalBuildOptions Development = DevelopmentDefaults();
        public TerminalBuildOptions Release = PlayerDefaults(false);

        private static TerminalBuildOptions DevelopmentDefaults()
        {
            TerminalBuildOptions options = TerminalBuildOptions.Unrestricted;
            options.OpenGestures |= OpenGestures.ThreeFingerTap;
            return options;
        }

        private static TerminalBuildOptions PlayerDefaults(bool console)
        {
            return new TerminalBuildOptions
            {
                EnabledTiers = CommandTiers.Player,
                IncludeTerminalUI = console,
                OffTierMode = OffTierMode.Strip,
                OpenGestures = OpenGestures.Keys | OpenGestures.Touch | OpenGestures.Gamepad,
            };
        }

#if !UNITY_EDITOR
        private static TerminalBuildOptions Compiled()
        {
            TerminalBuildOptions options = TerminalBuildOptions.Unrestricted;
#if DXTERMINAL_STRIP_PLAYER || DXTERMINAL_STRIP_TESTER || DXTERMINAL_STRIP_DEVELOPER
            options.OffTierMode = OffTierMode.Strip;
#endif
#if DXTERMINAL_STRIP_PLAYER || DXTERMINAL_DISABLE_PLAYER
            options.EnabledTiers &= ~CommandTiers.Player;
#endif
#if DXTERMINAL_STRIP_TESTER || DXTERMINAL_DISABLE_TESTER
            options.EnabledTiers &= ~CommandTiers.Tester;
#endif
#if DXTERMINAL_STRIP_DEVELOPER || DXTERMINAL_DISABLE_DEVELOPER
            options.EnabledTiers &= ~CommandTiers.Developer;
#endif
#if DXTERMINAL_NO_UI
            options.IncludeTerminalUI = false;
#endif
#if DXTERMINAL_NO_KEYS
            options.OpenGestures &= ~OpenGestures.Keys;
#endif
#if DXTERMINAL_NO_TOUCH
            options.OpenGestures &= ~OpenGestures.Touch;
#endif
#if DXTERMINAL_THREE_FINGER_TAP
            options.OpenGestures |= OpenGestures.ThreeFingerTap;
#endif
#if DEVELOPMENT_BUILD && DXTERMINAL_CORNER_BUTTON
            options.OpenGestures |= OpenGestures.CornerButton;
#endif
#if DXTERMINAL_NO_PAD
            options.OpenGestures &= ~OpenGestures.Gamepad;
#endif
            return options;
        }
#endif

        /// <summary>Keep the Player tier in release builds and remove the terminal UI.</summary>
        public void UseRecommended()
        {
            Editor = TerminalBuildOptions.Unrestricted;
            Development = DevelopmentDefaults();
            Release = PlayerDefaults(false);
        }

        /// <summary>Keep the terminal UI for Player commands in release builds.</summary>
        public void UsePlayerConsole()
        {
            UseRecommended();
            Release = PlayerDefaults(true);
        }
    }
}
