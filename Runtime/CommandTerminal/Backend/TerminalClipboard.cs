namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using UnityEngine;

    /*
        A WebGL player can echo the last write to GUIUtility.systemCopyBuffer
        without changing the system clipboard (#194). A browser would need to
        confirm the write asynchronously. tvOS has no system clipboard.

        On other platforms compare the text immediately. A busy host can
        still return a stale value (#250). Waiting for the OS here would block
        the main thread. Keep the selection when a cut cannot be verified.
     */
    internal static class TerminalClipboard
    {
        // Preserve a browser paste when the platform supplies text.
        public static string Read()
        {
            return Application.platform == RuntimePlatform.tvOS ? string.Empty : GUIUtility.systemCopyBuffer ?? string.Empty;
        }

        public static bool TryWrite(string text)
        {
            if (string.IsNullOrEmpty(text) || Application.platform == RuntimePlatform.WebGLPlayer || Application.platform == RuntimePlatform.tvOS)
            {
                return false;
            }

            GUIUtility.systemCopyBuffer = text;

            return string.Equals(GUIUtility.systemCopyBuffer, text, StringComparison.Ordinal);
        }
    }
}
