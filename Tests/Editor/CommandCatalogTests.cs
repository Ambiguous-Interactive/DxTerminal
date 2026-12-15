namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;
    using Attributes;
    using Backend;
    using DataStructures;
    using NUnit.Framework;

    public sealed class CommandCatalogTests
    {
        private const string CatalogTypeName = "WallstopStudios.DxCommandTerminal.Generated.CommandCatalog";

        private static List<CommandCatalogEntry> ReadTestCatalog()
        {
            Type catalogType = typeof(CommandCatalogTests).Assembly.GetType(CatalogTypeName, false);
            Assert.That(catalogType != null, "Sanity: the test assembly carries a catalog");

            MethodInfo collect = catalogType.GetMethod("Collect", BindingFlags.Public | BindingFlags.Static);
            List<CommandCatalogEntry> entries = new();
            collect.Invoke(null, new object[] { entries });
            return entries;
        }

        /*
            The pre-#223 discovery oracle: a direct reflection sweep over the
            assemblies this lane knows carry commands. RegisteredCommands is
            catalog-first now, so the sweep is what pins "lists the same
            commands" without the surface re-scanning those assemblies.
        */
        private static Dictionary<string, MethodInfo> ReflectDeclaredCommands(params Type[] anchors)
        {
            const BindingFlags discoveryFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            Dictionary<string, MethodInfo> declared = new(StringComparer.OrdinalIgnoreCase);
            foreach (Type anchor in anchors)
            {
                Assembly assembly = anchor.Assembly;
                foreach (Type type in assembly.GetTypes())
                {
                    foreach (MethodInfo method in type.GetMethods(discoveryFlags))
                    {
                        if (Attribute.GetCustomAttribute(method, typeof(RegisterCommandAttribute)) is not RegisterCommandAttribute attribute)
                        {
                            continue;
                        }

                        attribute.NormalizeName(method);
                        declared[attribute.Name] = method;
                    }
                }
            }

            return declared;
        }

        [Test]
        public void GeneratedCatalogIsPresentInTestAssembly()
        {
            Type catalogType = typeof(CommandCatalogTests).Assembly.GetType(CatalogTypeName, false);
            Assert.That(catalogType != null, "The source generator did not emit a command catalog for the test " + "assembly; shell discovery fell back to reflection for it.");
        }

        [Test]
        public void GeneratedCatalogIsPresentInRuntimeAssembly()
        {
            Type catalogType = typeof(BuiltInCommands).Assembly.GetType(CatalogTypeName, false);
            Assert.That(
                catalogType != null,
                "The source generator did not emit a command catalog for the runtime " + "assembly; built-in commands fell back to reflection discovery."
            );
        }

        [Test]
        public void CatalogDiscoveryRegistersEveryLegacyCommandWithTheSameMetadata()
        {
            /*
                Registration parity for LEGACY (CommandArg[]) commands:
                RegisteredCommands is catalog-first and so is the registration
                path, so this pins that the discovered surface and the
                registered surface stay the same set with the same metadata.
                Typed commands (#237 E3c) derive their bounds from their
                signatures instead of the attribute, so they pin parity in
                TypedCommandRegistrationTests. Reflection parity is pinned
                separately by RegisteredCommandsListsTheSameCommandsReflectionFinds.
            */
            (MethodInfo method, RegisterCommandAttribute attribute)[] legacy = CommandShell.RegisteredCommands.Value;
            List<(MethodInfo method, RegisterCommandAttribute attribute)> legacyShapes = new();
            foreach ((MethodInfo method, RegisterCommandAttribute attribute) in legacy)
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(CommandArg[]))
                {
                    legacyShapes.Add((method, attribute));
                }
            }

            Assert.IsNotEmpty(legacyShapes, "Sanity: expected the oracle to find declared commands");

            CommandHistory history = new CommandHistory(16);
            CommandShell shell = new CommandShell(history);
            shell.InitializeAutoRegisteredCommands();

            /*
                Every discovered command registers (typed ones through their
                builder factories), so the registration set matches the full
                oracle; the metadata pins below stay scoped to the legacy
                shapes.
            */
            List<string> discoveredNames = legacy
                .Select(tuple =>
                {
                    return tuple.attribute.Name;
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            List<string> legacyNames = legacyShapes
                .Select(tuple =>
                {
                    return tuple.attribute.Name;
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach ((MethodInfo method, RegisterCommandAttribute attribute) in legacyShapes)
            {
                string commandName = attribute.Name;
                bool registered = shell.AutoRegisteredCommands.Contains(commandName);
                Assert.IsTrue(
                    registered,
                    $"Command '{commandName}' (method {method.Name}) was discovered by the " + "compatibility surface but not registered by the catalog path"
                );

                if (!shell.Commands.TryGetValue(commandName, out CommandInfo info))
                {
                    Assert.Fail($"Command '{commandName}' is auto-registered but missing from the shell");
                    continue;
                }

                Assert.AreEqual(attribute.MinArgCount, info.minArgCount, $"Command '{commandName}' has mismatched min bounds");
                int? expectedMaxArgCount = attribute.MaxArgCount < 0 ? null : attribute.MaxArgCount;
                Assert.AreEqual(expectedMaxArgCount, info.maxArgCount, $"Command '{commandName}' has mismatched max bounds");
                Assert.AreEqual(attribute.Help ?? string.Empty, info.help ?? string.Empty, $"Command '{commandName}' has mismatched help text");
                Assert.AreEqual(attribute.Hint, info.hint, $"Command '{commandName}' has mismatched hint text");
                Assert.AreEqual(attribute.AddToHistory, info.addToHistory, $"Command '{commandName}' has mismatched history policy");
            }

            Assert.AreEqual(discoveredNames.Count, shell.AutoRegisteredCommands.Count, "The catalog path must register exactly the declared command set");
        }

        [Test]
        public void CatalogBuiltWithVersion101CanStillBindAndRunACommand()
        {
            int calls = 0;
            int bindings = 0;
            Action<CommandArg[]> handler = _ =>
            {
                ++calls;
            };
            Func<Action<CommandArg[]>> binder = () =>
            {
                ++bindings;
                return handler;
            };

            // A compiled catalog needs the exact constructor. C# would fill in any new optional arguments.
            CommandCatalogEntry entry = (CommandCatalogEntry)
                Activator.CreateInstance(
                    typeof(CommandCatalogEntry),
                    "greet",
                    "Greet",
                    1,
                    2,
                    "Greet a player",
                    "name",
                    true,
                    false,
                    true,
                    false,
                    binder,
                    null,
                    CommandExecutionContexts.EditorEditMode
                );

            Assert.AreEqual("greet", entry.Name);
            Assert.AreEqual(1, entry.MinArgCount);
            Assert.AreEqual(2, entry.MaxArgCount);
            Assert.IsTrue(entry.AddToHistory);
            Assert.IsFalse(entry.EditorOnly);
            Assert.IsTrue(entry.DevelopmentOnly);
            Assert.IsFalse(entry.IsDefault);
            Assert.AreEqual(CommandExecutionContexts.EditorEditMode, entry.Contexts);
            Assert.AreEqual(CommandTier.Developer, entry.Tier);
            Assert.That(entry.DeclaringTypeName == null);
            Assert.That(entry.MethodAccessor == null);

            Assembly assembly = typeof(CommandCatalogTests).Assembly;
            List<CommandCatalogEntry> entries = ReadTestCatalog();
            List<(MethodInfo method, RegisterCommandAttribute attribute)> methods = new();
            Assert.IsTrue(CommandShell.TryAppendCatalogMethods(assembly, entries, methods));
            Assert.IsNotEmpty(methods);
            methods.Clear();
            entries.Add(entry);
            Assert.IsFalse(CommandShell.TryAppendCatalogMethods(assembly, entries, methods), "Use the reflection fallback for a 1.0.1 catalog.");
            Assert.IsEmpty(methods, "A mixed catalog must not leave duplicate entries for the fallback.");
            Assert.AreEqual(0, bindings);
            Assert.AreEqual(0, calls);
            entry.GetHandler()(new[] { new CommandArg("Lin") });
            Assert.AreEqual(1, bindings);
            Assert.AreEqual(1, calls);
        }

        [Test]
        public void CatalogEntryGetHandlerReturnsTheSameDelegateOnASecondCall()
        {
            List<CommandCatalogEntry> entries = ReadTestCatalog();
            /*
                Scope to a legacy (CommandArg[]) entry: typed entries have no
                binder, so their GetHandler read is null by contract and the
                memoization pin applies to the binder path.
            */
            CommandCatalogEntry entry = entries.Find(candidate =>
            {
                return candidate.Binder != null && 0 < candidate.Name.Length;
            });
            Assert.That(entry != null, "Sanity: the catalog carries a valid command");

            Action<CommandArg[]> first = entry.GetHandler();
            Action<CommandArg[]> second = entry.GetHandler();
            Assert.That(ReferenceEquals(first, second), "A second bind re-allocated the handler delegate");

            /*
                The memoized delegate is the one registration installs: a full
                registration cycle re-binds every catalog command, and the
                handler the shell stores must stay the same instance.
            */
            CommandHistory history = new CommandHistory(16);
            CommandShell shell = new CommandShell(history);
            shell.InitializeAutoRegisteredCommands();
            Assert.IsTrue(shell.Commands.TryGetValue(entry.Name, out CommandInfo registered), $"Command '{entry.Name}' was not registered");
            shell.ClearAutoRegisteredCommands();
            shell.InitializeAutoRegisteredCommands();
            Assert.That(ReferenceEquals(registered.handler, shell.Commands[entry.Name].handler), "A second registration cycle re-allocated the handler delegate");
        }

        [Test]
        public void RegisteredCommandsListsTheSameCommandsReflectionFinds()
        {
            Dictionary<string, MethodInfo> expected = ReflectDeclaredCommands(typeof(CommandCatalogTests), typeof(BuiltInCommands));
            Assert.That(0 < expected.Count, "Sanity: the swept assemblies declare commands");

            Dictionary<string, MethodInfo> actualMethods = new(StringComparer.OrdinalIgnoreCase);
            (MethodInfo method, RegisterCommandAttribute attribute)[] discovered = CommandShell.RegisteredCommands.Value;
            foreach ((MethodInfo method, RegisterCommandAttribute attribute) in discovered)
            {
                actualMethods[attribute.Name] = method;
            }

            foreach (KeyValuePair<string, MethodInfo> pair in expected)
            {
                Assert.IsTrue(
                    actualMethods.TryGetValue(pair.Key, out MethodInfo actualMethod),
                    $"Command '{pair.Key}' was found by reflection but is missing from " + "RegisteredCommands"
                );
                Assert.AreEqual(pair.Value, actualMethod, $"Command '{pair.Key}' resolved to a different handler method");
            }
        }
    }
}
