namespace WallstopStudios.DxCommandTerminal.UI
{
    using System.Text;
    using Helper;
    using UnityEngine;
    using Shortcut = WallstopStudios.DxCommandTerminal.UI.ConsoleKeyBindings.Shortcut;

    // The binding arrays can change in place while the palette is open.
    internal sealed class CommandPaletteFooter
    {
        private Shortcut _previous;
        private Shortcut _next;
        private Shortcut _complete;
        private Shortcut _submit;
        private Shortcut _close;
        private string _state;
        private string _hint;

        private static void Append(StringBuilder line, Shortcut key, string action)
        {
            if (key.key != KeyCode.None)
            {
                Append(line, key.DisplayName());
                line.Append(' ').Append(action);
            }
        }

        private static void Append(StringBuilder line, string text)
        {
            if (0 < line.Length)
            {
                line.Append(" · ");
            }
            line.Append(text);
        }

        internal string Format(ConsoleKeyBindings keys, int rows, bool ghost, bool failed)
        {
            if (failed)
            {
                return CommandPaletteSearch.FailedRunFooterText;
            }

            string state = CommandPaletteSearch.FormatFooterHint(rows, ghost, false);
            Shortcut previous = ConsoleKeyBindings.FirstAssigned(keys.palettePrevious);
            Shortcut next = ConsoleKeyBindings.FirstAssigned(keys.paletteNext);
            Shortcut complete = ConsoleKeyBindings.FirstAssigned(keys.paletteComplete);
            Shortcut submit = ConsoleKeyBindings.FirstAssigned(keys.paletteSubmit);
            Shortcut close = ConsoleKeyBindings.FirstAssigned(keys.paletteClose);
            if (ReferenceEquals(state, _state) && _previous == previous && _next == next && _complete == complete && _submit == submit && _close == close)
            {
                return _hint;
            }

            _state = state;
            _previous = previous;
            _next = next;
            _complete = complete;
            _submit = submit;
            _close = close;
            bool arrows = previous == new Shortcut(KeyCode.UpArrow) && next == new Shortcut(KeyCode.DownArrow);
            if (arrows && complete == new Shortcut(KeyCode.Tab) && submit == new Shortcut(KeyCode.Return) && close == new Shortcut(KeyCode.Escape))
            {
                _hint = state;
                return _hint;
            }

            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(80);
            StringBuilder line = scope.Builder;
            if (1 < rows)
            {
                if (arrows)
                {
                    Append(line, "↑↓ select");
                }
                else
                {
                    Append(line, previous, "previous");
                    Append(line, next, "next");
                }
            }
            if (0 < rows)
            {
                Append(line, complete, "accept");
                if (ghost)
                {
                    Append(line, "→ accept word");
                }
            }
            Append(line, submit, "run");
            Append(line, close, "close");

            _hint = line.ToString();
            return _hint;
        }
    }
}
