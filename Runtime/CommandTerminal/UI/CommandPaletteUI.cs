namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using Backend;
    using Extensions;
    using Helper;
    using Input;
    using Themes;
    using UnityEngine;
    using UnityEngine.UIElements;

    /// <summary>
    ///     Runtime quick-launch bar: a compact command search surface that
    ///     opens on a configurable hotkey (default Ctrl+Space), ranks command
    ///     names by exact/prefix/fuzzy-subsequence match, runs the selected
    ///     command through the shared <see cref="Terminal.Shell"/>, and chains
    ///     argument completion: once the input resolves to an eligible
    ///     command with an active argument, rows show the shell's dynamic
    ///     completion candidates and Tab applies the selected one to the
    ///     active token. Independent of <see cref="TerminalUI"/>: opening one
    ///     surface closes the other.
    /// </summary>
    [Icon("Packages/com.wallstop-studios.dxcommandterminal/Editor/Icons/DxTerminal.png")]
    [DisallowMultipleComponent]
    public sealed class CommandPaletteUI : MonoBehaviour
    {
        internal const float MinimumWidth = 320f;
        internal const float MinimumRowHeight = 16f;
        internal const string DefaultShortcut = "ctrl+space";
        private const string PaletteRootName = "PaletteRoot";
        private const string PalettePanelName = "PalettePanel";
        private const string PaletteInputContainerName = "PaletteInputContainer";
        private const string PalettePromptName = "PalettePrompt";
        private const string PaletteResultsName = "PaletteResults";
        private const string PaletteInputName = "PaletteInput";
        private const string PaletteSignatureName = "CommandSignature";
        private const string PaletteDividerName = "PaletteDivider";
        private const string PaletteRecentHeaderName = "PaletteRecentHeader";
        private const string PaletteOutputName = "PaletteOutput";
        private const string PaletteFeedbackName = "PaletteFeedback";
        private const string PaletteFeedbackGlyphName = "PaletteFeedbackGlyph";
        private const string PaletteFeedbackMessageName = "PaletteFeedbackMessage";
        private const string ErrorGlyph = "■";

        /*
            The run result and the error bar share this panel, and it is the
            one sink that genuinely overflows: unlike the results list it has
            no scroller and no max height, so long text would push the bar off
            screen. Capping the line count alone is not enough either, because
            eight long lines still overflow.
         */
        private const int MaxOutputCharacters = 512;

        /*
            Floor for the reused output window, so a small configured log
            buffer does not reallocate on every capacity change around it.
         */
        private const int MinimumOutputWindow = 16;
        private const float NarrowViewportWidth = 480f;
        private const float NarrowMinRowHeight = 44f;
        private const string PaletteFooterName = "PaletteFooter";
        private const string RowName = "PaletteRow";
        private const string RowNameLabel = "PaletteRowName";
        private const string RowHelpName = "PaletteRowHelp";
        private const string RowHintName = "PaletteRowHint";
        private const string SelectedRowClass = "palette-row-selected";
        private const string NarrowRootClass = "palette-root--narrow";
        private const string ErrorFeedbackClass = "palette-feedback--error";
        private const string InputFocusedClass = "palette-input-container--focused";
        private const string InputFailedClass = "palette-input-container--failed";
        private const string ErrorLead = "Error: ";
        private const string UnknownCommandFeedbackLead = ErrorLead + CommandShell.UnknownCommandLead;
        private const int CaretStickPasses = 2;

        /// <summary>Fires when Quick launch opens.</summary>
        public event Action<CommandPaletteUI> Opened;

        /// <summary>Fires when Quick launch closes.</summary>
        public event Action<CommandPaletteUI> Closed;

        /// <summary>The current Quick launch component, or <c>null</c>. The reference can survive disabling. Check <c>isActiveAndEnabled</c> before use.</summary>
        public static CommandPaletteUI Instance { get; private set; }

        /*
            Per-pass caret logging for #74-class investigations: a flake that
            only reproduces under full-suite session sequences. Test/editor
            diagnostics only; never enabled in normal runs.
         */
        internal static bool _logCaretPasses;

        private static readonly CustomStyleProperty<Color> AccentSoftProperty = new("--dxt-accent-soft");
        private static readonly CustomStyleProperty<Color> InkProperty = new("--dxt-ink");
        private static readonly CustomStyleProperty<Color> LegacyInkProperty = new("--input-text-color");
        private static readonly List<CommandPaletteUI> _livePalettes = new();

        /// <summary>Whether this palette is open for input.</summary>
        public bool IsOpen
        {
            get { return _isOpen; }
        }

        /// <summary>The text size in use, including any runtime override.</summary>
        public TerminalTextSize CurrentTextSize
        {
            get
            {
                if (_runtimeTextSize is TerminalTextSize runtimeSize)
                {
                    return TerminalTextSizeMetrics.Normalize(runtimeSize);
                }

                if (_overrideTextSize || _textSize is TerminalTextSize.Medium or TerminalTextSize.Large)
                {
                    return TerminalTextSizeMetrics.Normalize(_textSize);
                }

                TerminalUI terminal = TerminalUI.Instance;
                return terminal != null ? terminal.CurrentTextSize : TerminalTextSize.Small;
            }
        }

        /// <summary>The motion setting in use, including any runtime override.</summary>
        public TerminalMotionPreset CurrentMotionPreset
        {
            get
            {
                if (_runtimeMotionPreset is TerminalMotionPreset runtimePreset)
                {
                    return TerminalMotionPresetMetrics.Normalize(runtimePreset);
                }

                if (_overrideMotionPreset || _motionPreset is TerminalMotionPreset.Off or TerminalMotionPreset.Snappy)
                {
                    return TerminalMotionPresetMetrics.Normalize(_motionPreset);
                }

                TerminalUI terminal = TerminalUI.Instance;
                return terminal != null ? terminal.CurrentMotionPreset : TerminalMotionPreset.Subtle;
            }
        }

        private ConsoleKeyBindings KeyBindings
        {
            get { return keyBindings ??= new ConsoleKeyBindings(); }
        }

        /// <summary>Requested panel width. The panel fits within the viewport.</summary>
        [Header("Window")]
        [Tooltip("Width of the palette panel in pixels, clamped to the viewport")]
        [Min(MinimumWidth)]
        public float width = 640f;

        /// <summary>Distance from the viewport top to the panel top as a fraction of the viewport height.</summary>
        [Tooltip("Vertical position of the panel top, as a fraction of the viewport height")]
        [Range(0f, 1f)]
        public float verticalPosition = 0.3f;

        /// <summary>Maximum number of visible results before the list scrolls.</summary>
        [Tooltip("Maximum visible result rows; additional results scroll")]
        [Range(1, 32)]
        public int maxVisibleRows = 6;

        /// <summary>Height of a single result row.</summary>
        [Tooltip("Height of one result row in pixels")]
        [Min(MinimumRowHeight)]
        public float rowHeight = 40f;

        /// <summary>Closes Quick launch after a successful command with no output. Results stay visible for reading.</summary>
        [Tooltip("Close the palette when a command runs successfully")]
        public bool closeOnSuccessfulExecution = true;

        /// <summary>Bindings for Quick launch input and shortcuts.</summary>
        public ConsoleKeyBindings keyBindings = new();

        /// <summary>Input backend used to read shortcuts.</summary>
        [Header("Input")]
        public InputMode inputMode =
#if ENABLE_INPUT_SYSTEM
        InputMode.NewInputSystem;
#else
        InputMode.LegacyInputSystem;
#endif

        /// <summary>
        ///     Whether the query field - or the inner text-input element the
        ///     focus controller may report instead - holds panel focus. A
        ///     closed palette does not count even if its field still holds
        ///     focus: a field that cannot be typed into must not hold a
        ///     character binding hostage.
        /// </summary>
        internal bool InputOwnsFocus
        {
            get
            {
                if (_input == null || !_isOpen)
                {
                    return false;
                }

                VisualElement focused = _input.panel?.focusController?.focusedElement as VisualElement;
                return focused != null && (focused == _input || _input.Contains(focused));
            }
        }

        internal float EffectiveRowHeight
        {
            get
            {
                float height = TerminalTextSizeMetrics.For(CurrentTextSize).EffectivePaletteRowHeight(rowHeight);
                return _isNarrow ? Mathf.Max(height, NarrowMinRowHeight) : height;
            }
        }

        internal string ValidationMessage
        {
            get { return _validationView?.PlainMessage; }
        }

        internal string GhostText
        {
            get { return _ghost; }
        }

        /// <summary>Shortcut that opens or closes Quick launch. The default is <c>ctrl+space</c>.</summary>
        [Tooltip("Hotkey that opens/closes the palette (supports ctrl+ and shift+ modifiers)")]
        [SerializeField]
        public string toggleHotkey = DefaultShortcut;

        [SerializeField]
        [HideInInspector]
        internal bool _useLocalShortcut;

        [SerializeField]
        internal UIDocument _uiDocument;

        [SerializeField]
        internal TerminalSettings _settings;

        [SerializeField]
        internal TerminalThemePack _themePack;

        [SerializeField]
        internal TerminalTextSize _textSize = TerminalTextSize.Small;

        [SerializeField]
        internal bool _overrideTextSize;

        internal TerminalTextSize? _runtimeTextSize;

        [SerializeField]
        internal TerminalMotionPreset _motionPreset = TerminalMotionPreset.Subtle;

        [SerializeField]
        internal bool _overrideMotionPreset;

        internal TerminalMotionPreset? _runtimeMotionPreset;

        internal VisualElement _paletteRoot;
        internal TextField _input;
        internal CommandInputHighlight _inputHighlight;
        internal TerminalValidationView _validationView;
        internal VisualElement _signature;
        internal ScrollView _results;
        internal VisualElement _divider;
        internal Label _output;
        internal VisualElement _feedback;
        internal Label _feedbackMessage;
        internal Label _footer;
        internal readonly List<string> _matchNames = new();
        internal readonly List<CommandCompletion> _completions = new();
        internal readonly List<VisualElement> _rows = new();
        internal int? _pendingCaretIndex;
        internal int _caretStickPasses;

        /*
            Only the scalar geometry of the last request (replacement range,
            quoted flag) is read after the refresh, and always before the
            next shell call; PrecedingArguments is valid only inside the
            provider callback and must never be consumed from here. Internal
            so the paste-caret fixture (#181) can read the geometry a paste
            left.
         */
        internal CommandCompletionContext _completionContext;
        internal bool _completionMode;
        internal bool _recentMode;

        /*
            The search field's own history. A TextField has none, so this is
            the whole of Ctrl+Z; see TextFieldUndo for why the surface hands
            the stack the field's current text on every key instead of
            announcing its own writes.
         */
        private readonly TextFieldUndo _inputUndo = new();

        [SerializeField]
        private Font _font;
        private readonly TerminalGlyphFallback _glyphFallback = new();
        private TerminalGlyphFallback.Binding _outputFont;
        private VisualElement _panel;
        private VisualElement _inputContainer;
        private Label _prompt;
        private Label _recentHeader;
        private readonly CommandPaletteFooter _footerKeys = new();
        private string _footerHint;
        private readonly List<Label> _rowNameLabels = new();
        private readonly List<Label> _rowHelpLabels = new();
        private readonly List<Label> _rowHintLabels = new();
        private readonly List<string> _sourceNames = new();
        private readonly List<string> _recentScratch = new();
        private readonly List<CommandCompletion> _completionsBuffer = new();
        private readonly List<CommandToken> _tokenBuffer = new();
        private TerminalSignatureCard _signatureCard;
        private int _lastObservedCaret = -1;
        private int _lastRawCursorIndex = -1;
        private string _lastSharedShortcut = DefaultShortcut;
        private string _activeQuery = string.Empty;
        private string _ghost;
        private string _matchTag = "<u>";
        private string _matchEnd = "</u>";
        private Color? _matchColor;
        private Color? _inkColor;
        private string _inkTag;
        private string _feedbackText;
        private string _feedbackUnknownCommand;

        private int? _selectionIndex;
        private bool _isOpen;
        private bool _built;
        private bool _isNarrow;
        private bool _failedRun;
        private bool _lastRunProducedOutput;
        private VisualElement _previousFocus;
        private readonly List<string> _outputLines = new();

        /*
            The log window a run collects from, sized to the buffer's capacity
            and reused, so CollectOutput reads one consistent view without
            allocating per run.
         */
        private LogItem[] _outputWindow = Array.Empty<LogItem>();

        /// <summary>Closes the palette referenced by <see cref="Instance"/> if one exists.</summary>
        public static void CloseActive()
        {
            if (Instance != null)
            {
                Instance.Close();
            }
        }

        /// <summary>
        ///     Reports whether any live palette is open on <paramref name="document"/>.
        ///     Terminals gate their per-frame document writes on this so an open
        ///     palette owns the shared surface, independent of which component
        ///     claimed <see cref="Instance"/>.
        /// </summary>
        public static bool IsOpenOn(UIDocument document)
        {
            if (document == null)
            {
                return false;
            }

            int livePaletteCount = _livePalettes.Count;
            for (int index = 0; index < livePaletteCount; ++index)
            {
                CommandPaletteUI palette = _livePalettes[index];
                if (palette._uiDocument == document && palette.IsOpen)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     Closes every open palette on <paramref name="document"/> -
        ///     including palettes that never claimed <see cref="Instance"/> -
        ///     so a terminal state change reclaims the shared surface even in
        ///     multi-palette setups.
        /// </summary>
        public static void CloseAllOn(UIDocument document)
        {
            if (document == null)
            {
                return;
            }

            for (int index = _livePalettes.Count - 1; 0 <= index; --index)
            {
                CommandPaletteUI palette = _livePalettes[index];
                if (palette._uiDocument == document && palette.IsOpen)
                {
                    palette.Close();
                }
            }
        }

        /// <summary>
        ///     Reports whether any live palette's query field holds panel
        ///     focus. The keyboard controller's typed-text hold consults
        ///     <see cref="TerminalUI.AnyConsoleFieldOwnsFocus"/> (which asks
        ///     this) so a key that types text stays with the surface being
        ///     typed into (see <see cref="InputHelpers.ProducesTypedText"/>);
        ///     the toggle polls do not consult it (#218).
        /// </summary>
        internal static bool AnyInputOwnsFocus()
        {
            int livePaletteCount = _livePalettes.Count;
            for (int index = 0; index < livePaletteCount; ++index)
            {
                /*
                    A component torn down abnormally stays in the list until
                    its disable runs, so the sweep guards the entry the way the
                    terminal's live sweep does.
                 */
                CommandPaletteUI palette = _livePalettes[index];
                if (palette != null && palette.InputOwnsFocus)
                {
                    return true;
                }
            }

            return false;
        }

        /*
            Trims joined command output to a character budget. The cut lands on
            the last line break at or before the budget, so a shown line is
            never cut mid-sentence; a single line longer than the budget falls
            back to a hard cut.
         */
        internal static string ClampOutputLength(string text, int maxLength)
        {
            if (text.Length <= maxLength)
            {
                return text;
            }

            /*
                The cut lands on the last break at or before the budget, so a
                break that falls exactly on the boundary still fills the
                budget. A shown character is index < cut, so the character at
                the cut is counted as hidden.
             */
            int cut = text.LastIndexOf('\n', maxLength);
            if (cut < 0)
            {
                /*
                    A hard cut is a code-unit offset like any other, so a
                    character straddling the budget would leave half of itself
                    in the shown text. Snapped, the cut is the whole character
                    before the budget.
                 */
                cut = text.SnapToTextBoundary(maxLength);
            }

            int dropped = text.Length - cut;
            return $"{text.Substring(0, cut)}\n(+{dropped} more chars)";
        }

        /*
            Runs once per Play Mode session (TerminalUI.ResetForNextPlaySession,
            SubsystemRegistration), so a session that ended without a clean
            OnDisable - a crash, an exception mid-teardown, an editor stop
            that skipped the disable - leaves nothing behind: the static
            Instance and the live-palette registry would otherwise hold
            destroyed components into the next session (#224).
         */
        internal static void ResetForNextPlaySession()
        {
            Instance = null;
            _livePalettes.Clear();

            /*
                A plain write is the whole tool here: a bool cannot tear, and
                every writer and reader of the flag - this reset, the tests
                and editor evals that enable it, the caret passes that read
                it - runs on the main thread, so there is no race for a
                compare-and-swap to arbitrate.
             */
            _logCaretPasses = false;
        }

        internal static void SyncTextSizeFromTerminal()
        {
            int livePaletteCount = _livePalettes.Count;
            for (int index = 0; index < livePaletteCount; ++index)
            {
                CommandPaletteUI palette = _livePalettes[index];
                if (
                    palette != null
                    && !palette._runtimeTextSize.HasValue
                    && !palette._overrideTextSize
                    && palette._textSize is not (TerminalTextSize.Medium or TerminalTextSize.Large)
                )
                {
                    palette.ApplyTextSize();
                }
            }
        }

        internal static void SyncMotionPresetFromTerminal()
        {
            int livePaletteCount = _livePalettes.Count;
            for (int index = 0; index < livePaletteCount; ++index)
            {
                CommandPaletteUI palette = _livePalettes[index];
                if (
                    palette != null
                    && !palette._runtimeMotionPreset.HasValue
                    && !palette._overrideMotionPreset
                    && palette._motionPreset is not (TerminalMotionPreset.Off or TerminalMotionPreset.Snappy)
                )
                {
                    palette.ApplyMotionPreset();
                }
            }
        }

        /*
            The shell reports an unknown command as text. The shell names the
            unknown first word of the line, and the error must start with that
            name to be the error this run raised.
         */
        private static bool TryFindUnknownCommand(CommandShell shell, string line, string error, out string unknownCommand)
        {
            if (!shell.TryGetUnknownCommandName(line, out string commandName) || !error.StartsWith($"{CommandShell.UnknownCommandLead}{commandName}.", StringComparison.Ordinal))
            {
                unknownCommand = null;
                return false;
            }

            unknownCommand = commandName;
            return true;
        }

        private static void SetRowHint(Label label, string hint)
        {
            if (string.IsNullOrWhiteSpace(hint))
            {
                label.text = string.Empty;
                label.style.display = DisplayStyle.None;
                return;
            }

            label.text = LogTextSanitizer.Sanitize(hint);
            label.style.display = DisplayStyle.Flex;
        }

        /// <summary>Opens Quick launch to search for a command.</summary>
        public void Open()
        {
            if (_isOpen || !TerminalBuildProfile.Current.IncludeTerminalUI)
            {
                return;
            }

            EnsureBuilt();
            if (!_built)
            {
                return;
            }

            /*
                The build-time font application can predate the terminal's
                first UI build, where the pack font resolves; a fresh read
                per open picks the resolved font up without a rebuild.
             */
            ApplyFont();
            ApplyTextSize();
            ApplyMotionPreset();
            Attach();
            CloseTerminalSurface();
            CapturePreviousFocus();
            /*
                The terminal clamps the shared document root to its own window
                height while it owns the surface; restore automatic sizing so
                the panel's percent position measures the full viewport.
             */
            IStyle documentStyle = _uiDocument.rootVisualElement.style;
            documentStyle.position = StyleKeyword.Null;
            documentStyle.left = StyleKeyword.Null;
            documentStyle.right = StyleKeyword.Null;
            documentStyle.top = StyleKeyword.Null;
            documentStyle.bottom = StyleKeyword.Null;
            documentStyle.width = StyleKeyword.Null;
            _uiDocument.rootVisualElement.style.height = new StyleLength(StyleKeyword.Auto);
            _input.SetValueWithoutNotify(string.Empty);
            _glyphFallback.ObserveInput(_panel, string.Empty);
            /*
                The bar opens on an empty field, so the query a developer's
                last session typed is not one they can undo back into: a bar
                that reopened holding their old query and a full history would
                answer a key they pressed to clear it.
             */
            _inputUndo.Clear();
            _paletteRoot.style.display = DisplayStyle.Flex;
            _isOpen = true;
            SetQuery(string.Empty);
            FocusInput();
            Opened?.Invoke(this);
        }

        /// <summary>Closes this palette and releases its input.</summary>
        public void Close()
        {
            if (!_isOpen)
            {
                return;
            }

            _isOpen = false;
            _glyphFallback.ObserveInput(_panel, string.Empty);
            QueueCaret(null);
            RestorePreviousFocus();
            /*
                Detach instead of hiding: a display:none subtree keeps panel
                focus, so the hidden input would keep consuming Enter/Escape/
                Tab/arrows in games without other focusable UI. Detaching
                releases focus and no key press can reach the closed palette.
             */
            _paletteRoot?.RemoveFromHierarchy();
            Closed?.Invoke(this);
        }

        /// <summary>Opens a closed palette or closes an open one.</summary>
        public void Toggle()
        {
            if (_isOpen)
            {
                Close();
            }
            else
            {
                Open();
            }
        }

        /// <summary>Changes the text size. Set <c>persist</c> to update the stored choice.</summary>
        public void SetTextSize(TerminalTextSize size, bool persist = false)
        {
            TerminalTextSize normalized = TerminalTextSizeMetrics.Normalize(size);
            if (Application.isPlaying || !persist)
            {
                _runtimeTextSize = normalized;
            }
            else
            {
                _runtimeTextSize = null;
            }

            if (persist)
            {
                _textSize = normalized;
                _overrideTextSize = true;
            }

            ApplyTextSize();
        }

        /// <summary>Changes the motion setting. Set <c>persist</c> to update the stored choice.</summary>
        public void SetMotionPreset(TerminalMotionPreset preset, bool persist = false)
        {
            TerminalMotionPreset normalized = TerminalMotionPresetMetrics.Normalize(preset);
            if (Application.isPlaying || !persist)
            {
                _runtimeMotionPreset = normalized;
            }
            else
            {
                _runtimeMotionPreset = null;
            }

            if (persist)
            {
                _motionPreset = normalized;
                _overrideMotionPreset = true;
            }

            ApplyMotionPreset();
        }

        /// <summary>
        ///     Re-runs the palette search for <paramref name="query"/>,
        ///     rebuilding the result rows and resetting the selection to the
        ///     first match. Argument completion first: when the query resolves
        ///     to an eligible command with an active argument stage, rows show
        ///     the shell's completion candidates. Otherwise the query filters
        ///     command names. A blank query clears the results, leaving only
        ///     the search bar; any displayed output or feedback from a
        ///     previous run is cleared. Completion reads the caret at the end
        ///     of the query.
        /// </summary>
        public void SetQuery(string query)
        {
            RefreshQuery(query, query != null ? query.Length : 0);
        }

        /// <summary>Moves the selection by a signed row count. Returns <c>false</c> if the selection stays in place.</summary>
        public bool MoveSelection(int direction)
        {
            if (!_isOpen || _matchNames.Count == 0)
            {
                return false;
            }

            int current = _selectionIndex ?? 0;
            int target = Mathf.Clamp(current + direction, 0, _matchNames.Count - 1);
            if (target == current)
            {
                return false;
            }

            _selectionIndex = target;
            UpdateSelectionVisual();
            /*
                Command rows auto-load the highlighted name (launcher style);
                completion rows must not: loading an insertion text would
                corrupt the command text the user is assembling.
             */
            if (!_completionMode)
            {
                DisplaySelected();
            }

            string currentText = _input.value ?? string.Empty;
            int currentCaret = ResolveCurrentCaret(currentText);
            RefreshSignature(currentText, currentCaret);
            RefreshGhost(currentText, currentCaret);
            RefreshHighlight(currentText);
            UpdateFooter();
            return true;
        }

        /// <summary>
        ///     Applies the selected row to the input (Tab behavior). Command
        ///     rows load the command name; argument completion rows insert the
        ///     candidate at the active token's replacement range and re-run
        ///     the search on the updated text. When no row is selected and
        ///     inline validation offers a typo fix, Tab applies that fix.
        /// </summary>
        public bool ApplySelected()
        {
            if (!IsOpen)
            {
                return false;
            }

            if (!TryGetSelected(out string selected))
            {
                return TryAcceptValidationFix();
            }

            if (_completionMode)
            {
                int index = _selectionIndex ?? -1;
                if (index < 0 || _completions.Count <= index)
                {
                    return false;
                }

                ApplyCompletion(_completions[index]);
                return true;
            }

            SetInputValue(selected);
            SetQuery(selected);
            FocusInput();
            return true;
        }

        /// <summary>
        ///     Runs the current input through the command shell. Blank input
        ///     falls back to the selected row when one exists (for example
        ///     after a direct <see cref="SetQuery"/> call). On success the
        ///     palette closes by default unless the command printed output —
        ///     the output is shown, the input is cleared, and the palette
        ///     stays open so commands like <c>list-fonts</c> stay readable.
        ///     Failures keep it open with visible feedback.
        /// </summary>
        public bool Submit()
        {
            if (!_isOpen)
            {
                return false;
            }

            string commandText = _input.value;
            if (string.IsNullOrWhiteSpace(commandText) && TryGetSelected(out string selected))
            {
                commandText = selected;
            }

            if (string.IsNullOrWhiteSpace(commandText))
            {
                return false;
            }

            bool success = RunCommandText(commandText.Trim());
            bool close = success && closeOnSuccessfulExecution && !_lastRunProducedOutput;
            if (close)
            {
                Close();
                return success;
            }

            /*
                Output-producing commands keep the palette open, but the run is
                finished: clear the executed command so the output reads on its
                own and Enter does not re-run it.
             */
            if (_lastRunProducedOutput)
            {
                ClearInput();
            }

            return success;
        }

        /// <summary>Gets the selected result name. Returns <c>false</c> if the selection has no matching row.</summary>
        public bool TryGetSelected(out string selectedName)
        {
            if (_selectionIndex.HasValue)
            {
                int index = _selectionIndex.Value;
                if (index < _matchNames.Count)
                {
                    selectedName = _matchNames[index];
                    return true;
                }
            }

            selectedName = null;
            return false;
        }

        /*
            Row activation (pointer click) resolves to an index, then drives
            the same selection path as keyboard navigation. Split from the
            ClickEvent callback because Unity's dispatcher drops synthetic
            pointer events, leaving only real input injection for parity
            testing (see TerminalUI pointer-parity note).
         */
        internal void RowActivated(int index)
        {
            _selectionIndex = index;
            UpdateSelectionVisual();
            /*
                Command rows sync the input to the clicked name before
                submitting (after an arrow auto-load the input still holds the
                previously highlighted name). Completion rows apply instead of
                submitting: the command may need more arguments.
             */
            if (_completionMode)
            {
                ApplySelected();
                return;
            }

            DisplaySelected();
            string currentText = _input.value ?? string.Empty;
            int currentCaret = NormalizeCaret(_pendingCaretIndex ?? currentText.Length, currentText);
            RefreshSignature(currentText, currentCaret);
            RefreshGhost(currentText, currentCaret);
            RefreshHighlight(currentText);
            UpdateFooter();
            Submit();
        }

        internal void ApplyPendingCaret()
        {
            if (_pendingCaretIndex is not int index || _input == null)
            {
                return;
            }

            if (_input.value.Length < index)
            {
                /*
                    The queued position targets input the field does not hold
                    yet; the write applies once the value sync lands.
                 */
                return;
            }

            /*
                Snapped here, not where the caret is queued: a queued position
                can be waiting for a value write that has not landed, and
                clamping it against the old value would move it. The field
                holds the position now, so this is the one place a caret is
                written and the one place it is snapped.
             */
            int snapped = TextFieldSelection.FieldIndex(_input, _input.value.SnapToTextBoundary(index));

            if (_logCaretPasses)
            {
                VisualElement focused = _input.panel?.focusController?.focusedElement as VisualElement;
                string focusOwner =
                    focused == null ? "none"
                    : focused == _input || _input.Contains(focused) ? "input"
                    : focused.name;
                Debug.Log(
                    LogTextSanitizer.Sanitize(
                        $"[CommandPaletteUI] caret pass frame={Time.frameCount} pending={snapped}"
                            + $" cursor={_input.cursorIndex} select={_input.selectIndex}"
                            + $" valueLength={_input.value.Length} focus='{focusOwner}'"
                    ),
                    this
                );
            }

            if (_input.cursorIndex == snapped && _input.selectIndex == snapped)
            {
                /*
                    The position held across a panel pass; once it has held
                    for two, later movement is the user's or a settled reset.
                 */
                ++_caretStickPasses;
            }
            else
            {
                /*
                    A panel-driven re-clamp moved the caret away after an
                    earlier pass (issue #74); re-assert and wait for it to
                    hold again.
                 */
                _caretStickPasses = 0;
                TextFieldSelection.SetCaret(_input, snapped);
            }

            if (CaretStickPasses <= _caretStickPasses)
            {
                QueueCaret(null);
            }
        }

        /*
            The same two answers the terminal gives a history key: a key this
            does not own is left alone, and a key it does own is consumed so it
            does not also reach the field it arrived through.

            The value is written without notifying, so the rows are re-ranked
            from the restored query here - OnInputChanged would have ranked
            them against a caret the write has not placed yet, which is the
            reason the paste path above re-derives for the same reason.

            Internal for test coverage: a host that does not route synthetic
            keys to the field can still drive the routing directly, so the
            behaviour is measured rather than reported as an environment limit.
         */
        internal bool TryApplyHistoryKey(KeyDownEvent evt)
        {
            if (_input == null)
            {
                return false;
            }

            bool forward = ConsoleKeyBindings.Matches(evt, KeyBindings.redo);
            if (!forward && !ConsoleKeyBindings.Matches(evt, KeyBindings.undo))
            {
                return false;
            }

            if (!_inputUndo.Step(_input.value, TextFieldSelection.ReadCaret(_input), forward, out string text, out int caret))
            {
                return false;
            }

            _input.SetValueWithoutNotify(text);
            QueueCaret(caret);
            RefreshQuery(text, caret);
            return true;
        }

        internal void HandleKeyDown(KeyDownEvent evt)
        {
            if (!_isOpen)
            {
                return;
            }

            /*
                History first, for the reason the terminal answers it first:
                it is the key a developer reaches for while looking at the
                query rather than at the rows under it. It writes the value
                without notifying, so the query is re-derived here rather than
                from a change event, and the caret is the one the state
                carried - an append or a middle edit both land where the
                developer was typing.
             */
            if (TryApplyHistoryKey(evt))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                return;
            }

            /*
                Pasted before the switch, and consumed the way every other
                handled key is. The query is then re-derived from the caret
                the paste left, not from the field: the value write fires
                OnInputChanged synchronously, before TryApply places the
                caret, so that first pass read the pre-paste one. Without
                this, a paste into the middle of a query ranks rows against a
                caret that is no longer there, and Tab edits the wrong token.
             */
            if (TextFieldPaste.TryApply(_input, evt, out int pastedCaret, KeyBindings))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                RefreshQuery(_input.value ?? string.Empty, pastedCaret);
                return;
            }

            /*
                Copy and cut answer beside the paste. A copy changes no text,
                so the query stays as the caret report says - null - and only
                a cut, which reports the caret it left, re-derives the rows.
             */
            if (TextFieldCopyCut.TryApply(_input, evt, out int? cutCaret, KeyBindings))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                if (cutCaret is int caret)
                {
                    RefreshQuery(_input.value ?? string.Empty, caret);
                }
                return;
            }

            if (evt.keyCode == KeyCode.RightArrow && evt.modifiers == EventModifiers.None && TryAcceptGhostWord())
            {
                KeyEvents.Consume(_paletteRoot, evt);
                return;
            }

            if (ConsoleKeyBindings.Matches(evt, KeyBindings.paletteNext))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                MoveSelection(1);
            }
            else if (ConsoleKeyBindings.Matches(evt, KeyBindings.palettePrevious))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                MoveSelection(-1);
            }
            else if (ConsoleKeyBindings.Matches(evt, KeyBindings.paletteSubmit))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                Submit();
            }
            else if (ConsoleKeyBindings.Matches(evt, KeyBindings.paletteClose))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                Close();
            }
            else if (ConsoleKeyBindings.Matches(evt, KeyBindings.paletteComplete))
            {
                KeyEvents.Consume(_paletteRoot, evt);
                ApplySelected();
            }
        }

        internal bool TryResolveShortcutSettings(out TerminalSettings settings)
        {
            // Older scenes and scripts can set the public field without recording a local shortcut.
            bool customized =
                !string.Equals(toggleHotkey, DefaultShortcut, StringComparison.Ordinal) && !string.Equals(toggleHotkey, _lastSharedShortcut, StringComparison.Ordinal);
            if (_settings == null && (_useLocalShortcut || customized))
            {
                settings = null;
                return false;
            }

            settings = TerminalSettings.Resolve(_settings);
            return settings != null;
        }

        internal void ApplyShortcut()
        {
            if (TryResolveShortcutSettings(out TerminalSettings settings))
            {
                _lastSharedShortcut = settings.paletteToggleHotkey;
                toggleHotkey = _lastSharedShortcut;
            }
        }

        private void RefreshQuery(string query, int caretIndex)
        {
            if (!_isOpen)
            {
                return;
            }

            ClearFeedback();
            string effectiveQuery = query ?? string.Empty;
            int normalizedCaret = NormalizeCaret(caretIndex, effectiveQuery);
            _lastObservedCaret = normalizedCaret;
            _lastRawCursorIndex = _input != null ? _input.cursorIndex : -1;
            _activeQuery = effectiveQuery;
            if (string.IsNullOrWhiteSpace(effectiveQuery))
            {
                RefreshRecent();
            }
            else if (!TryRefreshCompletions(effectiveQuery, normalizedCaret))
            {
                _recentMode = false;
                RefreshSource();
                CommandPaletteSearch.Filter(effectiveQuery, _sourceNames, _matchNames);
                _selectionIndex = _matchNames.Count == 0 ? (int?)null : 0;
                RefreshRows();
                UpdateSelectionVisual();
                UpdateResultsVisibility();
            }

            RefreshSignature(effectiveQuery, normalizedCaret);
            RefreshGhost(effectiveQuery, normalizedCaret);
            RefreshValidation(effectiveQuery);
            RefreshHighlight(effectiveQuery);
            UpdateFooter();
        }

        private void Awake()
        {
            if (!TerminalBuildProfile.Current.IncludeTerminalUI)
            {
                enabled = false;
                return;
            }

            ApplyShortcut();
        }

        private void OnEnable()
        {
            if (!TerminalBuildProfile.Current.IncludeTerminalUI)
            {
                enabled = false;
                return;
            }

            EnsureBackendSession();

            /*
                First enabled component owns the static instance so two
                palettes in a scene cannot both react to CloseActive.
             */
            if (Instance == null)
            {
                Instance = this;
            }

            _livePalettes.Add(this);
        }

        /*
            A palette owns no session configuration and never reconfigures a
            session another component created: it only bootstraps the shared
            session when nothing has, so logging and commands work without
            any terminal visual tree. Registration stays deferred to first
            use, matching the terminal's enable-frame cost. A later terminal
            still applies its own configuration as the owner.
         */
        private void EnsureBackendSession()
        {
            if (TerminalSession.Current.Buffer != null && TerminalSession.Current.HasComponentConfiguration)
            {
                return;
            }

            TerminalSettings settings = TerminalSettings.Resolve(_settings);
            TerminalSession.Config config =
                settings != null
                    ? new TerminalSession.Config(
                        logBufferSize: settings.logBufferSize,
                        historyBufferSize: settings.historyBufferSize,
                        ignoredLogTypes: settings.ignoredLogTypes,
                        disabledCommands: settings.disabledCommands,
                        ignoreDefaultCommands: settings.ignoreDefaultCommands,
                        stackTraceMode: settings.stackTraceMode
                    )
                    : TerminalSession.Config.Default;
            TerminalSession.Current.Apply(config, force: false);
        }

        private void OnDisable()
        {
            _livePalettes.Remove(this);
            Close();
            if (_built && _uiDocument != null)
            {
                _uiDocument.rootVisualElement?.Clear();
            }

            _pendingCaretIndex = null;
            _caretStickPasses = 0;
            _validationView?.Dispose();
            _validationView = null;
            _inputHighlight = null;
            _glyphFallback.Clear();
            _outputFont.Apply(null, null);
            _paletteRoot = null;
            _panel = null;
            _inputContainer = null;
            _prompt = null;
            _signature = null;
            _signatureCard = null;
            _recentHeader = null;
            _results = null;
            _divider = null;
            _output = null;
            _input = null;
            _feedback = null;
            _feedbackMessage = null;
            _footer = null;
            _footerHint = null;
            _rows.Clear();
            _rowNameLabels.Clear();
            _rowHelpLabels.Clear();
            _rowHintLabels.Clear();
            _lastObservedCaret = -1;
            _lastRawCursorIndex = -1;
            _ghost = null;
            _activeQuery = string.Empty;
            _recentMode = false;
            _failedRun = false;
            _isNarrow = false;
            ClearCompletionState();
            _built = false;
            _previousFocus = null;
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Update()
        {
            if (IsToggleHotkeyLive())
            {
                Toggle();
            }
        }

        /*
            The palette's toggle key is reserved by the palette: the stroke
            that opens the bar must be the stroke that closes it (#218), so
            the poll reads the key every frame and no typed-text hold applies.
            A character the binding would type is the cost of the reservation;
            the bar's query is transient and a toggle that fires mid-typing
            closes the bar.
         */
        private bool IsToggleHotkeyLive()
        {
            return (_isOpen || TerminalBuildProfile.Current.OpenGestures.HasFlagNoAlloc(OpenGestures.Keys)) && InputHelpers.IsKeyPressed(toggleHotkey, inputMode);
        }

        private void LateUpdate()
        {
            /*
                After the panel's internal update: a pending caret write lands
                once the text element's own reset has already run.
             */
            ApplyPendingCaret();
            if (_isOpen && _input != null)
            {
                string line = _input.value ?? string.Empty;
                if (!_pendingCaretIndex.HasValue && _input.cursorIndex != _lastRawCursorIndex)
                {
                    _lastRawCursorIndex = _input.cursorIndex;
                    int caret = NormalizeCaret(TextFieldSelection.ReadCaret(_input), line);
                    if (caret != _lastObservedCaret)
                    {
                        _lastObservedCaret = caret;
                        RefreshSignature(line, caret);
                        RefreshGhost(line, caret);
                    }
                }

                UpdateFooter();
                ApplyFont(onlyIfChanged: true);
                _glyphFallback.ObserveInput(_panel, line, _inputHighlight?.NativeText);
                RefreshValidation(line);
                RefreshHighlight(line);
            }
        }

        private void EnsureBuilt()
        {
            if (_built)
            {
                return;
            }

            if (_uiDocument == null)
            {
                /*
                    Same recovery as TerminalUI: scripted adds leave the
                    serialized field null while a UIDocument component may
                    exist on this GameObject (typically shared with the
                    terminal's document).
                 */
                TryGetComponent(out _uiDocument);
            }

            if (_uiDocument == null)
            {
                Debug.LogError("No UIDocument assigned, cannot open the command palette.", this);
                return;
            }

            VisualElement uiRoot = _uiDocument.rootVisualElement;
            if (uiRoot == null)
            {
                Debug.LogError("No UI root element, cannot open the command palette.", this);
                return;
            }

            _paletteRoot = new VisualElement { name = PaletteRootName, pickingMode = PickingMode.Position };
            _paletteRoot.AddToClassList("palette-root");
            LegacyThemeStyles.Register(_paletteRoot);
            _paletteRoot.style.position = Position.Absolute;
            _paletteRoot.style.left = 0;
            _paletteRoot.style.right = 0;
            _paletteRoot.style.top = 0;
            _paletteRoot.style.bottom = 0;
            _paletteRoot.style.alignItems = Align.Center;
            ApplyThemePack();
            ApplyFont();

            /*
                The preferred top gap gives way before the results scroll.
                Absolute positioning would push the shortcuts off the bottom
                of a short window as matches appear.
             */
            VisualElement gap = new() { pickingMode = PickingMode.Ignore };
            gap.style.height = Length.Percent(Mathf.Clamp01(verticalPosition) * 100f);
            gap.style.flexShrink = 1f;
            _paletteRoot.Add(gap);

            _panel = new VisualElement { name = PalettePanelName };
            _panel.AddToClassList("palette-panel");
            _panel.style.width = width;
            _panel.style.maxWidth = Length.Percent(100f);
            _paletteRoot.Add(_panel);

            _inputContainer = new VisualElement { name = PaletteInputContainerName };
            _inputContainer.AddToClassList("palette-input-container");
            _prompt = new Label("›") { name = PalettePromptName, pickingMode = PickingMode.Ignore };
            _prompt.AddToClassList("palette-prompt");
            _inputContainer.Add(_prompt);

            _input = new TextField { name = PaletteInputName };
            _input.AddToClassList("palette-input");
            _inputContainer.Add(_input);
            _panel.Add(_inputContainer);
            _input.RegisterCallback<ChangeEvent<string>>(OnInputChanged);
            _input.RegisterCallback<FocusInEvent, CommandPaletteUI>(
                static (_, palette) =>
                {
                    palette._inputContainer?.AddToClassList(InputFocusedClass);
                },
                this
            );
            _input.RegisterCallback<FocusOutEvent, CommandPaletteUI>(
                static (evt, palette) =>
                {
                    palette.OnInputFocusOut(evt);
                },
                this
            );
            _inputHighlight = new CommandInputHighlight(_paletteRoot, _input);

            _signature = new VisualElement { name = PaletteSignatureName };
            _signature.AddToClassList("completion-signature");
            _signature.style.height = TerminalTextSizeMetrics.For(CurrentTextSize).SignatureHeight;
            _signature.style.display = DisplayStyle.None;
            _signatureCard = new TerminalSignatureCard(_signature);
            _panel.Add(_signature);

            _divider = new VisualElement { name = PaletteDividerName };
            _divider.AddToClassList("palette-divider");
            _divider.style.display = DisplayStyle.None;
            _panel.Add(_divider);

            _recentHeader = new Label("Recent") { name = PaletteRecentHeaderName, pickingMode = PickingMode.Ignore };
            _recentHeader.AddToClassList("palette-recent-header");
            _recentHeader.style.display = DisplayStyle.None;
            _panel.Add(_recentHeader);

            _results = new ScrollView(ScrollViewMode.Vertical) { name = PaletteResultsName };
            _results.AddToClassList("palette-results");
            _results.style.maxHeight = maxVisibleRows * EffectiveRowHeight;
            _results.style.display = DisplayStyle.None;
            Scroller verticalScroller = _results.verticalScroller;
            if (verticalScroller != null)
            {
                /*
                    UITK moves panel focus to the child slider on click, and
                    the slider is what steals caret from the search input;
                    both the scroller and its slider opt out so scrolling
                    stays wheel- and arrow-driven.
                 */
                verticalScroller.focusable = false;
                if (verticalScroller.slider != null)
                {
                    verticalScroller.slider.focusable = false;
                }
            }

            _panel.Add(_results);

            _validationView = new TerminalValidationView(_paletteRoot, _panel, OnAcceptValidationSuggestion);

            _output = new Label { name = PaletteOutputName };
            _output.AddToClassList("palette-output");
            _output.style.display = DisplayStyle.None;
            _panel.Add(_output);

            _feedback = new VisualElement { name = PaletteFeedbackName };
            _feedback.AddToClassList("palette-feedback");
            _feedback.style.display = DisplayStyle.None;
            Label feedbackGlyph = new(ErrorGlyph) { name = PaletteFeedbackGlyphName, pickingMode = PickingMode.Ignore };
            feedbackGlyph.AddToClassList("palette-feedback-glyph");
            _feedback.Add(feedbackGlyph);
            _feedbackMessage = new Label { name = PaletteFeedbackMessageName };
            _feedbackMessage.AddToClassList("palette-feedback-message");
            _feedback.Add(_feedbackMessage);
            _panel.Add(_feedback);

            _footer = new Label(CommandPaletteSearch.EmptyFooterText) { name = PaletteFooterName, enableRichText = false };
            _footer.AddToClassList("palette-footer");
            _footer.RegisterCallback<GeometryChangedEvent>(OnFooterGeometryChanged);
            _panel.Add(_footer);

            _paletteRoot.RegisterCallback<KeyDownEvent>(HandleKeyDown, TrickleDown.TrickleDown);
            _paletteRoot.RegisterCallback<CustomStyleResolvedEvent>(OnCustomStyleResolved);
            _paletteRoot.RegisterCallback<GeometryChangedEvent>(OnRootGeometryChanged);
            ApplyTextSize();
            ApplyMotionPreset();
            _built = true;
        }

        private void Attach()
        {
            if (_paletteRoot == null || _paletteRoot.panel != null)
            {
                return;
            }

            VisualElement uiRoot = _uiDocument.rootVisualElement;
            if (uiRoot == null)
            {
                Debug.LogError("No UI root element, cannot open the command palette.", this);
                return;
            }

            uiRoot.Add(_paletteRoot);
        }

        private void ApplyThemePack()
        {
            TerminalThemePack pack = _themePack;
            if (pack == null)
            {
                return;
            }

            List<StyleSheet> themes = pack._themes;
            if (themes == null)
            {
                return;
            }

            foreach (StyleSheet styleSheet in themes)
            {
                if (styleSheet == null)
                {
                    continue;
                }

                _paletteRoot.styleSheets.Add(styleSheet);
            }

            TerminalUI terminal = TerminalUI.Instance;
            if (terminal != null && !string.IsNullOrWhiteSpace(terminal.CurrentTheme))
            {
                _paletteRoot.AddToClassList(terminal.CurrentTheme);
            }
        }

        private void ApplyFont(bool onlyIfChanged = false)
        {
            TerminalUI active = TerminalUI.Instance;
            Font font = _font;
            if (font == null && active != null)
            {
                font = active.CurrentFont;
            }
            bool changed = _glyphFallback.SetFonts(font, active != null && active._fontPack != null ? active._fontPack._emojiFallback : null);
            if (onlyIfChanged && !changed)
            {
                return;
            }

            if (font != null)
            {
                _paletteRoot.style.unityFontDefinition = new StyleFontDefinition(font);
            }
            else if (changed)
            {
                _paletteRoot.style.unityFontDefinition = StyleKeyword.Null;
            }

            if (changed && _output != null && _output.style.display == DisplayStyle.Flex)
            {
                ApplyOutputFont();
            }
        }

        private void ApplyOutputFont()
        {
            _glyphFallback.TryGetFont(_output.text, out UnityEngine.TextCore.Text.FontAsset font);
            _outputFont.Apply(_output, font, _output);
        }

        private void ApplyTextSize()
        {
            if (_paletteRoot == null)
            {
                return;
            }

            TerminalTextSize activeSize = CurrentTextSize;
            _paletteRoot.EnableInClassList(TerminalTextSizeMetrics.SmallClass, activeSize == TerminalTextSize.Small);
            _paletteRoot.EnableInClassList(TerminalTextSizeMetrics.MediumClass, activeSize == TerminalTextSize.Medium);
            _paletteRoot.EnableInClassList(TerminalTextSizeMetrics.LargeClass, activeSize == TerminalTextSize.Large);
            if (_signature != null)
            {
                _signature.style.height = TerminalTextSizeMetrics.For(activeSize).SignatureHeight;
            }

            ApplyLayoutMetrics();
        }

        private void ApplyMotionPreset()
        {
            if (_paletteRoot == null)
            {
                return;
            }

            TerminalMotionPreset activePreset = CurrentMotionPreset;
            _paletteRoot.EnableInClassList(TerminalMotionPresetMetrics.NoneClass, activePreset == TerminalMotionPreset.Off);
            _paletteRoot.EnableInClassList(TerminalMotionPresetMetrics.SubtleClass, activePreset == TerminalMotionPreset.Subtle);
            _paletteRoot.EnableInClassList(TerminalMotionPresetMetrics.SnappyClass, activePreset == TerminalMotionPreset.Snappy);
        }

        private void ApplyLayoutMetrics()
        {
            if (_panel != null)
            {
                _panel.style.width = _isNarrow ? Length.Percent(100f) : new Length(width, LengthUnit.Pixel);
            }

            float effectiveHeight = EffectiveRowHeight;
            if (_results != null)
            {
                _results.style.maxHeight = maxVisibleRows * effectiveHeight;
            }

            foreach (VisualElement row in _rows)
            {
                row.style.height = effectiveHeight;
            }
        }

        private void RefreshSource()
        {
            _sourceNames.Clear();
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return;
            }

            CommandExecutionContext context = CommandExecutionContext.Current;
            if (shell.Commands is SortedDictionary<string, CommandInfo> sorted)
            {
                foreach (KeyValuePair<string, CommandInfo> entry in sorted)
                {
                    AppendEligibleCommand(entry, context);
                }
            }
            else
            {
                foreach (KeyValuePair<string, CommandInfo> entry in shell.Commands)
                {
                    AppendEligibleCommand(entry, context);
                }
            }
        }

        private void AppendEligibleCommand(KeyValuePair<string, CommandInfo> entry, CommandExecutionContext context)
        {
            if (!context.IsEligibleFor(entry.Value.executionContexts))
            {
                return;
            }

            _sourceNames.Add(entry.Key);
        }

        private void RefreshRows()
        {
            int matchCount = _matchNames.Count;
            EnsureRowCapacity(matchCount);
            CommandShell shell = Terminal.Shell;
            string matchQuery = _completionMode ? _completionContext.Token : (_recentMode ? string.Empty : _activeQuery);
            for (int index = 0; index < matchCount; ++index)
            {
                VisualElement row = _rows[index];
                row.style.display = DisplayStyle.Flex;
                if (_completionMode)
                {
                    CommandCompletion completion = _completions[index];
                    _rowNameLabels[index].text = FormatRowName(completion.EffectiveDisplayLabel, matchQuery);
                    _rowHelpLabels[index].text = LogTextSanitizer.Sanitize(completion.Description ?? string.Empty);
                    SetRowHint(_rowHintLabels[index], completion.Hint);
                    continue;
                }

                if (_recentMode)
                {
                    _rowNameLabels[index].text = FormatRowName(_matchNames[index], string.Empty);
                    _rowHelpLabels[index].text = string.Empty;
                    SetRowHint(_rowHintLabels[index], "Recent");
                    continue;
                }

                _rowNameLabels[index].text = FormatRowName(_matchNames[index], matchQuery);
                string help = null;
                string group = null;
                if (shell != null && shell.Commands.TryGetValue(_matchNames[index], out CommandInfo info))
                {
                    help = info.help;
                    group = info.Group;
                }

                _rowHelpLabels[index].text = string.IsNullOrWhiteSpace(help) ? string.Empty : LogTextSanitizer.Sanitize(help);
                SetRowHint(_rowHintLabels[index], group);
            }

            int excessRowStart = matchCount;
            int rowCount = _rows.Count;
            for (int index = excessRowStart; index < rowCount; ++index)
            {
                _rows[index].style.display = DisplayStyle.None;
            }
        }

        /*
            Argument completion. When the shell's completion provider answers
            the query (the input resolves to an eligible command and the caret
            sits in an argument stage), the rows show its candidates and Tab
            applies the selected one to the active token. Returns false when
            the query stays a command-name search: blank input, no resolved
            command, no active argument stage, or an ineligible command.
         */
        private bool TryRefreshCompletions(string query, int caret)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                return false;
            }

            _completionsBuffer.Clear();
            bool hasProvider = shell.TryComplete(CommandExecutionContext.Current, query, NormalizeCaret(caret, query), _completionsBuffer, out CommandCompletionContext context);
            if (!hasProvider || !IsEligibleCompletionTarget(context, shell))
            {
                ClearCompletionState();
                return false;
            }

            _completionContext = context;
            _completions.Clear();
            _completions.AddRange(_completionsBuffer);
            _completionMode = true;
            _recentMode = false;
            _matchNames.Clear();
            foreach (CommandCompletion completion in _completions)
            {
                _matchNames.Add(completion.EffectiveDisplayLabel);
            }

            _selectionIndex = _matchNames.Count == 0 ? (int?)null : 0;
            RefreshRows();
            UpdateSelectionVisual();
            UpdateResultsVisibility();
            return true;
        }

        /*
            The shell answers providers without checking eligibility, so the
            resolved command is verified here: an Editor-only command must not
            offer its argument candidates from a player or Edit Mode context.
         */
        private bool IsEligibleCompletionTarget(CommandCompletionContext context, CommandShell shell)
        {
            _tokenBuffer.Clear();
            CommandTokenizer.Tokenize(context.Input, _tokenBuffer);
            if (_tokenBuffer.Count == 0)
            {
                return false;
            }

            return shell.Commands.TryGetValue(_tokenBuffer[0].Contents, out CommandInfo info) && context.ExecutionContext.IsEligibleFor(info.executionContexts);
        }

        private void ApplyCompletion(CommandCompletion completion)
        {
            string input = _input.value ?? string.Empty;
            int replacementStart;
            int replacementLength;
            if (completion.Replacement is CommandCompletionReplacement replacementOverride)
            {
                replacementStart = replacementOverride.Start;
                replacementLength = replacementOverride.Length;
            }
            else
            {
                replacementStart = _completionContext.ReplacementStart;
                replacementLength = _completionContext.ReplacementLength;
            }

            if (replacementStart < 0 || replacementLength < 0 || input.Length < replacementStart || input.Length - replacementStart < replacementLength)
            {
                return;
            }

            if (
                !CommandTokenizer.TryPrepareInsertion(
                    input,
                    completion.InsertionText,
                    replacementStart,
                    replacementLength,
                    _completionContext.IsQuoted,
                    out string insertion,
                    out replacementStart,
                    out replacementLength,
                    wholeToken: replacementStart == _completionContext.ReplacementStart && replacementLength == _completionContext.ReplacementLength
                )
            )
            {
                return;
            }
            string newInput = input.Remove(replacementStart, replacementLength).Insert(replacementStart, insertion);
            /*
                The value change rides SetValueWithoutNotify so exactly one
                refresh runs, through SetQuery below; the caret lands after
                the inserted token like the terminal's token completion.
             */
            _input.SetValueWithoutNotify(newInput);
            int insertionLength = insertion.Length;
            int caretIndex = replacementStart + insertionLength;
            QueueCaret(caretIndex);
            _inputUndo.Observe(newInput, caretIndex);
            int completionCaret = caretIndex;
            if (1 < insertionLength && CommandArg.Quotes.Contains(insertion[0]) && insertion[insertionLength - 1] == insertion[0])
            {
                --completionCaret;
            }
            RefreshQuery(newInput, completionCaret);
            FocusInput();
        }

        private void ClearCompletionState()
        {
            _completionMode = false;
            _completionContext = default;
            _completions.Clear();
        }

        private int NormalizeCaret(int caret, string query)
        {
            int clamped = caret < 0 || query.Length < caret ? query.Length : caret;
            return query.SnapToTextBoundary(clamped);
        }

        private int ResolveCurrentCaret(string line)
        {
            if (_pendingCaretIndex is int queued)
            {
                return NormalizeCaret(queued, line);
            }

            if (_input != null && _input.cursorIndex != _lastRawCursorIndex)
            {
                _lastRawCursorIndex = _input.cursorIndex;
                _lastObservedCaret = NormalizeCaret(TextFieldSelection.ReadCaret(_input), line);
            }

            return NormalizeCaret(0 <= _lastObservedCaret ? _lastObservedCaret : line.Length, line);
        }

        private void EnsureRowCapacity(int count)
        {
            while (_rows.Count < count)
            {
                VisualElement row = new() { name = RowName };
                row.AddToClassList("palette-row");
                row.style.height = EffectiveRowHeight;

                Label nameLabel = new() { name = RowNameLabel, enableRichText = true };
#if UNITY_2022_2_OR_NEWER
                nameLabel.parseEscapeSequences = false;
#endif
                nameLabel.AddToClassList("palette-row-name");
                row.Add(nameLabel);

                Label helpLabel = new() { name = RowHelpName, enableRichText = false };
#if UNITY_2022_2_OR_NEWER
                helpLabel.parseEscapeSequences = false;
#endif
                helpLabel.AddToClassList("palette-row-help");
                row.Add(helpLabel);

                Label hintLabel = new() { name = RowHintName, enableRichText = false };
#if UNITY_2022_2_OR_NEWER
                hintLabel.parseEscapeSequences = false;
#endif
                hintLabel.AddToClassList("palette-row-hint");
                hintLabel.style.display = DisplayStyle.None;
                row.Add(hintLabel);

                row.RegisterCallback<ClickEvent>(OnRowClicked);
                _results.Add(row);
                _rows.Add(row);
                _rowNameLabels.Add(nameLabel);
                _rowHelpLabels.Add(helpLabel);
                _rowHintLabels.Add(hintLabel);
            }
        }

        private void OnRowClicked(ClickEvent evt)
        {
            if (evt.currentTarget is not VisualElement row)
            {
                return;
            }

            int index = _rows.IndexOf(row);
            if (0 <= index)
            {
                RowActivated(index);
            }
        }

        private void OnInputChanged(ChangeEvent<string> evt)
        {
            /*
                A value change from the field is a user edit (programmatic
                writes ride SetValueWithoutNotify and fire no event); it owns
                the caret from here, so any queued caret write is cancelled
                before it can fight the user's typing.
             */
            QueueCaret(null);
            /*
                Programmatic value writes and end-of-line typing leave the
                caret at the new tail; the text field's own cursorIndex can
                lag its value at event time (it stays put on value writes).
                An append therefore completes at the new end, and anything
                else (mid-line edit) reads the live caret.
             */
            string previous = evt.previousValue ?? string.Empty;
            string updated = evt.newValue ?? string.Empty;
            int caret = updated.StartsWith(previous, StringComparison.Ordinal) ? updated.Length : TextFieldSelection.ReadCaret(_input);
            /*
                The developer's own edit, and the one place it is recorded. The
                bar's own writes ride SetInputValue and the completion path, so
                between the two every state the field holds is a state the
                stack has seen, and an undo steps one back rather than over
                whatever the bar wrote last.
             */
            _inputUndo.Observe(updated, caret);
            RefreshQuery(updated, caret);
        }

        private void UpdateSelectionVisual()
        {
            int rowCount = _rows.Count;
            for (int index = 0; index < rowCount; ++index)
            {
                bool selected = _selectionIndex.HasValue && _selectionIndex.Value == index;
                _rows[index].EnableInClassList(SelectedRowClass, selected);
            }

            if (_selectionIndex.HasValue && _selectionIndex.Value < _rows.Count)
            {
                _results.ScrollTo(_rows[_selectionIndex.Value]);
            }
        }

        private void UpdateResultsVisibility()
        {
            bool visible = 0 < _matchNames.Count;
            _results.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            _divider.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (_recentHeader != null)
            {
                _recentHeader.style.display = visible && _recentMode ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private void DisplaySelected()
        {
            if (!TryGetSelected(out string selected))
            {
                return;
            }

            /*
                Launcher-style auto-load: the input shows the highlighted
                command name while the match list stays put. SetValueWithoutNotify
                fires no change event, so the typed query keeps driving the
                filter until the user edits the text again.
             */
            SetInputValue(selected);
        }

        /*
            The one write for every value this surface sets itself: a row
            applied, a selected name displayed, a cleared field.

            A value change makes the text element re-run its own caret reset
            after this call, and that reset can land after this frame's
            LateUpdate write, so the write is retried until it holds for two
            consecutive passes (ApplyPendingCaret).

            The stack is told here because SetValueWithoutNotify fires no
            change event, and OnInputChanged is where a developer's own edits
            are recorded: without this the terminal's own writes would be
            states the stack never saw, and an undo would step over them. The
            caret recorded is the one this call queues, because that is where
            the field is going, not where it happened to be.
         */
        private void SetInputValue(string value)
        {
            /* A line the bar writes ends a failed run as an edit does; ClearFeedback would also drop a run's output. */
            if (_failedRun && !string.Equals(_input.value, value, StringComparison.Ordinal))
            {
                ClearFailure();
                UpdateFooter();
            }

            _input.SetValueWithoutNotify(value);
            QueueCaret(value.Length);
            _inputUndo.Observe(value, value.Length);
        }

        private void QueueCaret(int? index)
        {
            _pendingCaretIndex = index;
            _caretStickPasses = 0;
        }

        private void FocusInput()
        {
            _input?.Focus();
        }

        private void OnInputFocusOut(FocusOutEvent evt)
        {
            /* The field hands focus to its inner text element; the container stays marked until focus leaves the field. */
            if (_input != null && evt.relatedTarget is VisualElement next && (next == _input || _input.Contains(next)))
            {
                return;
            }

            _inputContainer?.RemoveFromClassList(InputFocusedClass);
        }

        private void CapturePreviousFocus()
        {
            IPanel panel = _paletteRoot.panel;
            _previousFocus = panel?.focusController?.focusedElement as VisualElement;
        }

        private void RestorePreviousFocus()
        {
            VisualElement focus = _previousFocus;
            _previousFocus = null;
            if (focus != null && focus.panel != null)
            {
                focus.Focus();
            }
        }

        private void CloseTerminalSurface()
        {
            TerminalUI terminal = TerminalUI.Instance;
            if (terminal == null || terminal.IsClosed)
            {
                return;
            }

            terminal.Close();
        }

        private bool RunCommandText(string commandText)
        {
            CommandShell shell = Terminal.Shell;
            if (shell == null)
            {
                ShowFeedback("No command shell is available.", null);
                return false;
            }

            CommandLog buffer = Terminal.Buffer;
            long versionBefore = buffer != null ? buffer.Version : 0;
            _lastRunProducedOutput = false;
            ClearFailure();
            UpdateFooter();

            Terminal.Log(TerminalLogType.Input, commandText);
            bool success = shell.RunCommand(commandText);
            string firstError = null;
            while (shell.TryConsumeErrorMessage(out string error))
            {
                firstError ??= error;
                Terminal.Log(TerminalLogType.Error, $"{ErrorLead}{error}");
            }

            /*
                A controlled error is not a success, whatever the shell
                returned: RunCommand answers whether the command ran, and a
                validation failure or a thrown handler ran and then reported
                one. Returning that true closed the palette over the error it
                had just written, so the only answer the developer got was
                nothing. The terminal answers the same case by staying open
                and logging the error, so the bar stays with the error
                visible and the typed line still editable.
             */
            if (firstError != null)
            {
                ShowFeedback($"{ErrorLead}{firstError}", TryFindUnknownCommand(shell, commandText, firstError, out string unknownCommand) ? unknownCommand : null);
                return false;
            }

            List<string> output = CollectOutput(buffer, versionBefore);
            if (0 < output.Count)
            {
                ShowOutput(output);
                return success;
            }

            return success;
        }

        /*
            Output-producing commands print through Terminal.Log into the
            shared buffer; the palette cannot redirect that, so it reads the
            entries added since the run started. The Input echo is skipped so
            only the command's own lines show.
         */
        private List<string> CollectOutput(CommandLog buffer, long versionBefore)
        {
            _outputLines.Clear();
            if (buffer == null)
            {
                return _outputLines;
            }

            int added = (int)(buffer.Version - versionBefore);
            if (added <= 0)
            {
                return _outputLines;
            }

            /*
                One consistent read: a background thread's log can land between
                the count and the entries, and a command run must not collect a
                window that never existed. `added` can exceed the live count
                when a run logged more than the buffer holds, so the start
                clamps the same way it did before.
             */
            int capacity = buffer.Capacity;
            if (_outputWindow.Length < capacity)
            {
                _outputWindow = new LogItem[Mathf.Max(capacity, MinimumOutputWindow)];
            }

            int logCount = buffer.CopyTo(_outputWindow);
            int first = Mathf.Max(0, logCount - added);
            for (int index = first; index < logCount; ++index)
            {
                LogItem log = _outputWindow[index];
                if (log.type == TerminalLogType.Input)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(log.message))
                {
                    _outputLines.Add(log.message);
                }
            }

            return _outputLines;
        }

        private void ShowOutput(List<string> lines)
        {
            const int MaxOutputLines = 8;

            using CachedStringBuilder.Scope builder = new(256);
            int shown = Mathf.Min(lines.Count, MaxOutputLines);
            for (int index = 0; index < shown; ++index)
            {
                if (0 < index)
                {
                    builder.Builder.Append('\n');
                }

                builder.Builder.Append(lines[index]);
            }

            int remaining = lines.Count - shown;
            if (0 < remaining)
            {
                builder.Builder.Append('\n');
                builder.Builder.Append("(+").Append(remaining).Append(" more lines)");
            }

            _feedback.style.display = DisplayStyle.None;
            _output.text = ClampOutputLength(builder.Builder.ToString(), MaxOutputCharacters);
            _output.style.display = DisplayStyle.Flex;
            ApplyOutputFont();
            _lastRunProducedOutput = true;
        }

        /*
            Drops the result rows without touching the run diagnostics: the
            executed-command cleanup after an output run must keep the output
            visible, while a new blank query clears everything.
         */
        private void CollapseResults()
        {
            ClearCompletionState();
            _recentMode = false;
            _matchNames.Clear();
            _selectionIndex = null;
            RefreshRows();
            UpdateSelectionVisual();
            UpdateResultsVisibility();
        }

        /*
            Post-run cleanup for an output-producing command: the executed
            command leaves the bar, the stale result rows collapse, and the
            output stays below. Enter with the cleared bar is a no-op.
         */
        private void ClearInput()
        {
            SetInputValue(string.Empty);
            _activeQuery = string.Empty;
            _lastObservedCaret = 0;
            _lastRawCursorIndex = _input != null ? _input.cursorIndex : -1;
            CollapseResults();
            RefreshSignature(string.Empty, 0);
            RefreshGhost(string.Empty, 0);
            RefreshValidation(string.Empty);
            RefreshHighlight(string.Empty);
            UpdateFooter();
        }

        private void ShowFeedback(string message, string unknownCommand)
        {
            /*
                A shell error quotes the token the developer typed (see
                CommandArgumentSpec's invalid-value message), so the bar needs
                the same normalization the log list gets - and the same length
                bound, because it shares this panel with _output and that panel
                has no scroller of its own. A pasted token lands in the message
                whole, so an unbounded error bar would push the bar off screen.
             */
            _failedRun = true;
            _inputContainer.AddToClassList(InputFailedClass);
            _ghost = null;
            _validationView?.Refresh(null, string.Empty, open: false);
            _output.style.display = DisplayStyle.None;
            _outputFont.Apply(null, null);
            _feedback.AddToClassList(ErrorFeedbackClass);
            _feedbackText = ClampOutputLength(LogTextSanitizer.Sanitize(message), MaxOutputCharacters);
            _feedbackUnknownCommand = string.IsNullOrEmpty(unknownCommand) ? null : LogTextSanitizer.Sanitize(unknownCommand);
            RenderFeedback();
            _feedback.style.display = DisplayStyle.Flex;
            RefreshHighlight(_input?.value ?? string.Empty);
            UpdateFooter();
        }

        private void ClearFeedback()
        {
            ClearFailure();
            _output.text = string.Empty;
            _output.style.display = DisplayStyle.None;
            _outputFont.Apply(null, null);
        }

        private void ClearFailure()
        {
            _failedRun = false;
            _inputContainer.RemoveFromClassList(InputFailedClass);
            _feedback.RemoveFromClassList(ErrorFeedbackClass);
            _feedbackText = null;
            _feedbackUnknownCommand = null;
            _feedbackMessage.text = string.Empty;
            _feedback.style.display = DisplayStyle.None;
        }

        /*
            The block follows the restore boards (#509): the message is
            ink-body from the stylesheet, and only the unknown command is ink.
            The message is rich text, so user text is escaped like the input
            line.
         */
        private void RenderFeedback()
        {
            string text = _feedbackText ?? string.Empty;
            string word = _feedbackUnknownCommand;
            int start = UnknownCommandFeedbackLead.Length;
            bool marked =
                _inkTag != null
                && !string.IsNullOrEmpty(word)
                && text.StartsWith(UnknownCommandFeedbackLead, StringComparison.Ordinal)
                && start + word.Length <= text.Length
                && string.CompareOrdinal(text, start, word, 0, word.Length) == 0;
            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(text.Length + 32);
            StringBuilder builder = scope.Builder;
            if (!marked)
            {
                TerminalRichText.AppendLiteral(builder, text, 0, text.Length);
                _feedbackMessage.text = builder.ToString();
                return;
            }

            int end = start + word.Length;
            TerminalRichText.AppendLiteral(builder, text, 0, start);
            builder.Append(_inkTag);
            TerminalRichText.AppendLiteral(builder, text, start, end);
            builder.Append("</color>");
            TerminalRichText.AppendLiteral(builder, text, end, text.Length);
            _feedbackMessage.text = builder.ToString();
        }

        private void RefreshRecent()
        {
            ClearCompletionState();
            CommandPaletteSearch.CollectRecent(Terminal.History, _recentScratch, _matchNames);
            if (_matchNames.Count == 0)
            {
                CollapseResults();
                return;
            }

            _recentMode = true;
            _selectionIndex = 0;
            RefreshRows();
            UpdateSelectionVisual();
            UpdateResultsVisibility();
        }

        private void RefreshSignature(string line, int caret)
        {
            if (_signature == null)
            {
                return;
            }

            CommandShell shell = Terminal.Shell;
            if (shell == null || string.IsNullOrWhiteSpace(line))
            {
                _signatureCard.Reset();
                _signature.style.display = DisplayStyle.None;
                return;
            }

            _tokenBuffer.Clear();
            CommandTokenizer.Tokenize(line, _tokenBuffer);
            CommandTokenizer.TryFindActiveToken(line, caret, _tokenBuffer, out int active, out _, out _, out _);
            _signatureCard.Populate(shell, _tokenBuffer, active, caret, out _, out _, out _);
            _signature.style.display = _signatureCard.Populated ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void RefreshGhost(string line, int caret)
        {
            _ghost = null;
            if (string.IsNullOrEmpty(line) || caret != line.Length || _recentMode || !TryGetSelected(out string selected))
            {
                return;
            }

            if (_completionMode)
            {
                int index = _selectionIndex ?? -1;
                if (index < 0 || _completions.Count <= index)
                {
                    return;
                }

                CommandCompletion completion = _completions[index];
                int rawStart = completion.Replacement?.Start ?? _completionContext.ReplacementStart;
                int rawLength = completion.Replacement?.Length ?? _completionContext.ReplacementLength;
                if (
                    CommandTokenizer.TryPrepareInsertion(
                        line,
                        completion.InsertionText,
                        rawStart,
                        rawLength,
                        _completionContext.IsQuoted,
                        out string insertion,
                        out int start,
                        out int length,
                        wholeToken: rawStart == _completionContext.ReplacementStart && rawLength == _completionContext.ReplacementLength
                    )
                    && start <= caret
                    && start + length == caret
                    && caret - start < insertion.Length
                    && line.AsSpan(start, caret - start).Equals(insertion.AsSpan(0, caret - start), StringComparison.Ordinal)
                )
                {
                    _ghost = insertion.Substring(caret - start);
                }

                return;
            }

            if (line.Length < selected.Length && selected.StartsWith(line, StringComparison.Ordinal))
            {
                _ghost = selected.Substring(line.Length);
            }
        }

        private void RefreshValidation(string line)
        {
            if (_validationView == null)
            {
                return;
            }

            if (_failedRun)
            {
                _validationView.Refresh(null, string.Empty, open: false);
                return;
            }

            _validationView.Refresh(Terminal.Shell, line, _isOpen);
        }

        private void RefreshHighlight(string line)
        {
            if (_inputHighlight == null || _input == null)
            {
                return;
            }

            string ghost = _input.selectIndex == _input.cursorIndex ? _ghost : null;
            _inputHighlight.Refresh(line, Terminal.Shell, InputOwnsFocus, ghost, _validationView?.UnclosedQuote);
        }

        private void UpdateFooter()
        {
            if (_footer == null)
            {
                return;
            }

            string hint = _footerKeys.Format(KeyBindings, _matchNames.Count, !string.IsNullOrEmpty(_ghost), _failedRun);
            if (!string.Equals(hint, _footerHint, StringComparison.Ordinal))
            {
                _footerHint = hint;
                _footer.style.display = string.IsNullOrEmpty(hint) ? DisplayStyle.None : DisplayStyle.Flex;
                FitFooter();
            }
        }

        private void OnFooterGeometryChanged(GeometryChangedEvent evt)
        {
            if (_footer != null && _footerHint != null)
            {
                FitFooter();
            }
        }

        private void FitFooter()
        {
            // Measure only on a layout or hint change. Keep a key and its action on the same line.
            float available = _footer.contentRect.width;
            if (!(0f < available) || FitsFooterLine(_footerHint, available))
            {
                _footer.text = _footerHint;
                return;
            }

            const string Run = CommandPaletteSearch.EmptyFooterText;
            const string WordAndRun = "→ accept word · " + Run;
            _footer.text = _footerHint switch
            {
                CommandPaletteSearch.SingleRowFooterText => "Tab accept\n" + Run,
                CommandPaletteSearch.SingleRowGhostFooterText => "Tab accept · → accept word\n" + Run,
                CommandPaletteSearch.MultiRowFooterText => "↑↓ select · Tab accept\n" + Run,
                CommandPaletteSearch.MultiRowGhostFooterText => FitsFooterLine(WordAndRun, available)
                    ? "↑↓ select · Tab accept\n" + WordAndRun
                    : "↑↓ select · Tab accept\n→ accept word\n" + Run,
                _ => WrapFooter(available),
            };
        }

        private string WrapFooter(float available)
        {
            // A custom chord may be wider than the default. Break only between actions.
            const string separator = " · ";
            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(_footerHint.Length);
            StringBuilder result = scope.Builder;
            string line = string.Empty;
            int start = 0;
            while (start < _footerHint.Length)
            {
                int end = _footerHint.IndexOf(separator, start, StringComparison.Ordinal);
                string part = end < 0 ? _footerHint[start..] : _footerHint[start..end];
                string candidate = line.Length == 0 ? part : string.Concat(line, separator, part);
                if (0 < line.Length && !FitsFooterLine(candidate, available))
                {
                    result.Append(line).Append('\n');
                    line = part;
                }
                else
                {
                    line = candidate;
                }

                if (end < 0)
                {
                    break;
                }
                start = end + separator.Length;
            }
            return result.Append(line).ToString();
        }

        private bool FitsFooterLine(string text, float width)
        {
            Vector2 size = _footer.MeasureTextSize(text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            return size.x <= width;
        }

        private bool TryAcceptGhostWord()
        {
            if (_input == null || string.IsNullOrEmpty(_ghost) || _input.selectIndex != _input.cursorIndex)
            {
                return false;
            }

            string line = _input.value ?? string.Empty;
            int caret = _pendingCaretIndex ?? TextFieldSelection.ReadCaret(_input);
            if (caret != line.Length)
            {
                return false;
            }

            int end = 0;
            while (end < _ghost.Length && char.IsWhiteSpace(_ghost[end]))
            {
                ++end;
            }

            while (end < _ghost.Length && !char.IsWhiteSpace(_ghost[end]))
            {
                ++end;
            }

            if (end <= 0)
            {
                return false;
            }

            string nextLine = line + _ghost.Substring(0, end);
            int nextCaret = nextLine.Length;
            _input.SetValueWithoutNotify(nextLine);
            QueueCaret(nextCaret);
            _inputUndo.Observe(nextLine, nextCaret);
            RefreshQuery(nextLine, nextCaret);
            FocusInput();
            return true;
        }

        private bool TryAcceptValidationFix()
        {
            if (_validationView == null || _input == null || !_validationView.TryBuildFix(_input.value ?? string.Empty, out string fixedLine, out int caret))
            {
                return false;
            }

            _input.SetValueWithoutNotify(fixedLine);
            QueueCaret(caret);
            _inputUndo.Observe(fixedLine, caret);
            RefreshQuery(fixedLine, caret);
            FocusInput();
            return true;
        }

        private void OnAcceptValidationSuggestion()
        {
            TryAcceptValidationFix();
        }

        private void OnCustomStyleResolved(CustomStyleResolvedEvent evt)
        {
            Color? ink =
                evt.customStyle.TryGetValue(InkProperty, out Color dxInk) ? dxInk
                : evt.customStyle.TryGetValue(LegacyInkProperty, out Color legacyInk) ? legacyInk
                : (Color?)null;
            if (_inkColor != ink)
            {
                _inkColor = ink;
                _inkTag = ink.HasValue ? $"<color=#{ColorUtility.ToHtmlStringRGBA(ink.Value)}>" : null;
                if (_feedbackText != null)
                {
                    RenderFeedback();
                }
            }

            Color? color = evt.customStyle.TryGetValue(AccentSoftProperty, out Color resolved) ? resolved : (Color?)null;
            if (_matchColor == color)
            {
                return;
            }

            _matchColor = color;
            _matchTag = color.HasValue ? "<color=#" + ColorUtility.ToHtmlStringRGBA(color.Value) + "><u>" : "<u>";
            _matchEnd = color.HasValue ? "</u></color>" : "</u>";
            if (0 < _matchNames.Count)
            {
                RefreshRows();
            }
        }

        private void OnRootGeometryChanged(GeometryChangedEvent evt)
        {
            float rootWidth = evt.newRect.width;
            bool narrow = 0f < rootWidth && rootWidth < NarrowViewportWidth;
            if (_isNarrow == narrow)
            {
                return;
            }

            _isNarrow = narrow;
            _paletteRoot.EnableInClassList(NarrowRootClass, _isNarrow);
            ApplyLayoutMetrics();
        }

        private string FormatRowName(string rawName, string query)
        {
            string safe = LogTextSanitizer.Sanitize(rawName ?? string.Empty);
            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(safe.Length + 32);
            TerminalCompletionView.AppendHighlightedMatch(scope.Builder, safe, query, _matchTag, _matchEnd);
            return scope.Builder.ToString();
        }
    }
}
