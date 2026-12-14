namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;
    using Backend;
    using Components;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
#if UNITY_EDITOR
    using UnityEditor;
#endif

    /*
        Pins the closed-state lifecycle contract of TerminalUI: the visual
        tree is built on the first open (not on enable), a fully closed
        terminal stops its per-frame UI work, and a re-enabled component
        rebuilds on the next open. The rig uses zero-duration open/close
        animations so the state settles on the next frame regardless of the
        editor's tick rate.
     */
    public sealed class TerminalUILifecycleTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";

        private const int FrameBudget = 600;

        private PanelSettings _panelSettings;
        private GameObject _terminalObject;
        private TerminalUI _terminal;
        private readonly List<GameObject> _spawnedObjects = new();
        private readonly List<GameObject> _spawnedSwapObjects = new();

        private static T LoadAsset<T>(string relativePath)
            where T : ScriptableObject
        {
#if UNITY_EDITOR
            return AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        /*
            The palette registry is a private static; the count is the
            contract the play-session reset pins, and reflecting the list out
            is test-only (the TerminalKeyboardControllerTests precedent).
         */
        private static IEnumerable LivePalettes()
        {
            FieldInfo field = typeof(CommandPaletteUI).GetField("_livePalettes", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(field != null, "_livePalettes field should exist");
            return (IEnumerable)field.GetValue(null);
        }

        /*
             Real scene changes through the runtime API: a fresh additive
             scene becomes active and the previous one unloads, destroying
             every component that lived in it. The test runner's own scene
             stays loaded but inactive, and every scene created here is
             unloaded again before the test ends.
         */
        private static Scene CreateActiveScene(List<Scene> createdScenes, string sceneName)
        {
            Scene scene = SceneManager.CreateScene(sceneName);
            SceneManager.SetActiveScene(scene);
            createdScenes.Add(scene);
            return scene;
        }

        private static IEnumerator UnloadScene(Scene scene)
        {
            yield return SceneManager.UnloadSceneAsync(scene);
        }

        /*
            Failure-safe cleanup: the runner's scene becomes active again
            immediately and every scene this test created unloads
            fire-and-forget (a finally may not yield).
         */
        private static void RestoreScenes(Scene originalScene, List<Scene> createdScenes)
        {
            if (originalScene.IsValid() && originalScene.isLoaded)
            {
                SceneManager.SetActiveScene(originalScene);
            }

            foreach (Scene scene in createdScenes)
            {
                if (scene.IsValid() && scene.isLoaded)
                {
                    SceneManager.UnloadSceneAsync(scene);
                }
            }
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _spawnedObjects.Count - 1; 0 <= i; --i)
            {
                if (_spawnedObjects[i] != null)
                {
                    UnityEngine.Object.Destroy(_spawnedObjects[i]);
                }
            }

            _spawnedObjects.Clear();

            for (int i = _spawnedSwapObjects.Count - 1; 0 <= i; --i)
            {
                if (_spawnedSwapObjects[i] != null)
                {
                    UnityEngine.Object.Destroy(_spawnedSwapObjects[i]);
                }
            }

            _spawnedSwapObjects.Clear();

            if (_terminalObject != null)
            {
                UnityEngine.Object.Destroy(_terminalObject);
            }

            if (_panelSettings != null)
            {
                UnityEngine.Object.Destroy(_panelSettings);
            }
        }

        [UnityTest]
        public IEnumerator EnableDoesNotBuildUiWhileClosed()
        {
            yield return SpawnTerminalWithDocument();

            Assert.AreEqual(
                0,
                _terminal._uiDocument.rootVisualElement.childCount,
                "A terminal that starts closed must not build its visual tree on enable" + DescribeExtraRootChild()
            );
            Assert.That(_terminal._commandInput == null, "The command input must not exist before the first open");

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Opening the terminal builds and shows the input");

            Assert.AreEqual(1, _terminal._uiDocument.rootVisualElement.childCount, "The terminal root is attached after the first open");
        }

        [UnityTest]
        public IEnumerator ClosedTerminalDefersLogSyncUntilOpen()
        {
            yield return SpawnTerminalWithDocument();

            _terminal.SetState(TerminalState.OpenFull);
            yield return null;

            _terminal.SetState(TerminalState.Closed);
            int frameBudget = 10;
            while (0 < frameBudget-- && !_terminal.IsClosed)
            {
                yield return null;
            }

            Assert.IsTrue(_terminal.IsClosed, "Sanity: the zero-duration close settles on the next frame");

            Terminal.Log(TerminalLogType.Message, "while-closed");
            frameBudget = 10;
            while (0 < frameBudget--)
            {
                yield return null;
            }

            ScrollView logView = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            Assert.That(logView != null, "Sanity: the log view exists after the open/close cycle");
            Assert.AreEqual(0, logView.contentContainer.childCount, "A fully closed terminal must not sync buffered logs every frame");

            _terminal.SetState(TerminalState.OpenFull);
            frameBudget = FrameBudget;
            while (0 < frameBudget-- && logView.contentContainer.childCount == 0)
            {
                yield return null;
            }

            Assert.AreEqual(1, logView.contentContainer.childCount, "Opening the terminal syncs output logged while it was closed");
            TextField loggedLine = logView.contentContainer[0].Q<TextField>();
            Assert.AreEqual("while-closed", loggedLine?.value, "The buffered message must survive the closed window");
        }

        [UnityTest]
        public IEnumerator ReenableRebuildsUiOnNextOpen()
        {
            yield return SpawnTerminalWithDocument();

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Sanity: the terminal builds on the first open");

            _terminal.enabled = false;
            Assert.AreEqual(0, _terminal._uiDocument.rootVisualElement.childCount, "Disabling detaches the terminal tree");

            _terminal.enabled = true;
            Assert.That(_terminal._commandInput == null, "Re-enabling must not rebuild the visual tree while the terminal stays closed");

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Reopening after re-enable rebuilds the tree");

            Assert.AreEqual(1, _terminal._uiDocument.rootVisualElement.childCount, "The rebuilt terminal root is attached after reopening" + DescribeExtraRootChild());
        }

        /*
            A null persisted font is the default component state ("derive
            from the pack" per InitializeFont), not a misconfiguration:
            reopening must not route it through SetFont's null guard. The
            unhandled "[Error] Cannot set null font." on the rebuild fails
            this test; before the fix every reopen after a disable logged it.
         */
        [UnityTest]
        public IEnumerator ReopenWithNullPersistedFontLogsNoError()
        {
            yield return SpawnTerminalWithDocument();

            Assert.That(_terminal._persistedFont == null, "Sanity: the rig must run with the default null persisted font");

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Sanity: the first open builds the tree");

            _terminal.enabled = false;
            _terminal.enabled = true;

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Reopening with a null persisted font must not log an error");

            Font appliedFont = _terminal._uiDocument.rootVisualElement.style.unityFontDefinition.value.font;
            Assert.AreEqual(_terminal.CurrentFont, appliedFont, "The rebuild must reapply the resolved font definition to the new tree");
        }

        /*
            The first build must render the pack-resolved font, not Unity's
            default OS font: SetupUI's SetFont call runs before
            InitializeFont resolves a pack font and a null write is skipped,
            so the fresh document root carried no font definition until a
            rebuild reapplied it.
         */
        [UnityTest]
        public IEnumerator FirstOpenWithNullPersistedFontAppliesResolvedFont()
        {
            yield return SpawnTerminalWithDocument();

            Assert.That(_terminal._persistedFont == null, "Sanity: the rig must run with the default null persisted font");

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Sanity: the first open builds the tree");

            Assert.That(_terminal.CurrentFont != null, "Sanity: the pack font must resolve, or the assertion below passes vacuously");

            Font appliedFont = _terminal._uiDocument.rootVisualElement.style.unityFontDefinition.value.font;
            Assert.AreEqual(_terminal.CurrentFont, appliedFont, "The first build must apply the pack-resolved font to the document root");
        }

        /*
            A runtime pack swap must re-resolve and rewrite the applied font
            without a rebuild: the pack property previously lived in the
            static-state group, whose change handler never touched fonts, so
            the old pack kept rendering until some other rebuild path ran.
         */
        [UnityTest]
        public IEnumerator FontPackSwapReappliesResolvedFontWithoutRebuild()
        {
            yield return SpawnTerminalWithDocument();

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Sanity: the first open builds the tree");

            Font firstFont = _terminal.CurrentFont;
            Assert.That(firstFont != null, "Sanity: the initial pack must resolve a font, or the swap assert passes vacuously");
            TextField inputBefore = _terminal._commandInput;

            TerminalFontPack nextPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Minimal.asset");
            Assert.That(nextPack != null, "Sanity: Minimal.asset must load, or the swap exercises a null pack");
            SwapFontPackInInspector(nextPack);

            Font swappedFont = null;
            Font appliedFont = null;
            int frameBudget = FrameBudget;
            while (0 < frameBudget--)
            {
                swappedFont = _terminal.CurrentFont;
                appliedFont = _terminal._uiDocument.rootVisualElement.style.unityFontDefinition.value.font;
                if (swappedFont != null && swappedFont != firstFont && appliedFont == swappedFont)
                {
                    break;
                }

                yield return null;
            }

            Assert.That(swappedFont != null, "Sanity: the swapped pack must resolve a font, or the asserts below pass vacuously");
            Assert.AreNotEqual(firstFont, swappedFont, "Sanity: the swapped pack must resolve a different font, or the assert passes vacuously");
            Assert.AreEqual(swappedFont, appliedFont, "The pack swap must rewrite the document root's font definition");
            Assert.AreSame(inputBefore, _terminal._commandInput, "The pack swap must not rebuild the visual tree");
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator ReplacingOnePanelRestoresItsInlineFontAndKeepsTheOtherAtlasAlive()
        {
            Font selected = LoadAsset<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset").Fonts[0];
            Font custom = LoadAsset<TerminalFontPack>("Packs/Fonts/IBM Plex Sans.asset").Fonts[0];
            Font symbols = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/B612_Mono/B612Mono-Regular.ttf");
            TerminalGlyphFallback log = new();
            TerminalGlyphFallback palette = new();
            VisualElement first = new();
            VisualElement second = new();
            first.style.unityFontDefinition = new StyleFontDefinition(custom);
            Assert.That(log.SetFonts(selected, symbols), Is.True);
            Assert.That(palette.SetFonts(selected, symbols), Is.True);
            Assert.That(log.ObserveInput(first, "⚡"), Is.False, "JetBrains Mono includes the lightning symbol.");
            Assert.That(first.style.unityFontDefinition.value.font == custom, Is.True, "A primary glyph needs no fallback atlas.");
            Assert.That(log.ObserveInput(first, "☀"), Is.True, $"B612 supplies the sun. Font.HasCharacter on {selected.name} returned {selected.HasCharacter('☀')}.");
            palette.ObserveInput(second, "☁");
            UnityEngine.TextCore.Text.FontAsset shared = first.style.unityFontDefinition.value.fontAsset;
            Assert.That(shared != null, Is.True);
            Assert.That(second.style.unityFontDefinition.value.fontAsset, Is.SameAs(shared));
            VisualElement replacement = new();
            Assert.That(log.ObserveInput(replacement, "☀"), Is.True);
            Assert.That(first.style.unityFontDefinition.value.font == custom, Is.True);
            replacement.style.unityFontDefinition = new StyleFontDefinition(custom);
            log.Clear();
            Assert.That(replacement.style.unityFontDefinition.value.font == custom, Is.True, "Preserve a newer style");
            yield return null;
            Assert.That(shared != null && shared.material != null, Is.True);
            Assert.That(second.style.unityFontDefinition.value.fontAsset, Is.SameAs(shared));
            palette.ObserveInput(second, "🚀");
            Assert.That(second.style.unityFontDefinition.value.fontAsset == null, Is.True);
            palette.ObserveInput(second, "☁");
            Assert.That(second.style.unityFontDefinition.value.fontAsset, Is.SameAs(shared));
            palette.ObserveInput(second, string.Empty);
            Assert.That(second.style.unityFontDefinition.value.fontAsset == null, Is.True);
            palette.Clear();
            Assert.That(second.style.unityFontDefinition.value.fontAsset == null, Is.True);
        }

        [UnityTest]
        public IEnumerator UnsupportedSymbolsKeepThePanelFontUntilAGlyphIsReady()
        {
            Font primary = LoadAsset<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset").Fonts[0];
            Font symbols = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/B612_Mono/B612Mono-Regular.ttf");
            TerminalGlyphFallback log = new();
            VisualElement first = new();
            VisualElement second = new();
            first.style.unityFontDefinition = new StyleFontDefinition(primary);
            Assert.That(log.SetFonts(primary, symbols), Is.True);
            try
            {
                Assert.That(log.ObserveInput(first, "🚀"), Is.False);
                Assert.That(first.style.unityFontDefinition.value.font == primary, Is.True);
                Assert.That(log.ObserveInput(first, "🚀 ☀ 🚀"), Is.True);
                Assert.That(first.style.unityFontDefinition.value.fontAsset != null, Is.True);
                log.ObserveInput(second, "🚀");
                Assert.That(first.style.unityFontDefinition.value.font == primary, Is.True);
                Assert.That(second.style.unityFontDefinition.value.fontAsset == null, Is.True);
                log.ObserveInput(second, "☀");
                Assert.That(second.style.unityFontDefinition.value.fontAsset != null, Is.True);
            }
            finally
            {
                log.Clear();
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator QuickLaunchRestoresItsFontAfterReplacingSymbolsOrClosing()
        {
            yield return SpawnTerminalWithDocument();
            TerminalFontPack custom = UnityEngine.Object.Instantiate(LoadAsset<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset"));
            GameObject owner = new("SymbolPalette");
            owner.SetActive(false);
            try
            {
                custom._emojiFallback = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/B612_Mono/B612Mono-Regular.ttf");
                Assert.That(custom._emojiFallback != null, Is.True);
                SwapFontPackInInspector(custom);
                _terminal.SetState(TerminalState.OpenFull);
                yield return WaitForInputVisible("Resolve the terminal font before opening Quick launch");
                UIDocument document = owner.AddComponent<UIDocument>();
                document.panelSettings = _panelSettings;
                CommandPaletteUI palette = owner.AddComponent<CommandPaletteUI>();
                palette._uiDocument = document;
                owner.SetActive(true);
                yield return null;
                palette.Open();
                yield return null;
                VisualElement panel = palette._paletteRoot.Q("PalettePanel");
                Assert.That(panel.style.unityFontDefinition.value.fontAsset == null, Is.True);

#if UNITY_6000_0_OR_NEWER
                VisualElement native = palette._inputHighlight.NativeText;
                StyleEnum<TextGeneratorType> original = native.style.unityTextGenerator;
#endif
                palette._input.value = "☀";
                yield return null;
                Assert.That(panel.style.unityFontDefinition.value.fontAsset != null, Is.True);
#if UNITY_6000_0_OR_NEWER
                Assert.That(native.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Undefined));
                Assert.That(native.style.unityTextGenerator.value, Is.EqualTo(TextGeneratorType.Standard));
#endif
                Font symbols = custom._emojiFallback;
                custom._emojiFallback = null;
                yield return null;
                Assert.That(panel.style.unityFontDefinition.value.fontAsset == null, Is.True);
#if UNITY_6000_0_OR_NEWER
                Assert.That(native.style.unityTextGenerator, Is.EqualTo(original));
#endif
                custom._emojiFallback = symbols;
                yield return null;
                Assert.That(panel.style.unityFontDefinition.value.fontAsset != null, Is.True);
                palette._input.value = "🚀";
                yield return null;
                Assert.That(panel.style.unityFontDefinition.value.fontAsset == null, Is.True);
                palette._input.value = "☁";
                yield return null;
                Assert.That(panel.style.unityFontDefinition.value.fontAsset != null, Is.True);
                palette.Close();
                Assert.That(panel.style.unityFontDefinition.value.fontAsset == null, Is.True);
                palette.Open();
                Assert.That(palette._input.value, Is.Empty);
                Assert.That(panel.style.unityFontDefinition.value.fontAsset == null, Is.True);

                Assert.That(
                    Terminal.Shell.AddCommand(
                        "symbol-test",
                        _ =>
                        {
                            Terminal.Log("Sky ☀");
                        },
                        help: "Print a sun."
                    ),
                    Is.True
                );
                palette._input.value = "symbol-test";
                Assert.That(palette.Submit(), Is.True);
                yield return null;
                Assert.That(palette._output.text, Does.Contain("Sky ☀"));
                Assert.That(panel.style.unityFontDefinition.value.fontAsset == null, Is.True);
                Assert.That(palette._output.style.unityFontDefinition.value.fontAsset != null, Is.True);
                custom._emojiFallback = null;
                yield return null;
                Assert.That(palette._output.style.unityFontDefinition.value.fontAsset == null, Is.True);
            }
            finally
            {
                UnityEngine.Object.Destroy(owner);
                UnityEngine.Object.Destroy(custom);
            }
        }

        [Test]
        public void SymbolLookupIncludesKeycapsAndSkipsLettersAndUnrelatedMarks()
        {
            Assert.That(TerminalGlyphFallback.IsSymbol("1\ufe0f\u20e3", 2), Is.True);
            Assert.That(TerminalGlyphFallback.IsSymbol("#\u20e3", 1), Is.True);
            Assert.That(TerminalGlyphFallback.IsSymbol("*\ufe0f\u20e3", 2), Is.True);
            Assert.That(TerminalGlyphFallback.IsSymbol("1", 0), Is.False);
            Assert.That(TerminalGlyphFallback.IsSymbol("\u20e3", 0), Is.False);
            Assert.That(TerminalGlyphFallback.IsSymbol("\ufe0f\u20e3", 1), Is.False);
            Assert.That(TerminalGlyphFallback.IsSymbol("a\u20e3", 1), Is.False);
            Assert.That(TerminalGlyphFallback.IsSymbol("a\u0301", 1), Is.False);
            Assert.That(TerminalGlyphFallback.IsSymbol("\U00010400", 0), Is.False);
            Assert.That(TerminalGlyphFallback.IsSymbol("🔒", 0), Is.True);
        }

        [UnityTest]
        public IEnumerator AssignedFontFillsAllFourSymbolCategories()
        {
            Font primary = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/Silkscreen/Silkscreen-Regular.ttf");
            Font symbols = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/B612_Mono/B612Mono-Regular.ttf");
            TerminalGlyphFallback log = new();
            VisualElement scope = new();
            Assert.That(log.SetFonts(primary, symbols), Is.True);
            try
            {
                Assert.That(log.ObserveInput(scope, "A + B = $5"), Is.False);
                Assert.That(scope.style.unityFontDefinition.value.fontAsset == null, Is.True);
                Assert.That(log.ObserveInput(scope, "₹"), Is.True, "Currency symbol");
                Assert.That(log.ObserveInput(scope, "←"), Is.True, "Math symbol");
                Assert.That(log.ObserveInput(scope, "˘"), Is.True, "Modifier symbol");
                Assert.That(log.ObserveInput(scope, "☁"), Is.True, "Other symbol");
            }
            finally
            {
                log.Clear();
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator OptionalSymbolFontWarmsOnlyOnDemandAndLeavesLogTextSelectable()
        {
            yield return VerifySelectableSymbols("B612_Mono/B612Mono-Regular.ttf", "Sky ", "☀ ☁", 0x2600, 0x2601);
        }

        [UnityTest]
        public IEnumerator EditablePromptCopiesCutsAndPastesBothSupplementarySymbols()
        {
            yield return SpawnTerminalWithDocument();
            TerminalFontPack custom = UnityEngine.Object.Instantiate(LoadAsset<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset"));
            string saved = GUIUtility.systemCopyBuffer;
            try
            {
                custom._emojiFallback = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/Source_Code_Pro/static/SourceCodePro-Regular.ttf");
                Assert.That(custom._emojiFallback != null, Is.True);
                SwapFontPackInInspector(custom);
                _terminal.SetState(TerminalState.OpenFull);
                yield return WaitForInputVisible("Edit the focused prompt");
                TextField field = _terminal._commandInput;
                const string Sample = "Bot 🤖 🔒";
                field.value = Sample;
                VisualElement input = field.Q("unity-text-input");
                input.Focus();
                yield return null;
                yield return null;
                Assert.That(field.style.unityFontDefinition.value.fontAsset != null, Is.True);
                TextSelectionFixture.PrepareCaret(field);
                field.SelectRange(Sample.Length, 4);
                Assert.That(TextFieldSelection.ReadCaret(field), Is.EqualTo(Sample.Length));

                Send(KeyCode.C);
                Assert.That(TerminalClipboard.Read(), Is.EqualTo("🤖 🔒"));
                Assert.That(field.value, Is.EqualTo(Sample));

                field.SelectRange(4, Sample.Length);
                Send(KeyCode.X);
                Assert.That(TerminalClipboard.Read(), Is.EqualTo("🤖 🔒"));
                Assert.That(field.value, Is.EqualTo("Bot "));
                yield return null;
                TextSelectionFixture.PrepareCaret(field);
                field.SelectRange(4, 4);
                Send(KeyCode.V);
                Assert.That(field.value, Is.EqualTo(Sample));
                yield return null;
                TextSelectionFixture.PrepareCaret(field);
                Assert.That(TextFieldSelection.ReadCaret(field), Is.EqualTo(Sample.Length));

                void Send(KeyCode code)
                {
                    using KeyDownEvent key = KeyDownEvent.GetPooled('\0', code, EventModifiers.Control);
                    key.target = input;
                    input.SendEvent(key);
                    Assert.That(key.isPropagationStopped, Is.True, $"The prompt must handle Ctrl+{code}.");
                }
            }
            finally
            {
                if (!TerminalClipboard.TryWrite(saved))
                {
                    GUIUtility.systemCopyBuffer = saved;
                }
                UnityEngine.Object.Destroy(custom);
            }
        }

        [UnityTest]
        public IEnumerator SymbolFontPreservesSupplementaryCharactersInTheLogSelection()
        {
            yield return VerifySelectableSymbols("Source_Code_Pro/static/SourceCodePro-Regular.ttf", "Bot ", "🤖 🔒", 0x1F916, 0x1F512);
        }

#if UNITY_6000_0_OR_NEWER
        [UnityTest]
        public IEnumerator ASymbolInTheTraceLeavesThePlainMessageGeneratorAlone()
        {
            yield return SpawnTerminalWithDocument();
            TerminalFontPack primary = LoadAsset<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
            TerminalFontPack custom = UnityEngine.Object.Instantiate(primary);
            try
            {
                custom._emojiFallback = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/B612_Mono/B612Mono-Regular.ttf");
                Assert.That(custom._emojiFallback != null, Is.True);
                SwapFontPackInInspector(custom);
                _terminal.SetState(TerminalState.OpenFull);
                yield return WaitForInputVisible("Open the terminal before logging the trace");
                Terminal.Buffer.Clear();
                const string message = "Weather error";
                const string stack = "  at Weather.Sun () (at Assets/☀.cs:1)";
                Terminal.Buffer.HandleLog(message, stack, TerminalLogType.Error);
                VisualElement content = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView").contentContainer;
                int frames = FrameBudget;
                VisualElement row = null;
                while (0 < frames-- && row == null)
                {
                    yield return null;
                    row = content.Q(className: "terminal-log-row--error");
                }
                Assert.That(row, Is.Not.Null);
                TextField field = row.Q<TextField>();
                field.Focus();
                frames = FrameBudget;
                while (0 < frames-- && !row.ClassListContains("terminal-log-row--expanded"))
                {
                    yield return null;
                }
                Assert.That(row.ClassListContains("terminal-log-row--expanded"), Is.True);
                Label trace = row.Q<Label>("TerminalLogTraceText");
                TextElement text = field.Q("unity-text-input").Q<TextElement>(className: "unity-text-element");
                Assert.That(field.value, Is.EqualTo(message));
                Assert.That(trace.text, Is.EqualTo(stack));
                Assert.That(text.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Null));
                Assert.That(field.style.unityFontDefinition.value.fontAsset == null, Is.True);
                Assert.That(trace.style.unityFontDefinition.value.fontAsset != null, Is.True);
                Assert.That(trace.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Undefined));
                Assert.That(trace.resolvedStyle.unityTextGenerator, Is.EqualTo(TextGeneratorType.Standard));

                SwapFontPackInInspector(primary);
                frames = FrameBudget;
                while (0 < frames-- && trace.style.unityTextGenerator.keyword != StyleKeyword.Null)
                {
                    yield return null;
                }
                Assert.That(trace.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Null));
                Assert.That(trace.style.unityFontDefinition.value.fontAsset == null, Is.True);
                Assert.That(text.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Null));
                Assert.That(trace.text, Is.EqualTo(stack));
            }
            finally
            {
                UnityEngine.Object.Destroy(custom);
            }
        }
#endif

        private IEnumerator VerifySelectableSymbols(string relativePath, string prefix, string expected, int firstCodePoint, int secondCodePoint)
        {
            yield return SpawnTerminalWithDocument();
            TerminalFontPack primary = LoadAsset<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
            TerminalFontPack custom = UnityEngine.Object.Instantiate(primary);
            try
            {
                Font symbols = AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/{relativePath}");
                Assert.That(symbols != null, Is.True);
                custom._emojiFallback = symbols;
                SwapFontPackInInspector(custom);
                _terminal.SetState(TerminalState.OpenFull);
                yield return WaitForInputVisible("The log must be visible");
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                VisualElement container = root.Q("TerminalContainer");
                Assert.That(container.style.unityFontDefinition.value.fontAsset == null, Is.True, "Plain text uses the original face");

                string sample = prefix + expected;
                Terminal.Buffer.Clear();
                Terminal.Log(sample);
                int frames = FrameBudget;
                VisualElement rows = root.Q<ScrollView>("LogScrollView").contentContainer;
                TextField field = rows.Q<TextField>();
                while (0 < frames-- && (field == null || field.style.unityFontDefinition.value.fontAsset == null))
                {
                    yield return null;
                    field = rows.Q<TextField>();
                }
                Assert.That(field, Is.Not.Null);
                Assert.That(container.style.unityFontDefinition.value.fontAsset == null, Is.True);
                UnityEngine.TextCore.Text.FontAsset face = field.style.unityFontDefinition.value.fontAsset;
                Assert.That(face != null, Is.True);
                Assert.That(face.sourceFontFile == primary.Fonts[0], Is.True);
                Assert.That(_terminal.CurrentFont == primary.Fonts[0], Is.True);
                UnityEngine.TextCore.Text.FontAsset spare = face.fallbackFontAssetTable[0];
                Assert.That(spare.sourceFontFile == symbols, Is.True);
                Assert.That(spare.HasCharacter(firstCodePoint), Is.True);
                Assert.That(spare.HasCharacter(secondCodePoint), Is.True);
                Assert.That(field.value, Is.EqualTo(sample));
#if UNITY_6000_0_OR_NEWER
                VisualElement prompt = _terminal._commandInputHighlight.NativeText;
                StyleEnum<TextGeneratorType> original = prompt.style.unityTextGenerator;
#endif
                _terminal._commandInput.value = expected;
                frames = FrameBudget;
                while (0 < frames-- && _terminal._commandInput.style.unityFontDefinition.value.fontAsset == null)
                {
                    yield return null;
                }
                Assert.That(_terminal._commandInput.style.unityFontDefinition.value.fontAsset, Is.SameAs(face));
#if UNITY_6000_0_OR_NEWER
                Assert.That(prompt.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Undefined));
                Assert.That(prompt.style.unityTextGenerator.value, Is.EqualTo(TextGeneratorType.Standard));
#endif
                _terminal._commandInput.value = "help";
                frames = FrameBudget;
                while (0 < frames-- && _terminal._commandInput.style.unityFontDefinition.value.fontAsset != null)
                {
                    yield return null;
                }
                Assert.That(_terminal._commandInput.style.unityFontDefinition.value.fontAsset == null, Is.True);
#if UNITY_6000_0_OR_NEWER
                Assert.That(prompt.style.unityTextGenerator, Is.EqualTo(original));
#endif
                Assert.That(field.style.unityFontDefinition.value.fontAsset, Is.SameAs(face));
                field.Q("unity-text-input").Focus();
                yield return null;
                TextSelectionFixture.PrepareCaret(field);
                string saved = GUIUtility.systemCopyBuffer;
                try
                {
                    field.SelectRange(prefix.Length, sample.Length);
                    Assert.That(field.cursorIndex, Is.EqualTo(prefix.Length));
                    Assert.That(field.selectIndex, Is.GreaterThan(field.cursorIndex));
                    AssertCopied(expected);
                    string last = char.ConvertFromUtf32(secondCodePoint);
#if UNITY_2022_2_OR_NEWER
                    int lastStart = field.selectIndex - 1;
#else
                    int lastStart = sample.Length - last.Length;
#endif
                    field.SelectRange(sample.Length, lastStart);
                    AssertCopied(last);
                    Assert.That(field.value, Is.EqualTo(sample));
                }
                finally
                {
                    if (!TerminalClipboard.TryWrite(saved))
                    {
                        GUIUtility.systemCopyBuffer = saved;
                    }
                }

                void AssertCopied(string wanted)
                {
                    using KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.C, EventModifiers.Control);
                    key.target = field;
                    field.SendEvent(key);
                    Assert.That(key.isPropagationStopped, "The log row must handle copy.");
                    Assert.That(TerminalClipboard.Read(), Is.EqualTo(wanted));
                }

#if UNITY_6000_0_OR_NEWER
                TextElement text = field.Q("unity-text-input").Q<TextElement>(className: "unity-text-element");
                Assert.That(text.resolvedStyle.unityTextGenerator, Is.EqualTo(TextGeneratorType.Standard));
#endif

                SwapFontPackInInspector(primary);
                frames = FrameBudget;
                while (0 < frames-- && field.style.unityFontDefinition.value.fontAsset != null)
                {
                    yield return null;
                }
                Assert.That(field.style.unityFontDefinition.value.fontAsset == null, Is.True, "A pack without a fallback restores platform behavior");
                Assert.That(field.value, Is.EqualTo(sample));
#if UNITY_6000_0_OR_NEWER
                Assert.That(text.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Null), "Restore the original generator with the font");
                yield return null;
                Assert.That(text.style.unityTextGenerator.keyword, Is.EqualTo(StyleKeyword.Null), "The next binding must leave the original generator in place");
#endif
            }
            finally
            {
                UnityEngine.Object.Destroy(custom);
            }
        }
