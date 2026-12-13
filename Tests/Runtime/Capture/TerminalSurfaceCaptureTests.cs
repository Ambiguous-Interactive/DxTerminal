namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using Backend;
    using Components;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;
    using Stopwatch = System.Diagnostics.Stopwatch;

    /*
        T04 fixture captures of the real package surfaces (terminal small and
        full states, completion hints, the command palette, the closed state)
        plus the blank negative control that proves the bounds can fail - the
        closed-state capture shares that expected-incomplete contract - and
        the light and dark theme surfaces, and the UI Toolkit inspector surfaces
        of the package's custom editors. Each capture writes a PNG and a
        manifest under .artifacts/t4/ and asserts the pixel bounds; teardown
        asserts zero RenderTexture leaks. Requires a graphics device, so a
        -nographics editor skips the suite.

        Scenarios open the terminal in the small state wherever possible:
        the host game view's zoom and Retina backing decide how many panel
        points one capture pixel gets, and small-state layouts stay inside
        the capture frame at every stretch factor (the full-state capture is
        kept for its log/error surface; golden baselines that pin the game
        view exactly arrive with T11).
     */
    public sealed class TerminalSurfaceCaptureTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const string ThemePackPath = "Packs/Themes/Medium.asset";
        private const string ClassicThemePackPath = "Packs/Themes/ClassicThemes.asset";
        private const string DxThemePackPath = "Packs/Themes/Dx.asset";
        private const string FontPackPath = "Packs/Fonts/Medium.asset";
        private const string TargetFontPackPath = "Packs/Fonts/JetBrains Mono.asset";
        private const string LightThemeName = "light";
        private const string DarkThemeName = "dark";
        private const string DraculaThemeName = "dracula";

        /*
            Readiness-poll headroom, not a fixed expectation: panels under
            editor throttling need more frames to land layout, caret state,
            and completion refreshes. Polls exit the frame they succeed.
         */
        private const int FrameBudget = 600;
        private const int SettleFrames = 3;

        /*
            The first-interaction gate measures renders, not frames: the panel
            renders on demand, so the fixture drives exactly one Repaint+Render
            pass per read and the surface must be complete in that pass.
         */
        private const int FirstRenderPasses = 1;

        /*
            The palette caret freeze must outlast the native UITK blink
            interval (~0.5 s) so the repeat capture cannot land inside the
            same blink phase as the first; wall-clock, not frames, because
            an uncapped editor frame rate would make a frame count vacuous.
         */
        private const float BlinkSettleSeconds = 0.7f;

        /* A navigation submit holds :active for 100 ms (Clickable.SimulateSingleClick); capture the resting state after it clears. */
        private const float SimulatedClickSeconds = 0.3f;

        /*
            Rasterization-noise budget for the invariance compares: two forced
            renders of one frozen surface measured at most a 2/255 per-channel
            drift on 8 of ~634k pixels (the palette divider's anti-aliased
            edge on the D3D12 host), while a caret ghost or any layout shift
            moves pixels by tens of levels. 8/255 keeps several times the
            observed wobble's margin and stays far under the smallest real
            change the proofs exist to catch.
         */
        private const int MaxInvarianceChannelDelta = 8;

        /*
            A Gamma host writes a role color exactly; a Linear host converts
            it on the way into the target and can move a dark channel by a
            level or two. The selection fill under a short query covers far
            more pixels than the minimum.
         */
        private const int SelectionChannelDelta = 8;
        private const int MinimumSelectionPixels = 100;

        /*
            Keep in sync with T4_DEFAULT_SCENARIOS in
            tooling~/scripts/t11/scenarios.mjs (re-exported by unity-mcp.mjs),
            which fails t4:capture when any of these manifests is missing.
         */
        private const string LightScenarioName = "CapturesLightThemeSurface";
        private const string DarkScenarioName = "CapturesDarkThemeSurface";

        private const string CompletionQuery = "capture-a";
        private const int ArgumentCaptureWidth = 960;
        private const int ArgumentCaptureHeight = 480;
        private const string LongNameQuery = "capture-long-command";
        private const string PaletteQuery = "capture";
        private const string PaletteEmptyQuery = "zzz-matches-nothing";
        private const string SecondRowQuery = "c";
        private const string UnknownWordQuery = "captur3";
        private const string TargetInputLine = "spawn goblin ";
        private const int TargetCaptureWidth = 1280;
        private const int TargetCaptureHeight = 720;
        private const string BaselineEcho = "heal 30";
        private const string BaselineMessage = "Scene loaded in 412 ms";
        private const int BaselineTolerancePixels = 1;
        private const int InkChannelFloor = 32;
        private const int InkCoveragePercent = 40;
        private const string LongHelpCommandName = "capture-described";
        private const string PaletteLongHelpQuery = LongHelpCommandName;
        private const int ScrollLineCount = 40;

        /*
            Env-variant capture environments (T11): deliberate extensions of
            the pinned host - a narrow screen, a wide screen that exercises
            the palette window width clamp and the help label's first-line
            wrap point, a 2x panel scale (Retina-style pixel density over the
            pinned point layout, 794x978 = 2x 397x489), a representative
            alternate font pack, a tall phone-shaped screen, and a
            mid-session viewport resize. Resolution and scale derive the
            environment key; theme and font ride per-scenario in each entry's
            provenance, so a font change fails provenance in place instead of
            minting a new environment.
         */
        private const string AltFontPackPath = "Packs/Fonts/Large.asset";
        private const float VariantPanelScale = 2f;
        private const int NarrowCaptureWidth = 300;
        private const int NarrowCaptureHeight = 489;
        private const int WideCaptureWidth = 640;
        private const int WideCaptureHeight = 360;
        private const int ScaleTwoCaptureWidth = 794;
        private const int ScaleTwoCaptureHeight = 978;
        private const int TallCaptureWidth = 397;
        private const int TallCaptureHeight = 852;
        private const int ResizedCaptureWidth = 560;
        private const int ResizedCaptureHeight = 489;
        private const int PinnedCaptureWidth = 397;
        private const int PinnedCaptureHeight = 489;
        private const string WrappedLine =
            "capture-wrap long line that must wrap across several visual rows: "
            + "0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ the quick brown fox jumps over the lazy dog "
            + "and keeps going so the log view has to break it into multiple rendered rows";
        private const string LongHelpLine =
            LongHelpCommandName
            + " help: a deliberately long description that must wrap across several rendered "
            + "rows inside the palette result list, exercising row growth, help-label wrapping, "
            + "and the scrolled result layout without truncation or clipping at the pinned host "
            + "resolution";

        private static readonly string[] CaptureCommandNames = { "capture-alpha", "capture-bravo" };

        private static readonly string[] LongNameCommands =
        {
            "capture-long-command-name-alpha-with-many-readable-segments",
            "capture-long-command-name-bravo-with-many-readable-segments",
            "capture-long-command-name-charlie-with-many-readable-segments",
        };

        private PanelSettings _panelSettings;
        private GameObject _surfaceObject;
        private TerminalUI _terminal;
        private CommandPaletteUI _palette;
        private StartTracker _tracker;
        private string _runDirectory;
        private int? _renderTexturesBefore;
        private CaptureOutcome _lastOutcome;
        private string _diagnosticsSuffix;
        private TerminalSurfaceCapture.CursorFreezeScope _firstInteractionCaretFreeze;
        private int _captureWidth;
        private int _captureHeight;

        private static string FormatBound(VisualElement element)
        {
            return element != null
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "({0:0.#},{1:0.#} {2:0.#}x{3:0.#})",
                    element.worldBound.x,
                    element.worldBound.y,
                    element.worldBound.width,
                    element.worldBound.height
                )
                : "null";
        }

        private static string FormatRegion(Rect region)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0},{1:0} {2:0}x{3:0})", region.x, region.y, region.width, region.height);
        }

        private static string DescribeFocus(Focusable focused)
        {
            return focused == null ? "nothing" : focused.GetType().Name + "/" + (focused as VisualElement)?.name;
        }

        /*
            Violations for a first-render read: the shared surface bounds plus
            "no poorer than the settled frame of the same surface". A first
            render that painted only part of the surface is not blank, so the
            bounds alone would let it through.
         */
        private static List<string> FirstFrameViolations(CapturePixelMetrics firstFrame, CapturePixelMetrics settledFrame)
        {
            List<string> violations = TerminalSurfaceCapture.Evaluate(firstFrame, CaptureBounds.Default());
            if (firstFrame.DistinctColors < settledFrame.DistinctColors)
            {
                violations.Add($"first render is poorer than the settled frame " + $"({firstFrame.DistinctColors} < {settledFrame.DistinctColors} " + "distinct colors)");
            }

            return violations;
        }

        private static void ClearCaptureTarget(RenderTexture target)
        {
            RenderTexture previousTarget = RenderTexture.active;
            RenderTexture.active = target;
            GL.Clear(true, true, Color.clear);
            RenderTexture.active = previousTarget;
        }

        private static void AssertFrameComplete(CapturePixelMetrics firstFrame, CapturePixelMetrics settledFrame, string label)
        {
            List<string> violations = FirstFrameViolations(firstFrame, settledFrame);
            Assert.That(
                violations,
                Is.Empty,
                $"The {label} first frame must be complete: "
                    + string.Join("; ", violations)
                    + $" (first: {firstFrame.DistinctColors} distinct colors, "
                    + $"settled: {settledFrame.DistinctColors})"
            );
        }

        private static void AssertAcceptable(CaptureOutcome outcome)
        {
            Assert.That(outcome.Violations, Is.Empty, "Capture met the pixel bounds: " + string.Join("; ", outcome.Violations));
            Assert.That(outcome.Manifest != null, "Every capture records a manifest next to its PNG");
            Assert.That(0 < outcome.Metrics.PngBytes, "The PNG encoder produced a non-empty file");
        }

        private static IEnumerator SelectTextRange(TextField field, int cursorIndex, int selectIndex)
        {
            TextSelectionFixture.PrepareCaret(field);
            int frameBudget = FrameBudget;
            do
            {
                field.SelectRange(cursorIndex, selectIndex);
                yield return null;
            } while (0 < --frameBudget && (field.cursorIndex != cursorIndex || field.selectIndex != selectIndex));

            Assert.That(field.cursorIndex, Is.EqualTo(cursorIndex));
            Assert.That(field.selectIndex, Is.EqualTo(selectIndex));
        }

        /*
            A solid rectangle can cover every letter and still pass a check for
            fill alone. Find the most common change, then check that the pixels
            that contained ink still contrast with that fill.
         */
        private static void CheckSelectedInk(string scenario, Color32[] before, Color32[] after, double minimum)
        {
            Assert.That(after.Length, Is.EqualTo(before.Length));
            Dictionary<int, int> histogram = new();
            Color32 fill = default;
            int backdrop = 0;
            int most = 0;
            for (int i = 0; i < after.Length; ++i)
            {
                Color32 pixel = after[i];
                int key = (pixel.r << 16) | (pixel.g << 8) | pixel.b;
                if (InkDelta(before[i], key) < 4)
                {
                    continue;
                }
                histogram.TryGetValue(key, out int count);
                histogram[key] = ++count;
                if (most < count)
                {
                    most = count;
                    fill = new Color32(pixel.r, pixel.g, pixel.b, 255);
                    backdrop = (before[i].r << 16) | (before[i].g << 8) | before[i].b;
                }
            }
            Assert.That(most, Is.GreaterThanOrEqualTo(MinimumSelectionPixels), scenario + " needs a visible selection");
            int letters = 0;
            for (int i = 0; i < after.Length; ++i)
            {
                Color32 pixel = after[i];
                int key = (pixel.r << 16) | (pixel.g << 8) | pixel.b;
                if (InkDelta(before[i], key) < 2 || InkDelta(before[i], backdrop) < 64)
                {
                    continue;
                }
                Color32 ink = new(pixel.r, pixel.g, pixel.b, 255);
                if (minimum <= ThemeContrast.Measure(ink, fill, null).Ratio)
                {
                    ++letters;
                }
            }
            Assert.That(letters, Is.GreaterThanOrEqualTo(3), $"{scenario} lost the selected letters on {fill} at {minimum}:1");
        }

#if UNITY_6000_3_OR_NEWER
        private static void AssertSelectionEdges(string scenario, Color32[] before, Color32[] after, int width, int minimumLines)
        {
            int lines = 0;
            int lastRow = -1;
            int run = 0;
            for (int index = 0; index < after.Length; ++index)
            {
                if (index % width == 0)
                {
                    run = 0;
                }
                Color32 color = after[index];
                Color32 background = before[index];
                if (color.r == background.r && color.g == background.g && color.b == background.b)
                {
                    run = 0;
                    continue;
                }
                background.a = 255;
                if (ThemeContrast.Measure(color, background, null).Ratio < 3.0)
                {
                    run = 0;
                    continue;
                }
                if (++run == 60 && index / width != lastRow)
                {
                    lastRow = index / width;
                    ++lines;
                }
            }
            Assert.That(lines, Is.GreaterThanOrEqualTo(minimumLines), scenario + " needs a contrasting edge below each selected line.");
        }
#endif

        private static int CountPixelsNear(Color32[] pixels, Color32 color)
        {
            int count = 0;
            foreach (Color32 pixel in pixels)
            {
                if (
                    Math.Abs(pixel.r - color.r) <= SelectionChannelDelta
                    && Math.Abs(pixel.g - color.g) <= SelectionChannelDelta
                    && Math.Abs(pixel.b - color.b) <= SelectionChannelDelta
                )
                {
                    ++count;
                }
            }

            return count;
        }

        /*
            The ink of one box in a kept frame, in top-down pixel rows: the
            pixels that differ from the box's most common color by at least
            InkCoveragePercent of the strongest difference, so a dim and a
            bright text cut their anti-aliased edges at the same coverage.
         */
        private static bool TryReadInk(TerminalSurfaceCapture.CapturedFrame frame, Rect pixels, out RectInt ink)
        {
            int xMin = Mathf.Clamp(Mathf.FloorToInt(pixels.xMin), 0, frame.Width);
            int xMax = Mathf.Clamp(Mathf.CeilToInt(pixels.xMax), 0, frame.Width);
            int yMin = Mathf.Clamp(Mathf.FloorToInt(pixels.yMin), 0, frame.Height);
            int yMax = Mathf.Clamp(Mathf.CeilToInt(pixels.yMax), 0, frame.Height);
            Dictionary<int, int> histogram = new();
            int background = 0;
            int backgroundCount = 0;
            for (int y = yMin; y < yMax; ++y)
            {
                for (int x = xMin; x < xMax; ++x)
                {
                    Color32 pixel = frame.Pixels[(frame.Height - 1 - y) * frame.Width + x];
                    int key = (pixel.r << 16) | (pixel.g << 8) | pixel.b;
                    histogram.TryGetValue(key, out int count);
                    histogram[key] = ++count;
                    if (backgroundCount < count)
                    {
                        background = key;
                        backgroundCount = count;
                    }
                }
            }

            int strongest = 0;
            for (int y = yMin; y < yMax; ++y)
            {
                for (int x = xMin; x < xMax; ++x)
                {
                    strongest = Math.Max(strongest, InkDelta(frame.Pixels[(frame.Height - 1 - y) * frame.Width + x], background));
                }
            }

            int left = int.MaxValue;
            int right = int.MinValue;
            int top = int.MaxValue;
            int bottom = int.MinValue;
            for (int y = yMin; y < yMax && InkChannelFloor <= strongest; ++y)
            {
                for (int x = xMin; x < xMax; ++x)
                {
                    if (strongest * InkCoveragePercent <= InkDelta(frame.Pixels[(frame.Height - 1 - y) * frame.Width + x], background) * 100)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        top = Math.Min(top, y);
                        bottom = Math.Max(bottom, y);
                    }
                }
            }

            if (right < left)
            {
                ink = default;
                return false;
            }

            ink = new RectInt(left, top, right - left + 1, bottom - top + 1);
            return true;
        }

        private static int InkDelta(Color32 pixel, int background)
        {
            int red = Math.Abs(pixel.r - ((background >> 16) & 0xFF));
            int green = Math.Abs(pixel.g - ((background >> 8) & 0xFF));
            int blue = Math.Abs(pixel.b - (background & 0xFF));
            return Math.Max(red, Math.Max(green, blue));
        }

        private static string FormatInk(bool found, RectInt ink)
        {
            return found ? $"x {ink.xMin}-{ink.xMax - 1} y {ink.yMin}-{ink.yMax - 1}" : "none";
        }

        private static void RegisterFixtureCommands(string[] names)
        {
            for (int index = 0; index < names.Length; ++index)
            {
                string commandName = names[index];
                Terminal.Shell.AddCommand(commandName, _ => { }, help: $"Capture fixture command {commandName}");
            }
        }

        private static void SubmitButtons(VisualElement root, string[] names)
        {
            foreach (string name in names)
            {
                using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled())
                {
                    Button toggle = root.Q<Button>(name);
                    submit.target = toggle;
                    toggle.SendEvent(submit);
                }
            }
        }

        private static void RunTerminalLine(TerminalUI terminal, string line)
        {
            DefaultTerminalInput.Instance.CommandText = line;
            terminal.EnterCommand();
        }

        private static T LoadPack<T>(string relativePath)
            where T : ScriptableObject
        {
#if UNITY_EDITOR
            T pack = UnityEditor.AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
            Assert.That(pack != null, $"Expected the asset pack at {PackageRoot}/{relativePath}");
            return pack;
#else
            return null;
#endif
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            if (!TerminalSurfaceCapture.IsSupported)
            {
                Assert.Ignore(TerminalSurfaceCapture.UnsupportedReason);
            }

            _runDirectory = TerminalSurfaceCapture.CreateRunDirectory();
            _renderTexturesBefore = TerminalSurfaceCapture.CountRenderTextures();
            yield break;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_panelSettings != null)
            {
                _panelSettings.targetTexture = null;
            }

            if (_surfaceObject != null)
            {
                Object.Destroy(_surfaceObject);
            }

            if (_panelSettings != null)
            {
                Object.Destroy(_panelSettings);
            }

            yield return null;

            /*
                The baseline only exists when SetUp ran past its skip check;
                an ignored (-nographics) run must not fail teardown.
             */
            if (_renderTexturesBefore.HasValue)
            {
                Assert.AreEqual(_renderTexturesBefore.Value, TerminalSurfaceCapture.CountRenderTextures(), "Capture left RenderTexture leaks behind");
            }
        }

        [UnityTest]
        public IEnumerator CapturesTerminalSmallSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            Terminal.Log("capture-small ready");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesTerminalSmallSurface), CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);
        }

