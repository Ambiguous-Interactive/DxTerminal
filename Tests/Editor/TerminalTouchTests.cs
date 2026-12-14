namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using Backend;
    using Input;
    using NUnit.Framework;
    using UnityEngine;

    public sealed class TerminalTouchTests
    {
        [Test]
        public void OnlyDevelopmentOptsIntoTapByDefault()
        {
            TerminalBuildProfile profile = ScriptableObject.CreateInstance<TerminalBuildProfile>();
            try
            {
                profile.UsePlayerConsole();
                Assert.That(profile.Editor.OpenGestures.HasFlagNoAlloc(OpenGestures.ThreeFingerTap), Is.False);
                Assert.That(profile.Release.OpenGestures.HasFlagNoAlloc(OpenGestures.ThreeFingerTap), Is.False);
                Assert.That(profile.Development.OpenGestures.HasFlagNoAlloc(OpenGestures.ThreeFingerTap), Is.True);
                Assert.That(profile.Development.OpenGestures.HasFlagNoAlloc(OpenGestures.CornerButton), Is.False);
                Assert.That(TerminalBuildOptions.Unrestricted.OpenGestures.HasFlagNoAlloc(OpenGestures.ThreeFingerTap), Is.False);
                Assert.That(TerminalBuildOptions.Unrestricted.OpenGestures.HasFlagNoAlloc(OpenGestures.Touch), Is.True);
                TerminalBuildOptions options = profile.Development;
                options.OpenGestures |= OpenGestures.CornerButton;
                string[] symbols = options.WithDefines(null);
                Assert.That(symbols, Does.Contain("DXTERMINAL_THREE_FINGER_TAP"));
                Assert.That(symbols, Does.Contain("DXTERMINAL_CORNER_BUTTON"));
                Assert.That(TerminalBuildOptions.RestoreDefines(System.Array.Empty<string>(), symbols), Is.Empty);
            }
            finally
            {
#if UNITY_EDITOR
                Object.DestroyImmediate(profile);
#endif
            }
        }

        [Test]
        public void StaggeredTapWaitsForLastLiftAndIgnoresReordering()
        {
            ThreeFingerTap tap = new();
            tap.Read(5, new Vector2(22, 5), true, false);
            Assert.That(tap.FinishFrame(1), Is.False);
            tap.Read(1, Vector2.zero, true, false);
            tap.Read(5, new Vector2(18, 5), false, false);
            tap.Read(2, Vector2.up, true, false);
            Assert.That(tap.FinishFrame(1.05), Is.False);
            tap.Read(5, new Vector2(21, 6), false, true);
            tap.Read(1, Vector2.zero, false, true);
            tap.Read(2, Vector2.up, false, false);
            Assert.That(tap.FinishFrame(1.15), Is.False);
            tap.Read(2, Vector2.up, false, true);
            Assert.That(tap.FinishFrame(1.20), Is.True);
            Assert.That(tap.FinishFrame(1.21), Is.False);
        }

        [TestCase("fourth")]
        [TestCase("cancel")]
        [TestCase("missing")]
        [TestCase("long")]
        [TestCase("drag")]
        [TestCase("replaced")]
        [TestCase("alreadyDown")]
        public void InterruptionCannotTriggerOrPoisonTheNextTap(string interruption)
        {
            ThreeFingerTap tap = new();
            tap.Read(0, Vector2.zero, !string.Equals(interruption, "alreadyDown", System.StringComparison.Ordinal), false);
            tap.Read(1, Vector2.up, true, false);
            tap.Read(2, Vector2.left, true, false);
            Assert.That(tap.FinishFrame(2), Is.False);
            if (string.Equals(interruption, "fourth", System.StringComparison.Ordinal))
            {
                tap.Read(3, Vector2.down, true, true);
            }
            if (string.Equals(interruption, "cancel", System.StringComparison.Ordinal))
            {
                tap.Cancel();
            }
            if (!string.Equals(interruption, "missing", System.StringComparison.Ordinal))
            {
                tap.Read(0, Vector2.zero, false, true);
            }
            tap.Read(1, string.Equals(interruption, "drag", System.StringComparison.Ordinal) ? new Vector2(40, 0) : Vector2.up, false, true);
            tap.Read(string.Equals(interruption, "replaced", System.StringComparison.Ordinal) ? 3 : 2, Vector2.left, false, true);
            Assert.That(tap.FinishFrame(string.Equals(interruption, "long", System.StringComparison.Ordinal) ? 3 : 2.15), Is.False);
            Assert.That(tap.FinishFrame(4), Is.False);
            for (int index = 0; index < 3; ++index)
            {
                tap.Read(index, Vector2.zero, true, false);
            }
            Assert.That(tap.FinishFrame(5), Is.False);
            for (int index = 0; index < 3; ++index)
            {
                tap.Read(index, Vector2.zero, false, true);
            }
            Assert.That(tap.FinishFrame(5.1), Is.True);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(4)]
        public void RequiresExactlyThreeFingers(int count)
        {
            ThreeFingerTap tap = new();
            for (int index = 0; index < count; ++index)
            {
                tap.Read(index, Vector2.zero, true, false);
            }
            Assert.That(tap.FinishFrame(0), Is.False);
            for (int index = 0; index < count; ++index)
            {
                tap.Read(index, Vector2.zero, false, true);
            }
            Assert.That(tap.FinishFrame(.2), Is.False);
        }
    }
}
