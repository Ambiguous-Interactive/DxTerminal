#if UNITY_6000_0_OR_NEWER && UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System.Collections;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.TestTools;
    using UnityEngine.UIElements;

    /*
        The graphics project compiles both clipboard fixtures into the Play
        Mode assembly as well. Keep their data, assertions and clipboard
        checks identical. Give selection reads a real panel and a focused
        field with a layout before each case.
     */
    public abstract class PanelClipboard
    {
        protected TextField Field { get; private set; }

        protected int? ExpectedCaret { get; set; }

        protected string CaretLabel { get; set; }

        private GameObject _owner;
        private PanelSettings _settings;

        [UnitySetUp]
        public IEnumerator AttachClipboardField()
        {
            ExpectedCaret = null;
            CaretLabel = null;
            const string Theme = "Packages/com.wallstop-studios.dxcommandterminal/Styles/TerminalThemeSettings-Base.tss";
            _settings = ScriptableObject.CreateInstance<PanelSettings>();
            _settings.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(Theme);
            Assert.That(_settings.themeStyleSheet != null, Theme);
            _owner = new GameObject("ClipboardPanel");
            _owner.SetActive(false);
            UIDocument document = _owner.AddComponent<UIDocument>();
            document.panelSettings = _settings;
            _owner.SetActive(true);
            Field = new TextField();
            document.rootVisualElement.Add(Field);
            for (int frame = 0; frame < 30; ++frame)
            {
                yield return null;
                if (Field.panel != null && 0f < Field.contentRect.width && 0f < Field.contentRect.height)
                {
                    break;
                }
            }

            Assert.That(Field.panel, Is.Not.Null);
            Assert.That(Field.contentRect.width, Is.GreaterThan(0f));
            Assert.That(Field.contentRect.height, Is.GreaterThan(0f));
        }

        [UnityTearDown]
        public IEnumerator ReleaseClipboardField()
        {
            try
            {
                if (ExpectedCaret.HasValue)
                {
                    // The getters clamp to the rendered text. Wait for the paste to draw, without rewriting the caret.
                    yield return null;
                    yield return null;
                    CheckRenderedCaret();
                }
            }
            finally
            {
                Field = null;
                if (_owner != null)
                {
                    Object.Destroy(_owner);
                }

                if (_settings != null)
                {
                    Object.Destroy(_settings);
                }
            }

            yield return null;
        }

        protected TextField PrepareField(string value)
        {
            Assert.That(Field, Is.Not.Null);
            // A focused empty field can keep an empty selection range until the next render.
            Field.Blur();
            Field.SetValueWithoutNotify(value);
            Field.Focus();
            VisualElement focused = Field.focusController.focusedElement as VisualElement;
            Assert.That(focused != null && (focused == Field || Field.Contains(focused)), "The input has keyboard focus.");
            return Field;
        }

        protected void CheckRenderedCaret()
        {
            if (ExpectedCaret.HasValue)
            {
                Assert.That(Field.cursorIndex, Is.EqualTo(ExpectedCaret.Value), CaretLabel);
                Assert.That(Field.selectIndex, Is.EqualTo(ExpectedCaret.Value), CaretLabel);
            }
        }
    }

    public sealed partial class TextFieldCopyCutTests : PanelClipboard
    {
        partial void UsePanelField(ref TextField field, string value)
        {
            field = PrepareField(value);
        }
    }

    public sealed partial class TextFieldPasteTests : PanelClipboard
    {
        partial void CheckAfterPanelLayout(TextField field, int expectedCaret, string label, ref bool deferred)
        {
            Assert.That(field, Is.SameAs(Field));
            Assert.That(ExpectedCaret.HasValue, Is.False);
            ExpectedCaret = expectedCaret;
            CaretLabel = label;
            deferred = true;
        }

        partial void UsePanelField(ref TextField field, string value)
        {
            field = PrepareField(value);
        }
    }
}
#endif
