namespace WallstopStudios.DxCommandTerminal.Tests.Runtime.Allocation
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
    using Unity.Profiling;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
#if UNITY_EDITOR
    using UnityEditor;
#endif

    /*
        Zero-allocation pins for the TerminalUI-level sync paths of the
        #108/#111 campaign: the per-keystroke hint sweep, the legacy Tab
        cycle, and the steady refresh passes. The UITK ChangeEvent a field
        write allocates is Unity-owned and deliberately unpinned, and the
        provider Tab cycle deliberately materializes the new input line
        (pinned as a documented cost); everything else here claims zero.
        Companion timing evidence lives in
        TerminalUIStandardOperationsBenchmarkTests.
    */
    public sealed class TerminalUIAllocationTests
    {
        private const int CommandCount = 32;
        private const int IdleFrameCount = 300;
        private const string HighlightInput = "bench-highlight 123 \"allocation samples\"";
        private const int LogCapacity = 16;
        private const int ProviderCandidateCount = 32;

        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";
        private const string SelectiveToken = "bench-cmd-00";
        private const string ProviderCommandName = "bench-complete";

        /*
            Temporary #390 attribution markers: a recorded edit is two
            managed halves, the field write and the refresh pass, and the
            spike must name its half before the runtime markers can name
            the method.
         */
        private static readonly ProfilerMarker FieldWriteMarker = new(ProfilerCategory.Scripts, "Dx390.Edit.FieldWrite");
        private static readonly ProfilerMarker RefreshPassMarker = new(ProfilerCategory.Scripts, "Dx390.Edit.RefreshPass");

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;

        private static void HandleNoop(CommandArg[] arguments) { }

        private static T LoadAsset<T>(string relativePath)
            where T : UnityEngine.Object
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
            Assert.That(asset != null, $"Expected the test asset at {PackageRoot}/{relativePath}");
            return asset;
        }

        private static void LogEditAttribution(string lane, List<(long Bytes, string Path)>[] windowEvents, int editCount)
        {
            for (int index = 0; index < windowEvents.Length; ++index)
            {
                List<(long Bytes, string Path)> events = windowEvents[index];
                if (events == null || events.Count == 0)
                {
                    continue;
                }

                string subject = index < editCount ? $"edit {index}" : "label copy";
                long bytes = 0;
                for (int eventIndex = 0; eventIndex < events.Count; ++eventIndex)
                {
                    bytes += events[eventIndex].Bytes;
                }

                TestContext.Out.WriteLine($"T11 {lane} {subject} attribution: {events.Count} events, {bytes} B: {DescribeAllocationEvents(events)}");
            }
        }

        private static string DescribeAllocationEvents(List<(long Bytes, string Path)> events)
        {
            string[] descriptions = new string[events.Count];
            for (int index = 0; index < events.Count; ++index)
            {
                descriptions[index] = $"{events[index].Bytes} B via [{events[index].Path}]";
            }

            return string.Join("; ", descriptions);
        }

        [TearDown]
        public void TearDown()
        {
            if (_terminalObject != null)
            {
                UnityEngine.Object.Destroy(_terminalObject);
            }

            if (_panelSettings != null)
            {
                UnityEngine.Object.Destroy(_panelSettings);
            }

            Terminal.Shell?.ClearCustomCommands();
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator HighlightedInputStaysWithinEditAndIdleAllocationBudget()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            RegisterTier();
            CommandBuilder command = CommandBuilder
                .Create("bench-highlight")
                .Arg<int>("number", spec =>
                {
                    return spec.Required();
                })
                .Arg<string>("text", spec =>
                {
                    return spec.Required();
                })
                .Handler((context, arguments) => { });
            Assert.That(Terminal.Shell.AddCommand(command, out _), Is.True);

            TextField field = _terminal._commandInput;
            int editCount = HighlightInput.Length;
            Assert.That(editCount, Is.EqualTo(40));
            string[] edits = new string[editCount];
            for (int index = 0; index < editCount; ++index)
            {
                edits[index] = HighlightInput.Substring(0, index + 1);
            }

            string nextEdit = string.Empty;
            Action refresh = _terminal.RefreshUI;
            Action applyEdit = () =>
            {
                using (FieldWriteMarker.Auto())
                {
                    field.value = nextEdit;
                }

                using (RefreshPassMarker.Auto())
                {
                    refresh();
                }
            };

            CommandInputHighlight highlight = _terminal._commandInputHighlight;
            Assert.That(highlight, Is.Not.Null);
            Label label = field.Q<Label>("CommandInputHighlight");
            IEnumerator WarmEdits()
            {
                for (int pass = 0; pass < AllocationAssertions.DefaultWarmupIterations; ++pass)
                {
                    field.value = string.Empty;
                    foreach (string edit in edits)
                    {
                        nextEdit = edit;
                        applyEdit();
                    }

                    yield return null;
                    refresh();
                }

                field.value = string.Empty;
                refresh();
            }

            int unityLabelCopies = 0;
            IEnumerator RecordEdits((long Bytes, int Events)[] samples, List<(long Bytes, string Path)>[] windowEvents, bool withHighlight)
            {
                yield return WarmEdits();
                // Complete hint hierarchy changes from the warm-up before starting this trace.
                yield return null;
                int sampleCount = editCount + (withHighlight ? 1 : 0);
                using ProfilerAllocationTrace trace = new ProfilerAllocationTrace(sampleCount);
                yield return trace.WaitUntilReady();
                foreach (string edit in edits)
                {
                    nextEdit = edit;
                    string previous = label.text;
                    trace.Record(applyEdit);
                    Assert.That(field.value, Is.EqualTo(edit), "The terminal must retain each edit after refresh");
                    if (withHighlight)
                    {
                        Assert.That(label.text, Is.Not.EqualTo(previous), "Each edit must update the renderer");
                    }
                }

                if (withHighlight)
                {
                    // Unity 2022 adds a zero-width space by copying the string passed to the label.
                    INotifyValueChanged<string> display = label;
                    string renderedText = display.value;
                    display.SetValueWithoutNotify(string.Empty);
                    trace.Record(() =>
                    {
                        display.SetValueWithoutNotify(renderedText);
                    });
                }

                yield return trace.WaitForSamples(sampleCount);
                for (int index = 0; index < editCount; ++index)
                {
                    samples[index] = trace.Samples[index];
                    windowEvents[index] = new List<(long Bytes, string Path)>(trace.WindowEvents[index]);
                }

                if (withHighlight)
                {
                    unityLabelCopies = trace.Samples[editCount].Events;
                    windowEvents[editCount] = new List<(long Bytes, string Path)>(trace.WindowEvents[editCount]);
                }
            }

            (long Bytes, int Events)[] baseline = new (long, int)[editCount];
            (long Bytes, int Events)[] rendered = new (long, int)[editCount];
            List<(long Bytes, string Path)>[] baselineEvents = new List<(long Bytes, string Path)>[editCount];
            List<(long Bytes, string Path)>[] renderedEvents = new List<(long Bytes, string Path)>[editCount + 1];
            _terminal._commandInputHighlight = null;
            try
            {
                yield return RecordEdits(baseline, baselineEvents, withHighlight: false);
            }
            finally
            {
                _terminal._commandInputHighlight = highlight;
            }

            yield return RecordEdits(rendered, renderedEvents, withHighlight: true);

            long[] controlBytes = new long[editCount];
            long[] editBytes = new long[editCount];
            int[] extraEvents = new int[editCount];
            for (int index = 0; index < editCount; ++index)
            {
                controlBytes[index] = baseline[index].Bytes;
                editBytes[index] = rendered[index].Bytes;
                extraEvents[index] = rendered[index].Events - baseline[index].Events;
            }

            TestContext.Out.WriteLine($"T11 control edit bytes: {string.Join(",", controlBytes)}");
            TestContext.Out.WriteLine($"T11 input edit bytes: {string.Join(",", editBytes)}");
            TestContext.Out.WriteLine($"T11 extra events: {string.Join(",", extraEvents)}");
            TestContext.Out.WriteLine($"T11 Unity label copy events: {unityLabelCopies}");
            LogEditAttribution("control", baselineEvents, editCount);
            LogEditAttribution("input", renderedEvents, editCount);
            Assert.That(unityLabelCopies, Is.InRange(0, 1), "The engine label may make one display copy");
#if UNITY_6000_0_OR_NEWER
            Assert.That(unityLabelCopies, Is.Zero, "The pinned T11 baseline allows one total allocation above master");
#endif
            Assert.That(extraEvents, Is.All.LessThanOrEqualTo(1 + unityLabelCopies), "One rendered-text allocation per edit, plus the calibrated engine copy");

            AllocationAssertions.EnsureInstrumentValidated();
            long[] idleBytes = new long[IdleFrameCount];
            for (int index = 0; index < IdleFrameCount; ++index)
            {
                yield return null;
                AllocationMeasurement measurement = AllocationProbe.Measure(refresh);
                Assert.That(measurement.IsZeroAllocation, Is.True, $"Idle refresh {index} must allocate zero bytes: {measurement.Describe()}");
                // An event-free window is zero even when Mono cannot supply a thread byte count.
                idleBytes[index] = 0;
            }

            TestContext.Out.WriteLine($"T11 idle refresh bytes: {string.Join(",", idleBytes)}");
        }
