namespace WallstopStudios.DxCommandTerminal.UI
{
    using UnityEngine.UIElements;

    internal static class TerminalScrollBar
    {
        internal static void Attach(ScrollView view, string thumbName)
        {
            view.AddToClassList("terminal-scroll-view");
            // Paint the outer edge and leave pointer handling to the full-size Unity dragger.
            VisualElement dragger = view.verticalScroller.Q(className: "unity-base-slider__dragger");
            if (dragger == null || dragger.ClassListContains("terminal-scroll-thumb-target"))
            {
                return;
            }
            VisualElement thumb = new() { name = thumbName, pickingMode = PickingMode.Ignore };
            thumb.AddToClassList("terminal-scroll-thumb");
            dragger.AddToClassList("terminal-scroll-thumb-target");
            dragger.Add(thumb);
        }
    }
}
