namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.RegularExpressions;
    using Backend;
    using NUnit.Framework;
    using UI;
    using UnityEngine;
#if UNITY_EDITOR
    using PackageInfo = UnityEditor.PackageManager.PackageInfo;
#endif

    public sealed class CommandPaletteQuickLaunchTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal/";
        private const string BaseStylesPath = "Styles/BaseStyles.uss";
        private const string LegacyColorsPath = "Styles/LegacyColors.uss";

        private static string LoadStyles(string relativePath)
        {
#if UNITY_EDITOR
            PackageInfo package = PackageInfo.FindForAssetPath(PackageRoot + relativePath);
            return File.ReadAllText(Path.Combine(package.resolvedPath, relativePath));
#else
            DirectoryInfo directory = new(TestContext.CurrentContext.TestDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, relativePath);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }

                directory = directory.Parent;
            }

            Assert.Fail($"Could not locate {relativePath} from {TestContext.CurrentContext.TestDirectory}");
            return string.Empty;
#endif
        }

        [Test]
        public void DefaultPaletteRowHeightFallbackIsFortyPixels()
        {
            Assert.That(TerminalTextSizeMetrics.For(TerminalTextSize.Small).EffectivePaletteRowHeight(float.NaN), Is.EqualTo(40f));
        }

        [Test]
        public void BaseStylesDefineS4QuickLaunchGeometryAndDefectFixes()
        {
            string uss = LoadStyles(BaseStylesPath);
            Assert.That(uss, Does.Contain(".palette-input-container"), "Input container hosts the prompt and 44 px input");
            Assert.That(uss, Does.Contain(".palette-prompt"), "Prompt glyph sits inside the input container");
            Assert.That(uss, Does.Contain(".palette-feedback--error"), "Failed run uses one styled error block");
            Assert.That(uss, Does.Contain("border-color: var(--dxt-error-line);"), "Failed run error block uses the error-line border token");
            Assert.That(uss, Does.Contain(".palette-root--narrow"), "Narrow/touch viewports expand Quick launch to full width");
            Assert.That(uss, Does.Contain("text-overflow: ellipsis;"), "Help column truncates long descriptions with an ellipsis");
        }

        [TestCase(BaseStylesPath, ".terminal-input-field > #unity-text-input", "var(--dxt-text-selection)")]
        [TestCase(BaseStylesPath, ".palette-input > #unity-text-input", "var(--dxt-text-selection)")]
        [TestCase(BaseStylesPath, ".terminal-search-field > #unity-text-input", "var(--text-selection-overlay)")]
        [TestCase(BaseStylesPath, ".terminal-output-label #unity-text-input", "var(--text-selection-overlay)")]
        [TestCase(LegacyColorsPath, ".dxt-legacy .terminal-input-field > #unity-text-input", "var(--button-hover-bg)")]
        [TestCase(LegacyColorsPath, ".dxt-legacy .palette-input > #unity-text-input", "var(--button-hover-bg)")]
        [TestCase(LegacyColorsPath, ".dxt-legacy .terminal-search-field > #unity-text-input", "var(--text-selection-overlay)")]
        [TestCase(LegacyColorsPath, ".dxt-legacy .terminal-output-label #unity-text-input", "var(--text-selection-overlay)")]
        public void InputsSelectWithTheColorForTheirTextLayer(string sheet, string selector, string color)
        {
            string uss = LoadStyles(sheet);
            MatchCollection rules = Regex.Matches(uss, $@"^{Regex.Escape(selector)}\s*\{{([^}}]*)\}}", RegexOptions.Multiline);
            Assert.That(rules.Count, Is.EqualTo(1), selector);
            Assert.That(rules[0].Groups[1].Value, Does.Contain($"--unity-selection-color: {color};"), selector);
            Assert.That(uss, Does.Not.Contain("--unity-selection-color: var(--dxt-selection);"), sheet);
        }

        [Test]
        public void CollectRecentReturnsLastThreeUniqueLinesWithArgumentsNewestFirst()
        {
            CommandHistory history = new(16);
            history.Push("heal 10", success: true, errorFree: true);
            history.Push("spawn goblin 3", success: true, errorFree: true);
            history.Push("teleport 1 2 3", success: true, errorFree: true);
            history.Push("spawn goblin 3", success: true, errorFree: true);
            history.Push("give sword 2", success: true, errorFree: true);

            List<string> scratch = new();
            List<string> recent = new();
            CommandPaletteSearch.CollectRecent(history, scratch, recent);

            Assert.That(recent, Is.EqualTo(new[] { "give sword 2", "spawn goblin 3", "teleport 1 2 3" }));

            CommandHistory caseHistory = new(8);
            caseHistory.Push("setname Alice", success: true, errorFree: true);
            caseHistory.Push("setname alice", success: true, errorFree: true);
            CommandPaletteSearch.CollectRecent(caseHistory, scratch, recent);
            Assert.That(recent, Is.EqualTo(new[] { "setname alice", "setname Alice" }));
        }

        [Test]
        public void FooterFollowsReboundShortcutsAndCachesStableLabels()
        {
            ConsoleKeyBindings keys = new();
            CommandPaletteFooter footer = new();
            string original = footer.Format(keys, 2, true, false);
            Assert.That(original, Is.SameAs(CommandPaletteSearch.MultiRowGhostFooterText));
            keys.palettePrevious[0] = new ConsoleKeyBindings.Shortcut(KeyCode.K, EventModifiers.Control);
            keys.paletteNext[0] = new ConsoleKeyBindings.Shortcut(KeyCode.J, EventModifiers.Control);
            keys.paletteComplete = new[] { default, new ConsoleKeyBindings.Shortcut(KeyCode.F4) };
            keys.paletteSubmit[0] = new ConsoleKeyBindings.Shortcut(KeyCode.Return, controlOrCommand: true);
            keys.paletteClose = null;
            string custom = footer.Format(keys, 3, true, false);
            Assert.That(custom, Is.EqualTo("Ctrl+K previous · Ctrl+J next · F4 accept · → accept word · Ctrl/Cmd+Enter run"));
            Assert.That(footer.Format(keys, 4, true, false), Is.SameAs(custom));
            keys.paletteComplete[1] = new ConsoleKeyBindings.Shortcut(KeyCode.F6);
            Assert.That(footer.Format(keys, 4, true, false), Does.Contain("F6 accept"));
            Assert.That(footer.Format(keys, 1, false, false), Is.EqualTo("F6 accept · Ctrl/Cmd+Enter run"));
            Assert.That(footer.Format(keys, 0, false, false), Is.EqualTo("Ctrl/Cmd+Enter run"));
            Assert.That(footer.Format(keys, 4, true, true), Is.EqualTo(CommandPaletteSearch.FailedRunFooterText));
            Assert.That(footer.Format(new ConsoleKeyBindings(), 4, true, false), Is.SameAs(original));
        }

        [Test]
        public void FooterOmitsUnassignedActionsAndKeepsTheWordHintIndependent()
        {
            ConsoleKeyBindings keys = new()
            {
                palettePrevious = Array.Empty<ConsoleKeyBindings.Shortcut>(),
                paletteNext = null,
                paletteClose = null,
                paletteSubmit = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.None) },
                paletteComplete = null,
            };
            CommandPaletteFooter footer = new();
            Assert.That(footer.Format(keys, 4, false, false), Is.Empty);
            Assert.That(footer.Format(keys, 4, true, false), Is.EqualTo("→ accept word"));
            keys.paletteClose = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.Escape) };
            Assert.That(footer.Format(keys, 0, true, false), Is.EqualTo("Esc close"));
            keys.paletteSubmit = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.KeypadEnter) };
            Assert.That(footer.Format(keys, 0, false, false), Is.EqualTo("Num Enter run · Esc close"));
        }

