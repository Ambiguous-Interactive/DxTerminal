namespace WallstopStudios.DxCommandTerminal.UI
{
    using UnityEngine;
    using UnityEngine.UIElements;

    /*
        Unity draws a text field's caret 1 px wide and keeps the width
        internal, so no style can set the 2 px caret of DESIGN.md 5. The
        stylesheet makes the field's caret transparent, and this element
        draws the caret at the cursor column. Where the column has no fixed
        advance (IME composition, a proportional font, or a Unity 2021.3
        line that scrolls), the field draws its own caret again. Reading
        TextField.cursorPosition during Update left the field's own text
        undrawn on Unity 6000.5 (#497), so this element does not read it.
     */
    internal sealed class CommandInputCaret
    {
        private const string CaretClassName = "terminal-input-cursor";
        private const string NativeCaretClassName = "terminal-input-field--native-caret";

        private readonly TextField _field;
        private readonly CommandInputHighlight _highlight;
        private readonly VisualElement _host;
        private readonly VisualElement _caret;
        private bool _shown;
        private bool _native;
        private float _left = float.NaN;
        private float _top = float.NaN;

        internal CommandInputCaret(TextField field, CommandInputHighlight highlight)
        {
            _field = field;
            _highlight = highlight;
            _host = highlight.NativeText;
            _caret = new VisualElement { name = "CommandInputCaret", pickingMode = PickingMode.Ignore };
            _caret.AddToClassList(CaretClassName);
            _caret.style.position = Position.Absolute;
            _caret.style.visibility = Visibility.Hidden;
            _host.Add(_caret);
        }

        internal void Refresh(bool inputOwnsFocus)
        {
            bool caretDrawn = inputOwnsFocus && _field.cursorIndex == _field.selectIndex;
            float x = 0f;
            bool placed = caretDrawn && TryGetCaretX(out x);
            bool native = caretDrawn && !placed;
            if (_native != native)
            {
                _native = native;
                _field.EnableInClassList(NativeCaretClassName, native);
            }

            if (placed)
            {
                Rect content = _host.contentRect;
                float height = _caret.resolvedStyle.height;
                float top = float.IsFinite(height) ? content.y + ((content.height - height) * 0.5f) : content.y;
                if (!_left.Equals(x))
                {
                    _left = x;
                    _caret.style.left = x;
                }

                if (!_top.Equals(top))
                {
                    _top = top;
                    _caret.style.top = top;
                }
            }

            if (_shown != placed)
            {
                _shown = placed;
                /* A null inline value hands visibility back to the blink rule in the stylesheet. */
                _caret.style.visibility = placed ? new StyleEnum<Visibility>(StyleKeyword.Null) : new StyleEnum<Visibility>(Visibility.Hidden);
            }
        }

        private bool TryGetCaretX(out float x)
        {
            if (_highlight.Composing)
            {
                x = 0f;
                return false;
            }

            /* Unity can keep an index past a shortened line until it lays the text out again. */
            return _highlight.TryGetColumnX(Mathf.Min(_field.cursorIndex, _field.text?.Length ?? 0), out x);
        }
    }
}
