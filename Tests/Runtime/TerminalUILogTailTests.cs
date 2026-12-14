namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Globalization;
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
        The log view follows new output until the developer scrolls away. The
        decision itself is engine-independent and lives in LogTailFollower;
        this suite is the wiring - that the terminal reads the scroller, asks
        for a pin, and records where the pin landed.

        400 lines into the default 256-entry buffer is the state a Play Mode
        session reaches in seconds with Unity log forwarding on: the log view
        overflows, and every line after the 256th rotates the ring without
        changing the view's child count.

        Every poll waits for a value to hold rather than a frame: the pin is
        written on LateUpdate and the layout that grows the extent runs after
        it, so a scroll settles across frames (see the run-terminal-tests
        skill). The end-of-log poll also requires the last label to carry the
        line the test just logged, so it cannot succeed on the state the
        previous line left behind.
     */
    public sealed class TerminalUILogTailTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const int FrameBudget = 300;
        private const int StableLayoutFrames = 5;
        private const float Tolerance = 0.5f;
        private const int FillLines = 400;
        private const string FillMarker = "of 400";
        private const string WrapMarker = "multiple rendered rows";
        private const string ProbeName = "log-tail-probe";
        private const string ProbeLine = "log tail probe output";

        private static readonly string WrappingLine =
            "a long line that wraps across several rows so the content grows: "
            + "0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ the quick brown fox jumps over "
            + "the lazy dog and keeps going so the log view has to break it into "
            + WrapMarker;

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;

        private static IEnumerator Settle()
        {
            yield return null;
            yield return null;
        }

        [SetUp]
        public void SetUp()
        {
            DefaultTerminalInput.Instance.CommandText = string.Empty;
        }

        [TearDown]
        public void TearDown()
        {
            DefaultTerminalInput.Instance.CommandText = string.Empty;
            if (_terminalObject != null)
            {
                UnityEngine.Object.Destroy(_terminalObject);
            }

            if (_panelSettings != null)
            {
                UnityEngine.Object.Destroy(_panelSettings);
            }
        }

        [UnityTest]
        public IEnumerator AFullBufferStillFollowsNewOutput()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "A burst of output leaves the view at its end");

            Terminal.Log("arrived after the buffer was full");
            yield return WaitForLogAtEnd("arrived after the buffer was full", "A log that rotates a full buffer is followed");

            /*
                A line taller than the one it replaced grows the extent with no
                child added or removed, which is the whole reason the trigger
                is the buffer version. The extent is compared before and after,
                so the test fails if the line turns out not to wrap.
             */
            float extentBefore = LogScroller().highValue;
            Terminal.Log(WrappingLine);
            yield return WaitForLogAtEnd(WrapMarker, "A line taller than the one it replaced is followed", extentBefore);
            Assert.That(LogScroller().highValue, Is.GreaterThan(extentBefore), "The wrapping line really did make the log content taller");
        }

        [UnityTest]
        public IEnumerator EachBurstBringsTheNewestLineIntoView()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            for (int line = 0; line < 80; ++line)
            {
                Terminal.Log($"initial line {line}");
            }
            yield return WaitForLogAtEnd("initial line 79", "The first batch reaches the bottom");

            // Exercise several batch sizes near a full viewport.
            foreach (int batch in new[] { 2, 5, 8, 9, 10, 11, 12 })
            {
                for (int line = 1; line <= batch; ++line)
                {
                    Terminal.Log($"burst {batch} line {line}");
                }
                yield return WaitForLogAtEnd($"burst {batch} line {batch}", $"A burst of {batch} reaches the bottom");
            }
        }

        [UnityTest]
        public IEnumerator AScrolledUpViewIsLeftWhereTheDeveloperPutIt()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The fill leaves the view at its end");

            Scroller scroller = LogScroller();
            float parked = (scroller.lowValue + scroller.value) / 2f;
            Assert.That(parked, Is.GreaterThan(scroller.lowValue), "The fill really overflowed the view, so a scroll away has somewhere to go");
            scroller.value = parked;
            yield return WaitForLogValue(parked, "The developer's scroll landed");
            yield return Settle();
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "A detached view offers a way back to the latest output");

            Terminal.Log("arrived while parked");
            yield return Settle();
            Assert.That(scroller.value, Is.EqualTo(parked).Within(Tolerance), "Output that arrives at a scrolled-up view does not yank it to the end");
        }

        [UnityTest]
        public IEnumerator FilteringBackToInlineRowsKeepsTheReadingPosition()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            for (int i = 0; i < 16; ++i)
            {
                Terminal.Log("read this line\nsecond\nthird\nfourth\nfifth\nsixth " + i.ToString(CultureInfo.InvariantCulture));
            }

            Terminal.Log(TerminalLogType.Warning, "last warning");
            yield return null;
            yield return WaitForLogAtEnd("last warning", "The virtual log starts at its end");
            ScrollView original = LogView();
            const float parked = 24f;
            Assert.That(LogScroller().highValue, Is.GreaterThan(parked));
            LogScroller().value = parked;
            yield return WaitForLogValue(parked, "The virtual log accepts a scroll away from its end");
            yield return Settle();

            Button warnings = _terminal._uiDocument.rootVisualElement.Q<Button>("LogWarnings");
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = warnings;
                warnings.SendEvent(evt);
            }

            int budget = FrameBudget;
            while (0 < budget-- && (ReferenceEquals(original, LogView()) || LogView().contentContainer.childCount != 16 || LogScroller().highValue <= parked))
            {
                yield return null;
            }

            Assert.That(LogView(), Is.Not.SameAs(original));
            Assert.That(LogView().contentContainer.childCount, Is.EqualTo(16));
            Assert.That(LogScroller().highValue, Is.GreaterThan(parked));
            yield return WaitForLogValue(parked, "The inline log restores the reading position");
            for (int frame = 0; frame < LogTailFollower.RestoreFrameBudget + StableLayoutFrames; ++frame)
            {
                yield return null;
                Assert.That(LogScroller().value, Is.EqualTo(parked).Within(Tolerance));
            }

            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        [UnityTest]
        public IEnumerator ASelectedHelpCardStaysInTextModeAtTheLiveTail()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            for (int i = 0; i < 15; ++i)
            {
                Terminal.Log("tall line\nsecond\nthird\nfourth\nfifth " + i.ToString(CultureInfo.InvariantCulture));
            }
            CommandShell shell = Terminal.Shell;
            Terminal.Buffer.HandleHelpCard(CommandHelpCard.Create("help", shell.Commands["help"], shell));
            int budget = FrameBudget;
            while (0 < budget-- && (LogView().contentContainer.childCount != 16 || LogScroller().highValue <= 0f))
            {
                yield return null;
            }

            TextField field = LogView().contentContainer[15].Q<TextField>();
            Button toggle = field.Q<Button>("HelpCardSelectButton");
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = toggle;
                toggle.SendEvent(evt);
            }
            yield return Settle();
            field.Focus();
            yield return null;
            TextSelectionFixture.PrepareCaret(field);
            field.SelectRange(4, 0);
            yield return Settle();
            LogScroller().value = LogScroller().highValue;
            yield return Settle();
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(field.cursorIndex, Is.EqualTo(4));
            Assert.That(field.selectIndex, Is.Zero);

            Terminal.Log("after help");
            yield return null;
            yield return WaitForLogAtEnd("after help", "The new log follows output with a selected help card");
            VisualElement row = LogView().GetFirstAncestorOfType<ListView>().GetRootElementForIndex(15);
            TextField restored = LogViewportProbe.VisibleField(LogView(), row);
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored.value, Is.EqualTo(field.value));
            Assert.That(restored.Q("unity-text-input").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            TextSelectionFixture.PrepareCaret(restored);
            Assert.That(restored.cursorIndex, Is.EqualTo(4));
            Assert.That(restored.selectIndex, Is.Zero);
            Assert.That(_terminal.LogOwnsFocus, Is.True);
        }

        [UnityTest]
        public IEnumerator ASelectedLineSurvivesTheSwitchToAVirtualLog()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            const string text = "select part of this line\nsecond\nthird\nfourth\nfifth\nsixth";
            for (int i = 0; i < 16; ++i)
            {
                Terminal.Log(text + i.ToString(CultureInfo.InvariantCulture));
            }

            ScrollView original = LogView();
            int budget = FrameBudget;
            while (0 < budget-- && (original.contentContainer.childCount != 16 || LogScroller().highValue < 32f))
            {
                yield return null;
            }

            Assert.That(original.contentContainer.childCount, Is.EqualTo(16));
            Assert.That(LogScroller().highValue, Is.GreaterThanOrEqualTo(32f));
            // These first 16 entries still use the inline view. The next log creates the list.
            Assert.That(original.GetFirstAncestorOfType<ListView>(), Is.Null);
            VisualElement last = original.contentContainer[15];
            int stableFrames = 0;
            budget = FrameBudget;
            while (0 < budget-- && stableFrames < StableLayoutFrames)
            {
                yield return null;
                Scroller bar = original.verticalScroller;
                TextField visible = LogViewportProbe.VisibleField(original, last);
                bool followed = bar.highValue - bar.value < Tolerance && visible != null && string.Equals(visible.value, text + "15", StringComparison.Ordinal);
                stableFrames = followed ? stableFrames + 1 : 0;
            }
            Assert.That(stableFrames, Is.EqualTo(StableLayoutFrames), "The inline log has finished following before selection");
            LogScroller().value = 0f;
            yield return Settle();
            TextField first = original.contentContainer[0].Q<TextField>();
            first.Focus();
            yield return null;
            TextSelectionFixture.PrepareCaret(first);
            first.SelectRange(11, 7);
            yield return Settle();

            // Focusing a clipped field can scroll it into view. Park after the focus pass.
            const float parked = 8f;
            LogScroller().value = parked;
            yield return Settle();
            Assert.That(LogScroller().value, Is.EqualTo(parked).Within(Tolerance), "The inline selection starts eight points down");
            Assert.That(first.value, Is.EqualTo(text + "0"));
            Assert.That(first.cursorIndex, Is.EqualTo(11));
            Assert.That(first.selectIndex, Is.EqualTo(7));
            Assert.That(_terminal.LogOwnsFocus, Is.True);
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));

            Terminal.Log("start recycling rows");
            budget = FrameBudget;
            ListView list = null;
            TextField current = null;
            while (0 < budget--)
            {
                yield return null;
                list = _terminal._uiDocument.rootVisualElement.Q<ListView>("LogList");
                current = list?.GetRootElementForIndex(0)?.Q<TextField>();
                if (current != null && current.cursorIndex == 11 && current.selectIndex == 7 && _terminal.LogOwnsFocus)
                {
                    break;
                }
            }

            Assert.That(list, Is.Not.Null);
            Assert.That(list.itemsSource.Count, Is.EqualTo(17));
            Assert.That(LogView(), Is.Not.SameAs(original));
            Assert.That(current, Is.Not.Null, "The first row must remain visible");
            yield return Settle();
            Assert.That(LogScroller().value, Is.EqualTo(parked).Within(Tolerance), $"Switching views keeps the offset. {LogViewportProbe.Describe(LogView(), 0)}");
            Terminal.Log("another message after the switch");
            yield return Settle();
            Assert.That(LogScroller().value, Is.EqualTo(parked).Within(Tolerance));
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(_terminal.LogOwnsFocus, Is.True);
            Assert.That(current.value, Is.EqualTo(text + "0"));
            TextSelectionFixture.PrepareCaret(current);
            Assert.That(current.cursorIndex, Is.EqualTo(11));
            Assert.That(current.selectIndex, Is.EqualTo(7));

            _terminal._commandInput.Focus();
            yield return Settle();
            Assert.That(_terminal.LogOwnsFocus, Is.False);
            Terminal.Log("keep the user's new focus");
            yield return Settle();
            Assert.That(_terminal.LogOwnsFocus, Is.False, "Rebinding a recycled row must not reclaim focus from the draft");
            Assert.That(_terminal.InputOwnsFocus, Is.True);
        }

        [UnityTest]
        public IEnumerator AReplacementDocumentKeepsTheDetachedLogPosition()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The fill leaves the view at its end");

            Scroller previous = LogScroller();
            float parked = (previous.lowValue + previous.highValue) / 2f;
            Assert.That(parked, Is.GreaterThan(Tolerance));
            previous.value = parked;
            yield return Settle();
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));

            UIDocument original = _terminal._uiDocument;
            GameObject replacement = new("Replacement log");
            try
            {
                replacement.SetActive(false);
                UIDocument document = replacement.AddComponent<UIDocument>();
                document.panelSettings = _panelSettings;
                replacement.SetActive(true);
                _terminal._uiDocument = document;
                int budget = FrameBudget;
                while (0 < budget-- && document.rootVisualElement.Q("LogScrollView") == null)
                {
                    yield return null;
                }

                Assert.That(LogScroller(), Is.Not.SameAs(previous));
                yield return WaitForLogValue(parked, "The new document restores the detached row");
                Terminal.Log("arrived after a document change");
                yield return Settle();
                Assert.That(LogScroller().value, Is.EqualTo(parked).Within(Tolerance));
                Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            }
            finally
            {
                _terminal._uiDocument = original;
                UnityEngine.Object.Destroy(replacement);
            }
        }

        [UnityTest]
        public IEnumerator ScrollingBackToTheEndFollowsAgain()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The fill leaves the view at its end");

            Scroller scroller = LogScroller();
            scroller.value = (scroller.lowValue + scroller.value) / 2f;
            yield return null;

            scroller.value = scroller.highValue;
            yield return WaitForLogAtEnd(FillMarker, "Reaching the end re-attaches the tail");
            yield return Settle();
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "A following view hides the jump control");

            Terminal.Log("arrived after re-attaching");
            yield return WaitForLogAtEnd("arrived after re-attaching", "A re-attached tail follows the next line");
        }

        [UnityTest]
        public IEnumerator RunningACommandReattachesAScrolledUpView()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The fill leaves the view at its end");

            Scroller scroller = LogScroller();
            float parked = (scroller.lowValue + scroller.value) / 2f;
            scroller.value = parked;
            yield return WaitForLogValue(parked, "The developer's scroll landed");

            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    ProbeName,
                    _ =>
                    {
                        Terminal.Log(ProbeLine);
                    },
                    minArgs: 0,
                    maxArgs: 0,
                    help: "Log tail probe"
                ),
                "The probe command registers"
            );

            DefaultTerminalInput.Instance.CommandText = ProbeName;
            _terminal.EnterCommand();
            yield return WaitForLogAtEnd(ProbeLine, "The output of the command just run is shown");
        }

        [UnityTest]
        public IEnumerator JumpToLatestReattachesWithoutRunningTheDraft()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForLogAtEnd(FillMarker, "The fill leaves the view at its end");
            Assert.That(JumpButton().resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "A following view needs no jump control");

            Scroller scroller = LogScroller();
            float parked = (scroller.lowValue + scroller.value) / 2f;
            scroller.value = parked;
            yield return WaitForLogValue(parked, "The developer's scroll landed");
            yield return Settle();
            Button button = JumpButton();
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "Scrolling away shows the jump control");

            const string draft = "unfinished command";
            DefaultTerminalInput.Instance.CommandText = draft;
            yield return Settle();
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = button;
                button.SendEvent(evt);
            }

            yield return WaitForLogAtEnd(FillMarker, "The jump returns to the newest rendered line");
            yield return Settle();
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "The jump control hides after following resumes");
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft), "The jump preserves the draft command");
            Assert.That(_terminal._commandInput.value, Is.EqualTo(draft), "The command field preserves the draft");

            Terminal.Log("arrived after the jump");
            yield return WaitForLogAtEnd("arrived after the jump", "The jump follows later output");
        }

        private Button JumpButton()
        {
            Button button = _terminal._uiDocument.rootVisualElement.Q<Button>("JumpToLatestButton");
            Assert.That(button, Is.Not.Null, "The open terminal has a jump control");
            return button;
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

        private string LastLogText()
        {
            TextField field = LogViewportProbe.LastRow(LogView());
            return field?.value ?? string.Empty;
        }

        /*
            The poll takes the text the last label must carry as well as the
            scroll position. A position-only poll can succeed on the frame the
            log call was made, before any LateUpdate folded the new line into
            the view, and would then assert against the previous line - so it
            would pass for a view that never followed anything.
         */
        private IEnumerator FillTheLog()
        {
            for (int line = 1; line <= FillLines; ++line)
            {
                Terminal.Log("fill " + line.ToString(CultureInfo.InvariantCulture) + " of " + FillLines.ToString(CultureInfo.InvariantCulture));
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

        private IEnumerator WaitForLogAtEnd(string expectedLastLine, string message, float previousExtent = 0f)
        {
            /*
                Rebinding updates the text before layout measures a wrapped
                line. Require the new range and pin together.
             */
            int stableFrames = 0;
            int frameBudget = FrameBudget;
            while (0 < frameBudget--)
            {
                Scroller scroller = LogScroller();
                bool followed =
                    previousExtent < scroller.highValue
                    && Mathf.Abs(scroller.highValue - scroller.value) < Tolerance
                    && LastLogText().Contains(expectedLastLine, StringComparison.Ordinal);
                stableFrames = followed ? stableFrames + 1 : 0;
                if (StableLayoutFrames <= stableFrames)
                {
                    break;
                }

                yield return null;
            }

            Scroller settled = LogScroller();
            Assert.That(settled.highValue, Is.GreaterThan(previousExtent), $"The laid-out range must grow past {previousExtent}. Viewport {LogView().contentViewport.layout}.");
            Assert.That(stableFrames, Is.EqualTo(StableLayoutFrames), $"{message}. {LogViewportProbe.Describe(LogView())}");
            Assert.That(settled.highValue - settled.value, Is.LessThan(Tolerance), message);
            Assert.That(LastLogText(), Does.Contain(expectedLastLine), $"The log line '{expectedLastLine}' is the one in view at the end");
        }

        private IEnumerator WaitForLogValue(float expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && Tolerance < Mathf.Abs(LogScroller().value - expected))
            {
                yield return null;
            }

            Assert.That(LogScroller().value, Is.EqualTo(expected).Within(Tolerance), message);
        }

        private IEnumerator SpawnOpenTerminal()
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("TerminalUILogTail");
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
            Assert.Ignore("The log tail needs the editor Play Mode suite.");
            yield break;
#endif

            // Paging and wrapping compare pixel offsets across frames. Hold the opening height fixed.
            _terminal.SetMotionPreset(TerminalMotionPreset.Off);
            _terminal.SetState(TerminalState.OpenFull);

            /*
                Two frames, not one: SetState flags a command as issued for
                the current frame, and the state frame can land after that
                frame's own LateUpdate, so the pass that clears the flag is
                the frame after the one that set it.
             */
            yield return null;
            yield return null;

            int frameBudget = 600;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The terminal input field exists after the terminal opens");
        }

#if UNITY_EDITOR
        private static T LoadAsset<T>(string relativePath)
            where T : UnityEngine.Object
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
            Assert.That(asset != null, $"Expected the test asset at {PackageRoot}/{relativePath}");
            return asset;
        }
#endif
    }
}
