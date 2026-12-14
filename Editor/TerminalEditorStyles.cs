#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor
{
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class TerminalEditorStyles
    {
        private const string StylesGuid = "e07248d63e1e4bbaaf05eac8f12cd989";
        private const string DarkIconGuid = "a077f0b7796548258ad4777826ce0c29";
        private const string LightIconGuid = "5b65cb2658c642ccb2a610bf13c45b03";

        internal static void Apply(VisualElement root)
        {
            root.AddToClassList("dx-editor");
            root.EnableInClassList("dx-light", !EditorGUIUtility.isProSkin);
            StyleSheet sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(StylesGuid));
            if (sheet != null && !root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }
        }

        internal static VisualElement Header(string title, string subtitle)
        {
            VisualElement header = new();
            header.AddToClassList("dx-editor-header");
            string guid = EditorGUIUtility.isProSkin ? DarkIconGuid : LightIconGuid;
            Image mark = new() { image = AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid)) };
            mark.AddToClassList("dx-mark");
            header.Add(mark);
            VisualElement copy = new();
            copy.AddToClassList("dx-copy");
            copy.Add(Text(title, "dx-title"));
            copy.Add(Text(subtitle, "dx-detail"));
            header.Add(copy);
            return header;
        }

        internal static Label Text(string value, string className)
        {
            Label label = new(value);
            label.AddToClassList(className);
            return label;
        }
    }
}
#endif