#endif

        [UnityTest]
        public IEnumerator JetBrainsMonoPackAppliesBothFaces()
        {
            yield return VerifyShippedFontPack("JetBrains Mono", "JetBrainsMono-Regular", "JetBrainsMono-Bold");
        }

        [UnityTest]
        public IEnumerator IBMPlexSansPackAppliesAllThreeFaces()
        {
            yield return VerifyShippedFontPack("IBM Plex Sans", "IBMPlexSans-Regular", "IBMPlexSans-Medium", "IBMPlexSans-SemiBold");
        }

        /*
            A scene change unloads the owning component entirely (not just a
            disable): the shared session must survive with its buffer
            contents, sizes, filters, and manual registrations, logging
            must stay available while no terminal exists at all, and a
            terminal in the next scene reuses the session without reset.
         */
        [UnityTest]
        public IEnumerator SceneChangeWithoutResetPreservesSessionState()
        {
#if !UNITY_EDITOR
            Assert.Ignore("Terminal UI lifecycle coverage runs in the editor Play Mode suite.");
            yield break;
#endif
            Scene originalScene = SceneManager.GetActiveScene();
            List<Scene> createdScenes = new();
            try
            {
                Scene firstScene = CreateActiveScene(createdScenes, "DxCmdLifecycleKeepA");
                yield return SpawnTerminalInActiveScene(
                    "TerminalSceneKeep",
                    resetState: false,
                    logBufferSize: 128,
                    historyBufferSize: 64,
                    ignoredLogTypes: new[] { TerminalLogType.Warning },
                    disabledCommands: new[] { "help" }
                );

                Assert.IsTrue(Terminal.Shell.RunCommand("log"), "Sanity: the default 'log' command runs");
                Assert.IsTrue(
                    Terminal.Shell.AddCommand(
                        "scene-kept-cmd",
                        _ =>
                        {
                            Terminal.Log("scene kept ran");
                        },
                        minArgs: 0,
                        maxArgs: 0,
                        help: "test"
                    ),
                    "Sanity: the manual command registers"
                );

                CommandLog buffer = Terminal.Buffer;
                CommandHistory history = Terminal.History;
                CommandShell shell = Terminal.Shell;
                CommandAutoComplete autoComplete = Terminal.AutoComplete;

                Scene secondScene = CreateActiveScene(createdScenes, "DxCmdLifecycleKeepB");
                yield return UnloadScene(firstScene);

                Assert.That(TerminalUI.Instance == null, "The unloaded terminal hands Instance to no live peer");
                Assert.AreSame(buffer, Terminal.Buffer, "The buffer survives the scene change");
                Assert.AreSame(history, Terminal.History, "The history survives the scene change");
                Assert.AreSame(shell, Terminal.Shell, "The shell survives the scene change");
                Assert.AreSame(autoComplete, Terminal.AutoComplete, "The auto-complete survives the scene change");
                Assert.AreEqual(128, Terminal.Buffer.Capacity, "The buffer keeps its configured size with no terminal alive");
                Assert.AreEqual(64, Terminal.History.Capacity, "The history keeps its configured size with no terminal alive");
                Assert.IsTrue(Terminal.Buffer.IsIgnored(TerminalLogType.Warning), "The ignored log types survive the scene change");
                Assert.IsFalse(Terminal.Shell.RunCommand("help"), "The disabled-command filter survives the scene change");
                Assert.IsTrue(Terminal.Shell.RunCommand("scene-kept-cmd"), "Manual registrations survive the scene change");
                Assert.IsTrue(Terminal.Log("after-scene-change"), "Logging is available while no terminal visual tree exists");

                yield return SpawnTerminalInActiveScene(
                    "TerminalSceneRejoin",
                    resetState: false,
                    logBufferSize: 128,
                    historyBufferSize: 64,
                    ignoredLogTypes: new[] { TerminalLogType.Warning },
                    disabledCommands: new[] { "help" }
                );

                Assert.AreSame(buffer, Terminal.Buffer, "A terminal in the next scene reuses the session's buffer");
                Assert.AreSame(history, Terminal.History, "A terminal in the next scene reuses the session's history");
                Assert.AreSame(shell, Terminal.Shell, "A terminal in the next scene reuses the session's shell");
                Assert.AreSame(autoComplete, Terminal.AutoComplete, "A terminal in the next scene reuses the session's auto-complete");
                Assert.AreEqual(128, Terminal.Buffer.Capacity, "Reusing the buffer must not resize it");
                Assert.IsTrue(Terminal.Shell.RunCommand("scene-kept-cmd"), "Manual registrations survive into the next scene's terminal");
                bool carried = false;
                LogItem[] window = new LogItem[Terminal.Buffer.Capacity];
                int copied = Terminal.Buffer.CopyTo(window);
                for (int i = 0; i < copied; ++i)
                {
                    if (string.Equals(window[i].message, "after-scene-change", StringComparison.Ordinal))
                    {
                        carried = true;
                        break;
                    }
                }

                Assert.IsTrue(carried, "Buffer contents survive the scene change");
                Assert.AreSame(_terminal, TerminalUI.Instance, "The next scene's terminal owns Instance");
            }
            finally
            {
                RestoreScenes(originalScene, createdScenes);
            }
        }

        /*
            With resetStateOnInit, a scene change recreates the backends
            through the reset semantics: the previous scene's buffer
            contents and manual registrations are gone, the auto command
            set re-registers identically, and repeated scene changes do not
            drift.
         */
        [UnityTest]
        public IEnumerator SceneChangeWithResetRecreatesBackendsIdempotently()
        {
#if !UNITY_EDITOR
            Assert.Ignore("Terminal UI lifecycle coverage runs in the editor Play Mode suite.");
            yield break;
#endif
            Scene originalScene = SceneManager.GetActiveScene();
            List<Scene> createdScenes = new();
            try
            {
                Scene firstScene = CreateActiveScene(createdScenes, "DxCmdLifecycleResetA");
                yield return SpawnTerminalInActiveScene(
                    "TerminalSceneResetA",
                    resetState: true,
                    logBufferSize: 128,
                    historyBufferSize: 64,
                    ignoredLogTypes: null,
                    disabledCommands: null
                );

                Assert.IsTrue(Terminal.Shell.RunCommand("log"), "Sanity: 'log' runs");
                CommandShell shellA = Terminal.Shell;
                shellA.EnsureAutoCommandsRegistered();
                int commandCount = shellA.Commands.Count;
                Assert.AreNotEqual(0, commandCount, "Sanity: default commands register");
                Assert.IsTrue(
                    Terminal.Shell.AddCommand(
                        "scene-reset-cmd",
                        _ =>
                        {
                            Terminal.Log("scene reset ran");
                        },
                        minArgs: 0,
                        maxArgs: 0,
                        help: "test"
                    ),
                    "Sanity: the manual command registers"
                );
                CommandLog bufferA = Terminal.Buffer;

                Scene secondScene = CreateActiveScene(createdScenes, "DxCmdLifecycleResetB");
                yield return UnloadScene(firstScene);

                yield return SpawnTerminalInActiveScene(
                    "TerminalSceneResetB",
                    resetState: true,
                    logBufferSize: 128,
                    historyBufferSize: 64,
                    ignoredLogTypes: null,
                    disabledCommands: null
                );

                CommandShell shellB = Terminal.Shell;
                Assert.AreNotSame(shellA, shellB, "The reset recreates the shell");
                Assert.AreNotSame(bufferA, Terminal.Buffer, "The reset recreates the buffer");
                Assert.AreEqual(0, Terminal.Buffer.Count, "The reset wipes the previous scene's buffer contents");
                Assert.AreEqual(128, Terminal.Buffer.Capacity, "The recreated buffer uses the new terminal's configuration");
                Assert.IsFalse(Terminal.Shell.RunCommand("scene-reset-cmd"), "Manual registrations do not survive a reset scene change");
                shellB.EnsureAutoCommandsRegistered();
                Assert.AreEqual(commandCount, shellB.Commands.Count, "The recreated shell registers the same command set");
                Assert.IsTrue(shellB.RunCommand("help"), "The recreated shell runs commands");

                Scene thirdScene = CreateActiveScene(createdScenes, "DxCmdLifecycleResetC");
                yield return UnloadScene(secondScene);

                yield return SpawnTerminalInActiveScene(
                    "TerminalSceneResetC",
                    resetState: true,
                    logBufferSize: 128,
                    historyBufferSize: 64,
                    ignoredLogTypes: null,
                    disabledCommands: null
                );

                CommandShell shellC = Terminal.Shell;
                Assert.AreNotSame(shellB, shellC, "A second reset scene change recreates again");
                shellC.EnsureAutoCommandsRegistered();
                Assert.AreEqual(commandCount, shellC.Commands.Count, "Repeated reset scene changes do not drift the command set");
                Assert.IsTrue(shellC.RunCommand("help"), "Repeated reset scene changes stay functional");
            }
            finally
            {
                RestoreScenes(originalScene, createdScenes);
            }
        }

        /*
            The frame the close animation snaps to the closed target is the
            frame the final height (0) and the hidden input display are
            written; a gate evaluated after the snap would skip that write
            and freeze the surface at the last animated height (with a
            zero-duration close, at the full open height).
         */
        [UnityTest]
        public IEnumerator ClosingWritesFinalClosedHeights()
        {
            yield return SpawnTerminalWithDocument();

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Sanity: the terminal is open and laid out");

            _terminal.SetState(TerminalState.Closed);
            int frameBudget = 10;
            while (0 < frameBudget-- && !_terminal.IsClosed)
            {
                yield return null;
            }

            Assert.IsTrue(_terminal.IsClosed, "Sanity: the zero-duration close settles on the next frame");
            yield return null;

            Assert.AreEqual(0f, _terminal._uiDocument.rootVisualElement.resolvedStyle.height, "The closing frame must write the final closed height to the document root");
            Assert.AreEqual(
                DisplayStyle.None,
                _terminal._uiDocument.rootVisualElement.Q<VisualElement>("InputContainer").resolvedStyle.display,
                "The closing frame must hide the input container"
            );
        }

        /*
            The tree defers to the first open: a terminal that never opens
            pays no UI-construction cost, and the first open builds the full
            chrome (#241).
         */
        [UnityTest]
        public IEnumerator TreeDefersToTheFirstOpen()
        {
            yield return SpawnTerminalWithDocument();

            Assert.AreEqual(0, _terminal._uiDocument.rootVisualElement.childCount, "A closed terminal builds nothing" + DescribeExtraRootChild());

            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForInputVisible("Opening the terminal must build the visual tree");

            Assert.That(_terminal._uiDocument.rootVisualElement.Q("TerminalHeader") != null, "The first open builds the header");
        }

        [UnityTest]
        public IEnumerator TouchKeysFollowTheDocumentAfterAnInspectorSwap()
        {
            yield return SpawnTerminalWithDocument();
            _terminal.narrowWindowBreakpoint = 10000;
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Open the terminal before replacing its document");
            yield return null;
            yield return null;
            Rect viewport = new(0, 0, 390, 640);
            Rect keyboard = new(0, 0, 390, 240);
            _terminal.ResetWindowIdempotent(viewport, viewport, viewport.size, keyboard);
            VisualElement previous = _terminal._uiDocument.rootVisualElement.Q("TerminalTouchKeys");
            Assert.That(previous, Is.Not.Null);

            GameObject swapObject = new("TerminalTouchKeysSwapDocument");
            _spawnedSwapObjects.Add(swapObject);
            UIDocument replacement = swapObject.AddComponent<UIDocument>();
            replacement.panelSettings = _panelSettings;
            SwapDocumentInInspector(replacement);
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && replacement.rootVisualElement.Q<TextField>("CommandInput") == null)
            {
                yield return null;
            }
            yield return WaitForInputVisible("Wait for the replacement document to finish layout");
            yield return null;
            yield return null;
            _terminal.ResetWindowIdempotent(viewport, viewport, viewport.size, keyboard);
            VisualElement current = replacement.rootVisualElement.Q("TerminalTouchKeys");
            Assert.That(current, Is.Not.Null.And.Not.SameAs(previous));
            Assert.That(current.childCount, Is.EqualTo(4));
            Assert.That(current.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(previous.panel, Is.Null);
        }

        [UnityTest]
        public IEnumerator RunButtonFollowsTheDocumentAfterAnInspectorSwap()
        {
            yield return SpawnTerminalWithDocument();
            _terminal.showGUIButtons = true;
            _terminal.runButtonText = "Send";
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Open the terminal before replacing its document");
            _terminal._commandInput.value = "help";
            yield return null;
            yield return null;
            Button previous = _terminal._uiDocument.rootVisualElement.Q<Button>("RunCommandButton");
            Assert.That(previous, Is.Not.Null);

            GameObject swapObject = new("TerminalRunButtonSwapDocument");
            _spawnedSwapObjects.Add(swapObject);
            UIDocument replacement = swapObject.AddComponent<UIDocument>();
            replacement.panelSettings = _panelSettings;
            SwapDocumentInInspector(replacement);
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && replacement.rootVisualElement.Q<TextField>("CommandInput") == null)
            {
                yield return null;
            }

            TextField input = replacement.rootVisualElement.Q<TextField>("CommandInput");
            Assert.That(input, Is.Not.Null);
            input.value = "help h";
            yield return null;
            yield return null;
            Button current = replacement.rootVisualElement.Q<Button>("RunCommandButton");
            Assert.That(current, Is.Not.Null.And.Not.SameAs(previous));
            Assert.That(current.Q<Label>("TerminalControlText").text, Is.EqualTo("Send"));
            Assert.That(current.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        /*
            An out-of-band rebuild while closed (the editor change hook) can
            leave stale heights and a visible input; the idle gate owes one
            refresh pass after any build before it may skip.
         */
        [UnityTest]
        public IEnumerator OutOfBandRebuildClampsClosedTerminal()
        {
            yield return SpawnTerminalWithDocument();

            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Sanity: the terminal is open and laid out");
            _terminal._persistedFont = _terminal.CurrentFont;

            _terminal.SetState(TerminalState.Closed);
            int frameBudget = 10;
            while (0 < frameBudget-- && !_terminal.IsClosed)
            {
                yield return null;
            }

            Assert.IsTrue(_terminal.IsClosed, "Sanity: the terminal settles closed");

            /*
                Swap the tracked UIDocument through a second document and
                back: the change hook rebuilds while closed, with the idle
                gate active, so only the initial-refresh latch can clamp the
                stale tree back to the closed state. Each swap waits for the
                rebuilt command input first, so the clamp assertions observe
                the rebuilt tree and not the closed tree that was already
                there.
             */
            GameObject swapObject = new("TerminalRebuildSwapDocument");
            _spawnedSwapObjects.Add(swapObject);
            UIDocument swapDocument = swapObject.AddComponent<UIDocument>();
            swapDocument.panelSettings = _panelSettings;
            TextField previousInput = _terminal._commandInput;
            SwapDocumentInInspector(swapDocument);
            frameBudget = 600;
            while (0 < frameBudget-- && ReferenceEquals(_terminal._commandInput, previousInput))
            {
                yield return null;
            }

            Assert.That(
                ReferenceEquals(_terminal._commandInput?.panel?.visualTree, swapDocument.rootVisualElement?.panel?.visualTree),
                Is.True,
                "The closed rebuild lands in the swapped document"
            );

            VisualElement swapContainer = swapDocument.rootVisualElement.Q("TerminalContainer");
            Assert.That(swapContainer.Q<ScrollView>("LogScrollView"), Is.Not.Null, "A closed rebuild creates the log inside its new container");

            TextField swapInput = _terminal._commandInput;
            SwapDocumentInInspector(_terminalObject.GetComponent<UIDocument>());
            frameBudget = 600;
            while (0 < frameBudget-- && ReferenceEquals(_terminal._commandInput, swapInput))
            {
                yield return null;
            }

            Assert.That(ReferenceEquals(_terminal._commandInput, swapInput), Is.False, "The swap-back rebuilds the original document");
            while (
                0 < frameBudget--
                && (
                    _terminal._uiDocument.rootVisualElement.resolvedStyle.height != 0f
                    || _terminal._uiDocument.rootVisualElement.Q<VisualElement>("InputContainer").resolvedStyle.display != DisplayStyle.None
                )
            )
            {
                yield return null;
            }

            Assert.AreEqual(0f, _terminal._uiDocument.rootVisualElement.resolvedStyle.height, "The idle gate must clamp an out-of-band rebuild back to the closed height");
            Assert.AreEqual(
                DisplayStyle.None,
                _terminal._uiDocument.rootVisualElement.Q<VisualElement>("InputContainer").resolvedStyle.display,
                "The idle gate must hide the input after an out-of-band rebuild"
            );
        }

        /*
            An external SetState before the terminal's Awake (script
            execution order) cannot build yet: the document root does not
            exist on an inactive GameObject, so SetupUI fails with a benign
            logged error instead of throwing, and the next open builds and
            syncs normally.
         */
        [UnityTest]
        public IEnumerator SetStateBeforeAwakeBuildsSafely()
        {
#if !UNITY_EDITOR
            Assert.Ignore("Terminal UI lifecycle coverage runs in the editor Play Mode suite.");
            yield break;
#endif
            LogAssert.Expect(LogType.Error, "No UI root element assigned, cannot setup UI.");
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalSetStateBeforeAwake");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");

            /*
                Awake has not run on the inactive component and the document
                root does not exist yet; opening must not throw.
             */
            Assert.DoesNotThrow(
                () =>
                {
                    _terminal.SetState(TerminalState.OpenFull);
                },
                "Opening before Awake must not throw"
            );

            _terminalObject.SetActive(true);
            _terminal.SetState(TerminalState.OpenFull);

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The next open after activation builds and shows the input");
            Assert.AreEqual(DisplayStyle.Flex, _terminal._commandInput.resolvedStyle.display, "The terminal is usable after the pre-Awake open failed benignly");
        }

        /*
            A terminal destroyed while another live enabled terminal exists
            must hand TerminalUI.Instance to that peer: built-in commands
            resolve UI operations through the static Instance, and a stale
            null degrades them even though a working terminal remains.
         */
        [UnityTest]
        public IEnumerator DestroyingInstanceOwnerHandsInstanceBackToLivePeer()
        {
            yield return SpawnTerminalWithDocument();
            TerminalUI first = _terminal;

            GameObject peerObject = SpawnPeerTerminal("TerminalInstanceOwner");
            yield return new WaitUntil(() =>
            {
                return peerObject.GetComponent<StartTracker>().Started;
            });
            TerminalUI second = TerminalUI.Instance;
            Assert.AreNotSame(first, second, "Sanity: the second terminal claims the static Instance");

            UnityEngine.Object.Destroy(second.gameObject);
            int frameBudget = 10;
            while (0 < frameBudget-- && (TerminalUI.Instance == null || TerminalUI.Instance == second))
            {
                yield return null;
            }

            Assert.AreSame(first, TerminalUI.Instance, "Destroying the Instance owner must hand Instance to the live peer");
        }

        /*
            With two components forwarding Unity logs, disabling one must not
            strip the survivor's subscription: the delegate occurrence count
            matches the number of attached components, and OnDisable removes
            exactly one.
         */
        [UnityTest]
        public IEnumerator DisablingOneForwarderKeepsTheOtherSubscribed()
        {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalLogForwarderA");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = false;
            _terminal._logUnityMessages = true;
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);

            GameObject peerObject = new GameObject("TerminalLogForwarderB");
            peerObject.SetActive(false);
            TerminalUI peer = peerObject.AddComponent<TerminalUI>();
            peer.resetStateOnInit = false;
            peer._logUnityMessages = true;
            _spawnedObjects.Add(peerObject);
            StartTracker peerTracker = peerObject.AddComponent<StartTracker>();
            peerObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return peerTracker.Started;
            });

            peer.enabled = false;
            yield return null;

            Debug.Log("unity-forwarded");
            yield return null;

            bool forwarded = false;
            LogItem[] window = new LogItem[Terminal.Buffer.Capacity];
            int copied = Terminal.Buffer.CopyTo(window);
            for (int i = 0; i < copied; ++i)
            {
                if (string.Equals(window[i].message, "unity-forwarded", StringComparison.Ordinal))
                {
                    forwarded = true;
                    break;
                }
            }

            Assert.IsTrue(forwarded, "Disabling one log forwarder must keep the survivor subscribed");
        }

        /*
            Ownership follows the newest enabled claim: disabling the older
            terminal leaves Instance with the enabled peer, and re-enabling
            the older terminal reclaims Instance (editor property tracking
            gates on Instance, so a reclaimed terminal must re-own it).
         */
        [UnityTest]
        public IEnumerator ReenablingInstanceOwnerReclaimsInstanceFromDisabledPeer()
        {
            yield return SpawnTerminalWithDocument();
            TerminalUI first = _terminal;

            GameObject peerObject = SpawnPeerTerminal("TerminalInstanceReclaim");
            yield return new WaitUntil(() =>
            {
                return peerObject.GetComponent<StartTracker>().Started;
            });
            TerminalUI peer = peerObject.GetComponent<TerminalUI>();
            Assert.AreSame(peer, TerminalUI.Instance, "Sanity: the newer enabled terminal owns Instance");

            first.enabled = false;
            yield return null;
            Assert.AreSame(peer, TerminalUI.Instance, "Disabling the older terminal leaves Instance with the enabled peer");

            first.enabled = true;
            yield return null;
            Assert.AreSame(first, TerminalUI.Instance, "Re-enabling the older terminal must reclaim Instance");
        }

        /*
            Session configuration ownership follows the last enabled
            component; disabling that component must restore the newest
            remaining enabled component's configuration, not leave its own
            applied to the shared session.
         */
        [UnityTest]
        public IEnumerator DisablingConfigOwnerRestoresPeerConfig()
        {
            yield return SpawnTerminalWithDocument();
            TerminalUI first = _terminal;

            GameObject peerObject = SpawnPeerTerminal("TerminalConfigOwner", logBufferSize: 32);
            yield return new WaitUntil(() =>
            {
                return peerObject.GetComponent<StartTracker>().Started;
            });

            CommandLog buffer = Terminal.Buffer;
            Assert.AreEqual(32, buffer.Capacity, "Sanity: the second component's configuration wins while it is enabled");

            peerObject.GetComponent<TerminalUI>().enabled = false;
            yield return null;

            Assert.AreSame(buffer, Terminal.Buffer, "Restoring the peer configuration must reuse the shared buffer instance");
            Assert.AreEqual(first._logBufferSize, Terminal.Buffer.Capacity, "Disabling the config owner must restore the remaining enabled " + "component's configuration");
            Assert.AreSame(first, TerminalUI.Instance, "Disabling the owner must hand Instance to the remaining enabled terminal");
        }

        /*
            Disable/enable cycles without resetStateOnInit must preserve the
            shared session: the same backend instances, manual registrations,
            buffer contents, history, and configured filters survive.
         */
        [UnityTest]
        public IEnumerator ReenableWithoutResetPreservesSessionState()
        {
            yield return SpawnTerminalWithDocument(resetState: false);

            Assert.IsTrue(Terminal.Shell.RunCommand("log"), "Sanity: the default 'log' command runs");
            Assert.IsTrue(
                Terminal.Shell.AddCommand(
                    "session-preserved-cmd",
                    _ =>
                    {
                        Terminal.Log("preserved ran");
                    },
                    minArgs: 0,
                    maxArgs: 0,
                    help: "test"
                ),
                "Sanity: the manual command registers"
            );
            CommandLog buffer = Terminal.Buffer;
            CommandHistory history = Terminal.History;
            CommandShell shell = Terminal.Shell;
            CommandAutoComplete autoComplete = Terminal.AutoComplete;
            int bufferCountBefore = buffer.Count;
            string[] historyBefore = history.GetHistory(onlySuccess: true, onlyErrorFree: true).ToArray();
            Assert.IsNotEmpty(historyBefore, "Sanity: 'log' created a history entry");

            _terminal.enabled = false;
            yield return null;
            _terminal.enabled = true;
            yield return null;

            Assert.AreSame(shell, Terminal.Shell, "The shell is reused without reset");
            Assert.AreSame(buffer, Terminal.Buffer, "The buffer is reused without reset");
            Assert.AreSame(history, Terminal.History, "The history is reused without reset");
            Assert.AreSame(autoComplete, Terminal.AutoComplete, "The auto-complete is reused without reset");
            Assert.AreEqual(bufferCountBefore, buffer.Count, "Buffer contents survive the disable/enable cycle");
            Assert.IsTrue(Terminal.Shell.RunCommand("session-preserved-cmd"), "Manual registrations survive the disable/enable cycle");
            Assert.AreEqual(bufferCountBefore + 1, buffer.Count, "The manual command's output lands in the preserved buffer");
            string[] historyAfter = history.GetHistory(onlySuccess: true, onlyErrorFree: true).ToArray();
            Assert.AreEqual(historyBefore.Length + 1, historyAfter.Length, "History entries survive the disable/enable cycle");
            Assert.AreEqual(historyBefore[0], historyAfter[0], "The oldest history entry is preserved in order");
        }

        /*
            With resetStateOnInit, every re-enable cycle recreates the
            backends and reapplies the same configuration: repeated cycles
            must be idempotent (identical command set, no error
            accumulation).
         */
        [UnityTest]
        public IEnumerator ReenableWithResetRecreatesIdempotently()
        {
            yield return SpawnTerminalWithDocument();

            CommandLog buffer1 = Terminal.Buffer;
            CommandShell shell1 = Terminal.Shell;
            shell1.EnsureAutoCommandsRegistered();
            int commandCount1 = shell1.Commands.Count;
            Assert.AreNotEqual(0, commandCount1, "Sanity: default commands register");

            _terminal.enabled = false;
            yield return null;
            _terminal.enabled = true;
            yield return null;

            CommandLog buffer2 = Terminal.Buffer;
            CommandShell shell2 = Terminal.Shell;
            Assert.AreNotSame(buffer1, buffer2, "Reset recreates the buffer");
            Assert.AreNotSame(shell1, shell2, "Reset recreates the shell");
            shell2.EnsureAutoCommandsRegistered();
            Assert.AreEqual(commandCount1, shell2.Commands.Count, "The recreated shell registers the same command set");
            Assert.IsTrue(shell2.RunCommand("help"), "The recreated shell runs commands");

            _terminal.enabled = false;
            yield return null;
            _terminal.enabled = true;
            yield return null;

            CommandShell shell3 = Terminal.Shell;
            Assert.AreNotSame(shell2, shell3, "A second reset cycle recreates the shell again");
            shell3.EnsureAutoCommandsRegistered();
            Assert.AreEqual(commandCount1, shell3.Commands.Count, "Repeated reset cycles stay idempotent: the command set does not drift");
            Assert.IsTrue(shell3.RunCommand("help"), "Repeated reset cycles keep the shell functional");
        }

        /*
            A terminal whose configuration ignores every discovered command
            stays functional: no commands register, runs fail cleanly, and
            logging and completion keep working.
         */
        [UnityTest]
        public IEnumerator IgnoringEveryCommandKeepsTerminalFunctional()
        {
            List<string> allCommands = CommandShell
                .RegisteredCommands.Value.Select(tuple =>
                {
                    return tuple.attribute.Name;
                })
                .ToList();
            Assert.IsNotEmpty(allCommands, "Sanity: at least one command is discovered");

            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalAllIgnored");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal.ignoreDefaultCommands = true;
            _terminal._disabledCommands = new List<string>(allCommands);
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });

            Terminal.Shell.EnsureAutoCommandsRegistered();
            Assert.IsEmpty(Terminal.Shell.Commands, "Ignoring every discovered command must leave no commands registered");
            Assert.IsFalse(Terminal.Shell.RunCommand("help"), "A shell with no commands must fail runs cleanly");
            Assert.IsTrue(Terminal.Log("still-logging"), "Logging keeps working with no commands registered");
            Assert.AreEqual(1, Terminal.Buffer.Count, "The logged message landed in the buffer");
            List<string> completions = new();
            Terminal.AutoComplete.Complete("he", completions);
            Assert.IsEmpty(completions, "Completion must return nothing when no commands are registered");
        }

        /*
            Logging between OnEnable and Start lands in the session the
            enable created. With resetStateOnInit, Start's forced refresh
            wipes it; without reset, it survives. Both outcomes are the
            documented reset semantics.
         */
        [UnityTest]
        public IEnumerator LoggingBeforeStartSurvivesWithoutReset()
        {
            yield return LogBeforeStartAndAwaitStart(resetStateOnInit: false);

            /*
                Content-based assert: the buffer is shared and capacity-capped
                (ring wrap keeps Count at Capacity), so absolute or
                baseline-relative counts are suite-order sensitive. Nothing
                logs between the pre-Start write and Start, so the entry is
                the newest one.
             */
            Assert.IsTrue(Terminal.Buffer.TryGetLast(out LogItem newest), "Sanity: the pre-Start log exists");
            Assert.AreEqual("before-start", newest.message, "A pre-Start log survives Start when resetStateOnInit is off");
        }

        [UnityTest]
        public IEnumerator LoggingBeforeStartIsWipedByForcedReset()
        {
            yield return LogBeforeStartAndAwaitStart(resetStateOnInit: true);
            Assert.AreEqual(0, Terminal.Buffer.Count, "Start's forced reset wipes a pre-Start log when resetStateOnInit is set");
        }

        /*
            The play-session reset clears every piece of state a previous
            Play Mode session leaves behind (stale static references, the
            shared session's backends, a leaked log callback) and stays
            idempotent on repeat; the next Apply recreates the session.
            Restores the saved backends so later suites keep their session.
         */
        [Test]
        public void PlaySessionResetClearsStaleStaticStateAndIsIdempotent()
        {
            /*
                Seed the shared session so the test is order-independent: a
                fresh domain running only this fixture starts with no
                backends at all.
             */
            if (Terminal.Buffer == null)
            {
                TerminalSession.Current.Apply(new TerminalSession.Config(64, 64, null, null, false), force: false);
            }

            CommandLog originalBuffer = Terminal.Buffer;
            CommandHistory originalHistory = Terminal.History;
            CommandShell originalShell = Terminal.Shell;
            CommandAutoComplete originalAutoComplete = Terminal.AutoComplete;
            GameObject paletteObject = null;
            try
            {
                Assert.That(originalBuffer != null, "Sanity: the shared session has backends before the reset");

                /*
                    Seed the state a game leaves in one session: a live
                    palette (the static Instance and the registry point at
                    it) and a registered parser plus a delimiter edit (#224).
                    The palette sits on its own object so the teardown
                    destroys it even on a failed assert.
                 */
                Assert.IsTrue(
                    CommandArg.RegisterParser<int>(
                        (string input, out int parsed) =>
                        {
                            parsed = 0;
                            return true;
                        }
                    ),
                    "Sanity: the parser registered"
                );
                CommandArg.Delimiters.Add('x');
                paletteObject = new GameObject("PlaySessionResetPalette");
                paletteObject.AddComponent<CommandPaletteUI>();
                Assert.AreSame(paletteObject.GetComponent<CommandPaletteUI>(), CommandPaletteUI.Instance, "Sanity: the spawned palette owns the static instance");

                TerminalUI.ResetForNextPlaySession();
                Assert.That(TerminalUI.Instance == null, "The play-session reset must clear the stale static Instance");
                Assert.That(CommandPaletteUI.Instance == null, "The play-session reset must clear the palette's static instance");
                Assert.IsEmpty(LivePalettes(), "The play-session reset must clear the live-palette registry");
                Assert.IsFalse(CommandArg.TryGetParser(out CommandArgParser<int> _), "The play-session reset must drop registered parsers");
                CollectionAssert.AreEquivalent(new[] { ',', ';', ':', '_', '/', '\\' }, CommandArg.Delimiters, "The play-session reset must restore the default delimiters");
                Assert.That(Terminal.Buffer != null, "The play-session reset must bootstrap a fresh buffer");
                Assert.That(Terminal.History != null, "The play-session reset must bootstrap a fresh history");
                Assert.That(Terminal.Shell != null, "The play-session reset must bootstrap a fresh shell");
                Assert.That(Terminal.AutoComplete != null, "The play-session reset must bootstrap a fresh auto-complete");
                Assert.AreNotSame(originalBuffer, Terminal.Buffer, "The play-session reset must replace the previous buffer");
                Assert.AreNotSame(originalHistory, Terminal.History, "The play-session reset must replace the previous history");
                Assert.AreNotSame(originalShell, Terminal.Shell, "The play-session reset must replace the previous shell");
                Assert.AreNotSame(originalAutoComplete, Terminal.AutoComplete, "The play-session reset must replace the previous auto-complete");
                Assert.IsFalse(Terminal.Shell.AutoCommandsRegistered, "Play-session bootstrap must keep auto-command discovery deferred");

                CommandShell firstBootstrappedShell = Terminal.Shell;
                TerminalUI.ResetForNextPlaySession();
                Assert.That(Terminal.Buffer != null, "A repeated play-session reset keeps the session bootstrapped");
                Assert.AreNotSame(firstBootstrappedShell, Terminal.Shell, "A repeated play-session reset replaces the previous shell");
                Assert.IsFalse(Terminal.Shell.AutoCommandsRegistered, "A repeated play-session reset keeps discovery deferred");
                Assert.IsEmpty(LivePalettes(), "A repeated play-session reset leaves the palette registry empty");

                CommandShell bootstrappedShell = Terminal.Shell;
                TerminalSession.Current.Apply(new TerminalSession.Config(64, 64, null, null, false), force: false);
                Assert.AreSame(bootstrappedShell, Terminal.Shell, "A non-forced Apply must reuse the bootstrapped shell");
                Assert.AreEqual(64, Terminal.Buffer.Capacity, "A non-forced Apply must resize the bootstrapped buffer");
            }
            finally
            {
                if (paletteObject != null)
                {
                    UnityEngine.Object.Destroy(paletteObject);
                }

                Terminal.Buffer = originalBuffer;
                Terminal.History = originalHistory;
                Terminal.Shell = originalShell;
                Terminal.AutoComplete = originalAutoComplete;
                CommandArg.ResetForNextPlaySession();
            }
        }

        [Test]
        public void CommandBehaviourRegistersInOnEnableWithoutTerminalUIAndDisposesOnDisable()
        {
            CommandLog originalBuffer = Terminal.Buffer;
            CommandHistory originalHistory = Terminal.History;
            CommandShell originalShell = Terminal.Shell;
            CommandAutoComplete originalAutoComplete = Terminal.AutoComplete;
            GameObject behaviourObject = null;
            try
            {
                TerminalUI.ResetForNextPlaySession();
                Assert.That(TerminalUI.Instance == null, "Sanity: no TerminalUI exists in this scene");
                Assert.That(Terminal.Shell != null, "Play-session bootstrap must provide a live shell before any TerminalUI");

                behaviourObject = new GameObject("TerminalCommandBehaviourProbe");
                SampleBehaviourProbe behaviour = behaviourObject.AddComponent<SampleBehaviourProbe>();

                Assert.IsTrue(behaviour.SawNonNullShellInAwake, "Terminal.Shell must be non-null in Play Mode Awake");
                Assert.IsFalse(behaviour.SawAutoCommandsRegisteredInAwake, "Auto-command discovery must remain deferred in Awake");
                Assert.IsTrue(Terminal.Shell.Commands.ContainsKey(SampleBehaviourProbe.CommandName), "OnEnable must register the behaviour's command");
                Assert.IsTrue(Terminal.Shell.RunCommand(SampleBehaviourProbe.CommandName), "Registered behaviour command must execute");
                Assert.AreEqual(1, behaviour.Invocations);

                CommandShell previousShell = Terminal.Shell;
                TerminalSession.Current.Apply(TerminalSession.Config.Default, force: true);
                Assert.AreNotSame(previousShell, Terminal.Shell, "Sanity: forced Apply replaces the shell");
                Assert.IsTrue(Terminal.Shell.Commands.ContainsKey(SampleBehaviourProbe.CommandName), "Enabled behaviour must re-register when the shell is replaced");
                Assert.IsTrue(Terminal.Shell.RunCommand(SampleBehaviourProbe.CommandName), "Re-registered behaviour command must execute");
                Assert.AreEqual(2, behaviour.Invocations);

                behaviour.enabled = false;
                Assert.IsFalse(Terminal.Shell.Commands.ContainsKey(SampleBehaviourProbe.CommandName), "OnDisable must dispose the behaviour's registration handle");
            }
            finally
            {
                if (behaviourObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(behaviourObject);
                }

                Terminal.Buffer = originalBuffer;
                Terminal.History = originalHistory;
                Terminal.Shell = originalShell;
                Terminal.AutoComplete = originalAutoComplete;
                CommandArg.ResetForNextPlaySession();
            }
        }

        [UnityTest]
        public IEnumerator CommandBehaviourSurvivesTerminalUIStartWithResetStateOnInit()
        {
            GameObject behaviourObject = new("BehaviourBeforeResetTerminal");
            _spawnedObjects.Add(behaviourObject);
            SampleBehaviourProbe behaviour = behaviourObject.AddComponent<SampleBehaviourProbe>();

            yield return SpawnTerminalWithDocument(resetState: true);

            Assert.IsTrue(Terminal.Shell.Commands.ContainsKey(SampleBehaviourProbe.CommandName), "Enabled behaviour command must survive TerminalUI.Start with resetStateOnInit");
            Assert.IsTrue(Terminal.Shell.RunCommand(SampleBehaviourProbe.CommandName), "Behaviour command must execute after TerminalUI.Start");
            Assert.AreEqual(1, behaviour.Invocations);
        }

        [Test]
        public void PaletteOnlySceneAppliesSettingsAssetOverBootstrappedSession()
        {
            CommandLog originalBuffer = Terminal.Buffer;
            CommandHistory originalHistory = Terminal.History;
            CommandShell originalShell = Terminal.Shell;
            CommandAutoComplete originalAutoComplete = Terminal.AutoComplete;
            TerminalSettings firstSettings = null;
            TerminalSettings secondSettings = null;
            GameObject firstPaletteObject = null;
            GameObject secondPaletteObject = null;
            try
            {
                TerminalUI.ResetForNextPlaySession();
                Assert.IsFalse(TerminalSession.Current.HasComponentConfiguration, "Play-session bootstrap must leave component configuration unset");

                firstSettings = ScriptableObject.CreateInstance<TerminalSettings>();
                firstSettings.logBufferSize = 37;
                firstSettings.ignoredLogTypes = new List<TerminalLogType> { TerminalLogType.Warning };

                firstPaletteObject = new GameObject("PaletteOnlyFirst");
                firstPaletteObject.SetActive(false);
                CommandPaletteUI firstPalette = firstPaletteObject.AddComponent<CommandPaletteUI>();
                firstPalette._settings = firstSettings;
                firstPaletteObject.SetActive(true);

                Assert.IsTrue(TerminalSession.Current.HasComponentConfiguration, "First palette must apply its settings over provisional bootstrap");
                Assert.AreEqual(37, Terminal.Buffer.Capacity, "First palette settings logBufferSize must take effect");
                Assert.IsFalse(Terminal.Log(TerminalLogType.Warning, "dropped"), "First palette settings ignoredLogTypes must take effect");

                secondSettings = ScriptableObject.CreateInstance<TerminalSettings>();
                secondSettings.logBufferSize = 99;
                secondPaletteObject = new GameObject("PaletteOnlySecond");
                secondPaletteObject.SetActive(false);
                CommandPaletteUI secondPalette = secondPaletteObject.AddComponent<CommandPaletteUI>();
                secondPalette._settings = secondSettings;
                secondPaletteObject.SetActive(true);

                Assert.AreEqual(37, Terminal.Buffer.Capacity, "A second palette must not override the first palette's configuration");
            }
            finally
            {
                if (secondPaletteObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(secondPaletteObject);
                }

                if (firstPaletteObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(firstPaletteObject);
                }

                if (secondSettings != null)
                {
                    UnityEngine.Object.DestroyImmediate(secondSettings);
                }

                if (firstSettings != null)
                {
                    UnityEngine.Object.DestroyImmediate(firstSettings);
                }

                Terminal.Buffer = originalBuffer;
                Terminal.History = originalHistory;
                Terminal.Shell = originalShell;
                Terminal.AutoComplete = originalAutoComplete;
                CommandArg.ResetForNextPlaySession();
            }
        }

        private IEnumerator LogBeforeStartAndAwaitStart(bool resetStateOnInit)
        {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalEarlyLog");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = resetStateOnInit;
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);

            /*
                Awake and OnEnable ran during SetActive; Start has not run
                yet, so this is a pre-Start log.
             */
            Assert.IsTrue(Terminal.Log(TerminalLogType.Message, "before-start"), "The backends created during OnEnable accept an early log");

            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
        }

        private IEnumerator SpawnTerminalInActiveScene(
            string name,
            bool resetState,
            int logBufferSize,
            int historyBufferSize,
            IReadOnlyList<TerminalLogType> ignoredLogTypes,
            IReadOnlyList<string> disabledCommands
        )
        {
#if !UNITY_EDITOR
            Assert.Ignore("Terminal UI lifecycle coverage runs in the editor Play Mode suite.");
            yield break;
#else
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject(name);
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = resetState;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal._logBufferSize = logBufferSize;
            _terminal._historyBufferSize = historyBufferSize;
            _terminal._ignoredLogTypes = new List<TerminalLogType>(ignoredLogTypes ?? Array.Empty<TerminalLogType>());
            _terminal._disabledCommands = new List<string>(disabledCommands ?? Array.Empty<string>());
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
#endif
        }

        private GameObject SpawnPeerTerminal(string name, int logBufferSize = 256)
        {
            GameObject peerObject = new(name, typeof(StartTracker), typeof(TerminalUI));
            TerminalUI peer = peerObject.GetComponent<TerminalUI>();
            peer.resetStateOnInit = false;
            peer._logBufferSize = logBufferSize;
            _spawnedObjects.Add(peerObject);
            return peerObject;
        }

        private IEnumerator WaitForInputVisible(string message)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, $"{message}: the command input must exist");
            Assert.AreEqual(DisplayStyle.Flex, _terminal._commandInput.resolvedStyle.display, message);
        }

        private void SwapDocumentInInspector(UIDocument document)
        {
            SerializedObject serializedObject = new(_terminal);
            serializedObject.FindProperty(nameof(TerminalUI._uiDocument)).objectReferenceValue = document;
            serializedObject.ApplyModifiedProperties();
        }

        private IEnumerator VerifyShippedFontPack(string packName, params string[] faceNames)
        {
#if UNITY_EDITOR
            string packPath = $"Packs/Fonts/{packName}.asset";
            string packGuid = AssetDatabase.AssetPathToGUID($"{PackageRoot}/{packPath}");
            string[] packGuids = AssetDatabase.FindAssets($"t:{nameof(TerminalFontPack)}", new[] { $"{PackageRoot}/Packs/Fonts" });
            Assert.That(packGuids, Does.Contain(packGuid), $"Unity must discover the {packName} pack");

            TerminalFontPack pack = LoadAsset<TerminalFontPack>(packPath);
            Assert.That(pack != null, $"{packName} must import as a font pack");
            Assert.AreEqual(packName, pack.name);
            Assert.AreEqual(faceNames.Length, pack.Fonts.Count);

            yield return SpawnTerminalWithDocument();
            SwapFontPackInInspector(pack);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForInputVisible("Opening the terminal must build the visual tree");

            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Font regular = pack.Fonts[0];
            Assert.That(regular != null, $"{packName} must reference its Regular face");
            Assert.AreEqual(regular, _terminal.CurrentFont, $"{packName} must default to Regular");
            Assert.AreEqual(regular, root.style.unityFontDefinition.value.font);

            for (int i = 0; i < faceNames.Length; ++i)
            {
                Font face = pack.Fonts[i];
                Assert.That(face != null, $"{packName} must reference {faceNames[i]}");
                Assert.AreEqual(faceNames[i], face.name);
                Assert.That(face.HasCharacter('A'), $"{face.name} must provide terminal glyphs");

                _terminal.SetFont(face);
                Assert.AreEqual(face, _terminal.CurrentFont);
                Assert.AreEqual(face, root.style.unityFontDefinition.value.font);
            }
#else
            Assert.Ignore("Shipped font pack discovery requires the Unity Editor.");
            yield break;
#endif
        }

        private void SwapFontPackInInspector(TerminalFontPack pack)
        {
            SerializedObject serializedObject = new(_terminal);
            serializedObject.FindProperty(nameof(TerminalUI._fontPack)).objectReferenceValue = pack;
            serializedObject.ApplyModifiedProperties();
        }

        private IEnumerator SpawnTerminalWithDocument(bool resetState = true)
        {
#if !UNITY_EDITOR
            Assert.Ignore("Terminal UI lifecycle coverage runs in the editor Play Mode suite.");
            yield break;
#endif
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalUILifecycle");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = resetState;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
        }

        private string DescribeExtraRootChild()
        {
            /*
                The first extra child's element identity turns a bare count
                failure into a named suspect; with the expected count the
                description is empty.
             */
            int count = _terminal._uiDocument.rootVisualElement.childCount;
            if (count == 0)
            {
                return string.Empty;
            }

            VisualElement extra = _terminal._uiDocument.rootVisualElement[0];
            return $" (first child: '{extra.name}' [{extra.GetType().Name}])";
        }

        private sealed class SampleBehaviourProbe : TerminalCommandBehaviour
        {
            public const string CommandName = "probe-behaviour-cmd";

            public bool SawNonNullShellInAwake { get; private set; }

            public bool SawAutoCommandsRegisteredInAwake { get; private set; }

            public int Invocations { get; private set; }

            protected override void RegisterCommands()
            {
                Register(
                    CommandBuilder
                        .Create(CommandName, "Probe command")
                        .Handler(
                            (CommandExecutionContext context, CommandArguments arguments) =>
                            {
                                ++Invocations;
                            }
                        )
                );
            }

            private void Awake()
            {
                CommandShell shell = Terminal.Shell;
                SawNonNullShellInAwake = shell != null;
                SawAutoCommandsRegisteredInAwake = shell != null && shell.AutoCommandsRegistered;
            }
        }
    }
}
