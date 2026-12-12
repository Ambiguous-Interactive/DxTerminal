namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Helper;
    using Themes;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    [CustomEditor(typeof(TerminalThemeAsset))]
    [CanEditMultipleObjects]
    internal sealed class TerminalThemeAssetEditor : UnityEditor.Editor
    {
        private const string ConvertMenu = "Assets/DxTerminal/Convert Legacy Theme";

        [MenuItem("Assets/Create/DxTerminal/Theme Asset", false, 1_111_124)]
        private static void CreateAsset()
        {
            ProjectWindowUtil.CreateAsset(TerminalThemeAsset.CreateSemantic(), "NewTerminalTheme.asset");
        }

        [MenuItem(ConvertMenu, true)]
        private static bool CanConvertLegacyTheme()
        {
            return Selection.objects.Length == 1
                && Selection.activeObject is TerminalThemeAsset asset
                && asset != null
                && !asset.UsesSemanticRoles
                && AssetDatabase.IsMainAsset(asset);
        }

        [MenuItem(ConvertMenu)]
        private static void ConvertLegacyTheme()
        {
            if (!CanConvertLegacyTheme())
            {
                return;
            }

            ConvertAsset((TerminalThemeAsset)Selection.activeObject);
        }

        private static void ConvertAsset(TerminalThemeAsset source)
        {
            string sourcePath = AssetDatabase.GetAssetPath(source);
            // Installed packages can be read-only. Put copies in the project's Assets folder.
            string folder = sourcePath.StartsWith("Assets/", StringComparison.Ordinal) ? sourcePath[..sourcePath.LastIndexOf('/')] : "Assets";
            string stem = $"{folder}/{Path.GetFileNameWithoutExtension(sourcePath)} Semantic";
            string assetPath = stem + ".asset";
            for (int suffix = 1; !IsAvailable(assetPath) || !IsAvailable(Path.ChangeExtension(assetPath, ".uss")); ++suffix)
            {
                assetPath = FormattableString.Invariant($"{stem} {suffix}.asset");
            }

            TerminalThemeAsset converted = source.CreateSemanticCopy();
            converted.name = Path.GetFileNameWithoutExtension(assetPath);
            AssetDatabase.CreateAsset(converted, assetPath);
            Selection.activeObject = converted;
        }

        private static bool IsAvailable(string path)
        {
            return !File.Exists(path) && string.Equals(path, AssetDatabase.GenerateUniqueAssetPath(path), StringComparison.Ordinal);
        }

        public override VisualElement CreateInspectorGUI()
        {
            TerminalThemeAsset asset = (TerminalThemeAsset)target;
            VisualElement root = TerminalEditorControls.Inspector("Theme", asset.UsesSemanticRoles ? "Semantic color roles" : "Legacy colors");
            SerializedProperty mode = serializedObject.FindProperty(TerminalThemeAsset.SemanticFlagPropertyName);
            if (mode.hasMultipleDifferentValues)
            {
                root.Add(TerminalEditorStyles.Text("Select themes that use the same color fields.", "dx-message"));
                return root;
            }

            if (!asset.UsesSemanticRoles)
            {
                Button convert = new(() =>
                {
                    ConvertAsset(asset);
                })
                {
                    name = "ConvertLegacy",
                    text = "Convert legacy theme…",
                    tooltip = "Create a semantic copy and keep the original asset.",
                };
                convert.SetEnabled(!serializedObject.isEditingMultipleObjects && AssetDatabase.IsMainAsset(asset));
                root.Add(convert);
                SerializedProperty entry = serializedObject.GetIterator();
                bool enter = true;
                while (entry.NextVisible(enter))
                {
                    enter = false;
                    if (entry.propertyType == SerializedPropertyType.Color)
                    {
                        TerminalEditorControls.Field(root, entry.displayName, new ColorField { bindingPath = entry.propertyPath, tooltip = entry.tooltip });
                    }
                }
                return root;
            }

            Foldout table = TerminalEditorControls.Section(root, "Color roles");
            bool single = !serializedObject.isEditingMultipleObjects;
            Dictionary<string, (Label Wcag, Label Apca)> cells = new(StringComparer.Ordinal);
            if (single)
            {
                VisualElement header = TerminalEditorControls.Row(table, "Role");
                header.Add(TerminalEditorStyles.Text("Color", "dx-field"));
                header.Add(TerminalEditorStyles.Text("WCAG", "dx-metric"));
                header.Add(TerminalEditorStyles.Text("APCA", "dx-metric"));
            }

            SerializedProperty roles = serializedObject.FindProperty(TerminalThemeAsset.RolesPropertyName);
            SerializedProperty field = roles.Copy();
            int depth = roles.depth;
            bool first = true;
            while (field.NextVisible(first) && depth < field.depth)
            {
                first = false;
                if (field.propertyType != SerializedPropertyType.Color)
                {
                    continue;
                }
                string role = TerminalThemeAsset.KebabCase(field.name);
                VisualElement row = TerminalEditorControls.Row(table, role);
                ColorField color = new() { bindingPath = field.propertyPath, tooltip = field.tooltip };
                color.AddToClassList("dx-field");
                row.Add(color);
                if (single)
                {
                    Label wcag = TerminalEditorStyles.Text("—", "dx-metric");
                    Label apca = TerminalEditorStyles.Text("—", "dx-metric");
                    wcag.name = $"{role}-wcag";
                    apca.name = $"{role}-apca";
                    row.Add(wcag);
                    row.Add(apca);
                    cells.Add(role, (wcag, apca));
                }
            }

            if (!single)
            {
                table.Add(TerminalEditorStyles.Text("Select one theme to check contrast.", "dx-detail"));
                return root;
            }
            table.Add(
                TerminalEditorStyles.Text("Lowest WCAG result relative to its threshold. APCA shows lightness contrast (Lc) for the same pair. Hover for details.", "dx-detail")
            );
            Label verdict = TerminalEditorStyles.Text(string.Empty, "dx-status");
            root.Add(verdict);
            Button repair = new(() =>
            {
                if (RepairContrast())
                {
                    Refresh(serializedObject);
                }
                else
                {
                    verdict.text = "No colors changed. Adjust the backgrounds, opacity or saturation and try again.";
                }
            })
            {
                name = "RepairContrast",
                text = "Repair failing roles",
            };
            root.Add(repair);
            Refresh(serializedObject);
            verdict.TrackSerializedObjectValue(serializedObject, Refresh);
            return root;

            void Refresh(SerializedObject current)
            {
                int failures = 0;
                foreach (KeyValuePair<string, RoleContrast> pair in RoleContrast.Measure(asset.ReadRoleColors()))
                {
                    RoleContrast result = pair.Value;
                    (Label wcag, Label apca) = cells[pair.Key];
                    bool fails = result.Ratio < result.Minimum;
                    if (fails)
                    {
                        ++failures;
                    }
                    wcag.EnableInClassList("dx-fail", fails);
                    wcag.text = FormattableString.Invariant($"{result.Ratio:F2}");
                    apca.text = FormattableString.Invariant($"{result.Lightness:+0;-0;0}");
                    apca.tooltip = wcag.tooltip = FormattableString.Invariant($"{pair.Key} on {result.Background} over {result.Backdrop}. Minimum {result.Minimum:F1}:1.");
                }

                verdict.text = failures switch
                {
                    0 => "✓ Passes AA on black, gray and white.",
                    1 => "1 role needs more contrast.",
                    _ => $"{failures} roles need more contrast.",
                };
                repair.SetEnabled(failures != 0);
            }
        }

        internal bool RepairContrast()
        {
            if (serializedObject.isEditingMultipleObjects)
            {
                return false;
            }

            TerminalThemeAsset asset = (TerminalThemeAsset)target;
            Undo.RecordObject(asset, "Repair failing roles");
            if (!asset.RepairContrast())
            {
                return false;
            }
            EditorUtility.SetDirty(asset);
            serializedObject.Update();
            return true;
        }
    }
}
