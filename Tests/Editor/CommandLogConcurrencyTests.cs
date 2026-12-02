namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using Backend;
    using DataStructures;
    using NUnit.Framework;

    /*
        The log buffer is written from whichever thread produced a log entry -
        Unity's threaded log callback, or a user logging off the main thread -
        and read from the main thread every frame. A background-thread
        Debug.Log racing that read is an IndexOutOfRangeException on a frame,
        from inside BoundsCheck, with nothing in the message naming threads.
    */
    public sealed class CommandLogConcurrencyTests
    {
        private const int Capacity = 256;

        private const int WriterIterations = 200_000;

        private const int TraceIterations = 20_000;

        private static readonly string[] Messages = { "alpha", "beta", "gamma with a longer body to walk", "delta" };

        /*
            Reused read window for the flood readers, hoisted because the
            readers never resize the buffer past Capacity.
         */
        private static readonly LogItem[] FloodWindow = new LogItem[Capacity];

        private static Thread StartFlood(
            CommandLog log,
            ManualResetEventSlim start,
            int iterations,
            IReadOnlyList<string> messages,
            Action<Exception> onFailure,
            ManualResetEventSlim done = null
        )
        {
            Thread thread = new(() =>
            {
                start.Wait();
                try
                {
                    for (int i = 0; i < iterations; ++i)
                    {
                        log.HandleLog(messages[i % messages.Count], string.Empty, TerminalLogType.Message);
                    }
                }
                catch (Exception exception)
                {
                    onFailure(exception);
                }
                finally
                {
                    done?.Set();
                }
            });
            thread.Start();
            start.Set();
            return thread;
        }

        /*
            Drives the ring directly, the surface whose live-view contract
            the enumeration test pins: writes land from a background thread
            the way Unity's threaded log callback delivers them.
         */
        private static Thread StartBufferFlood(CyclicBuffer<LogItem> buffer, ManualResetEventSlim start, int iterations, Action<Exception> onFailure, ManualResetEventSlim done)
        {
            Thread thread = new(() =>
            {
                start.Wait();
                try
                {
                    for (int i = 0; i < iterations; ++i)
                    {
                        buffer.Add(new LogItem(TerminalLogType.Message, Messages[i % Messages.Length], string.Empty));
                    }
                }
                catch (Exception exception)
                {
                    onFailure(exception);
                }
                finally
                {
                    done?.Set();
                }
            });
            thread.Start();
            start.Set();
            return thread;
        }

        /*
            The read runs the shape the terminal uses every frame: one CopyTo
            into a reused window, then the copy is walked. Before the fix the
            unsynchronized read-modify-writes in CyclicBuffer.Add and
            CommandLog's version counter let the count and the entries
            disagree, and BoundsCheck threw.
         */
        private static void ReadEveryEntry(CommandLog log)
        {
            int count = log.CopyTo(FloodWindow);
            for (int i = 0; i < count; ++i)
            {
                Assert.That(FloodWindow[i].message, Is.Not.Null, "Sanity: the read must land");
            }
        }

        private static bool WasWritten(string message)
        {
            foreach (string candidate in Messages)
            {
                if (string.Equals(candidate, message, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /* The last `keep` of `count` writes, as the messages a caller wrote. */
        private static string[] Last(string prefix, int count, int keep)
        {
            int first = Math.Max(0, count - keep);
            string[] expected = new string[count - first];
            for (int i = first; i < count; ++i)
            {
                expected[i - first] = $"{prefix}{i}";
            }

            return expected;
        }

        private static void Write(CommandLog log, string prefix, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                Assert.IsTrue(log.HandleLog($"{prefix}{i}", string.Empty, TerminalLogType.Message), "Sanity: every write must land");
            }
        }

        private static string[] Join(string[] first, string[] second)
        {
            string[] joined = new string[first.Length + second.Length];
            Array.Copy(first, joined, first.Length);
            Array.Copy(second, 0, joined, first.Length, second.Length);
            return joined;
        }

        /*
            A flood from a background thread against a concurrent read. Before
            the fix the unsynchronized read-modify-writes in CyclicBuffer.Add
            and CommandLog's version counter let the count and the entries
            disagree, and BoundsCheck threw.

            The buffer starts empty on purpose: a ring that is already full
            overwrites in place forever, so it never grows its backing list
            and the reader's index arithmetic is pinned to a constant. The
            interleaving that throws lives in the growth, so a pre-filled
            buffer would make this test pass against the broken code.
         */
        [Test]
        public void BackgroundLogFloodDoesNotThrowAgainstAConcurrentRead()
        {
            CommandLog log = new(Capacity);

            using ManualResetEventSlim start = new(false);
            using ManualResetEventSlim done = new(false);
            Exception writerFailure = null;

            Thread writer = StartFlood(
                log,
                start,
                WriterIterations,
                Messages,
                exception =>
                {
                    Interlocked.CompareExchange(ref writerFailure, exception, null);
                },
                done
            );

            /*
                The read runs until the writer finishes, not once. A single
                pass overlaps the flood for microseconds, which can end before
                the writer's first growth, and the growth is the only state
                that races.
             */
            int passes = 0;
            try
            {
                while (!done.IsSet)
                {
                    ReadEveryEntry(log);
                    ++passes;
                }
            }
            finally
            {
                writer.Join();
            }

            Assert.That(writerFailure == null, $"Background log writes must not throw: {writerFailure}");
            Assert.That(0 < passes, "Sanity: the reader must have raced the writer");
        }

        /*
            Every entry the reader sees has to be one the writer actually
            wrote, in a whole state. A read torn across a write is not a
            cosmetic glitch: the terminal renders the message and the trace
            as one line, so a half-updated item is a line that never existed.

            This drives the ring's enumerator directly, because that is the
            surface it documents: a live view that can repeat or skip under a
            concurrent write, but never yield a torn entry or throw.
         */
        [Test]
        public void EnumerationUnderAFloodYieldsOnlyWholeWrittenEntries()
        {
            CyclicBuffer<LogItem> buffer = new(Capacity);

            using ManualResetEventSlim start = new(false);
            using ManualResetEventSlim done = new(false);
            Exception writerFailure = null;

            Thread writer = StartBufferFlood(
                buffer,
                start,
                WriterIterations,
                exception =>
                {
                    Interlocked.CompareExchange(ref writerFailure, exception, null);
                },
                done
            );

            try
            {
                while (!done.IsSet)
                {
                    foreach (LogItem entry in buffer)
                    {
                        Assert.AreEqual(TerminalLogType.Message, entry.type, "A read entry must not be a partially written struct");
                        Assert.IsTrue(WasWritten(entry.message), $"A read entry carried a message the writer never wrote: '{entry.message}'");
                        Assert.AreEqual(string.Empty, entry.stackTrace, "A read entry must not pair one write's message with another's trace");
                    }
                }
            }
            finally
            {
                writer.Join();
            }

            Assert.That(writerFailure == null, $"Background log writes must not throw: {writerFailure}");
        }

        /*
            The version is what tells the terminal and the palette that output
            arrived. A lost update reads as "nothing was written", so a
            concurrent flood must leave it exactly one greater per entry.
         */
        [Test]
        public void VersionCountsEveryEntryWrittenDuringAConcurrentFlood()
        {
            const int writes = 5_000;
            const int writerCount = 4;

            CommandLog log = new(Capacity);
            long before = log.Version;

            using ManualResetEventSlim start = new(false);
            Exception failure = null;
            Thread[] threads = new Thread[writerCount];
            for (int w = 0; w < writerCount; ++w)
            {
                threads[w] = new Thread(() =>
                {
                    start.Wait();
                    try
                    {
                        for (int i = 0; i < writes; ++i)
                        {
                            log.HandleLog("concurrent", string.Empty, TerminalLogType.Message);
                        }
                    }
                    catch (Exception exception)
                    {
                        Interlocked.CompareExchange(ref failure, exception, null);
                    }
                });
                threads[w].Start();
            }

            start.Set();
            foreach (Thread thread in threads)
            {
                thread.Join();
            }

            Assert.That(failure == null, $"Concurrent writes must not throw: {failure}");
            Assert.AreEqual((long)writes * writerCount, log.Version - before, "Every write must bump the version exactly once");
        }

        /*
            Two threads reducing a trace at once share one member
            StringBuilder, so one thread's Clear erases the other's partial
            output and the two interleave their appends. The result is a stack
            trace naming frames from neither call - a line a developer cannot
            act on. Each thread reduces a trace carrying its own marker, so
            any foreign marker in the output is a cross-thread splice.
         */
        [Test]
        public void ConcurrentTraceReductionDoesNotSpliceTwoTraces()
        {
            CommandLog log = new(Capacity);

            using ManualResetEventSlim start = new(false);
            Exception failure = null;

            /*
                A single pair of threads overlaps rarely enough to miss the
                race, so each thread reduces its own trace many times while
                the other is running. Any result that is not exactly its own
                caller frame - a foreign one spliced in, or an empty one left
                by the other thread's Clear - is a shared buffer.
             */
            Thread a = StartReducer(
                log,
                start,
                "ALPHA",
                TraceIterations,
                value =>
                {
                    if (!ContainsOnly(value, "ALPHA"))
                    {
                        Interlocked.CompareExchange(ref failure, new InvalidOperationException($"A reduction carried another thread's frames: {value}"), null);
                    }
                },
                exception =>
                {
                    Interlocked.CompareExchange(ref failure, exception, null);
                }
            );
            Thread b = StartReducer(
                log,
                start,
                "BETA",
                TraceIterations,
                value =>
                {
                    if (!ContainsOnly(value, "BETA"))
                    {
                        Interlocked.CompareExchange(ref failure, new InvalidOperationException($"A reduction carried another thread's frames: {value}"), null);
                    }
                },
                exception =>
                {
                    Interlocked.CompareExchange(ref failure, exception, null);
                }
            );

            a.Join();
            b.Join();

            Assert.That(failure == null, $"Concurrent trace reduction must stay whole: {failure}");
        }

        /*
            Resize and Clear rewrite the ring's position, count, and backing
            list at once. A logging thread running while the main thread
            reconfigures the buffer - which is what applying a changed
            inspector setting does - sees half of that. The count and the
            entries have to stay a window that agrees.
         */
        [Test]
        public void ResizeAndClearDuringAFloodLeaveAReadableWindow()
        {
            CommandLog log = new(Capacity);

            using ManualResetEventSlim start = new(false);
            using ManualResetEventSlim done = new(false);

            Exception writerFailure = null;
            Thread writer = StartFlood(
                log,
                start,
                WriterIterations,
                Messages,
                exception =>
                {
                    Interlocked.CompareExchange(ref writerFailure, exception, null);
                },
                done
            );

            // Hoisted: the buffer is only ever sized down and back up, so the array never has to grow.
            LogItem[] window = new LogItem[Capacity];
            int reconfigured = 0;
            try
            {
                while (!done.IsSet)
                {
                    int capacity = 8 + (Environment.TickCount & 7);
                    log.Resize(capacity);
                    log.Clear();
                    log.Resize(Capacity);
                    ++reconfigured;

                    int count = log.CopyTo(window);

                    /*
                        Every entry has to be one the writer actually wrote.
                        A window assembled from a half-applied resize holds
                        nothing, a default entry, or a slot from before the
                        clear, and only real entries satisfy this.
                     */
                    for (int i = 0; i < count; ++i)
                    {
                        Assert.IsTrue(WasWritten(window[i].message), $"A reconfigured window held an entry no writer produced: '{window[i].message}'");
                    }

                    /*
                        The one-entry reads ride the same storm. A newest
                        entry read that assembled its answer from more than
                        one unsynchronized state throws or returns a slot
                        the writer never filled under exactly this churn.
                     */
                    log.TryGetLast(out LogItem last);
                    Assert.IsTrue(last.message == null || WasWritten(last.message), $"A newest-entry read held an entry no writer produced: '{last.message}'");
                }
            }
            finally
            {
                writer.Join();
            }

            Assert.That(0 < reconfigured, "Sanity: the reconfiguration loop must have run");
            Assert.That(writerFailure == null, $"Background log writes must not throw: {writerFailure}");
        }

        /*
            Applies a filter for a type while writers flood that type, then
            holds the filter and lets the flood drain. Every drain write is
            refused, and refusals never touch the ring, so the window at
            the end is exactly what the writers landed - and it must hold
            nothing of the ignored type.

            This pins the observable contract an applied filter promises
            under concurrency: the read path that decides refusals sees one
            applied filter state, never a half-applied one. The narrower
            race the in-lock re-check closes - a flip landing in the few
            instructions between a writer's first filter check and its
            write - has no reachable hook a test can interpose into (the
            window is pure string work), so the re-check itself is carried
            by its comment at the write site, not by this test.
         */
        [Test]
        public void AppliedFilterEmptiesAConcurrentFloodOfItsType()
        {
            CommandLog log = new(Capacity, new[] { TerminalLogType.Warning });
            log.ApplyFilter(TerminalStackTraceMode.All, new[] { TerminalLogType.Warning });

            const int writerCount = 4;
            const int writesPerWriter = 50_000;

            int accepted = 0;
            Exception failure = null;
            using ManualResetEventSlim start = new(false);
            Thread[] writers = new Thread[writerCount];
            for (int w = 0; w < writerCount; ++w)
            {
                writers[w] = new Thread(() =>
                {
                    start.Wait();
                    try
                    {
                        for (int i = 0; i < writesPerWriter; ++i)
                        {
                            if (!log.HandleLog("flood", string.Empty, TerminalLogType.Warning))
                            {
                                continue;
                            }

                            Interlocked.Increment(ref accepted);
                        }
                    }
                    catch (Exception exception)
                    {
                        Interlocked.CompareExchange(ref failure, exception, null);
                    }
                });
                writers[w].Start();
            }

            start.Set();
            foreach (Thread writer in writers)
            {
                writer.Join();
            }

            Assert.That(failure == null, $"Filtered flood writes must not throw: {failure}");
            Assert.AreEqual(0, accepted, "No write of an applied filter's type may be accepted");

            LogItem[] window = new LogItem[Capacity];
            Assert.AreEqual(0, log.CopyTo(window), "A flood of an applied filter's type must land nothing in the window");
        }

        /*
            Resizing a ring to the capacity it already holds, then writing to
            it, used to leave the write position one past the last slot. The
            next write then took the "the list is full" branch and grew the
            backing list past the capacity, and the index arithmetic ran off
            the end of it - the same ArgumentOutOfRangeException the thread
            race produced, reachable with no thread at all through the public
            Resize.
         */
        [Test]
        public void ResizeToTheSameCapacityThenWritingStaysReadable()
        {
            CommandLog log = new(4);
            for (int i = 0; i < 4; ++i)
            {
                log.HandleLog($"fill-{i}", string.Empty, TerminalLogType.Message);
            }

            Assert.AreEqual(4, log.Count, "Sanity: the ring must start full");

            log.Resize(log.Capacity);

            for (int i = 0; i < 8; ++i)
            {
                Assert.IsTrue(log.HandleLog($"after-resize-{i}", string.Empty, TerminalLogType.Message), "Sanity: every write must land");
            }

            AssertWindowIs(log, Last("after-resize-", 8, 4), "same-capacity resize then writes");
        }

        /*
            The visible window across every state the ring can be in. Each
            stage states the messages that must be showing, oldest first, so
            a write position that lands outside the buffer shows up as a
            rotated window rather than as a snapshot that disagrees with the
            indexer - which is the comparison the previous version made, and
            it could not fail.
         */
        [Test]
        public void TheWindowIsTheLastWrittenEntriesAcrossEveryState()
        {
            CommandLog log = new(4);
            AssertWindowIs(log, Array.Empty<string>(), "empty");

            Write(log, "a", 4);
            AssertWindowIs(log, Last("a", 4, 4), "exactly full");

            Write(log, "b", 6);
            AssertWindowIs(log, Last("b", 6, 4), "wrapped");

            log.Resize(8);
            AssertWindowIs(log, Last("b", 6, 4), "grown keeps what it had");

            // Growing leaves the 4 wrapped entries and gives the ring 4 free slots.
            Write(log, "c", 4);
            AssertWindowIs(log, Join(Last("b", 6, 4), Last("c", 4, 4)), "grown holds more");

            log.Resize(2);
            AssertWindowIs(log, new[] { "b2", "b3" }, "shrunk keeps the oldest entries still showing");

            log.Resize(0);
            AssertWindowIs(log, Array.Empty<string>(), "zero capacity holds nothing");

            Write(log, "d", 3);
            AssertWindowIs(log, Array.Empty<string>(), "writes to a zero buffer are dropped");

            log.Resize(4);
            Write(log, "e", 2);
            AssertWindowIs(log, Last("e", 2, 4), "writes land again after regrowth");

            log.Clear();
            AssertWindowIs(log, Array.Empty<string>(), "cleared");
        }

        /*
            Reduces a trace carrying a caller frame named `marker`, after the
            package's own frames the real reduction drops. The marker is what
            must survive; a foreign one proves two threads shared a buffer.
         */
        private Thread StartReducer(CommandLog log, ManualResetEventSlim start, string marker, int iterations, Action<string> onResult, Action<Exception> onFailure)
        {
            Thread thread = new(() =>
            {
                try
                {
                    start.Wait();
                    string trace = string.Join(
                        Environment.NewLine,
                        "WallstopStudios.DxCommandTerminal.CommandLog:HandleLog()",
                        "WallstopStudios.DxCommandTerminal.Terminal:Log()",
                        $"GamePlay:{marker}Frame()"
                    );
                    for (int i = 0; i < iterations; ++i)
                    {
                        onResult(log.ReduceStackTrace(trace));
                    }
                }
                catch (Exception exception)
                {
                    onFailure(exception);
                }
            });
            thread.Start();
            start.Set();
            return thread;
        }

        /*
            The reduction has to be exactly the one caller frame and nothing
            else. Asserting only that no foreign marker appears would pass on
            an empty result, which is exactly what two threads racing a Clear
            produce, so the marker has to be present and nothing else may be.
         */
        private bool ContainsOnly(string reduced, string marker)
        {
            return string.Equals(reduced, $"GamePlay:{marker}Frame()", StringComparison.Ordinal);
        }

        /*
            The window the buffer shows has to be exactly the last
            min(written, capacity) messages that were written, oldest first.
            Comparing a snapshot against the indexer cannot fail - both call
            the same helper under the same lock - so this states the expected
            content instead. It is what catches a write position that lands
            outside the buffer: the entries come back rotated.
         */
        private void AssertWindowIs(CommandLog log, IReadOnlyList<string> expected, string stage)
        {
            int count = expected.Count;
            Assert.AreEqual(count, log.Count, $"Entry count ({stage})");

            LogItem[] snapshot = new LogItem[Math.Max(1, log.Capacity)];
            int copied = log.CopyTo(snapshot);
            Assert.AreEqual(count, copied, $"Snapshot count ({stage})");

            for (int i = 0; i < count; ++i)
            {
                Assert.AreEqual(expected[i], snapshot[i].message, $"Window order at {i} ({stage})");
            }
        }
    }
}
