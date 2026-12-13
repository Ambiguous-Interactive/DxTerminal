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
            VisualElement content = view.contentContainer;
            return content.childCount == 0 ? null : VisibleField(view, content[content.childCount - 1]);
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
            // Compare panel coordinates so padding and scrolling count.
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
            // Let TextField choose its native focus target on each supported Editor.
            field.Focus();
            VisualElement focused = null;
            do
            {
                yield return null;
                focused = view.panel?.focusController?.focusedElement as VisualElement;
                if (focused == field || (focused != null && field.Contains(focused)))
                {
                    yield break;
                }
            } while (0 < --frameBudget);

            Assert.Fail(
                $"Log input lost focus to {focused?.GetType().Name} [{focused?.name}]. Attached {field.panel != null}, "
                    + $"focusable {field.canGrabFocus}, input {input.canGrabFocus}, field {field.worldBound}. {Describe(view)}"
            );
        }

        internal static string Describe(ScrollView view, int index = -1)
        {
            VisualElement content = view.contentContainer;
            int target = index < 0 ? content.childCount - 1 : index;
            VisualElement row = 0 <= target && target < content.childCount ? content[target] : null;
            TextField field = row?.Q<TextField>();
            Scroller bar = view.verticalScroller;
            return $"Offset {bar.value} of {bar.highValue}, viewport {view.contentViewport.worldBound}, {content.childCount} rows, "
                + $"padding {content.resolvedStyle.paddingTop}, index {target}, row {row?.worldBound}, display {row?.resolvedStyle.display}, "
                + $"field {field?.worldBound}, visible {field?.visible}, text [{field?.value}].";
        }
    }
}
