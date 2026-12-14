#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using System;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    internal sealed class TerminalSettingsProvider : SettingsProvider
    {
        private const string AssetPath = "Assets/DxTerminalSettings.asset";

        private SerializedObject _serialized;
        private VisualElement _content;

        private TerminalSettingsProvider()
            : base("Project/DxTerminal", SettingsScope.Project, new[] { "DxTerminal", "console", "logs", "history", "hotkey", "watches", "hints" }) { }

        [SettingsProvider]
        internal static SettingsProvider Create()
        {
            return new TerminalSettingsProvider();
        }

        internal static TerminalSettings GetOrCreate(string preferredPath)
        {
            Object[] preloaded = PlayerSettings.GetPreloadedAssets();
            TerminalSettings settings = TerminalSettings.FindProjectDefault(preloaded);
            if (settings != null)
            {
                return settings;
            }

            settings = AssetDatabase.LoadAssetAtPath<TerminalSettings>(preferredPath);
            if (settings == null || !settings._projectDefault)
            {
                settings = ScriptableObject.CreateInstance<TerminalSettings>();
                settings._projectDefault = true;
                string path = AssetDatabase.GenerateUniqueAssetPath(preferredPath);
                AssetDatabase.CreateAsset(settings, path);
                if (!AssetDatabase.Contains(settings))
                {
                    Object.DestroyImmediate(settings);
                    throw new InvalidOperationException($"Could not create DxTerminal settings at {path}.");
                }
            }

            Array.Resize(ref preloaded, preloaded.Length + 1);
            preloaded[preloaded.Length - 1] = settings;
            PlayerSettings.SetPreloadedAssets(preloaded);
            return settings;
        }

        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            TerminalSettings settings = GetOrCreate(AssetPath);
            _serialized = new SerializedObject(settings);
            ScrollView content = new();
            content.style.flexGrow = 1f;
            content.style.paddingLeft = 12f;
            content.style.paddingRight = 12f;
            content.style.paddingBottom = 16f;
            Label heading = new("DxTerminal");
            heading.style.fontSize = 19f;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.marginTop = 8f;
            content.Add(heading);
            Label intro = new("These settings apply to the terminal and Quick launch. A settings asset on a component takes precedence.");
            intro.style.whiteSpace = WhiteSpace.Normal;
            intro.style.marginBottom = 8f;
            content.Add(intro);
            Button select = new(() =>
            {
                Selection.activeObject = settings;
                EditorGUIUtility.PingObject(settings);
            })
            {
                text = "Select settings asset",
                tooltip = AssetDatabase.GetAssetPath(settings),
            };
            select.style.alignSelf = Align.FlexStart;
            content.Add(select);
            using (SerializedProperty property = _serialized.GetIterator())
            {
                bool enterChildren = true;
                while (property.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (!string.Equals(property.propertyPath, "m_Script", StringComparison.Ordinal))
                    {
                        content.Add(new PropertyField(property.Copy()));
                    }
                }
            }
            rootElement.Add(content);
            content.Bind(_serialized);
            _content = content;
        }

        public override void OnDeactivate()
        {
            _content?.Unbind();
            _content?.RemoveFromHierarchy();
            _content = null;
            _serialized?.Dispose();
            _serialized = null;
        }
    }
}
#endif
