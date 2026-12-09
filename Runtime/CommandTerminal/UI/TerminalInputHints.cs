namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Text;
    using Input;
    using UnityEngine;
    using UnityEngine.UIElements;

    /*
        DESIGN.md 5 puts the key hints at the right of the input row. They
        sit over the field, so the line keeps the whole row, and they hide
        while the line or its completion ghost reaches them. A line with no
        fixed advance (IME composition, a proportional font, a non-ASCII
        character) cannot be measured, so it hides them too.
     */
    internal sealed partial class TerminalInputHints
    {
        private const string ClassName = "terminal-input-hints";
        private const float LineGap = 16f;
        private const InputKeys DefaultKeys = InputKeys.Complete | InputKeys.History | InputKeys.Close;

        private static readonly string[] Labels = BuildLabels();

        private readonly VisualElement _row;
        private readonly CommandInputHighlight _highlight;
        private readonly Label _label;
        private InputKeys? _keys;
        private bool _shown = true;

        internal TerminalInputHints(VisualElement row, CommandInputHighlight highlight)
        {
            _row = row;
            _highlight = highlight;
            _label = new Label
            {
                name = "InputHints",
                enableRichText = false,
                pickingMode = PickingMode.Ignore,
            };
#if UNITY_2022_2_OR_NEWER
            _label.parseEscapeSequences = false;
#endif
            _label.AddToClassList(ClassName);
            _row.Add(_label);
        }

        private static InputKeys ReadBindings(TerminalKeyboardController keyboard)
        {
            if (keyboard == null || !keyboard.isActiveAndEnabled)
            {
                return DefaultKeys;
            }

            InputKeys keys = default;
            if (keyboard.UsesCompletionBinding(KeyCode.Tab))
            {
                keys |= InputKeys.Complete;
            }
            if (keyboard.UsesCompletionBinding(KeyCode.UpArrow))
            {
                keys |= InputKeys.History;
            }
            if (keyboard.UsesCompletionBinding(KeyCode.Escape))
            {
                keys |= InputKeys.Close;
            }
            return keys;
        }

        private static string[] BuildLabels()
        {
            string[] labels = new string[InputKeysTableSizes.FlagSpan];
            StringBuilder text = new(48);
            for (int index = 0; index < labels.Length; ++index)
            {
                InputKeys keys = (InputKeys)index;
                text.Clear();
                if (HasFlagNoAlloc(keys, InputKeys.Complete))
                {
                    AppendHint(text, "Tab complete");
                }
                if (HasFlagNoAlloc(keys, InputKeys.History))
                {
                    AppendHint(text, "↑ history");
                }
                if (HasFlagNoAlloc(keys, InputKeys.Close))
                {
                    AppendHint(text, "Esc close");
                }
                labels[index] = text.ToString();
            }
            return labels;
        }

        private static bool HasFlagNoAlloc(InputKeys value, InputKeys flag)
        {
            return (value & flag) == flag;
        }

        private static void AppendHint(StringBuilder builder, string hint)
        {
            if (0 < builder.Length)
            {
                builder.Append(" · ");
            }
            builder.Append(hint);
        }

        internal void Refresh(TerminalKeyboardController keyboard, bool rowFree)
        {
            InputKeys keys = ReadBindings(keyboard);
            if (_keys != keys)
            {
                _keys = keys;
                _label.text = Labels[(int)keys];
            }

            bool shown = keys != default && rowFree && LineClearsHints();
            if (_shown != shown)
            {
                _shown = shown;
                /* Hidden, not removed: the label keeps its box, so the next pass can measure it. */
                _label.style.visibility = shown ? new StyleEnum<Visibility>(StyleKeyword.Null) : new StyleEnum<Visibility>(Visibility.Hidden);
            }
        }

        private bool LineClearsHints()
        {
            Rect hints = _label.layout;
            if (_highlight.Composing || !(0 < hints.width) || !_highlight.TryGetLineEndX(out float end))
            {
                return false;
            }

            Vector2 lineEnd = _highlight.NativeText.ChangeCoordinatesTo(_row, new Vector2(end, 0f));
            return lineEnd.x + LineGap <= hints.x;
        }

        [Flags]
        [WallstopStudios.DxCommandTerminal.Attributes.GenerateTableSizes]
        private enum InputKeys
        {
            [Obsolete("Use default or a valid key")]
            None = 0,
            Complete = 1 << 0,
            History = 1 << 1,
            Close = 1 << 2,
        }
    }
}
