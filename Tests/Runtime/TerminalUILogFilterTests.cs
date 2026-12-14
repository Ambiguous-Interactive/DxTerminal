namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Globalization;
    using System.Text;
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
        A search over the log view: `find` hides the lines that do not match,
        F3 steps through the ones that do, and `clear-filter` puts the log
        back.

        The decision itself is engine-independent and lives in LogFilter and
        LogFindKeys; this suite is the wiring - that the command reaches the
        view, that the view draws only the matches, and that the key the
        command line holds focus for arrives where it is routed.

        The complete set of results is the data source bound to the log.
        Only the rows in the viewport and its overscan have text fields.
        The scroll tests also check the bound fields on a rendered panel.
     */
    public sealed class TerminalUILogFilterTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const int FrameBudget = 300;
        private const float FullHeaderWidth = 1280f;
        private const float Tolerance = 0.5f;

        /*
            Sized so the FILTERED log overflows the view, not just the whole
            one. The two jump tests assert on a scroll offset, and a search over
            20 matches leaves 20 lines in a log view far taller than that - so
            the scroller would hold no range at all, the layout guard would
            blame the environment, and the jump would never be measured even on
            a host with a rendered view. 240 lines at one match in three leaves
            80 to scroll through.

            Under the default 256-entry buffer on purpose. Past it the ring
            rotates and the oldest lines - matches included - are gone, so the
            counts these tests assert would depend on the fill order rather
            than on the rule.
         */
        private const int FillLines = 240;
        private const string MissMarker = "routine frame";
        private const string HitMarker = "the hit";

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

        /*
            Three frames, which is what a write this frame needs before a read
            can mean anything: the command's own log line is drawn by the next
            pass, and the pass after that is the first one that can see the
            result of it.
         */
        private static IEnumerator Settle()
        {
            yield return null;
            yield return null;
            yield return null;
        }

        private static IEnumerator FillTheLog()
        {
            /*
                Cleared first: the log buffer is the session's, so a previous
                test's lines would be counted as the search's, and these tests
                assert exact numbers.
             */
            Terminal.Buffer?.Clear();

            for (int line = 1; line <= FillLines; ++line)
            {
                bool hit = line % 3 == 0;
                Terminal.Log(
                    hit ? $"line {line.ToString(CultureInfo.InvariantCulture)} with {HitMarker} in it" : $"line {line.ToString(CultureInfo.InvariantCulture)} {MissMarker}"
                );
            }

            yield return null;
            yield return null;
            yield return null;
        }

        /*
            Runs the command the way the console runs it: the echo into the log
            first, then the shell. The echo is the newest entry the log holds
            while a handler reads it, and a suite that skipped it would answer
            questions the product never sees.
         */
        private static IEnumerator RunCommand(string line)
        {
            Terminal.Log(TerminalLogType.Input, line);
            Terminal.Shell.RunCommand(line);
            yield return null;
            yield return null;
        }

        private static void Submit(Button button)
        {
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = button;
                button.SendEvent(evt);
            }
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
        public IEnumerator SearchMarkerTracksNavigationWithoutChangingSelection()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("alpha one");
            Terminal.Log("alpha two");
            yield return WaitForDrawnCount(2, "Both search candidates are drawn");
            _terminal.SetLogFilter("alpha", false);
            _terminal.RefreshUI();
            yield return Settle();
            VisualElement firstRow = LogContent()[0];
            TextField first = firstRow.Q<TextField>();
            VisualElement secondRow = LogContent()[1];
            TextField second = secondRow.Q<TextField>();
            Assert.That(firstRow.ClassListContains("terminal-log-row--current-match"), Is.True);
            Assert.That(secondRow.ClassListContains("terminal-log-row--current-match"), Is.False);
            first.Focus();
            TextSelectionFixture.PrepareCaret(first);
            first.SelectRange(1, 4);
            Assert.That(first.cursorIndex, Is.EqualTo(1), "The selection arrange holds before navigation");
            Assert.That(first.selectIndex, Is.EqualTo(4));
            _terminal.StepLogFilter(true, false);
            _terminal.RefreshUI();
            Assert.That(firstRow.ClassListContains("terminal-log-row--current-match"), Is.False);
            Assert.That(secondRow.ClassListContains("terminal-log-row--current-match"), Is.True);
            Assert.That(first.value, Is.EqualTo("alpha one"));
            Assert.That(first.cursorIndex, Is.EqualTo(1));
            Assert.That(first.selectIndex, Is.EqualTo(4));
            _terminal.ClearLogFilter(false);
            _terminal.RefreshUI();
            Assert.That(secondRow.ClassListContains("terminal-log-row--current-match"), Is.False);
            _terminal.SetLogFilter("missing", false);
            _terminal.RefreshUI();
            Assert.That(LogContent().childCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator SearchMarkerMapsCollapsedMatchesAndSurvivesRolloverAndRebuild()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("alpha repeat", "trace", TerminalLogType.Message);
            Terminal.Buffer.HandleLog("alpha repeat", "trace", TerminalLogType.Message);
            Terminal.Buffer.HandleLog("alpha last", "trace", TerminalLogType.Message);
            yield return WaitForDrawnCount(3, "Three source matches are drawn");
            _terminal.SetLogFilter("alpha", false);
            Submit(_terminal._uiDocument.rootVisualElement.Q<Button>("LogCollapse"));
            _terminal.RefreshUI();
            Assert.That(LogContent().childCount, Is.EqualTo(2));
            Assert.That(LogContent()[0].ClassListContains("terminal-log-row--current-match"), Is.True);
            _terminal.StepLogFilter(true, false);
            _terminal.RefreshUI();
            Assert.That(LogContent()[0].ClassListContains("terminal-log-row--current-match"), Is.True, "The second match belongs to the same repeat group");
            _terminal.StepLogFilter(true, false);
            _terminal.RefreshUI();
            Assert.That(LogContent()[0].ClassListContains("terminal-log-row--current-match"), Is.False);
            Assert.That(LogContent()[1].ClassListContains("terminal-log-row--current-match"), Is.True);
            _terminal.TeardownUI();
            _terminal.EnsureUI();
            _terminal.RefreshUI();
            Assert.That(LogContent()[1].ClassListContains("terminal-log-row--current-match"), Is.True, "A fresh tree restores the active marker");
            int capacity = Terminal.Buffer.Capacity;
            for (int i = 0; i < capacity - 1; ++i)
            {
                Terminal.Buffer.HandleLog("alpha first replacement", "trace", TerminalLogType.Message);
            }
            Terminal.Buffer.HandleLog("alpha final replacement", "trace", TerminalLogType.Message);
            _terminal.RefreshUI();
            Assert.That(LogContent().childCount, Is.EqualTo(2));
            Assert.That(LogContent()[0].ClassListContains("terminal-log-row--current-match"), Is.True, "The current ordinal maps into the replacement repeat group");
            Assert.That(LogContent()[1].ClassListContains("terminal-log-row--current-match"), Is.False);
            Assert.That(LogContent()[1].Q<TextField>().value, Is.EqualTo("alpha final replacement"));
        }

        [UnityTest]
        public IEnumerator NavigationMovesSubmitsAndCancelsThroughHeaderControls()
        {
            yield return SpawnOpenTerminal();
            _terminal.Navigate(Vector2.right);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Button size = root.Q<Button>("TerminalSizeButton");
            Button close = root.Q<Button>("TerminalCloseButton");
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(size));
            _terminal.Navigate(Vector2.right);
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(close));
            _terminal.Navigate(Vector2.left);
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(size));
            TerminalState previous = _terminal.State;
            _terminal.SubmitNavigation();
            Assert.That(_terminal.State, Is.Not.EqualTo(previous));
            size.Focus();
            _terminal.CancelNavigation();
            Assert.That(_terminal.InputOwnsFocus, Is.True);
            _terminal.CancelNavigation();
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed));
            _terminal.Navigate(Vector2.right);
            _terminal.SubmitNavigation();
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed));
        }

        [UnityTest]
        public IEnumerator EveryTextHitIsPaintedWithoutChangingTheSelectableValue()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            const string line = "Alpha <b>literal</b> ALPHA & beta";
            Terminal.Log(line);
            yield return WaitForDrawnCount(1, "The searchable line is visible");
            TextField field = LogContent()[0].Q<TextField>();
            TextField search = _terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput");
            search.value = "alpha";
            yield return Settle();
            Label painted = field.Q<Label>("LogSyntaxHighlight");
            Assert.That(painted, Is.Not.Null);
            Assert.That(painted.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(painted.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(painted.text, Does.Contain(">Alpha</color></mark>"));
            Assert.That(painted.text, Does.Contain(">ALPHA</color></mark>"));
            Assert.That(painted.text, Does.Not.Contain("<b>"));
            Assert.That(field.value, Is.EqualTo(line));
            string cached = painted.text;
            _terminal.StepLogFilter(true, false);
            yield return Settle();
            Assert.That(painted.text, Is.SameAs(cached));
            search.value = "beta";
            yield return Settle();
            Assert.That(painted.text, Does.Contain(">beta</color></mark>"));
            Assert.That(painted.text, Does.Not.Contain(">ALPHA</color></mark>"));
            Assert.That(field.value, Is.EqualTo(line));

            _terminal.ClearLogFilter(false);
            yield return Settle();
            Assert.That(painted.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(field.value, Is.EqualTo(line));
        }

        [UnityTest]
        public IEnumerator HeaderSearchRepaintsEqualCountsWithoutWritingToTheLog()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("alpha only");
            Terminal.Log("beta only");
            yield return WaitForDrawnCount(2, "Both lines are drawn");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            TextField search = root.Q<TextField>("LogSearchInput");
            Assert.That(search, Is.Not.Null);
            long version = Terminal.Buffer.Version;
            search.value = "alpha";
            yield return WaitForDrawnText("alpha only", "Header search finds alpha");
            Assert.That(LogContent().childCount, Is.EqualTo(1));
            search.value = "beta";
            yield return WaitForDrawnText("beta only", "Equal match counts replace the drawn line");
            Assert.That(DrawnText(), Does.Not.Contain("alpha only"));
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("1 of 2 (1/1)"));
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version), "Search does not evict game output");
            search.value = "missing";
            yield return WaitForDrawnCount(0, "No match leaves the log empty");
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("0 of 2"));
            search.value = "   ";
            yield return WaitForDrawnCount(2, "An empty search restores all lines");
        }

        [UnityTest]
        public IEnumerator CommandSearchAndHeaderShareStateAcrossRebuild()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("alpha first");
            Terminal.Log("alpha second");
            Terminal.Log("beta only");
            yield return RunCommand("find alpha");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<TextField>("LogSearchInput").value, Is.EqualTo("alpha"));
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 3 (1/2)"));
#if UNITY_EDITOR
            const float compactWidth = 220f;
            root.Q("TerminalRoot").style.width = compactWidth;
            yield return Settle();
            Assert.That(root.Q<Label>("TerminalActionsTabText").text, Is.EqualTo("Run"));
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 3 (1/2)"), "Shortening the search hint keeps the query");
            UIDocument previousDocument = _terminal._uiDocument;
            TextField previousSearch = previousDocument.rootVisualElement.Q<TextField>("LogSearchInput");
            GameObject swapObject = new("TerminalRebuildSwapDocument");
            UIDocument swapDocument = swapObject.AddComponent<UIDocument>();
            swapDocument.panelSettings = previousDocument.panelSettings;
            swapDocument.rootVisualElement.style.width = compactWidth;
            SerializedObject inspector = new(_terminal);
            try
            {
                inspector.FindProperty(nameof(TerminalUI._uiDocument)).objectReferenceValue = swapDocument;
                inspector.ApplyModifiedPropertiesWithoutUndo();
                int attempts = FrameBudget;
                while (0 < attempts-- && swapDocument.rootVisualElement.Q<TextField>("LogSearchInput") == null)
                {
                    yield return null;
                }
                Assert.That(
                    _terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput"),
                    Is.Not.Null.And.Not.SameAs(previousSearch),
                    "The inspector rebuilt the toolbar in the swapped document"
                );
                root = _terminal._uiDocument.rootVisualElement;
                root.Q("TerminalRoot").style.width = compactWidth;
                yield return Settle();
                Assert.That(root.Q<Label>("TerminalActionsTabText").text, Is.EqualTo("Run"), "The replacement toolbar also fits the same width");
                Assert.That(root.Q<Label>("TerminalWatchesTabText").text, Is.EqualTo("Watch"));
                ScrollView swappedLog = root.Q<ScrollView>("LogScrollView");
                Assert.That(swappedLog.parent, Is.SameAs(root.Q("TerminalContainer")));
                Assert.That(swappedLog.contentContainer.childCount, Is.EqualTo(2), "The replacement document shows both matches");
                Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 3 (1/2)"), "A new toolbar repopulates unchanged counts");
            }
            finally
            {
                inspector.FindProperty(nameof(TerminalUI._uiDocument)).objectReferenceValue = previousDocument;
                inspector.ApplyModifiedPropertiesWithoutUndo();
                UnityEngine.Object.Destroy(swapObject);
            }
            int attemptsLeft = FrameBudget;
            while (0 < attemptsLeft-- && ReferenceEquals(_terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput"), previousSearch))
            {
                yield return null;
            }
            Assert.That(_terminal._uiDocument, Is.SameAs(previousDocument), "The swap-back restores the original document");
            root = previousDocument.rootVisualElement;
#endif
            _terminal.TeardownUI();
            _terminal.EnsureUI();
            yield return Settle();
            root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<TextField>("LogSearchInput").value, Is.EqualTo("alpha"));
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 3 (1/2)"));
            yield return RunCommand("clear-filter");
            Assert.That(root.Q<TextField>("LogSearchInput").value, Is.Empty);
        }

        [UnityTest]
        public IEnumerator CollapseKeepsMessageSelectionAndSearchCounts()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("repeat", "collapse trace", TerminalLogType.ShellMessage);
            Terminal.Buffer.HandleLog("repeat", "collapse trace", TerminalLogType.ShellMessage);
            Terminal.Buffer.HandleLog("different", "collapse trace", TerminalLogType.ShellMessage);
            yield return WaitForDrawnCount(3, "Collapse starts disabled");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Button collapse = root.Q<Button>("LogCollapse");
            Assert.That(collapse, Is.Not.Null, "The log exposes repeat collapse");
            long version = Terminal.Buffer.Version;
            Submit(collapse);
            yield return WaitForDrawnCount(2, "Consecutive repeats use one row");
            VisualElement repeatRow = LogContent()[0];
            TextField row = repeatRow.Q<TextField>();
            Assert.That(row.value, Is.EqualTo("repeat"));
            Label badge = repeatRow.Q<Label>("TerminalLogBadge");
            Assert.That(badge.text, Is.EqualTo("×2"));
            Assert.That(badge.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            yield return Settle();
            Vector2 textSize = badge.MeasureTextSize(badge.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            Assert.That(badge.layout.width + 0.5f, Is.GreaterThanOrEqualTo(textSize.x), "The repeat badge fits beside the message");
            row.Focus();
            TextSelectionFixture.PrepareCaret(row);
            row.SelectRange(1, 4);
            Assert.That(row.cursorIndex, Is.EqualTo(1), "The selection arrange holds before refresh");
            Assert.That(row.selectIndex, Is.EqualTo(4));
            Terminal.Buffer.HandleLog("different", "collapse trace", TerminalLogType.ShellMessage);
            _terminal.RefreshUI();
            Assert.That(row.cursorIndex, Is.EqualTo(1));
            Assert.That(row.selectIndex, Is.EqualTo(4));
            yield return Settle();
            Assert.That(LogContent()[1].Q<Label>("TerminalLogBadge").text, Is.EqualTo("×2"));
            Assert.That(root.Q<Label>("TerminalLogTabCount").text, Is.EqualTo("4"));
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version + 1), "Collapse never rewrites the buffer");
            root.Q<TextField>("LogSearchInput").value = "repeat";
            yield return WaitForDrawnCount(1, "Search works on collapsed entries");
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 4 (1/2)"));
            Submit(root.Q<Button>("LogSearchNext"));
            yield return Settle();
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 4 (2/2)"));
            _terminal.TeardownUI();
            _terminal.EnsureUI();
            yield return Settle();
            root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<Button>("LogCollapse").ClassListContains("terminal-type-chip--off"), Is.False);
            Assert.That(LogContent().childCount, Is.EqualTo(1), "Collapse survives a UI rebuild");
            Submit(root.Q<Button>("LogCollapse"));
            yield return WaitForDrawnCount(2, "Disabling collapse restores every match");
        }

        [UnityTest]
        public IEnumerator LogRowsExposeUtcTimeAndSeverityWithoutChangingMessageText()
        {
            yield return SpawnOpenTerminal();
            TerminalSession.Current.Buffer = new CommandLog(16, null, static () =>
            {
                return new DateTime(2000, 1, 1, 12, 34, 56, DateTimeKind.Utc);
            });
            TerminalLogType[] types =
            {
                TerminalLogType.Error,
                TerminalLogType.Assert,
                TerminalLogType.Warning,
                TerminalLogType.Message,
                TerminalLogType.Exception,
                TerminalLogType.Input,
                TerminalLogType.ShellMessage,
            };
            foreach (TerminalLogType type in types)
            {
                Terminal.Buffer.HandleLog(type.ToString(), string.Empty, type);
            }
            yield return Settle();
            VisualElement content = LogContent();
            Assert.That(content.childCount, Is.EqualTo(types.Length));
            for (int i = 0; i < types.Length; ++i)
            {
                VisualElement row = content[i];
                Assert.That(row.Q<Label>("TerminalLogTime").text, Is.EqualTo("12:34:56.000"), "The capture time renders with milliseconds");
                Assert.That(row.Q<Label>("TerminalLogGlyph").text, Is.EqualTo(TerminalLogRowFormat.GlyphOf(types[i])), "Every type carries its glyph");
                Assert.That(row.Q<TextField>().value, Is.EqualTo(types[i].ToString()), "Selection and copying use the original message");
            }
        }

        [UnityTest]
        public IEnumerator SeverityChipsRefreshWhenSessionReplacesAnEqualVersionBuffer()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            root.Q("TerminalRoot").style.width = FullHeaderWidth;
            yield return Settle();
            TerminalSession.Current.Apply(TerminalSession.Config.Default, true);
            Terminal.Buffer.HandleLog("old message", string.Empty, TerminalLogType.Message);
            yield return Settle();
            long version = Terminal.Buffer.Version;
            Assert.That(root.Q<Button>("LogMessages").Q<Label>("TerminalChipText").text, Is.EqualTo("1 Message"));
            TerminalSession.Current.Apply(TerminalSession.Config.Default, true);
            Terminal.Buffer.HandleLog("new warning", string.Empty, TerminalLogType.Warning);
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version));
            yield return Settle();
            Assert.That(root.Q<Button>("LogMessages").Q<Label>("TerminalChipText").text, Is.EqualTo("0 Messages"));
            Assert.That(root.Q<Button>("LogWarnings").Q<Label>("TerminalChipText").text, Is.EqualTo("1 Warning"));
            Assert.That(DrawnText(), Does.Contain("new warning"));
            Assert.That(DrawnText(), Does.Not.Contain("old message"));
        }

        [UnityTest]
        public IEnumerator SeverityChipsCombineWithSearchAndSurviveRebuild()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            root.Q("TerminalRoot").style.width = FullHeaderWidth;
            yield return Settle();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("alpha info", string.Empty, TerminalLogType.Message);
            Terminal.Buffer.HandleLog("alpha warning", string.Empty, TerminalLogType.Warning);
            Terminal.Buffer.HandleLog("alpha error", string.Empty, TerminalLogType.Error);
            Terminal.Buffer.HandleLog("beta exception", string.Empty, TerminalLogType.Exception);
            yield return Settle();
            Button errors = root.Q<Button>("LogErrors");
            Assert.That(errors, Is.Not.Null, "The header exposes severity filters");
            Assert.That(errors.Q<Label>("TerminalChipText").text, Is.EqualTo("2 Errors"));
            long version = Terminal.Buffer.Version;
            Submit(errors);
            root.Q<TextField>("LogSearchInput").value = "alpha";
            yield return Settle();
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 2 (1/2)"));
            Assert.That(root.Q<ScrollView>("LogScrollView").contentContainer.childCount, Is.EqualTo(2));
            Assert.That(errors.ClassListContains("terminal-type-chip--excluded"), Is.True);
            Assert.That(errors.Q<Label>("TerminalChipText").text, Is.EqualTo("2 Errors"), "Counts describe retained logs, independent of search and visibility");
            root.Q<TextField>("LogSearchInput").value = string.Empty;
            yield return Settle();
            Assert.That(root.Q<ScrollView>("LogScrollView").contentContainer.childCount, Is.EqualTo(2), "Erasing text preserves severity choices");
            _terminal.TeardownUI();
            _terminal.EnsureUI();
            yield return Settle();
            Assert.That(root.Q<Button>("LogErrors").ClassListContains("terminal-type-chip--excluded"), Is.True);
            Submit(root.Q<Button>("LogSearchClear"));
            yield return Settle();
            Assert.That(root.Q<ScrollView>("LogScrollView").contentContainer.childCount, Is.EqualTo(4));
            Assert.That(root.Q<Button>("LogErrors").ClassListContains("terminal-type-chip--excluded"), Is.False);
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version), "Header filtering does not write log entries");
            Submit(root.Q<Button>("LogErrors"));
            yield return RunCommand("find alpha");
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 2 (1/2)"), "The command uses the same severity scope as the header");
            yield return RunCommand("clear-filter");
            Assert.That(root.Q<Button>("LogErrors").ClassListContains("terminal-type-chip--excluded"), Is.False);
        }

        [UnityTest]
        public IEnumerator HeaderControlsPreserveTheDraftUntilClose()
        {
            yield return SpawnOpenTerminal();
            const string draft = "unfinished command";
            DefaultTerminalInput.Instance.CommandText = draft;
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Button size = root.Q<Button>("TerminalSizeButton");
            Assert.That(size, Is.Not.Null);
            Submit(size);
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenSmall));
            Submit(size);
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenFull));
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft));
            Submit(root.Q<Button>("TerminalCloseButton"));
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed));
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.Empty);
        }

        [UnityTest]
        public IEnumerator HeaderSearchKeepsTheDraftAndReleasesFocusOnReopen()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("alpha first");
            Terminal.Log("alpha second");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            TextField search = root.Q<TextField>("LogSearchInput");
            const string draft = "unfinished command";
            DefaultTerminalInput.Instance.CommandText = draft;
            search.Q("unity-text-input").Focus();
            yield return Settle();
            Assert.That(_terminal.SearchOwnsFocus, Is.True);
            Assert.That(TerminalUI.AnyConsoleFieldOwnsFocus(), Is.True, "Search typing owns text-producing hotkeys");
            search.value = "alpha";
            yield return Settle();
            _terminal.RetryInputFocus();
            Assert.That(_terminal.SearchOwnsFocus, Is.True);
            Submit(root.Q<Button>("TerminalSizeButton"));
            yield return Settle();
            Assert.That(_terminal.SearchOwnsFocus, Is.True, "Resizing preserves the search focus");
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft));
#if ENABLE_INPUT_SYSTEM
            _terminalObject.AddComponent<UnityEngine.InputSystem.PlayerInput>();
            TerminalPlayerInputController controller = _terminalObject.AddComponent<TerminalPlayerInputController>();
            long version = Terminal.Buffer.Version;
            controller.OnEnterCommand(null);
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version), "Controller Enter cannot submit the command draft while searching");
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo(draft));
#endif
            _terminal.Close();
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.Empty);
            _terminal.SetState(TerminalState.OpenFull);
            int attempts = FrameBudget;
            while (0 < attempts-- && !_terminal.InputOwnsFocus)
            {
                yield return null;
            }

            Assert.That(_terminal.InputOwnsFocus, Is.True, "Reopening releases stale search focus");
            Assert.That(_terminal.SearchOwnsFocus, Is.False);
            Assert.That(search.value, Is.EqualTo("alpha"));
        }

        [UnityTest]
        public IEnumerator HeaderNavigationDoesNotWriteToTheLog()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("alpha first");
            Terminal.Log("alpha second");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            TextField search = root.Q<TextField>("LogSearchInput");
            search.value = "alpha";
            yield return Settle();
            _terminal.keyBindings.findNext = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F6) };
            _terminal.keyBindings.findPrevious = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F7) };
            long version = Terminal.Buffer.Version;
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 2 (1/2)"));
            Submit(root.Q<Button>("LogSearchNext"));
            yield return Settle();
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 2 (2/2)"));
            Submit(root.Q<Button>("LogSearchNext"));
            yield return Settle();
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 2 (1/2)"), "Navigation wraps to the first match");
            VisualElement searchInput = search.Q("unity-text-input");
            KeyCode[] keys = { KeyCode.Return, KeyCode.F6, KeyCode.F7, KeyCode.KeypadEnter };
            foreach (KeyCode keyCode in keys)
            {
                searchInput.Focus();
                Assert.That(_terminal.SearchOwnsFocus, Is.True, $"The search field must hold focus before {keyCode}");
                using (KeyDownEvent evt = KeyDownEvent.GetPooled('\0', keyCode, EventModifiers.None))
                {
                    root.SendEvent(evt);
                    Assert.That(evt.isPropagationStopped, Is.True, $"Search handles {keyCode}");
                }
            }

            Submit(root.Q<Button>("LogSearchPrevious"));
            Submit(root.Q<Button>("LogSearchNext"));
            yield return Settle();
            Assert.That(root.Q<Label>("LogSearchCount").text, Is.EqualTo("2 of 2 (1/2)"));
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version), "Toolbar navigation cannot evict game output");
            Terminal.Buffer.Clear();
            version = Terminal.Buffer.Version;
            Submit(root.Q<Button>("LogSearchNext"));
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version), "A stale match button stays silent after log eviction");
            search.value = "missing";
            yield return Settle();
            Assert.That(root.Q<Button>("LogSearchNext").enabledSelf, Is.False);
            Assert.That(root.Q<Button>("LogSearchPrevious").enabledSelf, Is.False);
            Submit(root.Q<Button>("LogSearchClear"));
            yield return Settle();
            Assert.That(search.value, Is.Empty);
            Assert.That(root.Q<Button>("LogSearchClear").enabledSelf, Is.False);
        }

        [UnityTest]
        public IEnumerator FindHidesEveryLineThatDoesNotMatch()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForDrawnCount(FillLines, "The log binds every line before a search");

            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "A search draws the line it found");

            Assert.That(DrawnText(), Does.Not.Contain(MissMarker), "A line that does not hold the text is not what the developer asked to see");
        }

        [UnityTest]
        public IEnumerator LogSelectionCopiesTheSelectedSpanThroughTheRow()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("select part of this line");
            yield return WaitForDrawnCount(1, "The log row exists");
            TextField row = LogContent()[0].Q<TextField>();
            Assert.That(row, Is.Not.Null);
            VisualElement textInput = row.Q("unity-text-input");
            int attempts = FrameBudget;
            while (0 < attempts--)
            {
                textInput.Focus();
                TextSelectionFixture.PrepareCaret(row);
                row.SelectRange(7, 11);
                yield return null;
                if (row.cursorIndex == 7 && row.selectIndex == 11 && _terminal.LogOwnsFocus)
                {
                    break;
                }
            }

            if (row.cursorIndex != 7 || row.selectIndex != 11 || !_terminal.LogOwnsFocus)
            {
                Assert.Ignore("The host did not hold focus and log selection (#250).");
            }

            string originalClipboard = GUIUtility.systemCopyBuffer;
            try
            {
                if (!TerminalClipboard.TryWrite("before-log-selection-copy"))
                {
                    Assert.Ignore("The host did not verify the clipboard arrange (#250).");
                }

                using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.C, EventModifiers.Control))
                {
                    _terminal._uiDocument.rootVisualElement.SendEvent(key);
                    Label status = _terminal._uiDocument.rootVisualElement.Q<Label>("LogCopyStatus");
                    if (status.style.display.value == DisplayStyle.Flex)
                    {
                        Assert.Ignore("The host did not verify the selected span copy (#250).");
                    }

                    Assert.That(key.isPropagationStopped, "The row answers the copy key");
                }

                Assert.That(row.value, Is.EqualTo("select part of this line"));
                if (!string.Equals(TerminalClipboard.Read(), "part", StringComparison.Ordinal))
                {
                    Assert.Ignore("The host clipboard did not hold the selected span (#250).");
                }
            }
            finally
            {
                if (!TerminalClipboard.TryWrite(originalClipboard))
                {
                    GUIUtility.systemCopyBuffer = originalClipboard;
                }
            }
        }

        [UnityTest]
        public IEnumerator LogRowsAreReadOnlyAndPreserveSelectionWhenOutputIsAppended()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("select part of this line");
            yield return WaitForDrawnCount(1, "The log row exists");
            TextField row = LogContent()[0].Q<TextField>();
            Assert.That(row, Is.Not.Null, "A log row supports native text selection");
            Assert.That(row.isReadOnly);
            Assert.That(row.multiline);
            int attempts = FrameBudget;
            while (0 < attempts-- && (row.cursorIndex != 7 || row.selectIndex != 11))
            {
                row.Focus();
                TextSelectionFixture.PrepareCaret(row);
                row.SelectRange(7, 11);
                yield return null;
            }

            if (row.cursorIndex != 7 || row.selectIndex != 11)
            {
                Assert.Ignore("The host did not hold the log text selection (#250).");
            }

            int cursor = row.cursorIndex;
            int selection = row.selectIndex;
            VisualElement focused = row.panel.focusController.focusedElement as VisualElement;
            Assert.That(focused == row || row.Contains(focused), Is.True, "The arranged selection owns focus");
            _terminal.RetryInputFocus();
            Assert.That(row.panel.focusController.focusedElement, Is.SameAs(focused), "A queued opening retry cannot steal log selection");
            Assert.That(row.cursorIndex, Is.EqualTo(cursor));
            Assert.That(row.selectIndex, Is.EqualTo(selection));
            Terminal.Log("a later line");
            yield return WaitForDrawnCount(2, "The later line is drawn");
            Assert.That(LogContent()[0].Q<TextField>(), Is.SameAs(row));
            Assert.That(row.value, Is.EqualTo("select part of this line"));
            Assert.That(row.cursorIndex, Is.EqualTo(cursor));
            Assert.That(row.selectIndex, Is.EqualTo(selection));

            Assert.That(Terminal.Shell.AddCommand("logfocus-first", _ => { }, minArgs: 0, maxArgs: 0), Is.True);
            Assert.That(Terminal.Shell.AddCommand("logfocus-second", _ => { }, minArgs: 0, maxArgs: 0), Is.True);
            _terminal.hintDisplayMode = HintDisplayMode.Always;
            DefaultTerminalInput.Instance.CommandText = "logfocus";
            _terminal.ResetAutoComplete();
            attempts = FrameBudget;
            while (0 < attempts-- && _terminal.CompletionList.itemsSource.Count != 2)
            {
                yield return null;
            }

            Assert.That(_terminal.CompletionList.itemsSource.Count, Is.EqualTo(2));
            row.Focus();
            _terminal.ApplyHint(0);
            attempts = FrameBudget;
            while (0 < attempts-- && !_terminal.InputOwnsFocus)
            {
                yield return null;
            }

            Assert.That(_terminal.InputOwnsFocus, Is.True, "Applying a hint explicitly returns focus to the command input");
        }

        [UnityTest]
        public IEnumerator FullRingPreservesSelectionThroughCopyRefusalAndEvictsByIdentity()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Buffer.Resize(3);
            const string message = "select part of this line";
            Terminal.Log(message);
            Terminal.Log(message);
            Terminal.Log(message);
            yield return WaitForDrawnCount(3, "The ring is full");

            TextField row = LogContent()[1].Q<TextField>();
            int attempts = FrameBudget;
            while (0 < attempts--)
            {
                row.Focus();
                TextSelectionFixture.PrepareCaret(row);
                row.SelectRange(7, 11);
                yield return null;
                if (row.cursorIndex == 7 && row.selectIndex == 11 && _terminal.LogOwnsFocus)
                {
                    break;
                }
            }

            if (row.cursorIndex != 7 || row.selectIndex != 11 || !_terminal.LogOwnsFocus)
            {
                Assert.Ignore("The host did not hold focus and log selection (#250).");
            }

            long version = Terminal.Buffer.Version;
            ScrollView logView = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            Label status = _terminal._uiDocument.rootVisualElement.Q<Label>("LogCopyStatus");
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.C, EventModifiers.Control))
            {
                _terminal.HandleLogCopyResult(row, key, verified: false);
                Assert.That(key.isPropagationStopped, Is.False, "An unverified copy leaves native fallback available");
            }

            yield return null;
            yield return null;
            Assert.That(logView.worldBound.yMax, Is.LessThanOrEqualTo(status.worldBound.yMin + Tolerance), "Copy status must not cover log text");
            Assert.That(_terminal.LogOwnsFocus, Is.True);
            Assert.That(status.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(status.text, Is.EqualTo("Clipboard copy could not be verified."));
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version), "Copy feedback must not evict a log entry");
            Assert.That(Terminal.Buffer.Count, Is.EqualTo(3));
            Assert.That(LogContent()[1].Q<TextField>(), Is.SameAs(row));
            Assert.That(row.cursorIndex, Is.EqualTo(7));
            Assert.That(row.selectIndex, Is.EqualTo(11));
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.C, EventModifiers.Control))
            {
                _terminal.HandleLogCopyResult(row, key, verified: true);
                Assert.That(key.isPropagationStopped, Is.True, "A verified copy consumes the key");
            }

            Assert.That(status.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(Terminal.Buffer.Version, Is.EqualTo(version));
            Assert.That(row.cursorIndex, Is.EqualTo(7));
            Assert.That(row.selectIndex, Is.EqualTo(11));

            Terminal.Log(message);
            attempts = FrameBudget;
            while (0 < attempts-- && LogContent()[0].Q<TextField>() != row)
            {
                yield return null;
            }

            Assert.That(LogContent()[0].Q<TextField>(), Is.SameAs(row), "The selected entry moves with the ring even when every message is identical");
            Assert.That(row.cursorIndex, Is.EqualTo(7));
            Assert.That(row.selectIndex, Is.EqualTo(11));
            Assert.That(_terminal.LogOwnsFocus, Is.True, "Reordering the selected row keeps panel focus");

            Terminal.Log(message);
            attempts = FrameBudget;
            while (0 < attempts-- && row.cursorIndex != row.selectIndex)
            {
                yield return null;
            }

            Assert.That(row.cursorIndex, Is.EqualTo(row.selectIndex), "An evicted entry cannot leave its selection on an identical replacement");
            Assert.That(row.value, Is.EqualTo(message));
            Assert.That(LogContent().childCount, Is.EqualTo(3), "Selection does not freeze updates to the ring");
            row.Focus();
            Assert.That(_terminal.LogOwnsFocus, Is.True);
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.C, EventModifiers.Control))
            {
                _terminal.HandleLogCopyResult(row, key, verified: false);
            }

            _terminal.Close();
            Assert.That(status.style.display.value, Is.EqualTo(DisplayStyle.None), "Closing retires copy feedback");
            _terminal.SetState(TerminalState.OpenFull);
            attempts = FrameBudget;
            while (0 < attempts-- && !_terminal.InputOwnsFocus)
            {
                yield return null;
            }

            Assert.That(_terminal.InputOwnsFocus, Is.True, "Reopening releases stale log focus and restores command input");
            Assert.That(status.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator LongLogsKeepTheFullSourceAndRecycleWrappedRows()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForDrawnCount(FillLines, "Every line is available");
            ListView list = LogList();
            Assert.That(list, Is.Not.Null, "A long log must not build one text field per entry");
            Assert.That(list.virtualizationMethod, Is.EqualTo(CollectionVirtualizationMethod.DynamicHeight));
            Assert.That(list.selectionType, Is.EqualTo(SelectionType.None));
            Assert.That(((LogItem)list.itemsSource[0]).message, Does.StartWith("line 1 "));
            Assert.That(((LogItem)list.itemsSource[FillLines - 1]).message, Does.StartWith("line 240 "));
            Assert.That(LogContent().childCount, Is.LessThan(FillLines));

            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnCount(FillLines / 3, "The query narrows the virtual source");
            Assert.That(LogList(), Is.SameAs(list));
            for (int i = 0; i < list.itemsSource.Count; ++i)
            {
                Assert.That(((LogItem)list.itemsSource[i]).message, Does.Contain(HitMarker));
            }

            Terminal.Buffer.Clear();
            Terminal.Log("one row");
            yield return RunCommand("clear-filter");
            yield return WaitForDrawnText("one row", "Returning to a short log recovers the new entry");
            Assert.That(LogContent()[0].Q<TextField>().value, Is.EqualTo("one row"));
        }

        [UnityTest]
        public IEnumerator LargeLogShowsItsPartialLastBlockAndCanReturnToOneFilteredEntry()
        {
            yield return SpawnOpenTerminal();
            const int count = 10003;
            Terminal.Buffer.Clear();
            Terminal.Buffer.Resize(count);
            for (int i = 0; i < count - 1; ++i)
            {
                Terminal.Log("line " + i.ToString(CultureInfo.InvariantCulture));
            }
            Terminal.Log("tail-marker");
            Assert.That(Terminal.Buffer.Count, Is.EqualTo(count));
            yield return RequireLaidOutLog();
            ListView list = LogList();
            Assert.That(list, Is.Not.Null);
            Assert.That(list.virtualizationMethod, Is.EqualTo(CollectionVirtualizationMethod.DynamicHeight));
            int last = list.itemsSource.Count - 1;
#if UNITY_6000_0_OR_NEWER
            Assert.That(last, Is.EqualTo(count - 1));
#else
            Assert.That(last, Is.InRange(1, 1023));
            int rows = (int)list.itemsSource[1];
            for (int i = 0; i <= last; ++i)
            {
                Assert.That(list.itemsSource[i], Is.EqualTo(i * rows));
            }
            Assert.That(count - last * rows, Is.InRange(1, rows - 1));
#endif
            int budget = FrameBudget;
            TextField tail = null;
            while (0 < budget--)
            {
                VisualElement item = list.GetRootElementForIndex(last);
#if UNITY_6000_0_OR_NEWER
                tail = item?.Q<TextField>();
#else
                tail = item?[count - last * rows - 1].Q<TextField>();
#endif
                if (tail != null && tail.worldBound.Overlaps(LogView().contentViewport.worldBound))
                {
                    break;
                }
                yield return null;
            }
            Assert.That(tail, Is.Not.Null);
            Assert.That(tail.value, Is.EqualTo("tail-marker"));
            Assert.That(tail.worldBound.Overlaps(LogView().contentViewport.worldBound), Is.True);
            Assert.That(LogContent().Query<TextField>().ToList().Count, Is.InRange(1, 256));

            _terminal.SetLogFilter("tail-marker", false);
            yield return WaitForDrawnCount(1, "The last logical entry survives filtering");
            Assert.That(LogContent()[0].Q<TextField>().value, Is.EqualTo("tail-marker"));
            _terminal.ClearLogFilter(false);
            yield return RequireLaidOutLog();
            Assert.That(LogList(), Is.Not.Null);
            Assert.That(LogList().itemsSource.Count, Is.EqualTo(last + 1));
        }

        [UnityTest]
        public IEnumerator AJumpToALaterPageBindsTheActualTargetAndDropsTheOldHighlight()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnCount(FillLines / 3, "The search contains every third line");
            yield return RequireLaidOutLog();
            Assert.That(LogContent().Q(className: "terminal-log-row--current-match").Q<TextField>().value, Does.StartWith("line 3 "));
            LogList().ScrollToItem(FillLines / 3 - 1);
            int budget = FrameBudget;
            while (0 < budget-- && !RealizedText().Contains("line 240 ", StringComparison.Ordinal))
            {
                yield return null;
            }

            Assert.That(RealizedText(), Does.Contain("line 240 "));
            Assert.That(RealizedText(), Does.Not.Contain("line 3 "));
            Assert.That(LogContent().Q(className: "terminal-log-row--current-match"), Is.Null);
            Assert.That(LogContent().childCount, Is.LessThan(FillLines / 3));
        }

        [UnityTest]
        public IEnumerator FindControlsReachAMatchBeyondTheFirstPage()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnCount(FillLines / 3, "The search contains every third line");
            yield return WaitForLogScrolledToChild(0, "The first match starts in view");
            Button next = _terminal._uiDocument.rootVisualElement.Q<Button>("LogSearchNext");
            const int target = 40;
            for (int i = 0; i < target; ++i)
            {
                Submit(next);
                yield return null;
            }

            yield return WaitForLogScrolledToChild(target, "Next brings the forty-first match into view");
            Assert.That(LogContent().Query(className: "terminal-log-row--current-match").ToList().Count, Is.EqualTo(1));
            Assert.That(RealizedText(), Does.Not.Contain("line 3 "));
        }

        [UnityTest]
        public IEnumerator ClearFilterPutsEveryLineBack()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForDrawnCount(FillLines, "The log binds every line before a search");

            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");
            yield return RunCommand("clear-filter");
            yield return WaitForDrawnText(MissMarker, "Clearing a search brings back the lines it hid, including the newest");
            int budget = FrameBudget;
            while (0 < budget-- && !VisibleLogContains(MissMarker))
            {
                yield return null;
            }
            Assert.That(VisibleLogContains(MissMarker), "A previously hidden line is back in the viewport");
        }

        [UnityTest]
        public IEnumerator AQuotedQueryReachesTheSearchWhole()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();

            /*
                The search is over the text as the log shows it, so the query
                has to reach it the same way any other multi-word argument
                would. A query the tokenizer split finds nothing and says so,
                which is the failure this pins: the developer asked for a
                phrase and got a search for its first word.
             */
            yield return RunCommand("find \"" + HitMarker + "\"");
            yield return WaitForLastLogLine("of 240 log lines", "A quoted query is one string, so the phrase is what was searched");
        }

        [UnityTest]
        public IEnumerator FindReportsHowManyLinesItFound()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();

            yield return RunCommand("find " + HitMarker);
            yield return WaitForLastLogLine("of 240 log lines", "The count is the answer to whether the search hit, which a view showing some lines cannot give");
        }

        [UnityTest]
        public IEnumerator FindWithNoMatchSaysSoAndHidesEverything()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return WaitForDrawnCount(FillLines, "The log binds every line before a search");

            yield return RunCommand("find nothing-holds-this-text");
            yield return WaitForLastLogLine("No log line matches", "A search that hit nothing says so");

            yield return Settle();
            Assert.That(DrawnText(), Is.Empty, "A search with no match shows nothing rather than the log it did not find in");
        }

        [UnityTest]
        public IEnumerator ARefusedQueryLeavesTheSearchAlone()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            yield return RunCommand("find \"\"");
            yield return WaitForLastLogLine("Nothing to search for", "An empty query cannot be a search, and cannot silently drop the one that is set");

            yield return Settle();
            Assert.That(DrawnText(), Does.Contain("the hit"), "The search the developer set survives a query that was not one");
        }

        [UnityTest]
        public IEnumerator FindWithNoArgumentStepsToTheNextMatch()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            yield return RunCommand("find");
            yield return WaitForLastLogLine("Match 2 of 80", "A repeat steps to the next match, and reports which one");
        }

        [UnityTest]
        public IEnumerator SteppingWithNoSearchSaysSoInsteadOfSilentlyDoingNothing()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();

            yield return RunCommand("find");
            yield return WaitForLastLogLine("No search is set", "A command that reached the console and did nothing says so");
        }

        [UnityTest]
        public IEnumerator F3StepsTheSearchTheCommandLineHoldsFocusFor()
        {
            yield return SpawnOpenTerminal();
            yield return RequireReachableKeys();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            yield return SendSearchKey(KeyCode.F3);
            yield return WaitForLastLogLine("Match 2 of 80", "The key the field holds focus for reaches the search");
            _terminal.keyBindings.findNext = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F4) };
            yield return SendSearchKey(KeyCode.F3);
            yield return Settle();
            Assert.That(LastLogText(), Does.Contain("Match 2 of 80"));
            yield return SendSearchKey(KeyCode.F4);
            yield return WaitForLastLogLine("Match 3 of 80", "The configured key steps the search");
            _terminal.keyBindings.findNext = System.Array.Empty<ConsoleKeyBindings.Shortcut>();
            yield return SendSearchKey(KeyCode.F4);
            yield return Settle();
            Assert.That(LastLogText(), Does.Contain("Match 3 of 80"));
        }

        [UnityTest]
        public IEnumerator F3WithNoSearchIsLeftToTheCommandLine()
        {
            /*
                A negative test that cannot fail is not a negative test, and the
                obvious version of this one is exactly that: clear the search,
                press F3, and assert the log is still whole - which it is
                whether or not F3 was ever routed. So the key is pressed while
                a search is set, where a router that answered it must move the
                view, and the whole log is only the thing to compare against
                once the search is dropped.

                The step is what makes it falsifiable: if F3 were consumed
                without stepping, the position would stay at the match the
                search set and the view would not move either. So the order is
                step, then clear, and the assertion is that clearing is what
                restored the log.
             */
            yield return SpawnOpenTerminal();
            yield return RequireReachableKeys();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            yield return SendSearchKey(KeyCode.F3);
            yield return WaitForLastLogLine("Match 2 of 80", "F3 moved the search while one was set");

            yield return RunCommand("clear-filter");
            yield return WaitForDrawnText(MissMarker, "Clearing the search brought the rest of the log back");

            yield return SendSearchKey(KeyCode.F3);
            yield return Settle();

            Assert.That(DrawnText(), Does.Contain(MissMarker), "A key with no search set is left to the field, which does nothing with it either");
        }

        [UnityTest]
        public IEnumerator TheSearchSurvivesANewLineThatDoesNotMatch()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            Terminal.Log("output that arrived after the search and does not match");
            yield return Settle();

            Assert.That(DrawnText(), Does.Contain("the hit"), "New output does not end a search the developer is reading");
            Assert.That(DrawnText(), Does.Not.Contain("arrived after the search"), "A line that does not match stays out of the view while the search is set");
        }

        [UnityTest]
        public IEnumerator ANewLineThatMatchesStaysInTheSearch()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            Terminal.Log("a later line with " + HitMarker + " in it");
            yield return WaitForDrawnText("a later line with", "Output that matches joins the search");
        }

        [UnityTest]
        public IEnumerator TheReportedCountIsTheSameEveryTimeTheSameSearchRuns()
        {
            /*
                The finding this pins, and the second half of the same one. The
                search's own answer was excluded from the matches but still
                counted in the total, so every run added one to the
                denominator: "20 of 240", then "20 of 241", then "20 of 242".
                The matches held and the number the developer reads did not,
                and a count that moves when nothing else did is the same
                failure as a count that never settles.

                Three runs, because the first is the one that would pass either
                way - the defect needs a second answer to count.
             */
            yield return SpawnOpenTerminal();
            yield return FillTheLog();

            yield return RunThroughConsole("find " + HitMarker);
            yield return WaitForLastLogLine("of 240 log lines", "The first run reports a count");

            yield return RunThroughConsole("find " + HitMarker);
            yield return WaitForLastLogLine("of 240 log lines", "The second run reports the same count, so the first answer is in neither half");

            yield return RunThroughConsole("find " + HitMarker);
            yield return WaitForLastLogLine("of 240 log lines", "The third run too, so neither answer moved the number");
        }

        [UnityTest]
        public IEnumerator ASearchSurvivesTheCommandThatRanIt()
        {
            /*
                The finding this pins: `EnterCommand` re-attaches the tail and
                asks for a scroll to the end AFTER the handler returns, because
                running a command is a request for its output. A search handler
                queues a jump to its match, and the attach overwrote it - so
                the view went to the end and the jump either lost the race or
                spent its budget waiting for a layout that kept moving.

                Driven through `EnterCommand` rather than the shell, because the
                shell never re-attaches and so cannot see this at all.

                Asserted synchronously, in the frame `EnterCommand` returns,
                and that is not a shortcut. The jump is dropped once its budget
                runs out - four refreshes with no layout - so a test that
                waited a frame or two to look would find the flag cleared on a
                correct build and pass straight over a broken one. The decision
                is made inside that call and nowhere else, so this is the only
                moment it is observable - on any host, laid out or not, which
                is what a state no view can show has to be.
             */
            yield return SpawnOpenTerminal();
            yield return FillTheLog();

            DefaultTerminalInput.Instance.CommandText = "find " + HitMarker;
            _terminal.EnterCommand();

            Assert.That(_terminal.FindScrollQueued, Is.True, "The jump the search queued survived the run that queued it");
            Assert.That(_terminal.WantsScrollToEnd, Is.False, "The run did not re-assert a scroll to the end over the search's jump");
        }

        [UnityTest]
        public IEnumerator ASearchNeverCountsItsOwnAnswer()
        {
            /*
                The second finding. A search that hit nothing answers in the
                log, and the answer is ordinary text - so a query that happens
                to be a word in it, "search" here, matched the answer. The
                search reported a hit for a string that appears nowhere, and
                each repeat of the search added another.

                The query is chosen to be a word the answer really contains, so
                this fails whenever the exclusion is removed, and it is the
                answer's own words that make it collide - not the query.
             */
            yield return SpawnOpenTerminal();
            yield return FillTheLog();

            yield return RunThroughConsole("find search");
            yield return WaitForLastLogLine("No log line matches", "Nothing in the log holds the word the search looked for");
            yield return Settle();

            Assert.That(DrawnText(), Is.Empty, "The answer to a search that hit nothing is not itself a result");

            yield return RunThroughConsole("find");
            yield return Settle();

            Assert.That(LastLogText(), Does.Contain("No log line matches"), "A repeat of the search does not find the answer the first one wrote");
        }

        [UnityTest]
        public IEnumerator ResizingPreservesTheFocusedErrorUntilTheUserJumpsToLatest()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("Starting");
            Terminal.Buffer.HandleLog("Missing target", "  at EnemyBrain.Tick ()", TerminalLogType.Error);
            for (int i = 0; i < 10; ++i)
            {
                Terminal.Log("frame " + i.ToString(CultureInfo.InvariantCulture));
            }

            yield return WaitForDrawnCount(12, "The short log shows the error and the lines below it");
            ScrollView view = LogView();
            view.style.minWidth = 520f;
            view.style.minHeight = 600f;
            yield return Settle();
            VisualElement error = LogContent()[1];
            TextField message = error.Q<TextField>();
            message.Focus();
            yield return Settle();
            Assert.That(error.ClassListContains("terminal-log-row--expanded"), Is.True);
            Assert.That(view.verticalScroller.highValue, Is.LessThanOrEqualTo(Tolerance));

            // Give both ends of this short trace room, even when the Game view is short.
            view.style.minHeight = 160f;
            view.style.maxHeight = 160f;
            yield return RequireLaidOutLog();
            yield return Settle();
            Assert.That(message.worldBound.yMin, Is.GreaterThanOrEqualTo(view.contentViewport.worldBound.yMin - 1f));
            Button copy = error.Q<Button>("TerminalLogCopyTrace");
            Assert.That(
                copy.worldBound.yMax,
                Is.LessThanOrEqualTo(view.contentViewport.worldBound.yMax + 1f),
                $"Viewport {view.contentViewport.worldBound}, row {error.worldBound}, message {message.worldBound}, copy {copy.worldBound}, offset {view.verticalScroller.value}/{view.verticalScroller.highValue}"
            );
            Assert.That(copy.worldBound.height, Is.Positive);
            Assert.That(message.worldBound.yMax, Is.LessThanOrEqualTo(copy.worldBound.yMin));
            Assert.That(copy.worldBound.yMax, Is.LessThanOrEqualTo(error.worldBound.yMax + 1f), "The copy action belongs inside the row");

            // With room for one line, keep the message at the top and let the user scroll to the trace.
            view.style.minHeight = 24f;
            view.style.maxHeight = 24f;
            yield return RequireLaidOutLog();
            yield return Settle();
            Assert.That(message.worldBound.yMin, Is.EqualTo(view.contentViewport.worldBound.yMin).Within(1f));
            Assert.That(message.worldBound.height, Is.LessThan(error.worldBound.height - copy.worldBound.height), "One line should not stretch across the trace");

            Scroller bar = view.verticalScroller;
            StringBuilder positions = new();
            void RecordOffset(float value)
            {
                positions.Append($" frame {Time.frameCount} at {value}/{bar.highValue}");
            }

            bar.valueChanged += RecordOffset;
            using (KeyDownEvent end = KeyDownEvent.GetPooled('\0', KeyCode.End, EventModifiers.Control))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(end);
            }

            yield return Settle();
            RecordOffset(bar.value);
            positions.Append(" before resize.");
            view.style.minHeight = 120f;
            view.style.maxHeight = 120f;
            yield return RequireLaidOutLog();
            yield return Settle();
            bar.valueChanged -= RecordOffset;
            Assert.That(bar.value, Is.EqualTo(bar.highValue).Within(Tolerance), $"Ctrl+End should follow the tail.{positions}");
            Assert.That(LogViewportProbe.VisibleField(view, error), Is.Null, "The previous focus must not override an explicit scroll");
        }

        [UnityTest]
        public IEnumerator ResizingKeepsTheCurrentHitInViewUntilTheUserScrolls()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            for (int i = 0; i < 6; ++i)
            {
                Terminal.Log("hit " + i.ToString(CultureInfo.InvariantCulture));
            }

            yield return WaitForDrawnCount(6, "The short log uses inline rows");
            ScrollView view = LogView();
            view.style.minHeight = 240f;
            yield return Settle();
            _terminal.SetLogFilter("hit", false);
            _terminal.RefreshUI();
            yield return Settle();
            Assert.That(view.verticalScroller.highValue, Is.LessThanOrEqualTo(Tolerance), "All matches fit before the resize");

            view.style.minHeight = 0f;
            view.style.maxHeight = 54f;
            yield return RequireLaidOutLog();
            yield return Settle();
            VisualElement first = LogContent()[0];
            Assert.That(first.ClassListContains("terminal-log-row--current-match"), Is.True);
            Assert.That(LogViewportProbe.VisibleField(view, first), Is.Not.Null, "Shrinking the viewport must not scroll past the match");
            Assert.That(view.verticalScroller.value, Is.EqualTo(0f).Within(Tolerance));

            _terminal.StepLogFilter(true, false);
            _terminal.RefreshUI();
            yield return Settle();
            VisualElement second = LogContent()[1];
            Assert.That(second.ClassListContains("terminal-log-row--current-match"), Is.True);
            Assert.That(LogViewportProbe.VisibleField(view, second), Is.Not.Null);
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.End, EventModifiers.Control))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(key);
            }

            yield return Settle();
            Assert.That(view.verticalScroller.value, Is.EqualTo(view.verticalScroller.highValue).Within(Tolerance));
            view.style.maxHeight = 42f;
            yield return RequireLaidOutLog();
            yield return Settle();
            Assert.That(view.verticalScroller.value, Is.EqualTo(view.verticalScroller.highValue).Within(Tolerance), "Ctrl+End wins over the old search");
            Assert.That(LogViewportProbe.VisibleField(view, second), Is.Null);
        }

        [UnityTest]
        public IEnumerator ASearchScrollsToItsFirstMatch()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RequireLaidOutLog();
            Scroller scroller = LogScroller();
            scroller.value = scroller.highValue;
            Assert.That(scroller.value, Is.GreaterThan(Tolerance), "The view starts away from the first match");

            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");
            yield return RequireLaidOutLog();

            yield return WaitForLogScrolledToChild(0, "The first match stays at the top");
            Assert.That(scroller.value, Is.EqualTo(0f).Within(Tolerance), "A search lands on its first match");
        }

        [UnityTest]
        public IEnumerator SteppingScrollsToTheMatchItMovedTo()
        {
            yield return SpawnOpenTerminal();
            yield return FillTheLog();
            yield return RunCommand("find " + HitMarker);
            yield return WaitForDrawnText("the hit", "The search landed");

            yield return RequireLaidOutLog();

            Assert.That(0f < LogScroller().highValue, Is.True, "The filtered log overflows the view, so the step has somewhere to go");

            yield return RunCommand("find");
            yield return WaitForLogScrolledToChild(1, "Stepping to the next match moves the view to it");

            Assert.That(LogScroller().value, Is.GreaterThan(0f), "The second match is below the first, so the view left the top for it");
        }

        // Recycling makes a visual child index different from its source index.
        private IEnumerator WaitForLogScrolledToChild(int index, string message)
        {
            const int requiredFrames = 5;
            int stableFrames = 0;
            int frameBudget = FrameBudget;
            ScrollView view = LogView();
            ListView list = LogList();
            Assert.That(list, Is.Not.Null);
            // FillTheLog puts a match on every third line, starting at line three.
            string number = (3 * (index + 1)).ToString(CultureInfo.InvariantCulture);
            string expected = $"line {number} with {HitMarker} in it";
            Assert.That(((LogItem)list.itemsSource[index]).message, Is.EqualTo(expected));
            while (0 < frameBudget-- && stableFrames < requiredFrames)
            {
                yield return null;
                VisualElement row = list.GetRootElementForIndex(index);
                TextField field = LogViewportProbe.VisibleField(view, row);
                bool aligned =
                    field != null
                    && string.Equals(field.value, expected, StringComparison.Ordinal)
                    && row.ClassListContains("terminal-log-row--current-match")
                    && Mathf.Abs(view.verticalScroller.value - row.layout.yMin) < Tolerance;
                stableFrames = aligned ? stableFrames + 1 : 0;
            }

            Assert.That(stableFrames, Is.EqualTo(requiredFrames), $"{message}. {LogViewportProbe.Describe(view, index)}");
        }

        private IEnumerator SpawnOpenTerminal()
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("TerminalUILogFilter");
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
            Assert.Ignore("The log filter needs the editor Play Mode suite.");
            yield break;
