#if UNITY_EDITOR
namespace FirstRun
{
    using System;
    using System.Collections;
    using System.IO;
    using System.Reflection;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxCommandTerminal.Input;
    using WallstopStudios.DxCommandTerminal.Themes;
    using WallstopStudios.DxCommandTerminal.UI;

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
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            TerminalUI terminal = ObjectFactory.AddComponent<TerminalUI>(new GameObject("DxTerminal"));
            UIDocument document = terminal.GetComponent<UIDocument>();
            if (document != null && document.panelSettings == null)
            {
                Record("missingPanel");
                // install.md step 2. Record this as a failure even if manual wiring works.
                document.panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Packages/com.wallstop-studios.dxcommandterminal/Styles/TerminalSettings.asset");
            }

            if (document == null || document.panelSettings == null || document.panelSettings.themeStyleSheet == null)
            {
                throw new InvalidOperationException("The terminal needs a themed document.");
            }

            using (SerializedObject serialized = new(terminal))
            {
                SerializedProperty fontPack = serialized.FindProperty("_fontPack");
                if (fontPack.objectReferenceValue == null)
                {
                    Record("missingFont");
                    fontPack.objectReferenceValue = AssetDatabase.LoadAssetAtPath<TerminalFontPack>("Packages/com.wallstop-studios.dxcommandterminal/Packs/Fonts/Minimal.asset");
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            if (!terminal.TryGetComponent(out TerminalKeyboardController keyboard))
            {
                Record("missingKeyboard");
                keyboard = ObjectFactory.AddComponent<TerminalKeyboardController>(terminal.gameObject);
            }

            if (keyboard == null || !keyboard.enabled)
            {
                throw new InvalidOperationException("The combined input project needs a keyboard controller.");
            }

            Record("configured");
            new GameObject("First run").AddComponent<FirstRunProbe>();
            if (!EditorSceneManager.SaveScene(terminal.gameObject.scene, "Assets/FirstRun.unity"))
            {
                throw new InvalidOperationException("Could not save the new scene.");
            }
            EditorApplication.EnterPlaymode();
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
                if (string.Equals(field.value, "T6 command ran", StringComparison.Ordinal) && field.visible && field.worldBound.Overlaps(log.contentViewport.worldBound))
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

            input.value = "t6-check";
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
