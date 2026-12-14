namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Reflection;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using Attributes;
    using DataStructures;
    using Extensions;
    using Helper;
    using UnityEngine;
    using Debug = UnityEngine.Debug;

    /// <summary>
    ///     Registers commands, resolves arguments and dispatches handlers.
    ///     Use <see cref="Terminal.Shell"/> for the current session. Calling
    ///     <see cref="RunCommand(string)"/> directly leaves input echo and error display to the caller.
    /// </summary>
    public sealed class CommandShell
    {
        /* Internal for the player compatibility bake, which probes candidate
           assemblies for the same generated catalog the discovery scan binds. */
        internal const string CatalogTypeName = "WallstopStudios.DxCommandTerminal.Generated.CommandCatalog";

        internal const string UnclosedQuoteMessage = "Quote not closed. The rest of the line is one argument.";

        internal const string UnknownCommandLead = "No command ";

        internal const int MaxDidYouMeanDistance = 2;

        private const string CatalogCollectMethodName = "Collect";

        private const BindingFlags CatalogBindingFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private const BindingFlags ReflectedMethodBindingFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Lazily discovers methods marked for registration. Use <see cref="Commands"/> for the commands in this shell.</summary>
        public static readonly Lazy<(MethodInfo method, RegisterCommandAttribute attribute)[]> RegisteredCommands = new(static () =>
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Stopwatch stopwatch = Stopwatch.StartNew();
#endif
            List<(MethodInfo, RegisterCommandAttribute)> commands = new();
            Assembly ourAssembly = typeof(BuiltInCommands).Assembly;
            Assembly[] loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies();
            List<Assembly> scanCandidates = CollectScanCandidates(loadedAssemblies, ourAssembly);

            foreach (Assembly assembly in scanCandidates)
            {
                /*
                    Catalog-first, matching what registration collects: an
                    assembly with a non-empty catalog answers from its entries
                    (one exact-signature lookup per command) and reflection
                    never walks its types; assemblies without one fall back to
                    the full reflection sweep with identical results.
                 */
                if (TryCollectCatalogRegisteredCommands(assembly, commands))
                {
                    continue;
                }

                CollectReflectedCommands(assembly, commands);
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Debug.Log(
                LogTextSanitizer.Sanitize(
                    $"[DxTerminal] Discovered {commands.Count} auto-registered commands in "
                        + $"{stopwatch.Elapsed.TotalMilliseconds:F2} ms (scanned {scanCandidates.Count} of "
                        + $"{loadedAssemblies.Length} loaded assemblies)"
                )
            );
#endif

            return commands.ToArray();
        });

        /*
            Exact-signature probe for catalog-built discovery: a valid command
            is exactly one static (CommandArg[]) handler, so the holder type
            plus the method name resolve it without walking every type.
        */
        private static readonly Type[] CatalogHandlerSignature = { typeof(CommandArg[]) };

        private static readonly ConditionalWeakTable<Assembly, DiscoveryCache> DiscoveryCaches = new ConditionalWeakTable<Assembly, DiscoveryCache>();

        /*
            Classification memo for the discovery scan. Assembly metadata
            (its name and its referenced-assembly list) is immutable for the
            lifetime of the Assembly instance, so the read is cached per
            assembly: a warm registration cycle over a large editor domain
            otherwise re-reads every assembly's metadata on every pass
            (measured ~10 ms per cycle over ~780 assemblies on Unity
            6000.4.6f1 - the dominant warm readiness cost at the 1,000-
            command scaling tier). Entries die with their assembly, so
            unloads cannot serve stale data.
         */
        private static readonly ConditionalWeakTable<Assembly, AssemblyClassification> AssemblyClassifications = new ConditionalWeakTable<Assembly, AssemblyClassification>();

        /*
            Ordered discovery providers consulted between the generated-catalog
            probe and the reflection compatibility walk while auto registration
            applies. Editor services register from Unity initialization hooks,
            which run before any shell exists in the domain, so registration
            precedes every session reset. Read on whatever thread reaches
            readiness (the readiness handoff is Interlocked-guarded, like the
            discovery caches); mutate only through RegisterDiscoveryProvider
            handles.
         */
        private static readonly List<ICommandDiscoveryProvider> DiscoveryProviders = new();

        /*
            Assemblies opted into discovery despite failing the assembly-
            reference filter: dynamic assemblies, precompiled DLLs without a
            metadata reference, or otherwise exceptional carriers of
            [RegisterCommand] methods. Never populated by the default path.
            Read on whatever thread reaches readiness (the readiness handoff
            is Interlocked-guarded, like the discovery caches); mutate only
            through IncludeDiscoveryAssembly handles.
         */
        private static readonly List<Assembly> IncludedScanAssemblies = new();

        /*
            Readiness boundary: the first observation of command state applies
            any deferred auto registration before returning, so a single-
            threaded caller never sees a half-initialized catalog. Concurrent
            callers are out of contract, like all shell command state.
         */
        /// <summary>Maps names to live registrations. Reading this property completes deferred discovery.</summary>
        public IReadOnlyDictionary<string, CommandInfo> Commands
        {
            get
            {
                EnsureAutoCommandsRegistered();
                return _commands;
            }
        }

        /// <summary>Maps variable names to the argument values stored in this shell.</summary>
        public IReadOnlyDictionary<string, CommandArg> Variables
        {
            get { return _variables; }
        }

        /// <summary>
        ///     Auto commands registered by this shell. Empty until registration
        ///     is applied; a shell initialized with deferred registration stays
        ///     empty past enable, and the first command request, the first read
        ///     of <see cref="Commands"/>, or an explicit
        ///     <see cref="EnsureAutoCommandsRegistered"/> call fills it.
        /// </summary>
        public ReadOnlyHashSet<string> AutoRegisteredCommands { get; private set; } = ReadOnlyHashSet<string>.Empty;

        /// <summary>Names excluded from automatic registration in this shell.</summary>
        public ReadOnlyHashSet<string> IgnoredCommands { get; private set; } = ReadOnlyHashSet<string>.Empty;

        /// <summary>Whether automatic registration skips the built-in commands.</summary>
        public bool IgnoringDefaultCommands { get; private set; }

        /// <summary>
        ///     True once auto command registration has been applied to this shell.
        ///     A shell initialized with deferred registration stays false until the
        ///     first command request or an explicit
        ///     <see cref="EnsureAutoCommandsRegistered"/> call applies it.
        /// </summary>
        public bool AutoCommandsRegistered { get; private set; }

        /// <summary>Whether an error is waiting for <see cref="TryConsumeErrorMessage"/>.</summary>
        public bool HasErrors
        {
            get { return 0 < _errorMessages.Count; }
        }

        /// <summary>
        ///     Active audience tier for this shell. Defaults to
        ///     <see cref="CommandTier.Developer"/>; build profiles and UI
        ///     surfaces use this to surface or restrict commands by tier.
        /// </summary>
        public CommandTier ActiveTier
        {
            get { return _activeTier; }
            set
            {
                CommandTier requested = value is CommandTier.Player or CommandTier.Tester or CommandTier.Developer ? value : CommandTier.Developer;
                _activeTier = (CommandTier)Math.Min((int)requested, (int)_build.HighestTier);
            }
        }

        /*
            Sorted iteration for in-assembly callers (auto-complete walks it
            when the version changes). Reading through the public Commands
            property's IReadOnlyDictionary allocates a Keys collection and a
            boxed enumerator per pass; the concrete type enumerates without
            the Keys copy. Invariant: every mutation of the returned table
            must bump _commandVersion, or name caches go stale.
         */
        internal SortedDictionary<string, CommandInfo> CommandsSorted
        {
            get { return _commands; }
        }

        internal long CommandsVersion
        {
            get { return _commandVersion; }
        }

        internal long VariablesVersion
        {
            get { return _variablesVersion; }
        }

        private readonly HashSet<string> _autoRegisteredCommands = new(StringComparer.OrdinalIgnoreCase);

        /*
            1 while a deferred registration is waiting to run. The readiness
            handoff uses Interlocked so two concurrent first uses cannot both
            run the registration; command state itself stays single-threaded
            like the rest of the shell.
         */
        private int _autoCommandsPending;

        private readonly StringBuilder _commandBuilder = new();

        private readonly SortedDictionary<string, CommandInfo> _commands = new(StringComparer.OrdinalIgnoreCase);

        /*
            Bumped on every command-table mutation. In-assembly consumers (the
            auto-complete's name cache) key off it, so per-keystroke sweeps
            never re-enumerate the sorted dictionary: Unity's Mono runtime
            allocates a fresh enumerator for every SortedDictionary pass.
            A long, like CommandLog.Version, so wraparound stays out of
            reach.
         */
        private long _commandVersion;

        private readonly Queue<string> _errorMessages = new();

        private readonly TerminalBuildOptions _build;
        private CommandTier _activeTier;

        private readonly CommandHistory _history;
        private readonly HashSet<string> _ignoredCommands = new(StringComparer.OrdinalIgnoreCase);

        /*
            Rejected signatures store their formatted "Found: ..." text at
            rejection time, so the error pass never reflects over MethodInfo.
            Rejections only arise on the reflection compatibility path; the
            generator catalog never produces them.
         */
        private readonly SortedDictionary<string, string> _rejectedCommands = new(StringComparer.OrdinalIgnoreCase);

        private readonly SortedDictionary<string, CommandArg> _variables = new(StringComparer.OrdinalIgnoreCase);

        private readonly List<string> _variableClearBuffer = new();
        private long _variablesVersion;

        /*
            Depth-scoped parse buffers: one per active RunCommand/TryComplete
            level, so nested dispatches cannot corrupt outer arguments.
            Arrays materialized for legacy handlers are fresh per invocation,
            never pooled.
         */
        private readonly List<List<CommandArg>> _dispatchScopes = new();

        private readonly List<List<CommandToken>> _tokenScopes = new();

        private readonly List<string> _commandNamesCache = new();
        private long _commandNamesVersion = -1;
        private readonly List<CommandToken> _validationTokens = new();
        private readonly List<CommandArg> _validationArgs = new();

        private readonly HashSet<string> _completionDeduplication = new(StringComparer.Ordinal);

        private int _dispatchDepth;

        /// <summary>Creates a shell that records command lines in the supplied history.</summary>
        public CommandShell(CommandHistory history)
            : this(history, TerminalBuildProfile.Current) { }

        internal CommandShell(CommandHistory history, TerminalBuildOptions build)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _build = build;
            _activeTier = build.HighestTier;
        }

        /// <summary>
        ///     Opts an assembly into auto command discovery even when the
        ///     default assembly-reference filter would skip it. The default
        ///     path scans only assemblies whose metadata references this
        ///     package and skips dynamic assemblies, so commands in a runtime-
        ///     emitted assembly or a precompiled DLL without that reference
        ///     would be silently dropped. Include the assembly explicitly to
        ///     scan it through the normal catalog, provider, and reflection
        ///     stages.
        /// </summary>
        /// <remarks>
        ///     Register before the first command request (readiness); a
        ///     registration made after registration was applied takes effect on
        ///     the next registration cycle, the same as discovery providers.
        ///     Duplicate registration of the same assembly is a no-op returning
        ///     a fresh handle. Disposing removes exactly that assembly; a
        ///     second dispose is a no-op.
        /// </remarks>
        /// <param name="assembly">The assembly to scan. Null is rejected.</param>
        /// <returns>A handle removing the assembly from discovery on dispose.</returns>
        public static IDisposable IncludeDiscoveryAssembly(Assembly assembly)
        {
            if (assembly == null)
            {
                throw new ArgumentNullException(nameof(assembly));
            }

            bool alreadyIncluded = false;
            foreach (Assembly included in IncludedScanAssemblies)
            {
                if (ReferenceEquals(included, assembly))
                {
                    alreadyIncluded = true;
                    break;
                }
            }

            if (!alreadyIncluded)
            {
                IncludedScanAssemblies.Add(assembly);
            }

            return new DiscoveryAssemblyRegistration(assembly);
        }

        /*
           Internal for test coverage of the discovery filter (see
           WallstopStudios.DxCommandTerminal.Tests.Runtime).
        */
        /// <summary>
        ///     Reads the first argument and advances <paramref name="stringValue"/> past it.
        ///     Quotes can group words into one argument. Returns <c>false</c> when the input is empty after trimming.
        /// </summary>
        public static bool TryEatArgument(ref string stringValue, out CommandArg arg)
        {
            stringValue = stringValue.TrimStart();
            /* One read: stringValue is reassigned only after the last use. */
            int length = stringValue.Length;
            if (length == 0)
            {
                arg = default;
                return false;
            }

            char firstChar = stringValue[0];
            if (CommandArg.Quotes.Contains(firstChar))
            {
                int closingQuoteIndex = -1;

                // Find the matching closing quote.
                for (int i = 1; i < length; ++i)
                {
                    if (stringValue[i] == firstChar)
                    {
                        closingQuoteIndex = i;
                        break;
                    }
                }

                if (closingQuoteIndex < 0)
                {
                    // No closing quote was found; consume the rest of the string (excluding the opening quote).
                    string input = stringValue.Substring(1);
                    arg = new CommandArg(input, firstChar);
                    stringValue = string.Empty;
                }
                else
                {
                    // Extract the argument inside the quotes.
                    string input = stringValue.Substring(1, closingQuoteIndex - 1);
                    arg = new CommandArg(input, firstChar, firstChar);
                    // Remove the parsed argument (including the quotes) from the input.
                    stringValue = stringValue.Substring(closingQuoteIndex + 1);
                }
            }
            else
            {
                /*
                    Unquoted argument: it ends at the next whitespace, not
                    only at a space, so a tab or a newline from a pasted block
                    or a log line splits into arguments instead of arriving as
                    one. The same rule lives in CommandTokenizer, and the two
                    have to agree or a command runs on different arguments
                    than the one completion edited.
                 */
                int end = 0;
                while (end < length && !CommandTokenizer.IsSeparator(stringValue[end]))
                {
                    ++end;
                }

                arg = new CommandArg(stringValue.Substring(0, end));
                stringValue = end < length ? stringValue.Substring(end + 1) : string.Empty;
            }

            return true;
        }

        /*
            Registers an ordered discovery provider consulted while auto
            registration applies (after generated catalogs, before the
            reflection walk). The returned handle removes exactly that
            provider; disposing twice is a no-op. Duplicate registration of
            the same provider instance is a no-op returning a fresh handle,
            so a hook rerun cannot double-serve assemblies.
         */
        internal static IDisposable RegisterDiscoveryProvider(ICommandDiscoveryProvider provider)
        {
            if (provider == null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            bool alreadyRegistered = false;
            foreach (ICommandDiscoveryProvider registered in DiscoveryProviders)
            {
                if (ReferenceEquals(registered, provider))
                {
                    alreadyRegistered = true;
                    break;
                }
            }

            if (!alreadyRegistered)
            {
                DiscoveryProviders.Add(provider);
            }

            return new DiscoveryProviderRegistration(provider);
        }

        /*
            Collects auto-registered commands for one assembly: from its
            generated catalog when the generator produced one, then from the
            ordered discovery providers, otherwise from the reflection
            compatibility walk. Never walks types for an assembly that
            produced a non-empty catalog. Returns where the commands came
            from.

            Constraint: a non-empty catalog replaces reflection for its
            assembly. Commands emitted into that assembly by a *different*
            source generator (invisible to this generator's syntax receiver)
            would be dropped, so such assemblies must register manually or
            through their own catalog-compatible surface. The same constraint
            applies to a provider that claims an assembly.

            Internal for test coverage of the provider stage (see
            WallstopStudios.DxCommandTerminal.Tests.Runtime).
         */
        internal static AutoCommandSource CollectAutoCommands(Assembly assembly, List<AutoCommand> commands)
        {
            return CollectIntoBuffer(assembly, new DiscoveryBuffer(commands, false));
        }

        internal static AutoCommandSource CollectIntoBuffer(Assembly assembly, DiscoveryBuffer buffer)
        {
            DiscoveryCache cache = GetOrCreateDiscoveryCache(assembly);
            if (TryGetCatalogCollector(assembly, cache, out Action<List<CommandCatalogEntry>> collector))
            {
                List<CommandCatalogEntry> entries = new();
                bool collected = false;
                try
                {
                    collector(entries);
                    collected = true;
                }
                catch (Exception e)
                {
                    Debug.LogWarning(
                        LogTextSanitizer.Sanitize(
                            $"[DxTerminal] Generated command catalog in "
                                + $"{assembly.GetName().Name} failed to collect: {e}; "
                                + $"falling back to provider and reflection discovery"
                        )
                    );
                }

                if (collected && buffer.TryAddCatalog(entries))
                {
                    return AutoCommandSource.Catalog;
                }

                /*
                   An empty or failed catalog is not proof that the assembly has
                   no commands; the provider and reflection stages below stay
                   compatible with it.
                */
            }

            /*
               The count is snapshotted so a provider that mutates the registry
               mid-collection (out of contract) can never overflow the loop;
               a provider that disposes registrations during its own call can
               shrink the registry instead, so each read rechecks the live
               count. A provider that appends and then throws has its partial
               appends rolled back, so the assembly falls through to the
               remaining stages from a clean state.
            */
            List<ICommandDiscoveryProvider> providers = DiscoveryProviders;
            int providerCount = providers.Count;
            for (int i = 0; i < providerCount; ++i)
            {
                if (providers.Count <= i)
                {
                    break;
                }

                List<AutoCommand> commands = buffer.Materialize();
                ICommandDiscoveryProvider provider = providers[i];
                int appended = commands.Count;
                try
                {
                    if (provider.TryCollect(assembly, commands))
                    {
                        return AutoCommandSource.Provider;
                    }
                }
                catch (Exception e)
                {
                    /*
                       A provider that removed from the shared buffer before
                       throwing (out of contract) makes the rollback count
                       negative; clamping keeps containment from throwing.
                    */
                    int rolledBack = commands.Count - appended;
                    if (0 < rolledBack)
                    {
                        commands.RemoveRange(appended, rolledBack);
                    }

                    Debug.LogWarning(
                        LogTextSanitizer.Sanitize(
                            $"[DxTerminal] Command discovery provider " + $"{provider.GetType().Name} failed for assembly " + $"{assembly.GetName().Name}: {e}"
                        )
                    );
                }
            }

            if (cache.ReflectedCommands == null)
            {
                List<(MethodInfo method, RegisterCommandAttribute attribute)> reflected = new();
                CollectReflectedCommands(assembly, reflected);
                List<AutoCommand> cached = new(reflected.Count);
                foreach ((MethodInfo method, RegisterCommandAttribute attribute) in reflected)
                {
                    cached.Add(AutoCommand.FromReflected(method, attribute));
                }

                cache.ReflectedCommands = cached;
            }

            if (0 < cache.ReflectedCommands.Count)
            {
                buffer.Materialize().AddRange(cache.ReflectedCommands);
            }
            return AutoCommandSource.Reflected;
        }

        internal static bool MayContainCommands(Assembly assembly, AssemblyName self)
        {
            if (assembly.IsDynamic)
            {
                return false;
            }

            /*
               A null referenced-assembly list means the metadata read failed
               for this assembly: scanning it is cheaper than silently
               dropping commands it might carry.
            */
            AssemblyName[] referencedAssemblies = GetClassification(assembly).ReferencedAssemblies;
            if (referencedAssemblies == null)
            {
                return true;
            }

            foreach (AssemblyName referencedAssembly in referencedAssemblies)
            {
                if (AssemblyName.ReferenceMatchesDefinition(referencedAssembly, self))
                {
                    return true;
                }
            }

            return false;
        }

        internal static string NormalizeCommandName(string name)
        {
            bool hasSpace = name.Contains(' ');
            return hasSpace ? name.Replace(" ", string.Empty, StringComparison.Ordinal) : name;
        }

        internal static string FormatUnknownCommandMessage(string commandName, string suggestion)
        {
            if (!string.IsNullOrEmpty(suggestion))
            {
                return $"{UnknownCommandLead}{commandName}. Did you mean {suggestion}";
            }

            return $"{UnknownCommandLead}{commandName}.";
        }

        internal static int ComputeEditDistance(string source, string target, int maxDistance)
        {
            int sourceLength = source.Length;
            int targetLength = target.Length;
            if (maxDistance < Math.Abs(sourceLength - targetLength))
            {
                return maxDistance + 1;
            }

            if (sourceLength == 0)
            {
                return targetLength;
            }

            if (targetLength == 0)
            {
                return sourceLength;
            }

            int bandWidth = (maxDistance * 2) + 1;
            int overflow = maxDistance + 1;
            Span<int> previous = stackalloc int[bandWidth];
            Span<int> current = stackalloc int[bandWidth];
            for (int band = 0; band < bandWidth; ++band)
            {
                int column = band - maxDistance;
                previous[band] = 0 <= column && column <= targetLength ? column : overflow;
            }

            for (int row = 1; row <= sourceLength; ++row)
            {
                char sourceChar = char.ToLowerInvariant(source[row - 1]);
                int rowMin = overflow;
                for (int band = 0; band < bandWidth; ++band)
                {
                    int column = row + band - maxDistance;
                    if (column < 0 || targetLength < column)
                    {
                        current[band] = overflow;
                        continue;
                    }

                    int best;
                    if (column == 0)
                    {
                        best = row;
                    }
                    else
                    {
                        int cost = sourceChar == char.ToLowerInvariant(target[column - 1]) ? 0 : 1;
                        best = previous[band] + cost;
                        if (band + 1 < bandWidth)
                        {
                            best = Math.Min(best, previous[band + 1] + 1);
                        }

                        if (0 < band)
                        {
                            best = Math.Min(best, current[band - 1] + 1);
                        }
                    }

                    current[band] = best;
                    rowMin = Math.Min(rowMin, best);
                }

                if (maxDistance < rowMin)
                {
                    return overflow;
                }

                Span<int> swap = previous;
                previous = current;
                current = swap;
            }

            return previous[targetLength - sourceLength + maxDistance];
        }

        private static string FormatArgumentCountError(string commandName, in CommandInfo command, int argCount, bool allowIncomplete)
        {
            string qualifier = null;
            int requiredArg = 0;
            if (!allowIncomplete && argCount < command.minArgCount)
            {
                qualifier = command.minArgCount == command.maxArgCount ? "exactly" : "at least";
                requiredArg = command.minArgCount;
            }
            else if (command.maxArgCount is int maxArgCount && maxArgCount < argCount)
            {
                qualifier = command.minArgCount == command.maxArgCount ? "exactly" : "at most";
                requiredArg = maxArgCount;
            }

            if (string.IsNullOrEmpty(qualifier))
            {
                return null;
            }

            string pluralFix = requiredArg == 1 ? string.Empty : "s";
            string invalidMessage = $"{commandName} requires {qualifier} {requiredArg} argument{pluralFix}";
            if (!string.IsNullOrWhiteSpace(command.hint))
            {
                invalidMessage += $"\n    -> Usage: {command.hint}";
            }

            return invalidMessage;
        }

        private static bool IsIncludedScanAssembly(Assembly assembly)
        {
            foreach (Assembly included in IncludedScanAssemblies)
            {
                if (ReferenceEquals(included, assembly))
                {
                    return true;
                }
            }

            return false;
        }

        /*
            Only assemblies that reference this one can contain
            RegisterCommandAttribute, so everything else is skipped without
            loading a single type. Assemblies included through
            IncludeDiscoveryAssembly are scanned regardless. Our assembly is
            processed last so user commands, if they conflict with in-built
            ones, are always registered first.
         */
        private static List<Assembly> CollectScanCandidates(Assembly[] loadedAssemblies, Assembly ourAssembly)
        {
            AssemblyName self = ourAssembly.GetName();
            List<Assembly> scanCandidates = new(loadedAssemblies.Length);
            foreach (Assembly assembly in loadedAssemblies)
            {
                try
                {
                    /*
                        Included assemblies skip the classification entirely
                        (they are scanned regardless of what their metadata
                        would say); the self-assembly guard keeps the old
                        name-match skip authoritative even for an included
                        runtime assembly, so it is appended last exactly once.
                    */
                    if (!ReferenceEquals(assembly, ourAssembly) && IsIncludedScanAssembly(assembly))
                    {
                        scanCandidates.Add(assembly);
                        continue;
                    }

                    AssemblyClassification classification = GetClassification(assembly);
                    if (classification.Name == null)
                    {
                        /*
                            An unqueryable assembly name is the exotic-assembly
                            case the outer catch used to cover: scan it rather
                            than silently dropping commands it might carry.
                        */
                        scanCandidates.Add(assembly);
                        continue;
                    }

                    if (AssemblyName.ReferenceMatchesDefinition(classification.Name, self))
                    {
                        continue;
                    }

                    if (MayContainCommands(assembly, self))
                    {
                        scanCandidates.Add(assembly);
                    }
                }
                catch (Exception)
                {
                    /*
                        Classification must never be able to fail discovery; if
                        an assembly cannot be classified, scan it.
                    */
                    scanCandidates.Add(assembly);
                }
            }

            scanCandidates.Add(ourAssembly);
            return scanCandidates;
        }

        private static AssemblyClassification GetClassification(Assembly assembly)
        {
            /*
                The factory is an explicitly static lambda: captureless, so the
                compiler caches it as a singleton delegate (no per-call
                allocation), and an accidental future capture becomes a
                compile error instead of a silent per-read closure.
             */
            return AssemblyClassifications.GetValue(assembly, static loadedAssembly =>
            {
                AssemblyName[] referencedAssemblies;
                try
                {
                    referencedAssemblies = loadedAssembly.GetReferencedAssemblies();
                }
                catch (Exception)
                {
                    /*
                        Metadata reads can fail for exotic assemblies; a null
                        list marks them for unconditional scanning.
                    */
                    referencedAssemblies = null;
                }

                AssemblyName name;
                try
                {
                    name = loadedAssembly.GetName();
                }
                catch (Exception)
                {
                    name = null;
                }

                return new AssemblyClassification(name, referencedAssemblies);
            });
        }

        private static bool HasCompleteCatalog(List<CommandCatalogEntry> entries)
        {
            int count = entries.Count;
            for (int index = 0; index < count; ++index)
            {
                if (entries[index] == null)
                {
                    return false;
                }
            }
            return 0 < count;
        }

        /*
            Catalog-built discovery for the public RegisteredCommands surface:
            an assembly with a non-empty catalog answers from its entries, one
            exact-signature lookup per command, and reflection never walks its
            types. Mirrors CollectAutoCommands' precedence so the surface
            previews what registration registers: an empty or failed catalog
            falls back to the reflection sweep, and the per-command failures
            are contained exactly as they are there.
        */
        private static bool TryCollectCatalogRegisteredCommands(Assembly assembly, List<(MethodInfo method, RegisterCommandAttribute attribute)> commands)
        {
            if (!TryGetCatalogCollector(assembly, GetOrCreateDiscoveryCache(assembly), out Action<List<CommandCatalogEntry>> collector))
            {
                return false;
            }

            List<CommandCatalogEntry> entries = new();
            bool collected = false;
            try
            {
                collector(entries);
                collected = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(
                    LogTextSanitizer.Sanitize(
                        $"[DxTerminal] Generated command catalog in " + $"{assembly.GetName().Name} failed to collect: {e}; " + $"falling back to reflection discovery"
                    )
                );
            }

            if (!collected || !HasCompleteCatalog(entries))
            {
                return false;
            }

            foreach (CommandCatalogEntry entry in entries)
            {
                MethodInfo method = ResolveCatalogMethod(assembly, entry);
                if (method == null)
                {
                    continue;
                }

                RegisterCommandAttribute attribute;
                try
                {
                    attribute = Attribute.GetCustomAttribute(method, typeof(RegisterCommandAttribute)) as RegisterCommandAttribute;
                }
                catch (Exception e)
                {
                    Debug.LogError(
                        LogTextSanitizer.Sanitize($"Failed to resolve attribute for method {method.Name} of type " + $"{method.DeclaringType?.FullName} with exception {e}")
                    );
                    continue;
                }

                if (attribute == null)
                {
                    continue;
                }

#if UNITY_5_3_OR_NEWER && !UNITY_EDITOR
                if (!TerminalBuildProfile.Current.KeepsPlayerHandler(attribute))
                {
                    continue;
                }
#endif
                attribute.NormalizeName(method);
                commands.Add((method, attribute));
            }

            return true;
        }

        private static MethodInfo ResolveCatalogMethod(Assembly assembly, CommandCatalogEntry entry)
        {
            try
            {
                if (entry.Binder != null)
                {
                    /*
                        Valid handler: the declaring type name and the exact
                        (CommandArg[]) signature address the method directly.
                     */
                    if (string.IsNullOrEmpty(entry.DeclaringTypeName))
                    {
                        /* Hand-built entry without a declaring type: no contract. */
                        return entry.MethodAccessor?.Invoke();
                    }

                    Type holder = assembly.GetType(entry.DeclaringTypeName, false);
                    return holder?.GetMethod(entry.MethodName, CatalogBindingFlags, null, CatalogHandlerSignature, null);
                }

                /* Rejected command: the generated accessor is the contract. */
                return entry.MethodAccessor?.Invoke();
            }
            catch (Exception e)
            {
                Debug.LogError(
                    LogTextSanitizer.Sanitize($"Failed to resolve method {entry.MethodName} of type " + $"{entry.DeclaringTypeName ?? "unknown holder"} with exception {e}")
                );
                return null;
            }
        }

        private static void CollectReflectedCommands(Assembly assembly, List<(MethodInfo method, RegisterCommandAttribute attribute)> commands)
        {
            if (!TryGetScanTypes(assembly, out Type[] types))
            {
                return;
            }

            foreach (Type type in types)
            {
                if (type == null)
                {
                    continue;
                }

                try
                {
                    foreach (MethodInfo method in type.GetMethods(ReflectedMethodBindingFlags))
                    {
                        try
                        {
                            if (!method.IsDefined(typeof(RegisterCommandAttribute), false))
                            {
                                continue;
                            }

                            if (Attribute.GetCustomAttribute(method, typeof(RegisterCommandAttribute)) is not RegisterCommandAttribute attribute)
                            {
                                continue;
                            }

#if UNITY_5_3_OR_NEWER && !UNITY_EDITOR
                            if (!TerminalBuildProfile.Current.KeepsPlayerHandler(attribute))
                            {
                                continue;
                            }
#endif
                            attribute.NormalizeName(method);
                            commands.Add((method, attribute));
                        }
                        catch (Exception e)
                        {
                            Debug.LogError(LogTextSanitizer.Sanitize($"Failed to resolve method {method.Name} of type {type.FullName} with exception {e}"));
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogError(LogTextSanitizer.Sanitize($"Failed to resolve methods for type {type.FullName} with exception {e}"));
                }
            }
        }

        private static DiscoveryCache GetOrCreateDiscoveryCache(Assembly assembly)
        {
            if (DiscoveryCaches.TryGetValue(assembly, out DiscoveryCache cache))
            {
                return cache;
            }

            cache = new DiscoveryCache();
            try
            {
                DiscoveryCaches.Add(assembly, cache);
            }
            catch (ArgumentException)
            {
                /*
                   A concurrent initialization registered its cache first;
                   sharing it is equivalent to having won the race.
                */
                DiscoveryCaches.TryGetValue(assembly, out cache);
            }

            return cache ?? new DiscoveryCache();
        }

        private static bool TryGetCatalogCollector(Assembly assembly, DiscoveryCache cache, out Action<List<CommandCatalogEntry>> collector)
        {
            if (!cache.CollectorProbed)
            {
                cache.Collector = BindCatalogCollector(assembly);
                cache.CollectorProbed = true;
            }

            collector = cache.Collector;
            return collector != null;
        }

        private static Action<List<CommandCatalogEntry>> BindCatalogCollector(Assembly assembly)
        {
            Type catalogType;
            try
            {
                catalogType = assembly.GetType(CatalogTypeName, false);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] Failed to probe for a generated command catalog in " + $"{assembly.GetName().Name}: {e}"));
                return null;
            }

            if (catalogType == null)
            {
                return null;
            }

            MethodInfo collectMethod;
            try
            {
                collectMethod = catalogType.GetMethod(CatalogCollectMethodName, CatalogBindingFlags, null, new Type[] { typeof(List<CommandCatalogEntry>) }, null);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] Found a generated command catalog in " + $"{assembly.GetName().Name} but failed to bind it: {e}"));
                return null;
            }

            if (collectMethod == null || collectMethod.ReturnType != typeof(void))
            {
                return null;
            }

            try
            {
                return (Action<List<CommandCatalogEntry>>)Delegate.CreateDelegate(typeof(Action<List<CommandCatalogEntry>>), collectMethod);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] Found a generated command catalog in " + $"{assembly.GetName().Name} but failed to bind it: {e}"));
                return null;
            }
        }

        private static bool TryGetScanTypes(Assembly assembly, out Type[] types)
        {
            try
            {
                types = assembly.GetTypes();
                return true;
            }
            catch (ReflectionTypeLoadException e)
            {
                /*
                   Scan the subset that loaded; one unloadable type must not
                   break discovery for the entire session.
                */
                types = e.Types;
                Debug.LogWarning(
                    LogTextSanitizer.Sanitize(
                        $"Some types of assembly {assembly.FullName} failed to load; " + $"command discovery continues with the {e.Types.Length} types that loaded"
                    )
                );
                return true;
            }
            catch (Exception e)
            {
                types = Array.Empty<Type>();
                Debug.LogError(LogTextSanitizer.Sanitize($"Failed to enumerate types for assembly {assembly.FullName} with exception {e}"));
                return false;
            }
        }

        /// <summary>Removes the oldest queued error. Returns <c>false</c> if the queue is empty.</summary>
        public bool TryConsumeErrorMessage(out string errorMessage)
        {
            return _errorMessages.TryDequeue(out errorMessage);
        }

        /// <summary>Removes all registered commands and returns the number removed.</summary>
        public int ClearAllCommands()
        {
            return ClearCustomCommands();
        }

        /// <summary>
        ///     Clears every registered command from this shell, including the
        ///     auto-registered set, and cancels a pending deferred registration.
        ///     The returned count covers all commands that were registered. The
        ///     owning terminal re-applies its configuration on its next refresh,
        ///     which restores auto commands on the following readiness.
        /// </summary>
        public int ClearCustomCommands()
        {
            /*
                The auto-registered set tracks names in _commands, so clearing
                _commands without it would leave counts and AutoRegisteredCommands
                describing commands that no longer exist (issue #64).
            */
            int count = ClearAutoRegisteredCommands() + _commands.Count;
            _commands.Clear();
            ++_commandVersion;
            return count;
        }

        //public bool RemoveCommand

        /// <summary>
        ///     Removes every registered auto command from this shell and cancels
        ///     a pending deferred registration. The owning terminal re-applies
        ///     its configuration on its next refresh, which restores auto
        ///     commands on the following readiness.
        /// </summary>
        public int ClearAutoRegisteredCommands()
        {
            /*
               A pending registration would resurrect the commands this call
               removes, so cancellation is part of clearing.
            */
            Interlocked.Exchange(ref _autoCommandsPending, 0);
            AutoCommandsRegistered = false;
            int count = _autoRegisteredCommands.Count;
            foreach (string command in _autoRegisteredCommands)
            {
                _commands.Remove(command);
            }

            if (0 < count)
            {
                ++_commandVersion;
            }

            _autoRegisteredCommands.Clear();
            AutoRegisteredCommands = ReadOnlyHashSet<string>.Empty;
            return count;
        }

        /// <summary>
        ///     Applies the auto command configuration and registers discovered
        ///     commands. With <paramref name="deferRegistration"/>, the discovery
        ///     scan and delegate materialization run at the first command request
        ///     (see <see cref="EnsureAutoCommandsRegistered"/>) or the first read
        ///     of <see cref="Commands"/>, keeping terminal enabling cheap; the
        ///     ignored/default configuration itself is applied immediately.
        /// </summary>
        public void InitializeAutoRegisteredCommands(IEnumerable<string> ignoredCommands = null, bool ignoreDefaultCommands = false, bool deferRegistration = false)
        {
            IgnoringDefaultCommands = ignoreDefaultCommands;
            ClearAutoRegisteredCommands();
            _ignoredCommands.Clear();
            _ignoredCommands.UnionWith(ignoredCommands ?? Array.Empty<string>());
            foreach (string ignoredCommand in _ignoredCommands)
            {
                _commands.Remove(ignoredCommand);
            }

            if (0 < _ignoredCommands.Count)
            {
                ++_commandVersion;
            }

            IgnoredCommands = _ignoredCommands.ToReadOnlyHashSet(StringComparer.OrdinalIgnoreCase);
            _rejectedCommands.Clear();

            if (deferRegistration)
            {
                Interlocked.Exchange(ref _autoCommandsPending, 1);
                return;
            }

            RegisterAutoCommands();
        }

        /// <summary>
        ///     Applies deferred auto command registration exactly once. Subsequent
        ///     calls observe the completed registration and do no work.
        /// </summary>
        public void EnsureAutoCommandsRegistered()
        {
            if (Interlocked.Exchange(ref _autoCommandsPending, 0) == 0)
            {
                return;
            }

            RegisterAutoCommands();
        }

        /// <summary>
        ///     Parses an input line into a command and runs that command.
        /// </summary>
        /// <remarks>
        ///     True means the command was dispatched, not that it ran
        ///     cleanly: a command that reports a failure through the error
        ///     queue - a rejected argument, a builder validation, a handler
        ///     that threw - is contained and reported there, and the caller
        ///     drains it with <see cref="TryConsumeErrorMessage"/>. False
        ///     means no command ran: the name was empty, unknown, ineligible
        ///     in this execution context, or the arguments did not match.
        /// </remarks>
        public bool RunCommand(string line)
        {
            /*
               A first command request is an explicit readiness boundary: any
               deferred registration must be applied before this parse.
            */
            EnsureAutoCommandsRegistered();
            _dispatchDepth++;
            try
            {
                List<CommandToken> tokens = GetTokenScope(_dispatchDepth);
                List<CommandArg> arguments = GetDispatchScope(_dispatchDepth);
                CommandTokenizer.Tokenize(line, tokens);

                foreach (CommandToken token in tokens)
                {
                    string variableName = token.GetVariableName();
                    bool resolved = TryResolveToken(token, variableName, out CommandArg argument);
                    if (resolved)
                    {
                        arguments.Add(argument);
                    }
                }

                if (arguments.Count == 0)
                {
                    // No command identified, unconditional push
                    _history.Push(line, false, true);
                    return false;
                }

                string commandName = arguments[0].contents ?? string.Empty;
                // Remove command name from arguments
                arguments.RemoveAt(0);

                // History lines rebuild lazily, only when a push happens.

                return RunCommandCore(CommandExecutionContext.Current, commandName, arguments, historyLine: null);
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        /// <summary>
        ///     Runs a command with arguments that the caller has already split into tokens.
        ///     Pass only the arguments after the command name. Check <see cref="HasErrors"/> for handler errors.
        /// </summary>
        public bool RunCommand(string commandName, CommandArg[] arguments)
        {
            /*
               A first command request is an explicit readiness boundary: any
               deferred registration must be applied before this lookup.
            */
            EnsureAutoCommandsRegistered();
            string line = BuildHistoryLine(commandName, arguments);
            return RunCommandCore(CommandExecutionContext.Current, commandName, arguments, line);
        }

        /// <summary>
        ///     Context-aware dispatch over a caller-owned argument list. The
        ///     list is read during the invocation only; a context-aware
        ///     handler (<see cref="CommandInfo.handler"/>) receives a borrowed
        ///     read-only view over it, so the caller can reuse the list once
        ///     this method returns. A legacy handler receives a fresh owned
        ///     array per invocation; that array is never pooled. History
        ///     reconstruction happens only when the command's history policy
        ///     actually pushes, so commands registered with
        ///     <c>AddToHistory = false</c> dispatch without rebuilding the
        ///     line.
        /// </summary>
        public bool RunCommand(CommandExecutionContext context, string commandName, List<CommandArg> arguments)
        {
            /*
               A first command request is an explicit readiness boundary: any
               deferred registration must be applied before this lookup.
            */
            EnsureAutoCommandsRegistered();
            return RunCommandCore(context, commandName, arguments, historyLine: null);
        }

        /// <summary>
        ///     Requests argument completions for the command named in
        ///     <paramref name="input"/> from its registered completion
        ///     provider. Returns false when the command is unknown, has no
        ///     provider, or the caret is completing the command name itself;
        ///     callers fall back to their own history-based suggestions in
        ///     those cases. Returns true otherwise — including when the
        ///     provider produced zero candidates or threw — so a provider
        ///     attached to a command keeps full-line history suggestions from
        ///     overwriting the token being edited.
        /// </summary>
        /// <remarks>
        ///     Results are deduplicated by insertion text (ordinal, first
        ///     occurrence wins) and preserve provider order. The buffer is
        ///     caller-owned and reusable. Provider exceptions are contained:
        ///     partial results are discarded, an error is reported, and later
        ///     completion requests are unaffected. When true is returned,
        ///     <paramref name="completionContext"/> describes the request the
        ///     provider answered, including the replacement range an accepted
        ///     completion applies to.
        /// </remarks>
        public bool TryComplete(CommandExecutionContext context, string input, int caretIndex, List<CommandCompletion> results, out CommandCompletionContext completionContext)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            // The buffer is caller-owned and reusable; clear stale results.

            results.Clear();

            EnsureAutoCommandsRegistered();

            /*
                The caret arrives as a UTF-16 offset from a text field, which
                is the unit it is counted in and not the one a character is
                made of. Snapped here, once, so the active token, the
                replacement range and the provider's token all describe the
                same whole character, and so a provider is never handed half a
                surrogate. Everything below can then read the caret as given.
            */
            caretIndex = input.SnapToTextBoundary(caretIndex);

            _dispatchDepth++;
            try
            {
                List<CommandToken> tokens = GetTokenScope(_dispatchDepth);
                List<CommandArg> precedingArguments = GetDispatchScope(_dispatchDepth);
                CommandTokenizer.Tokenize(input, tokens);
                if (
                    !CommandTokenizer.TryFindActiveToken(
                        input,
                        caretIndex,
                        tokens,
                        out int activeTokenIndex,
                        out int replacementStart,
                        out int replacementLength,
                        out bool isNewArgument
                    )
                    || activeTokenIndex == 0
                )
                {
                    // Command-name completion is the caller's territory.
                    completionContext = default;
                    return false;
                }

                string commandName = tokens[0].Contents;
                if (
                    string.IsNullOrWhiteSpace(commandName)
                    || !_commands.TryGetValue(commandName, out CommandInfo command)
                    || command.completionProvider == null
                    || !AllowsTier(command.tier)
                )
                {
                    completionContext = default;
                    return false;
                }

                for (int i = 1; i < activeTokenIndex; ++i)
                {
                    precedingArguments.Add(tokens[i].ToArgument());
                }

                string token;
                bool isQuoted;
                char? quoteCharacter;
                if (isNewArgument)
                {
                    token = string.Empty;
                    isQuoted = false;
                    quoteCharacter = null;
                }
                else
                {
                    CommandToken activeToken = tokens[activeTokenIndex];
                    token = input.Substring(activeToken.Start, caretIndex - activeToken.Start);
                    isQuoted = activeToken.StartQuote != null;
                    quoteCharacter = activeToken.StartQuote;
                }

                completionContext = new CommandCompletionContext(
                    context,
                    input,
                    caretIndex,
                    // Stages count arguments after the command name.
                    activeTokenIndex - 1,
                    precedingArguments,
                    token,
                    replacementStart,
                    replacementLength,
                    isQuoted,
                    quoteCharacter
                );

                try
                {
                    command.completionProvider(completionContext, results);
                }
                catch (Exception e)
                {
                    results.Clear();
                    Debug.LogError(LogTextSanitizer.Sanitize($"[DxTerminal] Completion provider for '{commandName}' failed: {e}"));
                    return true;
                }

                /*
                   Drop empty candidates and duplicate insertion texts; first
                   occurrence wins and provider order is preserved.
                */
                int writeIndex = 0;
                int resultCount = results.Count;
                _completionDeduplication.Clear();
                for (int readIndex = 0; readIndex < resultCount; ++readIndex)
                {
                    CommandCompletion completion = results[readIndex];
                    if (string.IsNullOrEmpty(completion.InsertionText))
                    {
                        continue;
                    }

                    if (_completionDeduplication.Add(completion.InsertionText))
                    {
                        if (writeIndex != readIndex)
                        {
                            results[writeIndex] = completion;
                        }

                        ++writeIndex;
                    }
                }

                if (writeIndex < resultCount)
                {
                    results.RemoveRange(writeIndex, resultCount - writeIndex);
                }

                return true;
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        // ReSharper disable once MemberCanBePrivate.Global
        /// <summary>
        ///     Registers an existing command description. An invalid or duplicate name queues an error and returns <c>false</c>.
        /// </summary>
        public bool AddCommand(string name, CommandInfo info)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                IssueErrorMessage($"Invalid Command Name: {name}");
                return false;
            }

            if (name.Contains(' '))
            {
                name = name.Replace(" ", string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            if (!_commands.TryAdd(name, info))
            {
                IssueErrorMessage($"Command {name} is already defined.");
                return false;
            }

            ++_commandVersion;
            return true;
        }

        // ReSharper disable once MemberCanBePrivate.Global
        /// <summary>
        ///     Registers a callback that receives the argument tokens after the command name.
        ///     Set <paramref name="maxArgs"/> to <c>null</c> to leave the upper limit open.
        /// </summary>
        public bool AddCommand(string name, Action<CommandArg[]> proc, int minArgs = 0, int? maxArgs = null, string help = "", string hint = null, bool addToHistory = true)
        {
            CommandInfo info = new(proc, minArgs, maxArgs, help, hint, addToHistory);
            return AddCommand(name, info);
        }

        /// <summary>
        ///     Registers a context-aware command from a
        ///     <see cref="CommandDefinition"/>. The definition's current
        ///     values are snapshotted into the shell, so later edits to the
        ///     definition do not affect the registration. Exactly one handler
        ///     must be set; name and duplicate rules match the other
        ///     <see cref="AddCommand"/> overloads.
        /// </summary>
        public bool AddCommand(CommandDefinition definition)
        {
            if (definition == null)
            {
                throw new ArgumentNullException(nameof(definition));
            }

            string name = definition.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                IssueErrorMessage($"Invalid Command Name: {name}");
                return false;
            }

            Action<CommandArg[]> legacyHandler = definition.LegacyHandler;
            CommandHandler handler = definition.Handler;
            if ((legacyHandler == null) == (handler == null))
            {
                IssueErrorMessage(
                    $"Command {name} must declare exactly one handler " + $"({nameof(CommandDefinition.Handler)} or " + $"{nameof(CommandDefinition.LegacyHandler)})."
                );
                return false;
            }

            CommandInfo info = new(
                legacyHandler,
                handler,
                definition.CompletionProvider,
                definition.Contexts,
                definition.MinArgCount,
                definition.MaxArgCount,
                definition.Help,
                definition.Hint,
                definition.AddToHistory,
                definition.SyntaxRoute,
                definition.Group,
                definition.Tier,
                definition.HideFromActions
            );
            return AddCommand(name, info);
        }

        /// <summary>
        ///     Registers a typed command from a <see cref="CommandBuilder"/>
        ///     and returns a handle that removes exactly this registration on
        ///     dispose. Configuration errors (no handler, duplicate argument
        ///     names, required-after-optional ordering, unparseable argument
        ///     types, defaults failing their own validation) throw at
        ///     definition time; duplicate names against the live shell return
        ///     false like the other <see cref="AddCommand"/> overloads.
        /// </summary>
        public bool AddCommand(CommandBuilder builder, out CommandRegistrationHandle handle)
        {
            if (builder == null)
            {
                throw new ArgumentNullException(nameof(builder));
            }

            CommandDefinition definition = builder.Build(this);
            if (!AddCommand(definition))
            {
                handle = null;
                return false;
            }

            handle = new CommandRegistrationHandle(this, definition.Name, definition.Handler);
            return true;
        }

        /// <summary>Stores text in a shell variable. A null value becomes an empty string.</summary>
        public bool SetVariable(string name, string value)
        {
            value ??= string.Empty;
            return SetVariable(name, new CommandArg(value));
        }

        /// <summary>Removes one variable. Returns <c>true</c> if the name was present.</summary>
        public bool ClearVariable(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                IssueErrorMessage($"Invalid Variable Name: {name}");
                return false;
            }

            if (name.Contains(' '))
            {
                name = name.Replace(" ", string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            if (!_variables.Remove(name))
            {
                return false;
            }

            ++_variablesVersion;
            return true;
        }

        /*
            Clears every variable in one call. The snapshot list is cached so
            repeated bulk clears (or a clear run from inside a command while
            the shell is iterating) never allocate; dictionary keys cannot be
            enumerated while entries are being removed.
         */
        /// <summary>Removes all shell variables and returns the number removed.</summary>
        public int ClearVariables()
        {
            _variableClearBuffer.Clear();
            foreach (string variable in _variables.Keys)
            {
                _variableClearBuffer.Add(variable);
            }

            foreach (string variable in _variableClearBuffer)
            {
                _variables.Remove(variable);
            }

            int removed = _variableClearBuffer.Count;
            if (0 < removed)
            {
                ++_variablesVersion;
            }

            return removed;
        }

        // ReSharper disable once MemberCanBePrivate.Global
        /// <summary>Stores a token with its quote information. Returns <c>false</c> for a blank name.</summary>
        public bool SetVariable(string name, CommandArg value)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                IssueErrorMessage($"Invalid Variable Name: {name}");
                return false;
            }

            if (name.Contains(' '))
            {
                name = name.Replace(" ", string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            if (!_variables.TryGetValue(name, out CommandArg previous) || !previous.Equals(value))
            {
                _variables[name] = value;
                ++_variablesVersion;
            }

            return true;
        }

        // ReSharper disable once UnusedMember.Global
        /// <summary>Looks up a variable and returns <c>false</c> if the name is blank or absent.</summary>
        public bool TryGetVariable(string name, out CommandArg variable)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                variable = default;
                return false;
            }

            if (name.Contains(' '))
            {
                name = name.Replace(" ", string.Empty, StringComparison.OrdinalIgnoreCase) ?? string.Empty;
            }

            return _variables.TryGetValue(name, out variable);
        }

        /// <summary>Queues an error for the caller to retrieve with <see cref="TryConsumeErrorMessage"/>.</summary>
        public void IssueErrorMessage(string format, params object[] parameters)
        {
            string formattedMessage = (parameters is { Length: > 0 } ? string.Format(format, parameters) : format) ?? string.Empty;
            _errorMessages.Enqueue(formattedMessage);
        }

        internal bool AllowsTier(CommandTier tier)
        {
            return _build.Allows(tier);
        }

        /// <summary>
        ///     Removes the command registered by <paramref name="registration"/>
        ///     under <paramref name="name"/>, identified by its handler
        ///     delegate, so a stale registration handle can never remove a
        ///     later replacement registered with the same name.
        /// </summary>
        internal bool TryRemoveCommand(string name, CommandHandler registration)
        {
            if (string.IsNullOrWhiteSpace(name) || registration == null)
            {
                return false;
            }

            if (!_commands.TryGetValue(name, out CommandInfo existing) || !ReferenceEquals(existing.handler, registration))
            {
                return false;
            }

            if (_commands.Remove(name))
            {
                ++_commandVersion;
                return true;
            }

            return false;
        }

        internal bool TryResolveToken(in CommandToken token, string variableName, out CommandArg argument)
        {
            if (token.EndQuote == null)
            {
                bool isBlank = string.IsNullOrWhiteSpace(token.Contents);
                if (isBlank)
                {
                    argument = default;
                    return false;
                }

                CommandArg variable = default;
                bool hasVariableName = !string.IsNullOrWhiteSpace(variableName);
                bool foundVariable = hasVariableName && _variables.TryGetValue(variableName, out variable);
                if (foundVariable)
                {
                    argument = variable;
                    return true;
                }
            }

            argument = token.ToArgument();
            return true;
        }

        internal bool TryGetCommand(string normalizedName, out CommandInfo command)
        {
            return _commands.TryGetValue(normalizedName, out command);
        }

        internal LineValidation ValidateLine(string line, CommandExecutionContext context, bool allowIncomplete = false)
        {
            EnsureAutoCommandsRegistered();
            if (string.IsNullOrWhiteSpace(line))
            {
                return LineValidation.Valid();
            }

            CommandToken firstToken = ResolveValidationArgs(line);
            int tokenCount = _validationTokens.Count;
            char? unclosedQuote =
                0 < tokenCount && _validationTokens[tokenCount - 1].StartQuote != null && _validationTokens[tokenCount - 1].EndQuote == null
                    ? _validationTokens[tokenCount - 1].StartQuote
                    : null;

            if (_validationArgs.Count == 0)
            {
                return unclosedQuote != null ? LineValidation.Note(UnclosedQuoteMessage, unclosedQuote) : LineValidation.Valid();
            }

            string rawCommandName = _validationArgs[0].contents ?? string.Empty;
            _validationArgs.RemoveAt(0);
            if (string.IsNullOrWhiteSpace(rawCommandName))
            {
                return LineValidation.Error($"Invalid command name '{rawCommandName}'", unclosedQuote: unclosedQuote);
            }

            string commandName = NormalizeCommandName(rawCommandName);
            if (!TryGetCommand(commandName, out CommandInfo command))
            {
                return LineValidation.ForUnknownCommand(
                    commandName,
                    FindDidYouMean(commandName),
                    firstToken.Start,
                    firstToken.End - firstToken.Start,
                    firstToken.StartQuote != null,
                    unclosedQuote
                );
            }

            if (!AllowsTier(command.tier))
            {
                return LineValidation.Error($"{commandName} is disabled by the build profile", unclosedQuote: unclosedQuote);
            }

            if (!context.IsEligibleFor(command.executionContexts))
            {
                return LineValidation.Error($"{commandName} is not available in the current execution context", unclosedQuote: unclosedQuote);
            }

            string boundsError = FormatArgumentCountError(commandName, command, _validationArgs.Count, allowIncomplete);
            if (!string.IsNullOrEmpty(boundsError))
            {
                return LineValidation.Error(boundsError, unclosedQuote: unclosedQuote);
            }

            bool canCache = true;
            if (command.SyntaxRoute != null)
            {
                LineValidation routeValidation = CommandBuilder.ValidateRoute(
                    command.SyntaxRoute,
                    _validationArgs,
                    offset: 0,
                    allowIncomplete: allowIncomplete,
                    catchExceptions: allowIncomplete
                );
                canCache = routeValidation.CanCache;
                if (routeValidation.IsError)
                {
                    return routeValidation.WithUnclosedQuote(unclosedQuote);
                }
            }

            return unclosedQuote != null ? LineValidation.Note(UnclosedQuoteMessage, unclosedQuote, canCache) : LineValidation.Valid(canCache: canCache);
        }

        /*
            Names an unknown command without running argument validators: on
            a known command, ValidateLine at submit lets a throwing validator
            escape (#510).
         */
        internal bool TryGetUnknownCommandName(string line, out string commandName)
        {
            EnsureAutoCommandsRegistered();
            if (string.IsNullOrWhiteSpace(line))
            {
                commandName = null;
                return false;
            }

            ResolveValidationArgs(line);
            string rawCommandName = 0 < _validationArgs.Count ? _validationArgs[0].contents : null;
            if (string.IsNullOrWhiteSpace(rawCommandName))
            {
                commandName = null;
                return false;
            }

            string normalized = NormalizeCommandName(rawCommandName);
            if (TryGetCommand(normalized, out _))
            {
                commandName = null;
                return false;
            }

            commandName = normalized;
            return true;
        }

        internal bool HasCommandPrefix(string prefix)
        {
            if (string.IsNullOrEmpty(prefix))
            {
                return false;
            }

            RefreshCommandNamesCache();
            int count = _commandNamesCache.Count;
            for (int index = 0; index < count; ++index)
            {
                if (_commandNamesCache[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        internal string FindDidYouMean(string commandName)
        {
            if (string.IsNullOrEmpty(commandName))
            {
                return null;
            }

            RefreshCommandNamesCache();
            string bestCandidate = null;
            int bestDistance = MaxDidYouMeanDistance + 1;
            int bestLengthDelta = int.MaxValue;
            int sourceLength = commandName.Length;
            int candidateCount = _commandNamesCache.Count;
            for (int index = 0; index < candidateCount; ++index)
            {
                string candidate = _commandNamesCache[index];
                int distance = ComputeEditDistance(commandName, candidate, MaxDidYouMeanDistance);
                if (MaxDidYouMeanDistance < distance)
                {
                    continue;
                }

                int lengthDelta = Math.Abs(candidate.Length - sourceLength);
                if (distance < bestDistance || (distance == bestDistance && lengthDelta < bestLengthDelta))
                {
                    bestDistance = distance;
                    bestLengthDelta = lengthDelta;
                    bestCandidate = candidate;
                }
            }

            return bestCandidate;
        }

        private void RefreshCommandNamesCache()
        {
            EnsureAutoCommandsRegistered();
            if (_commandNamesVersion == _commandVersion)
            {
                return;
            }

            _commandNamesCache.Clear();
            foreach (KeyValuePair<string, CommandInfo> entry in _commands)
            {
                _commandNamesCache.Add(entry.Key);
            }

            _commandNamesVersion = _commandVersion;
        }

        private void RegisterAutoCommands()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Stopwatch stopwatch = Stopwatch.StartNew();
#endif
            int registeredCount = 0;
            int catalogAssemblies = 0;
            int providerAssemblies = 0;
            int reflectedAssemblies = 0;
            int includedAssemblies = 0;

            Assembly[] loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies();
            List<Assembly> scanCandidates = CollectScanCandidates(loadedAssemblies, typeof(BuiltInCommands).Assembly);

            DiscoveryBuffer autoCommands = new(new List<AutoCommand>(), DiscoveryProviders.Count == 0);
            foreach (Assembly assembly in scanCandidates)
            {
                if (IsIncludedScanAssembly(assembly))
                {
                    includedAssemblies++;
                }

                switch (CollectIntoBuffer(assembly, autoCommands))
                {
                    case AutoCommandSource.Catalog:
                    {
                        catalogAssemblies++;
                        break;
                    }
                    case AutoCommandSource.Provider:
                    {
                        providerAssemblies++;
                        break;
                    }
                    default:
                    {
                        reflectedAssemblies++;
                        break;
                    }
                }
            }

            int candidateCount = autoCommands.Count;
            for (int index = 0; index < candidateCount; ++index)
            {
                AutoCommand command = autoCommands[index];
#if UNITY_5_3_OR_NEWER && !UNITY_EDITOR
                if (!command.Contexts.HasFlagNoAlloc(CommandExecutionContexts.Player))
                {
                    continue;
                }
#endif
                string commandName = command.Name;
                if (!_build.KeepsHandler(command.Tier) || _ignoredCommands.Contains(commandName))
                {
                    continue;
                }

                if (IgnoringDefaultCommands && command.IsDefault)
                {
                    continue;
                }

                if (command.BuilderFactory != null)
                {
                    if (RegisterBuilderCommand(command, commandName))
                    {
                        ++registeredCount;
                    }

                    continue;
                }

                if (command.Binder == null)
                {
                    RegisterRejectedCommand(command, commandName);
                    continue;
                }

                /*
                    Reflection-discovered commands register without binding:
                    the first invocation pays their one-time
                    Delegate.CreateDelegate, so readiness cost no longer scales
                    with the number of declared commands. Catalog commands
                    bind through their entry's memoized handler: the first
                    cycle pays the bind, later cycles re-read one delegate.
                 */
                Action<CommandArg[]> proc;
                if (command.DeferredProc != null)
                {
                    proc = command.DeferredProc;
                }
                else
                {
                    try
                    {
                        proc = command.CatalogEntry != null ? command.CatalogEntry.GetHandler() : command.Binder();
                    }
                    catch (Exception e)
                    {
                        Debug.LogError(LogTextSanitizer.Sanitize($"[DxTerminal] Failed to bind command {commandName} " + $"(method {command.MethodName}): {e}"));
                        continue;
                    }

                    if (proc == null)
                    {
                        Debug.LogError(
                            LogTextSanitizer.Sanitize($"[DxTerminal] Failed to bind command {commandName} " + $"(method {command.MethodName}): no handler was produced")
                        );
                        continue;
                    }
                }

                /*
                    User commands win over auto ones (built-ins included). The
                    collision is a console warning, not a queued terminal
                    error, so readiness never surfaces it mid-session. The
                    insert attempt doubles as the collision check, so a
                    colliding name is detected without a separate probe.
                 */
                if (string.IsNullOrWhiteSpace(commandName))
                {
                    IssueErrorMessage($"Invalid Command Name: {commandName}");
                    continue;
                }

                CommandInfo info = new(
                    proc,
                    null,
                    null,
                    command.Contexts,
                    command.MinArgCount,
                    command.MaxArgCount,
                    command.Help,
                    command.Hint,
                    command.AddToHistory,
                    syntaxRoute: null,
                    group: command.Group,
                    tier: command.Tier,
                    hideFromActions: command.HideFromActions,
                    defaultGroup: command.DefaultGroup
                );

                if (_commands.TryAdd(commandName, info))
                {
                    _autoRegisteredCommands.Add(commandName);
                    ++_commandVersion;
                    registeredCount++;
                }
                else
                {
                    Debug.LogWarning(
                        LogTextSanitizer.Sanitize(
                            $"[DxTerminal] Auto command {commandName} " + $"(method {command.MethodName}) skipped: a command with " + $"that name is already registered"
                        )
                    );
                }
            }

            AutoRegisteredCommands = _autoRegisteredCommands.ToReadOnlyHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, string> command in _rejectedCommands)
            {
                IssueErrorMessage($"{command.Key} has an invalid signature. " + $"Expected: {command.Key}(CommandArg[]). " + $"Found: {command.Value}");
            }

            AutoCommandsRegistered = true;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Debug.Log(
                LogTextSanitizer.Sanitize(
                    $"[DxTerminal] Registered {registeredCount} auto-registered commands in "
                        + $"{stopwatch.Elapsed.TotalMilliseconds:F2} ms "
                        + $"({catalogAssemblies} generated catalog(s), {providerAssemblies} "
                        + $"provider-served assembly(ies), {reflectedAssemblies} "
                        + $"reflection-scanned assembly(ies), {includedAssemblies} "
                        + $"explicitly included assembly(ies))"
                )
            );
#endif
        }

        /*
            Registers a typed command through its builder factory. Building
            the builder runs the same definition-time validation a
            hand-written AddCommand(CommandBuilder) would (bad ranges,
            choices, or unparseable parameter types throw
            CommandConfigurationException), contained here as a registration
            error exactly like a failed handler bind. Duplicate names stay
            user-command-wins collisions.
         */
        private bool RegisterBuilderCommand(AutoCommand command, string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                IssueErrorMessage($"Invalid Command Name: {commandName}");
                return false;
            }

            CommandDefinition definition;
            try
            {
                definition = command.BuilderFactory().Build(this);
            }
            catch (Exception e)
            {
                Debug.LogError(LogTextSanitizer.Sanitize($"[DxTerminal] Failed to register typed command {commandName} " + $"(method {command.MethodName}): {e}"));
                return false;
            }

            /*
                Contexts and tier come from the AutoCommand, not the builder:
                they carry the obsolete-flag mapping (EditorOnly removes
                Player, DevelopmentOnly pins Developer) that registration
                must keep, and otherwise equal the builder's own values.
             */
            CommandInfo info = new(
                null,
                definition.Handler,
                definition.CompletionProvider,
                command.Contexts,
                definition.MinArgCount,
                definition.MaxArgCount,
                definition.Help,
                definition.Hint,
                definition.AddToHistory,
                definition.SyntaxRoute,
                definition.Group,
                command.Tier,
                definition.HideFromActions,
                command.DefaultGroup
            );

            if (_commands.TryAdd(commandName, info))
            {
                _autoRegisteredCommands.Add(commandName);
                ++_commandVersion;
                return true;
            }

            Debug.LogWarning(
                LogTextSanitizer.Sanitize(
                    $"[DxTerminal] Auto command {commandName} " + $"(method {command.MethodName}) skipped: a command with " + $"that name is already registered"
                )
            );
            return false;
        }

        private void RegisterRejectedCommand(AutoCommand command, string commandName)
        {
            MethodInfo method = null;
            if (command.MethodAccessor != null)
            {
                try
                {
                    method = command.MethodAccessor();
                }
                catch (Exception e)
                {
                    Debug.LogWarning(
                        LogTextSanitizer.Sanitize($"[DxTerminal] Failed to resolve rejected command {commandName} " + $"(method {command.MethodName}) for diagnostics: {e}")
                    );
                }
            }

            if (method == null)
            {
                IssueErrorMessage($"{commandName} has an invalid signature. " + $"Expected: {command.MethodName}(CommandArg[]).");
                return;
            }

            using CachedStringBuilder.Scope found = new(64);
            found.Builder.Append(method.Name);
            if (method.IsGenericMethodDefinition)
            {
                /*
                    A generic definition renders like the valid shape, which
                    would contradict the invalid-signature message; reflection
                    arity spelling keeps the diagnostic self-explanatory.
                 */
                found.Builder.Append('`').Append(method.GetGenericArguments().Length);
            }

            found.Builder.Append('(');
            bool first = true;
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                if (!first)
                {
                    found.Builder.Append(',');
                }

                found.Builder.Append(parameter.ParameterType.Name);
                first = false;
            }

            found.Builder.Append(')');
            _rejectedCommands.TryAdd(commandName, found.Builder.ToString());
        }

        private List<CommandArg> GetDispatchScope(int depth)
        {
            while (_dispatchScopes.Count <= depth)
            {
                _dispatchScopes.Add(new List<CommandArg>());
            }

            List<CommandArg> scope = _dispatchScopes[depth];
            scope.Clear();
            return scope;
        }

        private List<CommandToken> GetTokenScope(int depth)
        {
            while (_tokenScopes.Count <= depth)
            {
                _tokenScopes.Add(new List<CommandToken>());
            }

            List<CommandToken> scope = _tokenScopes[depth];
            scope.Clear();
            return scope;
        }

        private CommandToken ResolveValidationArgs(string line)
        {
            _validationTokens.Clear();
            _validationArgs.Clear();
            CommandTokenizer.Tokenize(line, _validationTokens);
            CommandToken firstToken = default;
            bool hasFirstToken = false;
            for (int index = 0; index < _validationTokens.Count; ++index)
            {
                CommandToken token = _validationTokens[index];
                if (TryResolveToken(token, token.GetVariableName(), out CommandArg argument))
                {
                    if (!hasFirstToken)
                    {
                        firstToken = token;
                        hasFirstToken = true;
                    }

                    _validationArgs.Add(argument);
                }
            }

            return firstToken;
        }

        /*
            Shared dispatch for every RunCommand shape: eligibility, argument
            validation, history accounting, and invocation are identical for
            array, list, and parsed-line callers.
         */
        private bool RunCommandCore(CommandExecutionContext context, string commandName, IReadOnlyList<CommandArg> arguments, string historyLine)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                IssueErrorMessage($"Invalid command name '{commandName}'");
                // Don't log empty commands
                return false;
            }

            commandName = NormalizeCommandName(commandName);
            bool foundCommand = TryGetCommand(commandName, out CommandInfo command);
            if (!foundCommand)
            {
                IssueErrorMessage(FormatUnknownCommandMessage(commandName, FindDidYouMean(commandName)));
                // Unknown command, unconditional push
                _history.Push(historyLine ?? BuildHistoryLine(commandName, arguments), false, false);
                return false;
            }

            bool enabled = AllowsTier(command.tier);
            if (!enabled || !context.IsEligibleFor(command.executionContexts))
            {
                _errorMessages.Enqueue(enabled ? $"{commandName} is not available in the current execution context" : $"{commandName} is disabled by the build profile");
                // Known but unavailable command, respect addToHistory flag
                if (command.addToHistory)
                {
                    _history.Push(historyLine ?? BuildHistoryLine(commandName, arguments), false, false);
                }

                return false;
            }

            string invalidMessage = FormatArgumentCountError(commandName, command, arguments.Count, allowIncomplete: false);
            if (!string.IsNullOrEmpty(invalidMessage))
            {
                _errorMessages.Enqueue(invalidMessage);
                // Known command with invalid arguments, respect addToHistory flag
                if (command.addToHistory)
                {
                    _history.Push(historyLine ?? BuildHistoryLine(commandName, arguments), false, false);
                }

                return false;
            }

            int errorCount = _errorMessages.Count;
            try
            {
                InvokeCommand(command, context, arguments);
            }
            catch (Exception exception)
            {
                ReportCommandFailure(commandName, exception);
            }

            // Known command executed, respect addToHistory flag
            if (command.addToHistory)
            {
                _history.Push(historyLine ?? BuildHistoryLine(commandName, arguments), true, errorCount == _errorMessages.Count);
            }

            return true;
        }

        /*
            A developer's handler can throw, and the two channels answer
            different questions: the error queue carries the line the log and
            the palette's error bar show - what failed, no frames - and
            Debug.LogException keeps the frames in the Editor console and the
            player log, which is where a developer reads a stack trace. The
            log list renders the message and not the trace, so the trace
            cannot be the in-game record. A terminal forwarding Unity's own
            messages into its buffer (opt-in, off by default) shows the
            exception there as well, which is what it asked for.
         */
        private void ReportCommandFailure(string commandName, Exception exception)
        {
            IssueErrorMessage($"Command '{commandName}' threw {exception.GetType().Name}: {exception.Message}");
            Debug.LogException(exception);
        }

        /*
            The three dispatch shapes a registered command can take, in one
            place: the context-aware handler, an array caller dispatching its
            own array, and a legacy proc that may retain its argument array
            and so gets a fresh one per invocation.
         */
        private void InvokeCommand(CommandInfo command, CommandExecutionContext context, IReadOnlyList<CommandArg> arguments)
        {
            if (command.handler != null)
            {
                command.handler(context, new BorrowedCommandArguments(arguments));
                return;
            }

            if (arguments is CommandArg[] ownedArguments)
            {
                // Array callers dispatch their own array, as before.
                command.proc?.Invoke(ownedArguments);
                return;
            }

            /*
                Legacy handlers may retain their argument array, so each
                invocation materializes a fresh one. The array is never
                pooled or reused after the handler returns. The count is read
                once and sizes both the array and the loop: two length
                expressions are two chances to disagree about how many
                arguments this dispatch carries.
             */
            int count = arguments.Count;
            CommandArg[] materialized = new CommandArg[count];
            for (int i = 0; i < count; ++i)
            {
                materialized[i] = arguments[i];
            }

            command.proc?.Invoke(materialized);
        }

        private string BuildHistoryLine(string commandName, IReadOnlyList<CommandArg> arguments)
        {
            _commandBuilder.Clear();
            _commandBuilder.Append(commandName);
            if (arguments.Count != 0)
            {
                _commandBuilder.Append(' ');
            }

            bool firstArgument = true;
            foreach (CommandArg argument in arguments)
            {
                if (!firstArgument)
                {
                    _commandBuilder.Append(' ');
                }

                firstArgument = false;

                if (argument.startQuote != null)
                {
                    _commandBuilder.Append(argument.startQuote.Value);
                }

                _commandBuilder.Append(argument.contents);
                if (argument.endQuote != null)
                {
                    _commandBuilder.Append(argument.endQuote.Value);
                }
            }

            return _commandBuilder.ToString();
        }

        /*
            Generated entries already hold the metadata needed for registration.
            Keep references until use. A provider can inspect earlier commands,
            so expand pending entries before handing it the shared list.
        */
        internal readonly struct DiscoveryBuffer
        {
            public int Count
            {
                get { return _commands.Count + (_pending?.Count ?? 0); }
            }

            public AutoCommand this[int index]
            {
                get
                {
                    int count = _commands.Count;
                    return index < count || _pending == null ? _commands[index] : AutoCommand.FromCatalog(_pending[index - count]);
                }
            }

            private readonly List<AutoCommand> _commands;
            private readonly List<CommandCatalogEntry> _pending;

            public DiscoveryBuffer(List<AutoCommand> commands, bool compact)
            {
                _commands = commands;
                _pending = compact ? new List<CommandCatalogEntry>() : null;
            }

            public bool TryAddCatalog(List<CommandCatalogEntry> entries)
            {
                if (!HasCompleteCatalog(entries))
                {
                    return false;
                }

                if (_pending == null)
                {
                    Append(entries);
                }
                else
                {
                    _pending.AddRange(entries);
                }
                return true;
            }

            public List<AutoCommand> Materialize()
            {
                if (_pending != null && 0 < _pending.Count)
                {
                    Append(_pending);
                    _pending.Clear();
                }
                return _commands;
            }

            private void Append(List<CommandCatalogEntry> entries)
            {
                foreach (CommandCatalogEntry entry in entries)
                {
                    _commands.Add(AutoCommand.FromCatalog(entry));
                }
            }
        }

        /*
            One generated command registration, shared by the generated-catalog
            path, the discovery-provider path, and the reflection compatibility
            path so all apply identical filtering, validation, and diagnostics.
            Internal so Editor discovery services (and tests) can produce
            candidates through the shared factories.
         */
        internal readonly struct AutoCommand
        {
            public readonly string Name;
            public readonly string MethodName;
            public readonly int MinArgCount;
            public readonly int MaxArgCount;
            public readonly string Help;
            public readonly string Hint;
            public readonly bool AddToHistory;
            public readonly bool IsDefault;
            public readonly CommandExecutionContexts Contexts;
            public readonly CommandTier Tier;
            public readonly string Group;
            public readonly bool HideFromActions;
            public readonly string DefaultGroup;

            /*
               Non-null for valid (CommandArg[]) signatures. Null marks a
               rejected command; diagnostics then come from MethodAccessor.
            */
            public readonly Func<Action<CommandArg[]>> Binder;

            public readonly Func<MethodInfo> MethodAccessor;

            /*
               The catalog entry the command came from, when it came from one.
               Registration binds through the entry's memoized GetHandler so a
               registration cycle never re-allocates a handler delegate. Null
               for reflection-discovered commands.
            */
            public readonly CommandCatalogEntry CatalogEntry;

            /*
               Ready-to-register handler for reflection-discovered commands: it
               binds on its first invocation, so readiness never pays one
               Delegate.CreateDelegate per declared command. Null for catalog
               commands (their binders are entry-memoized reads) and rejected
               commands. Shared across shells; the first invocation anywhere in
               the domain performs the one-time bind.
            */
            public readonly Action<CommandArg[]> DeferredProc;

            /*
               Builds the typed command's registration through the builder
               path (usage, errors, and completions cannot drift from a
               hand-written CommandBuilder). Null for (CommandArg[]) and
               rejected commands.
            */
            public readonly Func<CommandBuilder> BuilderFactory;

            private AutoCommand(
                string name,
                string methodName,
                int minArgCount,
                int maxArgCount,
                string help,
                string hint,
                bool addToHistory,
                bool editorOnly,
                bool developmentOnly,
                bool isDefault,
                CommandExecutionContexts contexts,
                Func<Action<CommandArg[]>> binder,
                Func<MethodInfo> methodAccessor,
                Action<CommandArg[]> deferredProc,
                CommandCatalogEntry catalogEntry = null,
                CommandTier tier = CommandTier.Developer,
                string group = null,
                bool hideFromActions = false,
                string defaultGroup = null,
                Func<CommandBuilder> builderFactory = null
            )
            {
                Name = name;
                MethodName = methodName;
                MinArgCount = minArgCount;
                MaxArgCount = maxArgCount;
                Help = help;
                Hint = hint;
                AddToHistory = addToHistory;
                IsDefault = isDefault;
                Contexts = ResolveContexts(contexts, editorOnly);
                Tier = ResolveTier(tier, developmentOnly);
                Group = group;
                HideFromActions = hideFromActions;
                DefaultGroup = defaultGroup;
                Binder = binder;
                MethodAccessor = methodAccessor;
                DeferredProc = deferredProc;
                CatalogEntry = catalogEntry;
                BuilderFactory = builderFactory;
            }

            public static AutoCommand FromCatalog(CommandCatalogEntry entry)
            {
                return new AutoCommand(
                    entry.Name,
                    entry.MethodName,
                    entry.MinArgCount,
                    entry.MaxArgCount,
                    entry.Help,
                    entry.Hint,
                    entry.AddToHistory,
                    entry.EditorOnly,
                    entry.DevelopmentOnly,
                    entry.IsDefault,
                    entry.Contexts,
                    entry.Binder,
                    entry.MethodAccessor,
                    null,
                    entry,
                    entry.Tier,
                    entry.Group,
                    entry.HideFromActions,
                    ExtractSimpleTypeName(entry.DeclaringTypeName),
                    entry.BuilderFactory
                );
            }

            public static AutoCommand FromReflected(MethodInfo method, RegisterCommandAttribute attribute)
            {
                bool valid = IsValidSignature(method);
                Func<Action<CommandArg[]>> binder;
                if (valid)
                {
                    binder = () =>
                    {
                        return (Action<CommandArg[]>)Delegate.CreateDelegate(typeof(Action<CommandArg[]>), method);
                    };
                }
                else
                {
                    binder = null;
                }
                return new AutoCommand(
                    attribute.Name,
                    method.Name,
                    attribute.MinArgCount,
                    attribute.MaxArgCount,
                    attribute.Help,
                    attribute.Hint,
                    attribute.AddToHistory,
                    attribute.LegacyEditorOnly,
                    attribute.LegacyDevelopmentOnly,
                    attribute.Default,
                    attribute.Contexts,
                    binder,
                    () =>
                    {
                        return method;
                    },
                    valid ? new DeferredCommandHandler(attribute.Name, method.Name, binder).Invoke : null,
                    null,
                    attribute.Tier,
                    attribute.Group,
                    attribute.HideFromActions,
                    method.DeclaringType?.Name
                );
            }

            /*
                The obsolete EditorOnly/DevelopmentOnly flags map at
                registration (#237 E3b2), for catalog and reflected commands
                alike: EditorOnly removes Player from whatever Contexts the
                command declares, and DevelopmentOnly pins the Developer tier
                for build profiles to strip (D4 #246; no release-build guard
                remains). Eligibility is enforced at
                dispatch, so a command mapped outside the current environment
                still registers - it just never dispatches.
             */
            private static CommandExecutionContexts ResolveContexts(CommandExecutionContexts contexts, bool editorOnly)
            {
                return editorOnly ? contexts & ~CommandExecutionContexts.Player : contexts;
            }

            private static CommandTier ResolveTier(CommandTier tier, bool developmentOnly)
            {
                return developmentOnly ? CommandTier.Developer : tier;
            }

            private static string ExtractSimpleTypeName(string fullName)
            {
                if (string.IsNullOrWhiteSpace(fullName))
                {
                    return null;
                }

                int dot = fullName.LastIndexOf(".", StringComparison.Ordinal);
                return 0 <= dot && dot < fullName.Length - 1 ? fullName.Substring(dot + 1) : fullName;
            }

            private static bool IsValidSignature(MethodInfo method)
            {
                /*
                    Generic method definitions can never bind - the measured,
                    deterministic Delegate.CreateDelegate failure on every
                    scripting backend - so they are rejected commands with the
                    shared invalid-signature diagnostics. Signatures the
                    current backend happens to bind anyway (methods of open
                    generic types, abstract statics) stay registered: the
                    deferred binder preserves whatever the eager binder did,
                    including its contained error when a platform cannot bind.
                 */
                ParameterInfo[] methodParams = method.GetParameters();
                return methodParams.Length == 1 && methodParams[0].ParameterType == typeof(CommandArg[]) && !method.IsGenericMethodDefinition;
            }
        }

        /*
            Probes the assembly for its generated `CommandCatalog` and binds its
            Collect method, and caches the reflection-compatibility result for
            assemblies without one. Both are computed once per assembly per
            domain on whatever thread first triggers readiness; the weak table
            keeps unloaded-collectible editor assemblies collectible.
         */
        private sealed class DiscoveryCache
        {
            /*
                Written once per assembly on first initialization; concurrent
                first uses share one cache through the weak table, so the
                worst case is a harmless redundant re-probe.
             */
            public Action<List<CommandCatalogEntry>> Collector;
            public bool CollectorProbed;
            public List<AutoCommand> ReflectedCommands;
        }

        /*
            Immutable assembly metadata for the discovery scan. A null name
            or a null referenced-assembly list marks an unqueryable assembly:
            the scan treats it as a potential command carrier rather than
            silently dropping it. Instances are created once per assembly and
            shared through the weak table. This must stay a class:
            ConditionalWeakTable's value parameter only accepts reference
            types, and the alternatives (a dictionary keyed by Assembly)
            would root every assembly for the domain's lifetime.
         */
        private sealed class AssemblyClassification
        {
            public readonly AssemblyName Name;
            public readonly AssemblyName[] ReferencedAssemblies;

            public AssemblyClassification(AssemblyName name, AssemblyName[] referencedAssemblies)
            {
                Name = name;
                ReferencedAssemblies = referencedAssemblies;
            }
        }

        /*
            Where one assembly's auto commands came from, for the readiness
            accounting and readiness log. Internal for the discovery tests.
         */
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum AutoCommandSource
        {
            [Obsolete("Use a valid value")]
            Unknown = 0,
            Catalog = 3,
            Provider = 1,
            Reflected = 2,
        }

        /*
            Removes its provider on the first dispose; a second dispose is a
            no-op. Duplicate registrations of the same provider produce
            independent handles, so a later registrant's dispose removes the
            provider the first registrant still holds.
         */
        private sealed class DiscoveryProviderRegistration : IDisposable
        {
            private ICommandDiscoveryProvider _provider;

            public DiscoveryProviderRegistration(ICommandDiscoveryProvider provider)
            {
                _provider = provider;
            }

            public void Dispose()
            {
                ICommandDiscoveryProvider provider = _provider;
                if (provider == null)
                {
                    return;
                }

                _provider = null;
                /* The body removes from the list, so Count must stay inline. */
                for (int i = 0; i < DiscoveryProviders.Count; ++i)
                {
                    if (ReferenceEquals(DiscoveryProviders[i], provider))
                    {
                        DiscoveryProviders.RemoveAt(i);
                        return;
                    }
                }
            }
        }

        /*
            Removes its assembly from discovery on the first dispose; a second
            dispose is a no-op. Duplicate registrations of the same assembly
            produce independent handles, so a later registrant's dispose
            removes the assembly the first registrant still holds.
         */
        private sealed class DiscoveryAssemblyRegistration : IDisposable
        {
            private Assembly _assembly;

            public DiscoveryAssemblyRegistration(Assembly assembly)
            {
                _assembly = assembly;
            }

            public void Dispose()
            {
                Assembly assembly = _assembly;
                if (assembly == null)
                {
                    return;
                }

                _assembly = null;
                /* The body removes from the list, so Count must stay inline. */
                for (int i = 0; i < IncludedScanAssemblies.Count; ++i)
                {
                    if (ReferenceEquals(IncludedScanAssemblies[i], assembly))
                    {
                        IncludedScanAssemblies.RemoveAt(i);
                        return;
                    }
                }
            }
        }

        /*
            First-invocation binder for reflection-discovered commands. One
            instance lives per AutoCommand (shared across shells); its first
            invocation performs the Delegate.CreateDelegate bind and caches
            the delegate, and every later invocation dispatches through the
            cached reference. A failed bind keeps the contained-error
            contract: the error logs once and the command becomes a no-op
            instead of aborting dispatch or retrying a deterministic failure
            (CreateDelegate failures are platform-deterministic; the latch is
            unreachable from supported factories on backends that bind every
            valid signature). Bound on whatever thread first invokes the
            command, like all shell command state.
         */
        private sealed class DeferredCommandHandler
        {
            private readonly Func<Action<CommandArg[]>> _binder;
            private readonly string _commandName;
            private readonly string _methodName;

            private Action<CommandArg[]> _bound;
            private bool _failed;

            public DeferredCommandHandler(string commandName, string methodName, Func<Action<CommandArg[]>> binder)
            {
                _binder = binder;
                _commandName = commandName;
                _methodName = methodName;
            }

            public void Invoke(CommandArg[] arguments)
            {
                if (_failed)
                {
                    return;
                }

                Action<CommandArg[]> bound = _bound;
                if (bound == null)
                {
                    bound = Bind();
                    if (bound == null)
                    {
                        return;
                    }
                }

                bound(arguments);
            }

            private Action<CommandArg[]> Bind()
            {
                try
                {
                    Action<CommandArg[]> bound = _binder();
                    if (bound != null)
                    {
                        _bound = bound;
                        return bound;
                    }

                    Debug.LogError(LogTextSanitizer.Sanitize($"[DxTerminal] Failed to bind command {_commandName} " + $"(method {_methodName}): no handler was produced"));
                }
                catch (Exception e)
                {
                    Debug.LogError(LogTextSanitizer.Sanitize($"[DxTerminal] Failed to bind command {_commandName} " + $"(method {_methodName}): {e}"));
                }

                _failed = true;
                return null;
            }
        }

        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum ValidationSeverity
        {
            [Obsolete("Specify a validation severity.")]
            Unknown = 0,
            Valid = 1,
            Note = 2,
            Error = 3,
        }

        internal readonly struct LineValidation
        {
            public ValidationSeverity Severity { get; }
            public string Message { get; }
            public string ArgumentName { get; }
            public string TypedValue { get; }
            public string UnknownCommand { get; }
            public string Suggestion { get; }
            public int TokenStart { get; }
            public int TokenLength { get; }
            public bool TokenQuoted { get; }
            public char? UnclosedQuote { get; }
            public bool CanCache { get; }

            public bool IsValid
            {
                get { return Severity == ValidationSeverity.Valid; }
            }

            public bool IsNote
            {
                get { return Severity == ValidationSeverity.Note; }
            }

            public bool IsError
            {
                get { return Severity == ValidationSeverity.Error; }
            }

            private LineValidation(
                ValidationSeverity severity,
                string message,
                string argumentName,
                string typedValue,
                string unknownCommand,
                string suggestion,
                int tokenStart,
                int tokenLength,
                bool tokenQuoted,
                char? unclosedQuote,
                bool canCache
            )
            {
                Severity = severity;
                Message = message;
                ArgumentName = argumentName;
                TypedValue = typedValue;
                UnknownCommand = unknownCommand;
                Suggestion = suggestion;
                TokenStart = tokenStart;
                TokenLength = tokenLength;
                TokenQuoted = tokenQuoted;
                UnclosedQuote = unclosedQuote;
                CanCache = canCache;
            }

            public static LineValidation Valid(char? unclosedQuote = null, bool canCache = true)
            {
                return new LineValidation(ValidationSeverity.Valid, null, null, null, null, null, 0, 0, false, unclosedQuote, canCache);
            }

            public static LineValidation Note(string message, char? unclosedQuote = null, bool canCache = true)
            {
                return new LineValidation(ValidationSeverity.Note, message, null, null, null, null, 0, 0, false, unclosedQuote, canCache);
            }

            public static LineValidation Error(string message, string argumentName = null, string typedValue = null, char? unclosedQuote = null, bool canCache = true)
            {
                return new LineValidation(ValidationSeverity.Error, message, argumentName, typedValue, null, null, 0, 0, false, unclosedQuote, canCache);
            }

            public static LineValidation ForUnknownCommand(
                string commandName,
                string suggestion,
                int tokenStart,
                int tokenLength,
                bool tokenQuoted,
                char? unclosedQuote = null,
                bool canCache = true
            )
            {
                return new LineValidation(
                    ValidationSeverity.Error,
                    FormatUnknownCommandMessage(commandName, suggestion),
                    null,
                    null,
                    commandName,
                    suggestion,
                    tokenStart,
                    tokenLength,
                    tokenQuoted,
                    unclosedQuote,
                    canCache
                );
            }

            public LineValidation WithUnclosedQuote(char? unclosedQuote)
            {
                return UnclosedQuote == unclosedQuote
                    ? this
                    : new LineValidation(Severity, Message, ArgumentName, TypedValue, UnknownCommand, Suggestion, TokenStart, TokenLength, TokenQuoted, unclosedQuote, CanCache);
            }

            public bool EqualsContent(in LineValidation other)
            {
                return Severity == other.Severity
                    && string.Equals(Message, other.Message, StringComparison.Ordinal)
                    && string.Equals(ArgumentName, other.ArgumentName, StringComparison.Ordinal)
                    && string.Equals(TypedValue, other.TypedValue, StringComparison.Ordinal)
                    && string.Equals(UnknownCommand, other.UnknownCommand, StringComparison.Ordinal)
                    && string.Equals(Suggestion, other.Suggestion, StringComparison.Ordinal)
                    && TokenStart == other.TokenStart
                    && TokenLength == other.TokenLength
                    && TokenQuoted == other.TokenQuoted
                    && UnclosedQuote == other.UnclosedQuote
                    && CanCache == other.CanCache;
            }
        }
    }
}
