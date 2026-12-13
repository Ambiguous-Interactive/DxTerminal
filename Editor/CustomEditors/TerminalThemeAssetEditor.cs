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

        private static (VisualElement Swatch, Label Hex) AddRolePicker(VisualElement row, string role, ColorField picker)
        {
            // Keep the bound ColorField as the input target across both IMGUI and UI Toolkit implementations.
            picker.showEyeDropper = false;
            picker.AddToClassList("dx-role-picker");
            VisualElement swatch = new() { name = $"{role}-swatch", pickingMode = PickingMode.Ignore };
            swatch.AddToClassList("dx-role-swatch");
            picker.hierarchy.Add(swatch);
            row.Add(picker);
            Label hex = TerminalEditorStyles.Text(string.Empty, "dx-hex");
            hex.name = $"{role}-hex";
            row.Add(hex);
            return (swatch, hex);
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

            bool single = !serializedObject.isEditingMultipleObjects;
            VisualElement layout = new();
            layout.AddToClassList("dx-theme-layout");
            root.Add(layout);
            TerminalThemePreview preview = null;
            if (single)
            {
                preview = new TerminalThemePreview();
                layout.Add(preview);
                layout.RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    layout.EnableInClassList("dx-theme-layout--wide", 640f <= evt.newRect.width);
                });
            }

            Foldout table = TerminalEditorControls.Section(layout, "Color roles");
            Dictionary<string, (Label Wcag, Label Apca, Label Status)> cells = new(StringComparer.Ordinal);
            Dictionary<string, (VisualElement Swatch, Label Hex)> values = new(StringComparer.Ordinal);
            HashSet<string> measured = new(StringComparer.Ordinal);
            List<VisualElement> backgrounds = new();
            if (single)
            {
                foreach ((string foreground, _, _) in ThemeContrast.Pairs)
                {
                    measured.Add(foreground);
                }
                VisualElement header = TerminalEditorControls.Row(table, "Role");
                header.Add(TerminalEditorStyles.Text("Color", "dx-field"));
                header.Add(TerminalEditorStyles.Text("WCAG", "dx-metric"));
                header.Add(TerminalEditorStyles.Text("APCA", "dx-metric"));
                header.Add(TerminalEditorStyles.Text("Result", "dx-result"));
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
                ColorField color = new()
                {
                    name = $"{role}-picker",
                    bindingPath = field.propertyPath,
                    tooltip = field.tooltip,
                };
                if (!single)
                {
                    color.AddToClassList("dx-field");
                    row.Add(color);
                    continue;
                }
                if (!measured.Contains(role))
                {
                    backgrounds.Add(row);
                }
                values.Add(role, AddRolePicker(row, role, color));
                Label wcag = TerminalEditorStyles.Text("—", "dx-metric");
                Label apca = TerminalEditorStyles.Text("—", "dx-metric");
                wcag.name = $"{role}-wcag";
                apca.name = $"{role}-apca";
                row.Add(wcag);
                row.Add(apca);
                Label status = TerminalEditorStyles.Text("—", "dx-result");
                status.name = $"{role}-result";
                row.Add(status);
                cells.Add(role, (wcag, apca, status));
            }

            if (!single)
            {
                table.Add(TerminalEditorStyles.Text("Select one theme to check contrast.", "dx-detail"));
                return root;
            }
            foreach (VisualElement row in backgrounds)
            {
                row.BringToFront();
            }

            table.Add(
                TerminalEditorStyles.Text("Lowest WCAG result relative to its threshold. APCA shows lightness contrast (Lc) for the same pair. Hover for details.", "dx-detail")
            );
            Label verdict = TerminalEditorStyles.Text(string.Empty, "dx-status");
            preview.Add(verdict);
            Button repair = new() { name = "RepairContrast", text = "Repair failing roles" };
            /*
                In older panels the serialized object tracker can miss a
                ColorField change. Let the binding write first and coalesce
                picker changes until the next panel update. Keep the tracker
                for Undo and edits from other inspectors.
             */
            IVisualElementScheduledItem pending = null;
            table.RegisterCallback<ChangeEvent<Color>>(QueuePreview, TrickleDown.TrickleDown);
            repair.clicked += () =>
            {
                if (RepairContrast())
                {
                    Refresh(serializedObject);
                }
                else
                {
                    verdict.text = "No colors changed. Adjust the backgrounds, opacity or saturation and try again.";
                }
            };
            preview.Add(repair);
            Refresh(serializedObject);
            verdict.TrackSerializedObjectValue(serializedObject, Refresh);
            return root;

            void QueuePreview(ChangeEvent<Color> evt)
            {
                if (pending == null)
                {
                    pending = table.schedule.Execute(RefreshAfterBinding);
                }
                else
                {
                    pending.ExecuteLater(0);
                }
            }

            void RefreshAfterBinding()
            {
                if (this != null && asset != null)
                {
                    Refresh(serializedObject);
                }
            }

            void Refresh(SerializedObject current)
            {
                pending?.Pause();
                IReadOnlyDictionary<string, Color> colors = asset.ReadRoleColors();
                preview.Apply(colors);
                foreach (KeyValuePair<string, Color> pair in colors)
                {
                    (VisualElement swatch, Label hex) = values[pair.Key];
                    Color color = pair.Value;
                    hex.text = "#" + (color.a < 1f ? ColorUtility.ToHtmlStringRGBA(color) : ColorUtility.ToHtmlStringRGB(color));
                    // Show the source RGB independent of the editor skin. Translucent roles include alpha in the value.
                    color.a = 1f;
                    swatch.style.backgroundColor = color;
                }

                int failures = 0;
                foreach (KeyValuePair<string, RoleContrast> pair in RoleContrast.Measure(colors))
                {
                    RoleContrast result = pair.Value;
                    (Label wcag, Label apca, Label status) = cells[pair.Key];
                    bool fails = result.Ratio < result.Minimum;
                    if (fails)
                    {
                        ++failures;
                    }
                    status.text = fails ? "Fail" : "Pass";
                    status.EnableInClassList("dx-pass", !fails);
                    status.EnableInClassList("dx-fail", fails);
                    wcag.EnableInClassList("dx-fail", fails);
                    wcag.text = FormattableString.Invariant($"{result.Ratio:F2}");
                    apca.text = FormattableString.Invariant($"{result.Lightness:+0;-0;0}");
                    status.tooltip =
                        apca.tooltip =
                        wcag.tooltip =
                            FormattableString.Invariant($"{pair.Key} on {result.Background} over {result.Backdrop}. Minimum {result.Minimum:F1}:1.");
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
