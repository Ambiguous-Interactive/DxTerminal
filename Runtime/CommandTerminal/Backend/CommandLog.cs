namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using DataStructures;
    using Helper;
    using UnityEngine;

    public sealed class CommandLog
    {
        private const string PackageMarker = "WallstopStudios.DxCommandTerminal";

        private static readonly string JoinSeparator = Environment.NewLine;

        /*
            The obsolete read shape: a consumer reads Count and then indexes
            as two separate reads, and a log written from another thread - or
            a Clear or a shrinking Resize on the same one - can move the
            window between them, which misses entries or throws. The surface
            stays functional; CopyTo is the supported read and every in-repo
            reader uses it.
         */
        [Obsolete("Count-then-index over the live ring can throw under a concurrent log, clear, or resize." + " Copy the window with CopyTo for a one-call consistent read.")]
        public IReadOnlyList<LogItem> Logs
        {
            get { return _logs; }
        }

        public int Capacity
        {
            get { return _logs.Capacity; }
        }

        /*
            How many entries the visible window holds, read under the ring's
            lock. A diagnostic count, not a CopyTo sizing contract: the
            window can grow between this read and a copy, so size a
            destination for the largest capacity the session configures.
         */
        public int Count
        {
            get { return _logs.Count; }
        }

        /*
            The version is what tells a reader that output arrived, and the
            palette turns the delta into how many entries a run produced. It is
            bumped and read from whichever thread logged, so a plain long
            increment loses updates to a concurrent write: on a 32-bit player
            the read tears as well. Interlocked is the whole fix, and it costs
            no lock on the read path.
         */
        public long Version
        {
            get { return Interlocked.Read(ref _version); }
        }

        /*
            Which entries capture a caller stack trace. All keeps the
            pre-existing behavior; ErrorsAndWarnings and Disabled skip Unity's
            ExtractStackTrace for routine entries, the dominant per-log cost.

            A cost knob, not a correctness guard: a write reads it once to
            decide whether that entry pays extraction, so a mode that lands
            mid-write only changes what the next entry pays. The change that
            has to be atomic with the ignore filter goes through ApplyFilter.
         */
        internal TerminalStackTraceMode StackTraceMode
        {
            get { return _stackTraceMode; }
            set { _stackTraceMode = value; }
        }

        /*
            HandleLog runs on the caller's thread - Unity's threaded log
            callback, or a user logging off the main thread - while the
            terminal reads the buffer every frame. The ring, its version, and
            its ignore filter are therefore all shared mutable state guarded
            by the ring's own lock, and the stack-trace reduction keeps its
            own, because it is entered before the ring lock is taken and
            nesting the two would order them for no gain.
         */
        private readonly CyclicBuffer<LogItem> _logs;

        // Immutable per buffer; providers run on the logging thread and must be thread-safe.
        private readonly Func<DateTime> _utcNow;

        /*
            The ignore filter, guarded by the ring's lock: the write path
            reads it inside the critical section that owns the write, and
            every change goes through ApplyFilter under the same lock.
         */
        private readonly HashSet<TerminalLogType> _ignoredLogTypes;

        /*
            Member buffer for stack-trace reduction: one per log, reused per
            write, grown to the longest trace seen, and reclaimed with this
            instance. HandleLog runs on the caller's thread, so no shared
            pool or lease is needed here - but two threads reducing at once
            would Clear each other's partial output, so the buffer has its own
            lock. It is never held across the caller's ExtractStackTrace.
         */
        private StringBuilder _traceBuilder;

        private readonly object _traceBuilderLock = new();

        // Indexed by canonical severity; counts share the ring lock and eviction order.
        /*
           Sized by hand, not [GenerateTableSizes]: the TerminalLogType Unity
           serialized mapping is pinned byte-exact by CI (member-ordering
           lint, "Preserve the exact TerminalLogType Unity serialized
           mapping"), so this enum cannot carry the attribute. ShellMessage
           stays the highest member by that same pinned mapping.
        */
        private readonly int[] _severityCounts = new int[(int)TerminalLogType.ShellMessage + 1];

        private long _version;

        private TerminalStackTraceMode _stackTraceMode = TerminalStackTraceMode.All;

        public CommandLog(int maxItems, IEnumerable<TerminalLogType> ignoredLogTypes = null)
            : this(maxItems, ignoredLogTypes, static () =>
            {
                return DateTime.UtcNow;
            }) { }

        internal CommandLog(int maxItems, IEnumerable<TerminalLogType> ignoredLogTypes, Func<DateTime> utcNow)
        {
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
            _logs = new CyclicBuffer<LogItem>(maxItems);
            _ignoredLogTypes = new HashSet<TerminalLogType>(ignoredLogTypes ?? Array.Empty<TerminalLogType>());
        }

        /* An echo is its own row kind (DESIGN.md 5): no severity chip counts or hides it. */
        internal static TerminalLogType SeverityOf(TerminalLogType type)
        {
            return type switch
            {
                TerminalLogType.Error or TerminalLogType.Assert or TerminalLogType.Exception => TerminalLogType.Error,
                TerminalLogType.Warning => TerminalLogType.Warning,
                TerminalLogType.Input => TerminalLogType.Input,
                _ => TerminalLogType.Message,
            };
        }

        public bool HandleLog(string message, TerminalLogType type, bool includeStackTrace = true)
        {
            if (!includeStackTrace || !CapturesStackTrace(type))
            {
                return HandleLog(message, string.Empty, type);
            }

            /*
                Extracted before the reduction so the expensive walk is not
                inside the lock, and outside the ring lock entirely so a slow
                trace never blocks another thread's write.
             */
            string stackTrace = ReduceStackTrace(StackTraceUtility.ExtractStackTrace());
            return HandleLog(message, stackTrace, type);
        }

        public bool HandleLog(string message, string stackTrace, TerminalLogType type)
        {
            /*
                The cheap rejection first, so an ignored type pays a set
                lookup and never a sanitize walk. The check runs again inside
                the write's critical section below, which is what closes the
                slip-through: between the two locks a filter change could
                land, and the old two-read shape then wrote one entry the
                filter was already dropping.
             */
            if (IsIgnored(type))
            {
                return false;
            }

            /*
                Sanitizing walks the whole message and, for anything needing
                an escape, rents a process-global string builder. It reads only
                its arguments, so it runs outside the lock: holding the ring
                across two string walks would let a worker thread's large stack
                trace stall the terminal's next frame for its duration, and a
                clean message returns the same reference, so the write itself
                stays allocation-free.

                Every source funnels here - Terminal.Log, the Unity log
                callback, and direct callers - so this is the one place log
                text is normalized.
             */
            LogItem log = new(type, LogTextSanitizer.Sanitize(message), CapturesStackTrace(type) ? LogTextSanitizer.Sanitize(stackTrace) : string.Empty, _utcNow());
            return EnqueueLog(log);
        }

        public int Clear()
        {
            lock (_logs.SyncRoot)
            {
                int logCount = _logs.Count;
                _logs.Clear();
                Array.Clear(_severityCounts, 0, _severityCounts.Length);
                Interlocked.Increment(ref _version);
                return logCount;
            }
        }

        public void Resize(int newCapacity)
        {
            lock (_logs.SyncRoot)
            {
                if (newCapacity < 0)
                {
                    throw new ArgumentException(nameof(newCapacity));
                }
                int count = _logs.Count;
                if (newCapacity < count)
                {
                    for (int i = newCapacity; i < count; ++i)
                    {
                        --_severityCounts[(int)SeverityOf(_logs[i].type)];
                    }
                    Interlocked.Increment(ref _version);
                }

                _logs.Resize(newCapacity);
            }
        }

        /*
            Copies the newest entry as one consistent read. False when the
            window is empty. The read never throws: the count, the bounds,
            and the entry come out of one critical section, which is what a
            count-then-index read over Logs cannot promise.
         */
        public bool TryGetLast(out LogItem last)
        {
            lock (_logs.SyncRoot)
            {
                int count = _logs.Count;
                if (count == 0)
                {
                    last = default;
                    return false;
                }

                last = _logs[count - 1];
                return true;
            }
        }

        /*
            Copies the visible window, oldest first, into a caller-owned array
            and returns how many entries it wrote. One call is one consistent
            view; reading Logs counts and then indexes as two separate reads,
            which a background log or a resize can move underneath. A
            destination shorter than the window truncates to its oldest
            entries, so size it for the largest buffer the session configures.
         */
        public int CopyTo(LogItem[] destination)
        {
            lock (_logs.SyncRoot)
            {
                return _logs.CopyTo(destination);
            }
        }

        internal void ReadSeverityCounts(out int messages, out int warnings, out int errors)
        {
            lock (_logs.SyncRoot)
            {
                messages = _severityCounts[(int)TerminalLogType.Message];
                warnings = _severityCounts[(int)TerminalLogType.Warning];
                errors = _severityCounts[(int)TerminalLogType.Error];
                return;
            }
        }

        /*
            Whether the filter drops this type. The read shares the ring's
            lock, so it cannot see a half-applied filter.
         */
        internal bool IsIgnored(TerminalLogType type)
        {
            lock (_logs.SyncRoot)
            {
                return _ignoredLogTypes.Contains(type);
            }
        }

        /*
            Replaces the stack-trace mode and the ignore filter as one step
            under the ring's lock. Clear followed by UnionWith is two states,
            and a logging thread reading the set between them sees a filter
            that is briefly empty - it would capture types the developer
            asked to drop. Owning both here is what lets the class claim the
            ring lock guards them.
         */
        internal void ApplyFilter(TerminalStackTraceMode mode, IReadOnlyList<TerminalLogType> types)
        {
            lock (_logs.SyncRoot)
            {
                _stackTraceMode = mode;
                _ignoredLogTypes.Clear();
                _ignoredLogTypes.UnionWith(types ?? Array.Empty<TerminalLogType>());
            }
        }

        /*
            Reduces a full Unity stack trace to the caller's frames: drops
            line 0 (this call site) and every following line naming this
            package, joining the kept lines with Environment.NewLine. One
            index walk into the member builder instead of Split + Join, so
            a log write allocates only the result string. Null, empty, and
            whitespace inputs pass through unchanged.
         */
        internal string ReduceStackTrace(string fullStackTrace)
        {
            if (string.IsNullOrWhiteSpace(fullStackTrace))
            {
                return fullStackTrace;
            }

            lock (_traceBuilderLock)
            {
                _traceBuilder ??= new StringBuilder(fullStackTrace.Length + 16);
                _traceBuilder.Clear();
                StringBuilder builder = _traceBuilder;

                int length = fullStackTrace.Length;
                int lineStart = 0;
                int lineNumber = 0;
                bool skipping = true;
                bool keptAny = false;
                while (lineStart <= length)
                {
                    int lineEnd = lineStart;
                    while (lineEnd < length)
                    {
                        char lineCharacter = fullStackTrace[lineEnd];
                        if (lineCharacter == '\r' || lineCharacter == '\n')
                        {
                            break;
                        }

                        ++lineEnd;
                    }

                    if (skipping && 0 < lineNumber)
                    {
                        int markerIndex = fullStackTrace.IndexOf(PackageMarker, lineStart, lineEnd - lineStart, StringComparison.OrdinalIgnoreCase);
                        skipping = 0 <= markerIndex;
                    }

                    if (!skipping)
                    {
                        if (keptAny)
                        {
                            builder.Append(JoinSeparator);
                        }

                        builder.Append(fullStackTrace, lineStart, lineEnd - lineStart);
                        keptAny = true;
                    }

                    ++lineNumber;
                    if (length <= lineEnd)
                    {
                        break;
                    }

                    lineStart = lineEnd + 1;
                    if (fullStackTrace[lineEnd] == '\r' && lineStart < length && fullStackTrace[lineStart] == '\n')
                    {
                        ++lineStart;
                    }
                }

                return builder.ToString();
            }
        }

        internal bool HandleHelpCard(CommandHelpCard card)
        {
            if (card == null || IsIgnored(TerminalLogType.ShellMessage))
            {
                return false;
            }

            string sanitizedText = LogTextSanitizer.Sanitize(card.PlainText);
            DateTime timestampUtc = _utcNow();
            LogItem log = new(TerminalLogType.ShellMessage, sanitizedText, string.Empty, timestampUtc, card);
            return EnqueueLog(log);
        }

        /*
            The only modes that filter or skip capture. Everything else (the
            obsolete zero sentinel a stale serialized asset can hold, and any
            future member) keeps the legacy capture-all behavior, so unknown
            values never silently drop diagnostics.
         */
        private bool CapturesStackTrace(TerminalLogType type)
        {
            switch (_stackTraceMode)
            {
                case TerminalStackTraceMode.Disabled:
                    return false;
                case TerminalStackTraceMode.ErrorsAndWarnings:
                    return type is TerminalLogType.Error or TerminalLogType.Assert or TerminalLogType.Exception or TerminalLogType.Warning;
                default:
                    return true;
            }
        }

        private bool EnqueueLog(LogItem log)
        {
            TerminalLogType type = log.type;
            lock (_logs.SyncRoot)
            {
                // Re-check inside the lock so a concurrent ApplyFilter cannot slip an ignored entry in.
                if (_ignoredLogTypes.Contains(type))
                {
                    return false;
                }

                Interlocked.Increment(ref _version);
                int capacity = _logs.Capacity;
                if (0 < capacity)
                {
                    if (_logs.Count == capacity)
                    {
                        --_severityCounts[(int)SeverityOf(_logs[0].type)];
                    }
                    ++_severityCounts[(int)SeverityOf(type)];
                }
                _logs.Add(log);
            }

            return true;
        }
    }
}
