namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine.UIElements;

    public sealed class TerminalPanelRenderTests
    {
        [Test]
        public void RuntimePanelExposesThePassesForThisEditor()
        {
            Type panelType = typeof(VisualElement).Assembly.GetType("UnityEngine.UIElements.RuntimePanel", throwOnError: true);
            (MethodInfo repaint, MethodInfo render) = TerminalSurfaceCapture.ResolvePanelPass(panelType);
            Assert.That(repaint.Name, Is.EqualTo("Repaint"));
#if UNITY_2021_3 || UNITY_2022_3
            Assert.That(render, Is.Null);
#else
            Assert.That(render.Name, Is.EqualTo("Render"));
#endif
        }

        [Test]
        public void InvalidPanelOrPassCountCannotReuseTheLastFrame()
        {
            VisualElement detached = new();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                TerminalSurfaceCapture.ForcePanelRender(detached, 0);
            });
            Assert.Throws<InvalidOperationException>(() =>
            {
                TerminalSurfaceCapture.ForcePanelRender(detached, 1);
            });
            Assert.Throws<InvalidOperationException>(() =>
            {
                TerminalSurfaceCapture.ResolvePanelPass(typeof(object));
            });
        }
    }
}
