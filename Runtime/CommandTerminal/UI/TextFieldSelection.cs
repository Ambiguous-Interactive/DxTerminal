namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using Extensions;
    using UnityEngine;
    using UnityEngine.UIElements;

    /*
        In a laid-out field Standard Text counts a surrogate pair once from
        Unity 2022.2 on. The command line, completions and undo history use
        UTF-16 offsets. Convert at the field boundary, once in each direction.
     */
    internal static class TextFieldSelection
    {
        internal static void GetRange(TextField field, string value, out int start, out int end)
        {
            int cursor = field.cursorIndex;
            int anchor = field.selectIndex;
            int first = Math.Min(cursor, anchor);
            int last = Math.Max(cursor, anchor);
            if (UsesScalarIndices(field))
            {
                first = value.Utf16OffsetFromScalarIndex(first);
                last = value.Utf16OffsetFromScalarIndex(last);
            }
            start = value.SnapToTextBoundary(first);
            end = value.SnapToTextBoundary(last);
        }

        internal static int ReadCaret(TextField field)
        {
            int cursor = field.cursorIndex;
            return 0 < cursor && UsesScalarIndices(field) ? field.value.Utf16OffsetFromScalarIndex(cursor) : cursor;
        }

        internal static int FieldIndex(TextField field, int offset)
        {
            return 0 < offset && UsesScalarIndices(field) ? field.value.ScalarIndexFromUtf16Offset(offset) : offset;
        }

        internal static void SetCaret(TextField field, int index)
        {
#if UNITY_2022_1_OR_NEWER
            field.cursorIndex = index;
            field.selectIndex = index;
#else
            field.SelectRange(index, index);
#endif
        }

        private static bool UsesScalarIndices(TextField field)
        {
#if UNITY_6000_0_OR_NEWER
            return field.panel != null && field.textSelection is TextElement text && text.resolvedStyle.unityTextGenerator == TextGeneratorType.Standard;
#elif UNITY_2022_2_OR_NEWER
            return field.panel != null;
#else
            return false;
#endif
        }
    }
}
