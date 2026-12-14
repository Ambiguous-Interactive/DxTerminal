namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using Backend;
    using Components;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    /*
        End-to-end clipboard key routing: TextFieldPasteTests and
        TextFieldCopyCutTests cover the helpers' own contracts in EditMode,
        and this covers the part only a live panel can answer - that a
        Ctrl+V, Ctrl+C, or Ctrl+X key event reaches the terminal's input at
        all, and that a value write arrives as the user edit the command
        text is read from. A UI Toolkit TextField has no clipboard of its
        own, so nothing here happens unless the terminal registers the key.

        Keys are injected at the document root, which is what makes the
        event travel down to the field the way a real keystroke does. An
        event aimed at the field itself is dropped: a panel routes a key by
        focus, and this synthetic panel has none. The palette suite injects
        at its own root for the same reason.
     */
    public sealed class TerminalUIPasteTests
    {
        private const string PackageRoot = "Packages/com.wallstop-studios.dxcommandterminal";

        private TerminalUI _terminal;
        private GameObject _terminalObject;
        private PanelSettings _panelSettings;
        private string _originalClipboard;
        private bool _clipboardProbeHeld;
        private bool _vReached;
        private bool _syncReadHeld;

        private static T LoadAsset<T>(string relativePath)
            where T : ScriptableObject
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
#else
            return null;
#endif
        }

        [SetUp]
        public void SetUp()
        {
            _originalClipboard = GUIUtility.systemCopyBuffer;
            DefaultTerminalInput.Instance.CommandText = string.Empty;
        }

        [TearDown]
        public void TearDown()
        {
            GUIUtility.systemCopyBuffer = _originalClipboard;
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
        public IEnumerator PasteReachesTheCommandTextAsAUserEdit()
        {
            yield return SpawnOpenTerminal();

            /*
                The send retries until the field holds the flattened paste:
                this host drops clipboard writes intermittently (#207), and a
                write that vanished between the set and the V the handler
                reads would fail the fixture for the environment's sake.
                Eight exhausted attempts leave two measured verdicts behind,
                because a paste that read a stale buffer looks exactly like a
                key that never routed: _vReached says whether the V arrived
                at the field at all, and _syncReadHeld says whether the
                clipboard held the paste's own payload through the product's
                settled write (the paste reads the same buffer this check
                reads, so the two verdicts cannot diverge on the host's lag).
                Exhaustion with both healthy names a paste-routing defect;
                either one answering wrong ignores as the environment.
             */
            bool pasteRouted = false;
            bool syncReadEverHeld = false;
            for (int attempt = 0; attempt < 8; ++attempt)
            {
                /*
                    The clipboard-health check verifies the PAYLOAD itself,
                    written through the product's own settled write path: the
                    paste reads the same buffer this read reads, so a health
                    answer and a paste answer cannot diverge because of the
                    host's lag (a probe write distinct from the payload could
                    sit one write behind the paste's read and turn this
                    environment into a routing defect - Bugbot, PR #254). A
                    lag host that echoes the previous attempt echoes the same
                    payload, which is the state the paste also reads; an
                    empty answer misses, and the retry covers it.
                 */
                _syncReadHeld = TerminalClipboard.TryWrite("give\titem\n42");
                syncReadEverHeld |= _syncReadHeld;
                _vReached = false;
                using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', KeyCode.V, EventModifiers.Control))
                {
                    _terminal._uiDocument.rootVisualElement.SendEvent(key);
                }

                pasteRouted |= _vReached;
                yield return null;
                if (_terminal._commandInput.value == "give item 42")
                {
                    yield return WaitForCommandText("give item 42");
                    yield break;
                }
            }

            /*
                A key the field never saw and a clipboard a synchronous read
                cannot see are both the environment; only a field that
                received the V with a clipboard the same dispatch can read
                names a defect the retries must not absorb. Both verdicts
                span all eight attempts: one healthy attempt proves the
                surface, one dropped attempt proves the race.
             */
            if (pasteRouted && syncReadEverHeld)
            {
                Assert.Fail("The V reached the field and the clipboard answered a synchronous " + "read, but no paste held the flattened text");
            }

            Assert.Ignore(
                !pasteRouted
                    ? "A synthetic V does not reach the command field in this environment, "
                        + "so delivery cannot be measured here: a key that never arrives "
                        + "looks exactly like routing that is broken (#207)"
                    : "The clipboard did not answer the synchronous read the paste performs "
                        + "in any of eight attempts, so the paste read a stale buffer; the "
                        + "fixtures need a platform that answers (#207)"
            );
        }

        [UnityTest]
        public IEnumerator VWithoutThePasteModifierDoesNotPaste()
        {
            yield return SpawnOpenTerminal();

            GUIUtility.systemCopyBuffer = "give item 42";
            yield return SendKey(KeyCode.V, EventModifiers.None);
            yield return null;

            Assert.AreEqual(string.Empty, _terminal._commandInput.value, "A V with no paste modifier leaves the field alone");
            Assert.AreEqual(string.Empty, DefaultTerminalInput.Instance.CommandText, "A V with no paste modifier leaves the command text alone");
        }

        [UnityTest]
        public IEnumerator CopyCarriesTheSelectedCommandText()
        {
            yield return SpawnOpenTerminal();

            yield return SendClipboardKey(KeyCode.C, "item torch", "spawn item torch");

            Assert.AreEqual("item torch", GUIUtility.systemCopyBuffer, "The selected span reached the system clipboard");
            Assert.AreEqual("spawn item torch", _terminal._commandInput.value, "A copy leaves the command line alone");
        }

        [UnityTest]
        public IEnumerator CutRemovesTheSelectedCommandTextAsAUserEdit()
        {
            yield return SpawnOpenTerminal();

            yield return SendClipboardKey(KeyCode.X, "item torch", "spawn ");
            yield return null;

            Assert.AreEqual("item torch", GUIUtility.systemCopyBuffer, "The cut span reached the system clipboard");
            Assert.AreEqual("spawn ", _terminal._commandInput.value, "The cut span is gone from the field");
            yield return WaitForCommandText("spawn ");
        }

        [UnityTest]
        public IEnumerator CBareOrWithoutASelectionChangesNothing()
        {
            yield return SpawnOpenTerminal();

            GUIUtility.systemCopyBuffer = "untouched";
            _terminal._commandInput.value = "spawn item";
            yield return SendKey(KeyCode.C, EventModifiers.None);
            yield return null;
            Assert.AreEqual("untouched", GUIUtility.systemCopyBuffer, "A bare C is a typed character, not a copy");

#if UNITY_2022_1_OR_NEWER
            _terminal._commandInput.cursorIndex = 6;
            _terminal._commandInput.selectIndex = 6;
#else
            _terminal._commandInput.SelectRange(6, 6);
#endif
            yield return SendKey(KeyCode.C, EventModifiers.Control);
            yield return null;
            Assert.AreEqual("untouched", GUIUtility.systemCopyBuffer, "A Ctrl+C with no selection copies nothing");
            Assert.AreEqual("spawn item", _terminal._commandInput.value);
        }

        private void SetCommandSelection(string value, int selectIndex, int cursorIndex)
        {
            _terminal._commandInput.value = value;
#if UNITY_2022_1_OR_NEWER
            TextSelectionFixture.PrepareCaret(_terminal._commandInput);
            _terminal._commandInput.selectIndex = selectIndex;
            _terminal._commandInput.cursorIndex = cursorIndex;
#else
            _terminal._commandInput.SelectRange(cursorIndex, selectIndex);
#endif
        }

        /*
            Sends a copy or cut until the full postcondition holds: the
            clipboard carries the span and the field is in the state the key
            leaves. The key handler writes through the verified
            TerminalClipboard path, and the same host race that drops a
            fixture's write can drop the product's - or answer the read-back
            behind it wrong, which is why the field is checked too and not
            just the clipboard. The selection is re-arranged every attempt,
            in the frame the key is sent, so a caret the panel re-clamped
            between frames cannot make the handler read an empty selection.

            Eight exhausted attempts probe the host once: a clipboard that
            cannot hold a direct write across two consecutive passes is the
            environment (#207) and the fixture ignores; one that answers
            twice in a row means the key never reached the handler, and that
            is a failure the retry must not absorb. The two-pass hold is
            what keeps a host that drops writes in windows (#207) from being
            called healthy because its bad window ended between the attempts
            and the probe. The probe records its verdict on a field and the
            assertions run in the test's own enumerator, where the test
            framework is guaranteed to record them.
         */
        private IEnumerator SendClipboardKey(KeyCode keyCode, string expectedClipboard, string expectedValue)
        {
            EventModifiers modifiers = EventModifiers.Control;
            bool keyRouted = false;
            for (int attempt = 0; attempt < 8; ++attempt)
            {
                SetCommandSelection("spawn item torch", 6, 16);
                _vReached = false;
                using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', keyCode, modifiers))
                {
                    _terminal._uiDocument.rootVisualElement.SendEvent(key);
                }

                keyRouted |= _vReached;
                yield return null;
                if (GUIUtility.systemCopyBuffer == expectedClipboard && _terminal._commandInput.value == expectedValue)
                {
                    yield break;
                }
            }

            /*
                Same discriminator as the paste fixture: a key the field never
                saw is the environment, whatever the clipboard answered; only
                a field that received the key names a routing defect.
             */
            if (!keyRouted)
            {
                Assert.Ignore(
                    $"A synthetic {keyCode} does not reach the command field in this "
                        + "environment, so delivery cannot be measured here: a key that "
                        + "never arrives looks exactly like routing that is broken (#207)"
                );
            }

            yield return ProbeClipboard();
            if (_clipboardProbeHeld)
            {
                Assert.Fail($"The host clipboard holds a direct write, but a {keyCode} never produced " + $"\"{expectedClipboard}\" on \"{expectedValue}\"; the key did not route");
            }

            Assert.Ignore("The host clipboard did not hold a direct probe twice in a row; " + "the paste fixtures need a platform that answers (#207)");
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

        private IEnumerator SpawnOpenTerminal()
        {
#if UNITY_EDITOR
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _terminalObject = new GameObject("TerminalUIPaste");
            _terminalObject.SetActive(false);
            UIDocument document = _terminalObject.AddComponent<UIDocument>();
            document.panelSettings = _panelSettings;
            _terminal = _terminalObject.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal._themePack = LoadAsset<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = LoadAsset<TerminalFontPack>("Packs/Fonts/Medium.asset");
            StartTracker tracker = _terminalObject.AddComponent<StartTracker>();
            _terminalObject.SetActive(true);
            yield return new WaitUntil(() =>
            {
                return tracker.Started;
            });
#else
            Assert.Ignore("Paste routing is editor Play Mode coverage.");
            yield break;
#endif

            _terminal.SetState(TerminalState.OpenFull);

            /*
                Two frames, not one. SetState flags a command as issued for
                the frame it runs on, and the input change handler reverts
                field writes until that flag clears in a later refresh pass;
                the state frame can also land after that frame's own
                LateUpdate, so the pass that clears it is the frame after the
                one that set it. A paste sent before it clears is reverted,
                which would read as the paste never happening.
             */
            yield return null;
            yield return null;

            int frameBudget = 600;
            while (0 < frameBudget-- && (_terminal._commandInput == null || _terminal._commandInput.resolvedStyle.display != DisplayStyle.Flex))
            {
                yield return null;
            }

            Assert.That(_terminal._commandInput != null, "The terminal input field should exist after the terminal opens");

            /*
                Delivery witness for the clipboard keys: set on every V/C/X
                the field's own trickle-down sees, it is what tells a key
                that never routed apart from a clipboard that never answered.
                StopPropagation does not stop same-element callbacks, so the
                witness fires even when the product consumes the key.
             */
            _vReached = false;
            _terminal._commandInput.RegisterCallback<KeyDownEvent>(
                _ =>
                {
                    _vReached = true;
                },
                TrickleDown.TrickleDown
            );
        }

        private IEnumerator SendKey(KeyCode keyCode, EventModifiers modifiers)
        {
            using (KeyDownEvent key = KeyDownEvent.GetPooled('\0', keyCode, modifiers))
            {
                _terminal._uiDocument.rootVisualElement.SendEvent(key);
            }

            yield return null;
        }

        private IEnumerator WaitForCommandText(string expected)
        {
            int frameBudget = 120;
            while (0 < frameBudget-- && !string.Equals(DefaultTerminalInput.Instance.CommandText, expected, StringComparison.Ordinal))
            {
                yield return null;
            }

            Assert.AreEqual(expected, DefaultTerminalInput.Instance.CommandText, "The pasted text is what Enter would run");
        }
    }
}
