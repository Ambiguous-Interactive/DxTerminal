namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using Backend;
    using Components;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using MouseButton = UnityEngine.UIElements.MouseButton;
    using Object = UnityEngine.Object;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.LowLevel;
#endif

    /*
        The terminal chrome that milestone C1 (#241) lays out: the 38 px
        header with tabs, glyphed severity chips and size/close controls, and
        the log rows with capture time, type glyph, repeat badge, and the
        expanded error's trace with its copy actions.

        Structure assertions run here, in Play Mode, because the surfaces own
        the visual tree; the text rules they render are pinned without a tree
        in TerminalLogRowFormatTests. Synthetic keys follow the probe pattern
        TerminalUIHistoryTests uses: an environment that will not deliver one
        ignores the key-driven case instead of failing it.
     */
    public sealed class TerminalUIChromeTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const int FrameBudget = 600;

        /* A navigation submit holds :active for 100 ms (Clickable.SimulateSingleClick); the resting state is read after it clears. */
        private const float SimulatedClickSeconds = 0.3f;

        private const float FullHeaderWidth = 1280f;
        private const float HeaderRowHeight = 38f;
        private const float SearchRoomFloor = 96f;
        private const float InputRowHeight = 44f;
        private const float PromptInset = 12f;
        private const float PromptGap = 8f;
        private const string PromptGlyph = "›";
        private const string SearchHint = "Filter log";
        private const string EchoHighlightName = "LogSyntaxHighlight";
        private const string EchoLine = "heal 30";
        private const string EchoReply = "Scene loaded in 412 ms";
        private const string ErrorBlockQuery = "errorblocknosuchcommand";
        private const string ErrorBlockLead = "Error: No command ";
        private const string SignatureLine = "spawn goblin ";
        private const string CaretLine = "spawn goblin";
        private const string FallbackLine = "spawn \u00e9";
        private const string MonospaceSample = "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW";
        private const string BlinkOffClass = "transparent-cursor";
        private const string BlinkOnClass = "styled-cursor";
        private const float CaretWidth = 2f;
        private const float CaretHeight = 18f;
        private const string InputHintsName = "InputHints";
        private const string InputHintsText = "Tab complete · ↑ history · Esc close";
        private const string InputHintsWithoutClose = "Tab complete · ↑ history";
        private const float NarrowWidth = 300f;

        private static readonly string[] ClassicThemes = { "dark-theme", "dracula-theme" };
        private static readonly (string Move, int Index)[] CaretMoves = { ("typing", CaretLine.Length), ("Home", 0), ("a mid-line click", 6), ("End", CaretLine.Length) };
        private static readonly TerminalTextSize[] InputRowSizes = { TerminalTextSize.Small, TerminalTextSize.Large, TerminalTextSize.Medium };
        private static readonly string[] HeaderActions = { "LogSearchPrevious", "LogSearchNext", "LogSearchClear", "TerminalSizeButton", "TerminalCloseButton" };
        private static readonly string[] HeaderRowControls =
        {
            "TerminalLogTab",
            "TerminalActionsTab",
            "TerminalWatchesTab",
            "LogSearchInput",
            "LogSearchCount",
            "LogSearchPrevious",
            "LogSearchNext",
            "LogSearchClear",
            "LogMessages",
            "LogWarnings",
            "LogErrors",
            "LogCollapse",
            "TerminalSizeButton",
            "TerminalCloseButton",
        };
        private static readonly HeaderRoles DxRoles = new("--dxt-ink", "--dxt-ink-body", "--dxt-ink-muted", "--dxt-surface-raised", "--dxt-line", "--dxt-accent");

        /* Classic chips keep the F3 hover-colored border: their raised fill is the --button-bg line color. */
        private static readonly HeaderRoles LegacyRoles = new("--input-text-color", "--text-message", "--text-shell", "--button-bg", "--button-hover-bg", "--caret-color");
        private static readonly InputRoles DxInputRoles = new("--dxt-input", "--dxt-line", "--dxt-selection-line", "--dxt-error-line", "--dxt-surface-raised", "--dxt-accent");
        private static readonly InputRoles LegacyInputRoles = new("--input-field-bg", "--button-bg", "--caret-color", "--text-error", "--button-bg", "--caret-color");
        private static readonly SignatureRoles DxSignatureRoles = new(
            "--dxt-ink",
            "--dxt-syn-choice",
            "--dxt-ink-muted",
            "--dxt-selection",
            "--dxt-selection-line",
            "--dxt-ink",
            "--dxt-syn-number"
        );

        /* Classic sheets have no syntax roles, and their selection fill pairs with --button-selected-text, not ink (#493). */
        private static readonly SignatureRoles LegacySignatureRoles = new(
            "--input-text-color",
            "--input-text-color",
            "--text-shell",
            "--button-selected-bg",
            "--caret-color",
            "--button-selected-text",
            "--button-selected-text"
        );

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;

        private CommandLog _originalBuffer;
        private CommandShell _originalShell;
        private CommandHistory _originalHistory;
        private CommandAutoComplete _originalAutoComplete;

        internal static string DescribeHeader(VisualElement header)
        {
            StringBuilder boxes = new();
            boxes.AppendFormat(CultureInfo.InvariantCulture, "header {0:0} x {1:0} px", header.layout.width, header.layout.height);
            foreach (VisualElement group in header.Children())
            {
                AppendBox(boxes, group, "  ");
                foreach (VisualElement control in group.Children())
                {
                    AppendBox(boxes, control, "    ");
                }
            }

            return boxes.ToString();
        }

        /* Every box in a log row with the styles that place its text (F7, #489). */
        internal static string DescribeLogRow(VisualElement row)
        {
            StringBuilder boxes = new();
            AppendRowBox(boxes, row, string.Empty);
            return boxes.ToString();
        }

        /* The selectable text the row's field draws: the inner text element where the editor has one, else the text input. */
        internal static VisualElement NativeLogText(VisualElement row)
        {
            VisualElement input = row.Q<TextField>().Q("unity-text-input");
            foreach (TextElement text in input.Query<TextElement>(className: "unity-text-element").ToList())
            {
                if (!string.Equals(text.name, EchoHighlightName, System.StringComparison.Ordinal))
                {
                    return text;
                }
            }

            return input;
        }

        private static void CheckResponsiveControl(VisualElement panel, VisualElement container, Button button, int width)
        {
            Assert.That(button, Is.Not.Null);
            string context = $"{button.name} at {width} px";
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), context);
            if (width < 480)
            {
                Assert.That(panel.ClassListContains("terminal-root--narrow"), Is.True, context);
                Assert.That(button.layout.width, Is.GreaterThanOrEqualTo(44f), context);
                Assert.That(button.layout.height, Is.GreaterThanOrEqualTo(44f), context);
                Assert.That(button.worldBound.xMin, Is.GreaterThanOrEqualTo(container.worldBound.xMin - 1f), context);
                Assert.That(button.worldBound.xMax, Is.LessThanOrEqualTo(container.worldBound.xMax + 1f), context);
            }
            else
            {
                Assert.That(panel.ClassListContains("terminal-root--narrow"), Is.False, context);
                Assert.That(button.layout.height, Is.LessThan(44f), context);
            }
        }

        private static void Submit(Button button)
        {
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = button;
                button.SendEvent(evt);
            }
        }

        private static T LoadAsset<T>(string relativePath)
            where T : Object
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        private static void AssertHeaderLayoutClean(VisualElement header)
        {
            string[] controlNames =
            {
                "TerminalLogTab",
                "TerminalActionsTab",
                "TerminalWatchesTab",
                "LogSearchInput",
                "LogSearchPrevious",
                "LogSearchNext",
                "LogSearchClear",
                "LogMessages",
                "LogWarnings",
                "LogErrors",
                "LogCollapse",
                "TerminalSizeButton",
                "TerminalCloseButton",
            };

            List<VisualElement> visible = new();
            foreach (string controlName in controlNames)
            {
                VisualElement control = header.Q(controlName);
                Assert.That(control != null, $"Expected header control {controlName}");
                if (!IsDisplayed(control))
                {
                    continue;
                }

                Assert.That(0f < control.layout.width && 0f < control.layout.height, $"{controlName} must resolve to a non-empty layout box");
                visible.Add(control);
            }

            int visibleCount = visible.Count;
            for (int i = 0; i < visibleCount; ++i)
            {
                VisualElement first = visible[i];
                Rect firstBounds = first.worldBound;
                for (int j = i + 1; j < visibleCount; ++j)
                {
                    VisualElement second = visible[j];
                    Rect secondBounds = second.worldBound;
                    bool overlapsX = secondBounds.xMin + 0.5f < firstBounds.xMax && firstBounds.xMin + 0.5f < secondBounds.xMax;
                    bool overlapsY = secondBounds.yMin + 0.5f < firstBounds.yMax && firstBounds.yMin + 0.5f < secondBounds.yMax;
                    Assert.That(!(overlapsX && overlapsY), $"{first.name} ({firstBounds}) overlaps {second.name} ({secondBounds})");
                }
            }
        }

        private static void AssertCompactFace(VisualElement target, string faceName)
        {
            VisualElement face = target.Q(faceName);
            Assert.That(face, Is.Not.Null, target.name);
            Assert.That(face.pickingMode, Is.EqualTo(PickingMode.Ignore), target.name);
            Assert.That(face.worldBound.height, Is.InRange(24f, 30f), target.name);
            Assert.That(face.worldBound.center.y, Is.EqualTo(target.worldBound.center.y).Within(1f), target.name);
            Assert.That(face.worldBound.xMin, Is.GreaterThanOrEqualTo(target.worldBound.xMin - 0.5f), target.name);
            Assert.That(face.worldBound.xMax, Is.LessThanOrEqualTo(target.worldBound.xMax + 0.5f), target.name);
        }

        private static void AssertButtonFitsText(Button button, string labelName)
        {
            Label label = button.Q<Label>(labelName);
            Assert.That(label != null, $"{button.name} should render its text via child label {labelName}");
            Assert.That(button.text, Is.Empty, $"{button.name} must not combine button.text with child elements");
            Vector2 measured = label.MeasureTextSize(label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            Assert.That(label.contentRect.width + 0.5f, Is.GreaterThanOrEqualTo(measured.x), $"{button.name} label {labelName} must fit '{label.text}'");
            Assert.That(label.worldBound.xMin, Is.GreaterThanOrEqualTo(button.worldBound.xMin - 0.5f), $"{labelName} must stay inside {button.name} left bound");
            Assert.That(label.worldBound.xMax, Is.LessThanOrEqualTo(button.worldBound.xMax + 0.5f), $"{labelName} must stay inside {button.name} right bound");
        }

        private static Color32 ReadThemeColor(VisualElement themed, string variable)
        {
            return ThemeValue(themed, variable);
        }

        private static Color ThemeValue(VisualElement themed, string variable)
        {
            Assert.That(themed.customStyle.TryGetValue(new CustomStyleProperty<Color>(variable), out Color color), Is.True, $"{variable} resolves on {themed.name}");
            return color;
        }

        private static Color FieldText(VisualElement root, string token)
        {
            return ThemeContrast.FieldText(ThemeValue(root, token), ThemeValue(root, "--terminal-bg"), ThemeValue(root, "--input-field-bg"));
        }

        private static Color32 CompletionText(VisualElement root, string role, string background = null)
        {
            Color original = ThemeValue(root, role);
            if (!root.ClassListContains("dxt-legacy"))
            {
                return original;
            }
            Color drawn = root.Q("CompletionPanel").resolvedStyle.backgroundColor;
            Color panel = drawn.a == 1f ? drawn : ThemeValue(root, "--terminal-bg");
            Color? fill = background == null ? null : ThemeValue(root, background);
            Color expected = ThemeContrast.ChooseInk(original, panel, fill) switch
            {
                ThemeContrast.TextInk.Black => Color.black,
                ThemeContrast.TextInk.White => Color.white,
                _ => original,
            };
            Assert.That(ThemeContrast.Measure(expected, panel, fill).Ratio, Is.GreaterThanOrEqualTo(4.5), role);
            return expected;
        }

        private static Color32 HeaderText(VisualElement root, string token, Color? fill = null)
        {
            Assert.That(root.customStyle.TryGetValue(new CustomStyleProperty<Color>(token), out Color color), Is.True, token);
            Color panel = root.Q("TerminalHeader").resolvedStyle.backgroundColor;
            return ThemeContrast.ChooseInk(color, panel, fill) switch
            {
                ThemeContrast.TextInk.Black => Color.black,
                ThemeContrast.TextInk.White => Color.white,
                _ => color,
            };
        }

        private static void AssertHeaderText(VisualElement root, Label label, string token, Color? fill = null)
        {
            Color panel = root.Q("TerminalHeader").resolvedStyle.backgroundColor;
            Color text = label.resolvedStyle.color;
            Assert.AreEqual(HeaderText(root, token, fill), (Color32)text, $"{label.name} {token}");
            Assert.That(ThemeContrast.Measure(text, panel, fill).Ratio, Is.GreaterThanOrEqualTo(4.5), $"{label.name} {token}");
        }

        private static void ResolveStyles(VisualElement element)
        {
            /* Pick validates styles in batch mode; the legacy class toggles in a style callback, so validate twice. */
            element.panel.Pick(Vector2.zero);
            element.panel.Pick(Vector2.zero);
        }

        private static float MeasureWidth(Label probe, string text)
        {
            return probe.MeasureTextSize(text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
        }

        private static bool IsDisplayed(VisualElement element)
        {
            for (VisualElement current = element; current != null; current = current.parent)
            {
                if (current.resolvedStyle.display == DisplayStyle.None)
                {
                    return false;
                }
            }

            return true;
        }

        /* UITK can clamp a caret write to the last laid-out text and re-clamp it later, so the write retries and polls for it to hold. */
        private static IEnumerator PlaceCaret(TextField field, int index)
        {
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                field.SelectRange(index, index);
                int frameBudget = 100;
                while (0 < frameBudget-- && (field.cursorIndex != index || field.selectIndex != index))
                {
                    yield return null;
                }

                if (field.cursorIndex == index && field.selectIndex == index)
                {
                    yield break;
                }
            }
        }

        private static void RegisterSpawnCommand()
        {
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
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True, "Sanity: spawn registers");
        }

        private static void AssertUniformBorder(VisualElement control, float width, Color32 color, string because)
        {
            IResolvedStyle style = control.resolvedStyle;
            float[] widths = { style.borderTopWidth, style.borderRightWidth, style.borderBottomWidth, style.borderLeftWidth };
            Color[] colors = { style.borderTopColor, style.borderRightColor, style.borderBottomColor, style.borderLeftColor };
            foreach (float side in widths)
            {
                Assert.AreEqual(width, side, $"{because}: every border side has the same width");
            }

            foreach (Color side in colors)
            {
                Assert.AreEqual(color, (Color32)side, $"{because}: every border side has the same color");
            }
        }

        private static void AssertToggle(Button toggle, Color32 fill, Color32 text, Color32 line, string because)
        {
            Assert.AreEqual(fill, (Color32)toggle.resolvedStyle.backgroundColor, $"{because}: fill");
            Assert.AreEqual(text, (Color32)toggle.Q<Label>("TerminalChipText").resolvedStyle.color, $"{because}: text");
            AssertUniformBorder(toggle, 1f, line, because);
        }

        private static void AssertCovers(VisualElement overlay, VisualElement box, string because)
        {
            Rect drawn = overlay.worldBound;
            Rect target = box.worldBound;
            Assert.That(drawn.xMin, Is.EqualTo(target.xMin).Within(0.5f), $"{because}: left");
            Assert.That(drawn.yMin, Is.EqualTo(target.yMin).Within(0.5f), $"{because}: top");
            Assert.That(drawn.width, Is.EqualTo(target.width).Within(0.5f), $"{because}: width");
            Assert.That(drawn.height, Is.EqualTo(target.height).Within(0.5f), $"{because}: height");
        }

        private static void AppendBox(StringBuilder boxes, VisualElement element, string indent)
        {
            Rect box = element.layout;
            boxes.AppendFormat(CultureInfo.InvariantCulture, "\n{0}{1} x={2:0} y={3:0} w={4:0} h={5:0}", indent, element.name, box.x, box.y, box.width, box.height);
        }

        private static void AppendRowBox(StringBuilder boxes, VisualElement element, string indent)
        {
            Rect box = element.layout;
            Rect world = element.worldBound;
            IResolvedStyle style = element.resolvedStyle;
            boxes.AppendFormat(
                CultureInfo.InvariantCulture,
                "\n{0}{1}#{2} [{3}] x={4:0.#} y={5:0.#} w={6:0.#} h={7:0.#} world=({8:0.#},{9:0.#}) font={10:0.#} padTop={11:0.#} marginTop={12:0.#} align={13} display={14}",
                indent,
                element.GetType().Name,
                element.name,
                string.Join(" ", element.GetClasses()),
                box.x,
                box.y,
                box.width,
                box.height,
                world.x,
                world.y,
                style.fontSize,
                style.paddingTop,
                style.marginTop,
                style.unityTextAlign,
                style.display
            );
            if (element is TextElement text && !string.IsNullOrEmpty(text.text))
            {
                Vector2 measured = text.MeasureTextSize(text.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
                boxes.AppendFormat(CultureInfo.InvariantCulture, " measured={0:0.#}x{1:0.#} chars={2}", measured.x, measured.y, text.text.Length);
            }

            foreach (VisualElement child in element.hierarchy.Children())
            {
                AppendRowBox(boxes, child, indent + "  ");
            }
        }

        [SetUp]
        public void SetUp()
        {
            _originalBuffer = Terminal.Buffer;
            _originalShell = Terminal.Shell;
            _originalHistory = Terminal.History;
            _originalAutoComplete = Terminal.AutoComplete;
        }

        [TearDown]
        public void TearDown()
        {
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
        }

        [UnityTest]
        public IEnumerator ExistingButtonsRetainLabelsAndRunTheCurrentCommand()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Button size = root.Q<Button>("TerminalSizeButton");
            Button close = root.Q<Button>("TerminalCloseButton");
            Assert.That(root.Q<Button>("RunCommandButton"), Is.Null);

            root.Q("TerminalRoot").style.width = 300;
            _terminal.showGUIButtons = true;
            _terminal.runButtonText = "Send";
            _terminal.closeButtonText = "Hide";
            _terminal.smallButtonText = "Shrink";
            _terminal.fullButtonText = "Grow";
            _terminal._commandInput.value = "help";
            yield return WaitForRefresh();

            yield return WaitForRefresh();
            Button run = root.Q<Button>("RunCommandButton");
            Assert.That(run, Is.Not.Null);
            Assert.That(run.Q<Label>("TerminalControlText").text, Is.EqualTo("Send"));
            Assert.That(run.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(close.Q<Label>("TerminalControlText").text, Is.EqualTo("Hide"));
            Assert.That(size.Q<Label>("TerminalControlText").text, Is.EqualTo("Shrink"));
            AssertButtonFitsText(size, "TerminalControlText");
            AssertButtonFitsText(close, "TerminalControlText");
            AssertButtonFitsText(run, "TerminalControlText");
            Submit(run);
            yield return WaitForRefresh();
            Assert.That(_terminal._commandInput.value, Is.Empty);
            Assert.That(run.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            _terminal.SetState(TerminalState.OpenSmall);
            yield return WaitForRefresh();
            Assert.That(size.Q<Label>("TerminalControlText").text, Is.EqualTo("Grow"));
            _terminal.showGUIButtons = false;
            yield return WaitForRefresh();
            Assert.That(size.Q<Label>("TerminalControlText").text, Is.EqualTo("Full"));
            Assert.That(close.Q<Label>("TerminalControlText").text, Is.EqualTo("×"));
            Assert.That(run.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator SavedCaptionsStayInsideNarrowControls()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = 300;
            _terminal.showGUIButtons = true;
            _terminal.runButtonText = "Run the current command";
            _terminal.closeButtonText = "Dismiss this terminal";
            _terminal.smallButtonText = "Reduce terminal height";
            _terminal._commandInput.value = "help";
            yield return WaitForRefresh();
            yield return WaitForRefresh();

            CheckCaption("TerminalSizeButton", _terminal.smallButtonText);
            CheckCaption("TerminalCloseButton", _terminal.closeButtonText);
            CheckCaption("RunCommandButton", _terminal.runButtonText);
            Assert.That(_terminal._commandInput.value, Is.EqualTo("help"));
            Assert.That(_terminal._commandInput.worldBound.width, Is.GreaterThanOrEqualTo(44f));
            _terminal.showGUIButtons = false;
            yield return WaitForRefresh();
            Assert.That(root.Q<Button>("TerminalSizeButton").tooltip, Is.EqualTo("Toggle small and full height."));
            Assert.That(root.Q<Button>("TerminalCloseButton").tooltip, Is.Not.EqualTo(_terminal.closeButtonText));

            void CheckCaption(string name, string caption)
            {
                Button button = root.Q<Button>(name);
                AssertCompactFace(button, "TerminalControlText");
                Label face = button.Q<Label>("TerminalControlText");
                Assert.That(face.text, Is.EqualTo(caption), name);
                Assert.That(face.enableRichText, Is.False, name);
                Assert.That(button.tooltip, Is.EqualTo(caption), name);
                Assert.That(face.resolvedStyle.textOverflow, Is.EqualTo(TextOverflow.Ellipsis), name);
                Assert.That(button.worldBound.width, Is.GreaterThanOrEqualTo(44f), name);
            }
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator CornerButtonOpensFromClosedAndHidesWhileOpen()
        {
            TerminalBuildOptions original = TerminalBuildProfile.Current;
            try
            {
                TerminalBuildOptions settings = TerminalBuildOptions.Unrestricted;
                settings.OpenGestures = OpenGestures.CornerButton;
                TerminalBuildProfile.Current = settings;
                yield return SpawnClosedTerminal("Packs/Themes/Medium.asset");
                yield return null;
                yield return null;
                Assert.That(_terminal._watchesHudDocument != null, Is.True);
                Button button = _terminal._watchesHudDocument.rootVisualElement.Q<Button>("TerminalOpen");
                Assert.That(button, Is.Not.Null);
                Assert.That(button.layout.width, Is.GreaterThanOrEqualTo(44f));
                Assert.That(button.layout.height, Is.GreaterThanOrEqualTo(44f));
                using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
                {
                    evt.target = button;
                    button.SendEvent(evt);
                }
                yield return null;
                Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenSmall));
                Assert.That(button.style.display.value, Is.EqualTo(DisplayStyle.None));
                _terminal.enabled = false;
                yield return null;
                Assert.That(button.panel, Is.Null);
            }
            finally
            {
                TerminalBuildProfile.Current = original;
            }
        }

        [UnityTest]
        public IEnumerator TouchKeysAcceptPrimaryClicksWithModifiersLeftByTextComposition()
        {
            yield return SpawnOpenTerminal();
            _terminal.narrowWindowBreakpoint = 10000;
            Rect viewport = new(0, 0, 390, 640);
            _terminal.ResetWindowIdempotent(viewport, viewport, viewport.size, new Rect(0, 0, 390, 240));
            VisualElement row = _terminal._uiDocument.rootVisualElement.Q("TerminalTouchKeys");
            Assert.That(row, Is.Not.Null);
            Assert.That(row.childCount, Is.EqualTo(4));

            Check(MouseButton.LeftMouse, EventModifiers.None, 1);
            Check(MouseButton.LeftMouse, EventModifiers.Shift, 1);
            Check(MouseButton.LeftMouse, EventModifiers.Control, 1);
            Check(MouseButton.LeftMouse, EventModifiers.Shift | EventModifiers.Control, 1);
            Check(MouseButton.LeftMouse, EventModifiers.Alt, 0);
            Check(MouseButton.LeftMouse, EventModifiers.Command, 0);
            Check(MouseButton.RightMouse, EventModifiers.None, 0);
            Check(MouseButton.MiddleMouse, EventModifiers.Shift, 0);

            void Check(MouseButton button, EventModifiers modifiers, int expected)
            {
                Event click = new()
                {
                    type = EventType.MouseDown,
                    button = (int)button,
                    clickCount = 1,
                    modifiers = modifiers,
                };
                using PointerDownEvent down = PointerDownEvent.GetPooled(click);
                // Pooling the down event also marks the device button as pressed.
                click.type = EventType.MouseUp;
                using PointerUpEvent up = PointerUpEvent.GetPooled(click);
                foreach (Button key in row.Children())
                {
                    int count = 0;
                    foreach (ManipulatorActivationFilter filter in key.clickable.activators)
                    {
                        if (filter.Matches(down))
                        {
                            ++count;
                        }
                    }
                    Assert.That(count, Is.EqualTo(expected), $"{key.name}, {button}, {modifiers}");
                }
            }
        }

        [UnityTest]
        public IEnumerator KeyboardRaisesTheSheetAndShowsFourLargeKeys()
        {
            yield return SpawnOpenTerminal();
            _terminal.windowAnchor = TerminalAnchor.Bottom;
            _terminal.narrowWindowBreakpoint = 10000;
            Rect viewport = new(0, 0, 390, 640);
            Rect safe = new(0, 10, 390, 620);
            _terminal.maxHeight = 1f;
            _terminal.SetMotionPreset(TerminalMotionPreset.Subtle);
            _terminal.ResetWindowIdempotent(viewport, safe, viewport.size);
            _terminal.StepHeightAnimation(1f);
            _terminal.RefreshUI();
            Assert.That(_terminal._uiDocument.rootVisualElement.style.height.value.value, Is.EqualTo(620f).Within(0.01f));
            _terminal.ResetWindowIdempotent(viewport, safe, viewport.size, new Rect(0, 0, 390, 240));
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            for (int frame = 0; frame < 8; ++frame)
            {
                _terminal.StepHeightAnimation(1f / 60f);
                _terminal.RefreshUI();
                Assert.That(root.style.height.value.value, Is.EqualTo(390f).Within(0.01f), $"Keyboard frame {frame}");
            }
            Assert.That(root.style.bottom.value.value, Is.EqualTo(240f));
            VisualElement row = root.Q("TerminalTouchKeys");
            Assert.That(row, Is.Not.Null);
            Assert.That(row.childCount, Is.EqualTo(4));
            foreach (VisualElement element in row.Children())
            {
                Assert.That(element, Is.TypeOf<Button>());
                Assert.That(element.style.minHeight.value.value, Is.GreaterThanOrEqualTo(44f));
                Assert.That(element.style.minWidth.value.value, Is.GreaterThanOrEqualTo(44f));
            }
            _terminal.ResetWindowIdempotent(viewport, safe, viewport.size);
            Assert.That(root.style.bottom.value.value, Is.EqualTo(10f));
            Assert.That(row.style.display.value, Is.EqualTo(DisplayStyle.None));
            _terminal.StepHeightAnimation(1f);
            _terminal.RefreshUI();
            Assert.That(root.style.height.value.value, Is.EqualTo(620f).Within(0.01f));
        }

#if ENABLE_INPUT_SYSTEM
        [UnityTest]
        public IEnumerator ThreeFingerTapUsesTheActiveTouchscreenAndReleasesTheInputSubscription()
        {
            TerminalBuildOptions original = TerminalBuildProfile.Current;
            bool enabledBefore = UnityEngine.InputSystem.EnhancedTouch.EnhancedTouchSupport.enabled;
            InputSettings input = InputSystem.settings;
            InputSettings.BackgroundBehavior background = input.backgroundBehavior;
            InputSettings.EditorInputBehaviorInPlayMode routing = input.editorInputBehaviorInPlayMode;
            Touchscreen previous = Touchscreen.current;
            Touchscreen screen = null;
            try
            {
                // Input System routes pointer events to the Editor when the batch Game View lacks focus.
                input.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                input.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                screen = InputSystem.AddDevice<Touchscreen>();
                TerminalBuildOptions settings = TerminalBuildOptions.Unrestricted;
                settings.OpenGestures = OpenGestures.ThreeFingerTap;
                TerminalBuildProfile.Current = settings;
                yield return SpawnClosedTerminal("Packs/Themes/Medium.asset");
                yield return null;
                Assert.That(UnityEngine.InputSystem.EnhancedTouch.EnhancedTouchSupport.enabled, Is.True);
                QueueTouches(UnityEngine.InputSystem.TouchPhase.Began);
                yield return null;
                int active = 0;
                foreach (UnityEngine.InputSystem.EnhancedTouch.Touch contact in UnityEngine.InputSystem.EnhancedTouch.Touch.activeTouches)
                {
                    if (ReferenceEquals(contact.finger.screen, screen) && contact.inProgress)
                    {
                        ++active;
                    }
                }
                Assert.That(active, Is.EqualTo(3), "All three queued contacts must reach the player before release");
                Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed));
                QueueTouches(UnityEngine.InputSystem.TouchPhase.Ended);
                yield return null;
                yield return null;
                Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenSmall));
                _terminal.enabled = false;
                Assert.That(UnityEngine.InputSystem.EnhancedTouch.EnhancedTouchSupport.enabled, Is.EqualTo(enabledBefore));
            }
            finally
            {
                TerminalBuildProfile.Current = original;
                if (screen != null && screen.added)
                {
                    InputSystem.RemoveDevice(screen);
                }
                if (previous != null && previous.added)
                {
                    previous.MakeCurrent();
                }
                input.editorInputBehaviorInPlayMode = routing;
                input.backgroundBehavior = background;
            }

            void QueueTouches(UnityEngine.InputSystem.TouchPhase phase)
            {
                for (int id = 1; id <= 3; ++id)
                {
                    InputSystem.QueueStateEvent(
                        screen,
                        new TouchState
                        {
                            touchId = id,
                            phase = phase,
                            position = new Vector2(25f * id, 100f),
                        }
                    );
                }
            }
        }
