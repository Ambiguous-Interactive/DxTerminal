#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System.Collections;
    using DxCommandTerminal.Editor;
    using DxCommandTerminal.Editor.CustomEditors;
    using DxCommandTerminal.Editor.Helper;
    using Input;
    using NUnit.Framework;
    using Themes;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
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

#if ENABLE_INPUT_SYSTEM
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
                Button repair = editor.CreateInspectorGUI().Q<Button>("FixController");
                Assert.That(repair, Is.Not.Null);
                Assert.That(repair.text, Is.EqualTo("Use default actions"));
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                TerminalSetup.RepairInput(terminal);
                input.Update();
                Assert.That(actions.objectReferenceValue == shipped, Is.True);
                Assert.That(map.stringValue, Is.EqualTo("DxTerminal"));
                Assert.That(controller.toggleSmallActionName, Is.EqualTo("ToggleSmall"));
                Assert.That(editor.CreateInspectorGUI().Q<Button>("FixController"), Is.Null);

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
                TerminalSetup.RepairInput(terminal);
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
