namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using Backend;
    using Components;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
#if UNITY_EDITOR
    using UnityEditor;
#endif

    /*
        The log can be moved with the keyboard, which is the only way a
        developer can get to an error in a full 256-entry buffer.

        The command line holds panel focus for as long as the console is open,
        so these keys arrive at the command field and the terminal routes them
        to the log. LogScrollKeysTests owns the decision; this suite is the
        wiring, and only a live panel can answer it: that the key travels,
        that the scroller moves by a page, and - the part that matters most -
        that a developer who has paged back is not yanked to the newest line by
        the output that arrives next.

        Keys are injected at the document root, which is what makes the event
        travel down to the field the way a real keystroke does. A panel routes
        a key by focus, and this synthetic panel has none, so an event aimed at
        the field itself is dropped.

        Every poll waits for a value to hold rather than a frame: the write
        lands during event dispatch and the layout that grows the extent runs
        after it, so a scroll settles across frames.
     */
    public sealed class TerminalUILogScrollTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const int FrameBudget = 300;
        private const int StableLayoutFrames = 5;
        private const float Tolerance = 0.5f;
        private const int FillLines = 400;
        private const string FillMarker = "of 400";
        private const string LateLine = "logged after the developer paged back";
        private const string ParkedLine = "logged while the log was parked";
        private const string FollowedLine = "logged after the log started following again";

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;

        private static T LoadAsset<T>(string relativePath)
            where T : ScriptableObject
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_terminalObject != null)
            {
                UnityEngine.Object.Destroy(_terminalObject);
            }

            if (_panelSettings != null)
            {
                UnityEngine.Object.Destroy(_panelSettings);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator PageUpMovesTheLogBackOneViewport()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            float atEnd = LogScroller().value;
            yield return SendKey(KeyCode.PageUp);

            yield return WaitForLogValue(expected: atEnd - LogView().contentViewport.layout.height, message: "Page Up moves the log back by what one viewport shows");
            Assert.That(LogScroller().value, Is.LessThan(atEnd), "A key the log answered moved it, so the route is not just a consumed key");
            int budget = FrameBudget;
            TextField visible = null;
            while (0 < budget-- && visible == null)
            {
                yield return null;
                visible = LogViewportProbe.FirstFullyVisibleField(LogView());
            }

            Assert.That(visible, Is.Not.Null, LogViewportProbe.Describe(LogView()));
            Assert.That(visible.value, Does.Contain("fill line"));
            Assert.That(LogScroller().value, Is.EqualTo(atEnd - LogView().contentViewport.layout.height).Within(Tolerance));
            _terminal.keyBindings.pageUp = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F6) };
            float before = LogScroller().value;
            yield return SendKey(KeyCode.F6);
            yield return WaitForLogValue(before - LogView().contentViewport.layout.height, "The configured paging key reaches the log");
            _terminal.keyBindings.pageUp = System.Array.Empty<ConsoleKeyBindings.Shortcut>();
            before = LogScroller().value;
            yield return SendKey(KeyCode.F6);
            yield return null;
            yield return null;
            Assert.That(LogScroller().value, Is.EqualTo(before).Within(0.1f));
        }

        [UnityTest]
        public IEnumerator PageUpDuringAResizeStaysDetachedAsNewLinesArrive()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log starts at the end");

            // Queue the height change and page before the next layout pass.
            ScrollView log = LogView();
            Scroller bar = LogScroller();
            float page = log.contentViewport.layout.height;
            float target = bar.value - page;
            Assert.That(target, Is.GreaterThan(page));
            log.style.maxHeight = page - Mathf.Min(46f, page * 0.25f);
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.PageUp, EventModifiers.None))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(key);
            }

            Assert.That(bar.value, Is.EqualTo(target).Within(Tolerance), "Use the page height at key delivery");
            int remaining = FrameBudget;
            int stable = 0;
            float lastHeight = page;
            float lastRange = bar.highValue;
            while (0 < remaining-- && stable < StableLayoutFrames)
            {
                yield return null;
                float height = log.contentViewport.layout.height;
                bool smaller = 0f < height && height + Tolerance < page;
                bool settled = Mathf.Abs(height - lastHeight) < Tolerance && Mathf.Abs(bar.highValue - lastRange) < Tolerance;
                stable = smaller && settled ? stable + 1 : 0;
                lastHeight = height;
                lastRange = bar.highValue;
            }

            Assert.That(stable, Is.EqualTo(StableLayoutFrames), LogViewportProbe.Describe(log));
            Assert.That(bar.value, Is.EqualTo(target).Within(Tolerance), "The resize cannot turn Page Up into a jump to the end. " + LogViewportProbe.Describe(log));
            Assert.That(LogViewportProbe.FirstFullyVisibleField(log), Is.Not.Null);
            Terminal.Log(LateLine);
            for (int frame = 0; frame < StableLayoutFrames; ++frame)
            {
                yield return null;
                Assert.That(bar.value, Is.EqualTo(target).Within(Tolerance), LogViewportProbe.Describe(log));
            }
            Button latest = _terminal._uiDocument.rootVisualElement.Q<Button>("JumpToLatestButton");
            Assert.That(latest.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        [UnityTest]
        public IEnumerator JumpButtonEnterDoesNotRunTheCommandDraft()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log starts at the end");
            const string draft = "jump-input-probe";
            int commandRuns = 0;
            Assert.That(
                Terminal.Shell.AddCommand(
                    draft,
                    _ =>
                    {
                        ++commandRuns;
                    },
                    minArgs: 0,
                    maxArgs: 0
                ),
                Is.True
            );
            DefaultTerminalInput.Instance.CommandText = draft;
            yield return WaitForLogAtEnd(FillMarker, "The draft and its completion hints have finished resizing the log");

            float target = LogScroller().value - LogView().contentViewport.layout.height;
            yield return SendKey(KeyCode.PageUp);
            yield return WaitForLogValue(target, "Paging away shows the jump control");
            Button button = _terminal._uiDocument.rootVisualElement.Q<Button>("JumpToLatestButton");
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            button.Focus();
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !_terminal.LogOwnsFocus)
            {
                yield return null;
            }

            Assert.That(_terminal.LogOwnsFocus, Is.True, "The focused jump control protects the draft");
            LogSelectionController controller = _terminalObject.AddComponent<LogSelectionController>();
            controller.enabled = false;
            controller.terminal = _terminal;
            controller.Pressed = "enter";
            Assert.That(controller.ShouldHandleInputThisFrame, Is.False, "Enter belongs to the focused jump control");
            controller.Tick();
            Assert.That(commandRuns, Is.Zero, "The controller does not run the draft before button submission");
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft));

            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = button;
                button.SendEvent(evt);
            }

            controller.Tick();
            Assert.That(commandRuns, Is.Zero, "A controller poll after button submission also preserves the draft");
            yield return WaitForLogAtEnd(FillMarker, "Submitting the jump control reaches the latest line");
            Assert.That(commandRuns, Is.Zero);
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft));
        }

        [UnityTest]
        public IEnumerator LogSelectionKeepsNavigationAndProtectsTheCommandDraft()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log starts at the end");
            const string draft = "unfinished command";
            DefaultTerminalInput.Instance.CommandText = draft;
            // Completing a draft can resize the viewport and replace the last realized row.
            yield return WaitForLogAtEnd(FillMarker, "The final line is still visible after editing the draft");

            TextField row = LogViewportProbe.LastRow(LogView());
            Assert.That(row, Is.Not.Null, LogViewportProbe.Describe(LogView()));
            yield return LogViewportProbe.FocusText(LogView(), row, FrameBudget);
            Assert.That(_terminal.LogOwnsFocus, Is.True, "A selected log row owns panel focus");
            float target = LogScroller().value - LogView().contentViewport.layout.height;
            yield return SendKey(KeyCode.PageUp);
            yield return WaitForLogValue(target, "Page Up still scrolls when a log row owns focus");
            yield return SendKey(KeyCode.Home, EventModifiers.Control);
            yield return WaitForLogValue(0f, "Control Home reaches the oldest line from a log row");
            yield return SendKey(KeyCode.End, EventModifiers.Control);
            yield return WaitForLogAtEnd(FillMarker, "Control End returns to the latest line from a log row");

            LogSelectionController controller = _terminalObject.AddComponent<LogSelectionController>();
            controller.enabled = false;
            controller.terminal = _terminal;
            string[] keys = { "up", "down", "tab", "#tab", "enter" };
            foreach (string key in keys)
            {
                controller.Pressed = key;
                Assert.That(controller.ShouldHandleInputThisFrame, Is.False, $"The {key} command action leaves log selection alone");
                controller.Tick();
                Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft), $"The {key} command action preserves the draft");
            }

            controller.Pressed = "escape";
            Assert.That(controller.ShouldHandleInputThisFrame, Is.True, "Close remains available while selecting a log line");
            controller.Tick();
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !_terminal.IsClosed)
            {
                yield return null;
            }

            Assert.That(_terminal.IsClosed, Is.True, "Escape closes a terminal with log selection");
        }

        [UnityTest]
        public IEnumerator PageDownReturnsToWherePagingStarted()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            float atEnd = LogScroller().value;
            float page = LogView().contentViewport.layout.height;
            yield return SendKey(KeyCode.PageUp);
            yield return WaitForLogValue(atEnd - page, "Page Up moves one viewport back");
            Assert.That(LogView().contentViewport.layout.height, Is.EqualTo(page).Within(Tolerance), "The return trip must use the same page size");
            Assert.That(LogScroller().highValue, Is.EqualTo(atEnd).Within(Tolerance), "The log extent must still include the starting point");

            yield return SendKey(KeyCode.PageDown);
            yield return WaitForLogValue(atEnd, "Page Down returns to the starting point");
        }

        [UnityTest]
        public IEnumerator OutputAfterPagingBackDoesNotYankTheLogToTheEnd()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            yield return PageAwayFromTheEnd("The page is where the developer put it before anything else happens");
            float paged = LogScroller().value;

            Terminal.Log(LateLine);
            yield return null;
            yield return null;

            Assert.That(LogScroller().value, Is.EqualTo(paged).Within(Tolerance), "A developer reading an earlier line is not dragged to the newest one");
        }

        [UnityTest]
        public IEnumerator CommandEndReturnsToTheTailAndFollowsAgain()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            yield return PageAwayFromTheEnd("Ctrl+End is only meaningful if the page actually parked the view");
            float parked = LogScroller().value;
            Terminal.Log(ParkedLine);
            yield return null;
            yield return null;
            Assert.That(LogScroller().value, Is.EqualTo(parked).Within(Tolerance), "New output leaves the view parked until Ctrl+End");

            yield return SendKey(KeyCode.End, EventModifiers.Command);
            yield return WaitForLogAtEnd(ParkedLine, "Ctrl+End is the way back to the tail");

            /*
                Logged after the key, not before. A line that was already in the
                buffer when Ctrl+End arrived is at the end whether or not the
                key did anything, so it cannot tell a developer that following
                resumed - only a line that arrives afterwards can, and it can
                only arrive on screen if the view is following again.
             */
            Terminal.Log(FollowedLine);

            yield return WaitForLogAtEnd(FollowedLine, "After Ctrl+End the view follows new output again, which is what it is for");
        }

        [UnityTest]
        public IEnumerator CommandHomeJumpsToTheOldestBufferedLine()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            yield return SendKey(KeyCode.Home, EventModifiers.Command);

            yield return WaitForLogValue(expected: 0f, message: "Command+Home reaches the oldest line the buffer still holds");
        }

        [UnityTest]
        public IEnumerator PagingDownToTheBottomLeavesTheLogFollowing()
        {
            /*
                The gesture that found the freeze: catching up on a log that is
                still growing. The last Page Down lands on the end, and by then
                the extent has usually moved again between the key and the pass
                that reads it. Recording a detach there left the view a line
                short of a growing end, which nothing recovers it from - the log
                simply stops scrolling.
             */
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            int frameBudget = FrameBudget;
            while (0 < frameBudget--)
            {
                Scroller scroller = LogScroller();
                if (Tolerance < scroller.highValue - scroller.value)
                {
                    yield return SendKey(KeyCode.PageDown);
                }
                else
                {
                    break;
                }

                yield return null;
            }

            yield return SendKey(KeyCode.PageDown);
            Terminal.Log(ParkedLine);

            yield return WaitForLogAtEnd(ParkedLine, "A Page Down that reaches the end leaves the view following, not parked one line short");
        }

        [UnityTest]
        public IEnumerator AKeyTheFieldWantsIsLeftAlone()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            yield return PageAwayFromTheEnd("A negative test means nothing unless the log was parked to begin with");
            float paged = LogScroller().value;

            yield return SendKey(KeyCode.DownArrow);

            Assert.That(LogScroller().value, Is.EqualTo(paged).Within(Tolerance), "History recall belongs to the command line, so the log does not answer it");
        }

        [UnityTest]
        public IEnumerator PlainHomeStillBelongsToTheCommandLine()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The log follows its own output to the end");

            yield return PageAwayFromTheEnd("A negative test means nothing unless the log was parked to begin with");
            float paged = LogScroller().value;

            yield return SendKey(KeyCode.Home);

            Assert.That(
                LogScroller().value,
                Is.EqualTo(paged).Within(Tolerance),
                "A bare Home moves the caret in a one-line field, which is what a developer editing a command expects"
            );
        }

        /*
            Paginates the log and waits for the view to actually leave the end.
            Every negative test - "this key is not the log's" - has to start
            from a view that is parked, or it passes just as well with the whole
            feature removed, because a log that never moved has nothing left
            to move. The caller reads the settled position from the scroller
            afterwards, which is where the value this poll waited for lives.
         */
        private IEnumerator PageAwayFromTheEnd(string message)
        {
            float atEnd = LogScroller().value;
            yield return SendKey(KeyCode.PageUp);

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && LogScroller().highValue - LogScroller().value <= Tolerance)
            {
                yield return null;
            }

            Scroller scroller = LogScroller();
            Assert.That(scroller.highValue - scroller.value, Is.GreaterThan(Tolerance), message);
            Assert.That(scroller.value, Is.LessThan(atEnd), "The page moved the view up rather than leaving it where it was");
        }

        private ScrollView LogView()
        {
            ScrollView logView = _terminal._uiDocument.rootVisualElement.Q("LogScrollView") as ScrollView;
            Assert.That(logView, Is.Not.Null, "The log scroll view exists on an open terminal");
            return logView;
        }

        private Scroller LogScroller()
        {
            ScrollView logView = LogView();
            Assert.That(logView.verticalScroller, Is.Not.Null, "It exposes a vertical scroller");
            return logView.verticalScroller;
        }

        private IEnumerator FillTheLog()
        {
            for (int line = 1; line <= FillLines; ++line)
            {
                Terminal.Log($"fill line {line} {FillMarker}");
            }

            yield return null;

            int stableFrames = 0;
            int frameBudget = FrameBudget;
            float range = 0f;
            float viewport = 0f;
            while (0 < frameBudget-- && stableFrames < StableLayoutFrames)
            {
                yield return null;
                float previousRange = range;
                float previousViewport = viewport;
                range = LogScroller().highValue;
                viewport = LogView().contentViewport.layout.height;
                bool stable = 0f < viewport && viewport < range && Mathf.Abs(previousRange - range) < Tolerance && Mathf.Abs(previousViewport - viewport) < Tolerance;
                stableFrames = stable ? stableFrames + 1 : 0;
            }

            Assert.That(stableFrames, Is.EqualTo(StableLayoutFrames), $"The log must hold a scrollable viewport. Range {range}, viewport {viewport}.");
        }

        private IEnumerator WaitForLogAtEnd(string expectedLastLine, string message)
        {
            int stableFrames = 0;
            int frameBudget = FrameBudget;
            float lastHeight = -1f;
            float lastRange = -1f;
            while (0 < frameBudget-- && stableFrames < StableLayoutFrames)
            {
                yield return null;
                Scroller scroller = LogScroller();
                float height = LogView().contentViewport.layout.height;
                bool sized = 0f < height && Mathf.Abs(lastHeight - height) < Tolerance && Mathf.Abs(lastRange - scroller.highValue) < Tolerance;
                bool atEnd = 0f < scroller.highValue && Mathf.Abs(scroller.highValue - scroller.value) < Tolerance;
                stableFrames = sized && atEnd && LastLogText().Contains(expectedLastLine, StringComparison.Ordinal) ? stableFrames + 1 : 0;
                lastHeight = height;
                lastRange = scroller.highValue;
            }

            Assert.That(stableFrames, Is.EqualTo(StableLayoutFrames), $"{message}. {LogViewportProbe.Describe(LogView())}");
            Scroller settled = LogScroller();
            Assert.That(0f < settled.highValue, Is.True, "The log content overflows the view");
            Assert.That(settled.highValue - settled.value, Is.LessThan(Tolerance), message);
            Assert.That(LastLogText(), Does.Contain(expectedLastLine), message);
        }

        private IEnumerator WaitForLogValue(float expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && Tolerance < Mathf.Abs(LogScroller().value - expected))
            {
                yield return null;
            }

            Assert.That(LogScroller().value, Is.EqualTo(expected).Within(Tolerance), $"{message}. {LogViewportProbe.Describe(LogView())}");
        }

        private string LastLogText()
        {
            TextField field = LogViewportProbe.LastRow(LogView());
            return field?.value ?? string.Empty;
        }

        private IEnumerator SendKey(KeyCode keyCode, EventModifiers modifiers = EventModifiers.None)
        {
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', keyCode, modifiers))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(key);
            }

            yield return null;
        }

        private IEnumerator SpawnOpenTerminal()
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("TerminalUILogScroll");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
#else
            Assert.Ignore("Log scrolling needs the editor Play Mode suite.");
            yield break;
#endif

            // Paging and wrapping compare pixel offsets across frames. Hold the opening height fixed.
            _terminal.SetMotionPreset(TerminalMotionPreset.Off);
            _terminal.SetState(TerminalState.OpenFull);

            /* Two frames, not one: SetState flags a command as issued for the
               frame it runs on, and the frame that clears the flag is the frame
               after the one that set it. */
            yield return null;
            yield return null;

            int frameBudget = 600;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput, Is.Not.Null, "The terminal input field should exist after the terminal opens");

            DefaultTerminalInput.Instance.CommandText = string.Empty;
        }

        private sealed class LogSelectionController : TerminalKeyboardController
        {
            internal string Pressed;

            protected override bool IsHotkeyDown(string hotkey)
            {
                return string.Equals(hotkey, Pressed, StringComparison.Ordinal);
            }

            internal void Tick()
            {
                Update();
            }
        }
    }
}