#endif
#endif

        [UnityTest]
        public IEnumerator HeaderBuildsTabsChipsAndControls()
        {
            yield return SpawnOpenTerminal();

            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement header = root.Q("TerminalHeader");
            Assert.That(header != null, "The open terminal builds the header");
            Assert.That(header.Q<Button>("TerminalLogTab") != null, "The Log tab exists");
            Assert.That(
                header.Q<Button>("TerminalLogTab").ClassListContains("terminal-header-tab--active"),
                "The Log tab is the pressed tab while the other views have not landed"
            );
            Assert.That(header.Q<Label>("TerminalLogTabCount") != null, "The Log tab carries the line count");
            Assert.That(header.Q<Button>("TerminalActionsTab") != null, "The Actions tab exists for #243");
            Assert.That(header.Q<Button>("TerminalActionsTab").enabledSelf, Is.True, "The Actions tab is enabled");
            Assert.That(header.Q<Button>("TerminalWatchesTab") != null, "The Watches tab exists for #244");
            Assert.That(header.Q<Button>("TerminalWatchesTab").enabledSelf, Is.True, "The Watches tab is enabled");
            Assert.That(header.Q<Button>("TerminalSizeButton") != null, "The header size control replaces showGUIButtons");
            Assert.That(header.Q<Button>("TerminalCloseButton") != null, "The header close control replaces showGUIButtons");
            Assert.That(header.Q<Button>("TerminalCloseButton").Q<Label>("TerminalControlText").text, Is.EqualTo("×"), "The close control is an icon button");
            Assert.That(root.Q("StateButtonContainer") == null, "The on-screen button cluster is gone");
        }

        [UnityTest]
        public IEnumerator ClosingCancelsDeferredActionsSearchFocus()
        {
            yield return SpawnOpenTerminal();
            _terminal.SetMotionPreset(TerminalMotionPreset.Off);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            root.Q("TerminalRoot").style.width = 390;
            _terminal.SelectTab(TerminalTab.Actions);
            yield return WaitForRefresh();
            root.Q<Button>("TerminalActionsTab").Focus();
            yield return WaitForRefresh();
            using (KeyDownEvent slash = KeyDownEvent.GetPooled('\0', KeyCode.Slash, EventModifiers.None))
            {
                root.SendEvent(slash);
            }
            Assert.That(_terminal.ActiveTab, Is.EqualTo(TerminalTab.Log));
            _terminal.Close();
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed));
            _terminal.SetState(TerminalState.OpenFull);
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            Assert.That(_terminal.SearchOwnsFocus, Is.False);
            Assert.That(_terminal.InputOwnsFocus, Is.True);
        }

        [UnityTest]
        public IEnumerator HeaderControlsFitTheirTextWithoutOverlapping()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("layout check");
            yield return WaitForRefresh();

            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            VisualElement header = root.Q("TerminalHeader");
            Assert.That(terminalRoot != null && header != null, "The terminal root and header exist");

            terminalRoot.style.width = 640f;
            yield return WaitForRefresh();

            Button logTab = header.Q<Button>("TerminalLogTab");
            AssertButtonFitsText(logTab, "TerminalLogTabText");
            Label logTabText = logTab.Q<Label>("TerminalLogTabText");
            Label logTabCount = logTab.Q<Label>("TerminalLogTabCount");
            Assert.That(logTabText.worldBound.xMax, Is.LessThanOrEqualTo(logTabCount.worldBound.xMin + 0.5f), "Log tab title and count must sit side by side without overlapping");
            Assert.That(logTabCount.worldBound.xMax, Is.LessThanOrEqualTo(logTab.worldBound.xMax + 0.5f), "Log tab count must stay inside Log tab right bound");

            Button collapse = header.Q<Button>("LogCollapse");
            AssertButtonFitsText(collapse, "TerminalChipText");

            AssertHeaderLayoutClean(header);

            Button size = header.Q<Button>("TerminalSizeButton");
            Button close = header.Q<Button>("TerminalCloseButton");
            Assert.That(Mathf.Abs(size.worldBound.yMin - close.worldBound.yMin), Is.LessThanOrEqualTo(2f), "Size and close controls stay on the same row");

            terminalRoot.style.width = 300f;
            yield return WaitForRefresh();

            Assert.That(terminalRoot.ClassListContains("terminal-root--narrow"), Is.True, "300 px activates narrow header layout");
            AssertButtonFitsText(collapse, "TerminalChipText");
            AssertHeaderLayoutClean(header);
            VisualElement divider = header.Q("TerminalHeaderDivider");
            Assert.That(divider != null && divider.resolvedStyle.display == DisplayStyle.None, "Narrow header hides the vertical divider so it cannot orphan onto its own row");
        }

        [UnityTest]
        public IEnumerator NarrowHeaderRefitsTheSameControlsWhenTheFontChanges()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            VisualElement header = root.Q("TerminalHeader");
            root.style.width = 220;
            TextField field = root.Q<TextField>("CommandInput");
            const string Draft = "a draft that must scroll inside the editor instead of growing another row";
            field.value = Draft;
            Label clear = header.Q("LogSearchClear").Q<Label>("TerminalControlText");
            Terminal.Buffer.HandleLog("check", string.Empty, TerminalLogType.Message);
            header.Q<TextField>("LogSearchInput").value = "check";
            TerminalFontPack pack = LoadAsset<TerminalFontPack>("Packs/Fonts/Everything-All.asset");
            Assert.That(pack != null, Is.True);
            string[] paths =
            {
                "Press_Start_2P/PressStart2P-Regular",
                "Fira_Mono/FiraMono-Regular",
                "Cousine/Cousine-Regular",
                "Roboto_Condensed/static/RobotoCondensed-Medium",
                "Roboto_Condensed/static/RobotoCondensed-Regular",
                "Roboto_Mono/static/RobotoMono-Medium",
                "Roboto_Mono/static/RobotoMono-Regular",
            };
            foreach (string path in paths)
            {
                Font face = LoadAsset<Font>($"Fonts/{path}.ttf");
                Assert.That(face != null, Is.True, path);
                Assert.That(pack.Fonts, Does.Contain(face), path);
                Assert.That(face.HasCharacter('A'), Is.True, path);
                _terminal.SetFont(face);
                Assert.That(_terminal.CurrentFont, Is.EqualTo(face), path);
                yield return WaitForRefresh();
                yield return WaitForRefresh();
                Assert.That(field.value, Is.EqualTo(Draft), path);
                // TextCore measures some Roboto Mono faces wider on the LTS editors.
                float measured = header.Q<Label>(className: "terminal-header-title").layout.width;
                Assert.That(measured, Is.Positive, path);
                float expected =
                    88f < measured ? 8f
                    : 72f < measured ? 10f
                    : 11f;
                Assert.That(clear.resolvedStyle.fontSize, Is.EqualTo(expected), path);
                if (path.StartsWith("Press", System.StringComparison.Ordinal))
                {
                    Assert.That(expected, Is.EqualTo(8f), path);
                }
                AssertButtonFitsText(header.Q<Button>("TerminalWatchesTab"), "TerminalWatchesTabText");
                AssertButtonFitsText(header.Q<Button>("LogSearchClear"), "TerminalControlText");
                AssertHeaderLayoutClean(header);
                Assert.That(root.Q("InputContainer").worldBound.height, Is.EqualTo(44f).Within(0.5f), path);
            }
        }

        [UnityTest]
        public IEnumerator NarrowHeaderSharesTheTopRowAndReleasesIdleSearchSpace()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("layout check", string.Empty, TerminalLogType.Message);
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            VisualElement header = root.Q("TerminalHeader");
            TextField search = header.Q<TextField>("LogSearchInput");
            Button messages = header.Q<Button>("LogMessages");
            foreach (int width in new[] { 300, 220, 390, 479 })
            {
                root.style.width = width;
                search.value = string.Empty;
                yield return WaitForRefresh();
                yield return WaitForRefresh();
                string idle = DescribeHeader(header);
                Assert.That(header.layout.height, Is.LessThanOrEqualTo(360 <= width ? 96 : 144), idle);
                Assert.That(header.Q("LogSearchNext").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), idle);
                Assert.That(messages.Q<Label>("TerminalChipText").text, Is.EqualTo("1"), idle);
                Assert.That(messages.tooltip, Does.Contain("messages"));
                VisualElement editor = search.Q("unity-text-input");
                VisualElement searchFace = search.Q("TerminalSearchFace");
                Rect text = editor.LocalToWorld(editor.contentRect);
                Assert.That(editor.worldBound.height, Is.GreaterThanOrEqualTo(44f), idle);
                Assert.That(text.height, Is.GreaterThanOrEqualTo(18f), idle);
                Assert.That(text.yMin, Is.GreaterThan(searchFace.worldBound.yMin), idle);
                Assert.That(text.yMax, Is.LessThan(searchFace.worldBound.yMax), idle);
                AssertHeaderLayoutClean(header);
                search.value = "check";
                yield return WaitForRefresh();
                yield return WaitForRefresh();
                string active = DescribeHeader(header);
                Assert.That(header.layout.height, Is.LessThanOrEqualTo(300 <= width ? 136 : 178), active);
                AssertCompactFace(search, "TerminalSearchFace");
                AssertCompactFace(root.Q("InputContainer"), "TerminalInputFace");
                Assert.That(root.Q<Label>("InputCaret").resolvedStyle.unityTextAlign, Is.EqualTo(TextAnchor.MiddleCenter));
                Assert.That(root.Q("JumpToLatestButton").Q<Label>("TerminalControlText").text, Is.EqualTo("Latest"));
                foreach (string name in HeaderActions)
                {
                    Button action = header.Q<Button>(name);
                    AssertCompactFace(action, "TerminalControlText");
                    AssertButtonFitsText(action, "TerminalControlText");
                }
                if (300 <= width)
                {
                    Assert.That(search.worldBound.yMin, Is.EqualTo(header.Q("LogSearchNext").worldBound.yMin).Within(1f), active);
                    Assert.That(search.Q("unity-text-input").worldBound.width, Is.GreaterThanOrEqualTo(140f), active);
                    Assert.That(header.Q("LogSearchCount").worldBound.xMax, Is.LessThanOrEqualTo(header.Q("LogErrors").worldBound.xMin + 0.5f), active);
                }
                foreach (string name in new[] { "LogErrors", "LogWarnings", "LogMessages", "LogCollapse" })
                {
                    Button chip = header.Q<Button>(name);
                    VisualElement face = chip.Q("TerminalChipFace");
                    Assert.That(face, Is.Not.Null, name + active);
                    Assert.That(face.pickingMode, Is.EqualTo(PickingMode.Ignore), name + active);
                    Assert.That(face.worldBound.height, Is.InRange(22f, 28f), name + active);
                    if (!string.Equals(name, "LogCollapse", System.StringComparison.Ordinal))
                    {
                        Assert.That(face.worldBound.width, Is.InRange(34f, 44f), name + active);
                    }
                    AssertButtonFitsText(chip, "TerminalChipText");
                }
                Assert.That(header.Q<Label>("LogSearchCount").text, Is.EqualTo("1 of 1 (1/1)"), active);
                AssertHeaderLayoutClean(header);
                foreach (
                    string name in new[]
                    {
                        "TerminalLogTab",
                        "TerminalActionsTab",
                        "TerminalWatchesTab",
                        "TerminalSizeButton",
                        "TerminalCloseButton",
                        "LogSearchInput",
                        "LogSearchPrevious",
                        "LogSearchNext",
                        "LogSearchClear",
                        "LogErrors",
                        "LogWarnings",
                        "LogMessages",
                        "LogCollapse",
                    }
                )
                {
                    VisualElement control = header.Q(name);
                    Rect box = control.worldBound;
                    Assert.That(box.width, Is.GreaterThanOrEqualTo(43.99f), name + active);
                    Assert.That(box.height, Is.GreaterThanOrEqualTo(43.99f), name + active);
                    Assert.That(box.xMin, Is.GreaterThanOrEqualTo(header.worldBound.xMin - 0.5f), name + active);
                    Assert.That(box.xMax, Is.LessThanOrEqualTo(header.worldBound.xMax + 0.5f), name + active);
                }
                foreach (string tab in new[] { "TerminalLogTab", "TerminalActionsTab", "TerminalWatchesTab" })
                {
                    Button button = header.Q<Button>(tab);
                    AssertCompactFace(button, tab + "Text");
                    AssertButtonFitsText(button, tab + "Text");
                    Assert.That(button.worldBound.yMin, Is.EqualTo(header.Q("TerminalCloseButton").worldBound.yMin).Within(0.5f), active);
                }
                Assert.That(messages.worldBound.yMin, Is.EqualTo(header.Q("LogCollapse").worldBound.yMin).Within(0.5f), active);
                AssertButtonFitsText(header.Q<Button>("LogCollapse"), "TerminalChipText");
            }

            _terminal.SelectTab(TerminalTab.Actions);
            yield return WaitForRefresh();
            Assert.That(header.Q("LogSeverities").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(header.Q("LogSearchInput").parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            _terminal.SelectTab(TerminalTab.Log);
            root.style.width = FullHeaderWidth;
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            Assert.That(messages.Q<Label>("TerminalChipText").text, Is.EqualTo("1 Message"));
            Assert.That(messages.Q("TerminalChipFace").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(header.Q("LogSearchCount").parent, Is.SameAs(search.parent));
            Assert.That(search.value, Is.EqualTo("check"));
            Assert.That(header.Q<Label>("LogSearchCount").text, Is.EqualTo("1 of 1 (1/1)"), "Widening the search hint keeps the query");
            Assert.That(header.Q<Label>("TerminalActionsTabText").text, Is.EqualTo("Actions"));
            Assert.That(header.Q<Label>("TerminalWatchesTabText").text, Is.EqualTo("Watches"));
            Assert.That(search.Q("TerminalSearchFace").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q("TerminalInputFace").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.Q("JumpToLatestButton").Q<Label>("TerminalControlText").text, Is.EqualTo("Jump to latest"));
            Assert.That(header.Q("LogSeverities").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(header.layout.height, Is.EqualTo(HeaderRowHeight).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator ActionsKeepsWindowControlsOnTheTabRowAndSlashRevealsLogSearch()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("action A", string.Empty, TerminalLogType.Message);
            Terminal.Buffer.HandleLog("action B", string.Empty, TerminalLogType.Message);
            yield return WaitForRows(2);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement panel = root.Q("TerminalRoot");
            VisualElement header = root.Q("TerminalHeader");
            TextField search = header.Q<TextField>("LogSearchInput");
            foreach (int width in new[] { 300, 480, 640, 960, 1120, 1280, 1600 })
            {
                panel.style.width = width;
                _terminal.SelectTab(TerminalTab.Actions);
                yield return WaitForRefresh();
                yield return WaitForRefresh();
                string boxes = DescribeHeader(header);
                AssertHeaderLayoutClean(header);
                Assert.That(header.layout.height, Is.LessThanOrEqualTo(46f), boxes);
                Assert.That(header.Q("TerminalActionsTab").worldBound.center.y, Is.EqualTo(header.Q("TerminalCloseButton").worldBound.center.y).Within(1f), boxes);
                DisplayStyle logTools = width < 1280 ? DisplayStyle.None : DisplayStyle.Flex;
                Assert.That(header.Q("LogSeverities").resolvedStyle.display, Is.EqualTo(logTools), boxes);
                Assert.That(search.parent.resolvedStyle.display, Is.EqualTo(logTools), boxes);
                search.value = "action";
                yield return WaitForRefresh();
                string filtered = DescribeHeader(header);
                AssertHeaderLayoutClean(header);
                Assert.That(header.layout.height, Is.LessThanOrEqualTo(46f), filtered);
                Assert.That(IsDisplayed(header.Q("LogSearchNext")), Is.False, filtered);
                Assert.That(IsDisplayed(header.Q("LogSearchClear")), Is.EqualTo(1280 <= width), filtered);
                if (1280 <= width)
                {
                    Assert.That(search.Q("unity-text-input").worldBound.width, Is.GreaterThanOrEqualTo(75f), filtered);
                }
                header.Q<Button>("TerminalActionsTab").Focus();
                yield return WaitForRefresh();
                using (KeyDownEvent slash = KeyDownEvent.GetPooled('\0', KeyCode.Slash, EventModifiers.None))
                {
                    root.SendEvent(slash);
                }
                yield return WaitForRefresh();
                yield return WaitForRefresh();
                Assert.That(_terminal.ActiveTab, Is.EqualTo(TerminalTab.Log), boxes);
                Assert.That(search.parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), boxes);
                Assert.That(_terminal.SearchOwnsFocus, Is.True, boxes);
                Assert.That(search.value, Is.EqualTo("action"));
                Assert.That(IsDisplayed(header.Q("LogSearchNext")), Is.True);
                Assert.That(IsDisplayed(header.Q("LogSearchClear")), Is.True);
                search.value = string.Empty;
                yield return WaitForRefresh();
            }
        }

        [UnityTest]
        public IEnumerator SeverityChipsShowGlyphCountAndStrikeState()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            root.Q("TerminalRoot").style.width = FullHeaderWidth;
            yield return WaitForRefresh();
            Terminal.Buffer.Clear();
            Terminal.Log("one");
            yield return WaitForRefresh();

            VisualElement severities = root.Q("LogSeverities");
            Assert.That(severities != null, "The severity chip row exists");

            Button messages = severities.Q<Button>("LogMessages");
            Button warnings = severities.Q<Button>("LogWarnings");
            Button errors = severities.Q<Button>("LogErrors");
            Assert.That(messages != null && warnings != null && errors != null, "All three chips exist");
            Assert.That(messages.Q<Label>("TerminalChipGlyph").text, Is.EqualTo("·"), "Messages carry the dot glyph");
            Assert.That(warnings.Q<Label>("TerminalChipGlyph").text, Is.EqualTo("▲"), "Warnings carry the triangle glyph");
            Assert.That(errors.Q<Label>("TerminalChipGlyph").text, Is.EqualTo("■"), "Errors carry the block glyph");
            Assert.That(messages.Q<Label>("TerminalChipText").text, Is.EqualTo("1 Message"), "The chip counts before the type word");

            Submit(messages);
            yield return WaitForRefresh();
            Assert.That(messages.ClassListContains("terminal-type-chip--excluded"), "A toggled-off chip is marked excluded");
            Assert.That(messages.style.display, Is.Not.EqualTo(DisplayStyle.None), "An off chip stays visible, struck through");
            Assert.That(messages.Q<Label>("TerminalChipStrike").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The strike overlay shows the off state without color");

            Submit(messages);
            yield return WaitForRefresh();
            Assert.That(messages.ClassListContains("terminal-type-chip--excluded"), Is.False, "Toggling back on clears the excluded state");
        }

        /*
            Legacy-only Classic sheets define no roles, so the chips and Quick
            launch reach their colors through LegacyColors.uss (#475). Status
            glyphs sit on the raised chip fill, never on the selection fill.
         */
        [UnityTest]
        public IEnumerator ClassicSheetsColorTheChipsAndQuickLaunchThroughLegacyColors()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            VisualElement severities = root.Q("LogSeverities");
            Button messages = severities.Q<Button>("LogMessages");
            Button warnings = severities.Q<Button>("LogWarnings");
            Button errors = severities.Q<Button>("LogErrors");
            foreach (string theme in ClassicThemes)
            {
                _terminal.SetTheme(theme);
                yield return WaitForRefresh();
                ResolveStyles(terminalRoot);
                Assert.That(terminalRoot.ClassListContains("dxt-legacy"), Is.True, theme);
                Assert.That(terminalRoot.Q("TerminalMark").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), theme);
                Assert.That(terminalRoot.Q<Label>(className: "terminal-header-title").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), theme);
                Assert.AreEqual(ReadThemeColor(terminalRoot, "--button-bg"), (Color32)errors.resolvedStyle.backgroundColor, $"{theme}: an on chip is raised, not selected");
                AssertHeaderText(terminalRoot, errors.Q<Label>("TerminalChipGlyph"), "--text-error", errors.resolvedStyle.backgroundColor);
                AssertHeaderText(terminalRoot, warnings.Q<Label>("TerminalChipGlyph"), "--text-warning", warnings.resolvedStyle.backgroundColor);
                AssertHeaderText(terminalRoot, messages.Q<Label>("TerminalChipGlyph"), "--text-shell", messages.resolvedStyle.backgroundColor);
                AssertHeaderText(terminalRoot, errors.Q<Label>("TerminalChipText"), "--input-text-color", errors.resolvedStyle.backgroundColor);
            }

            CommandPaletteUI palette = _terminalObject.AddComponent<CommandPaletteUI>();
            palette._uiDocument = _terminal._uiDocument;
            palette._themePack = _terminal._themePack;
            palette.Open();
            yield return null;
            palette._input.value = "classicnosuchcommand";
            yield return null;
            Assert.That(palette.Submit(), Is.False, "An unknown command fails and shows the error block");
            VisualElement paletteRoot = palette._paletteRoot;
            VisualElement container = paletteRoot.Q("PaletteInputContainer");
            foreach (string theme in ClassicThemes)
            {
                foreach (string other in ClassicThemes)
                {
                    paletteRoot.EnableInClassList(other, string.Equals(other, theme, System.StringComparison.Ordinal));
                }

                yield return WaitForRefresh();
                ResolveStyles(paletteRoot);
                Assert.That(paletteRoot.ClassListContains("dxt-legacy"), Is.True, theme);
                Assert.AreEqual((Color32)FieldText(paletteRoot, "--caret-color"), (Color32)paletteRoot.Q<Label>("PalettePrompt").resolvedStyle.color, $"{theme}: the prompt shows");
                Assert.AreEqual(ReadThemeColor(paletteRoot, "--input-field-bg"), (Color32)container.resolvedStyle.backgroundColor, theme);
                AssertUniformBorder(container, 1f, ReadThemeColor(paletteRoot, "--text-error"), $"{theme}: a failed run marks the input border");
                Assert.AreEqual(0f, palette._input.Q("unity-text-input").resolvedStyle.backgroundColor.a, $"{theme}: no grey block inside the input");
                Assert.AreEqual(ReadThemeColor(paletteRoot, "--text-error"), (Color32)palette._feedback.resolvedStyle.borderTopColor, $"{theme}: the error block has its border");
            }
        }

        /*
            #494: a runtime theme set on a never-opened terminal must survive
            the first open. The built tree draws it; the persisted theme
            InitializeTheme resolves must not reset it away.
         */
        [UnityTest]
        public IEnumerator ThemeSetBeforeFirstOpenSurvivesTheOpen()
        {
            yield return SpawnClosedTerminal("Packs/Themes/Dx.asset");

            _terminal.SetTheme("dx-paper");
            Assert.AreEqual("dx-paper", _terminal.CurrentFriendlyTheme, "SetTheme on a closed terminal reports the new theme at once");

            _terminal.SetState(TerminalState.OpenFull);
            yield return null;
            yield return null;

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The terminal input field should exist after the terminal opens");
            VisualElement terminalRoot = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            Assert.That(terminalRoot != null, "The first open builds the tree");
            Assert.That(terminalRoot.ClassListContains("dx-paper-theme"), Is.True, "The terminal draws the theme set before the first open");
            Assert.AreEqual("dx-paper-theme", _terminal.CurrentTheme, "CurrentTheme keeps the theme set before the first open");
        }

        /*
            F5 (#477): actions are ghost buttons, toggles are chips with one
            border on all four sides, and the current tab is ink over a 2 px
            accent indicator drawn as a child, not a one-sided border (#371).
         */
        [UnityTest]
        public IEnumerator HeaderMarkLeavesRoomForSearchAndTheNarrowFontProbe()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = FullHeaderWidth;
            VisualElement header = root.Q("TerminalHeader");
            VisualElement mark = header.Q("TerminalMark");
            Label title = header.Q<Label>(className: "terminal-header-title");
            Assert.That(mark, Is.Not.Null);
            foreach (string theme in new[] { "dx-dark-theme", "dx-paper-theme", "phosphor-theme", "dx-high-contrast-theme" })
            {
                _terminal.SetTheme(theme);
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(mark.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), theme);
                Assert.That(title.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), theme);
                string texture = string.Equals(theme, "dx-paper-theme", System.StringComparison.Ordinal) ? "TerminalMarkPaper" : "TerminalMark";
                Assert.That(mark.resolvedStyle.backgroundImage.texture.name, Is.EqualTo(texture), theme);
                Assert.That(mark.layout.width, Is.EqualTo(22f).Within(0.5f), theme);
                Assert.That(mark.worldBound.xMax, Is.LessThanOrEqualTo(header.Q("TerminalTabs").worldBound.xMin), theme);
                Assert.That(header.layout.height, Is.EqualTo(HeaderRowHeight).Within(0.5f), theme);
            }

            root.style.width = 390f;
            yield return WaitForRefresh();
            ResolveStyles(root);
            Assert.That(mark.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(title.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
            Assert.That(title.layout.width, Is.GreaterThan(0f), "The title still measures the active font at touch sizes.");
            AssertHeaderLayoutClean(header);

            root.style.width = FullHeaderWidth;
            yield return WaitForRefresh();
            ResolveStyles(root);
            Assert.That(mark.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(title.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator DxDarkHeaderUsesGhostActionsBorderedTogglesAndATabIndicator()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertHeaderChrome("dx-dark-theme", DxRoles);
        }

        [UnityTest]
        public IEnumerator SubmittedTabsStayReadableBeforeThePressClears()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = FullHeaderWidth;
            foreach (string theme in new[] { "dx-dark-theme", "dx-paper-theme", "phosphor-theme", "dx-high-contrast-theme" })
            {
                _terminal.SetTheme(theme);
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
                Assert.That(root.ClassListContains("terminal-root--narrow"), Is.False, theme);

                foreach (string name in new[] { "TerminalActionsTab", "TerminalWatchesTab", "TerminalLogTab" })
                {
                    Button tab = root.Q<Button>(name);
                    Submit(tab);
                    // Resolve the pressed style in the same frame. The next frame may come after release.
                    ResolveStyles(root);
                    Assert.That(tab.ClassListContains("terminal-header-tab--active"), Is.True, name);
                    Color text = tab.Q<Label>(className: "terminal-header-tab-text").resolvedStyle.color;
                    Color panel = root.Q("TerminalHeader").resolvedStyle.backgroundColor;
                    Color fill = tab.resolvedStyle.backgroundColor;
                    Assert.That(ThemeContrast.Measure(text, panel, fill).Ratio, Is.GreaterThanOrEqualTo(4.5), $"{theme} {name}");
                }
            }
        }

        [UnityTest]
        public IEnumerator ClassicHeaderFollowsEachControlThroughThemeAndFilterChanges()
        {
            yield return SpawnOpenTerminal("Packs/Themes/ClassicThemes.asset");
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = FullHeaderWidth;
            Button messages = root.Q<Button>("LogMessages");
            foreach (string theme in new[] { "berry-smoothie-theme", "commodore64-theme", "dracula-theme", "dark-theme", "berry-smoothie-theme" })
            {
                _terminal.SetTheme(theme);
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
                Assert.That(root.ClassListContains("terminal-root--narrow"), Is.False, theme);
                AssertHeaderText(root, root.Q<Label>(className: "terminal-header-title"), "--text-shell");
                AssertHeaderText(root, root.Q<Label>("TerminalActionsTabText"), "--text-shell");
                AssertHeaderText(root, root.Q<Label>("TerminalLogTabText"), "--input-text-color");
                Color field = root.Q<TextField>("LogSearchInput").Q("unity-text-input").resolvedStyle.backgroundColor;
                AssertHeaderText(root, root.Q<Label>("LogSearchHint"), "--text-shell", field);
                AssertHeaderText(root, root.Q<Label>("LogSearchShortcut"), "--text-shell", field);
                AssertHeaderText(root, messages.Q<Label>("TerminalChipGlyph"), "--text-shell", messages.resolvedStyle.backgroundColor);
                AssertHeaderText(root, messages.Q<Label>("TerminalChipText"), "--input-text-color", messages.resolvedStyle.backgroundColor);
                Submit(messages);
                yield return new WaitForSecondsRealtime(SimulatedClickSeconds);
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(messages.ClassListContains("terminal-type-chip--excluded"), Is.True, theme);
                AssertHeaderText(root, messages.Q<Label>("TerminalChipText"), "--text-shell");
                AssertHeaderText(root, messages.Q<Label>("TerminalChipGlyph"), "--text-shell");
                Submit(messages);
                yield return new WaitForSecondsRealtime(SimulatedClickSeconds);
                yield return WaitForRefresh();
            }
        }

        [UnityTest]
        public IEnumerator ClassicSamplingRateAndNarrowCaptionUseTheResolvedHeader()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            StyleSheet overrides = LoadAsset<StyleSheet>("Tests/Runtime/HeaderColorOverrides.uss");
            Assert.That(overrides != null, "The header override sheet must import.");
            root.styleSheets.Add(overrides);
            root.AddToClassList("test-translucent-header");
            root.style.width = FullHeaderWidth;
            _terminal.SelectTab(TerminalTab.Watches);
            yield return WaitForRefresh();
            ResolveStyles(root);

            Label rate = root.Q<Label>("TerminalWatchesSamplingRate");
            Assert.That(IsDisplayed(rate), Is.True);
            Assert.That(root.Q("TerminalHeader").resolvedStyle.backgroundColor.a, Is.EqualTo(1f));
            AssertHeaderText(root, rate, "--text-shell");
            Assert.AreEqual((Color32)Color.black, (Color32)rate.resolvedStyle.color);

            root.style.width = NarrowWidth;
            yield return WaitForRefresh();
            ResolveStyles(root);
            Assert.That(root.ClassListContains("terminal-root--narrow"), Is.True);
            Label caption = root.Q<Label>("TerminalWatchesTabText");
            Assert.That(IsDisplayed(caption), Is.True);
            AssertHeaderText(root, caption, "--button-text", caption.resolvedStyle.backgroundColor);
            Assert.AreEqual((Color32)Color.black, (Color32)caption.resolvedStyle.color);

            // A dark button changes the caption without changing the sampling rate.
            root.AddToClassList("test-opaque-button");
            yield return WaitForRefresh();
            ResolveStyles(root);
            AssertHeaderText(root, caption, "--button-text", caption.resolvedStyle.backgroundColor);
            Assert.AreEqual((Color32)Color.white, (Color32)caption.resolvedStyle.color);
            AssertHeaderText(root, rate, "--text-shell");
        }

        [UnityTest]
        public IEnumerator ClassicHeaderUsesGhostActionsBorderedTogglesAndATabIndicator()
        {
            yield return SpawnOpenTerminal();
            yield return AssertHeaderChrome("dark-theme", LegacyRoles);
        }

        /*
            F5 (#477): a focused input has a selection-line border; Quick
            launch keeps an error-line border after a failed run until the line
            changes; any other input has a line border.
         */
        [UnityTest]
        public IEnumerator DxDarkInputsDrawFocusedAndFailedBorders()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertInputChrome("dx-dark-theme", DxInputRoles);
        }

        [UnityTest]
        public IEnumerator ClassicInputsDrawFocusedAndFailedBorders()
        {
            yield return SpawnOpenTerminal();
            yield return AssertInputChrome("dark-theme", LegacyInputRoles);
        }

        /*
            F5c (#477): at full width the header is one 38 px row (DESIGN.md
            5), also while a search shows its count.
         */
        [UnityTest]
        public IEnumerator DxDarkFullWidthHeaderKeepsOneRowWhileSearching()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertFullWidthHeaderRow("dx-dark-theme");
        }

        [UnityTest]
        public IEnumerator ClassicFullWidthHeaderKeepsOneRowWhileSearching()
        {
            yield return SpawnOpenTerminal();
            yield return AssertFullWidthHeaderRow("dark-theme");
        }

        /*
            F8 (#490): the input row is 44 px at every text size with the
            prompt inside its border; the header search has a line border and
            a hint while empty; the chips read Errors, Warnings, Messages
            (DESIGN.md 5).
         */
        [UnityTest]
        public IEnumerator DxDarkInputRowAndHeaderSearchFollowTheBoard()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertInputRowAndSearch("dx-dark-theme", DxInputRoles, "--dxt-accent");
        }

        [UnityTest]
        public IEnumerator ClassicInputRowAndHeaderSearchFollowTheBoard()
        {
            yield return SpawnOpenTerminal();
            yield return AssertInputRowAndSearch("dark-theme", LegacyInputRoles, "--input-text-color");
        }

        /*
            F11 (#493): the signature line draws the command and its arguments
            in ink, the help in ink-muted, and marks the active argument with
            the selection fill and outline (DESIGN.md 4.4). Classic sheets
            reach the line through LegacyColors.uss.
         */
        [UnityTest]
        public IEnumerator DxDarkSignatureLineMarksTheActiveArgument()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            RegisterSpawnCommand();
            yield return AssertSignatureLine("dx-dark-theme", DxSignatureRoles);
        }

        [UnityTest]
        public IEnumerator ClassicCompletionRowsFollowTheSelectionAndTheme()
        {
            yield return SpawnOpenTerminal("Packs/Themes/ClassicThemes.asset");
            RegisterSpawnCommand();
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = FullHeaderWidth;
            TextField field = _terminal._commandInput;
            const string prefix = "spawn g";
            foreach (string theme in new[] { "berry-smoothie-theme", "dark-theme", "dracula-theme", "berry-smoothie-theme" })
            {
                _terminal.SetTheme(theme);
                field.value = string.Empty;
                yield return null;
                field.value = prefix;
                yield return null;
                TextSelectionFixture.PrepareCaret(field);
                ListView suggestions = _terminal.CompletionList;
                int budget = FrameBudget;
                while (
                    0 < budget--
                    && (
                        field.cursorIndex != prefix.Length
                        || suggestions.Q(className: "autocomplete-item") == null
                        || suggestions.Q(className: "autocomplete-item-selected") == null
                    )
                )
                {
                    field.SelectRange(prefix.Length, prefix.Length);
                    yield return null;
                }
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
                Assert.That(field.cursorIndex, Is.EqualTo(prefix.Length));
                AssertRow("autocomplete-item", "--button-text", "--button-bg");
                AssertRow("autocomplete-item-selected", "--button-selected-text", "--button-selected-bg");
                Assert.AreEqual(CompletionText(root, "--text-shell"), (Color32)root.Q<Label>("CompletionKeys").resolvedStyle.color, theme);
                Assert.AreEqual(CompletionText(root, "--button-text", "--button-bg"), (Color32)root.Q<Label>("CompletionArgument").resolvedStyle.color, theme);

                void AssertRow(string state, string text, string fill)
                {
                    VisualElement row = suggestions.Q(className: state);
                    Assert.That(row, Is.Not.Null, $"{theme} {state}");
                    Assert.AreEqual(ReadThemeColor(root, fill), (Color32)row.resolvedStyle.backgroundColor, theme);
                    Color32 expected = CompletionText(root, text, fill);
                    foreach (string name in new[] { "CompletionKind", "CompletionName", "CompletionDescription", "CompletionHint" })
                    {
                        Assert.AreEqual(expected, (Color32)row.Q<Label>(name).resolvedStyle.color, $"{theme} {state} {name}");
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator ClassicSignatureLineDrawsThroughLegacyColors()
        {
            yield return SpawnOpenTerminal();
            RegisterSpawnCommand();
            foreach (string theme in ClassicThemes)
            {
                yield return AssertSignatureLine(theme, LegacySignatureRoles);
            }
        }

        /*
            F8b (#497): Unity draws a 1 px caret, so the input hides it and
            draws a 2 x 18 px caret at the cursor index (DESIGN.md 5).
         */
        [UnityTest]
        public IEnumerator DxDarkInputDrawsATwoPixelCaretAtTheCursor()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertInputCaret("dx-dark-theme", "--dxt-accent");
        }

        [UnityTest]
        public IEnumerator ClassicCommandInkFollowsTheFieldThroughFocusAndThemeChanges()
        {
            yield return SpawnOpenTerminal("Packs/Themes/ClassicThemes.asset");
            Assert.That(Terminal.Shell.AddCommand("viewtheme", _ => { }), Is.True);
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            TextField input = _terminal._commandInput;
            Label overlay = input.Q<Label>("CommandInputHighlight");
            VisualElement native = input.Q<TextElement>(className: "unity-text-element") ?? input.Q("unity-text-input");
            foreach (string theme in new[] { "berry-smoothie-theme", "dark-theme", "slime-theme", "berry-smoothie-theme" })
            {
                _terminal.SetTheme(theme);
                input.value = string.Empty;
                input.Blur();
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
                Color command = FieldText(root, "--input-text-color");
                Color muted = FieldText(root, "--text-shell");
                Color panel = ThemeValue(root, "--terminal-bg");
                Color field = ThemeValue(root, "--input-field-bg");
                Color error = ThemeContrast.LogInk(ThemeValue(root, "--text-error"), panel, field);
                Assert.AreEqual((Color32)command, (Color32)native.resolvedStyle.color, theme);
                Assert.AreEqual((Color32)command, (Color32)root.Q<Label>("InputCaret").resolvedStyle.color, theme);
                Assert.AreEqual((Color32)muted, (Color32)root.Q<Label>(InputHintsName).resolvedStyle.color, theme);
                input.Focus();
                input.value = "viewtheme ";
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(overlay.text, Does.Contain($"<color=#{ColorUtility.ToHtmlStringRGBA(command)}>"), theme);
                Assert.AreEqual((Color32)command, (Color32)overlay.resolvedStyle.color, theme);
                input.value = "missingcommand ";
                yield return WaitForRefresh();
                Assert.That(overlay.text, Does.Contain($"<color=#{ColorUtility.ToHtmlStringRGBA(error)}>"), theme);
            }
        }

        [UnityTest]
        public IEnumerator ClassicInputDrawsATwoPixelCaretAtTheCursor()
        {
            yield return SpawnOpenTerminal();
            yield return AssertInputCaret("dark-theme", "--input-text-color");
        }

        /*
            F12 (#508): the input row names its bound keys at the right in
            ink-muted, and hides them when the line reaches them (DESIGN.md 5).
         */
        [UnityTest]
        public IEnumerator DxDarkInputRowShowsKeyHintsAtTheRight()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertInputHints("dx-dark-theme", "--dxt-ink-muted");
        }

        [UnityTest]
        public IEnumerator ClassicInputRowShowsKeyHintsAtTheRight()
        {
            yield return SpawnOpenTerminal();
            yield return AssertInputHints("dark-theme", "--text-shell");
        }

        /*
            F9 (#491): after a failed run the Quick launch error block leads
            with an error-colored glyph; the error-line border marks the block
            (DESIGN.md 3.2). F13 (#509): the message is ink-body and only the
            unknown command is ink, as on the restore boards.
         */
        [UnityTest]
        public IEnumerator DxDarkQuickLaunchErrorBlockDrawsAGlyphAndInkText()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertQuickLaunchErrorBlock("dx-dark-theme", new ErrorBlockRoles("--dxt-ink-body", "--dxt-ink", "--dxt-error", "--dxt-error-line"));
        }

        [UnityTest]
        public IEnumerator ClassicQuickLaunchErrorBlockDrawsAGlyphAndInkText()
        {
            yield return SpawnOpenTerminal();
            yield return AssertQuickLaunchErrorBlock("dark-theme", new ErrorBlockRoles("--text-message", "--input-text-color", "--text-error", "--text-error"));
        }

        /*
            F7 (#489): an echo row draws its command after the glyph, and its
            text box measures the line like a message row (DESIGN.md 4.6, 5).
         */
        [UnityTest]
        public IEnumerator DxDarkEchoRowsDrawTheCommandText()
        {
            yield return SpawnOpenTerminal("Packs/Themes/Dx.asset");
            yield return AssertEchoRowDrawsCommandText("dx-dark-theme");
        }

        [UnityTest]
        public IEnumerator ClassicEchoRowsDrawTheCommandText()
        {
            yield return SpawnOpenTerminal();
            yield return AssertEchoRowDrawsCommandText("dark-theme");
        }

        [UnityTest]
        public IEnumerator NarrowTerminalSuggestionStaysInsideTheValidationBar()
        {
            yield return SpawnOpenTerminal();
            Assert.That(Terminal.Shell.AddCommand("spawn", _ => { }), Is.True);
            VisualElement panel = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            _terminal._commandInput.value = "spwan goblin";
            foreach (int width in new[] { 300, 390, 479, 480 })
            {
                panel.style.width = width;
                yield return WaitForRefresh();
                CheckResponsiveControl(panel, panel.Q("CommandValidation"), panel.Q<Button>("CommandValidationSuggestion"), width);
            }
        }

        [UnityTest]
        public IEnumerator SearchKeepsTheRowInkAndAdaptsToClassicThemeChanges()
        {
            yield return SpawnOpenTerminal("Packs/Themes/ClassicThemes.asset");
            Terminal.Buffer.Clear();
            const string message = "Enemy target is missing";
            Terminal.Buffer.HandleLog(message, "  at Test.Site ()", TerminalLogType.Error);
            yield return WaitForRows(1);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            TextField search = root.Q<TextField>("LogSearchInput");
            search.value = "target";
            yield return WaitForRefresh();
            foreach (string theme in new[] { "berry-smoothie-theme", "dark-theme", "slime-theme" })
            {
                _terminal.SetTheme(theme);
                yield return WaitForRefresh();
                ResolveStyles(root);
                yield return WaitForRefresh();
                VisualElement row = root.Q(className: "terminal-log-row--error");
                TextField field = row.Q<TextField>();
                Label overlay = field.Q<Label>("LogSyntaxHighlight");
                Assert.That(field.value, Is.EqualTo(message), theme);
                Assert.That(overlay.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), theme);
                if (string.Equals(theme, "dark-theme", System.StringComparison.Ordinal))
                {
                    // The Dark theme uses pale input ink and blue command echoes.
                    Assert.That(overlay.text, Does.Contain("<mark=#F2F2F729><color=#F2F2F7FF>target</color></mark>"));
                }
                else
                {
                    Assert.That(overlay.text, Is.EqualTo("Enemy <u>target</u> is missing"), theme);
                }

                field.Focus();
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(row.ClassListContains("terminal-log-row--expanded"), Is.True, theme);
                Assert.AreEqual((Color32)row.Q<Label>("TerminalLogGlyph").resolvedStyle.color, (Color32)overlay.resolvedStyle.color, theme);
                search.Focus();
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(row.ClassListContains("terminal-log-row--expanded"), Is.False, theme);
                Assert.AreEqual((Color32)row.Q<Label>("TerminalLogGlyph").resolvedStyle.color, (Color32)overlay.resolvedStyle.color, theme);
            }
        }

        [UnityTest]
        public IEnumerator ClassicLogInkTracksTheThemeAndExpandedError()
        {
            yield return SpawnOpenTerminal("Packs/Themes/ClassicThemes.asset");
            Terminal.Buffer.Clear();
            Terminal.Log("a plain line");
            Terminal.Log(TerminalLogType.Input, EchoLine);
            Terminal.Buffer.HandleLog("a failed operation", "  at Test.Site ()", TerminalLogType.Error);
            yield return WaitForRows(3);

            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            VisualElement rows = root.Q<ScrollView>("LogScrollView").contentContainer;
            VisualElement error = rows.Q(className: "terminal-log-row--error");
            TextField field = error.Q<TextField>();
            VisualElement input = field.Q("unity-text-input");
            VisualElement native = input.Q<TextElement>(className: "unity-text-element") ?? input;
            foreach (string theme in new[] { "berry-smoothie-theme", "slime-theme", "blueprint-theme", "dark-theme", "berry-smoothie-theme" })
            {
                _terminal.SetTheme(theme);
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(root.ClassListContains(theme), Is.True, theme);
                Assert.That(root.customStyle.TryGetValue(new CustomStyleProperty<Color>("--terminal-bg"), out Color terminal), Is.True);
                Assert.That(root.customStyle.TryGetValue(new CustomStyleProperty<Color>("--button-bg"), out Color card), Is.True);
                if (!root.customStyle.TryGetValue(new CustomStyleProperty<Color>("--text-selection-overlay"), out Color selection))
                {
                    selection = new Color(124f / 255f, 167f / 255f, 225f / 255f, 0.10f);
                }

                Color surface = ThemeContrast.ResultSurface(terminal, card, null);
                Color ink = ReadThemeColor(root, "--text-error");
                Color clock = ReadThemeColor(root, "--text-shell");
                foreach (bool expanded in new[] { false, true, false })
                {
                    TextField target = expanded ? field : rows[0].Q<TextField>();
                    target.Focus();
                    yield return WaitForRefresh();
                    ResolveStyles(root);
                    Assert.That(error.ClassListContains("terminal-log-row--expanded"), Is.EqualTo(expanded), theme);
                    Color? layer = expanded ? card : null;
                    Color32 expected = ThemeContrast.LogInk(ink, surface, layer, selection: selection);
                    Assert.AreEqual(expected, (Color32)error.Q<Label>("TerminalLogGlyph").resolvedStyle.color, theme);
                    Assert.AreEqual(expected, (Color32)native.resolvedStyle.color, theme);
                    Assert.AreEqual(
                        (Color32)ThemeContrast.LogInk(clock, surface, layer, selection: selection),
                        (Color32)error.Q<Label>("TerminalLogTime").resolvedStyle.color,
                        theme
                    );
                    Label echo = rows[1].Q<Label>(EchoHighlightName);
                    Color echoInk = ReadThemeColor(root, "--text-input-echo");
                    Assert.AreEqual((Color32)ThemeContrast.LogInk(echoInk, surface, selection: selection), (Color32)echo.resolvedStyle.color, theme);
                    MatchCollection tags = Regex.Matches(echo.text, @"<color=(#[a-fA-F0-9]{8})>");
                    Assert.That(tags.Count, Is.Positive, theme);
                    foreach (Match tag in tags)
                    {
                        Assert.That(ColorUtility.TryParseHtmlString(tag.Groups[1].Value, out Color token), Is.True, theme);
                        Assert.That(ThemeContrast.Measure(token, surface, null, selection: selection).Ratio, Is.GreaterThanOrEqualTo(4.5), theme + " " + tag.Value);
                    }

                    Assert.That(field.value, Is.EqualTo("a failed operation"));
                    if (expanded)
                    {
                        Color text = ReadThemeColor(root, "--text-message");
                        Assert.AreEqual(
                            (Color32)ThemeContrast.LogInk(text, surface, card, selection: selection),
                            (Color32)error.Q<Label>("TerminalLogTraceText").resolvedStyle.color,
                            theme
                        );
                        Assert.AreEqual((Color32)card, (Color32)error.resolvedStyle.backgroundColor, theme);
                    }
                    else
                    {
                        Assert.That(error.resolvedStyle.backgroundColor.a, Is.EqualTo(terminal.a < surface.a ? 1f : 0f), theme);
                    }
                }
            }
        }

        [UnityTest]
        public IEnumerator TimestampFitsBeforeSeverityAtEveryTextSize()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("check the warning glyph", string.Empty, TerminalLogType.Warning);
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = 480f;
            yield return WaitForRows(1);

            foreach (TerminalTextSize size in new[] { TerminalTextSize.Small, TerminalTextSize.Medium, TerminalTextSize.Large })
            {
                _terminal.SetTextSize(size);
                yield return WaitForRefresh();
                ResolveStyles(root);
                Label stamp = root.Q<Label>("TerminalLogTime");
                Label glyph = stamp.parent.Q<Label>("TerminalLogGlyph");
                Assert.That(stamp.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(stamp.text.Length, Is.EqualTo(12));
                Assert.That(glyph.text, Is.EqualTo("▲"));
                float width = stamp.MeasureTextSize(stamp.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x;
                Assert.That(width, Is.GreaterThan(0f), size.ToString());
                Assert.That(stamp.contentRect.width + 0.5f, Is.GreaterThanOrEqualTo(width), size.ToString());
                Assert.That(glyph.worldBound.xMin - stamp.worldBound.xMax, Is.GreaterThanOrEqualTo(3f), size.ToString());
            }
        }

        [UnityTest]
        public IEnumerator LogRowsShowTimeGlyphAndRepeatBadge()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log(TerminalLogType.Input, "spawn goblin");
            Terminal.Log("wave started");
            Terminal.Buffer.HandleLog("repeat", string.Empty, TerminalLogType.Warning);
            Terminal.Buffer.HandleLog("repeat", string.Empty, TerminalLogType.Warning);
            yield return WaitForRows(4);

            ScrollView log = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            Assert.That(log != null, "The log scroll view exists");

            List<Label> glyphs = log.contentContainer.Query<Label>("TerminalLogGlyph").ToList();
            Assert.That(glyphs[0].text, Is.EqualTo("›"), "The echo row carries the caret glyph");
            Assert.That(glyphs[1].text, Is.EqualTo("·"), "The message row carries the dot glyph");
            Assert.That(glyphs[2].text, Is.EqualTo("▲"), "The warning row carries the triangle glyph");
            Label time = log.contentContainer.Query<Label>("TerminalLogTime").ToList()[0];
            Assert.That(
                Regex.IsMatch(time.text, "^[0-9]{2}:[0-9]{2}:[0-9]{2}\\.[0-9]{3}$", RegexOptions.CultureInvariant),
                $"The capture time renders with milliseconds, was {time.text}"
            );

            /*
                Collapse merges the two repeats into one row with a badge, so
                4 entries draw 3 rows.
             */
            Submit(_terminal._uiDocument.rootVisualElement.Q<Button>("LogCollapse"));
            yield return WaitForRows(3);
            List<Label> badges = log.contentContainer.Query<Label>("TerminalLogBadge").ToList();
            int visibleBadges = 0;
            foreach (Label badge in badges)
            {
                if (badge.resolvedStyle.display == DisplayStyle.Flex)
                {
                    ++visibleBadges;
                    Assert.That(badge.text, Is.EqualTo("×2"), "The repeat badge counts the merged entries");
                }
            }

            Assert.That(visibleBadges, Is.EqualTo(1), "Exactly the merged warning row shows a badge");
        }

        [UnityTest]
        public IEnumerator NarrowTraceActionsAndWatchPinsHaveRoomToTap()
        {
            yield return SpawnOpenTerminal();
            VisualElement panel = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("A test error", "  at Test.Site () (at Assets/S.cs:1)", TerminalLogType.Error);
            yield return WaitForRows(1);
            ScrollView log = panel.Q<ScrollView>("LogScrollView");
            log.Q(className: "terminal-log-row--error").Q<TextField>().Focus();
            yield return WaitForRefresh();

            foreach (int width in new[] { 300, 390, 479, 480 })
            {
                panel.style.width = width;
                yield return WaitForRefresh();
                CheckResponsiveControl(panel, log.contentViewport, log.Q<Button>("TerminalLogCopyLine"), width);
                CheckResponsiveControl(panel, log.contentViewport, log.Q<Button>("TerminalLogCopyTrace"), width);
            }

            const string watchName = "layout.score";
            using WatchHandle handle = Terminal.Watches.Watch(
                watchName,
                () =>
                {
                    return 42;
                },
                source: "ScoreBoard.Score",
                tier: CommandTier.Player
            );
            _terminal.SelectTab(TerminalTab.Watches);
            _terminal.SampleWatchesNow();
            yield return WaitForRefresh();
            ScrollView watches = panel.Q<ScrollView>("TerminalWatchesScroll");
            foreach (int width in new[] { 300, 390, 479, 480 })
            {
                panel.style.width = width;
                yield return WaitForRefresh();
                Label name = watches
                    .Query<Label>("TerminalWatchesName")
                    .Where(label =>
                    {
                        return string.Equals(label.text, watchName, System.StringComparison.Ordinal);
                    })
                    .First();
                Assert.That(name, Is.Not.Null, "The registered score must be visible in the watch list");
                Button pin = name.parent.Q<Button>("TerminalWatchesPin");
                CheckResponsiveControl(panel, watches.contentViewport, pin, width);
                VisualElement thumb = watches.verticalScroller.Q("TerminalPanelThumb");
                Assert.That(thumb, Is.Not.Null);
                Assert.That(thumb.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(thumb.resolvedStyle.display, Is.EqualTo(width < 480 ? DisplayStyle.Flex : DisplayStyle.None));
                Assert.That(watches.verticalScroller.highButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Label source = name.parent.Q<Label>("TerminalWatchesSource");
                Label value = name.parent.Q<Label>("TerminalWatchesValue");
                Label heading = watches.Q<Label>("TerminalWatchesHeaderSource");
                Assert.That(source.text, Is.EqualTo("ScoreBoard.Score"));
                Assert.That(source.layout.width, Is.GreaterThanOrEqualTo(100f), $"The source needs more space than an ellipsis at {width}");
                Assert.That(source.worldBound.xMax, Is.LessThanOrEqualTo(pin.worldBound.xMin + 1f));
                if (width < 480)
                {
                    Assert.That(heading.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    Assert.That(source.worldBound.xMin, Is.EqualTo(name.worldBound.xMin).Within(1f));
                    Assert.That(source.worldBound.yMin, Is.GreaterThanOrEqualTo(name.worldBound.yMax - 1f));
                    Assert.That(source.worldBound.yMin, Is.GreaterThanOrEqualTo(value.worldBound.yMax - 1f));
                    Assert.That(source.worldBound.yMax, Is.LessThanOrEqualTo(name.parent.worldBound.yMax + 1f));
                    Assert.That(source.layout.width, Is.GreaterThanOrEqualTo(160f));
                }
                else
                {
                    Assert.That(heading.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                    Assert.That(source.worldBound.xMin, Is.GreaterThanOrEqualTo(value.worldBound.xMax - 1f));
                }
                Assert.That(pin.parent.layout.height, Is.GreaterThanOrEqualTo(pin.layout.height), "Keep each touch area in its own watch row.");
            }
        }

        [UnityTest]
        public IEnumerator TraceButtonsKeepTheirSizeAndShowTheDxFocusRing()
        {
            yield return AssertTraceFocus("Packs/Themes/Dx.asset", "dx-dark-theme", true);
        }

        [UnityTest]
        public IEnumerator TraceButtonsUseReadableClassicTextAndFocusRings()
        {
            yield return AssertTraceFocus("Packs/Themes/ClassicThemes.asset", "berry-smoothie-theme", false);
        }

        [UnityTest]
        public IEnumerator SelectingAnErrorExpandsItsTraceWithCopyActions()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log(TerminalLogType.Message, "before the error");
            Terminal.Buffer.HandleLog("NullReferenceException: boom", "  at Test.Site () (at Assets/S.cs:1)", TerminalLogType.Error);
            yield return WaitForRows(2);

            ScrollView log = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            List<VisualElement> errorRows = log.contentContainer.Query(className: "terminal-log-row--error").ToList();
            Assert.That(errorRows, Is.Not.Empty, "The error row carries the error class");
            VisualElement errorRow = errorRows[0];
            Assert.That(errorRow.ClassListContains("terminal-log-row--expanded"), Is.False, "The trace starts collapsed");

            TextField errorField = errorRow.Q<TextField>();
            errorField.Focus();
            yield return WaitForRefresh();
            Assert.That(errorRow.ClassListContains("terminal-log-row--expanded"), "Selecting the error expands its trace");
            Label trace = errorRow.Q<Label>("TerminalLogTraceText");
            Assert.That(trace.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The trace block shows");
            Assert.That(trace.text, Does.Contain("Test.Site"), "The trace renders the captured stack");

            GUIUtility.systemCopyBuffer = "sentinel";
            Submit(errorRow.Q<Button>("TerminalLogCopyLine"));
            yield return null;
            Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo("NullReferenceException: boom"), "Copy line puts the message on the clipboard");

            Submit(errorRow.Q<Button>("TerminalLogCopyTrace"));
            yield return null;
            Assert.That(
                GUIUtility.systemCopyBuffer,
                Is.EqualTo($"NullReferenceException: boom{System.Environment.NewLine}  at Test.Site () (at Assets/S.cs:1)"),
                "Copy with trace appends the captured stack"
            );

            Assert.That(log.contentContainer.childCount, Is.GreaterThanOrEqualTo(1), "The message row is drawn");
            VisualElement messageRow = log.contentContainer[0];
            Assert.That(messageRow.ClassListContains("terminal-log-row--message"), Is.True, "The first row is the message");
            messageRow.Q<TextField>().Focus();
            yield return WaitForRefresh();
            Assert.That(errorRow.ClassListContains("terminal-log-row--expanded"), Is.False, "Selecting elsewhere collapses the trace");
        }

        [UnityTest]
        public IEnumerator ReboundSearchRevealsTheQueryFromWatches()
        {
            yield return SpawnOpenTerminal();
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = 390;
            TextField search = root.Q<TextField>("LogSearchInput");
            search.value = "checkpoint";
            _terminal.keyBindings.focusSearch[0] = new ConsoleKeyBindings.Shortcut(KeyCode.F, EventModifiers.Control);
            _terminal.SelectTab(TerminalTab.Watches);
            yield return WaitForRefresh();
            Button watches = root.Q<Button>("TerminalWatchesTab");
            watches.Focus();
            yield return WaitForRefresh();
            Assert.That(search.parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            using (KeyDownEvent slash = KeyDownEvent.GetPooled('\0', KeyCode.Slash, EventModifiers.None))
            {
                watches.SendEvent(slash);
            }
            Assert.That(_terminal.ActiveTab, Is.EqualTo(TerminalTab.Watches));
            using (KeyDownEvent find = KeyDownEvent.GetPooled('\0', KeyCode.F, EventModifiers.Control))
            {
                watches.SendEvent(find);
            }
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            Assert.That(_terminal.ActiveTab, Is.EqualTo(TerminalTab.Log));
            Assert.That(search.parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(_terminal.SearchOwnsFocus, Is.True);
            Assert.That(search.value, Is.EqualTo("checkpoint"));
        }

        [UnityTest]
        public IEnumerator SearchShortcutTracksBindingsAndLeavesRoomForTheQuery()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("saved draft");
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            root.style.width = FullHeaderWidth;
            TextField search = root.Q<TextField>("LogSearchInput");
            Label key = search.Q<Label>("LogSearchShortcut");
            yield return WaitForRows(1);
            yield return WaitForRefresh();
            ResolveStyles(root);
            Assert.That(search.tooltip, Does.Contain("Press /"));
            Assert.That(key.text, Is.EqualTo("/"));
            Assert.That(key.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(IsDisplayed(key), Is.True, DescribeHeader(root.Q("TerminalHeader")));
            Assert.That(key.worldBound.xMax, Is.LessThan(search.Q("unity-text-input").worldBound.xMax));
            Assert.That(IsDisplayed(root.Q("LogSearchPrevious")), Is.False);
            Assert.That(IsDisplayed(root.Q("LogSearchNext")), Is.False);
            Assert.That(IsDisplayed(root.Q("LogSearchClear")), Is.False);

            _terminal.keyBindings.focusSearch[0] = new ConsoleKeyBindings.Shortcut(KeyCode.F, EventModifiers.Control);
            yield return WaitForRefresh();
            Assert.That(search.tooltip, Does.Contain("Press Ctrl+F").And.Not.Contain("/"));
            Assert.That(key.text, Is.EqualTo("Ctrl+F"));
            Assert.That(search.value, Is.Null.Or.Empty);
            search.Focus();
            yield return WaitForRefresh();
            Assert.That(IsDisplayed(key), Is.False);
            search.value = "saved";
            _terminal._commandInput.Focus();
            _terminal.keyBindings.focusSearch = new[] { default, new ConsoleKeyBindings.Shortcut(KeyCode.F8) };
            yield return WaitForRefresh();
            Assert.That(key.text, Is.EqualTo("F8"));
            Assert.That(search.value, Is.EqualTo("saved"));
            Assert.That(IsDisplayed(key), Is.False);
            Assert.That(IsDisplayed(root.Q("LogSearchNext")), Is.True);
            Assert.That(IsDisplayed(root.Q("LogSearchClear")), Is.True);

            search.value = string.Empty;
            root.style.width = NarrowWidth;
            yield return WaitForRefresh();
            Assert.That(IsDisplayed(key), Is.False);
            root.style.width = FullHeaderWidth;
            yield return WaitForRefresh();
            Assert.That(IsDisplayed(key), Is.True);
            _terminal.keyBindings.focusSearch = null;
            yield return WaitForRefresh();
            Assert.That(search.tooltip, Does.Not.Contain("Press"));
            Assert.That(IsDisplayed(key), Is.False);
            Assert.That(search.value, Is.Empty);
        }

        [UnityTest]
        public IEnumerator SlashFocusesTheHeaderSearch()
        {
            yield return SpawnOpenTerminal();
            Terminal.Buffer.Clear();
            Terminal.Log("one");
            yield return WaitForRows(1);

            TextField search = _terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput");
            Assert.That(search != null, "The header search exists");

            ScrollView log = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            TextField rowField = log.contentContainer.Query<TextField>().ToList()[0];
            rowField.Focus();
            yield return WaitForRefresh();
            bool syntheticKeysReach = rowField.panel?.focusController?.focusedElement == rowField;
            if (!syntheticKeysReach)
            {
                Assert.Ignore("Focus cannot be moved synthetically in this environment, so the slash route is not observable.");
            }

            using (KeyDownEvent slash = KeyDownEvent.GetPooled('\0', KeyCode.Slash, EventModifiers.None))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(slash);
            }

            yield return null;
            Assert.That(search.panel?.focusController?.focusedElement == search, "Slash moves focus from the log to the header search");
        }

        private IEnumerator SpawnClosedTerminal(string themePackPath)
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("TerminalUIChrome");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal._themePack = LoadAsset<TerminalThemePack>(themePackPath);
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
#else
            Assert.Ignore("Terminal chrome coverage runs in the editor Play Mode suite.");
            yield break;
#endif
        }

        private IEnumerator SpawnOpenTerminal(string themePackPath = "Packs/Themes/Medium.asset")
        {
            yield return SpawnClosedTerminal(themePackPath);

            _terminal.SetState(TerminalState.OpenFull);
            yield return null;
            yield return null;

            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The terminal input field should exist after the terminal opens");
        }

        private IEnumerator WaitForRefresh()
        {
            yield return null;
            yield return null;
        }

        private IEnumerator WaitForRows(int expected)
        {
            ScrollView log = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            Assert.That(log != null, "The log scroll view must exist before rows are awaited");
            int frameBudget = FrameBudget;
            while (0 < frameBudget--)
            {
                yield return null;
                if (expected <= log.contentContainer.childCount)
                {
                    yield return null;
                    yield break;
                }
            }

            Assert.Fail($"The log view never drew {expected} rows; it held {log.contentContainer.childCount}");
        }

        private IEnumerator AssertTraceFocus(string pack, string theme, bool semantic)
        {
            yield return SpawnOpenTerminal(pack);
            _terminal.SetTheme(theme);
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("failed", "  at Test.Site ()", TerminalLogType.Error);
            yield return WaitForRows(1);
            VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            VisualElement row = root.Q(className: "terminal-log-row--error");
            row.Q<TextField>().Focus();
            yield return WaitForRefresh();
            ResolveStyles(root);
            Assert.That(row.ClassListContains("terminal-log-row--expanded"), Is.True);
            foreach (string name in new[] { "TerminalLogCopyLine", "TerminalLogCopyTrace" })
            {
                Button button = row.Q<Button>(name);
                Rect before = button.layout;
                button.Focus();
                yield return WaitForRefresh();
                ResolveStyles(root);
                Assert.That(button.panel.focusController.focusedElement, Is.SameAs(button), name);
                Assert.That(button.layout, Is.EqualTo(before), name);
                Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), name);
                Color32 ink = button.resolvedStyle.color;
                Color32 normal = semantic ? ReadThemeColor(root, "--dxt-ink-body") : (Color32)Color.black;
                Color32 hover = ThemeColor.Read(button, semantic ? "--dxt-ink" : "--button-hover-text");
                Assert.That(ink, Is.EqualTo(normal).Or.EqualTo(hover), name);
                Color32 accent = semantic ? ReadThemeColor(root, "--dxt-accent") : ink;
                AssertUniformBorder(button, 1f, accent, name);
            }
        }

        private IEnumerator AssertHeaderChrome(string theme, HeaderRoles roles)
        {
            _terminal.SetTheme(theme);
            Terminal.Buffer.Clear();
            Terminal.Log("chrome message");
            Terminal.Log(TerminalLogType.Warning, "chrome warning");
            Terminal.Log(TerminalLogType.Error, "chrome error");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            root.Q("TerminalRoot").style.width = FullHeaderWidth;
            root.Q<TextField>("LogSearchInput").value = "chrome";
            yield return WaitForRows(3);
            yield return WaitForRefresh();

            VisualElement terminalRoot = root.Q("TerminalRoot");
            VisualElement header = root.Q("TerminalHeader");
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Color32 ink = ReadThemeColor(terminalRoot, roles.Ink);
            Color32 inkBody = ReadThemeColor(terminalRoot, roles.InkBody);
            Color32 inkMuted = terminalRoot.ClassListContains("dxt-legacy") ? HeaderText(terminalRoot, roles.InkMuted) : ReadThemeColor(terminalRoot, roles.InkMuted);
            Color32 raised = ReadThemeColor(terminalRoot, roles.Raised);
            Color32 line = ReadThemeColor(terminalRoot, roles.Line);
            Color32 accent = ReadThemeColor(terminalRoot, roles.Accent);
            Color32 clear = new(0, 0, 0, 0);

            foreach (string name in HeaderActions)
            {
                Button action = header.Q<Button>(name);
                Assert.That(action.enabledInHierarchy, Is.True, $"{theme}: {name} is enabled for the read");
                Assert.AreEqual(clear, (Color32)action.resolvedStyle.backgroundColor, $"{theme}: {name} is a ghost button");
                Assert.AreEqual(inkBody, (Color32)action.resolvedStyle.color, $"{theme}: {name} text is ink-body");
                AssertUniformBorder(action, 1f, clear, $"{theme}: {name}");
            }

            Button warnings = header.Q<Button>("LogWarnings");
            Button errors = header.Q<Button>("LogErrors");
            Button collapse = header.Q<Button>("LogCollapse");
            AssertToggle(errors, raised, ink, line, $"{theme}: an on chip");
            AssertToggle(collapse, clear, inkBody, line, $"{theme}: Collapse off");
            VisualElement collapseStrike = collapse.Q("TerminalChipStrike");
            Assert.That(collapseStrike == null || collapseStrike.resolvedStyle.display == DisplayStyle.None, $"{theme}: Collapse off is not struck through");

            Submit(warnings);
            Submit(collapse);
            yield return new WaitForSecondsRealtime(SimulatedClickSeconds);
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            AssertToggle(warnings, clear, inkMuted, line, $"{theme}: an off chip");
            Assert.AreEqual(inkMuted, (Color32)warnings.Q<Label>("TerminalChipGlyph").resolvedStyle.color, $"{theme}: an off chip has a muted glyph");
            Assert.AreEqual(DisplayStyle.Flex, warnings.Q("TerminalChipStrike").resolvedStyle.display, $"{theme}: an off chip is struck through");
            AssertToggle(collapse, raised, ink, line, $"{theme}: Collapse on");

            Button logTab = header.Q<Button>("TerminalLogTab");
            Button actionsTab = header.Q<Button>("TerminalActionsTab");
            Assert.AreEqual(clear, (Color32)logTab.resolvedStyle.backgroundColor, $"{theme}: the current tab has no fill");
            Assert.AreEqual(ink, (Color32)logTab.Q<Label>("TerminalLogTabText").resolvedStyle.color, $"{theme}: the current tab is ink");
            Assert.AreEqual(inkMuted, (Color32)actionsTab.resolvedStyle.color, $"{theme}: other tabs are ink-muted");
            AssertUniformBorder(logTab, 1f, clear, $"{theme}: the current tab");
            VisualElement indicator = logTab.Q("TerminalTabIndicator");
            Assert.That(indicator != null, $"{theme}: the current tab draws its indicator as a child element");
            Assert.AreEqual(DisplayStyle.Flex, indicator.resolvedStyle.display, $"{theme}: the current tab shows its indicator");
            Assert.AreEqual(2f, indicator.layout.height, $"{theme}: the indicator is 2 px");
            Assert.AreEqual(accent, (Color32)indicator.resolvedStyle.backgroundColor, $"{theme}: the indicator is the accent");
            Assert.That(indicator.worldBound.yMax, Is.LessThanOrEqualTo(logTab.worldBound.yMax + 0.5f), $"{theme}: the indicator sits inside the tab");
            Assert.AreEqual(DisplayStyle.None, actionsTab.Q("TerminalTabIndicator").resolvedStyle.display, $"{theme}: other tabs show no indicator");

            errors.Focus();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(errors.panel.focusController.focusedElement == errors, $"{theme}: the Errors chip takes focus");
            Assert.AreEqual(raised, (Color32)errors.resolvedStyle.backgroundColor, $"{theme}: a focused chip keeps its fill, so status glyphs never sit on the selection fill");
            AssertUniformBorder(errors, 1f, accent, $"{theme}: a focused chip");
        }

        private IEnumerator AssertFullWidthHeaderRow(string theme)
        {
            _terminal.SetTheme(theme);
            Terminal.Buffer.Clear();
            Terminal.Log("header row message");
            Terminal.Log(TerminalLogType.Warning, "header row warning");
            Terminal.Log(TerminalLogType.Error, "header row error");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            terminalRoot.style.width = FullHeaderWidth;
            root.Q<TextField>("LogSearchInput").value = "header row";
            yield return WaitForRows(3);
            yield return WaitForRefresh();

            VisualElement header = root.Q("TerminalHeader");
            string count = header.Q<Label>("LogSearchCount").text;
            string boxes = DescribeHeader(header);
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Assert.That(terminalRoot.ClassListContains("terminal-root--narrow"), Is.False, $"{theme}: {FullHeaderWidth} px is full width");
            Assert.That(count, Is.Not.Empty, $"{theme}: the search shows its count");
            Assert.That(header.layout.height, Is.EqualTo(HeaderRowHeight).Within(0.5f), $"{theme}: the header is one row while the search shows '{count}'\n{boxes}");
            float rowCenter = header.worldBound.center.y;
            foreach (string name in HeaderRowControls)
            {
                Assert.That(header.Q(name).worldBound.center.y, Is.EqualTo(rowCenter).Within(1f), $"{theme}: {name} is centered on the header row\n{boxes}");
            }

            AssertHeaderLayoutClean(header);
            float room = header.Q<TextField>("LogSearchInput").Q("unity-text-input").layout.width;
            Assert.That(room, Is.GreaterThanOrEqualTo(SearchRoomFloor), $"{theme}: the search keeps room for a query\n{boxes}");

            // At 2x, the store capture has 1200 layout points for tabs, search, chips and window controls.
            terminalRoot.style.width = 1200f;
            TextField search = header.Q<TextField>("LogSearchInput");
            search.value = string.Empty;
            for (int i = 0; i < 9; ++i)
            {
                Terminal.Buffer.HandleLog("Checkpoint", string.Empty, TerminalLogType.Message);
                Terminal.Buffer.HandleLog("Slow frame", string.Empty, TerminalLogType.Warning);
                Terminal.Buffer.HandleLog("Missing target", string.Empty, TerminalLogType.Error);
            }

            foreach (TerminalTextSize size in InputRowSizes)
            {
                _terminal.SetTextSize(size);
                yield return WaitForRefresh();
                yield return WaitForRefresh();

                string idle = DescribeHeader(header);
                Assert.That(header.Q("LogSearchNext").resolvedStyle.display, Is.EqualTo(DisplayStyle.None), idle);
                Assert.That(header.layout.height, Is.EqualTo(HeaderRowHeight).Within(0.5f), idle);
                Assert.That(header.Q("TerminalCloseButton").worldBound.center.y, Is.EqualTo(header.worldBound.center.y).Within(1f), idle);
                Assert.That(search.Q("unity-text-input").layout.width, Is.GreaterThanOrEqualTo(SearchRoomFloor), idle);
                AssertHeaderLayoutClean(header);
            }
        }

        private IEnumerator AssertEchoRowDrawsCommandText(string theme)
        {
            _terminal.SetTheme(theme);
            _terminal.SetTextSize(TerminalTextSize.Medium);
            Terminal.Buffer.Clear();
            Terminal.Log(TerminalLogType.Input, EchoLine);
            Terminal.Log(EchoReply);
            yield return WaitForRows(2);
            yield return WaitForRefresh();

            VisualElement content = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView").contentContainer;
            VisualElement echoRow = content[0];
            VisualElement messageRow = content[1];
            string boxes = DescribeLogRow(echoRow) + DescribeLogRow(messageRow);
            TestContext.WriteLine($"{theme} log rows:{boxes}");
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Label highlight = echoRow.Q<Label>(EchoHighlightName);
            Assert.That(highlight != null, $"{theme}: the echo row draws its command in syntax spans\n{boxes}");
            Assert.That(highlight.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), $"{theme}: the echo spans show\n{boxes}");

            VisualElement echoNative = NativeLogText(echoRow);
            Rect echoText = echoNative.LocalToWorld(echoNative.contentRect);
            Rect messageText = NativeLogText(messageRow).worldBound;
            Rect drawn = highlight.worldBound;
            Rect glyph = echoRow.Q<Label>("TerminalLogGlyph").worldBound;
            Assert.That(echoNative.worldBound.height, Is.EqualTo(messageText.height).Within(0.5f), $"{theme}: the echo text measures its line like a message\n{boxes}");
            Assert.That(drawn.width, Is.GreaterThan(0f), $"{theme}: the echo label has room to draw '{EchoLine}'\n{boxes}");
            Assert.That(drawn.width, Is.EqualTo(echoText.width).Within(0.5f), $"{theme}: the spans wrap like the selectable text\n{boxes}");
            Assert.That(drawn.height, Is.EqualTo(echoText.height).Within(0.5f), $"{theme}: the spans cover the selectable text\n{boxes}");
            Assert.That(drawn.xMin, Is.EqualTo(echoText.xMin).Within(0.5f), $"{theme}: the spans start where the selectable text starts\n{boxes}");
            Assert.That(drawn.yMin, Is.EqualTo(echoText.yMin).Within(0.5f), $"{theme}: the spans sit on the selectable text's line\n{boxes}");
            Assert.That(glyph.xMax, Is.LessThanOrEqualTo(drawn.xMin + 0.5f), $"{theme}: the command follows the glyph\n{boxes}");
        }

        private IEnumerator AssertInputChrome(string theme, InputRoles roles)
        {
            _terminal.SetTheme(theme);
            yield return WaitForRefresh();
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            VisualElement container = root.Q("InputContainer");
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Color32 input = ReadThemeColor(terminalRoot, roles.Input);
            Color32 line = ReadThemeColor(terminalRoot, roles.Line);
            Color32 selectionLine = ReadThemeColor(terminalRoot, roles.SelectionLine);
            Color32 errorLine = ReadThemeColor(terminalRoot, roles.ErrorLine);
            Color32 raised = ReadThemeColor(terminalRoot, roles.Raised);
            Color32 accent = ReadThemeColor(terminalRoot, roles.Accent);

            _terminal._commandInput.Focus();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.InputOwnsFocus, Is.True, $"{theme}: the command input takes focus");
            Assert.AreEqual(input, (Color32)container.resolvedStyle.backgroundColor, $"{theme}: the input row has the input fill");
            AssertUniformBorder(container, 1f, selectionLine, $"{theme}: a focused terminal input");

            Button size = root.Q<Button>("TerminalSizeButton");
            size.Focus();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(size.panel.focusController.focusedElement == size, $"{theme}: the size button takes focus");
            AssertUniformBorder(container, 1f, line, $"{theme}: an unfocused terminal input");

            /* The jump control shows only on a detached log, which batch editors cannot lay out (#325); a probe with its classes reads the same rules. */
            Button probe = new() { name = "InputRowProbe", text = "Jump to latest" };
            probe.AddToClassList("terminal-button");
            probe.AddToClassList("terminal-button-jump-latest");
            container.Add(probe);
            probe.Focus();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(probe.panel.focusController.focusedElement == probe, $"{theme}: the input-row button takes focus");
            Assert.AreEqual(raised, (Color32)probe.resolvedStyle.backgroundColor, $"{theme}: a focused input-row button keeps its fill, never the selection fill");
            AssertUniformBorder(probe, 1f, accent, $"{theme}: a focused input-row button");
            AssertUniformBorder(container, 1f, line, $"{theme}: the row border marks the field, not its button");
            probe.RemoveFromHierarchy();

            CommandPaletteUI palette = _terminalObject.AddComponent<CommandPaletteUI>();
            palette._uiDocument = _terminal._uiDocument;
            palette._themePack = _terminal._themePack;
            palette.Open();
            yield return WaitForRefresh();
            VisualElement paletteRoot = palette._paletteRoot;
            VisualElement paletteInput = paletteRoot.Q("PaletteInputContainer");
            ResolveStyles(paletteRoot);
            Assert.That(paletteRoot.ClassListContains(theme), Is.True, $"{theme}: Quick launch follows the terminal theme");
            Assert.That(palette.InputOwnsFocus, Is.True, $"{theme}: Quick launch focuses its input");
            AssertUniformBorder(paletteInput, 1f, selectionLine, $"{theme}: a focused Quick launch input");

            palette._input.value = "inputchromenosuchcommand";
            yield return null;
            Assert.That(palette.Submit(), Is.False, $"{theme}: an unknown command fails");
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            Assert.That(palette.InputOwnsFocus, Is.True, $"{theme}: a failed run keeps focus in the input");
            AssertUniformBorder(paletteInput, 1f, errorLine, $"{theme}: a failed run marks the input border");

            /* Opening Quick launch closes the terminal, so focus leaves the input for a probe inside the palette root. */
            Button elsewhere = new() { name = "PaletteFocusProbe", text = "elsewhere" };
            elsewhere.style.position = Position.Absolute;
            paletteRoot.Add(elsewhere);
            elsewhere.Focus();
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            Assert.That(palette.InputOwnsFocus, Is.False, $"{theme}: focus left the Quick launch input");
            AssertUniformBorder(paletteInput, 1f, errorLine, $"{theme}: the failed-run border holds without focus");

            palette._input.Focus();
            palette._input.value = "inputchromenosuchcomman";
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            Assert.That(palette.InputOwnsFocus, Is.True, $"{theme}: the edited input holds focus");
            AssertUniformBorder(paletteInput, 1f, selectionLine, $"{theme}: an edit clears the failed-run border");

            elsewhere.Focus();
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            AssertUniformBorder(paletteInput, 1f, line, $"{theme}: an unfocused Quick launch input");

            string late = "inputchromelate-" + theme;
            palette.closeOnSuccessfulExecution = false;
            palette._input.Focus();
            palette._input.value = late;
            yield return null;
            Assert.That(palette.Submit(), Is.False, $"{theme}: {late} is not registered yet");
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            AssertUniformBorder(paletteInput, 1f, errorLine, $"{theme}: the unregistered line fails");
            Assert.That(
                Terminal.Shell.AddCommand(
                    late,
                    _ =>
                    {
                        Terminal.Log("late command ran");
                    },
                    minArgs: 0,
                    maxArgs: 0
                ),
                Is.True
            );
            Assert.That(palette.Submit(), Is.True, $"{theme}: the same line runs once registered");
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            Assert.That(palette.InputOwnsFocus, Is.True, $"{theme}: the input holds focus after the run");
            AssertUniformBorder(paletteInput, 1f, selectionLine, $"{theme}: a successful run ends the failed-run border");
            Assert.That(palette._footer.text, Is.Not.EqualTo("Edit the line to retry"), $"{theme}: a successful run ends the retry hint");
        }

        private IEnumerator AssertQuickLaunchErrorBlock(string theme, ErrorBlockRoles roles)
        {
            _terminal.SetTheme(theme);
            yield return WaitForRefresh();
            CommandPaletteUI palette = _terminalObject.AddComponent<CommandPaletteUI>();
            palette._uiDocument = _terminal._uiDocument;
            palette._themePack = _terminal._themePack;
            palette.Open();
            yield return WaitForRefresh();
            VisualElement paletteRoot = palette._paletteRoot;
            palette._input.value = ErrorBlockQuery;
            yield return null;
            Assert.That(palette.Submit(), Is.False, $"{theme}: an unknown command fails");
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            Assert.That(paletteRoot.ClassListContains(theme), Is.True, $"{theme}: Quick launch follows the terminal theme");

            VisualElement block = paletteRoot.Q("PaletteFeedback");
            Assert.That(block != null, $"{theme}: Quick launch has an error block");
            Assert.That(block.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), $"{theme}: a failed run shows the error block");
            AssertUniformBorder(block, 1f, ReadThemeColor(paletteRoot, roles.ErrorLine), $"{theme}: the error block keeps its error-line border");
            Label glyph = block.Q<Label>("PaletteFeedbackGlyph");
            Label message = block.Q<Label>("PaletteFeedbackMessage");
            Assert.That(glyph != null, $"{theme}: the error block starts with a glyph");
            Assert.That(message != null, $"{theme}: the error block draws its message in a label of its own");
            Assert.That(glyph.text, Is.EqualTo("■"), $"{theme}: the glyph is the error block");
            string shown = Regex.Replace(message.text, "<[^>]*>", string.Empty);
            Assert.That(shown, Does.StartWith(ErrorBlockLead + ErrorBlockQuery), $"{theme}: the block repeats the logged message\n{message.text}");
            Assert.AreEqual(ReadThemeColor(paletteRoot, roles.Error), (Color32)glyph.resolvedStyle.color, $"{theme}: the glyph carries the error color");
            Assert.AreEqual(ReadThemeColor(paletteRoot, roles.Body), (Color32)message.resolvedStyle.color, $"{theme}: the message is ink-body, not error text");
            Match word = Regex.Match(message.text, "<color=#([0-9A-Fa-f]{8})>([^<]*)</color>");
            Assert.That(word.Success, Is.True, $"{theme}: the unknown command carries its own color\n{message.text}");
            Assert.That(word.Index, Is.EqualTo(ErrorBlockLead.Length), $"{theme}: only the unknown command is marked\n{message.text}");
            Assert.That(word.Groups[2].Value, Is.EqualTo(ErrorBlockQuery), $"{theme}: the mark covers the whole unknown command\n{message.text}");
            Assert.That(ColorUtility.TryParseHtmlString("#" + word.Groups[1].Value, out Color wordColor), Is.True, $"{theme}: {word.Value}");
            Assert.AreEqual(ReadThemeColor(paletteRoot, roles.Ink), (Color32)wordColor, $"{theme}: the unknown command is ink");

            Rect blockBox = block.worldBound;
            Rect glyphBox = glyph.worldBound;
            Rect messageBox = message.worldBound;
            string boxes = $"block {blockBox}, glyph {glyphBox}, message {messageBox}";
            Assert.That(0f < glyphBox.width && 0f < messageBox.width, Is.True, $"{theme}: the glyph and the message both draw\n{boxes}");
            Assert.That(glyphBox.xMax, Is.LessThanOrEqualTo(messageBox.xMin + 0.5f), $"{theme}: the message follows the glyph\n{boxes}");
            Assert.That(glyphBox.yMin, Is.EqualTo(messageBox.yMin).Within(0.5f), $"{theme}: the glyph sits on the message's first line\n{boxes}");
            Assert.That(blockBox.xMin < glyphBox.xMin && messageBox.xMax < blockBox.xMax, Is.True, $"{theme}: the block holds the glyph and the message\n{boxes}");

            palette._input.value = ErrorBlockQuery + "x";
            yield return WaitForRefresh();
            ResolveStyles(paletteRoot);
            Assert.That(block.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), $"{theme}: an edit ends the failed run and hides the block");
        }

        private IEnumerator AssertInputRowAndSearch(string theme, InputRoles roles, string promptRole)
        {
            _terminal.SetTheme(theme);
            Terminal.Buffer.Clear();
            Terminal.Log("input row message");
            Terminal.Log(TerminalLogType.Warning, "input row warning");
            Terminal.Log(TerminalLogType.Error, "input row error");
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            terminalRoot.style.width = FullHeaderWidth;
            yield return WaitForRows(3);

            VisualElement container = root.Q("InputContainer");
            Label prompt = container.Q<Label>("InputCaret");
            VisualElement field = container.Q<TextField>("CommandInput");
            foreach (TerminalTextSize size in InputRowSizes)
            {
                _terminal.SetTextSize(size);
                yield return WaitForRefresh();
                string row = DescribeLogRow(container);
                TestContext.WriteLine($"{theme} {size} input row:{row}");
                Assert.That(container.layout.height, Is.EqualTo(InputRowHeight).Within(0.5f), $"{theme}: the input row is {InputRowHeight} px at {size}\n{row}");
                Assert.That(prompt.worldBound.center.y, Is.EqualTo(field.worldBound.center.y).Within(1f), $"{theme}: the prompt is centered on the line at {size}\n{row}");
            }

            ResolveStyles(terminalRoot);
            string boxes = DescribeLogRow(container);
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Assert.That(prompt.text, Is.EqualTo(PromptGlyph), $"{theme}: the prompt is {PromptGlyph}");
            Assert.AreEqual(ReadThemeColor(terminalRoot, promptRole), (Color32)prompt.resolvedStyle.color, $"{theme}: the prompt is {promptRole}");
            Assert.That(prompt.worldBound.xMin - container.worldBound.xMin, Is.GreaterThanOrEqualTo(PromptInset), $"{theme}: the prompt sits inside the border\n{boxes}");
            Assert.That(field.worldBound.xMin - prompt.worldBound.xMax, Is.GreaterThanOrEqualTo(PromptGap - 0.5f), $"{theme}: the line starts after the prompt\n{boxes}");

            VisualElement header = root.Q("TerminalHeader");
            TextField search = header.Q<TextField>("LogSearchInput");
            VisualElement searchBox = search.Q("unity-text-input");
            Label hint = search.Q<Label>("LogSearchHint");
            string searchBoxes = DescribeLogRow(search);
            TestContext.WriteLine($"{theme} search:{searchBoxes}");
            Assert.That(header.layout.height, Is.EqualTo(HeaderRowHeight).Within(0.5f), $"{theme}: the header is one row\n{DescribeHeader(header)}");
            AssertUniformBorder(searchBox, 1f, ReadThemeColor(terminalRoot, roles.Line), $"{theme}: an unfocused search field");
            Assert.That(hint != null, $"{theme}: the search field has a hint\n{searchBoxes}");
            Assert.That(hint.text, Is.EqualTo(SearchHint), $"{theme}: the hint text");
            Assert.AreEqual(DisplayStyle.Flex, hint.resolvedStyle.display, $"{theme}: an empty search shows its hint");
            AssertCovers(hint, searchBox, $"{theme}: the hint covers the input box\n{searchBoxes}");

            search.Focus();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.SearchOwnsFocus, Is.True, $"{theme}: the search field takes focus");
            AssertUniformBorder(searchBox, 1f, ReadThemeColor(terminalRoot, roles.SelectionLine), $"{theme}: a focused search field");
            search.value = "input row";
            yield return WaitForRefresh();
            Assert.AreEqual(DisplayStyle.None, hint.resolvedStyle.display, $"{theme}: a query hides the hint");
            _terminal._commandInput.Focus();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            AssertUniformBorder(searchBox, 1f, ReadThemeColor(terminalRoot, roles.Line), $"{theme}: focus left the search field");
            Submit(header.Q<Button>("LogSearchClear"));
            yield return WaitForRefresh();
            Assert.That(search.value, Is.Empty, $"{theme}: Clear empties the search");
            Assert.AreEqual(DisplayStyle.Flex, hint.resolvedStyle.display, $"{theme}: a cleared search shows its hint");

            VisualElement severities = header.Q("LogSeverities");
            VisualElement errors = severities.Q<Button>("LogErrors");
            VisualElement warnings = severities.Q<Button>("LogWarnings");
            VisualElement messages = severities.Q<Button>("LogMessages");
            string chips = DescribeHeader(header);
            Assert.That(
                severities.IndexOf(errors) < severities.IndexOf(warnings) && severities.IndexOf(warnings) < severities.IndexOf(messages),
                Is.True,
                $"{theme}: the chips read Errors, Warnings, Messages\n{chips}"
            );
            Assert.That(errors.worldBound.xMax, Is.LessThanOrEqualTo(warnings.worldBound.xMin + 0.5f), $"{theme}: Errors comes before Warnings\n{chips}");
            Assert.That(warnings.worldBound.xMax, Is.LessThanOrEqualTo(messages.worldBound.xMin + 0.5f), $"{theme}: Warnings comes before Messages\n{chips}");

            // With navigation beside the field, show just the hint and keep the field label for accessibility.
            terminalRoot.style.width = 300f;
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            string narrowBoxes = DescribeLogRow(search);
            Label label = search.labelElement;
            Assert.That(terminalRoot.ClassListContains("terminal-root--narrow"), Is.True, $"{theme}: 300 px is narrow");
            Assert.AreEqual("Search", search.label);
            Assert.AreEqual(DisplayStyle.None, label.resolvedStyle.display, $"{theme}: the compact row avoids a duplicate prompt\n{narrowBoxes}");
            Assert.AreEqual(DisplayStyle.Flex, hint.resolvedStyle.display, $"{theme}: the empty field keeps its hint");
            AssertCovers(hint, searchBox, $"{theme}: the compact hint covers the input box\n{narrowBoxes}");
            Vector2 measuredHint = hint.MeasureTextSize(hint.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            Assert.That(hint.contentRect.width + 0.5f, Is.GreaterThanOrEqualTo(measuredHint.x), narrowBoxes);

            // A dedicated search row still needs just one prompt.
            terminalRoot.style.width = 220f;
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            narrowBoxes = DescribeLogRow(search);
            Assert.AreEqual(DisplayStyle.None, label.resolvedStyle.display, $"{theme}: the field still uses a single prompt\n{narrowBoxes}");
            Assert.AreEqual("Search", search.label);
            Assert.That(hint.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            AssertCovers(hint, searchBox, $"{theme}: the narrow hint covers the input box\n{narrowBoxes}");
            Assert.That(searchBox.worldBound.width, Is.GreaterThanOrEqualTo(200f), narrowBoxes);
        }

        private IEnumerator AssertSignatureLine(string theme, SignatureRoles roles)
        {
            _terminal.SetTheme(theme);
            yield return WaitForRefresh();

            /* Writing the field's current text is no edit, so clear it before each theme types the line again. */
            TextField field = _terminal._commandInput;
            field.value = string.Empty;
            yield return null;
            field.value = SignatureLine;
            TextSelectionFixture.PrepareCaret(field);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            VisualElement signature = root.Q("CommandSignature");
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && (field.cursorIndex != SignatureLine.Length || signature.Q(className: "completion-argument-active") == null))
            {
                field.SelectRange(SignatureLine.Length, SignatureLine.Length);
                yield return null;
            }

            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Assert.AreEqual(DisplayStyle.Flex, signature.resolvedStyle.display, $"{theme}: '{SignatureLine}' draws the signature line");
            List<VisualElement> arguments = signature.Query(className: "completion-signature-argument").ToList();
            Assert.AreEqual(2, arguments.Count, $"{theme}: spawn has two arguments");
            Assert.That(arguments[0].ClassListContains("completion-argument-active"), Is.False, $"{theme}: prefab is typed");
            Assert.That(arguments[1].ClassListContains("completion-argument-active"), Is.True, $"{theme}: count is the active argument");
            List<Label> typed = arguments[0].Query<Label>(className: "completion-signature-part").ToList();
            List<Label> active = arguments[1].Query<Label>(className: "completion-signature-part").ToList();
            Assert.AreEqual(3, typed.Count, $"{theme}: an argument draws its name, type and suffix");
            Assert.AreEqual(3, active.Count, $"{theme}: an argument draws its name, type and suffix");
            Assert.That(active[1].worldBound.xMin - active[0].worldBound.xMax, Is.GreaterThanOrEqualTo(5f), $"{theme}: gap before the type");
            Assert.That(active[2].worldBound.xMin - active[1].worldBound.xMax, Is.GreaterThanOrEqualTo(5f), $"{theme}: gap before the default");
            Assert.That(typed[2].resolvedStyle.marginLeft, Is.Zero, $"{theme}: no default on a required argument");
            Assert.That(active[2].worldBound.xMax, Is.LessThanOrEqualTo(arguments[1].worldBound.xMax + 0.5f), $"{theme}: default inside the argument");

            Color32 ink = CompletionText(terminalRoot, roles.Ink);
            Color32 onFill = CompletionText(terminalRoot, roles.OnFill, roles.Fill);
            Assert.AreEqual(ink, (Color32)signature.Q<Label>("SignatureCommand").resolvedStyle.color, $"{theme}: the command name is ink");
            Assert.AreEqual(ink, (Color32)typed[0].resolvedStyle.color, $"{theme}: an argument name is ink");
            Assert.AreEqual(CompletionText(terminalRoot, roles.Choice), (Color32)typed[1].resolvedStyle.color, $"{theme}: the choice type");
            Assert.AreEqual(ink, (Color32)typed[2].resolvedStyle.color, $"{theme}: an argument suffix is ink");
            Assert.AreEqual(CompletionText(terminalRoot, roles.Muted), (Color32)signature.Q<Label>("SignatureDescription").resolvedStyle.color, $"{theme}: the help is muted");
            Assert.AreEqual(ReadThemeColor(terminalRoot, roles.Fill), (Color32)arguments[1].resolvedStyle.backgroundColor, $"{theme}: the active argument has the selection fill");
            AssertUniformBorder(arguments[1], 1f, ReadThemeColor(terminalRoot, roles.Line), $"{theme}: the active argument has the selection outline");
            Assert.AreEqual(onFill, (Color32)active[0].resolvedStyle.color, $"{theme}: the active argument name reads on the fill");
            Assert.AreEqual(CompletionText(terminalRoot, roles.OnFillNumber, roles.Fill), (Color32)active[1].resolvedStyle.color, $"{theme}: the active number type");
            Assert.AreEqual(onFill, (Color32)active[2].resolvedStyle.color, $"{theme}: the active argument suffix reads on the fill");
        }

        private IEnumerator AssertInputCaret(string theme, string caretRole)
        {
            _terminal.SetTheme(theme);
            _terminal.SetTextSize(TerminalTextSize.Medium);
            _terminal.SetCursorBlinkPaused(true);
            TextField field = _terminal._commandInput;
            field.value = string.Empty;
            yield return null;
            field.Focus();
            field.value = CaretLine;
            yield return WaitForRefresh();
            /* Unity 2022.3 batch mode lays out the field's text only on request; this happens after the theme and size resolve. */
            TextSelectionFixture.PrepareCaret(field);

            VisualElement terminalRoot = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
            VisualElement caret = field.Q("CommandInputCaret");
            Assert.That(caret != null, $"{theme}: the input draws its own caret\n{DescribeLogRow(field)}");
            VisualElement text = caret.parent;
            Label probe = new() { pickingMode = PickingMode.Ignore };
            probe.style.position = Position.Absolute;
            probe.style.visibility = Visibility.Hidden;
            probe.style.unityFontDefinition = text.resolvedStyle.unityFontDefinition;
            probe.style.fontSize = text.resolvedStyle.fontSize;
            terminalRoot.Add(probe);
            yield return WaitForRefresh();

            float advance = MeasureWidth(probe, MonospaceSample) / MonospaceSample.Length;
            Assert.That(0 < advance, Is.True, $"{theme}: the input font measures");
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
            Assert.That(_terminal.InputOwnsFocus, Is.True, $"{theme}: the input has focus");
            Assert.That(ReadThemeColor(field.Q("unity-text-input"), "--unity-cursor-color").a, Is.Zero, $"{theme}: Unity's 1 px caret is transparent");
            Assert.AreEqual(ReadThemeColor(terminalRoot, caretRole), (Color32)caret.resolvedStyle.backgroundColor, $"{theme}: the caret is {caretRole}");
            Assert.That(caret.resolvedStyle.width, Is.EqualTo(CaretWidth), $"{theme}: the caret is {CaretWidth} px wide");
            Assert.That(caret.resolvedStyle.height, Is.EqualTo(CaretHeight), $"{theme}: the caret is {CaretHeight} px tall at Medium");

            string unheld = null;
            foreach ((string move, int index) in CaretMoves)
            {
                yield return PlaceCaret(field, index);
                yield return WaitForRefresh();
                ResolveStyles(terminalRoot);
                int held = field.cursorIndex;
                if (held != field.selectIndex)
                {
                    Assert.AreEqual(Visibility.Hidden, caret.resolvedStyle.visibility, $"{theme}: a selection left by {move} hides the caret");
                    unheld ??= $"{move} asked {index}, held {held} to {field.selectIndex}";
                    continue;
                }

                Rect content = text.contentRect;
                float expectedLeft = text.LocalToWorld(content.position).x + (held * advance);
                float lineCenter = text.LocalToWorld(content.center).y;
                string boxes = $"cursor {held}, select {field.selectIndex}, caret {caret.worldBound}, text {text.worldBound}\n{DescribeLogRow(field)}";
                TestContext.WriteLine($"{theme} {move}: {boxes}");
                Assert.AreEqual(Visibility.Visible, caret.resolvedStyle.visibility, $"{theme}: the caret shows after {move}\n{boxes}");
                Assert.That(IsDisplayed(caret), Is.True, $"{theme}: the caret is displayed after {move}\n{boxes}");
                Assert.That(caret.worldBound.xMin, Is.EqualTo(expectedLeft).Within(1f), $"{theme}: the caret sits at index {held} after {move}\n{boxes}");
                Assert.That(caret.worldBound.width, Is.EqualTo(CaretWidth).Within(0.01f), $"{theme}: the caret is {CaretWidth} px wide after {move}\n{boxes}");
                Assert.That(caret.worldBound.center.y, Is.EqualTo(lineCenter).Within(0.5f), $"{theme}: the caret is centered on the line after {move}\n{boxes}");
#if UNITY_2022_1_OR_NEWER
                Assert.That(caret.layout.x, Is.EqualTo(field.cursorPosition.x).Within(0.5f), $"{theme}: the caret sits where Unity draws its own after {move}\n{boxes}");
#endif
                if (held != index)
                {
                    unheld ??= $"{move} asked {index}, held {held}";
                }
            }

            if (field.cursorIndex == field.selectIndex)
            {
                field.AddToClassList(BlinkOffClass);
                ResolveStyles(terminalRoot);
                Assert.AreEqual(Visibility.Hidden, caret.resolvedStyle.visibility, $"{theme}: the blink hides the caret");
                field.RemoveFromClassList(BlinkOffClass);
                ResolveStyles(terminalRoot);
                Assert.AreEqual(Visibility.Visible, caret.resolvedStyle.visibility, $"{theme}: the blink shows the caret again");
            }

            field.SelectRange(0, CaretLine.Length);
            int frameBudget = FrameBudget;
            while (0 < frameBudget-- && field.cursorIndex == field.selectIndex)
            {
                field.SelectRange(0, CaretLine.Length);
                yield return null;
            }

            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            if (field.cursorIndex != field.selectIndex)
            {
                Assert.AreEqual(Visibility.Hidden, caret.resolvedStyle.visibility, $"{theme}: a selection hides the caret");
            }
            else
            {
                unheld ??= $"the selection collapsed to {field.cursorIndex}";
            }

            yield return PlaceCaret(field, CaretLine.Length);
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            if (field.cursorIndex == field.selectIndex)
            {
                Assert.AreEqual(Visibility.Visible, caret.resolvedStyle.visibility, $"{theme}: the caret shows again when the selection collapses");
            }
            else
            {
                unheld ??= $"End after the selection held {field.cursorIndex} to {field.selectIndex}";
            }

            /* A column past the printable-ASCII run has no fixed advance, so Unity draws the caret. */
            field.value = FallbackLine;
            yield return PlaceCaret(field, FallbackLine.Length);
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            if (field.cursorIndex == FallbackLine.Length && field.selectIndex == FallbackLine.Length)
            {
                VisualElement textInput = field.Q("unity-text-input");
                Assert.AreEqual(Visibility.Hidden, caret.resolvedStyle.visibility, $"{theme}: the drawn caret hides when Unity's caret takes over");
                Assert.AreEqual(ReadThemeColor(terminalRoot, caretRole), ReadThemeColor(textInput, "--unity-cursor-color"), $"{theme}: Unity's fallback caret is {caretRole}");
                field.AddToClassList(BlinkOffClass);
                field.RemoveFromClassList(BlinkOnClass);
                ResolveStyles(terminalRoot);
                Assert.That(ReadThemeColor(textInput, "--unity-cursor-color").a, Is.Zero, $"{theme}: the blink hides Unity's fallback caret");
                field.RemoveFromClassList(BlinkOffClass);
                field.AddToClassList(BlinkOnClass);
                ResolveStyles(terminalRoot);
            }
            else
            {
                unheld ??= $"the fallback line held {field.cursorIndex} to {field.selectIndex}";
            }

            field.value = string.Empty;
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            if (field.cursorIndex == field.selectIndex)
            {
                string emptyBoxes = $"cursor {field.cursorIndex}, caret {caret.worldBound}, text {text.worldBound}\n{DescribeLogRow(field)}";
                Assert.AreEqual(Visibility.Visible, caret.resolvedStyle.visibility, $"{theme}: the caret shows on an empty line\n{emptyBoxes}");
                Assert.That(IsDisplayed(caret), Is.True, $"{theme}: the caret is displayed on an empty line\n{emptyBoxes}");
                Assert.That(
                    caret.worldBound.xMin,
                    Is.EqualTo(text.LocalToWorld(text.contentRect.position).x).Within(1f),
                    $"{theme}: the caret sits at the line start on an empty line\n{emptyBoxes}"
                );
            }
            else
            {
                unheld ??= $"the empty line held {field.cursorIndex} to {field.selectIndex}";
            }

            TextField search = _terminal._uiDocument.rootVisualElement.Q<TextField>("LogSearchInput");
            search.Focus();
            ResolveStyles(terminalRoot);
            Assert.That(_terminal.SearchOwnsFocus, Is.True, $"{theme}: the search field takes focus");
            Assert.AreEqual(Visibility.Hidden, caret.resolvedStyle.visibility, $"{theme}: focus that leaves the input hides the caret at once");
            probe.RemoveFromHierarchy();

            /* A caret move the host does not hold is environment (#250); every product assert above has run. */
            if (unheld != null)
            {
                Assert.Ignore($"{theme}: the field did not hold a caret move: {unheld}");
            }
        }

        private IEnumerator AssertInputHints(string theme, string mutedRole)
        {
            _terminal.SetTheme(theme);
            _terminal.SetTextSize(TerminalTextSize.Medium);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement terminalRoot = root.Q("TerminalRoot");
            terminalRoot.style.width = FullHeaderWidth;
            TextField field = _terminal._commandInput;
            field.value = string.Empty;
            yield return null;
            field.Focus();
            field.value = CaretLine;
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);

            VisualElement container = root.Q("InputContainer");
            Label prompt = container.Q<Label>("InputCaret");
            Label hints = container.Q<Label>(InputHintsName);
            string boxes = DescribeLogRow(container);
            TestContext.WriteLine($"{theme} input hints:{boxes}");
            Assert.That(terminalRoot.ClassListContains("terminal-root--narrow"), Is.False, $"{theme}: {FullHeaderWidth} px is full width");
            Assert.That(hints != null, $"{theme}: the input row draws key hints\n{boxes}");
            Assert.That(hints.text, Is.EqualTo(InputHintsText), $"{theme}: the hints name the bound keys");
            Color32 expectedHint = terminalRoot.ClassListContains("dxt-legacy") ? (Color32)FieldText(terminalRoot, mutedRole) : ReadThemeColor(terminalRoot, mutedRole);
            Assert.AreEqual(expectedHint, (Color32)hints.resolvedStyle.color, $"{theme}: the hints are {mutedRole}");
            Assert.AreEqual(Visibility.Visible, hints.resolvedStyle.visibility, $"{theme}: a short line shows the hints\n{boxes}");
            Assert.That(IsDisplayed(hints), Is.True, $"{theme}: the hints are displayed\n{boxes}");
            Vector2 measured = hints.MeasureTextSize(hints.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            Assert.That(hints.contentRect.width + 0.5f, Is.GreaterThanOrEqualTo(measured.x), $"{theme}: the hints fit their text\n{boxes}");
            float promptInset = prompt.worldBound.xMin - container.worldBound.xMin;
            Assert.That(
                container.worldBound.xMax - hints.worldBound.xMax,
                Is.EqualTo(promptInset).Within(0.5f),
                $"{theme}: the hints sit at the input's right edge, inset like the prompt\n{boxes}"
            );
            Assert.That(hints.worldBound.center.y, Is.EqualTo(field.worldBound.center.y).Within(1f), $"{theme}: the hints are centered on the line\n{boxes}");

            /* The highlight label starts at the line's first column on every editor; 2021.3 has no inner text element. */
            Label line = field.Q<Label>("CommandInputHighlight");
            Assert.That(line != null, $"{theme}: the input draws its highlight label\n{boxes}");
            float lineEnd = line.worldBound.xMin + line.MeasureTextSize(CaretLine, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x;
            Assert.That(lineEnd < hints.worldBound.xMin, Is.True, $"{theme}: the line ends at {lineEnd}, before the hints\n{boxes}");

            string longLine = $"{CaretLine} {new string('x', 200)}";
            field.value = longLine;
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.AreEqual(Visibility.Hidden, hints.resolvedStyle.visibility, $"{theme}: a line that reaches the hints hides them\n{DescribeLogRow(container)}");
            field.value = CaretLine;
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.AreEqual(Visibility.Visible, hints.resolvedStyle.visibility, $"{theme}: a shorter line shows the hints again\n{DescribeLogRow(container)}");

            TerminalKeyboardController keyboard = _terminalObject.AddComponent<TerminalKeyboardController>();
            keyboard.closeHotkey = "f2";
            yield return WaitForRefresh();
            Assert.That(hints.text, Is.EqualTo(InputHintsWithoutClose), $"{theme}: a key bound elsewhere leaves its hint out");
            Object.Destroy(keyboard);

            terminalRoot.style.width = NarrowWidth;
            yield return WaitForRefresh();
            yield return WaitForRefresh();
            ResolveStyles(terminalRoot);
            Assert.That(terminalRoot.ClassListContains("terminal-root--narrow"), Is.True, $"{theme}: {NarrowWidth} px is narrow");
            Assert.That(IsDisplayed(hints), Is.False, $"{theme}: the narrow row leaves the hints out\n{DescribeLogRow(container)}");
        }

        private readonly struct ErrorBlockRoles
        {
            public readonly string Body;
            public readonly string Ink;
            public readonly string Error;
            public readonly string ErrorLine;

            public ErrorBlockRoles(string body, string ink, string error, string errorLine)
            {
                Body = body;
                Ink = ink;
                Error = error;
                ErrorLine = errorLine;
            }
        }

        private readonly struct HeaderRoles
        {
            public readonly string Ink;
            public readonly string InkBody;
            public readonly string InkMuted;
            public readonly string Raised;
            public readonly string Line;
            public readonly string Accent;

            public HeaderRoles(string ink, string inkBody, string inkMuted, string raised, string line, string accent)
            {
                Ink = ink;
                InkBody = inkBody;
                InkMuted = inkMuted;
                Raised = raised;
                Line = line;
                Accent = accent;
            }
        }

        private readonly struct InputRoles
        {
            public readonly string Input;
            public readonly string Line;
            public readonly string SelectionLine;
            public readonly string ErrorLine;
            public readonly string Raised;
            public readonly string Accent;

            public InputRoles(string input, string line, string selectionLine, string errorLine, string raised, string accent)
            {
                Input = input;
                Line = line;
                SelectionLine = selectionLine;
                ErrorLine = errorLine;
                Raised = raised;
                Accent = accent;
            }
        }

        private readonly struct SignatureRoles
        {
            public readonly string Ink;
            public readonly string Choice;
            public readonly string Muted;
            public readonly string Fill;
            public readonly string Line;
            public readonly string OnFill;
            public readonly string OnFillNumber;

            public SignatureRoles(string ink, string choice, string muted, string fill, string line, string onFill, string onFillNumber)
            {
                Ink = ink;
                Choice = choice;
                Muted = muted;
                Fill = fill;
                Line = line;
                OnFill = onFill;
                OnFillNumber = onFillNumber;
            }
        }
    }
}
