#if UNITY_6000_0_OR_NEWER && UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Diagnostics;
    using Backend;
    using NUnit.Framework;
    using UnityEngine.Accessibility;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    public sealed partial class TerminalActionsTests
    {
        private static AccessibilityNode FindNode(ReaderHierarchy reader, string label)
        {
            AccessibilityNode found = null;
            foreach (AccessibilityNode node in reader.Hierarchy.rootNodes)
            {
                if (string.Equals(node.label, label, StringComparison.Ordinal))
                {
                    Assert.That(found, Is.Null, label);
                    found = node;
                }
            }
            Assert.That(found, Is.Not.Null, label);
            return found;
        }

        private static void MeasureRefresh(ReaderHierarchy reader, VisualElement root)
        {
            const int Samples = 120;
            long[] ticks = new long[Samples];
            reader.Refresh(root, Terminal.Buffer);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Samples; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                reader.Refresh(root, Terminal.Buffer);
                ticks[i] = Stopwatch.GetTimestamp() - start;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Array.Sort(ticks);
            double us = 1000000.0 / Stopwatch.Frequency;
            TestContext.WriteLine($"Reader tree only, {Samples} refreshes. Median {ticks[59] * us:F2} us, p95 {ticks[113] * us:F2} us, {bytes} bytes total.");
        }

        [UnityTest]
        public IEnumerator ScreenReaderTrialMapsVisibleControls()
        {
            yield return SpawnTerminal(open: true);
            VisualElement root = _terminal._uiDocument.rootVisualElement;
            AccessibilityHierarchy previous = AssistiveSupport.activeHierarchy;
            ReaderHierarchy reader = new();
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog("older", "stack", TerminalLogType.Error);
            Terminal.Buffer.HandleLog("newest", "private stack", TerminalLogType.Exception);
            Terminal.Log("ordinary line");
            yield return Settle();
            reader.Refresh(root, Terminal.Buffer);
            AccessibilityNode error = FindNode(reader, "Newest error");
            Assert.That(error.value, Is.EqualTo("newest"));
            Assert.That(error.role, Is.EqualTo(AccessibilityRole.StaticText));
            AccessibilityNode input = FindNode(reader, "Command input");
            Assert.That(input.frame.width, Is.Positive);
            Assert.That(input.frame.height, Is.Positive);
            Assert.That(reader.Activate(input), Is.True);
            TextField field = root.Q<TextField>("CommandInput");
            field.value = "help";
            reader.Refresh(root, Terminal.Buffer);
            Assert.That(FindNode(reader, "Command input"), Is.SameAs(input));
            Assert.That(input.value, Is.EqualTo("help"));
            field.value = string.Empty;
            Terminal.Buffer.Clear();
            reader.Refresh(root, Terminal.Buffer);
            Assert.That(reader.Hierarchy.rootNodes.Count, Is.EqualTo(1));

            int runs = 0;
            Terminal.Shell.AddCommand(
                CommandBuilder
                    .Create("trial-check")
                    .Group("Trial")
                    .Handler(
                        (_, _) =>
                        {
                            ++runs;
                        }
                    ),
                out CommandRegistrationHandle handle
            );
            int others = 0;
            Terminal.Shell.AddCommand(
                CommandBuilder
                    .Create("trial-other")
                    .Group("Trial")
                    .Handler(
                        (_, _) =>
                        {
                            ++others;
                        }
                    ),
                out CommandRegistrationHandle otherHandle
            );
            try
            {
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Submit(root.Q<Button>("ActionGroup-Trial"));
                yield return Settle();
                ScrollView scroll = root.Q<ScrollView>("ActionsCardsScroll");
                VisualElement otherCard = root.Q("ActionCard-trial-other");
                Button other = otherCard.Q<Button>("ActionRunButton");
                Button button = root.Q("ActionCard-trial-check").Q<Button>("ActionRunButton");
                // Force the two Run buttons a viewport apart even in a tall Game view.
                otherCard.style.marginTop = scroll.contentViewport.worldBound.height + 32f;
                yield return Settle();
                scroll.ScrollTo(other);
                yield return Settle();
                reader.Refresh(root, Terminal.Buffer);
                AccessibilityNode otherRun = FindNode(reader, "Run trial-other");
                Assert.That(otherRun.frame.height, Is.Positive);
                scroll.ScrollTo(button);
                yield return Settle();
                Assert.That(reader.Activate(otherRun), Is.False, "A stale target scrolled out of view.");
                reader.Refresh(root, Terminal.Buffer);
                Assert.That(reader.Hierarchy.rootNodes, Has.No.Member(otherRun));
                Assert.That(others, Is.Zero);
                AccessibilityNode run = FindNode(reader, "Run trial-check");
                Assert.That(run.role, Is.EqualTo(AccessibilityRole.Button));
                Assert.That(run.frame.width, Is.Positive);
                button.SetEnabled(false);
                reader.Refresh(root, Terminal.Buffer);
                Assert.That(run.state, Is.EqualTo(AccessibilityState.Disabled));
                Assert.That(reader.Activate(run), Is.False);
                Assert.That(runs, Is.Zero);
                button.SetEnabled(true);
                reader.Refresh(root, Terminal.Buffer);
                Assert.That(reader.Activate(run), Is.True);
                yield return Settle();
                Assert.That(runs, Is.EqualTo(1));
                Submit(root.Q<Button>("TerminalLogTab"));
                yield return Settle();
                Assert.That(reader.Activate(run), Is.False, "The tab is hidden.");
                reader.Refresh(root, Terminal.Buffer);
                Assert.That(reader.Activate(run), Is.False);
                Assert.That(others, Is.Zero);
                Assert.That(runs, Is.EqualTo(1));
                Assert.That(AssistiveSupport.activeHierarchy, Is.SameAs(previous));
                MeasureRefresh(reader, root);
            }
            finally
            {
                otherHandle.Dispose();
                handle.Dispose();
            }
        }
    }
}
#endif
