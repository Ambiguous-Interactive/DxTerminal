namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections.Generic;
    using Attributes;
    using Backend;
    using NUnit.Framework;

    /*
        End-to-end pins for typed [RegisterCommand] methods (#237 E3c): the
        generated builder factory registers through the same builder path a
        hand-written CommandBuilder uses, so the typed command and the equal
        builder command share usage text, errors, and completions, and the
        [Arg] rules reach validation and completion.
    */
    public static class TypedCommandFixtures
    {
        public static IReadOnlyList<string> Destinations
        {
            get { return new[] { "harbor", "summit", "vault" }; }
        }

        public static int HealInvocations;
        public static int LastHealAmount = -1;
        public static string LastHealTarget;

        public static int TravelInvocations;
        public static CommandExecutionContext LastTravelContext;
        public static string LastDestination;
        public static TravelMode LastMode;
        public static int[] LastStopDurations = Array.Empty<int>();

        [RegisterCommand("typedheal", Help = "Heals a target", Group = "Cheats", Tier = CommandTier.Tester)]
        public static void TypedHeal([Arg(Min = 1, Max = 100)] int amount, [Arg(Choices = new[] { "self", "ally", "enemy" })] string target = "self")
        {
            HealInvocations++;
            LastHealAmount = amount;
            LastHealTarget = target;
        }

        /*
            The obsolete flags map at registration like every other path:
            EditorOnly removes Player from the typed command's contexts and
            DevelopmentOnly pins the Developer tier.
         */
#pragma warning disable 618
        [RegisterCommand("typedsafe", Help = "Never runs outside the editor", Tier = CommandTier.Tester, EditorOnly = true, DevelopmentOnly = true)]
#pragma warning restore 618
        public static void TypedSafe() { }

        [RegisterCommand("typedtravel", Help = "Sends the hero somewhere")]
        public static void TypedTravel(
            CommandExecutionContext context = default,
            [Arg(ChoicesFrom = nameof(Destinations))] string destination = "harbor",
            [Arg(Help = "how to get there")] TravelMode mode = TravelMode.Walk,
            params int[] stopDurations
        )
        {
            TravelInvocations++;
            LastTravelContext = context;
            LastDestination = destination;
            LastMode = mode;
            LastStopDurations = stopDurations;
        }

        /*
            Nested at the end per member-ordering (rule 20); explicit values
            and the placeholder ordinal keep the enum convention.
        */
        public enum TravelMode
        {
            [Obsolete("Placeholder ordinal")]
            Unknown = 0,
            Walk = 1,
            Fly = 2,
        }
    }

    public sealed class TypedCommandRegistrationTests
    {
        private static readonly Func<CommandExecutionContext> GameplayContext = () =>
        {
            return new CommandExecutionContext(CommandExecutionContexts.EditorPlayMode);
        };

        private Func<CommandExecutionContext> _previousAmbientProvider;

        private static CommandShell Shell()
        {
            CommandShell shell = new CommandShell(new CommandHistory(16));
            shell.InitializeAutoRegisteredCommands();
            return shell;
        }

        /*
            The builder twin registers before the typed command: user
            commands win over auto ones, so this shell answers for the
            hand-written registration while fresh shells answer for the
            typed one under the same name.
         */
        private static CommandShell TwinShell()
        {
            CommandShell shell = new CommandShell(new CommandHistory(16));
            CommandBuilder twin = CommandBuilder
                .Create("typedheal", "Heals a target")
                .Group("Cheats")
                .Tier(CommandTier.Tester)
                .Arg<int>("amount", spec =>
                {
                    return spec.Required().Range(1, 100);
                })
                .Arg<string>("target", spec =>
                {
                    return spec.Default("self").Choices("self", "ally", "enemy");
                })
                .Handler((_, _) => { });
            Assert.IsTrue(shell.AddCommand(twin, out _), "Sanity: the builder twin registers");
            shell.InitializeAutoRegisteredCommands();
            return shell;
        }

        private static string ConsumeError(CommandShell shell)
        {
            return shell.TryConsumeErrorMessage(out string error) ? error : null;
        }

        [SetUp]
        public void SetUp()
        {
            _previousAmbientProvider = CommandExecutionContext.AmbientContextProvider;
            CommandExecutionContext.AmbientContextProvider = GameplayContext;
        }

        [TearDown]
        public void TearDown()
        {
            CommandExecutionContext.AmbientContextProvider = _previousAmbientProvider;
        }

        [Test]
        public void TypedCommandRegistersWithBuilderParity()
        {
            CommandShell shell = Shell();

            Assert.IsTrue(shell.AutoRegisteredCommands.Contains("typedheal"), "The typed command was not registered by the generated catalog");
            Assert.IsTrue(shell.Commands.TryGetValue("typedheal", out CommandInfo typed), "Typed command missing from the shell");

            CommandShell twinShell = TwinShell();
            Assert.IsTrue(twinShell.Commands.TryGetValue("typedheal", out CommandInfo built), "Builder twin missing from the shell");
            Assert.AreEqual(built.minArgCount, typed.minArgCount, "Typed and builder commands disagree on required argument count");
            Assert.AreEqual(built.maxArgCount, typed.maxArgCount, "Typed and builder commands disagree on the argument bound");
            Assert.AreEqual(built.hint, typed.hint, "Typed and builder commands disagree on the derived usage hint");
            Assert.AreEqual(built.help, typed.help, "Typed and builder commands disagree on help");
            Assert.AreEqual(CommandExecutionContextSets.Gameplay, typed.executionContexts, "Typed commands default to the gameplay contexts");
            Assert.AreEqual(CommandTier.Tester, typed.tier, "The attribute's tier carries to registration");
            Assert.AreEqual("Cheats", typed.group, "The attribute's group carries to registration");
        }

        [Test]
        public void TypedCommandMatchesBuilderErrors()
        {
            string[] badLines = { "typedheal", "typedheal 0", "typedheal abc", "typedheal 5 nope", "typedheal 5 6 7" };

            CommandShell shell = Shell();
            CommandShell twinShell = TwinShell();

            foreach (string line in badLines)
            {
                shell.RunCommand(line);
                string typedError = ConsumeError(shell);

                twinShell.RunCommand(line);
                string builderError = ConsumeError(twinShell);

                Assert.AreEqual(builderError, typedError, "Typed and builder commands must report identical errors for '" + line + "'");
            }
        }

        [Test]
        public void TypedCommandFlagsMapAtRegistration()
        {
            CommandShell shell = Shell();

            Assert.IsTrue(shell.Commands.TryGetValue("typedsafe", out CommandInfo safe), "The flagged typed command was not registered");
            Assert.AreEqual(CommandExecutionContexts.EditorPlayMode, safe.executionContexts, "EditorOnly removes Player from the typed command's contexts");
            Assert.AreEqual(CommandTier.Developer, safe.tier, "DevelopmentOnly pins the Developer tier");
        }

        [Test]
        public void TypedCommandDispatchesWithDefaultsAndRange()
        {
            CommandShell shell = Shell();
            TypedCommandFixtures.HealInvocations = 0;

            Assert.IsTrue(shell.RunCommand("typedheal 50"));
            Assert.AreEqual(1, TypedCommandFixtures.HealInvocations, "The typed handler did not run");
            Assert.AreEqual(50, TypedCommandFixtures.LastHealAmount);
            Assert.AreEqual("self", TypedCommandFixtures.LastHealTarget, "The omitted optional argument must read its default");

            /*
                Spec-level rejections enqueue the builder's validation error;
                the handler must not run.
             */
            shell.RunCommand("typedheal 0");
            Assert.AreEqual("amount must be 1–100. You typed 0.", ConsumeError(shell), "The [Arg] range produces the builder's validation error");
            Assert.AreEqual(1, TypedCommandFixtures.HealInvocations, "A range violation must not run the handler");
        }

        [Test]
        public void TypedCommandMatchesBuilderCompletions()
        {
            CommandShell shell = Shell();
            CommandShell twinShell = TwinShell();
            List<CommandCompletion> typedResults = new List<CommandCompletion>();
            List<CommandCompletion> builderResults = new List<CommandCompletion>();
            CommandExecutionContext context = CommandExecutionContext.Current;

            Assert.IsTrue(shell.TryComplete(context, "typedheal 50 ", 13, typedResults, out _));
            Assert.IsTrue(twinShell.TryComplete(context, "typedheal 50 ", 13, builderResults, out _));
            CollectionAssert.AreEqual(
                builderResults.ConvertAll(completion =>
                {
                    return completion.InsertionText;
                }),
                typedResults.ConvertAll(completion =>
                {
                    return completion.InsertionText;
                }),
                "Stage 1 must offer the same completion candidates"
            );
            CollectionAssert.AreEqual(
                new[] { "self", "ally", "enemy" },
                typedResults.ConvertAll(completion =>
                {
                    return completion.InsertionText;
                })
            );

            typedResults.Clear();
            Assert.IsTrue(shell.TryComplete(context, "typedheal 50 e", 14, typedResults, out _));
            CollectionAssert.AreEqual(
                new[] { "enemy" },
                typedResults.ConvertAll(completion =>
                {
                    return completion.InsertionText;
                }),
                "The active token filters the choices"
            );
        }

        [Test]
        public void TypedCommandInjectsContextChoicesAndRemaining()
        {
            CommandShell shell = Shell();
            TypedCommandFixtures.TravelInvocations = 0;

            Assert.IsTrue(shell.RunCommand("typedtravel summit"));
            Assert.AreEqual(1, TypedCommandFixtures.TravelInvocations);
            Assert.AreEqual(CommandExecutionContexts.EditorPlayMode, TypedCommandFixtures.LastTravelContext.Environment, "The injected context carries the ambient environment");
            Assert.AreEqual("summit", TypedCommandFixtures.LastDestination);
            Assert.AreEqual(TypedCommandFixtures.TravelMode.Walk, TypedCommandFixtures.LastMode, "The omitted enum argument reads its default");
            CollectionAssert.AreEqual(Array.Empty<int>(), TypedCommandFixtures.LastStopDurations, "No trailing tokens read as an empty remaining array");

            Assert.IsTrue(shell.RunCommand("typedtravel vault fly 3 7"));
            Assert.AreEqual(2, TypedCommandFixtures.TravelInvocations);
            Assert.AreEqual("vault", TypedCommandFixtures.LastDestination);
            Assert.AreEqual(TypedCommandFixtures.TravelMode.Fly, TypedCommandFixtures.LastMode, "The enum parses by name");
            CollectionAssert.AreEqual(new[] { 3, 7 }, TypedCommandFixtures.LastStopDurations, "Trailing tokens collect into the remaining array");

            /*
                Dynamic choices inform completion only; execution validation
                stays with the command, so an off-list value dispatches.
             */
            Assert.IsTrue(shell.RunCommand("typedtravel crater"));
            Assert.AreEqual("crater", TypedCommandFixtures.LastDestination);
        }

        [Test]
        public void TypedCommandCompletesDynamicChoices()
        {
            CommandShell shell = Shell();
            List<CommandCompletion> results = new List<CommandCompletion>();
            CommandExecutionContext context = CommandExecutionContext.Current;

            Assert.IsTrue(shell.TryComplete(context, "typedtravel ", 12, results, out _));
            CollectionAssert.AreEqual(
                new[] { "harbor", "summit", "vault" },
                results.ConvertAll(completion =>
                {
                    return completion.InsertionText;
                }),
                "ChoicesFrom supplies the completion candidates"
            );
        }
    }
}
