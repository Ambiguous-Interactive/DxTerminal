namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using Backend;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using AllocationAssertions = WallstopStudios.DxCommandTerminal.Tests.Runtime.Allocation.AllocationAssertions;
    using Object = UnityEngine.Object;
    using WatchEntry = Backend.CommandWatchRegistry.WatchEntry;
#if UNITY_EDITOR
    using UnityEditor;
#endif

    /*
        Watches milestone C4 (#244): the watch/unwatch/watches commands,
        the Watches tab grid, the pinned HUD that survives a closed
        terminal, pin persistence across play sessions, and the zero-
        allocation idle HUD pin. The registry and model logic pins live in
        the engine-free suite.
     */
    public sealed class TerminalWatchesTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;
        private CommandLog _originalBuffer;
        private CommandShell _originalShell;
        private CommandHistory _originalHistory;
        private CommandAutoComplete _originalAutoComplete;

        private static T LoadAsset<T>(string relativePath)
            where T : Object
        {
#if UNITY_EDITOR
            return AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        private static void Submit(VisualElement element)
        {
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = element;
                element.SendEvent(evt);
            }
        }

        private static WaitForSeconds WaitSeconds(float seconds)
        {
            return new WaitForSeconds(seconds);
        }

        /*
            CommandLog.Logs is obsolete (a count-then-index read can race the
            ring); CopyTo is the supported one-call consistent read.
         */
        private static List<LogItem> CopiedLogs()
        {
            LogItem[] window = new LogItem[Terminal.Buffer.Count];
            int count = Terminal.Buffer.CopyTo(window);
            List<LogItem> lines = new(count);
            for (int index = 0; index < count; ++index)
            {
                lines.Add(window[index]);
            }

            return lines;
        }

        private static string LastLoggedMessage()
        {
            List<LogItem> logs = CopiedLogs();
            for (int index = logs.Count - 1; 0 <= index; --index)
            {
                if (logs[index].type == TerminalLogType.Message)
                {
                    return logs[index].message;
                }
            }

            return string.Empty;
        }

        private static string LastLoggedError()
        {
            List<LogItem> logs = CopiedLogs();
            for (int index = logs.Count - 1; 0 <= index; --index)
            {
                if (logs[index].type == TerminalLogType.Error)
                {
                    return logs[index].message;
                }
            }

            return string.Empty;
        }

        private static List<string> LoggedMessages()
        {
            List<LogItem> logs = CopiedLogs();
            List<string> lines = new(logs.Count);
            for (int index = 0; index < logs.Count; ++index)
            {
                lines.Add(logs[index].message);
            }

            return lines;
        }

        [SetUp]
        public void SetUp()
        {
#if UNITY_EDITOR
            /*
                A run that died before TearDown leaves pins behind; a stale
                pin would flip the HUD-visibility assertions below.
             */
            SessionState.SetString(TerminalUI.WatchesPinsSessionKey, string.Empty);
#endif
            _originalBuffer = Terminal.Buffer;
            _originalShell = Terminal.Shell;
            _originalHistory = Terminal.History;
            _originalAutoComplete = Terminal.AutoComplete;
        }

        [TearDown]
        public void TearDown()
        {
#if UNITY_EDITOR
            /*
                The pin store is editor-session state shared by every test
                run; clearing it keeps one test's pins from leaking into the
                next.
             */
            SessionState.SetString(TerminalUI.WatchesPinsSessionKey, string.Empty);
#endif
            Terminal.Buffer = _originalBuffer;
            Terminal.Shell = _originalShell;
            Terminal.History = _originalHistory;
            Terminal.AutoComplete = _originalAutoComplete;

            if (_terminalObject != null)
            {
                Object.Destroy(_terminalObject);
            }

            if (_panelSettings != null)
            {
                Object.Destroy(_panelSettings);
            }

            Terminal.Shell?.ClearCustomCommands();
        }

        [UnityTest]
        public IEnumerator WatchCommandsAreRegistered()
        {
            yield return SpawnTerminal(open: false);

            Assert.That(Terminal.Shell.Commands.ContainsKey("watch"), "The watch command pins a registered watch by name");
            Assert.That(Terminal.Shell.Commands.ContainsKey("unwatch"), "The unwatch command unpins a pinned watch");
            Assert.That(Terminal.Shell.Commands.ContainsKey("watches"), "The watches command lists the registered watches");
        }

        [UnityTest]
        public IEnumerator BuiltInFpsAndFrameWatchesExistWithSampledValues()
        {
            yield return SpawnTerminal(open: false);

            Assert.That(Terminal.Watches, Is.Not.Null, "The session owns a watch registry in Play Mode");
            Assert.That(Terminal.Watches.TryGetEntry("fps", out WatchEntry fps), Is.True, "The fps watch is built in");
            Assert.That(fps.Tier, Is.EqualTo(CommandTier.Player));
            Assert.That(Terminal.Watches.TryGetEntry("frame", out WatchEntry frame), Is.True, "The frame watch is built in");

            Terminal.Watches.Sample(CommandTier.Developer);
            Assert.That(fps.HasValue, Is.True, "Sampling fills the fps value");
            Assert.That(frame.HasValue, Is.True, "Sampling fills the frame value");
        }

        [UnityTest]
        public IEnumerator WatchCommandPinsUnpinsAndListsThroughTheShell()
        {
            yield return SpawnTerminal(open: false);
            Terminal.Watches.Watch(
                "hud.gold",
                () =>
                {
                    return "gold-value";
                },
                source: "Tests",
                tier: CommandTier.Player
            );

            Terminal.Buffer.Clear();
            Terminal.Shell.RunCommand("watch hud.gold");
            Assert.That(Terminal.Watches.IsPinned("hud.gold"), Is.True, "watch pins the named watch");
            Assert.That(LastLoggedMessage(), Does.Contain("pinned"), "The command reports the pin");

            Terminal.Buffer.Clear();
            Terminal.Shell.RunCommand("watches");
            Assert.That(
                LoggedMessages(),
                Has.Some.Matches<string>(line =>
                {
                    return line.Contains("hud.gold");
                }),
                "watches lists the registered watch"
            );

            Terminal.Buffer.Clear();
            Terminal.Shell.RunCommand("unwatch hud.gold");
            Assert.That(Terminal.Watches.IsPinned("hud.gold"), Is.False, "unwatch unpins the named watch");

            Terminal.Buffer.Clear();
            Terminal.Shell.RunCommand("watch nope.missing");
            Assert.That(Terminal.Watches.IsPinned("nope.missing"), Is.False, "An unknown watch never pins");
            Assert.That(LastLoggedError(), Does.Contain("No watch named 'nope.missing'"), "The command names the unknown watch");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void HiddenTableShowsCurrentReadingsOnFirstOpen(bool attachAfterSampling)
        {
            const string key = "tests.first-reading";
            int value = 12;
            CommandWatchRegistry registry = new();
            using WatchHandle watch = registry.Watch(
                key,
                () =>
                {
                    return value;
                },
                tier: CommandTier.Player
            );
            Assert.That(registry.SetPinned(key, true), Is.True);
            VisualElement parent = new();
            TerminalWatchesView view = new(attachAfterSampling ? null : parent, new VisualElement(), null);
            registry.Sample(CommandTier.Player);
            view.RefreshIfNeeded(registry, CommandTier.Player, true, 4, TerminalHudCorner.BottomRight);
            Assert.That(view.HudRoot.Q<Label>("TerminalWatchesHudValue").text, Is.EqualTo("12"));
            view.AttachTabTo(parent);
            Assert.That(parent.Q("TerminalWatchesRow"), Is.Null, "Opening the log does not build hidden watch rows");
            Assert.That(parent.Q("TerminalWatchesScroll"), Is.Null, "The hidden grid needs no scroll view");
            Assert.That(parent.Q("TerminalWatchesGridHeader"), Is.Null);

            value = 34;
            registry.Sample(CommandTier.Player);
            view.RefreshValues();
            Assert.That(view.HudRoot.Q<Label>("TerminalWatchesHudValue").text, Is.EqualTo("34"));
            view.SetVisible(true);
            ScrollView scroll = parent.Q<ScrollView>("TerminalWatchesScroll");
            Assert.That(scroll, Is.Not.Null);
            Assert.That(scroll.Q("TerminalWatchesGridHeader"), Is.Not.Null);
            Label rowName = parent
                .Query<Label>("TerminalWatchesName")
                .Where(label =>
                {
                    return string.Equals(label.text, key, StringComparison.Ordinal);
                })
                .First();
            Assert.That(rowName, Is.Not.Null, "A HUD sample before opening must not leave the table empty");
            Assert.That(rowName.parent.Q<Label>("TerminalWatchesValue").text, Is.EqualTo("34"));

            view.SetVisible(false);
            view.SetVisible(true);
            Assert.That(parent.Q<ScrollView>("TerminalWatchesScroll"), Is.SameAs(scroll));
            Assert.That(parent.Contains(rowName), Is.True, "Switching tabs reuses unchanged rows");
            view.SetVisible(false);
            Assert.That(registry.SetPinned(key, false), Is.True);
            view.RefreshIfNeeded(registry, CommandTier.Player, true, 4, TerminalHudCorner.BottomRight);
            Assert.That(parent.Q("TerminalWatchesRow"), Is.Null, "Discard stale bindings until the next open");
            Assert.That(view.HudRoot.Q("TerminalWatchesHudRow"), Is.Null);
            view.SetVisible(true);
            Assert.That(parent.Q("TerminalWatchesRow"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator TabCountTracksTheActiveRegistryAndTierWithTheHudOff()
        {
            yield return SpawnTerminal(open: true);
            _terminal.watchesHudEnabled = false;
            CommandWatchRegistry previous = Terminal.Watches;
            CommandTier tier = Terminal.Shell.ActiveTier;
            Label count = _terminal._uiDocument.rootVisualElement.Q<Label>("TerminalWatchesTabCount");
            int reads = 0;
            int Read()
            {
                ++reads;
                return 42;
            }

            CommandWatchRegistry first = new();
            CommandWatchRegistry second = new();
            using WatchHandle available = first.Watch<int>("visible", Read, tier: CommandTier.Player);
            using WatchHandle restricted = second.Watch<int>("restricted", Read, tier: CommandTier.Developer);
            List<WatchEntry> entries = new();
            try
            {
                Terminal.Shell.ActiveTier = CommandTier.Player;
                Terminal.Watches = first;
                _terminal.UpdateWatchesSampling();
                first.CollectVisibleEntries(CommandTier.Player, entries);
                int visible = entries.Count;
                Assert.That(count.text, Is.EqualTo(visible.ToString(CultureInfo.InvariantCulture)));

                Terminal.Watches = second;
                _terminal.UpdateWatchesSampling();
                Assert.That(second.Version, Is.EqualTo(first.Version), "Different registries can have the same version");
                Assert.That(count.text, Is.EqualTo((visible - 1).ToString(CultureInfo.InvariantCulture)));

                Terminal.Shell.ActiveTier = CommandTier.Developer;
                _terminal.UpdateWatchesSampling();
                second.CollectVisibleEntries(CommandTier.Developer, entries);
                Assert.That(count.text, Is.EqualTo(entries.Count.ToString(CultureInfo.InvariantCulture)));
                using (WatchHandle added = second.Watch<int>("extra", Read))
                {
                    _terminal.UpdateWatchesSampling();
                    Assert.That(count.text, Is.EqualTo((entries.Count + 1).ToString(CultureInfo.InvariantCulture)));
                }
                _terminal.UpdateWatchesSampling();
                Assert.That(count.text, Is.EqualTo(entries.Count.ToString(CultureInfo.InvariantCulture)));
                Assert.That(reads, Is.Zero, "Updating a tab count must not sample hidden watches");
            }
            finally
            {
                Terminal.Watches = previous;
                Terminal.Shell.ActiveTier = tier;
                _terminal.UpdateWatchesSampling();
            }
        }

        [UnityTest]
        public IEnumerator WatchesTabSelectsAndShowsRegistryRows()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "tab.wind",
                () =>
                {
                    return 12;
                },
                source: "Tests",
                tier: CommandTier.Player
            );

            _terminal.SelectTab(TerminalTab.Watches);
            yield return WaitSeconds(0.1f);

            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<Button>("TerminalWatchesTab").ClassListContains("terminal-header-tab--active"), "The Watches tab is the pressed tab");
            Assert.That(root.Q("TerminalWatchesView") != null, "The Watches view exists under the terminal container");

            Label samplingRate = root.Q<Label>("TerminalWatchesSamplingRate");
            Assert.That(samplingRate != null, "The header shows the effective sampling rate");
            Assert.That(samplingRate.text, Is.EqualTo("Sampling 4 Hz"));
            Assert.That(samplingRate.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.Q("LogSearch").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

            List<Label> names = root.Query<Label>("TerminalWatchesName").ToList();
            Assert.That(
                names,
                Has.Some.Matches<Label>(label =>
                {
                    return label.text == "fps";
                }),
                "The grid lists the built-in fps watch"
            );
            Assert.That(
                names,
                Has.Some.Matches<Label>(label =>
                {
                    return label.text == "frame";
                }),
                "The grid lists the built-in frame watch"
            );
            Assert.That(
                names,
                Has.Some.Matches<Label>(label =>
                {
                    return label.text == "tab.wind";
                }),
                "The grid lists the registered watch"
            );

            List<Label> values = root.Query<Label>("TerminalWatchesValue").ToList();
            Assert.That(
                values,
                Has.Some.Matches<Label>(label =>
                {
                    return 0 < label.text.Length;
                }),
                "Sampled value cells carry text"
            );

            Assert.That(root.Q("InputContainer") == null || root.Q("InputContainer").resolvedStyle.display == DisplayStyle.None, "The command input hides on the Watches tab");
        }

        [UnityTest]
        public IEnumerator PinToggleRowUpdatesHudAndTab()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "hud.silver",
                () =>
                {
                    return "silver-value";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            _terminal.SelectTab(TerminalTab.Watches);
            yield return WaitSeconds(0.1f);

            VisualElement hudDocumentRoot = _terminal._watchesHudDocument.rootVisualElement;
            Assert.That(hudDocumentRoot.Q("TerminalWatchesHud").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "The HUD hides while nothing is pinned");

            Button pin = FindRowPin("hud.silver");
            Assert.That(pin, Is.Not.Null, "The row for hud.silver carries a pin toggle");
            Submit(pin);
            /*
                Sample directly instead of waiting for the 4 Hz cadence: the
                registry state below is immediate, and the row/HUD rebuild
                is version-gated, so one forced pass makes the visual
                assertions deterministic.
             */
            _terminal.SampleWatchesNow();
            yield return WaitSeconds(0.1f);

            Assert.That(Terminal.Watches.IsPinned("hud.silver"), Is.True, "The row toggle pins through the registry");
            VisualElement hud = hudDocumentRoot.Q("TerminalWatchesHud");
            Assert.That(hud.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The HUD shows once a watch pins");
            Assert.That(
                hudDocumentRoot.Query<Label>("TerminalWatchesHudName").ToList(),
                Has.Some.Matches<Label>(label =>
                {
                    return label.text == "hud.silver";
                })
            );
            Assert.That(
                hudDocumentRoot.Query<Label>("TerminalWatchesHudValue").ToList(),
                Has.Some.Matches<Label>(label =>
                {
                    return label.text == "silver-value";
                }),
                "The HUD value cell carries the sampled text"
            );

            Assert.That(FindRowPin("hud.silver").text, Is.EqualTo("Pinned"), "The row button reflects the pinned state");

            Submit(FindRowPin("hud.silver"));
            _terminal.SampleWatchesNow();
            yield return WaitSeconds(0.1f);
            Assert.That(Terminal.Watches.IsPinned("hud.silver"), Is.False, "A second toggle unpins");
            Assert.That(hudDocumentRoot.Q("TerminalWatchesHud").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), "The HUD hides again");
        }

        [UnityTest]
        public IEnumerator ChangingTabsKeepsPinsHiddenUntilThereIsRoom()
        {
            yield return SpawnTerminal(open: true);
            VisualElement frame = new();
            frame.style.position = Position.Absolute;
            frame.style.width = 640;
            frame.style.height = 360;
            _terminal._uiDocument.rootVisualElement.Add(frame);
            VisualElement tab = new();
            tab.style.flexGrow = 1;
            frame.Add(tab);
            TerminalWatchesView view = new(tab, frame, null);
            CommandWatchRegistry registry = new();
            Assert.That(registry.SetPinned("fps", true), Is.True);
            view.RefreshIfNeeded(registry, CommandTier.Developer, true, 6, TerminalHudCorner.BottomRight);
            view.SetVisible(true);
            yield return null;
            yield return null;
            Assert.That(view.HudRoot.visible, Is.True);
            view.SetHudInsets(new Vector4(0f, 0f, 0f, 350f));
            yield return null;
            yield return null;
            Assert.That(view.HudRoot.visible, Is.False);
            view.SetVisible(false);
            yield return null;
            yield return null;
            Assert.That(view.HudRoot.visible, Is.False, "Leaving Watches must keep the pin inside the available space.");
            view.SetHudInsets(Vector4.zero);
            yield return null;
            yield return null;
            Assert.That(view.HudRoot.visible, Is.True);
            Assert.That(frame.worldBound.Contains(view.HudRoot.worldBound.center), Is.True);
        }

        [UnityTest]
        public IEnumerator PinnedValuesLeaveRoomForTheWatchesTableInEveryCorner()
        {
            yield return SpawnTerminal(open: true);
            VisualElement frame = new();
            frame.style.position = Position.Absolute;
            frame.style.left = 0;
            frame.style.top = 0;
            _terminal._uiDocument.rootVisualElement.Add(frame);
            VisualElement tab = new();
            tab.style.marginTop = 64;
            tab.style.flexGrow = 1;
            tab.style.minHeight = 0;
            frame.Add(tab);
            TerminalWatchesView view = new(tab, frame, null);
            CommandWatchRegistry registry = new();
            Assert.That(registry.SetPinned("fps", true), Is.True);
            Assert.That(registry.SetPinned("frame", true), Is.True);
            view.SetVisible(true);
            view.RefreshIfNeeded(registry, CommandTier.Developer, true, 6, TerminalHudCorner.BottomRight);
            ScrollView table = view.Root.Q<ScrollView>("TerminalWatchesScroll");
            foreach ((int width, int height) in new[] { (397, 489), (640, 360), (1100, 720), (300, 360) })
            {
                frame.style.width = width;
                frame.style.height = height;
                frame.EnableInClassList("terminal-root--narrow", width < 480);
                foreach (TerminalHudCorner corner in new[] { TerminalHudCorner.BottomRight, TerminalHudCorner.TopRight, TerminalHudCorner.TopLeft, TerminalHudCorner.BottomLeft })
                {
                    view.RefreshIfNeeded(registry, CommandTier.Developer, true, 6, corner);
                    yield return null;
                    yield return null;
                    yield return null;
                    Rect grid = table.worldBound;
                    Rect hud = view.HudRoot.worldBound;
                    string scenario = $"{width} x {height} {corner}, HUD {hud} and grid {grid}";
                    Assert.That(view.HudRoot.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), scenario);
                    Assert.That(grid.width, Is.GreaterThan(240f), scenario);
                    Assert.That(grid.height, Is.GreaterThan(75f), scenario);
                    Assert.That(hud.height, Is.GreaterThan(40f), scenario);
                    Assert.That(hud.Overlaps(grid), Is.False, scenario);
                    Assert.That(hud.yMin, Is.GreaterThanOrEqualTo(tab.worldBound.yMin - 1f), scenario);
                    if (width == 1100)
                    {
                        Assert.That(grid.height, Is.GreaterThan(600f), scenario);
                    }
                }
            }

            List<WatchHandle> extras = new();
            for (int index = 0; index < 12; ++index)
            {
                string key = $"pinned.{index}";
                extras.Add(registry.Watch(key, () =>
                    {
                        return "value";
                    }));
                registry.SetPinned(key, true);
            }
            view.RefreshIfNeeded(registry, CommandTier.Developer, true, 14, TerminalHudCorner.BottomLeft);
            yield return null;
            yield return null;
            yield return null;
            Assert.That(table.worldBound.height, Is.GreaterThan(75f));
            Assert.That(view.HudRoot.worldBound.Overlaps(table.worldBound), Is.False);
            Assert.That(view.HudRoot.visible, Is.True);
            VisualElement pinned = view.HudRoot.Q("TerminalWatchesHudRows");
            Assert.That(pinned.layout.height, Is.LessThan(pinned[0].layout.height * pinned.childCount));
            foreach (WatchHandle extra in extras)
            {
                extra.Dispose();
            }
            view.RefreshIfNeeded(registry, CommandTier.Developer, true, 6, TerminalHudCorner.BottomLeft);
            view.SetVisible(false);
            yield return null;
            Assert.That(view.HudRoot.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(frame.worldBound.yMax - view.HudRoot.worldBound.yMax, Is.EqualTo(20f).Within(1f));

            view.SetVisible(true);
            registry.SetPinned("fps", false);
            registry.SetPinned("frame", false);
            view.RefreshIfNeeded(registry, CommandTier.Developer, true, 6, TerminalHudCorner.BottomLeft);
            yield return null;
            yield return null;
            Assert.That(view.HudRoot.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(table.worldBound.height, Is.GreaterThan(260f), "Unpinning releases the HUD space.");
        }

        [UnityTest]
        public IEnumerator PinnedWatchUsesTheConfiguredTextSizeBeforeTheFirstOpen()
        {
            yield return SpawnTerminal(open: false, textSize: TerminalTextSize.Medium);
            Assert.That(Terminal.Watches.SetPinned("fps", true), Is.True);
            _terminal.SampleWatchesNow();
            yield return null;
            yield return null;

            VisualElement document = _terminal._uiDocument.rootVisualElement;
            Assert.That(document.Q("TerminalRoot"), Is.Null);
            VisualElement overlay = _terminal._watchesHudDocument.rootVisualElement;
            Assert.That(overlay.ClassListContains(TerminalTextSizeMetrics.MediumClass), Is.True);
            Label value = overlay.Q<Label>("TerminalWatchesHudValue");
            Assert.That(value, Is.Not.Null);
            Assert.That(value.resolvedStyle.fontSize, Is.EqualTo(14f).Within(0.01f));

            _terminal.SetTextSize(TerminalTextSize.Large);
            yield return null;
            yield return null;
            Assert.That(document.Q("TerminalRoot"), Is.Null);
            Assert.That(overlay.ClassListContains(TerminalTextSizeMetrics.MediumClass), Is.False);
            Assert.That(overlay.ClassListContains(TerminalTextSizeMetrics.LargeClass), Is.True);
            Assert.That(overlay.Q<Label>("TerminalWatchesHudValue").resolvedStyle.fontSize, Is.EqualTo(16f).Within(0.01f));
        }

        [UnityTest]
        public IEnumerator TextSizeReachesWatchReadingsAndTheSeparatePinnedOverlay()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "size.hp",
                () =>
                {
                    return "87 / 100";
                },
                source: "Player",
                tier: CommandTier.Player
            );
            _terminal.SelectTab(TerminalTab.Watches);
            _terminal.SampleWatchesNow();
            Assert.That(Terminal.Watches.SetPinned("size.hp", true), Is.True);
            _terminal.SampleWatchesNow();

            foreach (TerminalTextSize size in new[] { TerminalTextSize.Medium, TerminalTextSize.Large, TerminalTextSize.Small })
            {
                _terminal.SetTextSize(size);
                yield return null;
                yield return null;
                VisualElement overlay = _terminal._watchesHudDocument.rootVisualElement;
                VisualElement row = FindRowPin("size.hp").parent;
                TerminalTextSizeMetrics metrics = TerminalTextSizeMetrics.For(size);
                float detail = size switch
                {
                    TerminalTextSize.Medium => 14f,
                    TerminalTextSize.Large => 16f,
                    _ => 12f,
                };
                Assert.That(overlay.ClassListContains(metrics.CssClass), Is.True, size.ToString());
                foreach (string name in new[] { "TerminalWatchesName", "TerminalWatchesValue" })
                {
                    Label label = row.Q<Label>(name);
                    Assert.That(label.resolvedStyle.fontSize, Is.EqualTo(metrics.LogFontSize).Within(0.01f), name);
                    Assert.That(label.worldBound.height, Is.GreaterThanOrEqualTo(metrics.LogFontSize), name);
                }
                foreach (string name in new[] { "TerminalWatchesHudName", "TerminalWatchesHudValue" })
                {
                    Label label = overlay.Q<Label>(name);
                    Assert.That(label.resolvedStyle.fontSize, Is.EqualTo(detail).Within(0.01f), name);
                    Assert.That(label.parent.worldBound.height, Is.GreaterThanOrEqualTo(detail + 6f), name);
                }

                Label source = row.Q<Label>("TerminalWatchesSource");
                bool narrow = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot").ClassListContains("terminal-root--narrow");
                float sourceSize = narrow && size == TerminalTextSize.Large ? 15f : detail;
                Assert.That(source.resolvedStyle.fontSize, Is.EqualTo(sourceSize).Within(0.01f));
                Assert.That(row.worldBound.height, Is.GreaterThanOrEqualTo(metrics.LogRowHeight));
            }
        }

        [UnityTest]
        public IEnumerator PinnedValuesUseTheTerminalFontWhileOpenAndClosed()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "hud.font",
                () =>
                {
                    return "123 fps";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            _terminal.SampleWatchesNow();
            Assert.That(Terminal.Watches.SetPinned("hud.font", true), Is.True);
            _terminal.SampleWatchesNow();
            yield return null;
            VisualElement hud = _terminal._watchesHudDocument.rootVisualElement.Q("TerminalWatchesHud");
            Assert.That(_terminal.CurrentFont != null, Is.True, "The pack must resolve a font");
            Assert.That(hud.style.unityFontDefinition.value.font, Is.EqualTo(_terminal.CurrentFont));

            _terminal.SetState(TerminalState.Closed);
            foreach (string path in new[] { "JetBrains_Mono/static/JetBrainsMono-Regular", "Source_Code_Pro/static/SourceCodePro-Regular" })
            {
                Font font = LoadAsset<Font>("Fonts/" + path + ".ttf");
                Assert.That(font != null, Is.True, path);
                _terminal.SetFont(font);
                yield return null;
                Assert.That(_terminal.IsClosed, Is.True);
                Assert.That(hud.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(hud.style.unityFontDefinition.value.font, Is.EqualTo(font));
                Label value = hud.Q<Label>("TerminalWatchesHudValue");
                Assert.That(value.resolvedStyle.unityFontDefinition.font, Is.EqualTo(font), path);
            }
        }

        [UnityTest]
        public IEnumerator PinnedValuesLeaveThePromptClearAtBothAnchors()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "hud.prompt",
                () =>
                {
                    return "42";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            Assert.That(Terminal.Watches.SetPinned("hud.prompt", true), Is.True);
            _terminal.maxHeight = 0.4f;
            _terminal.narrowWindowMinimumHeight = 0;
            _terminal.SetState(TerminalState.OpenSmall);
            VisualElement screen = _terminal._watchesHudDocument.rootVisualElement;
            VisualElement hud = screen.Q("TerminalWatchesHud");
            VisualElement command = _terminal._uiDocument.rootVisualElement.Q("TerminalContainer");
            foreach (TerminalAnchor anchor in new[] { TerminalAnchor.Top, TerminalAnchor.Bottom })
            {
                _terminal.windowAnchor = anchor;
                _terminal.watchesHudCorner = anchor == TerminalAnchor.Bottom ? TerminalHudCorner.BottomLeft : TerminalHudCorner.TopRight;
                _terminal.SampleWatchesNow();
                yield return WaitSeconds(0.1f);
                Assert.That(hud.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(hud.visible, Is.True, anchor.ToString());
                Assert.That(command.worldBound.height, Is.GreaterThan(0f));
                Assert.That(hud.worldBound.Overlaps(command.worldBound), Is.False, $"{hud.worldBound} covers {command.worldBound}");
                Assert.That(hud.worldBound.yMin, Is.GreaterThanOrEqualTo(screen.worldBound.yMin));
                Assert.That(hud.worldBound.yMax, Is.LessThanOrEqualTo(screen.worldBound.yMax));
            }

            _terminal.maxHeight = 1f;
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitSeconds(0.1f);
            Assert.That(hud.visible, Is.False, "Hide the overlay when the terminal fills the screen");
            _terminal.SetState(TerminalState.Closed);
            yield return WaitSeconds(0.1f);
            Assert.That(hud.visible, Is.True, "Restore pinned values when the terminal closes");
            Assert.That(hud.worldBound.yMax, Is.GreaterThan(screen.worldBound.yMax - 40f), "The pin returns to its bottom corner");
            Assert.That(Terminal.Watches.IsPinned("hud.prompt"), Is.True);
        }

        [UnityTest]
        public IEnumerator HudStaysVisibleWhenTerminalCloses()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "hud.bronze",
                () =>
                {
                    return "bronze-value";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            _terminal.SampleWatchesNow();
            Assert.That(Terminal.Watches.SetPinned("hud.bronze", true), Is.True);
            _terminal.SampleWatchesNow();

            VisualElement hudDocumentRoot = _terminal._watchesHudDocument.rootVisualElement;
            Assert.That(hudDocumentRoot.Q("TerminalWatchesHud").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The HUD shows before the close");

            _terminal.SetState(TerminalState.Closed);
            _terminal.SampleWatchesNow();
            yield return WaitSeconds(0.1f);
            _terminal.SampleWatchesNow();
            _terminal.SampleWatchesNow();

            Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed), "The terminal is closed");
            VisualElement hud = hudDocumentRoot.Q("TerminalWatchesHud");
            Assert.That(hud.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The HUD stays while the terminal is closed");
            Assert.That(
                hudDocumentRoot.Query<Label>("TerminalWatchesHudValue").ToList(),
                Has.Some.Matches<Label>(label =>
                {
                    return label.text == "bronze-value";
                }),
                "The HUD keeps updating pinned values while closed"
            );
        }

        [UnityTest]
        public IEnumerator ClassicGridAndPinnedOverlayFollowTheSelectedTheme()
        {
            yield return SpawnTerminal(open: true, themes: "Packs/Themes/ClassicThemes.asset");
            Terminal.Watches.Watch(
                "hud.ink",
                () =>
                {
                    return "ready";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            _terminal.SelectTab(TerminalTab.Watches);
            _terminal.SampleWatchesNow();
            Assert.That(Terminal.Watches.SetPinned("hud.ink", true), Is.True);
            _terminal.SampleWatchesNow();

            foreach (string theme in new[] { "berry-smoothie-theme", "slime-theme", "dark-theme" })
            {
                _terminal.SetTheme(theme);
                yield return WaitSeconds(0.1f);
                _terminal.SampleWatchesNow();
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                VisualElement overlay = _terminal._watchesHudDocument.rootVisualElement;
                foreach (VisualElement document in new[] { root, overlay })
                {
                    document.panel.Pick(Vector2.zero);
                    document.panel.Pick(Vector2.zero);
                    Assert.That(document.ClassListContains(theme), Is.True, theme);
                    Assert.That(document.ClassListContains("dxt-legacy"), Is.True, theme);
                }
                Button pin = FindRowPin("hud.ink");
                Assert.That(pin, Is.Not.Null);
                Label name = pin.parent.Q<Label>("TerminalWatchesName");
                Label source = pin.parent.Q<Label>("TerminalWatchesSource");
                Label hudName = overlay.Q<Label>("TerminalWatchesHudName");
                Assert.That(hudName, Is.Not.Null);
                Color32 expectedName = theme switch
                {
                    "berry-smoothie-theme" => Color.black,
                    "slime-theme" => new Color32(240, 240, 240, 255),
                    _ => new Color32(242, 242, 247, 255),
                };
                Color32 expectedDetail = theme switch
                {
                    "berry-smoothie-theme" => Color.black,
                    "slime-theme" => new Color32(180, 210, 230, 255),
                    _ => Color.white,
                };
                Assert.AreEqual(expectedName, (Color32)name.resolvedStyle.color, theme);
                Assert.AreEqual(expectedDetail, (Color32)source.resolvedStyle.color, theme);
                Assert.AreEqual(expectedDetail, (Color32)hudName.resolvedStyle.color, theme);
                string fill = string.Equals(theme, "slime-theme", StringComparison.Ordinal) ? "--button-bg" : "--terminal-bg";
                Assert.That(root.customStyle.TryGetValue(new CustomStyleProperty<Color>(fill), out Color original), Is.True);
                Assert.AreEqual((Color32)original, (Color32)overlay.Q("TerminalWatchesHud").resolvedStyle.backgroundColor, theme);
            }
        }

        [UnityTest]
        public IEnumerator TranslucentWatchGridAndPinsRestoreTheirBackgroundsAfterAThemeChange()
        {
            yield return SpawnTerminal(open: true, themes: "Packs/Themes/ClassicThemes.asset");
            _terminal.SetTheme("dark-theme");
            Terminal.Watches.Watch(
                "hud.surface",
                () =>
                {
                    return "ready";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            _terminal.SelectTab(TerminalTab.Watches);
            Assert.That(Terminal.Watches.SetPinned("hud.surface", true), Is.True);
            _terminal.SampleWatchesNow();
            yield return WaitSeconds(0.1f);
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            VisualElement overlay = _terminal._watchesHudDocument.rootVisualElement;
            VisualElement grid = root.Q("TerminalWatchesView");
            VisualElement hud = overlay.Q("TerminalWatchesHud");
            Color32 initialGrid = grid.resolvedStyle.backgroundColor;
            Color32 initialHud = hud.resolvedStyle.backgroundColor;
            StyleSheet overrides = LoadAsset<StyleSheet>("Tests/Runtime/HeaderColorOverrides.uss");
            VisualElement[] documents = { root, overlay };
            foreach (VisualElement document in documents)
            {
                document.styleSheets.Add(overrides);
                document.AddToClassList("test-translucent-watches");
            }
            foreach (bool opaque in new[] { false, true, false })
            {
                foreach (VisualElement document in documents)
                {
                    document.EnableInClassList("test-opaque-button", opaque);
                }
                yield return WaitSeconds(0.1f);
                ResolveStyles();
                Color32 surface = opaque ? Color.black : new Color32(122, 122, 122, 255);
                Color32 ink = opaque ? Color.white : Color.black;
                Assert.AreEqual(surface, (Color32)grid.resolvedStyle.backgroundColor);
                Assert.AreEqual(surface, (Color32)hud.resolvedStyle.backgroundColor);
                Button pin = FindRowPin("hud.surface");
                Assert.That(pin, Is.Not.Null);
                Assert.AreEqual(ink, (Color32)pin.resolvedStyle.color);
                foreach (string name in new[] { "TerminalWatchesName", "TerminalWatchesSource", "TerminalWatchesValue" })
                {
                    Assert.AreEqual(ink, (Color32)pin.parent.Q<Label>(name).resolvedStyle.color, name);
                }
                foreach (string name in new[] { "TerminalWatchesHudName", "TerminalWatchesHudValue" })
                {
                    Assert.AreEqual(ink, (Color32)hud.Q<Label>(name).resolvedStyle.color, name);
                }
            }

            foreach (VisualElement document in documents)
            {
                document.RemoveFromClassList("test-translucent-watches");
            }
            yield return WaitSeconds(0.1f);
            ResolveStyles();
            Assert.AreEqual(initialGrid, (Color32)grid.resolvedStyle.backgroundColor);
            Assert.AreEqual(initialHud, (Color32)hud.resolvedStyle.backgroundColor);

            void ResolveStyles()
            {
                foreach (VisualElement document in documents)
                {
                    document.panel.Pick(Vector2.zero);
                    document.panel.Pick(Vector2.zero);
                }
            }
        }

        [UnityTest]
        public IEnumerator HudRootCarriesThemeSheetsAndClass()
        {
            yield return SpawnTerminal(open: true);
            _terminal.SampleWatchesNow();

            VisualElement terminalRoot = _terminal._uiDocument.rootVisualElement.Q<VisualElement>("TerminalRoot");
            VisualElement hudDocumentRoot = _terminal._watchesHudDocument.rootVisualElement;
            Assert.That(hudDocumentRoot.styleSheets.count, Is.GreaterThan(0), "The HUD document mirrors the terminal's theme sheets");

            List<string> themeClasses = new();
            foreach (string cssClass in terminalRoot.GetClasses())
            {
                if (ThemeNameHelper.IsThemeName(cssClass))
                {
                    themeClasses.Add(cssClass);
                }
            }

            Assert.That(themeClasses, Is.Not.Empty, "Sanity: the terminal root carries the active theme class");
            foreach (string themeClass in themeClasses)
            {
                Assert.That(hudDocumentRoot.ClassListContains(themeClass), $"The HUD document carries the active theme class '{themeClass}' so the dxt role variables resolve");
            }
        }

        [UnityTest]
        public IEnumerator PinsPersistAcrossPlaySessionResets()
        {
#if UNITY_EDITOR
            yield return SpawnTerminal(open: false);
            Terminal.Watches.Watch(
                "hud.kept",
                () =>
                {
                    return "kept-value";
                },
                source: "Tests",
                tier: CommandTier.Player
            );
            Terminal.Shell.RunCommand("watch hud.kept");
            Assert.That(Terminal.Watches.IsPinned("hud.kept"), Is.True, "Sanity: the pin landed");

            if (_terminalObject != null)
            {
                Object.Destroy(_terminalObject);
                _terminalObject = null;
            }

            TerminalUI.ResetForNextPlaySession();
            yield return SpawnTerminal(open: false);

            Assert.That(Terminal.Watches.IsPinned("hud.kept"), Is.True, "Pins persist across the play-session reset");
            Assert.That(Terminal.Watches.TryGetEntry("hud.kept", out WatchEntry entry), Is.False, "The watch itself is session state and must re-register");
#else
            Assert.Ignore("Pin persistence rides on SessionState, which only exists in the editor.");
            yield break;
#endif
        }

        [UnityTest]
        public IEnumerator IdleHudWithFourWatchesAllocatesNothingPerFrame()
        {
            yield return SpawnTerminal(open: true);
            Terminal.Watches.Watch(
                "bench.alpha",
                () =>
                {
                    return "alpha";
                },
                source: "Bench",
                tier: CommandTier.Player
            );
            Terminal.Watches.Watch(
                "bench.bravo",
                () =>
                {
                    return "bravo";
                },
                source: "Bench",
                tier: CommandTier.Player
            );
            Terminal.Watches.Watch(
                "bench.charlie",
                () =>
                {
                    return "charlie";
                },
                source: "Bench",
                tier: CommandTier.Player
            );
            Terminal.Watches.Watch(
                "bench.delta",
                () =>
                {
                    return "delta";
                },
                source: "Bench",
                tier: CommandTier.Player
            );
            Assert.That(Terminal.Watches.SetPinned("bench.alpha", true), Is.True);
            Assert.That(Terminal.Watches.SetPinned("bench.bravo", true), Is.True);
            Assert.That(Terminal.Watches.SetPinned("bench.charlie", true), Is.True);
            Assert.That(Terminal.Watches.SetPinned("bench.delta", true), Is.True);

            /*
                The measured call is a gate-skipped frame by construction:
                the eight warmup iterations feed the gate, and the profiler
                window opens microseconds after the last one. Setting
                watchesSampleRate here documents the intent; the serialized
                field only re-derives the interval at apply, so the warmup
                cadence is what keeps the window deterministic. A due frame
                costs one small text allocation per changed displayed value
                (the fps and frame built-ins move); that is a sample-cadence
                cost, not a per-frame one, and the registry doc comment
                records it.
             */
            _terminal.watchesSampleRate = 0.5f;
            _terminal.SampleWatchesNow();
            VisualElement hudDocumentRoot = _terminal._watchesHudDocument.rootVisualElement;
            Assert.That(
                hudDocumentRoot.Query<VisualElement>("TerminalWatchesHudRow").ToList().Count,
                Is.EqualTo(4),
                "Sanity: the idle HUD renders exactly the four pinned watches"
            );

            /*
                The per-frame path: every frame where no sample is due pays
                one gate compare and zero allocations, which is the C4
                acceptance criterion. A due frame costs one small text
                allocation per changed displayed value (the fps and frame
                built-ins move); that is a sample-cadence cost, not a
                per-frame one, and the registry doc comment records it.
             */
            AllocationAssertions.AssertZeroAllocations("idle watch frame gate (HUD with 4 pinned watches)", _terminal.UpdateWatchesSampling);
        }

        private IEnumerator SpawnTerminal(bool open, string themes = "Packs/Themes/Medium.asset", TerminalTextSize textSize = TerminalTextSize.Small)
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("WatchesTerminal");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal._persistedTextSize = textSize;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal._themePack = LoadAsset<TerminalThemePack>(themes);
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            _terminalObject.SetActive(true);
            yield return WaitSeconds(0.1f);
            if (open)
            {
                _terminal.SetState(TerminalState.OpenFull);
                yield return WaitSeconds(0.1f);
            }
#else
            Assert.Ignore("Watches UI coverage runs in the editor Play Mode suite.");
            yield break;
#endif
        }

        private Button FindRowPin(string watchName)
        {
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            List<VisualElement> rows = root.Query<VisualElement>("TerminalWatchesRow").ToList();
            for (int index = 0; index < rows.Count; ++index)
            {
                Label name = rows[index].Q<Label>("TerminalWatchesName");
                if (name != null && string.Equals(name.text, watchName, StringComparison.Ordinal))
                {
                    return rows[index].Q<Button>("TerminalWatchesPin");
                }
            }

            return null;
        }
    }
}