#if UNITY_6000_5_OR_NEWER
        [UnityTest]
        public IEnumerator CapturesOptionalRunButton()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            _terminal.SetCursorBlinkPaused(true);
            Terminal.Log("Server ready");
            _terminal._commandInput.value = "help";
            yield return CaptureSurface("LegacyButtonsOff", CaptureBounds.Default(), TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
            _terminal.showGUIButtons = true;
            _terminal.runButtonText = "Send";
            _terminal.closeButtonText = "Hide";
            _terminal.fullButtonText = "Grow";
            yield return CaptureSurface("LegacyButtonsOn", CaptureBounds.Default(), TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<Button>("RunCommandButton").Q<Label>("TerminalControlText").text, Is.EqualTo("Send"));
            Assert.That(root.Q<Button>("TerminalCloseButton").Q<Label>("TerminalControlText").text, Is.EqualTo("Hide"));
            Assert.That(root.Q<Button>("TerminalSizeButton").Q<Label>("TerminalControlText").text, Is.EqualTo("Grow"));
        }

        [UnityTest]
        public IEnumerator CapturesEmojiAbsentFromPlatform()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            PanelTextSettings isolated = ScriptableObject.CreateInstance<PanelTextSettings>();
            PanelTextSettings previous = _panelSettings.textSettings;
            try
            {
                isolated.fallbackFontAssets = new();
                isolated.emojiFallbackTextAssets = new();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                Type settingsType = typeof(UnityEngine.TextCore.Text.TextSettings);
                settingsType.GetField("m_FallbackOSFontAssets", flags).SetValue(isolated, new List<UnityEngine.TextCore.Text.FontAsset>());
                settingsType.GetField("m_FallbackOSFontAssetsInitialized", flags)?.SetValue(isolated, true);
                if (settingsType.GetProperty("fallbackOSFontAssets", flags)?.GetValue(isolated) is IList osFonts)
                {
                    Assert.That(osFonts.Count, Is.Zero, "Unexpected OS fallback in the isolated panel");
                }
                _panelSettings.textSettings = isolated;
                AttachPalette();
                _terminal.SetState(TerminalState.OpenSmall);
                yield return WaitForTerminalInputVisible();
                TerminalFontPack pack = LoadPack<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
                _terminal.SetFont(pack._fonts[0]);
                _terminal.SetCursorBlinkPaused(true);
                const string sample = "Launch 🚀  Smile 😄  Good 👍  Test 🧪";
                Terminal.Log(sample);
                Terminal.Log("🚀   😄   👍   🧪");
                _terminal._commandInput.value = "echo " + sample;
                // Include the log fields created on the next refresh in the isolated lookup.
                yield return SettleRenders();
                foreach (TextElement text in _terminal._uiDocument.rootVisualElement.Query<TextElement>().ToList())
                {
                    text.emojiFallbackSupport = false;
                }
                yield return SettleRenders();
                yield return CaptureSurface(nameof(CapturesEmojiAbsentFromPlatform), CaptureBounds.Default());
                AssertAcceptable(_lastOutcome);
                Assert.AreEqual("echo " + sample, _terminal._commandInput.value);
                yield return CaptureStandardLogText(nameof(CapturesEmojiAbsentFromPlatform), sample, isolated: true);
                _palette.Open();
                yield return null;
                _palette._input.value = sample;
                foreach (TextElement text in _terminal._uiDocument.rootVisualElement.Query<TextElement>().ToList())
                {
                    text.emojiFallbackSupport = false;
                }
                yield return SettleRenders();
                yield return CapturePaletteSurface(nameof(CapturesEmojiAbsentFromPlatform) + "-palette");
                AssertAcceptable(_lastOutcome);
                Assert.AreEqual(sample, _palette._input.value);
            }
            finally
            {
                _panelSettings.textSettings = previous;
                Object.Destroy(isolated);
            }
        }

        private IEnumerator CaptureStandardLogText(string scenario, string sample, bool isolated)
        {
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            ScrollView log = root.Q<ScrollView>("LogScrollView");
            List<TextElement> rows = new();
            List<StyleEnum<TextGeneratorType>> original = new();
            bool foundSample = false;
            foreach (TextField field in log.contentContainer.Query<TextField>().ToList())
            {
                if (string.IsNullOrEmpty(field.value) || !field.value.Contains("🚀"))
                {
                    continue;
                }
                foundSample |= string.Equals(field.value, sample, StringComparison.Ordinal);
                VisualElement input = field.Q("unity-text-input");
                TextElement label = input.Q<TextElement>(className: "unity-text-element") ?? input as TextElement;
                Assert.That(label, Is.Not.Null, field.value);
                Assert.That(label.worldBound.Overlaps(log.contentViewport.worldBound), Is.True, field.value);
                if (isolated)
                {
                    Assert.That(label.emojiFallbackSupport, Is.False, field.value);
                }
                rows.Add(label);
                original.Add(label.style.unityTextGenerator);
                TestContext.WriteLine(
                    $"{scenario} {label.resolvedStyle.unityTextGenerator}, emoji {label.emojiFallbackSupport}, font {label.resolvedStyle.unityFontDefinition.fontAsset}, {label.worldBound}, {field.value}"
                );
            }
            Assert.That(foundSample, Is.True);
            Assert.That(rows, Has.Count.EqualTo(2));
            try
            {
                foreach (TextElement label in rows)
                {
                    label.style.unityTextGenerator = TextGeneratorType.Standard;
                }
                yield return SettleRenders();
                yield return CaptureSurface(scenario + "-standard", CaptureBounds.Default());
                AssertAcceptable(_lastOutcome);
                foreach (TextElement label in rows)
                {
                    Assert.That(label.resolvedStyle.unityTextGenerator, Is.EqualTo(TextGeneratorType.Standard));
                    Assert.That(label.worldBound.Overlaps(log.contentViewport.worldBound), Is.True);
                }
                Assert.That(_terminal._commandInput.value, Is.EqualTo("echo " + sample));
            }
            finally
            {
                for (int index = 0; index < rows.Count; ++index)
                {
                    rows[index].style.unityTextGenerator = original[index];
                }
            }
        }
#endif

        [UnityTest]
        public IEnumerator CapturesEmojiGlyphFallback()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            AttachPalette();
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();
            TerminalFontPack pack = LoadPack<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
            _terminal.SetFont(pack._fonts[0]);
            _terminal.SetCursorBlinkPaused(true);
            const string sample = "Launch 🚀  Smile 😄  Good 👍  Test 🧪";
            Terminal.Log(sample);
            Terminal.Log("🚀   😄   👍   🧪");
            _terminal._commandInput.value = "echo " + sample;
            yield return SettleRenders();
            yield return CaptureSurface(nameof(CapturesEmojiGlyphFallback), CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);
            Assert.AreEqual("echo " + sample, _terminal._commandInput.value);
#if UNITY_6000_5_OR_NEWER
            yield return CaptureStandardLogText(nameof(CapturesEmojiGlyphFallback), sample, isolated: false);
#endif
            _palette.Open();
            yield return null;
            _palette._input.value = sample;
            yield return SettleRenders();
            yield return CapturePaletteSurface(nameof(CapturesEmojiGlyphFallback) + "-palette");
            AssertAcceptable(_lastOutcome);
            Assert.AreEqual(sample, _palette._input.value);
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator CapturesSetupWindowAt300And480()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();
            _terminal.SetCursorBlinkPaused(true);
            Type type = Type.GetType("WallstopStudios.DxCommandTerminal.Editor.TerminalSetupWindow, WallstopStudios.DxCommandTerminal.Editor", true);
            foreach (int width in new[] { 300, 480 })
            {
                string name = "CapturesSetupWindow" + width;
                RenderTexture target = AttachRenderTarget(name, width, 584);
                UnityEditor.EditorWindow window = (UnityEditor.EditorWindow)ScriptableObject.CreateInstance(type);
                GameObject host = new("Setup preview");
                try
                {
                    host.SetActive(false);
                    UIDocument document = host.AddComponent<UIDocument>();
                    document.panelSettings = _panelSettings;
                    document.sortingOrder = 1000;
                    host.SetActive(true);
                    const System.Reflection.BindingFlags flags =
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                    type.GetMethod("CreateGUI", flags).Invoke(window, Array.Empty<object>());
                    VisualElement content = window.rootVisualElement;
                    VisualElement root = document.rootVisualElement;
                    root.Add(content);
                    content.style.width = width;
                    content.style.height = 584;
                    content.style.flexShrink = 0;
                    yield return SettleRenders();
                    DropdownField choice = content.Q<DropdownField>("Theme");
                    Assert.That(choice.panel, Is.Not.Null);
                    choice.index = 1;
                    Assert.That(content.Q("ThemePreview").ClassListContains("dx-paper-theme"), Is.True);
                    if (width == 300)
                    {
                        choice.index = 0;
                    }
                    yield return SettleRenders();
                    _lastOutcome = FinishCapture(name, target, CaptureBounds.Default(), root);
                    AssertAcceptable(_lastOutcome);
                    foreach (Button button in content.Query<Button>().ToList())
                    {
                        TestContext.Out.WriteLine($"Setup {width} {button.text} {button.worldBound}");
                        if (string.IsNullOrEmpty(button.text))
                        {
                            continue;
                        }

                        Assert.That(button.worldBound.xMin, Is.GreaterThanOrEqualTo(-1), button.text);
                        Assert.That(button.worldBound.xMax, Is.LessThanOrEqualTo(width + 1), button.text);
                        Assert.That(button.layout.height, Is.GreaterThan(0), button.text);
                    }
                    Assert.That(content.Q<Button>("CreateTerminal").worldBound.yMax, Is.LessThanOrEqualTo(585));
                    content.RemoveFromHierarchy();
                }
                finally
                {
                    Object.DestroyImmediate(window);
                    Object.Destroy(host);
                    DetachRenderTarget(target);
                }
                yield return null;
            }
        }
