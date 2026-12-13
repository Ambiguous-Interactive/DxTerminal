#if ENABLE_INPUT_SYSTEM && UNITY_EDITOR && UNITY_6000_0_OR_NEWER
namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.IO;
    using System.Reflection;
    using Backend;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.LowLevel;
    using UnityEngine.Rendering;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    public sealed class RenderedDeviceChecks
    {
        private const string Package = "Packages/com.wallstop-studios.dxcommandterminal/";
        private const string Output = "DeviceEvidence/";
        private const string Message = "open MARKER only";
        private const string ErrorLine = "marker failed";
        private const string Trace = "  at Game.Start () (at Assets/S.cs:1)";
        private static readonly MethodInfo QueueKey = typeof(Event).GetMethod("QueueEvent", BindingFlags.NonPublic | BindingFlags.Static);

        private VisualElement _root;
        private TerminalUI _terminal;
        private GameObject _host;
        private PanelSettings _settings;
        private Mouse _mouse;
        private Mouse _previousMouse;
        private InputSettings _input;
        private InputSettings.BackgroundBehavior _background;
        private InputSettings.EditorInputBehaviorInPlayMode _routing;
        private PropertyInfo _updateMode;
        private object _previousMode;
        private string _clipboard;
        private int _downs;
        private int _moves;
        private int _ups;
        private int _copyPresses;
        private string _characters;

        private static T Load<T>(string path)
            where T : Object
        {
            return AssetDatabase.LoadAssetAtPath<T>(Package + path);
        }

        private static IEnumerator Frames(int count = 4)
        {
            for (int i = 0; i < count; ++i)
            {
                yield return null;
            }
        }

        private static void Note(string message)
        {
            File.AppendAllText(Output + "devices.txt", message + Environment.NewLine);
        }

        private static void NativeKey(Event key)
        {
            Assert.That(QueueKey, Is.Not.Null);
            QueueKey.Invoke(null, new object[] { key });
        }

        private static void PumpKeys(int before)
        {
            Note($"Native events before keys={before}, after keys={Event.GetEventCount()}");
            if (!Application.isBatchMode)
            {
                return;
            }

            /*
                In a batch coroutine the provider has already read this frame's
                events. Read the native queue before the next editor update
                clears it. Leave dispatch, focus and text handling to Unity.
             */
            Type provider = Type.GetType("UnityEngine.InputForUI.EventProvider, UnityEngine.InputForUIModule", true);
            MethodInfo update = provider.GetMethod("NotifyUpdate", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(update, Is.Not.Null, "Check the input provider on this Unity version.");
            update.Invoke(null, null);
        }

        private static void TypeCharacters(string text)
        {
            int before = Event.GetEventCount();
            foreach (char letter in text)
            {
                NativeKey(new Event { type = EventType.KeyDown, character = letter });
            }
            PumpKeys(before);
        }

        [UnitySetUp]
        public IEnumerator Open()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Requires the rendered Game view.");
            }
            Directory.CreateDirectory(Output);
            _clipboard = GUIUtility.systemCopyBuffer;
            _previousMouse = Mouse.current;
            if (Application.isBatchMode)
            {
                /*
                    The Windows batch editor has no focused Game view. Route the device to Play Mode
                    and let UI Toolkit consume its normal input queue without taking desktop focus.
                 */
                _input = InputSystem.settings;
                _background = _input.backgroundBehavior;
                _routing = _input.editorInputBehaviorInPlayMode;
                _input.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                _input.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                Type panels = typeof(PanelSettings).Assembly.GetType("UnityEngine.UIElements.UIElementsRuntimeUtility", true);
                _updateMode = panels.GetProperty("eventSystemUpdateMode", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.That(_updateMode, Is.Not.Null, "Check the batch input policy on this Unity version.");
                _previousMode = _updateMode.GetValue(null);
                _updateMode.SetValue(null, Enum.Parse(_updateMode.PropertyType, "Always"));
                Note($"Batch input routing {_routing} to {_input.editorInputBehaviorInPlayMode}, panel updates {_previousMode} to {_updateMode.GetValue(null)}");
            }
            _mouse = InputSystem.AddDevice<Mouse>();
            _settings = ScriptableObject.CreateInstance<PanelSettings>();
            _settings.themeStyleSheet = Load<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            _settings.scale = Mathf.Min(Screen.width / 1240f, Screen.height / 660f);
            _host = new GameObject("DxTerminalInputGameView");
            _host.SetActive(false);
            UIDocument document = _host.AddComponent<UIDocument>();
            document.panelSettings = _settings;
            _terminal = _host.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            _terminal._themePack = Load<TerminalThemePack>("Packs/Themes/Medium.asset");
            _terminal._fontPack = Load<TerminalFontPack>("Packs/Fonts/Medium.asset");
            _terminal._persistedMotionPreset = TerminalMotionPreset.Off;
            _terminal.maxHeight = 1f;
            _host.SetActive(true);
            yield return Frames();
            _terminal.SetState(TerminalState.OpenFull);
            yield return Frames();
            _root = document.rootVisualElement;
            _downs = 0;
            _moves = 0;
            _ups = 0;
            _copyPresses = 0;
            _characters = string.Empty;
            _root.RegisterCallback<KeyDownEvent>(
                evt =>
                {
                    if (evt.ctrlKey && evt.keyCode == KeyCode.C)
                    {
                        ++_copyPresses;
                    }
                    if (evt.character != '\0' && !evt.ctrlKey)
                    {
                        _characters += evt.character;
                    }
                    Note($"Panel key={evt.keyCode}, character={(int)evt.character}, modifiers={evt.modifiers}, target={evt.target}");
                },
                TrickleDown.TrickleDown
            );
            _root.RegisterCallback<PointerDownEvent>(
                evt =>
                {
                    ++_downs;
                    Note($"Down {evt.position} target={evt.target}");
                },
                TrickleDown.TrickleDown
            );
            _root.RegisterCallback<PointerMoveEvent>(
                evt =>
                {
                    ++_moves;
                },
                TrickleDown.TrickleDown
            );
            _root.RegisterCallback<PointerUpEvent>(
                evt =>
                {
                    ++_ups;
                },
                TrickleDown.TrickleDown
            );
            Terminal.Buffer.Clear();
            Terminal.Buffer.HandleLog(Message, string.Empty, TerminalLogType.Message);
            Terminal.Buffer.HandleLog("repeat", string.Empty, TerminalLogType.Warning);
            Terminal.Buffer.HandleLog("repeat", string.Empty, TerminalLogType.Warning);
            Terminal.Buffer.HandleLog(ErrorLine, Trace, TerminalLogType.Error);
            yield return Frames(10);
            Note(
                $"start {TestContext.CurrentContext.Test.Name} graphics={SystemInfo.graphicsDeviceType} screen={Screen.width}x{Screen.height} safe={Screen.safeArea} scale={_settings.scale} root={_root.worldBound} panel={_root.panel.visualTree.worldBound} focused={Application.isFocused} mouse={_mouse.deviceId}"
            );
        }

        [UnityTearDown]
        public IEnumerator Reclaim()
        {
            try
            {
                if (_mouse != null)
                {
                    Note($"end {_moves} moves {_downs} presses {_ups} releases");
                    InputSystem.RemoveDevice(_mouse);
                    _mouse = null;
                    _previousMouse?.MakeCurrent();
                    GUIUtility.systemCopyBuffer = _clipboard;
                }
            }
            finally
            {
                if (_input != null)
                {
                    _input.backgroundBehavior = _background;
                    _input.editorInputBehaviorInPlayMode = _routing;
                    _input = null;
                }
                if (_previousMode != null)
                {
                    _updateMode.SetValue(null, _previousMode);
                    _previousMode = null;
                }
            }
            if (_host != null)
            {
                Object.Destroy(_host);
            }
            if (_settings != null)
            {
                Object.Destroy(_settings);
            }
            yield return Frames();
        }

        [UnityTest]
        public IEnumerator PointerSelectsCharactersAndCopiesToSystemClipboard()
        {
            VisualElement row = _root.Q(className: "terminal-log-row--message");
            Assert.That(row, Is.Not.Null, "The sample line uses the message style");
            TextField field = row.Q<TextField>();
            Assert.That(field.value, Is.EqualTo(Message));
            VisualElement input = field.Q("unity-text-input");
            TextElement text = input.Q<TextElement>(className: "unity-text-element") ?? input as TextElement;
            Assert.That(text, Is.Not.Null);
            float Prefix(string value)
            {
                return text.MeasureTextSize(value, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined).x;
            }
            Vector2 origin = text.LocalToWorld(new Vector2(text.contentRect.xMin, text.contentRect.center.y));
            Vector2 start = origin + new Vector2(Prefix("open "), 0);
            Vector2 finish = origin + new Vector2(Prefix("open MARKER"), 0);
            Note($"text bounds={text.worldBound} width={Prefix(Message)} drag {start} to {finish}");
            yield return MouseAt(start, false);
            yield return MouseAt(start, true);
            for (int step = 1; step <= 8; ++step)
            {
                yield return MouseAt(Vector2.Lerp(start, finish, step / 8f), true);
            }
            yield return MouseAt(finish, false);
            Note($"selection {field.cursorIndex}..{field.selectIndex}");
            yield return Capture("selection");
            int first = Math.Min(field.cursorIndex, field.selectIndex);
            int length = Math.Abs(field.selectIndex - field.cursorIndex);
            Assert.That(field.value.Substring(first, length), Is.EqualTo("MARKER"));
            Assert.That(_downs, Is.EqualTo(1));
            GUIUtility.systemCopyBuffer = "before selection";
            int before = Event.GetEventCount();
            NativeKey(
                new Event
                {
                    type = EventType.KeyDown,
                    keyCode = KeyCode.LeftControl,
                    modifiers = EventModifiers.Control,
                }
            );
            NativeKey(
                new Event
                {
                    type = EventType.KeyDown,
                    keyCode = KeyCode.C,
                    modifiers = EventModifiers.Control,
                }
            );
            NativeKey(
                new Event
                {
                    type = EventType.KeyUp,
                    keyCode = KeyCode.C,
                    modifiers = EventModifiers.Control,
                }
            );
            NativeKey(new Event { type = EventType.KeyUp, keyCode = KeyCode.LeftControl });
            PumpKeys(before);
            yield return Frames();
            Assert.That(_copyPresses, Is.EqualTo(1), "One Ctrl+C must reach the panel.");
            Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo("MARKER"));
            Note("Ctrl+C preserved the selected substring.");
        }

        [UnityTest]
        public IEnumerator PointerExpandsTheErrorAndCopiesTheTrace()
        {
            VisualElement row = _root.Q(className: "terminal-log-row--error");
            yield return Click(row.Q<TextField>());
            Assert.That(row.ClassListContains("terminal-log-row--expanded"), Is.True);
            Assert.That(row.Q<Label>("TerminalLogTraceText").text, Does.Contain("Game.Start"));
            yield return Capture("expanded");
            GUIUtility.systemCopyBuffer = "before copy";
            yield return Click(row.Q<Button>("TerminalLogCopyLine"));
            Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo(ErrorLine));
            yield return Click(row.Q<Button>("TerminalLogCopyTrace"));
            Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo(ErrorLine + Environment.NewLine + Trace));
            Note("System clipboard matched line and line with trace.");
        }

        [UnityTest]
        public IEnumerator PointerFiltersAndCollapsesWithoutLosingSeverity()
        {
            ScrollView scroll = _root.Q<ScrollView>("LogScrollView");
            Assert.That(scroll.contentContainer.childCount, Is.EqualTo(4));
            Assert.That(scroll.contentContainer[0].Q<Label>("TerminalLogTime").text, Does.Match(@"^\d\d:\d\d:\d\d\.\d\d\d$"));
            Assert.That(scroll.contentContainer[1].Q<Label>("TerminalLogGlyph").text, Is.EqualTo("▲"));
            Assert.That(scroll.contentContainer[3].Q<Label>("TerminalLogGlyph").text, Is.EqualTo("■"));
            yield return Capture("triage");
            yield return Click(_root.Q<Button>("LogCollapse"));
            Assert.That(scroll.contentContainer.childCount, Is.EqualTo(3));
            Assert.That(scroll.contentContainer[1].Q<Label>("TerminalLogBadge").text, Is.EqualTo("×2"));
            Button messages = _root.Q<Button>("LogMessages");
            yield return Click(messages);
            Assert.That(messages.Q(className: "terminal-type-chip__strike").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(scroll.contentContainer.childCount, Is.EqualTo(2));
            yield return Capture("severity");
            yield return Click(messages);
            Assert.That(scroll.contentContainer.childCount, Is.EqualTo(3));
            Note("Severity toggles and repeat badge match.");
        }

        [UnityTest]
        public IEnumerator PointerAndNativeTextFindTheSameMatchesAsTheCommand()
        {
            TextField search = _root.Q<TextField>("LogSearchInput");
            yield return Click(search.Q("unity-text-input"));
            Assert.That(_terminal.SearchOwnsFocus, Is.True);
            TypeCharacters("marker");
            yield return Frames(8);
            Assert.That(_characters, Is.EqualTo("marker"), "Each character must reach the focused panel once.");
            Assert.That(search.value, Is.EqualTo("marker"));
            VisualElement content = _root.Q<ScrollView>("LogScrollView").contentContainer;
            Assert.That(content.childCount, Is.EqualTo(2));
            Assert.That(content[0].Q<Label>("LogSyntaxHighlight").text, Does.Contain(">MARKER</color></mark>"));
            Assert.That(content[1].Q<Label>("LogSyntaxHighlight").text, Does.Contain(">marker</color></mark>"));
            Assert.That(content[0].ClassListContains("terminal-log-row--current-match"), Is.True);
            string count = _root.Q<Label>("LogSearchCount").text;
            yield return Click(_root.Q<Button>("LogSearchNext"));
            Assert.That(content[1].ClassListContains("terminal-log-row--current-match"), Is.True);
            yield return Capture("matches");
            yield return Click(_root.Q<Button>("LogSearchClear"));
            Assert.That(content.childCount, Is.EqualTo(4));
            Terminal.Log(TerminalLogType.Input, "find marker");
            Terminal.Shell.RunCommand("find marker");
            yield return Frames();
            Assert.That(_root.Q<Label>("LogSearchCount").text, Is.EqualTo(count));
            Assert.That(content.childCount, Is.EqualTo(2));
            Assert.That(content[0].Q<TextField>().value, Is.EqualTo(Message));
            Assert.That(content[1].Q<TextField>().value, Is.EqualTo(ErrorLine));
            Note($"Native text, highlights and find agree {count}.");
        }

        [UnityTest]
        public IEnumerator NarrowPanelIsBottomAnchoredWithLargeControls()
        {
            int width = Screen.width;
            _settings.scale = width / 390f;
            _terminal.maxHeight = .7f;
            _terminal.SetState(TerminalState.OpenSmall);
            yield return Frames(10);
            VisualElement root = _root.Q("TerminalRoot");
            Assert.That(root.ClassListContains("terminal-root--narrow"), Is.True);
            Assert.That(root.ClassListContains("terminal-root--bottom"), Is.True);
            float bottom = (Screen.height - Screen.safeArea.yMin) / _settings.scale;
            Assert.That(root.worldBound.yMax, Is.EqualTo(bottom).Within(2f));
            foreach (Button key in root.Q("TerminalHeader").Query<Button>().ToList())
            {
                if (0f < key.layout.width && 0f < key.layout.height)
                {
                    Note($"narrow {key.name} {key.worldBound}");
                    Assert.That(key.layout.width, Is.GreaterThanOrEqualTo(43.99f), key.name);
                    Assert.That(key.layout.height, Is.GreaterThanOrEqualTo(43.99f), key.name);
                }
            }
            yield return Capture("narrow");
            yield return Click(_root.Q<Button>("TerminalCloseButton"));
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.Closed));
        }

        private IEnumerator Click(VisualElement target)
        {
            Assert.That(target, Is.Not.Null);
            Note($"Click {target.name} bounds={target.worldBound} panel={target.panel.visualTree.worldBound}");
            int before = _downs;
            Vector2 point = target.worldBound.center;
            yield return MouseAt(point, false);
            yield return MouseAt(point, true);
            yield return MouseAt(point, false);
            yield return Frames();
            Assert.That(_downs, Is.EqualTo(before + 1), "Device event did not reach the Game view");
        }

        private IEnumerator MouseAt(Vector2 panelPoint, bool down)
        {
            Rect viewport = _root.panel.visualTree.worldBound;
            Vector2 screen = new(panelPoint.x * Screen.width / viewport.width, Screen.height - panelPoint.y * Screen.height / viewport.height);
            MouseState state = new MouseState { position = screen }.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left, down);
            InputSystem.QueueStateEvent(_mouse, state);
            yield return Frames(2);
            Vector2 position = _mouse.position.ReadValue();
            Note($"mouse {_mouse.deviceId} target={screen} actual={position} left={_mouse.leftButton.isPressed} panel={_moves}/{_downs}/{_ups}");
            Assert.That(Vector2.Distance(position, screen), Is.LessThan(1f), "The player consumed the mouse coordinates");
            Assert.That(_mouse.leftButton.isPressed, Is.EqualTo(down), "The player consumed the mouse button state");
        }

        private IEnumerator Capture(string name)
        {
            RenderTexture target = new(Screen.width, Screen.height, 24, RenderTextureFormat.ARGB32);
            try
            {
                target.Create();
                _settings.targetTexture = target;
                yield return Frames();
                TerminalSurfaceCapture.CaptureToPng(target, _root, Output + name + ".png");
            }
            finally
            {
                _settings.targetTexture = null;
                target.Release();
                Object.Destroy(target);
            }
            yield return Frames();
        }
    }
}
#endif
