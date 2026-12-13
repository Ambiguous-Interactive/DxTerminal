#if UNITY_EDITOR
namespace FirstRun
{
    using System;
    using System.Collections;
    using System.IO;
    using System.Reflection;
    using UnityEditor;
    using UnityEditor.Compilation;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Input;
    using WallstopStudios.DxCommandTerminal.UI;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
#endif

    public sealed class FirstRunProbe : MonoBehaviour
    {
        private static string Project
        {
            get { return Directory.GetParent(Application.dataPath).FullName; }
        }

        private static void Record(string step)
        {
            long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            File.AppendAllText(Path.Combine(Project, "steps.txt"), $"{stamp} {step}\n");
        }

        public static void Setup()
        {
            Record("imported");
#if ENABLE_INPUT_SYSTEM && ENABLE_LEGACY_INPUT_MANAGER
            const string Profile = "2";
#elif ENABLE_INPUT_SYSTEM
            const string Profile = "1";
#elif ENABLE_LEGACY_INPUT_MANAGER
            const string Profile = "0";
#else
            const string Profile = "unknown";
#endif
            File.WriteAllText(Path.Combine(Project, "input-profile.txt"), Profile);
            // Let Unity finish editor startup. Search cannot create the first index once Play is pending.
            Application.logMessageReceived += CheckErrors;
            EditorApplication.delayCall += ScheduleCreation;
        }

        private static void ScheduleCreation()
        {
            EditorApplication.delayCall += Create;
        }

