namespace WallstopStudios.DxCommandTerminal.UI
{
    using System.Collections.Generic;
    using Backend;
    using UnityEngine;

    /// <summary>
    /// Session defaults shared by the terminal and Quick launch. A settings
    /// asset assigned to a component takes precedence over the project default.
    /// </summary>
    [CreateAssetMenu(menuName = "DxTerminal/Terminal Settings", fileName = nameof(TerminalSettings), order = 1_111_125)]
    public sealed class TerminalSettings : ScriptableObject
    {
#if !UNITY_EDITOR
        private static TerminalSettings _preloaded;
#endif

        [Header("Builds")]
        [Tooltip("Select the terminal profile for the project. Scene overrides do not affect builds.")]
        public TerminalBuildProfile buildProfile;

        [Header("Buffers")]
        [Min(1)]
        [Tooltip("Maximum number of log entries kept in the shared terminal buffer")]
        public int logBufferSize = TerminalSession.Config.DefaultLogBufferSize;

        [Min(1)]
        [Tooltip("Maximum number of commands kept in the shared history buffer")]
        public int historyBufferSize = TerminalSession.Config.DefaultHistoryBufferSize;

        [Header("Input")]
        [Tooltip("Caret character drawn before the input line")]
        public string inputCaret = "›";

        [Min(0)]
        [Tooltip("Milliseconds between caret visibility toggles while the input is focused")]
        public int cursorBlinkRateMilliseconds = 666;

        [Header("Hints")]
        [Tooltip("Which completion hints the input surface shows")]
        public HintDisplayMode hintDisplayMode = HintDisplayMode.AutoCompleteOnly;

        [Tooltip("Allow clicking completion hints to apply them")]
        public bool makeHintsClickable = true;

        // Keep these field names for scenes and settings serialized by DxCommandTerminal 1.0.x.
        [HideInInspector]
        public bool showGUIButtons;

        [HideInInspector]
        public string runButtonText = "run";

        [HideInInspector]
        public string closeButtonText = "close";

        [HideInInspector]
        public string smallButtonText = "small";

        [HideInInspector]
        public string fullButtonText = "full";

        [Header("Watches")]
        [Tooltip("Show the corner HUD with the pinned watches while the terminal is closed")]
        public bool watchesHudEnabled = true;

        [Tooltip("Screen corner the Watches HUD anchors to")]
        public TerminalHudCorner watchesHudCorner = TerminalHudCorner.BottomRight;

        [Tooltip("Maximum rows the Watches HUD shows; extra pinned watches stay in the tab")]
        [Min(1)]
        public int watchesHudMaxRows = 6;

        [Tooltip("Times per second watch getters run on the main thread; clamped to 0.5-30 Hz")]
        [Min(0.5f)]
        public float watchesSampleRate = 4f;

        [Header("System")]
        [Tooltip("Reset static command state when a terminal wakes")]
        public bool resetStateOnInit;

        [Tooltip("Skip duplicate consecutive history entries")]
        public bool skipSameCommandsInHistory = true;

        [Tooltip("Register no built-in commands on this terminal")]
        public bool ignoreDefaultCommands;

        [Tooltip("Unity log categories this terminal ignores")]
        public List<TerminalLogType> ignoredLogTypes = new();

        [Tooltip("Built-in commands disabled on this terminal")]
        public List<string> disabledCommands = new();

        [Tooltip("Forward Unity's own log messages into the terminal")]
        public bool logUnityMessages;

        [Tooltip("Which entries capture a caller stack trace. ErrorsAndWarnings and Disabled skip the " + "per-log extraction cost for routine messages.")]
        public TerminalStackTraceMode stackTraceMode = TerminalStackTraceMode.All;

        [Header("Command Palette")]
        [Tooltip("Hotkey that opens/closes the command palette (supports ctrl+ and shift+ modifiers)")]
        public string paletteToggleHotkey = "ctrl+space";

        [SerializeField]
        [HideInInspector]
        internal bool _projectDefault;

        internal static TerminalSettings Resolve(TerminalSettings assigned)
        {
            if (assigned != null)
            {
                return assigned;
            }
#if UNITY_EDITOR
            return FindProjectDefault(UnityEditor.PlayerSettings.GetPreloadedAssets());
#else
            return _preloaded;
#endif
        }

        internal static TerminalSettings FindProjectDefault(Object[] assets)
        {
            foreach (Object asset in assets)
            {
                if (asset is TerminalSettings settings && settings != null && settings._projectDefault)
                {
                    return settings;
                }
            }

            return null;
        }

#if !UNITY_EDITOR
        /*
            Unity loads preloaded assets before scene components. Keep the
            first project asset even if a scene later loads a copy of it.
         */
        internal void OnEnable()
        {
            if (_projectDefault && _preloaded == null)
            {
                _preloaded = this;
            }
        }

        internal void OnDisable()
        {
            if (ReferenceEquals(_preloaded, this))
            {
                _preloaded = null;
            }
        }
#endif
    }
}
