namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using Backend;
    using Components;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    public sealed class CommandPaletteTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";

        /*
            Readiness-poll headroom, not a fixed expectation: under editor
            throttling (unfocused/agent-driven panels) caret parks and focus
            writes can take far more than the ~60 frames a focused editor
            needs, and the two-pass caret stick rule needs several passes to
            land. The polls exit the frame they succeed, so the extra
            headroom never slows a green run.
         */
        private const int FrameBudget = 600;

        private static readonly string[] InventoryItems = { "pickaxe", "torch", "torch pick" };

        private static readonly TerminalLogType[] AllLogTypes =
        {
            TerminalLogType.Error,
            TerminalLogType.Assert,
            TerminalLogType.Warning,
            TerminalLogType.Exception,
            TerminalLogType.Message,
            TerminalLogType.Input,
            TerminalLogType.ShellMessage,
        };

        private CommandPaletteUI _palette;
        private GameObject _paletteObject;
        private GameObject _terminalObject;

        /*
            Delivery witness and clipboard verdict for the clipboard-key
            fixtures, the same two signals the terminal paste fixtures
            measure: _keyRouted is set by a trickle-down KeyDownEvent
            callback on the palette root (StopPropagation does not stop
            same-element callbacks, so it fires even when the product
            consumes the key), and _clipboardProbeHeld records whether the
            host clipboard held a direct write across two consecutive
            passes.
         */
        private bool _keyRouted;
        private bool _clipboardProbeHeld;

        private PanelSettings _panelSettings;
        private TerminalUI _sharedTerminal;
        private GameObject _extraPaletteObject;
        private readonly List<ScriptableObject> _spawnedAssets = new();

        private static T LoadPack<T>(string relativePath)
            where T : UnityEngine.Object
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        private static void RegisterPair()
        {
            Terminal.Shell.AddCommand("paletteping1", _ => { }, help: "first");
            Terminal.Shell.AddCommand("paletteping2", _ => { }, help: "second");
        }

        private static void RegisterEchoCommand()
        {
            /*
                Emits the two log shapes an output-producing command produces
                (like list-fonts) so the palette's output capture has entries
                to surface.
             */
            Terminal.Shell.AddCommand(
                "paletteecho",
                _ =>
                {
                    Terminal.Log(TerminalLogType.Message, "Fira Mono");
                    Terminal.Log(TerminalLogType.Warning, "No font pack found.");
                },
                help: "Echoes two output lines"
            );
        }

        private static void AssertResolved(string key, string expectedName, bool shift, bool ctrl)
        {
            InputHelpers.CachedKeyName resolved = InputHelpers.ResolveKeyName(key);
            Assert.AreEqual(expectedName, resolved.Name, $"Resolved key name for '{key}'");
            Assert.AreEqual(shift, resolved.ShiftRequired, $"Shift requirement for '{key}'");
            Assert.AreEqual(ctrl, resolved.CtrlRequired, $"Ctrl requirement for '{key}'");
        }

#if UNITY_EDITOR
        private static void AssertSelectedInk(VisualElement root, Color32 name, Color32 detail)
        {
            root.panel.Pick(Vector2.zero);
            root.panel.Pick(Vector2.zero);
            VisualElement row = root.Q(className: "palette-row-selected");
            Assert.That(row, Is.Not.Null);
            Assert.AreEqual(name, (Color32)row.Q<Label>(className: "palette-row-name").resolvedStyle.color, "Selected command");
            Assert.AreEqual(detail, (Color32)row.Q<Label>(className: "palette-row-help").resolvedStyle.color, "Selected help");
            Assert.AreEqual(detail, (Color32)row.Q<Label>(className: "palette-row-hint").resolvedStyle.color, "Selected hint");
        }

        private static void AssertSelectionColor(VisualElement root, VisualElement selected, Color32 expected)
        {
            IPanel panel = selected.panel;
            Assert.That(panel, Is.Not.Null, "The selected row must be attached to a panel");
            /* Pick validates styles in batch mode. A styles callback can invalidate them once more. */
            panel.Pick(Vector2.zero);
            panel.Pick(Vector2.zero);
            Assert.AreEqual(1f, selected.resolvedStyle.borderTopWidth, "BaseStyles must style the selected row");
            foreach (TimeValue duration in selected.resolvedStyle.transitionDuration)
            {
                Assert.AreEqual(0f, duration.value, "The fixture must disable row transitions");
            }
            bool inheritedLegacy = selected.customStyle.TryGetValue(new CustomStyleProperty<Color>("--button-selected-bg"), out Color legacy);
            Assert.AreEqual(
                expected,
                (Color32)selected.resolvedStyle.backgroundColor,
                $"Legacy class: {root.ClassListContains("dxt-legacy")}. Inherited legacy color: {inheritedLegacy} ({(Color32)legacy})."
            );
        }
