#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System.Collections;
    using System.Collections.Generic;
    using Backend;
    using DxCommandTerminal.Editor;
    using DxCommandTerminal.Editor.CustomEditors;
    using DxCommandTerminal.Editor.Helper;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEditor.SceneManagement;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.SceneManagement;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    public sealed class TerminalInspectorLayoutTests
    {
        internal static void AssertFits(VisualElement root, int width, int minimum = 16)
        {
            Assert.That(root.panel, Is.Not.Null);
            Assert.That(root.panel.contextType, Is.EqualTo(Application.isBatchMode ? ContextType.Player : ContextType.Editor));
            Assert.That(root.worldBound.height, Is.Positive, "The Inspector must have a real layout.");
            Assert.That(root.resolvedStyle.width, Is.EqualTo(width).Within(1));
            int measured = 0;
            root.Query<TextElement>()
                .ForEach(text =>
                {
                    if (string.IsNullOrWhiteSpace(text.text) || !Visible(text))
                    {
                        return;
                    }
                    ++measured;
                    Rect size = text.contentRect;
                    Assert.That(size.width, Is.Positive, text.text);
                    bool wrap = text.resolvedStyle.whiteSpace == WhiteSpace.Normal;
                    VisualElement.MeasureMode mode = wrap ? VisualElement.MeasureMode.AtMost : VisualElement.MeasureMode.Undefined;
                    Vector2 measuredSize = text.MeasureTextSize(text.text, size.width, mode, 0, VisualElement.MeasureMode.Undefined);
                    string reason = $"{width} px: {text.text} needs {measuredSize} in {size}.";
                    Assert.That(measuredSize.x, Is.LessThanOrEqualTo(size.width + 1.5f), reason);
                    Assert.That(measuredSize.y, Is.LessThanOrEqualTo(size.height + 1.5f), reason);
                    Assert.That(text.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax + 1f), reason);
                    Assert.That(text.worldBound.xMin, Is.GreaterThanOrEqualTo(root.worldBound.xMin - 1f), reason);
                });
            Assert.That(measured, Is.GreaterThanOrEqualTo(minimum), "No inspector text was measured.");
            root.Query<Image>(className: "unity-object-field-display__icon")
                .ForEach(icon =>
                {
                    if (Visible(icon) && icon.image != null)
                    {
                        Assert.That(icon.worldBound.width, Is.InRange(1f, 17f), "Object icon width");
                        Assert.That(icon.worldBound.height, Is.InRange(1f, 17f), "Object icon height");
                    }
                });
        }

        private static bool Visible(VisualElement element)
        {
            VisualElement target = element;
            while (element != null)
            {
                // A closed foldout can have children without a resolved layout. Its header is still visible.
                if (element is Foldout foldout && !foldout.value && foldout.contentContainer.Contains(target))
                {
                    return false;
                }
                if (element.style.display.value == DisplayStyle.None || element.resolvedStyle.display == DisplayStyle.None || element.resolvedStyle.visibility == Visibility.Hidden)
                {
                    return false;
                }
                element = element.parent;
            }
            return true;
        }

        private static IEnumerator CheckExpansion(VisualElement root, int width, string section, string caption, int minimum)
        {
            Foldout foldout = root.Q<Foldout>(section);
            Assert.That(foldout, Is.Not.Null, section);
            Label label = foldout
                .Query<Label>()
                .Where(candidate =>
                {
                    return string.Equals(candidate.text, caption, System.StringComparison.Ordinal);
                })
                .First();
            Assert.That(label, Is.Not.Null, caption);
            Assert.That(Visible(label), Is.False, caption);
            foldout.SetValueWithoutNotify(true);
            yield return null;
            yield return null;
            Assert.That(Visible(label), Is.True, caption);
            Assert.That(label.contentRect.width, Is.EqualTo(96f).Within(1f), caption);
            AssertFits(root, width, minimum);
            foldout.SetValueWithoutNotify(false);
        }

        [UnityTest]
        public IEnumerator RepairNoticeKeepsItsSpaceAboveAppearanceInAShortInspector()
        {
            Object previous = Selection.activeObject;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            TerminalUI terminal = TerminalSetup.Create(null);
            terminal._persistedFont = null;
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(terminal);
            Host host = ScriptableObject.CreateInstance<Host>();
            try
            {
                VisualElement contents = editor.CreateInspectorGUI();
                host.Mount();
                host.Surface.Add(contents);
                contents.Bind(editor.serializedObject);
                contents.style.height = 360;
                foreach (int width in new[] { 300, 360, 480, 552 })
                {
                    host.SetWidth(contents, width);
                    yield return null;
                    yield return null;
                    Button fix = contents.Q<Button>("FixAppearance");
                    VisualElement appearance = contents.Q("Appearance");
                    Assert.That(fix, Is.Not.Null);
                    Assert.That(fix.worldBound.height, Is.Positive);
                    Assert.That(fix.worldBound.yMax, Is.LessThanOrEqualTo(appearance.worldBound.yMin), $"Repair button at {width} px");
                    Assert.That(fix.parent.worldBound.yMax, Is.LessThanOrEqualTo(appearance.worldBound.yMin), $"Repair notice at {width} px");
                }
            }
            finally
            {
                host.Release();
                Object.DestroyImmediate(editor);
                Undo.RevertAllDownToGroup(group);
                if (terminal != null)
                {
                    Object.DestroyImmediate(terminal.gameObject);
                }
                Selection.activeObject = previous;
            }
        }

        [UnityTest]
        public IEnumerator TerminalInspectorFitsEachSupportedWidthAndBindsUndo()
        {
            Object previous = Selection.activeObject;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            TerminalUI terminal = TerminalSetup.Create(null);
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(terminal);
            Host host = ScriptableObject.CreateInstance<Host>();
            try
            {
                VisualElement contents = editor.CreateInspectorGUI();
                Assert.That(contents, Is.Not.Null, "Terminal UI needs a bound UI Toolkit Inspector.");
                Assert.That(contents.Q("Appearance"), Is.Not.Null);
                Assert.That(contents.Q("Layout"), Is.Not.Null);
                Assert.That(contents.Q<IMGUIContainer>(), Is.Null);
                Assert.That(contents.Q<Button>("RecordToggle"), Is.Not.Null);
                Assert.That(contents.Q<Button>("RecordFullToggle"), Is.Not.Null);
                Assert.That(contents.Q<Button>("AddQuickLaunch"), Is.Not.Null);
                Assert.That(contents.Q<DropdownField>("Hints"), Is.Not.Null);
                Assert.That(contents.Q<Foldout>("Events").value, Is.False);
                Assert.That(contents.Q<Foldout>("Session").value, Is.False);
                contents.Q<Foldout>("Input").value = true;
                Assert.That(contents.Q("Status"), Is.Not.Null);
                Assert.That(contents.Q("MotionSubtle").ClassListContains("dx-selected"), Is.True);
                Assert.That(contents.Q("ThemeCards").childCount, Is.EqualTo(3));
                host.Mount();
                Assert.That(Application.isBatchMode && host.hasFocus, Is.False, "Batch tests do not take desktop focus.");
                host.Surface.Add(contents);
                contents.Bind(editor.serializedObject);
                foreach (int width in new[] { 300, 360, 480 })
                {
                    host.SetWidth(contents, width);
                    yield return null;
                    yield return null;
                    AssertFits(contents, width);
                    yield return CheckExpansion(contents, width, "PacksAndPreview", "Theme pack", 16);
                }
                Undo.IncrementCurrentGroup();
                int edit = Undo.GetCurrentGroup();
                Slider height = contents.Q<Slider>("FullHeight");
                Assert.That(height.value, Is.EqualTo(terminal.maxHeight).Within(0.001f));
                float before = terminal.maxHeight;
                height.value = 0.58f;
                yield return null;
                Assert.That(terminal.maxHeight, Is.EqualTo(0.58f).Within(0.001f));
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(edit);
                yield return null;
                Assert.That(terminal.maxHeight, Is.EqualTo(before).Within(0.001f));
            }
            finally
            {
                host.Release();
                Object.DestroyImmediate(editor);
                Undo.RevertAllDownToGroup(group);
                if (terminal != null)
                {
                    Object.DestroyImmediate(terminal.gameObject);
                }
                Selection.activeObject = previous;
            }
        }

        [Test]
        public void InspectorOffersRepairWithoutSilentlyEditingAnIncompleteComponent()
        {
            GameObject owner = new("Incomplete terminal");
            owner.SetActive(false);
            TerminalUI terminal = owner.AddComponent<TerminalUI>();
            terminal._uiDocument = null;
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(terminal);
            try
            {
                VisualElement contents = editor.CreateInspectorGUI();
                Assert.That(contents, Is.Not.Null);
                Assert.That(contents.Q<Button>("FixDocument"), Is.Not.Null);
                Assert.That(terminal._uiDocument == null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void DxCardsReflectTheShippedThemeContrast()
        {
            System.Collections.Generic.Dictionary<string, string> verdicts = ClassicThemeContrast.ReadDxVerdicts();
            Assert.That(verdicts, Has.Count.EqualTo(4));
            Assert.That(verdicts.Values, Is.All.EqualTo("✓ Passes AA"));
        }

        [Test]
        public void InputRepairCanBeUndoneAndReusesInstalledControllers()
        {
            GameObject owner = new("Controller repair");
            owner.SetActive(false);
            TerminalUI terminal = owner.AddComponent<TerminalUI>();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
#if ENABLE_INPUT_SYSTEM
                Component original = owner.GetComponent("PlayerInput");
#else
                TerminalKeyboardController original = owner.GetComponent<TerminalKeyboardController>();
#endif
                TerminalSetup.RepairInput(terminal);
                TerminalSetup.RepairInput(terminal);
#if ENABLE_INPUT_SYSTEM
                Component player = owner.GetComponent("PlayerInput");
                Assert.That(player != null, Is.True);
                Assert.That(owner.GetComponents(player.GetType()), Has.Length.EqualTo(1));
                using (SerializedObject input = new(player))
                {
                    SerializedProperty actions = input.FindProperty("m_Actions");
                    Assert.That(actions, Is.Not.Null);
                    Assert.That(actions.objectReferenceValue != null, Is.True);
                }
                Assert.That(owner.GetComponent<TerminalPlayerInputController>().terminal == terminal, Is.True);
#else
                Assert.That(owner.GetComponents<TerminalKeyboardController>(), Has.Length.EqualTo(1));
                Assert.That(owner.GetComponent<TerminalKeyboardController>().terminal == terminal, Is.True);
#endif
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
#if ENABLE_INPUT_SYSTEM
                Assert.That(owner.GetComponent("PlayerInput") == original, Is.True);
#else
                Assert.That(owner.GetComponent<TerminalKeyboardController>() == original, Is.True);
#endif
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }

        [TestCase(KeyCode.BackQuote, EventModifiers.Shift, "shift+`")]
        [TestCase(KeyCode.Space, EventModifiers.Control, "ctrl+space")]
        [TestCase(KeyCode.F7, EventModifiers.None, "f7")]
        [TestCase(KeyCode.Alpha4, EventModifiers.Control | EventModifiers.Shift, "ctrl+shift+4")]
        [TestCase(KeyCode.Minus, EventModifiers.None, "-")]
        public void ShortcutsRoundTripThroughTheRuntimeParser(KeyCode key, EventModifiers modifiers, string expected)
        {
            string value = TerminalShortcutField.Encode(key, modifiers);
            Assert.That(value, Is.EqualTo(expected));
            InputHelpers.CachedKeyName parsed = InputHelpers.ResolveKeyName(value);
            Assert.That(parsed.LegacyKeyCode, Is.EqualTo(key));
            Assert.That(parsed.CtrlRequired, Is.EqualTo((modifiers & EventModifiers.Control) != 0));
            Assert.That(parsed.ShiftRequired, Is.EqualTo((modifiers & EventModifiers.Shift) != 0));
        }

        [TestCase(KeyCode.Escape, EventModifiers.None)]
        [TestCase(KeyCode.LeftShift, EventModifiers.None)]
        [TestCase(KeyCode.H, EventModifiers.Alt)]
        [TestCase(KeyCode.None, EventModifiers.None)]
        public void UnsupportedShortcutsKeepThePreviousBinding(KeyCode key, EventModifiers modifiers)
        {
            Assert.That(TerminalShortcutField.Encode(key, modifiers), Is.Null);
        }

        [UnityTest]
        public IEnumerator PaletteAndAssetInspectorsFitAllSupportedWidths()
        {
            GameObject owner = new("Quick launch");
            owner.SetActive(false);
            CommandPaletteUI palette = owner.AddComponent<CommandPaletteUI>();
            TerminalThemeAsset theme = TerminalThemeAsset.CreateSemantic();
            TerminalThemeAsset legacy = ScriptableObject.CreateInstance<TerminalThemeAsset>();
            TerminalFontPack fonts = ScriptableObject.CreateInstance<TerminalFontPack>();
            TerminalThemePack themes = ScriptableObject.CreateInstance<TerminalThemePack>();
            Host host = ScriptableObject.CreateInstance<Host>();
            try
            {
                host.Mount();
                Assert.That(Application.isBatchMode && host.hasFocus, Is.False, "Batch tests do not take desktop focus.");
                foreach (Object item in new Object[] { palette, theme, legacy, fonts, themes })
                {
                    UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(item);
                    try
                    {
                        VisualElement contents = editor.CreateInspectorGUI();
                        Assert.That(contents, Is.Not.Null, item.GetType().Name);
                        if (item == palette)
                        {
                            Assert.That(contents.Q<Button>("RecordToggle"), Is.Not.Null);
                            Assert.That(contents.Q<Button>("MotionSubtle"), Is.Not.Null);
                        }
                        else if (item == theme)
                        {
                            Assert.That(contents.Q<Button>("RepairContrast"), Is.Not.Null);
                            Assert.That(contents.Query<ColorField>().ToList(), Has.Count.EqualTo(21));
                            Assert.That(contents.Q<Label>("ink-body-wcag"), Is.Not.Null);
                            Assert.That(contents.Q<Label>("ink-body-apca"), Is.Not.Null);
                        }
                        else if (item == legacy)
                        {
                            Assert.That(contents.Q<Button>("ConvertLegacy"), Is.Not.Null);
                        }
                        else
                        {
                            Assert.That(contents.Q<Button>("Sort"), Is.Not.Null);
                            Assert.That(contents.Q<Button>("AddFolder"), Is.Not.Null);
                        }

                        host.Surface.Add(contents);
                        contents.Bind(editor.serializedObject);
                        foreach (int width in item == theme ? new[] { 300, 360, 480, 640, 960, 300 } : new[] { 300, 360, 480 })
                        {
                            host.SetWidth(contents, width);
                            yield return null;
                            yield return null;
                            AssertFits(contents, width, 6);
                            if (item == palette)
                            {
                                yield return CheckExpansion(contents, width, "Session", "Override", 6);
                            }
                            if (item == theme)
                            {
                                VisualElement preview = contents.Q("RolePreview");
                                Assert.That(preview, Is.Not.Null);
                                VisualElement table = contents.Q("Color roles");
                                if (640 <= width)
                                {
                                    Assert.That(table.worldBound.xMax, Is.LessThanOrEqualTo(preview.worldBound.xMin));
                                }
                                else
                                {
                                    Assert.That(preview.worldBound.yMax, Is.LessThanOrEqualTo(table.worldBound.yMin));
                                }
                                Assert.That(preview.Q<Button>("RepairContrast"), Is.Not.Null);
                                Assert.That(contents.Q("ink-hex").worldBound.yMax, Is.LessThanOrEqualTo(contents.Q("surface-hex").worldBound.yMin));
                                Assert.That(contents.Q<Label>("ink-body-result").text, Is.EqualTo("Pass"));
                                Assert.That(contents.Q<Label>("ink-body-result").resolvedStyle.display, Is.EqualTo(640 <= width ? DisplayStyle.Flex : DisplayStyle.None));
                                Assert.That((Color32)contents.Q<Label>("PreviewError").resolvedStyle.color, Is.EqualTo((Color32)theme.ReadRoleColors()["error-text"]));
                                Assert.That(contents.Query(className: "dx-role-swatch").ToList(), Has.Count.EqualTo(21));
                                VisualElement chip = contents.Q("accent-swatch");
                                Color accent = theme.ReadRoleColors()["accent"];
                                Assert.That(chip.worldBound.width, Is.GreaterThanOrEqualTo(18f));
                                Assert.That(chip.worldBound.height, Is.GreaterThanOrEqualTo(18f));
                                Assert.That(chip.pickingMode, Is.EqualTo(PickingMode.Ignore));
                                Assert.That((Color32)chip.resolvedStyle.backgroundColor, Is.EqualTo((Color32)accent));
                                Assert.That(contents.Q<Label>("accent-hex").text, Is.EqualTo("#" + ColorUtility.ToHtmlStringRGB(accent)));
                                Color surface = theme.ReadRoleColors()["surface"];
                                Assert.That(contents.Q<Label>("surface-hex").text, Is.EqualTo("#" + ColorUtility.ToHtmlStringRGBA(surface)));
                                Assert.That(contents.Q<ColorField>("accent-picker").bindingPath, Does.EndWith("._accent"));
                            }
                        }
                        if (item == theme)
                        {
                            VisualElement backdrop = contents.Q("PreviewBackdrop");
                            Assert.That(backdrop.resolvedStyle.backgroundColor, Is.EqualTo(Color.black));
                            contents.Q<Toggle>("PreviewBright").value = true;
                            yield return null;
                            Assert.That(backdrop.resolvedStyle.backgroundColor, Is.EqualTo(Color.white));
                            ColorField picker = contents.Q<ColorField>("accent-picker");
                            Label hex = contents.Q<Label>("accent-hex");
                            Assert.That((Color32)picker.value, Is.EqualTo((Color32)theme.ReadRoleColors()["accent"]), "Initial binding");
                            picker.value = new Color32(40, 50, 60, 255);
                            picker.value = new Color32(18, 52, 86, 120);
                            int framesLeft = 120;
                            while (0 < framesLeft-- && !string.Equals(hex.text, "#12345678", System.StringComparison.Ordinal))
                            {
                                yield return null;
                            }
                            Assert.That((Color32)theme.ReadRoleColors()["accent"], Is.EqualTo(new Color32(18, 52, 86, 120)), "The picker wrote its last value");
                            Assert.That(hex.text, Is.EqualTo("#12345678"), "The label reflects the bound value");
                            yield return null;
                            Assert.That((Color32)contents.Q<Label>("PreviewCommand").resolvedStyle.color, Is.EqualTo(new Color32(18, 52, 86, 120)));
                            Assert.That((Color32)contents.Q("accent-swatch").resolvedStyle.backgroundColor, Is.EqualTo(new Color32(18, 52, 86, 255)));
                        }
                        Assert.That(editor.serializedObject.hasModifiedProperties, Is.False, item.GetType().Name);
                    }
                    finally
                    {
                        host.Surface.Clear();
                        Object.DestroyImmediate(editor);
                    }
                }
            }
            finally
            {
                host.Release();
                Object.DestroyImmediate(themes);
                Object.DestroyImmediate(fonts);
                Object.DestroyImmediate(legacy);
                Object.DestroyImmediate(theme);
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void RemovingBoldPreservesSemiboldAndItalicVariants()
        {
            TerminalFontPack fonts = ScriptableObject.CreateInstance<TerminalFontPack>();
            Font bold = new() { name = "Source-Bold" };
            Font italic = new() { name = "Source-BoldItalic" };
            Font semibold = new() { name = "Source-SemiBold" };
            try
            {
                fonts._fonts.AddRange(new[] { bold, italic, semibold });
                TerminalFontPackEditor.Remove(fonts._fonts, TerminalFontPackEditor.FontType.Bold);
                Assert.That(fonts.Fonts, Is.EqualTo(new[] { italic, semibold }));
            }
            finally
            {
                Object.DestroyImmediate(fonts);
                Object.DestroyImmediate(bold);
                Object.DestroyImmediate(italic);
                Object.DestroyImmediate(semibold);
            }
        }

        [Test]
        public void RepairCanBeUndoneAndPreservesTheThemeSurface()
        {
            TerminalThemeAsset theme = TerminalThemeAsset.CreateSemantic();
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(theme);
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                Color surface = theme.ReadRoleColors()["surface"];
                SerializedProperty ink = editor.serializedObject.FindProperty(TerminalThemeAsset.RolesPropertyName).FindPropertyRelative("_inkBody");
                ink.colorValue = surface;
                editor.serializedObject.ApplyModifiedPropertiesWithoutUndo();
                string broken = theme.BuildUss();
                Assert.That(((TerminalThemeAssetEditor)editor).RepairContrast(), Is.True);
                Assert.That(theme.ReadRoleColors()["surface"], Is.EqualTo(surface));
                Assert.That(theme.ReadRoleColors()["ink-body"], Is.Not.EqualTo(surface));
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                Assert.That(theme.BuildUss(), Is.EqualTo(broken));
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(theme);
            }
        }

        [Test]
        public void InstalledDxSheetHasAllFourThemes()
        {
            string path = AssetDatabase.GUIDToAssetPath("f91b1cb8eed046f798ba3f03fcc82e80");
            StyleSheet sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            Assert.That(sheet != null, Is.True);
            Assert.That(
                TerminalThemeStyleSheetHelper.GetAvailableThemes(sheet),
                Is.EquivalentTo(new[] { "dx-dark-theme", "dx-paper-theme", "dx-high-contrast-theme", "phosphor-theme" })
            );
        }

        [Test]
        public void ContrastTableKeepsApcaPolarity()
        {
            Assert.That(RoleContrast.Apca(Color.black, Color.white), Is.EqualTo(106.04).Within(0.01));
            Assert.That(RoleContrast.Apca(Color.white, Color.black), Is.EqualTo(-107.88).Within(0.01));
            Assert.That(RoleContrast.Apca(Color.gray, Color.gray), Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SettingsBindEveryVisiblePropertyOnce(bool projectPage)
        {
            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            try
            {
                using SerializedObject serialized = new(settings);
                VisualElement contents = TerminalSettingsEditor.Fields(serialized, projectPage);
                List<string> bound = new();
                contents
                    .Query<VisualElement>()
                    .ForEach(element =>
                    {
                        // PropertyField implements IBindable directly for the two serialized lists.
                        if (element is IBindable field && !string.IsNullOrEmpty(field.bindingPath))
                        {
                            bound.Add(field.bindingPath);
                        }
                    });
                List<string> visible = new();
                using SerializedProperty property = serialized.GetIterator();
                bool descend = true;
                while (property.NextVisible(descend))
                {
                    descend = false;
                    if (!string.Equals(property.propertyPath, "m_Script", System.StringComparison.Ordinal))
                    {
                        visible.Add(property.propertyPath);
                    }
                }
                Assert.That(bound, Is.EquivalentTo(visible));
                Assert.That(contents.Q<Foldout>("General") != null, Is.EqualTo(projectPage));
                Assert.That(serialized.hasModifiedProperties, Is.False);
                Assert.That(TerminalBuildProvider.Create().settingsPath, Is.EqualTo(TerminalBuildProvider.SettingsPath));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [UnityTest]
        public IEnumerator SettingsFitNarrowInspectorsAndKeepUndoAndMinimumValues()
        {
            TerminalSettings settings = ScriptableObject.CreateInstance<TerminalSettings>();
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(settings);
            Host host = ScriptableObject.CreateInstance<Host>();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                VisualElement contents = editor.CreateInspectorGUI();
                host.Mount();
                host.Surface.Add(contents);
                contents.Bind(editor.serializedObject);
                int initial = settings.historyBufferSize;
                float rate = settings.watchesSampleRate;
                foreach (int width in new[] { 300, 320, 480 })
                {
                    host.SetWidth(contents, width);
                    yield return null;
                    yield return null;
                    AssertFits(contents, width);
                }
                Assert.That(settings.historyBufferSize, Is.EqualTo(initial));
                Assert.That(settings.watchesSampleRate, Is.EqualTo(rate));
                Undo.IncrementCurrentGroup();
                int edit = Undo.GetCurrentGroup();
                contents.Q<IntegerField>(nameof(TerminalSettings.historyBufferSize)).value = -1;
                contents.Q<FloatField>(nameof(TerminalSettings.watchesSampleRate)).value = 0.25f;
                yield return null;
                Assert.That(settings.historyBufferSize, Is.EqualTo(1));
                Assert.That(settings.watchesSampleRate, Is.EqualTo(0.5f));
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(edit);
                yield return null;
                Assert.That(settings.historyBufferSize, Is.EqualTo(initial));
                Assert.That(settings.watchesSampleRate, Is.EqualTo(rate));
            }
            finally
            {
                host.Release();
                Undo.RevertAllDownToGroup(group);
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(settings);
            }
        }

        [UnityTest]
        public IEnumerator ProfileInspectorFitsEachSupportedWidth()
        {
            TerminalBuildProfile profile = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(profile);
            Host host = ScriptableObject.CreateInstance<Host>();
            try
            {
                VisualElement contents = editor.CreateInspectorGUI();
                Assert.That(contents, Is.Not.Null);
                Assert.That(contents.Q<Button>("Recommended"), Is.Not.Null);
                Assert.That(contents.Q<Button>("PlayerConsole"), Is.Not.Null);
                Assert.That(contents.Q<Toggle>("ReleasePlayer").value, Is.True);
                Assert.That(contents.Q<Toggle>("ReleaseDeveloper").value, Is.False);
                host.Mount();
                Assert.That(Application.isBatchMode && host.hasFocus, Is.False, "Batch tests do not take desktop focus.");
                host.Surface.Add(contents);
                contents.Bind(editor.serializedObject);
                foreach (int width in new[] { 300, 360, 480, 800 })
                {
                    host.SetWidth(contents, width);
                    yield return null;
                    yield return null;
                    AssertFits(contents, width);
                }
                // A short capture can clip the profile, but its help text must stay below every column.
                Label footer = contents.Q<Label>("BuildProfileHelp");
                Assert.That(footer, Is.Not.Null);
                foreach ((int width, int height) in new[] { (397, 489), (640, 360) })
                {
                    host.SetWidth(contents, width);
                    contents.style.height = height;
                    yield return null;
                    yield return null;
                    AssertFits(contents, width);
                    foreach (string name in new[] { "Editor", "Development", "Release" })
                    {
                        Foldout section = contents.Q<Foldout>(name);
                        Assert.That(section, Is.Not.Null, name);
                        Assert.That(footer.worldBound.yMin, Is.GreaterThanOrEqualTo(section.worldBound.yMax - 0.5f), name);
                    }
                }

                Toggle tester = contents.Q<Toggle>("ReleaseTester");
                tester.value = true;
                Assert.That(profile.Release.Allows(CommandTier.Tester), Is.True);
                Assert.That(profile.Release.Allows(CommandTier.Developer), Is.False);
                Assert.That(profile.Development.Allows(CommandTier.Developer), Is.True);
            }
            finally
            {
                host.Release();
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void BatchOptionsApplyReleaseSymbolsToOneBuildAndKeepGameDefines()
        {
            TerminalBuildProfile profile = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            try
            {
                TerminalBuild.UseProfile(profile);
                BuildPlayerOptions options = new() { extraScriptingDefines = new[] { "GAME" } };
                BuildPlayerOptions release = TerminalBuild.Configure(options);
                Assert.That(release.extraScriptingDefines, Does.Contain("DXTERMINAL_STRIP_TESTER"));
                Assert.That(release.extraScriptingDefines, Does.Contain("DXTERMINAL_STRIP_DEVELOPER"));
                Assert.That(release.extraScriptingDefines, Does.Contain("DXTERMINAL_NO_UI"));
                Assert.That(options.extraScriptingDefines, Is.EqualTo(new[] { "GAME" }));
                options.options = BuildOptions.Development;
                BuildPlayerOptions development = TerminalBuild.Configure(options);
                Assert.That(development.extraScriptingDefines, Is.EquivalentTo(new[] { "GAME", "DXTERMINAL_THREE_FINGER_TAP" }));
                Assert.That(release.extraScriptingDefines, Does.Not.Contain("DXTERMINAL_THREE_FINGER_TAP"));
                development.options = BuildOptions.None;
                Assert.That(
                    TerminalBuild.Configure(development).extraScriptingDefines,
                    Is.EquivalentTo(release.extraScriptingDefines),
                    "Reusing options drops the development gesture"
                );
                Assert.That(options.extraScriptingDefines, Is.EqualTo(new[] { "GAME" }));
            }
            finally
            {
                TerminalBuild.UseProfile(null);
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void SceneRemovalFindsInactiveChildrenAndPreservesSharedComponents()
        {
            Scene original = SceneManager.GetActiveScene();
            Scene scene = EditorSceneManager.NewPreviewScene();
            try
            {
                Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.True);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                GameObject root = new("Root");
                SceneManager.MoveGameObjectToScene(root, scene);
                GameObject child = new("Shared UI");
                child.SetActive(false);
                SceneManager.MoveGameObjectToScene(child, scene);
                child.transform.SetParent(root.transform, false);
                UIDocument shared = child.AddComponent<UIDocument>();
                child.AddComponent<TerminalUI>();
                child.AddComponent<CommandPaletteUI>();
                TerminalBuildProcessor.RemoveSurfaces(scene);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
                Assert.That(shared != null, Is.True);
                Assert.That(child.GetComponent<TerminalUI>() == null, Is.True);
                Assert.That(child.GetComponent<CommandPaletteUI>() == null, Is.True);
                Assert.That(child.GetComponent<TerminalKeyboardController>() == null, Is.True);
            }
            finally
            {
                Assert.That(EditorSceneManager.ClosePreviewScene(scene), Is.True);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(original));
            }
        }

        private sealed class Host : EditorWindow
        {
            private const string DefaultThemeGuid = "b860532e0a5827a4cbeb2d1deb9d4c34";

            public VisualElement Surface { get; private set; }

            private GameObject _owner;
            private PanelSettings _panel;

            public void Mount()
            {
                if (!Application.isBatchMode)
                {
                    ShowUtility();
                    Surface = rootVisualElement;
                    return;
                }

                // A batch worker has no desktop on which to create a native utility window.
                _panel = CreateInstance<PanelSettings>();
                _panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(AssetDatabase.GUIDToAssetPath(DefaultThemeGuid));
                Assert.That(_panel.themeStyleSheet != null, Is.True);
                _owner = new GameObject("Inspector layout test") { hideFlags = HideFlags.HideAndDontSave };
                _owner.SetActive(false);
                UIDocument document = _owner.AddComponent<UIDocument>();
                document.panelSettings = _panel;
                _owner.SetActive(true);
                Surface = document.rootVisualElement;
                Assert.That(Surface.panel, Is.Not.Null);
            }

            public void SetWidth(VisualElement contents, int width)
            {
                // An inspector scrolls vertically. Preserve every row at its natural height.
                contents.style.flexShrink = 0;
                contents.style.flexGrow = 0;
                contents.style.width = width;
                if (_owner != null)
                {
                    Surface.style.width = width;
                    Surface.style.height = 700;
                    Surface.panel.Pick(Vector2.zero);
                    EditorApplication.QueuePlayerLoopUpdate();
                }
                else
                {
                    position = new Rect(32, 32, width, 700);
                    Repaint();
                }
            }

            public void Release()
            {
                Surface?.Unbind();
                if (_owner != null)
                {
                    Object.DestroyImmediate(_owner);
                }
                if (_panel != null)
                {
                    Object.DestroyImmediate(_panel);
                }
                if (!Application.isBatchMode)
                {
                    Close();
                }
                if (this != null)
                {
                    Object.DestroyImmediate(this);
                }
            }
        }
    }
}
#endif
