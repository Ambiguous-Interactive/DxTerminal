namespace WallstopStudios.DxCommandTerminal.UI
{
#if UNITY_EDITOR
    using System.Collections.Generic;
    using Backend;
    using Themes;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class TerminalEditorChanges
    {
        internal bool Document { get; private set; }
        internal bool Theme { get; private set; }
        internal bool CursorBlink { get; private set; }
        internal bool Font { get; private set; }
        internal bool FontPack { get; private set; }
        internal bool TextSize { get; private set; }
        internal bool Motion { get; private set; }
        internal bool Session { get; private set; }
        internal bool Window { get; private set; }
        internal bool LogMessages { get; private set; }
        internal bool AutoComplete { get; private set; }

        private UIDocument _document;
        private TerminalThemePack _theme;
        private int _blinkRate;
        private Font _font;
        private TerminalFontPack _fontPack;
        private TerminalTextSize _textSize;
        private TerminalMotionPreset _motion;
        private List<string> _disabledCommands;
        private List<TerminalLogType> _ignoredLogTypes;
        private (int LogSize, int HistorySize, bool IgnoreDefaults, TerminalStackTraceMode Traces) _session;
        private (float Height, float Ratio, int Breakpoint, int MinimumHeight) _window;
        private bool _logMessages;
        private HintDisplayMode _hintDisplay;

        private static bool ReadObject<T>(ref T previous, T current)
            where T : Object
        {
            return ReadValue(ref previous, current == null ? null : current);
        }

        private static bool ReadValue<T>(ref T previous, T current)
        {
            if (EqualityComparer<T>.Default.Equals(previous, current))
            {
                return false;
            }

            previous = current;
            return true;
        }

        private static bool ReadList<T>(ref List<T> previous, List<T> current)
        {
            if (current == null)
            {
                bool present = previous != null;
                previous = null;
                return present;
            }

            if (previous != null && ListsEqual(current, previous))
            {
                return false;
            }

            previous = new List<T>(current);
            return true;
        }

        private static bool ListsEqual<T>(List<T> left, List<T> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            EqualityComparer<T> comparer = EqualityComparer<T>.Default;
            int leftCount = left.Count;
            for (int index = 0; index < leftCount; ++index)
            {
                if (!comparer.Equals(left[index], right[index]))
                {
                    return false;
                }
            }

            return true;
        }

        internal void Read(TerminalUI terminal)
        {
            Document = ReadObject(ref _document, terminal._uiDocument);
            Theme = ReadObject(ref _theme, terminal._themePack);
            CursorBlink = ReadValue(ref _blinkRate, terminal._cursorBlinkRateMilliseconds);
            Font = ReadObject(ref _font, terminal._persistedFont);
            FontPack = ReadObject(ref _fontPack, terminal._fontPack);
            TextSize = ReadValue(ref _textSize, terminal._persistedTextSize);
            Motion = ReadValue(ref _motion, terminal._persistedMotionPreset);
            bool commands = ReadList(ref _disabledCommands, terminal._disabledCommands);
            bool ignored = ReadList(ref _ignoredLogTypes, terminal._ignoredLogTypes);
            bool session = ReadValue(ref _session, (terminal._logBufferSize, terminal._historyBufferSize, terminal.ignoreDefaultCommands, terminal._stackTraceMode));
            Session = session || commands || ignored;
            Window = ReadValue(ref _window, (terminal.maxHeight, terminal.smallTerminalRatio, terminal.narrowWindowBreakpoint, terminal.narrowWindowMinimumHeight));
            LogMessages = ReadValue(ref _logMessages, terminal._logUnityMessages);
            AutoComplete = ReadValue(ref _hintDisplay, terminal.hintDisplayMode);
        }
    }
#endif
}