#endif

        private static CommandCompletionProvider InventoryStage()
        {
            return (in CommandCompletionContext context, List<CommandCompletion> results) =>
            {
                foreach (string item in InventoryItems)
                {
                    if (item.StartsWith(context.Token, StringComparison.Ordinal))
                    {
                        results.Add(new CommandCompletion(item));
                    }
                }
            };
        }

        private static void RegisterInventoryCommand()
        {
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "pickitem",
                        Handler = (context, arguments) => { },
                        CompletionProvider = InventoryStage(),
                    }
                )
            );
        }

        private static void RegisterSpawnItemCommand()
        {
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "spawnitem",
                        Handler = (context, arguments) => { },
                        CompletionProvider = CommandCompletionProviders.Staged(InventoryStage(), (in CommandCompletionContext context, List<CommandCompletion> results) =>
                        {
                            foreach (string count in new[] { "1", "2", "3" })
                            {
                                results.Add(new CommandCompletion(count));
                            }
                        }),
                    }
                )
            );
        }

        private static void RegisterEmptyChoiceCommand()
        {
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "emptychoice",
                        Handler = (context, arguments) => { },
                        CompletionProvider = (in CommandCompletionContext context, List<CommandCompletion> results) => { },
                    }
                )
            );
        }

        private static void RegisterEditorOnlyCommand()
        {
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "editcommand",
                        Contexts = CommandExecutionContexts.EditorEditMode,
                        Handler = (context, arguments) => { },
                        CompletionProvider = (in CommandCompletionContext context, List<CommandCompletion> results) =>
                        {
                            results.Add(new CommandCompletion("editvalue"));
                        },
                    }
                )
            );
        }

        [SetUp]
        public void SetUp()
        {
            Terminal.Buffer = new CommandLog(64, null);
            Terminal.History = new CommandHistory(64);
            Terminal.Shell = new CommandShell(Terminal.History);
            Terminal.AutoComplete = new CommandAutoComplete(Terminal.History, Terminal.Shell);
        }

        [TearDown]
        public void TearDown()
        {
            if (_paletteObject != null)
            {
                UnityEngine.Object.Destroy(_paletteObject);
            }

            if (_terminalObject != null)
            {
                UnityEngine.Object.Destroy(_terminalObject);
            }

            _sharedTerminal = null;

            if (_extraPaletteObject != null)
            {
                UnityEngine.Object.Destroy(_extraPaletteObject);
                _extraPaletteObject = null;
            }
            if (_panelSettings != null)
            {
                UnityEngine.Object.Destroy(_panelSettings);
            }

            for (int index = _spawnedAssets.Count - 1; 0 <= index; --index)
            {
                if (_spawnedAssets[index] != null)
                {
                    UnityEngine.Object.Destroy(_spawnedAssets[index]);
                }
            }

            _spawnedAssets.Clear();

            /*
                Re-seed the shared session so the post-fixture state is
                deterministic even when a test replaced it with a bootstrap
                or nulled the backends.
             */
            Terminal.Buffer = new CommandLog(64, null);
            Terminal.History = new CommandHistory(64);
            Terminal.Shell = new CommandShell(Terminal.History);
            Terminal.AutoComplete = new CommandAutoComplete(Terminal.History, Terminal.Shell);
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator QuickLaunchContrastFollowsSelectionAndThemeChanges()
        {
            yield return SpawnPalette(theme: LoadPack<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss"));
            RegisterPair();
            _palette.Open();
            VisualElement root = _palette._paletteRoot;
            foreach (
                string sheet in new[] { "Styles/Themes/DarkTheme.uss", "Styles/Themes/SlimeTheme.uss", "Styles/Themes/DxThemes.uss", "Tests/Runtime/PaletteColorOverrides.uss" }
            )
            {
                StyleSheet colors = LoadPack<StyleSheet>(sheet);
                Assert.That(colors != null, sheet);
                root.styleSheets.Add(colors);
            }
            root.AddToClassList("dark-theme");
            _palette.SetQuery("paletteping");
            VisualElement results = root.Q(className: "palette-results");
            AssertSelectedInk(root, Color.white, Color.white);
            Assert.That(_palette.MoveSelection(1), Is.True);
            AssertSelectedInk(root, Color.white, Color.white);
            Assert.That(_palette._rows[1].ClassListContains("palette-row-selected"), Is.True);

            root.RemoveFromClassList("dark-theme");
            root.AddToClassList("slime-theme");
            AssertSelectedInk(root, Color.black, Color.black);
            Assert.AreEqual(new Color32(0, 116, 188, 255), (Color32)results.resolvedStyle.backgroundColor);
            Assert.That(root.customStyle.TryGetValue(new CustomStyleProperty<Color>("--button-selected-text"), out Color original), Is.True);
            Assert.AreEqual(new Color32(0, 116, 188, 255), (Color32)original, "The original theme stays intact outside the results.");

            root.AddToClassList("dx-dark-theme");
            AssertSelectedInk(root, new Color32(230, 237, 243, 255), new Color32(154, 163, 175, 255));
            Assert.That(results.style.backgroundColor.keyword, Is.EqualTo(StyleKeyword.Null));
            root.RemoveFromClassList("dx-dark-theme");
            AssertSelectedInk(root, Color.black, Color.black);
        }

        [UnityTest]
        public IEnumerator QuickLaunchKeepsTheEditorAndShortcutsVisibleWhenResultsOverflow()
        {
            yield return SpawnPalette(withFont: true, theme: LoadPack<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss"));
            for (int index = 0; index < 10; ++index)
            {
                Assert.That(Terminal.Shell.AddCommand("paletteitem" + index, _ => { }), Is.True);
            }

            _palette.Open();
            VisualElement root = _palette._paletteRoot;
            VisualElement panel = root.Q("PalettePanel");
            Label footer = _palette._footer;
            _palette._input.value = "paletteite";
            _palette.SetQuery(_palette._input.value);
            foreach (TerminalTextSize size in new[] { TerminalTextSize.Small, TerminalTextSize.Medium, TerminalTextSize.Large })
            {
                _palette.SetTextSize(size);
                foreach ((int width, int height) in new[] { (300, 360), (397, 489), (640, 360), (1024, 900) })
                {
                    root.style.width = width;
                    root.style.height = height;
                    yield return null;
                    yield return null;
                    yield return null;
                    string scenario = $"{width} x {height}, {size}";
                    Assert.That(footer.text, Does.Contain("Esc close"), scenario);
                    Assert.That(footer.text, Does.Contain("Tab accept"), scenario);
                    Assert.That(footer.text, Does.Contain("↑↓ select"), scenario);
                    Assert.That(footer.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.Normal), scenario);
                    foreach (string line in footer.text.Split('\n'))
                    {
                        Vector2 natural = footer.MeasureTextSize(line, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
                        Assert.That(natural.x, Is.LessThanOrEqualTo(footer.contentRect.width + 1f), $"{scenario} did not fit {line}");
                    }
                    Vector2 wrapped = footer.MeasureTextSize(footer.text, footer.contentRect.width, VisualElement.MeasureMode.Exactly, 0f, VisualElement.MeasureMode.Undefined);
                    Assert.That(wrapped.y, Is.LessThanOrEqualTo(footer.contentRect.height + 1f), scenario);
                    Assert.That(footer.worldBound.xMax, Is.LessThanOrEqualTo(panel.worldBound.xMax + 1f), scenario);
                    Assert.That(footer.worldBound.yMax, Is.LessThanOrEqualTo(panel.worldBound.yMax + 1f), scenario);
                    Assert.That(panel.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1f), scenario);
                    Assert.That(_palette._results.contentViewport.layout.height, Is.GreaterThanOrEqualTo(44f), scenario);
                    Assert.That(_palette._input.worldBound.yMin, Is.GreaterThanOrEqualTo(root.worldBound.yMin - 1f), scenario);
                    if (height == 900)
                    {
                        Assert.That(panel.layout.y, Is.EqualTo(height * _palette.verticalPosition).Within(1f), scenario);
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator NarrowQuickLaunchSuggestionStaysInsideTheValidationBar()
        {
            yield return SpawnPalette(withFont: true, theme: LoadPack<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss"));
            Assert.That(Terminal.Shell.AddCommand("spawn", _ => { }), Is.True);
            _palette.Open();
            VisualElement root = _palette._paletteRoot;
            _palette._input.value = "spwan goblin";
            _palette.SetQuery(_palette._input.value);
            foreach (int width in new[] { 300, 390, 479, 480 })
            {
                root.style.width = width;
                yield return null;
                yield return null;
                bool narrow = width < 480;
                Assert.That(root.ClassListContains("palette-root--narrow"), Is.EqualTo(narrow));
                Button fix = root.Q<Button>("CommandValidationSuggestion");
                Assert.That(fix.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(fix.worldBound.xMax, Is.LessThanOrEqualTo(fix.parent.worldBound.xMax + 1f));
                if (narrow)
                {
                    Assert.That(fix.layout.width, Is.GreaterThanOrEqualTo(44f));
                    Assert.That(fix.layout.height, Is.GreaterThanOrEqualTo(44f));
                    Assert.That(_palette._input.layout.height, Is.GreaterThanOrEqualTo(44f));
                }
                else
                {
                    Assert.That(fix.layout.height, Is.LessThan(44f));
                }
            }
        }

        [UnityTest]
        public IEnumerator PartialLegacyPaletteColorsYieldToSemanticRoles()
        {
            ThemeStyleSheet panelTheme = LoadPack<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            Assert.That(panelTheme != null, "The package panel theme must import");
            yield return SpawnPalette(theme: panelTheme);
            RegisterPair();
            _palette.Open();

            VisualElement root = _palette._paletteRoot;
            StyleSheet semanticTheme = LoadPack<StyleSheet>("Styles/Themes/DxThemes.uss");
            Assert.That(semanticTheme != null, "The shipped semantic theme must import");
            root.styleSheets.Add(semanticTheme);
            /* Keep the fixture's legacy color after Dx Dark enables its semantic roles. */
            StyleSheet overrides = LoadPack<StyleSheet>("Tests/Runtime/PaletteColorOverrides.uss");
            Assert.That(overrides != null, "The palette override sheet must import");
            root.styleSheets.Add(overrides);
            root.panel.Pick(Vector2.zero);
            _palette.SetQuery("paletteping");
            VisualElement selected = root.Q(className: "palette-row-selected");
            Assert.That(selected != null, "Opening the palette selects a result");
            AssertSelectionColor(root, selected, new Color32(69, 79, 92, 255));

            root.AddToClassList("partial-legacy");
            root.panel.Pick(Vector2.zero);
            CustomStyleProperty<Color> legacySelection = new("--button-selected-bg");
            Assert.That(root.customStyle.TryGetValue(legacySelection, out Color legacy), Is.True, "The legacy color must reach the palette root");
            Assert.AreEqual(new Color32(197, 81, 34, 255), (Color32)legacy);
            AssertSelectionColor(root, selected, (Color32)legacy);

            root.AddToClassList("partial-semantic");
            AssertSelectionColor(root, selected, (Color32)legacy);

            root.AddToClassList("dx-dark-theme");
            AssertSelectionColor(root, selected, new Color32(18, 48, 31, 255));
            Assert.That(root.ClassListContains("dxt-legacy"), Is.False, "A complete semantic theme must disable legacy styling");
            Assert.That(root.customStyle.TryGetValue(legacySelection, out Color retainedLegacy), Is.True);
            Assert.AreEqual((Color32)legacy, (Color32)retainedLegacy, "The two selection rules must resolve to different colors");
        }
#endif

        [Test]
        public void HotkeyParsingResolvesModifiersAndNames()
        {
            AssertResolved("space", "space", shift: false, ctrl: false);
            AssertResolved("ctrl+space", "space", shift: false, ctrl: true);
            AssertResolved("control+space", "space", shift: false, ctrl: true);
            AssertResolved("CTRL+Space", "Space", shift: false, ctrl: true);
            AssertResolved("#space", "space", shift: true, ctrl: false);
            AssertResolved("shift+space", "space", shift: true, ctrl: false);
            AssertResolved("ctrl+shift+a", "a", shift: true, ctrl: true);
            AssertResolved("shift+ctrl+a", "a", shift: true, ctrl: true);
            AssertResolved("a", "a", shift: false, ctrl: false);
            AssertResolved("#a", "a", shift: true, ctrl: false);
            AssertResolved("escape", "escape", shift: false, ctrl: false);
            AssertResolved("ctrl+", "ctrl+", shift: false, ctrl: false);
            AssertResolved(string.Empty, string.Empty, shift: false, ctrl: false);
        }

        [Test]
        public void IsKeyPressedRejectsInvalidInputWithoutThrowing()
        {
            Assert.IsFalse(InputHelpers.IsKeyPressed(null, InputMode.LegacyInputSystem));
            Assert.IsFalse(InputHelpers.IsKeyPressed(string.Empty, InputMode.LegacyInputSystem));
            Assert.IsFalse(InputHelpers.IsKeyPressed("space", default));
        }

        [Test]
        public void RankTiersMatchExactPrefixThenSubsequence()
        {
            Assert.AreEqual(CommandPaletteSearch.ExactMatch, CommandPaletteSearch.Rank("alpha", "alpha"));
            Assert.AreEqual(CommandPaletteSearch.PrefixMatch, CommandPaletteSearch.Rank("alpha", "alphabet"));
            Assert.AreEqual(CommandPaletteSearch.SubsequenceMatch, CommandPaletteSearch.Rank("alpha", "zalphabet"));
            Assert.AreEqual(CommandPaletteSearch.NoMatch, CommandPaletteSearch.Rank("alpha", "beta"));
            Assert.AreEqual(CommandPaletteSearch.NoMatch, CommandPaletteSearch.Rank(string.Empty, "beta"));
        }

        [Test]
        public void RankMatchingIsCaseInsensitive()
        {
            Assert.AreEqual(CommandPaletteSearch.ExactMatch, CommandPaletteSearch.Rank("ALPHA", "alpha"));
            Assert.AreEqual(CommandPaletteSearch.PrefixMatch, CommandPaletteSearch.Rank("Alpha", "ALPHABET"));
            Assert.AreEqual(CommandPaletteSearch.PrefixMatch, CommandPaletteSearch.Rank("ZALPHA", "zalphabet"));
            Assert.AreEqual(CommandPaletteSearch.SubsequenceMatch, CommandPaletteSearch.Rank("LPHAB", "zalphabet"));
        }

        [Test]
        public void FilterGroupsMatchesByTierPreservingSourceOrderWithinTier()
        {
            List<string> source = new() { "zalphabet", "beta", "alphabet", "alpha" };
            List<string> results = new();

            CommandPaletteSearch.Filter("alpha", source, results);

            Assert.AreEqual(new[] { "alpha", "alphabet", "zalphabet" }, results.ToArray(), "Exact matches come first, then prefixes, then subsequence matches");
        }

        [Test]
        public void FilterEmptyQueryReturnsSourceOrder()
        {
            List<string> source = new() { "zeta", "alpha", "beta" };
            List<string> results = new();

            CommandPaletteSearch.Filter(string.Empty, source, results);

            Assert.AreEqual(source.ToArray(), results.ToArray());
        }

        [UnityTest]
        public IEnumerator OpenShowsBarOnlyAndFocusesInput()
        {
            yield return SpawnPalette();
            Terminal.Shell.AddCommand("paletteping", _ => { }, help: "test command");

            int openedCount = 0;
            _palette.Opened += _ =>
            {
                ++openedCount;
            };
            _palette.Open();
            yield return null;

            Assert.IsTrue(_palette.IsOpen, "Open() must open the palette");
            Assert.AreEqual(1, openedCount, "Opened must fire exactly once per open");
            Assert.AreEqual(0, _palette._matchNames.Count, "A blank query keeps the bar collapsed with no listed commands");
            AssertResultsCollapsed("Opening without a query shows only the bar");
            yield return WaitForFocusedInput("The palette input should be focused after open");
        }

        /*
            A palette that builds before the terminal's first UI build reads
            a null CurrentFont (the pack font resolves during that first
            build); each open re-applies the font so the bar renders the
            pack font without waiting for its own rebuild.
         */
        [UnityTest]
        public IEnumerator ReopeningAfterTerminalBuildAppliesResolvedFont()
        {
            yield return SpawnPalette();
            _palette.Open();
            yield return null;

            Assert.That(_palette._paletteRoot.style.unityFontDefinition.value.font == null, "Sanity: the palette built before the terminal resolved a pack font");

            _terminalObject = new GameObject("PaletteFontTerminal");
            _terminalObject.SetActive(false);
            UIDocument terminalDocument = _terminalObject.AddComponent<UIDocument>();
            terminalDocument.panelSettings = _panelSettings;
            TerminalUI terminal = _terminalObject.AddComponent<TerminalUI>();
            terminal._uiDocument = terminalDocument;
            terminal.resetStateOnInit = true;
            terminal.easeOutTime = 0f;
            terminal.easeInTime = 0f;
            terminal._themePack = LoadPack<TerminalThemePack>("Packs/Themes/Medium.asset");
            TerminalFontPack pack = UnityEngine.Object.Instantiate(LoadPack<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset"));
            _spawnedAssets.Add(pack);
            Font symbols = LoadPack<Font>("Fonts/B612_Mono/B612Mono-Regular.ttf");
            Assert.That(symbols != null, Is.True);
            pack._emojiFallback = symbols;
            terminal._fontPack = pack;
            _terminalObject.SetActive(true);
            terminal.SetState(TerminalState.OpenFull);

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && terminal._commandInput == null)
            {
                yield return null;
            }

            Assert.That(terminal._commandInput != null, "Sanity: the terminal's first open builds the tree");
            Assert.That(terminal.CurrentFont != null, "Sanity: the first build resolved the pack font");

            _palette.Close();
            _palette.Open();
            yield return null;

            Font appliedFont = _palette._paletteRoot.style.unityFontDefinition.value.font;
            Assert.AreEqual(terminal.CurrentFont, appliedFont, "A palette opened after the terminal's first build renders the pack font");

            const string draft = "launch 🚀 ☀";
            _palette._input.value = draft;
            yield return null;
            VisualElement panel = _palette._paletteRoot.Q("PalettePanel");
            UnityEngine.TextCore.Text.FontAsset composite = panel.style.unityFontDefinition.value.fontAsset;
            Assert.That(composite != null, Is.True, "Quick launch can display a symbol before any log contains it");
            UnityEngine.TextCore.Text.FontAsset fallback = composite.fallbackFontAssetTable[0];
            Assert.That(fallback.sourceFontFile == symbols, Is.True);
            Assert.That(fallback.HasCharacter(0x2600), Is.True, "B612 provides the sun symbol");
            Assert.That(_palette._input.value, Is.EqualTo(draft));
        }

        /*
            The bar's half of the command line's undo, and the reason the
            feature is not terminal-only: the bar's search field had no history
            either, and a developer who mistypes a command name in the launcher
            has nowhere to take it back to.

            Driven through the bar's own routing rather than a key sent at the
            root, for the reason the terminal's undo suite gives: a host that
            does not route synthetic keys cannot tell "the key never arrived"
            from "the routing is broken", so a delivery-based test goes red for
            an environment fact while measuring nothing.
         */
        [UnityTest]
        public IEnumerator UndoTakesTheQueryBackToTheStateBeforeTheLastKeystroke()
        {
            yield return SpawnPalette();
            _palette.Open();
            yield return null;

            _palette._input.value = "palettep";
            yield return null;
            _palette._input.value = "palettepin";
            yield return null;

            yield return SendHistoryKey(KeyCode.Z, EventModifiers.Control);

            Assert.AreEqual("palettep", _palette._input.value, "One Ctrl+Z drops the character that was typed");
        }

        /*
            A Tab applied by the bar is a value write of its own, recorded
            through SetInputValue rather than on a change event - a write that
            notifies nothing is invisible to OnInputChanged, so without this the
            applied candidate would be a state the stack had never seen and the
            first undo would step over it.
         */
        [UnityTest]
        public IEnumerator UndoTakesBackTheCandidateTabApplied()
        {
            yield return SpawnPalette();
            Assert.IsTrue(Terminal.Shell.AddCommand("paletteundo", _ => { }, minArgs: 0, maxArgs: 0, help: "test"), "Sanity: the candidate command registers");

            _palette.Open();
            yield return null;

            _palette._input.value = "paletteun";
            yield return null;
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !_palette.TryGetSelected(out _))
            {
                yield return null;
            }

            Assert.IsTrue(_palette.TryGetSelected(out string selected), "The query matches the registered command");
            Assert.AreEqual("paletteundo", selected, "And the match is the command name");

            _palette.ApplySelected();
            yield return null;
            Assert.AreEqual("paletteundo", _palette._input.value, "Sanity: the applied candidate is on the field");

            yield return SendHistoryKey(KeyCode.Z, EventModifiers.Control);

            Assert.AreEqual("paletteun", _palette._input.value, "The undo returned to the query the application replaced");
        }

        [UnityTest]
        public IEnumerator ZWithoutTheCommandModifierLeavesTheQueryAlone()
        {
            yield return SpawnPalette();
            _palette.Open();
            yield return null;

            _palette._input.value = "palettep";
            yield return null;
            _palette._input.value = "palettepin";
            yield return null;

            yield return SendHistoryKey(KeyCode.Z, EventModifiers.None);

            Assert.AreEqual("palettepin", _palette._input.value, "A bare Z is not claimed, so the query is where it was");
        }

        [UnityTest]
        public IEnumerator TypedQueryRanksPrefixesOverSubsequences()
        {
            yield return SpawnPalette();
            Terminal.Shell.AddCommand("alphabet", _ => { }, help: "prefix match");
            Terminal.Shell.AddCommand("zalphabet", _ => { }, help: "subsequence match");

            _palette.Open();
            yield return null;
            _palette._input.value = "alpha";
            yield return null;

            Assert.AreEqual(new[] { "alphabet", "zalphabet" }, _palette._matchNames.ToArray(), "Prefix matches outrank subsequence matches");
            Assert.IsTrue(_palette.TryGetSelected(out string selected));
            Assert.AreEqual("alphabet", selected, "Selection resets to the first match");
            AssertResultsExpanded("Typing reveals the results dropdown");
        }

        [UnityTest]
        public IEnumerator TypingRevealsResultsAndClearingCollapses()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return null;
            AssertResultsCollapsed("A blank bar starts collapsed");

            _palette._input.value = "paletteping";
            yield return null;

            AssertResultsExpanded("Typing reveals the results dropdown");
            Assert.AreEqual(new[] { "paletteping1", "paletteping2" }, _palette._matchNames.ToArray(), "Matches list in the shell's ordinal order");

            _palette._input.value = string.Empty;
            yield return null;

            Assert.AreEqual(0, _palette._matchNames.Count, "Clearing the input clears the matches");
            AssertResultsCollapsed("Clearing the input collapses back to the bar");
        }

        [UnityTest]
        public IEnumerator NavigateAutoLoadsSelectionIntoInput()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteping";
            yield return null;

            Assert.AreEqual(new[] { "paletteping1", "paletteping2" }, _palette._matchNames.ToArray(), "Both commands match the typed prefix in ordinal order");

            Assert.IsTrue(_palette.MoveSelection(1), "Moving down from the first row succeeds");
            Assert.IsTrue(_palette.TryGetSelected(out string down), "Selection survives navigation");
            Assert.AreEqual("paletteping2", down, "One down move lands on the second row");
            Assert.AreEqual("paletteping2", _palette._input.value, "Arrow navigation auto-loads the selected command name into the input");
            Assert.AreEqual(
                new[] { "paletteping1", "paletteping2" },
                _palette._matchNames.ToArray(),
                "Auto-loading keeps the match list so the typed query still drives the filter"
            );

            Assert.IsFalse(_palette.MoveSelection(1), "Moving past the last row is rejected");
            Assert.AreEqual("paletteping2", _palette._input.value, "A rejected move keeps the loaded name");

            Assert.IsTrue(_palette.MoveSelection(-1), "Moving up from the second row succeeds");
            Assert.IsTrue(_palette.TryGetSelected(out string up), "Selection survives navigation");
            Assert.AreEqual("paletteping1", up);
            Assert.AreEqual("paletteping1", _palette._input.value, "Moving up auto-loads again");
            Assert.IsFalse(_palette.MoveSelection(-1), "Moving past the first row is rejected");
            yield return WaitForCaret("paletteping1".Length, "Auto-loading parks the caret at the end of the loaded name");
            Assert.IsTrue(
                _palette._input.selectIndex == _palette._input.cursorIndex || _palette._pendingCaretIndex == "paletteping1".Length,
                "Auto-loading collapses the selection"
            );
        }

        [UnityTest]
        public IEnumerator EnterAfterAutoLoadRunsLoadedName()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteping";
            yield return null;
            Assert.IsTrue(_palette.MoveSelection(1), "Navigate to the second row");
            Assert.AreEqual("paletteping2", _palette._input.value, "The selection auto-loads");

            yield return SendKeyDown(KeyCode.Return);

            Assert.IsFalse(_palette.IsOpen, "Enter runs the loaded name and closes");
            string[] history = CollectHistory();
            Assert.IsTrue(0 < history.Length, "The executed command must be recorded in history");
            Assert.AreEqual("paletteping2", history[^1], "Enter executes the auto-loaded name, not the typed filter query");
        }

        [UnityTest]
        public IEnumerator EditingAfterAutoLoadReFilters()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteping";
            yield return null;
            Assert.IsTrue(_palette.MoveSelection(1), "Navigate to the second row");
            Assert.AreEqual("paletteping2", _palette._input.value, "The selection auto-loads");

            _palette._input.value = "paletteping1x";
            yield return null;

            Assert.AreEqual(0, _palette._matchNames.Count, "Editing after auto-load re-runs the filter on the edited text");
            AssertResultsCollapsed("No matches collapse the results");
        }

        [UnityTest]
        public IEnumerator SubmitRunsCommandTextAndCloses()
        {
            yield return SpawnPalette();
            int executed = 0;
            Terminal.Shell.AddCommand(
                "paletteping",
                _ =>
                {
                    ++executed;
                },
                help: "test command"
            );

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteping";
            yield return null;

            Assert.IsTrue(_palette.Submit(), "A valid command submits successfully");
            Assert.AreEqual(1, executed, "The command handler must run exactly once");
            Assert.IsFalse(_palette.IsOpen, "A successful submission closes the palette");
        }

        [UnityTest]
        public IEnumerator CustomPaletteKeysReplaceDefaultsAndAllowAlternativesOrDisabling()
        {
            yield return SpawnPalette();
            int executions = 0;
            Assert.That(
                Terminal.Shell.AddCommand(
                    "palettecustomkeys1",
                    _ =>
                    {
                        ++executions;
                    },
                    minArgs: 0,
                    maxArgs: 0
                ),
                Is.True
            );
            Assert.That(
                Terminal.Shell.AddCommand(
                    "palettecustomkeys2",
                    _ =>
                    {
                        ++executions;
                    },
                    minArgs: 0,
                    maxArgs: 0
                ),
                Is.True
            );
            _palette.keyBindings.paletteNext = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F6), new ConsoleKeyBindings.Shortcut(KeyCode.F11) };
            _palette.keyBindings.palettePrevious = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F7) };
            _palette.keyBindings.paletteSubmit = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F8) };
            _palette.keyBindings.paletteClose = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F9) };
            _palette.keyBindings.paletteComplete = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F10) };
            _palette.Open();
            _palette._input.SetValueWithoutNotify("palettecustomkeys");
            _palette.SetQuery("palettecustomkeys");
            Assert.That(_palette._matchNames, Is.EqualTo(new[] { "palettecustomkeys1", "palettecustomkeys2" }));

            Label footer = _palette._paletteRoot.Q<Label>("PaletteFooter");
            Assert.That(footer.text, Does.Contain("F7 previous").And.Contain("F6 next").And.Not.Contain("F11"));
            Assert.That(footer.text, Does.Contain("F8 run").And.Contain("F9 close").And.Contain("F10 accept"));
            Assert.That(footer.text, Does.Not.Contain("Esc close").And.Not.Contain("Enter run"));

            KeyCode[] previousKeys = { KeyCode.DownArrow, KeyCode.UpArrow, KeyCode.Return, KeyCode.KeypadEnter, KeyCode.Escape, KeyCode.Tab };
            foreach (KeyCode key in previousKeys)
            {
                Dispatch(key, handled: false);
                Assert.That(_palette.IsOpen, Is.True);
                Assert.That(_palette._input.value, Is.EqualTo("palettecustomkeys"));
                Assert.That(_palette.TryGetSelected(out string selected), Is.True);
                Assert.That(selected, Is.EqualTo("palettecustomkeys1"));
                Assert.That(executions, Is.Zero);
            }

            Dispatch(KeyCode.F10, handled: true);
            Assert.That(_palette._input.value, Is.EqualTo("palettecustomkeys1"));
            _palette._input.SetValueWithoutNotify("palettecustomkeys");
            _palette.SetQuery("palettecustomkeys");
            Dispatch(KeyCode.F6, handled: true);
            Assert.That(_palette._input.value, Is.EqualTo("palettecustomkeys2"));
            Dispatch(KeyCode.F7, handled: true);
            Assert.That(_palette._input.value, Is.EqualTo("palettecustomkeys1"));
            Dispatch(KeyCode.F11, handled: true);
            Assert.That(_palette._input.value, Is.EqualTo("palettecustomkeys2"));
            _palette.keyBindings.paletteNext = Array.Empty<ConsoleKeyBindings.Shortcut>();
            Dispatch(KeyCode.F6, handled: false);
            Dispatch(KeyCode.F11, handled: false);
            Assert.That(_palette._input.value, Is.EqualTo("palettecustomkeys2"));
            Dispatch(KeyCode.F8, handled: true);
            Assert.That(executions, Is.EqualTo(1));
            Assert.That(_palette.IsOpen, Is.False);

            _palette.Open();
            _palette.keyBindings.paletteClose = Array.Empty<ConsoleKeyBindings.Shortcut>();
            yield return null;
            Assert.That(footer.text, Does.Not.Contain("close").And.Contain("F8 run"));
            _palette.keyBindings.paletteSubmit[0] = new ConsoleKeyBindings.Shortcut(KeyCode.F12);
            yield return null;
            Assert.That(footer.text, Does.Contain("F12 run").And.Not.Contain("F8 run"));
            Dispatch(KeyCode.F9, handled: false);
            Assert.That(_palette.IsOpen, Is.True, "An empty shortcut list disables its action");
            _palette.keyBindings.paletteClose = new[] { new ConsoleKeyBindings.Shortcut(KeyCode.F9) };
            yield return null;
            Assert.That(footer.text, Does.Contain("F9 close"));
            Dispatch(KeyCode.F9, handled: true);
            Assert.That(_palette.IsOpen, Is.False);

            void Dispatch(KeyCode key, bool handled)
            {
                using (KeyDownEvent evt = KeyDownEvent.GetPooled('\0', key, EventModifiers.None))
                {
                    _palette.HandleKeyDown(evt);
                    Assert.That(evt.isPropagationStopped, Is.EqualTo(handled), $"The palette routing for {key}");
                }
            }
        }

        [UnityTest]
        public IEnumerator EnterWithNoResultsIsNoOp()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return null;

            yield return SendKeyDown(KeyCode.Return);

            Assert.IsTrue(_palette.IsOpen, "Enter without any results leaves the palette open");
            Assert.AreEqual(0, CollectHistory().Length, "Enter without any results executes nothing");
            AssertResultsCollapsed("The bar stays collapsed");
        }

        [UnityTest]
        public IEnumerator FailedSubmissionKeepsPaletteOpenWithFeedback()
        {
            yield return SpawnPalette();

            _palette.Open();
            yield return null;
            _palette._input.value = "palettenosuchcommand";
            yield return null;

            Assert.IsFalse(_palette.Submit(), "An unknown command fails to submit");
            Assert.IsTrue(_palette.IsOpen, "A failed submission keeps the palette open");
            AssertResultsCollapsed("No matches keep the bar collapsed");
            StringAssert.StartsWith("Error:", _palette._feedbackMessage.text, "The failure message must be visible as feedback");
        }

        [UnityTest]
        public IEnumerator EscapeClosesAndRestoresPreviousFocus()
        {
            yield return SpawnPalette();

            TextField probe = new() { name = "FocusProbe" };
            _palette._uiDocument.rootVisualElement.Add(probe);
            probe.Focus();

            _palette.Open();
            yield return WaitForFocusedInput("The palette input takes focus on open");

            yield return SendKeyDown(KeyCode.Escape);

            Assert.IsFalse(_palette.IsOpen, "Escape closes the palette");
            yield return WaitForFocused(probe, "The previously focused element regains focus");
        }

        [UnityTest]
        public IEnumerator ClosingWithoutOtherFocusableUIReleasesPanelFocus()
        {
            yield return SpawnPalette();

            _palette.Open();
            yield return WaitForFocusedInput("The palette input takes focus on open");

            yield return SendKeyDown(KeyCode.Escape);

            Assert.IsFalse(_palette.IsOpen, "Escape closes the palette");
            Assert.That(_palette._paletteRoot.parent == null, "A closed palette must be detached from the panel");

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && _palette._uiDocument.rootVisualElement.focusController.focusedElement != null)
            {
                yield return null;
            }

            Assert.That(
                _palette._uiDocument.rootVisualElement.focusController.focusedElement == null,
                "Closing without other focusable UI must release panel focus, " + "or the hidden palette keeps consuming game keys"
            );
        }

        [UnityTest]
        public IEnumerator ReopenAfterCloseShowsBarAndFocus()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return WaitForFocusedInput("The first open focuses the input");
            _palette._input.value = "paletteping";
            yield return null;
            AssertResultsExpanded("Typing before close expands the results");
            _palette.Close();
            Assert.That(_palette._paletteRoot.parent == null, "Close detaches the palette tree");

            _palette.Open();
            yield return null;

            Assert.IsTrue(_palette.IsOpen, "Reopening after close works");
            Assert.AreEqual(0, _palette._matchNames.Count, "Reopen resets to the bar-only state");
            AssertResultsCollapsed("Reopen shows only the bar");
            yield return WaitForFocusedInput("The reopened palette focuses the input again");
        }

        [UnityTest]
        public IEnumerator TabAppliesSelectedNameToInput()
        {
            yield return SpawnPalette();
            RegisterPair();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteping";
            yield return null;
            Assert.IsTrue(_palette.MoveSelection(1), "Navigate to the second row");

            yield return SendKeyDown(KeyCode.Tab);

            Assert.AreEqual("paletteping2", _palette._input.value, "Tab applies the selected command name to the input");
            Assert.IsTrue(_palette.TryGetSelected(out string selected), "Selection stays valid");
            Assert.AreEqual("paletteping2", selected, "Tab keeps the applied row selected");
            Assert.AreEqual(new[] { "paletteping2" }, _palette._matchNames.ToArray(), "Applying re-filters to the exact command");
        }

        /*
            A UI Toolkit TextField has no clipboard, so the palette answers
            Ctrl+V itself. A pasted block arrives flattened, and the value
            write is a user edit, which is what re-filters the rows.
         */
        [UnityTest]
        public IEnumerator CtrlVPastesAFlattenedBlockIntoTheSearchInput()
        {
            yield return SpawnPalette();

            string originalClipboard = GUIUtility.systemCopyBuffer;
            try
            {
                _palette.Open();
                yield return null;
                ArmKeyDownWitness();

                yield return SendPaletteClipboardKey(
                    KeyCode.V,
                    () =>
                    {
                        return SetClipboard("palette\tping\n1 2");
                    },
                    () =>
                    {
                        return string.Equals(_palette._input.value, "palette ping 1 2", StringComparison.Ordinal);
                    },
                    "no paste held the flattened text"
                );

                Assert.AreEqual("palette ping 1 2", _palette._input.value, "A pasted block arrives as one line of arguments");
            }
            finally
            {
                GUIUtility.systemCopyBuffer = originalClipboard;
            }
        }

        /*
            A paste into a ranked query must leave the bar serving the
            argument the pasted caret sits in (#181, the test half of the
            #180 fix). The paste path re-ranks against the caret the paste
            computed, because a change event's caret is version-dependent -
            the write dispatches before the caret lands, and 2021.3 exposes
            the caret getters only. Measured on 6000.5.2f1 the change event's
            caret agrees with the pasted one in this scenario, so the
            fixture pins the contract both passes must reach: the token the
            pasted caret sits in is the one the bar completes against.
         */
        [UnityTest]
        public IEnumerator CtrlVPasteReranksAgainstTheCaretThePasteLeft()
        {
            yield return SpawnPalette(withFont: true);
            RegisterSpawnItemCommand();

            string originalClipboard = GUIUtility.systemCopyBuffer;
            try
            {
                _palette.Open();
                yield return null;
                ArmKeyDownWitness();

                yield return SendPaletteClipboardKey(
                    KeyCode.V,
                    ArrangePasteIntoParkedQuery,
                    () =>
                    {
                        return string.Equals(_palette._input.value, "spawnitem to 1", StringComparison.Ordinal)
                            && _palette._completionMode
                            && _palette._completionContext.ReplacementStart == 10;
                    },
                    "no paste left \"spawnitem to 1\" serving the argument the pasted caret sits in"
                );

                Assert.AreEqual(
                    "spawnitem to 1",
                    _palette._input.value,
                    "Sanity: the paste replaced the selected span; "
                        + $"value=\"{_palette._input.value}\" "
                        + $"clipboard=\"{GUIUtility.systemCopyBuffer}\" "
                        + $"caret=[{_palette._input.selectIndex}, {_palette._input.cursorIndex}]"
                );
                Assert.IsTrue(_palette._completionMode, "The paste must leave the bar serving the argument the pasted caret sits in");
                Assert.AreEqual(
                    10,
                    _palette._completionContext.ReplacementStart,
                    "The re-rank must act on the token the pasted caret sits in, " + "not the token the pre-paste caret was in"
                );
            }
            finally
            {
                GUIUtility.systemCopyBuffer = originalClipboard;
            }
        }

        /*
            A cut is a copy plus a user edit: the span leaves for the
            clipboard, and the bar re-derives the rows against the caret the
            cut left - the same re-rank a paste gets, because the query text
            changed the same way. A copy answers without touching the query.
         */
        [UnityTest]
        public IEnumerator CtrlXCutsTheSelectedSpanAndReranksTheBar()
        {
            yield return SpawnPalette(withFont: true);
            RegisterSpawnItemCommand();

            string originalClipboard = GUIUtility.systemCopyBuffer;
            try
            {
                _palette.Open();
                yield return null;
                ArmKeyDownWitness();

                yield return SendPaletteClipboardKey(
                    KeyCode.X,
                    () =>
                    {
                        return SetQueryWithCaret("spawnitem torch 1", 14, 10);
                    },
                    () =>
                    {
                        return string.Equals(GUIUtility.systemCopyBuffer, "torc", StringComparison.Ordinal)
                            && string.Equals(_palette._input.value, "spawnitem h 1", StringComparison.Ordinal)
                            && _palette._completionMode
                            && _palette._completionContext.ReplacementStart == 10;
                    },
                    "no cut left \"torc\" on the clipboard and \"spawnitem h 1\" in the bar"
                );

                Assert.AreEqual("torc", GUIUtility.systemCopyBuffer, "The cut span reached the system clipboard");
                Assert.AreEqual("spawnitem h 1", _palette._input.value, "The cut span is gone from the query");
                Assert.IsTrue(_palette._completionMode, "The cut re-ranks the bar against the caret it left");
                Assert.AreEqual(
                    10,
                    _palette._completionContext.ReplacementStart,
                    "The re-rank must act on the token the cut caret sits in, " + "not the token a stale caret was in"
                );
            }
            finally
            {
                GUIUtility.systemCopyBuffer = originalClipboard;
            }
        }

        [UnityTest]
        public IEnumerator ToggleFlipsOpenStateAndFiresEvents()
        {
            yield return SpawnPalette();

            int openedCount = 0;
            int closedCount = 0;
            _palette.Opened += source =>
            {
                Assert.That(source, Is.SameAs(_palette));
                ++openedCount;
            };
            _palette.Closed += source =>
            {
                Assert.That(source, Is.SameAs(_palette));
                ++closedCount;
            };

            _palette.Toggle();
            Assert.IsTrue(_palette.IsOpen, "The first toggle opens the palette");
            Assert.AreEqual(1, openedCount, "Opened fires once per open");
            Assert.AreEqual(0, closedCount, "Closed does not fire on open");

            _palette.Toggle();
            Assert.IsFalse(_palette.IsOpen, "The second toggle closes the palette");
            Assert.AreEqual(1, closedCount, "Closed fires once per close");

            _palette.Toggle();
            Assert.IsTrue(_palette.IsOpen, "The third toggle reopens the palette");
        }

        [UnityTest]
        public IEnumerator OpeningPaletteClosesOpenTerminal()
        {
            yield return SpawnPalette();
            yield return SpawnTerminal();
            TerminalUI.Instance.SetState(TerminalState.OpenSmall);
            Assert.IsFalse(TerminalUI.Instance.IsClosed, "Sanity: the terminal is open before the palette opens");

            _palette.Open();
            yield return null;

            Assert.IsTrue(_palette.IsOpen, "The palette is open");
            Assert.IsTrue(TerminalUI.Instance.IsClosed, "Opening the palette closes the terminal");
        }

        [UnityTest]
        public IEnumerator SharedSurfaceKeepsRootHeightAndFocus()
        {
            yield return SpawnSharedSurface();
            RegisterPair();

            TerminalUI.Instance.SetState(TerminalState.OpenSmall);
            yield return null;
            Assert.IsFalse(TerminalUI.Instance.IsClosed, "Sanity: the terminal is open before the palette opens");

            _palette.Open();
            yield return null;
            Assert.IsTrue(_palette.IsOpen, "The palette opens over the shared terminal");

            int frameBudget = 10;
            while (0 < frameBudget--)
            {
                yield return null;
            }

            VisualElement documentRoot = _palette._uiDocument.rootVisualElement;
            Assert.AreEqual(
                StyleKeyword.Auto,
                documentRoot.style.height.keyword,
                "The terminal must not clamp the shared root to its own window " + "height while the palette owns the surface"
            );
            Assert.IsTrue(InputOwnsFocus(), "The palette input keeps panel focus while the terminal runs its " + "close animation");

            _palette.Close();
            yield return null;

            Assert.AreNotEqual(StyleKeyword.Auto, documentRoot.style.height.keyword, "Closing the palette hands the shared root back to the terminal's " + "own window height");
        }

        [UnityTest]
        public IEnumerator OpeningTerminalClosesAllPalettesOnSharedDocument()
        {
            yield return SpawnSharedSurface();
            RegisterPair();

            /*
                A second palette shares the document without claiming the
                static Instance (the first palette owns it); CloseActive alone
                leaves it open and the terminal never reclaims the surface.
             */
            _extraPaletteObject = new GameObject("ExtraPalette");
            UIDocument extraDocument = _extraPaletteObject.AddComponent<UIDocument>();
            extraDocument.panelSettings = _panelSettings;
            CommandPaletteUI extraPalette = _extraPaletteObject.AddComponent<CommandPaletteUI>();
            extraPalette._uiDocument = _palette._uiDocument;
            extraPalette.verticalPosition = 0.8f;
            extraPalette.Open();

            TerminalUI.Instance.SetState(TerminalState.OpenSmall);
            _palette.Open();
            extraPalette.Open();
            yield return null;

            Assert.IsTrue(_palette.IsOpen, "Sanity: the instance palette is open");
            Assert.IsTrue(extraPalette.IsOpen, "Sanity: the extra palette is open");

            TerminalUI.Instance.SetState(TerminalState.OpenSmall);
            yield return null;

            Assert.IsFalse(_palette.IsOpen, "Opening the terminal closes the instance palette");
            Assert.IsFalse(extraPalette.IsOpen, "Opening the terminal closes every palette on the shared document");
            Assert.IsFalse(TerminalUI.Instance.IsClosed, "The terminal stays open and reclaims the surface");

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && _palette._uiDocument.rootVisualElement.style.height.keyword == StyleKeyword.Auto)
            {
                yield return null;
            }

            Assert.AreNotEqual(
                StyleKeyword.Auto,
                _palette._uiDocument.rootVisualElement.style.height.keyword,
                "The terminal reasserts the shared root height once no palette holds it"
            );

            UnityEngine.Object.Destroy(_extraPaletteObject);
            _extraPaletteObject = null;
        }

        [UnityTest]
        public IEnumerator OutputCommandStaysOpenAndShowsOutput()
        {
            yield return SpawnPalette();
            RegisterEchoCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteecho";
            yield return null;

            Assert.IsTrue(_palette.Submit(), "An output-producing command submits");
            Assert.IsTrue(_palette.IsOpen, "Output-producing commands keep the palette open");
            Assert.AreEqual(DisplayStyle.Flex, _palette._output.style.display.value, "The command output is displayed");
            StringAssert.Contains("Fira Mono", _palette._output.text, "Output lines shown");
            StringAssert.Contains("No font pack found.", _palette._output.text, "Warnings shown");
            StringAssert.DoesNotContain("paletteecho", _palette._output.text, "The input echo is not part of the displayed output");
            Assert.AreEqual(string.Empty, _palette._input.value, "The executed command leaves the bar so the output reads on its own");
            AssertResultsCollapsed("The executed command's result rows collapse with the cleared bar");
            Assert.IsFalse(_palette.Submit(), "Enter with the cleared bar does not re-run the command");
            Assert.IsTrue(_palette.IsOpen, "A no-op Enter keeps the output visible");
            Assert.AreEqual(DisplayStyle.Flex, _palette._output.style.display.value, "The no-op Enter keeps the output visible");

            _palette._input.value = "heal";
            yield return null;

            Assert.AreEqual(DisplayStyle.None, _palette._output.style.display.value, "Typing a new query clears the previous run's output");
        }

        /*
            A command that ran and rejected its input through the error queue -
            the only channel builder validation has - reported a failure the
            bar has to show. RunCommand answers that the command ran, and the
            bar closed over its own error, so the developer got nothing.
         */
        [UnityTest]
        public IEnumerator ControlledErrorKeepsThePaletteOpenWithTheErrorVisible()
        {
            yield return SpawnPalette();
            int runs = 0;
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    "palettevalidate",
                    _ =>
                    {
                        ++runs;
                        Terminal.Shell.IssueErrorMessage("palettevalidate: value out of range");
                    },
                    help: "Reports a controlled error"
                ),
                "Sanity: the reporting command registers"
            );

            _palette.Open();
            yield return null;
            _palette._input.value = "palettevalidate 3";
            yield return null;

            Assert.IsFalse(_palette.Submit(), "A command that reported an error is not a successful submission");
            Assert.AreEqual(1, runs, "The command ran before it reported the error");
            Assert.IsTrue(_palette.IsOpen, "The error bar must survive the run");
            Assert.AreEqual(DisplayStyle.Flex, _palette._feedback.style.display.value, "The error bar is shown");
            StringAssert.Contains("value out of range", _palette._feedbackMessage.text, "The controlled error must be visible");
            Assert.AreEqual("palettevalidate 3", _palette._input.value, "The rejected line stays editable");
        }

        /*
            A result row is a rendering path, not the log funnel: a candidate
            arrives raw from a provider (a history line, a GameObject name), so
            the row shows the escaped text and still applies the raw one.
         */
        [UnityTest]
        public IEnumerator ResultRowEscapesWhatItRendersAndAppliesTheRawCandidate()
        {
            yield return SpawnPalette();
            const string hostileCandidate = "torch\u202Eexe";
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "rowescape",
                        Handler = (context, arguments) => { },
                        CompletionProvider = (in CommandCompletionContext context, List<CommandCompletion> results) =>
                        {
                            results.Add(new CommandCompletion(hostileCandidate));
                        },
                    }
                ),
                "Sanity: the completion command registers"
            );

            _palette.Open();
            yield return null;
            _palette._input.value = "rowescape ";
            yield return null;

            Assert.AreEqual(1, _palette._matchNames.Count, "The candidate row exists");
            Label rowLabel = _palette._rows[0].Q<Label>(name: "PaletteRowName");
            Assert.That(rowLabel != null, "The row carries a name label");
            StringAssert.Contains("\\u202E", rowLabel.text, "The row shows the escape, not the raw override");
            Assert.That(rowLabel.text.IndexOf("\u202E", StringComparison.Ordinal) < 0, $"The row must hold no raw override: '{rowLabel.text}'");

            _palette.RowActivated(0);
            yield return null;

            Assert.AreEqual("rowescape torch\u202Eexe", _palette._input.value, "The applied candidate is the raw text the developer chose");
        }

        [UnityTest]
        public IEnumerator ErrorFeedbackEscapesTheTokenItQuotes()
        {
            /*
                A shell error quotes the raw token the developer typed, and the
                bar is the one surface that shows it without going through the
                shared log funnel. A token carrying a bidi override must not
                render as a reordered name here either.
             */
            yield return SpawnPalette();
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("paletteamount")
                        .Arg<int>("amount", spec =>
                        {
                            return spec.Required().Range(1, 10);
                        })
                        .Handler((context, arguments) => { }),
                    out _
                ),
                "The typed command should register cleanly"
            );

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteamount \u202E";
            yield return null;

            _palette.Submit();
            yield return null;

            StringAssert.Contains("\\u202E", _palette._feedbackMessage.text, "The quoted token must render as a visible escape");
            Assert.IsFalse(0 <= _palette._feedbackMessage.text.IndexOf("\u202E", StringComparison.Ordinal), "No raw bidi override may reach the feedback label");
        }

        [UnityTest]
        public IEnumerator DownAfterOutputRunKeepsInputClean()
        {
            yield return SpawnPalette();
            RegisterEchoCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteecho";
            yield return null;

            Assert.IsTrue(_palette.Submit(), "The command runs and shows output");
            Assert.AreEqual(string.Empty, _palette._input.value, "Sanity: the completed command left the bar");

            yield return null;
            yield return SendKeyDown(KeyCode.DownArrow);

            Assert.AreEqual(_palette._input.selectIndex, _palette._input.cursorIndex, "Down after a completed command never selects input text");
            Assert.AreEqual(string.Empty, _palette._input.value, "Down after a completed command leaves the bar clear");
            Assert.IsTrue(_palette.IsOpen, "The output stays visible");
        }

        [UnityTest]
        public IEnumerator ResultsScrollerIsNotFocusable()
        {
            yield return SpawnPalette();
            for (int index = 0; index < 10; ++index)
            {
                Terminal.Shell.AddCommand("palettescroll" + index, _ => { }, help: "overflow row " + index);
            }

            _palette.Open();
            yield return null;
            _palette._input.value = "palettescroll";
            yield return null;

            Assert.IsTrue(10 <= _palette._matchNames.Count, "Sanity: the query matches enough rows to overflow");

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && _palette._results.verticalScroller == null)
            {
                yield return null;
            }

            Assert.That(_palette._results.verticalScroller != null, "The overflowing results create a scroller");
            Assert.IsFalse(_palette._results.verticalScroller.focusable, "Clicking the scrollbar must not steal panel focus from the input");
            Assert.That(_palette._results.verticalScroller.slider != null, "The scroller hosts the slider UITK focuses on click");
            Assert.IsFalse(_palette._results.verticalScroller.slider.focusable, "The child slider must opt out of focus too; it is what takes the caret");
        }

        [UnityTest]
        public IEnumerator RunDiagnosticsReplaceEachOther()
        {
            yield return SpawnPalette();
            RegisterEchoCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "paletteecho";
            yield return null;
            Assert.IsTrue(_palette.Submit(), "The output command runs");
            Assert.AreEqual(DisplayStyle.Flex, _palette._output.style.display.value, "Sanity: the output is shown");

            _palette._input.value = "palettenosuchcommand";
            yield return null;
            Assert.IsFalse(_palette.Submit(), "The unknown command runs and fails");

            Assert.AreEqual(DisplayStyle.None, _palette._output.style.display.value, "A later error hides the previous run's output");
            StringAssert.StartsWith("Error:", _palette._feedbackMessage.text, "The later error is the visible diagnostic");

            _palette._input.value = "paletteecho";
            yield return null;
            Assert.IsTrue(_palette.Submit(), "The output command runs again");
            Assert.AreEqual(DisplayStyle.Flex, _palette._output.style.display.value, "Sanity: the output is shown again");
            Assert.AreEqual(DisplayStyle.None, _palette._feedback.style.display.value, "A later output hides the previous run's error");
        }

        [UnityTest]
        public IEnumerator ArgumentCompletionListsProviderCandidates()
        {
            yield return SpawnPalette();
            RegisterInventoryCommand();
            RegisterSpawnItemCommand();

            _palette.Open();
            yield return null;

            (string query, string[] expectedRows)[] cases =
            {
                ("pickitem ", new[] { "pickaxe", "torch", "torch pick" }),
                ("pickitem to", new[] { "torch", "torch pick" }),
                ("pickitem \"pi", new[] { "pickaxe" }),
            };
            foreach ((string query, string[] expectedRows) in cases)
            {
                _palette.SetQuery(query);
                yield return null;

                Assert.AreEqual(expectedRows, _palette._matchNames.ToArray(), $"Completion rows for '{query}'");
                string[] insertions = new string[expectedRows.Length];
                for (int index = 0; index < _palette._completions.Count; ++index)
                {
                    insertions[index] = _palette._completions[index].InsertionText;
                }

                CollectionAssert.AreEqual(expectedRows, insertions, $"Completion insertions for '{query}'");
            }
        }

        [UnityTest]
        public IEnumerator ZeroCandidateProviderCollapsesResults()
        {
            yield return SpawnPalette();
            RegisterEmptyChoiceCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "emptychoice x";
            yield return null;

            Assert.AreEqual(0, _palette._completions.Count, "A provider answer without candidates leaves no completion state");
            AssertResultsCollapsed("An empty provider answer must not fall back to name filtering");
        }

        [UnityTest]
        public IEnumerator ArgumentCompletionFallsBackToCommandNames()
        {
            yield return SpawnPalette();
            RegisterInventoryCommand();
            RegisterPair();

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem";
            yield return null;

            Assert.AreEqual(0, _palette._completions.Count, "A query without an active argument stage stays a command-name search");
            Assert.AreEqual(new[] { "pickitem" }, _palette._matchNames.ToArray(), "Command-name filtering keeps answering while no argument is active");
        }

        [UnityTest]
        public IEnumerator IneligibleCommandArgumentIsNotCompleted()
        {
            yield return SpawnPalette();
            RegisterEditorOnlyCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "editcommand ";
            yield return null;

            Assert.AreEqual(0, _palette._completions.Count, "An Editor-only command must not offer argument candidates in Play Mode");
            Assert.AreEqual(0, _palette._matchNames.Count, "The name filter also hides the ineligible command");
            AssertResultsCollapsed("The bar stays collapsed for an ineligible command");
        }

        [UnityTest]
        public IEnumerator TabAppliesArgumentCompletionWithQuoting()
        {
            yield return SpawnPalette();
            RegisterInventoryCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem ";
            yield return null;
            Assert.IsTrue(_palette.MoveSelection(2), "Navigate to the multi-word item");

            yield return SendKeyDown(KeyCode.Tab);
            yield return WaitForCaret(21, "The caret lands after the quoted insertion");

            Assert.AreEqual("pickitem \"torch pick\"", _palette._input.value, "Tab quotes an insertion containing spaces when the token is unquoted");
        }

        [UnityTest]
        public IEnumerator TabClosesExistingQuotes()
        {
            yield return SpawnPalette();
            RegisterInventoryCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem \"to";
            yield return null;
            Assert.AreEqual(new[] { "torch", "torch pick" }, _palette._matchNames.ToArray(), "The quoted token prefix still filters provider candidates");

            yield return SendKeyDown(KeyCode.Tab);
            yield return WaitForCaret(16, "The caret parks on the closed token");

            Assert.AreEqual("pickitem \"torch\"", _palette._input.value, "Tab closes the token to preserve its literal value");
        }

        /*
            Issue #74: a panel-driven re-clamp can move the caret away after
            the first parking pass already landed. The queued caret must
            re-assert, then drain so later movement is never fought.
         */
        [UnityTest]
        public IEnumerator TabCaretSurvivesPanelReclamp()
        {
            yield return SpawnPalette(withFont: true);
            RegisterInventoryCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem to";
            yield return null;
            Assert.AreEqual(new[] { "torch", "torch pick" }, _palette._matchNames.ToArray(), "Sanity: the stage offers the item candidates");

            yield return SendKeyDown(KeyCode.Tab);
            yield return WaitForCaret(14, "The caret lands after the applied candidate");

            TextSelectionFixture.PrepareCaret(_palette._input);
            _palette._input.SelectRange(9, 9);

            yield return WaitForCaret(14, "The queued caret re-asserts after a panel-driven re-clamp");
            Assert.IsTrue(_palette._input.selectIndex == 14 || _palette._pendingCaretIndex == 14, "The re-asserted caret is not left selected at the stale position");

            /*
                The drain rule is pinned synchronously (a persistent panel
                clamp can keep the live caret from holding for whole polls):
                once the caret holds the queued position for two passes, the
                marker drains. The pin targets a position the field actually
                holds, discovered by probe, because the clamp decides that.
             */
            _palette._input.SelectRange(14, 14);
            int held = _palette._input.cursorIndex;
            _palette._pendingCaretIndex = held;
            _palette._caretStickPasses = 0;
            _palette.ApplyPendingCaret();
            _palette.ApplyPendingCaret();
            Assert.That(_palette._pendingCaretIndex == null, "Two held passes drain the queued caret");
            _palette._input.SelectRange(2, _palette._input.selectIndex);
            yield return null;
            yield return null;
            Assert.AreEqual(2, _palette._input.cursorIndex, "Movement after the caret settles is never re-asserted");
        }

        [UnityTest]
        public IEnumerator PendingCaretConsumesOnlyAfterStablePasses()
        {
            yield return SpawnPalette(withFont: true);
            _palette.Open();
            yield return null;

            _palette._input.SetValueWithoutNotify("pickitem torch");
            yield return null;
            TextSelectionFixture.PrepareCaret(_palette._input);

            /*
                The field's caret model clamps to its last laid-out text
                length, which can lag the value by frames under session
                sequences (issue #74 family), so the rule pins run against a
                position the field actually holds, discovered by probe. The
                rules themselves are position-independent.
             */
            _palette._input.SelectRange(14, 14);
            int target = _palette._input.cursorIndex;
            Assert.GreaterOrEqual(target, 1, "Sanity: the field holds a parkable caret position");

            _palette._input.SelectRange(0, 0);
            _palette._pendingCaretIndex = target;
            _palette.ApplyPendingCaret();
            Assert.AreEqual(target, _palette._input.cursorIndex, "The first pass parks the caret");
            Assert.AreEqual(0, _palette._caretStickPasses, "The parking pass has not stuck yet");
            Assert.AreEqual(target, _palette._pendingCaretIndex, "The marker survives the parking pass");

            _palette._input.SelectRange(target - 1, target - 1);
            _palette.ApplyPendingCaret();
            Assert.AreEqual(target, _palette._input.cursorIndex, "A drift pass re-asserts the queued caret");
            Assert.AreEqual(target, _palette._pendingCaretIndex, "The marker survives the drift pass");

            _palette.ApplyPendingCaret();
            Assert.AreEqual(target, _palette._pendingCaretIndex, "One stable pass is not enough to consume");

            _palette.ApplyPendingCaret();
            Assert.That(_palette._pendingCaretIndex == null, "Two stable passes consume the marker");
            Assert.AreEqual(target, _palette._input.cursorIndex, "The caret stays parked after consumption");

            _palette._pendingCaretIndex = 30;
            _palette.ApplyPendingCaret();
            Assert.AreEqual(target, _palette._input.cursorIndex, "A position beyond the value is not written yet");
            Assert.AreEqual(30, _palette._pendingCaretIndex, "The marker waits for the value sync");

            _palette._input.SelectRange(2, _palette._input.selectIndex);
            _palette._pendingCaretIndex = null;
            _palette.ApplyPendingCaret();
            Assert.AreEqual(2, _palette._input.cursorIndex, "No marker means no caret write");
        }

        [UnityTest]
        public IEnumerator UserEditCancelsPendingCaret()
        {
            yield return SpawnPalette();
            _palette.Open();
            yield return null;

            _palette._input.SetValueWithoutNotify("pickitem torch");
            yield return null;

            _palette._pendingCaretIndex = 14;
            _palette._input.value = "pickitem torchx";
            int caret = _palette._input.cursorIndex;
            _palette.ApplyPendingCaret();
            Assert.That(_palette._pendingCaretIndex == null, "A field change is a user edit and cancels the queued caret");
            Assert.AreEqual(caret, _palette._input.cursorIndex, "The cancelled caret writes nothing on the pass");
        }

        [UnityTest]
        public IEnumerator ArgumentCompletionChainsToNextStage()
        {
            yield return SpawnPalette();
            RegisterSpawnItemCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "spawnitem torch ";
            yield return null;
            Assert.AreEqual(new[] { "1", "2", "3" }, _palette._matchNames.ToArray(), "The second argument stage answers after the first is parsed");

            yield return SendKeyDown(KeyCode.Tab);

            Assert.AreEqual("spawnitem torch 1", _palette._input.value, "Tab applies the selected stage-one candidate");
            Assert.AreEqual(new[] { "1", "2", "3" }, _palette._matchNames.ToArray(), "The caret stays on the applied token, so Tab can keep cycling its candidates");
            AssertResultsExpanded("The applied stage keeps its candidate list visible");
        }

        [UnityTest]
        public IEnumerator TypingAfterCommandApplyContinuesIntoArgumentCompletion()
        {
            yield return SpawnPalette();
            RegisterInventoryCommand();

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem";
            yield return null;
            Assert.AreEqual(new[] { "pickitem" }, _palette._matchNames.ToArray(), "The name filter answers the command name first");

            yield return SendKeyDown(KeyCode.Tab);
            Assert.AreEqual("pickitem", _palette._input.value, "Tab commits the selected command name");

            /*
               Appending to the committed command derives the caret from the
               change itself (the text field's cursorIndex lags value writes),
               so the next keystroke completes the new token, not the stale
               caret position.
             */
            _palette._input.value = "pickitem ";
            yield return null;
            Assert.AreEqual(new[] { "pickaxe", "torch", "torch pick" }, _palette._matchNames.ToArray(), "The append opens the command's stage-zero candidates");

            _palette._input.value = "pickitem to";
            yield return null;
            Assert.AreEqual(new[] { "torch", "torch pick" }, _palette._matchNames.ToArray(), "The append-derived caret completes the token the user is editing");
        }

        [UnityTest]
        public IEnumerator EnterRunsArgumentCompletedCommand()
        {
            yield return SpawnPalette();
            int executed = 0;
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "pickitem",
                        Handler = (context, arguments) =>
                        {
                            ++executed;
                        },
                        CompletionProvider = InventoryStage(),
                    }
                )
            );

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem torch";
            yield return null;
            Assert.AreEqual(new[] { "torch", "torch pick" }, _palette._matchNames.ToArray(), "The argument stage shows the provider's candidates");

            yield return SendKeyDown(KeyCode.Return);

            Assert.AreEqual(1, executed, "Enter runs the command with its completed arguments");
            Assert.IsFalse(_palette.IsOpen, "A successful run closes the palette");
        }

        [UnityTest]
        public IEnumerator RowActivationAppliesArgumentCompletionWithoutRunning()
        {
            yield return SpawnPalette();
            int executed = 0;
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    new CommandDefinition
                    {
                        Name = "pickitem",
                        Handler = (context, arguments) =>
                        {
                            ++executed;
                        },
                        CompletionProvider = InventoryStage(),
                    }
                )
            );

            _palette.Open();
            yield return null;
            _palette._input.value = "pickitem to";
            yield return null;
            Assert.AreEqual(2, _palette._rows.Count, "The activation target row exists");

            /*
                Unity's dispatcher drops synthetic pointer events (the
                session-016 pointer-parity limitation), so the row's
                activation logic is driven at the index level; the
                ClickEvent binding itself is Unity plumbing.
             */
            _palette.RowActivated(0);
            yield return null;

            Assert.AreEqual(0, executed, "Applying an argument completion must not run anything");
            Assert.IsTrue(_palette.IsOpen, "Applying keeps the palette open");
            Assert.AreEqual("pickitem torch", _palette._input.value, "The activation applies the selected candidate to the active token");
        }

        /*
            A palette enabled without any TerminalUI bootstraps the shared
            session with the default configuration: logging and auto
            commands work with no terminal visual tree anywhere.
         */
        [Test]
        public void PaletteEnableBootstrapsSessionWhenNoComponentCreatedOne()
        {
            Terminal.Buffer = null;
            Terminal.History = null;
            Terminal.Shell = null;
            Terminal.AutoComplete = null;

            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _paletteObject = new GameObject("PaletteBootstrap");
            _paletteObject.SetActive(false);
            CommandPaletteUI palette = _paletteObject.AddComponent<CommandPaletteUI>();
            palette._uiDocument = _paletteObject.AddComponent<UIDocument>();
            palette._uiDocument.panelSettings = _panelSettings;
            _paletteObject.SetActive(true);

            Assert.That(Terminal.Buffer != null, "Enabling a palette must create the shared session's backends");
            Assert.AreEqual(TerminalSession.Config.Default.LogBufferSize, Terminal.Buffer.Capacity, "The bootstrapped buffer uses the default capacity");
            Assert.AreEqual(TerminalSession.Config.Default.HistoryBufferSize, Terminal.History.Capacity, "The bootstrapped history uses the default capacity");
            Assert.IsTrue(Terminal.Log("palette-only"), "Logging is available with no terminal UI in the scene");
            Assert.IsTrue(Terminal.Shell.RunCommand("help"), "Auto commands register on first use on the bootstrapped shell");
        }

        /*
            An assigned settings asset configures the bootstrapped session
            the way it configures a terminal's wake.
         */
        [Test]
        public void PaletteEnableAppliesAssignedSettingsToTheBootstrappedSession()
        {
            Terminal.Buffer = null;
            Terminal.History = null;
            Terminal.Shell = null;
            Terminal.AutoComplete = null;

            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            settings.logBufferSize = 32;
            settings.historyBufferSize = 24;
            _spawnedAssets.Add(settings);

            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _paletteObject = new GameObject("PaletteBootstrapSettings");
            _paletteObject.SetActive(false);
            CommandPaletteUI palette = _paletteObject.AddComponent<CommandPaletteUI>();
            palette._settings = settings;
            palette._uiDocument = _paletteObject.AddComponent<UIDocument>();
            palette._uiDocument.panelSettings = _panelSettings;
            _paletteObject.SetActive(true);

            Assert.AreEqual(32, Terminal.Buffer.Capacity, "The bootstrapped buffer follows the settings asset");
            Assert.AreEqual(24, Terminal.History.Capacity, "The bootstrapped history follows the settings asset");
        }

        /*
            A palette never reconfigures a session another component owns:
            enabling one next to a live terminal leaves buffer capacities,
            filter sets, and backend instances untouched.
         */
        [Test]
        public void PaletteEnableNeverReconfiguresAnExistingSession()
        {
            Terminal.Buffer = new CommandLog(128, new[] { TerminalLogType.Warning });
            Terminal.History = new CommandHistory(128);
            Terminal.Shell = new CommandShell(Terminal.History);
            Terminal.AutoComplete = new CommandAutoComplete(Terminal.History, Terminal.Shell);
            CommandLog bufferBefore = Terminal.Buffer;
            CommandShell shellBefore = Terminal.Shell;

            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            settings.logBufferSize = 32;
            settings.disabledCommands = new List<string> { "help" };
            _spawnedAssets.Add(settings);

            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _paletteObject = new GameObject("PaletteBootstrapNoTakeover");
            _paletteObject.SetActive(false);
            CommandPaletteUI palette = _paletteObject.AddComponent<CommandPaletteUI>();
            palette._settings = settings;
            palette._uiDocument = _paletteObject.AddComponent<UIDocument>();
            palette._uiDocument.panelSettings = _panelSettings;
            _paletteObject.SetActive(true);

            Assert.AreSame(bufferBefore, Terminal.Buffer, "Enabling a palette must not recreate the existing buffer");
            Assert.AreSame(shellBefore, Terminal.Shell, "Enabling a palette must not recreate the existing shell");
            Assert.AreEqual(128, Terminal.Buffer.Capacity, "The palette must not resize a session it does not own");
            Assert.IsTrue(Terminal.Buffer.IsIgnored(TerminalLogType.Warning), "The palette must not touch the configured log filters");
            Assert.IsFalse(Terminal.Shell.IgnoredCommands.Contains("help"), "The palette must not touch the configured disabled commands");
        }

        /*
             Two palettes with different settings assets: whichever enables
             first bootstraps the session, and the second enable must not
             reconfigure it.
         */
        [Test]
        public void SecondPaletteEnableKeepsTheFirstBootstrap()
        {
            Terminal.Buffer = null;
            Terminal.History = null;
            Terminal.Shell = null;
            Terminal.AutoComplete = null;

            TerminalSettings firstSettings = ScriptableObject.CreateInstance<TerminalSettings>();
            firstSettings.logBufferSize = 48;
            _spawnedAssets.Add(firstSettings);
            TerminalSettings secondSettings = ScriptableObject.CreateInstance<TerminalSettings>();
            secondSettings.logBufferSize = 32;
            _spawnedAssets.Add(secondSettings);

            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();

            _paletteObject = new GameObject("PaletteFirst");
            _paletteObject.SetActive(false);
            CommandPaletteUI first = _paletteObject.AddComponent<CommandPaletteUI>();
            first._settings = firstSettings;
            first._uiDocument = _paletteObject.AddComponent<UIDocument>();
            first._uiDocument.panelSettings = _panelSettings;
            _paletteObject.SetActive(true);

            _extraPaletteObject = new GameObject("PaletteSecond");
            _extraPaletteObject.SetActive(false);
            CommandPaletteUI second = _extraPaletteObject.AddComponent<CommandPaletteUI>();
            second._settings = secondSettings;
            second._uiDocument = _extraPaletteObject.AddComponent<UIDocument>();
            second._uiDocument.panelSettings = _panelSettings;
            _extraPaletteObject.SetActive(true);

            Assert.AreEqual(48, Terminal.Buffer.Capacity, "The first enabled palette owns the bootstrap configuration");
            bool anyIgnored = false;
            foreach (TerminalLogType type in AllLogTypes)
            {
                anyIgnored |= Terminal.Buffer.IsIgnored(type);
            }

            Assert.IsFalse(anyIgnored, "The second palette's settings must not leak into the session");
        }

        /*
            The applied value and the queued marker are the package's
            deterministic contract; the live cursorIndex is UITK's
            layout-coupled echo and can sit clamped below the value length
            for whole polls under session sequences (issue #74 family), so
            the marker satisfies the poll too.
         */
        /*
            The focus controller reports either the field or an element inside
            it, and the property accepts both. The suite's focus waits run on
            the production property, so the focus read and the closed case are
            pinned here directly.
         */
        [UnityTest]
        public IEnumerator InputOwnsFocusTracksTheFieldAndIgnoresAClosedPalette()
        {
            yield return SpawnPalette();

            _palette.Open();
            yield return WaitForFocusedInput("Sanity: the field reports focus");

            VisualElement focused = _palette._input.focusController?.focusedElement as VisualElement;
            Assert.IsTrue(focused == _palette._input || _palette._input.Contains(focused), "Sanity: the panel reports focus on the field or inside it");
            Assert.IsTrue(_palette.InputOwnsFocus, "A focused query field must report owning focus");

            _palette.Close();
            Assert.IsFalse(_palette.InputOwnsFocus, "A closed palette must not report owning focus, whatever still holds it");
        }

        [UnityTest]
        public IEnumerator QuickLaunchMatchesTerminalHighlightSpansForT10Lines()
        {
            yield return SpawnSharedSurface();
            TerminalUI terminal = TerminalUI.Instance;
            terminal.SetState(TerminalState.OpenSmall);
            yield return null;

            Assert.IsTrue(Terminal.Shell.AddCommand(CommandBuilder.Create("inspect").Contexts(CommandExecutionContextSets.All).Arg<string>("text").Handler((_, _) => { }), out _));
            Assert.IsTrue(Terminal.Shell.AddCommand(CommandBuilder.Create("mode").Contexts(CommandExecutionContextSets.All).Arg<bool>("enabled").Handler((_, _) => { }), out _));
            Assert.IsTrue(Terminal.Shell.AddCommand(CommandBuilder.Create("day").Contexts(CommandExecutionContextSets.All).Arg<DayOfWeek>("day").Handler((_, _) => { }), out _));
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("gain")
                        .Contexts(CommandExecutionContextSets.All)
                        .Arg<int>("value", spec =>
                        {
                            return spec.Range(-20, 20);
                        })
                        .Handler((_, _) => { }),
                    out _
                )
            );
            Assert.IsTrue(
                Terminal.Shell.AddCommand(CommandBuilder.Create("point").Contexts(CommandExecutionContextSets.All).Arg<Vector3>("position").Handler((_, _) => { }), out _)
            );
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("tool")
                        .Contexts(CommandExecutionContextSets.All)
                        .Subcommand("set", child =>
                        {
                            child.Remaining<int>("values").Handler((_, _) => { });
                        }),
                    out _
                )
            );
            Assert.IsTrue(Terminal.Shell.SetVariable("current", "7"));
            Assert.IsTrue(Terminal.Shell.SetVariable("action", "set"));

            string[] t10Lines =
            {
                "inspect",
                "missing abc",
                "mode true",
                "day Friday",
                "day someday",
                "gain -12",
                "gain 21",
                "gain $current",
                "gain $missing",
                "inspect \"two words\"",
                "inspect \"two words",
                "point \"(1, 2,-3)\"",
                "tool $action 2",
                "tool set 2 wrong",
            };

            Label terminalOverlay = terminal._commandInput.Q<Label>("CommandInputHighlight");
            Assert.That(terminalOverlay != null, "Terminal must have a CommandInputHighlight overlay");

            _palette.Open();
            yield return null;
            Label paletteOverlay = _palette._input.Q<Label>("CommandInputHighlight");
            Assert.That(paletteOverlay != null, "Quick launch must share the CommandInputHighlight overlay");

            foreach (string line in t10Lines)
            {
                terminal.SetState(TerminalState.OpenSmall);
                yield return null;
                terminal._commandInput.value = line;
                yield return null;
                List<CommandSyntaxClassifier.CommandSyntaxSpan> expectedSpans = new(terminal._commandInputHighlight.Spans);
                string expectedRichText = terminalOverlay.text;

                _palette.Open();
                yield return null;
                _palette._input.value = line;
                yield return null;

                Assert.That(_palette._inputHighlight.Spans, Is.EqualTo(expectedSpans), $"Quick launch spans must match terminal for '{line}'");
                Assert.That(paletteOverlay.text, Is.EqualTo(expectedRichText), $"Quick launch highlight must match terminal for '{line}'");
            }
        }

        [UnityTest]
        public IEnumerator EmptyInputShowsLastThreeRecentLinesWithArgumentsAndEnterReruns()
        {
            yield return SpawnPalette();
            string lastRan = null;
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("qlrun")
                        .Contexts(CommandExecutionContextSets.All)
                        .Arg<string>("target")
                        .Arg<int>("count")
                        .Handler(
                            (_, arguments) =>
                            {
                                lastRan = $"{arguments.Get<string>(0)}:{arguments.Get<int>(1)}";
                            }
                        ),
                    out _
                )
            );

            Terminal.Shell.RunCommand("qlrun alpha 1");
            Terminal.Shell.RunCommand("qlrun beta 2");
            Terminal.Shell.RunCommand("qlrun gamma 3");
            Terminal.Shell.RunCommand("qlrun delta 4");

            _palette.Open();
            yield return null;

            Assert.That(_palette._recentMode, Is.True);
            Assert.That(_palette._matchNames, Is.EqualTo(new[] { "qlrun delta 4", "qlrun gamma 3", "qlrun beta 2" }));
            Assert.That(_palette._paletteRoot.Q<Label>("PaletteRecentHeader").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            lastRan = null;
            Assert.That(_palette.Submit(), Is.True, "Enter re-runs the newest recent line with its arguments");
            Assert.That(lastRan, Is.EqualTo("delta:4"));
        }

        [UnityTest]
        public IEnumerator QuickLaunchShowsSignatureGhostValidationAndFailedRunFooter()
        {
            yield return SpawnPalette();
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("spawn", "Spawns enemies at a point")
                        .Group("Combat")
                        .Contexts(CommandExecutionContextSets.All)
                        .Arg<string>("prefab", spec =>
                        {
                            return spec.Required().Choices("goblin", "ghoul", "golem");
                        })
                        .Arg<int>("count", spec =>
                        {
                            return spec.Range(1, 50).Default(1);
                        })
                        .Handler((_, _) => { }),
                    out _
                )
            );

            _palette.Open();
            yield return null;

            Assert.That(_palette.rowHeight, Is.EqualTo(40f));
            Assert.That(_palette._paletteRoot.Q<Label>("PalettePrompt").text, Is.EqualTo("›"));
            Assert.That(_palette._footer.text, Does.Not.Contain("↑↓"));
            Assert.That(_palette._footer.text, Does.Not.Contain("Tab"));

            _palette._input.value = "spaw";
            yield return null;
            Assert.That(_palette.GhostText, Is.EqualTo("n"));
            Assert.That(_palette._footer.text, Does.Contain("→ accept word"));

            _palette._input.value = "spawn g";
            yield return null;
            Assert.That(_palette.GhostText, Is.EqualTo("oblin"));
            Assert.That(_palette.MoveSelection(1), Is.True);
            Assert.That(_palette.GhostText, Is.EqualTo("houl"), "Moving selection updates ghost text to the newly selected completion");

            _palette._input.value = "spawn gob";
            yield return null;
            Assert.That(_palette._signature.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(_palette._signature.Q<Label>("SignatureDescription").text, Is.EqualTo("Spawns enemies at a point"));
            Assert.That(_palette.GhostText, Is.EqualTo("lin"));

            _palette._input.value = "spawn goblin 80";
            yield return null;
            Assert.That(_palette.ValidationMessage, Is.Not.Null.And.Contains("count"));

            Assert.That(_palette.Submit(), Is.False);
            Assert.That(_palette.IsOpen, Is.True);
            Assert.That(_palette._input.value, Is.EqualTo("spawn goblin 80"));
            Assert.That(_palette._feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(_palette._feedback.ClassListContains("palette-feedback--error"), Is.True);
            Assert.That(_palette._footer.text, Is.EqualTo("Edit the line to retry"));
        }

        private IEnumerator WaitForCaret(int expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && _palette._input.cursorIndex != expected && _palette._pendingCaretIndex != expected)
            {
                yield return null;
            }

            Assert.IsTrue(
                _palette._input.cursorIndex == expected || _palette._pendingCaretIndex == expected,
                $"{message}: cursor={_palette._input.cursorIndex}" + $" queued={_palette._pendingCaretIndex}"
            );
        }

        private IEnumerator SpawnPalette(bool withFont = false, ThemeStyleSheet theme = null)
        {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = theme;
            _paletteObject = new GameObject("CommandPalette");
            _paletteObject.SetActive(false);
            UIDocument document = _paletteObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _palette = _paletteObject.AddComponent<CommandPaletteUI>();
            _palette._uiDocument = document;
#if UNITY_EDITOR
            if (withFont)
            {
                Font font = LoadPack<Font>("Fonts/Fira_Mono/FiraMono-Regular.ttf");
                Assert.That(font != null, "The palette selection fixture has a packaged font");
                using UnityEditor.SerializedObject paletteSettings = new(_palette);
                paletteSettings.FindProperty("_font").objectReferenceValue = font;
                paletteSettings.ApplyModifiedPropertiesWithoutUndo();
            }
#endif
            _paletteObject.SetActive(true);
            yield return null;
        }

        private IEnumerator SpawnSharedSurface()
        {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _paletteObject = new GameObject("SharedSurface");
            _paletteObject.SetActive(false);
            UIDocument document = _paletteObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _sharedTerminal = _paletteObject.AddComponent<TerminalUI>();
            _palette = _paletteObject.AddComponent<CommandPaletteUI>();
            _sharedTerminal._uiDocument = document;
            _palette._uiDocument = document;
            LogAssert.Expect(LogType.Error, "No theme pack assigned, cannot initialize theme.");
            LogAssert.Expect(LogType.Error, "No font pack assigned, cannot initialize font.");
            LogAssert.Expect(LogType.Error, "Failed to load any themes!");
            _paletteObject.SetActive(true);
            yield return null;
        }

        private IEnumerator SpawnTerminal()
        {
            LogAssert.Expect(LogType.Error, "No UIDocument assigned, cannot setup UI.");
            _terminalObject = new GameObject("Terminal", typeof(StartTracker), typeof(TerminalUI));
            _terminalObject.SetActive(true);
            StartTracker tracker = _terminalObject.GetComponent<StartTracker>();
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
        }

        private string[] CollectHistory()
        {
            List<string> entries = new();
            foreach (string entry in Terminal.History.GetHistory(onlySuccess: true, onlyErrorFree: true))
            {
                entries.Add(entry);
            }

            return entries.ToArray();
        }

        private IEnumerator WaitForFocusedInput(string message)
        {
            /*
                Depending on panel state the focus controller reports either the
                TextField or its inner text-input element; both mean the input
                owns focus.
             */
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !InputOwnsFocus())
            {
                yield return null;
            }

            Assert.IsTrue(InputOwnsFocus(), message);
        }

        private bool InputOwnsFocus()
        {
            return _palette.InputOwnsFocus;
        }

        private IEnumerator WaitForFocused(VisualElement expected, string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !ReferenceEquals(_palette._uiDocument.rootVisualElement.focusController.focusedElement, expected))
            {
                yield return null;
            }

            Assert.AreEqual(expected, _palette._uiDocument.rootVisualElement.focusController.focusedElement, message);
        }

        /*
            The bar's own routing, called directly rather than through a key
            sent at the root: a host that does not route synthetic keys cannot
            tell "the key never arrived" from "the routing is broken", so a
            delivery-based test goes red for an environment fact while measuring
            nothing.
         */
        private IEnumerator SendHistoryKey(KeyCode keyCode, EventModifiers modifiers)
        {
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', keyCode, modifiers))
            {
                _palette.TryApplyHistoryKey(key);
            }

            yield return null;
            yield return null;
        }

        /*
    Visibility asserts read the imperative inline display state: test panels
    carry no stylesheet, so USS-driven visibility would not resolve here.
 */
        private void AssertResultsCollapsed(string message)
        {
            Assert.AreEqual(DisplayStyle.None, _palette._results.style.display.value, message);
            Assert.AreEqual(DisplayStyle.None, _palette._divider.style.display.value, message);
        }

        private void AssertResultsExpanded(string message)
        {
            Assert.AreEqual(DisplayStyle.Flex, _palette._results.style.display.value, message);
            Assert.AreEqual(DisplayStyle.Flex, _palette._divider.style.display.value, message);
        }

        /*
            Sends a synthetic key press through the palette root so the
            TrickleDown keyboard handler runs exactly as it does for real
            input, independent of the active input backend.
         */
        private IEnumerator SendKeyDown(KeyCode keyCode)
        {
            yield return SendKeyDown(keyCode, EventModifiers.None);
        }

        private IEnumerator SendKeyDown(KeyCode keyCode, EventModifiers modifiers)
        {
            using (KeyDownEvent keyDown = KeyDownEvent.GetPooled('\0', keyCode, modifiers))
            {
                _palette._paletteRoot.SendEvent(keyDown);
            }

            yield return null;
        }

        /*
            The palette's share of the retry-and-hold caret rig: a
            programmatic caret write on a synthetic panel is clamped to the
            last laid-out text length and can be re-clamped afterwards, so
            the write retries until a read-back holds both ends of the
            selection across two consecutive passes - the same two-pass rule
            the palette's own caret queue applies, because the text element
            runs its own caret reset after a value write. A bare cursorIndex
            write followed by one frame does not hold.
         */
        private IEnumerator SetQueryWithCaret(string text, int cursorIndex, int selectIndex)
        {
            _palette._input.value = text;
            yield return null;
            TextSelectionFixture.PrepareCaret(_palette._input);

            int frameBudget = FrameBudget;
            int heldPasses = 0;
            while (heldPasses < 2 && 0 < frameBudget--)
            {
                _palette._input.SelectRange(cursorIndex, selectIndex);
                yield return null;
                if (_palette._input.cursorIndex == cursorIndex && _palette._input.selectIndex == selectIndex)
                {
                    ++heldPasses;
                }
                else
                {
                    heldPasses = 0;
                }
            }

            if (heldPasses < 2)
            {
                Assert.Fail(
                    $"The caret never held at select {selectIndex}, cursor {cursorIndex}; "
                        + $"the field reported select {_palette._input.selectIndex}, "
                        + $"cursor {_palette._input.cursorIndex}"
                );
            }
        }

        /*
            Sets the system clipboard and waits until a read-back answers,
            because this host's clipboard drops writes intermittently (#207):
            a write followed by an immediate read sometimes answers empty or
            the previous value. The paste reads the clipboard, so a dropped
            write would fail the fixture for the environment's sake; the
            retry is what makes the fixture about the caret instead.
         */
        private IEnumerator SetClipboard(string text)
        {
            for (int attempt = 0; attempt < 5; ++attempt)
            {
                GUIUtility.systemCopyBuffer = text;
                yield return null;
                if (GUIUtility.systemCopyBuffer == text)
                {
                    yield break;
                }
            }

            Assert.Ignore($"The host clipboard did not hold \"{text}\" after five writes; " + "the paste fixture needs a platform that answers (#207)");
        }

        /*
            The parked-caret arrange for the clipboard-key fixtures: the
            selection is re-arranged every attempt, in the frames the key
            is sent, so a caret the panel re-clamped between frames cannot
            make the handler read a stale selection. The sanity assert
            travels with it, where the parked caret is rebuilt.
         */
        private IEnumerator ArrangePasteIntoParkedQuery()
        {
            yield return SetQueryWithCaret("spawnitem torch 1", 15, 10);
            Assert.IsTrue(_palette._completionMode, "Sanity: the parked caret ranks the first argument's candidates");
            yield return SetClipboard("to");
        }

        /*
            Delivery witness for the palette's clipboard keys: set on every
            key the palette root's own trickle-down sees, it is what tells a
            key that never routed apart from a clipboard that never
            answered. StopPropagation does not stop same-element callbacks,
            so the witness fires even when the product consumes the key.
         */
        private void ArmKeyDownWitness()
        {
            _keyRouted = false;
            _palette._paletteRoot.RegisterCallback<KeyDownEvent>(
                _ =>
                {
                    _keyRouted = true;
                },
                TrickleDown.TrickleDown
            );
        }

        /*
            Sends a palette clipboard key until the full postcondition holds,
            the retry-and-verdict shape the terminal paste fixtures use: this
            host drops synthetic keys (#250) and drops clipboard writes
            (#207), and a paste that read a stale buffer or a cut whose write
            never landed looks exactly like a key that never routed. The
            arrange enumerator re-arms the query and the clipboard every
            attempt, in the frames the key is sent.

            Eight exhausted attempts leave two measured verdicts: _keyRouted
            says whether any key reached the palette root at all, and
            _clipboardProbeHeld says whether the host clipboard held a direct
            write across two consecutive passes. A routed key against a
            healthy clipboard names a routing or product defect; either one
            answering wrong ignores as the environment.
         */
        private IEnumerator SendPaletteClipboardKey(KeyCode keyCode, Func<IEnumerator> arrange, Func<bool> satisfied, string satisfiedBecause)
        {
            bool keyRouted = false;
            int cursorBefore = 0;
            int anchorBefore = 0;
            for (int attempt = 0; attempt < 8; ++attempt)
            {
                yield return arrange();
                _keyRouted = false;
                cursorBefore = _palette._input.cursorIndex;
                anchorBefore = _palette._input.selectIndex;
                yield return SendKeyDown(keyCode, EventModifiers.Control);
                keyRouted |= _keyRouted;
                if (satisfied())
                {
                    yield break;
                }
            }

            if (!keyRouted)
            {
                Assert.Ignore(
                    $"A synthetic {keyCode} does not reach the palette in this environment, "
                        + "so delivery cannot be measured here: a key that never arrives "
                        + "looks exactly like routing that is broken (#207, #250)"
                );
            }

            yield return ProbeClipboard();
            if (_clipboardProbeHeld)
            {
                Assert.Fail(
                    $"{satisfiedBecause}. Before: caret={cursorBefore}, anchor={anchorBefore}. "
                        + $"After: value='{_palette._input.value}', caret={_palette._input.cursorIndex}, anchor={_palette._input.selectIndex}, "
                        + $"completion={_palette._completionMode}, replacement={_palette._completionContext.ReplacementStart}."
                );
            }

            Assert.Ignore("The host clipboard did not hold a direct probe twice in a row; " + "the clipboard-key fixtures need a platform that answers (#207)");
        }

        /*
            Verdict-only clipboard health probe: writes and reads back probe
            strings until the clipboard holds on two consecutive passes, then
            sets _clipboardProbeHeld. Runs only after the fixture's attempts
            exhausted, and its verdict can only LOWER the outcome to Ignore -
            it never gates a product-defect Fail in the direction a stale
            echo could forge, and each pass demands the read-back name the
            pass's own fresh value, so a lag host that answers one write
            behind reads the previous probe and stays unheld (the honest
            "environment" answer) rather than holding on its echo (#207,
            #250). The caller asserts in its own enumerator.
         */
        private IEnumerator ProbeClipboard()
        {
            string original = GUIUtility.systemCopyBuffer;
            int heldPasses = 0;
            for (int attempt = 0; attempt < 10 && heldPasses < 2; ++attempt)
            {
                string probe = $"dxct-clipboard-probe-{attempt}";
                GUIUtility.systemCopyBuffer = probe;
                yield return null;
                heldPasses = string.Equals(GUIUtility.systemCopyBuffer, probe, StringComparison.Ordinal) ? heldPasses + 1 : 0;
            }

            _clipboardProbeHeld = 2 <= heldPasses;
            GUIUtility.systemCopyBuffer = original;
        }
    }
}
