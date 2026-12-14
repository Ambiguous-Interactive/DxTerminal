namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using System.Collections.Generic;
    using Themes;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;

    [CustomEditor(typeof(TerminalFontPack))]
    public sealed class TerminalFontPackEditor : Editor
    {
        internal static void Remove(List<Font> fonts, FontType selected)
        {
            fonts.RemoveAll(font =>
            {
                return Matches(font, selected);
            });
        }

        private static bool Matches(Font font, FontType selected)
        {
            if (font == null || selected == default)
            {
                return false;
            }
            string name = font.name;
            int longest = 0;
            FontType match = default;
            foreach (FontType type in TerminalFontPackEditor_FontTypeHelpers.Values)
            {
                string suffix = type.GetName();
                if (type != default && longest < suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    match = type;
                    longest = suffix.Length;
                }
            }
            return match != default && selected.HasFlagNoAlloc(match);
        }

        public override VisualElement CreateInspectorGUI()
        {
            TerminalFontPack pack = (TerminalFontPack)target;
            pack._fonts ??= new();
            VisualElement root = TerminalEditorControls.Inspector("Font pack", "Terminal typefaces");
            TerminalPackControls<Font> controls = new(
                root,
                serializedObject,
                nameof(TerminalFontPack._fonts),
                () =>
                {
                    return pack._fonts;
                },
                font =>
                {
                    return true;
                }
            );
            SerializedProperty fallback = serializedObject.FindProperty("_emojiFallback");
            if (fallback != null)
            {
                TerminalEditorControls.Field(
                    root,
                    "Symbols",
                    new ObjectField
                    {
                        objectType = typeof(Font),
                        allowSceneObjects = false,
                        bindingPath = fallback.propertyPath,
                    }
                );
            }
            Foldout load = TerminalEditorControls.Section(root, "Add fonts");
            EnumFlagsField include = new(default(FontType));
            TerminalEditorControls.Field(load, "Styles", include);
            load.Add(TerminalEditorStyles.Text("Leave empty to include all fonts.", "dx-detail"));
            controls.AddFolders(load, font =>
            {
                FontType selected = (FontType)include.value;
                return selected == default || Matches(font, selected);
            });
            Foldout remove = TerminalEditorControls.Section(root, "Remove fonts", false);
            EnumFlagsField exclude = new(default(FontType));
            TerminalEditorControls.Field(remove, "Styles", exclude);
            Button action = new(() =>
            {
                controls.Change("Remove font styles", fonts =>
                {
                    Remove(fonts, (FontType)exclude.value);
                });
            })
            {
                name = "RemoveStyles",
                text = "Remove selected styles",
            };
            action.SetEnabled(false);
            exclude.RegisterValueChangedCallback(evt =>
            {
                action.SetEnabled((FontType)evt.newValue != default);
            });
            remove.Add(action);
            return root;
        }

        [Flags]
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum FontType
        {
            [Obsolete("Use default for an empty font selection")]
            None = 0,
            Normal = 1 << 0,
            Bold = 1 << 1,
            Italic = 1 << 2,
            BoldItalic = 1 << 3,
            ExtraBold = 1 << 4,
            ExtraBoldItalic = 1 << 5,
            ExtraLight = 1 << 6,
            ExtraLightItalic = 1 << 7,
            Light = 1 << 8,
            LightItalic = 1 << 9,
            Medium = 1 << 10,
            MediumItalic = 1 << 11,
            SemiBold = 1 << 12,
            SemiBoldItalic = 1 << 13,
            Thin = 1 << 14,
            ThinItalic = 1 << 15,
            Black = 1 << 16,
            BlackItalic = 1 << 17,
            Regular = 1 << 18,
            Variable = 1 << 19,
            Monospace = 1 << 20,
            Condensed = 1 << 21,
            CondensedBold = 1 << 22,
            CondensedExtraBold = 1 << 23,
            CondensedExtraLight = 1 << 24,
            CondensedLight = 1 << 25,
            CondensedMedium = 1 << 26,
            CondensedSemiBold = 1 << 27,
            CondensedThin = 1 << 28,
            VariableFont_wght = 1 << 29,
            VariableFont_width = 1 << 30,
        }
    }
#endif
}
