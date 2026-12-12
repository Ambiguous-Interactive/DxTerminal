#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System.Collections;
    using DxCommandTerminal.Editor;
    using DxCommandTerminal.Editor.Helper;
    using Input;
    using NUnit.Framework;
    using UI;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
#endif

    public sealed class TerminalInspectorLayoutTests
    {
        internal static void AssertFits(VisualElement root, int width)
        {
            Assert.That(root.panel, Is.Not.Null);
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
            Assert.That(measured, Is.GreaterThan(15), "No inspector text was measured.");
        }

        private static bool Visible(VisualElement element)
        {
            while (element != null)
            {
                if (element.resolvedStyle.display == DisplayStyle.None || element.resolvedStyle.visibility == Visibility.Hidden)
                {
                    return false;
                }
                element = element.parent;
            }
            return true;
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
                host.ShowUtility();
                host.rootVisualElement.Add(contents);
                contents.Bind(editor.serializedObject);
                contents.style.flexShrink = 0;
                contents.style.flexGrow = 0;
                foreach (int width in new[] { 300, 360, 480 })
                {
                    host.position = new Rect(32, 32, width, 700);
                    contents.style.width = width;
                    host.Repaint();
                    yield return null;
                    yield return null;
                    AssertFits(contents, width);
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
                host.Close();
                if (host != null)
                {
                    Object.DestroyImmediate(host);
                }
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
                PlayerInput original = owner.GetComponent<PlayerInput>();
#else
                TerminalKeyboardController original = owner.GetComponent<TerminalKeyboardController>();
#endif
                TerminalSetup.RepairInput(terminal);
                TerminalSetup.RepairInput(terminal);
#if ENABLE_INPUT_SYSTEM
                Assert.That(owner.GetComponents<PlayerInput>(), Has.Length.EqualTo(1));
                Assert.That(owner.GetComponent<PlayerInput>().actions != null, Is.True);
                Assert.That(owner.GetComponent<TerminalPlayerInputController>().terminal == terminal, Is.True);
#else
                Assert.That(owner.GetComponents<TerminalKeyboardController>(), Has.Length.EqualTo(1));
                Assert.That(owner.GetComponent<TerminalKeyboardController>().terminal == terminal, Is.True);
#endif
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
#if ENABLE_INPUT_SYSTEM
                Assert.That(owner.GetComponent<PlayerInput>() == original, Is.True);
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

        private sealed class Host : EditorWindow { }
    }
}
#endif
