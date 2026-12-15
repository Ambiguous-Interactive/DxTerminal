namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.IO;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEngine;
    using UnityEngine.UIElements;

    public sealed class TerminalPanelRenderTests
    {
        [Test]
        public void ArchivedProjectReportsOnlyACompleteCaptureRevision()
        {
            string project = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(project);
            try
            {
                Assert.That(TerminalSurfaceCapture.TryReadArchivedRevision(project), Is.Null);
                string stamp = Path.Combine(project, ".dxt-capture-revision");
                const string revision = "a34b5d61d62a80a214f2877c02269a13b27a1190";
                File.WriteAllText(stamp, revision.Substring(0, 8));
                Assert.That(TerminalSurfaceCapture.TryReadArchivedRevision(project), Is.Null);
                File.WriteAllText(stamp, new string('z', 40));
                Assert.That(TerminalSurfaceCapture.TryReadArchivedRevision(project), Is.Null);
                File.WriteAllText(stamp, revision + "\r\n");
                Assert.That(TerminalSurfaceCapture.TryReadArchivedRevision(project), Is.EqualTo(revision));
            }
            finally
            {
                Directory.Delete(project, true);
            }
        }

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
        public void SelectedInkCanRemainOpaqueButMustBeInsideTheHighlight()
        {
            Color32 paper = Color.white;
            Color32 ink = Color.black;
            Color32 fill = new(232, 236, 235, 255);
            Color32[] before = { paper, ink, ink, ink, paper };
            Assert.That(Count(new[] { fill, ink, ink, ink, fill }), Is.EqualTo(3));
            Assert.That(Count(new[] { fill, fill, fill, fill, fill }), Is.Zero);
            Assert.That(Count(new[] { paper, ink, ink, ink, fill }), Is.Zero);
            Assert.That(Count(new[] { fill, ink, ink, ink, paper }), Is.Zero);
            Assert.That(Count(new[] { fill, paper, paper, paper, fill }), Is.Zero);
            Color32[] gap = { paper, paper, ink, ink, paper };
            Assert.That(TerminalSurfaceCaptureTests.CountSelectedInk(gap, new[] { fill, paper, ink, ink, fill }, 5, 0xFFFFFF, fill, 4.5), Is.Zero);
            Color32[] rows = { paper, ink, ink, paper };
            Assert.That(TerminalSurfaceCaptureTests.CountSelectedInk(rows, new[] { fill, ink, ink, fill }, 2, 0xFFFFFF, fill, 4.5), Is.Zero);

            int Count(Color32[] selected)
            {
                return TerminalSurfaceCaptureTests.CountSelectedInk(before, selected, 5, 0xFFFFFF, fill, 4.5);
            }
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