#endif

        [UnityTest]
        public IEnumerator CapturesHighlightedCommandInput()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();
            Assert.That(_terminal.CurrentTheme, Is.EqualTo("dx-dark-theme"));
            TerminalFontPack fontPack = LoadPack<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
            Font font = fontPack._fonts[0];
            _terminal.SetFont(font);
            CommandBuilder example = CommandBuilder.Create("syntax-capture").Arg<int>("number").Arg<string>("text").Arg<bool>("enabled").Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(example, out _), Is.True);
            Terminal.Log("Command input highlighting");

            const string input = "syntax-capture 24 \"literal <b>\" wrong";
            int caret = input.IndexOf("24", StringComparison.Ordinal);
            TextField field = _terminal._commandInput;
            Label overlay = field.Q<Label>("CommandInputHighlight");
            Assert.That(overlay, Is.Not.Null);
            field.style.fontSize = 15;
            field.value = input;
            field.Focus();
            _terminal.SetCursorBlinkPaused(true);
            string scenario = nameof(CapturesHighlightedCommandInput);
            RenderTexture target = AttachRenderTarget(scenario);
            try
            {
                yield return SettleRenders();
                int attempts = FrameBudget;
                do
                {
                    field.SelectRange(caret, caret);
                    yield return null;
                } while (0 < --attempts && field.cursorIndex != caret);

                Assert.That(field.cursorIndex, Is.EqualTo(caret));
                Assert.That(overlay.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                Assert.That(root.customStyle.TryGetValue(new CustomStyleProperty<Color>("--dxt-syn-number"), out Color number), Is.True);
                Assert.That(overlay.text, Does.Contain($"<color=#{ColorUtility.ToHtmlStringRGBA(number)}>24</color>"));
                VisualElement nativeText = overlay.parent;
                Assert.That(nativeText.resolvedStyle.fontSize, Is.EqualTo(15));
                Assert.That(nativeText.resolvedStyle.unityFontDefinition.font == font, Is.True);
                Assert.That(nativeText.resolvedStyle.color.a, Is.Zero);
                Assert.That(_terminal.InputOwnsFocus, Is.True, "The caret belongs to the terminal command field");

                _diagnosticsSuffix = $"caretColumn={caret} fontSize={nativeText.resolvedStyle.fontSize}";
                CaptureOutcome highlighted = FinishCapture(scenario + "-highlighted", target, CaptureBounds.Default(), _terminal._uiDocument.rootVisualElement, keepFrame: true);
                AssertAcceptable(highlighted);

                StyleColor nativeColor = nativeText.style.color;
                overlay.style.display = DisplayStyle.None;
                nativeText.style.color = StyleKeyword.Null;
                try
                {
                    yield return SettleRenders();
                    Assert.That(field.cursorIndex, Is.EqualTo(caret));
                    CaptureOutcome plain = FinishCapture(scenario + "-plain", target, CaptureBounds.Default(), _terminal._uiDocument.rootVisualElement, keepFrame: true);
                    AssertAcceptable(plain);
                    Assert.That(TerminalSurfaceCapture.DescribeFrameMismatch(plain.Frame.Value, highlighted.Frame.Value, MaxInvarianceChannelDelta), Is.Not.Null);

                    nativeText.style.color = Color.clear;
                    yield return SettleRenders();
                    CaptureOutcome hidden = FinishCapture(scenario + "-hidden", target, CaptureBounds.Default(), _terminal._uiDocument.rootVisualElement, keepFrame: true);
                    AssertAcceptable(hidden);
                    Assert.That(
                        TerminalSurfaceCapture.DescribeFrameMismatch(plain.Frame.Value, hidden.Frame.Value, MaxInvarianceChannelDelta),
                        Is.Not.Null,
                        "The native text draws when the overlay hides (#497)"
                    );
                }
                finally
                {
                    nativeText.style.color = nativeColor;
                    overlay.style.display = DisplayStyle.Flex;
                }
            }
            finally
            {
                DetachRenderTarget(target);
            }
        }

        [UnityTest]
        public IEnumerator CapturesTerminalFullSurfaceWithErrors()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenFull);
            Terminal.Log("capture-full ready");
            Terminal.Log(TerminalLogType.Warning, "capture-full warning line");
            Terminal.Log(TerminalLogType.Error, "capture-full error line");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesTerminalFullSurfaceWithErrors), CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator CapturesCompletionHintsSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            RegisterFixtureCommands(CaptureCommandNames);

            _terminal._commandInput.value = CompletionQuery;
            yield return null;
            yield return WaitForCompletionHints(CompletionQuery);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesCompletionHintsSurface), CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            ScrollView log = root.Q<ScrollView>("LogScrollView");
            ScrollView suggestions = _terminal.CompletionList.Q<ScrollView>();
            Rect viewport = suggestions.contentViewport.worldBound;
            Label keys = root.Q<Label>("CompletionKeys");
            Assert.That(viewport.yMin + 1f, Is.GreaterThanOrEqualTo(log.worldBound.yMax), "The list stays below the log and toolbar");
            Assert.That(keys.worldBound.yMin + 1f, Is.GreaterThanOrEqualTo(viewport.yMax), "The list stops above the key hints");
            Assert.That(keys.worldBound.height, Is.GreaterThan(0f));
            Assert.That(keys.worldBound.yMax, Is.LessThanOrEqualTo(_terminal._commandInput.worldBound.yMin + 1f));
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator CapturesArgumentCompletionSurface()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForTerminalInputVisible();

            Vector3 player = Vector3.zero;
            CommandBuilder spawn = CommandBuilder
                .Create("spawn", "Spawns enemies at a point")
                .Group("Combat")
                .Arg<string>("prefab", spec =>
                {
                    return spec.Required()
                        .Choices("goblin", "ghoul", "golem")
                        .Describe("Enemy prefab")
                        .DescribeChoices(value =>
                        {
                            return value switch
                            {
                                "goblin" => "HP 30",
                                "ghoul" => "HP 55",
                                _ => "HP 400",
                            };
                        });
                })
                .Arg<int>("count", spec =>
                {
                    return spec.Range(1, 50).Default(1);
                })
                .Arg<Vector3>("at", spec =>
                {
                    return spec.Default(player, nameof(player));
                })
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True);
            _terminal._commandInput.value = "spawn g";
            yield return WaitForCompletionHints("spawn g");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<Label>("CompletionArgument").text, Is.EqualTo("prefab · 1 of 3 arguments"));
            Assert.That(root.Q<Label>("CompletionHint").text, Is.EqualTo("HP 30"));
            Assert.That(root.Q<VisualElement>(className: "completion-argument-active"), Is.Not.Null);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesArgumentCompletionSurface), CaptureBounds.Default(), ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator CapturesEchoAndHelpCardSurface()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForTerminalInputVisible();

            Vector3 player = Vector3.zero;
            CommandBuilder spawn = CommandBuilder
                .Create("spawn", "Spawns enemies at a point")
                .Group("Combat")
                .Example("spawn golem 2 (0,0,10)")
                .Arg<string>("prefab", spec =>
                {
                    return spec.Required().Choices("goblin", "ghoul", "golem").Describe("Enemy prefab");
                })
                .Arg<int>("count", spec =>
                {
                    return spec.Range(1, 50).Default(1);
                })
                .Arg<Vector3>("at", spec =>
                {
                    return spec.Default(player, nameof(player));
                })
                .Handler(
                    (_, arguments) =>
                    {
                        Terminal.Log(TerminalLogType.Message, $"Spawned {arguments.Get<int>("count")} × {arguments.Get<string>("prefab")}");
                    }
                );
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True);
            Terminal.Buffer.Clear();
            DefaultTerminalInput.Instance.CommandText = "spawn goblin 3";
            _terminal.EnterCommand();
            DefaultTerminalInput.Instance.CommandText = "help spawn";
            _terminal.EnterCommand();
            _terminal.RefreshUI();
            yield return null;
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q<Label>("LogSyntaxHighlight"), Is.Not.Null);
            Assert.That(root.Q<VisualElement>("CommandHelpCard"), Is.Not.Null);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesEchoAndHelpCardSurface), CaptureBounds.Default(), ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _terminal.SetTheme("dx-paper-theme");
            root.panel?.Pick(Vector2.zero);
            yield return null;
            _terminal.RefreshUI();
            yield return null;
            yield return CaptureSurface(nameof(CapturesEchoAndHelpCardSurface) + "-paper", CaptureBounds.Default(), ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _terminal.SetTheme("dx-high-contrast-theme");
            root.panel?.Pick(Vector2.zero);
            yield return null;
            _terminal.RefreshUI();
            yield return null;
            Assert.That(_terminal.CurrentTheme, Is.EqualTo("dx-high-contrast-theme"));
            yield return CaptureSurface(nameof(CapturesEchoAndHelpCardSurface) + "-high-contrast", CaptureBounds.Default(), ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator ComparesTheNewTerminalFontWithThePreviousDefault()
        {
            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForTerminalInputVisible();
            _terminal.SetCursorBlinkPaused(true);
            Font selected = _terminal.CurrentFont;
            Assert.That(selected.name, Is.EqualTo("JetBrainsMono-Regular"));
            Font previous = UnityEditor.AssetDatabase.LoadAssetAtPath<Font>($"{PackageRoot}/Fonts/Source_Code_Pro/static/SourceCodePro-Regular.ttf");
            Assert.That(previous != null, Is.True);
            foreach (Font font in new[] { previous, selected })
            {
                _terminal.SetFont(font);
                yield return SettleRenders();
                Terminal.Buffer.Clear();
                Terminal.Log("Scene Arena_02 loaded in 412 ms");
                Terminal.Log("Connected to local session");
                Terminal.Log("Camera at (1.5, 0.0, -7.0)");
                Terminal.Log(TerminalLogType.Warning, "Player 01 health is low");
                Terminal.Log("Checkpoint saved");
                _terminal._commandInput.value = "help";
                yield return SettleRenders();
                yield return WaitForCompletionHints("help");
                Assert.That(_terminal.CurrentFont, Is.SameAs(font));
                yield return CaptureSurface("DefaultFont-" + font.name, CaptureBounds.Default(), 960, 420);
                AssertAcceptable(_lastOutcome);
            }
        }
#endif

        [UnityTest]
        public IEnumerator CapturesTextSizesAt720p()
        {
            const int width720p = 1280;
            const int height720p = 720;
            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForTerminalInputVisible();

            CommandBuilder spawn = CommandBuilder
                .Create("spawn", "Spawns enemies at a point")
                .Group("Combat")
                .Arg<string>("prefab", spec =>
                {
                    return spec.Required().Choices("goblin", "ghoul", "golem").Describe("Enemy prefab");
                })
                .Arg<int>("count", spec =>
                {
                    return spec.Range(1, 50).Default(1);
                })
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True);
            Terminal.Buffer.Clear();
            for (int line = 1; line <= 30; ++line)
            {
                Terminal.Log(TerminalLogType.Message, "720p log row " + line.ToString(CultureInfo.InvariantCulture));
            }

            _terminal._commandInput.value = "spawn ";
            _terminal.SetCursorBlinkPaused(true);

            (TerminalTextSize Size, string Suffix)[] cases = { (TerminalTextSize.Small, "small"), (TerminalTextSize.Medium, "medium"), (TerminalTextSize.Large, "large") };
            int previousVisibleRows = int.MaxValue;
            foreach ((TerminalTextSize size, string suffix) in cases)
            {
                _terminal.SetTextSize(size);
                _terminal.RefreshUI();
                yield return null;
                yield return CaptureSurface(nameof(CapturesTextSizesAt720p) + "-" + suffix, CaptureBounds.Default(), width720p, height720p);
                AssertAcceptable(_lastOutcome);

                ScrollView logView = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
                float viewportHeight = logView.contentViewport.layout.height;
                float firstRowHeight = 0 < logView.contentContainer.childCount ? logView.contentContainer[0].layout.height : 0f;
                int visibleRows = 0f < firstRowHeight ? (int)Math.Floor(viewportHeight / firstRowHeight) : 0;
                TestContext.WriteLine(
                    FormattableString.Invariant(
                        $"720p {size}: viewport={viewportHeight:0.#}px rowHeight={firstRowHeight:0.#}px visibleRows={visibleRows} completionRowHeight={_terminal.CompletionList.fixedItemHeight:0.#}px"
                    )
                );
                Assert.That(0 < visibleRows, Is.True, $"{size} must display log rows at 720p");
                Assert.That(visibleRows < previousVisibleRows, Is.True, $"{size} should fit fewer rows at 720p than the smaller preset");
                previousVisibleRows = visibleRows;
            }
        }

        [UnityTest]
        public IEnumerator CapturesMotionPresetFrames()
        {
            const int frameCount = 36;
            const float stepSeconds = 1f / 60f;
            const float legacyOpenSeconds = 0.5f;

            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetMotionPreset(TerminalMotionPreset.Off);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();

            Terminal.Buffer.Clear();
            Terminal.Log(TerminalLogType.Message, "DxTerminal motion preset verification (C5 #338)");
            Terminal.Log(TerminalLogType.Message, "Presets: None (0 ms) | Subtle (120 ms ease-out) | Snappy (60 ms ease-out)");
            _terminal._commandInput.value = "help";
            _terminal.SetCursorBlinkPaused(true);

            (TerminalMotionPreset Preset, string Suffix)[] presets =
            {
                (TerminalMotionPreset.Off, "none"),
                (TerminalMotionPreset.Subtle, "subtle"),
                (TerminalMotionPreset.Snappy, "snappy"),
            };

            foreach ((TerminalMotionPreset preset, string suffix) in presets)
            {
                _terminal.SetMotionPreset(TerminalMotionPreset.Off);
                _terminal.SetState(TerminalState.Closed);
                yield return null;

                _terminal.SetMotionPreset(preset);
                _terminal.SetState(TerminalState.OpenSmall);
                TerminalMotionPresetMetrics metrics = TerminalMotionPresetMetrics.For(preset);
                if (0f < metrics.OpenDurationSeconds)
                {
                    _terminal.StepHeightAnimation(metrics.OpenDurationSeconds + 0.01f);
                }

                _terminal.RefreshUI();
                yield return null;
                yield return CaptureSurface(nameof(CapturesMotionPresetFrames) + "-" + suffix + "-open", CaptureBounds.Default(), WideCaptureWidth, WideCaptureHeight);
                AssertAcceptable(_lastOutcome);
            }

            RenderTexture target = AttachRenderTarget(nameof(CapturesMotionPresetFrames) + "-sequence", WideCaptureWidth, WideCaptureHeight);
            try
            {
                yield return SettleRenders();
                float targetHeight = _terminal._uiDocument.rootVisualElement.resolvedStyle.height;

                /* Capture deterministic 60 fps Before (legacy 500 ms linear) frames. */
                _terminal.SetMotionPreset(TerminalMotionPreset.Off);
                _terminal.SetState(TerminalState.OpenSmall);
                _terminal.RefreshUI();
                for (int frame = 0; frame < frameCount; ++frame)
                {
                    float t = Math.Min(1f, (frame * stepSeconds) / legacyOpenSeconds);
                    _terminal._uiDocument.rootVisualElement.style.height = targetHeight * t;
                    ClearCaptureTarget(target);
                    TerminalSurfaceCapture.ForcePanelRender(_terminal._uiDocument.rootVisualElement, FirstRenderPasses);
                    string path = Path.Combine(_runDirectory, $"motion-before-legacy-{frame:D3}.png");
                    TerminalSurfaceCapture.CaptureToPng(target, null, path);
                }

                /* Capture deterministic 60 fps After frames for Subtle, Snappy, and None. */
                foreach ((TerminalMotionPreset preset, string suffix) in presets)
                {
                    _terminal.SetMotionPreset(TerminalMotionPreset.Off);
                    _terminal.SetState(TerminalState.Closed);
                    _terminal.StepHeightAnimation(0f);
                    _terminal.RefreshUI();

                    _terminal.SetMotionPreset(preset);
                    _terminal.SetState(TerminalState.OpenSmall);
                    for (int frame = 0; frame < frameCount; ++frame)
                    {
                        _terminal.StepHeightAnimation(0 < frame ? stepSeconds : 0f);
                        _terminal.RefreshUI();
                        ClearCaptureTarget(target);
                        TerminalSurfaceCapture.ForcePanelRender(_terminal._uiDocument.rootVisualElement, FirstRenderPasses);
                        string path = Path.Combine(_runDirectory, $"motion-after-{suffix}-{frame:D3}.png");
                        TerminalSurfaceCapture.CaptureToPng(target, null, path);
                    }
                }
            }
            finally
            {
                DetachRenderTarget(target);
            }
        }
#endif

        private static int CountPanelElements(VisualElement root)
        {
            int result = 1;
            int count = root.hierarchy.childCount;
            for (int i = 0; i < count; ++i)
            {
                result += CountPanelElements(root.hierarchy[i]);
            }
            return result;
        }

        /*
            Scrolling surface: enough log volume to overflow the small-state
            log view, so the scrollbar engages and the auto scroll-to-end
            pins the visible window to the newest lines (the wrapped line
            plus an error line ride along for content variety).
         */
        [UnityTest]
        public IEnumerator CapturesScrollingLogSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            for (int line = 1; line <= ScrollLineCount; ++line)
            {
                Terminal.Log("capture-scroll line " + line.ToString(CultureInfo.InvariantCulture) + " of " + ScrollLineCount.ToString(CultureInfo.InvariantCulture));
            }

            Terminal.Log(TerminalLogType.Error, "capture-scroll error line");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return WaitForLogScrollSettled();
            yield return CaptureSurface(nameof(CapturesScrollingLogSurface), CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);

            ScrollView logView = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            logView.verticalScroller.value = logView.verticalScroller.highValue / 2f;
            TextField selected = null;
            string selectedText = null;
            int framesLeft = FrameBudget;
            bool stable = false;
            while (0 < framesLeft--)
            {
                yield return null;
                TextField field = LogViewportProbe.FirstFullyVisibleField(logView);
                if (field != null && field == selected && string.Equals(field.value, selectedText, StringComparison.Ordinal))
                {
                    stable = true;
                    break;
                }
                selected = field;
                selectedText = field?.value;
            }

            Assert.That(stable, Is.True, $"A fully visible log field holds its text. {LogViewportProbe.Describe(logView)}");
            Assert.That(selectedText, Does.StartWith("capture-scroll line "));
            yield return LogViewportProbe.FocusText(logView, selected, FrameBudget);
            TextSelectionFixture.PrepareCaret(selected);
            selected.SelectRange(0, Math.Min(20, selected.value.Length));
            yield return null;
            Assert.That(_terminal.LogOwnsFocus, Is.True, $"A selected log row owns focus. {LogViewportProbe.Describe(logView)}");
            Assert.That(selected.value, Is.EqualTo(selectedText));
            Assert.That(selected.cursorIndex, Is.Not.EqualTo(selected.selectIndex));
            Button jump = _terminal._uiDocument.rootVisualElement.Q<Button>("JumpToLatestButton");
            Assert.That(jump.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            yield return CaptureSurface(nameof(CapturesScrollingLogSurface) + "-selection", CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);

            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.C, EventModifiers.Control))
            {
                _terminal.HandleLogCopyResult(selected, key, verified: false);
            }
            yield return CaptureSurface(nameof(CapturesScrollingLogSurface) + "-copy-status", CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);
        }

        /*
            Long command names through the legacy completion path: the hint
            popup rows must lay out names far wider than the short fixture
            names, pinning the popup width behavior at the host resolution.
         */
        [UnityTest]
        public IEnumerator CapturesLongNameCompletionSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            RegisterFixtureCommands(LongNameCommands);
            _terminal._commandInput.value = LongNameQuery;
            yield return null;
            yield return WaitForCompletionHints(LongNameQuery);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesLongNameCompletionSurface), CaptureBounds.Default());
            AssertAcceptable(_lastOutcome);
        }

        /*
            Palette empty results: a query that matches nothing leaves the
            palette open with the input rendered and zero result rows - the
            no-match feedback surface players see on a typo.
         */
        [UnityTest]
        public IEnumerator CapturesPaletteEmptyResultsSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true);
            RegisterFixtureCommands(CaptureCommandNames);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteEmptyQuery;
            yield return SettleRenders();
            Assert.That(_palette._matchNames, Is.Empty, $"The palette matched nothing for query '{PaletteEmptyQuery}'");
            yield return CapturePaletteSurface(nameof(CapturesPaletteEmptyResultsSurface));
            AssertAcceptable(_lastOutcome);
        }

        /*
            Palette long help: a result row whose name and description far
            exceed the short fixture commands, pinning row, selection, and
            window layout under a wrapped multi-line help label. The pinned
            host frame cuts the row at the name column, so glyph-level help
            wrapping becomes visible only with resolution-variant
            environments; this capture still fails any regression that
            shifts row or window layout.
         */
        [UnityTest]
        public IEnumerator CapturesPaletteLongDescriptionSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true);
            Terminal.Shell.AddCommand(LongHelpCommandName, _ => { }, help: LongHelpLine);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteLongHelpQuery;
            yield return WaitForPaletteRows(PaletteLongHelpQuery);
            yield return CapturePaletteSurface(nameof(CapturesPaletteLongDescriptionSurface));
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator MeasuresT5RenderedLogBudget()
        {
            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, themePackPath: DxThemePackPath);
            _terminal.SetMotionPreset(TerminalMotionPreset.Off);
            _terminal.SetCursorBlinkPaused(true);
            RenderTexture target = AttachRenderTarget(nameof(MeasuresT5RenderedLogBudget), 1280, 720);
            try
            {
                yield return SettleRenders();
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Terminal.Buffer.Clear();
                Terminal.Buffer.Resize(10000);
                yield return MeasurePanelOpen(root, true);
#if UNITY_EDITOR
                TracePanelElements(root, 0);
#endif
                _terminal.SetState(TerminalState.Closed);
                _terminal.StepHeightAnimation(0f);
                _terminal.RefreshUI();
                for (int index = 0; index < 10000; ++index)
                {
                    Terminal.Buffer.HandleLog($"Item {index:D4} queued for processing", string.Empty, TerminalLogType.Message);
                }
                Assert.That(Terminal.Buffer.Count, Is.EqualTo(10000));

                // SetState defers log sync for one LateUpdate. Fill the retained tree before measuring it.
                _terminal.SetState(TerminalState.OpenFull);
                yield return SettleRenders();
                TerminalSurfaceCapture.ForcePanelRender(root, FirstRenderPasses);
                ListView list = root.Q<ListView>("LogList");
                Assert.That(list, Is.Not.Null);
                Assert.That(list.itemsSource.Count, Is.EqualTo(10000), "The complete ring is represented");
                ScrollView view = list.Q<ScrollView>("LogScrollView");
                VisualElement content = view.contentContainer;
                Assert.That(content.childCount, Is.InRange(1, 256), "Only visible rows and overscan should have native controls");
                int frameBudget = 120;
                TextField last = null;
                while (0 < frameBudget--)
                {
                    last = list.GetRootElementForIndex(9999)?.Q<TextField>();
                    if (last != null && last.visible && last.worldBound.Overlaps(view.contentViewport.worldBound))
                    {
                        break;
                    }
                    yield return null;
                }
                Assert.That(last, Is.Not.Null, $"Last item must be drawn at {view.verticalScroller.value}/{view.verticalScroller.highValue}");
                Assert.That(last.value, Is.EqualTo("Item 9999 queued for processing"));
                Assert.That(last.worldBound.Overlaps(view.contentViewport.worldBound), Is.True, "Tail following must show the final line");
                TestContext.Out.WriteLine($"T5 retained rows {content.childCount} of {list.itemsSource.Count}");
                TestContext.Out.WriteLine($"T5 retained elements {CountPanelElements(root)}");
                yield return MeasurePanelOpen(root, false);
                yield return SettleRenders();

                Assert.That(content.childCount, Is.InRange(1, 256));
                Assert.That(list.itemsSource.Count, Is.EqualTo(10000));
                Action refresh = _terminal.RefreshUI;
                for (int index = 0; index < 32; ++index)
                {
                    refresh();
                }
                long[] idle = new long[1000];
                for (int index = 0; index < idle.Length; ++index)
                {
                    long begin = Stopwatch.GetTimestamp();
                    refresh();
                    idle[index] = Stopwatch.GetTimestamp() - begin;
                }
                TestContext.Out.WriteLine($"T5 idle ticks {string.Join(",", idle)}");
                Allocation.AllocationAssertions.EnsureInstrumentValidated();
                for (int index = 0; index < 8; ++index)
                {
                    Allocation.AllocationProbe.Measure(refresh);
                }
                long[] allocated = new long[1000];
                for (int index = 0; index < allocated.Length; ++index)
                {
                    Allocation.AllocationMeasurement measurement = Allocation.AllocationProbe.Measure(refresh);
                    Assert.That(measurement.IsZeroAllocation, Is.True, $"Idle refresh {index} {measurement.Describe()}");
                    allocated[index] = measurement.AllocatedBytes;
                }
                TestContext.Out.WriteLine($"T5 idle verified event-free, thread bytes (-1 means unavailable) {string.Join(",", allocated)}");
#if UNITY_EDITOR
                TraceIdleBranches("early", refresh);
                yield return MeasureIdleRefreshFrames(refresh, list, view);
                TraceIdleBranches("probe", refresh);
#endif
                Assert.That(Terminal.Buffer.Count, Is.EqualTo(10000));
            }
            finally
            {
                DetachRenderTarget(target);
            }
        }

        /*
            Env-variant captures (T11): each pins a real package surface under
            a deliberate environment extension of the pinned host - narrow and
            wide screens, 2x panel pixel density, an alternate representative
            font. Layout decisions tuned to the pinned resolution can regress
            without moving the pinned baselines, so these variants pin them
            separately; the manifest's resolution/scale/font provenance
            derives each environment key, and baselines never compare across
            environments.
         */
        [UnityTest]
        public IEnumerator CapturesNarrowScreenTerminalSmall()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            Terminal.Buffer.HandleLog("capture-narrow ready", string.Empty, TerminalLogType.Message);
            Terminal.Buffer.HandleLog("capture-narrow ready", string.Empty, TerminalLogType.Message);
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            _terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput").value = "capture";
            RenderTexture target = AttachRenderTarget(nameof(CapturesNarrowScreenTerminalSmall), NarrowCaptureWidth, NarrowCaptureHeight);
            try
            {
                yield return SettleRenders();
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled())
                {
                    Button collapse = root.Q<Button>("LogCollapse");
                    submit.target = collapse;
                    collapse.SendEvent(submit);
                }
                yield return SettleRenders();
                VisualElement logContent = root.Q<ScrollView>("LogScrollView").contentContainer;
                Assert.That(logContent.childCount, Is.EqualTo(2), "The repeat group and wrapped message remain visible");
                VisualElement repeatRow = logContent[0];
                Assert.That(repeatRow.ClassListContains("terminal-log-row--current-match"), Is.True);
                Assert.That(repeatRow.resolvedStyle.borderLeftWidth, Is.EqualTo(3));
                Assert.That(repeatRow.resolvedStyle.borderLeftColor.a, Is.GreaterThan(0));
                Label repeatBadge = repeatRow.Q<Label>("TerminalLogBadge");
                Assert.That(repeatBadge.text, Is.EqualTo("×2"), "The merged row counts its repeats");
                Assert.That(repeatBadge.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The repeat badge shows");
                Vector2 badgeSize = repeatBadge.MeasureTextSize(repeatBadge.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
                Assert.That(repeatBadge.layout.width + 0.5f, Is.GreaterThanOrEqualTo(badgeSize.x), "The repeat badge fits its text");
                Assert.That(root.Q("TerminalRoot").ClassListContains("terminal-root--bottom"), Is.True);
                Assert.That(root.worldBound.yMax, Is.EqualTo(root.panel.visualTree.worldBound.yMax).Within(0.5f), "Auto pins the narrow sheet to the viewport bottom");
                Button sizeControl = root.Q<Button>("TerminalSizeButton");
                sizeControl.Focus();
                yield return SettleRenders();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(sizeControl));
                _lastOutcome = FinishCapture(nameof(CapturesNarrowScreenTerminalSmall), target, CaptureBounds.Default(), root);
                AssertAcceptable(_lastOutcome);
                Assert.That(root.Q("TerminalRoot").ClassListContains("terminal-root--narrow"), Is.True);
                foreach (
                    string name in new[]
                    {
                        "TerminalSizeButton",
                        "TerminalCloseButton",
                        "LogSearchInput",
                        "LogSearchPrevious",
                        "LogSearchNext",
                        "LogSearchClear",
                        "LogMessages",
                        "LogWarnings",
                        "LogErrors",
                        "LogCollapse",
                        "CommandInput",
                    }
                )
                {
                    VisualElement control = root.Q(name);
                    Assert.That(control.layout.height, Is.GreaterThanOrEqualTo(44), name);
                    Assert.That(control.layout.width, Is.GreaterThanOrEqualTo(44), name);
                    Assert.That(control.worldBound.xMin, Is.GreaterThanOrEqualTo(root.worldBound.xMin - 0.5f), name);
                    Assert.That(control.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax + 0.5f), name);
                    Assert.That(control.worldBound.yMax, Is.LessThanOrEqualTo(root.Q("TerminalContainer").worldBound.yMax + 0.5f), name);
                }
                Assert.That(root.Q<TextField>("LogSearchInput").Q("unity-text-input").layout.width, Is.GreaterThanOrEqualTo(100), "Search keeps room for a query");
                Assert.That(root.Q("InputContainer").layout.height, Is.EqualTo(44f).Within(0.5f), "The bordered input row stays as tall as its 44 px controls");
                Assert.That(root.Q<ScrollView>("LogScrollView").layout.height, Is.GreaterThanOrEqualTo(108), "A three-row toolbar leaves room for wrapped text");
                Button jump = root.Q<Button>("JumpToLatestButton");
                if (jump.resolvedStyle.display == DisplayStyle.Flex)
                {
                    Assert.That(jump.worldBound.width, Is.InRange(44f, 68f));
                    Assert.That(jump.worldBound.height, Is.GreaterThanOrEqualTo(44f));
                    Assert.That(jump.Q("TerminalControlText").worldBound.height, Is.InRange(24f, 28f));
                    Assert.That(jump.tooltip, Is.EqualTo("Jump to latest"));
                }
                Assert.That(root.Q("CommandInput").worldBound.width, Is.GreaterThanOrEqualTo(200f), "A draft has room beside the jump control");
                VisualElement thumb = root.Q("TerminalLogThumb");
                Assert.That(thumb != null, Is.True);
                Assert.That(thumb.parent.layout.width, Is.GreaterThanOrEqualTo(44), "The thumb has a full touch target");
                Assert.That(thumb.layout.width, Is.EqualTo(6).Within(0.5f), "The painted indicator stays slim");
                VisualElement terminalRoot = root.Q("TerminalRoot");
                terminalRoot.style.width = 220;
                yield return SettleRenders();
                Assert.That(root.Q<ScrollView>("LogScrollView").layout.height, Is.GreaterThanOrEqualTo(60), "A 220 point window still leaves two rows");
                foreach (string name in new[] { "LogMessages", "LogWarnings", "LogErrors", "LogCollapse", "CommandInput" })
                {
                    VisualElement control = root.Q(name);
                    Assert.That(control.worldBound.xMax, Is.LessThanOrEqualTo(terminalRoot.worldBound.xMax + 0.5f), name);
                    Assert.That(control.worldBound.yMax, Is.LessThanOrEqualTo(root.Q("TerminalContainer").worldBound.yMax + 0.5f), name);
                }
            }
            finally
            {
                DetachRenderTarget(target);
            }
        }

        /*
            Wide screen with the long-help palette row: the palette window is
            a serialized point width clamped by the frame, so the pinned
            397pt frame hides the clamp while this one exercises it (640pt
            window in a 640pt frame), and the wider row gives the help label
            enough space to expose its first-line wrap point. Multi-line row
            growth stays invisible at any width: rows pin a fixed serialized
            rowHeight, so wrapping clips inside the row by design.
         */
        [UnityTest]
        public IEnumerator CapturesWideScreenPaletteLongHelp()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true);
            Terminal.Shell.AddCommand(LongHelpCommandName, _ => { }, help: LongHelpLine);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteLongHelpQuery;
            yield return WaitForPaletteRows(PaletteLongHelpQuery);
            yield return CapturePaletteSurface(nameof(CapturesWideScreenPaletteLongHelp), WideCaptureWidth, WideCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        /*
            2x panel scale over the doubled pinned frame (794x978 = 2x
            397x489): the point layout matches the pinned host exactly, so
            any pixel regression here is a density-handling bug, not a
            re-layout.
         */
        [UnityTest]
        public IEnumerator CapturesScaleTwoTerminalSmall()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, panelScale: VariantPanelScale);
            Terminal.Log("capture-scale-two ready");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesScaleTwoTerminalSmall), CaptureBounds.Default(), ScaleTwoCaptureWidth, ScaleTwoCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        /*
            A representative alternate font pack at the pinned frame: pins
            that the shipped packs render into the terminal correctly and
            gives the font provenance a second, distinct value to gate on.
         */
        [UnityTest]
        public IEnumerator CapturesAlternateFontTerminalSmall()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, fontPackPath: AltFontPackPath);
            Terminal.Log("capture-font ready");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesAlternateFontTerminalSmall), CaptureBounds.Default(), PinnedCaptureWidth, PinnedCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        /*
            Tall screen with the full state (397x852, phone-shaped): the
            full-state window height derives from the game view (Screen), so
            the band keeps the game-view-derived height on a taller viewport
            instead of stretching. Pins that derivation and the blank
            remainder it leaves below the top-anchored band.
         */
        [UnityTest]
        public IEnumerator CapturesTallScreenTerminalFull()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenFull);
            Terminal.Log("capture-tall ready");
            Terminal.Log(TerminalLogType.Warning, "capture-tall warning line");
            Terminal.Log(TerminalLogType.Error, "capture-tall error line");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesTallScreenTerminalFull), CaptureBounds.Default(), TallCaptureWidth, TallCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        /*
            Mid-session viewport widening: the panel lays out at the pinned
            frame first, then the render target swaps to a wider frame and
            the capture runs after the re-layout settles. The terminal sizes
            from Screen, so the resize must re-layout the panel viewport
            without stretching or repositioning the terminal band. The
            re-layout poll, the settle, and the committed-baseline pixel
            compare together keep a half-migrated frame out of the store.
         */
        [UnityTest]
        public IEnumerator CapturesResizedViewportTerminalSmall()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            Terminal.Log("capture-resize ready");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);

            RenderTexture preResize = AttachRenderTarget(nameof(CapturesResizedViewportTerminalSmall), PinnedCaptureWidth, PinnedCaptureHeight);
            yield return SettleRenders();
            VisualElement uiRoot = _terminal._uiDocument.rootVisualElement;
            float pinnedLayoutWidth = uiRoot.layout.width;
            DetachRenderTarget(preResize);

            RenderTexture resized = AttachRenderTarget(nameof(CapturesResizedViewportTerminalSmall), ResizedCaptureWidth, ResizedCaptureHeight);
            try
            {
                int frameBudget = FrameBudget;
                while (0 < frameBudget-- && uiRoot.layout.width <= pinnedLayoutWidth)
                {
                    yield return null;
                }

                Assert.Greater(uiRoot.layout.width, pinnedLayoutWidth, "The panel re-laid out for the widened viewport before the capture");
                yield return SettleRenders();
                _lastOutcome = FinishCapture(nameof(CapturesResizedViewportTerminalSmall), resized, CaptureBounds.Default(), uiRoot);
            }
            finally
            {
                DetachRenderTarget(resized);
            }

            AssertAcceptable(_lastOutcome);
        }

        /*
            Closed state: after a close the terminal paints nothing - the
            shared document root collapses to zero height with the input
            hidden. The capture must fail the bounds exactly like the blank
            negative control (a visible frame would mean close leaks
            pixels), so it is expected-incomplete in t4:capture and never
            baselined: the store refuses blank pixels by design.
         */
        [UnityTest]
        public IEnumerator CapturesClosedTerminalRendersNothing()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            Terminal.Log("capture-close ready");
            _terminal.SetState(TerminalState.Closed);
            yield return WaitForTerminalClosed();
            yield return CaptureSurface(nameof(CapturesClosedTerminalRendersNothing), CaptureBounds.Default());
            Assert.That(_lastOutcome.Violations, Is.Not.Empty, "A closed terminal must fail the capture bounds like the blank control");
            Assert.IsFalse(_lastOutcome.Manifest.Complete, "A closed terminal must record an incomplete manifest");
        }

        /*
            The palette's native TextField caret is frozen through its
            cursorColor for the capture; a repeat capture past the native
            blink interval must match within the rasterization-noise budget,
            proving the pixels no longer move with the blink phase. Hosts
            where the freeze cannot engage skip the invariance proof instead
            of asserting against an unfrozen caret.
         */
        [UnityTest]
        public IEnumerator CapturesCommandPaletteSurface()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true);
            RegisterFixtureCommands(CaptureCommandNames);

            /*
                Close the terminal and wait out its height transition before
                the palette opens: opening the palette closes the terminal
                itself, but the closing window keeps repainting while its
                height converges, and those moving frames land in the target
                between the two readbacks this scenario compares.
            */
            _terminal.Close();
            yield return WaitForTerminalClosed();
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteQuery;
            yield return WaitForPaletteRows(PaletteQuery);
            _terminal.SetCursorBlinkPaused(true);

            string scenario = nameof(CapturesCommandPaletteSurface);
            RenderTexture target = AttachRenderTarget(scenario);
            TerminalSurfaceCapture.CursorFreezeScope cursorFreeze = TerminalSurfaceCapture.FreezeCursor(_palette._input);
            try
            {
                _diagnosticsSuffix = "cursorFreeze=" + cursorFreeze.Describe();
                yield return SettleRenders();

                /*
                    Clear before each readback: the panel render does not
                    clear the target, so a second read over the first frame's
                    pixels blends anti-aliased edges a second time and the
                    rounded corners drift past the invariance budget.
                */
                ClearCaptureTarget(target);
                _lastOutcome = FinishCapture(scenario, target, CaptureBounds.Default(), _terminal._uiDocument.rootVisualElement, keepFrame: true);
                AssertAcceptable(_lastOutcome);
                if (!cursorFreeze.Engaged)
                {
                    Assert.Ignore("The caret freeze could not engage; skipping the blink-invariance " + $"proof ({cursorFreeze.Describe()})");
                }

                yield return WaitSeconds(BlinkSettleSeconds);
                ClearCaptureTarget(target);
                CaptureOutcome repeat = FinishCapture(scenario + "-repeat", target, CaptureBounds.Default(), _terminal._uiDocument.rootVisualElement, keepFrame: true);
                AssertAcceptable(repeat);

                /*
                    The compare reads both captures' own pixels with the
                    rasterization-noise budget instead of demanding byte-equal
                    PNGs: the frozen surface's anti-aliased edges re-rasterize
                    within a couple of levels between forced renders (8 pixels
                    of the divider on the D3D12 host, issue #207), while a
                    caret ghost or any real repaint moves pixels by tens of
                    levels and still fails.
                 */
                Assert.That(
                    TerminalSurfaceCapture.DescribeFrameMismatch(_lastOutcome.Frame.Value, repeat.Frame.Value, MaxInvarianceChannelDelta),
                    Is.Null,
                    "The palette render must be blink-invariant with the caret frozen"
                );
            }
            finally
            {
                try
                {
                    cursorFreeze.Dispose();
                }
                finally
                {
                    DetachRenderTarget(target);
                }
            }
        }

        /*
            Selected input text draws on the neutral text-selection color
            (#474), not on the row-selection fill or Unity's default blue. A
            legacy Classic sheet reaches it through its own button hover.
         */
        [UnityTest]
        public IEnumerator CapturesClassicPaletteTextSelection()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true);
            _terminal.SetTheme(DarkThemeName);
            yield return WaitForTheme(DarkThemeName);
            Assert.AreEqual("dark-theme", _terminal.CurrentTheme);
            yield return CapturePaletteTextSelection(nameof(CapturesClassicPaletteTextSelection), new Color32(72, 72, 74, 255));
            Assert.That(_palette._paletteRoot.ClassListContains("dxt-legacy"), Is.True);
        }

        [UnityTest]
        public IEnumerator CapturesClassicDarkQuickLaunchAndHeader()
        {
            yield return CaptureClassicQuickLaunchAndHeader(DarkThemeName, nameof(CapturesClassicDarkQuickLaunchAndHeader));
        }

        [UnityTest]
        public IEnumerator CapturesClassicDraculaQuickLaunchAndHeader()
        {
            yield return CaptureClassicQuickLaunchAndHeader(DraculaThemeName, nameof(CapturesClassicDraculaQuickLaunchAndHeader));
        }

        [UnityTest]
        public IEnumerator CapturesClassicDarkHeaderChips()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, themePackPath: ClassicThemePackPath);
            _terminal.SetTheme(DarkThemeName);
            yield return WaitForTheme(DarkThemeName);
            yield return CaptureHeaderChips(nameof(CapturesClassicDarkHeaderChips));
            Assert.That(_terminal._uiDocument.rootVisualElement.Q("TerminalRoot").ClassListContains("dxt-legacy"), Is.True);
        }

        [UnityTest]
        public IEnumerator CapturesClassicDarkHeaderSearch()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, themePackPath: ClassicThemePackPath);
            _terminal.SetTheme(DarkThemeName);
            yield return WaitForTheme(DarkThemeName);
            yield return CaptureHeaderSearch(nameof(CapturesClassicDarkHeaderSearch));
            Assert.That(_terminal._uiDocument.rootVisualElement.Q("TerminalRoot").ClassListContains("dxt-legacy"), Is.True);
        }

        [UnityTest]
        public IEnumerator CapturesClassicDarkInputStates()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true, themePackPath: ClassicThemePackPath);
            _terminal.SetTheme(DarkThemeName);
            yield return WaitForTheme(DarkThemeName);
            yield return CaptureInputStates(nameof(CapturesClassicDarkInputStates));
            Assert.That(_palette._paletteRoot.ClassListContains("dxt-legacy"), Is.True);
        }

        /*
            F6 (#478): the target states of visual-restore-target-v3 in one
            theme at text size M. The images are compared with the boards by
            eye; the checks pin only that each state was reached.
         */
        [UnityTest]
        public IEnumerator CapturesRestoreTargetsDxDark()
        {
            yield return CaptureRestoreTargets(DxThemePackPath, "dx-dark", nameof(CapturesRestoreTargetsDxDark));
        }

        [UnityTest]
        public IEnumerator CapturesRestoreTargetsDxPaper()
        {
            yield return CaptureRestoreTargets(DxThemePackPath, "dx-paper", nameof(CapturesRestoreTargetsDxPaper));
        }

        [UnityTest]
        public IEnumerator CapturesRestoreTargetsPhosphor()
        {
            yield return CaptureRestoreTargets(DxThemePackPath, "phosphor", nameof(CapturesRestoreTargetsPhosphor));
        }

        [UnityTest]
        public IEnumerator CapturesRestoreTargetsClassicDracula()
        {
            yield return CaptureRestoreTargets(ClassicThemePackPath, DraculaThemeName, nameof(CapturesRestoreTargetsClassicDracula));
        }

        [UnityTest]
        public IEnumerator CapturesRestoreTargetsClassicDark()
        {
            yield return CaptureRestoreTargets(ClassicThemePackPath, DarkThemeName, nameof(CapturesRestoreTargetsClassicDark));
        }

        /*
            F7 (#489): read from the pixels, the echo row draws its command,
            and the time and the text of each row sit on one baseline
            (DESIGN.md 4.6, 5). The lines have no descenders, so the lowest
            ink of each glyph run is its baseline.
         */
        [UnityTest]
        public IEnumerator CapturesDxDarkLogRowBaselines()
        {
            yield return CaptureLogRowBaselines(DxThemePackPath, "dx-dark", nameof(CapturesDxDarkLogRowBaselines));
        }

        [UnityTest]
        public IEnumerator SelectedErrorTextUsesTheLogTheme()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenFull, fontPackPath: TargetFontPackPath, themePackPath: DxThemePackPath);
            yield return CaptureLogSelection("dx-dark-theme", new Color32(255, 255, 255, 31));
            yield return CaptureLogSelection("dx-paper-theme", new Color32(0, 141, 255, 13));
            yield return CaptureLogSelection("phosphor-theme", new Color32(207, 255, 255, 31));
            yield return CaptureLogSelection("dx-high-contrast-theme", new Color32(255, 255, 255, 31));
        }

