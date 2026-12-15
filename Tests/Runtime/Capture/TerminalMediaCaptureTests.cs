namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
#if UNITY_EDITOR
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using Backend;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;
    using Random = System.Random;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.LowLevel;
#endif

    /// <summary>Real package surfaces. Opt in with unity:mcp:capture or capture_graphics on CI.</summary>
    public sealed class TerminalMediaCaptureTests
    {
        private const string Package = "Packages/com.wallstop-studios.dxcommandterminal/";
        private const string Samples = ", WallstopStudios.DxCommandTerminal.Samples.TerminalCommands";
        private const string LastWarning = "Enemy golem_01 fell out of bounds";
        private const int Seed = 236;
        private static readonly DateTime Start = new(2000, 1, 1, 12, 4, 29, 2, DateTimeKind.Utc);

        private static Action<TerminalMediaCaptureTests> _openSetup;
        private bool _configured;
        private string _selection;
        private string _output;
        private string _pins;
        private string _draft;
        private CommandLog _log;
        private CommandHistory _history;
        private CommandShell _shell;
        private CommandAutoComplete _complete;
        private CommandWatchRegistry _watches;
        private GameObject _host;
        private PanelSettings _panel;
#if ENABLE_INPUT_SYSTEM
        private Gamepad _pad;
        private InputActionAsset _padActions;
#endif
        private TerminalUI _terminal;
        private CommandPaletteUI _palette;
        private DateTime _now;
        private EditorInspectorCapture.InspectorScope _inspector;
        private EditorWindow _window;
        private GameObject _windowHost;
        private ScriptableObject _asset;
        private VisualElement _content;
        private readonly List<WatchHandle> _handles = new();

        public static void RegisterSetupWindow<T>(Action<T> populate)
            where T : EditorWindow
        {
            _openSetup = capture =>
            {
                T window = ScriptableObject.CreateInstance<T>();
                capture._window = window;
                populate(window);
            };
        }

        private static T Load<T>(string path)
            where T : ScriptableObject
        {
            T asset = AssetDatabase.LoadAssetAtPath<T>(Package + path);
            Assert.That(asset != null, path);
            return asset;
        }

        private static IEnumerator Settle()
        {
            for (int frame = 0; frame < 5; ++frame)
            {
                yield return null;
            }
        }

        private static void Submit(VisualElement element)
        {
            Assert.That(element, Is.Not.Null);
            using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
            submit.target = element;
            element.SendEvent(submit);
        }

        private static void RegisterCombat()
        {
            Terminal.Shell.ActiveTier = CommandTier.Player;
            CommandBuilder heal = CommandBuilder
                .Create("heal", "Heals a target")
                .Group("Combat")
                .Tier(CommandTier.Player)
                .Arg<int>("amount", arg =>
                {
                    return arg.Required().Range(1, 100);
                })
                .Arg<string>("target", arg =>
                {
                    return arg.Choices("self", "ally", "enemy").Default("self");
                })
                .Handler(
                    (_, args) =>
                    {
                        Terminal.Log("Healed {0} for {1} HP.", args.Get<string>("target"), args.Get<int>("amount"));
                    }
                );
            CommandBuilder invincible = CommandBuilder
                .Create("invincible", "Player takes no damage")
                .Group("Combat")
                .Tier(CommandTier.Tester)
                .Arg<bool>("enabled", arg =>
                {
                    return arg.BoolChoices().Default(true);
                })
                .Handler(
                    (_, args) =>
                    {
                        Terminal.Log("Invincible {0}", args.Get<bool>("enabled"));
                    }
                );
            Assert.That(Terminal.Shell.AddCommand(heal, out _), Is.True);
            Assert.That(Terminal.Shell.AddCommand(invincible, out _), Is.True);
        }

        private static void RegisterCommands()
        {
            CommandBuilder spawn = CommandBuilder
                .Create("spawn", "Spawns enemies at a point")
                .Group("Spawning")
                .Arg<string>("prefab", spec =>
                {
                    return spec.Required().Choices("goblin", "ghoul", "golem");
                })
                .Arg<int>("count", spec =>
                {
                    return spec.Range(1, 50).Default(1);
                })
                .Handler(
                    (_, args) =>
                    {
                        Terminal.Log("Spawned {0} x {1}", args.Get<int>("count"), args.Get<string>("prefab"));
                    }
                );
            Assert.That(Terminal.Shell.AddCommand(spawn, out _), Is.True);
            Terminal.Shell.AddCommand("spawn-wave", _ => { }, help: "Start an enemy wave");
            Terminal.Shell.AddCommand("spawn-point", _ => { }, help: "Set the next spawn location");
        }

        private static string SizeKey(TerminalTextSize size)
        {
            return size switch
            {
                TerminalTextSize.Small => "s",
                TerminalTextSize.Medium => "m",
                TerminalTextSize.Large => "l",
                _ => throw new ArgumentOutOfRangeException(nameof(size)),
            };
        }

        [UnitySetUp]
        public IEnumerator Prepare()
        {
            // A local UPM dependency can point outside the project's Packages directory.
            UnityEditor.PackageManager.PackageInfo package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(Package + "Styles/BaseStyles.uss");
            if (package == null)
            {
                Assert.Ignore("Load DxTerminal as a package to capture the published scenes.");
            }
            string media = Path.Combine(package.resolvedPath, ".artifacts", "media");
            string request = Path.Combine(media, "request");
            if (!TerminalSurfaceCapture.IsSupported || !File.Exists(request))
            {
                Assert.Ignore("Request a rendered media set to run the publication fixture.");
            }
            string[] fields = File.ReadAllLines(request);
            Assert.That(fields.Length, Is.EqualTo(2));
            _selection = fields[0];
            Assert.That(_selection is "all" or "docs" or "baseline" or "store", Is.True, _selection);
            Assert.That(fields[1], Does.Match("^[0-9a-f]{40}$"));
            _output = Path.Combine(media, fields[1]);
            Directory.CreateDirectory(_output);
            File.WriteAllText(Path.Combine(_output, "revision"), fields[1], Encoding.ASCII);

            _pins = SessionState.GetString(TerminalUI.WatchesPinsSessionKey, string.Empty);
            SessionState.SetString(TerminalUI.WatchesPinsSessionKey, string.Empty);
            _draft = DefaultTerminalInput.Instance.CommandText;
            _configured = TerminalSession.Current.HasComponentConfiguration;
            _log = Terminal.Buffer;
            _history = Terminal.History;
            _shell = Terminal.Shell;
            _complete = Terminal.AutoComplete;
            _watches = Terminal.Watches;
            DefaultTerminalInput.Instance.CommandText = string.Empty;
            _panel = ScriptableObject.CreateInstance<PanelSettings>();
            _panel.themeStyleSheet = Load<ThemeStyleSheet>("Styles/TerminalThemeSettings-Base.tss");
            _panel.scaleMode = PanelScaleMode.ConstantPixelSize;
            _panel.clearColor = true;
            _panel.colorClearValue = new Color32(13, 17, 23, 255);
            _host = new GameObject("DxTerminal media");
            _host.SetActive(false);
            UIDocument document = _host.AddComponent<UIDocument>();
            document.panelSettings = _panel;
            _terminal = _host.AddComponent<TerminalUI>();
            _terminal._uiDocument = document;
            _terminal.resetStateOnInit = true;
            string scenario = TestContext.CurrentContext.Test.Name;
            _terminal._themePack = Load<TerminalThemePack>("Packs/Themes/Dx.asset");
            _terminal._fontPack = Load<TerminalFontPack>("Packs/Fonts/JetBrains Mono.asset");
            if (string.Equals(scenario, nameof(E1Inspector), StringComparison.Ordinal))
            {
                _terminal._persistedTheme = "dx-dark-theme";
                _terminal._persistedFont = _terminal._fontPack._fonts[0];
            }
            _terminal._persistedMotionPreset = TerminalMotionPreset.Off;
            _terminal.maxHeight = 1f;
            _terminal.smallTerminalRatio = 1f;
#if ENABLE_INPUT_SYSTEM
            if (scenario is nameof(S6Gamepad) or nameof(E1Inspector))
            {
                if (string.Equals(scenario, nameof(S6Gamepad), StringComparison.Ordinal))
                {
                    _pad = InputSystem.AddDevice<Gamepad>();
                }
                _padActions = Object.Instantiate(Load<InputActionAsset>("Runtime/CommandTerminal/Input/DxTerminal.inputactions"));
                PlayerInput player = _host.AddComponent<PlayerInput>();
                player.actions = _padActions;
                player.defaultActionMap = "DxTerminal";
                player.notificationBehavior = PlayerNotifications.InvokeCSharpEvents;
                _host.AddComponent<TerminalPlayerInputController>().terminal = _terminal;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (string.Equals(scenario, nameof(E1Inspector), StringComparison.Ordinal))
            {
                TerminalKeyboardController keyboard = _host.AddComponent<TerminalKeyboardController>();
                keyboard.terminal = _terminal;
                keyboard.inputMode = InputMode.LegacyInputSystem;
            }
#endif
            _host.SetActive(true);
            yield return Settle();

            _now = Start;
            Terminal.Buffer = new CommandLog(256, null, () =>
            {
                return _now;
            });
            Terminal.Watches = new CommandWatchRegistry();
            bool actions = scenario is nameof(S2Actions) or nameof(S6Gamepad);
            if (actions)
            {
                // Keep commands discovered in the test project out of the game shown in the screenshots.
                Terminal.Shell = new CommandShell(Terminal.History);
                Terminal.AutoComplete = new CommandAutoComplete(Terminal.History, Terminal.Shell);
                RegisterCombat();
            }
            foreach (string name in actions ? new[] { "ArgumentKinds" } : new[] { "SimpleCommands", "ArgumentKinds" })
            {
                Type sample = Type.GetType("WallstopStudios.DxCommandTerminal.Samples." + name + Samples);
                Assert.That(sample, Is.Not.Null, "Import the Terminal Commands sample before capturing media.");
                _host.AddComponent(sample);
            }
            RegisterCommands();
            RegisterWatches();
            FillLog();
            _content = document.rootVisualElement;
        }

        [UnityTearDown]
        public IEnumerator Restore()
        {
            if (_pins == null)
            {
                yield break;
            }

            _inspector?.Dispose();
            _inspector = null;
            if (_window != null)
            {
                _content?.RemoveFromHierarchy();
                Object.DestroyImmediate(_window);
            }
            if (_windowHost != null)
            {
                Object.Destroy(_windowHost);
            }
            if (_asset != null)
            {
                Object.Destroy(_asset);
            }
            foreach (WatchHandle handle in _handles)
            {
                handle.Dispose();
            }
            _handles.Clear();
            if (_host != null)
            {
                Object.Destroy(_host);
            }
            yield return null;
#if ENABLE_INPUT_SYSTEM
            if (_pad != null)
            {
                InputSystem.RemoveDevice(_pad);
                _pad = null;
            }
            if (_padActions != null)
            {
                Object.Destroy(_padActions);
                _padActions = null;
            }
#endif
            if (_panel != null)
            {
                Object.Destroy(_panel);
            }
            SessionState.SetString(TerminalUI.WatchesPinsSessionKey, _pins);
            _pins = null;
            Terminal.Buffer = _log;
            Terminal.History = _history;
            Terminal.Shell = _shell;
            Terminal.AutoComplete = _complete;
            Terminal.Watches = _watches;
            TerminalSession.Current.HasComponentConfiguration = _configured;
            DefaultTerminalInput.Instance.CommandText = _draft;
            yield return null;
        }

        [UnityTest]
        public IEnumerator S1Triage()
        {
            return Run("S1");
        }

        [UnityTest]
        public IEnumerator S2Actions()
        {
            return Run("S2");
        }

        [UnityTest]
        public IEnumerator S3Watches()
        {
            return Run("S3");
        }

        [UnityTest]
        public IEnumerator S4QuickLaunch()
        {
            return Run("S4");
        }

        [UnityTest]
        public IEnumerator S5Touch()
        {
            return Run("S5");
        }

        [UnityTest]
        public IEnumerator S6Gamepad()
        {
            return Run("S6");
        }

        [UnityTest]
        public IEnumerator E1Inspector()
        {
            return Run("E1");
        }

        [UnityTest]
        public IEnumerator E2Setup()
        {
            return Run("E2");
        }

        [UnityTest]
        public IEnumerator E3Profiles()
        {
            return Run("E3");
        }

        [UnityTest]
        public IEnumerator E4Theme()
        {
            return Run("E4");
        }

        private void RegisterWatches()
        {
            // Discover once on the isolated registry and remove built-ins and watches from the test project.
            List<CommandWatchRegistry.WatchEntry> initial = new();
            Terminal.Watches.CollectVisibleEntries(CommandTier.Developer, initial);
            foreach (CommandWatchRegistry.WatchEntry entry in initial)
            {
                Terminal.Watches.RemoveRegistration(entry.RegistrationId);
            }
            Add("fps", "59.8", "Frame counter");
            Add("player.hp", "87 / 100", "PlayerStats.Health");
            Add("enemies.alive", "14", "EnemyRegistry.Count");
            Add("time.scale", "1.00", "Time.timeScale");
            Add("wave", "3", "WaveDirector.Wave");
            Add("scene", "Arena_02", "Level.Name");

            void Add(string name, string value, string source)
            {
                _handles.Add(
                    Terminal.Watches.Watch(
                        name,
                        () =>
                        {
                            return value;
                        },
                        source: source
                    )
                );
            }
        }

        private void FillLog()
        {
            Random random = new(Seed);
            Terminal.Buffer.Clear();
            for (int i = 0; i < 9; ++i)
            {
                Terminal.Log("Checkpoint {0} saved in {1} ms", i + 1, random.Next(10, 42));
                _now = _now.AddMilliseconds(287);
            }
            _now = Start.AddMilliseconds(2887);
            for (int repeat = 0; repeat < 3; ++repeat)
            {
                Terminal.Buffer.HandleLog("Navmesh agent stuck near enemy spawn A", string.Empty, TerminalLogType.Warning);
            }
            _now = Start.AddMilliseconds(3013);
            Terminal.Buffer.HandleLog(
                "Enemy target is missing",
                "  at Enemy.FindTarget () (at Assets/Enemy.cs:42)\n  at Patrol.Update () (at Assets/Patrol.cs:88)",
                TerminalLogType.Error
            );
            _now = Start.AddMilliseconds(11113);
            Terminal.Buffer.HandleLog("Enemy grunt_07 has no target", string.Empty, TerminalLogType.Warning);
            _now = Start.AddMilliseconds(15900);
            Terminal.Buffer.HandleLog("Enemy pool exhausted (64). Spawn skipped.", string.Empty, TerminalLogType.Error);
            _now = Start.AddMilliseconds(22298);
            Terminal.Buffer.HandleLog(LastWarning, string.Empty, TerminalLogType.Warning);
        }

        private IEnumerator Run(string state)
        {
            bool editor = state[0] == 'E';
            if (editor)
            {
                ShowEditor(state);
            }
            else
            {
                yield return ShowGame(state);
            }
            foreach (TerminalTextSize size in new[] { TerminalTextSize.Small, TerminalTextSize.Medium, TerminalTextSize.Large })
            {
                string key = SizeKey(size);
                _terminal.SetTextSize(size);
                if (_palette != null)
                {
                    _palette.SetTextSize(size);
                }
                if (Wants("baseline") && !string.Equals(state, "S1", StringComparison.Ordinal))
                {
                    yield return Draw(state, $"baseline/397x489/{key}/{state}", 397, 489, 1f);
                    yield return Draw(state, $"baseline/640x360/{key}/{state}", 640, 360, 1f);
                }
                string view = string.Equals(state, "S1", StringComparison.Ordinal) ? "Search" : state;
                if (Wants("docs"))
                {
                    yield return Draw(view, $"docs/{key}/{view}", 1600, 900, 1.25f);
                }
                if (Wants("store"))
                {
                    string shot = state switch
                    {
                        "S1" => "03",
                        "S2" => "02",
                        "S3" => "04",
                        "E3" => "06",
                        _ => null,
                    };
                    if (shot != null)
                    {
                        yield return Draw(view, $"store/{key}/{shot}", 2400, 1300, 2f);
                    }
                    if (string.Equals(state, "S6", StringComparison.Ordinal))
                    {
                        yield return Pair(key);
                    }
                }
            }
            if (Wants("store") && string.Equals(state, "S1", StringComparison.Ordinal))
            {
                _terminal.ClearLogFilter(false);
                _terminal._commandInput.value = "spawn go";
                _terminal._commandInput.Focus();
                _terminal._commandInput.SelectRange(8, 8);
                yield return Settle();
                foreach (TerminalTextSize size in new[] { TerminalTextSize.Small, TerminalTextSize.Medium, TerminalTextSize.Large })
                {
                    _terminal.SetTextSize(size);
                    yield return Draw("Completion", $"store/{SizeKey(size)}/01", 2400, 1300, 2f);
                }
            }

            if (string.Equals(state, "S1", StringComparison.Ordinal) && (Wants("docs") || Wants("baseline")))
            {
                yield return DrawCommandLog();
            }
        }

        private IEnumerator DrawCommandLog()
        {
            _terminal.ClearLogFilter(false);
            _terminal._commandInput.value = string.Empty;
            Terminal.Buffer.Clear();
            _now = Start.AddMilliseconds(2202);
            DefaultTerminalInput.Instance.CommandText = "spawn goblin 3";
            _terminal.EnterCommand();
            _now = Start.AddMilliseconds(2878);
            for (int repeat = 0; repeat < 3; ++repeat)
            {
                Terminal.Buffer.HandleLog("NavMesh agent 'goblin_02' is outside the arena", string.Empty, TerminalLogType.Warning);
            }

            _now = Start.AddMilliseconds(3014);
            Terminal.Log("Wave 4 started with 18 enemies");
            _now = Start.AddMilliseconds(4439);
            Terminal.Buffer.HandleLog(
                "Enemy target is missing",
                "  at EnemyBrain.Tick () (at Assets/Scripts/AI/EnemyBrain.cs:88)\n  at WaveDirector.Update () (at Assets/Scripts/Waves/Director.cs:142)",
                TerminalLogType.Error
            );
            _now = Start.AddMilliseconds(5000);
            Terminal.Log("Checkpoint saved in 14 ms");
            _now = Start.AddMilliseconds(6308);
            DefaultTerminalInput.Instance.CommandText = "spawn golem 2";
            _terminal.EnterCommand();
            _now = Start.AddMilliseconds(7402);
            Terminal.Buffer.HandleLog("Audio clip 'cave' has no loop points", string.Empty, TerminalLogType.Warning);
            _now = Start.AddMilliseconds(7898);
            Terminal.Log("Player entered the crypt");
            _terminal.RefreshUI();
            yield return Settle();

            const string draft = "spawn goblin ";
            TextField input = _terminal._commandInput;
            input.Focus();
            input.value = draft;
            TextSelectionFixture.PrepareCaret(input);
            input.SelectRange(draft.Length, draft.Length);
            yield return Settle();
            VisualElement signature = _content.Q("CommandSignature");
            Assert.That(signature.Q(className: "completion-argument-active"), Is.Not.Null);
            TextField error = _content.Q(className: "terminal-log-row--error").Q<TextField>();
            error.Focus();
            yield return Settle();
            Assert.That(_content.Q(className: "terminal-log-row--expanded"), Is.Not.Null);
            Assert.That(_content.Q<TextField>("LogSearchInput").value, Is.Null.Or.Empty);
            Assert.That(input.value, Is.EqualTo(draft));

            foreach (TerminalTextSize size in new[] { TerminalTextSize.Small, TerminalTextSize.Medium, TerminalTextSize.Large })
            {
                string key = SizeKey(size);
                _terminal.SetTextSize(size);
                if (Wants("docs"))
                {
                    yield return Draw("S1", $"docs/{key}/S1", 1600, 900, 1.25f);
                }
                if (Wants("baseline"))
                {
                    yield return Draw("S1", $"baseline/397x489/{key}/S1", 397, 489, 1f);
                    yield return Draw("S1", $"baseline/640x360/{key}/S1", 640, 360, 1f);
                }
            }
        }

        private bool Wants(string name)
        {
            return string.Equals(_selection, "all", StringComparison.Ordinal) || string.Equals(_selection, name, StringComparison.Ordinal);
        }

        private IEnumerator ShowGame(string state)
        {
            _terminal.SetFont(_terminal._fontPack._fonts[0]);
            _terminal.SetMotionPreset(TerminalMotionPreset.Off);
            _terminal.SetState(TerminalState.OpenFull);
            _terminal.SetTheme("dx-dark");
            _terminal.SetCursorBlinkPaused(true);
            yield return Settle();
            switch (state)
            {
                case "S1":
                    Submit(_content.Q<Button>("LogCollapse"));
                    Submit(_content.Q<Button>("LogMessages"));
                    _content.Q<TextField>("LogSearchInput").value = "enemy";
                    yield return Settle();
                    Assert.That(_content.Q<TextField>("LogSearchInput").value, Is.EqualTo("enemy"));
                    Assert.That(_content.Q<Label>("LogSearchHint").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    TextField error = _content.Q(className: "terminal-log-row--error").Q<TextField>();
                    error.Focus();
                    yield return Settle();
                    Assert.That(_content.Q(className: "terminal-log-row--expanded"), Is.Not.Null);
                    break;
                case "S2":
                    yield return ShowActions();
                    break;
                case "S6":
                    yield return ShowActions(gamepad: true);
                    break;
                case "S3":
                    foreach (string name in new[] { "fps", "player.hp", "enemies.alive" })
                    {
                        Terminal.Watches.SetPinned(name, true);
                    }
                    _terminal.SelectTab(TerminalTab.Watches);
                    _terminal.SampleWatchesNow();
                    yield return Settle();
                    Assert.That(Terminal.Watches.IsPinned("player.hp"), Is.True);
                    string[] expected = { "fps", "player.hp", "enemies.alive", "time.scale", "wave", "scene" };
                    string[] expectedValues = { "59.8", "87 / 100", "14", "1.00", "3", "Arena_02" };
                    List<Label> labels = _content.Query<Label>("TerminalWatchesName").ToList();
                    List<Label> values = _content.Query<Label>("TerminalWatchesValue").ToList();
                    Assert.That(values.Count, Is.EqualTo(expectedValues.Length));
                    Assert.That(labels.Count, Is.EqualTo(expected.Length), "The game has exactly six watches.");
                    for (int index = 0; index < expected.Length; ++index)
                    {
                        Assert.That(labels[index].text, Is.EqualTo(expected[index]));
                        Assert.That(values[index].text, Is.EqualTo(expectedValues[index]));
                    }
                    break;
                case "S4":
                    _terminal.Close();
                    yield return Settle();
                    _palette = _host.AddComponent<CommandPaletteUI>();
                    _palette._uiDocument = _terminal._uiDocument;
                    _palette._themePack = _terminal._themePack;
                    _palette.Open();
                    yield return Settle();
                    _palette._input.value = "spa";
                    yield return Settle();
                    Assert.That(_palette._rows.Count, Is.GreaterThanOrEqualTo(3));
                    break;
                case "S5":
                    _terminal.SetState(TerminalState.OpenSmall);
                    break;
            }
        }

        private IEnumerator ShowActions(bool gamepad = false)
        {
            if (gamepad)
            {
#if ENABLE_INPUT_SYSTEM
                Assert.That(_terminal.ActiveTab, Is.EqualTo(TerminalTab.Log));
                InputSystem.QueueStateEvent(_pad, new GamepadState(GamepadButton.RightShoulder));
                yield return Settle();
                InputSystem.QueueStateEvent(_pad, default(GamepadState));
#else
                Assert.Ignore("The S6 capture requires the Input System.");
#endif
            }
            else
            {
                _terminal.SelectTab(TerminalTab.Actions);
            }
            yield return Settle();
            Assert.That(Terminal.Shell.AutoRegisteredCommands.Count, Is.Zero, "Only the sample and the capture commands belong in the sidebar");
            Assert.That(_content.Q<Button>("ActionGroup-Spawning"), Is.Not.Null);
            _content.Q<Button>("ActionGroup-Combat").Focus();
            _terminal.SubmitNavigation();
            yield return Settle();
            VisualElement heal = _content.Q("ActionCard-heal");
            Assert.That(heal, Is.Not.Null);
            heal.Q<TextField>("ActionField-amount").value = "50";
            heal.Q<Button>("ActionField-target-ally").Focus();
            _terminal.SubmitNavigation();
            Button run = heal.Q<Button>("ActionRunButton");
            run.Focus();
            yield return Settle();
            Assert.That(heal.Q<Label>("ActionPreviewLine").text, Does.Contain("ally"));
            Assert.That(_content.panel.focusController.focusedElement, Is.SameAs(run));
            VisualElement hints = _content.Q("ActionPadHints");
            if (gamepad)
            {
                Assert.That(hints, Is.Not.Null);
                Assert.That(hints.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(hints.Q<Label>("PadSubmitAction").text, Is.EqualTo("Run"));
                Assert.That(heal.ClassListContains("terminal-actions-card--pad"), Is.True);
            }
            else
            {
                Assert.That(hints, Is.Null);
            }
        }

        private void ShowEditor(string state)
        {
            if (string.Equals(state, "E2", StringComparison.Ordinal))
            {
                Assert.That(_openSetup, Is.Not.Null, "Load the editor test assembly to capture setup.");
                _openSetup(this);
                _windowHost = new GameObject("Setup preview");
                _windowHost.SetActive(false);
                UIDocument document = _windowHost.AddComponent<UIDocument>();
                document.panelSettings = _panel;
                document.sortingOrder = 1000;
                _windowHost.SetActive(true);
                _content = _window.rootVisualElement;
                document.rootVisualElement.Add(_content);
            }
            else
            {
                Object target = _terminal;
                if (string.Equals(state, "E3", StringComparison.Ordinal))
                {
                    _asset = ScriptableObject.CreateInstance<TerminalBuildProfile>();
                    target = _asset;
                }
                else if (string.Equals(state, "E4", StringComparison.Ordinal))
                {
                    _asset = TerminalThemeAsset.CreateSemantic();
                    target = _asset;
                }
                _inspector = new EditorInspectorCapture.InspectorScope(target, _panel);
                _content = _inspector.Content;
            }

            _content.style.flexShrink = 0;
            _content.style.flexGrow = 1;
            _content.parent.style.alignItems = Align.Center;
        }

        private IEnumerator Pair(string key)
        {
            Texture2D combined = new(2400, 1300, TextureFormat.RGB24, false, false);
            try
            {
                _terminal.SelectTab(TerminalTab.Log);
                _terminal.SetState(TerminalState.OpenSmall);
                yield return Settle();
                yield return Draw("S5", $"parts/{key}/touch", 780, 1300, 2f, combined);
                _terminal.SetState(TerminalState.OpenFull);
                yield return Settle();
                yield return ShowActions(gamepad: true);
                Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenFull));
                yield return Draw("S6", $"parts/{key}/pad", 1620, 1300, 2f, combined, 780);
                combined.Apply(false, false);
                string directory = Path.Combine(_output, "store", key);
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, "05.png"), combined.EncodeToPNG());
            }
            finally
            {
                Object.Destroy(combined);
            }
        }

        private void CheckTouchKeys()
        {
            Assert.That(_terminal.State, Is.EqualTo(TerminalState.OpenSmall));
            VisualElement keys = _content.Q("TerminalTouchKeys");
            Assert.That(keys, Is.Not.Null);
            Assert.That(keys.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(keys.childCount, Is.EqualTo(4));
            foreach (VisualElement key in keys.Children())
            {
                Assert.That(key.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), key.name);
                Assert.That(key.worldBound.width, Is.Positive, key.name);
                Assert.That(key.worldBound.height, Is.Positive, key.name);
            }

            ScrollView log = _content.Q<ScrollView>("LogScrollView");
            TextField warning = log.Query<TextField>()
                .Where(static field =>
                {
                    return string.Equals(field.value, LastWarning, StringComparison.Ordinal);
                })
                .First();
            Assert.That(warning, Is.Not.Null, LastWarning);
            Rect viewport = log.contentViewport.worldBound;
            Rect message = warning.worldBound;
            Assert.That(message.height, Is.Positive, LastWarning);
            Assert.That(message.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1f), LastWarning);
            Assert.That(message.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1f), LastWarning);
        }

        private IEnumerator WaitForSearchButtons()
        {
            Button messages = _content.Q<Button>("LogMessages");
            Button collapse = _content.Q<Button>("LogCollapse");
            Button errors = _content.Q<Button>("LogErrors");
            // A simulated click holds :active for 100 ms, which can outlast the layout frames.
            float deadline = Time.realtimeSinceStartup + 2f;
            while (0f < messages.resolvedStyle.backgroundColor.a || collapse.resolvedStyle.backgroundColor != errors.resolvedStyle.backgroundColor)
            {
                if (deadline <= Time.realtimeSinceStartup)
                {
                    Assert.Fail("Messages or Collapse still looks pressed in the search capture.");
                }

                yield return null;
            }
        }

        private IEnumerator Draw(string state, string name, int width, int height, float scale, Texture2D combined = null, int offset = 0)
        {
            RenderTexture target = new(width, height, 24, RenderTextureFormat.ARGB32);
            try
            {
                Assert.That(target.Create(), Is.True);
                bool editor = state[0] == 'E';
                if (editor)
                {
                    // Editor widgets use the Editor scale. The runtime text-size setting only affects the game panel.
                    scale *= _terminal.CurrentTextSize switch
                    {
                        TerminalTextSize.Small => 0.9f,
                        TerminalTextSize.Large => 1.1f,
                        _ => 1f,
                    };
                }
                _panel.scale = scale;
                _panel.targetTexture = target;
                float points = width / scale;
                bool narrow = string.Equals(state, "S5", StringComparison.Ordinal);
                if (editor)
                {
                    float max = state switch
                    {
                        "E3" => 1200,
                        "E4" => 960,
                        _ => 552,
                    };
                    _content.style.width = Math.Min(points, max);
                    _content.style.height = height / scale;
                }
                else if (_palette == null)
                {
                    VisualElement root = _content.Q("TerminalRoot");
                    root.style.width = narrow ? Math.Min(points, 390) : points;
                    root.style.left = narrow ? Math.Max(0, (points - 390) * .5f) : 0;
                }
                yield return Settle();
                if (string.Equals(state, "Search", StringComparison.Ordinal))
                {
                    yield return WaitForSearchButtons();
                }
                if (string.Equals(state, "S6", StringComparison.Ordinal) && name.StartsWith("baseline/", StringComparison.Ordinal))
                {
                    ScrollView cards = _content.Q<ScrollView>("ActionsCardsScroll");
                    VisualElement heal = _content.Q("ActionCard-heal");
                    Button run = heal.Q<Button>("ActionRunButton");
                    Assert.That(_content.panel.focusController.focusedElement, Is.SameAs(run), name);
                    Assert.That(heal.ClassListContains("terminal-actions-card--pad"), Is.True, name);
                    Rect viewport = cards.contentViewport.worldBound;
                    string position = $"{name} viewport={viewport} card={heal.worldBound} run={run.worldBound} offset={cards.scrollOffset}";
                    Assert.That(heal.worldBound.height, Is.Positive, position);
                    Assert.That(heal.worldBound.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1f), position);
                    Assert.That(heal.worldBound.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1f), position);
                    Assert.That(heal.Q<Label>("ActionCardTitle").worldBound.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1f), position);
                    Assert.That(run.worldBound.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1f), position);
                }
                if (string.Equals(state, "S1", StringComparison.Ordinal) && name.StartsWith("baseline/", StringComparison.Ordinal))
                {
                    // Resizing a log at its tail can leave the copy buttons on screen without their error.
                    ScrollView log = _content.Q<ScrollView>("LogScrollView");
                    VisualElement error = _content.Q(className: "terminal-log-row--expanded");
                    Assert.That(error, Is.Not.Null, name);
                    Rect viewport = log.contentViewport.worldBound;
                    Rect message = error.Q<TextField>().worldBound;
                    Rect copy = error.Q<Button>("TerminalLogCopyTrace").worldBound;
                    string position =
                        $"{name} viewport {viewport}, row {error.worldBound}, message {message}, copy {copy}, offset {log.verticalScroller.value}/{log.verticalScroller.highValue}";
                    Assert.That(message.height, Is.Positive, position);
                    Assert.That(copy.height, Is.Positive, position);
                    Assert.That(message.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1f), position);
                    Assert.That(copy.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1f), position);
                    Assert.That(copy.yMax, Is.LessThanOrEqualTo(error.worldBound.yMax + 1f), position);
                }
                if (string.Equals(state, "E1", StringComparison.Ordinal))
                {
                    Assert.That(_content.Q<Button>("FixAppearance"), Is.Null);
                    Assert.That(_content.Q<Button>("FixDocument"), Is.Null);
                    Assert.That(_content.Q<Button>("FixController"), Is.Null);
                    Assert.That(_content.Q<DropdownField>("Theme").value, Is.EqualTo("Dx Dark"));
                    Assert.That(_content.Q<DropdownField>("Font").value, Is.Not.Null.And.Not.Empty);
                }
                if (string.Equals(state, "E4", StringComparison.Ordinal))
                {
                    VisualElement chip = _content.Q("accent-swatch");
                    Assert.That(chip, Is.Not.Null, name);
                    Assert.That(chip.worldBound.width, Is.GreaterThanOrEqualTo(18f), name);
                    Assert.That(_content.Q<Label>("accent-hex").text, Is.EqualTo("#5CD68F"), name);
                    Assert.That((Color32)chip.resolvedStyle.backgroundColor, Is.EqualTo(new Color32(92, 214, 143, 255)), name);
                }
                if (narrow)
                {
                    Vector2 screen = new(Screen.width, Screen.height);
                    _terminal.ResetWindowIdempotent(_content.panel.visualTree.layout, Screen.safeArea, screen, new Rect(0, 0, Screen.width, 0));
                    // Let the log follow its tail in the shorter viewport before the next frame hides the simulated keys.
                    TerminalSurfaceCapture.ForcePanelRender(_content);
                    _terminal.RefreshUI();
                }
                if (editor)
                {
                    Assert.That(_content.Q<Label>(className: "dx-title"), Is.Not.Null);
                }
                if (string.Equals(state, "Completion", StringComparison.Ordinal))
                {
                    Assert.That(_content.Q(className: "autocomplete-popup").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                }
                using TerminalSurfaceCapture.CursorFreezeScope freeze = _palette != null ? TerminalSurfaceCapture.FreezeCursor(_palette._input) : default;
                CapturePixelMetrics metrics = TerminalSurfaceCapture
                    .CaptureFrame(target, _content, Path.Combine(_output, name + ".png"), null, false, narrow ? CheckTouchKeys : null)
                    .Metrics;
                Assert.That(metrics.DistinctColors, Is.GreaterThan(12), name);
                if (combined != null)
                {
                    RenderTexture previous = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        combined.ReadPixels(new Rect(0, 0, width, height), offset, 0, false);
                    }
                    finally
                    {
                        RenderTexture.active = previous;
                    }
                }
            }
            finally
            {
                _panel.targetTexture = null;
                target.Release();
                Object.Destroy(target);
            }
        }
    }
#endif
}
