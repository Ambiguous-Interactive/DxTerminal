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

        internal static bool TryFormatLogMatches(string line, string query, string hitTag, out string markup, string endTag = "</color></mark>")
        {
            MatchWriter matches = new(line, query, hitTag, endTag);
            return matches.TryFormat(line, out markup);
        }

        /*
            Search the original text once. A match can span syntax tags or several columns of a help card.
            Close and reopen the hit at each span boundary so the generated tags stay nested.
        */
        internal struct MatchWriter
        {
            private bool HasMatch
            {
                get { return _source != null && 0 <= _next; }
            }

            private readonly string _source;
            private readonly string _query;
            private readonly string _open;
            private readonly string _close;
            private int _position;
            private int _next;

            internal MatchWriter(string source, string query, string open = "<u>", string close = "</u>")
            {
                _source = source;
                _query = query;
                _open = open;
                _close = close;
                _position = 0;
                _next = string.IsNullOrEmpty(source) || string.IsNullOrEmpty(query) ? -1 : source.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            }

            // The selectable log contains line breaks and column padding between the card labels.
            internal void SkipTo(string text)
            {
                if (!HasMatch || ReferenceEquals(text, _source) || string.IsNullOrEmpty(text))
                {
                    return;
                }

                int offset = _source.IndexOf(text, _position, StringComparison.Ordinal);
                if (offset < 0)
                {
                    _next = -1;
                    return;
                }
                AdvanceTo(offset);
            }

            internal bool TryFormat(string text, out string markup)
            {
                if (!HasMatch || string.IsNullOrEmpty(text))
                {
                    markup = string.Empty;
                    return false;
                }

                SkipTo(text);
                if (!HasMatch || _position + text.Length <= _next)
                {
                    _position += text.Length;
                    markup = string.Empty;
                    return false;
                }

                using CachedStringBuilder.Scope scope = CachedStringBuilder.Rent(text.Length + _open.Length);
                StringBuilder builder = scope.Builder;
                Append(builder, text, 0, text.Length);
                markup = builder.ToString();
                return true;
            }

            internal void Append(StringBuilder builder, string text, int start, int end)
            {
                while (start < end && HasMatch && _next < _position + (end - start))
                {
                    int from = start + Math.Max(0, _next - _position);
                    int to = Math.Min(end, start + (_next + _query.Length - _position));
                    AppendLiteral(builder, text, start, from);
                    builder.Append(_open);
                    AppendLiteral(builder, text, from, to);
                    builder.Append(_close);
                    AdvanceTo(_position + (to - start));
                    start = to;
                }
                AppendLiteral(builder, text, start, end);
                _position += end - start;
            }

            private void AdvanceTo(int position)
            {
                _position = position;
                while (0 <= _next && _next + _query.Length <= position)
                {
                    _next = _source.IndexOf(_query, _next + _query.Length, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }
}