#if UNITY_6000_3_OR_NEWER
        [UnityTest]
        public IEnumerator EachSelectedLogLineHasAContrastingEdge()
        {
            const string message = "First selected line\nSecond selected line\nThird selected line\nLast selected line";
            yield return SpawnCalibratedTerminal(TerminalState.OpenFull, fontPackPath: TargetFontPackPath, themePackPath: DxThemePackPath);
            _terminal.SetCursorBlinkPaused(true);
            _terminal.SetTheme("dx-dark-theme");
            Terminal.Buffer.Clear();
            Assert.That(Terminal.Buffer.HandleLog(message, TerminalLogType.Error, includeStackTrace: false), Is.True);
            _terminal.RefreshUI();
            yield return SettleRenders();
            TextField field = _terminal._uiDocument.rootVisualElement.Q<TextField>(className: "terminal-output-label--error");
            Assert.That(field, Is.Not.Null);
            Assert.That(field.value, Is.EqualTo(message));
            yield return CaptureNativeSelection(field, "MultilineSelection", new Color32(255, 255, 255, 31), 4.5, minimumLines: 4);
        }
#endif

        [UnityTest]
        public IEnumerator SelectedErrorTextRemainsVisibleInClassic()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenFull);
            yield return CaptureLogSelection("dark-theme", new Color32(124, 167, 225, 26));
        }

        [UnityTest]
        public IEnumerator CapturesClassicDarkLogRowBaselines()
        {
            yield return CaptureLogRowBaselines(ClassicThemePackPath, DarkThemeName, nameof(CapturesClassicDarkLogRowBaselines));
        }

