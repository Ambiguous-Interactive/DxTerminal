namespace WallstopStudios.DxCommandTerminal.TestHost
{
    using System.Reflection;
    using Backend;
    using NUnit.Framework;
    using Samples;

    // Compile the imported sample itself. The test host has no Unity event loop.
    public sealed class LifecycleSampleTests
    {
        private static void Deliver(LifecycleCommands sample, string method)
        {
            MethodInfo callback = typeof(LifecycleCommands).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(callback, Is.Not.Null);
            callback.Invoke(sample, null);
        }

        [Test]
        public void PingSurvivesStartupAndUnregistersOnlyItsOwnHandle()
        {
            TerminalSession session = TerminalSession.Current;
            LifecycleCommands owner = new();
            LifecycleCommands duplicate = new();
            try
            {
                session.Apply(TerminalSession.Config.Default, force: true);
                Deliver(owner, "OnEnable");
                CommandShell original = Terminal.Shell;
                Assert.That(original.RunCommand("ping"), Is.True);

                session.Apply(TerminalSession.Config.Default, force: true);
                Assert.That(Terminal.Shell, Is.Not.SameAs(original));
                Assert.That(Terminal.Shell.RunCommand("ping"), Is.True, "The enabled sample must follow a replacement shell");
                Assert.That(original.Commands.ContainsKey("ping"), Is.False, "Release the handle from the old shell");

                Deliver(duplicate, "OnEnable");
                Deliver(duplicate, "OnDisable");
                Terminal.Reset();
                Assert.That(Terminal.Shell.RunCommand("ping"), Is.True, "A duplicate and an in-place reset leave the owner's command intact");
                Deliver(owner, "OnDisable");
                Assert.That(Terminal.Shell.Commands.ContainsKey("ping"), Is.False);
                Deliver(owner, "OnEnable");
                Assert.That(Terminal.Shell.RunCommand("ping"), Is.True);
            }
            finally
            {
                Deliver(duplicate, "OnDisable");
                Deliver(owner, "OnDisable");
                session.ResetState();
            }
        }
    }
}
