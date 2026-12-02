namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;
    using Backend;
    using Helper;
    using NUnit.Framework;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using Application = UnityEngine.Device.Application;

    public sealed class CommandShellTests
    {
        [TearDown]
        public void TearDown()
        {
            if (TerminalUI.Instance != null)
            {
                UnityEngine.Object.Destroy(TerminalUI.Instance.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator UnescapedQuotes()
        {
            yield return TerminalTests.SpawnTerminal(resetStateOnInit: true);

            int logCount = 0;
            Exception exception = null;
            Action<string> assertion = null;

            /*
               These tests assert per-command logging only; applying deferred
               registration up front keeps its readiness log out of the window.
            */
            Terminal.Shell.EnsureAutoCommandsRegistered();

            Application.logMessageReceived += HandleMessageReceived;
            try
            {
                CommandShell shell = Terminal.Shell;
                Assert.That(shell != null, "Terminal.Shell should not be null after SpawnTerminal");
                CommandHistory history = Terminal.History;
                Assert.That(history != null, "Terminal.History should not be null after SpawnTerminal");

                int expectedLogCount = 0;
                assertion = message =>
                {
                    Assert.AreEqual(string.Empty, message, "Expected empty log message for lone single-quote argument");
                };
                string command = "log '             ";
                shell.RunCommand(command);
                Assert.AreEqual(++expectedLogCount, logCount, $"Log count mismatch after running: {command}");
                Assert.That(exception == null, $"Error running {command}: {exception}");
                string[] logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log"), $"Expected history to contain 'log':{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                string expected = "' abd      \"   ";
                assertion = message =>
                {
                    Assert.AreEqual(expected.Substring(1), message, "Unescaped quote should consume rest of string excluding opening quote");
                };
                command = "log " + expected;
                shell.RunCommand(command);
                Assert.AreEqual(++expectedLogCount, logCount, $"Log count mismatch after running: {command}");
                Assert.That(exception == null, $"Error running {command}: {exception}");
                logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log " + expected), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
            }
            finally
            {
                Application.logMessageReceived -= HandleMessageReceived;
            }

            yield break;

            void HandleMessageReceived(string message, string stackTrace, LogType type)
            {
                ++logCount;
                try
                {
                    assertion?.Invoke(message);
                }
                catch (Exception e)
                {
                    exception = e;
                    throw;
                }
            }
        }

        [UnityTest]
        public IEnumerator LogCommandEscapesUserTextForUnityConsole()
        {
            yield return TerminalTests.SpawnTerminal(resetStateOnInit: true);

            /*
               These tests assert per-command logging only; applying deferred
               registration up front keeps its readiness log out of the window.
            */
            Terminal.Shell.EnsureAutoCommandsRegistered();

            /*
                The `log` command hands developer-typed text to Debug.Log, whose
                sink is Unity's Console window and the player log - surfaces the
                in-game funnel never sanitizes - so the command escapes before
                the call. A right-to-left override in the argument would
                otherwise render "Adminexe" for a name the project does not
                hold. The escape is idempotent, so the in-game terminal, which
                captures this same call through the funnel, shows this same
                text either way.
            */
            const string hostile = "Admin\u202Eexe";
            const string expected = "Admin\\u202Eexe";
            string consoleMessage = null;
            int messageCount = 0;

            Application.logMessageReceived += HandleMessageReceived;
            try
            {
                Terminal.Shell.RunCommand($"log {hostile}");
            }
            finally
            {
                Application.logMessageReceived -= HandleMessageReceived;
            }

            Assert.AreEqual(1, messageCount, $"Expected exactly one console message for 'log {hostile}'");
            Assert.AreEqual(expected, consoleMessage, "The log command must escape its arguments before Unity's Console shows them");

            /*
                The funnel captures this same Debug.Log call and sanitizes it
                again, which is a same-reference pass, so the in-game terminal
                shows this same text. That consistency is pinned where the
                buffer is the asserted surface:
                TerminalUISemanticTests.TheLogCommandShowsTheTerminalTheTextUnityConsoleSees.
            */

            yield break;

            void HandleMessageReceived(string message, string stackTrace, LogType type)
            {
                ++messageCount;
                consoleMessage = message;
            }
        }

        [UnityTest]
        public IEnumerator RunCommandLineNominal()
        {
            yield return TerminalTests.SpawnTerminal(resetStateOnInit: true);

            int logCount = 0;
            Exception exception = null;
            Action<string> assertion = null;

            /*
               These tests assert per-command logging only; applying deferred
               registration up front keeps its readiness log out of the window.
            */
            Terminal.Shell.EnsureAutoCommandsRegistered();

            Application.logMessageReceived += HandleMessageReceived;
            try
            {
                CommandShell shell = Terminal.Shell;
                Assert.That(shell != null);
                CommandHistory history = Terminal.History;
                Assert.That(history != null);

                int expectedLogCount = 0;
                assertion = message =>
                {
                    Assert.AreEqual(string.Empty, message);
                };
                string command = "log";
                shell.RunCommand(command);
                Assert.That(exception == null, $"Error running {command}: {exception}");
                Assert.AreEqual(++expectedLogCount, logCount);
                string[] logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                assertion = message =>
                {
                    Assert.AreEqual("test", message);
                };
                command = "log test";
                shell.RunCommand(command);
                Assert.AreEqual(++expectedLogCount, logCount);
                Assert.That(exception == null, $"Error running {command}: {exception}");
                logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log test"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                assertion = message =>
                {
                    Assert.AreEqual("quoted argument", message);
                };
                command = "log \"quoted argument\"";
                shell.RunCommand(command);
                Assert.AreEqual(++expectedLogCount, logCount);
                Assert.That(exception == null, $"Error running {command}: {exception}");
                logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log test"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log \"quoted argument\""), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                assertion = message =>
                {
                    Assert.AreEqual("multi argument", message);
                };
                command = "log multi argument";
                shell.RunCommand("log multi argument");
                Assert.AreEqual(++expectedLogCount, logCount);
                Assert.That(exception == null, $"Error running {command}: {exception}");
                logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log test"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log \"quoted argument\""), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log multi argument"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                assertion = message =>
                {
                    Assert.AreEqual("a a a a a a aaaa aa aaa d", message);
                };
                command = "log a a a a a a aaaa aa aaa d";
                shell.RunCommand(command);
                Assert.AreEqual(++expectedLogCount, logCount);
                Assert.That(exception == null, $"Error running {command}: {exception}");
                logs = history.GetHistory(true, true).ToArray();
                Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log test"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log \"quoted argument\""), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                Assert.IsTrue(logs.Contains("log a a a a a a aaaa aa aaa d"), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                char[] quotes = CommandArg.Quotes.ToArray();
                CommandArg.Quotes.Clear();
                CommandArg.Quotes.Add('"');
                CommandArg.Quotes.Add('\'');
                try
                {
                    int simpleCommandCount = 1;
                    foreach (char quote in CommandArg.Quotes)
                    {
                        string expected = $"{quote}     {quote} {quote} aa bbb ccc  {quote} {quote}{Environment.NewLine}abd {Environment.NewLine} \r \t \n__{quote}";
                        foreach (char otherQuote in CommandArg.Quotes.Except(new[] { quote }))
                        {
                            expected += $" {quote}  {otherQuote}ab {quote}";
                        }

                        expected += $" {quote}{quote} final string";
                        assertion = message =>
                        {
                            Assert.AreEqual(
                                /*
                                    The console shows the sanitized text: the log
                                    command escapes before Debug.Log, so a CR the
                                    command carried arrives as a line feed, the
                                    same normalization the in-game funnel applies.
                                    The sanitized expectation keeps the break's
                                    position, so a parse that dropped the CR still
                                    fails here.
                                */
                                LogTextSanitizer.Sanitize(expected.Replace(quote.ToString(), string.Empty)),
                                message
                            );
                        };
                        command = "log " + expected;
                        shell.RunCommand(command);
                        Assert.AreEqual(++expectedLogCount, logCount);
                        Assert.That(exception == null, $"Error running {command}: {exception}");
                        logs = history.GetHistory(true, true).ToArray();
                        Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                        Assert.IsTrue(logs.Contains(command), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                        expected = $"{quote}{quote}";
                        assertion = message =>
                        {
                            Assert.AreEqual(
                                /*
                                    The console shows the sanitized text: the log
                                    command escapes before Debug.Log, so a CR the
                                    command carried arrives as a line feed, the
                                    same normalization the in-game funnel applies.
                                    The sanitized expectation keeps the break's
                                    position, so a parse that dropped the CR still
                                    fails here.
                                */
                                LogTextSanitizer.Sanitize(expected.Replace(quote.ToString(), string.Empty)),
                                message
                            );
                        };
                        command = "log " + expected;
                        shell.RunCommand(command);
                        Assert.AreEqual(++expectedLogCount, logCount);
                        Assert.That(exception == null, $"Error running {command}: {exception}");
                        logs = history.GetHistory(true, true).ToArray();
                        Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                        Assert.IsTrue(logs.Contains(command), $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");

                        expected = $"{quote}";
                        assertion = message =>
                        {
                            Assert.AreEqual(string.Empty, message);
                        };
                        command = "log " + expected;
                        shell.RunCommand(command);
                        Assert.AreEqual(++expectedLogCount, logCount);
                        Assert.That(exception == null, $"Error running {command}: {exception}");
                        logs = history.GetHistory(true, true).ToArray();
                        Assert.AreEqual(expectedLogCount, logs.Length, $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
                        Assert.AreEqual(
                            ++simpleCommandCount,
                            logs.Count(message =>
                            {
                                return string.Equals(message, "log");
                            }),
                            $"Unexpected logs:{Environment.NewLine}{string.Join(Environment.NewLine, logs)}"
                        );
                    }
                }
                finally
                {
                    CommandArg.Quotes.Clear();
                    CommandArg.Quotes.AddRange(quotes);
                }

                StringBuilder errorBuilder = new();
                bool anyError = false;
                bool initialHadError = Terminal.Shell.HasErrors;
                while (Terminal.Shell.TryConsumeErrorMessage(out string errorMessage))
                {
                    anyError = true;
                    errorBuilder.AppendLine(errorMessage);
                }

                Assert.IsFalse(anyError, errorBuilder.ToString());
                Assert.IsFalse(initialHadError, "Shell reported errors, but was unable to consume error messages!");
            }
            finally
            {
                Application.logMessageReceived -= HandleMessageReceived;
            }

            yield break;

            void HandleMessageReceived(string message, string stackTrace, LogType type)
            {
                ++logCount;
                try
                {
                    assertion?.Invoke(message);
                }
                catch (Exception e)
                {
                    exception = e;
                    throw;
                }
            }
        }

        /*
            A developer's handler can throw, and the two registration shapes
            dispatch differently, so both are pinned by the same contract: the
            failure is queued where every other failure is queued, the frames
            stay with Unity's logger, and the shell keeps running commands
            afterwards.
         */
        [TestCase(true)]
        [TestCase(false)]
        public void AThrowingHandlerIsContainedReportedAndRecoverable(bool contextAware)
        {
            CommandShell shell = new(new CommandHistory(16));
            int invocations = 0;
            Assert.IsTrue(
                contextAware
                    ? shell.AddCommand(
                        new CommandDefinition
                        {
                            Name = "throwingCommand",
                            Handler = (context, arguments) =>
                            {
                                Throw();
                            },
                        }
                    )
                    : shell.AddCommand("throwingCommand", arguments =>
                    {
                        Throw();
                    }),
                "Sanity: the throwing command registers"
            );
            Assert.IsTrue(shell.AddCommand("recoverCommand", arguments => { }), "Sanity: the command that runs afterwards registers");

            LogAssert.Expect(LogType.Exception, new Regex("handler exploded"));

            Assert.IsTrue(shell.RunCommand("throwingCommand"), "The command ran, so the shell still answers that it ran");
            Assert.AreEqual(1, invocations, "The handler ran once");
            Assert.IsTrue(shell.TryConsumeErrorMessage(out string error), "A thrown handler is reported where every other failure is");
            StringAssert.Contains("throwingCommand", error, "The report names the command");
            StringAssert.Contains("InvalidOperationException", error, "The report names what was thrown");
            StringAssert.Contains("handler exploded", error, "The report carries the message");
            Assert.IsFalse(shell.TryConsumeErrorMessage(out _), "One failure reports one message");

            Assert.IsTrue(shell.RunCommand("recoverCommand"), "A command after the failure still runs");

            void Throw()
            {
                ++invocations;
                throw new InvalidOperationException("handler exploded");
            }
        }

        /*
            Clear-state contract (issue #64): ClearCustomCommands clears every
            registered command including the auto-registered set, so the
            auto-registered tracking state must never describe commands that
            are gone.
         */
        [Test]
        public void ClearCustomCommandsClearsAutoStateAndReturnsTotalCount()
        {
            CommandShell shell = new CommandShell(new CommandHistory(16));
            shell.InitializeAutoRegisteredCommands();
            Assert.IsNotEmpty(shell.AutoRegisteredCommands, "Sanity: expected discovered auto commands to register");
            Assert.IsTrue(shell.AddCommand(new CommandDefinition { Name = "customClearProbe", Handler = (_, _) => { } }), "Sanity: custom registration must succeed");

            int expectedCount = shell.AutoRegisteredCommands.Count + 1;
            int cleared = shell.ClearCustomCommands();

            Assert.AreEqual(expectedCount, cleared, "The returned count must cover auto and custom commands alike");
            Assert.AreEqual(0, shell.Commands.Count, "ClearCustomCommands must leave no commands registered");
            Assert.IsEmpty(shell.AutoRegisteredCommands, "AutoRegisteredCommands must not list removed commands (issue #64)");
            Assert.IsFalse(shell.AutoCommandsRegistered, "Clearing a registered shell must reset the readiness flag the terminal restore path keys on");
            Assert.AreEqual(0, shell.ClearAutoRegisteredCommands(), "A later auto clear must find nothing left to remove");
        }

        [Test]
        public void ClearCustomCommandsCancelsDeferredRegistration()
        {
            CommandShell shell = new CommandShell(new CommandHistory(16));
            shell.InitializeAutoRegisteredCommands(deferRegistration: true);
            Assert.AreEqual(0, shell.ClearCustomCommands(), "Nothing is registered before readiness");

            shell.EnsureAutoCommandsRegistered();

            Assert.IsFalse(shell.AutoCommandsRegistered, "Clearing must cancel the pending deferred registration");
            Assert.AreEqual(0, shell.Commands.Count, "Cleared shells must not resurrect auto commands through readiness");
        }

        [Test]
        public void ClearAllCommandsReturnsTotalRegisteredCount()
        {
            CommandShell shell = new CommandShell(new CommandHistory(16));
            shell.InitializeAutoRegisteredCommands();
            Assert.IsTrue(shell.AddCommand(new CommandDefinition { Name = "customClearProbeA", Handler = (_, _) => { } }));
            Assert.IsTrue(shell.AddCommand(new CommandDefinition { Name = "customClearProbeB", Handler = (_, _) => { } }));

            int expectedCount = shell.AutoRegisteredCommands.Count + 2;
            Assert.AreEqual(expectedCount, shell.ClearAllCommands());
            Assert.AreEqual(0, shell.Commands.Count);
            Assert.IsEmpty(shell.AutoRegisteredCommands);
        }

        [Test]
        public void ClearCustomCommandsOnEmptyShellReturnsZero()
        {
            CommandShell shell = new CommandShell(new CommandHistory(16));
            Assert.AreEqual(0, shell.ClearCustomCommands());
            Assert.AreEqual(0, shell.ClearAllCommands());
        }
    }
}