#if UNITY_EDITOR
        /*
            Keep these markers out of the timing and thread-counter runs. Each
            window covers one RefreshUI on a different frame. Allocations in
            rendering, the test driver and other systems stay outside it.
         */
        private static IEnumerator MeasureIdleRefreshFrames(Action refresh, ListView list, ScrollView view)
        {
            const int FrameCount = 30;
            const int WindowCount = FrameCount + 2;
            Action control = Allocation.AllocationAssertions.ForceControlAllocation;
            Allocation.AllocationAssertions.AssertZeroAllocations("T5 idle refresh", refresh);
            Allocation.AllocationAssertions.AssertDetectsAllocation("T5 profiler control", control);
            int[] frames = new int[FrameCount];
            long[] bytes = new long[WindowCount];
            int[] events = new int[WindowCount];
            using Allocation.ProfilerAllocationTrace trace = new Allocation.ProfilerAllocationTrace(WindowCount);
            yield return trace.WaitUntilReady();
            trace.Record(control);
            for (int index = 0; index < FrameCount; ++index)
            {
                yield return null;
                frames[index] = Time.frameCount;
                Assert.That(index == 0 || frames[index - 1] < frames[index], Is.True);
                Assert.That(list.itemsSource.Count, Is.EqualTo(10000));
                TextField tail = list.GetRootElementForIndex(9999)?.Q<TextField>();
                Assert.That(tail, Is.Not.Null);
                Assert.That(tail.value, Is.EqualTo("Item 9999 queued for processing"));
                Assert.That(tail.visible && tail.worldBound.Overlaps(view.contentViewport.worldBound), Is.True);
                trace.Record(refresh);
            }
            trace.Record(control);
            yield return trace.WaitForSamples(WindowCount);
            for (int index = 0; index < WindowCount; ++index)
            {
                (bytes[index], events[index]) = trace.Samples[index];
            }

            TestContext.Out.WriteLine($"T5 idle refresh frames {string.Join(",", frames)}");
            TestContext.Out.WriteLine($"T5 idle profiler bytes {string.Join(",", bytes)}");
            TestContext.Out.WriteLine($"T5 idle profiler events {string.Join(",", events)}");
            Assert.That(0 < events[0] && 0 < events[WindowCount - 1], Is.True, "Both profiler controls must detect allocations.");
            Assert.That(0 < bytes[0] && 0 < bytes[WindowCount - 1], Is.True, "Both profiler controls must report sizes.");
            for (int index = 1; index <= FrameCount; ++index)
            {
                Assert.That(events[index], Is.Zero, $"Idle refresh on frame {frames[index - 1]} allocated {bytes[index]} bytes");
                Assert.That(bytes[index], Is.Zero, $"Idle refresh on frame {frames[index - 1]}");
            }
        }
#endif

#if UNITY_EDITOR
        private void TraceIdleBranches(string scope, Action refresh)
        {
            string[] sections =
            {
                "overhead",
                "palette",
                "window",
                "panels",
                "logs",
                "input",
                "caret",
                "completion",
                "validation",
                "glyphs",
                "highlight",
                "caret-draw",
                "header",
                "hints",
            };
            long[] marks = new long[sections.Length + 1];
            const int samples = 512;
            long[] direct = new long[samples];
            int startFrame = Time.frameCount;
            int collections = GC.CollectionCount(0);
            bool profiling = UnityEngine.Profiling.Profiler.enabled;
            long[][] elapsed = new long[sections.Length][];
            for (int part = 0; part < sections.Length; ++part)
            {
                elapsed[part] = new long[samples];
            }
            for (int run = -32; run < samples; ++run)
            {
                // Alternate the order to give both paths the same position in the pair.
                marks[sections.Length] = -1;
                bool traceFirst = (run & 1) == 0;
                if (traceFirst)
                {
                    _terminal.TraceRefreshSteps(marks);
                }
                long start = Stopwatch.GetTimestamp();
                refresh();
                long total = Stopwatch.GetTimestamp() - start;
                if (!traceFirst)
                {
                    _terminal.TraceRefreshSteps(marks);
                }
                Assert.That(marks[sections.Length], Is.GreaterThan(0), "The whole panel refresh must run");
                if (0 <= run)
                {
                    direct[run] = total;
                    for (int part = 0; part < sections.Length; ++part)
                    {
                        elapsed[part][run] = marks[part + 1] - marks[part];
                    }
                }
            }
            int collected = GC.CollectionCount(0) - collections;
            Assert.That(Time.frameCount, Is.EqualTo(startFrame));
            TestContext.Out.WriteLine($"Refresh context {scope} frame={startFrame} collections={collected} profiler={profiling} focus={_terminal.InputOwnsFocus}");
            TestContext.Out.WriteLine($"Refresh direct {scope} {string.Join(",", direct)}");
            for (int part = 0; part < sections.Length; ++part)
            {
                TestContext.Out.WriteLine($"Refresh {scope} {sections[part]} {string.Join(",", elapsed[part])}");
            }
        }

        private static void TracePanelElements(VisualElement root, int depth)
        {
            TestContext.Out.WriteLine($"T5 element {depth} {root.GetType().Name} {root.name} {root.resolvedStyle.display}");
            for (int i = 0; i < root.hierarchy.childCount; ++i)
            {
                TracePanelElements(root.hierarchy[i], depth + 1);
            }
        }
