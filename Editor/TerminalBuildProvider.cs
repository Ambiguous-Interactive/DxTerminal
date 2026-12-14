#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using Backend;
    using CustomEditors;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class TerminalBuildProvider : SettingsProvider
    {
        internal const string SettingsPath = "Project/DxTerminal/Build profiles";

        private VisualElement _content;
        private SerializedObject _profile;
        private Undo.UndoRedoCallback _onUndo;

        private TerminalBuildProvider()
            : base(SettingsPath, SettingsScope.Project, new[] { "build", "profile", "release", "tiers", "strip", "player" }) { }

        [SettingsProvider]
        internal static SettingsProvider Create()
        {
            return new TerminalBuildProvider();
        }

        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            TerminalSettings settings = TerminalSettingsProvider.GetOrCreate();
            ScrollView scroll = new();
            _content = scroll;
            rootElement.Add(scroll);
            VisualElement top = TerminalEditorControls.Inspector("Build profiles", "Project settings");
            scroll.Add(top);
            ObjectField selector = new() { objectType = typeof(TerminalBuildProfile), allowSceneObjects = false };
            TerminalEditorControls.Field(top, "Active profile", selector);
            Button duplicate = new(() =>
            {
                TerminalBuildProfile copy = settings.buildProfile == null ? ScriptableObject.CreateInstance<TerminalBuildProfile>() : Object.Instantiate(settings.buildProfile);
                string path = AssetDatabase.GenerateUniqueAssetPath("Assets/DxTerminal Build Profile.asset");
                AssetDatabase.CreateAsset(copy, path);
                if (AssetDatabase.Contains(copy))
                {
                    selector.value = copy;
                }
                else
                {
                    Object.DestroyImmediate(copy);
                }
            });
            top.Add(duplicate);
            VisualElement body = new();
            TerminalEditorStyles.Apply(body);
            scroll.Add(body);
            selector.RegisterValueChangedCallback(evt =>
            {
                Undo.RecordObject(settings, "Select terminal build profile");
                settings.buildProfile = (TerminalBuildProfile)evt.newValue;
                EditorUtility.SetDirty(settings);
                Refresh();
            });
            _onUndo = Refresh;
            Undo.undoRedoPerformed += _onUndo;
            Refresh();

            void Refresh()
            {
                body.Unbind();
                body.Clear();
                _profile?.Dispose();
                _profile = null;
                TerminalBuildProfile profile = settings.buildProfile;
                selector.SetValueWithoutNotify(profile);
                if (profile == null)
                {
                    duplicate.text = "Create recommended profile";
                    top.tooltip = "Create an asset in this project's Assets folder.";
                    body.Add(TerminalEditorStyles.Text("No profile selected. All tiers and the UI stay enabled.", "dx-detail"));
                    return;
                }

                duplicate.text = "Duplicate profile";
                _profile = new SerializedObject(profile);
                VisualElement editor = TerminalBuildProfileEditor.Fields(_profile);
                body.Add(editor);
                editor.SetEnabled(AssetDatabase.IsOpenForEdit(profile));
                editor.Bind(_profile);
            }
        }

        public override void OnDeactivate()
        {
            Undo.undoRedoPerformed -= _onUndo;
            _onUndo = null;
            _content?.Unbind();
            _content?.RemoveFromHierarchy();
            _content = null;
            _profile?.Dispose();
            _profile = null;
        }
    }
}
#endif
