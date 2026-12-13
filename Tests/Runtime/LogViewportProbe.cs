namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System.Collections;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class LogViewportProbe
    {
        internal static TextField LastRow(ScrollView view)
        {
            ListView list = RequireList(view);
            return VisibleField(view, list.GetRootElementForIndex(list.itemsSource.Count - 1));
        }

        internal static TextField VisibleField(ScrollView view, VisualElement row)
        {
            TextField field = row?.Q<TextField>();
            if (field == null || !field.visible || row.resolvedStyle.display == DisplayStyle.None || !field.worldBound.Overlaps(view.contentViewport.worldBound))
            {
                return null;
            }
            return field;
        }

        internal static TextField FirstFullyVisibleField(ScrollView view)
        {
            // A recycled list offsets its realized rows with padding and transforms. Compare panel coordinates.
            Rect viewport = view.contentViewport.worldBound;
            VisualElement content = view.contentContainer;
            for (int index = 0; index < content.childCount; ++index)
            {
                TextField field = VisibleField(view, content[index]);
                if (field == null || string.IsNullOrEmpty(field.value))
                {
                    continue;
                }

                Rect bounds = field.worldBound;
                if (0f < bounds.height && viewport.yMin <= bounds.yMin && bounds.yMax <= viewport.yMax)
                {
                    return field;
                }
            }
            return null;
        }

        internal static IEnumerator FocusText(ScrollView view, TextField field, int frameBudget)
        {
            VisualElement input = field.Q("unity-text-input");
            Assert.That(input, Is.Not.Null, "Log rows use the native text input");
            ListView list = RequireList(view);
            Assert.That(list.tabIndex, Is.LessThan(0), "The list itself must stay out of the tab order");
            Assert.That(field.canGrabFocus, Is.True, $"The visible row must be able to take focus. {Describe(view)}");
            // The panel can report the outer ListView. Verify that this exact field also took focus.
            bool fieldFocused = false;
            VisualElement focused = null;
            field.RegisterCallback<FocusInEvent>(OnFocus, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(OnBlur, TrickleDown.TrickleDown);
            try
            {
                field.Focus();
                do
                {
                    yield return null;
                    focused = view.panel?.focusController?.focusedElement as VisualElement;
                    if (fieldFocused && field.panel != null && (focused == list || focused == field || (focused != null && field.Contains(focused))))
                    {
                        yield break;
                    }
                } while (0 < --frameBudget);
            }
            finally
            {
                field.UnregisterCallback<FocusInEvent>(OnFocus, TrickleDown.TrickleDown);
                field.UnregisterCallback<FocusOutEvent>(OnBlur, TrickleDown.TrickleDown);
            }

            Assert.Fail(
                $"Field focused {fieldFocused}. Panel reports {focused?.GetType().Name} [{focused?.name}]. Attached {field.panel != null}, "
                    + $"focusable {field.canGrabFocus}, input {input.canGrabFocus}, field {field.worldBound}. {Describe(view)}"
            );

            void OnFocus(FocusInEvent evt)
            {
                fieldFocused = true;
            }

            void OnBlur(FocusOutEvent evt)
            {
                fieldFocused = false;
            }
        }

        internal static string Describe(ScrollView view, int index = -1)
        {
            ListView list = RequireList(view);
            int target = index < 0 ? list.itemsSource.Count - 1 : index;
            VisualElement row = list.GetRootElementForIndex(target);
            TextField field = row?.Q<TextField>();
            VisualElement content = view.contentContainer;
            Scroller bar = view.verticalScroller;
            return $"Offset {bar.value} of {bar.highValue}, viewport {view.contentViewport.worldBound}, {content.childCount} rows, "
                + $"padding {content.resolvedStyle.paddingTop}, index {target}, row {row?.worldBound}, display {row?.resolvedStyle.display}, "
                + $"field {field?.worldBound}, visible {field?.visible}, text [{field?.value}].";
        }

        private static ListView RequireList(ScrollView view)
        {
            ListView list = view.GetFirstAncestorOfType<ListView>();
            Assert.That(list, Is.Not.Null, "A full ring uses the virtualized view");
            Assert.That(list.itemsSource.Count, Is.GreaterThan(0));
            return list;
        }
    }
}
