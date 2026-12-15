namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using Backend;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;
#if ENABLE_INPUT_SYSTEM
    using Input;
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.LowLevel;
#endif
#if UNITY_EDITOR
    using UnityEditor;
#endif

    /*
        Actions tab (#243) and gamepad-only Actions flow (T7, #245).
        Committed red first before the Actions view lands.
     */
    public sealed partial class TerminalActionsTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const int FrameBudget = 600;
        private const int SettleFrames = 5;

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;
#if ENABLE_INPUT_SYSTEM
        private InputActionAsset _asset;
        private int _padPresses;
#endif
        private CommandLog _originalBuffer;
        private CommandShell _originalShell;
        private CommandHistory _originalHistory;
        private CommandAutoComplete _originalAutoComplete;

        private static void Submit(VisualElement element)
        {
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = element;
                element.SendEvent(evt);
            }
        }

        private static T LoadAsset<T>(string relativePath)
            where T : Object
        {
#if UNITY_EDITOR
            return AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        private static void CheckSelection(Button button, string background, string foreground)
        {
            // Resolve the style during the submit flash, before the next frame clears it.
            button.panel.Pick(button.worldBound.center);
            Assert.AreEqual(ThemeColor.Read(button, background), (Color32)button.resolvedStyle.backgroundColor, button.name);
            Assert.AreEqual(ThemeColor.Read(button, foreground), (Color32)button.resolvedStyle.color, button.name);
        }

        private static void CheckRunFocus(Button run, string background, string foreground)
        {
            CheckSelection(run, background, foreground);
            Assert.That(run.panel.focusController.focusedElement, Is.SameAs(run));
            Assert.AreEqual(2f, run.resolvedStyle.borderTopWidth);
            Assert.AreEqual(ThemeColor.Read(run, foreground), (Color32)run.resolvedStyle.borderTopColor);
        }

        private static void AssertRangeColors(VisualElement range, string handleRole, string trackRole)
        {
            VisualElement handle = range.Q(className: "unity-base-slider__dragger");
            VisualElement track = range.Q(className: "unity-base-slider__tracker");
            Assert.That(handle != null && track != null, range.name);
            Assert.AreEqual(ThemeColor.Read(handle, handleRole), (Color32)handle.resolvedStyle.backgroundColor, range.name);
            Assert.AreEqual(ThemeColor.Read(track, trackRole), (Color32)track.resolvedStyle.backgroundColor, range.name);
            Assert.That(handle.worldBound.width, Is.InRange(15f, 17f), range.name);
            Assert.That(handle.worldBound.height, Is.InRange(15f, 17f), range.name);
            Assert.That(handle.worldBound.center.y, Is.EqualTo(track.worldBound.center.y).Within(1f), range.name);
        }

        private static void CheckActionText(ScrollView groups, VisualElement card, float primary, float detail)
        {
            foreach (string role in new[] { "card-title", "field-label", "segment", "menu", "preview", "run" })
            {
                Assert.That(card.Q(className: $"terminal-actions-{role}").resolvedStyle.fontSize, Is.EqualTo(primary), role);
            }
            Assert.That(card.Q(className: "unity-toggle__label").resolvedStyle.fontSize, Is.EqualTo(primary), "toggle");
            Assert.That(card.Q(className: "terminal-actions-field-type").resolvedStyle.fontSize, Is.EqualTo(detail), "type");
            Assert.That(groups.Q(className: "terminal-actions-group-title").resolvedStyle.fontSize, Is.EqualTo(detail), "Groups");
            Button group = groups.Q<Button>("ActionGroup-Layout");
            Assert.That(group.resolvedStyle.fontSize, Is.EqualTo(primary), "group");
            Label title = group.Q<Label>("ActionGroupName");
            Label badge = group.Q<Label>("ActionGroupCount");
            Label summary = group.Q<Label>("ActionGroupSummary");
            Assert.That(title.text, Is.EqualTo("Layout"));
            Assert.That(title.resolvedStyle.fontSize, Is.EqualTo(primary));
            Assert.That(badge.text, Is.EqualTo("1"));
            Assert.That(summary.text, Is.EqualTo("1 action"));
            bool narrow = groups.layout.width < 170f;
            Label visible = narrow ? summary : badge;
            Label hidden = narrow ? badge : summary;
            Assert.That(visible.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(hidden.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(visible.resolvedStyle.fontSize, Is.EqualTo(detail));
            foreach (Label label in new[] { title, visible })
            {
                Assert.That(label.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(label.resolvedStyle.color, Is.EqualTo(group.resolvedStyle.color));
                AssertInside(label.worldBound, group.worldBound, label.name);
            }
            if (narrow)
            {
                Assert.That(title.worldBound.yMax, Is.LessThanOrEqualTo(summary.worldBound.yMin));
            }
            else
            {
                Assert.That(title.worldBound.xMax, Is.LessThanOrEqualTo(badge.worldBound.xMin));
            }

            foreach (string kind in new[] { "number", "component-input", "text" })
            {
                VisualElement input = card.Q(className: $"terminal-actions-{kind}").Q("unity-text-input");
                Assert.That(input.resolvedStyle.fontSize, Is.EqualTo(primary), kind);
                TextElement inner = input.Q<TextElement>();
                if (inner != null)
                {
                    Assert.That(inner.resolvedStyle.fontSize, Is.EqualTo(primary), kind);
                }
            }
        }

        private static void AssertInside(Rect bounds, Rect viewport, string message)
        {
            Assert.That(bounds.xMin, Is.GreaterThanOrEqualTo(viewport.xMin), message);
            Assert.That(bounds.xMax, Is.LessThanOrEqualTo(viewport.xMax), message);
            Assert.That(bounds.yMin, Is.GreaterThanOrEqualTo(viewport.yMin), message);
            Assert.That(bounds.yMax, Is.LessThanOrEqualTo(viewport.yMax), message);
        }

        private static void AssertVisibleFocus(VisualElement root, string message)
        {
            VisualElement focused = root.panel.focusController.focusedElement as VisualElement;
            Assert.That(focused, Is.Not.Null, message);
            Assert.That(root.Contains(focused), Is.True, message);
            Rect bounds = focused.worldBound;
            message += $" Focused {focused.name} ({focused.GetType().Name}) at {bounds}, screen {root.panel.visualTree.worldBound}.";
            Assert.That(bounds.width, Is.GreaterThan(0f), message);
            Assert.That(bounds.height, Is.GreaterThan(0f), message);
            AssertInside(bounds, root.panel.visualTree.worldBound, message);
            for (VisualElement element = focused; element != null; element = element.parent)
            {
                Assert.That(element.resolvedStyle.display, Is.Not.EqualTo(DisplayStyle.None), message);
                Assert.That(element.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible), message);
                Assert.That(element.resolvedStyle.opacity, Is.GreaterThan(0f), message);
                if (element is ScrollView view)
                {
                    Rect viewport = view.contentViewport.worldBound;
                    AssertInside(bounds, viewport, $"{message} {view.name} viewport {viewport}, offset {view.scrollOffset}.");
                }
            }
        }

        private static void CheckTargets(ScrollView scroll, VisualElement parent, string className, int width, int minimum = 1)
        {
            List<VisualElement> controls = parent.Query(className: className).ToList();
            Assert.That(controls.Count, Is.GreaterThanOrEqualTo(minimum), className);
            Rect bounds = scroll.contentViewport.worldBound;
            foreach (VisualElement control in controls)
            {
                Rect hit = control.worldBound;
                string name = $"{className} {control.name} at {width} px. Target {hit}, viewport {bounds}";
                Assert.That(hit.height, Is.GreaterThanOrEqualTo(43.99f), name);
                Assert.That(hit.width, Is.GreaterThanOrEqualTo(43.99f), name);
                Assert.That(hit.xMin, Is.GreaterThanOrEqualTo(bounds.xMin - 1f), name);
                Assert.That(hit.xMax, Is.LessThanOrEqualTo(bounds.xMax + 1f), name);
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

#if ENABLE_INPUT_SYSTEM
            if (_asset != null)
            {
                Object.Destroy(_asset);
                _asset = null;
            }
#endif
        }

        [UnityTest]
        public IEnumerator OtherTabsDoNotBuildTheActionsView()
        {
            yield return SpawnTerminal(open: true);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            Assert.That(root.Q("TerminalActionsView"), Is.Null);
            _terminal.SelectTab(TerminalTab.Watches);
            yield return Settle();
            Assert.That(root.Q("TerminalActionsView"), Is.Null);

            _terminal.SelectTab(TerminalTab.Actions);
            yield return Settle();
            VisualElement view = root.Q("TerminalActionsView");
            Assert.That(view, Is.Not.Null);
            Assert.That(view.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            _terminal.SelectTab(TerminalTab.Log);
            yield return Settle();
            Assert.That(view.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            _terminal.SelectTab(TerminalTab.Actions);
            yield return Settle();
            Assert.That(root.Q("TerminalActionsView"), Is.SameAs(view));
            Assert.That(view.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        [UnityTest]
        public IEnumerator ChangingDocumentsRebuildsActionsInTheNewTree()
        {
            yield return SpawnTerminal(open: true);
            _terminal.SelectTab(TerminalTab.Actions);
            yield return Settle();
            UIDocument original = _terminal._uiDocument;
            VisualElement sibling = new();
            original.rootVisualElement.Add(sibling);
            VisualElement first = original.rootVisualElement.Q("TerminalActionsView");
            Assert.That(first, Is.Not.Null);

            GameObject replacement = new("Replacement document");
            try
            {
                replacement.SetActive(false);
                UIDocument document = replacement.AddComponent<UIDocument>();
                document.panelSettings = _panelSettings;
                replacement.SetActive(true);
                _terminal._uiDocument = document;

                int budget = FrameBudget;
                while (0 < budget-- && document.rootVisualElement.Q("TerminalContainer") == null)
                {
                    yield return null;
                }

                yield return Settle();
                VisualElement view = document.rootVisualElement.Q("TerminalActionsView");
                Assert.That(view, Is.Not.Null, "The editor refresh should build Actions in the replacement document");
                Assert.That(view, Is.Not.SameAs(first));
                Assert.That(original.rootVisualElement.Q("TerminalActionsView"), Is.Null);
                Assert.That(original.rootVisualElement.Contains(sibling), Is.True);
                Assert.That(view.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));

                TextField search = document.rootVisualElement.Q<TextField>("LogSearchInput");
                Assert.That(search.Q<Label>("LogSearchShortcut").text, Is.EqualTo("/"));
                Assert.That(search.tooltip, Does.Contain("Press /"));
            }
            finally
            {
                _terminal._uiDocument = original;
                Object.Destroy(replacement);
            }
        }

        [UnityTest]
        public IEnumerator SelectingActionsBeforeTheFirstOpenBuildsTheViewOnOpen()
        {
            yield return SpawnTerminal(open: false);
            _terminal.SelectTab(TerminalTab.Actions);
            Assert.That(_terminal._uiDocument.rootVisualElement.Q("TerminalActionsView"), Is.Null);
            _terminal.SetState(TerminalState.OpenFull);
            yield return Settle();

            VisualElement root = _terminal._uiDocument.rootVisualElement;
            VisualElement view = root.Q("TerminalActionsView");
            Assert.That(view, Is.Not.Null);
            Assert.That(view.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.Q("InputContainer").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator ActionsTabRunsCommandWithSameResultLogAndHistoryAsTypedLine()
        {
            yield return SpawnTerminal(open: true);

            int healCount = 0;
            int lastAmount = 0;
            bool lastFull = false;
            Terminal.Shell.AddCommand(
                CommandBuilder
                    .Create("heal")
                    .Help("Heals the active target.")
                    .Group("Cheats")
                    .Arg<int>("amount", arg =>
                    {
                        return arg.Required().Range(1, 500).Default(50).Describe("Hit points to restore.");
                    })
                    .Arg<bool>("full", arg =>
                    {
                        return arg.BoolChoices().Default(false).Describe("Restore to maximum.");
                    })
                    .Handler(
                        (_, args) =>
                        {
                            ++healCount;
                            lastAmount = args.Get<int>("amount");
                            lastFull = args.Get<bool>("full");
                            Terminal.Log($"healed {lastAmount} full={lastFull}");
                        }
                    ),
                out CommandRegistrationHandle handle
            );

            try
            {
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Button actionsTab = root.Q<Button>("TerminalActionsTab");
                Assert.That(actionsTab != null, "The Actions tab exists.");
                Assert.That(actionsTab.enabledSelf, Is.True, "The Actions tab is enabled.");

                Submit(actionsTab);
                yield return Settle();

                VisualElement actionsView = root.Q("TerminalActionsView");
                Assert.That(actionsView != null, "The Actions view exists.");
                Assert.That(actionsView.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "Switching to Actions shows the Actions view.");

                Button groupButton = actionsView.Q<Button>("ActionGroup-Cheats");
                Assert.That(groupButton != null, "The Cheats group appears in the sidebar.");
                Submit(groupButton);
                yield return Settle();

                VisualElement card = actionsView.Q("ActionCard-heal");
                Assert.That(card != null, "The heal command card renders under Cheats.");
                Toggle full = card.Q<Toggle>("ActionField-full");
                Assert.That(full, Is.Not.Null);
                SliderInt amountRange = card.Q<SliderInt>("ActionSlider-amount");
                Button runAction = card.Q<Button>("ActionRunButton");
                _terminal.EditActionsValues();
                yield return Settle();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(amountRange));
                foreach (VisualElement target in new VisualElement[] { full, runAction })
                {
                    _terminal.Navigate(Vector2.down);
                    yield return Settle();
                    Assert.That(root.panel.focusController.focusedElement, Is.SameAs(target), target.name);
                    AssertVisibleFocus(root, "Moving down follows the field order.");
                }
                foreach (VisualElement target in new VisualElement[] { full, amountRange })
                {
                    _terminal.Navigate(Vector2.up);
                    yield return Settle();
                    Assert.That(root.panel.focusController.focusedElement, Is.SameAs(target), target.name);
                    AssertVisibleFocus(root, "Moving up reverses the field order.");
                }
                Assert.That(amountRange.value, Is.EqualTo(50));
                Assert.That(healCount, Is.Zero);

                Label preview = card.Q<Label>("ActionPreviewLine");
                Assert.That(preview != null, "The card renders a syntax-colored preview line.");
                Assert.That(preview.enableRichText, Is.True, "The preview line enables rich text for syntax colors.");
                Assert.That(preview.text, Does.Contain("heal"));

                Assert.That(full.label, Is.EqualTo("full"));
                Assert.That(full.tooltip, Is.EqualTo("Restore to maximum."));
                Assert.That(full.value, Is.False);
                VisualElement track = full.Q(className: "unity-toggle__input");
                VisualElement thumb = track.Q(className: "unity-toggle__checkmark");
                Assert.That(track.layout.width, Is.EqualTo(44f).Within(1f));
                Assert.That(track.layout.height, Is.EqualTo(26f).Within(1f));
                Assert.That(thumb.layout.width, Is.EqualTo(20f).Within(1f));
                Assert.That(thumb.layout.height, Is.EqualTo(20f).Within(1f));
                Assert.That(thumb.worldBound.center.x, Is.LessThan(track.worldBound.center.x));
                Submit(full);
                yield return Settle();
                Assert.That(full.value, Is.True);
                Assert.That(thumb.worldBound.center.x, Is.GreaterThan(track.worldBound.center.x));
                Assert.That(preview.text, Does.Contain("true"));
                Submit(full);
                yield return Settle();
                Assert.That(full.value, Is.False);
                Assert.That(thumb.worldBound.center.x, Is.LessThan(track.worldBound.center.x));

                Button runButton = card.Q<Button>("ActionRunButton");
                Assert.That(runButton != null, "The card has a Run button.");
                Assert.That(runButton.enabledSelf, Is.True, "Run is enabled when defaults satisfy required fields.");

                Terminal.Buffer.Clear();
                Submit(runButton);
                yield return Settle();

                Assert.That(healCount, Is.EqualTo(1), "Actions Run executes the command.");
                Assert.That(lastAmount, Is.EqualTo(50));
                Assert.That(lastFull, Is.False);
                LogItem[] logs = new LogItem[8];
                int logCount = Terminal.Buffer.CopyTo(logs);
                Assert.That(logCount, Is.GreaterThanOrEqualTo(2), "Actions Run echoes the command and logs output.");
                Assert.That(logs[0].type, Is.EqualTo(TerminalLogType.Input));
                Assert.That(logs[0].message, Is.EqualTo("heal 50 false"));
                Assert.That(Terminal.History.Previous(false), Is.EqualTo("heal 50 false"), "Actions Run records the command line in history.");
            }
            finally
            {
                handle.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator ProjectGroupNamedRecentKeepsItsOtherCommandsAfterRun()
        {
            yield return SpawnTerminal(open: true);
            CommandRegistrationHandle first = default;
            CommandRegistrationHandle second = default;
            try
            {
                Assert.That(Terminal.Shell.AddCommand(CommandBuilder.Create("again").Group("Recent").Handler((_, _) => { }), out first), Is.True);
                Assert.That(Terminal.Shell.AddCommand(CommandBuilder.Create("another").Group("Recent").Handler((_, _) => { }), out second), Is.True);
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Submit(root.Q<Button>("ActionGroup-Recent"));
                yield return Settle();
                Button run = root.Q("ActionCard-again").Q<Button>("ActionRunButton");
                run.Focus();
                Submit(run);
                yield return Settle();

                Button project = root.Q<Button>("ActionGroup-Recent");
                Button history = root.Q<Button>("ActionGroup-Recent runs");
                Assert.That(project.ClassListContains("terminal-actions-group--active"), Is.True);
                Assert.That(history, Is.Not.Null);
                Assert.That(history.ClassListContains("terminal-actions-group--active"), Is.False);
                Assert.That(root.Q("ActionCard-another"), Is.Not.Null);
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(run));

                Submit(history);
                yield return Settle();
                Assert.That(root.Q("ActionCard-again"), Is.Not.Null);
                Assert.That(root.Q("ActionCard-another"), Is.Null);
                Submit(project);
                yield return Settle();
                Assert.That(root.Q("ActionCard-another"), Is.Not.Null);
            }
            finally
            {
                first?.Dispose();
                second?.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator ReplayingAnActionKeepsFocusAndOtherRecentEdits()
        {
            yield return SpawnTerminal(open: true);
            int replayCount = 0;
            CommandBuilder replay = CommandBuilder
                .Create("repeat")
                .Group("Tests")
                .Handler(
                    (_, _) =>
                    {
                        ++replayCount;
                    }
                );
            CommandBuilder edit = CommandBuilder
                .Create("edit")
                .Group("Tests")
                .Arg<bool>("full", arg =>
                {
                    return arg.BoolChoices().Default(false);
                })
                .Handler((_, _) => { });
            CommandRegistrationHandle first = default;
            CommandRegistrationHandle second = default;
            try
            {
                Assert.That(Terminal.Shell.AddCommand(replay, out first), Is.True);
                Assert.That(Terminal.Shell.AddCommand(edit, out second), Is.True);
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Submit(root.Q<Button>("ActionGroup-Tests"));
                yield return Settle();
                foreach (string command in new[] { "repeat", "edit" })
                {
                    Submit(root.Q($"ActionCard-{command}").Q<Button>("ActionRunButton"));
                    yield return Settle();
                }

                Submit(root.Q<Button>("ActionGroup-Recent"));
                yield return Settle();

                VisualElement cards = root.Q("ActionCards");
                Assert.That(cards[0].name, Is.EqualTo("ActionCard-edit"));
                Toggle full = cards[0].Q<Toggle>("ActionField-full");
                full.value = true;
                Button run = cards[1].Q<Button>("ActionRunButton");
                run.Focus();
                yield return Settle();
                AssertVisibleFocus(root, "The second action has focus before replay.");
                for (int attempt = 0; attempt < 2; ++attempt)
                {
                    Submit(run);
                    yield return Settle();
                    Assert.That(replayCount, Is.EqualTo(2 + attempt));
                    Assert.That(cards[0].name, Is.EqualTo("ActionCard-repeat"));
                    Assert.That(cards[0].Q<Button>("ActionRunButton"), Is.SameAs(run));
                    Assert.That(root.panel.focusController.focusedElement, Is.SameAs(run));
                    AssertVisibleFocus(root, "Run stays visible after replay.");
                    Assert.That(cards[1].Q<Toggle>("ActionField-full"), Is.SameAs(full));
                    Assert.That(full.value, Is.True, "Replaying one command leaves another command's edits alone.");
                }

                _terminal.Navigate(Vector2.down);
                yield return Settle();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(full));
                _terminal.Navigate(Vector2.up);
                yield return Settle();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(run));

                first?.Dispose();
                first = default;
                yield return Settle();
                Assert.That(cards.Q("ActionCard-repeat"), Is.Null, "Unregistering still removes a recent command.");
            }
            finally
            {
                first?.Dispose();
                second?.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator ActionCardsWrapWithoutLosingEditsOrTheArgumentRange()
        {
            yield return SpawnTerminal(open: true, themePack: "Packs/Themes/Dx.asset");
            _terminal.SetTheme("dx-dark-theme");
            CommandBuilder heal = CommandBuilder
                .Create("restore")
                .Group("First aid")
                .Arg<int>("amount", arg =>
                {
                    return arg.Required().Range(1, 100);
                })
                .Arg<string>("target", arg =>
                {
                    return arg.Choices("self", "ally", "enemy").Default("self");
                })
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(heal, out CommandRegistrationHandle first), Is.True);
            Assert.That(Terminal.Shell.AddCommand(CommandBuilder.Create("revive").Group("First aid").Handler((_, _) => { }), out CommandRegistrationHandle second), Is.True);
            try
            {
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                root.style.width = 1280f;
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Button group = root.Q<Button>("ActionGroup-First aid");
                Submit(group);
                CheckSelection(group, "--dxt-selection", "--dxt-ink");
                yield return Settle();
                VisualElement restore = root.Q("ActionCard-restore");
                VisualElement revive = root.Q("ActionCard-revive");
                Assert.That(restore.worldBound.yMin, Is.EqualTo(revive.worldBound.yMin).Within(1f));
                Assert.That(restore.worldBound.xMax, Is.LessThan(revive.worldBound.xMin));
                Assert.That(restore.Q<Label>("ActionType-amount").text, Is.EqualTo("int 1–100"));
                Assert.That(restore.Q<Label>("ActionType-target").text, Is.EqualTo("choice"));

                TextField amount = restore.Q<TextField>("ActionField-amount");
                SliderInt slider = restore.Q<SliderInt>("ActionSlider-amount");
                AssertRangeColors(slider, "--dxt-accent", "--dxt-ink-muted");
                slider.Focus();
                yield return Settle();
                Assert.That(slider.panel.focusController.focusedElement, Is.SameAs(slider));
                Assert.AreEqual((Color32)slider.Q(className: "unity-base-slider__dragger").resolvedStyle.backgroundColor, (Color32)slider.resolvedStyle.borderTopColor);
                slider.value = 64;
                Assert.That(amount.value, Is.EqualTo("64"));
                amount.value = "50";
                Assert.That(slider.value, Is.EqualTo(50));
                Button choice = restore.Q<Button>("ActionField-target-ally");
                Submit(choice);
                CheckSelection(choice, "--dxt-selection", "--dxt-ink");
                yield return Settle();
                Assert.That(choice.ClassListContains("terminal-actions-segment--selected"), Is.True);
                Button run = restore.Q<Button>("ActionRunButton");
                run.Focus();
                yield return Settle();
                CheckRunFocus(run, "--dxt-on-accent", "--dxt-accent");
                root.style.width = 390f;
                yield return Settle();
                Assert.That(restore.worldBound.yMax, Is.LessThan(revive.worldBound.yMin));
                Assert.That(root.Q<TextField>("ActionField-amount"), Is.SameAs(amount));
                Assert.That(amount.value, Is.EqualTo("50"));
                Assert.That(restore.Q<Label>("ActionPreviewLine").text, Does.Contain("ally"));
            }
            finally
            {
                second.Dispose();
                first.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator ClassicActionTextFollowsTheThemeWithoutChangingOtherControls()
        {
            yield return SpawnTerminal(open: true, themePack: "Packs/Themes/ClassicThemes.asset");
            Assert.That(Terminal.Shell.AddCommand(CommandBuilder.Create("probe-color").Group("Preview").Handler((_, _) => { }), out CommandRegistrationHandle handle), Is.True);
            try
            {
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Submit(root.Q<Button>("ActionGroup-Preview"));
                yield return Settle();
                CustomStyleProperty<Color> text = new("--button-text");
                foreach (string theme in new[] { "berry-smoothie-theme", "commodore64-theme", "dracula-theme", "berry-smoothie-theme" })
                {
                    _terminal.SetTheme(theme);
                    yield return Settle();
                    // The root class change from the first style pass affects the Actions subtree on the second.
                    root.panel.Pick(Vector2.zero);
                    root.panel.Pick(Vector2.zero);
                    Assert.That(_terminal.CurrentTheme, Is.EqualTo(theme));
                    Assert.That(root.customStyle.TryGetValue(text, out Color original), Is.True);
                    Label title = root.Q("ActionCard-probe-color").Q<Label>("ActionCardTitle");
                    Color expected = theme switch
                    {
                        "berry-smoothie-theme" => Color.black,
                        "commodore64-theme" => Color.white,
                        _ => original,
                    };
                    Assert.AreEqual((Color32)expected, (Color32)title.resolvedStyle.color, theme);
                    Label preview = root.Q("ActionCard-probe-color").Q<Label>("ActionPreviewLine");
                    Color fieldInk = preview.resolvedStyle.color;
                    Color terminal = ThemeColor.Read(root, "--terminal-bg");
                    Color card = ThemeColor.Read(root, "--button-bg");
                    Color field = ThemeColor.Read(root, "--input-field-bg");
                    Assert.That(preview.text, Does.Contain($"<color=#{ColorUtility.ToHtmlStringRGBA(fieldInk)}>"), theme);
                    Assert.That(ThemeContrast.Measure(fieldInk, terminal, card, field).Ratio, Is.GreaterThanOrEqualTo(4.5), theme);
                    if (!string.Equals(theme, "dracula-theme", StringComparison.Ordinal))
                    {
                        Assert.AreNotEqual((Color32)expected, (Color32)original, "Keep the terminal's original foreground outside Actions.");
                    }
                }
            }
            finally
            {
                handle.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator LongActionGroupsKeepTheirCountsInsideTheSidebar()
        {
            yield return SpawnTerminal(open: true);
            const string longName = "CheckpointConfigurationCommands";
            CommandRegistrationHandle first = null;
            CommandRegistrationHandle second = null;
            try
            {
                Assert.That(Terminal.Shell.AddCommand(CommandBuilder.Create("checkpoint-a").Group(longName).Handler((_, _) => { }), out first), Is.True);
                Assert.That(Terminal.Shell.AddCommand(CommandBuilder.Create("checkpoint-b").Group("Recent").Handler((_, _) => { }), out second), Is.True);
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                VisualElement panel = root.Q("TerminalRoot");
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                ScrollView groups = root.Q<ScrollView>("ActionsGroupSidebar");
                Button entry = groups.Q<Button>("ActionGroup-" + longName);
                Assert.That(entry, Is.Not.Null);
                Assert.That(entry.tooltip, Is.EqualTo($"{longName} (1)"));
                Assert.That(entry.Q<Label>("ActionGroupName").text, Is.EqualTo("Checkpoint\u200BConfiguration\u200BCommands"));
                Submit(entry);
                yield return Settle();
                Assert.That(root.Q("ActionCard-checkpoint-a"), Is.Not.Null);
                foreach (int width in new[] { 1280, 480, 390, 300 })
                {
                    panel.style.width = width;
                    foreach (TerminalTextSize size in new[] { TerminalTextSize.Small, TerminalTextSize.Medium, TerminalTextSize.Large })
                    {
                        _terminal.SetTextSize(size);
                        yield return Settle();
                        Rect viewport = groups.contentViewport.worldBound;
                        bool narrow = width < 480;
                        Assert.That(panel.ClassListContains("terminal-root--narrow"), Is.EqualTo(narrow));
                        foreach (Button group in groups.Query<Button>(className: "terminal-actions-group").ToList())
                        {
                            string context = $"{width} {size} {group.name}";
                            Label title = group.Q<Label>("ActionGroupName");
                            Label count = group.Q<Label>(narrow ? "ActionGroupSummary" : "ActionGroupCount");
                            Assert.That(group.worldBound.xMin, Is.GreaterThanOrEqualTo(viewport.xMin - 1f), context);
                            Assert.That(group.worldBound.xMax, Is.LessThanOrEqualTo(viewport.xMax + 1f), context);
                            Assert.That(count.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), context);
                            Assert.That(count.worldBound.width, Is.GreaterThan(0f), context);
                            Assert.That(title.worldBound.width, Is.GreaterThan(0f), context);
                            AssertInside(title.worldBound, group.worldBound, context);
                            AssertInside(count.worldBound, group.worldBound, context);
                            if (narrow)
                            {
                                Assert.That(title.worldBound.yMax, Is.LessThanOrEqualTo(count.worldBound.yMin), context);
                            }
                            else
                            {
                                Assert.That(title.worldBound.xMax, Is.LessThanOrEqualTo(count.worldBound.xMin), context);
                            }
                        }
                    }
                }
            }
            finally
            {
                first?.Dispose();
                second?.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator NarrowActionsKeepTouchTargetsInsideTheCards()
        {
            yield return SpawnTerminal(open: true);
            CommandBuilder setup = CommandBuilder
                .Create("arrange")
                .Group("Layout")
                .Arg<int>("count", arg =>
                {
                    return arg.Range(1, 10).Default(2);
                })
                .Arg<string>("side", arg =>
                {
                    return arg.Choices("left", "middle", "right").Default("left");
                })
                .Arg<string>("unit", arg =>
                {
                    return arg.Choices("a", "b", "c", "d", "e").Default("a");
                })
                .Arg<bool>("snap", arg =>
                {
                    return arg.BoolChoices().Default(false);
                })
                .Arg<Vector3>("at", arg =>
                {
                    return arg.Default(Vector3.zero);
                })
                .Arg<string>("label", arg =>
                {
                    return arg.Default("line");
                })
                .Handler((_, _) => { });
            Assert.That(Terminal.Shell.AddCommand(setup, out CommandRegistrationHandle handle), Is.True);
            try
            {
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                VisualElement panel = root.Q("TerminalRoot");
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Button group = root.Q<Button>("ActionGroup-Layout");
                Submit(group);
                CheckSelection(group, "--button-selected-bg", "--button-selected-text");
                yield return Settle();
                ScrollView groups = root.Q<ScrollView>("ActionsGroupSidebar");
                ScrollView cards = root.Q<ScrollView>("ActionsCardsScroll");
                VisualElement card = root.Q("ActionCard-arrange");
                Assert.That(card, Is.Not.Null);
                Button option = card.Q<Button>("ActionField-side-middle");
                Submit(option);
                CheckSelection(option, "--button-selected-bg", "--button-selected-text");
                Button run = card.Q<Button>("ActionRunButton");
                run.Focus();
                yield return Settle();
                CheckRunFocus(run, "--button-bg", "--button-text");
                foreach (
                    (int width, TerminalTextSize size, float primary, float detail) in new[]
                    {
                        (390, TerminalTextSize.Small, 13f, 11f),
                        (390, TerminalTextSize.Large, 18f, 15f),
                        (397, TerminalTextSize.Large, 18f, 15f),
                        (479, TerminalTextSize.Medium, 15f, 13f),
                        (300, TerminalTextSize.Large, 18f, 15f),
                        (300, TerminalTextSize.Small, 13f, 11f),
                    }
                )
                {
                    panel.style.width = width;
                    _terminal.SetTextSize(size);
                    yield return Settle();
                    Assert.That(panel.ClassListContains("terminal-root--narrow"), Is.True);
                    CheckActionText(groups, card, primary, detail);
                    Assert.That(groups.layout.width, Is.LessThan(170f));
                    if (size == TerminalTextSize.Large && 390 <= width)
                    {
                        Assert.That(cards.contentViewport.layout.width, Is.GreaterThanOrEqualTo(213f), "Leave room for the large gamepad card beside the scrollbar.");
                    }

                    foreach (ScrollView column in new[] { groups, cards })
                    {
                        Scroller bar = column.verticalScroller;
                        Assert.That(bar.lowButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), column.name);
                        Assert.That(bar.highButton.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), column.name);
                        Assert.That(bar.resolvedStyle.minWidth.value, Is.GreaterThanOrEqualTo(44f), column.name);
                        VisualElement thumb = bar.Q("TerminalPanelThumb");
                        Assert.That(thumb, Is.Not.Null, column.name);
                        Assert.That(thumb.pickingMode, Is.EqualTo(PickingMode.Ignore));
                        Assert.That(thumb.resolvedStyle.width, Is.EqualTo(6f).Within(0.5f), column.name);
                        Assert.That(column.contentViewport.worldBound.width, Is.GreaterThanOrEqualTo(44f), column.name);
                    }
                    CheckTargets(groups, groups, "terminal-actions-group", width);
                    CheckTargets(cards, card, "terminal-actions-run", width);
                    CheckTargets(cards, card, "terminal-actions-slider", width);
                    AssertRangeColors(card.Q(className: "terminal-actions-slider"), "--button-text", "--button-text");
                    CheckTargets(cards, card, "terminal-actions-number", width);
                    CheckTargets(cards, card, "terminal-actions-segment", width, 3);
                    CheckTargets(cards, card, "terminal-actions-menu", width);
                    CheckTargets(cards, card, "terminal-actions-toggle", width);
                    CheckTargets(cards, card, "terminal-actions-component-input", width, 3);
                    CheckTargets(cards, card, "terminal-actions-text", width);
                    CheckTargets(cards, card, "unity-base-text-field__input", width, 5);
                }

                panel.style.width = 480;
                yield return Settle();
                Assert.That(panel.ClassListContains("terminal-root--narrow"), Is.False);
                Assert.That(groups.layout.width, Is.EqualTo(170f).Within(1f));
                _terminal.SetTextSize(TerminalTextSize.Large);
                yield return Settle();
                CheckActionText(groups, card, 18f, 15f);
                Assert.That(card.Q(className: "terminal-actions-range").resolvedStyle.flexDirection, Is.EqualTo(FlexDirection.Row));
            }
            finally
            {
                handle.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator ClassicRunFocusStaysDistinctFromAnUnavailableCard()
        {
            yield return SpawnTerminal(open: true, themePack: "Packs/Themes/ClassicThemes.asset");
            CommandTier originalTier = Terminal.Shell.ActiveTier;
            Terminal.Shell.ActiveTier = CommandTier.Player;
            CommandRegistrationHandle allowed = default;
            CommandRegistrationHandle blocked = default;
            try
            {
                CommandBuilder play = CommandBuilder.Create("play-probe").Group("Contrast").Tier(CommandTier.Player).Handler((_, _) => { });
                CommandBuilder test = CommandBuilder.Create("test-probe").Group("Contrast").Tier(CommandTier.Tester).Handler((_, _) => { });
                Assert.That(Terminal.Shell.AddCommand(play, out allowed), Is.True);
                Assert.That(Terminal.Shell.AddCommand(test, out blocked), Is.True);
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                root.style.width = 1280f;
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Submit(root.Q<Button>("ActionGroup-Contrast"));
                yield return Settle();

                foreach (string theme in new[] { "berry-smoothie-theme", "commodore64-theme", "dracula-theme" })
                {
                    _terminal.SetTheme(theme);
                    yield return Settle();
                    Button active = root.Q("ActionCard-play-probe").Q<Button>("ActionRunButton");
                    Button disabled = root.Q("ActionCard-test-probe").Q<Button>("ActionRunButton");
                    active.Focus();
                    yield return Settle();
                    CheckRunFocus(active, "--button-bg", "--button-text");
                    Assert.That(disabled.enabledInHierarchy, Is.False, theme);
                    Assert.That(disabled.resolvedStyle.borderTopColor.a, Is.Zero, theme);
                    Assert.That(disabled.resolvedStyle.borderTopWidth, Is.EqualTo(active.resolvedStyle.borderTopWidth), theme);
                    Assert.AreEqual((Color32)active.resolvedStyle.color, (Color32)disabled.resolvedStyle.color, theme);
                    Assert.That(disabled.resolvedStyle.opacity, Is.EqualTo(1f), theme);
                }
            }
            finally
            {
                Terminal.Shell.ActiveTier = originalTier;
                blocked?.Dispose();
                allowed?.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator UnavailableCommandShowsReasonAndDisablesRun()
        {
            yield return SpawnTerminal(open: true, themePack: "Packs/Themes/Dx.asset");
            _terminal.SetTheme("dx-dark-theme");

            CommandTier originalTier = Terminal.Shell.ActiveTier;
            Terminal.Shell.ActiveTier = CommandTier.Player;
            Terminal.Shell.AddCommand(
                CommandBuilder
                    .Create("godmode")
                    .Help("Toggles invulnerability.")
                    .Group("Cheats")
                    .Tier(CommandTier.Tester)
                    .Arg<bool>("enabled", value =>
                    {
                        return value.BoolChoices().Default(true);
                    })
                    .Handler((_, _) => { }),
                out CommandRegistrationHandle handle
            );

            try
            {
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();

                VisualElement actionsView = root.Q("TerminalActionsView");
                Assert.That(actionsView != null);
                Button groupButton = actionsView.Q<Button>("ActionGroup-Cheats");
                Assert.That(groupButton != null);
                Submit(groupButton);
                yield return Settle();

                VisualElement card = actionsView.Q("ActionCard-godmode");
                Assert.That(card != null);
                Assert.That(card.ClassListContains("terminal-actions-card--unavailable"), Is.True);
                Label reason = card.Q<Label>("ActionUnavailableReason");
                Assert.That(reason != null);
                Assert.That(card.resolvedStyle.opacity, Is.EqualTo(1f), "Keep the reason readable when Run is disabled.");
                Assert.That(reason.text, Is.EqualTo("Unavailable in Player tier builds. Tester and Developer only."));
                Button run = card.Q<Button>("ActionRunButton");
                Toggle field = card.Q<Toggle>("ActionField-enabled");
                Label label = field.Q<Label>(className: "unity-toggle__label");
                VisualElement track = field.Q(className: "unity-toggle__input");
                foreach (string theme in new[] { "dx-dark-theme", "dx-paper-theme", "phosphor-theme", "dx-high-contrast-theme" })
                {
                    _terminal.SetTheme(theme);
                    yield return Settle();
                    Assert.That(run.enabledInHierarchy, Is.False, theme);
                    Assert.That(field.enabledInHierarchy, Is.False, theme);
                    Assert.That(field.value, Is.True, theme);
                    Assert.That(run.resolvedStyle.opacity, Is.EqualTo(1f), theme);
                    Assert.That(field.parent.resolvedStyle.opacity, Is.EqualTo(1f), theme);
                    Assert.That(field.resolvedStyle.opacity, Is.EqualTo(1f), theme);
                    Color32 muted = ThemeColor.Read(card, "--dxt-ink-muted");
                    Assert.AreEqual(muted, (Color32)run.resolvedStyle.color, theme);
                    Assert.AreEqual(muted, (Color32)label.resolvedStyle.color, theme);
                    Assert.That(run.resolvedStyle.backgroundColor.a, Is.Zero, theme);
                    Assert.That(track.worldBound.center.x, Is.LessThan(track.Q(className: "unity-toggle__checkmark").worldBound.center.x), theme);
                }
            }
            finally
            {
                Terminal.Shell.ActiveTier = originalTier;
                handle.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator FocusTracksTheActiveCardAfterNavigationAndResize()
        {
            yield return SpawnTerminal(open: true);
            List<CommandRegistrationHandle> handles = new();
            try
            {
                for (int i = 0; i < 5; ++i)
                {
                    CommandBuilder action = CommandBuilder
                        .Create($"focus{i}")
                        .Group("Focus")
                        .Arg<bool>("apply", arg =>
                        {
                            return arg.BoolChoices().Default(true);
                        })
                        .Handler((_, _) => { });
                    Assert.That(Terminal.Shell.AddCommand(action, out CommandRegistrationHandle handle), Is.True);
                    handles.Add(handle);
                }

                VisualElement root = _terminal._uiDocument.rootVisualElement;
                root.Q("TerminalRoot").style.width = 540f;
                _terminal.SelectTab(TerminalTab.Actions);
                yield return Settle();
                VisualElement view = root.Q("TerminalActionsView");
                view.style.maxHeight = 160f;
                Submit(view.Q<Button>("ActionGroup-Focus"));
                yield return Settle();
                ScrollView scroll = view.Q<ScrollView>("ActionsCardsScroll");
                Button last = view.Q("ActionCard-focus4").Q<Button>("ActionRunButton");
                Button first = view.Q("ActionCard-focus0").Q<Button>("ActionRunButton");
                Assert.That(last.worldBound.yMin, Is.GreaterThan(scroll.contentViewport.worldBound.yMax), "Start with the last command offscreen");
                last.Focus();
                yield return Settle();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(last));
                AssertVisibleFocus(root, "The last Run control scrolls into view");
                Assert.That(scroll.scrollOffset.y, Is.GreaterThan(0f));
                view.style.maxHeight = 94f;
                yield return Settle();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(last));
                AssertVisibleFocus(root, "Resizing keeps the current control visible");
                first.Focus();
                yield return Settle();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(first));
                AssertVisibleFocus(root, "Returning to the first card scrolls back");
            }
            finally
            {
                foreach (CommandRegistrationHandle handle in handles)
                {
                    handle.Dispose();
                }
            }
        }

#if ENABLE_INPUT_SYSTEM
        [UnityTest]
        public IEnumerator GamepadDrivesFullActionsFlowOnHealWithFocusAlwaysVisible()
        {
            yield return DrivePad(null);
        }

        [UnityTest]
        public IEnumerator SmallWindowKeepsGamepadFocusAboveTheHints()
        {
            Gamepad pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                yield return SpawnTerminalWithPlayerInput(shipped: true);
                _terminal.smallTerminalRatio = 0.1f;
                _terminal.SetState(TerminalState.OpenSmall);
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                root.style.width = 640f;
                yield return Settle();
                yield return PressGamepadButton(pad, GamepadButton.RightShoulder);
                AssertVisibleFocus(root, "The button strip must leave room for the selected group.");

                ScrollView groups = root.Q<ScrollView>("ActionsGroupSidebar");
                VisualElement hints = root.Q("ActionPadHints");
                Assert.That(groups.contentViewport.layout.height, Is.GreaterThanOrEqualTo(44f));
                Assert.That(groups.contentViewport.worldBound.yMax, Is.LessThanOrEqualTo(hints.worldBound.yMin));
                Rect screen = new(0f, 0f, 640f, 480f);
                float shown = _terminal.ResetWindowIdempotent(screen, screen, screen.size);
                Rect safe = new(0f, 0f, 640f, 100f);
                Assert.That(_terminal.ResetWindowIdempotent(screen, safe, screen.size), Is.EqualTo(100f).Within(0.1f));

                InputSystem.RemoveDevice(pad);
                yield return Settle();
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(_terminal.ResetWindowIdempotent(screen, screen, screen.size), Is.LessThan(shown));
            }
            finally
            {
                if (pad.added)
                {
                    InputSystem.RemoveDevice(pad);
                }
            }
        }

        [UnityTest]
        public IEnumerator GamepadHintsFollowRemappedBindingsAndLeaveWithTheController()
        {
            Gamepad pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                yield return SpawnTerminalWithPlayerInput(shipped: false);
                PlayerInput player = _terminalObject.GetComponent<PlayerInput>();
                InputActionMap map = player.currentActionMap;
                map.FindAction("Submit", true).ApplyBindingOverride("<Gamepad>/buttonWest");
                map.FindAction("EditValues", true).Disable();
                _terminal.SetState(TerminalState.OpenFull);
                _terminal.SelectTab(TerminalTab.Actions);
                yield return Settle();
                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Assert.That(root.Q("ActionPadHints"), Is.Null, "Opening the tab alone does not imply a pad.");
                yield return MoveDown(pad, shipped: false);
                VisualElement hints = root.Q("ActionPadHints");
                Assert.That(hints, Is.Not.Null);
                Assert.That(hints.Q<Label>("PadSubmitKey").text, Is.EqualTo("X"));
                Assert.That(hints.Q("PadEdit").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                _terminal.SelectTab(TerminalTab.Log);
                yield return Settle();
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                yield return PressGamepadButton(pad, GamepadButton.RightShoulder);
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                map.FindAction("Submit", true).ApplyBindingOverride("<Gamepad>/buttonSouth");
                yield return Settle();
                Assert.That(hints.Q<Label>("PadSubmitKey").text, Is.EqualTo("A"), "Refresh a visible binding without moving focus.");
                InputSystem.RemoveDevice(pad);
                yield return Settle();
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("TerminalRoot").ClassListContains("terminal-root--gamepad"), Is.False);
                _terminalObject.GetComponent<TerminalPlayerInputController>().enabled = false;
                yield return Settle();
                Assert.That(root.Q("ActionPadHints"), Is.Null);
            }
            finally
            {
                if (pad.added)
                {
                    InputSystem.RemoveDevice(pad);
                }
            }
        }

        [UnityTest]
        public IEnumerator GamepadNavigationKeepsFocusWithOnlyTheCloseChordOrNoPrompts()
        {
            Gamepad pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                yield return SpawnTerminalWithPlayerInput(shipped: true);
                InputActionMap map = _terminalObject.GetComponent<PlayerInput>().currentActionMap;
                _terminal.SetState(TerminalState.OpenFull);
                yield return Settle();
                yield return PressGamepadButton(pad, GamepadButton.RightShoulder);
                VisualElement root = _terminal._uiDocument.rootVisualElement.Q("TerminalRoot");
                VisualElement hints = root.Q("ActionPadHints");
                Assert.That(hints, Is.Not.Null);
                foreach (string action in new[] { "Submit", "Cancel", "EditValues", "PreviousTab", "NextTab" })
                {
                    map.FindAction(action, true).Disable();
                }

                yield return Settle();
                Assert.That(hints.Q("PadSubmit").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(hints.Q("PadChord").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "The close chord still needs its parent.");

                InputAction toggle = map.FindAction("ToggleSmall", true);
                toggle.Disable();
                yield return MoveDown(pad, shipped: true);
                Assert.That(map.FindAction("Navigate", true).enabled, Is.True);
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.ClassListContains("terminal-root--gamepad"), Is.True, "The focused card can still draw its outline.");

                toggle.Enable();
                yield return Settle();
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                InputSystem.RemoveDevice(pad);
                yield return Settle();
                Assert.That(root.ClassListContains("terminal-root--gamepad"), Is.False);
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                if (pad.added)
                {
                    InputSystem.RemoveDevice(pad);
                }
            }
        }

        internal IEnumerator DrivePad(Action advanceHold)
        {
            bool shipped = advanceHold != null;
            Gamepad gamepad = InputSystem.AddDevice<Gamepad>();
            CommandRegistrationHandle handle = default;
            int healRuns = 0;
            int healedAmount = 0;
            bool healedFull = false;
            int focusExits = 0;
            VisualElement root = null;
            _padPresses = 0;

            void CountExit(FocusOutEvent evt)
            {
                if (evt.relatedTarget is not VisualElement next || !root.Contains(next))
                {
                    ++focusExits;
                }
            }

            try
            {
                yield return SpawnTerminalWithPlayerInput(shipped);
                Terminal.Shell.AddCommand(
                    CommandBuilder
                        .Create("heal")
                        .Help("Heals the active target.")
                        .Group("Cheats")
                        .Arg<int>("amount", arg =>
                        {
                            return arg.Required().Range(1, 500).Default(25).Describe("Hit points.");
                        })
                        .Arg<bool>("full", arg =>
                        {
                            return arg.BoolChoices().Default(false).Describe("Restore to maximum.");
                        })
                        .Handler(
                            (_, args) =>
                            {
                                ++healRuns;
                                healedAmount = args.Get<int>("amount");
                                healedFull = args.Get<bool>("full");
                            }
                        ),
                    out handle
                );

                if (shipped)
                {
                    _padPresses += 2;
                    InputSystem.QueueStateEvent(gamepad, new GamepadState(GamepadButton.Select, GamepadButton.Start));
                    yield return Settle();
                    Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed), "A brief chord must not toggle.");
                    advanceHold();
                    yield return Settle();
                    InputSystem.QueueStateEvent(gamepad, default(GamepadState));
                    yield return Settle();
                    Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenSmall), "Hold View + Menu once.");
                }
                else
                {
                    yield return PressGamepadButton(gamepad, GamepadButton.Start);
                    Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenFull), "Pad opens the terminal.");
                }

                root = _terminal._uiDocument.rootVisualElement;
                root.RegisterCallback<FocusOutEvent>(CountExit, TrickleDown.TrickleDown);
                AssertVisibleFocus(root, "Focus is visible after open.");

                // Switch to Actions tab with NextTab (RightShoulder / RB).
                yield return PressGamepadButton(gamepad, GamepadButton.RightShoulder);
                VisualElement actionsView = root.Q("TerminalActionsView");
                Assert.That(actionsView != null && actionsView.resolvedStyle.display == DisplayStyle.Flex, "RB switches to the Actions tab.");
                AssertVisibleFocus(root, "Focus stays visible on tab switch.");
                VisualElement hints = root.Q("ActionPadHints");
                Assert.That(hints, Is.Not.Null);
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(hints.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(hints.Q<Label>("PadSubmitKey").text, Is.EqualTo("A"));
                Assert.That(hints.Q<Label>("PadSubmitAction").text, Is.EqualTo("Select"));
                Assert.That(hints.Q<Label>("PadCancelKey").text, Is.EqualTo("B"));
                Assert.That(hints.Q<Label>("PadEditKey").text, Is.EqualTo("Y"));
                Assert.That(hints.Q<Label>("PadPreviousKey").text, Is.EqualTo("LB"));
                Assert.That(hints.Q<Label>("PadNextKey").text, Is.EqualTo("RB"));
                Assert.That(hints.Q("PadChord").resolvedStyle.display, Is.EqualTo(shipped ? DisplayStyle.Flex : DisplayStyle.None));

                // Walk groups with D-pad down until Cheats is focused, then Submit.
                Button cheatsGroup = actionsView.Q<Button>("ActionGroup-Cheats");
                Assert.That(cheatsGroup != null, "Cheats group button exists.");
                for (int step = 0; step < 32 && root.panel.focusController.focusedElement != cheatsGroup; ++step)
                {
                    yield return MoveDown(gamepad, shipped);
                    AssertVisibleFocus(root, "Focus is never lost while navigating groups.");
                }

                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(cheatsGroup), "Pad reaches the Cheats group.");
                yield return PressGamepadButton(gamepad, GamepadButton.South);

                VisualElement healCard = actionsView.Q("ActionCard-heal");
                Assert.That(healCard != null, "Selecting Cheats shows the heal card.");
                AssertVisibleFocus(root, "Focus stays visible when a group opens.");

                // Jump into the card's fields with EditValues (North / Y).
                yield return PressGamepadButton(gamepad, GamepadButton.North);
                AssertVisibleFocus(root, "Focus enters card fields on Y.");
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(healCard.Q<SliderInt>("ActionSlider-amount")), "Edit Values enters the amount control.");

                // Navigate to the bool switch and toggle it with Submit (South / A).
                Toggle fullToggle = healCard.Q<Toggle>("ActionField-full");
                Assert.That(fullToggle != null, "The bool argument renders as a Toggle.");
                yield return MoveDown(gamepad, shipped);
                AssertVisibleFocus(root, "Focus stays visible across fields.");
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(fullToggle), "Pad reaches the full toggle.");
                yield return PressGamepadButton(gamepad, GamepadButton.South);
                Assert.That(fullToggle.value, Is.True, "Submit toggles the bool switch.");
                AssertVisibleFocus(root, "The changed switch stays visible.");
                Assert.That(hints.Q<Label>("PadSubmitAction").text, Is.EqualTo("Toggle"));

                // Navigate to the Run button and press Submit (South / A).
                Button runButton = healCard.Q<Button>("ActionRunButton");
                yield return MoveDown(gamepad, shipped);
                AssertVisibleFocus(root, "Focus stays visible moving to Run.");
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(runButton), "Pad reaches the Run button.");
                Assert.That(hints.Q<Label>("PadSubmitAction").text, Is.EqualTo("Run"));
                yield return PressGamepadButton(gamepad, GamepadButton.South);

                TestContext.WriteLine($"T7 shipped={shipped} pressesThroughRun={_padPresses} focusExitsAfterOpen={focusExits}");
                AssertVisibleFocus(root, "Focus stays visible after Run adds the Recent group.");
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(runButton));
                Assert.That(healRuns, Is.EqualTo(1), "Pad Run executes heal.");
                Assert.That(healedAmount, Is.EqualTo(25));
                Assert.That(healedFull, Is.True);

                // Close with pad Cancel (East / B).
                yield return PressGamepadButton(gamepad, GamepadButton.East);
                Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed), "Pad Cancel closes the terminal from Actions.");
            }
            finally
            {
                root?.UnregisterCallback<FocusOutEvent>(CountExit, TrickleDown.TrickleDown);
                handle?.Dispose();
                InputSystem.RemoveDevice(gamepad);
            }
        }

        private IEnumerator SpawnTerminalWithPlayerInput(bool shipped)
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("ActionsGamepadTerminal");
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

            if (shipped)
            {
                _asset = Object.Instantiate(LoadAsset<InputActionAsset>("Runtime/CommandTerminal/Input/DxTerminal.inputactions"));
            }
            else
            {
                _asset = ScriptableObject.CreateInstance<InputActionAsset>();
                InputActionMap map = new("Console");
                map.AddAction("ToggleFull", InputActionType.Button, "<Gamepad>/start");
                map.AddAction("Navigate", InputActionType.Value, "<Gamepad>/leftStick").expectedControlType = "Vector2";
                map.AddAction("Submit", InputActionType.Button, "<Gamepad>/buttonSouth");
                map.AddAction("Cancel", InputActionType.Button, "<Gamepad>/buttonEast");
                map.AddAction("NextTab", InputActionType.Button, "<Gamepad>/rightShoulder");
                map.AddAction("PreviousTab", InputActionType.Button, "<Gamepad>/leftShoulder");
                map.AddAction("EditValues", InputActionType.Button, "<Gamepad>/buttonNorth");
                _asset.AddActionMap(map);
            }

            PlayerInput playerInput = _terminalObject.AddComponent<PlayerInput>();
            playerInput.actions = _asset;
            playerInput.defaultActionMap = shipped ? "DxTerminal" : "Console";
            playerInput.notificationBehavior = PlayerNotifications.InvokeCSharpEvents;
            _terminalObject.AddComponent<TerminalPlayerInputController>();
            _terminalObject.SetActive(true);
            yield return Settle();
#else
            Assert.Ignore("Actions gamepad coverage runs in the editor Play Mode suite.");
            yield break;
#endif
        }

        private IEnumerator PressGamepadButton(Gamepad gamepad, GamepadButton button)
        {
            ++_padPresses;
            InputSystem.QueueStateEvent(gamepad, new GamepadState(button));
            yield return Settle();
            InputSystem.QueueStateEvent(gamepad, default(GamepadState));
            yield return Settle();
        }

        private IEnumerator MoveDown(Gamepad gamepad, bool shipped)
        {
            if (shipped)
            {
                yield return PressGamepadButton(gamepad, GamepadButton.DpadDown);
                yield break;
            }
            ++_padPresses;
            InputSystem.QueueStateEvent(gamepad, new GamepadState { leftStick = Vector2.down });
            yield return Settle();
            InputSystem.QueueStateEvent(gamepad, default(GamepadState));
            yield return Settle();
        }
#endif

        private IEnumerator SpawnTerminal(bool open, string themePack = "Packs/Themes/Medium.asset")
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.themeStyleSheet = LoadAsset<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _terminalObject = new GameObject("ActionsTerminal");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal.easeOutTime = 0f;
            _terminal.easeInTime = 0f;
            _terminal._themePack = LoadAsset<TerminalThemePack>(themePack);
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            _terminalObject.SetActive(true);
            yield return Settle();
            if (open)
            {
                _terminal.SetState(TerminalState.OpenFull);
                yield return WaitForOpen();
            }
#else
            Assert.Ignore("Actions UI coverage runs in the editor Play Mode suite.");
            yield break;
#endif
        }

        private IEnumerator WaitForOpen()
        {
            int budget = FrameBudget;
            while (0 < budget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null);
            Assert.That(_terminal._commandInput.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
        }

        private IEnumerator Settle()
        {
            for (int frame = 0; frame < SettleFrames; ++frame)
            {
                yield return null;
            }
        }
    }
}
