namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Text;
    using Backend;
    using NUnit.Framework;
    using UI;

    /*
        The text the C1 log rows and severity chips render (issue #241):
        timestamps with milliseconds, one glyph per log type, and the
        "N Type" chip label. These are pure text rules, so the
        engine-independent fixture pins them without a visual tree; the rows
        and chips that draw them are TerminalUIChromeTests.
     */
    public sealed class TerminalLogRowFormatTests
    {
        [TestCase(null)]
        [TestCase("")]
        [TestCase("absent")]
        public void NoMatchingSpanNeedsNoOverlay(string query)
        {
            Assert.That(TerminalRichText.TryFormatLogMatches("abc", query, "<mark><color>", out _), Is.False);
        }

        [Test]
        public void AdjacentMatchesPreserveCaseAndEscapeLiteralTags()
        {
            const string tag = "<mark=#45678922><color=#ABCDEF00>";
            Assert.That(TerminalRichText.TryFormatLogMatches("aAaa<mark>😀", "aa", tag, out string markup), Is.True);
            Assert.That(markup, Is.EqualTo(tag + "aA</color></mark>" + tag + "aa</color></mark><noparse><</noparse>mark<noparse>></noparse>😀"));
        }

        [Test]
        public void MatchUnderlinesLeaveAngleBracketsLiteral()
        {
            Assert.That(TerminalRichText.TryFormatLogMatches("test <u>TEST", "test", "<u>", out string marked, "</u>"), Is.True);
            Assert.That(marked, Is.EqualTo("<u>test</u> <noparse><</noparse>u<noparse>></noparse><u>TEST</u>"));
        }

        [Test]
        public void AHelpMatchCanCrossSyntaxTagsAndEscapedCharacters()
        {
            TerminalRichText.MatchWriter matches = new("spawn <egg>", "WN <e");
            StringBuilder builder = new();
            builder.Append("<b>");
            matches.Append(builder, "spawn", 0, 5);
            builder.Append("</b>");
            matches.Append(builder, " ", 0, 1);
            matches.Append(builder, "<egg>", 0, 5);
            Assert.That(builder.ToString(), Is.EqualTo("<b>spa<u>wn</u></b><u> </u><u><noparse><</noparse>e</u>gg<noparse>></noparse>"));
        }

        [Test]
        public void AHelpMatchCanCrossPaddingBetweenColumns()
        {
            TerminalRichText.MatchWriter matches = new("spawn\ncount   int   optional\ncount   int", "nt   in");
            Assert.That(matches.TryFormat("spawn", out _), Is.False);
            for (int row = 0; row < 2; ++row)
            {
                Assert.That(matches.TryFormat("count", out string name), Is.True);
                Assert.That(name, Is.EqualTo("cou<u>nt</u>"));
                Assert.That(matches.TryFormat("int", out string type), Is.True);
                Assert.That(type, Is.EqualTo("<u>in</u>t"));
            }
        }

#if UNITY_EDITOR
        [Test]
        public void SearchMarkupKeepsUserTagsLiteralAndHandlesAdjacentMatches()
        {
            CommandInputHighlight.Palette palette = new();
            Assert.That(palette.TryFormatLogMatches("aAaA <mark>first</mark>\n😀", "aa", out string markup), Is.True);
            Assert.That(markup, Does.Not.Contain("<mark>first"));
            Assert.That(markup, Does.Contain(">aA</color></mark><mark=#"));
            Assert.That(markup, Does.EndWith("\n😀"));
            Assert.That(palette.TryFormatLogMatches("ab", "zzz", out _), Is.False);
            Assert.That(palette.TryFormatLogMatches("ab", "", out _), Is.False);
            Assert.That(palette.TryFormatLogMatches("ab", null, out _), Is.False);
        }
#endif

        [Test]
        public void FormatTimestampShowsMillisecondsWithoutTimezoneMarker()
        {
            DateTime utc = new(2026, 11, 26, 12, 4, 31, 204, DateTimeKind.Utc);
            Assert.AreEqual("12:04:31.204", TerminalLogRowFormat.FormatTimestamp(utc));
        }

        [Test]
        public void FormatTimestampPadsSingleDigitFields()
        {
            DateTime utc = new(2026, 1, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            Assert.AreEqual("03:04:05.006", TerminalLogRowFormat.FormatTimestamp(utc));
        }

        [TestCase(TerminalLogType.Input, "›")]
        [TestCase(TerminalLogType.Message, "·")]
        [TestCase(TerminalLogType.ShellMessage, "·")]
        [TestCase(TerminalLogType.Warning, "▲")]
        [TestCase(TerminalLogType.Error, "■")]
        [TestCase(TerminalLogType.Assert, "■")]
        [TestCase(TerminalLogType.Exception, "■")]
        public void EveryLogTypeHasAGlyph(TerminalLogType type, string expected)
        {
            Assert.AreEqual(expected, TerminalLogRowFormat.GlyphOf(type));
        }

        [Test]
        public void UnknownLogTypeFallsBackToTheMessageGlyph()
        {
            Assert.AreEqual("·", TerminalLogRowFormat.GlyphOf((TerminalLogType)99));
        }

        [TestCase(TerminalLogType.Message, 1, "1 Message")]
        [TestCase(TerminalLogType.Warning, 1, "1 Warning")]
        [TestCase(TerminalLogType.Error, 1, "1 Error")]
        [TestCase(TerminalLogType.Message, 199, "199 Messages")]
        [TestCase(TerminalLogType.Warning, 12, "12 Warnings")]
        [TestCase(TerminalLogType.Error, 3, "3 Errors")]
        [TestCase(TerminalLogType.Error, 0, "0 Errors")]
        public void SeverityChipsCountBeforeTheTypeWord(TerminalLogType severity, int count, string expected)
        {
            Assert.AreEqual(expected, TerminalLogRowFormat.ChipText(severity, count));
        }
    }
}
