namespace WallstopStudios.DxCommandTerminal.TestHost
{
    using Backend;
    using NUnit.Framework;
    using UI;
    using UnityEngine;
    using UnityEngine.UIElements;

    /*
        The simulated clipboard echoes every write, even on a platform where
        the OS clipboard is unavailable. A WebGL player can do the same.
     */
    [NonParallelizable]
    public sealed class ClipboardPlatformTests
    {
        private RuntimePlatform _platform;
        private string _clipboard;
        private CommandLog _buffer;

        [SetUp]
        public void SaveSession()
        {
            _platform = Application.platform;
            _clipboard = GUIUtility.systemCopyBuffer;
            _buffer = Terminal.Buffer;
            GUIUtility.systemCopyBuffer = "unchanged";
            Terminal.Buffer = new CommandLog(8);
        }

        [TearDown]
        public void RestoreSession()
        {
            Application.platform = _platform;
            GUIUtility.systemCopyBuffer = _clipboard;
            Terminal.Buffer = _buffer;
        }

        [TestCase(RuntimePlatform.WebGLPlayer, true)]
        [TestCase(RuntimePlatform.WebGLPlayer, false)]
        [TestCase(RuntimePlatform.tvOS, true)]
        [TestCase(RuntimePlatform.tvOS, false)]
        public void CopyReportsTheUnavailableClipboard(RuntimePlatform platform, bool lastOnly)
        {
            Application.platform = platform;
            Terminal.Log("stored line");
            Terminal.Log("another line");
            if (lastOnly)
            {
                BuiltInCommands.CommandCopyLast();
            }
            else
            {
                BuiltInCommands.CommandCopyLog();
            }

            Assert.That(Terminal.Buffer.TryGetLast(out LogItem last), Is.True);
            Assert.That(last.message, Is.EqualTo(BuiltInCommands.ClipboardRefusalMessage));
            Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo("unchanged"));
        }

        [TestCase(RuntimePlatform.WebGLPlayer)]
        [TestCase(RuntimePlatform.tvOS)]
        public void CutProtectsTheSelectionEvenIfTheBufferCouldEchoTheWrite(RuntimePlatform platform)
        {
            Application.platform = platform;
            TextField field = new TextField
            {
                value = "example",
                cursorIndex = 1,
                selectIndex = 5,
            };
            using KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.X, EventModifiers.Control);
            Assert.That(TextFieldCopyCut.TryApply(field, key, out int? caret), Is.True, "Block the default cut.");
            Assert.That(caret, Is.Null);
            Assert.That(field.value, Is.EqualTo("example"));
            Assert.That(field.cursorIndex, Is.EqualTo(1));
            Assert.That(field.selectIndex, Is.EqualTo(5));
            Assert.That(Terminal.Buffer.TryGetLast(out LogItem last), Is.True);
            Assert.That(last.type, Is.EqualTo(TerminalLogType.Warning));
            Assert.That(last.message, Is.EqualTo(BuiltInCommands.ClipboardRefusalMessage));
            Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo("unchanged"));
        }
    }
}