#endif

        [UnityTest]
        public IEnumerator CommandInputHighlightsEachDisplayedValue()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            TextField field = _terminal._commandInput;
            Label highlight = field.Q<Label>("CommandInputHighlight");
            Assert.That(highlight, Is.Not.Null, "The command field needs a syntax label");
            Assert.That(highlight.pickingMode, Is.EqualTo(PickingMode.Ignore));

#if UNITY_2022_2_OR_NEWER
            Assert.That(highlight.parseEscapeSequences, Is.False);
#endif
#if UNITY_6000_0_OR_NEWER
            Assert.That(highlight.style.unityTextGenerator.value, Is.EqualTo(TextGeneratorType.Standard));
#endif
            field.value = "unknown-highlight";
            _terminal.RefreshUI();
            Assert.That(highlight.text, Does.Contain("unknown-highlight").And.Contain("<color="));
            Assert.That(DefaultTerminalInput.Instance.CommandText, Is.EqualTo("unknown-highlight"));
            yield return null;
            _terminal.RefreshUI();
            Assert.That(field.value, Is.EqualTo("unknown-highlight"));

            field.value = "help";
            _terminal.RefreshUI();
            Assert.That(highlight.text, Does.Contain("help").And.Not.Contain("unknown-highlight"));

            field.value = "help </noparse><b>";
            _terminal.RefreshUI();
            Assert.That(highlight.text, Does.Contain("<noparse><</noparse>/noparse<noparse>></noparse>"));
            Assert.That(field.value, Is.EqualTo("help </noparse><b>"));

            const string literal = @"help a\nb";
            field.value = literal;
            _terminal.RefreshUI();
            Assert.That(highlight.text, Does.Contain(@"a\nb"));
            Assert.That(field.value, Is.EqualTo(literal));

            field.value = string.Empty;
            _terminal.RefreshUI();
            Assert.That(highlight.text, Is.Empty);
        }

        [UnityTest]
        public IEnumerator CommandInputUpdatesWhenShellChangesWithoutAnEdit()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            TextField field = _terminal._commandInput;
            Label highlight = field.Q<Label>("CommandInputHighlight");
            const string input = "live-highlight $highlight-value";
            field.value = input;
            _terminal.RefreshUI();
            string unknown = highlight.text;

            CommandShell shell = Terminal.Shell;
            Assert.That(shell.AddCommand(CommandBuilder.Create("live-highlight").Arg<int>("value").Handler((_, _) => { }), out _), Is.True);
            _terminal.RefreshUI();
            string missing = highlight.text;
            Assert.That(missing, Is.Not.EqualTo(unknown));
            Assert.That(missing, Does.Not.Contain("<i>"));

            Assert.That(shell.SetVariable("highlight-value", "7"), Is.True);
            _terminal.RefreshUI();
            string valid = highlight.text;
            Assert.That(valid, Does.Contain("<i>highlight-value</i>"));
            Assert.That(shell.SetVariable("highlight-value", "7"), Is.True);
            _terminal.RefreshUI();
            Assert.That(highlight.text, Is.SameAs(valid));

            Assert.That(shell.ClearVariable("highlight-value"), Is.True);
            _terminal.RefreshUI();
            Assert.That(highlight.text, Is.EqualTo(missing));
            Assert.That(field.value, Is.EqualTo(input));

            field.value = "live-highlight 7FOO";
            _terminal.RefreshUI();
            string invalid = highlight.text;
            Assert.That(CommandArg.IgnoredValuesForCleanedTypes.Add("foo"), Is.True);
            try
            {
                _terminal.RefreshUI();
                Assert.That(highlight.text, Is.Not.EqualTo(invalid));
            }
            finally
            {
                CommandArg.IgnoredValuesForCleanedTypes.Remove("foo");
            }

            _terminal.RefreshUI();
            Assert.That(highlight.text, Is.EqualTo(invalid));
        }

        [UnityTest]
        public IEnumerator PerKeystrokeHintSweepIsAllocationFree()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            RegisterTier();

            _terminal._commandInput.value = SelectiveToken;
            yield return null;

            AllocationAssertions.AssertZeroAllocations("per-keystroke hint sweep (Always mode)", () =>
            {
                _terminal.ResetAutoComplete();
            });
            Assert.AreEqual(CommandCount, _terminal._lastCompletionBuffer.Count, "Sanity: the sweep must keep every prefix match as a hint");
        }

        [UnityTest]
        public IEnumerator TabLegacyCycleIsAllocationFree()
        {
            yield return SpawnTerminal(HintDisplayMode.AutoCompleteOnly);
            RegisterTier();

            _terminal._commandInput.value = SelectiveToken;
            yield return null;

            AllocationAssertions.AssertZeroAllocations("legacy Tab completion cycle", () =>
            {
                _terminal.CompleteCommand(true);
            });
            Assert.AreEqual(CommandCount, _terminal._lastCompletionBuffer.Count, "Sanity: the cycle must keep the completion buffer populated");
        }

        [UnityTest]
        public IEnumerator TabProviderCycleMaterializesInsertionStrings()
        {
            yield return SpawnTerminal(HintDisplayMode.AutoCompleteOnly);
            RegisterTier();
            RegisterProviderCommand();

            string input = $"{ProviderCommandName} candidate-00";
            _terminal._commandInput.value = input;
            yield return null;

            /*
                Documented, not pinned to zero: each accepted cycle rebuilds
                the input line (Remove + Insert) and quotes multi-word
                tokens; the strings ARE the feature's output.
             */
            AllocationAssertions.AssertDetectsAllocation("provider Tab completion cycle (inserted line strings)", () =>
            {
                _terminal.CompleteCommand(true);
            });
            Assert.That(_terminal._commandInput.value.StartsWith(ProviderCommandName, StringComparison.Ordinal), "Sanity: the provider cycle must apply token completions");
        }

        [UnityTest]
        public IEnumerator SteadyRefreshPassWhileOpenIsAllocationFree()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            RegisterTier();

            for (int i = 0; i < LogCapacity; ++i)
            {
                Terminal.Buffer.HandleLog($"bench log {i / 2}", string.Empty, TerminalLogType.Message);
            }

            _terminal._commandInput.value = SelectiveToken;
            yield return null;
            yield return null;

            AllocationAssertions.AssertZeroAllocations("steady-state refresh pass while open", () =>
            {
                _terminal.RefreshUI();
            });
            _terminal.SetLogFilter("bench", false);
            Button warnings = _terminal._uiDocument.rootVisualElement.Q<Button>("LogWarnings");
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = warnings;
                warnings.SendEvent(evt);
            }
            yield return null;
            yield return null;
            AllocationAssertions.AssertZeroAllocations("steady-state refresh with search and severity filters", () =>
            {
                _terminal.RefreshUI();
            });
            Button collapse = _terminal._uiDocument.rootVisualElement.Q<Button>("LogCollapse");
            using (NavigationSubmitEvent evt = NavigationSubmitEvent.GetPooled())
            {
                evt.target = collapse;
                collapse.SendEvent(evt);
            }
            _terminal.RefreshUI();
            ScrollView logs = _terminal._uiDocument.rootVisualElement.Q<ScrollView>("LogScrollView");
            Assert.That(logs.contentContainer.childCount, Is.EqualTo(LogCapacity / 2), "The allocation pin must exercise collapsed rows");
            AllocationAssertions.AssertZeroAllocations("steady-state refresh with collapse, search, and severity filters", () =>
            {
                _terminal.RefreshUI();
            });
        }

        [UnityTest]
        public IEnumerator SteadyRefreshPassWhileClosedIsAllocationFree()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            RegisterTier();
            _terminal._commandInput.value = SelectiveToken;
            yield return null;

            _terminal.Close();
            int frameBudget = 600;
            while (0 < frameBudget-- && !_terminal.IsClosed)
            {
                yield return null;
            }

            Assert.IsTrue(_terminal.IsClosed, "Sanity: the terminal must settle closed before the pin");
            AllocationAssertions.AssertZeroAllocations("steady-state refresh pass while closed (the pass the idle gate skips)", () =>
            {
                _terminal.RefreshUI();
            });
        }

        [UnityTest]
        public IEnumerator IgnoredTypedLogCallsAreAllocationFree()
        {
            yield return SpawnTerminal(HintDisplayMode.Always);
            TerminalSession.Current.Apply(
                new TerminalSession.Config(LogCapacity, 16, new[] { TerminalLogType.Warning }, null, false, TerminalStackTraceMode.Disabled),
                force: false
            );

            AllocationAssertions.AssertZeroAllocations("ignored Terminal.Log(type, message)", () =>
            {
                Terminal.Log(TerminalLogType.Warning, "ignored");
            });
            AllocationAssertions.AssertZeroAllocations("ignored Terminal.Log<T0>(type, format, arg0)", () =>
            {
                Terminal.Log(TerminalLogType.Warning, "value={0}", 42);
            });
            AllocationAssertions.AssertZeroAllocations("ignored Terminal.Log<T0, T1>(type, format, arg0, arg1)", () =>
            {
                Terminal.Log(TerminalLogType.Warning, "{0}:{1}", 42, 3.5f);
            });
            AllocationAssertions.AssertZeroAllocations("ignored Terminal.Log<T0, T1, T2>(type, format, arg0, arg1, arg2)", () =>
            {
                Terminal.Log(TerminalLogType.Warning, "{0}:{1}:{2}", 42, 3.5f, true);
            });
        }

        private IEnumerator SpawnTerminal(HintDisplayMode hintMode)
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalUIAllocation");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal.hintDisplayMode = hintMode;
            _terminal._logBufferSize = LogCapacity;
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
#else
            Assert.Ignore("TerminalUI allocation pins run in the editor Play Mode suite.");
            yield break;
#endif

            _terminal.SetState(TerminalState.OpenFull);
            yield return null;

            int frameBudget = 600;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The terminal input field should exist after the terminal opens");
        }

        private void RegisterTier()
        {
            for (int i = 0; i < CommandCount; ++i)
            {
                Terminal.Shell.AddCommand($"bench-cmd-{i:D4}", HandleNoop, 1);
            }
        }

        private void RegisterProviderCommand()
        {
            List<string> candidates = new List<string>(ProviderCandidateCount);
            for (int i = 0; i < ProviderCandidateCount; ++i)
            {
                candidates.Add($"candidate-{i:D4}");
            }

            CommandBuilder builder = CommandBuilder
                .Create(ProviderCommandName)
                .Arg<string>("candidate", spec =>
                {
                    return spec.Required()
                        .Choices(
                            context =>
                            {
                                return candidates;
                            },
                            value =>
                            {
                                return value;
                            }
                        );
                })
                .Handler((context, arguments) => { });
            Assert.IsTrue(Terminal.Shell.AddCommand(builder, out _), "The provider command should register");
        }
    }
}
