namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Text;
    using Helper;

    internal static class TerminalRichText
    {
        internal static void AppendLiteral(StringBuilder builder, string line, int start, int end)
        {
            foreach (char value in line.AsSpan(start, end - start))
            {
                switch (value)
                {
                    case '<':
                        builder.Append("<noparse><</noparse>");
                        break;
                    case '>':
                        builder.Append("<noparse>></noparse>");
                        break;
                    default:
                        builder.Append(value);
                        break;
                }
            }
        }

        internal static string FormatLogMatches(string line, string query, string hitTag, string endTag = "</color></mark>")
        {
            if (string.IsNullOrEmpty(line) || string.IsNullOrEmpty(query))
            {
                return null;
            }
            int match = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (match < 0)
            {
                return null;
            }

            using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(line.Length + hitTag.Length);
            StringBuilder builder = scope.Builder;
            int start = 0;
            while (0 <= match)
            {
                AppendLiteral(builder, line, start, match);
                builder.Append(hitTag);
                start = match + query.Length;
                AppendLiteral(builder, line, match, start);
                builder.Append(endTag);
                match = line.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            }
            AppendLiteral(builder, line, start, line.Length);
            return builder.ToString();
        }
    }
}
