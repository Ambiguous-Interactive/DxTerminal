namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using System.Collections.Generic;
    using Helper;
    using Themes;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine.UIElements;

    [CustomEditor(typeof(TerminalThemePack))]
    public sealed class TerminalThemePackEditor : Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            TerminalThemePack pack = (TerminalThemePack)target;
            pack._themes ??= new();
            pack._themeNames ??= new();
            VisualElement root = TerminalEditorControls.Inspector("Theme pack", "Terminal style sheets");
            List<StyleSheet> snapshot = new(pack._themes);
            TerminalPackControls<StyleSheet> controls = new(
                root,
                serializedObject,
                nameof(TerminalThemePack._themes),
                () =>
                {
                    return pack._themes;
                },
                sheet =>
                {
                    string[] entries = TerminalThemeStyleSheetHelper.ReadThemes(sheet);
                    return entries == null ? null : 0 < entries.Length;
                },
                Reindex
            );
            controls.AddFolders(TerminalEditorControls.Section(root, "Add themes"));
            Foldout preview = TerminalEditorControls.Section(root, "Themes");
            VisualElement names = new();
            preview.Add(
                new Button(() =>
                {
                    Undo.RecordObject(pack, "Update theme names");
                    Reindex();
                    serializedObject.Update();
                    ShowNames();
                })
                {
                    text = "Update names",
                }
            );
            preview.Add(names);
            ShowNames();
            names.TrackSerializedObjectValue(serializedObject, current =>
            {
                if (Changed())
                {
                    Reindex();
                }
                ShowNames();
            });
            return root;

            void ShowNames()
            {
                names.Clear();
                string dxPath = AssetDatabase.GUIDToAssetPath("f91b1cb8eed046f798ba3f03fcc82e80");
                Dictionary<string, string> ratings =
                    pack._themes.Count == 1 && !string.IsNullOrEmpty(dxPath) && string.Equals(AssetDatabase.GetAssetPath(pack._themes[0]), dxPath, StringComparison.Ordinal)
                        ? ClassicThemeContrast.ReadDxVerdicts()
                        : null;
                string[] labels = TerminalUIEditor.FriendlyThemeNames(pack);
                for (int i = 0; i < labels.Length; ++i)
                {
                    string label = labels[i];
                    if (ratings != null && pack._themeNames[i] != null && ratings.TryGetValue(pack._themeNames[i], out string verdict))
                    {
                        label = $"{label} · {verdict}";
                    }
                    names.Add(TerminalEditorStyles.Text(label, "dx-message"));
                }
            }

            bool Changed()
            {
                int count = snapshot.Count;
                if (count != pack._themes.Count)
                {
                    return true;
                }
                for (int i = 0; i < count; ++i)
                {
                    if (snapshot[i] != pack._themes[i])
                    {
                        return true;
                    }
                }
                return false;
            }

            void Reindex()
            {
                snapshot.Clear();
                snapshot.AddRange(pack._themes);
                HashSet<string> unique = new(StringComparer.OrdinalIgnoreCase);
                List<string> discovered = new();
                foreach (StyleSheet sheet in snapshot)
                {
                    string[] entries = TerminalThemeStyleSheetHelper.ReadThemes(sheet);
                    if (entries == null)
                    {
                        return;
                    }

                    foreach (string theme in entries)
                    {
                        if (unique.Add(theme))
                        {
                            discovered.Add(theme);
                        }
                    }
                }
                pack._themeNames = discovered;
                EditorUtility.SetDirty(pack);
            }
        }
    }
#endif
}