#if NET
        [TestCase(false)]
        [TestCase(true)]
        public void AnUnchangedPaletteFooterDoesNotAllocate(bool custom)
        {
            ConsoleKeyBindings keys = new();
            CommandPaletteFooter footer = new();
            if (custom)
            {
                keys.paletteSubmit[0] = new ConsoleKeyBindings.Shortcut(KeyCode.F6, EventModifiers.Shift);
            }
            string hint = null;
            for (int index = 0; index < 1024; ++index)
            {
                hint = footer.Format(keys, 3, true, false);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < 1024; ++index)
            {
                hint = footer.Format(keys, 3, true, false);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            GC.KeepAlive(hint);
            Assert.That(allocated, Is.Zero);
            before = GC.GetAllocatedBytesForCurrentThread();
            byte[] control = new byte[256];
            long controlBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            GC.KeepAlive(control);
            Assert.That(controlBytes, Is.GreaterThanOrEqualTo(256));
        }
#endif

        [Test]
        public void FooterHintsFollowStateWithoutUnusableKeyHints()
        {
            string empty = CommandPaletteSearch.FormatFooterHint(rowCount: 0, hasGhost: false, failedRun: false);
            Assert.That(empty, Does.Not.Contain("↑↓"));
            Assert.That(empty, Does.Not.Contain("Tab"));

            string single = CommandPaletteSearch.FormatFooterHint(rowCount: 1, hasGhost: false, failedRun: false);
            Assert.That(single, Does.Not.Contain("↑↓"));
            Assert.That(single, Does.Contain("Tab"));

            string multi = CommandPaletteSearch.FormatFooterHint(rowCount: 3, hasGhost: true, failedRun: false);
            Assert.That(multi, Does.Contain("↑↓"));
            Assert.That(multi, Does.Contain("Tab"));
            Assert.That(multi, Does.Contain("→"));

            string failed = CommandPaletteSearch.FormatFooterHint(rowCount: 2, hasGhost: true, failedRun: true);
            Assert.That(failed, Is.EqualTo("Edit the line to retry"));
        }
    }
}
