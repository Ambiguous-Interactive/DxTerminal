#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System.Collections.Generic;
    using System.IO;
    using UI;
    using UnityEditor;
    using UnityEditor.PackageManager.UI;
    using UnityEngine;
    using UnityEngine.UIElements;
    using PackageInfo = UnityEditor.PackageManager.PackageInfo;

    internal sealed class TerminalSetupWindow : EditorWindow
    {
        private static readonly string[] ThemeClasses = { "dx-dark-theme", "dx-paper-theme", "phosphor-theme", "dx-high-contrast-theme" };
        private static readonly string[] ThemeLabels = { "Dx Dark", "Dx Paper", "Phosphor", "High Contrast" };

        [SerializeField]
        private TerminalAnchor _anchor = TerminalAnchor.Auto;

        [SerializeField]
        private int _theme;

        [SerializeField]
        private bool _quickLaunch = true;

        [SerializeField]
        private bool _importSamples;

        private Label _anchorNote;
        private VisualElement _anchors;

        internal static bool CanImportCommands(string displayName, bool imported, string importPath)
        {
            return string.Equals(displayName, "Typed Command Builder Examples", System.StringComparison.Ordinal)
                && !imported
                && !string.IsNullOrWhiteSpace(importPath)
                && !Directory.Exists(importPath)
                && !File.Exists(importPath);
        }

        [MenuItem("Tools/DxTerminal/Setup...")]
        private static void Open()
        {
            TerminalSetupWindow window = GetWindow<TerminalSetupWindow>(true, "DxTerminal Setup");
            window.minSize = new Vector2(300, 340);
        }

        private static Sample? AvailableSamples()
        {
            PackageInfo package = PackageInfo.FindForAssembly(typeof(TerminalUI).Assembly);
            if (package == null)
            {
                return null;
            }
            foreach (Sample sample in Sample.FindByPackage(package.name, package.version))
            {
                if (CanImportCommands(sample.displayName, sample.isImported, sample.importPath))
                {
                    return sample;
                }
            }

            return null;
        }

        internal void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            root.Clear();
            TerminalEditorStyles.Apply(root);
            root.Add(TerminalEditorStyles.Header("DxTerminal Setup", "Add a terminal to the open scene"));

            ScrollView content = new();
            content.AddToClassList("dx-editor-body");
            root.Add(content);
            content.Add(TerminalEditorStyles.Text("Placement", "dx-heading"));
            _anchors = new VisualElement();
            _anchors.AddToClassList("dx-row");
            content.Add(_anchors);
            AddAnchor(TerminalAnchor.Top, "Top");
            AddAnchor(TerminalAnchor.Bottom, "Bottom");
            AddAnchor(TerminalAnchor.Auto, "Auto");
            _anchorNote = TerminalEditorStyles.Text(string.Empty, "dx-detail");
            content.Add(_anchorNote);
            SelectAnchor(_anchor);

            Toggle quick = new()
            {
                name = "QuickLaunch",
                text = "Also add Quick launch",
                value = _quickLaunch,
            };
            quick.RegisterValueChangedCallback(evt =>
            {
                _quickLaunch = evt.newValue;
            });
            content.Add(quick);

            content.Add(TerminalEditorStyles.Text("Theme", "dx-heading"));
            _theme = Mathf.Clamp(_theme, 0, ThemeClasses.Length - 1);
            DropdownField theme = new(new List<string>(ThemeLabels), _theme) { name = "Theme" };
            content.Add(theme);
            VisualElement preview = new() { name = "ThemePreview" };
            preview.AddToClassList("dx-preview");
            preview.AddToClassList(ThemeClasses[_theme]);
            preview.Add(TerminalEditorStyles.Text("› heal 50 ally", "dx-preview-command"));
            preview.Add(TerminalEditorStyles.Text("Restored 50 health", "dx-preview-output"));
            content.Add(preview);
            theme.RegisterValueChangedCallback(evt =>
            {
                SelectTheme(theme.index);
            });

            content.Add(TerminalEditorStyles.Text("Project", "dx-heading"));
            content.Add(
                new Button(() =>
                {
                    SettingsService.OpenProjectSettings("Project/DxTerminal");
                })
                {
                    text = "Open project settings",
                }
            );
            bool available = AvailableSamples().HasValue;
            _importSamples &= available;
            Toggle samples = new()
            {
                name = "Samples",
                text = "Import sample commands",
                value = _importSamples,
            };
            samples.SetEnabled(available);
            samples.RegisterValueChangedCallback(evt =>
            {
                _importSamples = evt.newValue;
            });
            content.Add(samples);
            content.Add(TerminalEditorStyles.Text(available ? "Includes 10 examples in Assets/Samples." : "No new samples to import.", "dx-detail"));

            VisualElement footer = new();
            footer.AddToClassList("dx-editor-footer");
            footer.Add(new Button(Close) { text = "Cancel" });
            Button create = new(() =>
            {
                CreateTerminal();
                Close();
            })
            {
                name = "CreateTerminal",
                text = "Create terminal",
            };
            create.AddToClassList("dx-primary");
            footer.Add(create);
            root.Add(footer);
        }

        internal void SelectTheme(int index)
        {
            VisualElement preview = rootVisualElement.Q("ThemePreview");
            preview.RemoveFromClassList(ThemeClasses[_theme]);
            _theme = Mathf.Clamp(index, 0, ThemeClasses.Length - 1);
            rootVisualElement.Q<DropdownField>("Theme").SetValueWithoutNotify(ThemeLabels[_theme]);
            preview.AddToClassList(ThemeClasses[_theme]);
        }

        internal void SelectAnchor(TerminalAnchor anchor)
        {
            _anchor = anchor;
            foreach (VisualElement button in _anchors.Children())
            {
                button.EnableInClassList("dx-selected", (TerminalAnchor)button.userData == anchor);
            }

            _anchorNote.text = anchor switch
            {
                TerminalAnchor.Top => "Open from the top of the screen.",
                TerminalAnchor.Bottom => "Open as a bottom sheet.",
                _ => "Use a bottom sheet on narrow screens.",
            };
        }

        internal TerminalUI CreateTerminal()
        {
            TerminalSettingsProvider.GetOrCreate();
            TerminalUI terminal = TerminalSetup.Create(null, _anchor, ThemeClasses[_theme], _quickLaunch);
            if (_importSamples && AvailableSamples() is Sample sample && !sample.Import(Sample.ImportOptions.None))
            {
                Debug.LogWarning("Unity could not import the DxTerminal examples. Use Package Manager > DxTerminal > Samples to try again.");
            }
            return terminal;
        }

        private void AddAnchor(TerminalAnchor anchor, string label)
        {
            Button button = new(() =>
            {
                SelectAnchor(anchor);
            })
            {
                text = label,
                name = label,
                userData = anchor,
            };
            button.AddToClassList("dx-segment");
            _anchors.Add(button);
        }
    }
}
#endif
