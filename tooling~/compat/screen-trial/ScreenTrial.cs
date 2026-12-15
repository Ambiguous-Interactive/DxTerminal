namespace DxTerminalScreenTrial
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.IO;
    using UnityEngine;
    using UnityEngine.InputSystem;
    using UnityEngine.Rendering;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Backend;
    using WallstopStudios.DxCommandTerminal.UI;

    [DefaultExecutionOrder(31000)]
    public sealed class ScreenTrial : MonoBehaviour
    {
        public TerminalUI terminal;
        private TextField _field;
        private readonly Evidence _report = new();
        private Mouse _mouse;
        private int _event;

        [Serializable]
        private sealed class Request
        {
            public int id;
            public string action;
            public int x;
            public int y;
            public bool down;
        }

        private VisualElement _root;
        private PanelSettings _settings;
        private string _directory;

        [Serializable]
        private sealed class Evidence
        {
            public string version;
            public string platform;
            public string graphics;
            public string token;
            public string target;
            public int width;
            public int height;
            public int presses;
            public int releases;
            public bool batchMode;
            public bool nativeMouse;
            public bool nativeKeyboard;
            public bool terminalActive;
            public string phase;
            public string failure = string.Empty;
            public List<Sample> samples = new();
            public List<Transition> keys = new();
        }

        [Serializable]
        private sealed class Sample
        {
            public string phase;
            public string draft;
            public string composition;
            public string mode;
            public int cursor;
            public string focusName;
            public bool focused;
            public bool oldShift;
            public bool oldControl;
            public bool newShift;
            public bool newControl;
        }

        [Serializable]
        private sealed class Transition
        {
            public string phase;
            public bool down;
            public string code;
            public int character;
            public bool shift;
            public bool control;
        }

        private static void Check(bool okay, string message)
        {
            if (!okay)
            {
                throw new InvalidOperationException(message);
            }
        }

        // A text field can capture the pointer and receive the up event directly.
        // Verify both physical transitions independently of the panel event path.
        private void Update()
        {
            if (_mouse == null)
            {
                return;
            }
            if (_mouse.leftButton.wasPressedThisFrame)
            {
                ++_report.presses;
            }
            if (_mouse.leftButton.wasReleasedThisFrame)
            {
                ++_report.releases;
            }
        }

        private IEnumerator Start()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = 60;
            string[] args = Environment.GetCommandLineArgs();
            _directory = args[Array.IndexOf(args, "-dxScreen") + 1];
            _report.token = args[Array.IndexOf(args, "-dxToken") + 1];
            _report.version = Application.unityVersion;
            _report.platform = Application.platform.ToString();
            _report.graphics = SystemInfo.graphicsDeviceType.ToString();
            _report.width = Screen.width;
            _report.height = Screen.height;
            _report.batchMode = Application.isBatchMode;
            _report.phase = "boot";
            Save();
            _report.target = args[Array.IndexOf(args, "-dxTarget") + 1];
            Stack<IEnumerator> tasks = new();
            tasks.Push(Exercise());
            try
            {
                while (0 < tasks.Count)
                {
                    object current;
                    try
                    {
                        IEnumerator task = tasks.Peek();
                        if (!task.MoveNext())
                        {
                            tasks.Pop();
                            continue;
                        }
                        current = task.Current;
                    }
                    catch (Exception exception)
                    {
                        _report.failure = exception.ToString();
                        break;
                    }
                    if (current is IEnumerator nested)
                    {
                        tasks.Push(nested);
                    }
                    else
                    {
                        yield return current;
                    }
                }
            }
            finally
            {
                Save();
                Application.Quit(string.IsNullOrEmpty(_report.failure) ? 0 : 1);
            }
        }

        private void Save()
        {
            File.WriteAllText(Path.Combine(_directory, "screen.json"), JsonUtility.ToJson(_report, true));
        }

        private static IEnumerator Frames(int count = 4)
        {
            for (int i = 0; i < count; ++i)
            {
                yield return null;
            }
        }

        private IEnumerator Exercise()
        {
            Check(!Application.isEditor && !Debug.isDebugBuild, "Expected release player");
            Check(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "The player needs a renderer");
            Check(terminal != null && !terminal.gameObject.activeSelf, "The terminal should start inactive");
            _settings = terminal.GetComponent<UIDocument>().panelSettings;
            Check(_settings != null && _settings.targetTexture == null, "A screen panel is required");
            if (_report.target == "plain")
            {
                GameObject owner = new("Plain control");
                owner.SetActive(false);
                UIDocument document = owner.AddComponent<UIDocument>();
                document.panelSettings = _settings;
                owner.SetActive(true);
                yield return Frames();
                _root = document.rootVisualElement;
                _field = new TextField { name = "PlainInput" };
                _field.style.height = 44f;
                _field.style.fontSize = 18f;
                _field.style.marginTop = 40f;
                _root.Add(_field);
            }
            else
            {
                Check(_report.target == "prompt", "Unexpected target");
                terminal.gameObject.SetActive(true);
                yield return Frames(10);
                terminal.maxHeight = 1f;
                terminal.SetState(TerminalState.OpenFull);
                yield return Frames(10);
                _root = terminal.GetComponent<UIDocument>().rootVisualElement;
                _field = _root.Q<TextField>("CommandInput");
            }
            _report.terminalActive = terminal.isActiveAndEnabled;
            Check(_report.terminalActive == (_report.target == "prompt"), "Wrong component state");
            Check(_field != null && string.IsNullOrEmpty(_field.value), "Expected an empty field");
            yield return Desktop("focus");
            yield return Frames(10);
            _mouse = Mouse.current;
            _report.nativeMouse = _mouse != null && _mouse.native;
            _report.nativeKeyboard = Keyboard.current != null && Keyboard.current.native;
            Check(_report.nativeMouse && _report.nativeKeyboard, "The player needs both native devices");
            Check(Application.isFocused && !Application.isBatchMode, "A focused desktop is required");
            _root.RegisterCallback<KeyDownEvent>(
                evt =>
                {
                    Observe(true, evt.keyCode, evt.character, evt.shiftKey, evt.ctrlKey);
                },
                TrickleDown.TrickleDown
            );
            _root.RegisterCallback<KeyUpEvent>(
                evt =>
                {
                    Observe(false, evt.keyCode, evt.character, evt.shiftKey, evt.ctrlKey);
                },
                TrickleDown.TrickleDown
            );
            yield return Click(_field.Q("unity-text-input"));
            foreach (string stage in new[] { "replace", "preedit", "commit", "tail", "recover", "end" })
            {
                _report.phase = stage;
                yield return Desktop(stage);
                yield return Frames(12);
                Check(terminal.isActiveAndEnabled == _report.terminalActive, "Unexpected change in component state");
                VisualElement focused = _field.panel.focusController.focusedElement as VisualElement;
                Keyboard keyboard = Keyboard.current;
                _report.samples.Add(
                    new Sample
                    {
                        phase = stage,
                        draft = _field.value,
                        composition = Input.compositionString ?? string.Empty,
                        mode = Input.imeCompositionMode.ToString(),
                        cursor = _field.cursorIndex,
                        focusName = focused?.name ?? string.Empty,
                        focused = focused != null && (focused == _field || _field.Contains(focused)),
                        oldShift = Input.GetKey(KeyCode.LeftShift),
                        oldControl = Input.GetKey(KeyCode.LeftControl),
                        newShift = keyboard.leftShiftKey.isPressed,
                        newControl = keyboard.leftCtrlKey.isPressed,
                    }
                );
                yield return Capture(stage);
            }
            _report.phase = "done";
        }

        private void Observe(bool down, KeyCode code, char character, bool shift, bool control)
        {
            _report.keys.Add(
                new Transition
                {
                    phase = _report.phase,
                    down = down,
                    code = code.ToString(),
                    character = character,
                    shift = shift,
                    control = control,
                }
            );
        }

        private IEnumerator Click(VisualElement control)
        {
            Vector2 point = control.worldBound.center;
            yield return MouseAt(point, false);
            yield return MouseAt(point, true);
            yield return MouseAt(point, false);
            yield return Frames();
        }

        private IEnumerator MouseAt(Vector2 point, bool down)
        {
            Rect viewport = _root.panel.visualTree.worldBound;
            Vector2 screen = new(point.x * Screen.width / viewport.width, Screen.height - point.y * Screen.height / viewport.height);
            Check(0 <= screen.x && screen.x < Screen.width && 0 <= screen.y && screen.y < Screen.height, $"Off-screen point {screen}");
            yield return Desktop("mouse", Mathf.RoundToInt(screen.x), Mathf.RoundToInt(Screen.height - screen.y), down);
            yield return Frames(3);
            Vector2 actual = _mouse.position.ReadValue();
            Check(
                Vector2.Distance(actual, screen) <= 1.6f && _mouse.leftButton.isPressed == down,
                $"Expected mouse at {screen} pressed {down}, received {actual} pressed {_mouse.leftButton.isPressed}"
            );
        }

        private IEnumerator Desktop(string action, int x = 0, int y = 0, bool down = false)
        {
            Request request = new()
            {
                id = ++_event,
                action = action,
                x = x,
                y = y,
                down = down,
            };
            string path = Path.Combine(_directory, "event-" + _event);
            File.WriteAllText(path + ".tmp", JsonUtility.ToJson(request));
            File.Move(path + ".tmp", path + ".json");
            float limit = Time.realtimeSinceStartup + 15f;
            while (!File.Exists(path + ".done"))
            {
                Check(Time.realtimeSinceStartup < limit, $"No response to {action} {_event}");
                yield return null;
            }
            yield return Frames(2);
            if (_event > 1)
            {
                Check(Application.isFocused, $"Lost focus during {action} {_event}");
            }
            Save();
        }

        private IEnumerator Capture(string name)
        {
            yield return new WaitForEndOfFrame();
            Check(_settings.targetTexture == null, "Expected the real screen");
            Texture2D image = ScreenCapture.CaptureScreenshotAsTexture();
            Texture2D rgb = new(Screen.width, Screen.height, TextureFormat.RGB24, false);
            try
            {
                Check(image.width == Screen.width && image.height == Screen.height, "Screenshot has the wrong size");
                rgb.SetPixels32(image.GetPixels32());
                rgb.Apply(false, false);
                File.WriteAllBytes(Path.Combine(_directory, name + ".png"), rgb.EncodeToPNG());
            }
            finally
            {
                Destroy(rgb);
                Destroy(image);
            }
            Save();
        }
    }
}
