namespace DxTerminalScreenTrial
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.IO;
    using UnityEngine;
    using UnityEngine.InputSystem;
    using UnityEngine.Rendering;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Backend;
    using WallstopStudios.DxCommandTerminal.Themes;
    using WallstopStudios.DxCommandTerminal.UI;

    [DefaultExecutionOrder(31000)]
    public sealed class ScreenTrial : MonoBehaviour
    {
        private const string Message = "open MARKER only";
        private const string ErrorLine = "marker failed";
        private const string Trace = "  at Game.Start () (at Assets/S.cs:1)";
        private const string Expected = "MARKER";
        private const string Sentinel = "DxTerminal screen trial";
        private const string SymbolSample = "Bot 🤖 🔒";
        public TerminalUI terminal;
        public TerminalFontPack symbolPack;
        public Font symbolFont;
        private readonly Evidence _report = new();
        private Mouse _mouse;
        private int _event;
        private const string KeyboardKey = "DxTerminal.ScreenTrial.Keyboard";
        private bool _simulateInset;

        [Serializable]
        private sealed class Request
        {
            public int id;
            public string action;
            public int x;
            public int y;
            public bool down;
        }

        private VisualElement _root;
        private PanelSettings _settings;
        private string _directory;
        private string _clipboard;

        [Serializable]
        private sealed class Evidence
        {
            public string version;
            public string platform;
            public string graphics;
            public string token;
            public int width;
            public int height;
            public int presses;
            public int releases;
            public int panelPresses;
            public int panelReleases;
            public int keys;
            public int characterEvents;
            public bool batchMode;
            public bool focus;
            public bool nativeMouse;
            public bool nativeKeyboard;
            public bool drag;
            public bool range;
            public bool line;
            public bool trace;
            public bool filters;
            public bool search;
            public bool resized;
            public bool navigated;
            public bool cut;
            public bool clearedField;
            public bool copiedQuery;
            public bool commandEcho;
            public bool commandReply;
            public string replyType;
            public string replyText;
            public string preloadedCaption;
            public int preloadedRows;
            public int restoredRows;
            public int restoredEntries;
            public bool pasted;
            public bool narrow;
            public bool chosen;
            public bool ime;
            public bool unicodeKey;
            public bool highlightedBefore;
            public bool highlightRestored;
            public bool nativeVisible;
            public bool composing;
            public int selectionStart;
            public int selectionEnd;
            public string selectedDraft;
            public string focusBefore;
            public string focusAfter;
            public string selectEvent;
            public string selectAtKey;
            public string before;
            public string preedit;
            public string committed;
            public string initialMode;
            public string composingMode;
            public int ordinaryCharacterEvents;
            public float choiceHeight;
            public bool seeded;
            public bool restored;
            public bool keyBar;
            public bool cornerAbsent;
            public int keyFrames;
            public int keyPresses;
            public string keyClicks = string.Empty;
            public float keyTop;
            public float keyBottom;
            public float keyWidth;
            public float keyHeight;
            public string previous;
            public string next;
            public string accepted;
            public bool escapeClosed;
            public bool symbolsReady;
            public int symbolStart;
            public int symbolEnd;
            public string symbolCopy;
            public bool passed;
            public string phase;
            public string failure = string.Empty;
        }

        private static void Check(bool okay, string message)
        {
            if (!okay)
            {
                throw new InvalidOperationException(message);
            }
        }

        // A text field can capture the pointer and receive the up event directly.
        // Verify both physical transitions independently of the panel event path.
        private void Update()
        {
            if (_mouse == null)
            {
                return;
            }
            if (_mouse.leftButton.wasPressedThisFrame)
            {
                ++_report.presses;
            }
            if (_mouse.leftButton.wasReleasedThisFrame)
            {
                ++_report.releases;
            }
        }

        private IEnumerator Start()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = 60;
            string[] args = Environment.GetCommandLineArgs();
            _directory = args[Array.IndexOf(args, "-dxScreen") + 1];
            _report.token = args[Array.IndexOf(args, "-dxToken") + 1];
            _report.version = Application.unityVersion;
            _report.platform = Application.platform.ToString();
            _report.graphics = SystemInfo.graphicsDeviceType.ToString();
            _report.width = Screen.width;
            _report.height = Screen.height;
            _report.batchMode = Application.isBatchMode;
            _report.phase = "boot";
            Save();
            _clipboard = GUIUtility.systemCopyBuffer;
            _report.seeded = string.Equals(_clipboard, "dx-" + _report.token, StringComparison.Ordinal);
            Stack<IEnumerator> tasks = new();
            tasks.Push(Exercise());
            try
            {
                while (0 < tasks.Count)
                {
                    object current;
                    try
                    {
                        IEnumerator task = tasks.Peek();
                        if (!task.MoveNext())
                        {
                            tasks.Pop();
                            continue;
                        }
                        current = task.Current;
                    }
                    catch (Exception exception)
                    {
                        _report.failure = exception.ToString();
                        break;
                    }
                    if (current is IEnumerator nested)
                    {
                        tasks.Push(nested);
                    }
                    else
                    {
                        yield return current;
                    }
                }
            }
            finally
            {
                RestoreClipboard();
                _report.restored = string.Equals(_clipboard, GUIUtility.systemCopyBuffer, StringComparison.Ordinal);
                _report.passed =
                    string.IsNullOrEmpty(_report.failure)
                    && _report.focus
                    && _report.nativeMouse
                    && _report.nativeKeyboard
                    && _report.drag
                    && _report.range
                    && _report.line
                    && _report.trace
                    && _report.filters
                    && _report.search
                    && _report.resized
                    && _report.navigated
                    && _report.cut
                    && _report.pasted
                    && _report.narrow
                    && _report.chosen
                    && (Application.platform == RuntimePlatform.WindowsPlayer ? _report.unicodeKey : _report.ime)
                    && _report.keyBar
                    && _report.cornerAbsent
                    && _report.symbolsReady
                    && _report.seeded
                    && _report.restored
                    && _report.presses == _report.releases
                    && _report.panelPresses == _report.presses
                    && _report.panelReleases <= _report.releases;
                Save();
                Application.Quit(_report.passed ? 0 : 2);
            }
        }

        private void RestoreClipboard()
        {
            string value = GUIUtility.systemCopyBuffer;
            if (
                string.Equals(value, Sentinel, StringComparison.Ordinal)
                || string.Equals(value, SymbolSample, StringComparison.Ordinal)
                || string.Equals(value, Expected, StringComparison.Ordinal)
                || string.Equals(value, "marker", StringComparison.Ordinal)
                || string.Equals(value, ErrorLine, StringComparison.Ordinal)
                || string.Equals(value, ErrorLine + Environment.NewLine + Trace, StringComparison.Ordinal)
            )
            {
                GUIUtility.systemCopyBuffer = _clipboard;
            }
        }

        private void Save()
        {
            File.WriteAllText(Path.Combine(_directory, "screen.json"), JsonUtility.ToJson(_report, true));
        }

        private static IEnumerator Frames(int count = 4)
        {
            for (int i = 0; i < count; ++i)
            {
                yield return null;
            }
        }

        private IEnumerator Exercise()
        {
            Check(!Application.isEditor && !Debug.isDebugBuild, "Expected release player");
            Check(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "The player needs a renderer");
            Check(terminal != null && terminal.isActiveAndEnabled, "The built terminal is inactive");
            _report.preloadedCaption = terminal.runButtonText;
            _report.preloadedRows = terminal.watchesHudMaxRows;
            Check(_report.preloadedCaption == "Execute from preload" && _report.preloadedRows == 7, "The player lost its project settings");
            UIDocument document = terminal.GetComponent<UIDocument>();
            _settings = document.panelSettings;
            Check(_settings != null && _settings.targetTexture == null, "The menu terminal must render to the game screen");
            _root = document.rootVisualElement;
            yield return Desktop("focus");
            yield return Frames(10);
            _mouse = Mouse.current;
            _report.nativeMouse = _mouse != null && _mouse.native;
            _report.nativeKeyboard = Keyboard.current != null && Keyboard.current.native;
            Check(_report.nativeMouse && _report.nativeKeyboard, "The player needs both native devices");
            Check(Application.isFocused && !Application.isBatchMode, "A focused desktop is required");
            _root.RegisterCallback<PointerDownEvent>(
                evt =>
                {
                    if (_simulateInset)
                    {
                        Debug.Log($"DXT-KEY down={evt.target} position={evt.position} modifiers={evt.modifiers}");
                    }
                    ++_report.panelPresses;
                },
                TrickleDown.TrickleDown
            );
            _root.RegisterCallback<PointerUpEvent>(
                evt =>
                {
                    if (_simulateInset)
                    {
                        Debug.Log($"DXT-KEY up={evt.target} position={evt.position} modifiers={evt.modifiers}");
                    }
                    ++_report.panelReleases;
                },
                TrickleDown.TrickleDown
            );
            _root.RegisterCallback<KeyDownEvent>(CountKey, TrickleDown.TrickleDown);
            _root.RegisterCallback<KeyUpEvent>(
                evt =>
                {
                    Debug.Log($"DXT-KEY release={evt.keyCode} modifiers={evt.modifiers}");
                },
                TrickleDown.TrickleDown
            );
            terminal.SetMotionPreset(TerminalMotionPreset.Off);
            terminal.SetCursorBlinkPaused(true);
            terminal.maxHeight = 1f;
            terminal.SetState(TerminalState.OpenFull);
            yield return Frames();
            _report.focus = Application.isFocused;
            _report.phase = "initial";
            Save();
            _settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            _settings.scale = Mathf.Min(Screen.width / 1240f, Screen.height / 660f);
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog(Message, string.Empty, TerminalLogType.Message);
            Terminal.Buffer.HandleLog("repeat", string.Empty, TerminalLogType.Warning);
            Terminal.Buffer.HandleLog("repeat", string.Empty, TerminalLogType.Warning);
            Terminal.Buffer.HandleLog(ErrorLine, Trace, TerminalLogType.Error);
            yield return Frames(10);
            yield return Capture("initial");
            _report.phase = "selection";
            yield return SelectText();
            _report.phase = "error";
            yield return CopyError();
            _report.phase = "filters";
            yield return Filter();
            _report.phase = "search";
            yield return Search();
            _report.phase = "narrow";
            yield return Narrow();
            _report.phase = "choices";
            yield return PickChoice();
            _report.phase = "ime";
            _report.ordinaryCharacterEvents = _report.characterEvents;
            yield return ComposeText();
            _report.phase = "keys";
            yield return PressTouchKeys();
            _report.phase = "symbols";
            yield return CopySymbols();
            _report.phase = "done";
        }

        private void LateUpdate()
        {
            if (_simulateInset && !terminal.IsClosed)
            {
                ++_report.keyFrames;
            }
        }

        private IEnumerator PressTouchKeys()
        {
            TextField input = _root.Q<TextField>("CommandInput");
            Check(Terminal.History.Push("spawn goblin", true, true), "Could not seed history");
            int presses = _report.presses;
            AppDomain.CurrentDomain.SetData(KeyboardKey, new Rect(0f, 0f, Screen.width, 180f));
            _simulateInset = true;
            yield return Frames(12);
            Check(_report.keyFrames >= 8 && _simulateInset, "No keyboard layout frames");
            VisualElement bar = _root.Q("TerminalTouchKeys");
            Check(bar != null && bar.childCount == 4, "Missing touch keys");
            _report.keyTop = bar.worldBound.yMin;
            _report.keyBottom = bar.worldBound.yMax;
            _report.keyWidth = float.MaxValue;
            _report.keyHeight = float.MaxValue;
            foreach (VisualElement key in bar.Children())
            {
                string label = key.name;
                ((Button)key).clicked += () =>
                {
                    _report.keyClicks += label + "|";
                    Debug.Log($"DXT-KEY callback={label} input={input.value}");
                };
                _report.keyWidth = Mathf.Min(_report.keyWidth, key.worldBound.width);
                _report.keyHeight = Mathf.Min(_report.keyHeight, key.worldBound.height);
                VisualElement picked = key.panel.Pick(key.worldBound.center);
                Check(picked == key || (picked != null && key.Contains(picked)), $"Unreachable {key.name}");
            }
            Check(_report.keyWidth >= 43.99f && _report.keyHeight >= 43.99f, "Small touch key");
            Check(_report.keyTop >= 0 && _report.keyBottom <= Screen.height - 180 + 1, "Key row behind the simulated inset");
            yield return Capture("keys");
            yield return Click(bar.Q<Button>("Previous command"));
            _report.previous = input.value;
            Debug.Log($"DXT-KEY previous={input.value} received={_report.keyClicks}");
            Check(_report.previous == "spawn goblin", "Previous missed the history entry");
            yield return Click(bar.Q<Button>("Next command"));
            _report.next = input.value;
            Check(_report.next == string.Empty, "Next missed the empty prompt");
            yield return Click(input.Q("unity-text-input"));
            yield return Desktop("prefix");
            yield return Frames(12);
            Check(input.value == "spawn go", "Second prefix missed the prompt");
            yield return Desktop("down");
            yield return Frames(12);
            yield return Capture("keys-selected");
            yield return Click(bar.Q<Button>("Complete command"));
            _report.accepted = input.value;
            Check(_report.accepted == "spawn golem", "Touch Tab missed the second choice");
            yield return Capture("keys-accepted");
            yield return Click(bar.Q<Button>("Close terminal"));
            _simulateInset = false;
            AppDomain.CurrentDomain.SetData(KeyboardKey, null);
            _report.escapeClosed = terminal.IsClosed;
            _report.keyPresses = _report.presses - presses;
            Check(_report.escapeClosed && _report.keyPresses == 5, "Touch Esc did not close the terminal");
            yield return Frames(8);
            foreach (UIDocument document in FindObjectsByType<UIDocument>())
            {
                Check(document.rootVisualElement?.Q<Button>("TerminalOpen") == null, "Unexpected corner button in a release build");
            }
            _report.cornerAbsent = true;
            Check(_report.keyClicks == "Previous command|Next command|Complete command|Close terminal|", "Missing touch button callbacks");
            _report.keyBar = true;
        }

        private IEnumerator CopySymbols()
        {
            VisualElement panel = _root.Q("TerminalRoot");
            panel.style.width = StyleKeyword.Null;
            _settings.scale = 1f;
            terminal.SetState(TerminalState.OpenFull);
            yield return Frames(10);
            _root.Q<TextField>("LogSearchInput").value = string.Empty;
            terminal.SetTextSize(TerminalTextSize.Large);
            System.Reflection.FieldInfo slot = typeof(TerminalUI).GetField("_fontPack", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Check(slot != null && symbolPack != null && symbolFont != null, "Missing symbol font slot");
            slot.SetValue(terminal, symbolPack);
            terminal.SetFont(symbolPack.Fonts[0]);
            yield return Frames();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog(SymbolSample, string.Empty, TerminalLogType.Message);
            yield return Frames(15);
            TextField field = _root.Q(className: "terminal-log-row--message")?.Q<TextField>();
            Check(field != null && string.Equals(field.value, SymbolSample, StringComparison.Ordinal), "Missing symbol log row");
            UnityEngine.TextCore.Text.FontAsset face = field.style.unityFontDefinition.value.fontAsset;
            Check(face != null && face.sourceFontFile == symbolPack.Fonts[0] && face.fallbackFontAssetTable.Count == 1, "Missing private font chain");
            UnityEngine.TextCore.Text.FontAsset symbols = face.fallbackFontAssetTable[0];
            Check(symbols != null && symbols.sourceFontFile == symbolFont && symbols.HasCharacter(0x1F916) && symbols.HasCharacter(0x1F512), "Missing robot or lock");
            VisualElement input = field.Q("unity-text-input");
            TextElement text = input.Q<TextElement>(className: "unity-text-element") ?? input as TextElement;
            Check(text != null && text.resolvedStyle.unityTextGenerator == TextGeneratorType.Standard, "Expected Standard text");
            _report.symbolsReady = true;
            yield return Capture("symbols");
            GUIUtility.systemCopyBuffer = Sentinel;
            yield return Click(input);
            yield return Desktop("select");
            yield return Frames();
            _report.symbolStart = Math.Min(field.cursorIndex, field.selectIndex);
            _report.symbolEnd = Math.Max(field.cursorIndex, field.selectIndex);
            Check(_report.symbolStart == 0 && _report.symbolEnd == 7, "Incomplete selection in Standard text");
            yield return Capture("symbols-selected");
            yield return Desktop("copy");
            yield return Frames();
            yield return Desktop("symbols");
            _report.symbolCopy = GUIUtility.systemCopyBuffer;
            Check(string.Equals(_report.symbolCopy, SymbolSample, StringComparison.Ordinal), "The copy omitted part of a symbol");
        }

        private IEnumerator ComposeText()
        {
            TextField command = _root.Q<TextField>("CommandInput");
            VisualElement text = command.Q("unity-text-input");
            Label highlight = command.Q<Label>("CommandInputHighlight");
            Check(highlight != null, "No highlighted command layer");
            yield return Click(text);
            _report.focusBefore = DescribeSelection(command);
            yield return Desktop("select");
            yield return Frames();
            _report.focusAfter = DescribeSelection(command);
            _report.selectionStart = Math.Min(command.cursorIndex, command.selectIndex);
            _report.selectionEnd = Math.Max(command.cursorIndex, command.selectIndex);
            _report.selectedDraft = command.value;
            Save();
            Check(
                string.Equals(_report.selectedDraft, "spawn golem", StringComparison.Ordinal)
                    && _report.selectionStart == 0
                    && _report.selectionEnd == _report.selectedDraft.Length,
                "Native select-all missed the completed command"
            );
            yield return Desktop("replace");
            yield return Frames(12);
            _report.initialMode = Input.imeCompositionMode.ToString();
            _report.before = command.value;
            _report.highlightedBefore = highlight.resolvedStyle.display == DisplayStyle.Flex && 0f < highlight.worldBound.width;
            yield return Capture("input");
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                yield return Desktop("unicode");
            }
            else
            {
                yield return Desktop("preedit");
                yield return Frames(12);
                _report.preedit = Input.compositionString ?? string.Empty;
                _report.composingMode = Input.imeCompositionMode.ToString();
                _report.composing = !string.IsNullOrEmpty(_report.preedit) && highlight.resolvedStyle.display == DisplayStyle.None;
                _report.nativeVisible = 0.1f < highlight.parent.resolvedStyle.color.a;
                yield return Capture("preedit");
                yield return Desktop("commit");
            }
            yield return Frames(12);
            _report.committed = command.value;
            _report.highlightRestored = string.IsNullOrEmpty(Input.compositionString) && highlight.resolvedStyle.display == DisplayStyle.Flex && 0f < highlight.worldBound.width;
            yield return Capture("committed");
            Save();
            Check(_report.highlightedBefore && string.Equals(_report.before, "echo t", StringComparison.Ordinal), "No typed draft");
            Check(
                _report.highlightRestored && string.Equals(_report.committed, "echo t\u00e9", StringComparison.Ordinal),
                "The IME result or the restored highlight did not match"
            );
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                _report.unicodeKey = true;
            }
            else
            {
                Check(_report.composing && _report.nativeVisible, "No native preedit or the rich layer covered it");
                _report.ime = true;
            }
        }

        private IEnumerator PickChoice()
        {
            _settings.scale = 1f;
            VisualElement panel = _root.Q("TerminalRoot");
            panel.style.width = 390;
            terminal.maxHeight = 1f;
            terminal.SetState(TerminalState.OpenFull);
            terminal.SetTextSize(TerminalTextSize.Medium);
            Check(
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("spawn", "Spawn an enemy")
                        .Arg<string>("prefab", spec =>
                        {
                            return spec.Required().Choices("goblin", "ghoul", "golem").Describe("Enemy prefab");
                        })
                        .Arg<int>("count", spec =>
                        {
                            return spec.Range(1, 50).Default(1);
                        })
                        .Handler((_, _) => { }),
                    out _
                ),
                "Unable to add the choice example"
            );
            yield return Frames(12);
            TextField command = panel.Q<TextField>("CommandInput");
            Check(panel.ClassListContains("terminal-root--narrow"), "Missing touch layout");
            Check(string.IsNullOrEmpty(command.value), "The new command line was not empty");
            yield return Click(command.Q("unity-text-input"));
            yield return Desktop("prefix");
            yield return Frames(12);
            yield return Capture("choices");
            Check(string.Equals(command.value, "spawn go", StringComparison.Ordinal), "The native prefix did not reach the draft");
            ListView list = panel.Q<ListView>("AutoCompletePopup");
            Check(list.itemsSource.Count == 2, "Unexpected number of matches for go");
            VisualElement second = null;
            foreach (VisualElement row in list.Query(className: "completion-row").ToList())
            {
                if (row.userData is int index && index == 1)
                {
                    second = row;
                    break;
                }
            }
            Check(second != null, "The second match did not render");
            Rect bounds = second.worldBound;
            _report.choiceHeight = bounds.height;
            Check(43.99f <= bounds.width && 43.99f <= bounds.height, "Small completion target");
            Check(list.Q<ScrollView>().contentViewport.worldBound.Contains(bounds.center), "Second match outside the viewport");
            yield return Click(second);
            yield return Frames();
            yield return Capture("chosen");
            _report.chosen = string.Equals(command.value, "spawn golem", StringComparison.Ordinal);
            Check(_report.chosen, "Clicking the second row did not select golem");
        }

        private static string DescribeSelection(TextField command)
        {
            VisualElement focused = command.panel?.focusController?.focusedElement as VisualElement;
            return $"{focused?.GetType().Name} [{focused?.name}] {command.cursorIndex} to {command.selectIndex}";
        }

        private void CountKey(KeyDownEvent evt)
        {
            if (evt.ctrlKey && evt.keyCode == KeyCode.A && string.Equals(_report.phase, "ime", StringComparison.Ordinal))
            {
                VisualElement target = evt.target as VisualElement;
                _report.selectEvent = $"{target?.GetType().Name} [{target?.name}]";
                _report.selectAtKey = DescribeSelection(_root.Q<TextField>("CommandInput"));
            }

            if (evt.ctrlKey && evt.keyCode == KeyCode.C)
            {
                ++_report.keys;
            }
            if (evt.character != '\0' && !evt.ctrlKey)
            {
                ++_report.characterEvents;
            }
        }

        private IEnumerator SelectText()
        {
            TextField field = _root.Q(className: "terminal-log-row--message").Q<TextField>();
            Check(string.Equals(field.value, Message, StringComparison.Ordinal), "Unexpected first row");
            VisualElement input = field.Q("unity-text-input");
            TextElement text = input.Q<TextElement>(className: "unity-text-element") ?? input as TextElement;
            float Prefix(string prefix)
            {
                return text.MeasureTextSize(prefix, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
            }
            Vector2 origin = text.LocalToWorld(new Vector2(text.contentRect.xMin, text.contentRect.center.y));
            Vector2 start = origin + new Vector2(Prefix("open "), 0);
            Vector2 finish = origin + new Vector2(Prefix("open MARKER"), 0);
            yield return MouseAt(start, false);
            yield return MouseAt(start, true);
            for (int step = 1; step <= 8; ++step)
            {
                yield return MouseAt(Vector2.Lerp(start, finish, step / 8f), true);
            }
            yield return MouseAt(finish, false);
            int first = Math.Min(field.cursorIndex, field.selectIndex);
            int length = Math.Abs(field.cursorIndex - field.selectIndex);
            _report.drag = first == 5 && length == Expected.Length && _report.presses == 1 && _report.releases == 1 && _report.panelPresses == 1;
            yield return Capture("selection");
            Check(_report.drag, $"Selected {length} at {first} after {_report.presses} presses, {_report.releases} releases and {_report.panelPresses} panel presses");
            GUIUtility.systemCopyBuffer = Sentinel;
            yield return Desktop("copy");
            yield return Frames();
            yield return Desktop("range");
            _report.range = _report.keys == 1 && string.Equals(GUIUtility.systemCopyBuffer, Expected, StringComparison.Ordinal);
            RestoreClipboard();
            Save();
        }

        private IEnumerator CopyError()
        {
            VisualElement row = _root.Q(className: "terminal-log-row--error");
            yield return Click(row.Q<TextField>());
            Check(row.ClassListContains("terminal-log-row--expanded"), "Error did not expand");
            yield return Capture("expanded");
            GUIUtility.systemCopyBuffer = Sentinel;
            yield return Click(row.Q<Button>("TerminalLogCopyLine"));
            yield return Desktop("line");
            _report.line = string.Equals(GUIUtility.systemCopyBuffer, ErrorLine, StringComparison.Ordinal);
            yield return Click(row.Q<Button>("TerminalLogCopyTrace"));
            yield return Desktop("trace");
            _report.trace = string.Equals(GUIUtility.systemCopyBuffer, ErrorLine + Environment.NewLine + Trace, StringComparison.Ordinal);
            RestoreClipboard();
            Save();
        }

        private IEnumerator Filter()
        {
            VisualElement rows = _root.Q<ScrollView>("LogScrollView").contentContainer;
            Check(rows.childCount == 4 && rows[0].Q<Label>("TerminalLogTime").text.Length == 12, "Rows or timestamps missing");
            Check(string.Equals(rows[1].Q<Label>("TerminalLogGlyph").text, "▲", StringComparison.Ordinal), "Warning glyph missing");
            yield return Click(_root.Q<Button>("LogCollapse"));
            Check(rows.childCount == 3 && string.Equals(rows[1].Q<Label>("TerminalLogBadge").text, "×2", StringComparison.Ordinal), "Collapse lost the count");
            Button messages = _root.Q<Button>("LogMessages");
            yield return Click(messages);
            _report.filters = rows.childCount == 2 && messages.Q(className: "terminal-type-chip__strike").resolvedStyle.display == DisplayStyle.Flex;
            yield return Capture("filters");
            yield return Click(messages);
            yield return Click(_root.Q<Button>("LogCollapse"));
            Check(rows.childCount == 4, "Restoring the controls did not restore the log");
        }

        private IEnumerator Search()
        {
            TextField search = _root.Q<TextField>("LogSearchInput");
            yield return Click(search.Q("unity-text-input"));
            yield return Desktop("marker");
            yield return Frames();
            VisualElement content = _root.Q<ScrollView>("LogScrollView").contentContainer;
            if (!string.Equals(search.value, "marker", StringComparison.Ordinal) || content.childCount != 2)
            {
                yield return Capture("search-failure");
                yield break;
            }
            string count = _root.Q<Label>("LogSearchCount").text;
            bool first =
                content[0].ClassListContains("terminal-log-row--current-match")
                && content[0].Q<Label>("LogSyntaxHighlight").text.Contains(">MARKER</color></mark>")
                && content[1].Q<Label>("LogSyntaxHighlight").text.Contains(">marker</color></mark>");
            yield return Click(_root.Q<Button>("LogSearchNext"));
            bool next = content[1].ClassListContains("terminal-log-row--current-match");
            yield return Capture("matches");
            yield return Click(_root.Q<Button>("LogSearchClear"));
            Check(content.childCount == 4, "Search clear failed");
            Terminal.Log(TerminalLogType.Input, "find marker");
            Terminal.Shell.RunCommand("find marker");
            yield return Frames();
            _report.search =
                _report.characterEvents == 6 && first && next && content.childCount == 2 && string.Equals(_root.Q<Label>("LogSearchCount").text, count, StringComparison.Ordinal);
        }

        private IEnumerator Narrow()
        {
            _settings.scale = Screen.width / 390f;
            terminal.maxHeight = .7f;
            terminal.SetState(TerminalState.OpenSmall);
            yield return Frames(10);
            VisualElement root = _root.Q("TerminalRoot");
            float bottom = (Screen.height - Screen.safeArea.yMin) / _settings.scale;
            bool aligned = root.ClassListContains("terminal-root--narrow") && root.ClassListContains("terminal-root--bottom") && Mathf.Abs(root.worldBound.yMax - bottom) <= 2f;
            int buttons = 0;
            foreach (Button key in root.Q("TerminalHeader").Query<Button>().ToList())
            {
                if (0f < key.layout.width && 0f < key.layout.height)
                {
                    ++buttons;
                    Check(43.99f <= key.layout.width && 43.99f <= key.layout.height, $"Small {key.name} at {key.worldBound}");
                }
            }
            ScrollView view = _root.Q<ScrollView>("LogScrollView");
            _report.resized = VisibleMatch(view, 0, Message);
            yield return Capture("narrow");
            yield return Click(_root.Q<Button>("LogSearchNext"));
            bool second = VisibleMatch(view, 1, ErrorLine);
            yield return Capture("next");
            yield return Click(_root.Q<Button>("LogSearchPrevious"));
            _report.navigated = second && VisibleMatch(view, 0, Message);

            _report.phase = "clipboard";
            TextField field = _root.Q<TextField>("LogSearchInput");
            yield return Click(field.Q("unity-text-input"));
            yield return Desktop("select");
            yield return Frames();
            Check(Math.Abs(field.cursorIndex - field.selectIndex) == 6, "Native select-all missed the search term");
            yield return Desktop("cut");
            yield return Frames();
            // The unfiltered log includes the command and the count reply.
            LogItem[] restored = new LogItem[8];
            _report.clearedField = string.IsNullOrEmpty(field.value);
            _report.copiedQuery = string.Equals(GUIUtility.systemCopyBuffer, "marker", StringComparison.Ordinal);
            _report.restoredRows = view.contentContainer.childCount;
            _report.restoredEntries = Terminal.Buffer.CopyTo(restored);
            _report.commandEcho = restored[4].type == TerminalLogType.Input && string.Equals(restored[4].message, "find marker", StringComparison.Ordinal);
            _report.replyType = restored[5].type.ToString();
            _report.replyText = restored[5].message;
            _report.commandReply = restored[5].type == TerminalLogType.ShellMessage && string.Equals(restored[5].message, "Showing 2 of 4 log lines.", StringComparison.Ordinal);
            _report.cut =
                _report.clearedField && _report.copiedQuery && view.contentContainer.childCount == 6 && _report.restoredEntries == 6 && _report.commandEcho && _report.commandReply;
            yield return Capture("cut");
            yield return Desktop("clipboard");
            yield return Desktop("paste");
            yield return Frames(10);
            _report.pasted = string.Equals(field.value, "marker", StringComparison.Ordinal) && view.contentContainer.childCount == 2 && VisibleMatch(view, 0, Message);
            yield return Capture("pasted");
            yield return Click(_root.Q<Button>("TerminalCloseButton"));
            _report.narrow = aligned && 0 < buttons && terminal.IsClosed;
        }

        private static bool VisibleMatch(ScrollView view, int index, string expected)
        {
            VisualElement row = view.contentContainer[index];
            TextField text = row.Q<TextField>();
            Rect viewport = view.contentViewport.worldBound;
            Rect bounds = text.worldBound;
            return row.ClassListContains("terminal-log-row--current-match")
                && string.Equals(text.value, expected, StringComparison.Ordinal)
                && 0f < bounds.height
                && viewport.Overlaps(bounds)
                && viewport.yMin - 1f <= bounds.center.y
                && bounds.center.y <= viewport.yMax + 1f;
        }

        private IEnumerator Click(VisualElement control)
        {
            Vector2 point = control.worldBound.center;
            yield return MouseAt(point, false);
            yield return MouseAt(point, true);
            yield return MouseAt(point, false);
            yield return Frames();
        }

        private IEnumerator MouseAt(Vector2 point, bool down)
        {
            Rect viewport = _root.panel.visualTree.worldBound;
            Vector2 screen = new(point.x * Screen.width / viewport.width, Screen.height - point.y * Screen.height / viewport.height);
            Check(0 <= screen.x && screen.x < Screen.width && 0 <= screen.y && screen.y < Screen.height, $"Off-screen point {screen}");
            yield return Desktop("mouse", Mathf.RoundToInt(screen.x), Mathf.RoundToInt(Screen.height - screen.y), down);
            yield return Frames(3);
            Vector2 actual = _mouse.position.ReadValue();
            Check(
                Vector2.Distance(actual, screen) <= 1.6f && _mouse.leftButton.isPressed == down,
                $"Expected mouse at {screen} pressed {down}, received {actual} pressed {_mouse.leftButton.isPressed}"
            );
        }

        private IEnumerator Desktop(string action, int x = 0, int y = 0, bool down = false)
        {
            Request request = new()
            {
                id = ++_event,
                action = action,
                x = x,
                y = y,
                down = down,
            };
            string path = Path.Combine(_directory, "event-" + _event);
            File.WriteAllText(path + ".tmp", JsonUtility.ToJson(request));
            File.Move(path + ".tmp", path + ".json");
            float limit = Time.realtimeSinceStartup + 15f;
            while (!File.Exists(path + ".done"))
            {
                Check(Time.realtimeSinceStartup < limit, $"No response to {action} {_event}");
                yield return null;
            }
            yield return Frames(2);
            if (_event > 1)
            {
                Check(Application.isFocused, $"Lost focus during {action} {_event}");
            }
            Save();
        }

        private IEnumerator Capture(string name)
        {
            yield return new WaitForEndOfFrame();
            Check(_settings.targetTexture == null, "Expected the real screen");
            Texture2D image = ScreenCapture.CaptureScreenshotAsTexture();
            Texture2D rgb = new(Screen.width, Screen.height, TextureFormat.RGB24, false);
            try
            {
                Check(image.width == Screen.width && image.height == Screen.height, "Screenshot has the wrong size");
                rgb.SetPixels32(image.GetPixels32());
                rgb.Apply(false, false);
                File.WriteAllBytes(Path.Combine(_directory, name + ".png"), rgb.EncodeToPNG());
            }
            finally
            {
                Destroy(rgb);
                Destroy(image);
            }
            Save();
        }
    }
}