#endif

        private IEnumerator MeasurePanelOpen(VisualElement root, bool rebuild)
        {
            const int count = 30;
            long[] openings = new long[count];
            long[] frames = new long[count];
            int[] elements = new int[count];
            string label = rebuild ? "rebuild-empty" : "reopen-10000";
            for (int index = -8; index < count; ++index)
            {
                _terminal.SetState(TerminalState.Closed);
                _terminal.StepHeightAnimation(0f);
                _terminal.RefreshUI();
                TerminalSurfaceCapture.ForcePanelRender(root, FirstRenderPasses);
                if (rebuild)
                {
                    _terminal.TeardownUI();
                }
                if (index == 0)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                }

                long begin = Stopwatch.GetTimestamp();
                _terminal.SetState(TerminalState.OpenFull);
                long opened = Stopwatch.GetTimestamp();
                _terminal.StepHeightAnimation(0f);
                _terminal.RefreshUI();
                TerminalSurfaceCapture.ForcePanelRender(root, FirstRenderPasses);
                long rendered = Stopwatch.GetTimestamp();
                if (0 <= index)
                {
                    openings[index] = opened - begin;
                    frames[index] = rendered - begin;
                    elements[index] = CountPanelElements(root);
                }
                yield return null;
                Assert.That(_terminal._commandInput.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                if (rebuild)
                {
                    Assert.That(root.Q<ScrollView>("LogScrollView").contentContainer.childCount, Is.Zero);
                }
                else
                {
                    Assert.That(root.Q<ListView>("LogList").itemsSource.Count, Is.EqualTo(10000));
                    Assert.That(root.Q<ScrollView>("LogScrollView").contentContainer.childCount, Is.InRange(1, 256));
                }
            }
            TestContext.Out.WriteLine($"T5 {label} frequency {Stopwatch.Frequency}");
            TestContext.Out.WriteLine($"T5 {label} open {string.Join(",", openings)}");
            TestContext.Out.WriteLine($"T5 {label} frame {string.Join(",", frames)}");
            TestContext.Out.WriteLine($"T5 {label} elements {string.Join(",", elements)}");
            TestContext.Out.WriteLine($"T5 {label} rows {root.Q<ScrollView>("LogScrollView").contentContainer.childCount}");
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator CapturesDxDarkPaletteTextSelection()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            AttachPalette();
            Assert.AreEqual("dx-dark-theme", _terminal.CurrentTheme);
            yield return CapturePaletteTextSelection(nameof(CapturesDxDarkPaletteTextSelection), new Color32(42, 52, 65, 255));
            Assert.That(_palette._paletteRoot.ClassListContains("dxt-legacy"), Is.False);
        }

        [UnityTest]
        public IEnumerator CapturesDxDarkPaletteSelection()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            AttachPalette();
            RegisterFixtureCommands(CaptureCommandNames);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteQuery;
            yield return WaitForPaletteRows(PaletteQuery);

            yield return CapturePaletteSurface(nameof(CapturesDxDarkPaletteSelection));
            AssertAcceptable(_lastOutcome);
            Assert.AreEqual("dx-dark-theme", _terminal.CurrentTheme);
            VisualElement selected = _palette._rows[0];
            Assert.That(selected.ClassListContains("palette-row-selected"));
            Assert.AreEqual(1f, selected.resolvedStyle.borderTopWidth);
            Assert.AreEqual((Color)new Color32(52, 126, 82, 255), selected.resolvedStyle.borderTopColor);
        }

        [UnityTest]
        public IEnumerator CapturesDxDarkHeaderChips()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            Assert.AreEqual("dx-dark-theme", _terminal.CurrentTheme);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();
            yield return CaptureHeaderChips(nameof(CapturesDxDarkHeaderChips));
        }

        [UnityTest]
        public IEnumerator CapturesDxDarkHeaderSearch()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            Assert.AreEqual("dx-dark-theme", _terminal.CurrentTheme);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();
            yield return CaptureHeaderSearch(nameof(CapturesDxDarkHeaderSearch));
        }

        [UnityTest]
        public IEnumerator CapturesDxDarkInputStates()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            AttachPalette();
            Assert.AreEqual("dx-dark-theme", _terminal.CurrentTheme);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();
            yield return CaptureInputStates(nameof(CapturesDxDarkInputStates));
        }

        [UnityTest]
        public IEnumerator CapturesQuickLaunchStates()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            AttachPalette();
            TerminalFontPack fontPack = LoadPack<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
            _terminal.SetFont(fontPack._fonts[0]);

            CommandBuilder spawn = CommandBuilder
                .Create("spawn", "Spawns enemies at a point with a deliberately long description that truncates in the help column")
                .Group("Combat")
                .Contexts(CommandExecutionContextSets.All)
                .Arg<string>("prefab", spec =>
                {
                    return spec.Required()
                        .Choices("goblin", "ghoul", "golem")
                        .DescribeChoices(value =>
                        {
                            return value switch
                            {
                                "goblin" => "HP 30",
                                "ghoul" => "HP 55",
                                _ => "HP 400",
                            };
                        });
                })
                .Arg<int>("count", spec =>
                {
                    return spec.Range(1, 50).Default(1);
                })
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True);
            Assert.That(Terminal.Shell.AddCommand("heal", _ => { }, help: "Restores player health"), Is.True);
            Terminal.Shell.RunCommand("spawn goblin 3");
            Terminal.Shell.RunCommand("heal");

            _palette.Open();
            yield return SettleRenders();
            Assert.That(_palette._recentMode, Is.True);
            Assert.That(_palette._paletteRoot.Q<Label>("PalettePrompt").worldBound.xMin, Is.GreaterThanOrEqualTo(_palette._paletteRoot.Q("PaletteInputContainer").worldBound.xMin));
            Assert.That(_palette._paletteRoot.Q("PaletteInputContainer").resolvedStyle.height, Is.EqualTo(44f).Within(1f));
            Assert.That(_palette._rows[0].resolvedStyle.height, Is.EqualTo(40f).Within(1f));
            Assert.That(_palette._footer.resolvedStyle.fontSize, Is.EqualTo(11f).Within(0.5f));
            yield return CapturePaletteSurface(nameof(CapturesQuickLaunchStates) + "-recent", ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _palette._input.value = "spaw";
            yield return WaitForPaletteRows("spaw");
            yield return SettleRenders();
            yield return CapturePaletteSurface(nameof(CapturesQuickLaunchStates) + "-search", ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _palette._paletteRoot.RemoveFromClassList("dx-dark-theme");
            _palette._paletteRoot.AddToClassList("dx-paper-theme");
            _palette._input.value = "spawn gob";
            yield return WaitForPaletteRows("spawn gob");
            yield return SettleRenders();
            Assert.That(_palette._signature.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            yield return CapturePaletteSurface(nameof(CapturesQuickLaunchStates) + "-arg-paper", ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _palette._paletteRoot.RemoveFromClassList("dx-paper-theme");
            _palette._paletteRoot.AddToClassList("phosphor-theme");
            _palette._input.value = "spawn goblin 80";
            yield return SettleRenders();
            Assert.That(_palette.Submit(), Is.False);
            yield return SettleRenders();
            Assert.That(_palette._footer.text, Is.EqualTo("Edit the line to retry"));
            yield return CapturePaletteSurface(nameof(CapturesQuickLaunchStates) + "-err-phosphor", ArgumentCaptureWidth, ArgumentCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator CapturesDefaultThemeSurface()
        {
            yield return SpawnTerminal(useEditorDefaults: true);
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForTerminalInputVisible();

            Terminal.Log("capture-themes ready");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(nameof(CapturesDefaultThemeSurface), CaptureBounds.Default(), TerminalBandRegion());
            AssertAcceptable(_lastOutcome);
            Assert.AreEqual("dx-dark-theme", _terminal.CurrentTheme);
        }
#endif

        private static Rect InkRegion(VisualElement row, VisualElement box, float pixelsPerPoint)
        {
            Rect rowBound = row.worldBound;
            Rect boxBound = box.worldBound;
            return Rect.MinMaxRect(boxBound.xMin * pixelsPerPoint, rowBound.yMin * pixelsPerPoint, boxBound.xMax * pixelsPerPoint, rowBound.yMax * pixelsPerPoint);
        }

        private static float NativeEchoFontSize(VisualElement row)
        {
            return TerminalUIChromeTests.NativeLogText(row).resolvedStyle.fontSize;
        }

        /*
            Light/dark scenario coverage: one run per theme from the shipped
            Medium pack, and both captures must render distinct backgrounds so
            a theme sheet that silently fails to apply cannot pass.
         */
        [UnityTest]
        public IEnumerator CapturesLightAndDarkThemeSurfaces()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall);
            Terminal.Log("capture-themes ready");
            Terminal.Log(WrappedLine);
            _terminal.SetCursorBlinkPaused(true);
            Rect band = TerminalBandRegion();
            List<CaptureOutcome> themed = new List<CaptureOutcome>(2);
            VisualElement container = _terminal._uiDocument.rootVisualElement.Q("TerminalContainer");
            yield return CaptureThemedSurface(LightThemeName, LightScenarioName, themed, band);
            Assert.AreEqual(new Color(245f / 255f, 245f / 255f, 245f / 255f, 0.7f), container.resolvedStyle.backgroundColor);
            yield return CaptureThemedSurface(DarkThemeName, DarkScenarioName, themed, band);
            Assert.AreEqual(new Color(28f / 255f, 28f / 255f, 30f / 255f, 0.9f), container.resolvedStyle.backgroundColor);
            AssertAcceptable(themed[0]);
            AssertAcceptable(themed[1]);

            /*
                The distinct-background assert reads the modal color of the
                terminal band, the surface the package actually paints. The
                whole frame is not that surface: the capture target's cleared
                remainder keeps the clear color, which here is black - it
                merges with the dark theme's band and swamps the light
                theme's, so a whole-frame modal read answered #000000 for
                both themes on the D3D12 host while both bands rendered
                correctly (issue #207). The manifest records the region next
                to every themed capture.
             */
            CapturePixelMetrics light = themed[0].Metrics;
            CapturePixelMetrics dark = themed[1].Metrics;
            bool distinctBackground = light.BackgroundRed != dark.BackgroundRed || light.BackgroundGreen != dark.BackgroundGreen || light.BackgroundBlue != dark.BackgroundBlue;
            Assert.IsTrue(
                distinctBackground,
                "The light and dark themes must render distinct backgrounds: "
                    + $"light #{light.BackgroundRed:X2}{light.BackgroundGreen:X2}{light.BackgroundBlue:X2} vs "
                    + $"dark #{dark.BackgroundRed:X2}{dark.BackgroundGreen:X2}{dark.BackgroundBlue:X2}"
            );
        }

        [UnityTest]
        public IEnumerator CapturesTerminalUIInspectorSurface()
        {
            if (!EditorInspectorCapture.IsSupported)
            {
                Assert.Ignore(EditorInspectorCapture.UnsupportedReason);
            }

            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, useEditorDefaults: true);
            yield return CaptureInspectorSurface(nameof(CapturesTerminalUIInspectorSurface), _terminal);
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator CapturesThemePackInspectorSurface()
        {
            if (!EditorInspectorCapture.IsSupported)
            {
                Assert.Ignore(EditorInspectorCapture.UnsupportedReason);
            }

            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, useEditorDefaults: true);
            yield return CaptureInspectorSurface(nameof(CapturesThemePackInspectorSurface), LoadPack<TerminalThemePack>(DxThemePackPath));
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator CapturesFontPackInspectorSurface()
        {
            if (!EditorInspectorCapture.IsSupported)
            {
                Assert.Ignore(EditorInspectorCapture.UnsupportedReason);
            }

            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, useEditorDefaults: true);
            yield return CaptureInspectorSurface(nameof(CapturesFontPackInspectorSurface), LoadPack<TerminalFontPack>(TargetFontPackPath));
            AssertAcceptable(_lastOutcome);
        }

        [UnityTest]
        public IEnumerator CapturesPaletteAndAssetInspectorSurfaces()
        {
            if (!EditorInspectorCapture.IsSupported)
            {
                Assert.Ignore(EditorInspectorCapture.UnsupportedReason);
            }

            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, useEditorDefaults: true);
            CommandPaletteUI palette = _surfaceObject.AddComponent<CommandPaletteUI>();
            palette._uiDocument = _terminal._uiDocument;
            palette._themePack = _terminal._themePack;
            TerminalThemeAsset theme = TerminalThemeAsset.CreateSemantic();
            TerminalBuildProfile build = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            try
            {
                yield return CaptureInspectorSurface("CapturesQuickLaunchInspector", palette);
                yield return CaptureInspectorSurface("CapturesSemanticThemeInspector", theme);
                yield return CaptureInspectorSurface("CapturesBuildProfileInspector", build);
            }
            finally
            {
                Object.Destroy(theme);
                Object.Destroy(build);
            }
        }

        /*
            Negative control: a render target cleared to transparent and fed
            by no panel content must fail the bounds. This pins that the
            harness can reject blank output instead of approving every
            capture.
         */
        [UnityTest]
        public IEnumerator BlankRenderFailsBounds()
        {
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();

            /*
                The blank control renders no panel content at all, so the
                cleared target must stay blank through the settle and fail
                the bounds. It shares the standard target factory so the
                manifest records the same resolution provenance as every
                other capture.
             */
            RenderTexture target = CreateRenderTarget(nameof(BlankRenderFailsBounds));
            _panelSettings.targetTexture = target;

            try
            {
                yield return SettleRenders();
                _lastOutcome = FinishCapture(nameof(BlankRenderFailsBounds), target, CaptureBounds.Default(), null);
            }
            finally
            {
                DetachRenderTarget(target);
            }

            Assert.That(_lastOutcome.Violations, Is.Not.Empty, "A blank render must violate the capture bounds");
            Assert.IsFalse(_lastOutcome.Manifest.Complete, "A blank render must record an incomplete manifest");
        }

        /*
            First palette interaction (the PLAN "first palette interaction"
            gate): the palette must be rendered and focused on the first frame
            the panel renders after the opening input, with no preparation
            frame and no terminal animation in the way.

            The unit is one render pass, not one frame: the panel renders on
            demand, so how many frames pass before the game view repaints is
            editor behavior, while "the first rendered frame" is a property of
            the package. Each read clears the target, drives exactly one
            Repaint+Render pass, and reads the pixels back.

            "Rendered" is measured against the frame the same fixture renders
            once it has settled (the harness default of several passes), not
            against a flat pixel floor: the first pass must be at least as rich
            as the settled frame, so a first frame that painted only chrome
            fails. The fixture also warms the font atlas through the terminal,
            so the first-frame claim covers the palette's own surface rather
            than glyph-atlas growth.

            The fixture is a session that has used the terminal and closed it,
            not a never-opened one: that resolves the shipped theme font (the
            palette reads the terminal's resolved font) and leaves the shared
            document root clamped to the closed window, so the measurement also
            covers the palette restoring automatic root height before its first
            render. The terminal is fully closed, so no slide animation is in
            flight.

            The blank controls prove the pixels belong to the palette: a closed
            terminal renders nothing, and detaching the palette on close empties
            the frame again. Focus is asserted in the frame that processes the
            input and again after a frame boundary, so a later focus steal fails
            too. The reopen frame must render exactly like the first open; the
            pixel proof needs the caret freeze, and falls back to the frame
            metrics when a host cannot freeze the caret.

            The panel is given a frame boundary after the capture target
            attaches, and must measure the target's width before the palette
            opens. UITK re-measures a retargeted panel on its next update, and
            a palette opened inside the same frame lays out against the stale
            panel size - the D3D12 host rendered the whole palette at the
            stale 1106x573 layout squeezed into the fresh 397x489 target, so
            the cold open could never match the warm one (issue #207). In a
            real session the palette opens against an already-sized panel, so
            the settle reproduces the product sequence instead of weakening
            the claim.

            The controls record no manifest: an incomplete capture is only legal
            for a registered negative-control scenario, and these names are
            measurements, not screenshots (nothing baselines them).
         */
        [UnityTest]
        public IEnumerator CapturesFirstPaletteInteractionFrame()
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true);
            RegisterFixtureCommands(CaptureCommandNames);
            _terminal.Close();
            yield return WaitForTerminalClosed();
            string scenario = nameof(CapturesFirstPaletteInteractionFrame);
            RenderTexture target = AttachRenderTarget(scenario, PinnedCaptureWidth, PinnedCaptureHeight);
            try
            {
                yield return WaitForPanelMeasuredToTarget();
                CapturePixelMetrics closed = CaptureRender(target, scenario + "-closed");
                AssertRendersNothing(closed, "a closed terminal renders nothing");

                _palette.Open();
                _firstInteractionCaretFreeze = TerminalSurfaceCapture.FreezeCursor(_palette._input);
                AssertInputOwnsFocus("the palette input owns focus in the frame the input is processed");
                TerminalSurfaceCapture.CapturedFrame firstFrame = CaptureRenderFrame(target, scenario);
                AssertPaletteInputVisible("open");
                CapturePixelMetrics settledFrame = CaptureSettledRender(target, scenario + "-settled");
                AssertFrameComplete(firstFrame.Metrics, settledFrame, "first palette interaction");

                /*
                    A focus steal, a deferred re-layout, or a palette that
                    detaches itself would all land after the opening frame.
                 */
                yield return null;
                AssertInputOwnsFocus("the palette input still owns focus on the next frame");
                CapturePixelMetrics nextFrame = CaptureRender(target, scenario + "-next");
                AssertPaletteInputVisible("next frame");
                AssertFrameComplete(nextFrame, settledFrame, "next palette frame");

                _palette.Close();
                CapturePixelMetrics afterClose = CaptureRender(target, scenario + "-after-close");
                AssertRendersNothing(afterClose, "closing the palette detaches it, so the next render is empty");

                _palette.Open();
                AssertInputOwnsFocus("the reopened palette input owns focus immediately");
                TerminalSurfaceCapture.CapturedFrame reopenFrame = CaptureRenderFrame(target, scenario + "-reopen");
                AssertPaletteInputVisible("reopen");
                CapturePixelMetrics reopenSettled = CaptureSettledRender(target, scenario + "-reopen-settled");
                AssertFrameComplete(reopenFrame.Metrics, reopenSettled, "reopened palette");
                AssertRendersIdentically(firstFrame, reopenFrame);

                WriteFrameTimingManifest(scenario, firstFrame.Metrics, FirstFrameViolations(firstFrame.Metrics, settledFrame), warm: false);
                WriteFrameTimingManifest(scenario + "-reopen", reopenFrame.Metrics, FirstFrameViolations(reopenFrame.Metrics, reopenSettled), warm: true);
            }
            finally
            {
                try
                {
                    _firstInteractionCaretFreeze?.Dispose();
                    _firstInteractionCaretFreeze = null;
                }
                finally
                {
                    DetachRenderTarget(target);
                }
            }
        }

        /*
            The terminal's painted band, in the readback's row space. Themed
            captures are judged inside this band because the rest of the frame
            is the capture target's cleared remainder, whose color belongs to
            the host harness and not the product - black here, where it merges
            with the dark theme and swamps the light one (issue #207).

            Coordinates: UI Toolkit worldBound counts points downward from
            the panel's top-left, while GetPixels32 (what the metrics read)
            counts rows from the visual bottom - the PNGs the harness writes
            look upright because EncodeToPNG applies that flip on encode. The
            band's row range is therefore measured from the target height,
            panel points map to pixels through the panel scale, and the
            region is clamped to the target.
         */
        private Rect TerminalBandRegion()
        {
            /*
                Themed captures attach a Screen-sized target, so the clamp uses
                Screen, not the capture fields: this runs before any target
                attach, and ResolvePixelRegion clamps the region against the
                actual readback anyway.
             */
            float scale = _panelSettings != null ? _panelSettings.scale : 1f;
            Rect points = _terminal._uiDocument.rootVisualElement.worldBound;
            float pixelWidth = points.width * scale;
            float pixelX = points.x * scale;
            float pixelTop = points.y * scale;
            float pixelBottom = pixelTop + points.height * scale;
            float screenTop = 0f;
            float screenBottom = Screen.height;
            Rect region = Rect.MinMaxRect(
                Mathf.Max(pixelX, 0f),
                Mathf.Max(screenBottom - pixelBottom, screenTop),
                Mathf.Min(pixelX + pixelWidth, Screen.width),
                Mathf.Min(screenBottom - pixelTop, screenBottom)
            );
            Assert.GreaterOrEqual(
                region.width,
                1f,
                "The open terminal paints a measurable band to read theme pixels from: "
                    + $"worldBound={FormatBound(_terminal._uiDocument.rootVisualElement)} "
                    + $"scale={scale:0.###} screen={Screen.width}x{Screen.height} "
                    + $"region={region}"
            );
            Assert.GreaterOrEqual(
                region.height,
                1f,
                "The open terminal paints a measurable band to read theme pixels from: "
                    + $"worldBound={FormatBound(_terminal._uiDocument.rootVisualElement)} "
                    + $"scale={scale:0.###} screen={Screen.width}x{Screen.height} "
                    + $"region={region}"
            );
            return region;
        }

        private IEnumerator SpawnTerminal(float? panelScale = null, string fontPackPath = FontPackPath, bool useEditorDefaults = false, string themePackPath = ThemePackPath)
        {
            _diagnosticsSuffix = string.Empty;
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();

            /*
                A runtime-created PanelSettings carries no theme style sheet;
                without one the panel lays out but never renders pixels ("No
                Theme Style Sheet set" warning). The package's own base sheet
                gives the fixture the real shipped look.
             */
            _panelSettings.themeStyleSheet = LoadPack<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");

            /*
                The panel freezes its scale at creation, so a variant scale
                must land before the document goes live.
             */
            if (panelScale.HasValue)
            {
                _panelSettings.scale = panelScale.Value;
            }

            _surfaceObject = new GameObject("T4CaptureTerminal");
            _surfaceObject.SetActive(false);
            UIDocument document = _surfaceObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
#if UNITY_EDITOR
            if (useEditorDefaults)
            {
                _terminal = UnityEditor.ObjectFactory.AddComponent<TerminalUI>(_surfaceObject);
                _surfaceObject.GetComponent<Persistence.TerminalThemePersister>().enabled = false;
            }
            else
#endif
            {
                _terminal = _surfaceObject.AddComponent<TerminalUI>();
                _terminal._themePack = LoadPack<TerminalThemePack>(themePackPath);
            }
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal._fontPack = LoadPack<TerminalFontPack>(fontPackPath);
            _tracker = _surfaceObject.AddComponent<StartTracker>();
            _surfaceObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return _tracker.Started;
            });
            TerminalSession.Current.Buffer = new CommandLog(_terminal._logBufferSize, _terminal._ignoredLogTypes, static () =>
            {
                return new DateTime(2000, 1, 1, 12, 34, 56, DateTimeKind.Utc);
            }) { StackTraceMode = Terminal.Buffer.StackTraceMode };
        }

        private IEnumerator SpawnCalibratedTerminal(
            TerminalState state,
            bool withPalette = false,
            float? panelScale = null,
            string fontPackPath = FontPackPath,
            string themePackPath = ThemePackPath
        )
        {
            /*
                The host game view's zoom and Retina backing decide how many
                capture pixels one panel point gets. Measure the live panel
                against the frame it renders into and record the verdict in
                the manifest; scenario layouts that stay inside the small
                state capture cleanly at any stretch factor.
             */
            yield return SpawnTerminal(panelScale, fontPackPath, themePackPath: themePackPath);
            if (withPalette)
            {
                AttachPalette();
            }

            _terminal.SetState(state);
            yield return WaitForTerminalInputVisible();
        }

        private void AttachPalette()
        {
            _palette = _surfaceObject.AddComponent<CommandPaletteUI>();
            _palette._uiDocument = _terminal._uiDocument;
            _palette._themePack = _terminal._themePack;
        }

        private IEnumerator WaitForTerminalInputVisible()
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The terminal input field exists after the terminal opens");
            Assert.AreEqual(DisplayStyle.Flex, _terminal._commandInput.resolvedStyle.display, "The terminal input is visible after the terminal opens");
        }

        private IEnumerator WaitForCompletionHints(string query)
        {
            TextField field = _terminal._commandInput;
            TextSelectionFixture.PrepareCaret(field);
            ListView list = _terminal.CompletionList;
            string token = query[(query.LastIndexOf(' ') + 1)..];
            bool HasVisibleMatch()
            {
                VisualElement row = list.Q(className: "autocomplete-item-selected");
                Label label = row?.Q<Label>("CompletionName");
                ScrollView scroll = list.Q<ScrollView>();
                return list.resolvedStyle.display == DisplayStyle.Flex
                    && label != null
                    && scroll != null
                    && 0f < label.worldBound.width
                    && scroll.contentViewport.worldBound.Contains(label.worldBound.center)
                    && label.text.Contains(token, StringComparison.OrdinalIgnoreCase);
            }

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (field.cursorIndex != query.Length || !HasVisibleMatch()))
            {
                field.SelectRange(query.Length, query.Length);
                yield return null;
            }

            Assert.That(field.cursorIndex, Is.EqualTo(query.Length));
            Assert.That(HasVisibleMatch(), Is.True, $"A visible selected row matches '{query}'");
        }

        private IEnumerator WaitForLogScrollSettled()
        {
            ScrollView LogView()
            {
                return _terminal._uiDocument.rootVisualElement.Q("LogScrollView") as ScrollView;
            }

            /*
                The runtime scroll-to-end pin is one-shot, so require two
                consecutive stable frames: a late re-layout that grows the
                scroll extent must not slip through between pin and capture.
             */
            int frameBudget = FrameBudget;
            bool settledOnce = false;
            while (0 < frameBudget--)
            {
                Scroller scroller = LogView()?.verticalScroller;
                bool settled = scroller != null && 0f < scroller.highValue && scroller.highValue - 0.5f <= scroller.value;
                if (settled && settledOnce)
                {
                    break;
                }

                settledOnce = settled;
                yield return null;
            }

            Scroller verticalScroller = LogView()?.verticalScroller;
            Assert.That(verticalScroller != null, "The log scroll view exposes a vertical scroller");
            Assert.Greater(verticalScroller.highValue, 0f, "The log content overflows the log view so the scrollbar engages");
            Assert.Less(verticalScroller.highValue - verticalScroller.value, 0.5f, "The log view settled at the scrolled-to-end position");
        }

        private IEnumerator WaitForPaletteRows(string query)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (_palette._matchNames.Count == 0 || _palette._rows.Count == 0))
            {
                yield return null;
            }

            Assert.That(0 < _palette._matchNames.Count, $"Palette matched commands for query '{query}'");
            Assert.That(0 < _palette._rows.Count, "Palette built result rows for the query");
        }

        /*
            Closed readiness: IsClosed also requires the window height to
            converge, so polling it (plus the hidden input container) lands
            the capture after the final closed layout, not the transition
            frame.
         */
        private IEnumerator WaitForTerminalClosed()
        {
            VisualElement inputContainer()
            {
                return _terminal._uiDocument.rootVisualElement.Q("InputContainer");
            }

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (!_terminal.IsClosed || inputContainer() == null || inputContainer().resolvedStyle.display != DisplayStyle.None))
            {
                yield return null;
            }

            Assert.IsTrue(_terminal.IsClosed, "The terminal reached the closed state");
            VisualElement closedInputContainer = inputContainer();
            Assert.That(closedInputContainer != null, "The input container exists after the terminal closes");
            Assert.AreEqual(DisplayStyle.None, closedInputContainer.resolvedStyle.display, "The terminal input is hidden after the terminal closes");
        }

        private IEnumerator CaptureSurface(string scenario, CaptureBounds bounds)
        {
            yield return CaptureSurface(scenario, bounds, Screen.width, Screen.height, null);
        }

        private IEnumerator CaptureSurface(string scenario, CaptureBounds bounds, Rect metricsRegion)
        {
            yield return CaptureSurface(scenario, bounds, Screen.width, Screen.height, metricsRegion);
        }

        private IEnumerator CaptureSurface(string scenario, CaptureBounds bounds, int width, int height, Rect? metricsRegion = null, bool keepFrame = false)
        {
            RenderTexture target = AttachRenderTarget(scenario, width, height);
            try
            {
                yield return SettleRenders();
                _lastOutcome = FinishCapture(scenario, target, bounds, _terminal._uiDocument.rootVisualElement, metricsRegion, keepFrame);
            }
            finally
            {
                DetachRenderTarget(target);
            }
        }

        /*
            Single-capture variant of the palette freeze sequence: both the
            palette caret freeze and the terminal caret pause apply before
            the settle; whether the freeze engaged is recorded in the
            manifest diagnostics, and the baseline gate only runs on the
            pinned host where it engages.
         */
        private IEnumerator CapturePaletteSurface(string scenario)
        {
            yield return CapturePaletteSurface(scenario, Screen.width, Screen.height);
        }

        private IEnumerator CapturePaletteSurface(string scenario, int width, int height, bool keepFrame = false)
        {
            RenderTexture target = AttachRenderTarget(scenario, width, height);
            TerminalSurfaceCapture.CursorFreezeScope cursorFreeze = TerminalSurfaceCapture.FreezeCursor(_palette._input);
            try
            {
                _terminal.SetCursorBlinkPaused(true);
                _diagnosticsSuffix = "cursorFreeze=" + cursorFreeze.Describe();
                yield return SettleRenders();
                _lastOutcome = FinishCapture(scenario, target, CaptureBounds.Default(), _terminal._uiDocument.rootVisualElement, keepFrame: keepFrame);
            }
            finally
            {
                try
                {
                    cursorFreeze.Dispose();
                }
                finally
                {
                    DetachRenderTarget(target);
                }
            }
        }

        /*
            A legacy-only Classic sheet draws the Dx Dark structure through
            LegacyColors.uss (#475): raised chips with status glyphs, then
            Quick launch with its prompt, input border and row selection, then
            the failed-run error block.
         */
        private IEnumerator CaptureClassicQuickLaunchAndHeader(string friendlyTheme, string scenario)
        {
            yield return SpawnCalibratedTerminal(TerminalState.OpenSmall, withPalette: true, themePackPath: ClassicThemePackPath);
            _terminal.SetTheme(friendlyTheme);
            yield return WaitForTheme(friendlyTheme);
            Terminal.Log("capture-classic ready");
            Terminal.Log(TerminalLogType.Warning, "capture-classic warning line");
            Terminal.Log(TerminalLogType.Error, "capture-classic error line");
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(scenario + "Header", CaptureBounds.Default(), TerminalBandRegion());
            AssertAcceptable(_lastOutcome);
            Assert.That(_terminal._uiDocument.rootVisualElement.Q("TerminalRoot").ClassListContains("dxt-legacy"), Is.True);

            RegisterFixtureCommands(CaptureCommandNames);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteQuery;
            yield return WaitForPaletteRows(PaletteQuery);
            yield return CapturePaletteSurface(scenario + "QuickLaunch");
            AssertAcceptable(_lastOutcome);
            Assert.That(_palette._paletteRoot.ClassListContains("dxt-legacy"), Is.True);
            Assert.That(_palette._rows[0].ClassListContains("palette-row-selected"), Is.True);

            _palette._input.value = PaletteEmptyQuery;
            yield return SettleRenders();
            Assert.That(_palette.Submit(), Is.False, "An unknown command fails and shows the error block");
            yield return SettleRenders();
            Assert.That(_palette._feedback.ClassListContains("palette-feedback--error"), Is.True);
            yield return CapturePaletteSurface(scenario + "Error");
            AssertAcceptable(_lastOutcome);
        }

        /*
            The terminal states first: the Log tab with the typed line focused,
            then Warnings and Messages off. Quick launch follows with the
            terminal closed: empty (Recent), a typed prefix, the prefix
            selected, the second row, and an unknown word after Enter.
         */
        private IEnumerator CaptureRestoreTargets(string themePackPath, string friendlyTheme, string scenario)
        {
            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, themePackPath: themePackPath);
            AttachPalette();
            _terminal.SetFont(_terminal._fontPack._fonts[0]);
            _terminal.SetTextSize(TerminalTextSize.Medium);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForTerminalInputVisible();
            yield return SettleRenders();

            /*
                Ask after the open, then check the class the root draws: the
                open must end on the requested theme. #494 keeps a pre-open
                ask alive through the first build; this order pins the
                post-open ask on top of it.
             */
            _terminal.SetTheme(friendlyTheme);
            yield return WaitForTheme(friendlyTheme);
            _terminal.RefreshUI();
            yield return SettleRenders();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            string theme = _terminal.CurrentTheme;
            Assert.That(root.Q("TerminalRoot").ClassListContains(theme), Is.True, $"The terminal draws {theme}");
            Assert.AreEqual(TerminalTextSize.Medium, _palette.CurrentTextSize, "Quick launch follows the terminal text size");

            RegisterFixtureCommands(CaptureCommandNames);
            CommandBuilder spawn = CommandBuilder
                .Create("spawn", "Spawns enemies at a point")
                .Arg<string>("prefab", spec =>
                {
                    return spec.Required().Choices("goblin", "ghoul", "golem");
                })
                .Arg<int>("count", spec =>
                {
                    return spec.Range(1, 50).Default(1);
                })
                .Handler(
                    (_, arguments) =>
                    {
                        Terminal.Log(TerminalLogType.Message, $"Spawned {arguments.Get<int>("count")} x {arguments.Get<string>("prefab")}");
                    }
                );
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True);
            Terminal.Log("Scene \"Arena_02\" loaded in 412 ms");
            RunTerminalLine(_terminal, "spawn goblin 3");
            Terminal.Log(TerminalLogType.Warning, "NavMesh agent \"Grunt (2)\" is off the mesh; snapping to the nearest point");
            Terminal.Log(TerminalLogType.Error, "NullReferenceException: Weapon.Fire () at Assets/Scripts/Weapon.cs:88");
            RunTerminalLine(_terminal, CaptureCommandNames[0]);
            Terminal.Log("Checkpoint saved");

            TextField field = _terminal._commandInput;
            field.value = TargetInputLine;
            field.Focus();
            TextSelectionFixture.PrepareCaret(field);
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && field.cursorIndex != TargetInputLine.Length)
            {
                field.SelectRange(TargetInputLine.Length, TargetInputLine.Length);
                yield return null;
            }

            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(scenario + "-terminal", CaptureBounds.Default(), TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
            Assert.That(field.cursorIndex, Is.EqualTo(TargetInputLine.Length), "The caret ends the typed line");

            SubmitButtons(root, new[] { "LogWarnings", "LogMessages" });
            yield return WaitSeconds(SimulatedClickSeconds);
            yield return SettleRenders();
            yield return CaptureSurface(scenario + "-terminal-chips-off", CaptureBounds.Default(), TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
            Assert.That(root.Q<Button>("LogWarnings").ClassListContains("terminal-type-chip--excluded"), Is.True);
            Assert.That(root.Q<Button>("LogMessages").ClassListContains("terminal-type-chip--excluded"), Is.True);

            _terminal.SetState(TerminalState.Closed);
            yield return WaitForTerminalClosed();
            _palette.Open();
            yield return SettleRenders();
            Assert.That(_palette._paletteRoot.ClassListContains(theme), Is.True, $"Quick launch draws {theme}");
            Assert.That(_palette._recentMode, Is.True, "Empty Quick launch lists Recent");
            yield return CapturePaletteSurface(scenario + "-ql-empty", TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _palette._input.value = PaletteQuery;
            yield return WaitForPaletteRows(PaletteQuery);
            yield return SelectPaletteQuery(PaletteQuery.Length);
            Assert.That(_palette._rows[0].ClassListContains("palette-row-selected"), Is.True);
            yield return CapturePaletteSurface(scenario + "-ql-prefix", TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
            Assert.That(_palette._input.selectIndex, Is.EqualTo(PaletteQuery.Length), "The caret stayed collapsed through the capture");

            yield return SelectPaletteQuery(0);
            yield return CapturePaletteSurface(scenario + "-ql-text-selected", TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
            Assert.That(_palette._input.selectIndex, Is.Zero, "The query stayed selected through the capture");

            _palette._input.value = SecondRowQuery;
            yield return SettleRenders();
            Assert.That(_palette.MoveSelection(1), Is.True, "Down moves to the second row");
            yield return SettleRenders();
            Assert.That(_palette._rows[1].ClassListContains("palette-row-selected"), Is.True);
            yield return CapturePaletteSurface(scenario + "-ql-second-row", TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);

            _palette._input.value = UnknownWordQuery;
            yield return SettleRenders();
            Assert.That(_palette.Submit(), Is.False, "An unknown word fails and shows the error block");
            yield return SettleRenders();
            Assert.That(_palette._feedback.ClassListContains("palette-feedback--error"), Is.True);
            yield return CapturePaletteSurface(scenario + "-ql-no-match", TargetCaptureWidth, TargetCaptureHeight);
            AssertAcceptable(_lastOutcome);
        }

        private IEnumerator CaptureLogRowBaselines(string themePackPath, string friendlyTheme, string scenario)
        {
            yield return SpawnTerminal(fontPackPath: TargetFontPackPath, themePackPath: themePackPath);
            _terminal.SetFont(_terminal._fontPack._fonts[0]);
            _terminal.SetTextSize(TerminalTextSize.Medium);
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForTerminalInputVisible();
            yield return SettleRenders();
            _terminal.SetTheme(friendlyTheme);
            yield return WaitForTheme(friendlyTheme);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q("TerminalRoot").ClassListContains(_terminal.CurrentTheme), Is.True, $"The terminal draws {_terminal.CurrentTheme}");

            Terminal.Buffer.Clear();
            CommandBuilder heal = CommandBuilder
                .Create("heal", "Restores health")
                .Arg<int>("amount", spec =>
                {
                    return spec.Range(1, 99).Default(1);
                })
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(heal, out _), Is.True);
            RunTerminalLine(_terminal, BaselineEcho);
            Terminal.Log(BaselineMessage);
            _terminal.SetCursorBlinkPaused(true);
            _terminal.RefreshUI();
            yield return SettleRenders();
            VisualElement content = root.Q<ScrollView>("LogScrollView").contentContainer;
            Assert.That(content.childCount, Is.EqualTo(2), "The log holds the echo and the message");

            yield return CaptureSurface(scenario, CaptureBounds.Default(), TargetCaptureWidth, TargetCaptureHeight, keepFrame: true);
            AssertAcceptable(_lastOutcome);
            TerminalSurfaceCapture.CapturedFrame frame = _lastOutcome.Frame.Value;
            float pixelsPerPoint = frame.Width / root.panel.visualTree.worldBound.width;
            VisualElement echoRow = content[0];
            VisualElement messageRow = content[1];
            string boxes = TerminalUIChromeTests.DescribeLogRow(echoRow) + TerminalUIChromeTests.DescribeLogRow(messageRow);
            bool echoTimeFound = TryReadInk(frame, InkRegion(echoRow, echoRow.Q("TerminalLogTime"), pixelsPerPoint), out RectInt echoTime);
            bool echoTextFound = TryReadInk(frame, InkRegion(echoRow, echoRow.Q<TextField>(), pixelsPerPoint), out RectInt echoText);
            bool messageTimeFound = TryReadInk(frame, InkRegion(messageRow, messageRow.Q("TerminalLogTime"), pixelsPerPoint), out RectInt messageTime);
            bool messageTextFound = TryReadInk(frame, InkRegion(messageRow, messageRow.Q<TextField>(), pixelsPerPoint), out RectInt messageText);
            string report =
                $"{_terminal.CurrentTheme} at {pixelsPerPoint:0.###} px/pt: echo time {FormatInk(echoTimeFound, echoTime)}, echo text {FormatInk(echoTextFound, echoText)}, "
                + $"message time {FormatInk(messageTimeFound, messageTime)}, message text {FormatInk(messageTextFound, messageText)}{boxes}";
            TestContext.WriteLine(report);

            float fontSize = NativeEchoFontSize(echoRow);
            float minimumEchoWidth = (BaselineEcho.Length - 1) * fontSize * pixelsPerPoint / 2f;
            Assert.That(echoTimeFound && messageTimeFound && messageTextFound, Is.True, $"Every row draws its time and the message draws its text: {report}");
            Assert.That(echoTextFound, Is.True, $"The echo row draws '{BaselineEcho}': {report}");
            Assert.That(echoText.width, Is.GreaterThanOrEqualTo(minimumEchoWidth), $"The echo row draws all of '{BaselineEcho}': {report}");
            Assert.That(Math.Abs(echoText.yMax - echoTime.yMax), Is.LessThanOrEqualTo(BaselineTolerancePixels), $"The echo sits on the time's baseline: {report}");
            Assert.That(Math.Abs(messageText.yMax - messageTime.yMax), Is.LessThanOrEqualTo(BaselineTolerancePixels), $"The message sits on the time's baseline: {report}");
        }

        /*
            The full-width header (F5, #477): ghost actions, bordered chips and
            the tab indicator with every chip on, then with Warnings and
            Messages off and Collapse on.
         */
        private IEnumerator CaptureHeaderChips(string scenario)
        {
            const int width720p = 1280;
            const int height720p = 720;
            Terminal.Log("capture-chips message");
            Terminal.Log(TerminalLogType.Warning, "capture-chips warning");
            Terminal.Log(TerminalLogType.Error, "capture-chips error");
            _terminal.SetCursorBlinkPaused(true);
            yield return CaptureSurface(scenario + "On", CaptureBounds.Default(), width720p, height720p);
            AssertAcceptable(_lastOutcome);

            VisualElement root = _terminal._uiDocument.rootVisualElement;
            SubmitButtons(root, new[] { "LogWarnings", "LogMessages", "LogCollapse" });
            yield return WaitSeconds(SimulatedClickSeconds);
            yield return SettleRenders();
            Assert.That(root.Q<Button>("LogWarnings").ClassListContains("terminal-type-chip--excluded"), Is.True);
            Assert.That(root.Q<Button>("LogMessages").ClassListContains("terminal-type-chip--excluded"), Is.True);
            yield return CaptureSurface(scenario + "Off", CaptureBounds.Default(), width720p, height720p);
            AssertAcceptable(_lastOutcome);
        }

        /*
            The 1280 px header while a search shows its count (F5c, #477): one
            38 px row. The row is checked after the frame, so a build that
            wraps still writes the image to compare.
         */
        private IEnumerator CaptureHeaderSearch(string scenario)
        {
            Terminal.Log("capture-search message");
            Terminal.Log(TerminalLogType.Warning, "capture-search warning");
            Terminal.Log(TerminalLogType.Error, "capture-search error");
            _terminal.SetCursorBlinkPaused(true);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            root.Q<TextField>("LogSearchInput").value = "capture-search";
            RenderTexture target = AttachRenderTarget(scenario, 1280, 720);
            try
            {
                yield return SettleRenders();
                _lastOutcome = FinishCapture(scenario, target, CaptureBounds.Default(), root);
                AssertAcceptable(_lastOutcome);
                VisualElement header = root.Q("TerminalHeader");
                string count = root.Q<Label>("LogSearchCount").text;
                Assert.That(count, Is.Not.Empty, "The search shows its count");
                Assert.That(
                    header.layout.height,
                    Is.EqualTo(38f).Within(0.5f),
                    $"The 1280 px header is one row while the search shows '{count}'\n{TerminalUIChromeTests.DescribeHeader(header)}"
                );
            }
            finally
            {
                DetachRenderTarget(target);
            }
        }

        /*
            Input borders (F5, #477): the focused terminal input, then the
            focused Quick launch input, then Quick launch after a failed run.
            The state classes are checked after the last frame, so a build
            without them still writes every image to compare.
         */
        private IEnumerator CaptureInputStates(string scenario)
        {
            Terminal.Log("capture-input ready");
            _terminal.SetCursorBlinkPaused(true);
            _terminal._commandInput.Focus();
            yield return CaptureSurface(scenario + "TerminalFocused", CaptureBounds.Default(), TerminalBandRegion());
            AssertAcceptable(_lastOutcome);
            Assert.That(_terminal.InputOwnsFocus, Is.True, "The terminal input holds focus");
            bool terminalMarked = _terminal._uiDocument.rootVisualElement.Q("InputContainer").ClassListContains("input-container--focused");

            RegisterFixtureCommands(CaptureCommandNames);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteQuery;
            yield return WaitForPaletteRows(PaletteQuery);
            yield return CapturePaletteSurface(scenario + "QuickLaunchFocused");
            AssertAcceptable(_lastOutcome);
            VisualElement paletteInput = _palette._paletteRoot.Q("PaletteInputContainer");
            Assert.That(_palette.InputOwnsFocus, Is.True, "The Quick launch input holds focus");
            bool paletteMarked = paletteInput.ClassListContains("palette-input-container--focused");

            _palette._input.value = PaletteEmptyQuery;
            yield return SettleRenders();
            Assert.That(_palette.Submit(), Is.False, "An unknown command fails and shows the error block");
            yield return SettleRenders();
            yield return CapturePaletteSurface(scenario + "QuickLaunchFailed");
            AssertAcceptable(_lastOutcome);
            Assert.That(terminalMarked, Is.True, "The focused terminal input is marked");
            Assert.That(paletteMarked, Is.True, "The focused Quick launch input is marked");
            Assert.That(paletteInput.ClassListContains("palette-input-container--failed"), Is.True, "The failed run marks the Quick launch input");
        }

        private IEnumerator CaptureLogSelection(string theme, Color32 textSelection)
        {
            const string message = "Enemy target is missing";
            _terminal.SetCursorBlinkPaused(true);
            _terminal.SetTheme(theme);
            Terminal.Buffer.Clear();
            // A test-runner stack trace pushes the selected message above the viewport.
            Assert.That(Terminal.Buffer.HandleLog(message, TerminalLogType.Error, includeStackTrace: false), Is.True);
            _terminal.RefreshUI();
            yield return SettleRenders();
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            TextField field = _terminal._uiDocument.rootVisualElement.Q<TextField>(className: "terminal-output-label--error");
            Assert.That(field, Is.Not.Null);
            Assert.That(field.value, Is.EqualTo(message));
            ScrollView log = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            Assert.That(field.worldBound.height, Is.GreaterThan(0f));
            Assert.That(log.contentViewport.worldBound.Contains(field.worldBound.center), Is.True, "The selected message must be on screen");
            double minimum = string.Equals(theme, "dx-high-contrast-theme", StringComparison.Ordinal) ? 7.0 : 4.5;
            yield return CaptureNativeSelection(field, "LogSelection-" + theme, textSelection, minimum, minimumLines: 1);

            TextField search = _terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput");
            search.value = "Enemy";
            yield return SettleRenders();
            yield return CaptureNativeSelection(search, "SearchSelection-" + theme, textSelection, minimum);
            _terminal.ClearLogFilter(report: false);
        }

        private IEnumerator CaptureNativeSelection(TextField field, string scenario, Color32 overlay, double minimum, int minimumLines = 0)
        {
            VisualElement input = field.Q("unity-text-input");
            Assert.That(input.customStyle.TryGetValue(new CustomStyleProperty<Color>("--unity-selection-color"), out Color resolved), Is.True);
            Color32 actual = resolved;
            Assert.That(actual.r, Is.EqualTo(overlay.r));
            Assert.That(actual.g, Is.EqualTo(overlay.g));
            Assert.That(actual.b, Is.EqualTo(overlay.b));
            Assert.That(actual.a, Is.EqualTo(overlay.a).Within(1));
            int length = field.value.Length;
            field.Focus();
            yield return SelectTextRange(field, length, length);
            yield return CaptureSurface(scenario + "-collapsed", CaptureBounds.Default(), Screen.width, Screen.height, keepFrame: true);
            CaptureOutcome collapsed = _lastOutcome;
            AssertAcceptable(collapsed);
            Assert.That(field.selectIndex, Is.EqualTo(length));
            yield return SelectTextRange(field, length, 0);
            yield return CaptureSurface(scenario + "-selected", CaptureBounds.Default(), Screen.width, Screen.height, keepFrame: true);
            AssertAcceptable(_lastOutcome);
            Assert.That(field.selectIndex, Is.Zero);
            Assert.That(field.cursorIndex, Is.EqualTo(length));
            CheckSelectedInk(scenario, collapsed.Frame.Value.Pixels, _lastOutcome.Frame.Value.Pixels, minimum);
#if UNITY_6000_3_OR_NEWER
            if (0 < minimumLines)
            {
                AssertSelectionEdges(scenario, collapsed.Frame.Value.Pixels, _lastOutcome.Frame.Value.Pixels, _lastOutcome.Frame.Value.Width, minimumLines);
            }
#endif
        }

        private IEnumerator CapturePaletteTextSelection(string scenario, Color32 textSelection)
        {
            RegisterFixtureCommands(CaptureCommandNames);
            _palette.Open();
            yield return null;
            _palette._input.value = PaletteQuery;
            yield return WaitForPaletteRows(PaletteQuery);
            VisualElement textInput = _palette._input.Q("unity-text-input");
            Assert.That(textInput.customStyle.TryGetValue(new CustomStyleProperty<Color>("--unity-selection-color"), out Color resolved), Is.True);
            Assert.That((Color32)resolved, Is.EqualTo(textSelection));

            yield return SelectPaletteQuery(PaletteQuery.Length);
            yield return CapturePaletteSurface(scenario + "-collapsed", Screen.width, Screen.height, keepFrame: true);
            CaptureOutcome collapsed = _lastOutcome;
            AssertAcceptable(collapsed);
            Assert.That(_palette._input.selectIndex, Is.EqualTo(PaletteQuery.Length), "The caret stayed collapsed through the capture");

            yield return SelectPaletteQuery(0);
            yield return CapturePaletteSurface(scenario + "-selected", Screen.width, Screen.height, keepFrame: true);
            AssertAcceptable(_lastOutcome);
            Assert.That(_palette._input.selectIndex, Is.Zero, "The query stayed selected through the capture");

            AssertSelectionPixels(scenario, textSelection, collapsed);
        }

        private void AssertSelectionPixels(string scenario, Color32 textSelection, CaptureOutcome collapsed)
        {
            int collapsedPixels = CountPixelsNear(collapsed.Frame.Value.Pixels, textSelection);
            int selectedPixels = CountPixelsNear(_lastOutcome.Frame.Value.Pixels, textSelection);
            Assert.That(
                selectedPixels - collapsedPixels,
                Is.GreaterThanOrEqualTo(MinimumSelectionPixels),
                $"{scenario}: {collapsedPixels} -> {selectedPixels} pixels of {textSelection}"
            );
        }

        private IEnumerator SelectPaletteQuery(int selectIndex)
        {
            TextField field = _palette._input;
            int cursorIndex = PaletteQuery.Length;
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && _palette._pendingCaretIndex.HasValue)
            {
                yield return null;
            }

            Assert.That(_palette._pendingCaretIndex.HasValue, Is.False, "The palette finished its own caret pass");
            yield return SelectTextRange(field, cursorIndex, selectIndex);
        }

        private IEnumerator CaptureInspectorSurface(string scenario, UnityEngine.Object target)
        {
            foreach ((int width, int height, string suffix) in new[] { (397, 489, ""), (300, 1560, "-300"), (480, 1480, "-480") })
            {
                string name = scenario + suffix;
                RenderTexture surface = AttachRenderTarget(name, width, height);
                try
                {
                    using EditorInspectorCapture.InspectorScope inspector = new(target, _panelSettings);
                    VisualElement content = inspector.Content;
                    content.style.width = width;
                    yield return SettleRenders();
                    Assert.That(content.panel, Is.Not.Null);
                    Assert.That(content.layout.width, Is.EqualTo(width).Within(1f));
                    Assert.That(content.Q<Label>(className: "dx-title"), Is.Not.Null);
                    _lastOutcome = FinishCapture(name, surface, CaptureBounds.Default(), content);
                    AssertAcceptable(_lastOutcome);
                }
                finally
                {
                    DetachRenderTarget(surface);
                }
                yield return null;
            }
        }

        private IEnumerator SettleRenders()
        {
            yield return WaitFrames(SettleFrames);
        }

        private IEnumerator WaitFrames(int frameCount)
        {
            for (int frame = 0; frame < frameCount; ++frame)
            {
                yield return null;
            }
        }

        private IEnumerator WaitSeconds(float seconds)
        {
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < seconds)
            {
                yield return null;
            }
        }

        private IEnumerator CaptureThemedSurface(string friendlyTheme, string scenario, List<CaptureOutcome> outcomes, Rect metricsRegion)
        {
            _terminal.SetTheme(friendlyTheme);
            yield return WaitForTheme(friendlyTheme);
            _diagnosticsSuffix = "metricsRegion=" + FormatRegion(metricsRegion);
            yield return CaptureSurface(scenario, CaptureBounds.Default(), metricsRegion);
            outcomes.Add(_lastOutcome);
        }

        private IEnumerator WaitForTheme(string friendlyTheme)
        {
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && !string.Equals(_terminal.CurrentFriendlyTheme, friendlyTheme, StringComparison.OrdinalIgnoreCase))
            {
                yield return null;
            }

            Assert.AreEqual(friendlyTheme, _terminal.CurrentFriendlyTheme, $"Theme '{friendlyTheme}' applied before capture");
        }

        /*
            One read of "the first frame the panel renders": clear the target,
            drive exactly one Repaint+Render pass, then read the pixels back.
         */
        private CapturePixelMetrics CaptureRender(RenderTexture target, string scenario)
        {
            ClearCaptureTarget(target);
            TerminalSurfaceCapture.ForcePanelRender(_terminal._uiDocument.rootVisualElement, FirstRenderPasses);
            return TerminalSurfaceCapture.CaptureToPng(target, null, Path.Combine(_runDirectory, scenario + ".png"));
        }

        /*
            The same one-pass read, keeping the readback pixels so two of the
            scenario's first-frame reads can be compared pixel against pixel.
         */
        private TerminalSurfaceCapture.CapturedFrame CaptureRenderFrame(RenderTexture target, string scenario)
        {
            ClearCaptureTarget(target);
            TerminalSurfaceCapture.ForcePanelRender(_terminal._uiDocument.rootVisualElement, FirstRenderPasses);
            return TerminalSurfaceCapture.CaptureFrame(target, null, Path.Combine(_runDirectory, scenario + ".png"));
        }

        /*
            A freshly attached capture target resizes the panel, and UITK
            re-measures the panel on its next update - one player-loop frame
            later. A surface opened inside the same frame lays out against
            the stale panel size, so the wait (bounded like every readiness
            poll) requires the root to measure the target's width before the
            scenario proceeds. Width is the discriminator: the terminal is
            closed here, so the root's height legitimately reads zero.
         */
        private IEnumerator WaitForPanelMeasuredToTarget()
        {
            int frameBudget = FrameBudget;
            float measured = _terminal._uiDocument.rootVisualElement.layout.width;
            while (0 < frameBudget-- && !PanelMeasuredTargetWidth(measured))
            {
                yield return null;
                measured = _terminal._uiDocument.rootVisualElement.layout.width;
            }

            Assert.IsTrue(
                PanelMeasuredTargetWidth(measured),
                $"The panel measured {measured:0.#}px wide against the {_captureWidth}px "
                    + "capture target within the frame budget; a capture opened against a "
                    + "stale panel layout would compare frames of different surfaces"
            );
        }

        private bool PanelMeasuredTargetWidth(float measuredWidth)
        {
            return Mathf.Abs(measuredWidth - _captureWidth) <= 0.5f;
        }

        /*
            The same read once the panel has had its settling passes, so a
            first-frame read has a reference for "this surface, fully drawn"
            instead of a flat pixel floor.
         */
        private CapturePixelMetrics CaptureSettledRender(RenderTexture target, string scenario)
        {
            TerminalSurfaceCapture.ForcePanelRender(_terminal._uiDocument.rootVisualElement);
            return CaptureRender(target, scenario);
        }

        private void AssertPaletteInputVisible(string phase)
        {
            TextField input = _palette._input;
            VisualElement editable = input.Q("unity-text-input");
            Assert.That(editable, Is.Not.Null, $"The editable palette input exists on {phase}");
            Rect bounds = editable.worldBound;
            TestContext.WriteLine($"Palette input on {phase}: field={FormatRegion(input.worldBound)} editable={FormatRegion(bounds)}");
            Assert.That(editable.visible, Is.True, $"The editable palette input is visible on {phase}");
            Assert.That(0f < bounds.width && 0f < bounds.height, Is.True, $"The editable palette input has visible area on {phase}: {FormatRegion(bounds)}");
        }

        private void AssertRendersNothing(CapturePixelMetrics metrics, string because)
        {
            Assert.That(TerminalSurfaceCapture.Evaluate(metrics, CaptureBounds.Default()), Is.Not.Empty, $"Sanity: {because} (distinctColors {metrics.DistinctColors})");
        }

        /*
            The palette's own input or anything it delegates focus to, matching
            the focus contract the palette relies on (delegatesFocus on the text
            field).
         */
        private void AssertInputOwnsFocus(string message)
        {
            VisualElement input = _palette._input;
            Assert.That(input != null, "The palette input exists while the palette is open");
            Focusable focused = input.panel?.focusController?.focusedElement;
            VisualElement focusedElement = focused as VisualElement;
            bool ownsFocus = focusedElement == input || input.Contains(focusedElement);
            Assert.IsTrue(ownsFocus, $"{message} (focused: {DescribeFocus(focused)})");
        }

        /*
            The warm open must render exactly like the cold one. The pixel
            proof needs the caret freeze: without it the native caret blinks
            and the two frames land in different phases, so those hosts
            compare the frame metrics instead (and the manifest records why).
            The pixel compare allows the rasterization-noise budget per
            channel, so re-rasterized anti-aliasing passes and a caret ghost
            or stale layout still fails.
         */
        private void AssertRendersIdentically(TerminalSurfaceCapture.CapturedFrame coldFrame, TerminalSurfaceCapture.CapturedFrame warmFrame)
        {
            if (_firstInteractionCaretFreeze != null && !_firstInteractionCaretFreeze.Engaged)
            {
                Assert.AreEqual(coldFrame.Metrics.DistinctColors, warmFrame.Metrics.DistinctColors, "A warm open must render as richly as the cold open");
                return;
            }

            Assert.That(
                TerminalSurfaceCapture.DescribeFrameMismatch(coldFrame, warmFrame, MaxInvarianceChannelDelta),
                Is.Null,
                "A warm open must render the same first frame as the cold open"
            );
        }

        private void WriteFrameTimingManifest(string scenario, CapturePixelMetrics metrics, List<string> violations, bool warm)
        {
            CaptureOutcome outcome = new CaptureOutcome
            {
                Metrics = metrics,
                Violations = violations,
                PngPath = Path.Combine(_runDirectory, scenario + ".png"),
            };
            _diagnosticsSuffix =
                (warm ? "warm" : "cold")
                + " rendersToFirstCompleteFrame="
                + FirstRenderPasses
                + " cursorFreeze="
                + (_firstInteractionCaretFreeze == null ? "unavailable" : _firstInteractionCaretFreeze.Describe())
                + " focus="
                + DescribeFocus(_palette._input?.panel?.focusController?.focusedElement);
            outcome.Manifest = BuildManifest(scenario, CaptureBounds.Default(), outcome);
            outcome.Manifest.RendersToFirstCompleteFrame = FirstRenderPasses;
            TerminalSurfaceCapture.WriteManifest(outcome.Manifest, Path.Combine(_runDirectory, scenario + ".manifest.json"));
        }

        private CaptureOutcome FinishCapture(
            string scenario,
            RenderTexture target,
            CaptureBounds bounds,
            VisualElement contentRoot,
            Rect? metricsRegion = null,
            bool keepFrame = false
        )
        {
            string pngPath = Path.Combine(_runDirectory, scenario + ".png");
            TerminalSurfaceCapture.CapturedFrame frame = TerminalSurfaceCapture.CaptureFrame(target, contentRoot, pngPath, metricsRegion, keepFrame);
            CapturePixelMetrics metrics = frame.Metrics;
            CaptureOutcome outcome = new CaptureOutcome
            {
                Metrics = metrics,
                Violations = TerminalSurfaceCapture.Evaluate(metrics, bounds),
                PngPath = pngPath,
            };
            if (keepFrame)
            {
                outcome.Frame = frame;
            }
            outcome.Manifest = BuildManifest(scenario, bounds, outcome);
            TerminalSurfaceCapture.WriteManifest(outcome.Manifest, Path.Combine(_runDirectory, scenario + ".manifest.json"));
            return outcome;
        }

        private RenderTexture AttachRenderTarget(string scenario)
        {
            return AttachRenderTarget(scenario, Screen.width, Screen.height);
        }

        private RenderTexture AttachRenderTarget(string scenario, int width, int height)
        {
            RenderTexture target = CreateRenderTarget(scenario, width, height);
            _panelSettings.targetTexture = target;
            return target;
        }

        /*
            Creates the capture target and clears it, so an inspector capture
            paints onto a known background instead of stale target contents.
         */
        private RenderTexture CreateRenderTarget(string scenario)
        {
            return CreateRenderTarget(scenario, Screen.width, Screen.height);
        }

        private RenderTexture CreateRenderTarget(string scenario, int width, int height)
        {
            RenderTexture target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { name = $"T4Capture-{scenario}" };
            Assert.IsTrue(target.Create(), $"Sanity: the {width}x{height} capture target created");
            _captureWidth = width;
            _captureHeight = height;
            RenderTexture previousTarget = RenderTexture.active;
            RenderTexture.active = target;
            GL.Clear(true, true, Color.clear);
            RenderTexture.active = previousTarget;
            return target;
        }

        private void DetachRenderTarget(RenderTexture target)
        {
            if (_panelSettings != null)
            {
                _panelSettings.targetTexture = null;
            }

            target.Release();
            Object.DestroyImmediate(target);
        }

        private CaptureManifest BuildManifest(string scenario, CaptureBounds bounds, CaptureOutcome outcome)
        {
            Font currentFont = _terminal != null ? _terminal.CurrentFont : null;
            return new CaptureManifest
            {
                Scenario = scenario,
                CapturedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Complete = 0 == outcome.Violations.Count,
                ResolutionWidth = _captureWidth,
                ResolutionHeight = _captureHeight,
                LogicalScale = _panelSettings.scale,
                ColorSpace = QualitySettings.activeColorSpace.ToString(),
                UnityVersion = Application.unityVersion,
                GraphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                Theme = _terminal != null ? _terminal.CurrentTheme : null,
                Font = currentFont != null ? currentFont.name : null,
                Revision = TerminalSurfaceCapture.TryReadRevision(),
                PngFile = Path.GetFileName(outcome.PngPath),
                Metrics = outcome.Metrics,
                Bounds = bounds,
                Violations = outcome.Violations,
                Diagnostics = DescribeSurface() + _diagnosticsSuffix,
            };
        }

        /*
            Compact tree fingerprint recorded with every capture: when pixels
            and expectations disagree, the manifest says which side lied.
         */
        private string DescribeSurface()
        {
            if (_terminal == null)
            {
                return "terminal=null";
            }

            VisualElement uiRoot = _terminal._uiDocument.rootVisualElement;
            VisualElement hintPopup = uiRoot.Q("AutoCompletePopup");
            VisualElement terminalRoot = uiRoot.Q("TerminalRoot");
            VisualElement terminalContainer = uiRoot.Q("TerminalContainer");
            VisualElement logScrollView = uiRoot.Q("LogScrollView");
            VisualElement inputContainer = uiRoot.Q("InputContainer");
            return "terminalClosed="
                + _terminal.IsClosed
                + " screen="
                + Screen.width
                + "x"
                + Screen.height
                + " uiRootBound="
                + FormatBound(uiRoot)
                + " terminalRootBound="
                + FormatBound(terminalRoot)
                + " containerBound="
                + FormatBound(terminalContainer)
                + " logBound="
                + FormatBound(logScrollView)
                + " inputBound="
                + FormatBound(inputContainer)
                + " inputDisplay="
                + (inputContainer != null ? inputContainer.resolvedStyle.display.ToString() : "null")
                + " input="
                + (_terminal._commandInput != null ? _terminal._commandInput.value : "null")
                + " hintPopupChildren="
                + (hintPopup?.childCount.ToString(CultureInfo.InvariantCulture) ?? "null");
        }

        private sealed class CaptureOutcome
        {
            public CapturePixelMetrics Metrics { get; set; }
            public List<string> Violations { get; set; }
            public string PngPath { get; set; }
            public CaptureManifest Manifest { get; set; }

            /*
                The capture's own readback pixels, kept only when a scenario
                asked to compare this frame against another one taken later in
                the same test; every other capture leaves it null so the
                readback buffer does not outlive the capture.
             */
            public TerminalSurfaceCapture.CapturedFrame? Frame { get; set; }
        }
    }
}
