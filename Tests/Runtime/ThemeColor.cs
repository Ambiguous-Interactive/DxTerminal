namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal static class ThemeColor
    {
        /*
            A USS variable can supply a descendant's color without appearing
            in that descendant's customStyle. Check the nearest declaration
            first so a Classic contrast correction takes priority over the root.
         */
        internal static Color32 Read(VisualElement target, string variable)
        {
            CustomStyleProperty<Color> property = new(variable);
            for (VisualElement owner = target; owner != null; owner = owner.parent)
            {
                if (owner.customStyle.TryGetValue(property, out Color color))
                {
                    return color;
                }
            }
            throw new AssertionException($"{variable} has no definition for {target.name}.");
        }
    }
}
