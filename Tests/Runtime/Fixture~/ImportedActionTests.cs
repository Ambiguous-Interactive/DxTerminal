#if UNITY_6000_0_OR_NEWER && UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using Backend;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    public sealed partial class TerminalActionsTests
    {
        private static VisualElement SampleCard(VisualElement root, string path, int fields)
        {
            VisualElement card = root.Q($"ActionCard-{path}");
            Assert.That(card, Is.Not.Null, path);
            Assert.That(card.Q<Button>("ActionRunButton"), Is.Not.Null, path);
            Assert.That(card.Q<Label>("ActionUnavailableReason"), Is.Null, path);
            Assert.That(card.Query(className: "terminal-actions-field").ToList().Count, Is.EqualTo(fields), path);
            return card;
        }

        private static T SampleControl<T>(VisualElement card, string control)
            where T : VisualElement
        {
            T element = card.Q<T>(control);
            Assert.That(element, Is.Not.Null, $"{card.name} {control}");
            return element;
        }

        private static void VerifySampleControls(VisualElement root)
        {
            foreach (string path in new[] { "game", "inventory", "inventory list", "scene-info", "scene-reload", "find-missing-scripts", "ping" })
            {
                Assert.That(SampleCard(root, path, 0).Q<Button>("ActionRunButton").enabledSelf, Is.True, path);
            }

            Assert.That(root.Q("ActionCard-game time"), Is.Null, "game time requires a subcommand.");
            foreach (string path in new[] { "list-components", "object-info", "object-position" })
            {
                VisualElement card = SampleCard(root, path, 1);
                SampleControl<TextField>(card, "ActionField-target");
                SampleControl<Button>(card, "ActionPick-target");
            }

            foreach (string path in new[] { "timescale", "game time scale" })
            {
                VisualElement card = SampleCard(root, path, 1);
                SampleControl<TextField>(card, "ActionField-multiplier");
                SampleControl<Slider>(card, "ActionSlider-multiplier");
            }

            VisualElement add = SampleCard(root, "inventory add", 2);
            SampleControl<TextField>(add, "ActionField-item");
            SampleControl<TextField>(add, "ActionField-count");
            SampleControl<SliderInt>(add, "ActionSlider-count");
            SampleControl<Button>(SampleCard(root, "inventory remove", 1), "ActionField-item");
            VisualElement pickup = SampleCard(root, "pickup", 2);
            SampleControl<Button>(pickup, "ActionField-item");
            SampleControl<Button>(pickup, "ActionField-action-equip");
            SampleControl<SliderInt>(SampleCard(root, "game time set", 1), "ActionSlider-hour");
            SampleControl<Toggle>(SampleCard(root, "game pause", 1), "ActionField-on");
            SampleControl<Toggle>(SampleCard(root, "god", 1), "ActionField-enabled");
            SampleControl<Button>(SampleCard(root, "weather", 1), "ActionField-condition");
            SampleControl<Button>(SampleCard(root, "find-objects", 1), "ActionField-layer");
            SampleControl<Button>(SampleCard(root, "find-tagged", 1), "ActionField-tag");
            SampleControl<TextField>(SampleCard(root, "say", 1), "ActionField-message");
        }

        private static void VerifyHeal(string line)
        {
            LogItem[] logs = new LogItem[8];
            Assert.That(Terminal.Buffer.CopyTo(logs), Is.EqualTo(2));
            Assert.That(logs[0].type, Is.EqualTo(TerminalLogType.Input));
            Assert.That(logs[0].message, Is.EqualTo(line));
            Assert.That(logs[1].message, Is.EqualTo("Healed ally for 50 HP."));
            Assert.That(Terminal.History.Count, Is.EqualTo(1));
            Assert.That(Terminal.History.Previous(false), Is.EqualTo(line));
        }

        [UnityTest]
        public IEnumerator ImportedSampleCommandsExposeTheExpectedControls()
        {
            yield return SpawnTerminal(open: true);
            GameObject samples = new("Imported sample commands");
            samples.transform.SetParent(_terminalObject.transform);
            try
            {
                const string Assembly = ", WallstopStudios.DxCommandTerminal.Samples.TerminalCommands";
                string[] names =
                {
                    "AnnounceCommands",
                    "ArgumentKinds",
                    "ComponentCommands",
                    "GameTimeCommands",
                    "InventoryCommands",
                    "LifecycleCommands",
                    "ObjectFilterCommands",
                    "SceneCommands",
                    "SceneObjectCommands",
                    "SimpleCommands",
                };
                foreach (string name in names)
                {
                    Type type = Type.GetType("WallstopStudios.DxCommandTerminal.Samples." + name + Assembly, true);
                    samples.AddComponent(type);
                }

                VisualElement root = _terminal._uiDocument.rootVisualElement;
                Submit(root.Q<Button>("TerminalActionsTab"));
                yield return Settle();
                Submit(SampleControl<Button>(root, "ActionGroup-Commands"));
                yield return Settle();
                VerifySampleControls(root);

                const string Line = "heal 50 ally";
                VisualElement heal = SampleCard(root, "heal", 2);
                SliderInt slider = SampleControl<SliderInt>(heal, "ActionSlider-amount");
                Assert.That(slider.lowValue, Is.EqualTo(1));
                Assert.That(slider.highValue, Is.EqualTo(100));
                SampleControl<TextField>(heal, "ActionField-amount").value = "50";
                Submit(SampleControl<Button>(heal, "ActionField-target-ally"));
                yield return Settle();
                Terminal.Buffer.Clear();
                Terminal.History.Clear();
                Submit(heal.Q<Button>("ActionRunButton"));
                yield return Settle();
                VerifyHeal(Line);

                Submit(root.Q<Button>("TerminalLogTab"));
                yield return Settle();
                Terminal.Buffer.Clear();
                Terminal.History.Clear();
                _terminal._commandInput.value = Line;
                _terminal.EnterCommand();
                yield return Settle();
                VerifyHeal(Line);
            }
            finally
            {
                samples.SetActive(false);
            }
        }
    }
}
#endif
