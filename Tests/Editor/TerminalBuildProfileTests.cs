namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System.Collections.Generic;
    using Backend;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class TerminalBuildProfileTests
    {
        [Test]
        public void PresetsSeparatePlayerConsoleFromDeveloperAccess()
        {
            TerminalBuildProfile profile = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            try
            {
                Assert.That(profile.Editor.Allows(CommandTier.Developer), Is.True);
                Assert.That(profile.Development.Allows(CommandTier.Tester), Is.True);
                Assert.That(profile.Release.EnabledTiers, Is.EqualTo(CommandTiers.Player));
                Assert.That(profile.Release.IncludeTerminalUI, Is.False);
                Assert.That(profile.Release.OffTierMode, Is.EqualTo(OffTierMode.Strip));
                Assert.That(profile.Release.Allows(CommandTier.Developer), Is.False);
                profile.UsePlayerConsole();
                Assert.That(profile.Release.IncludeTerminalUI, Is.True);
                Assert.That(profile.Release.Allows(CommandTier.Player), Is.True);
                Assert.That(profile.Release.Allows(CommandTier.Tester), Is.False);
                Assert.That(profile.Release.Allows(CommandTier.Developer), Is.False);
                profile.UseRecommended();
                Assert.That(profile.Release.IncludeTerminalUI, Is.False);
            }
            finally
            {
#if UNITY_EDITOR
                Object.DestroyImmediate(profile);
#endif
            }
        }

        [TestCase(OffTierMode.Disable)]
        [TestCase(OffTierMode.Strip)]
        public void ManualBuilderHandlerCannotBypassTheProfile(OffTierMode mode)
        {
            TerminalBuildOptions options = TerminalBuildOptions.Unrestricted;
            options.EnabledTiers = CommandTiers.Player | CommandTiers.Developer;
            options.OffTierMode = mode;
            CommandShell shell = new(new CommandHistory(10), options);
            int invoked = 0;
            foreach (CommandTier tier in new[] { CommandTier.Player, CommandTier.Tester, CommandTier.Developer })
            {
                bool added = shell.AddCommand(
                    CommandBuilder
                        .Create(tier.ToString())
                        .Tier(tier)
                        .Handler(
                            (context, args) =>
                            {
                                ++invoked;
                            }
                        ),
                    out _
                );
                Assert.That(added, Is.True);
            }

            CommandExecutionContext player = new(CommandExecutionContexts.Player);
            List<CommandArg> arguments = new();
            Assert.That(shell.RunCommand(player, "player", arguments), Is.True);
            Assert.That(shell.RunCommand(player, "developer", arguments), Is.True);
            Assert.That(shell.ValidateLine("tester", player).Message, Does.Contain("build profile"));
            shell.ActiveTier = CommandTier.Developer;
            Assert.That(shell.RunCommand(player, "tester", arguments), Is.False);
            Assert.That(shell.TryConsumeErrorMessage(out string message), Is.True);
            Assert.That(message, Does.Contain("build profile"));
            Assert.That(invoked, Is.EqualTo(2));
        }

        [Test]
        public void DisabledWatchesDoNotReadValuesEvenWhenAskedForTheHighestTier()
        {
            TerminalBuildOptions options = TerminalBuildOptions.Unrestricted;
            options.EnabledTiers = CommandTiers.Player;
            CommandWatchRegistry registry = new(options);
            int reads = 0;
            using WatchHandle handle = registry.Watch<int>(
                "probe.test",
                () =>
                {
                    ++reads;
                    return reads;
                },
                tier: CommandTier.Tester
            );
            registry.Sample(CommandTier.Developer);
            Assert.That(reads, Is.Zero);
            List<CommandWatchRegistry.WatchEntry> entries = new();
            registry.CollectVisibleEntries(CommandTier.Developer, entries);
            foreach (CommandWatchRegistry.WatchEntry entry in entries)
            {
                Assert.That(entry.Tier, Is.EqualTo(CommandTier.Player));
            }
        }

        [Test]
        public void CleanupKeepsUnrelatedChangesAndRestoresPreviousProfileSymbols()
        {
            string[] original = { "A", "DXTERMINAL_NO_TOUCH", "DXTERMINAL_OTHER" };
            string[] current = { "B", "DXTERMINAL_NO_UI", "DXTERMINAL_STRIP_TESTER", "DXTERMINAL_OTHER" };
            Assert.That(TerminalBuildOptions.RestoreDefines(original, current), Is.EquivalentTo(new[] { "B", "DXTERMINAL_NO_TOUCH", "DXTERMINAL_OTHER" }));
        }

        [Test]
        public void DefineSelectionPreservesUnrelatedSymbolsAndSeparatesModes()
        {
            TerminalBuildOptions options = TerminalBuildOptions.Unrestricted;
            options.EnabledTiers = CommandTiers.Tester;
            options.IncludeTerminalUI = false;
            options.OpenGestures = OpenGestures.Gamepad;
            options.OffTierMode = OffTierMode.Strip;
            string[] symbols = options.WithDefines(new[] { "GAME", "GAME_TWO" });
            Assert.That(symbols, Does.Contain("GAME"));
            Assert.That(symbols, Does.Contain("GAME_TWO"));
            Assert.That(symbols, Does.Contain("DXTERMINAL_STRIP_PLAYER"));
            Assert.That(symbols, Does.Contain("DXTERMINAL_STRIP_DEVELOPER"));
            Assert.That(symbols, Does.Not.Contain("DXTERMINAL_STRIP_TESTER"));
            Assert.That(symbols, Does.Contain("DXTERMINAL_NO_UI"));
            Assert.That(symbols, Does.Contain("DXTERMINAL_NO_KEYS"));
            Assert.That(symbols, Does.Contain("DXTERMINAL_NO_TOUCH"));
            Assert.That(symbols, Does.Not.Contain("DXTERMINAL_NO_PAD"));

            options.OffTierMode = OffTierMode.Disable;
            options.IncludeTerminalUI = true;
            string[] disabled = options.WithDefines(symbols);
            Assert.That(disabled, Does.Not.Contain("DXTERMINAL_NO_UI"));
            Assert.That(disabled, Does.Not.Contain("DXTERMINAL_STRIP_DEVELOPER"));
            Assert.That(disabled, Does.Contain("DXTERMINAL_DISABLE_DEVELOPER"));
            Assert.That(disabled, Does.Contain("DXTERMINAL_DISABLE_PLAYER"));
            Assert.That(disabled, Does.Not.Contain("DXTERMINAL_DISABLE_TESTER"));
            Assert.That(TerminalBuildOptions.Unrestricted.WithDefines(disabled), Is.EqualTo(new[] { "GAME", "GAME_TWO" }));
        }
    }
}
