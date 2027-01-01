namespace WallstopStudios.DxCommandTerminal.Tests.Runtime.Allocation
{
#if UNITY_EDITOR
    using System.Collections.Generic;
    using Backend;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.UIElements;

    public sealed class TerminalEditorChangesTests
    {
        private TerminalUI _terminal;
        private TerminalEditorChanges _changes;

        [SetUp]
        public void CreateTerminal()
        {
            GameObject owner = new(nameof(TerminalEditorChangesTests));
            owner.SetActive(false);
            _terminal = owner.AddComponent<TerminalUI>();
            _terminal._disabledCommands.Add("help");
            _terminal._ignoredLogTypes.Add(TerminalLogType.Message);
            _changes = new TerminalEditorChanges();
            Read();
        }

        [TearDown]
        public void RemoveTerminal()
        {
            Object.DestroyImmediate(_terminal.gameObject);
        }

        [Test]
        public void UnchangedFieldsAndPopulatedListsStayQuiet()
        {
            AllocationAssertions.AssertZeroAllocations("Unchanged terminal settings", Read);
            ExpectNoChange();
        }

        [Test]
        public void TheSameListCanChangeWithoutAnInspectorEdit()
        {
            _terminal._disabledCommands[0] = "Help";
            ExpectSessionUpdate();
            _terminal._ignoredLogTypes[0] = TerminalLogType.Error;
            ExpectSessionUpdate();
            _terminal._disabledCommands.Add("clear");
            ExpectSessionUpdate();
            _terminal._disabledCommands.Reverse();
            ExpectSessionUpdate();
            _terminal._ignoredLogTypes.Clear();
            ExpectSessionUpdate();
            _terminal._disabledCommands = new List<string>(_terminal._disabledCommands);
            Read();
            ExpectNoChange();
        }

        [Test]
        public void AListSuppliedAfterNullStillReportsItsNextEdit()
        {
            _terminal._disabledCommands = null;
            ExpectSessionUpdate();
            _terminal._disabledCommands = new List<string>();
            ExpectSessionUpdate();
            _terminal._disabledCommands.Add("time");
            ExpectSessionUpdate();
        }

        [Test]
        public void SessionAndWindowChangesAreRememberedOnTheFirstRead()
        {
            ++_terminal._historyBufferSize;
            ExpectSessionUpdate();
            ++_terminal._logBufferSize;
            ExpectSessionUpdate();
            _terminal.ignoreDefaultCommands = !_terminal.ignoreDefaultCommands;
            ExpectSessionUpdate();
            _terminal._stackTraceMode = TerminalStackTraceMode.Disabled;
            ExpectSessionUpdate();
            ++_terminal.narrowWindowBreakpoint;
            ExpectWindowUpdate();
            ++_terminal.narrowWindowMinimumHeight;
            ExpectWindowUpdate();
            _terminal.maxHeight = 0.6f;
            ExpectWindowUpdate();
            _terminal.smallTerminalRatio = 0.5f;
            ExpectWindowUpdate();

            ++_terminal._historyBufferSize;
            _terminal._disabledCommands.Add("clear");
            _terminal._ignoredLogTypes.Clear();
            _terminal.hintDisplayMode = HintDisplayMode.Never;
            Read();
            Assert.That(_changes.Session, Is.True);
            Assert.That(_changes.AutoComplete, Is.True);
            Read();
            ExpectNoChange();
        }

        [Test]
        public void LiveAppearanceChangesAndClearedReferencesRefreshOnce()
        {
            TerminalThemePack theme = ScriptableObject.CreateInstance<TerminalThemePack>();
            TerminalFontPack pack = ScriptableObject.CreateInstance<TerminalFontPack>();
            Font font = new();
            try
            {
                _terminal._uiDocument = _terminal.gameObject.AddComponent<UIDocument>();
                _terminal._themePack = theme;
                _terminal._fontPack = pack;
                _terminal._persistedFont = font;
                ++_terminal._cursorBlinkRateMilliseconds;
                _terminal._persistedTextSize = TerminalTextSize.Medium;
                _terminal._persistedMotionPreset = TerminalMotionPreset.Off;
                _terminal._logUnityMessages = !_terminal._logUnityMessages;
                Read();
                Assert.That(_changes.Document, Is.True);
                Assert.That(_changes.Theme, Is.True);
                Assert.That(_changes.FontPack, Is.True);
                Assert.That(_changes.Font, Is.True);
                Assert.That(_changes.CursorBlink, Is.True);
                Assert.That(_changes.TextSize, Is.True);
                Assert.That(_changes.Motion, Is.True);
                Assert.That(_changes.LogMessages, Is.True);
                Assert.That(_changes.Session, Is.False);
                Assert.That(_changes.Window, Is.False);
                Assert.That(_changes.AutoComplete, Is.False);
                Read();
                ExpectNoChange();
            }
            finally
            {
                Object.DestroyImmediate(theme);
                Object.DestroyImmediate(pack);
                Object.DestroyImmediate(font);
            }

            Read();
            Assert.That(_changes.Theme, Is.True);
            Assert.That(_changes.FontPack, Is.True);
            Assert.That(_changes.Font, Is.True);
            Assert.That(_changes.Document, Is.False);
            Read();
            ExpectNoChange();
        }

        private void Read()
        {
            _changes.Read(_terminal);
        }

        private void ExpectSessionUpdate()
        {
            Read();
            Assert.That(_changes.Session, Is.True);
            Assert.That(_changes.AutoComplete, Is.False);
            Read();
            ExpectNoChange();
        }

        private void ExpectWindowUpdate()
        {
            Read();
            Assert.That(_changes.Window, Is.True);
            Read();
            ExpectNoChange();
        }

        private void ExpectNoChange()
        {
            Assert.That(_changes.Document, Is.False);
            Assert.That(_changes.Theme, Is.False);
            Assert.That(_changes.CursorBlink, Is.False);
            Assert.That(_changes.Font, Is.False);
            Assert.That(_changes.FontPack, Is.False);
            Assert.That(_changes.TextSize, Is.False);
            Assert.That(_changes.Motion, Is.False);
            Assert.That(_changes.Session, Is.False);
            Assert.That(_changes.Window, Is.False);
            Assert.That(_changes.LogMessages, Is.False);
            Assert.That(_changes.AutoComplete, Is.False);
        }
    }
#endif
}
