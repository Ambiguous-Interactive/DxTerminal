namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using NUnit.Framework;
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
