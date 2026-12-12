namespace WallstopStudios.DxCommandTerminal.UI
{
    using System.Collections.Generic;
    using Backend;
    using UnityEngine;

    /*
        Shared session-config asset (issue #72, option B): one asset for the
        cross-terminal configuration that used to live only on component
        fields — buffer sizes, ignored types/commands, button text, logging,
        and the palette hotkey. Assign it on a `TerminalUI` or
        `CommandPaletteUI` and the asset's values win over the component's
        serialized values when the component wakes; leave the slot empty and
        behavior is exactly as before. Genuinely per-terminal fields
        (window geometry, animation curves, ids, persisted theme/font
        preferences) stay on the components.
     */
    [CreateAssetMenu(menuName = "Wallstop Studios/DxTerminal/Terminal Settings", fileName = nameof(TerminalSettings), order = 1_111_125)]
    public sealed class TerminalSettings : ScriptableObject
    {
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
    }
}
