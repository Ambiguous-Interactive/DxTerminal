namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using Backend;
    using Extensions;
    using UnityEngine;
    using UnityEngine.UIElements;

    /*
        Neither console surface can copy or cut, because a UI Toolkit TextField
        has no clipboard of its own: the field is a value and a caret, and
        copy is a key the application owns. A developer who selects half a
        command line with shift+arrows could paste over it and nothing else -
        the selection could not leave the field (#194).

        A refused copy leaves the key available to the platform. Consume
        a refused cut so the default field action cannot erase the selection
        after TerminalClipboard could not confirm the write.

        The copied span is snapped to character boundaries like a paste, so a
        caret the field reports inside a surrogate pair cannot put half a
        character on the clipboard. The span is copied verbatim: the field is
        the developer's own input, and a copy that normalized it would put
        different text on the clipboard than the line they selected.
     */
    internal static class TextFieldCopyCut
    {
        /*
            Returns true when the key is a copy or a cut this class answers,
            so the caller consumes it. `caret` reports where a cut left the
            caret - null after a copy or a failed cut, so a caller
            that ranks against a caret (the palette) re-derives only when the
            value actually moved.
         */
        public static bool TryApply(TextField field, KeyDownEvent evt, out int? caret, ConsoleKeyBindings bindings = null)
        {
            if (field == null || evt == null)
            {
                caret = null;
                return false;
            }

            bindings ??= ConsoleKeyBindings.Default;
            bool isCut = ConsoleKeyBindings.Matches(evt, bindings.cut);
            if (!isCut && !ConsoleKeyBindings.Matches(evt, bindings.copy))
            {
                caret = null;
                return false;
            }

            if (isCut && field.isReadOnly)
            {
                caret = null;
                return false;
            }

            string value = field.value ?? string.Empty;
            /*
                The caret is the moving end and selectIndex the anchor, so a
                drag made right-to-left reads as cursorIndex below
                selectIndex; the copied span is the smaller of the two to the
                larger, snapped like a paste so it cannot split a character.
             */
            int start = Math.Min(field.cursorIndex, field.selectIndex);
            int end = Math.Max(field.cursorIndex, field.selectIndex);
#if UNITY_2022_2_OR_NEWER
            // Standard Text counts a surrogate pair once in its log selection. Substring counts both UTF-16 units.
            if (UsesStandardLogSelection(field))
            {
                start = value.Utf16OffsetFromScalarIndex(start);
                end = value.Utf16OffsetFromScalarIndex(end);
            }
#endif
            start = value.SnapToTextBoundary(start);
            end = value.SnapToTextBoundary(end);
            if (end <= start)
            {
                caret = null;
                return false;
            }

            if (!TerminalClipboard.TryWrite(value.Substring(start, end - start)))
            {
                if (isCut)
                {
                    Terminal.Log(TerminalLogType.Warning, BuiltInCommands.ClipboardRefusalMessage);
                }

                caret = null;
                return isCut;
            }

            if (!isCut)
            {
                caret = null;
                return true;
            }

            /*
                The value write, not SetValueWithoutNotify: a cut arrives as a
                user edit for the same reason a paste does - the terminal
                reads its command text from the change event, and the palette
                re-derives its query from the caret the edit left.
             */
            field.value = value.Remove(start, end - start);

#if UNITY_2022_1_OR_NEWER
            field.cursorIndex = start;
            field.selectIndex = start;
#else
            field.SelectRange(start, start);
#endif
            caret = start;
            return true;
        }

#if UNITY_2022_2_OR_NEWER
        private static bool UsesStandardLogSelection(TextField field)
        {
#if UNITY_6000_0_OR_NEWER
            return field.isReadOnly && field.textSelection is TextElement text && text.resolvedStyle.unityTextGenerator == TextGeneratorType.Standard;
#else
            return field.isReadOnly;
#endif
        }
#endif
    }
}