        private static void Create()
        {
            if (EditorApplication.isUpdating || EditorApplication.isCompiling)
            {
                EditorApplication.delayCall += Create;
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-dxNoInputPackage") >= 0)
            {
                UnityEditor.Compilation.Assembly[] compiled = CompilationPipeline.GetAssemblies(AssembliesType.Editor);
                foreach (UnityEditor.Compilation.Assembly assembly in compiled)
                {
                    if (string.Equals(assembly.name, "WallstopStudios.DxCommandTerminal.Tests.Editor", StringComparison.Ordinal) && File.Exists(assembly.outputPath))
                    {
                        File.WriteAllText(Path.Combine(Project, "editor-tests.txt"), "Tests.Editor");
                        break;
                    }
                }
            }
            bool menu = Array.IndexOf(Environment.GetCommandLineArgs(), "-dxQuickStart") >= 0;
            if (!menu)
            {
                SetupTrial.Upgrade.Check();
                Record("migrated");
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            TerminalUI terminal = menu ? CreateFromMenu() : CreateFromWindow();
            if (terminal == null)
            {
                throw new InvalidOperationException("The terminal could not be created.");
            }
            GameObject owner = terminal.gameObject;
            UIDocument document = owner.GetComponent<UIDocument>();
            if (document == null || document.panelSettings == null || document.panelSettings.themeStyleSheet == null)
            {
                throw new InvalidOperationException("The terminal needs a themed document.");
            }
            using (SerializedObject serialized = new(terminal))
            {
                UnityEngine.Object fonts = serialized.FindProperty("_fontPack").objectReferenceValue;
                if (fonts == null || !string.Equals(fonts.name, "JetBrains Mono", StringComparison.Ordinal) || serialized.FindProperty("_themePack").objectReferenceValue == null)
                {
                    throw new InvalidOperationException("Expected JetBrains Mono and a theme pack.");
                }
            }
#if ENABLE_INPUT_SYSTEM
            PlayerInput player = owner.GetComponent<PlayerInput>();
            TerminalPlayerInputController controller = owner.GetComponent<TerminalPlayerInputController>();
            if (
                player == null
                || player.actions == null
                || player.actions.FindActionMap(player.defaultActionMap) == null
                || controller == null
                || controller.terminal != terminal
                || !controller.enabled
                || owner.GetComponent<TerminalKeyboardController>() != null
            )
            {
                throw new InvalidOperationException("Input System was not configured.");
            }
#else
            TerminalKeyboardController keyboard = owner.GetComponent<TerminalKeyboardController>();
            if (keyboard == null || !keyboard.enabled || keyboard.terminal != terminal)
            {
                throw new InvalidOperationException("Legacy input was not configured.");
            }
#endif
            Record("configured");
            new GameObject("First run").AddComponent<FirstRunProbe>();
            if (!EditorSceneManager.SaveScene(terminal.gameObject.scene, "Assets/FirstRun.unity"))
            {
                throw new InvalidOperationException("Could not save the new scene.");
            }
            EditorApplication.EnterPlaymode();
        }

        private static TerminalUI CreateFromMenu()
        {
            if (!EditorApplication.ExecuteMenuItem("GameObject/DxTerminal/Terminal"))
            {
                throw new InvalidOperationException("The terminal menu item is missing.");
            }
            GameObject owner = Selection.activeGameObject;
            if (owner == null || !owner.TryGetComponent(out TerminalUI terminal) || terminal.windowAnchor != TerminalAnchor.Auto)
            {
                throw new InvalidOperationException("The menu did not select a new terminal with automatic placement.");
            }
            Record("menu");
            return terminal;
        }

        private static TerminalUI CreateFromWindow()
        {
            Type setup = Type.GetType("WallstopStudios.DxCommandTerminal.Editor.TerminalSetupWindow, WallstopStudios.DxCommandTerminal.Editor", true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo open = setup.GetMethod("Open", BindingFlags.Static | BindingFlags.NonPublic);
            MenuItem menu = open?.GetCustomAttribute<MenuItem>();
            if (menu == null || menu.validate || !string.Equals(menu.menuItem, "Tools/DxTerminal/Setup...", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The setup menu is missing.");
            }

            // The CI desktop cannot create a native window. Run the command behind the button offscreen.
            EditorWindow window = (EditorWindow)ScriptableObject.CreateInstance(setup);
            TerminalUI created;
            try
            {
                setup.GetMethod("CreateGUI", flags).Invoke(window, Array.Empty<object>());
                if (window.rootVisualElement.Q<Button>("CreateTerminal") == null)
                {
                    throw new InvalidOperationException("The setup action is missing.");
                }
                Record("setup-offscreen");
                setup.GetMethod("SelectTheme", flags).Invoke(window, new object[] { 2 });
                setup.GetMethod("SelectAnchor", flags).Invoke(window, new object[] { TerminalAnchor.Bottom });
                created = (TerminalUI)setup.GetMethod("CreateTerminal", flags).Invoke(window, Array.Empty<object>());
            }
            finally
            {
                if (window != null)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }
            }
            GameObject owner = Selection.activeGameObject;
            if (created == null || owner != created.gameObject)
            {
                throw new InvalidOperationException("Setup did not select its new terminal.");
            }
            TerminalUI terminal = owner.GetComponent<TerminalUI>();
            if (
                owner.GetComponent<CommandPaletteUI>() == null
                || terminal.windowAnchor != TerminalAnchor.Bottom
                || !string.Equals(terminal.CurrentTheme, "phosphor-theme", StringComparison.Ordinal)
            )
            {
                throw new InvalidOperationException("Setup window choices were lost.");
            }
            if (!Array.Exists(PlayerSettings.GetPreloadedAssets(), value =>
                {
                    return value is TerminalSettings;
                }))
            {
                throw new InvalidOperationException("Default session settings were not preloaded.");
            }
            return terminal;
        }

        private static void Render(VisualElement root)
        {
            IPanel panel = root.panel;
            Type type = panel.GetType();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            MethodInfo repaint = type.GetMethod("Repaint", flags, null, new[] { typeof(Event) }, null);
            MethodInfo render = type.GetMethod("Render", flags, null, Type.EmptyTypes, null);
            for (int i = 0; i < 3; ++i)
            {
                repaint.Invoke(panel, new object[] { new Event { type = EventType.Repaint } });
                render.Invoke(panel, Array.Empty<object>());
            }
        }

        private static void Finish(RenderTexture target, VisualElement root)
        {
            Render(root);
            ScrollView log = root.Q<ScrollView>("LogScrollView");
            bool found = false;
            string observed = string.Empty;
            foreach (TextField field in log.Query<TextField>().ToList())
            {
                observed += $"\n{field.value} {field.visible} {field.worldBound}";
                if (string.Equals(field.value, "Hello from the game!", StringComparison.Ordinal) && field.visible && field.worldBound.Overlaps(log.contentViewport.worldBound))
                {
                    found = true;
                }
            }
            if (!found)
            {
                throw new InvalidOperationException($"Custom command output is missing from the visible log. {log.contentViewport.worldBound} {observed}");
            }

            Record("visible");
            RenderTexture.active = target;
            Texture2D pixels = new(target.width, target.height, TextureFormat.RGB24, false);
            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            pixels.Apply();
            File.WriteAllBytes(Path.Combine(Project, "result.png"), pixels.EncodeToPNG());
            RenderTexture.active = null;
        }

        private IEnumerator Start()
        {
            Record("playing");
            yield return null;
            TerminalUI terminal = TerminalUI.Instance;
            UIDocument document = terminal.GetComponent<UIDocument>();
            RenderTexture target = new(1280, 720, 24);
            target.Create();
            document.panelSettings.targetTexture = target;
            terminal.SetState(TerminalState.OpenFull);
            yield return new WaitForSecondsRealtime(0.5f);
            VisualElement root = document.rootVisualElement;
            Render(root);
            TextField input = root.Q<TextField>("CommandInput");
            if (input == null || input.layout.height <= 0f)
            {
                throw new InvalidOperationException("Command input missing.");
            }

            input.value = "hello-game";
            yield return null;
            terminal.EnterCommand();
            Record("submitted");
            yield return new WaitForSecondsRealtime(0.5f);
            Finish(target, root);
            document.panelSettings.targetTexture = null;
            target.Release();
            EditorApplication.Exit(File.Exists(Path.Combine(Project, "failure.txt")) ? 7 : 0);
        }

        private static void ExitWithError()
        {
            EditorApplication.Exit(7);
        }

        private void OnEnable()
        {
            Application.logMessageReceived += CheckErrors;
        }

        private void OnDisable()
        {
            Application.logMessageReceived -= CheckErrors;
        }

        private static void CheckErrors(string message, string trace, LogType type)
        {
            if (type is LogType.Error or LogType.Assert or LogType.Exception)
            {
                Record("error");
                File.AppendAllText(Path.Combine(Project, "failure.txt"), $"{type} {message}\n{trace}\n");
                EditorApplication.delayCall += ExitWithError;
            }
        }
    }
}
#endif