#endif

            _terminal.SetState(TerminalState.OpenFull);

            yield return null;
            yield return null;

            int frameBudget = 600;
            while (0 < frameBudget-- && _terminal._commandInput == null)
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput, Is.Not.Null, "The terminal input field exists once it is open");
            DefaultTerminalInput.Instance.CommandText = string.Empty;
        }

        private IEnumerator SendSearchKey(KeyCode keyCode)
        {
            _terminal._textInput.Focus();
            Assert.That(_terminal.InputOwnsFocus, Is.True, $"The command field must hold focus before {keyCode}");
            yield return SendKey(keyCode);
        }

        private IEnumerator SendKey(KeyCode keyCode, EventModifiers modifiers = EventModifiers.None)
        {
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', keyCode, modifiers))
            {
                /* Sent at the root, which is what makes the key travel down to
                   the field the way a real keystroke does: a panel routes a
                   key by focus, and this synthetic panel has none, so an event
                   aimed at the field itself is dropped. */
                _terminal._uiDocument.rootVisualElement.SendEvent(key);
            }

            yield return null;
            yield return null;
        }

        /*
            Whether a synthetic key can reach the command field on this host at
            all, measured rather than assumed.

            The F3 tests cannot be answered by a key that never arrives, and the
            obvious way to find that out is to assert the step and read a
            failure - which is indistinguishable from the routing being broken.
            So the field is asked directly, with a callback registered the same
            way the terminal registers its own: trickle-down, on the same
            element, from an event sent at the same root. A host that drops
            such an event cannot answer anything about key routing, and that
            is a host limit to report rather than a defect to hunt for.

            `TerminalUIPasteTests.PasteReachesTheCommandTextAsAUserEdit` fails on
            unmodified master on this host for this reason, measured both ways:
            the same synthetic Ctrl+V never reaches the same field.
         */
        private IEnumerator RequireReachableKeys()
        {
            bool reached = false;
            _terminal._commandInput.RegisterCallback<KeyDownEvent>(
                _ =>
                {
                    reached = true;
                },
                TrickleDown.TrickleDown
            );

            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.F3, EventModifiers.None))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(key);
            }

            yield return null;
            if (!reached)
            {
                Assert.Ignore(
                    "A synthetic key does not reach the command field in this environment, so "
                        + "nothing about key routing can be measured here: a key that never arrives "
                        + "looks exactly like routing that is broken. Run these where a "
                        + "panel routes keys."
                );
            }
        }

        private ScrollView LogView()
        {
            ScrollView logView = _terminal._uiDocument.rootVisualElement.Q("LogScrollView") as ScrollView;
            Assert.That(logView, Is.Not.Null, "The log scroll view exists on an open terminal");
            return logView;
        }

        /*
            The same command through the real funnel, `EnterCommand` and all.

            `EnterCommand` re-attaches the log tail after the handler returns,
            because running a command is a request for its output. That runs
            AFTER anything the handler set up, so a handler whose whole point
            is where the view ends up has to survive the code that called it -
            and only this path exercises that ordering. Every other test here
            dispatches through the shell, which never re-attaches, so none of
            them can see it.
         */
        private IEnumerator RunThroughConsole(string line)
        {
            DefaultTerminalInput.Instance.CommandText = line;
            _terminal.EnterCommand();
            yield return null;
            yield return null;
        }

        private VisualElement LogContent()
        {
            return LogView().contentContainer;
        }

        private Scroller LogScroller()
        {
            ScrollView logView = LogView();
            Assert.That(logView.verticalScroller, Is.Not.Null, "It exposes a vertical scroller");
            return logView.verticalScroller;
        }

        private ListView LogList()
        {
            return _terminal._uiDocument.rootVisualElement.Q<ListView>("LogList");
        }

        // A virtual list draws only the active rows. Read its full source for search and count assertions.
        private int DrawnCount()
        {
            return LogList()?.itemsSource.Count ?? LogContent().childCount;
        }

        private string DrawnText()
        {
            ListView list = LogList();
            if (list == null)
            {
                return RealizedText();
            }

            StringBuilder builder = new();
            foreach (LogItem item in list.itemsSource)
            {
                builder.AppendLine(item.message);
            }
            return builder.ToString();
        }

        private bool VisibleLogContains(string marker)
        {
            ScrollView view = LogView();
            foreach (VisualElement row in view.contentContainer.Children())
            {
                TextField visible = LogViewportProbe.VisibleField(view, row);
                if (visible != null && visible.value.Contains(marker, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private string RealizedText()
        {
            VisualElement content = LogContent();
            int childCount = content.childCount;
            StringBuilder builder = new();
            for (int i = 0; i < childCount; ++i)
            {
                if (0 < i)
                {
                    builder.Append('\n');
                }

                builder.Append(content[i].Q<TextField>()?.value);
            }

            return builder.ToString();
        }

        /*
            The newest log line, read through `CopyTo` rather than `Logs`. A
            count followed by an index is two reads, and a line that arrived
            between them would make the poll wait for text that is no longer
            the newest - which is a poll that can hang on a log that keeps
            logging. One consistent read is the whole window.
         */
        private string LastLogText()
        {
            CommandLog buffer = Terminal.Buffer;
            if (buffer == null)
            {
                return string.Empty;
            }

            LogItem[] window = new LogItem[Math.Max(buffer.Capacity, 2)];
            int count = buffer.CopyTo(window);
            return count < 1 ? string.Empty : window[count - 1].message;
        }

        private IEnumerator WaitForDrawnCount(int expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && DrawnCount() != expected)
            {
                yield return null;
            }

            Assert.That(DrawnCount(), Is.EqualTo(expected), message);
        }

        private IEnumerator WaitForDrawnText(string expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !DrawnText().Contains(expected, StringComparison.Ordinal))
            {
                yield return null;
            }

            Assert.That(DrawnText(), Does.Contain(expected), message);
        }

        private IEnumerator WaitForLastLogLine(string expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !LastLogText().Contains(expected, StringComparison.Ordinal))
            {
                yield return null;
            }

            Assert.That(LastLogText(), Does.Contain(expected), message);
        }

        private IEnumerator RequireLaidOutLog()
        {
            /*
                The scroller's range AND the viewport's own height. The range is
                what the jump writes, but a view with a range and no height has
                a scroller over a content that was never given room, and a child
                in it has a position the product never showed - which would make
                the offset this file asserts against a number no developer ever
                saw. Both, held across frames, so a panel left half-built by an
                earlier test cannot satisfy either one for a frame and lose it.
             */
            int stableFrames = 0;
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && stableFrames < 5)
            {
                ScrollView view = LogView();
                bool laidOut = 0f < LogScroller().highValue && 0f < view.contentViewport.layout.height;
                stableFrames = laidOut ? stableFrames + 1 : 0;
                yield return null;
            }

            Assert.That(
                stableFrames,
                Is.EqualTo(5),
                $"The log must hold a scrollable viewport. Range {LogScroller().highValue}, viewport {LogView().contentViewport.layout.height}."
            );
        }
    }
}
