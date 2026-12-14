namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
#if UNITY_EDITOR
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
                    Assert.That(fix.enabledInHierarchy, Is.True, "An Edit Mode repair is available immediately");
                    fix.Focus();
                    yield return null;
                    Assert.That(contents.panel.focusController.focusedElement, Is.SameAs(fix));
                    Assert.That(fix.resolvedStyle.borderTopColor, Is.Not.EqualTo(fix.parent.resolvedStyle.borderTopColor));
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
                Assert.That(contents.Q<Button>("AddQuickLaunch").enabledSelf, Is.True);
                Assert.That(contents.Q<DropdownField>("Hints").enabledSelf, Is.True);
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
                VisualElement cycles = contents.Q("PreviewCycles");
                Assert.That(cycles, Is.Not.Null);
                Assert.That(cycles.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(cycles.Q<Toggle>("CycleThemes").value, Is.False);
                Assert.That(cycles.Q<Toggle>("CycleFonts").value, Is.False);
                Toggle track = contents.Q<Toggle>("TrackChangesInEditor");
                Assert.That(track, Is.Not.Null);
                Assert.That(track.value, Is.True);
                Assert.That(contents.Q("Status").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                track.value = false;
                Slider height = contents.Q<Slider>("FullHeight");
                Assert.That(height.value, Is.EqualTo(terminal.maxHeight).Within(0.001f));
                float before = terminal.maxHeight;
                height.value = 0.58f;
                yield return null;
                Assert.That(terminal.maxHeight, Is.EqualTo(0.58f).Within(0.001f));
                editor.serializedObject.Update();
                Assert.That(editor.serializedObject.FindProperty("_trackChangesInEditor").boolValue, Is.False);
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(edit);
                yield return null;
                Assert.That(terminal.maxHeight, Is.EqualTo(before).Within(0.001f));
                editor.serializedObject.Update();
                Assert.That(editor.serializedObject.FindProperty("_trackChangesInEditor").boolValue, Is.True);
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
        public void PackReorderingAndMatchingFontLabelsPreserveTheSelectedAsset()
        {
            Object previous = Selection.activeObject;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            TerminalUI terminal = TerminalSetup.Create(null);
            TerminalThemePack themes = ScriptableObject.CreateInstance<TerminalThemePack>();
            TerminalFontPack fonts = ScriptableObject.CreateInstance<TerminalFontPack>();
            Font first = new() { name = "JetBrainsMono-Regular" };
            Font second = new() { name = "JetBrains Mono" };
            UnityEditor.Editor editor = null;
            Host host = ScriptableObject.CreateInstance<Host>();
            try
            {
                themes._themeNames.Add("alpha-theme");
                themes._themeNames.Add("beta-theme");
                fonts._fonts.Add(first);
                fonts._fonts.Add(second);
                terminal._themePack = themes;
                terminal._fontPack = fonts;
                terminal.SetTheme("beta-theme", persist: true);
                terminal.SetFont(first, persist: true);
                editor = UnityEditor.Editor.CreateEditor(terminal);
                VisualElement contents = editor.CreateInspectorGUI();
                // UI Toolkit only dispatches field change events on an attached panel.
                host.Mount();
                host.Surface.Add(contents);
                contents.Bind(editor.serializedObject);
                host.SetWidth(contents, 360);
                DropdownField theme = contents.Q<DropdownField>("Theme");
                DropdownField font = contents.Q<DropdownField>("Font");
                Assert.That(theme.panel, Is.Not.Null);
                Assert.That(font.panel, Is.SameAs(theme.panel));
                Assert.That(font.choices, Is.EqualTo(new[] { "JetBrains Mono", "JetBrains Mono (2)" }));
                font.index = 1;
                Assert.That(terminal.CurrentFont == second, Is.True);
                Assert.That(theme.choices, Is.EqualTo(new[] { "alpha", "beta" }));

                // Select the label that is still visible between the pack edit and the next refresh.
                themes._themeNames.Reverse();
                fonts._fonts.Reverse();
                theme.value = "alpha";
                Assert.That(terminal.CurrentTheme, Is.EqualTo("alpha-theme"));
                Assert.That(theme.choices, Is.EqualTo(new[] { "beta", "alpha" }));
                Assert.That(theme.value, Is.EqualTo("alpha"));
                Assert.That(font.index, Is.Zero);
                font.index = 1;
                Assert.That(terminal.CurrentFont == first, Is.True);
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
                Object.DestroyImmediate(themes);
                Object.DestroyImmediate(fonts);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                Selection.activeObject = previous;
            }
        }

        [Test]
        public void DxCardsReflectTheShippedThemeContrast()
        {
            System.Collections.Generic.Dictionary<string, string> verdicts = ClassicThemeContrast.ReadDxVerdicts();
            Assert.That(verdicts, Has.Count.EqualTo(4));
            Assert.That(verdicts.Values, Is.All.EqualTo("✓ Passes AA"));
        }

#if ENABLE_INPUT_SYSTEM
        [TestCase("SendMessages", "ToggleSmall", false)]
        [TestCase("SendMessages", "DxTerminal/ToggleSmall", false)]
        [TestCase("InvokeCSharpEvents", "DxTerminal/ToggleFull", false)]
        [TestCase("BroadcastMessages", "ToggleSmall", false)]
        [TestCase("SendMessages", "CompleteCommand", true)]
        [TestCase("BroadcastMessages", "CompleteCommand", true)]
        [TestCase("InvokeUnityEvents", "ToggleSmall", true)]
        [TestCase("InvokeCSharpEvents", "CompleteCommand", false)]
        public void OpeningActionMustReachAToggleReceiver(string notification, string action, bool needsRepair)
        {
            GameObject owner = new("Input notifications");
            owner.SetActive(false);
            TerminalUI terminal = owner.AddComponent<TerminalUI>();
            UnityEditor.Editor editor = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                TerminalSetup.RepairInput(terminal);
                Undo.FlushUndoRecordObjects();
                TerminalPlayerInputController controller = owner.GetComponent<TerminalPlayerInputController>();
                controller.toggleSmallActionName = action;
                using SerializedObject input = new(owner.GetComponent("PlayerInput"));
                SerializedProperty mode = input.FindProperty("m_NotificationBehavior");
                Object original = input.FindProperty("m_Actions").objectReferenceValue;
                int selected = System.Array.IndexOf(mode.enumNames, notification);
                Assert.That(selected, Is.GreaterThanOrEqualTo(0));
                mode.enumValueIndex = selected;
                input.ApplyModifiedPropertiesWithoutUndo();
                editor = UnityEditor.Editor.CreateEditor(terminal);
                Button repair = editor.CreateInspectorGUI().Q<Button>("FixController");
                Assert.That(repair != null, Is.EqualTo(needsRepair));
                if (needsRepair)
                {
                    Assert.That(repair.text, Is.EqualTo("Use C# events"));
                }

                Undo.IncrementCurrentGroup();
                int change = Undo.GetCurrentGroup();
                TerminalSetup.RepairInput(terminal, "00000000000000000000000000000000");
                input.Update();
                Assert.That(mode.enumNames[mode.enumValueIndex], Is.EqualTo(needsRepair ? "InvokeCSharpEvents" : notification));
                Assert.That(input.FindProperty("m_Actions").objectReferenceValue == original, Is.True);
                Assert.That(controller.toggleSmallActionName, Is.EqualTo(action));
                Assert.That(editor.CreateInspectorGUI().Q<Button>("FixController"), Is.Null);
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(change);
                input.Update();
                Assert.That(mode.enumValueIndex, Is.EqualTo(selected));
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Undo.RevertAllDownToGroup(group);
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void MissingDefaultActionsLeaveTheSceneUntouched()
        {
            GameObject owner = new("Missing default input actions");
            owner.SetActive(false);
            TerminalUI terminal = owner.AddComponent<TerminalUI>();
            try
            {
                if (!owner.TryGetComponent(out TerminalKeyboardController keyboard))
                {
                    keyboard = owner.AddComponent<TerminalKeyboardController>();
                }
                keyboard.enabled = true;
                Component[] before = owner.GetComponents<Component>();
                Assert.Throws<System.InvalidOperationException>(() =>
                {
                    TerminalSetup.RepairInput(terminal, "00000000000000000000000000000000");
                });
                Assert.That(owner.GetComponents<Component>(), Is.EqualTo(before));
                Assert.That(keyboard.enabled, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }

        [TestCase("Missing", "ToggleSmall", false)]
        [TestCase("", "ToggleSmall", false)]
        [TestCase("DxTerminal", "Missing", false)]
        [TestCase("DxTerminal", "ToggleSmall", true)]
        public void InvalidOpeningActionOffersUndoableRepair(string mapName, string actionName, bool emptyAsset)
        {
            GameObject owner = new("Invalid input actions");
            owner.SetActive(false);
            TerminalUI terminal = owner.AddComponent<TerminalUI>();
            ScriptableObject empty = null;
            UnityEditor.Editor editor = null;
            try
            {
                TerminalSetup.RepairInput(terminal);
                Undo.FlushUndoRecordObjects();
                TerminalPlayerInputController controller = owner.GetComponent<TerminalPlayerInputController>();
                Component player = owner.GetComponent("PlayerInput");
                using SerializedObject input = new(player);
                SerializedProperty actions = input.FindProperty("m_Actions");
                SerializedProperty map = input.FindProperty("m_DefaultActionMap");
                Object shipped = actions.objectReferenceValue;
                if (emptyAsset)
                {
                    empty = ScriptableObject.CreateInstance(shipped.GetType());
                    actions.objectReferenceValue = empty;
                }
                map.stringValue = mapName;
                input.ApplyModifiedPropertiesWithoutUndo();
                controller.toggleSmallActionName = actionName;

                editor = UnityEditor.Editor.CreateEditor(terminal);
                VisualElement contents = editor.CreateInspectorGUI();
                Assert.That(contents.Q<Button>("RecordToggle"), Is.Null);
                Button repair = contents.Q<Button>("FixController");
                Assert.That(repair, Is.Not.Null);
                Assert.That(repair.text, Is.EqualTo("Use default actions"));
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                TerminalSetup.RepairInput(terminal);
                input.Update();
                Assert.That(actions.objectReferenceValue == shipped, Is.True);
                Assert.That(map.stringValue, Is.EqualTo("DxTerminal"));
                Assert.That(controller.toggleSmallActionName, Is.EqualTo("ToggleSmall"));
                VisualElement repaired = editor.CreateInspectorGUI();
                Assert.That(repaired.Q<Button>("FixController"), Is.Null);
                Assert.That(repaired.Q<Button>("RecordToggle"), Is.Not.Null);

                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                input.Update();
                Assert.That(actions.objectReferenceValue == (emptyAsset ? empty : shipped), Is.True);
                Assert.That(map.stringValue, Is.EqualTo(mapName));
                Assert.That(controller.toggleSmallActionName, Is.EqualTo(actionName));
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(empty);
            }
        }

        [Test]
        public void RepairKeepsCustomActionsWithABoundOpeningAction()
        {
            GameObject owner = new("Custom input actions");
            owner.SetActive(false);
            TerminalUI terminal = owner.AddComponent<TerminalUI>();
            Object custom = null;
            UnityEditor.Editor editor = null;
            try
            {
                TerminalSetup.RepairInput(terminal);
                Undo.FlushUndoRecordObjects();
                TerminalPlayerInputController controller = owner.GetComponent<TerminalPlayerInputController>();
                using SerializedObject input = new(owner.GetComponent("PlayerInput"));
                SerializedProperty actions = input.FindProperty("m_Actions");
                custom = Object.Instantiate(actions.objectReferenceValue);
                actions.objectReferenceValue = custom;
                input.ApplyModifiedPropertiesWithoutUndo();
                controller.toggleSmallActionName = "ToggleFull";

                editor = UnityEditor.Editor.CreateEditor(terminal);
                Assert.That(editor.CreateInspectorGUI().Q<Button>("FixController"), Is.Null);
                controller.enabled = false;
                Assert.That(editor.CreateInspectorGUI().Q<Button>("RecordToggle"), Is.Null);
                TerminalSetup.RepairInput(terminal);
                Assert.That(editor.CreateInspectorGUI().Q<Button>("RecordToggle"), Is.Not.Null);
                input.Update();
                Assert.That(controller.enabled, Is.True);
                Assert.That(actions.objectReferenceValue == custom, Is.True);
                Assert.That(controller.toggleSmallActionName, Is.EqualTo("ToggleFull"));
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(custom);
            }
        }
#endif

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

        [Test]
        public void RecordingQuickLaunchChecksTheCurrentShortcutOwner()
        {
            GameObject owner = new("Quick launch shortcuts");
            owner.SetActive(false);
            TerminalSettings shared = ScriptableObject.CreateInstance<TerminalSettings>();
            try
            {
                CommandPaletteUI palette = owner.AddComponent<CommandPaletteUI>();
                palette.toggleHotkey = "ctrl+j";
                shared.paletteToggleHotkey = "ctrl+n";
                palette._settings = shared;
                VisualElement row = new();
                System.Action refresh = TerminalUIEditor.AddPaletteShortcut(row, palette, "Toggle", "TestToggle");
                VisualElement keys = row.Q("TestToggle");
                Label key = (Label)keys[1];
                Assert.That(key.text, Is.EqualTo("N"));
                refresh();
                Assert.That(keys[1], Is.SameAs(key));
                shared.paletteToggleHotkey = "ctrl+k";
                refresh();
                Assert.That(((Label)keys[1]).text, Is.EqualTo("K"));
                Assert.That(TerminalUIEditor.TryRecordQuickLaunch(palette, palette, "f4"), Is.False);
                Assert.That(palette.toggleHotkey, Is.EqualTo("ctrl+j"));
                Assert.That(TerminalUIEditor.TryRecordQuickLaunch(palette, shared, "f5"), Is.True);
                Assert.That(shared.paletteToggleHotkey, Is.EqualTo("f5"));

                palette._settings = null;
                Assert.That(TerminalUIEditor.TryRecordQuickLaunch(palette, shared, "f6"), Is.False);
                Assert.That(shared.paletteToggleHotkey, Is.EqualTo("f5"));
                Assert.That(TerminalUIEditor.TryRecordQuickLaunch(palette, palette, "f7"), Is.True);
                Assert.That(palette.toggleHotkey, Is.EqualTo("f7"));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(shared);
            }
        }

        [TestCase(KeyCode.BackQuote, EventModifiers.Shift, "shift+`")]
        [TestCase(KeyCode.Space, EventModifiers.Control, "ctrl+space")]
        [TestCase(KeyCode.F7, EventModifiers.None, "f7")]
        [TestCase(KeyCode.Alpha4, EventModifiers.Control | EventModifiers.Shift, "ctrl+shift+4")]
        [TestCase(KeyCode.Minus, EventModifiers.None, "-")]
        public void ShortcutsRoundTripThroughTheRuntimeParser(KeyCode key, EventModifiers modifiers, string expected)
        {
            Assert.That(TerminalShortcutField.TryEncode(key, modifiers, out string value), Is.True);
            Assert.That(value, Is.EqualTo(expected));
            InputHelpers.CachedKeyName parsed = InputHelpers.ResolveKeyName(value);
            Assert.That(parsed.LegacyKeyCode, Is.EqualTo(key));
            Assert.That(parsed.CtrlRequired, Is.EqualTo(expected.Contains("ctrl+", System.StringComparison.Ordinal)));
            Assert.That(parsed.ShiftRequired, Is.EqualTo(expected.Contains("shift+", System.StringComparison.Ordinal)));
        }

        [TestCase(KeyCode.Escape, EventModifiers.None)]
        [TestCase(KeyCode.LeftShift, EventModifiers.None)]
        [TestCase(KeyCode.H, EventModifiers.Alt)]
        [TestCase(KeyCode.Space, EventModifiers.Command)]
        [TestCase(KeyCode.None, EventModifiers.None)]
        public void UnsupportedShortcutsKeepThePreviousBinding(KeyCode key, EventModifiers modifiers)
        {
            Assert.That(TerminalShortcutField.TryEncode(key, modifiers, out string shortcut), Is.False);
            Assert.That(shortcut, Is.Empty);
        }

        [Test]
        public void QuickLaunchRepairRequiresPanelSettingsBeforeChangingTheScene()
        {
            GameObject owner = new("Quick launch repair");
            owner.SetActive(false);
            CommandPaletteUI palette = owner.AddComponent<CommandPaletteUI>();
            PanelSettings defaults = ScriptableObject.CreateInstance<PanelSettings>();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                Assert.That(CommandPaletteUIEditor.TryRepairDocument(palette, null), Is.False);
                Assert.That(owner.GetComponent<UIDocument>() == null, Is.True);
                Assert.That(palette._uiDocument == null, Is.True);
                Assert.That(CommandPaletteUIEditor.TryRepairDocument(palette, defaults), Is.True);
                Assert.That(palette._uiDocument.panelSettings, Is.SameAs(defaults));
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                Assert.That(owner.GetComponent<UIDocument>() == null, Is.True);
                Assert.That(palette._uiDocument == null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(defaults);
            }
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
                            Assert.That(contents.Q<FloatField>("width").bindingPath, Is.EqualTo(nameof(CommandPaletteUI.width)));
                            Assert.That(contents.Q<FloatField>("rowHeight").bindingPath, Is.EqualTo(nameof(CommandPaletteUI.rowHeight)));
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
                                foreach (ColorField field in contents.Query<ColorField>(className: "dx-role-picker").ToList())
                                {
                                    VisualElement input = field.Q(className: "unity-base-field__input");
                                    Assert.That(input, Is.Not.Null, field.name);
                                    Assert.That(input.resolvedStyle.opacity, Is.Zero, field.name);
                                    Assert.That(input.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), field.name);
                                    Assert.That(field.showAlpha, Is.True, field.name);
                                }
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
                            Label prompt = contents.Q<Label>("PreviewPrompt");
                            Label command = contents.Q<Label>("PreviewCommand");
                            Assert.That((Color32)prompt.resolvedStyle.color, Is.EqualTo(new Color32(18, 52, 86, 120)));
                            Assert.That((Color32)command.resolvedStyle.color, Is.EqualTo((Color32)theme.ReadRoleColors()["accent-soft"]));
                            Assert.That(prompt.worldBound.xMax, Is.LessThanOrEqualTo(command.worldBound.xMin));
                            Assert.That((Color32)contents.Q("accent-swatch").resolvedStyle.backgroundColor, Is.EqualTo(new Color32(18, 52, 86, 255)));

                            Color32 echo = new(43, 92, 205, 255);
                            contents.Q<ColorField>("accent-soft-picker").value = echo;
                            framesLeft = 120;
                            while (0 < framesLeft-- && !echo.Equals((Color32)command.resolvedStyle.color))
                            {
                                yield return null;
                            }
                            Assert.That((Color32)command.resolvedStyle.color, Is.EqualTo(echo));
                            Assert.That((Color32)prompt.resolvedStyle.color, Is.EqualTo(new Color32(18, 52, 86, 120)));
                        }
                        Assert.That(editor.serializedObject.hasModifiedProperties, Is.False, item.GetType().Name);
                        if (item == palette)
                        {
                            FloatField panelWidth = contents.Q<FloatField>("width");
                            FloatField height = contents.Q<FloatField>("rowHeight");
                            Assert.That(panelWidth.isDelayed && height.isDelayed, Is.True);
                            Assert.That(panelWidth.value, Is.EqualTo(palette.width));
                            Assert.That(height.value, Is.EqualTo(palette.rowHeight));
                            panelWidth.value = 180f;
                            height.value = -1f;
                            yield return null;
                            Assert.That(palette.width, Is.EqualTo(320f));
                            Assert.That(palette.rowHeight, Is.EqualTo(16f));
                            panelWidth.value = 560f;
                            height.value = 32f;
                            yield return null;
                            Assert.That(palette.width, Is.EqualTo(560f));
                            Assert.That(palette.rowHeight, Is.EqualTo(32f));
                        }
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
        public void PackInspectorsOpenWithMissingLists()
        {
            TerminalThemePack themes = ScriptableObject.CreateInstance<TerminalThemePack>();
            TerminalFontPack fonts = ScriptableObject.CreateInstance<TerminalFontPack>();
            UnityEditor.Editor themeEditor = UnityEditor.Editor.CreateEditor(themes);
            UnityEditor.Editor fontEditor = UnityEditor.Editor.CreateEditor(fonts);
            try
            {
                themes._themes = null;
                themes._themeNames = null;
                fonts._fonts = null;
                Assert.That(themeEditor.CreateInspectorGUI(), Is.Not.Null);
                Assert.That(fontEditor.CreateInspectorGUI(), Is.Not.Null);
                Assert.That(themes._themes, Is.Empty);
                Assert.That(themes._themeNames, Is.Empty);
                Assert.That(fonts._fonts, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(fontEditor);
                Object.DestroyImmediate(themeEditor);
                Object.DestroyImmediate(fonts);
                Object.DestroyImmediate(themes);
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
        public void RepairKeepsUnreadableSheetsAndDropsDuplicates()
        {
            const string missing = "Assets/MissingDxTerminalTestSheet.uss";
            LogAssert.Expect(LogType.Warning, $"Could not read theme sheet {missing}.");
            string[] entries = TerminalThemeStyleSheetHelper.ReadThemeFile(missing);
            Assert.That(entries, Is.Null);
            string path = AssetDatabase.GUIDToAssetPath("f91b1cb8eed046f798ba3f03fcc82e80");
            StyleSheet sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            Assert.That(sheet != null, Is.True);
            System.Collections.Generic.List<StyleSheet> sheets = new() { null, sheet, sheet };
            TerminalPackControls<StyleSheet>.RemoveInvalid(sheets, item =>
            {
                return entries == null ? null : 0 < entries.Length;
            });
            Assert.That(sheets, Is.EqualTo(new[] { sheet }));
            TerminalPackControls<StyleSheet>.RemoveInvalid(sheets, item =>
            {
                return false;
            });
            Assert.That(sheets, Is.Empty);
        }

        [Test]
        public void ReplacingASheetInvalidatesLabelsWithTheSameThemeNames()
        {
            TerminalThemePack pack = ScriptableObject.CreateInstance<TerminalThemePack>();
            try
            {
                pack._themeNames.Add("dx-dark-theme");
                pack._themes.Add(null);
                string[] original = TerminalUIEditor.FriendlyThemeNames(pack);
                Assert.That(TerminalUIEditor.FriendlyThemeNames(pack), Is.SameAs(original));
                string path = AssetDatabase.GUIDToAssetPath("f91b1cb8eed046f798ba3f03fcc82e80");
                pack._themes[0] = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                Assert.That(pack._themes[0] != null, Is.True);
                string[] updated = TerminalUIEditor.FriendlyThemeNames(pack);
                Assert.That(updated, Is.Not.SameAs(original));
                Assert.That(TerminalUIEditor.FriendlyThemeNames(pack), Is.SameAs(updated));
            }
            finally
            {
                Object.DestroyImmediate(pack);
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
#endif
}
